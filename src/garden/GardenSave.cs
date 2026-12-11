using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 禅境花园的详细存档：`user://users/&lt;id&gt;/garden.json`。
///
/// 与个人档的分工同 `AdventureSave`：金币 / 解锁进度在 `PlayerProfile`，
/// 花园里的盆栽、工具库存、背景页、智慧树、蜗牛位置在本文件。
///
/// 存档结构（键一律字符串，JSON 只能这么存）：
///   `plants`         `{"花园类型": {"格子下标": &lt;一株植物的数据&gt;}}`
///   `owned_areas`    `[1, 2, 3]`（阳光房恒有，不记）
///   `bought_tools`   `[工具枚举 int]`
///   `tool_nums`      `{"工具枚举": 数量}`（消耗品）
///   `tree`           `{"bought": bool, "height": int}`
///   `marigold_dates` `{"盆槽位": "YYYY-MM-DD"}`（每个槽位每天限买一次）
///   `wheelbarrow`    一株植物的数据（空字典 = 空车）
///   `stinky_pos`     `[x, y]`
///   `first_visit`    bool（戴夫送的两盆金盏花只送一次）
///   `tutorial_done`  bool
///   `tutorial_state` int（教程进行到哪一步，见字段注释；0 = 不在教程里）
///   `zen_earned`     int（花园累计收入，`ZenProfit` 成就用；老档缺省 0）
///
/// 键名 / 默认值 / 结构照源版，**不要改名**：玩家花钱买的植物、买的工具都在这个文件里，
/// 改名等于把老档清空。`owned_areas` / `bought_tools` 落盘是 int 数组（JSON 只能存 int），
/// 判断用 `owns_area()` / `is_tool_bought()`，别在外面裸比 enum。
///
/// 移植自 `src/garden/garden_save.gd`（`extends RefCounted`）。
/// </summary>
public partial class GardenSave : RefCounted
{
    public const string FILE_NAME = "garden.json";
    public const int VERSION = 1;

    /// <summary>`plants["area"]["cell"]` 的植物数据</summary>
    public GodotDictionary plants = new();

    /// <summary>已购买的背景（1 蘑菇园 / 2 水族馆 / 3 智慧树页；0 阳光房默认有）</summary>
    public Godot.Collections.Array<int> owned_areas = new();

    /// <summary>买断型工具</summary>
    public Godot.Collections.Array<int> bought_tools = new();

    /// <summary>消耗型工具库存</summary>
    public GodotDictionary tool_nums = new();

    public bool tree_bought = false;
    public int tree_height = 0;

    /// <summary>每个金盏花盆槽位最近一次购买的日期</summary>
    public GodotDictionary marigold_dates = new();

    public GodotDictionary wheelbarrow = new();

    public Vector2 stinky_pos = new(400.0f, 500.0f);

    public bool first_visit = false;
    public bool tutorial_done = false;

    /// <summary>
    /// 教程状态（原版 `Board::mTutorialState` 的花园那五态，压平成 1~6 存盘）：
    /// 1 `PICKUP_WATER` / 2 `WATER_PLANT` / 3 `KEEP_WATERING` / 4 `VISIT_STORE` /
    /// 5 `FERTILIZE_PLANTS` / 6 `COMPLETED`；0 = 没在教程里。
    ///
    /// 原版这个状态挂在 Board 上、退出花园就没了；本作花园和商店是两个场景，
    /// 「去商店拿肥料 → 回来接着施肥」这一圈必须跨场景带着走，所以落盘。
    /// 关卡 / 中途退出的清理见 `ZenGardenScreen::_setup_tutorial()`。
    /// </summary>
    public int tutorial_state = 0;

    /// <summary>
    /// 花园里累计赚到的钱（原版 `PlayerInfo::mEarnedFromZenGarden`）：<br/>
    /// 满 100,000 发 `ZenProfit` 成就（原版 `Coin.cpp` 里那条判断被外层条件挡死、实际永不触发，
    /// 这里按它明显想表达的语义接上，详见 `模块/禅境花园.md` §8）。
    /// </summary>
    public int zen_earned = 0;

    private string _dir = "";
    private string _path = "";
    private bool _read_only = false;

    //region 读写

    public static string file_path(string dir)
    {
        return string.IsNullOrEmpty(dir) ? "" : dir.PathJoin(FILE_NAME);
    }

