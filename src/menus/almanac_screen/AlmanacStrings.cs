using System.Text;
using Godot;

namespace Pvz;

/// <summary>
/// 图鉴文案：直接从原版文本表 `properties/LawnStrings.txt`（`assets/text/` 的转码副本）取，
/// 并把 `{KEYWORD}` / `{STAT}` / `{FLAVOR}` / `{SHORTLINE}` 这些排版标记翻成 RichTextLabel 的 BBCode。
///
/// 原版口径（`../stabledecompile-master/Lawn/Widget/AlmanacDialog.cpp`）：
///   · 植物页只画 `[%s_DESCRIPTION]`（**不画** `_DESCRIPTION_HEADER`），
///     正文里自带「伤害 / 阳光产量 / 强度」那一行参数 + 分隔线 + 简介；
///   · 僵尸页分两段：上面 `[%s_DESCRIPTION_HEADER]`（一句话特征），下面 `[%s_DESCRIPTION]`
///     （`强度 / 弱点` 参数行 + 分隔线 + 简介）；
///   · 没遇到过的僵尸只画 `[NOT_ENCOUNTERED_YET]`（本表里只有 `..._DESCRIPTION` 一条，
///     值就是「（尚未遇到）」）。
///
/// 颜色照 `Sexy.TodLib/TodStringFile.cpp` 的 `gLawnStringFormats`：
///   `{KEYWORD}` / `{FLAVOR}` 棕 (143,67,27)、`{STAT}` 红 (204,36,29)、
///   `{NOCTURNAL}` 紫 (160,45,192)、`{AQUATIC}` 青、`{METAL}` 深红、`{NORMAL}` 回默认深蓝。
/// `{SHORTLINE}` 在原版是「透明字 + 行距 -9」的收行标记，这里直接丢掉、留下它自带的空行。
/// 其它 `{数字}` 占位符原版也认不出来（前缀匹配不上就跳过），这里同样只删不留。
/// </summary>
public static class AlmanacStrings
{
    public const string DEFAULT_COLOR = "#28325A";

    private const string BROWN = "#8F431B";
    private const string RED = "#CC241D";
    private const string PURPLE = "#A02DC0";
    private const string CYAN = "#00A8B4";
    private const string METAL = "#B02020";

    /// <summary>植物 id → 文本表里的名字段（`[NAME_DESCRIPTION]` / `[NAME_DESCRIPTION_HEADER]`）</summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> PLANT_KEYS = new()
    {
        ["pvz:peashooter"] = "PEASHOOTER",
        ["pvz:sunflower"] = "SUNFLOWER",
        ["pvz:cherry_bomb"] = "CHERRY_BOMB",
        ["pvz:wall_nut"] = "WALL_NUT",
        ["pvz:potato_mine"] = "POTATO_MINE",
        ["pvz:snow_pea"] = "SNOW_PEA",
        ["pvz:chomper"] = "CHOMPER",
        ["pvz:repeater"] = "REPEATER",
        ["pvz:puff_shroom"] = "PUFF_SHROOM",
        ["pvz:sun_shroom"] = "SUN_SHROOM",
        ["pvz:fume_shroom"] = "FUME_SHROOM",
        ["pvz:grave_buster"] = "GRAVE_BUSTER",
        ["pvz:hypno_shroom"] = "HYPNO_SHROOM",
        ["pvz:scaredy_shroom"] = "SCAREDY_SHROOM",
        ["pvz:ice_shroom"] = "ICE_SHROOM",
        ["pvz:doom_shroom"] = "DOOM_SHROOM",
        ["pvz:lily_pad"] = "LILY_PAD",
        ["pvz:squash"] = "SQUASH",
        ["pvz:threepeater"] = "THREEPEATER",
        ["pvz:tangle_kelp"] = "TANGLE_KELP",
        ["pvz:jalapeno"] = "JALAPENO",
        ["pvz:spikeweed"] = "SPIKEWEED",
        ["pvz:torchwood"] = "TORCHWOOD",
        ["pvz:tall_nut"] = "TALL_NUT",
        ["pvz:sea_shroom"] = "SEA_SHROOM",
        ["pvz:plantern"] = "PLANTERN",
        ["pvz:cactus"] = "CACTUS",
        ["pvz:blover"] = "BLOVER",
        ["pvz:split_pea"] = "SPLIT_PEA",
        ["pvz:starfruit"] = "STARFRUIT",
        ["pvz:pumpkin"] = "PUMPKIN",
        ["pvz:magnet_shroom"] = "MAGNET_SHROOM",
        ["pvz:cabbage_pult"] = "CABBAGE_PULT",
        ["pvz:flower_pot"] = "FLOWER_POT",
        ["pvz:kernel_pult"] = "KERNEL_PULT",
        ["pvz:coffee_bean"] = "COFFEE_BEAN",
        ["pvz:garlic"] = "GARLIC",
        ["pvz:umbrella_leaf"] = "UMBRELLA_LEAF",
        ["pvz:marigold"] = "MARIGOLD",
        ["pvz:melon_pult"] = "MELON_PULT",
        ["pvz:gatling_pea"] = "GATLING_PEA",
        ["pvz:twin_sunflower"] = "TWIN_SUNFLOWER",
        ["pvz:gloom_shroom"] = "GLOOM_SHROOM",
        ["pvz:cattail"] = "CATTAIL",
        ["pvz:winter_melon"] = "WINTER_MELON",
        ["pvz:gold_magnet"] = "GOLD_MAGNET",
        ["pvz:spike_rock"] = "SPIKEROCK",
        ["pvz:cob_cannon"] = "COB_CANNON",
        ["pvz:imitater"] = "IMITATER",
    };

