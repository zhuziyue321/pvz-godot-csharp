using Godot;
using GodotArray = Godot.Collections.Array;
using System;
using System.Collections.Generic;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 双人对战的数值表与卡表（本模组自己的一口径，核心不认识）。
///
/// 玩法参照 AndroidTV / 主机版《植物大战僵尸》的**对战模式**（`ZombieYetis/PlantsVsZombies-AndroidTV`
/// 那份反编译 TV 版里有 `对战模式`：两人各扮演植物与僵尸，僵尸方建墓碑产大脑、用大脑买僵尸，
/// 谁突破防守谁赢）。那个版本是分屏双人，本工程是单屏 + 一套鼠标，所以控制方式记在本模组里
/// （植物方鼠标 / 僵尸方键盘）。
///
/// **平衡数值照搬电视版对战表**：卡费 / 冷却抄 `Plant::GetCost()` 的 VS 分支
/// （电视版 VS 默认 `msVSShuffleMode = false`、`msVSLegacyMode = false`，所以取 `GetVSCost`）/
/// `GetVSRefreshTime()`；死斗只抄电视版实际启用的那一档 `gVSSuddenDeathMode == 1`；
/// 墓碑 350 血抄 `GridItem::TakeDamage()`，靶子被墓碑挡抄 `Projectile::FindCollisionTarget()`。
/// 电视版还有「Legacy 旧版平衡」开关，对应本模组的 `BalanceMode.Legacy`（设置里可切）。
/// 详见 `docs/模块/对战.md`。
/// </summary>
public static class PvpRules
{
    #region 场地分界

    /// <summary>
    /// 植物方最多能种到第几列（0 起，含）
    ///
    /// 电视版 `Challenge::CanPlantAt()` 是 `theGridX &lt;= 5` / 僵尸 `theGridX &gt; 5`，
    /// 即植物 6 列（0~5）、僵尸 3 列（6~8），这里照抄。
    /// </summary>
    public const int PLANT_MAX_COL = 5;

    /// <summary>僵尸方最少能从第几列放起（0 起，含）</summary>
    public const int ZOMBIE_MIN_COL = PLANT_MAX_COL + 1;

    /// <summary>
    /// 种植红线（分界）：原版 `IMAGE_WALLNUT_BOWLINGSTRIPE`（`Wallnut_bowlingstripe.png`，22×502）。
    /// 对战里 `Board::DrawBackdrop()` 的对战分支在**每张**草坪上都画这一根，落点固定 `(512, 73)`，
    /// 正好贴在第 5 / 第 6 列之间（第 6 列左沿 520），一眼看出「植物 6 列、僵尸 3 列」。
    /// </summary>
    public const string LINE_TEXTURE = "res://pak/images/Wallnut_bowlingstripe.png";

    public static readonly Vector2 LINE_POSITION = new Vector2(512.0f, 73.0f);

    #endregion

    #region 大脑与经济

    /// <summary>一颗脑子值多少（原版 `COIN_SUN` 同值 25，只是记在另一个账本上）</summary>
    public const int BRAIN_VALUE = 25;

    /// <summary>
    /// 僵尸方开局大脑：白天 50、夜晚 150（原作 `Board::InitLevel()` 623-625：
    /// `IsVSMode() && StageIsNight()` → `mSunMoney1 = mDeathMoney = 150`，只判夜不判新旧表）。
    /// </summary>
    public const int START_BRAINS = 50;

    /// <summary>夜晚对战双方 150 起手（植物方阳光 `START_SUN_NIGHT`，僵尸方大脑同数）</summary>
    public const int START_BRAINS_NIGHT = 150;

    /// <summary>植物方白天起手阳光</summary>
    public const int START_SUN = 50;

    /// <summary>植物方夜晚起手阳光（与原版 VS 夜晚一致，僵尸方同步 150）</summary>
    public const int START_SUN_NIGHT = 150;

    /// <summary>夜晚对战里夜行植物的加价（`Plant.cpp` 3023-3025：+25，只加 `IsNocturnal()`）</summary>
    public const int NIGHT_NOCTURNAL_SURCHARGE = 25;

    /// <summary>按配平口径 / 昼夜取开局脑：两套表同价（电视版只在夜晚抬到 150）</summary>
    public static int starting_brains(BalanceMode mode, bool night = false)
    {
        return night ? START_BRAINS_NIGHT : START_BRAINS;
    }

    /// <summary>
    /// BP 先手（电视版 `VSSetupMenu`）：白天僵尸先选、夜晚植物先选。
    /// 只影响「谁先禁 / 先选」，与设备分配无关。
    /// </summary>
    public static DraftSide first_side(bool night)
    {
        return night ? DraftSide.Plant : DraftSide.Zombie;
    }

    /// <summary>
    /// 对战正在跑（`PvpDirector.setup()` 置位、`_ExitTree()` 清掉）。
    ///
    /// 普通小鬼的自灭只在窗口里装：巨人扔出来的小鬼不走 `apply_vs_zombie_balance()`，
    /// 只能靠 `battle.zombie_spawned` 那一拍问这个标志。
    /// </summary>
    public static bool vs_active = false;

    /// <summary>普通小鬼 id（VS 里落地后倒计时，啃着啃着就自灭）</summary>
    public static readonly StringName IMP_ID = "pvz:imp";

    /// <summary>
    /// 对战开局初始冷却（`SeedPacket::SetPacketType()` 的 VS 分支，`SeedPacket.cpp` 182-224）。
    ///
    /// 只有「新平衡」走（`Challenge::msVSLegacyMode` 时源码直接 `return`，保留卡面冷却）。
    /// 原版单位是 tick（100/s），`mRefreshTime` 就是 `1000 / 2000 / 3500` —— 换成秒是 10 / 20 / 35：
    ///  - 小喷菇 / 普通僵尸 10 秒；
    ///  - 南瓜头 0（35 → 0，开局就能种）；
    ///  - 冰车 / 投石车 20 秒（35 → 20）；
    ///  - 路障 / 雪橇 / 潜水 / 海豚骑士 / 僵尸球 35 秒（20 → 35）；
    ///  - 夜晚的阳光菇 0（`StageIsNight()` 那一条）。
    ///
    /// 返回 -1 = 这张卡不在表里，调用方保持原冷却。
    /// </summary>
    public static float vs_initial_cooldown(StringName card_id, bool night)
    {
        switch (card_id.ToString())
        {
            case "pvz:puff_shroom":
            case "pvz:normal":
                return 10.0f;
            case "pvz:pumpkin":
                return 0.0f;
            case "pvz:zomboni":
            case "pvz:catapult":
                return 20.0f;
            case "pvz:cone":
            case "pvz:bobsled":
            case "pvz:snorkel":
            case "pvz:dolphin_rider":
            case "pvz:zomblob":
                return 35.0f;
            case "pvz:sun_shroom":
                return night ? 0.0f : -1.0f;
            default:
                return -1.0f;
        }
    }

    /// <summary>
    /// 把开局初始冷却写进一组卡槽状态（僵尸卡槽 / 植物卡槽共用；不在表里的卡原样不动）。
    /// </summary>
    public static void apply_vs_initial_cooldowns(IReadOnlyList<SeedPacketState> states, bool night)
    {
        if (states == null)
        {
            return;
        }
        foreach (SeedPacketState state in states)
        {
            if (state == null || state.card == null)
            {
                continue;
            }
            float seconds = vs_initial_cooldown(state.card.id, night);
            if (seconds >= 0.0f)
            {
                state.start_cooldown(seconds);
            }
        }
    }

    /// <summary>场上同时最多的墓碑数（含开局那几座）</summary>
    public const int MAX_GRAVES = 8;

    /// <summary>墓碑卡 id / 卡面图标（夜景关的墓碑图，单张，不是 `tombstones.png` 那张图集）</summary>
    public const string GRAVE_CARD_ID = "pvp:gravestone";

