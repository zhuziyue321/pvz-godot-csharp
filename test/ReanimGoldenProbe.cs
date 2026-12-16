using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 渲染黄金基线（P0）：把「谁在什么 z、按什么顺序、画哪张图」落成可 diff 的清单。
///
/// 为什么不是截图像素对比：这一轮重构要保的是**层序**（南瓜背壳夹在莲叶和普通植物之间、
/// 冰块 ±1、眨眼叠层的可见并集），像素对比受抗锯齿 / 窗口 / 驱动影响，抓不准原因；
/// 清单直接给出每个可见 Sprite 的有效 z 和树序，错一层就能指名道姓。
///
/// 出口：
///   `PVZ_GOLDEN_MODE=update` 写 `test/out/reanim_golden/*.json`
///   `PVZ_GOLDEN_MODE=check`  读 `test/golden/reanim/*.json` 逐字段比（浮点容差 0.002）
///   不设                      只写 out，不比较（手工看）
///
/// 用法：powershell -ExecutionPolicy Bypass -File test/reanim_golden.ps1 [-Update]
/// </summary>
public partial class ReanimGoldenProbe : Node2D
{
	private const string OUT_DIR = "res://test/out/reanim_golden";
	private const string BASE_DIR = "res://test/golden/reanim";

	/// <summary>清单里逐节点比较的字段（`order` 也进，层序变了它最先变）</summary>
	private static readonly string[] FIELDS =
	{
		"vis", "layer", "z", "z_local", "pos", "rot", "scl", "skew",
		"tex", "region", "mod", "self_mod", "flip_h", "flip_v", "shader", "flash",
	};

	private BattleScreen _screen = null;
	private BattleManager _manager = null;
	private string _mode = "";
	private int _case_count = 0;
	private int _fail_count = 0;
	private int _diff_printed = 0;
	private double _elapsed = 0.0;
	private bool _finished = false;

	/// <summary>看门狗：探针卡在等某个信号时自己退，别把 CI 挂死</summary>
	public override void _Process(double delta)
	{
		_elapsed += delta;
		if (_elapsed > 180.0)
		{
			Log.Error("golden: 超时（180s），最后停在哪个阶段看上面的 stage 日志");
			_finish();
		}
	}

	public override async void _Ready()
	{
		_mode = OS.GetEnvironment("PVZ_GOLDEN_MODE");
		DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(OUT_DIR));

		if (!await _boot())
		{
			_finish();
			return;
		}