    /// <summary>僵尸 id → 文本表里的名字段（注意几个和 id 拼写不一样：路障 / 撑杆 / 雪橇队 / 雪人 / 僵王）</summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> ZOMBIE_KEYS = new()
    {
        ["pvz:normal"] = "ZOMBIE",
        ["pvz:flag"] = "FLAG_ZOMBIE",
        ["pvz:cone"] = "CONEHEAD_ZOMBIE",
        ["pvz:pole_vaulter"] = "POLE_VAULTING_ZOMBIE",
        ["pvz:bucket"] = "BUCKETHEAD_ZOMBIE",
        ["pvz:newspaper"] = "NEWSPAPER_ZOMBIE",
        ["pvz:screen_door"] = "SCREEN_DOOR_ZOMBIE",
        ["pvz:football"] = "FOOTBALL_ZOMBIE",
        ["pvz:dancer"] = "DANCING_ZOMBIE",
        ["pvz:backup_dancer"] = "BACKUP_DANCER",
        ["pvz:ducky_tube"] = "DUCKY_TUBE_ZOMBIE",
        ["pvz:snorkel"] = "SNORKEL_ZOMBIE",
        ["pvz:zomboni"] = "ZOMBONI",
        ["pvz:bobsled"] = "ZOMBIE_BOBSLED_TEAM",
        ["pvz:dolphin_rider"] = "DOLPHIN_RIDER_ZOMBIE",
        ["pvz:jack_in_the_box"] = "JACK_IN_THE_BOX_ZOMBIE",
        ["pvz:balloon"] = "BALLOON_ZOMBIE",
        ["pvz:digger"] = "DIGGER_ZOMBIE",
        ["pvz:pogo"] = "POGO_ZOMBIE",
        ["pvz:yeti"] = "ZOMBIE_YETI",
        ["pvz:bungee"] = "BUNGEE_ZOMBIE",
        ["pvz:ladder"] = "LADDER_ZOMBIE",
        ["pvz:catapult"] = "CATAPULT_ZOMBIE",
        ["pvz:gargantuar"] = "GARGANTUAR",
        ["pvz:imp"] = "IMP",
        ["pvz:boss"] = "BOSS",
    };

    /// <summary>植物正文（BBCode；没这条返回空串，交给调用方回退旧文案表）</summary>
    public static string plant_body(StringName plant_id)
    {
        return _body(plant_id, PLANT_KEYS, "_DESCRIPTION");
    }

    /// <summary>僵尸一句话特征（BBCode；普通僵尸也有，原版照画）</summary>
    public static string zombie_header(StringName zombie_id)
    {
        return _body(zombie_id, ZOMBIE_KEYS, "_DESCRIPTION_HEADER");
    }

    /// <summary>僵尸正文（BBCode：强度 / 弱点参数行 + 分隔线 + 简介）</summary>
    public static string zombie_body(StringName zombie_id)
    {
        return _body(zombie_id, ZOMBIE_KEYS, "_DESCRIPTION");
    }

    public static bool has_plant_body(StringName plant_id)
    {
        return LawnStrings.has(_key(plant_id, PLANT_KEYS, "_DESCRIPTION"));
    }

