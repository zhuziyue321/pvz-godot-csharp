using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Pvz;

/// <summary>
/// P1 离线烘焙器：把 `assets/reanim/` 下 R2GA 产物（`.scn` + `.res`）烘成
/// `assets/reanim_baked/` 下的紧凑 `.rbanim`（每类型一份）与每类型一套图集（`.atlas0.png`）。
///
/// 产物格式与读取口径见 `src/core/reanim/RbanimFile.cs`；本工具只在离线跑，运行时不碰。
/// 用法（仓库根）：
/// <code>
///   powershell -ExecutionPolicy Bypass -File tools/bake_rbanim.ps1
///   $env:RBANIM_ONLY="Zombie"; powershell -ExecutionPolicy Bypass -File tools/bake_rbanim.ps1   # 只烘路径含该串的
/// </code>
///
/// 关键口径：
///   · 轨道顺序 = 场景里 `Sprite2D` 的树序（和 `ReanimAnimator._collect_nodes()` 一致）；
///   · 帧数 F 取 position 轨道最多关键帧数，步长 `length / (F - 1)`；
///     transform / self_modulate 按原关键帧线性采样到 F 帧，visible / texture 按帧离散取值；
///   · 贴图按「每 reanim 的 unique 源图」装进 2 的幂图集（每图四周外扩 1px 防采样出血），
///     宽高上限 2048，放不下就分页（`atlas0.png` / `atlas1.png` …）；
///   · 每个动画同时存一份 `fps`，按现行 `ReanimAnimator.get_native_frame_rate()` 同口径
///     （全轨道最多关键帧数 − 1）÷ 时长 算，保证 `play(speed)` 的速度语义不变。
/// </summary>
public partial class RbanimBaker : Node
{
	private const string SRC_ROOT = "res://assets/reanim";
	private const string DST_ROOT = "res://assets/reanim_baked";
	private const int AtlasMaxSize = 2048;
	private const int AtlasPad = 1;

	/// <summary>图集里的一张源贴图（打包前：原始 Image）</summary>
	private sealed class TexItem
	{
		public string SourcePath = "";
		public Image Image = null;
		public int Width;
		public int Height;
		public int Page;
		public int X;
		public int Y;
	}

	/// <summary>一条源轨道（同一节点同一属性）</summary>
	private sealed class RawTrack
	{
		public string Prop = "";
		public List<double> Times = new List<double>();
		public List<Variant> Values = new List<Variant>();
	}

	/// <summary>一段动画烘出来的中间数据</summary>
	private sealed class BakedAnim
	{
		public string Name = "";
		public float Length;
		public float Step;
		public float Fps;
		public int FrameCount;
		public bool HasModulate;
		public float[] PosX;
		public float[] PosY;
		public float[] Rot;
		public float[] ScaleX;
		public float[] ScaleY;
		public float[] Skew;
		public float[] ModR;
		public float[] ModG;
		public float[] ModB;
		public float[] ModA;
		public ushort[] TexIndex;
		public byte[] VisibleBits;
	}

	private int _scene_ok;
	private int _scene_fail;
	private long _bytes_rbanim;
	private long _bytes_atlas;

	public override void _Ready()
	{
		var clock = Stopwatch.StartNew();
		string only = OS.GetEnvironment("RBANIM_ONLY");
		var scenes = Collect(SRC_ROOT, ".scn");
		foreach (string scene_path in scenes)
		{
			if (!string.IsNullOrEmpty(only) && scene_path.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0)
			{
				continue;
			}
			BakeScene(scene_path);
		}
		Log.Info($"[rbanim] 烘焙完成：{_scene_ok} 成功 / {_scene_fail} 失败，"
				+ $".rbanim {_bytes_rbanim / 1024.0:F1} KB，图集 {_bytes_atlas / 1024.0:F1} KB，耗时 {clock.ElapsedMilliseconds} ms");
		if (_scene_fail > 0)
		{
			GetTree().Quit(1);
			return;
		}
		GetTree().Quit();
	}

