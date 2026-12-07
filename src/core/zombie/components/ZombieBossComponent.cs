using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵王博士（原版 `ZombieType::ZOMBIE_BOSS` / `Zombie::UpdateBoss()`）的行为组件。
///
/// 只做行为：入场 → 待机 → 召唤 / 踩踏 / 蹦极 / 砸车 / 低头吐球 → 三阶段 → 死亡演出。
/// 身体仍是一只普通 [Zombie]（血量 / 受击 / 动画 / 渲染层级都在宿主），本组件不复制血量。
///
/// 与原版对齐的口径：
///   · 站位固定在 `(0, 0)`（活动框 `(700, 80, 90, 430)` 直接写在 `Zombie.get_zombie_rect()`）；
///   · 只在低头三相位（`HEAD_IDLE_BEFORE` / `HEAD_SPIT` / `HEAD_IDLE_AFTER`）吃伤害，
///     且血量封在 1，最后一下要等下一次低头才炸（`Zombie::EffectedByDamage()` / `mBodyHealth == 1`）；
///   · 机甲破损阈值 20000 / 10000（50% / 25%），换阶段立刻蹦极 / 砸车，**踩踏要等砸车落地才解锁**
///     （`BossRVLanding()` 的 `mBossStompCounter = 4000`）；
///   · 四个节拍器全按原版 tick 折算（100 tick = 1 秒）：召唤 4.5~5.5 / 3.5~4.5 / 1.5~2.5 秒按阶段变，
///     低头 40~50 秒，蹦极 40~50 秒，踩踏 55~65 秒；冰封期间四个计数器都停（`UpdateBoss()` 的
///     `mIceTrapCounter == 0` 分支）；
///   · 召唤：前 35 秒普通、35~80 秒路障、80~125 秒铁桶，之后从 `gBossZombieList` 随机
///     （第 1 行不投巨人）；落点 `x = 600`；
///   · 踩踏：只砸「第 5 列以后还有植物」的相邻两行；
///   · 蹦极：三只一组吊到第 1~3 列（每只按列挑格），任一只开始上升就收（`BossAreBungeesDone()`）；
///   · 砸车：相邻两行 × 三列；
///   · 吐球：随机一行，火 / 冰各半，球从 `x = 455` 往左碾，出屏消失。
///
/// 演出（与 `Zombie.cpp` 一一对应，细节见 `docs/模块/关卡5-10.md` §4）：
///   · 驾驶员：`BossSetup()` 的 `AttachReanim(REANIM_BOSS_DRIVER, Boss_head2, 28, -84)` + 缩放 1.2，
///     动作 idle / drive / laugh / death / flag → flag_loop 全按原版 rate 走；
///   · 机甲破损：`EffectedByDamage()` 跨过 4/5、1/2 阈值当帧换 damage1 / damage2 贴图；
///   · 音效 / 抖屏：踩踏与砸车的液压 / thump / `RVthrow`、入场两下 thump、抬头两下 thump、
///     入场 0.24·0.79 抖屏、几个接触点各一次 `ShakeBoard(1, 4)`；
///   · 死亡：`BossStartDeath()` 大爆炸 + 收头 → `PlayDeathAnim()` 本体（8 发小爆炸、
///     0.93 抖屏、0.99 驾驶员举旗 → flag_loop）；
///   · 未接：机甲二阶段的 `ApplyBossSmokeParticles()` 冒烟（pak 里只有 `ZamboniSmoke.xml`，
///     参数没翻译过来），以及分层渲染（`当前不做`）。
///
/// 移植自 `src/core/zombie/components/zombie_boss_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBossComponent : Node
{
	/// <summary>
	/// 阶段
	/// </summary>
	public enum Phase
	{
		ENTER,
		IDLE,
		SPAWN,
		STOMP,
		BUNGEE_ENTER,
		BUNGEE_WAIT,
		BUNGEE_LEAVE,
		RV,
		HEAD_ENTER,
		HEAD_IDLE_BEFORE,
		HEAD_SPIT,
		HEAD_IDLE_AFTER,
		HEAD_LEAVE,
		DEAD,
		DEAD_HEAD,
		DEAD_BODY,
	}

	/// <summary>
	/// 动画前缀（`Zombie_boss_` + 这一段）
	/// </summary>
	public const string ANIM_PREFIX = "Zombie_boss_";

	/// <summary>
	/// 召唤间隔（秒 = 原版 tick / 100）：`BossSpawnAttack()` 按阶段写 `mSummonCounter`
	/// </summary>
	public const float SUMMON_STAGE0_MIN = 4.5f;

	public const float SUMMON_STAGE0_MAX = 5.5f;

	public const float SUMMON_STAGE1_MIN = 3.5f;

	public const float SUMMON_STAGE1_MAX = 4.5f;

	public const float SUMMON_STAGE2_MIN = 1.5f;

	public const float SUMMON_STAGE2_MAX = 2.5f;

	/// <summary>
	/// 刚登场 / 砸车落地时的召唤计时（原版 `mSummonCounter = 500`）
	/// </summary>
	public const float SUMMON_FIRST = 5.0f;

	/// <summary>
	/// 低头间隔（原版 `BossHeadAttack()` 的 `mBossHeadCounter = 4000~5000`）
	/// </summary>
	public const float HEAD_MIN = 40.0f;

	public const float HEAD_MAX = 50.0f;

	/// <summary>
	/// 蹦极间隔（原版 `mBossBungeeCounter = 4000~5000`）
	/// </summary>
	public const float BUNGEE_MIN = 40.0f;

	public const float BUNGEE_MAX = 50.0f;

	/// <summary>
	/// 踩踏间隔（原版 `mBossStompCounter = 5500~6500`）
	/// </summary>
	public const float STOMP_MIN = 55.0f;

	public const float STOMP_MAX = 65.0f;

	/// <summary>
	/// 砸车落地后才解锁踩踏（原版 `BossRVLanding()`：`mBossStompCounter = 4000`）
	/// </summary>
	public const float STOMP_UNLOCK = 4.0f;

	/// <summary>
	/// 二阶段砸车落地后强制蹦极（原版 `mBossBungeeCounter = 6500`）
	/// </summary>
	public const float BUNGEE_AFTER_RV = 6.5f;

	/// <summary>
	/// 低头两个待机时长（原版 500 / 300 tick）
	/// </summary>
	public const float HEAD_IDLE_BEFORE_SECONDS = 5.0f;

	public const float HEAD_IDLE_AFTER_SECONDS = 3.0f;

	/// <summary>
	/// 召唤落点（原版 `mPosX = 600`）
	/// </summary>
	public const float SPAWN_X = 600.0f;

	/// <summary>
	/// 三阶段血量阈值（原版 `GetBodyDamageIndex()`：`mBodyHealth &lt; 4/5` → 1、`&lt; 1/2` → 2）
	/// </summary>
	public const float STAGE_ONE_FRACTION = (4.0f / 5.0f);

	public const float STAGE_TWO_FRACTION = (1.0f / 2.0f);

	/// <summary>
	/// 死亡时头收回的播放倍率（原版 rate 24，素材 12 fps）
	/// </summary>
	public const float DEATH_HEAD_SPEED = 2.0f;

	/// <summary>
	/// 死亡本体（`Zombie_boss_death`）的播放倍率（原版 rate 18，素材 12 fps）
	/// </summary>
	public const float DEATH_BODY_SPEED = 1.5f;

	/// <summary>
	/// 蹦极等最多等多久（三只都回来 / 被打死；正常约 8 秒）
	/// </summary>
	public const float BUNGEE_WAIT_MAX = 10.0f;

	/// <summary>
	/// 僵王层级：原版 `RENDER_LAYER_TOP`（压在植物 / 僵尸之上）。
	/// Godot 的 `z_index` 上限 4096，而胜利白场 4095 / 奖杯 4094 要用得上，所以取 4000
	/// </summary>
	public const int TOP_Z_INDEX = 4000;

	/// <summary>
	/// 待机动画的播放倍率（原版 `BossPlayIdle()` 的 rate 6，素材 12 fps）
	/// </summary>
	public const float IDLE_SPEED = 0.5f;

	/// <summary>
	/// 驾驶员 reanim（原版 `REANIM_BOSS_DRIVER`）：挂在 `Boss_head2` 上，
	/// `AttachReanim(..., 28, -84)` + `mOffset.m00/m11 = 1.2`，基准帧 = 第 0 帧
	/// </summary>
	public const string DRIVER_SCENE = "res://assets/reanim/zombies/zombie_boss_driver/Zombie_boss_driver.tscn";

	public static readonly StringName DRIVER_TRACK = "Boss_head2";

	public static readonly Vector2 DRIVER_OFFSET = new Vector2(28.0f, -84.0f);

	public const float DRIVER_SCALE = 1.2f;

	/// <summary>
	/// 驾驶员各动作的倍率（原版 rate / 素材 12 fps）
	/// </summary>
	public const float DRIVER_IDLE_SPEED = (18.0f / 12.0f);

	public const float DRIVER_DRIVE_SPEED = (36.0f / 12.0f);

	public const float DRIVER_REACT_SPEED = (18.0f / 12.0f);

	public const float DRIVER_FLAG_SPEED = (30.0f / 12.0f);

	public const float DRIVER_FLAG_LOOP_SPEED = (17.0f / 12.0f);

	/// <summary>
	/// 机甲破损贴图（原版 `EffectedByDamage()` 的 `SetImageOverride`）：阶段 1 / 2 各一套
	/// </summary>
	public static readonly GodotDictionary DAMAGE_TRACKS_STAGE_1 = new GodotDictionary
	{
		{ (Variant)"Boss_head", (Variant)"res://pak/reanim/Zombie_boss_head_damage1.png" },
		{ (Variant)"Boss_jaw", (Variant)"res://pak/reanim/Zombie_boss_jaw_damage1.png" },
		{ (Variant)"Boss_outerarm_hand", (Variant)"res://pak/reanim/Zombie_boss_outerarm_hand_damage1.png" },
		{ (Variant)"Boss_outerarm_thumb2", (Variant)"res://pak/reanim/Zombie_boss_outerarm_thumb_damage1.png" },
		{ (Variant)"Boss_innerleg_foot", (Variant)"res://pak/reanim/Zombie_boss_foot_damage1.png" },
	};

	public static readonly GodotDictionary DAMAGE_TRACKS_STAGE_2 = new GodotDictionary
	{
		{ (Variant)"Boss_head", (Variant)"res://pak/reanim/Zombie_boss_head_damage2.png" },
		{ (Variant)"Boss_jaw", (Variant)"res://pak/reanim/Zombie_boss_jaw_damage2.png" },
		{ (Variant)"Boss_outerarm_hand", (Variant)"res://pak/reanim/Zombie_boss_outerarm_hand_damage2.png" },
		{ (Variant)"Boss_outerarm_thumb2", (Variant)"res://pak/reanim/Zombie_boss_outerarm_thumb_damage2.png" },
		{ (Variant)"Boss_outerleg_foot", (Variant)"res://pak/reanim/Zombie_boss_foot_damage2.png" },
	};

	/// <summary>
	/// 吐冰球时眼 / 嘴发光换蓝（原版 `BossHeadAttack()` 对 `Boss_eyeglow_red` / `Boss_mouthglow_red` 的覆盖）
	/// </summary>
	public const string EYEGLOW_BLUE = "res://pak/reanim/Zombie_boss_eyeglow_blue.png";

	public const string MOUTHGLOW_BLUE = "res://pak/reanim/Zombie_boss_mouthglow_blue.png";

	/// <summary>
	/// 火球要还原的那层（`mreanim` 里这两条 track 的默认图，也就是 `SetImageOverride(..., nullptr)` 之后的样子）
	/// </summary>
	public const string EYEGLOW_RED = "res://pak/reanim/Zombie_boss_eyeglow_red.png";

	public const string MOUTHGLOW_RED = "res://pak/reanim/Zombie_boss_mouthglow_red.png";

	/// <summary>
	/// 音效（原版 foley id → pak 文件）
	/// </summary>
	public const string SOUND_HYDRAULIC = "res://pak/sounds/hydraulic.ogg";

	public const string SOUND_HYDRAULIC_SHORT = "res://pak/sounds/hydraulic_short.ogg";

	public const string SOUND_THUMP = "res://pak/sounds/gargantuar_thump.ogg";

	public const string SOUND_RV_THROW = "res://pak/sounds/RVthrow.ogg";

	/// <summary>
	/// 死亡动画里 13 发小爆炸的归一化触发点（原版 `PlayDeathAnim()` 的 `ShouldTriggerTimedEvent`）
	/// </summary>
	public static readonly Godot.Collections.Array<float> DEATH_BLAST_POINTS = new Godot.Collections.Array<float>
	{
		0.1f,
		0.12f,
		0.15f,
		0.19f,
		0.2f,
		0.26f,
		0.3f,
		0.4f,
		0.42f,
		0.5f,
		0.58f,
		0.61f,
		0.71f,
	};

	/// <summary>
	/// 死亡收尾（原版 0.93 抖屏 + thump，0.99 驾驶员举旗）
	/// </summary>
	public const float DEATH_FINALE_POINT = 0.93f;

	public const float DEATH_FLAG_POINT = 0.99f;

	/// <summary>
	/// 抬头两个 thump 点（原版 `PHASE_BOSS_HEAD_LEAVE` 的 0.48 / 0.8）
	/// </summary>
	public static readonly Godot.Collections.Array<float> HEAD_LEAVE_THUMPS = new Godot.Collections.Array<float> { 0.48f, 0.8f };

	/// <summary>
	/// 低头液压声（原版 `PHASE_BOSS_HEAD_ENTER` 的 0.55）
	/// </summary>
	public const float HEAD_ENTER_HYDRAULIC_POINT = 0.55f;

	private Zombie _zombie = null;

	private ZombieAnimator _animator = null;

	private GodotDictionary _services = new GodotDictionary {  };

	private Godot.Collections.Array<StringName> _pool = new Godot.Collections.Array<StringName> {  };

	private Phase _phase = Phase.ENTER;

	private float _phase_time = 0.0f;

	private float _phase_length = 0.0f;

	private float _idle_length = 0.0f;

	private float _age = 0.0f;

	private bool _vulnerable = false;

	private bool _dead = false;

	private float _summon_left = SUMMON_FIRST;

	private float _head_left = HEAD_MAX;

	private float _bungee_left = -1.0f;

	private float _stomp_left = -1.0f;

	private int _stage = 0;

	private int _applied_stage = 0;

	private int _target_row = 0;

	private int _target_col = 0;

	private bool _done = false;

	private float _bungee_wait = 0.0f;

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 驾驶员动画器（原版 `mSpecialHeadReanimID`）
	/// </summary>
	private ReanimAnimator _driver = null;

	/// <summary>
	/// 已经换上的破损档（0 = 完好，1 / 2 = 两套伤损贴图）
	/// </summary>
	private int _look_stage = 0;

	/// <summary>
	/// 本轮低头是否已经播过液压声
	/// </summary>
	private bool _hydraulic_done = false;

	/// <summary>
	/// 本轮抬头已经播过几个 thump（原版 0.48 / 0.8 两个点）
	/// </summary>
	private int _thump_done = 0;

	/// <summary>
	/// 死亡动画里已经放过几发小爆炸
	/// </summary>
	private int _blast_done = 0;

	/// <summary>
	/// 死亡收尾那一下是否已经做过（0.93 抖屏 / 0.99 举旗）
	/// </summary>
	private bool _finale_done = false;

	private bool _flag_done = false;

	/// <summary>
	/// 眼 / 嘴发光被换蓝前的原贴图（`{track: Texture2D}`，吐火球时写回去）
	/// </summary>
	private GodotDictionary _glow_backup = new GodotDictionary {  };

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:192");
	}

	/// <summary>
	/// 注入战斗服务与僵王投放表（由 `BattleManager.spawn_boss()` 在入树前调）
	///
	/// 服务键：`has_plants(row_a,row_b,col_a,col_b) -&gt; bool`、`squish_plants(同理)`、
	/// `spawn_zombie(id,row,x)`、`spawn_bungee(col)`、`spawn_ball(is_fire,row)`、
	/// `kill_all()`、`boss_defeated()`。缺哪个就跳过那条，不抛错。
	/// </summary>
	public void configure(GodotDictionary services, Godot.Collections.Array<StringName> pool)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:202");
	}

	/// <summary>
	/// 入树后由 `Zombie._ready()` 调：关掉走路 / 啃食，播入场
	/// </summary>
	public void begin()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:212");
	}

	/// <summary>
	/// 挂驾驶员：原版 `BossSetup()` 把 `REANIM_BOSS_DRIVER` 挂到 `Boss_head2` 的 track 上
	/// （偏移 28,-84、缩放 1.2、基准帧 = 第 0 帧），之后所有驾驶员动作都由它自己的播放器走
	/// </summary>
	public void _install_driver()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:235");
	}

	/// <summary>
	/// 驾驶员动作（动画名是 `Zombie_boss_driver_&lt;名&gt;`）
	/// </summary>
	public void _play_driver(StringName anim, bool loop, float speed)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:248");
	}

	/// <summary>
	/// 这一发能不能打到僵王（`EffectedByDamage()`）：只有低头三相位
	/// </summary>
	public bool is_vulnerable()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:255");
	}

	/// <summary>
	/// 受伤结算：非窗口期全免；血量封在 1（最后一下留给下一次低头）
	/// </summary>
	public int modify_damage(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:260");
	}

	public bool is_defeated()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:269");
	}

	public int get_phase()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:273");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:277");
	}

	public void _tick_timers(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:382");
	}

	/// <summary>
	/// 三个阶段随血量推进（原版 `GetBodyDamageIndex()`）；只记状态，换阶段动作在待机里发
	/// </summary>
	public void _refresh_stage()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:397");
	}

	public void _start_idle()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:408");
	}

	/// <summary>
	/// 原版 `UpdateBoss()` 的 IDLE 分支：血只剩 1 → 直接死；阶段变化 → 蹦极 / 砸车；
	/// 然后按「踩踏 → 低头 → 蹦极（1/4 砸车）→ 召唤」的优先级挑下一招
	/// </summary>
	public void _choose_attack()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:418");
	}

	public void _start_spawn()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:450");
	}

	public void _spawn_contact()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:459");
	}

	public int _find_stomp_row()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:476");
	}

	public void _start_stomp()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:486");
	}

	/// <summary>
	/// 原版 `PHASE_BOSS_STOMPING`：第 0~1 行 0.5、第 2~3 行 0.55 才落地
	/// </summary>
	public float _stomp_trigger()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:500");
	}

	public void _stomp_contact()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:504");
	}

	public void _start_bungee()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:511");
	}

	public void _bungee_spawn()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:519");
	}

	/// <summary>
	/// 原版 `BossAreBungeesDone()`：任一只进入上升相位就收，否则等三只全都不在了
	/// </summary>
	public bool _bungees_done()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:525");
	}

	/// <summary>
	/// 原版 `BossRVAttack()`：起点也重置蹦极计时（`mBossBungeeCounter = 4000~5000`）
	/// </summary>
	public void _start_rv()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:540");
	}

	/// <summary>
	/// 原版 `BossRVLanding()`：压两行 × 三列、召唤重置 5 秒、解锁踩踏（只在还没解锁时）、
	/// 二阶段强制 6.5 秒后蹦极
	/// </summary>
	public void _rv_landing()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:553");
	}

	public void _start_head_attack()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:565");
	}

	public void _start_head_idle_before()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:575");
	}

	public void _start_spit()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:583");
	}

	public void _spawn_ball()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:596");
	}

	public void _start_head_idle_after()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:603");
	}

	/// <summary>
	/// 原版 `BossStartDeath()`：先烧全场、销毁火球 / 冰球、放那一发大爆炸与音效，再收头（rate 24）。
	/// 收完由 [method _start_dead_body] 接 `PlayDeathAnim()` 的本体死亡（rate 18）。
	/// </summary>
	public void _start_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:613");
	}

	/// <summary>
	/// 头收回完毕：本体死亡动画 + 驾驶员死亡（原版 `PlayDeathAnim()` 对僵王：
	/// `BossDie()` 先判胜、再给驾驶员播 `anim_death`）
	/// </summary>
	public void _start_dead_body()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:631");
	}

	/// <summary>
	/// 死亡动画里的定时事件（原版 `PlayDeathAnim()` 的 `ShouldTriggerTimedEvent`）：
	/// 0.26 / 0.3 / 0.4 / 0.42 / 0.5 / 0.58 / 0.61 / 0.71 各一发小爆炸；0.93 抖屏 + thump；
	/// 0.99 驾驶员举旗；播完就收场
	/// </summary>
	public void _tick_dead_body()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:642");
	}

	/// <summary>
	/// 举旗动画播完切循环（原版 `anim_flag` → `mLoopCount &gt; 0` → `anim_flag_loop`）
	/// </summary>
	public void _death_flag_timeout()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:667");
	}

	/// <summary>
	/// 三阶段破损贴图（原版 `EffectedByDamage()`：跨过阈值那一发就换，不用等下一次待机）
	/// </summary>
	public void _apply_stage_look()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:680");
	}

	/// <summary>
	/// 眼 / 嘴发光：冰球换蓝、火球还原（原版 `BossHeadAttack()` 的 `SetImageOverride`）
	///
	/// 原版火球是 `SetImageOverride(..., nullptr)`；这里先把动画原本那张存一份，
	/// 清覆盖时写回去 —— 否则那两条 track 若不是每帧都有贴图键，会一直停在蓝色。
	/// </summary>
	public void _override_glow(bool fire)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:693");
	}

	/// <summary>
	/// 播一条音效（pak 路径；取不到就跳过，不抛错）
	/// </summary>
	public void _play_sound(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:713");
	}

	/// <summary>
	/// 原版 `BossBungeeLeave()`：被黄油定住的蹦极当场 `DieWithLoot()`（整只消失、照常掉钱）
	/// </summary>
	public void _kill_buttered_bungees()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:720");
	}

	/// <summary>
	/// 召唤间隔按当前阶段抽（原版 `BossSpawnAttack()` 的 450~550 / 350~450 / 150~250 tick）
	/// </summary>
	public float _summon_interval()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:734");
	}

	public void _play(string suffix, bool loop = false, float speed = 1.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:743");
	}

	/// <summary>
	/// `_play` 只认动画名；相位由调用方在同一帧覆盖，这里给 `.5` 之类的中途切换留一个兜底
	/// </summary>
	public Phase _phase_from_anim(string _suffix)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:758");
	}

	public int _pick_row()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:762");
	}

	public Variant _call(string key, GodotArray args)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_boss_component.gd:771");
	}
}
