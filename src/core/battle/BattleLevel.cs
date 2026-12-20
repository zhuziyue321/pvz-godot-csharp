using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 一关的战斗定义：**一关一个脚本**，脚本初始化时写这一关的流程参数。
///
/// 与 Dream `LevelScriptBase` 同构：**关卡 = 参数 + 流程（`run_flow()`）**。
/// 参数里除了场景 / 波数 / 卡组，还有「进关就该在那儿」的静态状态：
/// `initial_plants`（开局预置植物）与 `camera_init_x`（进关镜头 x）——
/// 它们由宿主在流程起播前就摆好，不占流程的一步。
///
/// 流程**每关都要显式声明** `run_flow()`（基类不再提供默认串）：一步一个 `await`，
/// 翻脚本就知道这一关演了什么。正常冒险关照抄这七步：
///
///   public override async Task run_flow(Node host)
///   {
///       bind_host(host);
///       await preview_zombie();
///       await choose_card();          // 首周目 1-1~1-7 的脚本这一步写 set_seed_bank()
///       await init_lawn_mover();
///       await ready_set_plant();
///       await start_battle();
///       await gain();
///   }
///
/// **一周目 / 二周目不共用关卡脚本**：周目差异各写一份脚本，不在同一份里写 `if 周目` 分支。
/// `AdventureXXYY` 都是首周目那套；1-1~1-7 另有一份 `AdventureXXYYRound2`
/// （原版这几关只有首周目不弹选卡），由 `BattleLevels.create_adventure(..., round)` 按周目取。
///
/// 节奏参数（场景 / 波数 / 首波 / 周目换算 / 迷你 boss）仍写在字段与方法上，
/// 由 `configure_flow()` 灌进 `BattleFlow`（战斗段执行器），关卡脚本不自己数倒计时。
///
/// 注册表里登记的是**脚本路径**（`pvz:level` 表，见 `BattleLevels`），按需 `new()` 一份：
/// 启动期不编译 50 个关卡脚本（Dream 实测那一步要好几秒）。
///
/// 边界：关卡脚本只决定「这一关怎么打」；跨关复用的机制（波数二周目规则、胜负判定）
/// 归流程 / 进度层，不要复制到每个关卡脚本里。一关独有的机制留在本文件（红线 7）：
/// 在 `run_flow()` 里插事件、或覆写 `on_wave_started()` 这类钩子。
///
/// **C# 版与源版的签名差异**：流程方法（`run_flow` 及下面所有「一步一个事件」的辅助）
/// 返回 `Task` 而不是 `void` —— 源版靠 GDScript 的 `await` 挂起协程，C# 只能用 `Task`
/// 表达；D0 机械冻结写成 `void` 会让整条流程失去先后关系。SCOPE 外没有调用方
/// （仅 `BattleScreen` 注释与 `BattleTimelineRunner` 提到），已记进交活的 NOTES。
///
/// 移植自 `src/core/battle/battle_level.gd`（`extends RefCounted`）。
/// </summary>
public partial class BattleLevel : RefCounted
{
	/// <summary>
	/// 默认流程：冒险模式（模组关卡换流程就改 `flow_id`）
	/// </summary>
	public static readonly StringName DEFAULT_FLOW_ID = BattleFlows.ADVENTURE;

	/// <summary>
	/// 原版 `ZOMBIE_COUNTDOWN_FIRST_WAVE` = 1800 tick = 18 秒
	/// </summary>
	public const float DEFAULT_FIRST_WAVE_DELAY = 18.0f;

	/// <summary>
	/// 二周目开局由戴夫代挑的卡数（原版 `SeedChooserScreen::CrazyDavePickSeeds()` 固定挑 3 张）
	/// </summary>
	public const int SECOND_ROUND_LOCKED_SEEDS = 3;

	/// <summary>
	/// 首周目前四关共用的未铺草皮底图（原版 `IMAGE_BACKGROUND1UNSODDED`）
	/// </summary>
	public const string UNSODDED_BACKGROUND = "res://pak/images/background1unsodded.jpg";

	/// <summary>
	/// 二周目规则里「不足 10 波补到」的目标波数（原版 `mNumWaves &lt; 10 ? 20 : ...`）
	/// </summary>
	public const int SECOND_ROUND_MIN_WAVES = 20;

	/// <summary>
	/// 二周目其余关卡加多少波（原版 `mNumWaves + 10`）
	/// </summary>
	public const int SECOND_ROUND_EXTRA_WAVES = 10;

	/// <summary>
	/// 每个大关几小关（原版 `LEVELS_PER_AREA`；口径在 `BattleLevels`，这里只是常量别名）
	/// </summary>
	public const int LEVELS_PER_AREA = BattleLevels.LEVELS_PER_AREA;

	/// <summary>
	/// 戴夫在进关前推销卡槽扩充的关卡（原版 `CutScene::StartLevelIntro()` 的 12~24 关，
	/// 跳过 2-5 打僵尸 / 2-10 迷你 boss / 3-1 泳池开场这三关）——按关卡 id 判，不写关号区间
	/// </summary>
	public static readonly HashSet<StringName> DAVE_SELL_LEVEL_IDS =
		BattleLevels.make_id_set(12, 13, 14, 16, 17, 18, 19, 22, 23, 24);

	/// <summary>
	/// 2-2（第 12 关）：钱不够时戴夫念一句提示
	/// </summary>
	public static readonly HashSet<StringName> DAVE_SELL_HINT_LEVEL_IDS = BattleLevels.make_id_set(12);

	/// <summary>
	/// 戴夫最多卖两档（6→7、7→8）；9 / 10 格留给商店，原版 `CanGetPacketUpgrade()` 只看前两档
	/// </summary>
	public const int DAVE_SELL_MAX_UPGRADES = 2;

	/// <summary>
	/// 第二档（7→8）从 2-6 起才报，原版 `CanGetSecondPacketUpgrade()` 的 `aLevel &gt;= 16`
	/// </summary>
	public static readonly HashSet<StringName> DAVE_SELL_SECOND_LEVEL_IDS =
		BattleLevels.make_id_set(16, 17, 18, 19, 20, 21, 22, 23, 24);

	/// <summary>
	/// 注册表 key（`pvz:adventure_01_01`；由 `BattleLevels.create()` 填）
	/// </summary>
	public StringName level_id = "";

	/// <summary>
	/// 冒险关卡序号（1 = 1-1，50 = 5-10）；非冒险模式可为 0
	/// </summary>
	public int adventure_level = 0;

	/// <summary>
	/// 显示名（`1-1` / 迷你游戏名）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 使用哪一个战斗场景（`battle_scene` 表 id，如 `pvz:front_day`）
	/// </summary>
	public StringName scene_id = "";

	/// <summary>
	/// 使用哪一条战斗段（`battle_flow` 表 id；JSON 关卡存 `level_flow` 表 id）
	/// </summary>
	public StringName flow_id = DEFAULT_FLOW_ID;

	/// <summary>
	/// 首周目波数（二周目由 `get_wave_count()` 按原版规则换算）
	/// </summary>
	public int wave_count = 10;

	/// <summary>
	/// 首波延迟（秒）
	/// </summary>
	public float first_wave_delay = DEFAULT_FIRST_WAVE_DELAY;

	/// <summary>
	/// 迷你 boss 关（原版 `IsMiniBossLevel()`：1-10 / 2-10 / 3-10 / 4-10）：
	/// 二周目**不**按「不足 10 补到 20、其余 +10」加波
	/// </summary>
	public bool is_mini_boss = false;

	/// <summary>
	/// 最终 boss 关（原版 5-10，僵王战）
	/// </summary>
	public bool is_final_boss = false;

	/// <summary>
	/// 僵王投放僵尸的表（原版 `gBossZombieList`）：只在 `is_final_boss` 关生效，
	/// 空 = 用 `allowed_zombies`
	/// </summary>
	public Godot.Collections.Array<StringName> boss_zombie_pool = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 生存模式（5 场地 × 3 难度，见 `SurvivalLevel`）
	/// </summary>
	public bool is_survival = false;

	/// <summary>
	/// 坚不可摧（原版 `GAMEMODE_CHALLENGE_LAST_STAND`）：多阶生存流程 + 「开始进攻」按钮。
	///
	/// 与 `is_survival` 分开记：生存页要写 `SurvivalProgress` 的分数，这关是挑战表里的迷你游戏，
	/// 通关走 `ChallengeProgress.complete()`，只是战斗段复用 `BattleFlowSurvival`。
	/// </summary>
	public bool is_last_stand = false;

	/// <summary>
	/// 出怪点数往下顺延几波（原版 `Challenge::InitZombieWaves()` 的 `mSurvivalStage * 10 + aWave + 10`）：
	/// 坚不可摧多算 10 波，所以第 1 阶第 1 波按第 11 波的点数出怪
	/// </summary>
	public int wave_point_offset = 0;

	/// <summary>
	/// 生存场地（`SurvivalProgress.Area`：1 白天 / 2 黑夜 / 3 泳池 / 4 浓雾 / 5 屋顶）
	/// </summary>
	public int survival_area = 0;

	/// <summary>
	/// 生存难度（`SurvivalProgress.Difficulty`：1 普通 / 2 困难 / 3 无限）
	/// </summary>
	public int survival_difficulty = 0;

	/// <summary>
	/// 每阶（每面旗）的波数：普通 10，困难 / 无限 20（原版 `GetNumWavesPerSurvivalStage()`）
	/// </summary>
	public int survival_waves_per_stage = 10;

	/// <summary>
	/// 要守住的旗数：普通 5 / 困难 10 / 无限 0（不封顶）
	/// </summary>
	public int survival_flags = 0;

