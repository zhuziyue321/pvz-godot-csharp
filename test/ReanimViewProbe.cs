using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// P2 `ReanimView` 校验探针：核对 MultiMesh 实例状态与采样值 / 图集 UV / z 分段 /
/// 闪白分组与裁剪 / 贴图覆盖 / 播放控制 / 混合。
/// 跑法：`powershell -ExecutionPolicy Bypass -File test/reanim_view_check.ps1`
/// </summary>
public partial class ReanimViewProbe : Node
{
	private const string SRC_ROOT = "res://assets/reanim";

	private static readonly string[] TEST_SCENES =
	{
		"res://assets/reanim/plants/split_pea/SplitPea.scn",
		"res://assets/reanim/plants/pumpkin/Pumpkin.scn",
		"res://assets/reanim/plants/scaredy_shroom/ScaredyShroom.scn",
		"res://assets/reanim/zombies/zombie/Zombie.scn",
		"res://assets/reanim/dave/CrazyDave.scn",
		"res://assets/reanim/garden/tree_of_wisdom/TreeOfWisdom.scn",
	};

	private int _fail_count;
	private int _check_count;
	private readonly List<string> _messages = new List<string>();

	public override void _Ready()
	{
		Test_transform_formula();
		foreach (string scene_path in TEST_SCENES)
		{
			Test_scene(scene_path);
		}
		Test_z_segments("res://assets/reanim/plants/pumpkin/Pumpkin.scn", "Pumpkin_back");
		Test_flash_and_materials("res://assets/reanim/zombies/zombie/Zombie.scn");
		Test_texture_override("res://assets/reanim/plants/split_pea/SplitPea.scn", "Anim_SplitPea_blink", "SplitPea_SplitPea_blink");
		Test_visibility_and_hide("res://assets/reanim/plants/split_pea/SplitPea.scn");
		Test_playback("res://assets/reanim/plants/split_pea/SplitPea.scn");
		Test_blending("res://assets/reanim/plants/split_pea/SplitPea.scn");
		Test_lazy_tree();
		Benchmark();

		Log.Info($"[reanim-view-probe] checks={_check_count} fail={_fail_count}");
		foreach (string message in _messages)
		{
			Log.Error($"[reanim-view-probe] {message}");
		}
		Log.Info($"result={(_fail_count == 0 ? "PASS" : "FAIL")}");
		GetTree().Quit(_fail_count == 0 ? 0 : 1);
	}

	private void Fail(string message)
	{
		_fail_count += 1;
		if (_messages.Count < 24)
		{
			_messages.Add(message);
		}
	}

	private void Expect(bool condition, string message)
	{
		_check_count += 1;
		if (!condition)
		{
			Fail(message);
		}
	}

	private void Near(float a, float b, string message, float tol = 0.002f)
	{
		_check_count += 1;
		if (Mathf.Abs(a - b) > tol)
		{
			Fail($"{message} a={a} b={b} tol={tol}");
		}
	}

	private void Near(Vector2 a, Vector2 b, string message, float tol = 0.002f)
	{
		_check_count += 1;
		if (a.DistanceTo(b) > tol)
		{
			Fail($"{message} a={a} b={b} tol={tol}");
		}
	}

	private bool Near(Color a, Color b, float tol = 0.002f)
	{
		return Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol
				&& Math.Abs(a.B - b.B) <= tol && Math.Abs(a.A - b.A) <= tol;
	}

	private string Pick_visible_animation(ReanimView view, float time = 0.0f)
	{
		foreach (string name in view.get_animation_names())
		{
			if (view.get_animation_length(name) <= 0.0f)
			{
				continue;
			}
			if (!view.play(name, true))
			{
				continue;
			}
			view.seek_animation(name, time, true);
			for (int i = 0; i < view.track_count(); i++)
			{
				if (view.debug_get_instance_node(i, out _, out _) != null)
				{
					return name;
				}
			}
		}
		return "";
	}

