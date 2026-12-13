using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 双人对战的八项设置（模组私有，落在 `user://pvp.cfg`）。
///
/// 设置项画在设置面板「模组」页的本模组详情里（`Main._build_settings()`），
/// 改完立刻写盘；**下一局**生效（本局已经按开场那一刻的值锁死了）。
/// 不放进 `UserManager` 的存档：那套是冒险进度，模组自己的调参不该混进去。
/// </summary>
public static class PvpSettings
{
    public const string CONFIG_PATH = "user://pvp.cfg";

    private const string SECTION = "pvp";

    private const string KEY_MATCH_SECONDS = "match_seconds";

    private const string KEY_BRAIN_INTERVAL = "brain_interval";

    private const string KEY_START_GRAVES = "start_graves";

    private const string KEY_BALANCE_MODE = "balance_mode";

    private const string KEY_RESOURCE_DROP = "resource_drop";

    private const string KEY_DRAFT_MODE = "draft_mode";

    private const string KEY_EXTRA_SLOT = "extra_slot";

    private const string KEY_SCENE = "scene";

    #region 默认值

    /// <summary>死斗倒计时（秒）：到点进死斗，不是一局结束</summary>
    public const int DEFAULT_MATCH_SECONDS = 300;

    /// <summary>
    /// 墓碑产脑间隔（秒）：电视版 `GridItem` 构造里 `mLaunchRate = 3000` tick，即 30 秒一颗；
    /// 之后每颗在 `mLaunchRate - 150 ~ mLaunchRate`（28.5~30 秒）之间随机
    /// </summary>
    public const float DEFAULT_BRAIN_INTERVAL = 30.0f;

    /// <summary>
    /// 开局额外墓碑数（电视版固定那 2 座之外再加几座随机碑；0 = 电视版原样）
    /// </summary>
    public const int DEFAULT_START_GRAVES = 0;

    /// <summary>配平口径：0 = 电视版新平衡（移植基准），1 = 电视版 Legacy 旧表</summary>
    public const int DEFAULT_BALANCE_MODE = (int)PvpRules.BalanceMode.TvBalanced;

    /// <summary>资源掉落：位掩码，1 = 墓碑掉脑、2 = 向日葵死亡掉阳光、3 = 两者</summary>
    public const int DEFAULT_RESOURCE_DROP = 0;

    /// <summary>开局卡组：0 = 固定卡组直接打、1 = 先走 BP 选卡（电视版「自定义双选卡」）</summary>
    public const int DEFAULT_DRAFT_MODE = (int)DraftMode.BanPick;

    /// <summary>额外卡槽：0 = 各 5 张、1 = 各 6 张（电视版 7 包）</summary>
    public const int DEFAULT_EXTRA_SLOT = 0;

    /// <summary>
    /// 对战场景：0 = 前院白天（默认）、1 = 前院夜晚
    /// （两边 150 起手 / 无天降阳光 / 夜行植物 +25 / BP 植物先选）、2 = 泳池白天
    /// （6 行、水行要睡莲 / 池子替推车 / 每 30 秒补垫子 / 全员可下水）、3 = 泳池夜雾（2 + 1）、4 = 屋顶白天（5 行 / 第 0~3 列预铺花盆 / 屋顶清洁车 / 补花盆）
    /// </summary>
    public const int DEFAULT_SCENE = 0;

    /// <summary>墓碑产脑间隔的滑条范围（秒）：原版 30，滑条只给玩家调快调慢</summary>
    public const float BRAIN_INTERVAL_MIN = 10.0f;

    public const float BRAIN_INTERVAL_MAX = 60.0f;

    public const float BRAIN_INTERVAL_STEP = 1.0f;

    /// <summary>开局额外墓碑数的滑条范围</summary>
    public const int START_GRAVES_MIN = 0;

    public const int START_GRAVES_MAX = 3;

    #endregion

    /// <summary>死斗倒计时（秒）：打满这段时间进死斗</summary>
    public static int match_seconds = DEFAULT_MATCH_SECONDS;

    /// <summary>每座墓碑多久掉一颗脑子（秒）</summary>
    public static float brain_interval = DEFAULT_BRAIN_INTERVAL;

    /// <summary>开局额外摆几座随机墓碑（电视版固定那 2 座之外）</summary>
    public static int start_graves = DEFAULT_START_GRAVES;

    /// <summary>配平口径（`PvpRules.BalanceMode`）：卡费 / 冷却两张表二选一</summary>
    public static int balance_mode = DEFAULT_BALANCE_MODE;

    /// <summary>资源掉落位掩码（1 = 墓碑掉脑，2 = 向日葵掉阳光）</summary>
    public static int resource_drop = DEFAULT_RESOURCE_DROP;

    /// <summary>开局卡组（`DraftMode`）：固定打 or 先 BP</summary>
    public static int draft_mode = DEFAULT_DRAFT_MODE;

    /// <summary>额外卡槽（0/1）：多选一张，植物方卡槽多一格</summary>
    public static int extra_slot = DEFAULT_EXTRA_SLOT;

    /// <summary>对战场景（0 = 前院白天，1 = 前院夜晚，2 = 泳池白天）</summary>
    public static int scene = DEFAULT_SCENE;

    /// <summary>本局是不是夜晚场景（电视版 `Board::StageIsNight()`）</summary>
    public static bool is_night()
    {
        return scene == 1 || scene == 3;
    }

    /// <summary>本局是不是泳池场景（6 行、中间两行是水）</summary>
    public static bool is_pool()
    {
        return scene == 2 || scene == 3;
    }