	/// <summary>
	/// 本关通关掉落的战利品 id（`loot` 表）；空串 = 按 `LootAwards` 的关卡表算，
	/// 这个字段只当**显式覆盖**（模组 / 特殊关）。
	/// </summary>
	public string complete_loot = "";

	/// <summary>
	/// 这一关能不能选卡（原版传送带 / 预选卡填满的关卡不能选）
	///
	/// `false` 时流程连「设置卡槽」都不走（卡槽由传送带 / `starting_cards` 自己管）。
	/// 注意它**不是**「这一趟弹不弹选卡界面」：首周目 1-1~1-7 是 `can_choose_cards = true`
	/// 但也不弹选卡（`uses_seed_chooser()` 另外判），卡槽改由 `set_seed_bank()` 设定。
	/// </summary>
	public bool can_choose_cards = true;

	/// <summary>
	/// 开局阳光（原版 `Board::mSunMoney`，多数冒险关 50；特殊关在脚本里覆盖）
	/// </summary>
	public int starting_sun = 50;

	/// <summary>
	/// 本关卡槽格数：0 = 跟存档（6 + 戴夫 / 商店买过的扩充，上限 10），
	/// 只有像打僵尸那样**与存档无关**的固定卡关才填正数（原版 `mNumPackets` 写死）
	/// </summary>
	public int card_slot_count = 0;

	/// <summary>
	/// 本关固定卡组（`card` 表 id）；留空 = 按冒险解锁进度自动取前 N 张
	/// </summary>
	public Godot.Collections.Array<StringName> starting_cards = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 开局预置植物（原版 `Board::InitLevel()` 里就站在草坪上的那几株）：
	/// 宿主装配完管理器、流程起播前摆一次，进关第一帧就看得见，**不占流程的一步**。
	/// 每项 = {plant: StringName, cells: Array[Vector2i], first_time: bool}
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> initial_plants = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 进关镜头的 x（画布坐标）；留 NAN = 用相机自己的进门停靠点
	/// </summary>
	public float camera_init_x = float.NaN;

	/// <summary>
	/// 本关允许出现的僵尸（`zombie` 表 id）；留空 = 按「登记顺序 + `starting_level &lt;= 本关`」兜底
	/// </summary>
	public Godot.Collections.Array<StringName> allowed_zombies = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 开场墓碑（原版 `Board::AddGraveStones()`）：每项 = `{col: int, count: int}`
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> grave_stones = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 开局预铺的冰道最左端 x（原版 `Challenge::StartLevel()` 的全面冻结分支：非泳池行写
	/// `mIceMinX = 400`、`mIceTimer = INT_MAX`）；0 = 不铺。
	///
	/// 宿主在装配完管理器、流程起播前按行铺一次（同 `initial_plants` 的口径），泳池行跳过 ——
	/// 与「冰车开过留下的 30 秒冰」是两套：这份冰不会自己化，只有火爆辣椒能化掉。
	/// </summary>
	public float preset_ice_min_x = 0.0f;

	#region 特殊模式开关（迷你游戏 / 传送带 / 保龄球）

	/// <summary>
	/// 传送带卡槽（原版 `mSeedBank-&gt;mConveyorBelt`）：卡不从阳光买，按时间从右侧滑进来
	/// </summary>
	public bool conveyor_mode = false;

	/// <summary>
	/// 传送带卡池（`card` 表 id）；空 = 用 `starting_cards`
	/// </summary>
	public Godot.Collections.Array<StringName> conveyor_cards = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 传送带抽卡权重（每项 `{card: StringName, weight: int}`；空 = 等概率）
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> conveyor_weights = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 传送带开局已有的卡（原版坚果保龄球开局送一张坚果）
	/// </summary>
	public Godot.Collections.Array<StringName> conveyor_initial_cards = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 传送带从开转到来第一张卡的间隔（秒；原版 `mConveyorBeltCounter`）
	/// </summary>
	public float conveyor_initial_delay = 4.0f;

	/// <summary>
	/// 传送带补卡间隔倍率（1 = 原速；5-10 僵王战 0.875）
	/// </summary>
	public float conveyor_interval_scale = 1.0f;

	/// <summary>
	/// 出怪点数倍率（原版 `aZombiePoints *= 4` 的坚果保龄球 / 小小大僵尸）
	/// </summary>
	public float zombie_points_multiplier = 1.0f;

	/// <summary>
	/// 出怪整只缩放（原版 `mScaleZombie`）：1.0 = 原尺寸，小小大僵尸 0.5
	/// </summary>
	public float zombie_scale = 1.0f;

	/// <summary>
	/// 「小烦恼」关（原版 `IsLittleTroubleLevel()`）：僵尸掉钱只有 1/4、预览容量 15
	/// </summary>
	public bool is_little_trouble = false;

	/// <summary>
	/// 第几波之后的僵尸必掉一枚带箭头的金币（2-1 的「第一枚钱」教学）；0 = 没有这条
	/// </summary>
	public int first_coin_after_wave = 0;

	/// <summary>
	/// 暴雨夜（4-10）：雨 + 黑幕 + 闪电整关挂上
	/// </summary>
	public bool has_storm = false;

	/// <summary>
	/// 蹦极狂欢（5-5，原版 `IsBungeeBlitzLevel()`）
	/// </summary>
	public bool is_bungee_blitz = false;

	/// <summary>
	/// 随机抽怪是否受僵尸 `first_wave` 限制
	///
	/// 原版 `PickZombieType()` 只把蹦蹦舞会 / 全面冻结 / 空袭排除在外（`Board.cpp:2982`），
	/// 其余挑战 / 迷你游戏仍按僵尸的 `mFirstAllowedWave` 解锁。
	/// </summary>
	public bool respect_zombie_first_wave = true;

	/// <summary>
	/// 解锁雪人（`CanSpawnYetis()`）后，雪人（权重 1 / value 4 / first_wave 1）是否进本关随机池
	///
	/// 原版 `Challenge::InitZombieWaves()` 末尾对所有挑战模式执行 `aList[YETI] = true`，
	/// 只排除打僵尸 / 小小大僵尸 / 蹦蹦舞会 / 空袭。冒险关由关号判定，不读这个字段。
	/// </summary>
	public bool yeti_in_random_pool = false;

	/// <summary>
	/// 排山倒海（原版 `GAMEMODE_CHALLENGE_COLUMN`）：`PickZombieWaves()` 的 COLUMN 固定塞怪
	/// （梯子 / 玩偶匣 / 巨人）在最后一波补齐之后、随机抽点之前扣点加入，由 `ZombieWaves.build_wave()` 处理。
	/// </summary>
	public bool column_waves = false;

	/// <summary>
	/// 随机抽怪是否无视「剩余点数够不够买这只僵尸」
	///
	/// 原版 `PickZombieType()` 把蹦蹦舞会 / 全面冻结 / 蹦极闪电战排除在整段限制之外：
	/// 既不看出怪波数，**也不看剩余点数**（`theZombiePoints &lt; mZombieValue`）。
	/// 蹦蹦舞会就是靠这条，前几波点数只有 1~3 也能出价值 4 的蹦蹦僵尸。
	/// </summary>
	public bool ignore_zombie_value = false;

	/// <summary>
	/// 旗帜波是否先补「普僵 + 旗帜僵尸」再乘 2.5（植物僵尸单独关掉）
	/// </summary>
	public bool flag_wave_spawns_plain_zombies = true;

	/// <summary>
	/// 整列种植（排山倒海，原版 `GAMEMODE_CHALLENGE_COLUMN`）：种一张卡时同一列的其它行也各补一株
	///
	/// 对应 `Board::MouseDownWithPlant()` 末尾那段 COLUMN 分支：卡与阳光只扣一次，逐行各判一次
	/// `CanPlantAt()`；同类坚果 / 南瓜头先把旧的拆掉再补满血的。实现在
	/// [method BattleManager.place_plant] 之后的 `_plant_column_extra()`。
	/// </summary>
	public bool plants_whole_column = false;

	/// <summary>
	/// 开战从第几波开始发（1 起；默认 1 = 从头开始）
	///
	/// 原版 `Challenge::StartLevel()` 对排山倒海直接把 `mCurrentWave` 推到 9（0 起），
	/// 也就是一开打就是第 10 波（旗帜波），前面的波次视为已经打完。进度条同样从这一波起算。
	/// </summary>
	public int start_wave = 1;

	/// <summary>
	/// 本关播传送带曲（`MUSIC_TUNE_CONVEYER`）
	///
	/// 原版 `Music::StartGameMusic()` 把排山倒海和冒险 1-10 / 2-10 / 3-10 放在同一支，
	/// 冒险那三关按关号判，挑战关只能靠这个标记。
	/// </summary>
	public bool plays_conveyor_music = false;

	/// <summary>
	/// 天空是否掉阳光（原版挑战 / 传送带关不掉）
	/// </summary>
	public bool drop_sky_sun = true;

	/// <summary>
	/// 天降阳光掉大太阳（原版 `GAMEMODE_CHALLENGE_SUNNY_DAY` 的 `COIN_LARGESUN`：面值 50、2 倍大）
	/// </summary>
	public bool large_sky_sun = false;

	/// <summary>
	/// 是否显示铲子（原版坚果保龄球不画铲子）
	/// </summary>
	public bool show_shovel = true;

	/// <summary>
	/// 卡槽里的僵尸卡能不能直接放到草坪（调试测试沙盒）
	/// </summary>
	public bool can_place_zombie_cards = false;

	/// <summary>
	/// 旗帜波之后是否用 `ZOMBIE_COUNTDOWN_BEFORE_FLAG`（45 秒）当下一波间隔
	/// </summary>
	public bool flag_wave_gap = false;