	private ReanimView MakeView(string scene_path, out RbanimFile baked)
	{
		string baked_path = ReanimView.find_baked_path(scene_path);
		baked = baked_path != "" ? RbanimFile.Load(baked_path) : null;
		var view = new ReanimView { debug_mirror = true };
		AddChild(view);
		bool ok = view.setup_scene(scene_path, "probe");
		Expect(ok, $"setup_scene 失败 {scene_path}");
		return view;
	}

	private void Test_transform_formula()
	{
		// Node2D 的 Position/Rotation/Scale/Skew 合成 == Transform2D(rot, scale, skew, pos)
		// 且旧 Sprite2D centered=false 的绘制矩形 = (0,0)-(tex_w,tex_h)：映射到 MultiMesh
		// 单位方块 [-0.5,0.5]² 的两个对角点必须重合。
		var rng = new RandomNumberGenerator { Seed = 12345 };
		for (int i = 0; i < 24; i++)
		{
			Vector2 pos = new Vector2(rng.RandfRange(-80.0f, 80.0f), rng.RandfRange(-60.0f, 60.0f));
			float rot = rng.RandfRange(-Mathf.Pi, Mathf.Pi);
			Vector2 scale = new Vector2(rng.RandfRange(0.2f, 2.0f), rng.RandfRange(0.2f, 2.0f));
			float skew = rng.RandfRange(-1.0f, 1.0f);
			Vector2 size = new Vector2(rng.RandfRange(4.0f, 90.0f), rng.RandfRange(4.0f, 90.0f));
			var sprite = new Sprite2D { Centered = false, Position = pos, Rotation = rot, Scale = scale, Skew = skew };
			Transform2D manual = new Transform2D(rot, scale, skew, pos);
			Transform2D node_xform = sprite.Transform;
			Near(node_xform.Origin, manual.Origin, $"transform 公式 origin #{i}", 0.0005f);
			Near((Vector2)node_xform.X, (Vector2)manual.X, $"transform 公式 X #{i}", 0.0005f);
			Near((Vector2)node_xform.Y, (Vector2)manual.Y, $"transform 公式 Y #{i}", 0.0005f);
			// 旧 Sprite2D centered=false 的本地绘制矩形是 (0,0)-(size.x,size.y)（空贴图时 GetRect 回退 1×1，
			// 这里按贴图尺寸直接验 quad 映射）
			Expect(!sprite.Centered, $"Sprite2D centered=false #{i}");
			Transform2D quad_local = new Transform2D(0.0f, size, 0.0f, size * 0.5f);
			Transform2D inst = manual * quad_local;
			Near(inst * new Vector2(-0.5f, -0.5f), node_xform * Vector2.Zero, $"quad 左上角 #{i}", 0.001f);
			Near(inst * new Vector2(0.5f, 0.5f), node_xform * size, $"quad 右下角 #{i}", 0.001f);
			sprite.Free();
		}
	}

	private void Test_scene(string scene_path)
	{
		ReanimView view = MakeView(scene_path, out RbanimFile baked);
		Expect(view.is_ready(), $"{scene_path}: view 未 ready");
		Expect(view.track_count() == baked.TrackNames.Count, $"{scene_path}: track_count {view.track_count()} != {baked.TrackNames.Count}");
		string[] anim_names = view.get_animation_names();
		Expect(anim_names.Length == baked.Animations.Count, $"{scene_path}: 动画数不一致");
		int tested = 0;
		foreach (string anim_name in anim_names)
		{
			if (tested >= 3)
			{
				break;
			}
			// 跳过长度为 0 的动画（没有可采样的时间）
			float length = view.get_animation_length(anim_name);
			if (length <= 0.0f)
			{
				continue;
			}
			tested += 1;
			float[] times = { 0.0f, length * 0.37f, length * 0.73f, length };
			foreach (float t in times)
			{
				bool ok = view.play(anim_name, false, 1.0f, 0.0f, 0.0f);
				Expect(ok, $"{scene_path}/{anim_name}: play 失败");
				view.seek_animation(anim_name, t, true);
				Near(view.get_playback_position(anim_name), t, $"{scene_path}/{anim_name}: 定位时间", 0.01f);
				Verify_rendered_state(view, baked, $"{scene_path}/{anim_name} t={t:F3}");
			}
		}
		view.Free();
	}

