using Godot;
using System.Collections.Generic;

namespace Pvz.Mods.Pvp;

/// <summary>选卡阶段里轮到哪一边</summary>
public enum DraftSide
{
    Plant = 0,
    Zombie = 1,
}

/// <summary>这一手是「禁对方的卡」还是「选自己的卡」</summary>
public enum DraftAction
{
    Ban = 0,
    Pick = 1,
}

/// <summary>开局怎么定卡组：固定卡组直接打 / 先走一遍 BP 选卡</summary>
public enum DraftMode
{
    Fixed = 0,
    BanPick = 1,
}

/// <summary>
/// 对战 BP（禁用 / 选卡）的规则与状态机（没有界面，方便探针直接跑）。
///
/// 照电视版 `VSSetupMenu` 的「自定义双选卡」流程，外加 `SeedChooserScreen::VSAutoPickResourceGen()`：
///   0. 开局第 0 格是**固定的产资源卡**：植物向日葵（夜里阳光菇）、僵尸墓碑 —— 原版把这张
///      记成 `mCrazyDavePicked = true` 直接放进 `mSeedsInBank`，卡片看得见、拿不掉，
///      所以每边真正要自己选的是「槽位数 - 1」张；
///   1. 第一轮禁用：双方各禁 2 张，**禁的是对方的池子**（植物先禁）；
///   2. 第一轮选卡：双方交替各选（白天僵尸先选、夜晚植物先选 —— 先选方
///      先手吃亏，所以电视版把先手给了「开局更富」的那边）；
///   3. 第二轮禁用：植物方选到第 3 张那一刻就开（原作 `mSeedsIn1PBank == 4`），双方各再禁 2 张；
///   4. 收尾选卡：接着交替选到两边都满（默认再各 2 张，额外卡槽再各 3 张）。
///
/// 槽位数照电视版 `Board::GetNumSeedsInBank()`：对战默认 6 张、开「额外卡槽」7 张，
/// 卡槽里第 0 格是固定的那张产资源卡，其余才是选出来的（6 包 = 1 固定 + 5 选）。
/// </summary>
public static class PvpDraftRules
{
    /// <summary>默认槽位数（电视版对战 6 包）</summary>
    public const int BASE_SLOTS = 6;

    /// <summary>额外卡槽（电视版 7 包）：多选 1 张</summary>
    public const int EXTRA_SLOTS = 7;

    /// <summary>每轮禁用每边禁几张、共几轮禁用</summary>
    public const int BANS_PER_ROUND = 2;

    public const int BAN_ROUNDS = 2;

    /// <summary>双方各能禁几张（合计）</summary>
    public const int BANS_PER_SIDE = BANS_PER_ROUND * BAN_ROUNDS;