	/// <summary>
	/// 坚果保龄球模式：手持卡点草坪不是种植，而是沿该行发射一颗保龄坚果
	/// </summary>
	public bool is_bowling = false;

	/// <summary>
	/// 打僵尸模式：空手点草坪 = 挥锤砸僵尸；出怪不走常规出怪表
	/// </summary>
	public bool is_whack_a_zombie = false;

	/// <summary>
	/// 斗转星移（原版 `GAMEMODE_CHALLENGE_PORTAL_COMBAT`）：四扇传送门 + 隔门瞄准 + 门按出怪权重
	/// </summary>
	public bool is_portal_combat = false;

	/// <summary>
	/// 全面冻结（原版 `GAMEMODE_CHALLENGE_BOBSLED_BONANZA`）：后院泳池 + 四行预铺的永久冰，
	/// 只出冰车与雪橇车；预览里雪橇车不再跳过（原版 `CutScene` 只在这一关摆雪橇）
	/// </summary>
	public bool is_bobsled_bonanza = false;

	/// <summary>
	/// 雪橇车散架 / 下车时下来的跟随队员数（原版 `NUM_BOBSLED_FOLLOWERS = 3`）；0 = 不下人。
	///
	/// 本作没有拆队 / 合队系统，一辆车平时就是一只僵尸；只有这一关把它当真（一车 = 1 名看路的
	/// 加 3 名队员，滑到冰头散架后四张嘴一起啃）。3-6~3-9 保持 0：那里的口径是「一辆车 = 一只」，
	/// 差异见 `docs/模块/关卡3-6~3-9.md` §4。
	/// </summary>
	public int bobsled_rider_count = 0;

	/// <summary>
	/// 整关僵尸不画本体（原版 `Zombie::Draw()` 第一段就 `if (IsInvisiGhoulLevel()) return;`）
	///
	/// 隐形战争专用：连影子一起不画，只剩冰封 / 黄油 / 梯子这些附件（本作附件挂在动画节点里，
	/// 一起藏，差异见 `docs/模块/迷你游戏-隐形战争.md`）。植物照常索敌，子弹照常命中。
	/// </summary>
	public bool zombies_invisible = false;

	/// <summary>
	/// 有雾场景也不铺雾（原版 `Board::StageHasFog()` 对隐形战争的例外）：
	/// 底图仍是浓雾的 `background4`、昼夜按夜晚算，但整片雾层不画，BGM 也因此走夜晚曲
	/// （`Music::StartGameMusic()` 判 `StageHasFog()` 而不是背景图）。
	/// </summary>
	public bool suppress_fog = false;

	/// <summary>
	/// 整关战斗段的倍速（1 = 正常）。原版僵尸快跑（`GAMEMODE_CHALLENGE_SPEED`）在
	/// `Challenge::Update()` 末尾**额外再调一次** `Board::UpdateGame()`，等于草坪逻辑每帧跑两遍，
	/// 僵尸 / 植物 / 阳光 / 波次倒计时一起变快；本作按同一口径把整棵树的时间乘上这个倍数。
	///
	/// 效果范围与还原方式见 `docs/模块/僵尸快跑.md`：`BattleScreen` 在开战那一拍写
	/// `Engine.TimeScale`，打完 / 离场还原，不留给下一关。别拿它当调试快进用。
	/// </summary>
	public float game_speed_scale = 1.0f;

	/// <summary>
	/// 僵尸迷阵（原版 `GAMEMODE_CHALLENGE_BEGHOULED`）
	/// </summary>
	public bool is_beghouled = false;

	/// <summary>
	/// 僵尸迷阵·旋风（原版 `GAMEMODE_CHALLENGE_BEGHOULED_TWIST`）
	/// </summary>
	public bool is_beghouled_twist = false;

	/// <summary>
	/// 最后一波之后，剩下的墓碑是否各爬一只僵尸
	/// </summary>
	public bool rise_zombies_from_graves = true;

	/// <summary>
	/// 砸罐子关（原版 `LawnApp::IsScaryPotterLevel()`）
	/// </summary>
	public bool is_pot_mode = false;

	/// <summary>
	/// 每批罐子配置（见 `ScaryPotDirector`），列号从 0 起算
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> pot_batches = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 批间戴夫台词：第 i 项 = 第 i 批清完后、第 i+1 批摆出前的那段
	/// </summary>
	public GodotArray pot_batch_dialogs = new GodotArray {  };

	/// <summary>
	/// 无尽砸罐子（原版 `GAMEMODE_SCARY_POTTER_ENDLESS`）
	/// </summary>
	public bool is_pot_endless = false;

	/// <summary>
	/// 本关有没有小推车（原版 `Board::InitLawnMowers()`）
	/// </summary>
	public bool has_lawn_mowers = true;

	/// <summary>
	/// 本关开局摆不摆钉耙（原版 `Board::PlaceRake()` 对僵尸迷阵直接 return）
	/// </summary>
	public bool allow_rake = true;

	/// <summary>
	/// 我是僵尸（原版 `GAMEMODE_PUZZLE_I_ZOMBIE_*`）
	/// </summary>
	public bool is_izombie = false;

	/// <summary>
	/// 无尽我是僵尸（原版 `IsEndlessIZombie()`）
	/// </summary>
	public bool is_izombie_endless = false;

	/// <summary>
	/// 植物区占几列（原版 `mChallenge-&gt;mChallengeScore` 的 `aColumns`）
	/// </summary>
	public int izombie_plant_columns = 4;

	/// <summary>
	/// 植物摆位表（原版 `Challenge::IZombieInitLevel()`）
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> izombie_layout = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 拉霸（原版 `GAMEMODE_CHALLENGE_SLOT_MACHINE`）
	/// </summary>
	public bool is_slot_machine = false;

	/// <summary>
	/// 拉一次杆的花费（原版 `TakeSunMoney(25)`）
	/// </summary>
	public int slot_pull_cost = 25;

	/// <summary>
	/// 过关线（原版 `ADVICE_SLOT_MACHINE_COLLECT_SUN` 的 `{SCORE}` = 2000）
	/// </summary>
	public int slot_win_sun = 2000;

	/// <summary>
	/// 拉霸的奖杯已经可以掉（`SlotMachineMode` 在卷轴停稳、阳光达标那一刻置真）
	/// </summary>
	public bool slot_award_ready = false;

	/// <summary>
	/// 僵尸水族馆（原版 `GAMEMODE_CHALLENGE_ZOMBIQUARIUM`）：没有波次、没有植物，
	/// 整关就是一口鱼缸 + 几只宠物潜水僵尸
	/// </summary>
	public bool is_zombiquarium = false;

	/// <summary>
	/// 水族馆的奖杯已买下（原版 `SpawnLevelAward` 那一刻）
	/// </summary>
	public bool zombiquarium_award_ready = false;

	/// <summary>
	/// 种子雨（原版 `GAMEMODE_CHALLENGE_RAINING_SEEDS`）：没有卡槽 / 没有阳光，
	/// 种子包从天慢慢飘下来，点一张端着种一株
	/// </summary>
	public bool is_raining_seeds = false;

	/// <summary>
	/// 本关有没有卡槽栏（原版 `LawnApp::IsChallengeWithoutSeedBank()`）：
	/// 为 false 时宿主不建 `SeedBank`，HUD 的卡槽 / 阳光数 / 铲子都不会出现
	/// </summary>
	public bool has_seed_bank = true;

	#endregion

	/// <summary>
	/// 流程宿主（由 `BattleTimelineRunner` / `bind_host()` 注入；事件方法靠它拿场景 / 面板 / 结算口）
	/// </summary>
	private Node _host = null;

	/// <summary>
	/// `start_battle()` 定下的通关战利品（已并过 `complete_loot`；`gain()` 留空时用它）
	/// </summary>
	private string _battle_loot = "";

	/// <summary>
	/// 宿主配给本关的流程实例（`configure_flow()` 记下；JSON 关卡要拿它跑「标准流程」整场）
	/// </summary>
	protected BattleFlow _flow_instance = null;

	/// <summary>
	/// 取本关当前配置的流程实例（没配过 / 宿主没调 `configure_flow()` 时返回 null）
	/// </summary>
	public BattleFlow get_flow_instance()
	{
		return _flow_instance;
	}

	/// <summary>
	/// 流程可选参数：JSON 关卡把整份 `level.json` 交出来，标准流程按需读；
	/// 普通脚本关返回空字典（流程编排写在自己的 `run_flow()` 里）。
	/// </summary>
	public virtual GodotDictionary get_flow_options()
	{
		return new GodotDictionary();
	}

	/// <summary>
	/// 本周目实际波数（原版 `Board::PickZombieWaves()` 的二周目分支）
	/// </summary>
	public int get_wave_count(int round_index = 1)
	{
		return convert_wave_count(wave_count, round_index);
	}

	/// <summary>
	/// 纸条关（每大关第 9 关）：胜利淡出时补的那口 `SOUND_LIGHTFILL` 不播
	/// </summary>
	public bool is_note_level()
	{
		return adventure_level > 0 && BattleLevels.is_one_of(adventure_level, BattleLevels.NOTE_LEVEL_ID_SET);
	}

	/// <summary>
	/// 掉钱的稀薄度：小小大僵尸关只有 1/4 的僵尸掉钱，其余关每只都掷
	/// </summary>
	public int coin_drop_divisor()
	{
		return is_little_trouble ? 4 : 1;
	}

	/// <summary>
	/// 坚不可摧摆阵：铲掉本阶植物时，卡面价之外原版那截补贴
	/// （`Board.cpp:4815` 的植物分支）。默认 0，补贴表住在本模式的关卡类里
	/// </summary>
	public virtual int shovel_refund_bonus(StringName _plant_id)
	{
		return 0;
	}

