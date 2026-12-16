using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pvz;

/// <summary>
/// P1 烘焙校验探针：逐份比对 `assets/reanim/` 源场景 / `.res` 与 `assets/reanim_baked/` 的
/// `.rbanim` + 图集。
///
/// 查五件事：
///   1. 文件齐全、能解析；轨道名 / 顺序 = 场景 `Sprite2D` 树序；动画名单 / 时长 / fps 对得上；
///   2. 抽样时刻（首帧 / 帧内 0.37 / 若干中间帧 / 末帧）直接从源 Animation 的轨道关键帧
///      线性插值（离散量取前一关键帧），和 `.rbanim` 采样结果逐项比（位置 / 旋转 / 缩放 /
///      倾斜 / 可见 / self_modulate / 贴图路径）。不经过 AnimationPlayer：同名兄弟节点会让
///      它的轨道路径解析失败，且它对 rotation/skew 走最短角插值而原版是线性插值；
///   3. 图集每页尺寸 = 头部记录且是 2 的幂、≤ 2048；
///   4. 每张源贴图在图集里的内区像素与源图一致（抽样 9 点），外扩 1px 边等于内区边缘；
///   5. 懒加载场景（TreeOfWisdom）按同目录 `.res` 文件名为动画名核对。
///
/// 跑法：`powershell -ExecutionPolicy Bypass -File test/rbanim_check.ps1`
/// </summary>
public partial class RbanimCheckProbe : Node
{
	private const string SRC_ROOT = "res://assets/reanim";
	private const string DST_ROOT = "res://assets/reanim_baked";

	private int _fail_count;
	private int _scene_count;
	private int _anim_count;
	private int _sample_count;
	private int _texture_count;
	private readonly List<string> _messages = new List<string>();
	private readonly Dictionary<string, int> _fail_kinds = new Dictionary<string, int>(StringComparer.Ordinal);
	private readonly Dictionary<string, Image> _source_images = new Dictionary<string, Image>(StringComparer.Ordinal);

	public override void _Ready()
	{
		var scenes = Collect(SRC_ROOT, ".scn");
		string only = OS.GetEnvironment("RBANIM_CHECK_ONLY");
		foreach (string scene_path in scenes)
		{
			if (!string.IsNullOrEmpty(only) && scene_path.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0)
			{
				continue;
			}
			CheckScene(scene_path);
		}
		Log.Info($"[rbanim-check] scenes={_scene_count} anims={_anim_count} samples={_sample_count} textures={_texture_count} fail={_fail_count}");
		foreach (var pair in _fail_kinds)
		{
			Log.Info($"[rbanim-check] kind={pair.Key} count={pair.Value}");
		}
		foreach (string message in _messages)
		{
			Log.Error($"[rbanim-check] {message}");
		}
		string result = _fail_count == 0 ? "PASS" : "FAIL";
		Log.Info($"result={result}");
		GetTree().Quit(_fail_count == 0 ? 0 : 1);
	}

	private void Fail(string message, string kind = "misc")
	{
		_fail_count += 1;
		int count = _fail_kinds.TryGetValue(kind, out int old) ? old + 1 : 1;
		_fail_kinds[kind] = count;
		if (count <= 6)
		{
			_messages.Add($"[{kind}] {message}");
		}
	}