	private void BakeScene(string scene_path)
	{
		var packed = ResourceLoader.Load<PackedScene>(scene_path);
		if (packed == null)
		{
			_scene_fail += 1;
			Log.Error($"[rbanim] 读不到场景 {scene_path}");
			return;
		}
		Node root = packed.Instantiate();
		if (root == null)
		{
			_scene_fail += 1;
			Log.Error($"[rbanim] 实例化失败 {scene_path}");
			return;
		}
		try
		{
			var sprites = new List<Sprite2D>();
			var players = new List<AnimationPlayer>();
			CollectNodes(root, sprites, players);
			if (sprites.Count == 0)
			{
				_scene_fail += 1;
				Log.Error($"[rbanim] 场景里没有 Sprite2D：{scene_path}");
				return;
			}
			if (sprites.Count > ushort.MaxValue)
			{
				_scene_fail += 1;
				Log.Error($"[rbanim] Sprite2D 超过 u16 上限：{scene_path}（{sprites.Count}）");
				return;
			}
			var track_by_name = new Dictionary<string, int>(StringComparer.Ordinal);
			for (int i = 0; i < sprites.Count; i++)
			{
				string name = sprites[i].Name.ToString();
				if (track_by_name.ContainsKey(name))
				{
					_scene_fail += 1;
					Log.Error($"[rbanim] 轨道名重复：{scene_path} 的 {name}");
					return;
				}
				track_by_name[name] = i;
			}

			// 与现行 get_native_frame_rate 同口径：所有轨道里最多关键帧数。
			// `ALL_ANIMS` 是 R2GA 把整条时间轴拼成的一条大动画，通常不播；只有场景里
			// 没有别的命名动画时才留它（Zombie_hand / RoofCleaner / CoinGold 这类只烘了整轴的场景）。
			var raw_anims = new List<(string Name, Animation Anim, int MaxKeys)>();
			bool has_named = false;
			foreach (AnimationPlayer player in players)
			{
				foreach (StringName anim_name in player.GetAnimationList())
				{
					string name = anim_name.ToString();
					if (name == "ALL_ANIMS")
					{
						continue;
					}
					Animation anim = player.GetAnimation(anim_name);
					if (anim == null)
					{
						continue;
					}
					has_named = true;
					int max_keys = 0;
					for (int t = 0; t < anim.GetTrackCount(); t++)
					{
						max_keys = Math.Max(max_keys, anim.TrackGetKeyCount(t));
					}
					raw_anims.Add((name, anim, max_keys));
				}
			}
			if (!has_named)
			{
				foreach (AnimationPlayer player in players)
				{
					if (!player.HasAnimation("ALL_ANIMS"))
					{
						continue;
					}
					Animation anim = player.GetAnimation("ALL_ANIMS");
					if (anim == null)
					{
						continue;
					}
					int max_keys = 0;
					for (int t = 0; t < anim.GetTrackCount(); t++)
					{
						max_keys = Math.Max(max_keys, anim.TrackGetKeyCount(t));
					}
					raw_anims.Add(("ALL_ANIMS", anim, max_keys));
				}
			}
			raw_anims.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
			if (raw_anims.Count == 0)
			{
				// 懒加载场景（TreeOfWisdom）：场景里只有空播放器，动画按段落在同目录的 .res 里
				// （`grow1.res` … `grow51.res` / `start.res`），文件名就是运行时的动画名。
				string scene_dir = scene_path.GetBaseDir();
				foreach (string res_path in Collect(scene_dir, ".res"))
				{
					Resource res = ResourceLoader.Load(res_path);
					if (res is not Animation lazy_anim)
					{
						continue;
					}
					string lazy_name = res_path.GetFile().GetBaseName();
					int max_keys = 0;
					for (int t = 0; t < lazy_anim.GetTrackCount(); t++)
					{
						max_keys = Math.Max(max_keys, lazy_anim.TrackGetKeyCount(t));
					}
					raw_anims.Add((lazy_name, lazy_anim, max_keys));
				}
			}
			if (raw_anims.Count == 0)
			{
				_scene_fail += 1;
				Log.Error($"[rbanim] 场景里没有动画：{scene_path}");
				return;
			}

			var tex_by_path = new Dictionary<string, int>(StringComparer.Ordinal);
			var textures = new List<TexItem>();
			var baked = new List<BakedAnim>();
			var missing_tracks = 0;
			foreach (var (anim_name, anim, max_keys) in raw_anims)
			{
				BakedAnim result = BakeAnimation(scene_path, anim_name, anim, max_keys, sprites, track_by_name, tex_by_path, textures, ref missing_tracks);
				if (result == null)
				{
					_scene_fail += 1;
					return;
				}
				baked.Add(result);
			}
			if (missing_tracks > 0)
			{
				Log.Warn($"[rbanim] {scene_path}：有 {missing_tracks} 条属性轨道缺失，已按场景初始值补齐");
			}
			if (textures.Count > ushort.MaxValue - 1)
			{
				_scene_fail += 1;
				Log.Error($"[rbanim] 贴图数量超过 u16 上限：{scene_path}（{textures.Count}）");
				return;
			}

			// 图集打包
			List<Image> pages = PackAtlas(scene_path, textures);
			if (pages == null)
			{
				_scene_fail += 1;
				Log.Error($"[rbanim] 图集打包失败：{scene_path}（贴图 {textures.Count} 张）");
				return;
			}

			string src_dir = scene_path.GetBaseDir();
			string dst_dir = DST_ROOT.PathJoin(src_dir.Substring(SRC_ROOT.Length).TrimStart('/'));
			string stem = scene_path.GetFile().GetBaseName();
			string abs_dir = ProjectSettings.GlobalizePath(dst_dir);
			Directory.CreateDirectory(abs_dir);
			for (int p = 0; p < pages.Count; p++)
			{
				string png_path = ProjectSettings.GlobalizePath(dst_dir.PathJoin($"{stem}.atlas{p}.png"));
				Error err = pages[p].SavePng(png_path);
				if (err != Error.Ok)
				{
					_scene_fail += 1;
					Log.Error($"[rbanim] 图集写盘失败：{png_path}（{err}）");
					return;
				}
				_bytes_atlas += new FileInfo(png_path).Length;
			}

			byte[] data = Serialize(sprites, textures, pages, baked);
			string rbanim_path = ProjectSettings.GlobalizePath(dst_dir.PathJoin($"{stem}.rbanim"));
			File.WriteAllBytes(rbanim_path, data);
			_bytes_rbanim += data.Length;
			_scene_ok += 1;
			Log.Info($"[rbanim] {stem}: 轨道 {sprites.Count} / 动画 {baked.Count} / 贴图 {textures.Count} / 图集 {pages.Count} 页 / {data.Length / 1024.0:F1} KB");
		}
		catch (Exception ex)
		{
			_scene_fail += 1;
			Log.Error($"[rbanim] 烘焙异常 {scene_path}: {ex.Message}");
		}
		finally
		{
			root.Free();
		}
	}