	/// <summary>
	/// 重开确认框的 [标题, 正文]（原版按模式换文案：生存 / 益智 / 冒险 / 其余挑战）
	/// </summary>
	public string[] restart_confirm_texts()
	{
		if (is_survival)
			return new[] { "重新开始生存挑战？", "你想要再次从头\n进行这次生存挑战么？" };
		if (is_pot_mode || is_izombie)
			return new[] { "重新开始？", "你想要再次从头\n进行这个益智游戏么？" };
		if (adventure_level > 0)
			return new[] { "重新开始本关？", "你想要再次从头\n进行这一关卡么？" };
		return new[] { "重新开始挑战？", "你想要再次从头\n进行这次挑战么？" };
	}

	/// <summary>
	/// 走「直接弹结算框」那条路的失败正文：坚不可摧带守住的旗数，其余是水族馆那句
	/// </summary>
	public string simple_lose_message(int flags_completed = 0)
	{
		if (is_last_stand)
			return $"僵尸吃掉了你的脑子……\n你守住了 {flags_completed} 面旗帜。";
		return ZombiquariumConst.ADVICE_DEATH;
	}

	/// <summary>
	/// 浓雾左沿列（原版 `Board::LeftFogColumn()`）：
	///   空袭 6（本作未做）、**不是冒险模式（挑战 / 生存 / 迷你游戏）一律 5**、
	///   冒险 31 关（4-1）6、32~36 关（4-2~4-6）5、37~40 关（4-7~4-10）4；非迷雾关不参与
	/// </summary>
	public int fog_left_column()
	{
		if (adventure_level <= 0)
			return 5;
		if (adventure_level <= 31)
			return 6;
		if (adventure_level <= 36)
			return 5;
		return 4;
	}

	/// <summary>
	/// 把「首周目波数」换算成某一周目的实际波数
	///
	/// 两条不加波（原版 `Board::PickZombieWaves()` 的写法顺序就是依据）：
	///   · 迷你 boss（`IsMiniBossLevel()`）；
	///   · 锤僵尸（`IsWhackAZombieLevel()`）：波数在 `mNumWaves = 8` 那一支就写死了。
	/// </summary>
	public int convert_wave_count(int base_waves, int round_index = 1)
	{
		var waves = Mathf.Max(base_waves, 1);
		if (round_index > 1 && !is_mini_boss && !is_whack_a_zombie)
			waves = waves < SECOND_ROUND_MIN_WAVES ? SECOND_ROUND_MIN_WAVES : waves + SECOND_ROUND_EXTRA_WAVES;
		return waves;
	}

	/// <summary>
	/// 首波延迟（秒）；1-2 这类特殊关在子类覆写
	/// </summary>
	public virtual float get_first_wave_delay(int _round_index = 1)
	{
		return first_wave_delay;
	}

	/// <summary>
	/// 本关是否配了进关镜头 x（NAN = 没配，走相机的进门停靠点）
	/// </summary>
	public bool has_camera_init_x()
	{
		return !float.IsNaN(camera_init_x);
	}

	#region 卡槽（出战卡组）

	/// <summary>
	/// 这一趟进关弹不弹选卡界面（原版 `Board::ChooseSeedsOnCurrentLevel()`）
	/// </summary>
	public bool uses_seed_chooser()
	{
		if (!can_choose_cards)
			return false;
		return !is_first_time_early_level();
	}

	/// <summary>
	/// 是否是「首周目 1-1~1-7」这类由关卡直接设定卡槽的关
	/// </summary>
	public bool is_first_time_early_level()
	{
		if (!BattleLevels.is_one_of(adventure_level, BattleLevels.FIXED_BANK_LEVEL_IDS))
			return false;
		return AdventureProgress.get_round() <= 1;
	}

	/// <summary>
	/// 本关已经解锁的植物数（原版 `LawnApp::GetSeedsAvailable()` 的口径）
	/// </summary>
	public int get_unlocked_plant_count()
	{
		return PlayerProfile.plant_count_for_level(adventure_level, CardRegistry.get_data_count());
	}

	/// <summary>
	/// 本关实际的卡槽格数：写了 `card_slot_count` 就照它，否则读当前存档
	/// </summary>
	public int get_card_slot_count()
	{
		if (card_slot_count > 0)
			return Mathf.Clamp(card_slot_count, 1, PlayerProfile.MAX_CARD_SLOT_NUM);
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
			return PlayerProfile.BASE_CARD_SLOT_NUM;
		return profile.get_card_slot_num();
	}

	/// <summary>
	/// 本关的卡槽卡组（**不经过选卡界面**时的卡组）
	/// </summary>
	public virtual Godot.Collections.Array<CardDef> get_starting_cards(ModRegistries registries)
	{
		var cards = new Godot.Collections.Array<CardDef>();
		if (starting_cards.Count > 0)
		{
			foreach (var card_id in starting_cards)
			{
				var card = CardRegistry.find(registries, card_id);
				if (card == null)
				{
					Log.Error(string.Format("BattleLevel({0})：卡组里的 {1} 没有登记，已跳过",
						level_id.ToString(), card_id.ToString()));
					continue;
				}
				cards.Add(card);
			}
			return cards;
		}
		return CardRegistry.get_available(registries, get_unlocked_plant_count(), get_card_slot_count());
	}

	/// <summary>
	/// 传送带卡池（按 `conveyor_cards` 解析；空时退回 `starting_cards`）
	/// </summary>
	public Godot.Collections.Array<CardDef> get_conveyor_cards(ModRegistries registries)
	{
		var source = conveyor_cards.Count > 0 ? conveyor_cards : starting_cards;
		var cards = new Godot.Collections.Array<CardDef>();
		foreach (var card_id in source)
		{
			var card = CardRegistry.find(registries, card_id);
			if (card == null)
			{
				Log.Error(string.Format("BattleLevel({0})：传送带卡池里的 {1} 没有登记，已跳过",
					level_id.ToString(), card_id.ToString()));
				continue;
			}
			cards.Add(card);
		}
		return cards;
	}

	/// <summary>
	/// 传送带开局已有的卡（解析失败的那几张跳过）
	/// </summary>
	public Godot.Collections.Array<CardDef> get_conveyor_initial_cards(ModRegistries registries)
	{
		var cards = new Godot.Collections.Array<CardDef>();
		foreach (var card_id in conveyor_initial_cards)
		{
			var card = CardRegistry.find(registries, card_id);
			if (card == null)
			{
				Log.Error(string.Format("BattleLevel({0})：传送带初始卡 {1} 没有登记，已跳过",
					level_id.ToString(), card_id.ToString()));
				continue;
			}
			cards.Add(card);
		}
		return cards;
	}

	/// <summary>
	/// 选卡界面的候选池：固定卡组 = `starting_cards`，否则 = 全部已解锁普通植物 + 商店买过的紫卡
	/// </summary>
	public Godot.Collections.Array<CardDef> get_chooser_cards(ModRegistries registries)
	{
		if (starting_cards.Count > 0)
			return get_starting_cards(registries);
		var cards = CardRegistry.get_available(registries, get_unlocked_plant_count(), CardRegistry.get_data_count());
		var profile = UserManager.Instance.get_current_profile();
		if (profile != null)
		{
			foreach (var plant_id in profile.upgrade_plants)
			{
				var card = CardRegistry.find(registries, new StringName(plant_id.AsString()));
				if (card != null && card.is_upgrade() && !cards.Contains(card))
					cards.Add(card);
			}
		}
		return cards;
	}

