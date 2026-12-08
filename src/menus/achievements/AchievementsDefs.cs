using Godot;

namespace Pvz;

/// <summary>
/// 成就墙数据（原版 `Lawn/Widget/AchievementsScreen.cpp` 的 `gAchievementList`）
///
/// **顺序 = 原版 `AchievementId` 顺序 = `acheesements_icons.png` 的单元格号**，不要排序。
/// 文案取官方中文版 `LawnStrings.txt` 的 `[ACHIEVEMENT_*_TITLE]` / `[..._DESCRIPTION]`
/// （原版字符串里的手工换行已去掉，交给 212 宽的自动换行排）。
///
/// 判定需要的玩法统计（通关数、击杀数、金币……）还没移植，所以这一版一律按未达成画；
/// 将来接判定时，把达成位写进 `PlayerProfile.earned_achievements`，墙会自动亮起来。
///
/// 移植自 `src/menus/achievements/achievements_defs.gd`
/// （`extends RefCounted` / `class_name AchievementsDefs`）。
/// </summary>
public partial class AchievementsDefs : RefCounted
{
    /// <summary>图标图集 `acheesements_icons.png` 是 512x256：一格 70x70，一行 7 个（共 21 格）</summary>
    public static readonly Vector2 ICON_SIZE = new(70.0f, 70.0f);

    public const int ICON_COLUMNS = 7;

    /// <summary>原版 `DrawImage` 的目标尺寸 56x56（从 70x70 缩小画）</summary>
    public static readonly Vector2 ICON_DRAW_SIZE = new(56.0f, 56.0f);

    /// <summary>未达成图标 alpha = 32/255（原版 `SetColor(255,255,255,32)`）</summary>
    public const float ICON_LOCKED_ALPHA = 32.0f / 255.0f;

    /// <summary>
    /// 每条成就的落位：两列，起点 (120,178)，列距 290、行距 57
    /// （原版 `aImageXPos = i % 2 == 0 ? 120 : 410`、`aImageYPos = 178 + 57 * (i / 2)`）
    /// </summary>
    public static readonly Vector2 SLOT_ORIGIN = new(120.0f, 178.0f);

    public const float SLOT_COLUMN_STEP = 290.0f;
    public const float SLOT_ROW_STEP = 57.0f;

    /// <summary>文字相对图标左上角的偏移（原版 `aTextXPos = aImageXPos + 70`）</summary>
    public const float TEXT_OFFSET_X = 70.0f;

    /// <summary>名字基线相对图标顶（原版 `DrawString(name, x, aImageYPos + 16)`，y 是**基线**）</summary>
    public const float NAME_BASELINE_OFFSET = 16.0f;

    /// <summary>描述框（原版 `WriteWordWrapped(Rect(x, y + 19, 212, 60), desc, 12)`）</summary>
    public const float DESC_OFFSET_Y = 19.0f;

    public const float DESC_WIDTH = 212.0f;
    public const float DESC_HEIGHT = 60.0f;

    /// <summary>描述行距（`WriteWordWrapped` 的第三个参数是行距 12，不是字号）</summary>
    public const int DESC_LINE_HEIGHT = 12;

    /// <summary>名字 / 描述字号（原版 `FONT_DWARVENTODCRAFT15` / `FONT_DWARVENTODCRAFT12`）</summary>
    public const int NAME_FONT_SIZE = 15;

    public const int DESC_FONT_SIZE = 12;

    /// <summary>名字颜色（原版 `Color(21, 175, 0)`）</summary>
    public static readonly Color NAME_COLOR = Color.Color8(21, 175, 0);

    /// <summary>描述颜色（原版 `Color(255, 255, 255)`）</summary>
    public static readonly Color DESC_COLOR = Colors.White;

    /// <summary>一条成就：标题 + 一句说明</summary>
    public sealed class Entry
    {
        public string name;
        public string desc;
    }

    /// <summary>成就表：`name` 是标题，`desc` 是一句说明（顺序即原版 `AchievementId`）</summary>
    public static readonly Entry[] ENTRIES =
    {
        new() { name = "庭院无忧", desc = "完成冒险模式。" },
        new() { name = "葵花宝典", desc = "获得黄金向日葵奖杯。" },
        new() { name = "头脑风暴", desc = "在僵尸公敌无限模式中，突破第十关。" },
        new() { name = "瓷器太厚", desc = "在花瓶终结者无限模式中，突破第十五关。" },
        new() { name = "土豆泥", desc = "成功用土豆地雷炸飞一个僵尸。" },
        new() { name = "火爆兄弟", desc = "成功用一个樱桃炸弹同时炸死十个正常体形的僵尸。" },
        new() { name = "植物猎人", desc = "收集所有49个植物（包括商店中出售的植物）" },
        new() { name = "豌豆先生的假期", desc = "不使用任何一个类型的豌豆射手，完成一个白天泳池关卡。" },
        new() { name = "五颗星", desc = "用一个坚果撞倒5个僵尸" },
        new() { name = "空中管制", desc = "不使用任何一种投手植物，完成一个普通屋顶关卡。" },
        new() { name = "僵尸学家", desc = "发现雪人僵尸。" },
        new() { name = "铁公鸡", desc = "在单一关卡内，连续捡取30枚金币，过程中不能因有金币消失而中断。" },
        new() { name = "阳光满屋", desc = "在单一关卡内，收集8000太阳能。" },
        new() { name = "爆米花派对", desc = "在单一关卡内，使用玉米炮弹消灭两只巨人僵尸。" },
        new() { name = "全日无休", desc = "只使用蘑菇和咖啡豆，完成一个白天关卡。" },
        new() { name = "无菇之夜", desc = "不使用任何蘑菇，完成一个夜晚关卡。" },
        new() { name = "狂热死忠", desc = "完成所有20个迷你游戏。" },
        new() { name = "无懈可击", desc = "成功抵抗20波凶猛来袭的僵尸。" },
        new() { name = "天天向上", desc = "将智慧树培育至100英尺。" },
        new() { name = "大胡子模式", desc = "开启大胡子模式。" },
        new() { name = "舞者精神", desc = "魅惑领舞的舞者僵尸。" },
    };

    /// <summary>图标在图集里的单元区域（原版 `70 * (i % 7), 70 * (i / 7)`）</summary>
    public static Rect2 icon_region(int index)
    {
        var column = index % ICON_COLUMNS;
        var row = (int)((float)index / (float)ICON_COLUMNS);
        return new Rect2(new Vector2((float)column * ICON_SIZE.X, (float)row * ICON_SIZE.Y), ICON_SIZE);
    }

    /// <summary>第 index 条成就的落位（墙坐标）</summary>
    public static Vector2 entry_position(int index)
    {
        return SLOT_ORIGIN + new Vector2(
            (float)(index % 2) * SLOT_COLUMN_STEP,
            Mathf.Floor((float)index / 2.0f) * SLOT_ROW_STEP);
    }
}