	private static void CollectNodes(Node node, List<Sprite2D> sprites, List<AnimationPlayer> players)
	{
		foreach (Node child in node.GetChildren())
		{
			if (child is AnimationPlayer player)
			{
				players.Add(player);
			}
			else if (child is Sprite2D sprite)
			{
				sprites.Add(sprite);
			}
			CollectNodes(child, sprites, players);
		}
	}

	private static BakedAnim BakeAnimation(
			string scene_path,
			string anim_name,
			Animation anim,
			int max_keys,
			List<Sprite2D> sprites,
			Dictionary<string, int> track_by_name,
			Dictionary<string, int> tex_by_path,
			List<TexItem> textures,
			ref int missing_tracks)
	{
		int track_count = sprites.Count;
		var len = (float)anim.Length;
		double length = anim.Length;

		// 1) 按 (轨道下标, 属性) 收源轨道
		var rows = new RawTrack[track_count * 7];
		for (int i = 0; i < anim.GetTrackCount(); i++)
		{
			if (anim.TrackGetType(i) != Animation.TrackType.Value)
			{
				Log.Error($"[rbanim] {scene_path}/{anim_name}：轨道 {i} 不是 Value 类型（{anim.TrackGetType(i)}）");
				return null;
			}
			string path = anim.TrackGetPath(i).ToString();
			int colon = path.LastIndexOf(':');
			if (colon <= 0)
			{
				Log.Error($"[rbanim] {scene_path}/{anim_name}：无法解析轨道路径 {path}");
				return null;
			}
			string node_part = path.Substring(0, colon);
			string prop = path.Substring(colon + 1);
			int slash = node_part.LastIndexOf('/');
			if (slash >= 0)
			{
				node_part = node_part.Substring(slash + 1);
			}
			if (!track_by_name.TryGetValue(node_part, out int track))
			{
				Log.Error($"[rbanim] {scene_path}/{anim_name}：轨道指向不存在的 Sprite2D「{node_part}」（{path}）");
				return null;
			}
			int prop_slot = PropSlot(prop);
			if (prop_slot < 0)
			{
				// 未知属性轨道（例如 R2GA 的附加项）：忽略但提示
				Log.Warn($"[rbanim] {scene_path}/{anim_name}：忽略未知属性轨道 {path}");
				continue;
			}
			int slot = track * 7 + prop_slot;
			if (rows[slot] != null)
			{
				Log.Error($"[rbanim] {scene_path}/{anim_name}：轨道重复 {path}");
				return null;
			}
			var row = new RawTrack { Prop = prop };
			int keys = anim.TrackGetKeyCount(i);
			row.Times.Capacity = keys;
			row.Values.Capacity = keys;
			for (int k = 0; k < keys; k++)
			{
				row.Times.Add(anim.TrackGetKeyTime(i, k));
				row.Values.Add(anim.TrackGetKeyValue(i, k));
			}
			rows[slot] = row;
		}

		// 2) 帧数：position 轨道最多关键帧；没有就退回全部变换轨道里的最大值
		int frames = 0;
		for (int t = 0; t < track_count; t++)
		{
			RawTrack pos = rows[t * 7 + PropSlot("position")];
			if (pos != null)
			{
				frames = Math.Max(frames, pos.Times.Count);
			}
		}
		if (frames == 0)
		{
			for (int t = 0; t < track_count; t++)
			{
				for (int p = 0; p < 7; p++)
				{
					RawTrack row = rows[t * 7 + p];
					if (row != null)
					{
						frames = Math.Max(frames, row.Times.Count);
					}
				}
			}
		}
		if (frames <= 0)
		{
			Log.Error($"[rbanim] {scene_path}/{anim_name}：动画没有任何关键帧");
			return null;
		}
		if (frames > ushort.MaxValue)
		{
			Log.Error($"[rbanim] {scene_path}/{anim_name}：帧数超过 u16 上限（{frames}）");
			return null;
		}
		float step = frames > 1 && length > 0.0 ? (float)(length / (frames - 1)) : 0.0f;

		int cells = track_count * frames;
		var result = new BakedAnim
		{
			Name = anim_name,
			Length = len,
			Step = step,
			FrameCount = frames,
			Fps = max_keys > 1 && length > 0.0 ? (float)((max_keys - 1) / length) : ReanimAnimator.REANIM_NATIVE_FPS,
			PosX = new float[cells],
			PosY = new float[cells],
			Rot = new float[cells],
			ScaleX = new float[cells],
			ScaleY = new float[cells],
			Skew = new float[cells],
			ModR = new float[cells],
			ModG = new float[cells],
			ModB = new float[cells],
			ModA = new float[cells],
			TexIndex = new ushort[cells],
		};
		int bytes_per_track = (frames + 7) >> 3;
		result.VisibleBits = new byte[track_count * bytes_per_track];
		bool any_modulate = false;

		for (int t = 0; t < track_count; t++)
		{
			Sprite2D sprite = sprites[t];
			Vector2 init_pos = sprite.Position;
			float init_rot = sprite.Rotation;
			Vector2 init_scale = sprite.Scale;
			float init_skew = sprite.Skew;
			Color init_mod = sprite.SelfModulate;
			bool init_visible = sprite.Visible;
			string init_tex_path = sprite.Texture != null ? sprite.Texture.ResourcePath : "";

			RawTrack pos_row = rows[t * 7 + PropSlot("position")];
			RawTrack rot_row = rows[t * 7 + PropSlot("rotation")];
			RawTrack scl_row = rows[t * 7 + PropSlot("scale")];
			RawTrack skew_row = rows[t * 7 + PropSlot("skew")];
			RawTrack mod_row = rows[t * 7 + PropSlot("self_modulate")];
			RawTrack vis_row = rows[t * 7 + PropSlot("visible")];
			RawTrack tex_row = rows[t * 7 + PropSlot("texture")];

			if (pos_row == null) { missing_tracks += 1; }
			if (rot_row == null) { missing_tracks += 1; }
			if (scl_row == null) { missing_tracks += 1; }
			if (skew_row == null) { missing_tracks += 1; }
			if (mod_row == null) { missing_tracks += 1; }
			if (vis_row == null) { missing_tracks += 1; }
			if (tex_row == null) { missing_tracks += 1; }

			for (int f = 0; f < frames; f++)
			{
				double time = step * f;
				int cell = t * frames + f;
				Vector2 pv = pos_row != null ? EvalVector2(pos_row, time) : init_pos;
				result.PosX[cell] = pv.X;
				result.PosY[cell] = pv.Y;
				result.Rot[cell] = rot_row != null ? EvalFloat(rot_row, time) : init_rot;
				Vector2 sv = scl_row != null ? EvalVector2(scl_row, time) : init_scale;
				result.ScaleX[cell] = sv.X;
				result.ScaleY[cell] = sv.Y;
				result.Skew[cell] = skew_row != null ? EvalFloat(skew_row, time) : init_skew;
				Color mv = mod_row != null ? EvalColor(mod_row, time) : init_mod;
				result.ModR[cell] = mv.R;
				result.ModG[cell] = mv.G;
				result.ModB[cell] = mv.B;
				result.ModA[cell] = mv.A;
				if (mv.R < 0.999f || mv.G < 0.999f || mv.B < 0.999f || mv.A < 0.999f)
				{
					any_modulate = true;
				}

				bool vis = vis_row != null ? EvalBool(vis_row, time) : init_visible;
				if (vis)
				{
					result.VisibleBits[t * bytes_per_track + (f >> 3)] |= (byte)(1 << (f & 7));
				}

				string tex_path = tex_row != null ? EvalTexturePath(tex_row, time, scene_path, anim_name) : init_tex_path;
				if (string.IsNullOrEmpty(tex_path))
				{
					result.TexIndex[cell] = RbanimFile.NoTexture;
				}
				else
				{
					if (!tex_by_path.TryGetValue(tex_path, out int tex_index))
					{
						Texture2D tex = tex_row != null ? EvalTexture(tex_row, time) : sprite.Texture;
						if (tex == null)
						{
							Log.Error($"[rbanim] {scene_path}/{anim_name}：取不到贴图 {tex_path}");
							return null;
						}
						Image image = tex.GetImage();
						if (image == null)
						{
							Log.Error($"[rbanim] {scene_path}/{anim_name}：贴图没有像素数据 {tex_path}");
							return null;
						}
						if (image.IsCompressed())
						{
							image.Decompress();
						}
						if (image.GetFormat() != Image.Format.Rgba8)
						{
							image.Convert(Image.Format.Rgba8);
						}
						tex_index = textures.Count;
						textures.Add(new TexItem
						{
							SourcePath = tex_path,
							Image = image,
							Width = image.GetWidth(),
							Height = image.GetHeight(),
						});
						tex_by_path[tex_path] = tex_index;
					}
					result.TexIndex[cell] = (ushort)tex_index;
				}
			}
		}
		result.HasModulate = any_modulate;
		if (!any_modulate)
		{
			result.ModR = null;
			result.ModG = null;
			result.ModB = null;
			result.ModA = null;
		}
		return result;
	}