    public const string GRAVE_CARD_NAME = "墓碑";

    /// <summary>
    /// 墓碑卡的卡面图：原版 `IMAGE_MP_TOMBSTONE`（86x91，电视版解包的 `mp_tombstone.png`）。
    /// PC 的 `pak/` 里没有这张，用的是电视版那份。
    /// </summary>
    public const string GRAVE_TOMBSTONE_TEXTURE = "res://mods/pvp/assets/image/pvp/mp_tombstone.png";

    #endregion

    #region 天降脑（白天）

    /// <summary>
    /// 电视版白天对战每掉一次天降资源，同一拍掉「一阳光 + 一脑」：
    /// 阳光在 x 100~499、脑在 x 500~799（`Board::UpdateSunSpawning()` 的 VS 分支）。
    /// 本作阳光归核心的 `SkySunSpawner`，脑由导演自己按同一套节拍补 —— 所以下面这套倒计时常量
    /// 是从 `SkySunSpawner` 抄的（原作 `SUN_COUNTDOWN` / `_RANGE` / `_MAX`，100 tick 每秒）。
    /// </summary>
    public const float SKY_TICKS_PER_SECOND = 100.0f;

    public const int SKY_FIRST_MIN = 425;

    public const int SKY_FIRST_MAX = 700;

    public const int SKY_BASE = 425;

    public const int SKY_RANGE = 275;

    public const int SKY_MAX = 950;

    /// <summary>死斗期间天降间隔 ÷3（原作 `mSunCountDown /= 3`）</summary>
    public const float SKY_SUDDEN_SCALE = 3.0f;

    /// <summary>死斗每次掉两份（原作 `aSpawnCount = 2`）</summary>
    public const int SKY_SUDDEN_RUSH_COUNT = 2;

    /// <summary>脑的横向出生范围（原作 `RandRangeInt(500, 799)`）</summary>
    public const int SKY_X_MIN = 500;

    public const int SKY_X_MAX = 799;

    /// <summary>出生高度与下落时长（原版从 y=60 匀速落到地面，这里落一段就飞进计数）</summary>
    public const float SKY_START_Y = 60.0f;

    public const float SKY_FALL_SECONDS = 1.5f;

    /// <summary>下一颗的间隔（秒）：`min(950, 425 + n*10) + Rand(275)` tick，与天降阳光同一串拍子</summary>
    public static float next_sky_countdown(int fallen, RandomNumberGenerator rng)
    {
        var base_ticks = Mathf.Min(SKY_MAX, SKY_BASE + fallen * 10);
        return (float)(base_ticks + rng.RandiRange(0, SKY_RANGE - 1)) / SKY_TICKS_PER_SECOND;
    }

    #endregion

    #region 开局布置

    /// <summary>
    /// 电视版 `CutScene::PlaceLawnItems()`：第 1 行与倒数第 2 行（n-2）各送
    /// 一株产阳光植物（第 0 列，夜晚直接醒着）+ 一座墓碑（第 8 列，正好挡住那一行的靶子）。
    /// </summary>
    public static readonly int[] OPENING_ROWS = { 1, -2 };

    /// <summary>开局送的那株产阳光植物（白天向日葵；本关只有白天）</summary>
    public static readonly StringName OPENING_PLANT_ID = new StringName("pvz:sunflower");

    /// <summary>开局送的那株植物种在第几列</summary>
    public const int OPENING_PLANT_COL = 0;

    /// <summary>开局送的墓碑立在第几列（与靶子同一列，正好把靶子挡在身后）</summary>
    public const int OPENING_GRAVE_COL = 8;

    /// <summary>开局固定送的墓碑数 = [OPENING_ROWS] 的长度</summary>
    public const int OPENING_GRAVES = 2;

    #endregion

    #region 靶子与胜负

    /// <summary>
    /// 每行一个靶子（原作 `Board::AddMPTarget()` 每行立一个，5 行裁 5 个、6 行裁 6 个）
    /// </summary>
    public const int TARGET_PER_ROW = 1;

    /// <summary>靶子血量（原作头顶那个数字就是它，`mVSTargetZombieHealth` 初值）</summary>
    public const int TARGET_HP = 10;

    /// <summary>一发飞行物扣多少（原作按 10 血打十几发才穿，别让 20 伤的豌豆一发秒掉）</summary>
    public const int TARGET_DAMAGE_PER_HIT = 1;

    /// <summary>
    /// 打掉几个靶子 = 植物方胜（原作 5 行剩 ≤2 / 6 行剩 ≤3，两种行数都是打掉 3 个；
    /// 导演按 `targets_to_win(rows)` 现算，这里留常量给探针与默认值）
    /// </summary>
    public const int TARGETS_TO_WIN = 3;

    /// <summary>倒地尸体留多久（原作 `mVSTargetZombieDieCounter = 300` tick ≈ 3 秒）</summary>
    public const float TARGET_CORPSE_SECONDS = 3.0f;

    /// <summary>
    /// 靶子 reanim 的横向基准：原作 `GridToPixelX(8) + 26` —— 站在最右列里、格子中心偏右一点
    /// （不是格子左沿，也不是格子中心；靶板自己 54 宽，压在最右列的右半边）。
    /// </summary>
    public const float TARGET_X_NUDGE = 26.0f;

    /// <summary>
    /// 靶子 reanim 的纵向基准：原作 `GridToPixelY - 54`（普通僵尸是行顶 - 30，
    /// 靶子高 24 px，脚下那排靶板才落在格子下半部）。
    /// </summary>
    public const float TARGET_Y_OFFSET = 54.0f;

    /// <summary>靶子子弹框（原作 `GridItem::GetItemRect()` 的 54×97）</summary>
    public const float TARGET_RECT_W = 54.0f;

    public const float TARGET_RECT_H = 97.0f;

    /// <summary>
    /// 靶子挂在哪儿（原作 `Board::AddMPTarget()`）：
    /// `x = GridToPixelX(8) + 26 + 20 / (行数 - 行)`，`y = GridToPixelY - 54`。
    ///
    /// 那个 `20 / (行数 - 行)` 是每行的透视微调：越靠下（离镜头越近）越往右挪 4~20 px，
    /// 一列靶子站成一条朝右下斜的线，不是一根竖线。
    /// </summary>
    public static Vector2 target_origin(Rect2 cell, int lane, int rows)
    {
        var depth = rows - lane;
        var nudge = depth > 0 ? 20.0f / depth : 0.0f;
        return new Vector2(cell.Position.X + TARGET_X_NUDGE + nudge, cell.Position.Y - TARGET_Y_OFFSET);
    }

    #endregion

    #region 对战时長

    /// <summary>可选「死斗倒计时」（秒）：到点进死斗，不再是「到点判胜」</summary>
    public static readonly int[] MATCH_SECONDS_OPTIONS = { 120, 180, 240, 300 };

    /// <summary>与 [constant MATCH_SECONDS_OPTIONS] 一一对应的下拉文案</summary>
    public static readonly string[] MATCH_SECONDS_LABELS = { "2 分钟", "3 分钟", "4 分钟", "5 分钟" };

    /// <summary>场地下拉文案：下标对齐 `PvpSettings.scene`（0 = 白天、1 = 夜晚、2 = 泳池白天）</summary>
    public static readonly string[] SCENE_LABELS =
    {
        "前院白天（50 起手 / 天降阳光 / 僵尸先选）",
        "前院夜晚（两边 150 起手 / 不落阳光 / 夜行植物 +25 / 植物先选）",
        "泳池白天（6 行 / 水行要睡莲 / 池子替推车 / 每 30 秒补一张垫子）",
        "泳池夜雾（泳池规则 + 夜晚规则：150 起手 / 不落阳光 / 夜行 +25 / 植物先选）",
        "屋顶白天（5 行 / 要花盆才种得下 / 屋顶清洁车 / 每 30 秒补一张花盆）",
    };

