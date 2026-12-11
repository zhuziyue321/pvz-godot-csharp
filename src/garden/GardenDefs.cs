using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 禅境花园的静态数据：四个花园背景、每页格子坐标、价格、物种规则、工具栏顺序。
///
/// 坐标 / 价格口径对齐原版 `ZenGarden.cpp`（格子位置取自 `../Dream` 的
/// `bg_00_greenhouse.tscn` / `bg_01_mushroom_garden.tscn` / `bg_02_aquarium.tscn`，
/// 与 C++ 的 `gGreenhouseGridPlacement` 等表一致）。金币一律用**内部币**：
/// 界面显示走 `BattleHud.format_money()`（×10），所以这里的价格是原版美元数 ÷10。
///
/// 只放数据与纯函数，不碰场景树 / 存档。
///
/// 移植自 `src/garden/garden_defs.gd`（`extends RefCounted` + `const` / `static func` →
/// C# `static class`）。源版 `GardenDefs` 不 import `GardenSave`（GDScript 的类循环依赖会
/// 编译级联失败），C# 同一个程序集里没有这个问题，`area_is_owned()` 照源版签名收 `GardenSave`。
/// </summary>
public static class GardenDefs
{
    /// <summary>花园背景（原版 `ZenGarden::GardenType`）</summary>
    public enum Area
    {
        GREENHOUSE = 0,
        MUSHROOM = 1,
        AQUARIUM = 2,
        TREE = 3,
    }

    /// <summary>成长阶段（原版 `PottedPlantAge`）</summary>
    public enum Stage
    {
        SPROUT = 0,
        SMALL = 1,
        MEDIUM = 2,
        FULL = 3,
    }

    /// <summary>植物当前需求（原版 `PottedPlantNeed`）</summary>
    public enum Need
    {
        NONE = 0,
        WATER = 1,
        FERTILIZER = 2,
        BUG_SPRAY = 3,
        PHONOGRAPH = 4,
    }

    /// <summary>花园工具（工具栏顺序 + 商店商品 id 共用）</summary>
    public enum Tool
    {
        WATERING_CAN = 0,
        FERTILIZER = 1,
        BUG_SPRAY = 2,
        PHONOGRAPH = 3,
        CHOCOLATE = 4,
        GLOVE = 5,
        MONEY_SIGN = 6,
        WHEELBARROW = 7,
        TREE_FOOD = 8,
        GOLD_WATERING_CAN = 9,
        SNAIL = 10,
    }

    public static readonly string[] AREA_NAMES = { "阳光房", "蘑菇园", "水族馆", "智慧树" };

    /// <summary>
    /// 花园背景。三间房用 1066x600 的宽屏版（源自 `PVZ-Godot-Dream_20261005_v1.3.0` 的
    /// `*_New` 图，画面 = 原版 800 版整体 +133、两侧补房间），16:9 铺满、4:3 居中裁回原版；
    /// 智慧树那张 `tree_bg.jpg` 是纯渐变，仍用 800 版交给 TextureRect 拉宽。
    /// </summary>
    public static readonly string[] AREA_BACKGROUNDS =
    {
        "res://assets/image/garden/Background_Greenhouse_1066.png",
        "res://assets/image/garden/Background_MushroomGarden_1066.png",
        "res://assets/image/garden/Aquarium_1066.png",
        "res://pak/reanim/tree_bg.jpg",
    };

    public static readonly int[] AREA_CELL_COUNTS = { 32, 8, 8, 0 };

    /// <summary>原版三张格位表（左上角，75×75 格）；顺序 = 存档里的格子下标</summary>
    public static readonly Vector2[] CELLS_GREENHOUSE =
    {
        new(77, 115), new(157, 110), new(243, 108), new(325, 116),
        new(408, 112), new(490, 108), new(574, 112), new(654, 114),
        new(67, 215), new(150, 210), new(235, 212), new(318, 215),
        new(418, 214), new(503, 212), new(584, 210), new(667, 215),
        new(44, 312), new(131, 310), new(223, 308), new(313, 312),
        new(418, 311), new(510, 305), new(598, 309), new(691, 310),
        new(36, 411), new(127, 409), new(216, 411), new(306, 414),
        new(429, 417), new(518, 415), new(606, 409), new(697, 412),
    };

    public static readonly Vector2[] CELLS_MUSHROOM =
    {
        new(389, 232), new(358, 327), new(557, 318), new(242, 398),
        new(457, 416), new(109, 474), new(300, 489), new(484, 504),
    };