	/// <summary>属性名 → 0..6 槽位；未知返回 -1</summary>
	private static int PropSlot(string prop)
	{
		switch (prop)
		{
			case "visible": return 0;
			case "position": return 1;
			case "rotation": return 2;
			case "scale": return 3;
			case "skew": return 4;
			case "texture": return 5;
			case "self_modulate": return 6;
			default: return -1;
		}
	}

	/// <summary>线性插值取轨道值（时间早于首帧取首值，晚于末帧取末值）</summary>
	private static int FindKey(RawTrack row, double time)
	{
		int lo = 0;
		int hi = row.Times.Count - 1;
		if (time <= row.Times[0])
		{
			return 0;
		}
		if (time >= row.Times[hi])
		{
			return hi;
		}
		while (lo + 1 < hi)
		{
			int mid = (lo + hi) >> 1;
			if (row.Times[mid] <= time)
			{
				lo = mid;
			}
			else
			{
				hi = mid;
			}
		}
		return lo;
	}

	private static float EvalFloat(RawTrack row, double time)
	{
		if (row.Times.Count == 1)
		{
			return (float)row.Values[0].AsDouble();
		}
		int k = FindKey(row, time);
		if (k >= row.Times.Count - 1)
		{
			return (float)row.Values[k].AsDouble();
		}
		double t0 = row.Times[k];
		double t1 = row.Times[k + 1];
		float w = t1 > t0 ? (float)((time - t0) / (t1 - t0)) : 0.0f;
		float a = (float)row.Values[k].AsDouble();
		float b = (float)row.Values[k + 1].AsDouble();
		return a + (b - a) * w;
	}