    /// <summary>助力垫子：泳池场景每 30 秒给每行的最左空格补一张睡莲（`Challenge::UpdateVSAddPlants()` 的 `3000` tick）</summary>
    public const float UNDER_PLANT_INTERVAL_SECONDS = 30.0f;

    /// <summary>助力垫子的卡 id：泳池 `SEED_LILYPAD`</summary>
    public static readonly StringName UNDER_PLANT_ID = "pvz:lily_pad";

    /// <summary>屋顶版的同一张：`SEED_FLOWERPOT`（`Challenge::UpdateVSAddPlants()` 的屋顶分支）</summary>
    public static readonly StringName UNDER_PLANT_POT_ID = "pvz:flower_pot";

    /// <summary>
    /// 开局预铺几列垫子：泳池两行水各第 0~3 列一张睡莲（电视版 `CutScene::PlaceLawnItems()` 188-192）；
    /// 屋顶同数由关卡自己 `plant_flower_pot_columns(4)` 铺。
    /// </summary>
    public const int OPENING_UNDER_PLANT_COLUMNS = 4;

    /// <summary>死斗期冷却缩短的倍数（原作：冷却 /3）</summary>
    public const float SUDDEN_DEATH_COOLDOWN_SCALE = 3.0f;

    #endregion

    #region 僵尸卡

    /// <summary>卡槽里的一张卡：墓碑卡与僵尸卡共用这一份结构</summary>
    public sealed class CardSpec
    {
        /// <summary>卡片定义（卡面 / 价格都从它读）</summary>
        public CardDef card = null;

        /// <summary>僵尸 id；墓碑卡为空</summary>
        public StringName zombie_id = "";

        /// <summary>禁卡 / 冷却规则用的键（僵尸 id，或墓碑卡的 `GRAVE_KEY`）</summary>
        public StringName key = "";

        /// <summary>是不是墓碑卡</summary>
        public bool is_grave = false;

        /// <summary>价格（大脑）</summary>
        public int cost = 0;

        /// <summary>用掉之后的冷却（秒）</summary>
        public float cooldown = 0.0f;
    }

    /// <summary>
    /// 僵尸方的卡：直接按 [param zombie_ids] 的顺序建（BP 选到什么就是什么，不塞固定卡）。
    ///
    /// 价 / 冷却按 `BalanceMode` 取电视版两张表之一：
    /// `TvBalanced`（默认）= `GetVSCost` / `GetVSRefreshTime`，`Legacy` = `GetVSCostLegacy` /
    /// `GetVSRefreshTimeLegacy`。卡面缩放 / 落点始终从本体 `ZombieCardData.CARDS`（或模组卡面行）读，美术口径只有一份。
    ///
    /// [param zombie_ids] 为空 = 没走 BP（固定卡组兜底）：墓碑 + [member DEFAULT_ZOMBIE_IDS]，
    /// 与电视版「随机对战」那张默认牌面同序。
    ///
    /// 没登记的僵尸（模组关掉了 `pvz:normal` 之类）跳过并记警告，不挡整张表。
    /// </summary>
    public static List<CardSpec> build_cards(ModRegistries registries, BalanceMode mode,
        IReadOnlyList<StringName> zombie_ids = null)
    {
        var specs = new List<CardSpec>();
        var ids = zombie_ids;
        if (ids == null || ids.Count == 0)
        {
            specs.Add(make_grave_spec());
            ids = DEFAULT_ZOMBIE_IDS;
        }
        foreach (var zombie_id in ids)
        {
            var spec = make_card_spec(registries, zombie_id, mode);
            if (spec != null)
            {
                specs.Add(spec);
            }
        }
        return specs;
    }

    /// <summary>
    /// 按卡 id 建一张对战卡：墓碑（[member GRAVE_KEY]）走墓碑那一支，其余按僵尸 id。
    /// BP 池、卡槽、界面共用这一条入口。
    /// </summary>
    public static CardSpec make_card_spec(ModRegistries registries, StringName id, BalanceMode mode)
    {
        return id == GRAVE_KEY ? make_grave_spec() : make_zombie_spec(registries, id, mode);
    }

    /// <summary>
    /// 墓碑卡：底板是僵尸种子包，卡面是 `IMAGE_MP_TOMBSTONE` 单图 ——
    /// 原版 `DrawSeedType()` 里 `SEED_ZOMBIE_GRAVESTONE` 走
    /// `TodDrawImageCelScaledF(IMAGE_MP_TOMBSTONE, x + offsetX*s, y + (offsetY+1)*s, 0, 0, s, s)`，
    /// 而 `SEED_ZOMBIE_GRAVESTONE` 不在 switch 表里，落的是默认档 `0.5 / (5, 9)`：
    /// 于是图落在 `(5*0.5, (8+1)*0.5) = (2.5, 4.5)`、缩放 0.5。
    /// </summary>
    public static CardSpec make_grave_spec()
    {
        var grave = new CardDef
        {
            id = GRAVE_CARD_ID,
            display_name = GRAVE_CARD_NAME,
            // 僵尸方的卡：底板走 `IMAGE_ZOMBIE_SEEDPACKET`（紫框 + 墓地 + 右下脑子 + 底部价框）
            kind = CardDef.Kind.ZOMBIE,
            sun_cost = TV_GRAVE_COST,
            seed_body_texture = GRAVE_TOMBSTONE_TEXTURE,
            seed_body_scale = 0.5f,
            seed_body_offset = new Vector2(2.5f, 4.5f),
        };
        return new CardSpec
        {
            card = grave,
            key = GRAVE_KEY,
            is_grave = true,
            cost = TV_GRAVE_COST,
            cooldown = TV_GRAVE_COOLDOWN,
        };
    }

    /// <summary>固定卡组的五只僵尸（BP 没结果时兜底）</summary>
    public static readonly StringName[] DEFAULT_ZOMBIE_IDS =
    {
        new StringName("pvz:normal"),
        new StringName("pvz:cone"),
        new StringName("pvz:pole_vaulter"),
        new StringName("pvz:bucket"),
        new StringName("pvz:football"),
    };

    /// <summary>两张电视版表里都没登记的僵尸（只可能是模组新加的）按原作 MP 默认档 750（= 7.5 秒）</summary>
    public const float ZOMBIE_DEFAULT_COOLDOWN = 7.5f;

    #region 旗帜卡 = 一波

    /// <summary>普通僵尸（旗帜波里打底的那只，原作 `PutZombieInWave(ZOMBIE_NORMAL, ...)`）</summary>
    public static readonly StringName NORMAL_ID = new StringName("pvz:normal");

    /// <summary>旗帜僵尸（对战里这张卡放的不是「一只」而是「一波」）</summary>
    public static readonly StringName FLAG_ID = new StringName("pvz:flag");

    /// <summary>飞贼：原作 `PickZombieType()` 里和旗帜一起跳过（它要落点，不进普通出怪队列）</summary>
    public static readonly StringName BUNGEE_ID = new StringName("pvz:bungee");

    /// <summary>一波里打底的普通僵尸只数上限（原作 `aPlainZombiesNum = min(aZombiePoints, 8)`）</summary>
    public const int VS_FLAG_PLAIN_MAX = 8;

    /// <summary>旗帜波的点数倍数（原作 `aZombiePoints *= 2.5f`）</summary>
    public const float VS_FLAG_POINT_SCALE = 2.5f;

    /// <summary>同一波里相邻两只的入场间隔（原作逐只 `AddZombie`，这里补一点错开，免得叠成一摞）</summary>
    public const float VS_FLAG_STAGGER_SECONDS = 0.08f;

    /// <summary>同一波里的横向错开范围（原作 `AddZombie` 自带随机落点，这里只补一点抖动）</summary>
    public const float VS_FLAG_SPAWN_JITTER_MIN = -20.0f;