    /// <summary>
    /// 僵尸方 BP 池（顺序 = 界面上的摆放顺序，**5 列 × 5 行**）。第一格是墓碑卡
    /// （[member PvpRules.GRAVE_KEY]），后面是各只僵尸 —— 原生对战池里墓碑本身就是一张可选卡
    /// （`SEED_ZOMBIE_GRAVESTONE`，AI 牌面的第一张也恒是它）。
    ///
    /// 顺序照 `SeedType` 枚举（`GetZombieSeedType()` 就是 `index + SEED_ZOMBIE_GRAVESTONE`）。
    /// 池子按这一局要摆的行数裁剪，裁掉的是雪人 / 雪橇 / 潜水 / 海豚骑士 / 小鬼 / 气球 /
    /// 爆炸小鬼；伴舞（舞王召唤出来的那只）本来就不是种子，池里没有它。
    /// 裁掉的卡在 `PvpRules` 的配平表里还留着行，将来放回池子就能直接用。
    ///
    /// 工程里登记了卡面行的僵尸才在这儿（本体 `ZombieCardData.CARDS` + 模组 `PvpExtraZombies.CARD_ROWS`；
    /// [method build_zombie_pool] 会再过滤一遍）。
    /// 气球 / 矿工那种「飞过 / 地下绕」的实际表现在 `docs/模块/对战.md` 的差异表里。
    /// </summary>
    public static readonly StringName[] ZOMBIE_POOL_ORDER =
    {
        // 第 1 行
        PvpRules.GRAVE_KEY,
        "pvz:normal",
        "pvp:trash_can",
        "pvz:cone",
        "pvz:pole_vaulter",
        // 第 2 行
        "pvz:bucket",
        "pvz:flag",
        "pvz:newspaper",
        "pvz:screen_door",
        "pvz:football",
        // 第 3 行
        "pvz:dancer",
        "pvz:zomboni",
        "pvz:jack_in_the_box",
        "pvz:digger",
        "pvz:pogo",
        // 第 4 行
        "pvz:bungee",
        "pvz:ladder",
        "pvz:catapult",
        "pvz:gargantuar",
        // 第 5 行：两只植物头僵尸（电视版 VS 卡 `SEED_ZOMBIE_JALAPENO_HEAD` / `_SQUASH_HEAD` 的枚举序）
        "pvz:jalapeno_head",
        "pvz:squash_head",
        // 杰克逊：电视版 `SEED_ZOMBIE_JACKSON`（`GetVSCost` 150 / `GetVSRefreshTime` 6000），
        // 扩展僵尸里第一只接上行为的（舞王换皮，`is_dancer` 复用核心舞王组件）
        PvpExtraZombies.JACKSON,
        // 鸽子喂食者：电视版 `SEED_ZOMBIE_PIGEON_FEEDER`（100 / 30 秒）；鸽子本身没有卡
        PvpExtraZombies.PIGEON_FEEDER,
    };

    /// <summary>
    /// 植物方 BP 池（顺序 = 界面上的摆放顺序，**8 列 × 5 行**）。
    ///
    /// 这一段就是植物方候选柜的版面：每 8 张一行、共 5 行。升级植物（紫卡：机枪射手 / 双胞向日葵 /
    /// 多嘴小蘑菇 / 猫尾草 / 冰西瓜 / 吸金菇 / 钢地刺 / 玉米加农炮 / 模仿者）、幼苗、保龄球专用的
    /// 三张坚果都不在对战池里 —— 和冒险选卡界面的口径一致。
    ///
    /// 向日葵在池里，但开局那张是 `VSAutoPickResourceGen()` 直接塞进卡槽的固定卡（不占手数）；
    /// 候选格里它一直显示成「已选」，不能再点第二次。
    /// </summary>
    public static readonly StringName[] PLANT_POOL_ORDER =
    {
        // 第 1 行
        "pvz:peashooter", "pvz:sunflower", "pvz:cherry_bomb", "pvz:wall_nut",
        "pvz:potato_mine", "pvz:snow_pea", "pvz:chomper", "pvz:repeater",
        // 第 2 行
        "pvz:puff_shroom", "pvz:sun_shroom", "pvz:fume_shroom", "pvz:grave_buster",
        "pvz:hypno_shroom", "pvz:scaredy_shroom", "pvz:ice_shroom", "pvz:doom_shroom",
        // 第 3 行
        "pvz:lily_pad", "pvz:squash", "pvz:threepeater", "pvz:tangle_kelp",
        "pvz:jalapeno", "pvz:spikeweed", "pvz:torchwood", "pvz:tall_nut",
        // 第 4 行
        "pvz:sea_shroom", "pvz:plantern", "pvz:cactus", "pvz:blover",
        "pvz:split_pea", "pvz:starfruit", "pvz:pumpkin", "pvz:magnet_shroom",
        // 第 5 行
        "pvz:cabbage_pult", "pvz:flower_pot", "pvz:kernel_pult", "pvz:coffee_bean",
        "pvz:garlic", "pvz:umbrella_leaf", "pvz:marigold", "pvz:melon_pult",
    };

    /// <summary>槽位数（按「额外卡槽」开关）</summary>
    public static int slots(bool extra_slot)
    {
        return extra_slot ? EXTRA_SLOTS : BASE_SLOTS;
    }