	private static Vector2 EvalVector2(RawTrack row, double time)
	{
		if (row.Times.Count == 1)
		{
			return row.Values[0].AsVector2();
		}
		int k = FindKey(row, time);
		if (k >= row.Times.Count - 1)
		{
			return row.Values[k].AsVector2();
		}
		double t0 = row.Times[k];
		double t1 = row.Times[k + 1];
		float w = t1 > t0 ? (float)((time - t0) / (t1 - t0)) : 0.0f;
		Vector2 a = row.Values[k].AsVector2();
		Vector2 b = row.Values[k + 1].AsVector2();
		return new Vector2(a.X + (b.X - a.X) * w, a.Y + (b.Y - a.Y) * w);
	}

	private static Color EvalColor(RawTrack row, double time)
	{
		if (row.Times.Count == 1)
		{
			return row.Values[0].AsColor();
		}
		int k = FindKey(row, time);
		if (k >= row.Times.Count - 1)
		{
			return row.Values[k].AsColor();
		}
		double t0 = row.Times[k];
		double t1 = row.Times[k + 1];
		float w = t1 > t0 ? (float)((time - t0) / (t1 - t0)) : 0.0f;
		Color a = row.Values[k].AsColor();
		Color b = row.Values[k + 1].AsColor();
		return new Color(a.R + (b.R - a.R) * w, a.G + (b.G - a.G) * w, a.B + (b.B - a.B) * w, a.A + (b.A - a.A) * w);
	}

