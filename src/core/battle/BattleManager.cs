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
	/// 我是僵尸：吃掉一颗脑子（lane = 行号，total = 累计吃掉几颗）
	/// </summary>
	[Signal]
	public delegate void brain_eatenEventHandler(int lane, int total);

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
	/// 坚果愈合术（原版 `STORE_ITEM_FIRSTAID`）能修的三类：坚果 / 高坚果 / 南瓜头
	/// （`Board::CanPlantAt()` 的 `SEED_WALLNUT || SEED_TALLNUT` 分支 + `SEED_PUMPKINSHELL` 分支）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> FIRST_AID_PLANT_IDS = new Godot.Collections.Array<StringName> { "pvz:wall_nut", "pvz:tall_nut", "pvz:pumpkin" };

	/// <summary>
	/// 最后一波之后，墓碑里爬僵尸的延迟（原版 `mRiseFromGraveCounter = 210`）
	/// </summary>
	public const float GRAVE_RISE_DELAY = 2.1f;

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
	/// 场上的保龄坚果（坚果保龄球模式；飞出棋盘 / 爆炸后自己摘掉）
	/// 我是僵尸：场上 / 已吃掉的脑子
	/// </summary>
	private Godot.Collections.Array<IzombieBrain> _brains = new Godot.Collections.Array<IzombieBrain> {  };

	private int _brains_eaten = 0;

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
	/// 弹坑：格子 key → `{"left": 剩余秒数, "node": Sprite2D}`（末日菇留 180 秒，期间不能种）
	/// </summary>
	private GodotDictionary _craters = new GodotDictionary {  };

	/// <summary>
	/// 本场累计出过的僵尸数（清场判定的门槛：从没出过怪就不算「打完」）
	/// </summary>
	private int _spawned_zombies = 0;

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
	public bool setup(BattleLevel level_def, BattleSceneSetting scene_setting, int round = 1, ModRegistries regs = null, BattleFlow flow_instance = null, SeedBank seed_bank_instance = null, BattleMap map_instance = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:145");
	}

	/// <summary>
	/// 收尾：停止每帧推进（退出关卡 / 切场景前调；节点随后随场景释放）
	/// </summary>
	public void shutdown()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:207");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:217");
	}

	/// <summary>
	/// 每帧只推进卡槽冷却（战斗段倒计时归 `BattleEventStartBattle`）
	/// </summary>
	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:228");
	}

	#endregion

	#region 取用

	/// <summary>
	/// 战斗段执行器（宿主 `get_battle_flow()` 转发这个）
	/// </summary>
	public BattleFlow get_flow()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:244");
	}

	/// <summary>
	/// 卡槽逻辑状态（卡槽栏每帧只读它）
	/// </summary>
	public SeedBank get_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:249");
	}

	/// <summary>
	/// 本关地图；没有地图场景时为 null
	/// </summary>
	public BattleMap get_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:254");
	}

	/// <summary>
	/// 有没有地图层（没有时宿主自己铺底图）
	/// </summary>
	public bool has_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:259");
	}

	/// <summary>
	/// 实体父节点（植物 / 僵尸实际挂的地方）
	/// </summary>
	public Node get_battlefield()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:264");
	}

	/// <summary>
	/// 本关 id（事件 payload 里的稳定标识；还没 setup 时为空）
	/// </summary>
	public StringName get_level_key()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:269");
	}

	/// <summary>
	/// 本场是不是夜晚（原版 `Board::StageIsNight()`）：影子贴图读它
	/// </summary>
	public bool is_night_stage()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:274");
	}

	/// <summary>
	/// 本关行数（地图优先，退回场景数据的逐行地形）
	/// </summary>
	public int get_row_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:281");
	}

	/// <summary>
	/// 场上的植物（过滤掉已释放的节点）
	/// </summary>
	public Godot.Collections.Array<Plant> get_plants()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:290");
	}

	/// <summary>
	/// 场上的僵尸（过滤掉已释放的节点）
	/// </summary>
	public Godot.Collections.Array<Zombie> get_zombies()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:299");
	}

	/// <summary>
	/// 本场的小推车（按行索引，没配的行是 null）；首周目 1-1 只有中间一辆
	/// </summary>
	private Godot.Collections.Array<LawnMower> _mowers = new Godot.Collections.Array<LawnMower> {  };

	/// <summary>
	/// 车是否已经建过（惰性：关卡流程第一次调 `play_lawn_mower_intro()` 时才建）
	/// </summary>
	private bool _mowers_built = false;

	/// <summary>
	/// 是否买过泳池清洁车（`BattleScreen` 在建管理器时按当前用户档写入；
	/// 泳池行的推车据此换成 `PoolCleaner`，原版 `LawnMowerInitialize()` 同口径）
	/// </summary>
	public bool pool_cleaner_owned = false;

	/// <summary>
	/// 是否买过屋顶清洁车（原版 `STORE_ITEM_ROOF_CLEANER`）：**没买过时屋顶关一辆车都不摆**
	/// （原版 `Board::InitLawnMowers()` 对「屋顶 + 未购买」直接 return），买了才换成 `RoofCleaner`
	/// </summary>
	public bool roof_cleaner_owned = false;

	/// <summary>
	/// 是否买过坚果愈合术（`BattleScreen` 在建管理器时按当前用户档写入；原版同名的
	/// `mPurchases[STORE_ITEM_FIRSTAID]`，决定「裂开的坚果 / 高坚果 / 南瓜头还能再种一次」）
	/// </summary>
	public bool wall_nut_first_aid_owned = false;

	/// <summary>
	/// 各行推车触发时所在的波（原版 `mWaveRowGotLawnMowered`，出怪选行读它做丢车保护）
	/// </summary>
	private GodotDictionary _mower_wave_by_lane = new GodotDictionary {  };

	/// <summary>
	/// 本场的钉耙（买过商店钉耙时每关摆一把；原版 `Board::PlaceRake()`）
	/// </summary>
	private Rake _rake = null;

	private bool _rake_placed = false;

	/// <summary>
	/// 场上还活着的僵尸数
	/// </summary>
	public int get_living_zombie_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:327");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:341");
	}

	/// <summary>
	/// 某一格最上面的植物（没有返回 null）
	///
	/// 玉米加农炮占两格（`get_column_span() = 2`），只在左半格登记，所以右半格要回查
	/// 「有没有一株的跨度盖住这一格」，否则右半格会被当成空格。
	/// </summary>
	public Plant get_plant_at(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:361");
	}

	/// <summary>
	/// 跨度盖住这一格的植物（只有占两格的玉米加农炮会命中；其它植物跨度为 1，不会走到这里）
	/// </summary>
	public Plant get_plant_spanning(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:371");
	}

	/// <summary>
	/// 某一格的全部植物（从下往上；空数组 = 没有）
	/// </summary>
	public Godot.Collections.Array<Plant> get_plants_at(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:384");
	}

	#region 梯子

	/// <summary>
	/// 这一格有没有已经架好的梯子（梯子僵尸放梯前的「该格无梯」判断也走这里）
	/// </summary>
	public bool has_ladder_at(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:396");
	}

	/// <summary>
	/// 在格子上架一把梯子（原版 `Board::AddALadder()`）：已经有就返回原来那把
	///
	/// 梯子挂在战场层、只做贴图；爬梯判定由 `ZombieClimbComponent` 读 `has_ladder_at()`。
	/// </summary>
	public Ladder add_ladder(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:404");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:429");
	}

	/// <summary>
	/// 蹦极把一格最上面的植物抓走（原版 `BungeeStealTarget()` + `BungeeLiftTarget()`）：
	/// 植物按 `bungee` 死因直接移除，花盆 / 莲叶垫底那一层留下。
	/// </summary>
	public Plant steal_plant_at(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:472");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:487");
	}

	/// <summary>
	/// 投石车打一发篮球（原版 `Zombie::ZombieCatapultFire()`）：
	/// 出膛点 = 僵尸 + `(113, -44)`；按目标植物中心反解抛物线（屋顶要带坡度补偿）；
	/// 篮球归子弹层（`pvz:basketball`，75 伤害、`hits_plants`），撞到植物就收场。
	/// </summary>
	public Bullet catapult_fire(Zombie zombie, Plant target)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:506");
	}

	#endregion

	/// <summary>
	/// 某一格能不能种：弹坑（末日菇留下的）期间不能种
	/// </summary>
	public bool is_crater_at(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:531");
	}

	/// <summary>
	/// 记一个弹坑（末日菇 `mGridItemCounter = 18000`）：同一格重复覆盖计时
	///
	/// 弹坑只挡种植，不挡僵尸；画面用 `crater.png`（水面用 `crater_water_night.png`），
	/// 最后 5 秒淡出（原版 `crater_fading.png` 的收尾）。
	/// </summary>
	public void add_crater(int lane, int col, float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:539");
	}

	/// <summary>
	/// 弹坑计时：到点删节点
	/// </summary>
	public void _advance_craters(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:563");
	}

	/// <summary>
	/// 格子 key（暴露给外部做同口径索引）
	/// </summary>
	public static int cell_key(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:585");
	}

	#endregion

	#region 阳光

	/// <summary>
	/// 加 / 减阳光（阳光系统捡到阳光时调；负数就是扣）
	/// </summary>
	public void add_sun(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:592");
	}

	/// <summary>
	/// 阳光被点走、正在飞向卡槽：先记进「在途」，此刻就能拿卡（原版 `CountSunBeingCollected()`）
	/// </summary>
	public void add_pending_sun(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:598");
	}

	/// <summary>
	/// 阳光飞到卡槽：在途转余额，并让刚够买的卡闪一下（原版 `ScoreCoin()` → `FlashIfReady()`）
	/// </summary>
	public void collect_sun(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:604");
	}

	#endregion

	#region 植物

	/// <summary>
	/// 本关是不是坚果保龄球（点击草坪 = 发射坚果，不是种植）
	/// </summary>
	public bool is_bowling_level()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:612");
	}

	/// <summary>
	/// 本关是不是打僵尸（空手点击草坪 = 挥锤；锤子光标与挥击演出在 `battle_screen`）
	/// </summary>
	public bool is_whack_level()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:617");
	}

	/// <summary>
	/// 本关是不是我是僵尸（点击草坪 = 放僵尸；卡槽里是僵尸卡）
	/// </summary>
	public bool is_izombie_level()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:622");
	}

	/// <summary>
	/// 植物区占几列（我是僵尸的「红线」；僵尸只能放右侧）
	/// </summary>
	public int get_izombie_plant_columns()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:627");
	}

	#region 我是僵尸

	/// <summary>
	/// 摆一颗脑子到某一行（原版 `Challenge::IZombieInitLevel()` 的 `AddGridItem`）
	/// </summary>
	public IzombieBrain spawn_brain(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:635");
	}

	/// <summary>
	/// 某一行还活着的脑子（僵尸啃食 / 胜负判定用）
	/// </summary>
	public IzombieBrain get_brain_at(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:649");
	}

	/// <summary>
	/// 场上活着的脑子数 / 已经吃掉的脑子数（HUD 进度）
	/// </summary>
	public int get_brain_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:657");
	}

	public int get_brains_eaten()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:665");
	}

	public void _on_brain_eaten(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:669");
	}

	/// <summary>
	/// 清掉所有脑子（换轮 / 退出）
	/// </summary>
	public void clear_brains()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:677");
	}

	#endregion

	/// <summary>
	/// 这一格是不是「坚果愈合术」的对象：买过 + 同种坚果（坚果 / 高坚果 / 南瓜头）+ 已裂到 2/3 以下
	///
	/// 原版 `Board::CanPlantAt()`：先看 `mPurchases[STORE_ITEM_FIRSTAID]`，再要求
	/// `mPlantHealth &lt; mPlantMaxHealth * 2 / 3` 且同种（南瓜头另一条分支，口径相同）。
	/// 整数除法与 `PlantNutComponent._crack_stage()` 一致（4000 血 → 2666 才够第一道裂纹）。
	/// </summary>
	public bool is_first_aid_target(Plant plant, StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:692");
	}

	/// <summary>
	/// 这一格现在能不能种这张卡：空串 = 能种，否则是给玩家看的原因
	/// </summary>
	public string get_place_reject_reason(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:707");
	}

	/// <summary>
	/// 这一格现在能不能种这株植物（不走卡槽：拉霸 / 罐子里崩出来的「可用种子包」用它）
	///
	/// 规则与卡槽同一条 [method get_place_reject_reason]，只是跳过「卡是否就绪 / 阳光够不够」，
	/// 换成查询一个植物 id。空串 = 能种。
	/// </summary>
	public string get_plant_place_reject_reason(StringName plant_id, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:735");
	}

	/// <summary>
	/// 系统规则那一段（越界 / 弹坑 / 已占 / 墓碑 / 水面 / 屋顶 / 关卡限种…）：
	/// 卡槽种植与免费种子包共用，[param def] 已经是解出来的植物定义
	/// </summary>
	public string _get_def_place_reject_reason(PlantDef def, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:746");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:829");
	}

	/// <summary>
	/// 种下一张卡：成功返回植物实体（已入树、已扣阳光、已进冷却），失败返回 null
	///
	/// 落位：`BattleMap.get_plant_anchor()`（原版格子左上，与目标格子幽灵同一个点）；
	/// 没有地图时保持原点。
	/// </summary>
	public Plant place_plant(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:845");
	}

	/// <summary>
	/// 种下一株「免费种子」（拉霸 / 砸罐子掉出来的可用种子包）：不扣阳光、不进冷却
	///
	/// 与原版 `Board::AddPlant()` 同一条落位 / 叠层 / 种植特效；判定走
	/// [method get_plant_place_reject_reason]，所以水面 / 屋顶 / 弹坑 / 已占格都照常挡。
	/// </summary>
	public Plant place_free_plant(StringName plant_id, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:921");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:981");
	}

	/// <summary>
	/// 关卡直接摆一株植物（原版 `Board::NewPlant()` 的开场摆位）：
	/// 不经过卡槽、不扣阳光、不进冷却，也不出种植特效 —— 1-5 铲子教学那 3 株豌豆射手用它。
	///
	/// 成功返回植物实体（已入树、已占格），失败返回 null（已打日志）。
	/// </summary>
	public Plant spawn_plant_at(StringName plant_id, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1027");
	}

	/// <summary>
	/// 把已经落地的植物挪到另一格（僵尸迷阵的拖动交换 / 下落）
	///
	/// 只改「实体挂在哪一格 + 画面锚点」，不动血量 / 动画 / 组件状态；目标格有没有植物由调用方
	/// 先判（交换时故意允许重叠，分两步搬完就恢复一对一）。返回是否搬成。
	/// </summary>
	public bool relocate_plant(Plant plant, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1069");
	}

	/// <summary>
	///
	/// 落点与「撒泥还是溅水」全归 `PlantingEffect`（原版口径：格子左上 + (41, 74)，睡莲 / 花盆再压低）；
	/// 本类只给「种在哪一格」。没有地图时按陆地处理，位置仍用植物自己的锚点。
	/// </summary>
	public void _play_planting_effect(Plant plant, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1091");
	}

	/// <summary>
	/// 主动拔掉一株植物（铲子 / 关卡机制）；战斗内的死亡走实体自己的 `die()`
	///
	/// 死亡原因标成 `shovel`：`battle.plant_removed` 的 `cause` 因此能区分「被铲」与「被吃」。
	/// </summary>
	public void remove_plant(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1102");
	}

	/// <summary>
	/// 砸罐子换批：清掉场上植物与残余僵尸（原版 `Challenge::PuzzleNextStageClear()`）
	///
	/// 原版这一下不掉战利品（`DieNoLoot`），所以僵尸直接 `die()` 不走金币结算；
	/// 罐子与草坪上的可用种子包由 `ScaryPotDirector` / 宿主自己收。
	/// </summary>
	public void clear_pot_field()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1113");
	}

	#endregion

	#region 墓碑（夜晚关）

	/// <summary>
	/// 按关卡配置摆墓碑（原版 `Board::AddGraveStones()`）
	///
	/// [param entries] 每项 = `{col, count}`：这一列随机挑 [param count] 个空格立墓碑
	/// （行由 `_spawn_rng` 挑，同一列不会重叠；行不可用 / 已有墓碑的格子跳过）。
	/// 摆出来只是**开始升起**（原版 `mEnableGraveStones` 那一拍），升起动画自己走。
	/// 返回实际立起来的数量。
	/// </summary>
	public int spawn_graves(Godot.Collections.Array<GodotDictionary> entries)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1135");
	}

	/// <summary>
	/// 这一格现在能不能立墓碑（原版 `Board::CanAddGraveStoneAt()`：草皮 / 高台 + 没被占）
	/// </summary>
	public bool _can_add_grave(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1161");
	}

	/// <summary>
	/// 原版 `Board::PickSpecialGraveStone()`：从已有墓碑里随机挑一座换成第 0 行带字的贴图。
	///
	/// 顶行（`lane == 0`）不参与：原版 `DrawGraveStone()` 先判 `mGridY == 0`，顶行永远画第 1 行。
	/// 没有可挑的（全在顶行 / 一座都没有）就跳过，只是外观差异，不影响占格与吐僵尸。
	/// </summary>
	public void _pick_special_grave()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1171");
	}

	public GraveStone _create_grave(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1181");
	}

	/// <summary>
	/// 某一格的墓碑（没有返回 null）
	/// </summary>
	public GraveStone get_grave_at(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1199");
	}

	/// <summary>
	/// 场上还立着的墓碑（调试 / 关卡脚本读）
	/// </summary>
	public Godot.Collections.Array<GraveStone> get_graves()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1205");
	}

	/// <summary>
	/// 立刻清掉一座墓碑（关卡脚本 / 清场用；咬咬碑走 `GraveStone.die()` 自己淡出）
	/// </summary>
	public void remove_grave(GraveStone grave)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1214");
	}

	public void _on_grave_removed(GraveStone grave)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1220");
	}

	/// <summary>
	/// 最后一波之后从墓碑里爬僵尸（原版 `Board::SpawnZombiesFromGraves()`）
	///
	/// 每座**已经立起来**的墓碑冒一只普通 / 路障（按 `pick_weight` 抽），
	/// 落点 = 墓碑那一格（原版 `GridToPixelX - 25`），并播 `rise` 抬起动画。
	/// </summary>
	public void _spawn_zombies_from_graves()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1230");
	}

	/// <summary>
	/// 放一只从墓碑里爬出来的僵尸：落点压在墓碑这一格，进场即 `rise`（原版 `Zombie::RiseFromGrave()`）
	/// </summary>
	public Zombie spawn_zombie_from_grave(StringName zombie_id, int lane, int col, int wave_number = 0, float rise_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1248");
	}

	/// <summary>
	/// 墓碑僵尸的类型：只在「本关允许 + 有权重」的普通 / 路障里按权重抽
	/// （原版 `PickGraveRisingZombieType()`：有墓碑就不放铁桶）
	/// </summary>
	public StringName _pick_grave_zombie_type()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1263");
	}

	#endregion

	#region 锤子（打僵尸）

	/// <summary>
	/// 锤子落点判定（原版 `Challenge::WhackAZombieMouseDown()`）：圆心 = 鼠标上方 20 px，半径 45
	///
	/// 从场上所有活僵尸里挑**画得最靠上**的一只（原版按 render order 从后往前找）：
	/// 命中后调 `Zombie.take_hammer_hit()`（有头盔先吃 900，没有直接死），返回被砸的那只。
	/// </summary>
	public Zombie whack_zombie_at(Vector2 point, float radius = 45.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1292");
	}

	/// <summary>
	/// 圆与矩形是否相交（点到矩形最近点 ≤ 半径）
	/// </summary>
	public static bool _circle_hits_rect(Vector2 center, float radius, Rect2 rect)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1311");
	}

	#endregion

	#region 僵尸

	/// <summary>
	/// 放一只僵尸到某一行：成功返回实体（已入树），失败返回 null
	///
	/// 出生点在棋盘右沿之外（原版 `mPosX = 780 + Rand(40)`）：一波同帧生成时靠
	/// [param extra_offset_x] 再整体往场外挪（旗帜波 +40），本类自己叠 0~40 的随机错开。
	/// [param wave_number] 是这只属于第几波（1 起，写进 `Zombie.from_wave`）：波次提前发波的
	/// 「本波还剩多少血」按它统计，非波次生成（关卡固定登场）可以留 0。
	/// 之后的行走 / 啃食由僵尸自己的组件推进，走到棋盘边缘时它会发 `reached_house`，本类据此判负。
	/// </summary>
	public Zombie spawn_zombie(StringName zombie_id, int lane, float extra_offset_x = 0.0f, int wave_number = 0)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1325");
	}

	/// <summary>
	/// 定点召唤一只僵尸（舞王叫伴舞）：位置由召唤者给，不走出场随机错开，但仍进存活表
	///
	/// 与 [method spawn_zombie] 共用 [method _register_zombie]：召唤出来的伴舞会参与清场判定，
	/// 不会出现「舞王死了、伴舞还活着却已经判胜」。
	/// </summary>
	public Zombie spawn_summoned_zombie(StringName zombie_id, int lane, Vector2 at, int wave_number = 0)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1370");
	}

	/// <summary>
	/// 入树 + 记账 + 接事件 + 注入召唤服务（普通出场与召唤共用）
	/// </summary>
	public void _register_zombie(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1411");
	}

	/// <summary>
	/// 外部建好的僵尸交给本场接管（僵王 / 蹦极这类要自己定位置与目标格的，建完调这个）
	/// </summary>
	public Zombie attach_zombie(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1436");
	}

	/// <summary>
	/// 出怪随机数（模式层要「原版那一套随机」时用它，别各建一个 `RandomNumberGenerator`）
	/// </summary>
	public RandomNumberGenerator get_spawn_rng()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1444");
	}

	/// <summary>
	/// 僵尸请求掉战利品（原版 `DropLoot()`）：在这里转成信号，由战斗界面生成金币 / 钻石
	/// </summary>
	public void request_zombie_loot(Zombie zombie, StringName reason = default)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1449");
	}

	/// <summary>
	/// 僵尸出生点（原版 `mPosX = 780 + Rand(40)`、`mPosY = GetPosYBasedOnRow(row)`）
	///
	/// y 由 `BattleMap.get_zombie_y()` 按原版公式算：非屋顶 = 行顶 - 30，屋顶还要按 x 补斜坡。
	/// 没有地图时退回前院格高 100 的兜底；别用格子中心，那会把整只往下压半格。
	/// </summary>
	public Vector2 get_zombie_spawn_position(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1459");
	}

	/// <summary>
	/// 入场时相对出生点的横向错开（原版 `ZombieInitialize()` 的 `mPosX` 口径）
	///
	/// 撑杆跳单独一支：`WIDE_BOARD_WIDTH + 70 + Rand(10)`，比普通僵尸多站 90px、随机只有 10px。
	/// </summary>
	public float _spawn_offset_x(StringName zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1470");
	}

	/// <summary>
	/// 关卡整只缩放（原版 `mScaleZombie`）：小小大僵尸全关 0.5，其余关不动
	/// </summary>
	public void _apply_level_zombie_scale(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1478");
	}

	#region 僵王（转发；实现全在 `BossServices`）

	/// <summary>
	/// 开战即让僵王登场（`battle_event_start_battle` 在 `flow.start_battle()` 之后调）
	/// </summary>
	public Zombie spawn_final_boss()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1488");
	}

	/// <summary>
	/// 场上的僵王（死掉 / 没出生为 null）
	/// </summary>
	public Zombie get_boss()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1494");
	}

	/// <summary>
	/// 僵王血量（0 = 没出生）
	/// </summary>
	public int get_boss_health()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1500");
	}

	/// <summary>
	/// 僵王血量上限（HUD 画比例用）
	/// </summary>
	public int get_boss_max_health()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1506");
	}

	/// <summary>
	/// 场上空花盆数（格子里只有花盆一株；5-10 传送带调权重用）
	/// </summary>
	public int count_empty_flower_pots()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1512");
	}

	/// <summary>
	/// 僵王是不是正在砸车（5-10 传送带在那一拍把花盆权重顶到 500）
	/// </summary>
	public bool is_boss_dropping_rv()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1518");
	}

	/// <summary>
	/// 僵王服务按需建（只有 `is_final_boss` 关会有）
	/// </summary>
	public BossServices _ensure_boss()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1524");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1545");
	}

	/// <summary>
	/// 有僵尸进屋（原版 `ZombiesWon()`）：这一行还有车就触发推车，否则判负
	/// </summary>
	public void notify_house_reached(Zombie zombie = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1557");
	}

	/// <summary>
	/// 某一行的小推车（已用掉 / 没配车的行返回 null）
	/// </summary>
	public LawnMower get_mower_for_lane(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1573");
	}

	/// <summary>
	/// 场上还停在待命位的小推车（从上行往下找；原版 `GetBottomLawnMower()`）
	///
	/// 过关后逐辆折金币用它：已触发 / 已报废 / 还在滚进来的车不算。
	/// </summary>
	public LawnMower get_bottom_mower()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1583");
	}

	/// <summary>
	/// 这一行在哪一波丢了车（原版 `mWaveRowGotLawnMowered`；没丢过返回 -100）
	/// </summary>
	public int get_mower_triggered_wave(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1593");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1602");
	}

	/// <summary>
	/// 僵尸走到棋盘边缘（原版 `Zombie::CheckForBoardEdge()`）：判负 / 丢车都走这一条路
	/// </summary>
	public void _on_zombie_reached_house(Zombie zombie = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1607");
	}

	public void _on_mower_triggered(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1622");
	}

	#endregion

	#region 内部：装配

	/// <summary>
	/// 接管流程后接信号（宿主注入的流程也一样；重复连接由 Godot 去重）
	/// </summary>
	public void _connect_flow()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1631");
	}

	public void _create_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1637");
	}

	/// <summary>
	/// 接卡槽信号（注入 / 自建两条路都走这里；重复连接由 `is_connected` 挡住）
	///
	/// 卡槽是纯逻辑类（不认事件总线），转发集中在本类：阳光 / 冷却 / 拿起都从这里出总线。
	/// </summary>
	public void _connect_seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1652");
	}

	public void _create_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1663");
	}

	/// <summary>
	/// 接管宿主已经摆好的地图（不重复实例化、不改它的父节点），并调它自己的 `activate()`
	///
	/// 地图逻辑（几何 / 每格地形 / 昼夜 / 泳池 / 雾）全在 `BattleMap` 一个脚本里；
	/// 本类只管「把场景数据交给它」，然后问它要 `Lawn` 层。宿主只负责把地图实例
	/// 摆进 `MapSlot`（层序：地图 &lt; HUD &lt; 手持物）。
	/// </summary>
	public void _attach_map(BattleMap map_instance)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1683");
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
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1704");
	}

	/// <summary>
	/// 本场还摆着的钉耙（没摆 / 已消失返回 null）
	/// </summary>
	public Rake get_rake()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1730");
	}

	public void _on_rake_removed(Rake rake)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1734");
	}

	#endregion

	/// <summary>
	/// 惰性建车：本场第一次 `play_lawn_mower_intro()` 时才建（关卡流程在「展示僵尸 → 选卡 →
	/// 铺草皮」之后才调），开场阶段场上没有车节点
	/// </summary>
	public void _ensure_mowers()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1742");
	}

	/// <summary>
	/// 建本关的小推车：按本周目的可玩行（空 = 全部行），关闭推车的关不建
	///
	/// 屋顶关额外一档：**没买屋顶清洁车就一辆都不摆**（原版 `Board::InitLawnMowers()` 的
	/// `StageHasRoof() &amp;&amp; !mPurchases[STORE_ITEM_ROOF_CLEANER]` 直接 return），
	/// 买了一律换成 `RoofCleaner`（原版 `LawnMowerInitialize()` 先判 `StageHasRoof()`）。
	/// 车出生在视野外（`LawnMower.get_offscreen_x()`，按视口左沿算），随后的
	/// `play_lawn_mower_intro()` 再把它滚到待命位。
	///
	/// 可玩行读地图（关卡流程开头的 `set_playable_rows()` 已经套好，二周目是空表 = 满 5 辆），
	/// 不读关卡脚本：地形只有地图一份事实。
	/// </summary>
	public void _create_mowers()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1759");
	}

	#endregion

	#region 内部：流程事件转发

	public void _on_flow_phase_changed(int phase, int previous)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1815");
	}

	public void _on_flow_wave_started(int wave, int total, bool is_flag)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1830");
	}

	public void _on_flow_all_waves_spawned()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1841");
	}

	/// <summary>
	/// 本场是夜晚关且立着墓碑（原版 `StageHasGraveStones()`）
	///
	/// 打僵尸自己排「最后一波 = 墓碑齐出」，不能再套这一支（否则 12 波后会凭空多出一轮）。
	/// </summary>
	public bool _is_night_stage_with_graves()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1854");
	}

	public void _emit_finished(bool won)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1860");
	}

	#endregion

	#region 内部：实体事件

	/// <summary>
	/// 登记一株植物到格子的栈里（`stack_level` 由调用方按现有层数先写好）
	/// </summary>
	public void _register_plant(Plant plant, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1871");
	}

	public void _on_plant_removed(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1879");
	}

	public void _on_zombie_died(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1897");
	}

	public void _on_zombie_removed(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1907");
	}

	/// <summary>
	/// 清场判定：最后一波已发完 + 本场确实出过怪 + 场上没有存活僵尸 → 判胜
	///
	/// 「出过怪」这个门槛是故意的：出怪系统没接时场上永远没有僵尸，
	/// 不能因此把每一关都自动判成通关。
	/// </summary>
	public void _check_battle_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1916");
	}

	public void _on_sun_changed(int value)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1931");
	}

	public void _on_card_ready(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1936");
	}

	/// <summary>
	/// 卡槽选中态变化：`-1` 是放下，收到 `card.deselected`；否则带卡的 id
	/// </summary>
	public void _on_card_selection_changed(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_manager.gd:1945");
	}

	#endregion
}