    public const float VS_FLAG_SPAWN_JITTER_MAX = 60.0f;

    /// <summary>
    /// 第 `wave_index` 波（0 起）的点数：原作 `Board::PickZombieWaves()` 里
    /// 「非冒险 / 非生存」那条分支 `aZombiePoints = aWave / 3 + 1`。
    /// </summary>
    public static int flag_wave_points(int wave_index)
    {
        return Mathf.Max(0, wave_index) / 3 + 1;
    }

    /// <summary>
    /// 一波旗帜僵尸的编制（原作 `PickZombieWaves()` 的 `aIsFlagWave` 分支）：
    /// `min(points, 8)` 只普通僵尸 + 1 只**旗帜僵尸** + 用 `points × 2.5` 点数按出怪权重买来的僵尸
    /// （`PutZombieInWave()` / `PickZombieType()`：权重 `mPickWeight`、按 `mZombieValue` 扣点数，
    /// 点数买不起就停）。旗帜 / 飞贼两条照原作从加权表里剔掉。
    ///
    /// 电视版 VS 里 `Board::IsFlagWave()` 对 `GAMEMODE_MP_VS` 直接 `return true`，
    /// 所以**每一波都是旗帜波**，这套编制就是「放一次旗子放出来的一波」。
    /// 候选池 = 对战僵尸池（原作是 `mZombieAllowed`，即这一关允许出的所有僵尸）。
    /// </summary>
    public static List<StringName> build_flag_wave(int wave_index, ModRegistries registries,
        IReadOnlyList<StringName> pool = null)
    {
        var roster = new List<StringName>();
        var points = flag_wave_points(wave_index);
        var plain = Mathf.Min(points, VS_FLAG_PLAIN_MAX);
        for (var i = 0; i < plain; i++)
        {
            roster.Add(NORMAL_ID);
        }
        roster.Add(FLAG_ID);

        var budget = (int)Mathf.Floor(points * VS_FLAG_POINT_SCALE);
        var ids = pool != null && pool.Count > 0 ? pool : PvpDraftRules.ZOMBIE_POOL_ORDER;
        var candidates = new List<ZombieDef>();
        var weights = new List<int>();
        var guard = 0;
        while (budget > 0 && guard++ < 64)
        {
            candidates.Clear();
            weights.Clear();
            foreach (var id in ids)
            {
                if (id == FLAG_ID || id == BUNGEE_ID)
                {
                    continue;
                }
                var def = registries != null ? ZombieRegistry.find(registries, id) : null;
                if (def == null || def.pick_weight <= 0 || def.value <= 0 || def.value > budget)
                {
                    continue;
                }
                candidates.Add(def);
                weights.Add(def.pick_weight);
            }
            if (candidates.Count == 0)
            {
                break;
            }
            var pick = _pick_weighted(candidates, weights);
            roster.Add(pick.id);
            budget -= pick.value;
        }
        if (roster.Count == plain + 1 && budget > 0)
        {
            // 池子里一个能买的都没有（模组把权重都清成 0 之类）：按点数补普通僵尸，别放出一只空波
            for (var i = 0; i < budget; i++)
            {
                roster.Add(NORMAL_ID);
            }
        }
        return roster;
    }