	/// <summary>离散量（visible/texture）：取时间点之前最近的一个关键帧（对齐 key 时间用小容差）</summary>
	private static int FindDiscreteKey(RawTrack row, double time)
	{
		int index = FindKey(row, time + 1e-4);
		return index;
	}

	private static bool EvalBool(RawTrack row, double time)
	{
		if (row.Values.Count == 0)
		{
			return true;
		}
		int k = FindDiscreteKey(row, time);
		if (row.Times[k] > time + 1e-4)
		{
			// 首个关键帧晚于当前时间：沿用 Sprite2D 默认可见
			return true;
		}
		return row.Values[k].AsBool();
	}

	private static Texture2D EvalTexture(RawTrack row, double time)
	{
		if (row.Values.Count == 0)
		{
			return null;
		}
		int k = FindDiscreteKey(row, time);
		if (row.Times[k] > time + 1e-4)
		{
			return null;
		}
		Texture2D tex = row.Values[k].AsGodotObject() as Texture2D;
		return tex;
	}

	private static string EvalTexturePath(RawTrack row, double time, string scene_path, string anim_name)
	{
		if (row.Values.Count == 0)
		{
			return "";
		}
		int k = FindDiscreteKey(row, time);
		if (row.Times[k] > time + 1e-4)
		{
			return "";
		}
		Variant value = row.Values[k];
		if (value.VariantType == Variant.Type.Nil)
		{
			return "";
		}
		GodotObject obj = value.AsGodotObject();
		if (obj == null)
		{
			return "";
		}
		if (obj is not Texture2D tex)
		{
			Log.Error($"[rbanim] {scene_path}/{anim_name}：texture 轨道值不是 Texture2D（{obj.GetType().Name}）");
			return "";
		}
		return tex.ResourcePath;
	}

	/// <summary>
	/// 把一家 reanim 的全部源贴图装进 2 的幂图集：宽高 ≤ 2048，每图四周留 1px 外扩。
	/// 优先挑「面积最小」的单页宽高组合；单页塞不下时按 2048×2048 顺序分页。
	/// 返回每页 Image（页面顺序 = page 下标）。
	/// </summary>
	private static List<Image> PackAtlas(string scene_path, List<TexItem> items)
	{
		if (items.Count == 0)
		{
			// 没有贴图的场景：给一张 1×1 透明页，保持格式统一
			var empty = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
			empty.Fill(new Color(0, 0, 0, 0));
			return new List<Image> { empty };
		}
		var order = new List<TexItem>(items);
		order.Sort((a, b) =>
		{
			int cmp = b.Height.CompareTo(a.Height);
			if (cmp != 0) return cmp;
			cmp = b.Width.CompareTo(a.Width);
			if (cmp != 0) return cmp;
			return string.CompareOrdinal(a.SourcePath, b.SourcePath);
		});

		int max_w = 0;
		foreach (TexItem item in order)
		{
			if (item.Width + AtlasPad * 2 > AtlasMaxSize || item.Height + AtlasPad * 2 > AtlasMaxSize)
			{
				Log.Error($"[rbanim] 贴图超过图集上限 {AtlasMaxSize}：{item.SourcePath}（{item.Width}x{item.Height}）");
				return null;
			}
			max_w = Math.Max(max_w, item.Width + AtlasPad * 2);
		}

		// 候选：单页（2 的幂宽，高度封顶 2048），按面积最小选
		int best_width = 0;
		int best_height = 0;
		int best_used = 0;
		var best_places = (List<(TexItem Item, int X, int Y)>)null;
		for (int width = NextPow2(max_w); width <= AtlasMaxSize; width <<= 1)
		{
			if (TryShelfPack(order, width, AtlasMaxSize, out int used, out var places))
			{
				int height = NextPow2(used);
				long area = (long)width * height;
				if (best_places == null || area < (long)best_width * best_height || (area == (long)best_width * best_height && width < best_width))
				{
					best_width = width;
					best_height = height;
					best_used = used;
					best_places = places;
				}
			}
		}
		if (best_places != null)
		{
			var page_items = new List<(TexItem Item, int X, int Y)>(best_places);
			var page = ComposePage(best_width, best_height, page_items);
			if (page == null)
			{
				return null;
			}
			return new List<Image> { page };
		}

		// 单页放不下：按 2048×2048 多页顺序装
		var pages = new List<Image>();
		var remaining = new List<TexItem>(order);
		int page_index = 0;
		while (remaining.Count > 0)
		{
			if (!TryShelfPack(remaining, AtlasMaxSize, AtlasMaxSize, out int used, out var places) || places.Count == 0)
			{
				Log.Error($"[rbanim] 无法把贴图装进 {AtlasMaxSize} 页：{scene_path}");
				return null;
			}
			var page_items = new List<(TexItem Item, int X, int Y)>(places);
			Image page = ComposePage(AtlasMaxSize, AtlasMaxSize, page_items);
			if (page == null)
			{
				return null;
			}
			pages.Add(page);
			var placed = new HashSet<TexItem>();
			foreach (var place in places)
			{
				placed.Add(place.Item);
				place.Item.Page = page_index;
				place.Item.X = place.X + AtlasPad;
				place.Item.Y = place.Y + AtlasPad;
			}
			remaining.RemoveAll(item => placed.Contains(item));
			page_index += 1;
		}
		return pages;
	}