	/// <summary>
	/// 选卡候选分页：每页 `{title: String, cards: Array[CardDef]}`，第一页 = `get_chooser_cards()`
	/// </summary>
	public virtual Godot.Collections.Array<GodotDictionary> get_chooser_pages(ModRegistries registries)
	{
		var cards = get_chooser_cards(registries);
		if (cards.Count == 0)
			return new Godot.Collections.Array<GodotDictionary>();
		return new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "title", "植物" }, { "cards", cards } },
		};
	}

	/// <summary>
	/// 打开选卡界面时预先放进卡槽的卡：只有固定卡组关卡会预填
	/// </summary>
	public virtual Godot.Collections.Array<CardDef> get_preselected_cards(ModRegistries registries)
	{
		var cards = new Godot.Collections.Array<CardDef>();
		if (starting_cards.Count == 0)
			return cards;
		return get_starting_cards(registries);
	}

	/// <summary>
	/// 这一趟选卡要锁住前几格（0 = 不锁）
	///
	/// **至少留一格给玩家选**：`min(3, 槽位 - 1, 候选数 - 1)`。
	/// </summary>
	public int get_locked_card_count(int slot_count, int candidate_count)
	{
		if (adventure_level <= 0 || !can_choose_cards || starting_cards.Count > 0)
			return 0;
		if (AdventureProgress.get_round() <= 1)
			return 0;
		var most = Mathf.Min(Mathf.Min(SECOND_ROUND_LOCKED_SEEDS, slot_count - 1), candidate_count - 1);
		return Mathf.Max(most, 0);
	}

	/// <summary>
	/// 戴夫代挑的卡（随机的 `count` 张；只从本关候选里挑，见 `_can_dave_pick`）
	/// </summary>
	public Godot.Collections.Array<CardDef> pick_locked_cards(ModRegistries registries, Godot.Collections.Array<CardDef> candidates, int count)
	{
		var locked = new Godot.Collections.Array<CardDef>();
		if (count <= 0)
			return locked;
		var scene = BattleScenes.find(registries, scene_id);
		var pool = new Godot.Collections.Array<CardDef>();
		foreach (var card in candidates)
		{
			if (_can_dave_pick(card, scene))
				pool.Add(card);
		}
		while (locked.Count < count && pool.Count > 0)
		{
			var index = (int)GD.RandRange(0, pool.Count - 1);
			locked.Add(pool[index]);
			pool.RemoveAt(index);
		}
		if (locked.Count < count)
		{
			Log.Warn(string.Format("BattleLevel({0})：可锁的卡只有 {1} 张，少于要锁的 {2} 张",
				level_id.ToString(), locked.Count, count));
		}
		return locked;
	}

	/// <summary>
	/// 这张卡能不能被戴夫锁进前几槽（原版 `CrazyDavePickSeeds()` 的过滤）
	/// </summary>
	public bool _can_dave_pick(CardDef card, BattleSceneSetting scene)
	{
		if (card == null || card.plant_def == null)
			return false;
		if (card.is_zombie() || card.is_upgrade() || card.bowling_only || card.garden_only)
			return false;
		var def = card.plant_def;
		var night = scene != null && scene.is_night();
		var pool = scene != null && scene.is_pool_stage();
		var roof = scene != null && scene.is_roof_stage();
		if (def.is_aquatic() && !pool)
			return false;
		if (def.is_mushroom() && !night)
			return false;
		if (def.id == "pvz:flower_pot" && !roof)
			return false;
		if (def.id == "pvz:coffee_bean" && !night)
			return false;
		if (def.id == "pvz:grave_buster" && grave_stones.Count == 0)
			return false;
		if (def.id == "pvz:blover" && !allowed_zombies.Contains("pvz:balloon"))
			return false;
		if (def.id == "pvz:umbrella_leaf"
			&& !(allowed_zombies.Contains("pvz:bungee") || allowed_zombies.Contains("pvz:catapult")))
			return false;
		if (def.id == "pvz:torchwood" && roof)
			return false;
		return true;
	}

	#endregion

	#region 出怪（本关允许的种类）

	/// <summary>
	/// 本关允许出哪些僵尸：`allowed_zombies` 优先；没填时按「登记顺序 + `starting_level &lt;= 本关` + 权重 &gt; 0」兜底
	/// </summary>
	public virtual Godot.Collections.Array<StringName> get_allowed_zombies(ModRegistries registries)
	{
		var ids = new Godot.Collections.Array<StringName>();
		if (allowed_zombies.Count > 0)
		{
			foreach (var zombie_id in allowed_zombies)
			{
				if (ZombieRegistry.find(registries, zombie_id) == null)
				{
					Log.Error(string.Format("BattleLevel({0})：允许出怪列表里的 {1} 没有登记，已跳过",
						level_id.ToString(), zombie_id.ToString()));
					continue;
				}
				ids.Add(zombie_id);
			}
			return ids;
		}
		foreach (var zombie_id in ZombieRegistry.get_registered_ids(registries))
		{
			var def = ZombieRegistry.find(registries, zombie_id);
			if (def == null || def.starting_level <= 0 || def.pick_weight <= 0)
				continue;
			if (def.starting_level > Mathf.Max(adventure_level, 1))
				continue;
			ids.Add(zombie_id);
		}
		return ids;
	}

	/// <summary>
	/// 生存模式第 [param _stage] 阶（0 起）的允许出怪表；非生存关 = 整关一张表
	/// </summary>
	public virtual Godot.Collections.Array<StringName> get_survival_allowed_zombies(ModRegistries registries, int _stage)
	{
		return get_allowed_zombies(registries);
	}

	/// <summary>
	/// 这一波这一行能不能出怪（原版 `Board::PickRowForNewZombie()` 的关卡分支）
	///
	/// 目前只有隐形战争用：`theWave <= 3`（0 起前四波）第 6 行不出怪。
	/// 默认不限制；`ZombieSpawner._row_allows()` 也拿它挡钉耙拉客。
	/// </summary>
	public virtual bool is_spawn_lane_blocked(int _lane, int _wave)
	{
		return false;
	}

	/// <summary>
	/// 整关出怪表预生成时对某一波的加工（默认原样返回）：一关专属的「固定客串」挂这里
	/// </summary>
	public virtual Godot.Collections.Array<StringName> decorate_wave(Godot.Collections.Array<StringName> wave_ids, int _wave, int _total, int _round_index)
	{
		return wave_ids;
	}

	/// <summary>
	/// 本波僵尸怎么进场：默认整波从场地右沿走进来（`ZombieSpawner.spawn_wave()`）
	/// </summary>
	public virtual Godot.Collections.Array<Zombie> spawn_wave_zombies(ZombieSpawner spawner, Godot.Collections.Array<StringName> zombie_ids, int wave, bool is_flag)
	{
		return spawner.spawn_wave(zombie_ids, wave, is_flag);
	}

	#endregion

	#region 关卡流程（run_flow + 一步一个事件）

	/// <summary>
	/// 本关流程 —— **顺序结构的协程**，由 `BattleTimelineRunner` 注入宿主后 await。
	///
	/// **每一关都必须自己声明**（基类不再提供默认串）。正常冒险关照抄这七步：
	///
	///   bind_host(host);
	///   await preview_zombie();
	///   await choose_card();
	///   await init_lawn_mover();
	///   await ready_set_plant();
	///   await start_battle();
	///   await gain();
	///
	/// 取消（退出关卡 / 切场景）由 `_run_event()` 统一挡住，逐句不用再判。
	/// </summary>
	public virtual Task run_flow(Node _host)
	{
		Log.Error(string.Format("BattleLevel({0})：没有声明 run_flow()，本关流程整段跳过", level_id.ToString()));
		return Task.CompletedTask;
	}

	/// <summary>
	/// 注入流程宿主：单步方法靠它拿场景 / 面板 / 结算口
	/// </summary>
	public void bind_host(Node host)
	{
		_host = host;
	}

	/// <summary>
	/// 预览僵尸（原版开场预览：摆出怪表 + 停 1.5 秒 + 镜头右移 2 秒 + 停一下再看下一步）
	/// </summary>
	public async Task preview_zombie(Godot.Collections.Array<StringName> zombie_ids = null)
	{
		var battle_event = new BattleEventShowZombie();
		battle_event.zombie_ids = zombie_ids ?? new Godot.Collections.Array<StringName>();
		battle_event.hold_seconds = uses_seed_chooser() ? 0.5f : 1.0f;
		await _run_event(battle_event, "展示僵尸");
	}

	/// <summary>
	/// `preview_zombie()` 的旧名（早期关卡脚本与文档里写作 `show_zombie()`）
	/// </summary>
	public async Task show_zombie(Godot.Collections.Array<StringName> zombie_ids = null)
	{
		await preview_zombie(zombie_ids);
	}

	/// <summary>
	/// 选卡：弹原版 `SeedChooserScreen` 让玩家挑卡组，确认后写回卡槽
	/// </summary>
	public async Task choose_card()
	{
		await _run_event(new BattleEventChooseCard(), "选卡");
	}

	/// <summary>
	/// 设置卡槽：不弹选卡界面，按关卡卡组（或 [param cards] 显式指定）填好卡槽并让它落下
	/// </summary>
	public async Task set_seed_bank(Godot.Collections.Array<StringName> cards = null)
	{
		var battle_event = new BattleEventSetSeedBank();
		battle_event.cards = cards ?? new Godot.Collections.Array<StringName>();
		await _run_event(battle_event, "设置卡槽");
	}

	/// <summary>
	/// 开战：战斗段交给 `battle_flow` 表里的流程实现（阶段 / 波次 / 倒计时）
	/// </summary>
	public async Task start_battle(int wave_count = -1, Godot.Collections.Array<StringName> allowed_zombies = null, string complete_loot = "")
	{
		_battle_loot = !string.IsNullOrEmpty(complete_loot) ? complete_loot : this.complete_loot;
		var battle_event = new BattleEventStartBattle();
		battle_event.wave_count = wave_count;
		battle_event.allowed_zombies = allowed_zombies ?? new Godot.Collections.Array<StringName>();
		await _run_event(battle_event, "开战");
	}

	/// <summary>
	/// 结算：先掉本关战利品、等玩家点开，再收尾（见 `BattleEventGain` / `模块/战利品.md`）
	/// </summary>
	public async Task gain(string loot = "")
	{
		var battle_event = new BattleEventGain();
		battle_event.loot = !string.IsNullOrEmpty(loot) ? loot : _battle_loot;
		await _run_event(battle_event, "结算");
	}

	/// <summary>
	/// 纯等待（关卡演出 / 教程用）
	/// </summary>
	public async Task wait_seconds(float seconds = 1.0f)
	{
		var battle_event = new BattleEventWait();
		battle_event.wait_time = seconds;
		await _run_event(battle_event, string.Format("等待 {0} 秒", seconds));
	}

	#region 演出 / 教程快捷工具（与 Dream `LevelScriptBase` 同口径，全是一句一个事件）

	/// <summary>
	/// 相机归位（展示僵尸之后）
	/// </summary>
	public async Task camera_back()
	{
		await _run_event(new BattleEventCameraBack(), "相机归位");
	}

	/// <summary>
	/// 套上本关的地图变体（前四关首周目：未铺草皮底图 + 能种的行 + 草皮层）
	/// </summary>
	public async Task set_playable_rows(Godot.Collections.Array<int> rows)
	{
		var battle_event = new BattleEventSetPlayableRows();
		battle_event.rows = rows;
		await _run_event(battle_event, "设置可玩行");
	}

	/// <summary>
	/// 换成本关的底图（原版首周目 1-1~1-4 共用 `IMAGE_BACKGROUND1UNSODDED`）
	/// </summary>
	public async Task set_background(string path)
	{
		var battle_event = new BattleEventSetBackground();
		battle_event.path = path;
		await _run_event(battle_event, "设置底图");
	}

	/// <summary>
	/// 搭本关的草皮层（固定层满宽、揭示层宽 0 等 `roll_sod()` 起播），铺满时长固定 2 秒
	/// </summary>
	public async Task set_sod_layers(Godot.Collections.Array<GodotDictionary> layers, Godot.Collections.Array<GodotDictionary> rolls = null)
	{
		var battle_event = new BattleEventSetSodLayers();
		battle_event.layers = layers;
		battle_event.rolls = rolls ?? new Godot.Collections.Array<GodotDictionary>();
		await _run_event(battle_event, "设置草皮层");
	}

	/// <summary>
	/// 铺草皮（原版首周目 1-1：镜头归位后才起卷，2 秒铺完）
	/// </summary>
	public async Task roll_sod()
	{
		await _run_event(new BattleEventRollSod(), "铺草皮");
	}

	/// <summary>
	/// 立本关的墓碑（原版 `CutScene` 的 `TimeGraveStoneStart` 那一拍；
	/// 2-5 例外：由戴夫最后一句的 `on_talk_event` 触发）
	/// </summary>
	public async Task spawn_graves()
	{
		var battle_event = new BattleEventSpawnGraves();
		battle_event.graves = grave_stones;
		await _run_event(battle_event, "设置墓碑");
	}

	/// <summary>
	/// 场上现在有没有墓碑（宿主转 `manager.get_graves()`；没有宿主时按没有处理）
	/// </summary>
	public bool has_graves()
	{
		if (_host == null || !GodotObject.IsInstanceValid(_host))
			return false;
		return _host.HasMethod("has_graves") && _host.Call("has_graves").AsBool();
	}

	/// <summary>
	/// 让小推车从屏幕外滚进来（不等到位，流程继续往下走）
	/// </summary>
	public async Task init_lawn_mover()
	{
		await _run_event(new BattleEventInitLawnMover(), "初始化小推车");
	}

	/// <summary>
	/// 放开玩家操作（能种 / 收阳光，但还没开战）
	/// </summary>
	public async Task allow_operation(bool show_seed_bank = true)
	{
		var battle_event = new BattleEventAllowOperation();
		battle_event.show_seed_bank = show_seed_bank;
		await _run_event(battle_event, "允许操作");
	}

	/// <summary>
	/// 进关就把铲子画出来（卡槽不落下、玩家还不能动手）
	/// </summary>
	public async Task reveal_shovel()
	{
		await _run_event(new BattleEventRevealShovel(), "显示铲子");
	}

	/// <summary>
	/// 卡槽 / 传送带整条从屏幕上方落下（原版 0.25 秒）
	/// </summary>
	public async Task show_seed_bank()
	{
		await _run_event(new BattleEventShowSeedBank(), "卡槽落下");
	}

	/// <summary>
	/// 装配 / 重配传送带卡槽：卡池 + 权重 + 开局已有的卡
	/// </summary>
	public async Task setup_conveyor(Godot.Collections.Array<StringName> cards = null, Godot.Collections.Array<GodotDictionary> weights = null, Godot.Collections.Array<StringName> initial_cards = null, float initial_delay = -1.0f)
	{
		var battle_event = new BattleEventSetupConveyor();
		battle_event.cards = cards ?? new Godot.Collections.Array<StringName>();
		battle_event.weights = weights ?? new Godot.Collections.Array<GodotDictionary>();
		battle_event.initial_cards = initial_cards ?? new Godot.Collections.Array<StringName>();
		battle_event.initial_delay = initial_delay;
		await _run_event(battle_event, "装配传送带");
	}

	/// <summary>
	/// 传送带开始滚动（卡片滑到卡位 + 定时补新卡）
	/// </summary>
	public async Task start_conveyor()
	{
		await _run_event(new BattleEventStartConveyor(), "传送带开始滚动");
	}

	/// <summary>
	/// 起本关的暴雨夜（4-10）
	/// </summary>
	public async Task start_storm_weather()
	{
		await _run_event(new BattleEventStartStorm(), "起暴雨夜");
	}

	/// <summary>
	/// 本关播不播「准备…安放…植物」（原版 `CutScene::StartLevelIntro()` 的 `mReadySetPlantTime &gt; 0`）
	/// </summary>
	public virtual bool can_play_ready_set_plant()
	{
		return can_choose_cards;
	}

	/// <summary>
	/// 「准备…安放…植物」红字（重打已通关的关时用）
	/// </summary>
	public async Task ready_set_plant()
	{
		await _run_event(new BattleEventReadySetPlant(), "准备安放植物");
	}

	/// <summary>
	/// 屏幕底部提示条；空串 = 收起
	/// </summary>
	public async Task hint(string text = "")
	{
		var battle_event = new BattleEventHint();
		battle_event.text = text;
		await _run_event(battle_event, "提示：" + text);
	}

	/// <summary>
	/// 收起屏幕底部的提示条（`hint("")` 的同义写法）
	/// </summary>
	public async Task hide_hint()
	{
		await hint("");
	}

	/// <summary>
	/// 底部**小**提示条（原版 `MESSAGE_STYLE_HINT_FAST`：贴底、5 秒自己收起、不占流程）
	/// </summary>
	public void fast_hint(string text)
	{
		if (_host == null || !GodotObject.IsInstanceValid(_host))
			return;
		if (_host.HasMethod("show_tutorial_hint_fast"))
			_host.Call("show_tutorial_hint_fast", text);
	}

	/// <summary>
	/// 关卡戴夫对话：播完一段台词（逐句点击 / 空格推进）才继续流程
	///
	/// [param grab_exit] 收尾改「被蹦极僵尸拎走」（原版 5-10 首通的 `anim_grab` + 蹦极音效）
	/// </summary>
	public async Task dave_dialog(GodotArray lines, bool grab_exit = false)
	{
		var battle_event = new BattleEventDaveDialog();
		battle_event.lines = lines;
		battle_event.grab_exit = grab_exit;
		await _run_event(battle_event, "戴夫对话");
	}

	/// <summary>
	/// 戴夫推销卡槽扩充（原版 `CutScene` 1501~1570 那段）
	/// </summary>
	public async Task dave_sell_card_slot()
	{
		if (!can_sell_card_slot())
			return;
		var battle_event = new BattleEventDaveSell();
		battle_event.money_hint_level = BattleLevels.is_one_of(adventure_level, DAVE_SELL_HINT_LEVEL_IDS);
		await _run_event(battle_event, "戴夫推销卡槽");
	}

	/// <summary>
	/// 本关开场要不要弹戴夫推销（不代表一定报价：钱不够时只有 2-2 会念一句提示）
	/// </summary>
	public bool can_sell_card_slot()
	{
		if (!can_choose_cards)
			return false;
		if (!BattleLevels.is_one_of(adventure_level, DAVE_SELL_LEVEL_IDS))
			return false;
		// 原版 `IsFirstTimeAdventureMode()`：只有首周目才推销
		if (AdventureProgress.get_round() > 1)
			return false;
		var profile = UserManager.Instance.get_current_profile();
		if (profile == null)
			return false;
		// 商店（3-4 通关后）接手卖剩下的卡槽（原版只在 12~24 关推销）
		if (profile.is_shop_unlocked_by_progress())
			return false;
		if (profile.card_slot_declines >= PlayerProfile.MAX_CARD_SLOT_DECLINES)
			return false;
		switch (profile.card_slot_upgrades)
		{
			case 0:
				return true;
			case 1:
				return BattleLevels.is_one_of(adventure_level, DAVE_SELL_SECOND_LEVEL_IDS);
			default:
				return false;
		}
	}

	/// <summary>
	/// 显示 / 隐藏坚果保龄球红线（幂等）
	/// </summary>
	public async Task bowling_stripe(bool visible = true)
	{
		var battle_event = new BattleEventBowlingStripe();
		battle_event.visible = visible;
		await _run_event(battle_event, "保龄球红线");
	}

	/// <summary>
	/// 砸罐子：先把第 [param index] 批罐子摆上（原版进关就摆第一批）
	/// </summary>
	public async Task spawn_pots(int index = 0, GodotArray batches = null)
	{
		var battle_event = new BattleEventPotBattle();
		battle_event.spawn_index = index;
		battle_event.batches = batches != null && batches.Count > 0 ? batches : ToVariantArray(pot_batches);
		await _run_event(battle_event, "摆罐子");
	}

	/// <summary>
	/// 砸罐子：开打 → 每批等到「罐空 + 无活僵尸」→ 批间清场 / 台词 / 下一批 → 判胜
	/// </summary>
	public async Task pot_battle(GodotArray batches = null, GodotArray dialogs = null)
	{
		var battle_event = new BattleEventPotBattle();
		battle_event.batches = batches != null && batches.Count > 0 ? batches : ToVariantArray(pot_batches);
		battle_event.dialogs = dialogs != null && dialogs.Count > 0 ? dialogs : pot_batch_dialogs;
		battle_event.endless = is_pot_endless;
		await _run_event(battle_event, "砸罐子");
	}

	/// <summary>
	/// 砸罐子第 [param stage] 轮（0 起）的罐子配置；没配到返回空字典
	/// </summary>
	public virtual GodotDictionary get_pot_stage(int stage)
	{
		if (stage < 0 || stage >= pot_batches.Count)
			return new GodotDictionary();
		return pot_batches[stage];
	}

	/// <summary>
	/// 砸罐子无尽：一轮清完（罐空 + 场上无活僵尸）后调，[param _round] 是刚打完的轮数（1 起）
	/// </summary>
	public virtual void on_pot_round_cleared(int _round)
	{
	}

	/// <summary>
	/// 我是僵尸：摆植物 / 放 5 颗脑子 → 开打 → 吃光判胜；无尽关每轮吃完清场重摆
	/// </summary>
	public async Task izombie_battle()
	{
		var battle_event = new BattleEventIZombieBattle();
		battle_event.endless = is_izombie_endless;
		await _run_event(battle_event, "我是僵尸");
	}

	/// <summary>
	/// 我是僵尸第 [param stage] 轮（0 起）的植物摆位
	/// </summary>
	public virtual Godot.Collections.Array<GodotDictionary> get_izombie_layout(int stage = 0)
	{
		if (is_izombie_endless)
			return _endless_izombie_layout(stage);
		return izombie_layout;
	}

	/// <summary>
	/// 无尽我是僵尸的按轮植物盘（原版 `Challenge::IZombieInitLevel()` 的 `mLevel == 50` 分支）
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> _endless_izombie_layout(int stage)
	{
		var plants = new Godot.Collections.Array<StringName>
		{
			"pvz:peashooter", "pvz:snow_pea", "pvz:repeater",
			"pvz:kernel_pult", "pvz:spikeweed", "pvz:split_pea", "pvz:threepeater",
		};
		var count = Mathf.Min(20, 12 + stage * 2);
		var layout = new Godot.Collections.Array<GodotDictionary>();
		for (int index = 0; index < count; index++)
		{
			layout.Add(new GodotDictionary
			{
				{ "plant", plants[(stage + index) % plants.Count] },
				{ "count", 1 },
			});
		}
		return layout;
	}

	/// <summary>
	/// 我是僵尸无尽：一轮吃完（5 颗脑子）后调，[param _round] 是刚打完的轮数（1 起）
	/// </summary>
	public virtual void on_izombie_round_cleared(int _round)
	{
	}

	/// <summary>
	/// 箭头指向卡槽里的某张植物卡
	/// </summary>
	public async Task arrow_card(StringName plant_id)
	{
		var battle_event = new BattleEventArrow();
		battle_event.target = BattleEventArrow.Target.CARD;
		battle_event.plant_id = plant_id;
		await _run_event(battle_event, "箭头指向种子包");
	}

	/// <summary>
	/// 箭头指向场上的阳光
	/// </summary>
	public async Task arrow_sun()
	{
		var battle_event = new BattleEventArrow();
		battle_event.target = BattleEventArrow.Target.SUN;
		await _run_event(battle_event, "箭头指向阳光");
	}

	/// <summary>
	/// 箭头指向卡槽右边的铲子（1-5 铲子教学第一步）
	/// </summary>
	public async Task arrow_shovel()
	{
		var battle_event = new BattleEventArrow();
		battle_event.target = BattleEventArrow.Target.SHOVEL;
		await _run_event(battle_event, "箭头指向铲子");
	}

	/// <summary>
	/// 收起箭头
	/// </summary>
	public async Task hide_arrow()
	{
		await _run_event(new BattleEventArrow(), "收起箭头");
	}

	/// <summary>
	/// 箭头指向一块**能种下 plant_id 的草地**（plant_id 空 = 随便一块空草地）
	/// </summary>
	public async Task arrow_lawn(StringName plant_id = default)
	{
		var battle_event = new BattleEventArrow();
		battle_event.target = BattleEventArrow.Target.LAWN;
		battle_event.plant_id = plant_id;
		await _run_event(battle_event, "箭头指向草地");
	}

	/// <summary>
	/// 箭头指向草坪上第一株还活着的植物（对齐 Dream `arrow_plant()`）
	/// </summary>
	public async Task arrow_plant()
	{
		var battle_event = new BattleEventArrow();
		battle_event.target = BattleEventArrow.Target.PLANT;
		await _run_event(battle_event, "箭头指向草坪上的植物");
	}

	/// <summary>
	/// 教程专属：草皮闪烁（原版「点草地种下种子」那一步整条草皮一明一暗）
	/// </summary>
	public async Task sod_flash(bool active = true)
	{
		var battle_event = new BattleEventSodFlash();
		battle_event.active = active;
		await _run_event(battle_event, "草皮闪烁");
	}

	/// <summary>
	/// 教程专属：单独掉一颗阳光
	/// </summary>
	public async Task spawn_sun(Vector2 position = default, int value = 25)
	{
		var battle_event = new BattleEventSpawnSun();
		battle_event.position = position == default ? new Vector2(360.0f, 210.0f) : position;
		battle_event.value = value;
		await _run_event(battle_event, "生成一颗阳光");
	}

	/// <summary>
	/// 等玩家捡起一张卡（plant_id 空 = 任意）
	/// </summary>
	public async Task wait_take_card(StringName plant_id = default, float timeout = 0.0f)
	{
		await _wait_action(BattleEventWaitAction.Kind.TAKE_CARD, 1, plant_id, 0, timeout, "等待玩家捡起卡片");
	}

	/// <summary>
	/// 等草坪上出现 count 株植物
	/// </summary>
	public async Task wait_plant(int count = 1, StringName plant_id = default)
	{
		await _wait_action(BattleEventWaitAction.Kind.PLANT, count, plant_id, 0, 0.0f, "等待玩家种下植物");
	}

	/// <summary>
	/// 限时等玩家种下 count 株：时限内种下返回 true，到点没动手返回 false
	/// </summary>
	public async Task<bool> wait_plant_timeout(int count = 1, StringName plant_id = default, float timeout = 4.0f)
	{
		var battle_event = _make_action(BattleEventWaitAction.Kind.PLANT, count, plant_id, 0, timeout);
		await _run_event(battle_event, "限时等待玩家种下植物");
		return battle_event.is_done;
	}

	/// <summary>
	/// 等玩家收走一颗阳光
	/// </summary>
	public async Task wait_collect_sun()
	{
		await _wait_action(BattleEventWaitAction.Kind.COLLECT_SUN, 1, default, 0, 0.0f, "等待玩家收集阳光");
	}

	/// <summary>
	/// 等阳光攒到 sun_value
	/// </summary>
	public async Task wait_sun_enough(int sun_value = 100)
	{
		await _wait_action(BattleEventWaitAction.Kind.SUN_ENOUGH, 0, default, sun_value, 0.0f, "等待阳光足够");
	}

	/// <summary>
	/// 等玩家拿起铲子（1-5 铲子教学）
	/// </summary>
	public async Task wait_take_shovel()
	{
		await _wait_action(BattleEventWaitAction.Kind.TAKE_SHOVEL, 1, default, 0, 0.0f, "等待玩家拿起铲子");
	}

	/// <summary>
	/// 等玩家铲掉 count 株植物（1-5 铲子教学）
	/// </summary>
	public async Task wait_dig_plant(int count = 1)
	{
		await _wait_action(BattleEventWaitAction.Kind.DIG_PLANT, count, default, 0, 0.0f, "等待玩家铲掉植物");
	}

	/// <summary>
	/// 等草坪上一株植物都不剩（1-5 铲子教学收尾）
	/// </summary>
	public async Task wait_dig_all()
	{
		await _wait_action(BattleEventWaitAction.Kind.DIG_ALL, 1, default, 0, 0.0f, "等待玩家铲光草坪");
	}

	/// <summary>
	/// 等场上出现第一只僵尸（超时也放行；对齐 Dream `wait_zombie_appear()`）
	/// </summary>
	public async Task wait_zombie_appear(float timeout = 30.0f)
	{
		await _wait_action(BattleEventWaitAction.Kind.ZOMBIE_APPEAR, 1, default, 0, timeout, "等待第一只僵尸出现");
	}

	/// <summary>
	/// 流程中途直接摆植物（原版 `Board::NewPlant()`）：不花阳光、不经过卡槽
	/// </summary>
	public async Task system_plant(StringName plant_id, Godot.Collections.Array<Vector2I> cells)
	{
		var battle_event = new BattleEventSpawnPlant();
		battle_event.plant_id = plant_id;
		battle_event.cells = cells;
		await _run_event(battle_event, "摆放植物");
	}

	/// <summary>
	/// 屋顶开局预铺花盆（原版 `Board::plant_flower_pot_columns()`）：从第 1 列起整列铺
	/// </summary>
	public async Task plant_flower_pot_columns(int columns = 4, int rows = 5)
	{
		var cells = new Godot.Collections.Array<Vector2I>();
		for (int col = 0; col < columns; col++)
		{
			for (int lane = 0; lane < rows; lane++)
				cells.Add(new Vector2I(col, lane));
		}
		await system_plant("pvz:flower_pot", cells);
	}

	public BattleEventWaitAction _make_action(BattleEventWaitAction.Kind kind, int count, StringName plant_id, int sun_value, float timeout)
	{
		var battle_event = new BattleEventWaitAction();
		battle_event.kind = kind;
		battle_event.count = count;
		battle_event.plant_id = plant_id;
		battle_event.sun_value = sun_value;
		battle_event.timeout = timeout;
		return battle_event;
	}

	public async Task _wait_action(BattleEventWaitAction.Kind kind, int count, StringName plant_id, int sun_value, float timeout, string note)
	{
		await _run_event(_make_action(kind, count, plant_id, sun_value, timeout), note);
	}

	/// <summary>
	/// 本关在当前周目是否已经通关过（教程 / 一次性演出只播一次）
	/// </summary>
	public bool is_cleared()
	{
		if (_host == null || !GodotObject.IsInstanceValid(_host))
			return false;
		if (_host.HasMethod("is_level_cleared"))
			return _host.Call("is_level_cleared").AsBool();
		return false;
	}

	/// <summary>
	/// 冒险**另一关**有没有通关过（对齐 Dream `is_level_success(level_save_key)`）
	/// </summary>
	public bool is_adventure_level_cleared(int level_number, int round_index = 1)
	{
		if (level_number <= 0)
			return false;
		var dir = UserManager.Instance.get_current_user_dir();
		if (string.IsNullOrEmpty(dir))
			return false;
		return AdventureSave.load_from_dir(dir).is_cleared(level_number, Mathf.Max(round_index, 1));
	}

	#endregion

	#endregion

	#region 一关专属的胜负 / 格子限种（观星这类关卡挂在这里，跨关复用的别抄进各关）

	/// <summary>
	/// 本关是否用「关卡自己的判胜条件」替代「最后一波清完就赢」
	/// </summary>
	public virtual bool has_custom_victory()
	{
		return false;
	}

	/// <summary>
	/// 关卡自定义判胜条件现在达没达成（只有 `has_custom_victory()` 为 true 时会被问）
	/// </summary>
	public virtual bool is_custom_victory_met()
	{
		return false;
	}

	/// <summary>
	/// 波次全打完、僵尸也清光了，但自定义判胜条件还没达成时，判负还是照常判胜
	/// </summary>
	public virtual bool loses_when_waves_cleared()
	{
		return false;
	}

	/// <summary>
	/// 输了以后播不播原版「僵尸吃掉了你的脑子」过场。
	/// 水族馆这类「不是僵尸进屋」的关返回 false，宿主只弹失败结算框。
	/// </summary>
	public virtual bool uses_zombies_won_cutscene()
	{
		return true;
	}

	/// <summary>
	/// 格子级的种植限制：返回非空 = 这一格不能种这张卡，串就是拒因；默认什么都不挡
	/// </summary>
	public virtual string get_cell_plant_reject_reason(PlantDef _def, int _lane, int _col)
	{
		return "";
	}

	/// <summary>
	/// 僵尸卡落点的限放（只有 `can_place_zombie_cards` 的关会被问）
	/// </summary>
	public string get_zombie_card_reject_reason(ZombieDef _def, int _lane, int _col)
	{
		return "";
	}

	/// <summary>
	/// 右下进度条是否改由关卡自己给比例（负数 = 照流程的波次进度）
	/// </summary>
	public virtual float get_progress_ratio_override()
	{
		return -1.0f;
	}

	/// <summary>
	/// 这一关画不画波次进度条（原版 `Board::HasProgressMeter()`）：
	/// 连续挑战（`IsContinuousChallenge()`：观星 / 拉霸…）原版整条不画，右下角只留关卡名。
	/// 默认画；关掉的关由 `configure_flow()` 灌进 `BattleFlow.meter_enabled`。
	/// </summary>
	public virtual bool has_progress_meter()
	{
		return true;
	}

	/// <summary>
	/// 进度条上要不要画旗帜（拉霸这类「连续挑战」原版 `ProgressMeterHasFlags()` 返回 false）
	/// </summary>
	public virtual bool progress_meter_shows_flags()
	{
		return true;
	}

	/// <summary>
	/// 进度条上的文字（原版 `Board::DrawProgressMeter()` 里 `%d/%d &lt;名目&gt;` 那几支）：
	/// 僵尸迷阵「配对/75」、拉霸「阳光/2000 太阳」、水族馆「阳光/1000 太阳」、我是僵尸「脑子/5」。
	///
	/// 空串 = 这条不写字，走「画旗 + 小僵尸头」那一路。**有文字就不画小僵尸头**：
	/// 原版这几支画完文字直接 `return`，见 `BattleHud.set_meter_text()`。
	/// </summary>
	public virtual string get_progress_meter_text()
	{
		return "";
	}

	#endregion

	/// <summary>
	/// 跑一个流程事件：填备注后 await 它的 run()
	///
	/// 宿主没了 / 流程已取消就直接放弃这段流程：流程协程可能挂在某个等待上时玩家退出了关卡，
	/// 醒来后再访问宿主就是已释放对象。取消判定收在这一个口子上，关卡脚本逐句不用再判。
	/// </summary>
	public async Task _run_event(BattleTimelineEvent battle_event, string note)
	{
		battle_event.note = note;
		if (!battle_event.is_enabled)
			return;
		if (_is_cancelled())
			return;
		await battle_event.run(_host);
	}

	/// <summary>
	/// 流程是否已被宿主取消（退出关卡 / 切场景）
	/// </summary>
	public bool _is_cancelled()
	{
		if (_host == null || !GodotObject.IsInstanceValid(_host))
			return true;
		if (_host.HasMethod("is_flow_cancelled"))
			return _host.Call("is_flow_cancelled").AsBool();
		return false;
	}

	/// <summary>
	/// 把本关参数套进一份流程实例（宿主进关时调；场景实例由宿主从注册表取）
	///
	/// [param base_wave_override] &gt; 0 时用流程里 `start_battle(wave_count)` 显式传的首周目波数，
	/// 仍走 `convert_wave_count()` 换算本周目；不传就用字段 `wave_count`。
	/// </summary>
	public virtual void configure_flow(BattleFlow flow, BattleSceneSetting scene, int round_index = 1, int base_wave_override = -1)
	{
		if (flow == null)
		{
			Log.Error(string.Format("BattleLevel({0})：configure_flow 收到空流程", level_id.ToString()));
			return;
		}
		_flow_instance = flow;
		var base_waves = base_wave_override > 0 ? base_wave_override : wave_count;
		flow.setup(scene, adventure_level, round_index, convert_wave_count(base_waves, round_index), get_first_wave_delay(round_index));
		flow.use_flag_wave_gap = flag_wave_gap;
		// 排山倒海：原版开局就把 `mCurrentWave` 推到 9，流程这边从第 10 波起发
		flow.start_wave = Mathf.Max(start_wave, 1);
		// 各模式自己的流程口径：模式基类覆写这一处，基类不再认任何模式
		configure_mode_flow(flow);
		// 关卡自定义判胜（观星：轮廓点种满就赢，不等最后一波）：接上就每帧问一次
		if (has_custom_victory())
		{
			flow.victory_provider = Callable.From(is_custom_victory_met);
			flow.lose_on_waves_cleared = loses_when_waves_cleared();
		}
		// 进度条整条不画的关（观星：原版 `HasProgressMeter()` 对连续挑战直接 false）
		flow.meter_enabled = has_progress_meter();
	}

	#region 流程钩子（子类按需覆写；默认什么都不做）

	/// <summary>
	/// 本模式的流程口径（波次开关 / 间隔 / 连续挑战…）：
	/// 由各模式基类覆写（`ScaryPotterLevel` / `IzombieLevel` / `WhackLevel` …），
	/// 基类 `BattleLevel` 不认任何模式，加新模式只动模式自己的类。
	/// </summary>
	protected virtual void configure_mode_flow(BattleFlow _flow)
	{
	}

	/// <summary>
	/// 生存 / 坚不可摧共用的流程口径：每阶 10 / 20 波、旗间不结算（`BattleFlowSurvival`）
	/// </summary>
	protected void configure_survival_flow(BattleFlow flow)
	{
		if (flow is BattleFlowSurvival survival_flow)
			survival_flow.configure_survival(this);
	}

	/// <summary>
	/// 流程开始（入场）时
	/// </summary>
	public virtual void on_flow_started(BattleFlow _flow)
	{
	}

	/// <summary>
	/// 发一波僵尸时
	/// </summary>
	public virtual void on_wave_started(BattleFlow _flow, int _wave, bool _is_flag)
	{
	}

	/// <summary>
	/// 本关胜利
	/// </summary>
	public virtual void on_level_won(BattleFlow _flow)
	{
	}

	/// <summary>
	/// 本关失败
	/// </summary>
	public virtual void on_level_lost(BattleFlow _flow)
	{
	}

	/// <summary>
	/// 传送带抽卡权重钩子：每抽一张调一次，返回这张卡本次的权重（0 = 本次不抽它）
	/// </summary>
	public virtual int conveyor_weight_for(StringName _card_id, int weight, SeedBank _bank, Node _battlefield)
	{
		return weight;
	}

	#endregion

	/// <summary>
	/// 数据是否可用（登记后由 `BattleLevels.create()` 校验）
	/// </summary>
	public bool is_valid()
	{
		return adventure_level >= 0
			&& !string.IsNullOrEmpty(display_name)
			&& scene_id != ""
			&& wave_count > 0
			&& flow_id != "";
	}

	/// <summary>
	/// 把整数数组转成 `GodotArray`（宿主 `set_playable_rows()` 收的是 Variant 容器）
	/// </summary>
	public static GodotArray ToVariantArray(Godot.Collections.Array<int> source)
	{
		var out_array = new GodotArray();
		if (source == null)
			return out_array;
		foreach (var item in source)
			out_array.Add(item);
		return out_array;
	}

	/// <summary>
	/// 把字典数组转成 `GodotArray`（草皮层 / 墓碑 / 罐子批次都走这一份）
	/// </summary>
	public static GodotArray ToVariantArray(Godot.Collections.Array<GodotDictionary> source)
	{
		var out_array = new GodotArray();
		if (source == null)
			return out_array;
		foreach (var item in source)
			out_array.Add(item);
		return out_array;
	}

	/// <summary>
	/// 把 `GodotArray`（Variant 容器）转回字典数组（`pot_batches` / `pot_batch_dialogs` 与事件互转时用）
	/// </summary>
	public static Godot.Collections.Array<GodotDictionary> ToDictionaryArray(GodotArray source)
	{
		var out_array = new Godot.Collections.Array<GodotDictionary>();
		if (source == null)
			return out_array;
		foreach (var item in source)
		{
			if (item.VariantType == Variant.Type.Dictionary)
				out_array.Add(item.AsGodotDictionary());
		}
		return out_array;
	}
}