    public static readonly Vector2[] CELLS_AQUARIUM =
    {
        new(428, 119), new(639, 205), new(656, 351), new(513, 474),
        new(314, 451), new(122, 346), new(247, 156), new(401, 328),
    };

    public static readonly Vector2 CELL_SIZE = new(75.0f, 75.0f);

    /// <summary>
    /// 花盆按「盆口土面」落位（`GardenPlant._place_pot`），不再按包围盒底贴格底；
    /// 这个常量只剩「无盆植物的地面线」和「盆影」两处用。
    /// </summary>
    public const float POT_BOTTOM_Y = 72.0f;

    public const float PLANT_SOIL_Y = 27.0f;

    /// <summary>水盆的水面更高，水生植物脚底贴水面而不是土面</summary>
    public const float PLANT_SOIL_Y_WATER = 12.0f;

    /// <summary>花盆里水生植物用 `Pot_waterplants`（水面），其余 `Pot_zengarden`</summary>
    public const string POT_SCENE = "res://assets/reanim/plants/flower_pot/Pot.scn";

    public const string SPROUT_SCENE = "res://assets/reanim/plants/sprout/ZenGarden_sprout.scn";

    /// <summary>
    /// 花园钱币的币面场景：直接复用战斗钱币那三套 R2GA 场景（`Coin_silver` / `Coin_gold` / `Diamond`），
    /// 不另写一套金币动画。**不**继承 `CoinBase`：那套挂在战斗 `UILayer`（屏幕坐标）、自带
    /// `Button` 抢点击、按棋盘钱袋结算；花园钱躺在地上由花园界面自己判点击。
    /// </summary>
    public static readonly string[] COIN_SCENES =
    {
        "res://assets/reanim/coins/silver/CoinSilver.scn",
        "res://assets/reanim/coins/gold/CoinGold.scn",
        "res://assets/reanim/coins/diamond/Diamond.scn",
    };

    public static readonly int[] COIN_VALUES = { 1, 5, 100 };

    //region 商店价格（内部币；原版美元 ÷10）
    public const int PRICE_MUSHROOM = 3000;
    public const int PRICE_AQUARIUM = 3000;
    public const int PRICE_TREE = 1000;
    public const int PRICE_MARIGOLD = 250;
    public const int PRICE_GOLD_CAN = 1000;
    public const int PRICE_PHONOGRAPH = 1500;
    public const int PRICE_GLOVE = 100;
    public const int PRICE_SNAIL = 300;
    public const int PRICE_FERTILIZER = 75;
    public const int PRICE_BUG_SPRAY = 100;
    public const int PRICE_TREE_FOOD = 250;
    public const int PRICE_WHEELBARROW = 20;

    /// <summary>一次买几个消耗品（树肥料一次 1 袋）</summary>
    public const int FERTILIZER_PER_BUY = 5;
    public const int BUG_SPRAY_PER_BUY = 5;
    public const int TREE_FOOD_PER_BUY = 1;
    public const int TOOL_MAX_OWN = 20;

    /// <summary>原版 `CanDropChocolate()`：巧克力最多攒 10 块</summary>
    public const int CHOCOLATE_MAX_OWN = 10;
    public const int TREE_FOOD_MAX_OWN = 10;
    public const int TREE_FOOD_START = 5;
    public const int MARIGOLD_DAILY_LIMIT = 3;
    //endregion

    //region 盆栽售价（内部币；原版 `GetPlantSellPrice` 的美元 ÷10）
    public static readonly int[] SELL_MARIGOLD = { 15, 20, 25, 30 };
    public static readonly int[] SELL_NORMAL = { 15, 30, 50, 80 };
    public const int SELL_FULL_AQUATIC_OR_NOCTURNAL = 100;
    //endregion

    //region 时间（秒）
    public const int WATER_MIN_INTERVAL = 3;
    public const int WATER_NEED_INTERVAL = 15;
    public const int HAPPY_LASTS = 3600;
    public const int FERTILIZED_LASTS = 3600;
    public const int CHOCOLATE_LASTS = 300;
    public const int STINKY_AWAKE_LASTS = 180;
    public const int STINKY_CHOCOLATE_LASTS = 3600;
    /// <summary>
    /// 满级产币间隔（原版帧数 ÷ 100 —— 项目统一按原版 100 tick/s 换算，
    /// 见 `PlantBehaviorComponent.TICKS_PER_SECOND`）。
    /// `PlantSetLaunchCounter` 先取 `TodAnimateCurve(5, 30, 分钟, 3000, 15000)`，再
    /// `RandRangeInt(1800, 上式)` —— 下限恒 18 秒，上限 30 → 150 秒。
    /// </summary>
    public const float PRODUCTION_MIN_SECONDS = 18.0f;
    public const float PRODUCTION_MAX_SECONDS = 150.0f;
    public const float PRODUCTION_SLOW_START_MINUTES = 5.0f;
    public const float PRODUCTION_SLOW_FULL_MINUTES = 30.0f;
    //endregion