    /// <summary>从用户目录读档；目录 / 文件不存在时返回一份空档（第一次进花园是正常路径，不记 error）</summary>
    public static GardenSave load_from_dir(string dir)
    {
        var save = new GardenSave();
        save._dir = dir;
        save._path = file_path(dir);
        if (string.IsNullOrEmpty(save._path) || !FileAccess.FileExists(save._path))
        {
            return save;
        }
        var file = FileAccess.Open(save._path, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            Log.Error($"花园存档：读不到 {save._path}（错误码 {(int)FileAccess.GetOpenError()}），按空档处理");
            return save;
        }
        var text = file.GetAsText();
        file.Close();
        var json = new Json();
        if (json.Parse(text) != Error.Ok)
        {
            Log.Error($"花园存档：{save._path} 解析失败（第 {json.GetErrorLine()} 行：{json.GetErrorMessage()}），按空档处理");
            return save;
        }
        if (json.Data.VariantType != Variant.Type.Dictionary)
        {
            Log.Error($"花园存档：{save._path} 根节点不是对象，按空档处理");
            return save;
        }
        save._apply(json.Data.AsGodotDictionary());
        return save;
    }

    /// <summary>写回文件；没有用户目录 / 只读 / 写失败都只记日志（不抛）</summary>
    public void save()
    {
        if (_read_only)
        {
            Log.Error($"花园存档：版本高于本程序，只读，跳过写入 {_path}");
            return;
        }
        if (string.IsNullOrEmpty(_path))
        {
            Log.Warn("花园存档：没有当前用户目录，本次不落盘");
            return;
        }
        var file = FileAccess.Open(_path, FileAccess.ModeFlags.Write);
        if (file == null)
        {
            Log.Error($"花园存档：写不了 {_path}（错误码 {(int)FileAccess.GetOpenError()}）");
            return;
        }
        file.StoreString(Json.Stringify(_to_dict(), "\t"));
        file.Close();
    }

    //endregion

    //region 盆栽

    /// <summary>某格植物数据的副本（空 = 这一格空着）</summary>
    public GodotDictionary get_plant(GardenDefs.Area area, int cell)
    {
        var area_raw = plants.GetValueOrDefault(AreaKey(area), new GodotDictionary());
        if (area_raw.VariantType != Variant.Type.Dictionary)
        {
            return new GodotDictionary();
        }
        var cell_raw = area_raw.AsGodotDictionary().GetValueOrDefault(cell.ToString(), new GodotDictionary());
        return cell_raw.VariantType == Variant.Type.Dictionary
            ? cell_raw.AsGodotDictionary().Duplicate()
            : new GodotDictionary();
    }

    public bool has_plant(GardenDefs.Area area, int cell)
    {
        return get_plant(area, cell).Count > 0;
    }

    public void set_plant(GardenDefs.Area area, int cell, GodotDictionary data)
    {
        var area_dict = _area_dict(area);
        area_dict[cell.ToString()] = data.Duplicate(true);
        plants[AreaKey(area)] = area_dict;
    }

    public void erase_plant(GardenDefs.Area area, int cell)
    {
        var area_dict = _area_dict(area);
        area_dict.Remove(cell.ToString());
        plants[AreaKey(area)] = area_dict;
    }