	private void CheckScene(string scene_path)
	{
		string rel = scene_path.Substring(SRC_ROOT.Length).TrimStart('/');
		string baked_path = DST_ROOT.PathJoin(rel.Substring(0, rel.Length - ".scn".Length) + ".rbanim");
		if (!Godot.FileAccess.FileExists(baked_path))
		{
			Fail($"{rel}: 缺少烘焙产物 {baked_path}");
			return;
		}
		RbanimFile baked;
		try
		{
			baked = RbanimFile.Load(baked_path);
		}
		catch (Exception ex)
		{
			Fail($"{rel}: 解析 rbanim 失败：{ex.Message}");
			return;
		}

		var packed = ResourceLoader.Load<PackedScene>(scene_path);
		if (packed == null)
		{
			Fail($"{rel}: 读不到源场景");
			return;
		}
		Node root = packed.Instantiate();
		try
		{
			_scene_count += 1;
			var sprites = new List<Sprite2D>();
			var players = new List<AnimationPlayer>();
			CollectNodes(root, sprites, players);

			// 1) 轨道表
			if (baked.TrackNames.Count != sprites.Count)
			{
				Fail($"{rel}: 轨道数不一致 baked={baked.TrackNames.Count} scene={sprites.Count}");
			}
			else
			{
				for (int i = 0; i < sprites.Count; i++)
				{
					string name = sprites[i].Name.ToString();
					if (baked.TrackNames[i] != name)
					{
						Fail($"{rel}: 轨道 {i} 名不一致 baked={baked.TrackNames[i]} scene={name}");
					}
				}
			}

			// 2) 动画集合
			var refs = CollectReferenceAnimations(scene_path, players);
			if (refs.Count != baked.Animations.Count)
			{
				Fail($"{rel}: 动画数量不一致 baked={baked.Animations.Count} ref={refs.Count}");
			}
			var baked_by_name = baked.Animations.ToDictionary(a => a.Name, a => a, StringComparer.Ordinal);
			foreach (var reference in refs)
			{
				if (!baked_by_name.TryGetValue(reference.Name, out RbanimFile.Animation baked_anim))
				{
					Fail($"{rel}: 缺少动画 {reference.Name}");
					continue;
				}
				CheckAnimation(rel, baked, baked_anim, reference, sprites);
			}

			// 3) 图集
			CheckAtlas(rel, baked_path, baked);
		}
		finally
		{
			root.Free();
		}
	}

	private sealed class ReferenceAnim
	{
		public string Name;
		public Animation Anim;
	}

	private sealed class RefTrack
	{
		public double[] Times;
		public Variant[] Values;
	}

	private List<ReferenceAnim> CollectReferenceAnimations(string scene_path, List<AnimationPlayer> players)
	{
		var refs = new List<ReferenceAnim>();
		bool has_named = false;
		foreach (AnimationPlayer player in players)
		{
			foreach (StringName anim_name in player.GetAnimationList())
			{
				if (anim_name.ToString() != "ALL_ANIMS")
				{
					has_named = true;
				}
			}
		}
		foreach (AnimationPlayer player in players)
		{
			foreach (StringName anim_name in player.GetAnimationList())
			{
				string name = anim_name.ToString();
				if (name == "ALL_ANIMS" && has_named)
				{
					continue;
				}
				Animation anim = player.GetAnimation(anim_name);
				if (anim != null)
				{
					refs.Add(new ReferenceAnim { Name = name, Anim = anim });
				}
			}
		}
		if (!has_named)
		{
			// 懒加载场景（TreeOfWisdom）：同目录 .res，文件名即动画名
			if (refs.Count == 0)
			{
				string dir = scene_path.GetBaseDir();
				foreach (string res_path in Collect(dir, ".res"))
				{
					Resource res = ResourceLoader.Load(res_path);
					if (res is not Animation lazy_anim)
					{
						continue;
					}
					string name = res_path.GetFile().GetBaseName();
					refs.Add(new ReferenceAnim { Name = name, Anim = lazy_anim });
				}
			}
		}
		refs.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
		return refs;
	}

	/// <summary>从源 Animation 轨道直接求值，不经过 AnimationPlayer。
	/// 原因：部分源场景存在同名兄弟节点（SplitPea 的 Sprite2D 与 AnimationPlayer 都叫
	/// Anim_SplitPea_blink），AnimationPlayer 解析轨道路径失败但轨道数据本身是对的；另外
	/// AnimationPlayer 对 rotation/skew 走最短角路径插值，与原版 FloatLerp 的线性插值口径不同。</summary>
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