    /// <summary>夜行植物（原版 `Plant::IsNocturnal`）：放在阳光房里不需要照顾</summary>
    public static readonly StringName[] NOCTURNAL =
    {
        "pvz:puff_shroom", "pvz:sun_shroom", "pvz:fume_shroom", "pvz:hypno_shroom",
        "pvz:scaredy_shroom", "pvz:ice_shroom", "pvz:doom_shroom", "pvz:sea_shroom",
        "pvz:magnet_shroom", "pvz:gloom_shroom",
    };

    /// <summary>
    /// 商店（从花园点进去再退回花园）：空串 = 从主菜单进商店，返回主菜单。
    /// 商店页（`StoreScreen`）买完读它决定返回哪一页，读后清空。
    /// </summary>
    public static string store_return_scene = "";

    /// <summary>
    /// 进店时想直接落到哪一页（`StoreScreen` 读后清成 -1）。-1 = 默认第一页；
    /// 原版花园进店是 `STORE_PAGE_ZEN1`、智慧树页进店是 `STORE_PAGE_ZEN2`。
    /// </summary>
    public static int store_open_page = -1;

    /// <summary>
    /// 从哪一页花园进的商店（`Area` 的 int）；回来后花园停在那一页（原版 board 不销毁）。
    /// -1 = 没这一说 / 已经从商店回来了。
    /// </summary>
    public static int store_return_area = -1;

    /// <summary>
    /// 这次从商店回花园是教程流程里的一圈（原版 board 不销毁，`mTutorialState` 自己就在）。
    /// 花园和商店是两场景，只能靠这个 in-process 标记区分「商店回来」和「退出后重进」。
    /// `ZenGardenScreen::_setup_tutorial()` 读后清空。
    /// </summary>
    public static bool zen_store_return = false;

    //region 查询

    /// <summary>某个花园页的格位表（智慧树没有花盆，返回空数组）</summary>
    public static Vector2[] get_cells(Area area)
    {
        switch (area)
        {
            case Area.GREENHOUSE:
                return CELLS_GREENHOUSE;
            case Area.MUSHROOM:
                return CELLS_MUSHROOM;
            case Area.AQUARIUM:
                return CELLS_AQUARIUM;
            default:
                return Array.Empty<Vector2>();
        }
    }

    public static int get_cell_count(Area area)
    {
        return AREA_CELL_COUNTS[Math.Clamp((int)area, 0, AREA_CELL_COUNTS.Length - 1)];
    }

    /// <summary>该背景是否已拥有（阳光房默认拥有；智慧树买树时一并解锁）</summary>
    public static bool area_is_owned(GardenSave save, Area area)
    {
        if (area == Area.GREENHOUSE)
        {
            return true;
        }
        if (area == Area.TREE)
        {
            return save.tree_bought;
        }
        return save.owned_areas.Contains((int)area);
    }

    /// <summary>已拥有的花园页（按 阳光房 → 蘑菇园 → 水族馆 → 智慧树 的顺序）</summary>
    public static Godot.Collections.Array<int> get_owned_areas(GardenSave save)
    {
        var result = new Godot.Collections.Array<int>();
        foreach (var area in new[] { Area.GREENHOUSE, Area.MUSHROOM, Area.AQUARIUM, Area.TREE })
        {
            if (area_is_owned(save, area))
            {
                result.Add((int)area);
            }
        }
        return result;
    }