    /// <summary>植物方开局固定的产资源卡：白天向日葵、夜里阳光菇（原版 `VSAutoPickResourceGen()`）</summary>
    public static readonly StringName LOCKED_PLANT_DAY = new("pvz:sunflower");

    public static readonly StringName LOCKED_PLANT_NIGHT = new("pvz:sun_shroom");

    /// <summary>僵尸方开局固定的墓碑卡（同一函数里 `mIsZombieChooser` 那一支）</summary>
    public static readonly StringName LOCKED_ZOMBIE = PvpRules.GRAVE_KEY;

    /// <summary>开局固定的那张植物卡（夜里换阳光菇，与 `StageIsNight()` 同口径）</summary>
    public static StringName locked_plant(StageFlags stage)
    {
        return stage.is_night ? LOCKED_PLANT_NIGHT : LOCKED_PLANT_DAY;
    }

    /// <summary>每边要自己选的张数 = 槽位数 - 1（第 0 格被固定的产资源卡占着）</summary>
    public static int pick_slots(bool extra_slot)
    {
        return Mathf.Max(1, slots(extra_slot) - 1);
    }

    #region 「这张卡在场上能不能点」

    /// <summary>
    /// 这一场的地形 / 昼夜 —— 原作 `SeedChooserScreen::SeedNotAllowedToPick()` 判的三样
    /// （`mBoard->StageHasPool()` / `StageHasRoof()` / `StageIsNight()`）。
    /// 本作现在只有前院白天（[member front_day]），字段照真实地形传，将来换泳池 / 屋顶图时
    /// 规则自动跟着变，不用再改这个函数。
    /// </summary>
    public readonly struct StageFlags
    {
        public readonly bool has_pool;

        public readonly bool has_roof;

        public readonly bool is_night;

        public StageFlags(bool has_pool, bool has_roof, bool is_night)
        {
            this.has_pool = has_pool;
            this.has_roof = has_roof;
            this.is_night = is_night;
        }

        /// <summary>前院白天：没水、没屋顶、白天（本作唯一战场）</summary>
        public static StageFlags front_day => new StageFlags(false, false, false);
    }

    public static readonly StringName COFFEE_BEAN_ID = new StringName("pvz:coffee_bean");

    public static readonly StringName LILYPAD_ID = new StringName("pvz:lily_pad");

    public static readonly StringName FLOWER_POT_ID = new StringName("pvz:flower_pot");

    public static readonly StringName TANGLE_KELP_ID = new StringName("pvz:tangle_kelp");

    public static readonly StringName SEA_SHROOM_ID = new StringName("pvz:sea_shroom");

    public static readonly StringName PLANTERN_ID = new StringName("pvz:plantern");

    public static readonly StringName SNORKEL_ID = new StringName("pvz:snorkel");

    public static readonly StringName DOLPHIN_RIDER_ID = new StringName("pvz:dolphin_rider");

    public static readonly StringName DANCER_ID = new StringName("pvz:dancer");

    /// <summary>屋顶禁行的那两只（原版 `ZombieTypeCanWalkOnRoof()` 的假档）</summary>
    public static readonly StringName ZOMBONI_ID = new StringName("pvz:zomboni");

    public static readonly StringName BOBSLED_ID = new StringName("pvz:bobsled");

    public static readonly StringName DIGGER_ID = new StringName("pvz:digger");