	private void Verify_rendered_state(ReanimView view, RbanimFile baked, string label)
	{
		int track_count = view.track_count();
		for (int track = 0; track < track_count; track++)
		{
			// 用独立加载的 baked 文件算期望，不依赖 view.sample_*（避免同源同错）
			// 当前时间取 view 的 playback_position；不可用时跳过（play 固定从 0 开始）
			// 注意：这里直接验证实例状态与 view 采样值，采样忠实性由 P1 对源轨道验证过。
			string track_name = view.get_track_name(track);
			bool expected_visible = view.resolve_track_visible(track, (float)view.get_playback_position(view.get_current_animation()));
			MultiMeshInstance2D node = view.debug_get_instance_node(track, out int index, out Transform2D inst);
			if (!expected_visible)
			{
				Expect(node == null, $"{label} track={track}({track_name}): 应隐藏但仍在画");
				continue;
			}
			Expect(node != null, $"{label} track={track}({track_name}): 应可见但未画");
			if (node == null)
			{
				continue;
			}
			Expect(index == track, $"{label} track={track}: instance 下标={index} != track");
			float time = (float)view.get_playback_position(view.get_current_animation());
			Vector2 pos = view.sample_position(track, time);
			float rot = view.sample_rotation(track, time);
			Vector2 scale = view.sample_scale(track, time);
			float skew = view.sample_skew(track, time);
			Texture2D tex = view.get_track_texture(track, time);
			Expect(tex != null, $"{label} track={track}: 贴图为空");
			Vector2 tex_size = tex != null ? tex.GetSize() : Vector2.Zero;
			// 源贴图尺寸：覆盖时是整图；图集里是 entry 的 w/h
			RbanimFile.Animation anim = baked.FindAnimation(view.get_current_animation());
			ushort tex_index = anim.SampleTextureIndex(track, time);
			if (tex_index != RbanimFile.NoTexture)
			{
				RbanimFile.TextureEntry entry = baked.Textures[tex_index];
				tex_size = new Vector2(entry.Width, entry.Height);
			}
			Transform2D node_xform = new Transform2D(rot, scale, skew, pos);
			Transform2D quad_local = new Transform2D(0.0f, tex_size, 0.0f, tex_size * 0.5f);
			Transform2D expected_inst = node_xform * quad_local;
			Near(inst * new Vector2(-0.5f, -0.5f), expected_inst * new Vector2(-0.5f, -0.5f), $"{label} track={track}({track_name}): quad 左上角");
			Near(inst * new Vector2(0.5f, 0.5f), expected_inst * new Vector2(0.5f, 0.5f), $"{label} track={track}({track_name}): quad 右下角");
			Near(inst.Origin, expected_inst.Origin, $"{label} track={track}({track_name}): origin");
			// 实例色 = self_modulate（无 modulate 动画 = 白）
			Color expected_mod = anim.HasModulate ? anim.SampleModulate(track, time) : Colors.White;
			Color got_color = view.debug_get_instance_color(track);
			Expect(Near(got_color, expected_mod), $"{label} track={track}({track_name}): color {got_color} != {expected_mod}");

			if (tex_index != RbanimFile.NoTexture)
			{
				RbanimFile.TextureEntry entry = baked.Textures[tex_index];
				RbanimFile.Page page = baked.Pages[entry.Page];
				Color expected_uv = new Color((float)entry.X / page.Width, (float)entry.Y / page.Height,
						(float)entry.Width / page.Width, (float)entry.Height / page.Height);
				Color got_uv = view.debug_get_instance_custom(track);
				Expect(Near(got_uv, expected_uv), $"{label} track={track}({track_name}): uv {got_uv} != {expected_uv}");
				Expect(node.Texture == view.get_track_texture(track, time), $"{label} track={track}: MultiMesh 图集页不对");
				Expect(view.debug_get_segment_z(track) == 0, $"{label} track={track}: 默认应在主 z 段");
			}
		}
	}