    /// <summary>本局是不是屋顶场景（5 行、要花盆才种得下）</summary>
    public static bool is_roof()
    {
        return scene == 4;
    }

    /// <summary>本局场景 id：进关参数 / 关卡自己的 `scene_id` 都读它</summary>
    public static StringName scene_id()
    {
        if (scene == 4)
        {
            return BattleScenes.ROOF;
        }
        if (scene == 3)
        {
            return BattleScenes.FOG;
        }
        if (is_pool())
        {
            return BattleScenes.BACKYARD;
        }
        return is_night() ? BattleScenes.FRONT_NIGHT : BattleScenes.FRONT_DAY;
    }

    /// <summary>读盘：没有文件 / 读坏了就用默认值（不报错，模组设置坏掉不该挡进游戏）</summary>
    public static void load()
    {
        match_seconds = DEFAULT_MATCH_SECONDS;
        brain_interval = DEFAULT_BRAIN_INTERVAL;
        start_graves = DEFAULT_START_GRAVES;
        balance_mode = DEFAULT_BALANCE_MODE;
        resource_drop = DEFAULT_RESOURCE_DROP;
        draft_mode = DEFAULT_DRAFT_MODE;
        extra_slot = DEFAULT_EXTRA_SLOT;
        scene = DEFAULT_SCENE;

        var config = new ConfigFile();
        if (config.Load(CONFIG_PATH) != Error.Ok)
        {
            return;
        }
        var seconds = config.GetValue(SECTION, KEY_MATCH_SECONDS, DEFAULT_MATCH_SECONDS).AsInt32();
        match_seconds = _sanitize_seconds(seconds);
        // 老版本默认是 8 秒（原版实为 30）：低于下限的旧存值直接落到新默认，
        // 否则会被夹成 10 秒，看起来还是「太快」
        var stored_brain = (float)config.GetValue(SECTION, KEY_BRAIN_INTERVAL, DEFAULT_BRAIN_INTERVAL).AsDouble();
        brain_interval = stored_brain < BRAIN_INTERVAL_MIN
            ? DEFAULT_BRAIN_INTERVAL
            : Mathf.Clamp(stored_brain, BRAIN_INTERVAL_MIN, BRAIN_INTERVAL_MAX);
        start_graves = Mathf.Clamp(
            config.GetValue(SECTION, KEY_START_GRAVES, DEFAULT_START_GRAVES).AsInt32(),
            START_GRAVES_MIN, START_GRAVES_MAX);
        balance_mode = Mathf.Clamp(
            config.GetValue(SECTION, KEY_BALANCE_MODE, DEFAULT_BALANCE_MODE).AsInt32(),
            (int)PvpRules.BalanceMode.TvBalanced, (int)PvpRules.BalanceMode.Legacy);
        resource_drop = Mathf.Clamp(
            config.GetValue(SECTION, KEY_RESOURCE_DROP, DEFAULT_RESOURCE_DROP).AsInt32(), 0, 3);
        draft_mode = Mathf.Clamp(
            config.GetValue(SECTION, KEY_DRAFT_MODE, DEFAULT_DRAFT_MODE).AsInt32(),
            (int)DraftMode.Fixed, (int)DraftMode.BanPick);
        extra_slot = Mathf.Clamp(
            config.GetValue(SECTION, KEY_EXTRA_SLOT, DEFAULT_EXTRA_SLOT).AsInt32(), 0, 1);
        scene = Mathf.Clamp(
            config.GetValue(SECTION, KEY_SCENE, DEFAULT_SCENE).AsInt32(), 0, 4);
    }

    /// <summary>写盘（设置项的回调直接调；写失败只记一条警告）</summary>
    public static void save()
    {
        var config = new ConfigFile();
        config.SetValue(SECTION, KEY_MATCH_SECONDS, match_seconds);
        config.SetValue(SECTION, KEY_BRAIN_INTERVAL, brain_interval);
        config.SetValue(SECTION, KEY_START_GRAVES, start_graves);
        config.SetValue(SECTION, KEY_BALANCE_MODE, balance_mode);
        config.SetValue(SECTION, KEY_RESOURCE_DROP, resource_drop);
        config.SetValue(SECTION, KEY_DRAFT_MODE, draft_mode);
        config.SetValue(SECTION, KEY_EXTRA_SLOT, extra_slot);
        config.SetValue(SECTION, KEY_SCENE, scene);
        if (config.Save(CONFIG_PATH) != Error.Ok)
        {
            Log.Warn($"[pvp] 设置写不进 {CONFIG_PATH}，本次改动只在本次运行里有效");
        }
    }

    /// <summary>当前时长在 `MATCH_SECONDS_OPTIONS` 里的下标（不在表里就落到默认那一项）</summary>
    public static int match_option_index()
    {
        for (var index = 0; index < PvpRules.MATCH_SECONDS_OPTIONS.Length; index++)
        {
            if (PvpRules.MATCH_SECONDS_OPTIONS[index] == match_seconds)
            {
                return index;
            }
        }
        for (var index = 0; index < PvpRules.MATCH_SECONDS_OPTIONS.Length; index++)
        {
            if (PvpRules.MATCH_SECONDS_OPTIONS[index] == DEFAULT_MATCH_SECONDS)
            {
                return index;
            }
        }
        return 0;
    }

    /// <summary>手改过的配置文件只认表里那几档（免得出现「0 秒一局」这类脏值）</summary>
    private static int _sanitize_seconds(int seconds)
    {
        foreach (var option in PvpRules.MATCH_SECONDS_OPTIONS)
        {
            if (option == seconds)
            {
                return seconds;
            }
        }
        return DEFAULT_MATCH_SECONDS;
    }
}