    /// <summary>
    /// 这张卡在这一手是不是「看得见但点不动」（原作 `SeedChooserScreen::SeedNotAllowedToPick()`
    /// 的 VS 分支，`SeedChooserScreen.cpp` 2502-2541）。
    ///
    /// 逐条照抄（顺序也一致，先命中先返回）：
    ///   · 咖啡豆：夜里 / 禁用阶段 → 不可选（白天选卡时能选，只是不能拿去禁）；
    ///   · 禁用阶段：荷叶 / 花盆 → 不可选（它们是按场地补的垫子，不能当禁卡用）；
    ///   · 有水池：荷叶 / 缠绕水草 / 海蘑菇放行，夜里的灯笼草放行（命中就 **return false**，
    ///     不再往下判屋顶那一档）；
    ///   · 没水池：**潜水 / 海豚骑士不可选** —— 这一条就是「白天（前院）不能选潜水和海豚」；
    ///   · 有屋顶：花盆放行；舞王 / 矿工不可选（没屋顶时舞王矿工照常能选）。
    /// 其余落原作 `old_SeedChooserScreen_SeedNotAllowedToPick()` 的默认档（= 能选）。
    ///
    /// 界面上按原作僵尸柜的灰阶画（`115/255`，禁用阶段再压到 `55/255`）：
    /// 见 `PvpDraftScreen._refresh_cells()`；点它只弹一声 buzzer + 一行提示。
    /// </summary>
    public static bool not_allowed_to_pick(StringName id, bool ban_phase, StageFlags stage)
    {
        if (id == COFFEE_BEAN_ID && (stage.is_night || ban_phase))
        {
            return true;
        }
        if (ban_phase && (id == LILYPAD_ID || id == FLOWER_POT_ID))
        {
            return true;
        }
        if (stage.has_pool)
        {
            if (id == LILYPAD_ID || id == TANGLE_KELP_ID || id == SEA_SHROOM_ID)
            {
                return false;
            }
            if (stage.is_night && id == PLANTERN_ID)
            {
                return false;
            }
        }
        else if (id == SNORKEL_ID || id == DOLPHIN_RIDER_ID)
        {
            return true;
        }
        if (stage.has_roof)
        {
            if (id == FLOWER_POT_ID)
            {
                return false;
            }
            if (id == DANCER_ID || id == DIGGER_ID)
            {
                return true;
            }
            // 冰车 / 雪橇上不了坡道（原版 `ZombieTypeCanWalkOnRoof()`），屋顶局直接灰掉
            if (id == ZOMBONI_ID || id == BOBSLED_ID)
            {
                return true;
            }
        }
        return false;
    }

    #endregion

    /// <summary>
    /// 植物池：按 [member PLANT_POOL_ORDER] 的顺序取注册表里的卡（界面按这个顺序摆 8 列 × 5 行）。
    /// 表里缺了某株（模组裁掉）就跳过并记一条 warn，不整池作废。
    /// </summary>
    public static List<CardDef> build_plant_pool(ModRegistries registries)
    {
        var pool = new List<CardDef>();
        if (registries == null)
        {
            return pool;
        }
        var table = registries.get_registry(CardRegistry.TABLE);
        if (table == null)
        {
            Log.Warn("[pvp] 卡片表还不存在，植物 BP 池为空");
            return pool;
        }
        foreach (var id in PLANT_POOL_ORDER)
        {
            var card = CardRegistry.find(registries, id);
            if (card == null)
            {
                Log.Warn($"[pvp] 植物 {id} 没有登记，BP 池里少一张");
                continue;
            }
            pool.Add(card);
        }
        return pool;
    }

    /// <summary>僵尸池：只留注册表里真有的（模组关掉某只僵尸就自动少一格）；墓碑卡恒在第一位</summary>
    public static List<StringName> build_zombie_pool(ModRegistries registries)
    {
        var pool = new List<StringName>();
        foreach (var id in ZOMBIE_POOL_ORDER)
        {
            if (id == PvpRules.GRAVE_KEY)
            {
                pool.Add(id);
                continue;
            }
            if (ZombieRegistry.find(registries, id) == null)
            {
                Log.Warn($"[pvp] 僵尸 {id} 没有登记，BP 池里少一张");
                continue;
            }
            pool.Add(id);
        }
        return pool;
    }

    /// <summary>
    /// 植物方在第二轮禁令开出之前已经选掉几张 —— 原作是「第 0 格固定卡 + 自己选的第 3 张」
    /// （`SeedChooserScreen.cpp` 3081-3090：`!mIsZombieChooser && mSeedsInBanned > 0
    /// &amp;&amp; mSeedsIn1PBank == 4`，而 `VSAutoPickResourceGen()` 已经把 mSeedsIn1PBank 记成 1）。
    /// </summary>
    public const int PLANTS_BEFORE_SECOND_BAN = 3;