    /// <summary>某背景第一个空格；没有空位返回 -1</summary>
    public int find_empty_cell(GardenDefs.Area area)
    {
        var count = GardenDefs.get_cell_count(area);
        for (var i = 0; i < count; i++)
        {
            if (!has_plant(area, i))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>往某背景塞一株新幼苗，返回格子下标（没有空位 / 背景未拥有返回 -1）</summary>
    public int add_plant(GardenDefs.Area area, StringName species)
    {
        if (!GardenDefs.area_is_owned(this, area))
        {
            return -1;
        }
        var cell = find_empty_cell(area);
        if (cell < 0)
        {
            return -1;
        }
        set_plant(area, cell, make_new_plant(species));
        return cell;
    }

    /// <summary>新建一株植物的初始数据（原版 `InitializePottedPlant`：3~5 次浇水长一阶）</summary>
    public static GodotDictionary make_new_plant(StringName species, int feedings_per_grow = 0)
    {
        var aquatic = GardenDefs.is_aquatic(species);
        return new GodotDictionary
        {
            { "species", species.ToString() },
            { "stage", (int)GardenDefs.Stage.SPROUT },
            { "times_fed", 0 },
            { "feedings_per_grow", feedings_per_grow > 0 ? feedings_per_grow : GD.RandRange(3, 5) },
            { "daily_need", (int)GardenDefs.Need.NONE },
            { "last_watered", 0 },
            { "last_fulfilled", 0 },
            { "last_fertilized", 0 },
            { "last_chocolate", 0 },
            { "launch_counter", GD.RandRange(18.0, 30.0) },
            { "condition", aquatic ? 0 : 2 },
            { "direction", GD.Randf() < 0.5f ? -1 : 1 },
        };
    }

    public bool has_empty_greenhouse()
    {
        return find_empty_cell(GardenDefs.Area.GREENHOUSE) >= 0;
    }

    /// <summary>所有花园里一共有几盆（原版 `mNumPottedPlants`；教程要不要演的判据之一）</summary>
    public int count_plants()
    {
        var total = 0;
        for (var area = 0; area < GardenDefs.AREA_CELL_COUNTS.Length; area++)
        {
            var raw = plants.GetValueOrDefault(AreaKey((GardenDefs.Area)area), new GodotDictionary());
            if (raw.VariantType == Variant.Type.Dictionary)
            {
                total += raw.AsGodotDictionary().Count;
            }
        }
        return total;
    }

    public GodotDictionary get_wheelbarrow()
    {
        return wheelbarrow.Duplicate();
    }

    public void set_wheelbarrow(GodotDictionary data)
    {
        wheelbarrow = data.Duplicate(true);
    }

    /// <summary>今天该盆槽位是否已买过金盏花幼苗</summary>
    public bool marigold_bought_today(int slot)
    {
        return gd_str(marigold_dates.GetValueOrDefault(slot.ToString(), "")) == _today();
    }

    public void mark_marigold_bought(int slot)
    {
        marigold_dates[slot.ToString()] = _today();
    }

    //endregion

    //region 背景

    /// <summary>这个背景页买过没有（阳光房恒有；智慧树看 `tree_bought`；其余看 `owned_areas`）</summary>
    public bool owns_area(GardenDefs.Area area)
    {
        return GardenDefs.area_is_owned(this, area);
    }

    /// <summary>记下一个买过的背景页（不动钱；扣费由商店做）。已经有了返回 false</summary>
    public bool grant_area(GardenDefs.Area area)
    {
        if (owns_area(area))
        {
            return false;
        }
        owned_areas.Add((int)area);
        return true;
    }

    //endregion

    //region 工具

    public bool is_tool_bought(GardenDefs.Tool tool)
    {
        return bought_tools.Contains((int)tool);
    }

    public bool buy_tool(GardenDefs.Tool tool)
    {
        if (is_tool_bought(tool))
        {
            return false;
        }
        bought_tools.Add((int)tool);
        return true;
    }

    public int get_tool_num(GardenDefs.Tool tool)
    {
        return gd_int(tool_nums.GetValueOrDefault(((int)tool).ToString(), 0));
    }

    public bool add_tool_num(GardenDefs.Tool tool, int amount)
    {
        var current = get_tool_num(tool);
        var limit = tool switch
        {
            GardenDefs.Tool.TREE_FOOD => GardenDefs.TREE_FOOD_MAX_OWN,
            GardenDefs.Tool.CHOCOLATE => GardenDefs.CHOCOLATE_MAX_OWN,
            _ => GardenDefs.TOOL_MAX_OWN,
        };
        if (current >= limit)
        {
            return false;
        }
        tool_nums[((int)tool).ToString()] = Math.Min(current + amount, limit);
        return true;
    }

    public bool use_tool_num(GardenDefs.Tool tool)
    {
        var current = get_tool_num(tool);
        if (current <= 0)
        {
            return false;
        }
        tool_nums[((int)tool).ToString()] = current - 1;
        return true;
    }

    public bool has_tool_ever(GardenDefs.Tool tool)
    {
        return get_tool_num(tool) > 0 || is_tool_bought(tool);
    }

    //endregion

    //region 需求快查（主菜单水滴提示用）

    /// <summary>
    /// 有没有哪一盆正在“渴”（原版 `ZenGarden::PlantsNeedWater()`：逐盆跑 `GetPlantsNeed`，
    /// 只要是 `PLANTNEED_WATER` 就亮主菜单花园按钮上的水滴）。
    /// </summary>
    public bool plants_need_water()
    {
        var now_value = now();
        foreach (var area_key in plants.Keys)
        {
            if (!int.TryParse(area_key.ToString(), out var area_int)
                || plants.GetValueOrDefault(area_key).VariantType != Variant.Type.Dictionary)
            {
                continue;
            }
            var area = (GardenDefs.Area)area_int;
            var area_plants = plants.GetValueOrDefault(area_key).AsGodotDictionary();
            foreach (var cell_key in area_plants.Keys)
            {
                var data = area_plants.GetValueOrDefault(cell_key);
                if (data.VariantType == Variant.Type.Dictionary
                    && _plant_needs_water(area, data.AsGodotDictionary(), now_value))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool _plant_needs_water(GardenDefs.Area area, GodotDictionary data, int now_value)
    {
        if (data.Count == 0)
        {
            return false;
        }
        var stage = gd_int(data.GetValueOrDefault("stage", 0));
        var species = new StringName(data.GetValueOrDefault("species", "").ToString());
        if (stage != (int)GardenDefs.Stage.SPROUT && GardenDefs.is_nocturnal(species)
            && area == GardenDefs.Area.GREENHOUSE)
        {
            return false;
        }
        if (now_value - gd_int(data.GetValueOrDefault("last_fertilized", 0)) < GardenDefs.FERTILIZED_LASTS)
        {
            return false;
        }
        var last_fulfilled = gd_int(data.GetValueOrDefault("last_fulfilled", 0));
        if (last_fulfilled > 0 && (now_value - last_fulfilled < GardenDefs.HAPPY_LASTS
            || _day_key(now_value) <= _day_key(last_fulfilled)))
        {
            return false;
        }
        var aquatic = gd_int(data.GetValueOrDefault("condition", 2)) == 0;
        if (aquatic && stage != (int)GardenDefs.Stage.SPROUT)
        {
            // 水生那一路只会给出 FERTILIZER / daily_need / NONE，不会是 WATER
            return false;
        }
        var last_watered = gd_int(data.GetValueOrDefault("last_watered", 0));
        if (now_value - last_watered <= GardenDefs.WATER_NEED_INTERVAL)
        {
            return false;
        }
        if (gd_int(data.GetValueOrDefault("times_fed", 0))
            < gd_int(data.GetValueOrDefault("feedings_per_grow", 3)))
        {
            return true;
        }
        return stage == (int)GardenDefs.Stage.FULL
            && gd_int(data.GetValueOrDefault("daily_need", 0)) == (int)GardenDefs.Need.WATER;
    }

    private static int _day_key(int unix_time)
    {
        var text = Time.GetDatetimeStringFromUnixTime(unix_time, true);
        var head = text.Length >= 10 ? text.Substring(0, 10) : text;
        return head.Replace("-", "").ToInt();
    }

    //endregion

    //region 时间

    /// <summary>本地日期（跨自然日判定 / 金盏花每日限购）</summary>
    public static string today_key()
    {
        return Time.GetDateStringFromSystem();
    }

    /// <summary>现在（unix 秒）</summary>
    public static int now()
    {
        return (int)Time.GetUnixTimeFromSystem();
    }

    private static string _today()
    {
        return today_key();
    }

    //endregion

    //region 序列化

    private GodotDictionary _to_dict()
    {
        return new GodotDictionary
        {
            { "version", VERSION },
            { "plants", plants.Duplicate(true) },
            { "owned_areas", owned_areas.Duplicate() },
            { "bought_tools", bought_tools.Duplicate() },
            { "tool_nums", tool_nums.Duplicate() },
            { "tree", new GodotDictionary { { "bought", tree_bought }, { "height", tree_height } } },
            { "marigold_dates", marigold_dates.Duplicate() },
            { "wheelbarrow", wheelbarrow.Duplicate(true) },
            { "stinky_pos", new GodotArray { stinky_pos.X, stinky_pos.Y } },
            { "first_visit", first_visit },
            { "tutorial_done", tutorial_done },
            { "tutorial_state", tutorial_state },
            { "zen_earned", zen_earned },
        };
    }

    private void _apply(GodotDictionary data)
    {
        var version = gd_int(data.GetValueOrDefault("version", 0));
        if (version > VERSION)
        {
            _read_only = true;
            Log.Error($"花园存档：版本 {version} 高于本程序支持的 {VERSION}，进入只读");
            return;
        }
        plants = _read_plants(data.GetValueOrDefault("plants", new GodotDictionary()));
        owned_areas = _read_int_array(data.GetValueOrDefault("owned_areas", new GodotArray()));
        bought_tools = _read_int_array(data.GetValueOrDefault("bought_tools", new GodotArray()));
        tool_nums = _read_tool_nums(data.GetValueOrDefault("tool_nums", new GodotDictionary()));
        var tree = data.GetValueOrDefault("tree", new GodotDictionary());
        if (tree.VariantType == Variant.Type.Dictionary)
        {
            var tree_dict = tree.AsGodotDictionary();
            tree_bought = gd_bool(tree_dict.GetValueOrDefault("bought", false));
            tree_height = Math.Max(gd_int(tree_dict.GetValueOrDefault("height", 0)), 0);
        }
        marigold_dates = _read_string_dict(data.GetValueOrDefault("marigold_dates", new GodotDictionary()));
        var wheel = data.GetValueOrDefault("wheelbarrow", new GodotDictionary());
        wheelbarrow = wheel.VariantType == Variant.Type.Dictionary
            ? wheel.AsGodotDictionary().Duplicate(true)
            : new GodotDictionary();
        var pos = data.GetValueOrDefault("stinky_pos", new GodotArray());
        if (pos.VariantType == Variant.Type.Array && pos.AsGodotArray().Count >= 2)
        {
            var pos_array = pos.AsGodotArray();
            stinky_pos = new Vector2((float)pos_array[0].AsDouble(), (float)pos_array[1].AsDouble());
        }
        first_visit = gd_bool(data.GetValueOrDefault("first_visit", false));
        tutorial_done = gd_bool(data.GetValueOrDefault("tutorial_done", false));
        tutorial_state = Math.Clamp(gd_int(data.GetValueOrDefault("tutorial_state", 0)), 0, 6);
        zen_earned = Math.Max(gd_int(data.GetValueOrDefault("zen_earned", 0)), 0);
        _normalize_plants();
    }

    /// <summary>读档后把 JSON 的 float / 旧字段归一化；坏数据直接丢，不让它把界面搞崩</summary>
    private void _normalize_plants()
    {
        var clean = new GodotDictionary();
        foreach (var area_key in plants.Keys)
        {
            var area = gd_int(area_key);
            if (area < 0 || area >= GardenDefs.AREA_CELL_COUNTS.Length)
            {
                continue;
            }
            var area_raw = plants[area_key];
            if (area_raw.VariantType != Variant.Type.Dictionary)
            {
                continue;
            }
            var clean_area = new GodotDictionary();
            foreach (var cell_key in area_raw.AsGodotDictionary().Keys)
            {
                var cell = gd_int(cell_key);
                if (cell < 0 || cell >= GardenDefs.get_cell_count((GardenDefs.Area)area))
                {
                    continue;
                }
                var raw = area_raw.AsGodotDictionary()[cell_key];
                if (raw.VariantType != Variant.Type.Dictionary)
                {
                    continue;
                }
                var entry = _normalize_one(raw.AsGodotDictionary());
                if (entry.Count > 0)
                {
                    clean_area[cell.ToString()] = entry;
                }
            }
            clean[area.ToString()] = clean_area;
        }
        plants = clean;
    }

    private static GodotDictionary _normalize_one(GodotDictionary raw)
    {
        var species = new StringName(gd_str(raw.GetValueOrDefault("species",
            raw.GetValueOrDefault("curr_plant_species", ""))));
        if (species == "")
        {
            return new GodotDictionary();
        }
        return new GodotDictionary
        {
            { "species", species.ToString() },
            {
                "stage",
                Math.Clamp(gd_int(raw.GetValueOrDefault("stage", raw.GetValueOrDefault("curr_growth_stage", 0))),
                    0, (int)GardenDefs.Stage.FULL)
            },
            { "times_fed", Math.Max(gd_int(raw.GetValueOrDefault("times_fed",
                raw.GetValueOrDefault("curr_water_time", 0))), 0) },
            { "feedings_per_grow", Math.Clamp(gd_int(raw.GetValueOrDefault("feedings_per_grow", 5)), 3, 5) },
            {
                "daily_need",
                Math.Clamp(gd_int(raw.GetValueOrDefault("daily_need", 0)), 0, (int)GardenDefs.Need.PHONOGRAPH)
            },
            { "last_watered", Math.Max(gd_int(raw.GetValueOrDefault("last_watered", 0)), 0) },
            { "last_fulfilled", Math.Max(gd_int(raw.GetValueOrDefault("last_fulfilled", 0)), 0) },
            { "last_fertilized", Math.Max(gd_int(raw.GetValueOrDefault("last_fertilized", 0)), 0) },
            { "last_chocolate", Math.Max(gd_int(raw.GetValueOrDefault("last_chocolate", 0)), 0) },
            {
                "launch_counter",
                Math.Max((float)gd_float(raw.GetValueOrDefault("launch_counter", 0.0)), 0.0f)
            },
            { "condition", GardenDefs.is_aquatic(species) ? 0 : 2 },
            { "direction", gd_int(raw.GetValueOrDefault("direction", 1)) < 0 ? -1 : 1 },
        };
    }

    private static GodotDictionary _read_plants(Variant raw)
    {
        return raw.VariantType == Variant.Type.Dictionary
            ? raw.AsGodotDictionary().Duplicate(true)
            : new GodotDictionary();
    }

    private static Godot.Collections.Array<int> _read_int_array(Variant raw)
    {
        var result = new Godot.Collections.Array<int>();
        if (raw.VariantType != Variant.Type.Array)
        {
            return result;
        }
        foreach (var item in raw.AsGodotArray())
        {
            var value = gd_int(item);
            if (!result.Contains(value))
            {
                result.Add(value);
            }
        }
        return result;
    }

    private static GodotDictionary _read_tool_nums(Variant raw)
    {
        var result = new GodotDictionary();
        if (raw.VariantType != Variant.Type.Dictionary)
        {
            return result;
        }
        foreach (var key in raw.AsGodotDictionary().Keys)
        {
            result[gd_int(key).ToString()] = Math.Max(gd_int(raw.AsGodotDictionary()[key]), 0);
        }
        return result;
    }

    private static GodotDictionary _read_string_dict(Variant raw)
    {
        var result = new GodotDictionary();
        if (raw.VariantType != Variant.Type.Dictionary)
        {
            return result;
        }
        foreach (var key in raw.AsGodotDictionary().Keys)
        {
            result[key.ToString()] = gd_str(raw.AsGodotDictionary()[key]);
        }
        return result;
    }

    //endregion

    //region 内部

    private static string AreaKey(GardenDefs.Area area)
    {
        return ((int)area).ToString();
    }

    /// <summary>取某背景的格子表（缺失时新建并挂回 `plants`，写操作都从这里进）</summary>
    private GodotDictionary _area_dict(GardenDefs.Area area)
    {
        var raw = plants.GetValueOrDefault(AreaKey(area), new GodotDictionary());
        return raw.VariantType == Variant.Type.Dictionary ? raw.AsGodotDictionary() : new GodotDictionary();
    }

    /// <summary>等价 GDScript `int(value)`：Nil→0、Bool→0/1、Int/Float→截断、String→前导数字、其它→0</summary>
    private static int gd_int(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Bool:
                return value.AsBool() ? 1 : 0;
            case Variant.Type.Int:
                return (int)value.AsInt64();
            case Variant.Type.Float:
                return (int)value.AsDouble();
            case Variant.Type.String:
            case Variant.Type.StringName:
                return value.AsString().ToInt();
            default:
                return 0;
        }
    }

    /// <summary>等价 GDScript `float(value)`</summary>
    private static double gd_float(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Bool:
                return value.AsBool() ? 1.0 : 0.0;
            case Variant.Type.Int:
                return value.AsInt64();
            case Variant.Type.Float:
                return value.AsDouble();
            case Variant.Type.String:
            case Variant.Type.StringName:
                return value.AsString().ToFloat();
            default:
                return 0.0;
        }
    }

    /// <summary>等价 GDScript `bool(value)`：Nil/0/空串/空容器→false，其余→true</summary>
    private static bool gd_bool(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Nil:
                return false;
            case Variant.Type.Bool:
                return value.AsBool();
            case Variant.Type.Int:
                return value.AsInt64() != 0;
            case Variant.Type.Float:
                return value.AsDouble() != 0.0;
            case Variant.Type.String:
            case Variant.Type.StringName:
                return !string.IsNullOrEmpty(value.AsString());
            case Variant.Type.Array:
                return value.AsGodotArray().Count > 0;
            case Variant.Type.Dictionary:
                return value.AsGodotDictionary().Count > 0;
            default:
                return true;
        }
    }

    /// <summary>等价 GDScript `str(value)`：字符串 / StringName 原样，其余走 Variant 的文本形式</summary>
    private static string gd_str(Variant value)
    {
        if (value.VariantType == Variant.Type.Nil)
        {
            return "";
        }
        if (value.VariantType == Variant.Type.String || value.VariantType == Variant.Type.StringName)
        {
            return value.AsString();
        }
        return value.ToString();
    }

    //endregion
}