    public static bool is_nocturnal(StringName species)
    {
        foreach (var item in NOCTURNAL)
        {
            if (item == species)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>水生物种：走植物表里的 `is_aquatic` 标记（睡莲 / 缠绕水草 / 海蘑菇 / 香蒲）</summary>
    public static bool is_aquatic(StringName species)
    {
        var def = PlantRegistry.find(ModLoader.Instance.registries, species);
        return def != null && def.is_aquatic();
    }

    public static bool is_mushroom(StringName species)
    {
        var def = PlantRegistry.find(ModLoader.Instance.registries, species);
        return def != null && def.is_mushroom();
    }

    /// <summary>
    /// 这个花园收不收这株植物（原版 `Board::CanPlantAt` 的花园分支）：
    /// **只有水族馆限定水生**；阳光房与蘑菇园什么都能放（水生的在蘑菇园会配一只水盆）。
    /// </summary>
    public static bool area_accepts(Area area, StringName species)
    {
        if (species == "" || species == "pvz:sprout")
        {
            return false;
        }
        if (area == Area.AQUARIUM)
        {
            return is_aquatic(species);
        }
        if (area == Area.TREE)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// 这一页要不要摆花盆（原版 `ZenGarden::PlacePottedPlant` 的 `needPot`）：
    /// 阳光房恒有；蘑菇园只有水生植物配一盆水；水族馆一盆都不摆。
    /// </summary>
    public static bool uses_pot(Area area, bool aquatic)
    {
        return area switch
        {
            Area.GREENHOUSE => true,
            Area.MUSHROOM => aquatic,
            _ => false,
        };
    }

    /// <summary>随机物种池：全植物去掉金盏花 / 花盆 / 幼苗 / 保龄球坚果这类非花园植物</summary>
    public static StringName random_species()
    {
        var pool = new List<StringName>();
        foreach (var plant_id in PlantRegistry.get_registered_ids(ModLoader.Instance.registries))
        {
            if (plant_id == "pvz:marigold" || plant_id == "pvz:flower_pot" || plant_id == "pvz:sprout"
                || plant_id == "pvz:wall_nut_bowling" || plant_id == "pvz:explode_o_nut")
            {
                continue;
            }
            pool.Add(plant_id);
        }
        if (pool.Count == 0)
        {
            return "pvz:marigold";
        }
        return pool[(int)GD.RandRange(0, pool.Count - 1)];
    }

    /// <summary>盆栽售价（原版 `GetPlantSellPrice`）</summary>
    public static int sell_price(GodotDictionary data)
    {
        var stage = Math.Clamp(gd_int(data.GetValueOrDefault("stage", (int)Stage.SPROUT)), 0, (int)Stage.FULL);
        var species = new StringName(gd_str(data.GetValueOrDefault("species", "")));
        if (species == "pvz:marigold")
        {
            return SELL_MARIGOLD[stage];
        }
        if (stage == (int)Stage.FULL && (is_aquatic(species) || is_nocturnal(species)))
        {
            return SELL_FULL_AQUATIC_OR_NOCTURNAL;
        }
        return SELL_NORMAL[stage];
    }

    //endregion

    //region 工具栏

    /// <summary>工具栏槽位 → 工具枚举（顺序固定，见原版 `GetZenButtonRect`）</summary>
    public static readonly int[] TOOLBAR =
    {
        (int)Tool.WATERING_CAN, (int)Tool.FERTILIZER, (int)Tool.BUG_SPRAY, (int)Tool.PHONOGRAPH,
        (int)Tool.CHOCOLATE, (int)Tool.GLOVE, (int)Tool.MONEY_SIGN, (int)Tool.WHEELBARROW,
        (int)Tool.TREE_FOOD,
    };

    public static readonly Dictionary<int, string> TOOL_TEXTURES = new()
    {
        [(int)Tool.WATERING_CAN] = "res://pak/images/WateringCan.png",
        [(int)Tool.GOLD_WATERING_CAN] = "res://pak/images/WateringCanGold.png",
        [(int)Tool.FERTILIZER] = "res://pak/images/Fertilizer.png",
        [(int)Tool.BUG_SPRAY] = "res://pak/images/bug_spray.png",
        [(int)Tool.PHONOGRAPH] = "res://pak/images/Phonograph.png",
        [(int)Tool.CHOCOLATE] = "res://pak/images/chocolate.png",
        [(int)Tool.GLOVE] = "res://pak/images/Zen_GardenGlove.png",
        [(int)Tool.MONEY_SIGN] = "res://pak/images/Zen_MoneySign.png",
        [(int)Tool.WHEELBARROW] = "res://pak/images/Zen_WheelBarrow.png",
        [(int)Tool.TREE_FOOD] = "res://pak/images/TreeFood.png",
        [(int)Tool.SNAIL] = "res://pak/reanim/Stinky_turn3.png",
    };

    /// <summary>
    /// 需求图标在 `zen_need_icons.png` 里的列号（原版 `DrawImageCel` 的 cel：肥料袋 0 / 杀虫 1 / 音符 2）；
    /// 水单独用 `waterdrop.png`，不在这张图里。
    /// </summary>
    public static readonly Dictionary<int, int> NEED_ICONS = new()
    {
        [(int)Need.FERTILIZER] = 0,
        [(int)Need.BUG_SPRAY] = 1,
        [(int)Need.PHONOGRAPH] = 2,
    };

    //endregion

    //region 宽松取值（GDScript `int() / str()` 的等价物）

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