    /// <summary>
    /// 排一手一手的行动顺序：禁 2+2 → 交替选卡（植物选满 <see cref="PLANTS_BEFORE_SECOND_BAN"/> 张
    /// 的那一手之后**立刻**插第二轮禁 2+2）→ 接着交替选到两边都满。
    ///
    /// [param pick_count] = 每边**自己选**的张数（= 槽位数 - 1，固定卡不占手数）。
    /// 选卡阶段谁先手由 [param first] 定（电视版白天僵尸先选）。
    ///
    /// 第二轮禁令的时机照原作，**不是**「先选完大半再禁」：禁令在植物方第 3 张落地那一刻开启，
    /// 之后剩下的张数接着交替选（默认 6 包 = 5 选 → 禁前各 3 张、禁后各 2 张；额外卡槽 7 包
    /// = 6 选 → 禁前各 3 张、禁后各 3 张）。禁令本身不占选卡轮次：原作在开禁 / 收禁时各补一拍
    /// `OnPlayerPickedSeed()`（3089 / 2991），净效果等于「交替顺序照旧，只是中间插了两轮禁」。
    /// </summary>
    public static List<(DraftSide Side, DraftAction Action)> build_steps(DraftSide first, int pick_count)
    {
        var steps = new List<(DraftSide, DraftAction)>();

        // 第一轮禁令：植物先提（电视版 `VSSetupMenu` 的 ban 回合固定植物方先动）
        for (var i = 0; i < BANS_PER_ROUND; i++)
        {
            steps.Add((DraftSide.Plant, DraftAction.Ban));
            steps.Add((DraftSide.Zombie, DraftAction.Ban));
        }

        var plant_picks = 0;
        var zombie_picks = 0;
        var side = first;
        var second_ban_done = false;
        pick_count = Mathf.Max(1, pick_count);

        while (plant_picks < pick_count || zombie_picks < pick_count)
        {
            steps.Add((side, DraftAction.Pick));
            if (side == DraftSide.Plant)
            {
                plant_picks++;
            }
            else
            {
                zombie_picks++;
            }

            // 植物方的第 3 张落地 → 第二轮禁令（各 2 张，仍是植物先提）
            if (!second_ban_done && side == DraftSide.Plant && plant_picks == PLANTS_BEFORE_SECOND_BAN
                && pick_count > PLANTS_BEFORE_SECOND_BAN)
            {
                for (var i = 0; i < BANS_PER_ROUND; i++)
                {
                    steps.Add((DraftSide.Plant, DraftAction.Ban));
                    steps.Add((DraftSide.Zombie, DraftAction.Ban));
                }
                second_ban_done = true;
            }

            side = side == DraftSide.Plant ? DraftSide.Zombie : DraftSide.Plant;
        }
        return steps;
    }

    /// <summary>一句话说明当前这一手（顶部标题用）</summary>
    public static string step_text(DraftSide side, DraftAction action)
    {
        var who = side == DraftSide.Plant ? "植物方" : "僵尸方";
        return action == DraftAction.Ban ? $"{who} 禁用对方一张" : $"{who} 选一张";
    }
}

/// <summary>
/// 一局 BP 的进行态：池子、已禁、已选、走到第几手。界面只负责把点击翻译成 [method commit]。
/// </summary>
public sealed class PvpDraft
{
    /// <summary>植物池（界面上按这个顺序摆）</summary>
    public readonly List<CardDef> plant_pool = new();

    /// <summary>僵尸池</summary>
    public readonly List<StringName> zombie_pool = new();

    /// <summary>被禁掉的植物 / 僵尸（含对方禁的）</summary>
    public readonly HashSet<StringName> plant_gone = new();

    public readonly HashSet<StringName> zombie_gone = new();

    /// <summary>已经选进卡组的</summary>
    public readonly List<StringName> plant_picks = new();

    public readonly List<StringName> zombie_picks = new();