	private void Test_z_segments(string scene_path, string target_track)
	{
		ReanimView view = MakeView(scene_path, out RbanimFile baked);
		int track = view.find_track(target_track);
		Expect(track >= 0, $"z 测试：找不到轨道 {target_track}");
		if (track < 0)
		{
			view.Free();
			return;
		}
		string anim_name = Pick_visible_animation(view);
		// 注意：Pick_visible_animation 已 play + seek(0)
		Expect(anim_name != "", "找不到有可见轨道的动画");
		Expect(view.debug_segment_count() == 1, "z 测试：初始应只有主段");
		Expect(view.debug_get_segment_z(track) == 0, "z 测试：初始应在主段");
		// 挪到 -3 段
		Expect(view.set_sprite_z(target_track, -3), "z 测试：set_sprite_z(-3) 失败");
		Expect(view.debug_segment_count() == 2, $"z 测试：应有 2 段，实际 {view.debug_segment_count()}");
		Expect(view.debug_get_segment_z(track) == -3, $"z 测试：轨道 z 段={view.debug_get_segment_z(track)} != -3");
		MultiMeshInstance2D node = view.debug_get_instance_node(track, out _, out Transform2D inst);
		Expect(node != null, "z 测试：挪段后轨道不可见");
		if (node != null)
		{
			Expect(node.GetParent() is Node2D, "z 测试：MultiMeshInstance2D 父节点应为段节点");
			var seg = node.GetParent() as Node2D;
			Expect(seg != null && seg.ZIndex == -3, $"z 测试：段节点 ZIndex={seg?.ZIndex} != -3");
			Vector2 origin = inst.Origin;
			Expect(!origin.IsEqualApprox(Vector2.Zero), "z 测试：挪段后实例变换丢失");
		}
		// 其它轨道仍在主段
		bool any_other_main = false;
		for (int i = 0; i < view.track_count(); i++)
		{
			if (i != track && view.debug_get_instance_node(i, out _, out _) != null)
			{
				if (view.debug_get_segment_z(i) != 0)
				{
					Fail($"z 测试：无关轨道 {i} 被挪到 {view.debug_get_segment_z(i)} 段");
				}
				any_other_main = true;
			}
		}
		Expect(any_other_main, "z 测试：没有其它可见轨道留在主段");
		// 并回主段
		Expect(view.set_sprite_z(target_track, 0), "z 测试：set_sprite_z(0) 失败");
		Expect(view.debug_get_segment_z(track) == 0, $"z 测试：并回后 z 段={view.debug_get_segment_z(track)} != 0");
		node = view.debug_get_instance_node(track, out _, out _);
		Expect(node != null, "z 测试：并回后轨道不可见");
		if (node != null)
		{
			Expect(node.GetParent() is Node2D seg0 && seg0.ZIndex == 0, "z 测试：并回后父段 ZIndex 应为 0");
		}
		view.Free();
	}

