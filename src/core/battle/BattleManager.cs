using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一场战斗的管理器：**每进一次关 new 一个**（由 `battle_screen` 建、挂在它下面，退出即随场景销毁）。
///
/// 它把「这一场战斗」的状态收在一处，表现层与模组只订阅事件、不自己存一份：
///   · 地图：接管宿主摆好的那张 `BattleMap`（一图一个场景），用本关场景数据
///     `activate()` 它 —— 几何 / 每格地形 / 昼夜 / 泳池 / 雾都归 `BattleMap` 一个脚本；
///     本类只问几何（`get_rows()` / `get_cell_at()` / `get_plant_anchor()`…）；
///     植物 / 僵尸挂在地图的 `Lawn` 下（坐标一律用原版 800x600 口径）；
///   · 战斗段：持有一份 `BattleFlow`（波次 / 倒计时 / 胜负），由宿主把器件接出去；
///   · 卡槽：持有一份 `SeedBank`（阳光 / 冷却 / 拿起），**每帧在这里推进冷却**；
///   · 实体：植物按格子、僵尸按行登记，死亡 / 移除后从表里摘掉。
///
/// 关键事件（推荐订阅这些，而不是去读内部字段）：
///   `battle_started` / `phase_changed` / `wave_started` / `all_waves_spawned`
///   `sun_changed` / `plant_placed` / `plant_removed` / `zombie_spawned` / `zombie_died`
///   `battle_finished`（分出胜负）/ `battle_ended`（战利品动画播完、真正结束）
///
/// 不做的事：关卡流程编排（`BattleLevel.run_flow()` + `timeline/`）、出怪表、
/// 僵尸移动 / 攻击、HUD。「本关出哪些僵尸」归 `ZombieWaves`（允许种类写在关卡脚本），
/// 「放哪一行」归 `ZombieSpawner`；本类只管 `spawn_zombie()` 建实体 / 入树 / 登记。
/// 僵尸进屋调 `notify_house_reached()`；场上僵尸清光由本类自己判（最后一波发完 + 无存活僵尸）。
///
/// 时序：`BattleFlow.advance()` 仍由 `BattleEventStartBattle` 每帧调（开战那一段的节奏归流程），
/// 本类只推进卡槽冷却与管理实体；`phase_changed` 等信号从流程转发出去。
///
/// 移植自 `src/core/battle/battle_manager.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleManager : Node
{
	/// <summary>
	/// 开战（战斗段第一次进入 BATTLE）
	/// </summary>
	[Signal]
	public delegate void battle_startedEventHandler();

	/// <summary>
	/// 战斗段阶段变化（`BattleFlow.Phase`）
	/// </summary>
	[Signal]
	public delegate void phase_changedEventHandler(int phase, int previous);

	/// <summary>
	/// 发一波僵尸：wave 从 1 起，is_flag 表示这一波插旗
	/// </summary>
	[Signal]
	public delegate void wave_startedEventHandler(int wave, int total, bool is_flag);

	/// <summary>
	/// 最后一波已经发完（之后只等清场）
	/// </summary>
	[Signal]
	public delegate void all_waves_spawnedEventHandler();

	/// <summary>
	/// 阳光余额变化
	/// </summary>
	[Signal]
	public delegate void sun_changedEventHandler(int value);

	/// <summary>
	/// 一株植物种下
	/// </summary>
	[Signal]
	public delegate void plant_placedEventHandler(Plant plant);

	/// <summary>
	/// 一株植物从场上消失（被吃掉 / 铲掉 / 关卡重置）
	/// </summary>
	[Signal]
	public delegate void plant_removedEventHandler(Plant plant);

	/// <summary>
	/// 一只僵尸出场
	/// </summary>
	[Signal]
	public delegate void zombie_spawnedEventHandler(Zombie zombie);

	/// <summary>
	/// 一只僵尸倒下（倒地动画开始，实体可能还没释放）
	/// </summary>
	[Signal]
	public delegate void zombie_diedEventHandler(Zombie zombie);

	/// <summary>
	/// 僵尸主动请求掉战利品（原版 `DropLoot()`：掉头那一帧 / 魅惑雪人当场 / 倒地兜底）
	/// </summary>
	[Signal]
	public delegate void zombie_loot_requestedEventHandler(Zombie zombie, StringName reason);

	/// <summary>
	/// 关卡奖励的落点换了：魅惑掉最后一只敌方僵尸时，奖励要掉在这只僵尸脚下
	/// （原版 `TrySpawnLevelAward()` 用 `mZombieRect` 中心 `SpawnLevelAward`）
	/// </summary>
	[Signal]
	public delegate void level_award_sourceEventHandler(Zombie zombie);

	/// <summary>
	/// 我是僵尸：玩家放下一只僵尸（关卡脚本用它收提示条）
	/// </summary>
	[Signal]
	public delegate void izombie_zombie_placedEventHandler(Zombie zombie);

	/// <summary>
	/// 本场战斗分出胜负（只发一次；`won = false` 是僵尸进屋）
	/// </summary>
	[Signal]
	public delegate void battle_finishedEventHandler(bool won);

	/// <summary>
	/// 本场战斗真正结束（战利品动画播完、通关进度已写；只发一次）
	///
	/// 宿主在这个事件的回调里决定进哪个**新场景**（颁奖屏 / 下一关 / 主菜单）；
	/// 同一拍也会转发总线 `battle.level_finished`（payload 就是这里的 `result`）。
	/// </summary>
	[Signal]
	public delegate void battle_endedEventHandler(GodotDictionary result);

	/// <summary>
	/// 一行的小推车被触发（原版 `LawnMower::StartMower()`）
	/// </summary>
	[Signal]
	public delegate void lawn_mower_triggeredEventHandler(int lane);

	/// <summary>
	/// 草坪列数（几何口径归地图，原版 9 列：x = 40 + col * 80，第 9 列右沿 = 760）
	/// </summary>
	public const int PLANT_COLUMNS = BattleMap.COLUMNS;

	/// <summary>
	/// 咬咬碑（原版 `SEED_GRAVEBUSTER`）：只能种在墓碑上，是唯一能种在墓碑上的植物
	/// </summary>
	public static readonly StringName GRAVE_BUSTER_ID = "pvz:grave_buster";

	/// <summary>
	/// 土豆雷（原版 `SEED_POTATOMINE`）：只能种在地上，**不能种在莲叶上**
	/// （`Board::CanPlantAt()`：`aHasLilypad` 时 `SEED_POTATOMINE` 直接 `PLANTING_ONLY_ON_GROUND`）
	/// </summary>
	public static readonly StringName POTATO_MINE_ID = "pvz:potato_mine";

	/// <summary>
	/// 猫尾草（原版 `SEED_CATTAIL`）：莲叶的紫卡升级，种下去会顶掉脚下那片莲叶
	/// （`Plant::IsUpgradableTo()` + `AddPlant()`；猫尾草的 reanim 自带底座）
	/// </summary>
	public static readonly StringName CATTAIL_ID = "pvz:cattail";

	/// <summary>
	/// 紫卡 → 它只能顶替的白卡（原版 `Plant::IsUpgradableTo()`，八条一一对应）。
	/// 猫尾草 ← 莲叶、机枪豌豆 ← 双发、冰西瓜 ← 西瓜投手、双子向日葵 ← 向日葵、
	/// 钢地刺 ← 地刺、吸金磁 ← 磁力菇、忧郁菇 ← 大喷菇、玉米炮 ← 玉米投手（另要右邻也是玉米投手）。
	///
	/// 种下去时旧底座 `Die()`、新株满血顶上（原版 `Board::AddPlant()`）；底座被南瓜头罩住时
	/// 拿到的顶层是南瓜头，自然对不上、按「这一格已经有植物」拒掉（原版 `aPumpkinPlant` 分支同结论）。
	/// </summary>
	public static readonly Godot.Collections.Dictionary UPGRADE_BASES = new Godot.Collections.Dictionary
	{
		{ (Variant)"pvz:gatling_pea", (Variant)"pvz:repeater" },
		{ (Variant)"pvz:winter_melon", (Variant)"pvz:melon_pult" },
		{ (Variant)"pvz:twin_sunflower", (Variant)"pvz:sunflower" },
		{ (Variant)"pvz:spike_rock", (Variant)"pvz:spikeweed" },
		{ (Variant)"pvz:gold_magnet", (Variant)"pvz:magnet_shroom" },
		{ (Variant)"pvz:gloom_shroom", (Variant)"pvz:fume_shroom" },
		{ (Variant)"pvz:cattail", (Variant)"pvz:lily_pad" },
		{ (Variant)"pvz:cob_cannon", (Variant)"pvz:kernel_pult" },
	};

	/// <summary>
	/// 玉米投手 / 玉米加农炮：紫卡升级要两格（原版 `IsValidCobCannonSpot()` 左右都是玉米投手）
	/// </summary>
	public static readonly StringName KERNEL_PULT_ID = "pvz:kernel_pult";

	/// <summary>
	/// 玉米加农炮（原版 `SEED_COBCANNON`）：`mWidth = 140`，占两格
	/// </summary>
	public static readonly StringName COB_CANNON_ID = "pvz:cob_cannon";

	/// <summary>
	/// 坚果愈合术（原版 `STORE_ITEM_FIRSTAID`）能修的三类：坚果 / 高坚果 / 南瓜头
	/// （`Board::CanPlantAt()` 的 `SEED_WALLNUT || SEED_TALLNUT` 分支 + `SEED_PUMPKINSHELL` 分支）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> FIRST_AID_PLANT_IDS = new Godot.Collections.Array<StringName> { "pvz:wall_nut", "pvz:tall_nut", "pvz:pumpkin" };

	/// <summary>
	/// 排山倒海整列补种时「同格同类直接拆旧换新」的两种坚果
	/// （原版 `Board::MouseDownWithPlant()` 的 `SEED_WALLNUT || SEED_TALLNUT` 分支）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> COLUMN_REPLACE_NUT_IDS = new Godot.Collections.Array<StringName> { "pvz:wall_nut", "pvz:tall_nut" };

	/// <summary>
	/// 南瓜头（原版 `SEED_PUMPKINSHELL`）：整列补种时同格已有南瓜头也拆旧换新
	/// </summary>
	public static readonly StringName COLUMN_PUMPKIN_ID = "pvz:pumpkin";

	/// <summary>
	/// 最后一波之后，墓碑 / 水面 / 空投补僵尸的延迟（原版 `mRiseFromGraveCounter = 210`）
	/// </summary>
	public const float GRAVE_RISE_DELAY = 2.1f;

	/// <summary>
	/// 冰川菇整屏冰冻时长（原版 `Plant::IceZombies()` 写 `mIceTrapCounter = 300`）
	/// </summary>
	public const float ICE_TRAP_SECONDS = 3.0f;

	/// <summary>
	/// 泳池关最后一波冒僵尸的候选列（原版 `SpawnZombiesFromPool()`：第 5~8 列 × 水道行）
	/// </summary>
	public const int POOL_RISE_FIRST_COL = 5;

	public const int POOL_RISE_LAST_COL = 8;

	/// <summary>
	/// 屋顶关最后一波空投的候选列（原版 `SetupBungeeDrop()`：第 4~8 列 × 全部行）
	/// </summary>
	public const int SKY_DROP_FIRST_COL = 4;

	public const int SKY_DROP_LAST_COL = 8;

	/// <summary>
	/// 蹦极僵尸（原版 `ZOMBIE_BUNGEE`；屋顶空投与 5-5 共用）
	/// </summary>
	public static readonly StringName BUNGEE_ZOMBIE_ID = "pvz:bungee";

	/// <summary>
	/// 弹坑贴图左上角相对格子左上角的偏移（原版 `GridItem::DrawCrater()`：
	/// `aXPos = GridToPixelX - 8`、`aYPos = GridToPixelY + 40`，是 `DrawImageCel` 的**左上角**不是图心）
	/// </summary>
	public static readonly Vector2 CRATER_OFFSET = new Vector2(-8.0f, 40.0f);

	/// <summary>
	/// 僵尸出生点相对棋盘右沿的偏移（原版 `mPosX = 780 + Rand(40)`，棋盘右沿 800）
	/// </summary>
	public const float ZOMBIE_SPAWN_OFFSET_X = -20.0f;

	/// <summary>
	/// 一波内每只的入场随机错开（原版 `ZOMBIE_START_RANDOM_OFFSET` = 40）
	/// </summary>
	public const float ZOMBIE_SPAWN_RANDOM_OFFSET = 40.0f;

	/// <summary>
	/// 撑杆跳的专属出生点（原版 `ZombieInitialize()` 的
	/// `mPosX = WIDE_BOARD_WIDTH + 70 + Rand(10)` = 870~879，比普通僵尸再远 90）
	///
	/// 它跑得比谁都快，原版靠站位拉开起跳时机；相对上面的 780 基准多 90，随机只有 0~10。
	/// </summary>
	public const float POLE_VAULTER_SPAWN_EXTRA = 90.0f;

	public const float POLE_VAULTER_SPAWN_RANDOM = 10.0f;

	/// <summary>
	/// 本关定义（参数 + 流程）
	/// </summary>
	public BattleLevel level = null;

	/// <summary>
	/// 本关场景设置（地形 / 昼夜 / 底图 / 地图）
	/// </summary>
	public BattleSceneSetting scene = null;

	/// <summary>
	/// 周目（1 = 首周目）
	/// </summary>
	public int round_index = 1;

	/// <summary>
	/// 战斗段执行器（波次 / 倒计时 / 胜负）
	/// </summary>
	public BattleFlow flow = null;

	/// <summary>
	/// 出战卡槽的逻辑状态（阳光 / 冷却 / 拿起）
	/// </summary>
	public SeedBank seed_bank = null;

	/// <summary>
	/// 本关地图（装配失败时为 null，只铺底图）
	/// </summary>
	public BattleMap map = null;

	/// <summary>
	/// 实体父节点（地图的 `Lawn`；没有地图时退回本节点）
	/// </summary>
	public Node battlefield = null;

	/// <summary>
	/// 注册表集合（建植物 / 僵尸走各自的工厂）
	/// </summary>
	public ModRegistries registries = null;

	/// <summary>
	/// 场上的植物（只记本类创建的，移除后摘掉）
	/// </summary>
	private Godot.Collections.Array<Plant> _plants = new Godot.Collections.Array<Plant> {  };

	/// <summary>
	/// 场上的僵尸
	/// </summary>
	private Godot.Collections.Array<Zombie> _zombies = new Godot.Collections.Array<Zombie> {  };

	/// <summary>
	/// 格子占用：`lane * PLANT_COLUMNS + col` → 该格植物栈（下标 0 最底下；叠种往上加）
	/// </summary>
	private GodotDictionary _plant_cells = new GodotDictionary {  };

	/// <summary>
	/// 场上的墓碑（格子 key → `GraveStone`；原版 `mGridItems` 里的 GRAVESTONE 那一支）
	/// </summary>
	private GodotDictionary _graves = new GodotDictionary {  };

	/// <summary>
	/// 场上的梯子（格子 key → `Ladder`；原版 `mGridItems` 的 GRIDITEM_LADDER）
	/// </summary>
	private GodotDictionary _ladders = new GodotDictionary {  };

	/// <summary>
	/// 最后一波发完后、墓碑里爬僵尸的倒计时（原版 `mRiseFromGraveCounter = 210`）
	/// </summary>
	private float _grave_rise_left = -1.0f;

	/// <summary>
	/// 墓碑僵尸算在哪一波（写进 `Zombie.from_wave`，供「本波还剩多少血」统计）
	/// </summary>
	private int _grave_rise_wave = 0;

	/// <summary>
	/// 冰川菇整屏冰冻的剩余秒数（原版 `Board::mIceTrapCounter = 300`）：
	/// 这段时间里原版**不补**最后一波的池子 / 空投僵尸（`SpawnZombiesFromPool/Sky` 开头就 return）
	/// </summary>
	public float ice_trap_left = 0.0f;

	/// <summary>
	/// 弹坑：格子 key → `{"left": 剩余秒数, "span": 总时长, "node": Sprite2D, "lane"/"col": 格号,
	/// "pool"/"fading": 状态, "base": 贴图左上角}`（末日菇留 180 秒，期间不能种）
	/// </summary>
	private GodotDictionary _craters = new GodotDictionary {  };

	/// <summary>
	/// 弹坑水面浮动的时钟（原版用 `mMainCounter`，100 tick 一个来回 = 1 秒一个周期）
	/// </summary>
	private float _crater_clock = 0.0f;

	/// <summary>
	/// 本场累计出过的僵尸数（清场判定的门槛：从没出过怪就不算「打完」）
	/// </summary>
	private int _spawned_zombies = 0;

	/// <summary>
	/// 本关奖励是否已经结算过（原版 `Board::mLevelAwardSpawned` / `mLevelComplete`）：
	/// 魅惑判胜与正常清场只允许触发一次
	/// </summary>
	private bool _level_award_spawned = false;

	/// <summary>
	/// `battle_started` 是否已经发过
	/// </summary>
	private bool _started_emitted = false;

	/// <summary>
	/// `battle_finished` 是否已经发过（流程的 WIN / LOSE 只应结算一次）
	/// </summary>
	private bool _finished_emitted = false;

	/// <summary>
	/// `battle_ended` 是否已经发过（战利品动画只该收尾一次）
	/// </summary>
	private bool _ended_emitted = false;

	/// <summary>
	/// 是否已经收尾（退出关卡后不再推进卡槽 / 出怪 / 种植）
	/// </summary>
	private bool _closing = false;

	/// <summary>
	/// 出怪入场位置随机（原版 `Rand(ZOMBIE_START_RANDOM_OFFSET)`）
	/// </summary>
	private RandomNumberGenerator _spawn_rng;

	/// <summary>
	/// 僵王服务（`is_final_boss` 关才建；召唤 / 踩踏 / 吐球 / 清场都在 `BossServices` 里）
	/// </summary>
	public BossServices boss = null;


	/// <summary>
	/// 配好一场战斗：接管流程 / 卡槽 / 地图；失败返回 false（已打日志）
	///
	/// 三个可选参数留给宿主注入已经装配好的那几件（宿主先建好再交接）；
	/// 传 null 时本类自己造：流程按 `level.flow_id` 建、卡槽按关卡卡组建、
	/// 地图按 `scene.map_scene` 实例化（一图一个场景）。
	/// 无论哪种来源，**地图都经由 `BattleMap.activate()` 激活**：底图 / 几何 / 每格地形 /
	/// 泳池 / 雾都在那一个脚本里，本类不重复算；装配后的引用都归这里，
	/// 宿主与表现层只通过本类取用。
	/// </summary>
	private Godot.Collections.Array<LawnMower> _mowers = new();
	private bool _mowers_built = false;
	public bool pool_cleaner_owned = false;
	public bool roof_cleaner_owned = false;
	public bool wall_nut_first_aid_owned = false;
	private GodotDictionary _mower_wave_by_lane = new GodotDictionary();
	private Rake _rake = null;
	private bool _rake_placed = false;
	private bool _boss_mode_field_unused = false;

	#region 装配 / 生命周期

	/// <summary>
	/// 配好一场战斗：接管流程 / 卡槽 / 地图；失败返回 false（已打日志）
	///
	/// 三个可选参数留给宿主注入已经装配好的那几件（宿主先建好再交接）；
	/// 传 null 时本类自己造：流程按 `level.flow_id` 建、卡槽按关卡卡组建、
	/// 地图按 `scene.map_scene` 实例化（一图一个场景）。
	/// 无论哪种来源，**地图都经由 `BattleMap.activate()` 激活**：底图 / 几何 / 每格地形 /
	/// 泳池 / 雾都在那一个脚本里，本类不重复算；装配后的引用都归这里，
	/// 宿主与表现层只通过本类取用。
	/// </summary>
	public bool setup(BattleLevel level_def, BattleSceneSetting scene_setting, int round = 1,
		ModRegistries regs = null, BattleFlow flow_instance = null, SeedBank seed_bank_instance = null,
		BattleMap map_instance = null, ulong seed = 0)
	{
		if (level_def == null)
		{
			Log.Error("BattleManager：关卡定义为空，无法建立战斗");
			return false;
		}
		level = level_def;
		scene = scene_setting;
		round_index = Mathf.Max(round, 1);
		registries = regs;
		_plants.Clear();
		_zombies.Clear();
		_plant_cells.Clear();
		_graves.Clear();
		graves_cleared = 0;
		_ladders.Clear();
		_grave_rise_left = -1.0f;
		_grave_rise_wave = 0;
		ice_trap_left = 0.0f;
		_craters.Clear();
		_crater_clock = 0.0f;
		_mowers.Clear();
		_mowers_built = false;
		_rake = null;
		_rake_placed = false;
		_mower_wave_by_lane.Clear();
		_spawned_zombies = 0;
		_level_award_spawned = false;
		boss = null;
		_started_emitted = false;
		_finished_emitted = false;
		_ended_emitted = false;
		_closing = false;
		_spawn_rng ??= new RandomNumberGenerator();
		if (seed != 0)
		{
			// 联机「可设种子」：同一个种子两端同一串出怪 / 掉落
			_spawn_rng.Seed = seed;
		}
		else
		{
			_spawn_rng.Randomize();
		}
		if (flow_instance != null)
		{
			flow = flow_instance;
		}
		else
		{
			flow = BattleFlows.create_any(registries, level.flow_id);
			if (flow == null)
			{
				Log.Error($"BattleManager：战斗流程取不到（{level.flow_id}）");
				return false;
			}
			level.configure_flow(flow, scene, round_index);
		}
		_connect_flow();
		// 波长逻辑（提前发波）要问「本波还剩多少血」——原版 `Board::TotalZombiesHealthInWave()`
		flow.set_wave_health_provider(Callable.From((int wave_number) => get_wave_health(wave_number)));
		if (seed_bank_instance != null)
		{
			seed_bank = seed_bank_instance;
			_connect_seed_bank();
		}
		else
		{
			_create_seed_bank();
		}
		if (map_instance != null)
		{
			_attach_map(map_instance);
		}
		else
		{
			_create_map();
		}
		// 小推车不在这里建：原版是「展示僵尸 → 选卡 → 铺草皮」演完之后才把车开进来，
		// 建早了会在预览 / 选卡期间露在视野左边（见 `_ensure_mowers()`）
		SetProcess(true);
		Log.Info($"战斗管理器：就绪（{level.level_id} / 场景 {(scene != null ? scene.id.ToString() : "?")} / " +
			$"地图 {get_row_count()} 行）");
		return true;
	}

	/// <summary>
	/// 收尾：停止每帧推进（退出关卡 / 切场景前调；节点随后随场景释放）
	/// </summary>
	public void shutdown()
	{
		SetProcess(false);
		_closing = true;
	}

	/// <summary>
	/// 战斗结束：宿主在**战利品动画播完、通关进度写完**之后调（原版 `CheckForGameEnd()` 那一拍）
	///
	/// 只发一次：`battle_ended` 给宿主注册的回调决定进哪个新场景，同拍转发总线
	/// `battle.level_finished`（payload = `result`：`won` / `level` / `next_level` / `round` /
	/// `unlocked` / `coins` / `result`）。中途退出不调这里，结算不会发生。
	/// </summary>
	public void end_battle(GodotDictionary result)
	{
		if (_ended_emitted)
		{
			return;
		}
		_ended_emitted = true;
		Log.Info($"战斗管理器：战斗结束（胜 {result["won"].AsBool()} / 下一关 {result["next_level"].AsInt32()}）");
		EmitSignal(SignalName.battle_ended, result);
		CoreEvents.emit(CoreEvents.BATTLE_LEVEL_FINISHED, result);
	}

	/// <summary>
	/// 每帧只推进卡槽冷却（战斗段倒计时归 `BattleEventStartBattle`）
	/// </summary>
	public override void _Process(double delta)
	{
		var dt = (float)delta;
		if (_closing || dt <= 0.0f)
		{
			return;
		}
		if (seed_bank != null)
		{
			seed_bank.advance(dt);
		}
		if (ice_trap_left > 0.0f)
		{
			ice_trap_left = Mathf.Max(ice_trap_left - dt, 0.0f);
		}
		// 墓碑补怪的倒计时只在战斗段走：原版 `mRiseFromGraveCounter` 在 `HasLevelAwardDropped()`
		// 之后就冻住（已经赢/输了，这一批不再冒出来）
		if (_grave_rise_left > 0.0f)
		{
			if (flow != null && !flow.is_running())
			{
				_grave_rise_left = -1.0f;
			}
			else
			{
				_grave_rise_left -= dt;
				if (_grave_rise_left <= 0.0f)
				{
					_grave_rise_left = -1.0f;
					_spawn_zombies_from_graves();
				}
			}
		}
		_advance_craters(dt);
	}

	#endregion

	#region 取用

	/// <summary>
	/// 战斗段执行器（宿主 `get_battle_flow()` 转发这个）
	/// </summary>
	public BattleFlow get_flow()
	{
		return flow;
	}

	/// <summary>
	/// 卡槽逻辑状态（卡槽栏每帧只读它）
	/// </summary>
	public SeedBank get_seed_bank()
	{
		return seed_bank;
	}

	/// <summary>
	/// 本关地图；没有地图场景时为 null
	/// </summary>
	public BattleMap get_map()
	{
		return map;
	}

	/// <summary>
	/// 有没有地图层（没有时宿主自己铺底图）
	/// </summary>
	public bool has_map()
	{
		return map != null;
	}

	/// <summary>
	/// 实体父节点（植物 / 僵尸实际挂的地方）
	/// </summary>
	public Node get_battlefield()
	{
		return battlefield != null ? battlefield : this;
	}

	/// <summary>
	/// 本关 id（事件 payload 里的稳定标识；还没 setup 时为空）
	/// </summary>
	public StringName get_level_key()
	{
		return level != null ? level.level_id : "";
	}

	/// <summary>
	/// 本场是不是夜晚（原版 `Board::StageIsNight()`）：影子贴图读它
	/// </summary>
	public bool is_night_stage()
	{
		if (map != null)
		{
			return map.is_night();
		}
		return scene != null && scene.is_night();
	}

	/// <summary>
	/// 本关行数（地图优先，退回场景数据的逐行地形）
	/// </summary>
	public int get_row_count()
	{
		if (map != null)
		{
			return map.rows;
		}
		if (scene != null)
		{
			return scene.get_rows();
		}
		return 0;
	}

	/// <summary>
	/// 场上的植物（过滤掉已释放的节点）
	/// </summary>
	public Godot.Collections.Array<Plant> get_plants()
	{
		var output = new Godot.Collections.Array<Plant>();
		foreach (var plant in _plants)
		{
			if (IsInstanceValid(plant))
			{
				output.Add(plant);
			}
		}
		return output;
	}

	/// <summary>
	/// 场上的僵尸（过滤掉已释放的节点）
	/// </summary>
	public Godot.Collections.Array<Zombie> get_zombies()
	{
		var output = new Godot.Collections.Array<Zombie>();
		foreach (var zombie in _zombies)
		{
			if (IsInstanceValid(zombie))
			{
				output.Add(zombie);
			}
		}
		return output;
	}

	/// <summary>
	/// 场上还活着的僵尸数
	/// </summary>
	public int get_living_zombie_count()
	{
		var count = 0;
		foreach (var zombie in _zombies)
		{
			if (IsInstanceValid(zombie) && zombie.is_alive())
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 场上还有没有「敌方」僵尸（原版 `Board::AreEnemyZombiesOnScreen()`）
	///
	/// 口径：活着 + 还有头 + 没被魅惑。砸罐子判「本批清完」用它，不是「所有活僵尸」——
	/// 被魅惑菇策反的僵尸不算敌人，换批时会被 `clear_pot_field()` 一起收掉（原版也是）。
	/// </summary>
	public bool has_enemy_zombie_on_screen()
	{
		foreach (var zombie in _zombies)
		{
			if (!IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (!zombie.has_head() || zombie.is_mind_controlled())
			{
				continue;
			}
			return true;
		}
		return false;
	}

	/// <summary>
	/// 某一波（1 起）现在还剩多少血（原版 `Board::TotalZombiesHealthInWave()`）
	///
	/// 口径：本体 + 头盔 + 护盾 ×0.2（原版对铁网门这类护盾打折）+ 飞行血（本作还没接飞行血，
	/// 恒为 0）；排除已倒地 / 已死、蹦极（空降的掉下来就算「不在这一波里」）与伴舞小鬼这类
	/// 「跟着别人出来的」（原版按 `mRelatedZombieID` 排除，本作还没有附属关系）。
	/// `BattleFlow` 每 tick 拿它判「清得快就提前发下一波」。
	/// </summary>
	public int get_wave_health(int wave_number)
	{
		if (wave_number <= 0)
		{
			return 0;
		}
		var total = 0;
		foreach (var zombie in _zombies)
		{
			if (!IsInstanceValid(zombie))
			{
				continue;
			}
			if (zombie.from_wave != wave_number || !zombie.is_alive())
			{
				continue;
			}
			if (zombie.id == "pvz:bungee")
			{
				continue;
			}
			total += zombie.get_health() + zombie.get_helmet_health()
				+ (int)(zombie.get_shield_health() * 0.2f);
		}
		return total;
	}

	/// <summary>
	/// 某一格最上面的植物（没有返回 null）
	///
	/// 玉米加农炮占两格（`get_column_span() = 2`），只在左半格登记，所以右半格要回查
	/// 「有没有一株的跨度盖住这一格」，否则右半格会被当成空格。
	/// </summary>
	public Plant get_plant_at(int lane, int col)
	{
		var key = cell_key(lane, col);
		if (_plant_cells.ContainsKey(key))
		{
			var stack = _plant_cells[key].AsGodotArray();
			for (var index = stack.Count - 1; index >= 0; index--)
			{
				if (stack[index].As<Plant>() is Plant plant && IsInstanceValid(plant))
				{
					return plant;
				}
			}
		}
		return get_plant_spanning(lane, col);
	}

	/// <summary>
	/// 跨度盖住这一格的植物（只有占两格的玉米加农炮会命中；其它植物跨度为 1，不会走到这里）
	/// </summary>
	public Plant get_plant_spanning(int lane, int col)
	{
		foreach (var plant in _plants)
		{
			if (plant == null || !IsInstanceValid(plant) || plant.lane != lane)
			{
				continue;
			}
			if (plant.definition == null)
			{
				continue;
			}
			var span = plant.definition.get_column_span();
			if (span > 1 && col >= plant.col && col < plant.col + span)
			{
				return plant;
			}
		}
		return null;
	}

	/// <summary>
	/// 某一格「蹦极眼里的最上面」那株植物（原版 `GetTopPlantAt(..., TOPPLANT_BUNGEE_ORDER)`）：
	/// 咖啡豆 → 普通植物 → 南瓜 → 花盆 / 莲叶。
	///
	/// 和 [method get_plant_at]（画面栈顶）不是一回事：南瓜套着植物时蹦极抓**里面的植物**，
	/// 南瓜留下；空花盆 / 空莲叶只有这一格没别的植物时才会被抓走。
	/// </summary>
	public Plant get_bungee_plant_at(int lane, int col)
	{
		Plant coffee = null;
		Plant normal = null;
		Plant pumpkin = null;
		Plant under = null;
		foreach (var plant in get_plants_at(lane, col))
		{
			if (plant == null || !IsInstanceValid(plant) || plant.definition == null)
			{
				continue;
			}
			string plant_id = plant.definition.id;
			if (plant_id == "pvz:coffee_bean")
			{
				coffee = plant;
			}
			else if (plant.definition.id == Plant.FLOWER_POT_ID || plant.is_lily_pad())
			{
				under = plant;
			}
			else if (plant_id == "pvz:pumpkin")
			{
				pumpkin = plant;
			}
			else
			{
				normal = plant;
			}
		}
		if (coffee != null)
		{
			return coffee;
		}
		if (normal != null)
		{
			return normal;
		}
		if (pumpkin != null)
		{
			return pumpkin;
		}
		if (under != null)
		{
			return under;
		}
		// 玉米加农炮占两格、只在左半格登记：右半格回查跨度
		return get_plant_spanning(lane, col);
	}

	/// <summary>
	/// 某一格的全部植物（从下往上；空数组 = 没有）
	/// </summary>
	public Godot.Collections.Array<Plant> get_plants_at(int lane, int col)
	{
		var output = new Godot.Collections.Array<Plant>();
		var key = cell_key(lane, col);
		if (!_plant_cells.ContainsKey(key))
		{
			return output;
		}
		foreach (var item in _plant_cells[key].AsGodotArray())
		{
			if (item.As<Plant>() is Plant plant && IsInstanceValid(plant))
			{
				output.Add(plant);
			}
		}
		return output;
	}

	/// <summary>
	/// 这一格的栈里有没有活着的水屋顶花盆（原版 `Board::GetFlowerPotAt()`）。
	///
	/// 种在花盆里的植物（含罩在盆中植物上的南瓜头 / 咖啡豆）要按
	/// `PlantFlowerPotHeightOffset()` 往上抬 5 px，所以不能只看「最上层是不是花盆」。
	/// </summary>
	private bool _cell_has_flower_pot(int lane, int col)
	{
		foreach (var other in get_plants_at(lane, col))
		{
			if (other != null && other.is_alive() && other.id == Plant.FLOWER_POT_ID)
			{
				return true;
			}
		}
		return false;
	}

	#region 梯子

	/// <summary>
	/// 这一格有没有已经架好的梯子（梯子僵尸放梯前的「该格无梯」判断也走这里）
	/// </summary>
	public bool has_ladder_at(int lane, int col)
	{
		var key = cell_key(lane, col);
		var ladder = _ladders.ContainsKey(key) ? _ladders[key].As<Ladder>() : null;
		return ladder != null && IsInstanceValid(ladder);
	}

	/// <summary>
	/// 在格子上架一把梯子（原版 `Board::AddALadder()`）：已经有就返回原来那把
	///
	/// 梯子挂在战场层、只做贴图；爬梯判定由 `ZombieClimbComponent` 读 `has_ladder_at()`。
	/// </summary>
	public Ladder add_ladder(int lane, int col)	{
		var key = cell_key(lane, col);
		if (_ladders.ContainsKey(key))
		{
			if (_ladders[key].As<Ladder>() is Ladder existing && IsInstanceValid(existing))
			{
				return existing;
			}
		}
		var at = new Vector2(col * 80.0f, lane * 100.0f + BattleMap.LAWN_YMIN);
		if (map != null)
		{
			at = map.grid_to_pixel(col, lane);
		}
		var ladder = new Ladder
		{
			Name = $"Ladder_{lane}_{col}",
		};
		ladder.setup(lane, col, at);
		get_battlefield().AddChild(ladder);
		_ladders[key] = ladder;
		return ladder;
	}

	/// <summary>
	/// 拆掉一格上的梯子（原版 `GridItemDie()`）：蹦极抓走该格植物时顺手拆梯
	/// （`Zombie::BungeeStealTarget()` 里的 `GetLadderAt() → GridItemDie()`）
	/// </summary>
	public void remove_ladder(int lane, int col)
	{
		var key = cell_key(lane, col);
		if (!_ladders.ContainsKey(key))
		{
			return;
		}
		if (_ladders[key].As<Ladder>() is Ladder ladder && IsInstanceValid(ladder))
		{
			ladder.QueueFree();
		}
		_ladders.Remove(key);
	}

	#endregion

	#region 蹦极僵尸

	/// <summary>
	/// 蹦极选目标格（原版 `Zombie::PickBungeeZombieTarget()`）：
	/// 有植物的格权重 10000、空格 1；墓碑 / 已解除土地 / 咬咬碑 / 玉米加农炮不选；
	/// 别的蹦极已经盯上的格不重复选。没格可选返回 `(-1, -1)`。
	///
	/// [param excluded] 调用方额外排除的格（一般不用）。
	/// [param column] 只在这一列里挑（-1 = 全盘）；僵王 `BossBungeeSpawn()` 的
	/// `PickBungeeZombieTarget(mTargetCol + i)` 就是按列挑。
	/// </summary>
	public Vector2I pick_bungee_target(GodotArray excluded = null, int column = -1)
	{
		var excluded_cells = excluded ?? new GodotArray();
		var taken = new GodotDictionary();
		foreach (var zombie in _zombies)
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (zombie.bungee != null && zombie.bungee.has_target())
			{
				taken[zombie.bungee.target_cell] = true;
			}
		}
		var cells = new System.Collections.Generic.List<Vector2I>();
		var weights = new System.Collections.Generic.List<int>();
		var total = 0;
		// 原版 `CountBungeesTargetingSunFlowers() == CountSunFlowers() - 1` 时本次不许再选产阳光植物
		// （最后一只向日葵留给地面僵尸，别被蹦极全偷光）
		bool allow_sunflower = _count_bungees_on_sun_plants() != _count_sun_plants() - 1;
		for (var lane = 0; lane < get_row_count(); lane++)
		{
			if (map != null && !map.can_use_row(lane))
			{
				continue;
			}
			for (var col = 0; col < PLANT_COLUMNS; col++)
			{
				if (column >= 0 && col != column)
				{
					continue;
				}
				var cell = new Vector2I(col, lane);
				if (taken.ContainsKey(cell) || excluded_cells.Contains(cell))
				{
					continue;
				}
				if (get_grave_at(lane, col) != null)
				{
					continue;
				}
				var weight = 1;
				var plant = get_bungee_plant_at(lane, col);
				if (plant != null)
				{
					if (!allow_sunflower && _makes_sun(plant))
					{
						continue;
					}
					if (plant.definition != null && (plant.definition.id == GRAVE_BUSTER_ID
						|| plant.definition.id == "pvz:cob_cannon"))
					{
						continue;
					}
					weight = 10000;
				}
				cells.Add(cell);
				weights.Add(weight);
				total += weight;
			}
		}
		if (cells.Count == 0 || total <= 0)
		{
			return new Vector2I(-1, -1);
		}
		var roll = (int)(GD.Randi() % (uint)total);
		for (var index = 0; index < cells.Count; index++)
		{
			roll -= weights[index];
			if (roll < 0)
			{
				return cells[index];
			}
		}
		return cells[cells.Count - 1];
	}

	/// <summary>
	/// 原版 `Plant::MakesSun()`：向日葵 / 双子向日葵 / 阳光菇
	/// </summary>
	public static bool _makes_sun(Plant plant)
	{
		if (plant == null || plant.definition == null)
		{
			return false;
		}
		string id = plant.definition.id;
		return id == "pvz:sunflower" || id == "pvz:twin_sunflower" || id == "pvz:sun_shroom";
	}

	/// <summary>
	/// 原版 `Board::CountSunFlowers()`：场上还活着的产阳光植物数
	/// </summary>
	public int _count_sun_plants()
	{
		int count = 0;
		foreach (var plant in get_plants())
		{
			if (plant != null && plant.is_alive() && _makes_sun(plant))
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 原版 `CountBungeesTargetingSunFlowers()`：已经瞄着产阳光植物的蹦极数
	/// </summary>
	public int _count_bungees_on_sun_plants()
	{
		int count = 0;
		foreach (var zombie in _zombies)
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (zombie.bungee == null || !zombie.bungee.has_target())
			{
				continue;
			}
			Vector2I cell = zombie.bungee.target_cell;
			if (cell.X < 0 || cell.Y < 0)
			{
				continue;
			}
			if (_makes_sun(get_plant_at(cell.Y, cell.X)))
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 蹦极把一格最上面的植物「拎起来」（原版 `BungeeStealTarget()`）：
	/// 从棋盘除名（`plant_removed` 照发、原因 `bungee`）、让它整棵停摆、拆该格梯子，
	/// 节点交给蹦极抱着摆位置；真正销毁在升空末尾（或者被抓中打死时）。
	/// 花盆 / 莲叶垫底那一层留下。
	/// </summary>
	public Plant take_plant_for_bungee(int lane, int col)
	{
		var plant = get_bungee_plant_at(lane, col);
		if (plant == null)
		{
			return null;
		}
		string stolen_id = plant.definition != null ? plant.definition.id : "";
		bool had_pumpkin = false;
		foreach (var other in get_plants_at(lane, col))
		{
			if (other != null && other.is_alive() && other.definition != null
				&& other.definition.id == "pvz:pumpkin")
			{
				had_pumpkin = true;
				break;
			}
		}
		// 原版 `BungeeStealTarget()`：抓走这一格的植物时，先把该格的梯子拆掉
		remove_ladder(lane, col);
		plant.set_death_cause("bungee");
		plant.begin_bungee_carry();
		// 只除名，不走 `die()`：节点要留着被蹦极抱着升空
		_on_plant_removed(plant);
		Log.Info($"战斗管理器：蹦极拎起 ({lane}, {col}) 的 {plant.id}");
		// 原版 `BungeeLiftTarget()`：香蒲被拎走、格子里还套着南瓜 → 水下补一片荷叶
		if (stolen_id == "pvz:cattail" && had_pumpkin)
		{
			spawn_plant_at("pvz:lily_pad", lane, col);
		}
		return plant;
	}

	/// <summary>
	/// 蹦极没抓成（「刚抓住、还没抬起来」那段被打死）把植物放回格子：
	/// 原版 `BungeeDropPlant()` 的 `GETTING_GRABBED_BY_BUNGEE → NOT_ON_BUNGEE`
	/// </summary>
	public void return_plant_from_bungee(Plant plant)
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		plant.end_bungee_carry();
		_plants.Add(plant);
		_register_plant(plant, plant.lane, plant.col);
		Log.Info($"战斗管理器：蹦极没抓走 ({plant.lane}, {plant.col}) 的 {plant.id}，放回原位");
	}

	#endregion

	#region 投石车僵尸

	/// <summary>
	/// 投石车选目标（原版 `Zombie::FindCatapultTarget()`）：
	/// 同行、目标植物整株在车头左侧至少 100 px、能吃、不是地刺 / 缠绕水草 / 载体（莲叶 / 花盆），
	/// 取**最靠左**那一列最上面的植物。没有返回 null。
	/// </summary>
	public Plant find_catapult_target(int lane, float zombie_x)
	{
		Plant best = null;
		foreach (var plant in get_plants())
		{
			if (plant == null || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane != lane || !plant.can_be_eaten() || plant.is_carrier())
			{
				continue;
			}
			if (zombie_x < plant.Position.X + 100.0f)
			{
				continue;
			}
			if (best == null || plant.col < best.col)
			{
				best = plant;
			}
		}
		if (best == null)
		{
			return null;
		}
		return get_plant_at(lane, best.col);
	}

	/// <summary>
	/// 投石车打一发篮球（原版 `Zombie::ZombieCatapultFire()`）：
	/// 出膛点 = 僵尸 + `(113, -44)`；按目标植物中心反解抛物线（屋顶要带坡度补偿）；
	/// 篮球归子弹层（`pvz:basketball`，75 伤害、`hits_plants`），撞到植物就收场。
	/// </summary>
	public Bullet catapult_fire(Zombie zombie, Plant target)
	{
		if (zombie == null || target == null || !zombie.is_alive() || !target.is_alive())
		{
			return null;
		}
		var bullet = BulletRegistry.create(registries, "pvz:basketball", Entity.Faction.ZOMBIE, zombie);
		if (bullet == null)
		{
			Log.Warn("投石车：篮球建不出来");
			return null;
		}
		bullet.set_cell(zombie.lane);
		get_battlefield().AddChild(bullet);
		var muzzle = zombie.Position + new Vector2(113.0f, -44.0f);
		var ground_delta = default(Callable);
		if (map != null)
		{
			var lane = zombie.lane;
			var origin_ground = map.get_zombie_y(muzzle.X, lane);
			ground_delta = Callable.From((float x) => map.get_zombie_y(x, lane) - origin_ground);
		}
		var shadow = float.NaN;
		if (map != null && zombie.lane >= 0)
		{
			shadow = map.grid_to_pixel(0, zombie.lane).Y + Bullet.SHADOW_GROUND_OFFSET;
		}
		bullet.launch_lobbed(muzzle, target.get_collision_rect(), ground_delta, shadow);
		return bullet;
	}

	#endregion

	/// <summary>
	/// 某一格能不能种：弹坑（末日菇留下的）期间不能种
	/// </summary>
	public bool is_crater_at(int lane, int col)
	{
		return _craters.ContainsKey(cell_key(lane, col));
	}

	/// <summary>
	/// 冰川菇整屏冰冻开闸（原版 `Plant::IceZombies()` 的 `mIceTrapCounter = 300`）：
	/// 冰冻没解之前，最后一波的池子 / 空投补怪整体跳过
	/// </summary>
	public void note_ice_freeze(float seconds = ICE_TRAP_SECONDS)
	{
		ice_trap_left = Mathf.Max(ice_trap_left, seconds);
	}

	/// <summary>
	/// 冰川菇冰冻还没解（原版 `mIceTrapCounter &gt; 0`）：水面停帧、进水改冻在冰面都由它派生
	/// </summary>
	public bool is_ice_frozen()
	{
		return ice_trap_left > 0.0f;
	}

	/// <summary>
	/// 冰冻还剩多少秒（原版 `mIceTrapCounter / 100`；`ZombiePoolComponent` 每帧抄这个值冻僵尸）
	/// </summary>
	public float get_ice_left()
	{
		return ice_trap_left;
	}

	/// <summary>
	/// 记一个弹坑（末日菇 `mGridItemCounter = 18000`）：同一格重复覆盖计时
	///
	/// 弹坑只挡种植，不挡僵尸；画面照原版 `GridItem::DrawCrater()`：
	/// 陆地分白天 / 夜晚两帧（`crater.png` cel0 / cel1），存在期后半段换成 `crater_fading.png` 的同号帧，
	/// 泳池分白天夜晚上下浮动，屋顶按列换左 / 中两张图，最后 25 tick 线性淡出。
	/// </summary>
	public void add_crater(int lane, int col, float seconds)
	{
		if (lane < 0 || col < 0)
		{
			return;
		}
		var key = cell_key(lane, col);
		if (_craters.ContainsKey(key))
		{
			var existed = _craters[key].AsGodotDictionary();
			existed["left"] = seconds;
			existed["span"] = seconds;
			_apply_crater_frame(existed, false);
			return;
		}
		var sprite = new Sprite2D
		{
			Name = "Crater",
			// 原版 `DrawImageCel` 的坐标是左上角，按图心摆会整块往左上串到上一格
			Centered = false,
		};
		var entry = new GodotDictionary
		{
			{ "left", seconds },
			{ "span", seconds },
			{ "node", sprite },
			{ "lane", lane },
			{ "col", col },
			{ "pool", false },
			{ "fading", false },
			{ "base", Vector2.Zero },
		};
		_apply_crater_frame(entry, false);
		sprite.ZIndex = RenderLayers.row(lane, RenderLayers.ROW_GROUND);
		get_battlefield().AddChild(sprite);
		_craters[key] = entry;
	}

	/// <summary>
	/// 按原版 `GridItem::DrawCrater()` 选图 / 选帧 / 摆位（125~296 行）
	///
	/// 所有弹坑图在 `resources.xml` 里都是 `cols="2"`：陆地两张图是 [白天, 夜晚]，
	/// 水面两张图是 [裂着, 收尾]，屋顶两张图是 [裂着, 收尾]。
	/// </summary>
	public void _apply_crater_frame(GodotDictionary entry, bool fading)
	{
		int lane = entry["lane"].AsInt32();
		int col = entry["col"].AsInt32();
		var sprite = entry["node"].As<Sprite2D>();
		bool pool = map != null && map.is_pool_row(lane);
		bool night = map != null && map.is_night();
		bool roof = map != null && map.is_roof_stage();
		string path = "res://pak/images/crater.png";
		int cel = 0;
		var shift = Vector2.Zero;
		if (pool)
		{
			/* `IsPoolSquare` 分支：白天夜晚两张图，收尾换 cel1，另外叠一层 sin 上下浮动 */
			path = night ? "res://pak/images/crater_water_night.png" : "res://pak/images/crater_water_day.png";
			cel = fading ? 1 : 0;
		}
		else if (roof)
		{
			/* `StageHasRoof` 分支：左 / 中两张图，各自的补正不同 */
			if (col < 5)
			{
				path = "res://pak/images/crater_roof_left.png";
				shift = new Vector2(16.0f, -16.0f);
			}
			else
			{
				path = "res://pak/images/crater_roof_center.png";
				shift = new Vector2(18.0f, -9.0f);
			}
			cel = fading ? 1 : 0;
		}
		else if (night)
		{
			/* 夜晚：`aCelCol = 1`，收尾同一帧号换成 `crater_fading.png` */
			cel = 1;
			if (fading)
			{
				path = "res://pak/images/crater_fading.png";
			}
		}
		else if (fading)
		{
			path = "res://pak/images/crater_fading.png";
		}
		var texture = AssetRegistry.get_texture(path);
		if (texture != null && sprite != null)
		{
			var size = texture.GetSize();
			var cel_width = size.X / 2.0f;
			sprite.Texture = new AtlasTexture
			{
				Atlas = texture,
				Region = new Rect2(cel_width * cel, 0.0f, cel_width, size.Y),
			};
		}
		var base_pos = map != null ? map.get_plant_anchor(col, lane) + CRATER_OFFSET : Vector2.Zero;
		entry["base"] = base_pos + shift;
		entry["pool"] = pool;
		entry["fading"] = fading;
		if (sprite != null)
		{
			sprite.Position = base_pos + shift;
		}
	}

	/// <summary>
	/// 弹坑计时：存在期后半段换收尾贴图、最后 0.25 秒淡出、到点删节点
	/// （原版 `DrawCrater()` 的两条判据：`fading = mGridItemCounter &lt; 9000`、`mGridItemCounter &lt; 25` 时 alpha 255→0）
	/// </summary>
	public void _advance_craters(float delta)
	{
		if (_craters.Count == 0)
		{
			return;
		}
		_crater_clock += delta;
		var expired = new System.Collections.Generic.List<int>();
		foreach (var raw_key in _craters.Keys)
		{
			var key = raw_key.AsInt32();
			var entry = _craters[raw_key].AsGodotDictionary();
			var left = entry["left"].AsSingle() - delta;
			entry["left"] = left;
			var span = Mathf.Max(entry["span"].AsSingle(), 0.0001f);
			bool fading = left < span * 0.5f;
			if (fading != entry["fading"].AsBool())
			{
				_apply_crater_frame(entry, fading);
			}
			if (entry["node"].As<Sprite2D>() is Sprite2D sprite && IsInstanceValid(sprite))
			{
				var color = sprite.Modulate;
				color.A = Mathf.Clamp(left / 0.25f, 0.0f, 1.0f);
				sprite.Modulate = color;
				if (entry["pool"].AsBool())
				{
					/* 原版 `aYPos += sin(mGridY*PI + mGridX*PI*0.25 + mMainCounter*PI*2/200) * 2`：
					   `mMainCounter` 是 tick（100/秒），每 tick 走 `2π/200` → 200 tick 一个整周期 = 2 秒 */
					var base_pos = entry["base"].AsVector2();
					float phase = entry["lane"].AsInt32() * Mathf.Pi
						+ entry["col"].AsInt32() * Mathf.Pi * 0.25f
						+ _crater_clock * Mathf.Pi;
					sprite.Position = new Vector2(base_pos.X, base_pos.Y + Mathf.Sin(phase) * 2.0f);
				}
			}
			if (left <= 0.0f)
			{
				expired.Add(key);
			}
		}
		foreach (var key in expired)
		{
			var entry = _craters[key].AsGodotDictionary();
			if (entry["node"].As<Sprite2D>() is Sprite2D sprite && IsInstanceValid(sprite))
			{
				sprite.QueueFree();
			}
			_craters.Remove(key);
		}
	}

	/// <summary>
	/// 格子 key（暴露给外部做同口径索引）
	/// </summary>
	public static int cell_key(int lane, int col)
	{
		return lane * PLANT_COLUMNS + col;
	}

	#endregion

	#region 阳光

	/// <summary>
	/// 加 / 减阳光（阳光系统捡到阳光时调；负数就是扣）
	/// </summary>
	public void add_sun(int amount)
	{
		seed_bank?.add_sun(amount);
	}

	/// <summary>
	/// 阳光被点走、正在飞向卡槽：先记进「在途」，此刻就能拿卡（原版 `CountSunBeingCollected()`）
	/// </summary>
	public void add_pending_sun(int amount)
	{
		seed_bank?.add_pending_sun(amount);
	}

	/// <summary>
	/// 阳光飞到卡槽：在途转余额，并让刚够买的卡闪一下（原版 `ScoreCoin()` → `FlashIfReady()`）
	/// </summary>
	public void collect_sun(int amount)
	{
		seed_bank?.collect_sun(amount);
	}

	#endregion

	#region 植物

	/// <summary>
	/// 植物区占几列（我是僵尸的「红线」；僵尸只能放右侧）
	/// </summary>
	public int get_izombie_plant_columns()
	{
		if (level == null)
		{
			return 0;
		}
		return Mathf.Clamp(level.izombie_plant_columns, 1, PLANT_COLUMNS - 1);
	}

	/// <summary>
	/// 这一格是不是「坚果愈合术」的对象：买过 + 同种坚果（坚果 / 高坚果 / 南瓜头）+ 已裂到 2/3 以下
	///
	/// 原版 `Board::CanPlantAt()`：先看 `mPurchases[STORE_ITEM_FIRSTAID]`，再要求
	/// `mPlantHealth < mPlantMaxHealth * 2 / 3` 且同种（南瓜头另一条分支，口径相同）。
	/// 整数除法与 `PlantNutComponent._crack_stage()` 一致（4000 血 → 2666 才够第一道裂纹）。
	/// </summary>
	public bool is_first_aid_target(Plant plant, StringName plant_id)
	{
		if (!wall_nut_first_aid_owned || plant == null || !IsInstanceValid(plant))
		{
			return false;
		}
		if (!plant.is_alive() || !FIRST_AID_PLANT_IDS.Contains(plant_id))
		{
			return false;
		}
		if (plant.id != plant_id)
		{
			return false;
		}
		if (plant.get_max_health() <= 0)
		{
			return false;
		}
		var threshold = plant.get_max_health() * 2 / 3;
		return plant.get_health() < threshold;
	}

	/// <summary>
	/// 这一格现在能不能种这张卡：空串 = 能种，否则是给玩家看的原因
	/// </summary>
	public string get_place_reject_reason(int card_index, int lane, int col)
	{
		if (_closing)
		{
			return "战斗已经结束";
		}
		if (seed_bank == null)
		{
			return "卡槽不可用";
		}
		var reason = seed_bank.get_reject_reason(card_index);
		if (!string.IsNullOrEmpty(reason))
		{
			return reason;
		}
		if (lane < 0 || lane >= get_row_count())
		{
			return "这里不能种（行号越界）";
		}
		// 本关没铺草皮的行不能种（原版 1-1 首周目只有中间一行，见 `BattleMap.set_playable_rows()`）
		if (map != null && !map.can_use_row(lane))
		{
			return "这一行还没铺草皮";
		}
		if (col < 0 || col >= PLANT_COLUMNS)
		{
			return "这里不能种（列号越界）";
		}
		var card = seed_bank.get_card(card_index);
		if (card == null)
		{
			return "卡片数据缺失";
		}
		var def = PlantRegistry.find(registries, card.plant_id);
		if (def == null)
		{
			return "这张卡没有对应的植物";
		}
		return _get_def_place_reject_reason(def, lane, col);
	}

	/// <summary>
	/// 这一格现在能不能种这株植物（不走卡槽：拉霸 / 罐子里崩出来的「可用种子包」用它）
	///
	/// 规则与卡槽同一条 [method get_place_reject_reason]，只是跳过「卡是否就绪 / 阳光够不够」，
	/// 换成查询一个植物 id。空串 = 能种。
	/// </summary>
	public string get_plant_place_reject_reason(StringName plant_id, int lane, int col)
	{
		if (_closing)
		{
			return "战斗已经结束";
		}
		var def = PlantRegistry.find(registries, plant_id);
		if (def == null)
		{
			return "这株植物没有登记";
		}
		return _get_def_place_reject_reason(def, lane, col);
	}

	/// <summary>
	/// 系统规则那一段（越界 / 弹坑 / 已占 / 墓碑 / 水面 / 屋顶 / 关卡限种…）：
	/// 卡槽种植与免费种子包共用，[param def] 已经是解出来的植物定义
	/// </summary>
	public string _get_def_place_reject_reason(PlantDef def, int lane, int col)
	{
		if (lane < 0 || lane >= get_row_count())
		{
			return "这里不能种（行号越界）";
		}
		// 本关没铺草皮的行不能种（原版 1-1 首周目只有中间一行，见 `BattleMap.set_playable_rows()`）
		if (map != null && !map.can_use_row(lane))
		{
			return "这一行还没铺草皮";
		}
		if (col < 0 || col >= PLANT_COLUMNS)
		{
			return "这里不能种（列号越界）";
		}
		if (is_crater_at(lane, col))
		{
			return "这里有一个弹坑";
		}
		// 关卡自己的格子限种（观星：星星轮廓点上只收星星果 / 南瓜头）：
		// 系统规则（越界 / 弹坑 / 已占 / 墓碑…）照旧在下面判，关卡只加「这一关特有」的那几条
		if (level != null)
		{
			var level_reason = level.get_cell_plant_reject_reason(def, lane, col);
			if (!string.IsNullOrEmpty(level_reason))
			{
				return level_reason;
			}
		}
		// 玉米加农炮占两格（原版 `mWidth = 140`）：右邻格也必须空着、不是弹坑 / 墓碑 / 已占。
		// 例外是紫卡升级这一支：右邻那株玉米投手会跟着一起让位（原版 `IsValidCobCannonSpot()`）
		var span = def.get_column_span();
		if (span > 1)
		{
			var under = get_plant_at(lane, col);
			bool cob_upgrade = def.id == COB_CANNON_ID && under != null && under.id == KERNEL_PULT_ID;
			if (!cob_upgrade)
			{
				if (col + span > PLANT_COLUMNS)
				{
					return "玉米加农炮要占两格，右边没有地方了";
				}
				for (var offset = 1; offset < span; offset++)
				{
					var next_col = col + offset;
					if (is_crater_at(lane, next_col))
					{
						return "玉米加农炮要占两格，右边有弹坑";
					}
					if (get_plant_at(lane, next_col) != null)
					{
						return "玉米加农炮要占两格，右边已经有植物";
					}
					if (get_grave_at(lane, next_col) != null)
					{
						return "玉米加农炮要占两格，右边有墓碑";
					}
				}
			}
			else if (col + span > PLANT_COLUMNS || is_crater_at(lane, col + 1)
				|| get_grave_at(lane, col + 1) != null)
			{
				return "玉米加农炮要两株相邻的玉米投手";
			}
		}
		var top = get_plant_at(lane, col);
		if (top != null)
		{
			// 占两格的植物（玉米加农炮）右半格：不能再来一株
			if (top.definition != null && top.definition.get_column_span() > 1 && top.col != col)
			{
				return "玉米加农炮占着两格，这一格不能再种";
			}
		}
		if (top != null)
		{
			// 紫卡升级（原版 `Plant::IsUpgradableTo()`）：只能顶替对应的那张白卡。
			// 玉米炮另要右邻也是玉米投手（两株一起让位，见 `_consume_upgrade_base()`）
			if (_is_upgrade_target(top, def.id))
			{
				if (def.id == COB_CANNON_ID)
				{
					var second = get_plant_at(lane, col + 1);
					if (second == null || second.id != KERNEL_PULT_ID)
					{
						return "玉米加农炮要两株相邻的玉米投手";
					}
				}
				return "";
			}
			// 咖啡豆只能叫醒睡着的植物（原版 `CanPlantAt(SEED_INSTANT_COFFEE)`：下面那株
			// `mIsAsleep` 才放行、否则 `PLANTING_NEEDS_SLEEPING`）。南瓜头罩着睡蘑菇时，
			// 拿走的是下面那株，所以整栈都看一遍。
			if (def.behavior == PlantDef.BEHAVIOR_WAKE)
			{
				return _has_sleeping_plant_at(lane, col) ? "" : "咖啡豆只能种在睡着的植物上";
			}
			// 南瓜头罩在已有植物上（原版 `CanPlantAt(SEED_PUMPKINSHELL)`）：南瓜头不能再套南瓜头
			if (def.behavior == PlantDef.BEHAVIOR_PUMPKIN && top.definition != null
				&& top.definition.behavior != PlantDef.BEHAVIOR_PUMPKIN)
			{
				return "";
			}
			// 坚果愈合术：裂开的同种坚果 / 高坚果 / 南瓜头可以再种一次；旧株退场、新株满血顶上
			if (is_first_aid_target(top, def.id))
			{
				return "";
			}
			// 花盆是载体，但一格只垫一个（原版 `CanPlantAt(SEED_FLOWERPOT)` 的
			// `aNormalPlant || aUnderPlant || aPumpkinPlant` 一并拒绝）
			if (def.id == Plant.FLOWER_POT_ID)
			{
				return "这一格已经有植物了";
			}
			// 水生植物不能种在花盆 / 莲叶这些载体上：花盆在陆地会把它托在干地上，
			// 莲叶本来就占着水面（原版 `CanPlantAt()` 的 `IsAquaticPlant()` 检查在水池分支之前）。
			// 例外是猫尾草：原版它本身就算水生、能直接种水面，种在莲叶上时走「紫卡升级」那一支。
			if (def.is_aquatic() && !(def.id == CATTAIL_ID && top.is_lily_pad()))
			{
				return "水生植物只能种在水里";
			}
			// 莲叶是载体：上面可以再放一株（南瓜头也能直接罩上去），但地面植物不行 ——
			// 原版「垫底植物」那一段把土豆雷（`PLANTING_ONLY_ON_GROUND`）和地刺 / 钢地刺
			// （`PLANTING_NEEDS_GROUND`）直接拒掉；花盆上则不受这两条限制。
			if (top.is_carrier() && def.behavior != PlantDef.BEHAVIOR_LILY_PAD)
			{
				if (top.is_lily_pad())
				{
					if (def.id == POTATO_MINE_ID)
					{
						return "土豆雷只能种在地上";
					}
					if (def.behavior == PlantDef.BEHAVIOR_SPIKE)
					{
						return "地刺只能种在地上";
					}
				}
				return "";
			}
			// 紫卡落在不对的植物上：原版 `PLANTING_NEEDS_UPGRADE`（「需要种在对应的植物上」）
			if (is_upgrade_plant(def.id))
			{
				return "紫卡只能种在对应的植物上";
			}
			return "这一格已经有植物了";
		}
		// 墓碑（原版 `Board::CanPlantAt()` 的 SEED_GRAVEBUSTER 分支）：咬咬碑只能种在墓碑上；
		// 反过来，墓碑这一格也只有咬咬碑能种
		var grave = get_grave_at(lane, col);
		if (def.id == GRAVE_BUSTER_ID)
		{
			if (grave == null)
			{
				return "咬咬碑只能种在墓碑上";
			}
		}
		else if (grave != null)
		{
			return "这一格有墓碑，只有咬咬碑能种";
		}
		if (map != null)
		{
			var in_pool = map.is_pool_row(lane);
			if (in_pool && !def.is_aquatic())
			{
				return "水面只能种水生植物";
			}
			if (!in_pool && def.is_aquatic())
			{
				return "水生植物只能种在水里";
			}
			// 屋顶（原版 `Board::CanPlantAt()` 的 `StageHasRoof() && !aHasFlowerPot`）：
			// 花盆自己可以种在裸屋顶上，其它植物必须先有花盆垫底。
			if (map.needs_flower_pot() && def.id != Plant.FLOWER_POT_ID)
			{
				return "屋顶上要先放花盆";
			}
		}
		return "";
	}

	/// <summary>
	/// 这一格里有没有睡着的植物（咖啡豆的种植条件，原版 `mNormalPlant->mIsAsleep`；
	/// 南瓜头罩着睡蘑菇时下面那株也算）
	/// </summary>
	private bool _has_sleeping_plant_at(int lane, int col)
	{
		foreach (var plant in get_plants_at(lane, col))
		{
			if (plant != null && plant.is_alive() && plant.is_asleep())
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 这张卡是不是紫卡（原版 `Plant::IsUpgrade()`：在 `UPGRADE_BASES` 表里的八张）
	/// </summary>
	public static bool is_upgrade_plant(StringName plant_id)
	{
		return UPGRADE_BASES.ContainsKey(plant_id.ToString());
	}

	/// <summary>
	/// [param top] 这张白卡能不能被 [param plant_id] 顶掉（原版 `Plant::IsUpgradableTo()` 的前置配对）
	/// </summary>
	public static bool _is_upgrade_target(Plant top, StringName plant_id)
	{
		if (top == null || top.definition == null || !UPGRADE_BASES.ContainsKey(plant_id.ToString()))
		{
			return false;
		}
		return top.id == new StringName(UPGRADE_BASES[plant_id.ToString()].AsString());
	}

	/// <summary>
	/// 紫卡升级把底座顶掉（原版 `Plant::IsUpgradableTo()` + `Board::AddPlant()`）：
	/// 底座先 `Die()` 让位、新株满血顶上。猫尾草 ← 莲叶（reanim 自带底座）、
	/// 机枪豌豆 ← 双发、冰西瓜 ← 西瓜投手、双子向日葵 ← 向日葵、钢地刺 ← 地刺、
	/// 吸金磁 ← 磁力菇、忧郁菇 ← 大喷菇；玉米炮 ← 两株相邻玉米投手（两格一起让位）。
	///
	/// 原版铲掉 / 蹦极吊走猫尾草、且上面还压着南瓜头时会补回一层莲叶
	/// （`Board::MouseDownWithTool()` / `Zombie::BungeeLiftTarget()`）；本作一格一栈，
	/// 「猫尾草还在、上面压着南瓜头」这一格只会先掉南瓜头，那一支走不到，暂不实现。
	/// </summary>
	private void _consume_upgrade_base(int lane, int col, StringName plant_id)
	{
		if (!UPGRADE_BASES.ContainsKey(plant_id.ToString()))
		{
			return;
		}
		var base_id = new StringName(UPGRADE_BASES[plant_id.ToString()].AsString());
		var base_plant = get_plant_at(lane, col);
		if (base_plant == null || base_plant.id != base_id)
		{
			return;
		}
		base_plant.set_death_cause("upgrade");
		base_plant.die();
		// 玉米炮占两格：右邻那株玉米投手也一起让位（原版 `IsValidCobCannonSpot()` 要求左右都是玉米投手）
		if (plant_id == COB_CANNON_ID)
		{
			var second = get_plant_at(lane, col + 1);
			if (second != null && second.id == KERNEL_PULT_ID)
			{
				second.set_death_cause("upgrade");
				second.die();
			}
		}
		Log.Info($"战斗管理器：紫卡升级 {plant_id} 顶掉 ({lane}, {col}) 的 {base_id}");
	}

	/// <summary>
	/// 关卡自定义限种要弹给玩家的那句话（原版 `Board::MouseDownWithPlant()` → `DisplayAdvice`）
	///
	/// 只有**关卡自己**拒种时才返回文字：系统原因（这一格已经有植物 / 有墓碑 / 阳光不够…）
	/// 原版也不弹字幕，所以这里只转问 [method BattleLevel.get_cell_plant_reject_reason]。
	/// 空串 = 不用弹。
	/// </summary>
	public string get_place_advice(int card_index, int lane, int col)
	{
		if (level == null || seed_bank == null || lane < 0 || col < 0)
		{
			return "";
		}
		var card = seed_bank.get_card(card_index);
		if (card == null)
		{
			return "";
		}
		var def = PlantRegistry.find(registries, card.plant_id);
		if (def == null)
		{
			return "";
		}
		return level.get_cell_plant_reject_reason(def, lane, col);
	}

	/// <summary>
	/// 夜晚关的套色（原版 `IMAGE_PLANTSHADOW2`）：落地路里那四份「两行连写」统一到这里
	/// </summary>
	private void _apply_night_shadow(Plant plant)
	{
		var night = is_night_stage();
		plant.set_shadow_night(night);
		plant.set_stage_night(night);
	}

	/// <summary>
	/// 植物**落地**的唯一收尾口（按卡种 / 免费种子 / 模仿者变身 / 关卡摆位与联机镜像四条路共用）
	///
	/// 只做「入树之后大家都一样」的那一截：套房主编号 → 定格子 → 摆锚点 → 入树 → 记账 →
	/// 接 `removed` → 发 `plant_placed` / `BATTLE_PLANT_PLACED` →（可选）播种植特效。
	/// 判定、扣阳光、夜影、花盆抬高、叠层、换底座这些**有分歧的前置步骤留在调用方**。
	///
	/// [param card_index] 免费种子 / 关卡摆位传 -1；
	/// [param entity_id] 联机镜像的房主编号（必须在入树前套，`_Ready()` 才会按它登记在场表）；
	/// [param play_effect] 只有「玩家真的种下去」那两条路开（原版：开场摆位 / 变身不出泥点）；
	/// [param extra] 追加进 `BATTLE_PLANT_PLACED` 的字段（`imitater_target` / `morphed_from` 之类）。
	/// </summary>
	private Plant _admit_plant(Plant plant, int lane, int col, int card_index, bool free_seed,
		int entity_id, bool play_effect, GodotDictionary extra = null)
	{
		if (entity_id > 0)
		{
			plant.adopt_entity_id(entity_id);
		}
		plant.set_cell(lane, col);
		if (map != null)
		{
			plant.Position = map.get_plant_anchor(col, lane);
		}
		get_battlefield().AddChild(plant);
		_plants.Add(plant);
		_register_plant(plant, lane, col);
		plant.removed += () => _on_plant_removed(plant);
		EmitSignal(SignalName.plant_placed, plant);
		var payload = new GodotDictionary
		{
			{ "plant", plant },
			{ "card_index", card_index },
			{ "lane", lane },
			{ "col", col },
			{ "plant_id", plant.id },
		};
		// 与 `battle.plant_placing` 同口径：`free_seed` 只在「免费种子」时出现（别写成 false 常驻）
		if (free_seed)
		{
			payload["free_seed"] = true;
		}
		if (extra != null)
		{
			foreach (var key in extra.Keys)
			{
				payload[key] = extra[key];
			}
		}
		CoreEvents.emit(CoreEvents.BATTLE_PLANT_PLACED, payload);
		if (play_effect)
		{
			_play_planting_effect(plant, lane, col);
		}
		return plant;
	}

	/// <summary>
	/// 种下一张卡：成功返回植物实体（已入树、已扣阳光、已进冷却），失败返回 null
	///
	/// 落位：`BattleMap.get_plant_anchor()`（原版格子左上，与目标格子幽灵同一个点）；
	/// 没有地图时保持原点。
	/// </summary>
	public Plant place_plant(int card_index, int lane, int col)
	{
		var reason = get_place_reject_reason(card_index, lane, col);
		if (!string.IsNullOrEmpty(reason))
		{
			Log.Warn($"战斗管理器：种植物被拒（{lane}, {col}）：{reason}");
			return null;
		}
		var card = seed_bank.get_card(card_index);
		if (card == null)
		{
			return null;
		}
		// 可取消 + 可改值：模组据此做「禁种区 / 额外费用 / 换成别的植物」
		var placing = new PlantPlacingPayload
		{
			card_index = card_index,
			lane = lane,
			col = col,
			plant_id = card.plant_id,
			sun_cost = card.sun_cost,
		};
		CoreEvents.emit_typed(CoreEvents.BATTLE_PLANT_PLACING, placing);
		if (placing.cancelled)
		{
			Log.Info($"战斗管理器：种植物被模组取消（{lane}, {col} / {card.plant_id}）");
			return null;
		}
		// 监听可以换植物 / 改费用：换出来的 id 必须先登记，改出来的费用按实际值扣
		var target_plant_id = placing.plant_id;
		var sun_cost = placing.sun_cost;
		// 模仿者：卡面带的是被模仿的植物，**种下去的却是模仿者本体**（原版 `mSeedType =
		// SEED_IMITATER` + `mImitaterType`）；约 3 秒后本体播 `explode` 才原地变身成目标
		var body_id = card.is_imitater_copy ? new StringName("pvz:imitater") : target_plant_id;
		var plant = PlantRegistry.create_plant(registries, body_id);
		if (plant == null)
		{
			return null;
		}
		if (card.is_imitater_copy)
		{
			plant.set_imitater_target(card.imitater_target);
		}
		_apply_night_shadow(plant);
		if (!seed_bank.try_use(card_index, sun_cost))
		{
			plant.Free();
			return null;
		}
		// 坚果愈合术：旧坚果先退场，新株占同一格（原版 `Board::AddPlant()` 先 `Die()` 旧的、
		// 再 `AddPlant()` 建一株满血的；拆下来的旧株不掉战利品、不算「铲掉」）
		var aid_target = get_plant_at(lane, col);
		if (is_first_aid_target(aid_target, target_plant_id))
		{
			var repaired_health = aid_target.get_health();
			aid_target.set_death_cause("first_aid");
			aid_target.die();
			Log.Info($"战斗管理器：坚果愈合术修复 ({lane}, {col}) 的 {target_plant_id}（旧株剩 {repaired_health} 血退场）");
		}
		// 屋顶：这一格如果垫着花盆，盆里的植物要按原版往上抬 5 px（`PlantFlowerPotHeightOffset()`）。
		// 原版是 `GetFlowerPotAt()` 现查同格，所以南瓜头罩在盆里的植物上也照样算
		if (_cell_has_flower_pot(lane, col))
		{
			plant.set_on_flower_pot(true);
		}
		// 紫卡升级（猫尾草 ← 莲叶）：底座让位，之后这一格只剩新株一层。
		// 用 `body_id` 而不是 `target_plant_id`：模仿者变身前本体还是茄子，莲叶留到变身再说。
		_consume_upgrade_base(lane, col, body_id);
		plant.stack_level = get_plants_at(lane, col).Count;
		_admit_plant(plant, lane, col, card_index, false, 0, true,
			new GodotDictionary { { "imitater_target", plant.imitater_target } });
		CoreEvents.emit_card_used(card_index, card.id, sun_cost);
		// 排山倒海：一列种植 —— 这张卡把同一列的其它行也各补一株（原版
		// `Board::MouseDownWithPlant()` 末尾的 `GAMEMODE_CHALLENGE_COLUMN` 段）。
		// 卡与阳光上面已经扣过一次，这里只补植物，不再动卡槽。
		if (level != null && level.plants_whole_column)
		{
			_plant_column_extra(body_id, lane, col, card);
		}
		return plant;
	}

	/// <summary>
	/// 排山倒海：整列补种（原版 `Board::MouseDownWithPlant()` 的 COLUMN 分支）
	///
	/// 顺序与原版一致：**先** `CanPlantAt()`，通不过就跳过；**再**看要不要拆旧株；最后补新株。
	/// 两类拆旧：
	///   · 坚果 / 高坚果：同一格已有一株同类（`aNormalPlant->mSeedType == aPlantingSeedType`）→ 旧的 `Die()`；
	///   · 南瓜头：同一格已有南瓜头 → 旧的 `Die()`。
	/// 注意这两支只有在**坚果包扎术**那一条里才走得到（原版 `CanPlantAt()` 只在买了包扎术、
	/// 旧株血量掉到 2/3 以下时给 OK），所以「满血重铺一排坚果」不会发生——和原版同口径。
	/// 旧株走 `column_replace` 死因，不掉战利品、不算铲掉。
	///
	/// 不扣阳光 / 不用卡 / 不发 `card_used`；每株都照常发 `plant_placed`，泥点与种植音效
	/// 也照出（原版 `AddPlant()` 里每株都走 `DoPlantingEffects()`）。
	/// </summary>
	private void _plant_column_extra(StringName body_id, int lane, int col, CardDef card)
	{
		var def = PlantRegistry.find(registries, body_id);
		if (def == null)
		{
			return;
		}
		bool replace_same_nut = COLUMN_REPLACE_NUT_IDS.Contains(body_id);
		bool is_pumpkin = body_id == COLUMN_PUMPKIN_ID;
		int rows = get_row_count();
		for (int row = 0; row < rows; row += 1)
		{
			if (row == lane)
			{
				continue;
			}
			// 先按原版顺序判 `CanPlantAt()`：不通过的行直接跳过（坚果 / 南瓜头的「拆旧换新」只有
			// 坚果包扎术那一支会给 OK，所以这一步不能挪到拆旧之后）
			if (!string.IsNullOrEmpty(_get_def_place_reject_reason(def, row, col)))
			{
				continue;
			}
			if (replace_same_nut || is_pumpkin)
			{
				var same = get_plant_at(row, col);
				if (same != null && same.is_alive() && same.id == body_id)
				{
					same.set_death_cause("column_replace");
					same.die();
				}
			}
			var extra = PlantRegistry.create_plant(registries, body_id);
			if (extra == null)
			{
				continue;
			}
			if (card != null && card.is_imitater_copy)
			{
				extra.set_imitater_target(card.imitater_target);
			}
			_apply_night_shadow(extra);
			var under = get_plant_at(row, col);
			if (under != null && under.id == Plant.FLOWER_POT_ID && under.is_alive())
			{
				extra.set_on_flower_pot(true);
			}
			extra.stack_level = get_plants_at(row, col).Count;
			_admit_plant(extra, row, col, -1, false, 0, true,
				new GodotDictionary { { "column_planted", true }, { "imitater_target", extra.imitater_target } });
		}
	}

	/// <summary>
	/// 种下一株「免费种子」（拉霸 / 砸罐子掉出来的可用种子包）：不扣阳光、不进冷却
	///
	/// 与原版 `Board::AddPlant()` 同一条落位 / 叠层 / 种植特效；判定走
	/// [method get_plant_place_reject_reason]，所以水面 / 屋顶 / 弹坑 / 已占格都照常挡。
	/// </summary>
	public Plant place_free_plant(StringName plant_id, int lane, int col)
	{
		var reason = get_plant_place_reject_reason(plant_id, lane, col);
		if (!string.IsNullOrEmpty(reason))
		{
			Log.Warn($"战斗管理器：免费种子种植被拒（{lane}, {col}）：{reason}");
			return null;
		}
		var placing = new PlantPlacingPayload
		{
			card_index = -1,
			lane = lane,
			col = col,
			plant_id = plant_id,
			sun_cost = 0,
			free_seed = true,
		};
		CoreEvents.emit_typed(CoreEvents.BATTLE_PLANT_PLACING, placing);
		if (placing.cancelled)
		{
			Log.Info($"战斗管理器：免费种子种植被模组取消（{lane}, {col} / {plant_id}）");
			return null;
		}
		var target_plant_id = placing.plant_id;
		var plant = PlantRegistry.create_plant(registries, target_plant_id);
		if (plant == null)
		{
			return null;
		}
		plant.set_shadow_night(is_night_stage());
		plant.set_stage_night(is_night_stage());
		// 坚果愈合术：和卡槽一样，旧株先退场，新株满血顶上
		var aid_target = get_plant_at(lane, col);
		if (is_first_aid_target(aid_target, target_plant_id))
		{
			aid_target.set_death_cause("first_aid");
			aid_target.die();
		}
		// 花盆里的植物按原版往上抬 5 px；猫尾草顶掉莲叶
		if (aid_target != null && aid_target.id == Plant.FLOWER_POT_ID && aid_target.is_alive())
		{
			plant.set_on_flower_pot(true);
		}
		_consume_upgrade_base(lane, col, plant_id);
		plant.stack_level = get_plants_at(lane, col).Count;
		return _admit_plant(plant, lane, col, -1, true, 0, true);
	}

	/// <summary>
	/// 模仿者变身（原版 `Plant::ImitaterMorph()`）：收掉本体，在同一格同一层建被模仿的植物
	///
	/// 只在 `PlantImitaterComponent` 播完 `anim_explode` 时走这条（事件
	/// `battle.plant_morph_requested`）。口径：
	///   · 先 `Die()` 本体再 `AddPlant()`（原版同序），所以本体不进「被铲」计数、也不掉战利品；
	///   · 位置 / 叠种层数 / 夜影跟本体一致（莲叶上的模仿者变身后还在莲叶上）；
	///   · 新株挂洗淡（原版 `FILTERVARIATION_WASHED_OUT`；迷糊菇 / 窝瓜 / 土豆雷 / 大蒜 / 莲叶
	///     走 `LESS_WASHED_OUT`，见 `Plant.IMITATER_LESS_WASHED_IDS`）。
	///
	/// 成功返回新株；本体已经不在 / 目标没登记返回 null（已打日志）。
	/// </summary>
	public Plant morph_plant(Plant plant, StringName target_id)
	{
		if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
		{
			return null;
		}
		if (PlantRegistry.find(registries, target_id) == null)
		{
			Log.Error($"战斗管理器：模仿者要变的 {target_id} 没登记，变身被跳过");
			return null;
		}
		var lane = plant.lane;
		var col = plant.col;
		var stack = plant.stack_level;
		var at = plant.Position;
		// 原版 `ImitaterMorph()` 先 `Die()` 本体：同步腾空格子（`removed` → `_on_plant_removed`）
		// 节点要到帧末才 `queue_free()`，先藏起来，免得和新株同帧叠着画出一只茄子
		plant.Hide();
		plant.set_death_cause("morph");
		plant.die();
		var spawned = PlantRegistry.create_plant(registries, target_id);
		if (spawned == null)
		{
			return null;
		}
		spawned.set_imitater_copy(true, Plant.IMITATER_LESS_WASHED_IDS.Contains(target_id));
		_apply_night_shadow(spawned);
		spawned.stack_level = stack;
		var admitted = _admit_plant(spawned, lane, col, -1, false, 0, false, new GodotDictionary
		{
			{ "imitater_target", target_id },
			{ "morphed_from", new StringName("pvz:imitater") },
		});
		// 变身沿用本体的落点（本体刚 `Die()`，锚点已经拿不到了）
		admitted.Position = at;
		Log.Info($"战斗管理器：模仿者变身 ({lane}, {col}) → {target_id}");
		return admitted;
	}

	/// <summary>
	/// 关卡直接摆一株植物（原版 `Board::NewPlant()` 的开场摆位）：
	/// 不经过卡槽、不扣阳光、不进冷却，也不出种植特效 —— 1-5 铲子教学那 3 株豌豆射手用它。
	///
	/// 成功返回植物实体（已入树、已占格），失败返回 null（已打日志）。
	///
	/// [param entity_id] 联机镜像：房主分配的编号，入树前套上（`0` = 自己领号）；
	/// [param from_host] 快照补种专用：跳过「这一格已有植物」的判定 —— 花盆 / 南瓜 / 莲叶
	/// 本来就是叠在别的植物之上的，按格占位判会把镜像挡掉。
	/// </summary>
	public Plant spawn_plant_at(StringName plant_id, int lane, int col, int entity_id = 0, bool from_host = false)
	{
		if (_closing)
		{
			return null;
		}
		if (lane < 0 || lane >= get_row_count())
		{
			Log.Warn($"战斗管理器：摆植物行号越界（{lane}）");
			return null;
		}
		if (col < 0 || col >= PLANT_COLUMNS)
		{
			Log.Warn($"战斗管理器：摆植物列号越界（{col}）");
			return null;
		}
		if (map != null && !map.can_use_row(lane))
		{
			Log.Warn($"战斗管理器：第 {lane} 行还没铺草皮，摆植物被跳过");
			return null;
		}
		if (!from_host && get_plant_at(lane, col) != null)
		{
			Log.Warn($"战斗管理器：({lane}, {col}) 已有植物，摆植物被跳过");
			return null;
		}
		var plant = PlantRegistry.create_plant(registries, plant_id);
		if (plant == null)
		{
			return null;
		}
		_apply_night_shadow(plant);
		// 镜像补种要照房主那边的叠层口径：垫着花盆的往上抬 5 px、层级按「第几层」给
		if (from_host)
		{
			var below = get_plant_at(lane, col);
			if (below != null && below.id == Plant.FLOWER_POT_ID && below.is_alive()
				&& plant_id != Plant.FLOWER_POT_ID)
			{
				plant.set_on_flower_pot(true);
			}
			plant.stack_level = get_plants_at(lane, col).Count;
		}
		return _admit_plant(plant, lane, col, -1, false, entity_id, false);
	}

	/// <summary>
	/// 把已经落地的植物挪到另一格（僵尸迷阵的拖动交换 / 下落）
	///
	/// 只改「实体挂在哪一格 + 画面锚点」，不动血量 / 动画 / 组件状态；目标格有没有植物由调用方
	/// 先判（交换时故意允许重叠，分两步搬完就恢复一对一）。返回是否搬成。
	/// </summary>
	public bool relocate_plant(Plant plant, int lane, int col)
	{
		if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
		{
			return false;
		}
		if (_closing)
		{
			return false;
		}
		if (lane < 0 || lane >= get_row_count() || col < 0 || col >= PLANT_COLUMNS)
		{
			return false;
		}
		var old_key = cell_key(plant.lane, plant.col);
		if (_plant_cells.ContainsKey(old_key))
		{
			var stack = _plant_cells[old_key].AsGodotArray();
			stack.Remove(plant);
			if (stack.Count == 0)
			{
				_plant_cells.Remove(old_key);
			}
			else
			{
				_plant_cells[old_key] = stack;
			}
		}
		plant.set_cell(lane, col);
		if (map != null)
		{
			plant.Position = map.get_plant_anchor(col, lane);
		}
		_register_plant(plant, lane, col);
		return true;
	}

	/// <summary>
	/// 落点与「撒泥还是溅水」全归 `PlantingEffect`（原版口径：格子左上 + (41, 74)，睡莲 / 花盆再压低）；
	/// 本类只给「种在哪一格」。没有地图时按陆地处理，位置仍用植物自己的锚点。
	/// </summary>
	public void _play_planting_effect(Plant plant, int lane, int col)
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		var in_pool = map != null && map.is_pool_cell(col, lane);
		var on_roof = map != null && map.needs_flower_pot();
		PlantingEffect.spawn(get_battlefield(), plant.Position, plant.id, in_pool, on_roof);
	}

	/// <summary>
	/// 主动拔掉一株植物（铲子 / 关卡机制）；战斗内的死亡走实体自己的 `die()`
	///
	/// 死亡原因标成 `shovel`：`battle.plant_removed` 的 `cause` 因此能区分「被铲」与「被吃」。
	/// </summary>
	public void remove_plant(Plant plant)
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		plant.set_death_cause("shovel");
		plant.die();
	}

	/// <summary>
	/// 砸罐子换批：清掉场上植物与残余僵尸（原版 `Challenge::PuzzleNextStageClear()`）
	///
	/// 原版这一下是 `DieNoLoot()`：本体当场摘掉、不留尸体也不掉战利品，所以走 `DeathMethods.VANISH`；
	/// 罐子与草坪上的可用种子包由 `ScaryPotDirector` / 宿主自己收。
	/// </summary>
	public void clear_pot_field()
	{
		var plants = get_plants();
		var zombies = get_zombies();
		foreach (var plant in plants)
		{
			plant.set_death_cause("shovel");
			plant.die();
		}
		foreach (var zombie in zombies)
		{
			if (!IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			zombie.set_death_cause("pot_clear");
			zombie.die(DeathMethods.VANISH);
		}
		Log.Info($"砸罐子：换批清场（植物 {plants.Count} 株 / 僵尸 {zombies.Count} 只）");
	}

	#endregion

	#region 墓碑（夜晚关）

	/// <summary>
	/// 本场被咬咬碑啃掉的墓碑数（原版 `Board::mGravesCleared`，成就用；本作只留计数）
	/// </summary>
	public int graves_cleared = 0;

	/// <summary>
	/// 按关卡配置摆墓碑（原版 `Board::AddGraveStones()`）
	///
	/// [param entries] 每项 = `{col, count}`：这一列随机挑 [param count] 个空格立墓碑
	/// （行由 `_spawn_rng` 挑，同一列不会重叠；行不可用 / 已有墓碑的格子跳过）。
	/// 原版先按「这一列还能放几行」把数量收一下，再循环随机行直到放满（没有次数上限）。
	/// [param kill_plants] 立碑前先清掉该格植物：原版 `WhackAZombiePlaceGraves()` /
	/// `GraveDangerSpawnGraveAt()` 会 `aPlant->Die()`，普通 `AddGraveStones()` 不会。
	/// [param silent_rise] 立起来时**不自动撒土**（打僵尸关的补碑：原版 `WhackAZombiePlaceGraves()`
	/// 不调 `AddGraveStoneParticles()`）。
	/// [param dust_now] 立起来就**立刻**给每座碑撒一把土（原版 `CutScene` 统一升碑那一拍：
	/// 9 座同帧各撒一把、`FOLEY_DIRT_RISE` 靠 100 ms 去重只响一声）。
	/// 摆出来只是**开始升起**（原版 `mEnableGraveStones` 那一拍），升起动画自己走。
	/// 返回实际立起来的数量。
	/// </summary>
	public int spawn_graves(Godot.Collections.Array<GodotDictionary> entries, bool kill_plants = false,
		bool silent_rise = false, bool dust_now = false)
	{
		if (_closing || map == null)
		{
			return 0;
		}
		var created = 0;
		foreach (var entry in entries)
		{
			var col = entry.ContainsKey("col") ? entry["col"].AsInt32() : -1;
			var count = entry.ContainsKey("count") ? entry["count"].AsInt32() : 0;
			if (col < 0 || col >= PLANT_COLUMNS || count <= 0)
			{
				continue;
			}
			var capacity = 0;
			for (var lane = 0; lane < get_row_count(); lane++)
			{
				if (_can_add_grave(lane, col))
				{
					capacity += 1;
				}
			}
			var placed = 0;
			var want = Mathf.Min(count, capacity);
			while (placed < want)
			{
				var lane = _spawn_rng.RandiRange(0, get_row_count() - 1);
				if (!_can_add_grave(lane, col))
				{
					continue;
				}
				if (kill_plants)
				{
					_kill_plants_at(lane, col);
				}
				var grave = _create_grave(lane, col, !silent_rise && !dust_now);
				// 打僵尸关：原版 `CutScene` 在同一拍给全场碑各撒一把土 + 播一次 `FOLEY_DIRT_RISE`；
				// 补碑（`WhackAZombiePlaceGraves()`）则两种都没有
				if (dust_now && grave != null)
				{
					grave.play_rise_dust();
				}
				placed += 1;
				created += 1;
			}
		}
		Log.Info($"墓碑：本关立起 {created} 座（{entries}）");
		if (created > 0)
		{
			_pick_special_grave();
		}
		return created;
	}

	/// <summary>
	/// 在**指定格**立一座墓碑（模组 / 关卡脚本用；返回 null = 这一格不能立）
	///
	/// [method spawn_graves] 只收 `{col, count}`、行号自己随机，定点立碑在它那里没有入口。
	/// 这里复用同一条 `_can_add_grave()` / `_create_grave()`：照样埋进 `_graves`，
	/// `get_grave_at()` / 种植限种 / 清场 / 被咬都认它，与开局摆碑完全同一条路。
	/// 碑能干什么（产脑 / 出怪）是玩法的事：双人对战在 `mods/pvp` 里读 `get_graves()` 自己记账。
	/// </summary>
	public GraveStone spawn_grave_at(int lane, int col, bool auto_rise_particle = true)
	{
		if (_closing || map == null || !_can_add_grave(lane, col))
		{
			return null;
		}
		return _create_grave(lane, col, auto_rise_particle);
	}

	/// <summary>
	/// 清掉某一格上的植物（原版 `WhackAZombiePlaceGraves()` 里那一圈 `aPlant->Die()`）
	/// </summary>
	private void _kill_plants_at(int lane, int col)
	{
		foreach (var plant in get_plants())
		{
			if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane == lane && plant.col == col)
			{
				plant.die();
			}
		}
	}

	/// <summary>
	/// 这一格现在能不能立墓碑（原版 `Board::CanAddGraveStoneAt()`：草皮 / 高台 + 同格没有墓碑）
	///
	/// 原版**不查植物**：Grave Danger 那类中途冒碑的关会在植物脚下立碑，这里同样不挡；
	/// 弹坑 / 梯子本作还没有独立层，暂时只查墓碑。
	/// </summary>
	public bool _can_add_grave(int lane, int col)
	{
		if (map == null || !map.can_use_row(lane))
		{
			return false;
		}
		return get_grave_at(lane, col) == null;
	}

	/// <summary>
	/// 原版 `Board::PickSpecialGraveStone()`：从已有墓碑里随机挑一座换成第 0 行带字的贴图。
	///
	/// **顶行也参与抽取**（原版就是从全部墓碑里挑）：抽到顶行时 `DrawGraveStone()` 仍按第 1 行画，
	/// 画面上看不出特殊碑 —— 这是原版行为，不在这里修正。没有墓碑就跳过。
	/// </summary>
	public void _pick_special_grave()
	{
		var candidates = new Godot.Collections.Array<GraveStone>();
		foreach (var raw_key in _graves.Keys)
		{
			if (_graves[raw_key].As<GraveStone>() is GraveStone grave && IsInstanceValid(grave))
			{
				candidates.Add(grave);
			}
		}
		if (candidates.Count == 0)
		{
			return;
		}
		candidates[_spawn_rng.RandiRange(0, candidates.Count - 1)].make_special();
	}

	public GraveStone _create_grave(int lane, int col, bool auto_rise_particle = true)
	{
		// 原版 `mGridCelOffset` 是逐格随机的 ±5 px，碑 / 土包 / 土粒共用同一个偏移
		var cel_offset = new Vector2(
			_spawn_rng.RandiRange(-GraveStone.CEL_OFFSET_RANGE, GraveStone.CEL_OFFSET_RANGE - 1),
			_spawn_rng.RandiRange(-GraveStone.CEL_OFFSET_RANGE, GraveStone.CEL_OFFSET_RANGE - 1));
		var grave = new GraveStone
		{
			Name = "GraveStone",
			Position = map.get_plant_anchor(col, lane) + GraveStone.DRAW_OFFSET + cel_offset,
			cel_offset = cel_offset,
			// 原版 RenderLayer::RENDER_LAYER_GROUND + 5：压在地面上、垫在植物(10)下面
			ZIndex = RenderLayers.row(lane, RenderLayers.ROW_GROUND),
		};
		get_battlefield().AddChild(grave);
		// 原版 `mGridCelLook = Rand(20)`：列 = look % 5，行 = 顶行 1 / 特殊 0 / 其余 2 + look % 2。
		// 特殊碑在立完之后由 `_pick_special_grave()` 换行，这里先按普通碑选。
		var row = lane == 0 ? 1 : _spawn_rng.RandiRange(2, 3);
		grave.setup(lane, col, _spawn_rng.RandiRange(0, GraveStone.LOOK_COLUMNS - 1)
			+ GraveStone.LOOK_COLUMNS * row, -1.0f, auto_rise_particle);
		_graves[cell_key(lane, col)] = grave;
		grave.removed += () => _on_grave_removed(grave);
		return grave;
	}

	/// <summary>
	/// 某一格的墓碑（没有返回 null）
	/// </summary>
	public GraveStone get_grave_at(int lane, int col)
	{
		var key = cell_key(lane, col);
		var grave = _graves.ContainsKey(key) ? _graves[key].As<GraveStone>() : null;
		return IsInstanceValid(grave) ? grave : null;
	}

	/// <summary>
	/// 场上还立着的墓碑（调试 / 关卡脚本读）
	/// </summary>
	public Godot.Collections.Array<GraveStone> get_graves()
	{
		var output = new Godot.Collections.Array<GraveStone>();
		foreach (var raw_key in _graves.Keys)
		{
			if (_graves[raw_key].As<GraveStone>() is GraveStone grave && IsInstanceValid(grave) && !grave.is_dying())
			{
				output.Add(grave);
			}
		}
		return output;
	}

	/// <summary>
	/// 立刻清掉一座墓碑（关卡脚本 / 清场用；咬咬碑走 `GraveStone.die()` 自己淡出）
	/// </summary>
	public void remove_grave(GraveStone grave)
	{
		if (grave == null || !IsInstanceValid(grave))
		{
			return;
		}
		grave.remove_now();
	}

	public void _on_grave_removed(GraveStone grave)
	{
		if (grave != null && grave.was_eaten())
		{
			graves_cleared += 1;
		}
		var key = cell_key(grave.lane, grave.col);
		if (_graves.ContainsKey(key) && _graves[key].As<GraveStone>() == grave)
		{
			_graves.Remove(key);
		}
	}

	/// <summary>
	/// 最后一波之后的那一拍（原版 `Board::SpawnZombiesFromGraves()` 的分发）
	///
	/// 原版按场地分三条路，互斥：
	///   · 屋顶（5-x / 5-10）→ `SpawnZombiesFromSky()`：蹦极吊几只看不出从哪来的僵尸下来，**不碰墓碑**；
	///   · 泳池 / 浓雾（3-x / 4-x）→ `SpawnZombiesFromPool()`：直接从水道里冒 2~3 只，**不碰陆地上的墓碑**；
	///   · 其余（夜晚前院 2-x）→ 挨个墓碑各爬一只，见 `_spawn_zombies_from_graves_land()`。
	/// </summary>
	public void _spawn_zombies_from_graves()
	{
		if (_closing)
		{
			return;
		}
		// 原版 `mRiseFromGraveCounter` 到点前若已经分胜负（颁奖掉了 / 控场失败），整批不补
		if (flow != null && !flow.is_running())
		{
			return;
		}
		if (_stage_has_roof())
		{
			_spawn_zombies_from_sky();
		}
		else if (_stage_has_pool())
		{
			_spawn_zombies_from_pool();
		}
		else
		{
			_spawn_zombies_from_graves_land();
		}
		// 兜底判一次清场：这一拍没放出任何僵尸（没有可用格 / 类型抽不出来）时不能卡着不判胜
		_check_battle_cleared();
	}

	/// <summary>
	/// 夜晚前院：每座**已经立起来**的墓碑冒一只僵尸（原版 `SpawnZombiesFromGraves()` 的陆地分支）
	///
	/// 普通 / 路障按 `pick_weight` 抽（有墓碑就不放铁桶），落点 = 墓碑那一格（原版 `GridToPixelX - 25`），
	/// 并播 `rise` 抬起动画。
	/// </summary>
	public void _spawn_zombies_from_graves_land()
	{
		var graves = get_graves();
		if (graves.Count == 0)
		{
			return;
		}
		var spawned = 0;
		foreach (var grave in graves)
		{
			if (!grave.is_risen())
			{
				continue;
			}
			var zombie_id = _pick_grave_zombie_type();
			if (zombie_id == "")
			{
				continue;
			}
			if (spawn_zombie_from_grave(zombie_id, grave.lane, grave.col, _grave_rise_wave) != null)
			{
				spawned += 1;
			}
		}
		Log.Info($"墓碑：最后一波之后从墓碑里爬出 {spawned} 只僵尸");
	}

	/// <summary>
	/// 泳池 / 浓雾关：最后一波之后从水里冒 2~3 只（原版 `Board::SpawnZombiesFromPool()`）
	///
	/// 候选格固定是**第 5~8 列 × 两条水道行**，每格权重 10000、抽走置 0（同一格不会冒两只）；
	/// 只只从水里站起来（`Zombie.rise_from_pool()`），不看陆地上的墓碑。
	/// 数量照原版按关卡号分档（`SpawnZombiesFromPool` 的 `aCount`）。
	/// </summary>
	public void _spawn_zombies_from_pool()
	{
		if (map == null || _closing)
		{
			return;
		}
		// 原版 `SpawnZombiesFromPool()` 开头：冰川菇整屏冰冻还没解就整支跳过（这一批永远不补）
		if (ice_trap_left > 0.0f)
		{
			return;
		}
		var cells = new Godot.Collections.Array<Vector2I>();
		foreach (var lane_raw in map.pool_rows)
		{
			var lane = lane_raw;
			if (!map.can_use_row(lane))
			{
				continue;
			}
			for (var col = POOL_RISE_FIRST_COL; col <= POOL_RISE_LAST_COL; col++)
			{
				cells.Add(new Vector2I(col, lane));
			}
		}
		if (cells.Count == 0)
		{
			Log.Warn("墓碑：泳池关没有可用水道格，最后一波不冒僵尸");
			return;
		}
		var count = Mathf.Min(_pool_rise_count(), cells.Count);
		var spawned = 0;
		for (var index = 0; index < count; index++)
		{
			var pick = _spawn_rng.RandiRange(0, cells.Count - 1);
			var cell = cells[pick];
			cells.RemoveAt(pick);
			var zombie_id = _pick_grave_zombie_type(true);
			if (zombie_id == "")
			{
				break;
			}
			if (spawn_zombie_from_pool(zombie_id, cell.Y, cell.X, _grave_rise_wave) != null)
			{
				spawned += 1;
			}
		}
		Log.Info($"墓碑：最后一波之后从水里冒出 {spawned} 只僵尸");
	}

	/// <summary>
	/// 泳池关最后一波冒几只（原版 `SpawnZombiesFromPool()` 的关卡分档）
	///
	/// 3-1 / 3-2 / 4-1 / 4-2 → 2 只；3-3~3-5 / 4-3~4-5 → 3 只（其余 3-x / 4-x 也是 3 只）。
	/// </summary>
	public int _pool_rise_count()
	{
		var index = level != null ? level.adventure_level : 0;
		if (index == 21 || index == 22 || index == 31 || index == 32)
		{
			return 2;
		}
		return 3;
	}

	/// <summary>
	/// 屋顶关：最后一波之后用蹦极空投 2~3 只（原版 `Board::SpawnZombiesFromSky()`）
	///
	/// 候选格是**第 4~8 列 × 全部可用行**（原版 `SetupBungeeDrop()`），每格权重 10000；
	/// 抽完置 1 —— 还能再抽到同一格，所以这里**允许重复**。蹦极建不出来时宁可让这只直接走上来。
	/// </summary>
	public void _spawn_zombies_from_sky()
	{
		if (map == null || _closing)
		{
			return;
		}
		// 原版 `SpawnZombiesFromSky()` 开头同样被 `mIceTrapCounter > 0` 挡掉
		if (ice_trap_left > 0.0f)
		{
			return;
		}
		var cells = new Godot.Collections.Array<Vector2I>();
		for (var col = SKY_DROP_FIRST_COL; col <= SKY_DROP_LAST_COL; col++)
		{
			for (var lane = 0; lane < map.rows; lane++)
			{
				if (map.can_use_row(lane))
				{
					cells.Add(new Vector2I(col, lane));
				}
			}
		}
		if (cells.Count == 0)
		{
			Log.Warn("墓碑：屋顶关没有可用空投格，最后一波不空投");
			return;
		}
		var count = Mathf.Min(_sky_drop_count(), cells.Count);
		var spawned = 0;
		for (var index = 0; index < count; index++)
		{
			var cell = cells[_spawn_rng.RandiRange(0, cells.Count - 1)];
			var zombie_id = _pick_grave_zombie_type(true);
			if (zombie_id == "")
			{
				break;
			}
			if (_bungee_drop_zombie(zombie_id, cell, _grave_rise_wave))
			{
				spawned += 1;
			}
		}
		Log.Info($"墓碑：最后一波之后从天上空投 {spawned} 只僵尸");
	}

	/// <summary>
	/// 屋顶关最后一波空投几只（原版 `SpawnZombiesFromSky()` 的关卡分档）
	///
	/// 5-1 / 5-2 → 2 只；5-3~5-5 → 3 只（其余 5-x 也是 3 只）。
	/// </summary>
	public int _sky_drop_count()
	{
		var index = level != null ? level.adventure_level : 0;
		if (index == 41 || index == 42)
		{
			return 2;
		}
		return 3;
	}

	/// <summary>
	/// 让一只蹦极把 [param zombie_id] 吊到 [param cell]（原版 `Board::BungeeDropZombie()`）
	///
	/// 被吊的那只在落地前不画、不走、不啃（`ZombieBungeeComponent.setup_drop()`）；
	/// 蹦极建不出来时这只已经普通进场了，直接返回 true 不丢怪。
	/// </summary>
	public bool _bungee_drop_zombie(StringName zombie_id, Vector2I cell, int wave_number)
	{
		var carried = spawn_zombie(zombie_id, cell.Y, 0.0f, wave_number);
		if (carried == null)
		{
			return false;
		}
		// 落地前不画、不走、不啃（原版 `HEIGHT_GETTING_BUNGEE_DROPPED`）
		carried.Visible = false;
		carried.set_motion_hold(true);
		carried.set_eat_blocked(true);
		var bungee = spawn_zombie(BUNGEE_ZOMBIE_ID, cell.Y, 0.0f, wave_number);
		if (bungee == null || bungee.bungee == null)
		{
			// 蹦极建不出来：别把这只永远藏着拖住清场，直接放它正常走进来
			Log.Warn($"墓碑：屋顶空投没有蹦极可建，{zombie_id} 改为普通进场");
			carried.Visible = true;
			carried.set_motion_hold(false);
			carried.set_eat_blocked(false);
			return true;
		}
		bungee.bungee.setup_drop(carried, cell);
		return true;
	}

	/// <summary>
	/// 放一只从水里冒出来的僵尸（原版泳池分支：`mAltitude = -150`、`mPhaseCounter = 50`）
	/// </summary>
	public Zombie spawn_zombie_from_pool(StringName zombie_id, int lane, int col,
		int wave_number = 0)
	{
		if (map == null)
		{
			return null;
		}
		// 落点照原版 `mPosX = GridToPixelX(col, row) - 25`
		var at = new Vector2(map.get_plant_anchor(col, lane).X - 25.0f, 0.0f);
		var zombie = spawn_summoned_zombie(zombie_id, lane, at, wave_number);
		if (zombie == null)
		{
			return null;
		}
		zombie.rise_from_pool(zombie.Position);
		return zombie;
	}

	/// <summary>
	/// 本场是屋顶（原版 `Board::StageHasRoof()`）
	/// </summary>
	public bool _stage_has_roof()
	{
		return map != null && map.is_roof_stage();
	}

	/// <summary>
	/// 本场有泳池（原版 `Board::StageHasPool()`：后院与浓雾都算）
	/// </summary>
	public bool _stage_has_pool()
	{
		return map != null && map.is_pool_stage();
	}

	/// <summary>
	/// 放一只从墓碑里爬出来的僵尸：落点压在墓碑这一格，进场即 `rise`（原版 `Zombie::RiseFromGrave()`）
	/// </summary>
	public Zombie spawn_zombie_from_grave(StringName zombie_id, int lane, int col,
		int wave_number = 0, float rise_seconds = 0.0f)
	{
		if (map == null)
		{
			return null;
		}
		// 落点照原版 `mPosX = GridToPixelX(col, row) - 25`；y 由 `spawn_summoned_zombie()` 按行算
		var at = new Vector2(map.get_plant_anchor(col, lane).X - 25.0f, 0.0f);
		var zombie = spawn_summoned_zombie(zombie_id, lane, at, wave_number);
		if (zombie == null)
		{
			return null;
		}
		zombie.rise_from_grave(zombie.Position, rise_seconds);
		// 原版 `Zombie::RiseFromGrave()`：脚下 (mPosX + 60, mPosY + 110) 撒 `ZombieRise` 土粒 +
		// `FOLEY_GRAVESTONE_RUMBLE`（打僵尸关换成 `WhackAZombieRise` + `FOLEY_DIRT_RISE`）
		ZombieParticles.grave_rise(get_battlefield(), zombie.Position + new Vector2(60.0f, 110.0f),
			level != null && level.is_whack_a_zombie);
		return zombie;
	}

	/// <summary>
	/// 墓碑 / 水面 / 空投出来的僵尸类型：普通 / 路障（+ 需要时铁桶）按 `pick_weight` 抽
	/// （原版 `PickGraveRisingZombieType()`）
	///
	/// 原版只看 `mPickWeight`，唯一会清零的情况是「首周目冒险 & 本关号 &lt; 该僵尸的起始关」；
	/// 本关允许表（`mZombieAllowed`）只有 DS 分支才查，所以 2-1 的墓碑也能爬出路障。
	/// [param include_pail] 原版这一支只在 `!StageHasGraveStones()`（泳池 / 屋顶）时把铁桶也放进候选，
	/// 夜晚前院的墓碑只出普 / 路障。原版传进来的僵尸点数其实没参与抽取（函数体不读），这里同样忽略。
	/// </summary>
	public StringName _pick_grave_zombie_type(bool include_pail = false)
	{
		var ids = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:cone" };
		if (include_pail)
		{
			ids.Add("pvz:bucket");
		}
		var first_time_adventure = level != null && level.adventure_level > 0 && !level.is_survival
			&& AdventureProgress.get_round() <= 1;
		var candidates = new Godot.Collections.Array<StringName>();
		var weights = new Godot.Collections.Array<int>();
		var total = 0;
		foreach (var zombie_id in ids)
		{
			var def = ZombieRegistry.find(registries, zombie_id);
			if (def == null || def.pick_weight <= 0)
			{
				continue;
			}
			// 原版 `IsFirstTimeAdventureMode() && mLevel < aZombieDef.mStartingLevel` → 权重 0
			if (first_time_adventure && level.adventure_level < def.starting_level)
			{
				continue;
			}
			candidates.Add(zombie_id);
			weights.Add(def.pick_weight);
			total += def.pick_weight;
		}
		if (candidates.Count == 0 || total <= 0)
		{
			return "";
		}
		var roll = _spawn_rng.RandiRange(0, total - 1);
		for (var index = 0; index < candidates.Count; index++)
		{
			roll -= weights[index];
			if (roll < 0)
			{
				return candidates[index];
			}
		}
		return candidates[candidates.Count - 1];
	}

	#endregion

	#region 僵尸

	/// <summary>
	/// 出怪闸门（联机客户端挂）：返回 true = 这一只本地不出
	///
	/// 覆盖**所有**本地出怪路径（波次、关卡脚本固定登场、墓碑、蹦极、召唤），
	/// 客户端的僵尸只从房主快照补（`from_host = true` 的那条路不经过它）。
	/// </summary>
	public static System.Func<StringName, int, bool> zombie_spawn_gate = null;

	/// <summary>
	/// 僵尸走到棋盘边缘的接管（我是僵尸挂）：返回 true = 这一段自己处理完，不再判负
	/// </summary>
	public System.Func<Zombie, bool> zombie_board_edge_hook = null;

	/// <summary>
	/// 僵尸**落地**的唯一收尾口（波次出场 / 关卡固定登场 / 召唤 / 墓碑 / 水面共用）
	///
	/// 只做建好之后大家都一样的那一截：夜影 → 关卡缩放 → 波号与关卡口径 → 行 → 房主编号 →
	/// 位置 → 入树记账（`_register_zombie`）→（可选）出场音 → `zombie_spawned` / `BATTLE_ZOMBIE_SPAWNED`。
	/// 出生点算法与「出不出出场音」留在调用方 —— 那是两条路唯一的真差异。
	///
	/// [param at] 屏幕坐标（调用方已经按行 / 场外错开算好）；
	/// [param summoned] 召唤（舞王伴舞 / 卡片召唤）会多一个 `summoned` 字段给监听方。
	/// </summary>
	private Zombie _admit_zombie(Zombie zombie, StringName zombie_id, int lane, Vector2 at,
		int wave_number, int entity_id, bool summoned, bool play_foley)
	{
		zombie.set_shadow_night(is_night_stage());
		_apply_level_zombie_scale(zombie);
		zombie.from_wave = Mathf.Max(wave_number, 0);
		// 原版初始化读 `mBoard->mLevel` / `IsWallnutBowlingLevel()` / `IsScaryPotterLevel()` 的几个特例：
		// 关卡口径只挂引用，不抄值（`adventure_level` / `is_bowling_level` / `is_potter_level` /
		// `is_izombie_mode` 都由僵尸现问 `level_def`）
		zombie.level_def = level;
		// 隐形战争：原版 `mBodyReanimID` 建了但整只不画（影子也不画），见 `Zombie.set_body_hidden()`
		zombie.body_hidden = level != null && level.zombies_invisible;
		// 全面冻结：一车 3 名队员（原版 `NUM_BOBSLED_FOLLOWERS`），下车 / 散架时各自下车
		zombie.bobsled_rider_count = level != null ? level.bobsled_rider_count : 0;
		zombie.set_cell(lane);
		// 联机镜像：房主编号在入树前套上（`_Ready()` 才会按它登记在场表）
		if (entity_id > 0)
		{
			zombie.adopt_entity_id(entity_id);
		}
		zombie.Position = at;
		_register_zombie(zombie);
		if (play_foley)
		{
			_play_appear_foley(zombie_id);
		}
		EmitSignal(SignalName.zombie_spawned, zombie);
		if (CoreEvents.has_listeners(CoreEvents.BATTLE_ZOMBIE_SPAWNED))
		{
			var payload = new GodotDictionary
			{
				{ "zombie", zombie },
				{ "lane", lane },
				{ "zombie_id", zombie_id },
			};
			if (summoned)
			{
				payload["summoned"] = true;
			}
			CoreEvents.emit(CoreEvents.BATTLE_ZOMBIE_SPAWNED, payload);
		}
		return zombie;
	}

	/// <summary>
	/// 放一只僵尸到某一行：成功返回实体（已入树），失败返回 null
	///
	/// 出生点在棋盘右沿之外（原版 `mPosX = 780 + Rand(40)`）：一波同帧生成时靠
	/// [param extra_offset_x] 再整体往场外挪（旗帜波 +40），本类自己叠 0~40 的随机错开。
	/// [param wave_number] 是这只属于第几波（1 起，写进 `Zombie.from_wave`）：波次提前发波的
	/// 「本波还剩多少血」按它统计，非波次生成（关卡固定登场）可以留 0。
	/// 之后的行走 / 啃食由僵尸自己的组件推进，走到棋盘边缘时它会发 `reached_house`，本类据此判负。
	/// </summary>
	public Zombie spawn_zombie(StringName zombie_id, int lane, float extra_offset_x = 0.0f,
		int wave_number = 0, int entity_id = 0, bool from_host = false)
	{
		if (_closing)
		{
			return null;
		}
		if (!from_host && zombie_spawn_gate != null && zombie_spawn_gate(zombie_id, lane))
		{
			return null;
		}
		// 可取消 + 可改值：模组可以禁掉这一只，或换成别的僵尸 / 换行
		var spawning = new ZombieSpawningPayload
		{
			zombie_id = zombie_id,
			lane = lane,
			wave = Mathf.Max(wave_number, 0),
		};
		CoreEvents.emit_typed(CoreEvents.BATTLE_ZOMBIE_SPAWNING, spawning);
		if (spawning.cancelled)
		{
			Log.Info($"战斗管理器：僵尸出场被模组取消（{zombie_id} / 第 {lane} 行）");
			return null;
		}
		var spawn_id = spawning.zombie_id;
		var spawn_lane = spawning.lane;
		if (spawn_lane < 0 || spawn_lane >= get_row_count())
		{
			Log.Warn($"战斗管理器：僵尸行号越界（{spawn_lane} / 共 {get_row_count()} 行）");
			return null;
		}
		var zombie = ZombieRegistry.create_zombie(registries, spawn_id);
		if (zombie == null)
		{
			return null;
		}
		var offset = _spawn_offset_x(spawn_id) + extra_offset_x;
		var admitted = _admit_zombie(zombie, spawn_id, spawn_lane,
			get_zombie_spawn_position(spawn_lane) + new Vector2(offset, 0.0f),
			wave_number, entity_id, false, true);
		// 从右边走进场的这一只，让该行的灌木丛摇一下（原版 `SpawnZombieWave()` 的重播；
		// 蹦极 / 矿工不摇 —— 它们不是走进来的，原版同一个判断里就排除了）
		if (admitted != null && spawn_id != BUNGEE_ZOMBIE_ID && spawn_id != "pvz:digger")
		{
			map?.rustle_bushes(spawn_lane);
		}
		return admitted;
	}

	/// <summary>
	/// 僵尸出场音（原版 `Zombie::PlayZombieAppearSound()`）
	///
	/// 只有海豚骑士这一支在 `pak/sounds` 里有专属音源（`FOLEY_DOLPHIN_APPEARS`），
	/// 其余类型的出场人群声本作还没有对应文件，先不接。
	/// </summary>
	private void _play_appear_foley(StringName zombie_id)
	{
		if (zombie_id != "pvz:dolphin_rider")
		{
			return;
		}
		var stream = AssetRegistry.get_audio("res://pak/sounds/dolphin_appears.ogg");
		if (stream == null)
		{
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}

	/// <summary>
	/// 定点召唤一只僵尸（舞王叫伴舞）：位置由召唤者给，不走出场随机错开，但仍进存活表
	///
	/// 与 [method spawn_zombie] 共用 [method _register_zombie]：召唤出来的伴舞会参与清场判定，
	/// 不会出现「舞王死了、伴舞还活着却已经判胜」。
	/// </summary>
	public Zombie spawn_summoned_zombie(StringName zombie_id, int lane, Vector2 at, int wave_number = 0,
		int entity_id = 0, bool from_host = false)
	{
		if (_closing)
		{
			return null;
		}
		if (!from_host && zombie_spawn_gate != null && zombie_spawn_gate(zombie_id, lane))
		{
			return null;
		}
		var spawning = new ZombieSpawningPayload
		{
			zombie_id = zombie_id,
			lane = lane,
			wave = Mathf.Max(wave_number, 0),
			summoned = true,
		};
		CoreEvents.emit_typed(CoreEvents.BATTLE_ZOMBIE_SPAWNING, spawning);
		if (spawning.cancelled)
		{
			Log.Info($"战斗管理器：召唤僵尸被模组取消（{zombie_id} / 第 {lane} 行）");
			return null;
		}
		var spawn_id = spawning.zombie_id;
		if (lane < 0 || lane >= get_row_count())
		{
			Log.Warn($"战斗管理器：召唤僵尸行号越界（{lane} / 共 {get_row_count()} 行）");
			return null;
		}
		var zombie = ZombieRegistry.create_zombie(registries, spawn_id);
		if (zombie == null)
		{
			return null;
		}
		var y = at.Y;
		if (map != null)
		{
			y = map.get_zombie_y(at.X, lane);
		}
		return _admit_zombie(zombie, spawn_id, lane, new Vector2(at.X, y),
			wave_number, entity_id, true, false);
	}

	/// <summary>
	/// 入树 + 记账 + 接事件 + 注入召唤服务（普通出场与召唤共用）
	/// </summary>
	public void _register_zombie(Zombie zombie)
	{
		get_battlefield().AddChild(zombie);
		_zombies.Add(zombie);
		_spawned_zombies += 1;
		zombie.died += () => _on_zombie_died(zombie);
		zombie.removed += () => _on_zombie_removed(zombie);
		zombie.reached_house += () => _on_zombie_reached_house(zombie);
		// 业务组件（舞王）只拿一个 Callable，不反向 import BattleManager
		// 四个参数与 `Zombie.request_summon()` / 巨人投小鬼的调用点一一对应：
		// Callable 的形参个数必须和 `Call()` 传的一致，少一个就是运行时报
		// 「Invalid argument count」并返回 null（伴舞一只都召不出来）
		zombie.summon_service = Callable.From((StringName id, int lane, Vector2 at, int wave) =>
			spawn_summoned_zombie(id, lane, at, wave));
		// 蹦极同样只拿三个口子：选目标格 / 拎起一株植物 / 没抓成放回
		zombie.bungee_target_service = Callable.From((GodotArray excluded, int column) =>
			pick_bungee_target(excluded, column));
		zombie.bungee_steal_service = Callable.From((int lane, int col) => take_plant_for_bungee(lane, col));
		zombie.bungee_return_service = Callable.From((Plant plant) => return_plant_from_bungee(plant));
		// 梯子：某格有没有梯子 / 在某格架梯（梯子僵尸与所有爬梯僵尸共用）
		zombie.ladder_service = Callable.From((int lane, int col) => has_ladder_at(lane, col));
		zombie.ladder_add_service = Callable.From((int lane, int col) => add_ladder(lane, col));
		// 投石车：选目标 / 打一发篮球
		zombie.catapult_target_service = Callable.From((int lane, float x) => find_catapult_target(lane, x));
		zombie.catapult_fire_service = Callable.From((Zombie shooter, Plant target) =>
			catapult_fire(shooter, target));
		// 战利品：掉头 / 魅惑雪人 / 倒地三处共用，真正生成金币在战斗界面
		zombie.loot_service = Callable.From((Zombie source, StringName reason) =>
			request_zombie_loot(source, reason));
		// 判胜：魅惑掉最后一只敌方僵尸时用它（原版 `StartMindControlled()` 后的 `TrySpawnLevelAward()`）
		zombie.level_award_service = Callable.From((Zombie source) => try_spawn_level_award(source));
		// 巨人投小鬼的距离按原版 `StageHasRoof()` 缩 180 px
		zombie.stage_has_roof = map != null && map.is_roof_stage();
	}

	/// <summary>
	/// 外部建好的僵尸交给本场接管（僵王 / 蹦极这类要自己定位置与目标格的，建完调这个）
	/// </summary>
	public Zombie attach_zombie(Zombie zombie)
	{
		if (zombie == null || _closing)
		{
			return null;
		}
		_register_zombie(zombie);
		return zombie;
	}

	/// <summary>
	/// 出怪随机数（模式层要「原版那一套随机」时用它，别各建一个 `RandomNumberGenerator`）
	/// </summary>
	public RandomNumberGenerator get_spawn_rng()
	{
		return _spawn_rng;
	}

	/// <summary>
	/// 僵尸请求掉战利品（原版 `DropLoot()`）：在这里转成信号，由战斗界面生成金币 / 钻石
	/// </summary>
	public void request_zombie_loot(Zombie zombie, StringName reason = default)
	{
		if (zombie == null || !IsInstanceValid(zombie))
		{
			return;
		}
		if (reason == default)
		{
			reason = "death";
		}
		EmitSignal(SignalName.zombie_loot_requested, zombie, reason);
	}

	/// <summary>
	/// 僵尸出生点（原版 `mPosX = 780 + Rand(40)`、`mPosY = GetPosYBasedOnRow(row)`）
	///
	/// y 由 `BattleMap.get_zombie_y()` 按原版公式算：非屋顶 = 行顶 - 30，屋顶还要按 x 补斜坡。
	/// 没有地图时退回前院格高 100 的兜底；别用格子中心，那会把整只往下压半格。
	/// </summary>
	public Vector2 get_zombie_spawn_position(int lane)
	{
		var x = BattleMap.BOARD_SIZE.X + ZOMBIE_SPAWN_OFFSET_X;
		var y = lane * 100.0f + BattleMap.LAWN_YMIN - BattleMap.ZOMBIE_Y_OFFSET;
		if (map != null)
		{
			y = map.get_zombie_y(x, lane);
		}
		return new Vector2(x, y);
	}

	/// <summary>
	/// 入场时相对出生点的横向错开（原版 `ZombieInitialize()` 的 `mPosX` 口径）
	///
	/// 除撑杆跳外，几个大型僵尸的出生点也比 780 靠外。原版值（`800 = WIDE_BOARD_WIDTH`）：
	/// 撑杆跳 `+70+Rand(10)`、巨人 `+45+Rand(10)`、投石车 `+25+Rand(10)`、冰车 `+Rand(10)`、
	/// 雪橇 `+80`（固定）、旗手 `0`（固定 800）。基准点是 `800-20=780`，所以这里写的是「相对 780 的补差」。
	/// </summary>
	public float _spawn_offset_x(StringName zombie_id)
	{
		if (zombie_id == "pvz:pole_vaulter")
		{
			return POLE_VAULTER_SPAWN_EXTRA + _spawn_rng.RandfRange(0.0f, POLE_VAULTER_SPAWN_RANDOM);
		}
		if (zombie_id == "pvz:gargantuar" || zombie_id == "pvz:redeye_gargantuar")
		{
			return 65.0f + _spawn_rng.RandfRange(0.0f, 10.0f);
		}
		if (zombie_id == "pvz:catapult")
		{
			return 45.0f + _spawn_rng.RandfRange(0.0f, 10.0f);
		}
		if (zombie_id == "pvz:zomboni")
		{
			return 20.0f + _spawn_rng.RandfRange(0.0f, 10.0f);
		}
		if (zombie_id == "pvz:bobsled")
		{
			return 100.0f;
		}
		if (zombie_id == "pvz:flag")
		{
			return 20.0f;
		}
		return _spawn_rng.RandfRange(0.0f, ZOMBIE_SPAWN_RANDOM_OFFSET);
	}

	/// <summary>
	/// 关卡整只缩放（原版 `mScaleZombie`）：小小大僵尸全关 0.5，其余关不动
	/// </summary>
	public void _apply_level_zombie_scale(Zombie zombie)
	{
		if (level == null || Mathf.IsEqualApprox(level.zombie_scale, 1.0f))
		{
			return;
		}
		zombie.set_body_scale(level.zombie_scale);
	}

	#region 僵王（转发；实现全在 `BossServices`）

	/// <summary>
	/// 开战即让僵王登场（`battle_event_start_battle` 在 `flow.start_battle()` 之后调）
	/// </summary>
	public Zombie spawn_final_boss()
	{
		var services = _ensure_boss();
		return services != null ? services.spawn() : null;
	}

	/// <summary>
	/// 场上的僵王（死掉 / 没出生为 null）
	/// </summary>
	public Zombie get_boss()
	{
		var services = _ensure_boss();
		return services?.get_boss();
	}

	/// <summary>
	/// 僵王血量（0 = 没出生）
	/// </summary>
	public int get_boss_health()
	{
		var services = _ensure_boss();
		return services?.health() ?? 0;
	}

	/// <summary>
	/// 僵王血量上限（HUD 画比例用）
	/// </summary>
	public int get_boss_max_health()
	{
		var services = _ensure_boss();
		return services?.max_health() ?? 0;
	}

	/// <summary>
	/// 场上空花盆数（格子里只有花盆一株；5-10 传送带调权重用）
	/// </summary>
	public int count_empty_flower_pots()
	{
		var services = _ensure_boss();
		return services?.count_empty_flower_pots() ?? 0;
	}

	/// <summary>
	/// 僵王是不是正在砸车（5-10 传送带在那一拍把花盆权重顶到 500）
	/// </summary>
	public bool is_boss_dropping_rv()
	{
		var services = _ensure_boss();
		return services != null && services.is_dropping_rv();
	}

	/// <summary>
	/// 僵王服务按需建（只有 `is_final_boss` 关会有）
	/// </summary>
	public BossServices _ensure_boss()
	{
		if (boss != null && IsInstanceValid(boss))
		{
			return boss;
		}
		if (level == null || !level.is_final_boss)
		{
			return null;
		}
		var services = new BossServices
		{
			Name = "BossServices",
		};
		AddChild(services);
		if (!services.setup_mode(this, level))
		{
			services.QueueFree();
			return null;
		}
		boss = services;
		return boss;
	}

	#endregion

	/// <summary>
	/// 让本场小推车从屏幕外依次滚进来（按行从下到上发车，间隔 0.05 秒）
	///
	/// 由关卡流程的 `init_lawn_mover()` 调 —— 那一刻「展示僵尸 → 选卡 → 铺草皮」已经演完，
	/// 车在这里才第一次被建出来（原版 `CutScene` 也是到 `TimeRollSodEnd` 才生车），
	/// 所以开场预览 / 选卡阶段场上根本没有车。没有小推车的关只留一条日志。
	/// </summary>
	public void play_lawn_mower_intro()
	{
		_ensure_mowers();
		if (_mowers.Count == 0)
		{
			return;
		}
		var pending = new System.Collections.Generic.List<LawnMower>(_mowers);
		pending.Sort((a, b) => b.lane.CompareTo(a.lane));
		for (var i = 0; i < pending.Count; i++)
		{
			pending[i].play_intro(i * 0.05f);
		}
		Log.Info($"战斗管理器：小推车入场（{pending.Count} 辆）");
	}

	/// <summary>
	/// 有僵尸进屋（原版 `Board::ZombiesWon()`）：直接判负
	///
	/// 原版这条路上**不查小推车** —— 车只有自己扫到攻击框（`Rect(mPosX, mPosY, 50, 80)`，
	/// 车头在 `x = -21`）才救场；僵尸能走到 `BOARD_EDGE = -100` 就说明车早用掉了 / 没配车，
	/// 留下车也救不回来。所以这里不再「补碾一只」，口径与原版一致。
	/// </summary>
	public void notify_house_reached(Zombie zombie = null)
	{
		flow?.notify_house_reached();
	}

	/// <summary>
	/// 某一行的小推车（已用掉 / 没配车的行返回 null）
	/// </summary>
	public LawnMower get_mower_for_lane(int lane)
	{
		foreach (var mower in _mowers)
		{
			if (mower != null && IsInstanceValid(mower) && mower.lane == lane)
			{
				return mower;
			}
		}
		return null;
	}

	/// <summary>
	/// 场上还停在待命位的小推车（从下行往上找；原版 `Board::GetBottomLawnMower()`）
	///
	/// 过关后逐辆折金币用它：原版只跳过「已触发 / 已压扁」，还在滚进来的车也算
	/// （`MOWER_ROLLING_IN` 同样能折钱），行号最大（最下面一行）的先折。
	/// </summary>
	public LawnMower get_bottom_mower()
	{
		LawnMower best = null;
		foreach (var mower in _mowers)
		{
			if (mower == null || !IsInstanceValid(mower))
			{
				continue;
			}
			if (mower.state != LawnMower.State.READY && mower.state != LawnMower.State.ROLLING_IN)
			{
				continue;
			}
			if (best == null || mower.lane > best.lane)
			{
				best = mower;
			}
		}
		return best;
	}

	/// <summary>
	/// 场上还能折金币的小推车数量（原版 `Board::CountUntriggerLawnMowers()`：
	/// 只跳过已触发 / 已压扁，滚进来的也算）；过关折金币时按它给音高逐辆升调
	/// </summary>
	public int count_untriggered_mowers()
	{
		var count = 0;
		foreach (var mower in _mowers)
		{
			if (mower == null || !IsInstanceValid(mower))
			{
				continue;
			}
			if (mower.state == LawnMower.State.READY || mower.state == LawnMower.State.ROLLING_IN)
			{
				count++;
			}
		}
		return count;
	}

	/// <summary>
	/// 这一行在哪一波丢了车（原版 `mWaveRowGotLawnMowered`；没丢过返回 -100）
	/// </summary>
	public int get_mower_triggered_wave(int lane)
	{
		return _mower_wave_by_lane.ContainsKey(lane) ? _mower_wave_by_lane[lane].AsInt32() : -100;
	}

	/// <summary>
	/// 生存换阶：把「这一行刚丢过车」的波次记忆清掉
	///
	/// 原版 `Board::InitSurvivalStage()` 把 `mWaveRowGotLawnMowered` 全刷成 -100 ——
	/// 每阶的第一波不该因为上一阶最后几波丢了车就把那条行的权重压到 0.01。
	/// 推车本身不会回来（原版也不补），这里只清选行权重读的那份记录。
	/// </summary>
	public void reset_mower_wave_history()
	{
		_mower_wave_by_lane.Clear();
	}

	/// <summary>
	/// 僵尸走到棋盘边缘（原版 `Zombie::CheckForBoardEdge()`）：判负 / 丢车都走这一条路
	/// </summary>
	public void _on_zombie_reached_house(Zombie zombie = null)
	{
		// 模式接管（我是僵尸：「走出左沿 = 从场上消失，不判负」，原版 `CheckForBoardEdge()`
		// 的 `IsIZombieLevel()` 分支走 `DieNoLoot()`）
		if (zombie_board_edge_hook != null && zombie_board_edge_hook(zombie))
		{
			return;
		}
		CoreEvents.emit(CoreEvents.BATTLE_ZOMBIE_HOUSE_REACHED, new GodotDictionary
		{
			{ "zombie", zombie },
			{ "lane", zombie != null ? zombie.lane : -1 },
		});
		notify_house_reached(zombie);
	}

	public void _on_mower_triggered(int lane)
	{
		_mower_wave_by_lane[lane] = flow != null ? flow.wave : 0;
		EmitSignal(SignalName.lawn_mower_triggered, lane);
		CoreEvents.emit(CoreEvents.BATTLE_LAWN_MOWER_TRIGGERED, new GodotDictionary { { "lane", lane } });
	}

	#endregion

	#region 内部：装配

	/// <summary>
	/// 接管流程后接信号（宿主注入的流程也一样；重复连接由 Godot 去重）
	/// </summary>
	public void _connect_flow()
	{
		flow.phase_changed += _on_flow_phase_changed;
		flow.wave_started += _on_flow_wave_started;
		flow.all_waves_spawned += _on_flow_all_waves_spawned;
	}

	public void _create_seed_bank()
	{
		var cards = level.get_starting_cards(registries);
		if (cards.Count == 0)
		{
			Log.Warn("BattleManager：本关没有可用卡片，卡槽为空");
			return;
		}
		var bank = new SeedBank();
		if (!bank.setup(cards, level.starting_sun))
		{
			seed_bank = null;
			return;
		}
		seed_bank = bank;
		_connect_seed_bank();
	}

	/// <summary>
	/// 接卡槽信号（注入 / 自建两条路都走这里；重复连接由 `is_connected` 挡住）
	///
	/// 卡槽是纯逻辑类（不认事件总线），转发集中在本类：阳光 / 冷却 / 拿起都从这里出总线。
	/// </summary>
	public void _connect_seed_bank()
	{
		if (seed_bank == null)
		{
			return;
		}
		seed_bank.sun_changed -= _on_sun_changed;
		seed_bank.sun_changed += _on_sun_changed;
		seed_bank.packet_ready -= _on_card_ready;
		seed_bank.packet_ready += _on_card_ready;
		seed_bank.selection_changed -= _on_card_selection_changed;
		seed_bank.selection_changed += _on_card_selection_changed;
	}

	public void _create_map()
	{
		if (scene == null || string.IsNullOrEmpty(scene.map_scene))
		{
			return;
		}
		var instance = AssetRegistry.instantiate(scene.map_scene);
		var created = instance as BattleMap;
		if (created == null)
		{
			Log.Error($"BattleManager：地图场景建不起来（{scene.map_scene}）");
			if (instance != null)
			{
				instance.Free();
			}
			return;
		}
		created.Name = "Map";
		AddChild(created);
		_attach_map(created);
	}

	/// <summary>
	/// 接管宿主已经摆好的地图（不重复实例化、不改它的父节点），并调它自己的 `activate()`
	///
	/// 地图逻辑（几何 / 每格地形 / 昼夜 / 泳池 / 雾）全在 `BattleMap` 一个脚本里；
	/// 本类只管「把场景数据交给它」，然后问它要 `Lawn` 层。宿主只负责把地图实例
	/// 摆进 `MapSlot`（层序：地图 < HUD < 手持物）。
	/// </summary>
	public void _attach_map(BattleMap map_instance)
	{
		map = map_instance;
		if (map == null)
		{
			return;
		}
		// 地图是本类的兄弟节点，植物 / 僵尸从父链搜不到本类；把「冰川菇冻住没」这条问路接到地图上
		map.manager = this;
		// 浓雾的左沿由关卡数据给（原版 `LeftFogColumn()`）：4-1 / 4-2~4-6 / 4-7 起各不同
		map.set_fog_left_column(level != null ? level.fog_left_column() : 0);
		// 隐形战争：底图用浓雾的，但原版 `StageHasFog()` 对它是 false —— 雾层不建
		map.fog_suppressed = level != null && level.suppress_fog;
		if (!map.activate(scene))
		{
			Log.Warn($"BattleManager：地图没有装配（场景 {(scene != null ? scene.id.ToString() : "?")}）");
		}
		battlefield = map.get_lawn();
		if (battlefield == null)
		{
			battlefield = map;
			Log.Warn("BattleManager：地图没有 Lawn 层，植物 / 僵尸退回挂在地图节点下");
		}
	}

	#region 钉耙

	/// <summary>
	/// 摆一把钉耙（原版 `Board::PlaceRake()`）：随机一条普通行（第 7 列），泳池行 / 第 5 行不摆。
	///
	/// 只负责摆；库存扣减与落盘由宿主（`BattleScreen`）在返回 true 之后做，
	/// 这样「本关没地方摆」时不会白扣一把。返回是否真的摆出来。
	/// </summary>
	public bool place_rake()
	{
		if (_closing || map == null || _rake_placed)
		{
			return false;
		}
		// 原版 `StageHasZombieWalkInFromRight()` 为假的关不摆：打僵尸是墓碑放怪，不是从右边走进来
		if (level != null && level.is_whack_a_zombie)
		{
			return false;
		}
		var candidates = new System.Collections.Generic.List<int>();
		for (var lane = 0; lane < get_row_count(); lane++)
		{
			if (lane == 5 || map.is_pool_row(lane) || !map.can_use_row(lane))
			{
				continue;
			}
			candidates.Add(lane);
		}
		if (candidates.Count == 0)
		{
			return false;
		}
		var chosen_lane = candidates[_spawn_rng.RandiRange(0, candidates.Count - 1)];
		var rake = new Rake
		{
			Name = "Rake",
		};
		rake.setup(this, chosen_lane);
		get_battlefield().AddChild(rake);
		rake.removed += () => _on_rake_removed(rake);
		_rake = rake;
		_rake_placed = true;
		Log.Info($"战斗管理器：钉耙就位（行 {chosen_lane} / 列 {Rake.COL}）");
		return true;
	}

	/// <summary>
	/// 本场还摆着的钉耙（没摆 / 已消失返回 null）
	/// </summary>
	public Rake get_rake()
	{
		return IsInstanceValid(_rake) ? _rake : null;
	}

	public void _on_rake_removed(Rake rake)
	{
		if (_rake == rake)
		{
			_rake = null;
		}
	}

	#endregion

	/// <summary>
	/// 惰性建车：本场第一次 `play_lawn_mower_intro()` 时才建（关卡流程在「展示僵尸 → 选卡 →
	/// 铺草皮」之后才调），开场阶段场上没有车节点
	/// </summary>
	public void _ensure_mowers()
	{
		if (_mowers_built)
		{
			return;
		}
		_mowers_built = true;
		_create_mowers();
	}

	/// <summary>
	/// 建本关的小推车：按本周目的可玩行（空 = 全部行），关闭推车的关不建
	///
	/// 屋顶关额外一档：**没买屋顶清洁车就一辆都不摆**（原版 `Board::InitLawnMowers()` 的
	/// `StageHasRoof() && !mPurchases[STORE_ITEM_ROOF_CLEANER]` 直接 return），
	/// 买了一律换成 `RoofCleaner`（原版 `LawnMowerInitialize()` 先判 `StageHasRoof()`）。
	/// 车出生在视野外（`LawnMower.get_offscreen_x()`，按视口左沿算），随后的
	/// `play_lawn_mower_intro()` 再把它滚到待命位。
	///
	/// 可玩行读地图（关卡流程开头的 `set_playable_rows()` 已经套好，二周目是空表 = 满 5 辆），
	/// 不读关卡脚本：地形只有地图一份事实。
	/// </summary>
	public void _create_mowers()
	{
		_mowers.Clear();
		if (scene == null || !scene.has_lawn_mower || level == null)
		{
			return;
		}
		// 非冒险的砸罐子关不摆车（原版 `Board::InitLawnMowers()`：僵尸进屋直接判负）
		if (!level.has_lawn_mowers)
		{
			Log.Info("小推车：本关不摆（砸罐子解谜关）");
			return;
		}
		var roof_stage = scene.is_roof_stage();
		if (roof_stage && !roof_cleaner_owned)
		{
			Log.Info("小推车：屋顶关还没买屋顶清洁车，本关不摆");
			return;
		}
		var rows = get_row_count();
		if (rows <= 0)
		{
			return;
		}
		var lanes = new System.Collections.Generic.List<int>();
		var playable = map != null ? map.get_playable_rows() : new Godot.Collections.Array<int>();
		if (playable.Count == 0)
		{
			for (var row = 0; row < rows; row++)
			{
				lanes.Add(row);
			}
		}
		else
		{
			foreach (var row in playable)
			{
				if (row >= 0 && row < rows)
				{
					lanes.Add(row);
				}
			}
		}
		foreach (var lane in lanes)
		{
			var instance = AssetRegistry.instantiate("res://src/battle/lawn/lawn_mower.tscn");
			var mower = instance as LawnMower;
			if (mower == null)
			{
				Log.Error($"BattleManager：小推车场景建不起来（行 {lane}）");
				if (instance != null)
				{
					instance.Free();
				}
				continue;
			}
			// 屋顶优先（原版先判 `StageHasRoof()`）；其次泳池行且买过清洁车 → `PoolCleaner`
			var kind = LawnMower.Kind.LAWN;
			if (roof_stage)
			{
				kind = LawnMower.Kind.ROOF;
			}
			else if (pool_cleaner_owned && map != null && map.is_pool_row(lane))
			{
				kind = LawnMower.Kind.POOL;
			}
			var y = 0.0f;
			if (map != null)
			{
				// 原版 `LawnMowerInitialize()` 的 `mPosY = GetPosYBasedOnRow(mPosX + 40, row) + 23`，
				// 那一刻 `mPosX` 还是出生点 `-160`；入场（`CutScene::AnimateBoard()`）只插值 x，
				// y 一直是这一份（屋顶斜坡因此钉在出生点那一档），触发冲刺后才逐帧跟着 x 重算。
				y = map.get_mower_y(LawnMower.OFFSCREEN_X, lane);
			}
			else
			{
				y = lane * 100.0f + BattleMap.LAWN_YMIN + BattleMap.MOWER_Y_OFFSET;
			}
			mower.setup(this, lane, y, kind);
			get_battlefield().AddChild(mower);
			mower.triggered += _on_mower_triggered;
			_mowers.Add(mower);
		}
		Log.Info($"战斗管理器：小推车就绪（{_mowers.Count} 辆 / 行 {lanes} / 清洁车 泳池 {pool_cleaner_owned}·" +
			$"屋顶 {roof_cleaner_owned}）");
	}

	#endregion

	#region 内部：流程事件转发

	public void _on_flow_phase_changed(int phase, int previous)
	{
		EmitSignal(SignalName.phase_changed, phase, previous);
		CoreEvents.emit(CoreEvents.BATTLE_PHASE_CHANGED, new GodotDictionary
		{
			{ "phase", phase },
			{ "previous", previous },
		});
		if (phase == (int)BattleFlow.Phase.BATTLE && !_started_emitted)
		{
			_started_emitted = true;
			// 传送带什么时候开始走由流程决定（`BattleLevel.start_conveyor()` → `SeedBank.set_conveyor_paused(false)`），
			// 这里只报「开战了」；否则会绕过流程里的「弹出 / 装配 / 滚动」三步
			EmitSignal(SignalName.battle_started);
			CoreEvents.emit(CoreEvents.BATTLE_STARTED, new GodotDictionary
			{
				{ "level_id", get_level_key() },
			});
		}
		if (phase == (int)BattleFlow.Phase.WIN)
		{
			_emit_finished(true);
		}
		else if (phase == (int)BattleFlow.Phase.LOSE)
		{
			_emit_finished(false);
		}
	}

	public void _on_flow_wave_started(int wave, int total, bool is_flag)
	{
		EmitSignal(SignalName.wave_started, wave, total, is_flag);
		CoreEvents.emit(CoreEvents.BATTLE_WAVE_STARTED, new GodotDictionary
		{
			{ "wave", wave },
			{ "total", total },
			{ "is_flag", is_flag },
		});
		// 订阅方（出怪系统）可能在本信号里同步放僵尸，放完再判一次清场
		_check_battle_cleared();
	}

	public void _on_flow_all_waves_spawned()
	{
		EmitSignal(SignalName.all_waves_spawned);
		CoreEvents.emit(CoreEvents.BATTLE_ALL_WAVES_SPAWNED, new GodotDictionary());
		// 最后一波之后 2.1 秒补一批「不知道从哪冒出来」的僵尸（原版 `mRiseFromGraveCounter = 210`）：
		// 夜晚关从墓碑爬、泳池关从水里冒、屋顶关蹦极空投，见 `_spawn_zombies_from_graves()`
		if (_should_spawn_last_wave_zombies())
		{
			_grave_rise_left = GRAVE_RISE_DELAY;
			_grave_rise_wave = flow != null ? flow.wave : 0;
		}
		_check_battle_cleared();
	}

	/// <summary>
	/// 最后一波之后要不要补这一批（原版 `NextWaveComing()` 立 `mRiseFromGraveCounter`，`SpawnZombiesFromGraves()` 再分场地）
	///
	///   · 打僵尸自己排「最后一波 = 墓碑齐出」，不能再套这一支（否则 12 波后会凭空多出一轮），走 `rise_zombies_from_graves` 关掉；
	///   · 生存模式是连续挑战，原版用 `IsContinuousChallenge()` 挡掉，这里挡 `level.is_survival`；
	///   · 只有真会冒怪的场地才立表：屋顶（空投）、泳池 / 浓雾（水面）、有墓碑的夜晚前院 ——
	///     白天前院 / 保龄球 / 拉霸这些没墓碑也没水的场地省掉这 2.1 秒的等待。
	/// </summary>
	public bool _should_spawn_last_wave_zombies()
	{
		if (level != null && (!level.rise_zombies_from_graves || level.is_survival))
		{
			return false;
		}
		if (_stage_has_roof() || _stage_has_pool())
		{
			return true;
		}
		return _graves.Count > 0 && is_night_stage();
	}

	public void _emit_finished(bool won)
	{
		if (_finished_emitted)
		{
			return;
		}
		_finished_emitted = true;
		EmitSignal(SignalName.battle_finished, won);
		CoreEvents.emit(CoreEvents.BATTLE_FINISHED, new GodotDictionary
		{
			{ "won", won },
			{ "level_id", get_level_key() },
		});
	}

	#endregion

	#region 内部：实体事件

	/// <summary>
	/// 登记一株植物到格子的栈里（`stack_level` 由调用方按现有层数先写好）
	/// </summary>
	public void _register_plant(Plant plant, int lane, int col)
	{
		var key = cell_key(lane, col);
		var stack = _plant_cells.ContainsKey(key) ? _plant_cells[key].AsGodotArray() : new GodotArray();
		stack.Add(plant);
		_plant_cells[key] = stack;
		_apply_pumpkin_cover(plant, lane, col);
		plant.update_z_index();
	}

	/// <summary>
	/// 告诉南瓜壳下面压的是不是一株「普通位」植物（原版 `GetTopPlantAt(TOPPLANT_ONLY_NORMAL_POSITION)`）：
	/// 是 → 背壳降到内层植物身后；空花盆 / 空莲叶 → 背壳跟着本体画、盖住垫底。
	/// </summary>
	private void _apply_pumpkin_cover(Plant plant, int lane, int col)
	{
		if (plant == null || plant.id != Plant.PUMPKIN_ID)
		{
			return;
		}
		bool covers_normal = false;
		foreach (var other in get_plants_at(lane, col))
		{
			if (other == null || other == plant || !other.is_alive())
			{
				continue;
			}
			if (other.id == Plant.FLOWER_POT_ID || other.is_lily_pad())
			{
				continue;
			}
			covers_normal = true;
			break;
		}
		plant.set_pumpkin_covers_normal(covers_normal);
	}

	public void _on_plant_removed(Plant plant)
	{
		if (plant == null)
		{
			return;
		}
		if (!_plants.Remove(plant))
		{
			// 已经不在存活表里（被蹦极抱走时先摘过一次）：销毁那一下不再重复发事件
			return;
		}
		var key = cell_key(plant.lane, plant.col);
		if (_plant_cells.ContainsKey(key))
		{
			var stack = _plant_cells[key].AsGodotArray();
			stack.Remove(plant);
			if (stack.Count == 0)
			{
				_plant_cells.Remove(key);
			}
			else
			{
				_plant_cells[key] = stack;
			}
		}
		EmitSignal(SignalName.plant_removed, plant);
		CoreEvents.emit(CoreEvents.BATTLE_PLANT_REMOVED, new GodotDictionary
		{
			{ "plant", plant },
			{ "lane", plant.lane },
			{ "col", plant.col },
			{ "cause", plant.death_cause },
		});
	}

	public void _on_zombie_died(Zombie zombie)
	{
		// 图鉴：记下「击败过这种僵尸」（原版 `AlmanacPlayerDefeatedZombie()`）。
		// 只改内存档，落盘跟着关卡结算的 `save_users()` 走，不在每只僵尸死时写盘。
		var profile = UserManager.Instance?.get_current_profile();
		profile?.mark_zombie_defeated(zombie.id);
		EmitSignal(SignalName.zombie_died, zombie);
		CoreEvents.emit(CoreEvents.BATTLE_ZOMBIE_DIED, new GodotDictionary
		{
			{ "zombie", zombie },
			{ "lane", zombie.lane },
		});
	}

	public void _on_zombie_removed(Zombie zombie)
	{
		_zombies.Remove(zombie);
		_check_battle_cleared();
	}

	/// <summary>
	/// 暂缓清场判定：打僵尸最后一波进波后还有 3 秒才齐出（原版这段时间 `mZombieCountDown > 0`，
	/// 杀掉上一波最后一只也不会判胜），由 `WhackAZombieDirector` 抬起 / 放下。
	/// </summary>
	public bool hold_battle_clear = false;

	/// <summary>
	/// 原版 `Zombie::TrySpawnLevelAward()`：魅惑掉最后一只敌方僵尸 → 当场判胜
	///
	/// 原版口径：
	///   · 只认「所有波次已出 + 场上没有敌方僵尸（`AreEnemyZombiesOnScreen()`，被策反的不算）」；
	///   · `IsContinuousChallenge()`（生存 / 无限）里这段直接 return，不走这条；
	///   · 条件满足就记 `mLevelAwardSpawned`、把奖励掉在这只僵尸的矩形中心，`BOARDRESULT_WON`，
	///     然后 `RemoveAllZombies()` —— 不等被策反的僵尸自己走出右沿。
	/// </summary>
	public bool try_spawn_level_award(Zombie source)
	{
		if (source == null || !IsInstanceValid(source) || !source.is_alive())
		{
			return false;
		}
		if (_level_award_spawned)
		{
			return false;
		}
		if (flow == null || !flow.is_running() || flow is BattleFlowSurvival)
		{
			return false;
		}
		if (!flow.all_waves_are_spawned || _spawned_zombies <= 0 || hold_battle_clear)
		{
			return false;
		}
		if (has_enemy_zombie_on_screen())
		{
			return false;
		}
		_level_award_spawned = true;
		// 先让战斗界面把奖励落点记成这只僵尸（信号是同步的，紧接着的结算就用得到）
		EmitSignal(SignalName.level_award_source, source);
		flow.notify_battle_cleared();
		// 原版 `RemoveAllZombies()`：被策反的那只也一起收掉，不等它走完
		if (!flow.is_running())
		{
			remove_all_zombies_for_award();
		}
		return true;
	}

	/// <summary>
	/// 判胜那一拍清场（原版 `Board::RemoveAllZombies()`）：直接消失、不掉战利品、不播倒地
	/// </summary>
	private void remove_all_zombies_for_award()
	{
		// 倒着走：`leave_field()` → 释放 → `_on_zombie_removed()` 会从 `_zombies` 里删掉自己
		for (int i = _zombies.Count - 1; i >= 0; i--)
		{
			Zombie zombie = _zombies[i];
			if (zombie != null && IsInstanceValid(zombie) && zombie.is_alive())
			{
				zombie.leave_field();
			}
		}
	}

	/// <summary>
	/// 清场判定：最后一波已发完 + 本场确实出过怪 + 场上没有存活僵尸 → 判胜
	///
	/// 「出过怪」这个门槛是故意的：出怪系统没接时场上永远没有僵尸，
	/// 不能因此把每一关都自动判成通关。
	/// </summary>
	public void _check_battle_cleared()
	{
		if (flow == null || !flow.is_running())
		{
			return;
		}
		if (!flow.all_waves_are_spawned)
		{
			return;
		}
		if (hold_battle_clear)
		{
			return;
		}
		// 原版判胜（`Zombie::TrySpawnLevelAward()`）只看「最后一波已出 + 场上没活僵尸」，
		// 不等 `mRiseFromGraveCounter`：最后一波在 2.1 秒内被清空就直接结算，这批补怪不会来。
		// 「没活僵尸」是 `AreEnemyZombiesOnScreen()`：**被策反的不算敌人**，掉头的也不算
		if (_spawned_zombies <= 0)
		{
			return;
		}
		if (has_enemy_zombie_on_screen())
		{
			return;
		}
		_level_award_spawned = true;
		flow.notify_battle_cleared();
		// 原版 `TrySpawnLevelAward()` 最后 `RemoveAllZombies()`：场上还剩被策反的同类时一起收掉
		if (!flow.is_running())
		{
			remove_all_zombies_for_award();
		}
	}

	public void _on_sun_changed(int value)
	{
		EmitSignal(SignalName.sun_changed, value);
		// 高频事件：没人听就连 payload 都不构造
		if (CoreEvents.has_listeners(CoreEvents.BATTLE_SUN_CHANGED))
		{
			CoreEvents.emit_typed(CoreEvents.BATTLE_SUN_CHANGED, new SunChangedPayload { value = value });
		}
	}

	public void _on_card_ready(int index)
	{
		var card = seed_bank != null ? seed_bank.get_card(index) : null;
		CoreEvents.emit(CoreEvents.CARD_READY, new GodotDictionary
		{
			{ "index", index },
			{ "card_id", card != null ? card.id : "" },
		});
	}

	/// <summary>
	/// 卡槽选中态变化：`-1` 是放下，收到 `card.deselected`；否则带卡的 id
	/// </summary>
	public void _on_card_selection_changed(int index)
	{
		if (index < 0)
		{
			CoreEvents.emit(CoreEvents.CARD_DESELECTED, new GodotDictionary());
			return;
		}
		var card = seed_bank != null ? seed_bank.get_card(index) : null;
		CoreEvents.emit(CoreEvents.CARD_SELECTED, new GodotDictionary
		{
			{ "index", index },
			{ "card_id", card != null ? card.id : "" },
		});
	}

	#endregion
}