    /// <summary>开局固定卡是否生效（池子里真有那张产资源卡时才锁；缺卡就退回全选）</summary>
    public bool locked = false;

    /// <summary>植物方固定卡（向日葵 / 阳光菇），占卡槽第 0 格，不进 [member plant_picks]</summary>
    public StringName locked_plant = "";

    /// <summary>僵尸方固定卡（墓碑），占卡槽第 0 格，不进 [member zombie_picks]</summary>
    public StringName locked_zombie = "";

    private readonly List<(DraftSide Side, DraftAction Action)> _steps = new();

    private int _cursor = 0;

    public int slots = PvpDraftRules.BASE_SLOTS;

    /// <summary>每边自己选的张数（= 槽位数 - 1，固定卡不占手数）</summary>
    public int pick_slots => Mathf.Max(1, slots - (locked ? 1 : 0));

    /// <summary>这一场的地形 / 昼夜（判「这张卡点不点得动」，见 [method PvpDraftRules.not_allowed_to_pick]）</summary>
    public PvpDraftRules.StageFlags stage = PvpDraftRules.StageFlags.front_day;

    /// <summary>开一局：先手方按日夜定（白天僵尸先选）；第 0 格按原版预置固定的产资源卡</summary>
    public static PvpDraft create(ModRegistries registries, int slot_count, DraftSide first,
        PvpDraftRules.StageFlags stage = default)
    {
        var draft = new PvpDraft
        {
            slots = Mathf.Max(1, slot_count),
            // 传 default(StageFlags) 时就是「前院白天」（struct 默认全 false）
            stage = stage,
        };
        draft.plant_pool.AddRange(PvpDraftRules.build_plant_pool(registries));
        draft.zombie_pool.AddRange(PvpDraftRules.build_zombie_pool(registries));

        // 原版 `VSAutoPickResourceGen()`：植物柜第 0 格塞向日葵（夜里阳光菇）、僵尸柜塞墓碑，
        // 记成 `mCrazyDavePicked` 后就不许再拿掉。池子里没有那张卡（模组裁了）就整局不锁，
        // 退回「每边实打实选满 slots 张」——别让一边少一张、另一边照旧，两边手数会错开。
        var wanted = PvpDraftRules.locked_plant(stage);
        var has_locked_plant = draft.plant_pool.Exists(card => card != null && card.id == wanted);
        if (has_locked_plant)
        {
            draft.locked = true;
            draft.locked_plant = wanted;
            draft.locked_zombie = PvpDraftRules.LOCKED_ZOMBIE;
        }
        else
        {
            Log.Warn($"[pvp] 植物池里没有固定的产资源卡 {wanted}，本局不锁第 0 格");
        }

        draft._steps.AddRange(PvpDraftRules.build_steps(first, draft.pick_slots));
        return draft;
    }

    /// <summary>这张卡是不是这一边开局固定（拿不掉、也不能再选）的那张</summary>
    public bool is_locked(DraftSide side, StringName id)
    {
        if (!locked)
        {
            return false;
        }
        return side == DraftSide.Plant ? id == locked_plant : id == locked_zombie;
    }

    public bool finished => _cursor >= _steps.Count;

    public int step_index => _cursor;

    public int step_count => _steps.Count;

    public DraftSide current_side => finished ? DraftSide.Plant : _steps[_cursor].Side;

    public DraftAction current_action => finished ? DraftAction.Pick : _steps[_cursor].Action;

    public string current_text => finished ? "选卡结束" : PvpDraftRules.step_text(current_side, current_action);

    /// <summary>这一手该点哪一边的格子（禁用点对方、选卡点自己）</summary>
    public DraftSide target_side
    {
        get
        {
            if (finished)
            {
                return DraftSide.Plant;
            }
            if (current_action == DraftAction.Pick)
            {
                return current_side;
            }
            return current_side == DraftSide.Plant ? DraftSide.Zombie : DraftSide.Plant;
        }
    }