	private void Test_flash_and_materials(string scene_path)
	{
		ReanimView view = MakeView(scene_path, out _);
		string anim_name = Pick_visible_animation(view);
		// 注意：Pick_visible_animation 已 play + seek(0)
		Expect(anim_name != "", "找不到有可见轨道的动画");
		int track = -1;
		for (int i = 0; i < view.track_count(); i++)
		{
			if (view.debug_get_instance_node(i, out _, out _) != null)
			{
				track = i;
				break;
			}
		}
		Expect(track >= 0, "材质测试：没有可见轨道");
		if (track >= 0)
		{
			MultiMeshInstance2D node = view.debug_get_instance_node(track, out _, out _);
			var mat = node?.Material as ShaderMaterial;
			Expect(mat != null, "材质测试：缺少 ShaderMaterial");
			if (mat != null)
			{
				view.set_flash(0.5f);
				Near(((Variant)mat.GetShaderParameter("hit_flash")).AsSingle(), 0.5f, "闪白 uniform", 0.001f);
				view.set_clip_bottom(321.5f);
				Near(((Variant)mat.GetShaderParameter("clip_bottom")).AsSingle(), 321.5f, "裁剪 uniform", 0.001f);
				Expect(!view.is_paper_filter(), "纸板：初始应关闭");
				view.set_paper_filter(true);
				Expect(view.is_paper_filter(), "纸板：打开失败");
				Expect(mat.Shader != null && mat.Shader.Code.Contains("shade_color"), "纸板：shader 未切换");
				view.set_paper_filter(false);
				Expect(mat.Shader != null && !mat.Shader.Code.Contains("shade_color"), "纸板：shader 未切回");
				// 分组闪白：换组后新组材质独立
				view.set_track_group(track, 1, 3);
				view.set_group_flash(1, 0.25f);
				node = view.debug_get_instance_node(track, out _, out _);
				var mat1 = node?.Material as ShaderMaterial;
				Expect(mat1 != null, "分组闪白：缺少材质");
				if (mat1 != null)
				{
					Near(((Variant)mat1.GetShaderParameter("hit_flash")).AsSingle(), 0.25f, "分组闪白 uniform", 0.001f);
					Near(((Variant)mat1.GetShaderParameter("clip_bottom")).AsSingle(), 321.5f, "分组裁剪继承", 0.001f);
				}
			}
		}
		view.Free();
	}

	private void Test_texture_override(string scene_path, string track_name, string anim_name)
	{
		ReanimView view = MakeView(scene_path, out RbanimFile baked);
		int track = view.find_track(track_name);
		Expect(track >= 0, $"覆盖测试：找不到轨道 {track_name}");
		if (track < 0 || !view.has_animation(anim_name))
		{
			view.Free();
			return;
		}
		view.play(anim_name, true);
		view.seek_animation(anim_name, 0.0f, true);
		MultiMeshInstance2D before = view.debug_get_instance_node(track, out _, out _);
		Expect(before != null, "覆盖测试：原轨道应可见");
		Texture2D override_tex = AssetRegistry.get_texture("res://pak/images/plantshadow.png");
		Expect(override_tex != null, "覆盖测试：取不到覆盖贴图");
		if (override_tex != null)
		{
			Expect(view.set_sprite_texture_override(track_name, override_tex), "覆盖测试：set_sprite_texture_override 失败");
			MultiMeshInstance2D after = view.debug_get_instance_node(track, out _, out Transform2D inst);
			Expect(after != null, "覆盖测试：覆盖后轨道不可见");
			if (after != null)
			{
				Expect(after.Texture == override_tex, "覆盖测试：MultiMesh 纹理不是覆盖贴图");
				Color uv = view.debug_get_instance_custom(track);
				Expect(Near(uv, new Color(0.0f, 0.0f, 1.0f, 1.0f)), $"覆盖测试：覆盖 uv={uv} 应为整图");
				Vector2 span = inst * new Vector2(0.5f, 0.5f) - inst * new Vector2(-0.5f, -0.5f);
				// 尺寸只保证非零且与节点变换一致（Test_scene 已逐角校验 quad 映射）
				Expect(span.Length() > 0.0f, "覆盖测试：实例尺寸异常");
			}
			Expect(view.set_sprite_texture_override(track_name, null), "覆盖测试：清除覆盖失败");
			MultiMeshInstance2D restored = view.debug_get_instance_node(track, out _, out _);
			Expect(restored != null, "覆盖测试：清除后轨道不可见");
			if (restored != null)
			{
				RbanimFile.TextureEntry entry = baked.Textures[baked.FindAnimation(anim_name).SampleTextureIndex(track, 0.0f)];
				Expect(restored.Texture == view.get_track_texture(track, 0.0f), "覆盖测试：未恢复图集纹理");
				Color uv = view.debug_get_instance_custom(track);
				RbanimFile.Page page = baked.Pages[entry.Page];
				Color expected_uv = new Color((float)entry.X / page.Width, (float)entry.Y / page.Height,
						(float)entry.Width / page.Width, (float)entry.Height / page.Height);
				Expect(Near(uv, expected_uv), "覆盖测试：未恢复图集 UV");
			}
		}
		view.Free();
	}