	/// <summary>货架式打包：所有矩形已按高度降序；失败（某图放不下）返回 false</summary>
	private static bool TryShelfPack(List<TexItem> items, int width, int height_limit, out int used_height, out List<(TexItem Item, int X, int Y)> places)
	{
		places = new List<(TexItem Item, int X, int Y)>();
		int x = 0;
		int y = 0;
		int row_h = 0;
		foreach (TexItem item in items)
		{
			int pw = item.Width + AtlasPad * 2;
			int ph = item.Height + AtlasPad * 2;
			if (pw > width || ph > height_limit)
			{
				used_height = 0;
				return false;
			}
			if (x + pw > width)
			{
				x = 0;
				y += row_h;
				row_h = 0;
			}
			if (y + ph > height_limit)
			{
				used_height = 0;
				return false;
			}
			places.Add((item, x, y));
			x += pw;
			if (ph > row_h)
			{
				row_h = ph;
			}
		}
		used_height = y + row_h;
		return true;
	}

	/// <summary>把一页的贴图贴进图集并外扩 1px 边；同时写回每张贴图的 page/x/y（指向内区）</summary>
	private static Image ComposePage(int width, int height, List<(TexItem Item, int X, int Y)> places)
	{
		Image atlas = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
		atlas.Fill(new Color(0, 0, 0, 0));
		foreach (var place in places)
		{
			TexItem item = place.Item;
			atlas.BlitRect(item.Image, new Rect2I(0, 0, item.Width, item.Height), new Vector2I(place.X + AtlasPad, place.Y + AtlasPad));
		}
		// 外扩：把内区最外一圈像素复制到四周 1px 边，线性采样时不会漏进相邻贴图
		foreach (var place in places)
		{
			TexItem item = place.Item;
			int ix = place.X + AtlasPad;
			int iy = place.Y + AtlasPad;
			int w = item.Width;
			int h = item.Height;
			if (w <= 0 || h <= 0)
			{
				continue;
			}
			Image top = atlas.GetRegion(new Rect2I(ix, iy, w, 1));
			atlas.BlitRect(top, new Rect2I(0, 0, w, 1), new Vector2I(ix, iy - 1));
			Image bottom = atlas.GetRegion(new Rect2I(ix, iy + h - 1, w, 1));
			atlas.BlitRect(bottom, new Rect2I(0, 0, w, 1), new Vector2I(ix, iy + h));
			Image left = atlas.GetRegion(new Rect2I(ix, iy, 1, h));
			atlas.BlitRect(left, new Rect2I(0, 0, 1, h), new Vector2I(ix - 1, iy));
			Image right = atlas.GetRegion(new Rect2I(ix + w - 1, iy, 1, h));
			atlas.BlitRect(right, new Rect2I(0, 0, 1, h), new Vector2I(ix + w, iy));
			// 四角
			Color c00 = atlas.GetPixel(ix, iy);
			Color c10 = atlas.GetPixel(ix + w - 1, iy);
			Color c01 = atlas.GetPixel(ix, iy + h - 1);
			Color c11 = atlas.GetPixel(ix + w - 1, iy + h - 1);
			atlas.SetPixel(ix - 1, iy - 1, c00);
			atlas.SetPixel(ix + w, iy - 1, c10);
			atlas.SetPixel(ix - 1, iy + h, c01);
			atlas.SetPixel(ix + w, iy + h, c11);
		}
		// 记录最终位置（内区起点）
		for (int i = 0; i < places.Count; i++)
		{
			var place = places[i];
			place.Item.X = place.X + AtlasPad;
			place.Item.Y = place.Y + AtlasPad;
		}
		return atlas;
	}