    /// <summary>这一手还不能结束的剩余数（界面上的「还剩 N」）</summary>
    public int remaining(DraftSide side, DraftAction action)
    {
        var count = 0;
        for (var i = _cursor; i < _steps.Count; i++)
        {
            if (_steps[i].Side == side && _steps[i].Action == action)
            {
                count++;
            }
        }
        return count;
    }

    public bool is_legal(StringName id)
    {
        if (finished)
        {
            return false;
        }
        // 固定的那张已经在卡槽里了（原版 `mCrazyDavePicked`）：选卡不许再点它；
        // 禁用也不许动 —— 原版只认「在对方池子里」，技术上能把它禁掉（白白浪费一手），
        // 这里按「锁住」的本意挡掉，见 `docs/模块/对战.md` §5。
        if (is_locked(target_side, id))
        {
            return false;
        }
        // 场地本身不认的卡（白天没水时的潜水 / 海豚、禁用阶段的荷叶 / 花盆…）：看得见、点不动
        if (PvpDraftRules.not_allowed_to_pick(id, current_action == DraftAction.Ban, stage))
        {
            return false;
        }
        if (current_action == DraftAction.Ban)
        {
            // 禁对方：id 得在对方的池子里且还没被动过
            var owner = target_side;
            return owner == DraftSide.Plant ? _plant_open(id) : _zombie_open(id);
        }
        return current_side == DraftSide.Plant ? _plant_open(id) : _zombie_open(id);
    }

    /// <summary>
    /// 这张卡是「在池子里、还没被动过，只是这一手不允许点」（场地不认它）。
    /// 界面靠它把提示写成「这场地不能选」而不是「已经选掉了」。
    /// </summary>
    public bool is_blocked_by_stage(StringName id)
    {
        if (finished)
        {
            return false;
        }
        if (!PvpDraftRules.not_allowed_to_pick(id, current_action == DraftAction.Ban, stage))
        {
            return false;
        }
        var owner = target_side;
        return owner == DraftSide.Plant ? _plant_open(id) : _zombie_open(id);
    }

    /// <summary>落一手：成功返回 true，顺序往前走一格</summary>
    public bool commit(StringName id)
    {
        if (!is_legal(id))
        {
            return false;
        }
        if (current_action == DraftAction.Pick)
        {
            if (current_side == DraftSide.Plant)
            {
                plant_picks.Add(id);
                plant_gone.Add(id);
            }
            else
            {
                zombie_picks.Add(id);
                zombie_gone.Add(id);
            }
        }
        else if (target_side == DraftSide.Plant)
        {
            plant_gone.Add(id);
        }
        else
        {
            zombie_gone.Add(id);
        }
        _cursor++;
        return true;
    }

    /// <summary>跳过这一手（池子不够时兜底，界面不会用到）</summary>
    public void skip()
    {
        if (!finished)
        {
            _cursor++;
        }
    }

    /// <summary>植物方最终卡组：固定的向日葵 / 阳光菇打头，后面是选到的（没有别的白送卡）</summary>
    public Godot.Collections.Array<StringName> plant_deck()
    {
        var deck = new Godot.Collections.Array<StringName>();
        if (locked)
        {
            deck.Add(locked_plant);
        }
        foreach (var id in plant_picks)
        {
            deck.Add(id);
        }
        return deck;
    }

    /// <summary>僵尸方最终卡组：固定的墓碑打头，后面是选到的</summary>
    public Godot.Collections.Array<StringName> zombie_deck()
    {
        var deck = new Godot.Collections.Array<StringName>();
        if (locked)
        {
            deck.Add(locked_zombie);
        }
        foreach (var id in zombie_picks)
        {
            deck.Add(id);
        }
        return deck;
    }

    private bool _plant_open(StringName id)
    {
        if (plant_gone.Contains(id))
        {
            return false;
        }
        foreach (var card in plant_pool)
        {
            if (card != null && card.id == id)
            {
                return true;
            }
        }
        return false;
    }

    private bool _zombie_open(StringName id)
    {
        if (zombie_gone.Contains(id))
        {
            return false;
        }
        return zombie_pool.Contains(id);
    }
}