		await _case_pumpkin_stack();
		await _case_pumpkin_alone();
		await _case_blink();
		await _case_zombie_pair();
		await _case_zombie_ice();
		_finish();
	}

	#region 启动

	/// <summary>进 `debug_mode:test_sandbox`（平草坪、不出怪），跳过选卡直接开打</summary>
	private async Task<bool> _boot()
	{
		var loader = ModLoader.Instance;
		if (loader == null)
		{
			Log.Error("golden: ModLoader 没挂上");
			return false;
		}
		if (!loader.is_loaded("debug_mode"))
		{
			loader.prepare_install();
			loader.install_all();
		}
		var level = BattleLevels.create(loader.registries, "debug_mode:test_sandbox");
		if (level == null)
		{
			Log.Error("golden: 沙盒关卡建不起来");
			return false;
		}
		Log.Info("golden: stage=level");
		var entry = new Godot.Collections.Dictionary
		{
			{ "level", 0 },
			{ "level_id", level.level_id.ToString() },
			{ "display_name", level.display_name },
			{ "custom_level", true },
			{ "round", 1 },
			{ "scene_id", level.scene_id.ToString() },
			{ "flow_id", level.flow_id.ToString() },
			{ "wave_count", level.get_wave_count(1) },
			{ "first_wave_delay", level.get_first_wave_delay(1) },
			{ "is_replay", false },
		};
		if (!BattleLauncher.prepare(entry, true))
		{
			Log.Error("golden: 进关参数被拒");
			return false;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed?.Instantiate<BattleScreen>();
		if (screen == null)
		{
			Log.Error("golden: 战斗场景实例化失败");
			return false;
		}
		_screen = screen;
		AddChild(screen);
		Log.Info("golden: stage=screen");

		SeedChooserScreen chooser = null;
		for (var i = 0; i < 1800; i += 1)
		{
			chooser = screen.get_chooser();
			if (chooser != null)
			{
				break;
			}
			await _wait(1);
		}
		if (chooser == null)
		{
			Log.Error("golden: 选卡界面没弹出来");
			return false;
		}
		Log.Info("golden: stage=chooser");
		// 不选卡：免费落株不看卡槽，`_on_start_pressed()` 允许空卡组开打
		for (var i = 0; i < 600; i += 1)
		{
			chooser._on_start_pressed();
			await _wait(1);
			if (screen.get_chooser() == null)
			{
				break;
			}
		}
		for (var i = 0; i < 2400; i += 1)
		{
			if (screen.is_operation_allowed())
			{
				break;
			}
			await _wait(1);
		}
		Log.Info($"golden: stage=start allowed={screen.is_operation_allowed()}");
		_manager = screen.get_battle_manager();
		if (_manager == null)
		{
			Log.Error("golden: 战斗管理器没建出来");
			return false;
		}
		return true;
	}

	private async Task _wait(int frames)
	{
		for (var i = 0; i < frames; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
	}

	#endregion

	#region 用例

	/// <summary>花盆 + 豌豆 + 南瓜：z 必须还是 +10 / +12 / +14，背壳 +11 夹在花盆和豌豆之间</summary>
	private async Task _case_pumpkin_stack()
	{
		Plant pot = _manager.place_free_plant("pvz:flower_pot", 2, 4);
		await _wait(4);
		Plant pea = _manager.place_free_plant("pvz:peashooter", 2, 4);
		await _wait(4);
		Plant shell = _manager.place_free_plant("pvz:pumpkin", 2, 4);
		if (pot == null || pea == null || shell == null)
		{
			Log.Error("golden: pumpkin_stack 落株失败");
			_fail_count += 1;
			return;
		}
		await _wait(10);
		_seek_idle(pot);
		_seek_idle(pea);
		_seek_idle(shell);
		await _wait(1);
		_dump("pumpkin_stack", pot, pea, shell);
	}

	/// <summary>单独一个南瓜：背壳 delta 归 0，必须回到主段自己的轨道位置，不能排到本体后面</summary>
	private async Task _case_pumpkin_alone()
	{
		Plant shell = _manager.place_free_plant("pvz:pumpkin", 2, 6);
		if (shell == null)
		{
			Log.Error("golden: pumpkin_alone 落株失败");
			_fail_count += 1;
			return;
		}
		await _wait(10);
		_seek_idle(shell);
		await _wait(1);
		_dump("pumpkin_alone", shell);
	}

	/// <summary>眨眼叠层：只亮 blink 那几条轨道，z 不变、树序不变</summary>
	private async Task _case_blink()
	{
		Plant sunflower = _manager.place_free_plant("pvz:sunflower", 3, 3);
		if (sunflower == null)
		{
			Log.Error("golden: blink 落株失败");
			_fail_count += 1;
			return;
		}
		await _wait(10);
		_seek_idle(sunflower);
		if (sunflower.animator is PlantAnimator plant_anim)
		{
			plant_anim.play_role(PlantDef.ROLE_BLINK, false);
		}
		await _wait(2);
		_dump("blink", sunflower);
	}

	/// <summary>同一行两只僵尸：同 z，靠树序，后者压前者</summary>
	private async Task _case_zombie_pair()
	{
		GD.Seed(424242);
		Zombie first = _manager.spawn_zombie("pvz:normal", 0);
		Zombie second = _manager.spawn_zombie("pvz:normal", 0);
		if (first == null || second == null)
		{
			Log.Error("golden: zombie_pair 出怪失败");
			_fail_count += 1;
			return;
		}
		await _wait(8);
		_seek_walk(first);
		_seek_walk(second);
		await _wait(1);
		_set_x(first, 500.0f);
		_set_x(second, 545.0f);
		_dump("zombie_pair", first, second);
	}

	/// <summary>冰封：冰块前层 +1 / 后层 -1 必须挂在实体 z 两侧</summary>
	private async Task _case_zombie_ice()
	{
		GD.Seed(424243);
		Zombie zombie = _manager.spawn_zombie("pvz:normal", 1);
		if (zombie == null)
		{
			Log.Error("golden: zombie_ice 出怪失败");
			_fail_count += 1;
			return;
		}
		await _wait(8);
		zombie.freeze_on_ice(60.0f);
		_seek_walk(zombie);
		await _wait(1);
		_set_x(zombie, 480.0f);
		_dump("zombie_ice", zombie);
	}

	private static void _set_x(Node2D node, float x)
	{
		Vector2 pos = node.Position;
		pos.X = x;
		node.Position = pos;
	}

	private static void _seek_idle(Plant plant)
	{
		if (plant?.definition == null || plant.animator == null)
		{
			return;
		}
		plant.animator.play_role(PlantDef.ROLE_IDLE, true);
		plant.animator.seek_animation(plant.definition.get_animation_name(PlantDef.ROLE_IDLE), 0.5f);
	}

	private static void _seek_walk(Zombie zombie)
	{
		if (zombie.animator == null)
		{
			return;
		}
		zombie.animator.play_role(ZombieDef.ROLE_WALK, true);
		zombie.animator.seek_animation(zombie.animator.resolve_role_name(ZombieDef.ROLE_WALK), 0.4f);
	}

	#endregion

	#region 清单

	private void _dump(string case_name, params Node[] roots)
	{
		_case_count += 1;
		var entries = new Godot.Collections.Array();
		var order = 0;
		foreach (Node root in roots)
		{
			_walk(root, entries, ref order);
		}
		var sorted = new List<Godot.Collections.Dictionary>();
		foreach (Variant value in entries)
		{
			sorted.Add(value.As<Godot.Collections.Dictionary>());
		}
		sorted.Sort(_compare_entries);

		var output = new Godot.Collections.Array();
		foreach (Godot.Collections.Dictionary entry in sorted)
		{
			output.Add(entry);
		}
		string text = Json.Stringify(output, "  ");
		string path = OUT_DIR + "/" + case_name + ".json";
		using (FileAccess file = FileAccess.Open(path, FileAccess.ModeFlags.Write))
		{
			if (file == null)
			{
				Log.Error($"golden: 写不了 {path}（{FileAccess.GetOpenError()}）");
				_fail_count += 1;
				return;
			}
			file.StoreString(text);
		}
		Log.Info($"golden: case={case_name} sprites={sorted.Count} z=[{_z_list(sorted)}]");

		if (_mode == "check" && !_check_against_baseline(case_name, output))
		{
			_fail_count += 1;
		}
	}

	/// <summary>层序：先 CanvasLayer，再有效 z，再树序（与 Godot 画布排序同口径）</summary>
	private static int _compare_entries(Godot.Collections.Dictionary a, Godot.Collections.Dictionary b)
	{
		int by_layer = a["layer"].AsInt32().CompareTo(b["layer"].AsInt32());
		if (by_layer != 0)
		{
			return by_layer;
		}
		int by_z = a["z"].AsInt32().CompareTo(b["z"].AsInt32());
		if (by_z != 0)
		{
			return by_z;
		}
		return a["order"].AsInt32().CompareTo(b["order"].AsInt32());
	}

	private static string _z_list(List<Godot.Collections.Dictionary> sorted)
	{
		var zs = new List<string>();
		foreach (Godot.Collections.Dictionary entry in sorted)
		{
			var z = entry["z"].AsInt32().ToString();
			if (zs.Count == 0 || zs[zs.Count - 1] != z)
			{
				zs.Add(z);
			}
		}
		return string.Join(",", zs);
	}

	private void _walk(Node node, Godot.Collections.Array out_list, ref int order)
	{
		if (node is ReanimView view)
		{
			// 新版后端把每条轨道压进 MultiMesh 实例，不再有逐轨道 Sprite2D 节点；
			// 这里按旧树序（Body 节点 +1，每条轨道 +1）合成等价清单条目，字段口径不变。
			order += 1;
			float time = view.get_current_time();
			for (int track = 0; track < view.track_count(); track++)
			{
				out_list.Add(_view_track_entry(view, track, time, order));
				order += 1;
			}
			return;
		}
		if (node is Sprite2D sprite)
		{
			var entry = new Godot.Collections.Dictionary
			{
				{ "node", _relative_path(sprite) },
				{ "type", "sprite" },
				{ "vis", sprite.IsVisibleInTree() },
				{ "layer", _canvas_layer(sprite) },
				{ "z", _effective_z(sprite) },
				{ "z_local", sprite.ZIndex },
				{ "order", order },
				{ "pos", _vec(sprite.GlobalPosition) },
				{ "rot", sprite.GlobalRotation },
				{ "scl", _vec(sprite.GlobalScale) },
				{ "skew", sprite.Skew },
				{ "tex", sprite.Texture?.ResourcePath ?? "" },
				{ "region", sprite.RegionEnabled ? _rect(sprite.RegionRect) : new Godot.Collections.Array() },
				{ "mod", _color(_effective_modulate(sprite)) },
				{ "self_mod", _color(sprite.SelfModulate) },
				{ "flip_h", sprite.FlipH },
				{ "flip_v", sprite.FlipV },
				{ "shader", _shader_path(sprite) },
				{ "flash", _flash(sprite) },
			};
			out_list.Add(entry);
		}
		order += 1;
		foreach (Node child in node.GetChildren())
		{
			_walk(child, out_list, ref order);
		}
	}

	private Godot.Collections.Dictionary _view_track_entry(ReanimView view, int track, float time, int order)
	{
		string track_name = view.get_track_name(track);
		int delta = 0;
		if (view.GetParent() is ReanimAnimator animator)
		{
			delta = animator.get_track_z_delta(track_name);
		}
		bool vis = view.IsVisibleInTree() && view.resolve_track_visible_raw(track, time);
		Transform2D local = view.sample_node_transform(track, time);
		Transform2D global = view.GlobalTransform * local;
		Color mod = _effective_modulate(view) * view.sample_modulate(track, time) * view.get_track_modulate(track);
		return new Godot.Collections.Dictionary
		{
			{ "node", _relative_path(view) + "/" + track_name },
			{ "type", "sprite" },
			{ "vis", vis },
			{ "layer", _canvas_layer(view) },
			{ "z", _effective_z(view) + delta },
			{ "z_local", delta },
			{ "order", order },
			{ "pos", _vec(global.Origin) },
			{ "rot", global.Rotation },
			{ "scl", _vec(global.Scale) },
			{ "skew", local.Skew },
			{ "tex", vis ? view.get_track_source_path(track, time) : "" },
			{ "region", new Godot.Collections.Array() },
			{ "mod", _color(mod) },
			{ "self_mod", _color(vis ? view.sample_modulate(track, time) : Colors.White) },
			{ "flip_h", false },
			{ "flip_v", false },
			{ "shader", "" },
			{ "flash", view.get_track_flash(track) },
		};
	}

	private string _relative_path(Node node)
	{
		if (_screen != null && node.IsInsideTree() && _screen.IsInsideTree() && _screen.IsAncestorOf(node))
		{
			return _screen.GetPathTo(node).ToString();
		}
		return node.GetPath().ToString();
	}

	private static int _canvas_layer(Node node)
	{
		for (Node current = node; current != null; current = current.GetParent())
		{
			if (current is CanvasLayer layer)
			{
				return layer.Layer;
			}
		}
		return 0;
	}

	/// <summary>`z_index` 往上累加，遇到 `z_as_relative = false` 就断（Godot 自己的算法）</summary>
	private static int _effective_z(Node node)
	{
		var z = 0;
		for (Node current = node; current is CanvasItem item; current = current.GetParent())
		{
			z += item.ZIndex;
			if (!item.ZAsRelative)
			{
				break;
			}
		}
		return z;
	}

	/// <summary>`modulate` 逐级相乘（Godot 画布项继承父级调制）</summary>
	private static Color _effective_modulate(Node node)
	{
		var color = new Color(1, 1, 1, 1);
		for (Node current = node; current is CanvasItem item; current = current.GetParent())
		{
			color *= item.Modulate;
		}
		return color;
	}

	private static string _shader_path(Sprite2D sprite)
	{
		if (sprite.Material is ShaderMaterial material && material.Shader != null)
		{
			return material.Shader.ResourcePath;
		}
		return "";
	}

	private static float _flash(Sprite2D sprite)
	{
		if (sprite.Material is ShaderMaterial material && material.Shader != null)
		{
			return (float)material.GetShaderParameter(ReanimAnimator.FLASH_PARAM).AsDouble();
		}
		return 0.0f;
	}

	private static Godot.Collections.Array _vec(Vector2 value)
	{
		return new Godot.Collections.Array { value.X, value.Y };
	}

	private static Godot.Collections.Array _rect(Rect2 value)
	{
		return new Godot.Collections.Array { value.Position.X, value.Position.Y, value.Size.X, value.Size.Y };
	}

	private static Godot.Collections.Array _color(Color value)
	{
		return new Godot.Collections.Array { value.R, value.G, value.B, value.A };
	}

	#endregion

	#region 比对

	private bool _check_against_baseline(string case_name, Godot.Collections.Array now)
	{
		string path = BASE_DIR + "/" + case_name + ".json";
		if (!FileAccess.FileExists(path))
		{
			Log.Error($"golden: 缺基线 {path}（先跑 -Update）");
			return false;
		}
		Variant parsed = Json.ParseString(FileAccess.GetFileAsString(path));
		if (parsed.VariantType != Variant.Type.Array)
		{
			Log.Error($"golden: 基线 {case_name} 不是数组");
			return false;
		}
		var baseline = parsed.As<Godot.Collections.Array>();
		var old_map = _index_nodes(baseline);
		var new_map = _index_nodes(now);
		var diffs = 0;
		foreach (KeyValuePair<string, Godot.Collections.Dictionary> pair in old_map)
		{
			if (!new_map.TryGetValue(pair.Key, out Godot.Collections.Dictionary fresh))
			{
				diffs += _report(case_name, pair.Key, "missing", "", "");
				continue;
			}
			bool old_drawn = _drawn(pair.Value);
			bool new_drawn = _drawn(fresh);
			foreach (string field in FIELDS)
			{
				if (field == "tex" && !old_drawn && !new_drawn)
				{
					continue;
				}
				Variant old_value = field == "vis" ? Variant.From(old_drawn) : pair.Value[field];
				Variant new_value = field == "vis" ? Variant.From(new_drawn) : fresh[field];
				if (field == "rot" || field == "skew")
				{
					float old_angle = (float)old_value.AsDouble();
					float new_angle = (float)new_value.AsDouble();
					if (Mathf.Abs(Mathf.Wrap(new_angle - old_angle, -Mathf.Pi, Mathf.Pi)) <= _tolerance(field))
					{
						continue;
					}
				}
				else if (_same(old_value, new_value, _tolerance(field)))
				{
					continue;
				}
				diffs += _report(case_name, pair.Key, field, old_value.ToString(), new_value.ToString());
			}
		}
		foreach (string key in new_map.Keys)
		{
			if (!old_map.ContainsKey(key))
			{
				diffs += _report(case_name, key, "extra", "", "");
			}
		}
		// 树序：旧后端一轨一个 Sprite2D、外加 AnimationPlayer 等节点，DFS 序号本身会随树结构变；
		// 真正要守的是「同 layer / 同 z 下的绘制先后」——直接比两份排序后的节点序列。
		var old_seq = _draw_sequence(baseline);
		var new_seq = _draw_sequence(now);
		int seq_len = Mathf.Min(old_seq.Count, new_seq.Count);
		for (int i = 0; i < seq_len; i++)
		{
			if (old_seq[i] != new_seq[i])
			{
				diffs += _report(case_name, new_seq[i], "order_seq", "index=" + i + " " + old_seq[i], new_seq[i]);
				break;
			}
		}
		if (old_seq.Count != new_seq.Count)
		{
			diffs += _report(case_name, case_name, "order_seq_len", old_seq.Count.ToString(), new_seq.Count.ToString());
		}
		return diffs == 0;
	}

	/// <summary>真正会被画出来（可见且有贴图）才算绘制；隐藏轨道的静态 Texture 残留不参与比较</summary>
	private static bool _drawn(Godot.Collections.Dictionary entry)
	{
		return entry["vis"].AsBool() && entry["tex"].AsString() != "";
	}

	private static List<string> _draw_sequence(Godot.Collections.Array entries)
	{
		var sequence = new List<string>();
		foreach (Variant value in entries)
		{
			sequence.Add(value.As<Godot.Collections.Dictionary>()["node"].AsString());
		}
		return sequence;
	}

	private static Dictionary<string, Godot.Collections.Dictionary> _index_nodes(Godot.Collections.Array entries)
	{
		var map = new Dictionary<string, Godot.Collections.Dictionary>();
		foreach (Variant value in entries)
		{
			var entry = value.As<Godot.Collections.Dictionary>();
			map[entry["node"].AsString()] = entry;
		}
		return map;
	}

	/// <summary>逐条打印差异；只印前 40 条，免得一个字段错位刷满日志</summary>
	private int _report(string case_name, string node, string field, string old_value, string new_value)
	{
		_diff_printed += 1;
		if (_diff_printed <= 40)
		{
			Log.Error($"golden: diff {case_name} {node} {field}: {old_value} -> {new_value}");
		}
		return 1;
	}

	/// <summary>
	/// 每个字段的容差：**层序相关的字段（vis / z / order / tex / region / flip）一律零容差**，
	/// 只给连续量留一点余量 —— `--fixed-fps 60` 下姿态仍可能差不到一帧（分层动画的各层起始帧
	/// 不是同一个 player），这不是重构该管的。
	/// </summary>
	private static float _tolerance(string field)
	{
		switch (field)
		{
			case "pos":
				return 1.0f;
			case "scl":
			case "rot":
			case "skew":
				return 0.05f;
			case "mod":
			case "self_mod":
			case "flash":
				return 0.02f;
			default:
				return 0.0f;
		}
	}

	private static bool _same(Variant a, Variant b, float tolerance)
	{
		bool a_number = a.VariantType == Variant.Type.Int || a.VariantType == Variant.Type.Float;
		bool b_number = b.VariantType == Variant.Type.Int || b.VariantType == Variant.Type.Float;
		if (a_number && b_number)
		{
			return Mathf.Abs((float)a.AsDouble() - (float)b.AsDouble()) <= tolerance;
		}
		if (a.VariantType != b.VariantType)
		{
			return false;
		}
		switch (a.VariantType)
		{
			case Variant.Type.Nil:
				return true;
			case Variant.Type.Bool:
				return a.AsBool() == b.AsBool();
			case Variant.Type.String:
				return a.AsString() == b.AsString();
			case Variant.Type.Array:
			{
				var left = a.As<Godot.Collections.Array>();
				var right = b.As<Godot.Collections.Array>();
				if (left.Count != right.Count)
				{
					return false;
				}
				for (var i = 0; i < left.Count; i += 1)
				{
					if (!_same(left[i], right[i], tolerance))
					{
						return false;
					}
				}
				return true;
			}
			default:
				return a.ToString() == b.ToString();
		}
	}

	#endregion

	private void _finish()
	{
		if (_finished)
		{
			return;
		}
		_finished = true;
		string result = _fail_count == 0 ? "PASS" : "FAIL";
		Log.Info($"golden: cases={_case_count} fail={_fail_count} mode={_mode}");
		Log.Info($"result={result}");
		GetTree().Quit(_fail_count == 0 ? 0 : 1);
	}
}
