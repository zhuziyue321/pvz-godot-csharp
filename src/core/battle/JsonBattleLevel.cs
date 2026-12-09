using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 用一份 JSON（`level.json`）描述的关卡，代替「一关一个 `BattleLevel` 脚本」。
///
/// 文件形状（键都可选，缺省值见下）：
/// <code>
/// {
///   "name": "演示关",                 // display_name 的别名
///   "flow": "normal",                 // normal / pot / izombie（也可写 pvz:normal 这种 id）
///   "scene": "pvz:front_day",         // 省略 pvz: 前缀也行
///   "waves": 10, "first_wave_delay": 18,
///   "starting_sun": 50, "card_slots": 6,
///   "cards": ["pvz:peashooter", ...],
///   "allowed_zombies": ["pvz:normal", ...],
///   "initial_plants": [{"plant": "pvz:peashooter", "cells": [[5, 1]]}],
///   "camera_x": -220, "flag_wave_gap": false,
///   "pot": {"batches": [...], "dialogs": [...], "endless": false},
///   "izombie": {"columns": 4, "cards": [...], "layout": [...], "endless": false},
///   "conveyor": {"cards": [...], "weights": [{"card": ..., "weight": ...}],
///                "initial_cards": [...], "initial_delay": 4, "interval_scale": 1, "music": true}
/// }
/// </code>
///
/// 分工：
///   · 本类只**读参数**，把它们填进 `BattleLevel` 的普通字段（场景 / 波数 / 卡组 / 罐子 / 植物盘）；
///   · 流程编排交给 `flow` 选的**标准流程**（`level_flow` 表的 `pvz:normal` / `pvz:pot` / `pvz:izombie`）；
///   · `run_flow()` 就是把宿主配好的那条标准流程跑起来，参数仍然从本类的字段 / `json_data` 读。
///
/// 登记：`level` 表里一条 `{json: "res://.../level.json", display_name, adventure_level}`。
/// 取用：`BattleLevels.create()` 看到 `json` 键就走本类，不再加载脚本。
///
/// 与脚本关卡的关系：脚本关卡不受影响（`flow` 缺省仍走 `pvz:adventure` 纯战斗段）；
/// JSON 关卡只用于自制 / 模组关卡，不占冒险序号（`adventure_level` 留 0）。
/// </summary>
public partial class JsonBattleLevel : BattleLevel
{
	/// <summary>
	/// `level` 表里指向 JSON 文件的键
	/// </summary>
	public const string FILE_KEY = "json";

	/// <summary>
	/// JSON 文件路径（日志 / 排查用）
	/// </summary>
	public string json_path = "";

	/// <summary>
	/// 原始 JSON（标准流程读可选演出参数用；进关后只读，不要再改）
	/// </summary>
	public GodotDictionary json_data = new GodotDictionary();

	/// <summary>
	/// 读一份 JSON 关卡；文件不存在 / 不是 JSON 对象返回 null（已打日志）
	/// </summary>
	public static JsonBattleLevel load(string path)
	{
		if (string.IsNullOrEmpty(path) || !FileAccess.FileExists(path))
		{
			Log.Error(string.Format("JSON 关卡：文件不存在（{0}）", path ?? ""));
			return null;
		}
		var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
		if (file == null)
		{
			Log.Error(string.Format("JSON 关卡：文件打不开（{0}，错误 {1}）", path, FileAccess.GetOpenError()));
			return null;
		}
		var text = file.GetAsText();
		file.Close();
		var parsed = Json.ParseString(text);
		if (parsed.VariantType != Variant.Type.Dictionary)
		{
			Log.Error(string.Format("JSON 关卡：{0} 不是 JSON 对象", path));
			return null;
		}
		var level = from_dictionary(parsed.AsGodotDictionary(), path);
		if (level == null)
			return null;
		if (string.IsNullOrEmpty(level.display_name))
			level.display_name = _file_base_name(path);
		return level;
	}

	/// <summary>
	/// 从一份已经解析好的字典造关卡（测试 / 模组现拼配置用）
	/// </summary>
	public static JsonBattleLevel from_dictionary(GodotDictionary data, string source = "")
	{
		if (data == null || data.Count == 0)
		{
			Log.Error("JSON 关卡：配置为空");
			return null;
		}
		var level = new JsonBattleLevel
		{
			json_path = source,
			json_data = data.Duplicate(true),
		};
		level.apply(level.json_data);
		return level;
	}