    private static ZombieDef _pick_weighted(List<ZombieDef> candidates, List<int> weights)
    {
        var total = 0;
        foreach (var weight in weights)
        {
            total += weight;
        }
        var roll = total > 0 ? (int)GD.RandRange(0, total - 1) : 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            roll -= weights[i];
            if (roll < 0)
            {
                return candidates[i];
            }
        }
        return candidates[candidates.Count - 1];
    }

    #endregion

    /// <summary>
    /// 单张僵尸卡：卡面 / 价 / 冷却一起给定（BP 池与固定卡组共用这一条，
    /// 没登记的僵尸返回 null 并记警告，不挡整张表）。
    /// </summary>
    public static CardSpec make_zombie_spec(ModRegistries registries, StringName zombie_id, BalanceMode mode)
    {
        var def = ZombieRegistry.find(registries, zombie_id);
        if (def == null)
        {
            Log.Warn($"[pvp] 僵尸 {zombie_id} 没有登记，对战卡槽里少一张");
            return null;
        }
        var row = _zombie_row(zombie_id);
        if (row == null)
        {
            Log.Warn($"[pvp] {zombie_id} 没有卡面行（本体 ZombieCardData / 模组 PvpExtraZombies 都没登记），对战卡槽里少一张");
            return null;
        }
        var cost = row[0].AsInt32();
        var cooldown = ZOMBIE_DEFAULT_COOLDOWN;
        var table = mode == BalanceMode.Legacy ? LEGACY_ZOMBIE_BALANCE : TV_ZOMBIE_BALANCE;
        if (table.TryGetValue(zombie_id, out var tv))
        {
            cost = tv.Cost;
            cooldown = tv.Cooldown;
        }
        // 卡面口径整行走卡面行（本体 `ZombieCardData.CARDS` / 模组 `PvpExtraZombies.CARD_ROWS`）：
        // `[阳光价, 缩放, 落点, 可选画布锚点, 可选定格动作]`
        // （撑杆跳 `anim_walk`、跳跳 `anim_pogo`、冰车 `drive` + 画布 x=140、巨人画布 y=60 —— 全在原版
        // `MakeCachedZombieFrame()` 的特例里）。只取前三项会让这些僵尸退回默认 idle / (40,40) 画布。
        var canvas = row.Count > 3 ? row[3].AsVector2() : Vector2.Zero;
        var pose = row.Count > 4 ? row[4].AsStringName() : default;
        var card = CardDef.from_zombie_def(def, cost, row[1].AsSingle(), row[2].AsVector2(), canvas, pose);
        card.refresh_seconds = cooldown;
        return new CardSpec
        {
            card = card,
            zombie_id = zombie_id,
            key = zombie_id,
            cost = cost,
            cooldown = cooldown,
        };
    }

    /// <summary>僵尸的卡面行：先查对战模组自带的扩展僵尸（`PvpExtraZombies.CARD_ROWS`），再查本体卡表</summary>
    private static GodotArray _zombie_row(StringName zombie_id)
    {
        GodotArray extra = PvpExtraZombies.find_card_row(zombie_id);
        if (extra != null)
        {
            return extra;
        }
        foreach (Variant key in ZombieCardData.CARDS.Keys)
        {
            if (key.AsStringName() == zombie_id)
            {
                return ZombieCardData.CARDS[key].AsGodotArray();
            }
        }
        return null;
    }

    #endregion

    #region 电视版对战配平（移植自 ZombieYetis / PlantsVsZombies-AndroidTV）

    /// <summary>
    /// 配平口径（对应原作 `Challenge::msVSLegacyMode`）：
    /// `TvBalanced` = 电视版现行表（默认，`GetVSCost` + `GetVSRefreshTime`；电视版进 VS 页会把
    /// `msVSShuffleMode` / `msVSLegacyMode` 都清成 false，所以不洗牌、不走 shuffle 价格）；
    /// `Legacy` = 电视版「旧版平衡」开关（`GetVSCostLegacy` / `GetVSRefreshTimeLegacy`）。
    /// 两者都是电视版口径，区别只是新旧两张表。
    /// </summary>
    public enum BalanceMode
    {
        TvBalanced = 0,
        Legacy = 1,
    }

    /// <summary>
    /// 死斗（电视版实际只开这一个口径：`gVSSuddenDeathMode == 1`，300 秒后进入）：
    /// 产资源卡停用 + 卡冷却缩短 + 每次掉落双份 + 阳光 / 脑的间隔 ÷3。
    /// 原作里的 0 禁卡、2 点名爆炸是同一开关的另外两档，电视版没用，这里不做。
    /// </summary>

    /// <summary>墓碑卡在禁卡表里的键（它不是僵尸 id，单独占一个）</summary>
    public static readonly StringName GRAVE_KEY = new StringName("pvp:gravestone");

    /// <summary>
    /// 产资源卡（原作 `Challenge::IsMPResourceProducer`）：
    /// 向日葵 / 阳光菇 / 双胞向日葵 / 阳光豆 / 墓碑。死斗时停用。
    /// </summary>
    public static readonly StringName[] RESOURCE_CARDS =
    {
        new StringName("pvz:sunflower"),
        new StringName("pvz:sun_shroom"),
        new StringName("pvz:twin_sunflower"),
        new StringName("pvz:sun_bean"),
        GRAVE_KEY,
    };

    /// <summary>
    /// 防守型植物（原作 `Plant::IsDefender`）：死斗里不缩它们的冷却。
    /// 原作列表是 坚果 / 高坚果 / 南瓜头 / 甜薯 / 花生 / 树脂投手，本作只落地了前三张。
    /// </summary>
    public static readonly HashSet<StringName> DEFENDER_CARDS = new HashSet<StringName>
    {
        new StringName("pvz:wall_nut"),
        new StringName("pvz:tall_nut"),
        new StringName("pvz:pumpkin"),
        new StringName("pvz:sweet_potato"),
        new StringName("pvz:peanut"),
        new StringName("pvz:endurian"),
        // 僵尸方的盾：原作单独判 `SEED_ZOMBIE_TRASHCAN` / `SEED_ZOMBIE_SCREEN_DOOR`
        new StringName("pvp:trash_can"),
        new StringName("pvz:screen_door"),
    };

    /// <summary>
    /// 一次性 / 灰烬植物（原作死斗里冷却只 /2 的那批）：
    /// 土豆雷、窝瓜、樱桃、辣椒、毁灭菇、冰菇、冰莴苣、墨西哥辣椒
    /// </summary>
    public static readonly HashSet<StringName> INSTANT_CARDS = new HashSet<StringName>
    {
        new StringName("pvz:potato_mine"),
        new StringName("pvz:squash"),
        new StringName("pvz:cherry_bomb"),
        new StringName("pvz:jalapeno"),
        new StringName("pvz:doom_shroom"),
        new StringName("pvz:ice_shroom"),
        new StringName("pvz:iceberg_lettuce"),
        new StringName("pvz:chilly_pepper"),
    };

    /// <summary>
    /// 电视版现行对战表（`Plant::GetCost()` 的 VS 分支：`GetVSCost` + `GetVSRefreshTime`）
    ///
    /// 电视版进入 VS 页时把两个开关都清掉（`ChallengeScreen.cpp` 的 `CHALLENGE_PAGE_VS`：
    /// `msVSShuffleMode = false; msVSLegacyMode = false;`），所以默认是「新平衡、不洗牌」。
    /// `GetVSCost` 的 default 分支会回落到 `GetVSCostLegacy`，所以灯龙草 / 三线 / 杨桃 / 大蒜 / 咖啡豆
    /// 那几张也按旧表的数走（`GetVSCostLegacy` 有专门的档）。
    ///
    /// **只列「与冒险价 / 冒险冷却不同」的卡**：没列到的卡 TV 也是落 `mSeedCost` / `mRefreshTime`，
    /// 也就是卡面自带的值，所以 `apply_vs_plant_balance()` 未命中就原样返回 —— 与源码等价。
    /// 固定八张仍然全列出来，方便对表。
    /// </summary>
    public static readonly Dictionary<StringName, (int Cost, float Refresh)> TV_PLANT_BALANCE =
        new Dictionary<StringName, (int, float)>
        {
            // ── 固定卡组的八张 ──
            { new StringName("pvz:sunflower"), (50, 7.5f) },     // 50 / 7.5s（未列，落 mSeedCost / mRefreshTime）
            { new StringName("pvz:peashooter"), (75, 7.5f) },    // 100 → 75
            { new StringName("pvz:wall_nut"), (50, 30.0f) },     // 未列，落 mSeedCost 50 / 3000
            { new StringName("pvz:potato_mine"), (50, 30.0f) },  // 25 → 50
            { new StringName("pvz:snow_pea"), (125, 7.5f) },     // 150 → 125
            { new StringName("pvz:cherry_bomb"), (150, 6.0f) },  // 未列，落 150；冷却 6000（50s → 6s）
            { new StringName("pvz:repeater"), (150, 15.0f) },    // 旧表 150；冷却 1500（7.5s → 15s）
            { new StringName("pvz:chomper"), (150, 7.5f) },      // 未列，落 mSeedCost 150 / mRefreshTime 7.5s
            // ── BP 池里其余会变价的 ──
            { new StringName("pvz:puff_shroom"), (0, 15.0f) },    // 1600（7.5 → 15）
            { new StringName("pvz:grave_buster"), (50, 30.0f) },  // 75 → 50；旧表 3000
            { new StringName("pvz:ice_shroom"), (25, 6.0f) },     // 75 → 25；6000
            { new StringName("pvz:doom_shroom"), (175, 6.0f) },   // 125 → 175；6000
            { new StringName("pvz:squash"), (100, 30.0f) },       // 75 → 100（旧表 75，新表专门削弱）；3000
            { new StringName("pvz:threepeater"), (200, 15.0f) },  // 未列，落旧表 200；1500
            { new StringName("pvz:tangle_kelp"), (50, 7.5f) },    // 25 → 50
            { new StringName("pvz:jalapeno"), (125, 6.0f) },      // 6000
            { new StringName("pvz:spikeweed"), (75, 30.0f) },     // 100 → 75；3000
            { new StringName("pvz:torchwood"), (125, 7.5f) },     // 未列，落旧表 125
            { new StringName("pvz:tall_nut"), (100, 30.0f) },     // 125 → 100
            { new StringName("pvz:cactus"), (175, 15.0f) },       // 100 → 175；1500
            { new StringName("pvz:blover"), (50, 7.5f) },         // 100 → 50
            { new StringName("pvz:split_pea"), (100, 7.5f) },     // 125 → 100
            { new StringName("pvz:starfruit"), (175, 15.0f) },    // 未列，落旧表 175；1500
            { new StringName("pvz:pumpkin"), (75, 30.0f) },       // 125 → 75
            { new StringName("pvz:cabbage_pult"), (75, 15.0f) },  // 100 → 75；1500
            { new StringName("pvz:kernel_pult"), (50, 15.0f) },   // 100 → 50；1500
            { new StringName("pvz:garlic"), (75, 7.5f) },         // 未列，落旧表 75
            { new StringName("pvz:umbrella_leaf"), (75, 30.0f) }, // 100 → 75；3000
            { new StringName("pvz:melon_pult"), (200, 15.0f) },   // 300 → 200；1500
            { new StringName("pvz:coffee_bean"), (25, 7.5f) },    // 未列，落旧表 25
        };

    /// <summary>
    /// 电视版「旧版平衡」开关（`GetVSCostLegacy` / `GetVSRefreshTimeLegacy`）。
    /// 同样只列与冒险值不同的卡；`mSeedCost` 之外，旧表的冷却覆盖只有
    /// 樱桃 / 冰菇 / 毁灭菇 / 辣椒 6s、墓碑吞噬 / 窝瓜 30s、三线 / 杨桃 / 西瓜 15s。
    /// </summary>
    public static readonly Dictionary<StringName, (int Cost, float Refresh)> LEGACY_PLANT_BALANCE =
        new Dictionary<StringName, (int, float)>
        {
            { new StringName("pvz:cherry_bomb"), (150, 6.0f) },
            { new StringName("pvz:ice_shroom"), (75, 6.0f) },
            { new StringName("pvz:doom_shroom"), (125, 6.0f) },
            { new StringName("pvz:jalapeno"), (125, 6.0f) },
            { new StringName("pvz:grave_buster"), (75, 30.0f) },
            { new StringName("pvz:squash"), (75, 30.0f) },
            { new StringName("pvz:threepeater"), (200, 15.0f) },
            { new StringName("pvz:starfruit"), (175, 15.0f) },
            { new StringName("pvz:melon_pult"), (300, 15.0f) },
            { new StringName("pvz:garlic"), (75, 7.5f) },
            { new StringName("pvz:cactus"), (100, 7.5f) },
            { new StringName("pvz:torchwood"), (125, 7.5f) },
            { new StringName("pvz:repeater"), (150, 7.5f) },
            { new StringName("pvz:coffee_bean"), (25, 7.5f) },
        };

    /// <summary>
    /// 电视版僵尸卡（`GetVSCost` + `GetVSRefreshTime`，不洗牌）。
    /// 顺序无意义（卡槽顺序由 BP 或 `DEFAULT_ZOMBIE_IDS` 定）。
    ///
    /// 全部 27 只都是 `Challenge::IsMPSeedType()` 认的 MP 池（所有僵尸种子），
    /// 价 / 冷却照抄源码，注释里写了来源档位。
    ///
    /// **冷却单位**：源码 `mRefreshTime` 是 1/100 秒（`SeedPacket::Update()` 每拍 +1），
    /// 所以 750 → 7.5 秒、1500 → 15 秒、3000 → 30 秒、6000 → 60 秒；表里直接存秒。
    /// </summary>
    public static readonly Dictionary<StringName, (int Cost, float Cooldown)> TV_ZOMBIE_BALANCE =
        new Dictionary<StringName, (int, float)>
        {
            { new StringName("pvz:normal"), (25, 15.0f) },       // 旧表 25；1500（源码注释 7.5 → 15）
            { new StringName("pvz:cone"), (50, 30.0f) },         // 75 → 50；新表没列，落旧表 3000
            { new StringName("pvz:bucket"), (100, 30.0f) },      // 未列，落旧表 100；3000
            { new StringName("pvz:screen_door"), (100, 15.0f) }, // 旧表 100；旧表 1500（7.5 → 15）
            { new StringName("pvz:pole_vaulter"), (75, 30.0f) }, // 100 → 75；3000
            { new StringName("pvz:football"), (150, 30.0f) },    // 旧表 150；3000
            { new StringName("pvz:dancer"), (125, 30.0f) },      // 150 → 125；3000
            { new StringName("pvz:imp"), (25, 30.0f) },          // 25；3000
            { new StringName("pvz:balloon"), (100, 30.0f) },     // 100；3000
            { new StringName("pvz:digger"), (125, 30.0f) },      // 150 → 125；3000
            { new StringName("pvz:ladder"), (125, 30.0f) },      // 150 → 125；3000
            { new StringName("pvz:bungee"), (125, 30.0f) },      // 旧表 125；3000
            { new StringName("pvz:gargantuar"), (200, 60.0f) },  // 250 → 200；6000
            { new StringName("pvz:snorkel"), (25, 15.0f) },      // 125 → 25；1500（7.5 → 15）
            { PvpExtraZombies.TRASH_CAN, (25, 30.0f) },    // 50 → 25；未列入新表，落旧表 3000
            { PvpExtraZombies.SUPER_FAN_IMP, (25, 15.0f) }, // 与小鬼同档 25；1500（7.5 → 15）
            { new StringName("pvz:flag"), (175, 30.0f) },        // 300 → 175；新表没列 FLAG，落旧表 3000
            // ── 电视版 VS 池补的六只（新表 2926 `GetVSCost` / 3061 `GetVSRefreshTime`）──
            { new StringName("pvz:newspaper"), (50, 15.0f) },    // 新表没列价 / 冷却 → 落旧表 50 / 1500（7.5 → 15）
            { new StringName("pvz:pogo"), (125, 60.0f) },        // 225 → 125；冷却没列 → 落旧表 6000
            { new StringName("pvz:zomboni"), (125, 60.0f) },     // 175 → 125；冷却没列 → 落旧表 6000
            { new StringName("pvz:jack_in_the_box"), (100, 15.0f) }, // 价没列 → 落旧表 100；冷却 1500（30 → 15）
            { new StringName("pvz:catapult"), (100, 60.0f) },    // 200 → 100；冷却没列 → 落旧表 6000
            { new StringName("pvz:yeti"), (50, 30.0f) },         // 50；3000
            { new StringName("pvz:bobsled"), (50, 30.0f) },      // 50；3000
            { new StringName("pvz:dolphin_rider"), (75, 30.0f) }, // 75；3000
            // 两只植物头僵尸（窝瓜 / 辣椒）：新表 `GetVSCost` 2961-2965 = 75、2993-2995 = 125；
            // 冷却 `GetVSRefreshTime` 3076 → 1500、3089 → 3000
            { new StringName("pvz:squash_head"), (75, 15.0f) },
            { new StringName("pvz:jalapeno_head"), (125, 30.0f) },
            // 杰克逊：新表 `GetVSCost` 3000-3002 = 150（与双发 / 巨人头同档）；
            // 冷却 `GetVSRefreshTime` 3104-3107 = 6000（60 秒）
            { PvpExtraZombies.JACKSON, (150, 60.0f) },
            // 鸽子喂食者：`GetVSCost` 2981 = 100；`GetVSRefreshTime` 3101 = 3000（30 秒）
            { PvpExtraZombies.PIGEON_FEEDER, (100, 30.0f) },
        };

    /// <summary>
    /// 电视版「旧版平衡」（`GetVSCostLegacy` / `GetVSRefreshTimeLegacy`）。
    /// 旧表里僵尸默认冷却 750（= 7.5 秒，`IsMPSeedType` 分支的 default），只有几张按 1500 / 3000 / 6000 分档。
    /// 小飞 / 气球 / 潜水在旧表里没有专门的价格档，落 `mSeedCost`（本作即卡面价），冷却按 MP 默认 750。
    /// </summary>
    public static readonly Dictionary<StringName, (int Cost, float Cooldown)> LEGACY_ZOMBIE_BALANCE =
        new Dictionary<StringName, (int, float)>
        {
            { new StringName("pvz:normal"), (25, 7.5f) },
            { new StringName("pvz:cone"), (75, 30.0f) },
            { new StringName("pvz:bucket"), (100, 30.0f) },
            { new StringName("pvz:screen_door"), (100, 15.0f) },
            { new StringName("pvz:pole_vaulter"), (100, 30.0f) },
            { new StringName("pvz:football"), (150, 30.0f) },
            { new StringName("pvz:dancer"), (150, 30.0f) },
            { new StringName("pvz:imp"), (50, 7.5f) },           // 旧表未列 → mSeedCost 50 / 750
            { new StringName("pvz:balloon"), (150, 7.5f) },      // 同上（卡面 150）
            { new StringName("pvz:digger"), (150, 30.0f) },
            { new StringName("pvz:ladder"), (150, 30.0f) },
            { new StringName("pvz:bungee"), (125, 30.0f) },
            { new StringName("pvz:gargantuar"), (250, 60.0f) },
            { new StringName("pvz:snorkel"), (100, 7.5f) },      // 旧表未列 → 卡面 100 / 750
            { PvpExtraZombies.TRASH_CAN, (50, 30.0f) },    // 旧表 50；旧表 3000
            { PvpExtraZombies.SUPER_FAN_IMP, (50, 7.5f) }, // 旧表未列 → 卡面 50 / 750
            { new StringName("pvz:flag"), (300, 30.0f) },        // 旧表 300；旧表 3000
            // ── 电视版 VS 池补的六只（旧表 2833 `GetVSCostLegacy` / 2880 `GetVSRefreshTimeLegacy`）──
            { new StringName("pvz:newspaper"), (50, 15.0f) },    // 旧表 50；1500
            { new StringName("pvz:pogo"), (225, 60.0f) },        // 旧表 225；6000
            { new StringName("pvz:zomboni"), (175, 60.0f) },     // 旧表 175；6000
            { new StringName("pvz:jack_in_the_box"), (100, 30.0f) }, // 旧表 100；3000
            { new StringName("pvz:catapult"), (200, 60.0f) },    // 旧表 200；6000
            // 雪人 / 雪橇 / 海豚在旧表里只走 mSeedCost + MP 默认 750；电视版二进制没暴露这三行的
            // mSeedCost，卡面价按新表同值（50 / 50 / 75）填，换到真值只需改 `ZombieCardData`
            { new StringName("pvz:yeti"), (50, 7.5f) },
            { new StringName("pvz:bobsled"), (50, 7.5f) },
            { new StringName("pvz:dolphin_rider"), (75, 7.5f) },
            // 两只植物头僵尸：旧表价没列 → 落 `mSeedCost`（二进制里取不到，按卡面 75 / 125 填）；
            // `IsMPSeedType` 分支的默认冷却 750（= 7.5 秒）
            { new StringName("pvz:squash_head"), (75, 7.5f) },
            { new StringName("pvz:jalapeno_head"), (125, 7.5f) },
            // 杰克逊旧表没列（`GetVSCostLegacy` / `GetVSRefreshTimeLegacy` 都只到植物头为止）：
            // 价落卡面 150，冷却按 `IsMPSeedType` 分支的默认 750（7.5 秒）
            { PvpExtraZombies.JACKSON, (150, 7.5f) },
            // 鸽子喂食者旧表同样没列：价落卡面 100，冷却 7.5 秒
            { PvpExtraZombies.PIGEON_FEEDER, (100, 7.5f) },
        };

    /// <summary>墓碑卡：50 脑 / 7.5s（原作 `SEED_ZOMBIE_GRAVESTONE` 走 MP 默认 750）</summary>
    public const int TV_GRAVE_COST = 50;

    public const float TV_GRAVE_COOLDOWN = 7.5f;

    /// <summary>墓碑血量（原作 `mVSGraveStoneHealth` 初值 350；特殊墓碑 +70×层数）</summary>
    public const int GRAVE_HP = 350;

    public const int GRAVE_SPECIAL_HP_PER_LEVEL = 70;

    /// <summary>墓碑被打时「刚挨了一发」的闪白秒数（原作 `mGraveJustGotShotCounter = 25` tick）</summary>
    public const float GRAVE_FLASH_SECONDS = 0.25f;

    /// <summary>
    /// 墓碑产脑的初始延迟下限（原作 `GridItem` 构造：`mLaunchCounter = RandRangeInt(300, mLaunchRate / 2)`，
    /// 300 tick = 3 秒；上限是产脑间隔的一半）
    /// </summary>
    public const float GRAVE_BRAIN_FIRST_MIN = 3.0f;

    /// <summary>
    /// 产脑节拍的随机抖动（原作 `UpdateMPGraveStone()`：`mLaunchCounter = RandRangeInt(mLaunchRate - 150, mLaunchRate)`，
    /// 150 tick = 1.5 秒，只会变快不会变慢）
    /// </summary>
    public const float GRAVE_BRAIN_JITTER = 1.5f;

    /// <summary>
    /// 对战墓碑的碑身动画（电视版 `REANIM_VS_GRAVESTONE`；从 `PvZ-TV-v3227`
    /// 的 `assets/files/compiled/reanim/VSgravestone.reanim` 转 XML 后 R2Ga 烘出）。
    /// 只有对战用：单机 / 迷你游戏的 4 行静态墓碑仍走 `GraveStone` 的贴图。
    /// </summary>
    public const string GRAVE_SCENE = "res://mods/pvp/assets/reanim/pvp/vs_gravestone/VS_Gravestone.tscn";

    /// <summary>墓碑升起时的泥土底座（电视版 `IMAGE_VS_STONE_DIRT`，85×92）</summary>
    public const string GRAVE_DIRT_TEXTURE = "res://mods/pvp/assets/image/pvp/vs_stone_dirt.png";

    /// <summary>墓碑被打塌时掉的资源值（原作 `gVSResourseDropCount` 那一档；本作统一 25）</summary>
    public const int SUN_DROP_VALUE = 25;

    /// <summary>向日葵（资源掉落表里的植物方那一条）</summary>
    public static readonly StringName SUNFLOWER_ID = new StringName("pvz:sunflower");

    /// <summary>
    /// 对战里的气球僵尸（原版 `Zombie::ZombieInitialize()` 的 `case ZOMBIE_BALLOON:
    /// if (mApp->IsVSMode() &amp;&amp; IsOnBoard())`）：
    /// `mAltitude = 0`（**贴地飞**，画面不抬、任何伤害都能打中、还能被减速）、
    /// `mFlyingHealth = 370`（普通模式 20）、速度固定 0.3（`PickRandomSpeed()` 的 VS 分支，
    /// 普通模式是 0.23~0.37 随机）。核心不认识「对战」，所以由导演放下那一刻补。
    /// </summary>
    public static readonly StringName BALLOON_ID = new StringName("pvz:balloon");

    public const int VS_BALLOON_FLYING_HEALTH = 370;

    public const float VS_BALLOON_SPEED = 0.3f;

    /// <summary>
    /// 对战「新平衡」里能打高空目标的投手（原作 `Plant::GetDamageRangeFlags()` 在 VS 下返回 15
    /// 而不是 13：`GROUND | FLYING | SUBMERGED | DOG`，注释写明「对战投手可索敌和命中高空飞行目标」）。
    /// 普通模式是 13，打不到高空中的气球。
    /// </summary>
    public static readonly HashSet<StringName> VS_LOB_FLYING_CARDS = new HashSet<StringName>
    {
        new StringName("pvz:cabbage_pult"),
        new StringName("pvz:kernel_pult"),
        new StringName("pvz:melon_pult"),
        new StringName("pvz:winter_melon"),
        new StringName("pvz:spore_shroom"),
        new StringName("pvz:akee"),
    };

    /// <summary>三重射手：边路补偿（原作 `LaunchThreepeater()` 的 `aCompensateEdge`，仅对战「新平衡」）</summary>
    public static readonly StringName THREE_PEATER_ID = new StringName("pvz:threepeater");

    /// <summary>地刺：对战「新平衡」下的穿透伤害（原作 `SPIKE_PIERCE_DAMAGE[3] = {30, 15, 10}`）</summary>
    public static readonly StringName SPIKEWEED_ID = new StringName("pvz:spikeweed");

    public static readonly int[] VS_SPIKE_PIERCE_DAMAGE = { 30, 15, 10 };

    /// <summary>
    /// 对战「新平衡」给植物方补的三条本体调整（原作都带 `!msVSLegacyMode`）：
    ///   · 投手 `GetDamageRangeFlags()` 13 → 15，能打高空气球（贴着 50 px 悬停时地面对空以外的都打不到）；
    ///   · 三重射手边路补偿：最上 / 最下行缺的那一路改打本行，不浪费那一发；
    ///   · 地刺穿透：一次扎击按从左到右 30 / 15 / 10 点，最多穿 3 只（普通模式只打 20）。
    ///
    /// 由导演在 `plant_placed` 时逐株调（只认新平衡档）。
    /// </summary>
    public static void apply_vs_plant_side(Plant plant, BalanceMode mode)
    {
        if (plant == null || !GodotObject.IsInstanceValid(plant) || plant.definition == null)
        {
            return;
        }
        if (mode != BalanceMode.TvBalanced)
        {
            return;
        }
        if (plant.behavior is PlantShooterComponent shooter)
        {
            if (VS_LOB_FLYING_CARDS.Contains(plant.definition.id))
            {
                shooter.add_damage_flags(DamageRangeFlags.FLYING);
            }
            if (plant.definition.id == THREE_PEATER_ID)
            {
                shooter.edge_compensation = true;
            }
        }
        if (plant.behavior is PlantSpikeComponent spike && plant.definition.id == SPIKEWEED_ID)
        {
            spike.set_pierce_damages(VS_SPIKE_PIERCE_DAMAGE);
        }
    }

    /// <summary>把对战专属的僵尸本体调整补上（气球全套 + 垃圾桶移速 + 爆炸小鬼自爆 + 植物头 VS 口径 + 防守卡翻倍啃）</summary>
    public static void apply_vs_zombie_balance(Zombie zombie, BalanceMode mode)
    {
        if (zombie == null || zombie.definition == null)
        {
            return;
        }
        // 防守卡翻倍啃：原作 `EatPlant()` 的 `absorbedEating()`，只有「新平衡」才有
        zombie.defender_bite_bonus = mode == BalanceMode.TvBalanced;
        // 植物头（窝瓜 / 辣椒）：原作两个 `UpdateZombie*Head()` 的 VS 分支都不看新旧平衡开关，
        // 只要 `IsVSMode()` 就生效 —— 窝瓜半血才碾压、辣椒改成到点 / 啃到有效植物才炸
        if (zombie.zombotany != null)
        {
            zombie.zombotany.set_vs_mode(true);
        }
        // 垃圾桶僵尸（模组扩展）：原作 `Zombie::Update()` 里 `IsVSMode() && ZOMBIE_TRASHCAN` 时移速 ×0.2
        if (zombie.definition.id == PvpExtraZombies.TRASH_CAN && zombie.walk != null)
        {
            zombie.set_walk_speed(zombie.walk.speed * VS_TRASHCAN_SPEED_SCALE);
        }
        // 爆炸小鬼（模组扩展）：`DoSpecial()` 的 `SUPER_FAN_IMP` 分支（半径 40 清僵尸 + 打植物 301）
        if (zombie.definition.id == PvpExtraZombies.SUPER_FAN_IMP)
        {
            PvpSuperFanImpComponent.arm_on(zombie);
        }
        // 玩偶匣（小丑）：VS 下不再是「走到点就炸」—— 新平衡啃非防守植物会顶回倒计时、
        // 到点还得身边 90 px 内有植物才炸；旧表只在啃食时炸（`Zombie.cpp` 2880-2916）
        if (zombie.jackbox != null)
        {
            zombie.jackbox.set_vs_mode(mode == BalanceMode.Legacy);
        }
        // 普通小鬼：VS 里落地后开始 11~16.5 秒倒计时，啃着植物归零就自灭（不掉血、不掉战利品）
        if (zombie.definition.id == IMP_ID)
        {
            PvpImpPopComponent.arm_on(zombie);

            return;
        }
        if (zombie.balloon == null || !zombie.definition.is_balloon())
        {
            return;
        }
        zombie.balloon.set_low_flight(true);
        zombie.balloon.set_flying_health(VS_BALLOON_FLYING_HEALTH);
        zombie.set_walk_speed(VS_BALLOON_SPEED);
        zombie.balloon.set_vs_hover(true, VS_BALLOON_SPEED);
    }

    /// <summary>对战垃圾桶僵尸的移速倍率（原作 `aSpeed *= 0.2f`）</summary>
    public const float VS_TRASHCAN_SPEED_SCALE = 0.2f;

    /// <summary>
    /// 植物方剩几个靶子算赢：5 行 ≤2、6 行 ≤3（原作 `gVSWinMode == 1`）
    /// </summary>
    public static int targets_left_to_win(int rows)
    {
        return rows >= 6 ? 3 : 2;
    }

    /// <summary>反推「要打掉几个」：两种行数都是 3 个</summary>
    public static int targets_to_win(int rows)
    {
        return Mathf.Max(1, rows - targets_left_to_win(rows));
    }

    /// <summary>停用产资源卡：冷却拉到一整局都回不来（原作 `IsMPResourceProducer` 直接拒操作）</summary>
    public const float DISABLED_COOLDOWN_SECONDS = 9999.0f;

    /// <summary>
    /// 死斗冷却缩减：防守型 / 铁门 / 垃圾桶不缩；
    /// Legacy 旧表统一 /3；新平衡下灰烬 /2、其余 /3（原作 `Plant::GetRefreshTime`）
    /// </summary>
    public static float sudden_cooldown_scale(StringName key, bool legacy = false)
    {
        if (DEFENDER_CARDS.Contains(key))
        {
            return 1.0f;
        }
        if (legacy)
        {
            return SUDDEN_DEATH_COOLDOWN_SCALE;
        }
        return INSTANT_CARDS.Contains(key) ? 2.0f : SUDDEN_DEATH_COOLDOWN_SCALE;
    }

    /// <summary>这张卡是不是产资源的（向日葵 / 阳光菇 / 双胞 / 阳光豆 / 墓碑）：死斗先停用</summary>
    public static bool is_resource_card(StringName key)
    {
        foreach (var resource in RESOURCE_CARDS)
        {
            if (resource == key)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 给植物卡套上当前配平口径的对战价与冷却（返回新卡，不动全局 `PlantDef`）。
    /// 表里没有的卡 = 电视版也落 `mSeedCost` / `mRefreshTime`，原样返回。
    ///
    /// `night` 打开夜间加价（`Plant.cpp` 3023-3025：`GetVSCost()` 末尾
    /// `if (mBoard->StageIsNight() && IsNocturnal()) aCost += 25;`）——
    /// **只加夜行植物**（`GardenDefs.NOCTURNAL` 那张表就是原版 `IsNocturnal()`），
    /// 且新旧两张表都加，表里没有的卡也加。
    /// </summary>
    public static CardDef apply_vs_plant_balance(CardDef card, BalanceMode mode, bool night = false)
    {
        if (card == null)
        {
            return null;
        }
        var table = mode == BalanceMode.Legacy ? LEGACY_PLANT_BALANCE : TV_PLANT_BALANCE;
        if (table.TryGetValue(card.id, out var row))
        {
            card.sun_cost = row.Cost;
            card.refresh_seconds = row.Refresh;
        }
        if (night && GardenDefs.is_nocturnal(card.id))
        {
            card.sun_cost += NIGHT_NOCTURNAL_SURCHARGE;
        }
        return card;
    }

    #endregion

    #region 提示文案

    public const string HINT_START = "对战开始！僵尸方：方向键选框，Z / X 换卡，回车放置";

    /// <summary>选边时 1P 拿了僵尸那一档：僵尸方改用鼠标（植物方换键盘，提示在左下角那行）</summary>
    public const string HINT_START_MOUSE_ZOMBIE = "对战开始！僵尸方：鼠标点卡、点草坪放置";

    public const string HINT_LEFT_ONLY = "僵尸只能放在右半边";

    public const string HINT_GRAVE_TAKEN = "这一格已经有墓碑了";

    public const string HINT_GRAVE_FULL = "墓碑已经够多了";

    public const string HINT_GRAVE_WATER = "墓碑不能立在水里";

    public const string HINT_ZOMBIE_ROOF = "这只僵尸上不了屋顶";

    public const string HINT_ZOMBIE_WATER = "这只僵尸不能下水";

    public const string HINT_COOLDOWN = "这张卡还在冷却";

    public const string HINT_NO_BRAIN = "大脑不够";

    public const string HINT_NO_ROW = "这一行还没铺草皮";

    public const string HINT_PLANT_ZONE_ONLY = "对战模式：植物只能在左边六列种";

    public const string HINT_SUDDEN = "死斗开始！产资源卡停用，卡冷却缩短（防守卡不缩、灰烬减半），阳光与脑掉落快三倍、每次双份";

    public const string HINT_SUDDEN_NO_GRAVE = "死斗期间不能再立碑";

    public const string HINT_CARD_DISABLED = "这张卡被死斗停用了";

    #endregion
}