	private static int FindKey(RefTrack row, double time)
	{
		int lo = 0;
		int hi = row.Times.Length - 1;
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

	private static int FindDiscreteKey(RefTrack row, double time)
	{
		return FindKey(row, time + 1e-4);
	}

	private static float EvalFloat(RefTrack row, double time, float def)
	{
		if (row == null || row.Times.Length == 0)
		{
			return def;
		}
		if (row.Times.Length == 1)
		{
			return (float)row.Values[0].AsDouble();
		}
		int k = FindKey(row, time);
		if (k >= row.Times.Length - 1)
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

	private static Vector2 EvalVector2(RefTrack row, double time, Vector2 def)
	{
		if (row == null || row.Times.Length == 0)
		{
			return def;
		}
		if (row.Times.Length == 1)
		{
			return row.Values[0].AsVector2();
		}
		int k = FindKey(row, time);
		if (k >= row.Times.Length - 1)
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

	private static Color EvalColor(RefTrack row, double time, Color def)
	{
		if (row == null || row.Times.Length == 0)
		{
			return def;
		}
		if (row.Times.Length == 1)
		{
			return row.Values[0].AsColor();
		}
		int k = FindKey(row, time);
		if (k >= row.Times.Length - 1)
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

	private static bool EvalBool(RefTrack row, double time, bool def)
	{
		if (row == null || row.Times.Length == 0)
		{
			return def;
		}
		int k = FindDiscreteKey(row, time);
		if (row.Times[k] > time + 1e-4)
		{
			return def;
		}
		return row.Values[k].AsBool();
	}

	private static string EvalTexturePath(RefTrack row, double time, string def)
	{
		if (row == null || row.Times.Length == 0)
		{
			return def;
		}
		int k = FindDiscreteKey(row, time);
		if (row.Times[k] > time + 1e-4)
		{
			return def;
		}
		Variant value = row.Values[k];
		if (value.VariantType == Variant.Type.Nil)
		{
			return "";
		}
		GodotObject obj = value.AsGodotObject();
		if (obj is not Texture2D tex)
		{
			return "";
		}
		return tex.ResourcePath;
	}

	private void CheckAnimation(string rel, RbanimFile baked, RbanimFile.Animation anim, ReferenceAnim reference, List<Sprite2D> sprites)
	{
		_anim_count += 1;
		string label = $"{rel}/{reference.Name}";
		if (Math.Abs(anim.Length - (float)reference.Anim.Length) > 0.001f)
		{
			Fail($"{label}: 时长不一致 baked={anim.Length} ref={(float)reference.Anim.Length}");
		}
		// 与现行 get_native_frame_rate 同口径（全轨道最多关键帧数）
		int max_keys = 0;
		for (int i = 0; i < reference.Anim.GetTrackCount(); i++)
		{
			max_keys = Math.Max(max_keys, reference.Anim.TrackGetKeyCount(i));
		}
		double length = reference.Anim.Length;
		float expect_fps = max_keys > 1 && length > 0.0 ? (float)((max_keys - 1) / length) : ReanimAnimator.REANIM_NATIVE_FPS;
		if (Math.Abs(anim.Fps - expect_fps) > 0.05f)
		{
			Fail($"{label}: fps 不一致 baked={anim.Fps} ref={expect_fps}");
		}

		// 按 (轨道下标, 属性) 收源轨道
		int track_count = sprites.Count;
		var by_name = new Dictionary<string, int>(StringComparer.Ordinal);
		for (int t = 0; t < track_count; t++)
		{
			by_name[sprites[t].Name.ToString()] = t;
		}
		var rows = new RefTrack[track_count * 7];
		for (int i = 0; i < reference.Anim.GetTrackCount(); i++)
		{
			if (reference.Anim.TrackGetType(i) != Animation.TrackType.Value)
			{
				Fail($"{label}: 源轨道 {i} 不是 Value 类型（{reference.Anim.TrackGetType(i)}）");
				continue;
			}
			string path = reference.Anim.TrackGetPath(i).ToString();
			int colon = path.LastIndexOf(':');
			if (colon <= 0)
			{
				continue;
			}
			string node_part = path.Substring(0, colon);
			string prop = path.Substring(colon + 1);
			int slash = node_part.LastIndexOf('/');
			if (slash >= 0)
			{
				node_part = node_part.Substring(slash + 1);
			}
			int prop_slot = PropSlot(prop);
			if (prop_slot < 0)
			{
				continue;
			}
			if (!by_name.TryGetValue(node_part, out int track))
			{
				Fail($"{label}: 轨道指向不存在的 Sprite2D「{node_part}」（{path}）");
				continue;
			}
			int keys = reference.Anim.TrackGetKeyCount(i);
			var row = new RefTrack { Times = new double[keys], Values = new Variant[keys] };
			for (int k = 0; k < keys; k++)
			{
				row.Times[k] = reference.Anim.TrackGetKeyTime(i, k);
				row.Values[k] = reference.Anim.TrackGetKeyValue(i, k);
			}
			int slot = track * 7 + prop_slot;
			if (rows[slot] != null)
			{
				Fail($"{label}: 轨道重复 {path}");
				continue;
			}
			rows[slot] = row;
		}

		// 抽样时刻
		var times = new List<float> { 0.0f };
		int frames = anim.FrameCount;
		if (frames > 1 && anim.Step > 0.0f)
		{
			var ks = new SortedSet<int> { 0, frames / 4, frames / 2, (frames * 3) / 4, frames - 2 };
			foreach (int k in ks)
			{
				if (k >= 0 && k <= frames - 2)
				{
					float t = (k + 0.37f) * anim.Step;
					if (t < anim.Length)
					{
						times.Add(t);
					}
				}
			}
		}
		if (anim.Length > 0.0f && frames > 1)
		{
			times.Add(anim.Length);
		}

		foreach (float t in times)
		{
			_sample_count += 1;
			for (int track = 0; track < track_count; track++)
			{
				Sprite2D sprite = sprites[track];
				string where = $"{label} t={t:F4} track={track}({sprite.Name})";
				Vector2 expect_pos = anim.SamplePosition(track, t);
				Vector2 ref_pos = EvalVector2(rows[track * 7 + 1], t, sprite.Position);
				if (ref_pos.DistanceTo(expect_pos) > 0.05f)
				{
					Fail($"{where}: position ref={ref_pos} baked={expect_pos}", "position");
				}
				float expect_rot = anim.SampleRotation(track, t);
				float ref_rot = EvalFloat(rows[track * 7 + 2], t, sprite.Rotation);
				if (Mathf.Abs(ref_rot - expect_rot) > 0.005f)
				{
					Fail($"{where}: rotation ref={ref_rot} baked={expect_rot}", "rotation");
				}
				Vector2 expect_scale = anim.SampleScale(track, t);
				Vector2 ref_scale = EvalVector2(rows[track * 7 + 3], t, sprite.Scale);
				if (ref_scale.DistanceTo(expect_scale) > 0.005f)
				{
					Fail($"{where}: scale ref={ref_scale} baked={expect_scale}", "scale");
				}
				float expect_skew = anim.SampleSkew(track, t);
				float ref_skew = EvalFloat(rows[track * 7 + 4], t, sprite.Skew);
				if (Mathf.Abs(ref_skew - expect_skew) > 0.005f)
				{
					Fail($"{where}: skew ref={ref_skew} baked={expect_skew}", "skew");
				}
				bool expect_vis = anim.SampleVisible(track, t);
				bool ref_vis = EvalBool(rows[track * 7 + 0], t, sprite.Visible);
				if (ref_vis != expect_vis)
				{
					Fail($"{where}: visible ref={ref_vis} baked={expect_vis}", "visible");
				}
				Color expect_mod = anim.SampleModulate(track, t);
				Color ref_mod = EvalColor(rows[track * 7 + 6], t, sprite.SelfModulate);
				if (Math.Abs(ref_mod.R - expect_mod.R) > 0.01f || Math.Abs(ref_mod.G - expect_mod.G) > 0.01f
						|| Math.Abs(ref_mod.B - expect_mod.B) > 0.01f || Math.Abs(ref_mod.A - expect_mod.A) > 0.01f)
				{
					Fail($"{where}: self_modulate ref={ref_mod} baked={expect_mod}", "modulate");
				}
				int tex_index = anim.SampleTextureIndex(track, t);
				string expect_tex = tex_index == RbanimFile.NoTexture ? "" : baked.Textures[tex_index].SourcePath;
				string init_tex = sprite.Texture != null ? sprite.Texture.ResourcePath : "";
				string ref_tex = EvalTexturePath(rows[track * 7 + 5], t, init_tex);
				if (expect_tex != ref_tex)
				{
					Fail($"{where}: texture ref={(ref_tex == "" ? "null" : ref_tex)} baked={(expect_tex == "" ? "null" : expect_tex)}", "texture");
				}
			}
		}
	}

	private void CheckAtlas(string rel, string baked_path, RbanimFile baked)
	{
		var page_images = new List<Image>();
		string base_path = baked_path.Substring(0, baked_path.Length - ".rbanim".Length);
		for (int p = 0; p < baked.Pages.Count; p++)
		{
			string page_path = $"{base_path}.atlas{p}.png";
			string abs = ProjectSettings.GlobalizePath(page_path);
			Image image = Image.LoadFromFile(abs);
			if (image == null)
			{
				Fail($"{rel}: 读不到图集 {page_path}");
				page_images.Add(null);
				continue;
			}
			page_images.Add(image);
			RbanimFile.Page page = baked.Pages[p];
			if (image.GetWidth() != page.Width || image.GetHeight() != page.Height)
			{
				Fail($"{rel}: 图集 {p} 尺寸不符 file={image.GetWidth()}x{image.GetHeight()} header={page.Width}x{page.Height}");
			}
			if (!IsPow2(page.Width) || !IsPow2(page.Height) || page.Width > 2048 || page.Height > 2048)
			{
				Fail($"{rel}: 图集 {p} 尺寸不合规范 {page.Width}x{page.Height}");
			}
		}
		foreach (RbanimFile.TextureEntry entry in baked.Textures)
		{
			_texture_count += 1;
			if (entry.Page < 0 || entry.Page >= page_images.Count || page_images[entry.Page] == null)
			{
				Fail($"{rel}: 贴图 {entry.SourcePath} 指向无效图集页 {entry.Page}");
				continue;
			}
			Image source = GetSourceImage(entry.SourcePath);
			if (source == null)
			{
				Fail($"{rel}: 读不到源贴图 {entry.SourcePath}");
				continue;
			}
			if (source.GetWidth() != entry.Width || source.GetHeight() != entry.Height)
			{
				Fail($"{rel}: 贴图 {entry.SourcePath} 尺寸不符 src={source.GetWidth()}x{source.GetHeight()} entry={entry.Width}x{entry.Height}");
				continue;
			}
			Image atlas = page_images[entry.Page];
			int x0 = entry.X;
			int y0 = entry.Y;
			int w = entry.Width;
			int h = entry.Height;
			// 内区 9 点抽样（四角 / 四边中点 / 中心）
			int[] xs = { 0, w / 2, w - 1 };
			int[] ys = { 0, h / 2, h - 1 };
			bool pixel_bad = false;
			foreach (int sy in ys)
			{
				foreach (int sx in xs)
				{
					Color ref_c = source.GetPixel(sx, sy);
					Color got_c = atlas.GetPixel(x0 + sx, y0 + sy);
					if (Math.Abs(ref_c.R - got_c.R) > 0.004f || Math.Abs(ref_c.G - got_c.G) > 0.004f
							|| Math.Abs(ref_c.B - got_c.B) > 0.004f || Math.Abs(ref_c.A - got_c.A) > 0.004f)
					{
						pixel_bad = true;
						break;
					}
				}
				if (pixel_bad)
				{
					break;
				}
			}
			if (pixel_bad)
			{
				Fail($"{rel}: 贴图 {entry.SourcePath} 图集内区像素与源图不一致");
				continue;
			}
			// 外扩 1px 边：取内区四角比对
			if (!SameColor(atlas.GetPixel(x0 - 1, y0 - 1), source.GetPixel(0, 0))
					|| !SameColor(atlas.GetPixel(x0 + w, y0 - 1), source.GetPixel(w - 1, 0))
					|| !SameColor(atlas.GetPixel(x0 - 1, y0 + h), source.GetPixel(0, h - 1))
					|| !SameColor(atlas.GetPixel(x0 + w, y0 + h), source.GetPixel(w - 1, h - 1)))
			{
				Fail($"{rel}: 贴图 {entry.SourcePath} 图集 1px 外扩边不一致");
			}
		}
	}

	private Image GetSourceImage(string source_path)
	{
		if (_source_images.TryGetValue(source_path, out Image cached))
		{
			return cached;
		}
		var texture = ResourceLoader.Load<Texture2D>(source_path);
		if (texture == null)
		{
			_source_images[source_path] = null;
			return null;
		}
		Image image = texture.GetImage();
		if (image == null)
		{
			_source_images[source_path] = null;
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
		_source_images[source_path] = image;
		return image;
	}

	private static bool SameColor(Color a, Color b)
	{
		return Math.Abs(a.R - b.R) <= 0.004f && Math.Abs(a.G - b.G) <= 0.004f
				&& Math.Abs(a.B - b.B) <= 0.004f && Math.Abs(a.A - b.A) <= 0.004f;
	}

	private static bool IsPow2(int value)
	{
		return value > 0 && (value & (value - 1)) == 0;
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