    public static bool has_zombie_body(StringName zombie_id)
    {
        return LawnStrings.has(_key(zombie_id, ZOMBIE_KEYS, "_DESCRIPTION"));
    }

    /// <summary>「（尚未遇到）」：原版 `[NOT_ENCOUNTERED_YET]`，本表只有带 `_DESCRIPTION` 的那条</summary>
    public static string not_encountered()
    {
        return LawnStrings.get("NOT_ENCOUNTERED_YET", LawnStrings.get("NOT_ENCOUNTERED_YET_DESCRIPTION", "（尚未遇到）"));
    }

    /// <summary>标题：原版 `[SUBURBAN_ALMANAC_INDEX / _PLANTS / _ZOMBIES]`</summary>
    public static string title(int page)
    {
        var key = page == AlmanacScreen.PAGE_ZOMBIES ? "SUBURBAN_ALMANAC_ZOMBIES"
            : page == AlmanacScreen.PAGE_PLANTS ? "SUBURBAN_ALMANAC_PLANTS"
            : "SUBURBAN_ALMANAC_INDEX";
        var fallback = page == AlmanacScreen.PAGE_ZOMBIES ? "大图鉴 — 僵尸"
            : page == AlmanacScreen.PAGE_PLANTS ? "大图鉴 — 植物"
            : "大图鉴 — 目录";
        return LawnStrings.get(key, fallback);
    }

    /// <summary>去掉全部排版标记，只留字（量行高 / Label 用）</summary>
    public static string plain(string text)
    {
        var sb = new StringBuilder(text.Length);
        _walk(text, (run, _) => sb.Append(run));
        return sb.ToString();
    }

    private static string _body(StringName id, System.Collections.Generic.Dictionary<string, string> keys, string suffix)
    {
        var key = _key(id, keys, suffix);
        return LawnStrings.has(key) ? to_bbcode(LawnStrings.get(key)) : "";
    }

    private static string _key(StringName id, System.Collections.Generic.Dictionary<string, string> keys, string suffix)
    {
        var text = id.ToString();
        if (!keys.TryGetValue(text, out var name))
        {
            // 没登记的新模组植物：pvz:xxx → XXX
            name = text.Contains(':') ? text.Substring(text.IndexOf(':') + 1).ToUpperInvariant() : text.ToUpperInvariant();
        }
        return name + suffix;
    }

    /// <summary>原版排版标记 → BBCode（`{SHORTLINE}` / `{数字}` 这类标记直接删掉）</summary>
    public static string to_bbcode(string text)
    {
        var sb = new StringBuilder(text.Length + 32);
        _walk(text, (run, color) =>
        {
            if (run.Length == 0)
            {
                return;
            }
            var escaped = Escape(run);
            if (color.Length == 0)
            {
                sb.Append(escaped);
                return;
            }
            sb.Append("[color=").Append(color).Append(']').Append(escaped).Append("[/color]");
        });
        return sb.ToString();
    }

    /// <summary>逐段扫：`{XXX}` 切颜色，其它字符原样累计；回调里给出（文本段, 当前颜色）</summary>
    private static void _walk(string text, System.Action<string, string> emit)
    {
        var run = new StringBuilder();
        string color = "";
        int index = 0;
        while (index < text.Length)
        {
            char ch = text[index];
            if (ch == '{')
            {
                int close = text.IndexOf('}', index + 1);
                if (close > index)
                {
                    var name = text.Substring(index + 1, close - index - 1);
                    var next = _format_color(name);
                    if (next != color)
                    {
                        emit(run.ToString(), color);
                        run.Clear();
                        color = next;
                    }
                    index = close + 1;
                    continue;
                }
            }
            run.Append(ch);
            index++;
        }
        emit(run.ToString(), color);
    }

    private static string _format_color(string name)
    {
        switch (name)
        {
            case "KEYWORD":
            case "FLAVOR":
            case "KEYMETAL":
                return BROWN;
            case "STAT":
                return RED;
            case "NOCTURNAL":
                return PURPLE;
            case "AQUATIC":
                return CYAN;
            case "METAL":
                return METAL;
            case "NORMAL":
                return "";
            default:
                // SHORTLINE / EXTRASHORTLINE / {270} 之类：不收字，也不改颜色
                return "";
        }
    }

    private static string Escape(string run)
    {
        return run.Replace("[", "[lb]");
    }
}