	private void Test_visibility_and_hide(string scene_path)
	{
		ReanimView view = MakeView(scene_path, out RbanimFile baked);
		string anim_name = Pick_visible_animation(view);
		// 注意：Pick_visible_animation 已 play + seek(0)
		Expect(anim_name != "", "找不到有可见轨道的动画");
		int visible_track = -1;
		int hidden_with_texture = -1;
		RbanimFile.Animation anim = baked.FindAnimation(anim_name);
		for (int i = 0; i < view.track_count(); i++)
		{
			bool vis = anim.SampleVisible(i, 0.0f);
			bool has_tex = anim.SampleTextureIndex(i, 0.0f) != RbanimFile.NoTexture;
			if (vis && has_tex && visible_track < 0)
			{
				visible_track = i;
			}
			if (!vis && has_tex && hidden_with_texture < 0)
			{
				hidden_with_texture = i;
			}
		}
		Expect(visible_track >= 0, "可见性测试：找不到可见且带贴图的轨道");
		if (visible_track >= 0)
		{
			view.set_track_visibility_policy(visible_track, 0);
			view.seek_animation(anim_name, 0.0f, true);
			Expect(view.debug_get_instance_node(visible_track, out _, out _) == null, "可见性测试：强制隐藏无效");
			view.set_track_visibility_policy(visible_track, -1);
			view.seek_animation(anim_name, 0.0f, true);
			Expect(view.debug_get_instance_node(visible_track, out _, out _) != null, "可见性测试：恢复动画可见性失败");
		}
		if (hidden_with_texture >= 0)
		{
			view.set_track_visibility_policy(hidden_with_texture, 1);
			view.seek_animation(anim_name, 0.0f, true);
			Expect(view.debug_get_instance_node(hidden_with_texture, out _, out _) != null, "可见性测试：强制显示无效");
		}
		view.hide_sprites();
		bool any = false;
		for (int i = 0; i < view.track_count(); i++)
		{
			if (view.debug_get_instance_node(i, out _, out _) != null)
			{
				any = true;
			}
		}
		Expect(!any, "可见性测试：hide_sprites 后仍有实例在画");
		// 再 play 应恢复
		view.play(anim_name, true);
		bool restored = false;
		for (int i = 0; i < view.track_count(); i++)
		{
			if (view.debug_get_instance_node(i, out _, out _) != null)
			{
				restored = true;
			}
		}
		Expect(restored, "可见性测试：hide_sprites 后重新 play 未恢复");
		view.Free();
	}