	/// <summary>
	/// 整场交给 `flow` 选中的标准流程（宿主已在 `configure_flow()` 里把实例配进来）
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		var standard = get_flow_instance() as StandardBattleFlow;
		if (standard == null)
		{
			Log.Error(string.Format("JSON 关卡({0})：流程 {1} 不是标准流程（要有 run_level），本关无法开打",
				json_path, flow_id.ToString()));
			return;
		}
		await standard.run_level(this, host);
	}

	/// <summary>
	/// 标准流程读可选演出参数（`preview_zombie` / `choose_cards` / `dave_lines` …）
	/// </summary>
	public override GodotDictionary get_flow_options()
	{
		return json_data;
	}

	#region 解析

	private void apply(GodotDictionary data)
	{
		// 先认流程：pot / izombie 既可以直接写 flow，也可以只给 `pot` / `izombie` 段
		var has_pot = _lookup(data, "pot").VariantType == Variant.Type.Dictionary;
		var has_izombie = _lookup(data, "izombie").VariantType == Variant.Type.Dictionary;
		flow_id = BattleFlows.normalize_flow_id(_lookup(data, "flow", "flow_id"));
		var pot_mode = flow_id == BattleFlows.POT || has_pot;
		var izombie_mode = !pot_mode && (flow_id == BattleFlows.IZOMBIE || has_izombie);
		if (pot_mode)
			flow_id = BattleFlows.POT;
		else if (izombie_mode)
			flow_id = BattleFlows.IZOMBIE;

		display_name = _string(data, "display_name", _string(data, "name", ""));
		adventure_level = Mathf.Max(_int(data, "adventure_level", 0), 0);
		scene_id = _normalize_id(_lookup(data, "scene", "scene_id"),
			pot_mode ? BattleScenes.FRONT_NIGHT : izombie_mode ? BattleScenes.FRONT_DAY : new StringName(""));

		wave_count = Mathf.Max(_int(data, "waves", _int(data, "wave_count", pot_mode || izombie_mode ? 20 : 10)), 1);
		first_wave_delay = Mathf.Max(_float(data, "first_wave_delay", DEFAULT_FIRST_WAVE_DELAY), 0.0f);
		starting_sun = Mathf.Max(_int(data, "starting_sun", _int(data, "sun", pot_mode ? 0 : izombie_mode ? 150 : 50)), 0);
		card_slot_count = _int(data, "card_slots", pot_mode ? 1 : 0);
		can_choose_cards = _bool(data, "can_choose_cards", !(pot_mode || izombie_mode));
		show_shovel = _bool(data, "show_shovel", !(pot_mode || izombie_mode));
		has_lawn_mowers = _bool(data, "has_lawn_mowers", _bool(data, "mowers", !(pot_mode || izombie_mode)));
		allow_rake = _bool(data, "allow_rake", true);
		drop_sky_sun = _bool(data, "drop_sky_sun", !(pot_mode || izombie_mode));
		large_sky_sun = _bool(data, "large_sky_sun", false);
		flag_wave_gap = _bool(data, "flag_wave_gap", false);
		is_mini_boss = _bool(data, "mini_boss", false);
		is_final_boss = _bool(data, "final_boss", false);
		zombie_scale = _float(data, "zombie_scale", 1.0f);
		zombie_points_multiplier = _float(data, "zombie_points_multiplier", 1.0f);
		complete_loot = _string(data, "loot", _string(data, "complete_loot", ""));

		starting_cards = _id_array(_lookup(data, "cards", "starting_cards"));
		if (starting_cards.Count == 0 && pot_mode)
			starting_cards = new Godot.Collections.Array<StringName> { "pvz:cherry_bomb" };
		allowed_zombies = _id_array(_lookup(data, "allowed_zombies"));
		boss_zombie_pool = _id_array(_lookup(data, "boss_zombies"));
		_apply_initial_plants(_lookup(data, "initial_plants"));
		_apply_grave_stones(_lookup(data, "grave_stones"));
		_apply_conveyor(_lookup(data, "conveyor"));

		var camera = _lookup(data, "camera_x", "camera_init_x");
		if (camera.VariantType == Variant.Type.Float || camera.VariantType == Variant.Type.Int)
			camera_init_x = camera.AsSingle();
		else
			camera_init_x = pot_mode || izombie_mode ? BattleCamera.CAM_POS_ORI : float.NaN;

		if (pot_mode)
			_apply_pot(_lookup(data, "pot"));
		if (izombie_mode)
			_apply_izombie(_lookup(data, "izombie"));
	}

	private void _apply_pot(Variant value)
	{
		is_pot_mode = true;
		var pot = _dictionary(value);
		is_pot_endless = _bool(pot, "endless", false);
		pot_batches = _dictionary_array(_lookup(pot, "batches"));
		pot_batch_dialogs = _array(_lookup(pot, "dialogs"));
		if (pot_batches.Count == 0)
			Log.Warn(string.Format("JSON 关卡({0})：砸罐子关没有 pot.batches，进场后会直接判定罐空", json_path));
	}

	private void _apply_izombie(Variant value)
	{
		is_izombie = true;
		var izombie = _dictionary(value);
		is_izombie_endless = _bool(izombie, "endless", false);
		izombie_plant_columns = Mathf.Max(_int(izombie, "columns", 4), 1);
		izombie_layout = _dictionary_array(_lookup(izombie, "layout"));
		var cards = _id_array(_lookup(izombie, "cards"));
		if (cards.Count > 0)
			starting_cards = cards;
		if (is_izombie_endless)
			card_slot_count = starting_cards.Count;
		else if (card_slot_count <= 0)
			card_slot_count = starting_cards.Count;
		if (starting_cards.Count == 0)
			Log.Warn(string.Format("JSON 关卡({0})：我是僵尸关没有僵尸卡（izombie.cards / cards）", json_path));
		if (izombie_layout.Count == 0)
			Log.Warn(string.Format("JSON 关卡({0})：我是僵尸关没有植物盘（izombie.layout）", json_path));
	}

	private void _apply_initial_plants(Variant value)
	{
		initial_plants.Clear();
		foreach (var item in _array(value))
		{
			if (item.VariantType != Variant.Type.Dictionary)
				continue;
			var entry = item.AsGodotDictionary();
			var plant_id = _normalize_id(_lookup(entry, "plant"), new StringName(""));
			var cells = _cells(_lookup(entry, "cells"));
			if (plant_id == "" || cells.Count == 0)
			{
				Log.Warn(string.Format("JSON 关卡({0})：initial_plants 有一条缺 plant / cells，已跳过", json_path));
				continue;
			}
			initial_plants.Add(new GodotDictionary
			{
				{ "plant", plant_id },
				{ "cells", cells },
				{ "first_time", _bool(entry, "first_time", false) },
			});
		}
	}

	private void _apply_grave_stones(Variant value)
	{
		grave_stones.Clear();
		foreach (var item in _array(value))
		{
			if (item.VariantType != Variant.Type.Dictionary)
				continue;
			var entry = item.AsGodotDictionary();
			var col = _int(entry, "col", _int(entry, "column", -1));
			var count = _int(entry, "count", 0);
			if (col < 0 || count <= 0)
				continue;
			grave_stones.Add(new GodotDictionary { { "col", col }, { "count", count } });
		}
	}

	private void _apply_conveyor(Variant value)
	{
		if (value.VariantType != Variant.Type.Dictionary)
			return;
		var conveyor = value.AsGodotDictionary();
		conveyor_mode = true;
		conveyor_cards = _id_array(_lookup(conveyor, "cards"));
		conveyor_initial_cards = _id_array(_lookup(conveyor, "initial_cards"));
		conveyor_weights = _weight_array(_lookup(conveyor, "weights"));
		conveyor_initial_delay = Mathf.Max(_float(conveyor, "initial_delay", 4.0f), 0.0f);
		conveyor_interval_scale = Mathf.Max(_float(conveyor, "interval_scale", 1.0f), 0.01f);
		// 原版传送带关（1-10 / 2-10 / 3-10、排山倒海）都播 `MUSIC_TUNE_CONVEYER`，
		// JSON 关按同样口径缺省开；不想要就写 `"music": false`
		plays_conveyor_music = _bool(conveyor, "music", true);
	}

	#endregion

	#region 小工具

	private static Variant _lookup(GodotDictionary data, params string[] keys)
	{
		if (data == null)
			return default;
		foreach (var key in keys)
		{
			if (data.ContainsKey(key))
				return data[key];
		}
		return default;
	}

	private static GodotArray _array(Variant value)
	{
		return value.VariantType == Variant.Type.Array ? value.AsGodotArray() : new GodotArray();
	}

	private static GodotDictionary _dictionary(Variant value)
	{
		return value.VariantType == Variant.Type.Dictionary ? value.AsGodotDictionary() : new GodotDictionary();
	}

	private static Godot.Collections.Array<GodotDictionary> _dictionary_array(Variant value)
	{
		var out_array = new Godot.Collections.Array<GodotDictionary>();
		foreach (var item in _array(value))
		{
			if (item.VariantType == Variant.Type.Dictionary)
				out_array.Add(item.AsGodotDictionary());
		}
		return out_array;
	}

	private static string _string(GodotDictionary data, string key, string fallback)
	{
		if (data == null || !data.TryGetValue(key, out var value))
			return fallback;
		return value.VariantType is Variant.Type.String or Variant.Type.StringName
			? value.AsString().StripEdges()
			: fallback;
	}

	private static bool _bool(GodotDictionary data, string key, bool fallback)
	{
		if (data == null || !data.TryGetValue(key, out var value))
			return fallback;
		return value.VariantType == Variant.Type.Bool ? value.AsBool() : fallback;
	}

	private static int _int(GodotDictionary data, string key, int fallback)
	{
		if (data == null || !data.TryGetValue(key, out var value))
			return fallback;
		return value.VariantType is Variant.Type.Int or Variant.Type.Float ? value.AsInt32() : fallback;
	}

	private static float _float(GodotDictionary data, string key, float fallback)
	{
		if (data == null || !data.TryGetValue(key, out var value))
			return fallback;
		return value.VariantType is Variant.Type.Int or Variant.Type.Float ? value.AsSingle() : fallback;
	}

	/// <summary>资源 id：允许省略 `pvz:` 前缀（`front_day` → `pvz:front_day`）</summary>
	private static StringName _normalize_id(Variant value, StringName fallback)
	{
		var text = value.VariantType == Variant.Type.Nil ? "" : value.AsString().StripEdges();
		if (text.Length == 0)
			return fallback;
		return new StringName(text.Contains(":") ? text : "pvz:" + text);
	}

	private static Godot.Collections.Array<StringName> _id_array(Variant value)
	{
		var ids = new Godot.Collections.Array<StringName>();
		foreach (var item in _array(value))
		{
			var id = _normalize_id(item, new StringName(""));
			if (id != "")
				ids.Add(id);
		}
		return ids;
	}

	private static Godot.Collections.Array<GodotDictionary> _weight_array(Variant value)
	{
		var weights = new Godot.Collections.Array<GodotDictionary>();
		foreach (var item in _array(value))
		{
			if (item.VariantType != Variant.Type.Dictionary)
				continue;
			var entry = item.AsGodotDictionary();
			var card_id = _normalize_id(_lookup(entry, "card"), new StringName(""));
			var weight = _int(entry, "weight", 0);
			if (card_id == "" || weight <= 0)
				continue;
			weights.Add(new GodotDictionary { { "card", card_id }, { "weight", weight } });
		}
		return weights;
	}

	/// <summary>格子数组：`[[col, row], ...]` 或 `[{col, row}, ...]`</summary>
	private static Godot.Collections.Array<Vector2I> _cells(Variant value)
	{
		var cells = new Godot.Collections.Array<Vector2I>();
		foreach (var item in _array(value))
		{
			if (item.VariantType == Variant.Type.Vector2I)
			{
				cells.Add(item.AsVector2I());
				continue;
			}
			if (item.VariantType == Variant.Type.Array)
			{
				var pair = item.AsGodotArray();
				if (pair.Count >= 2)
					cells.Add(new Vector2I(pair[0].AsInt32(), pair[1].AsInt32()));
				continue;
			}
			if (item.VariantType == Variant.Type.Dictionary)
			{
				var cell = item.AsGodotDictionary();
				var col = _int(cell, "col", _int(cell, "column", -1));
				var row = _int(cell, "row", _int(cell, "lane", -1));
				if (col >= 0 && row >= 0)
					cells.Add(new Vector2I(col, row));
			}
		}
		return cells;
	}

	private static string _file_base_name(string path)
	{
		var name = path.GetFile();
		var dot = name.LastIndexOf('.');
		return dot > 0 ? name.Substring(0, dot) : name;
	}

	#endregion
}