	private static int NextPow2(int value)
	{
		int result = 1;
		while (result < value)
		{
			result <<= 1;
		}
		return result;
	}

	private static byte[] Serialize(List<Sprite2D> sprites, List<TexItem> textures, List<Image> pages, List<BakedAnim> animations)
	{
		using var stream = new MemoryStream();
		using var writer = new BinaryWriter(stream, Encoding.UTF8);
		writer.Write(new byte[] { (byte)'R', (byte)'B', (byte)'A', (byte)'N' });
		writer.Write(RbanimFile.Version);
		writer.Write((ushort)sprites.Count);
		writer.Write((ushort)animations.Count);
		writer.Write((ushort)textures.Count);
		writer.Write((ushort)pages.Count);
		writer.Write((uint)0);
		foreach (Image page in pages)
		{
			writer.Write((ushort)page.GetWidth());
			writer.Write((ushort)page.GetHeight());
		}
		foreach (Sprite2D sprite in sprites)
		{
			WriteString(writer, sprite.Name.ToString());
			writer.Write((ushort)0);
		}
		foreach (TexItem item in textures)
		{
			WriteString(writer, item.SourcePath);
			writer.Write((ushort)item.Page);
			writer.Write((ushort)item.X);
			writer.Write((ushort)item.Y);
			writer.Write((ushort)item.Width);
			writer.Write((ushort)item.Height);
		}
		foreach (BakedAnim anim in animations)
		{
			WriteString(writer, anim.Name);
			writer.Write(anim.Length);
			writer.Write(anim.Step);
			writer.Write(anim.Fps);
			writer.Write((ushort)anim.FrameCount);
			writer.Write((ushort)(anim.HasModulate ? RbanimFile.HeaderFlagsModulate : 0));
			WriteFloats(writer, anim.PosX);
			WriteFloats(writer, anim.PosY);
			WriteFloats(writer, anim.Rot);
			WriteFloats(writer, anim.ScaleX);
			WriteFloats(writer, anim.ScaleY);
			WriteFloats(writer, anim.Skew);
			if (anim.HasModulate)
			{
				WriteFloats(writer, anim.ModR);
				WriteFloats(writer, anim.ModG);
				WriteFloats(writer, anim.ModB);
				WriteFloats(writer, anim.ModA);
			}
			foreach (ushort tex_index in anim.TexIndex)
			{
				writer.Write(tex_index);
			}
			writer.Write(anim.VisibleBits);
		}
		writer.Flush();
		return stream.ToArray();
	}

	private static void WriteString(BinaryWriter writer, string value)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(value);
		if (bytes.Length > ushort.MaxValue)
		{
			throw new InvalidDataException($"字符串超过 u16 上限：{value.Length} 字节");
		}
		writer.Write((ushort)bytes.Length);
		writer.Write(bytes);
	}

	private static void WriteFloats(BinaryWriter writer, float[] values)
	{
		foreach (float value in values)
		{
			writer.Write(value);
		}
	}

	private static List<string> Collect(string root, string ext)
	{
		var found = new List<string>();
		Walk(root, ext, found);
		found.Sort(StringComparer.Ordinal);
		return found;
	}

	private static void Walk(string dir_path, string ext, List<string> found)
	{
		using DirAccess dir = DirAccess.Open(dir_path);
		if (dir == null)
		{
			Log.Error($"[rbanim] 打不开目录 {dir_path}");
			return;
		}
		dir.ListDirBegin();
		for (string name = dir.GetNext(); !string.IsNullOrEmpty(name); name = dir.GetNext())
		{
			if (name == "." || name == "..")
			{
				continue;
			}
			string full = dir_path.PathJoin(name);
			if (dir.CurrentIsDir())
			{
				Walk(full, ext, found);
				continue;
			}
			if (name.EndsWith(ext, StringComparison.Ordinal))
			{
				found.Add(full);
			}
		}
		dir.ListDirEnd();
	}
}