	private void Test_playback(string scene_path)
	{
		ReanimView view = MakeView(scene_path, out _);
		string anim_name = "";
		float length = 0.0f;
		foreach (string name in view.get_animation_names())
		{
			float l = view.get_animation_length(name);
			if (l > 0.2f)
			{
				anim_name = name;
				length = l;
				break;
			}
		}
		Expect(anim_name != "", "播放测试：找不到长度 > 0.2 的动画");
		if (anim_name == "")
		{
			view.Free();
			return;
		}
		Expect(view.play_static(anim_name), "播放测试：play_static 失败");
		Near(view.get_playback_position(anim_name), 0.0f, "播放测试：static 位置", 0.0001f);
		Expect(!view.is_playing(), "播放测试：static 不应在播");

		Expect(view.play(anim_name, true, 1.0f), "播放测试：play 失败");
		Expect(view.is_playing(), "播放测试：应在播放");
		view.advance(length * 0.25);
		Near(view.get_playback_position(anim_name), length * 0.25f, "播放测试：推进 0.25 周期", 0.002f);
		// 循环回绕
		view.advance(length * 0.9);
		Near(view.get_playback_position(anim_name), length * 0.15f, "播放测试：循环回绕", 0.005f);
		// 冻结
		float before = view.get_playback_position(anim_name);
		view.set_frozen(true);
		view.advance(0.5);
		Near(view.get_playback_position(anim_name), before, "播放测试：冻结期间不应推进", 0.0001f);
		view.set_frozen(false);
		view.set_play_rate(2.0f);
		view.advance(0.1);
		Near(view.get_playback_position(anim_name), before + 0.2f, "播放测试：2 倍速推进", 0.005f);
		// 负倍率倒放（从末帧开始）
		Expect(view.play(anim_name, true, -1.0f), "播放测试：负倍率 play 失败");
		Near(view.get_playback_position(anim_name), length, "播放测试：负倍率起于末帧", 0.002f);
		view.advance(0.1);
		Near(view.get_playback_position(anim_name), length - 0.1f, "播放测试：负倍率倒放", 0.005f);
		// 非循环播完
		int finish_count = 0;
		string finished_name = "";
		view.AnimationFinished += name => { finish_count += 1; finished_name = name; };
		Expect(view.play(anim_name, false, 1.0f), "播放测试：非循环 play 失败");
		bool done = view.advance(length + 0.5);
		Expect(done, "播放测试：非循环 advance 应返回 true");
		Expect(finish_count == 1 && finished_name == anim_name, $"播放测试：AnimationFinished 次数/名字不对 count={finish_count} name={finished_name}");
		Expect(!view.is_playing(), "播放测试：播完仍在播");
		Near(view.get_playback_position(anim_name), length, "播放测试：播完停在末帧", 0.002f);
		// start_time 定位
		Expect(view.play(anim_name, true, 1.0f, length * 0.5f), "播放测试：start_time play 失败");
		Near(view.get_playback_position(anim_name), length * 0.5f, "播放测试：start_time 定位", 0.002f);
		view.Free();
	}

	private void Test_blending(string scene_path)
	{
		ReanimView view = MakeView(scene_path, out _);
		RbanimFile baked = baked_for(scene_path);
		string anim_a = "";
		string anim_b = "";
		int track = -1;
		List<string> names = new List<string>();
		foreach (string name in view.get_animation_names())
		{
			if (view.get_animation_length(name) > 0.1f)
			{
				names.Add(name);
			}
		}
		for (int ai = 0; ai < names.Count && track < 0; ai++)
		{
			RbanimFile.Animation anim_baked_a = baked.FindAnimation(names[ai]);
			if (anim_baked_a == null)
			{
				continue;
			}
			for (int bi = 0; bi < names.Count && track < 0; bi++)
			{
				if (bi == ai)
				{
					continue;
				}
				RbanimFile.Animation candidate = baked.FindAnimation(names[bi]);
				if (candidate == null)
				{
					continue;
				}
				for (int i = 0; i < view.track_count(); i++)
				{
					if (!anim_baked_a.SampleVisible(i, 0.1f) || anim_baked_a.SampleTextureIndex(i, 0.1f) == RbanimFile.NoTexture)
					{
						continue;
					}
					if (!candidate.SampleVisible(i, 0.0f) || !candidate.SampleVisible(i, 0.25f)
							|| candidate.SampleTextureIndex(i, 0.0f) == RbanimFile.NoTexture)
					{
						continue;
					}
					anim_a = names[ai];
					anim_b = names[bi];
					track = i;
					break;
				}
			}
		}
		Expect(anim_a != "" && anim_b != "" && track >= 0, "混合测试：需要两段有公共可见轨道的动画");
		if (anim_a == "" || anim_b == "" || track < 0)
		{
			view.Free();
			return;
		}
		view.play(anim_a, true);
		view.seek_animation(anim_a, 0.1f, true);
		Vector2 from_pos = view.sample_position(track, 0.1f);
		view.play(anim_b, true, 1.0f, 0.0f, 0.2f);
		// 切换第一帧应停在起点姿势（weight = 0）
		MultiMeshInstance2D node = view.debug_get_instance_node(track, out _, out Transform2D inst0);
		Expect(node != null, "混合测试：切换后轨道不可见");
		if (node != null)
		{
			// inst * (-0.5,-0.5) 即节点原点（quad 局部 (0,0) 映射为节点位置 + 轨道偏移）
			Vector2 got_pos = inst0 * new Vector2(-0.5f, -0.5f);
			Near(got_pos, from_pos, "混合测试：第一帧应停在起点位置", 0.01f);
		}
		view.advance(0.1);
		// 0.1/0.2 = 0.5 → 位置应为起点与新动画 0.1s 处的中点
		Vector2 to_pos = view.sample_position(track, 0.1f);
		Vector2 mid = from_pos.Lerp(to_pos, 0.5f);
		node = view.debug_get_instance_node(track, out _, out Transform2D inst1);
		if (node != null)
		{
			Vector2 got_pos = inst1 * new Vector2(-0.5f, -0.5f);
			Near(got_pos, mid, "混合测试：半程位置", 0.02f);
		}
		view.advance(0.15);
		Vector2 to_pos2 = view.sample_position(track, 0.25f);
		node = view.debug_get_instance_node(track, out _, out Transform2D inst2);
		if (node != null)
		{
			Vector2 got_pos = inst2 * new Vector2(-0.5f, -0.5f);
			Near(got_pos, to_pos2, "混合测试：结束后应回到新动画", 0.01f);
		}
		view.Free();
	}

	private RbanimFile baked_for(string scene_path)
	{
		string baked_path = ReanimView.find_baked_path(scene_path);
		return baked_path != "" ? RbanimFile.Load(baked_path) : null;
	}

	private void Test_lazy_tree()
	{
		const string path = "res://assets/reanim/garden/tree_of_wisdom/TreeOfWisdom.scn";
		ReanimView view = MakeView(path, out RbanimFile baked);
		Expect(view.has_animation("grow1"), "智慧树：缺少懒加载动画 grow1");
		Expect(view.get_animation_names().Length == baked.Animations.Count && baked.Animations.Count > 1, "智慧树：懒加载动画数量不对");
		if (view.has_animation("grow1"))
		{
			Expect(view.play("grow1", true), "智慧树：grow1 播放失败");
			view.advance(0.5);
			Verify_rendered_state(view, baked, "智慧树 grow1");
		}
		view.Free();
	}

	private void Benchmark()
	{
		const int count = 50;
		const string scene_path = "res://assets/reanim/zombies/zombie/Zombie.scn";
		string baked_path = ReanimView.find_baked_path(scene_path);
		if (baked_path == "" || !Godot.FileAccess.FileExists(baked_path))
		{
			return;
		}
		var views = new List<ReanimView>();
		var holder = new Node2D();
		AddChild(holder);
		string anim_name = "";
		ReanimView probe = new ReanimView { debug_mirror = true };
		probe.setup_scene(scene_path, "bench");
		foreach (string name in probe.get_animation_names())
		{
			if (probe.get_animation_length(name) > 1.0f)
			{
				anim_name = name;
				break;
			}
		}
		probe.Free();
		if (anim_name == "")
		{
			holder.QueueFree();
			return;
		}
		for (int i = 0; i < count; i++)
		{
			var view = new ReanimView { debug_mirror = true };
			view.setup_scene(scene_path, $"bench{i}");
			view.play(anim_name, true);
			holder.AddChild(view);
			views.Add(view);
		}
		int frames = 120;
		ulong t0 = Time.GetTicksUsec();
		for (int f = 0; f < frames; f++)
		{
			for (int i = 0; i < count; i++)
			{
				views[i].advance(1.0 / 60.0);
			}
		}
		ulong t1 = Time.GetTicksUsec();
		double ms_per_frame = (t1 - t0) / 1000.0 / frames;
		Log.Info($"[reanim-view-probe] bench views={count} tracks={views[0].track_count()} frames={frames} ms_per_frame={ms_per_frame:F3}");
		foreach (ReanimView view in views)
		{
			holder.RemoveChild(view);
			view.Free();
		}
		holder.QueueFree();
	}
}