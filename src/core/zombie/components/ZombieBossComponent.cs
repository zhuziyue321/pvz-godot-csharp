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
///     （`BossRVLanding()` 的 `mBossStompCounter = 4000`）；阈值按血量比例算，60000 血的挑战关同理；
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
public partial class ZombieBossComponent : Node, IZombieChillGate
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
	/// 砸车落地后才解锁踩踏（原版 `BossRVLanding()`：`mBossStompCounter = 4000` tick = 40 秒）
	/// </summary>
	public const float STOMP_UNLOCK = 40.0f;

	/// <summary>
	/// 二阶段砸车落地后强制蹦极（原版 `mBossBungeeCounter = 6500` tick = 65 秒）
	/// </summary>
	public const float BUNGEE_AFTER_RV = 65.0f;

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
	/// 取世界层顶特效档（<see cref="RenderLayers.WORLD_TOP"/>）：离 4096 上限很远，随便叠加不会再越界
	/// </summary>
	public const int TOP_Z_INDEX = RenderLayers.WORLD_TOP;

	/// <summary>
	/// 待机动画的播放倍率（原版 `BossPlayIdle()` 的 rate 6，素材 12 fps）
	/// </summary>
	public const float IDLE_SPEED = 0.5f;

	/// <summary>
	/// 驾驶员 reanim（原版 `REANIM_BOSS_DRIVER`）：挂在 `Boss_head2` 上，
	/// `AttachReanim(..., 28, -84)` + `mOffset.m00/m11 = 1.2`，基准帧 = 第 0 帧
	/// </summary>
	public const string DRIVER_SCENE = "res://assets/reanim/zombies/zombie_boss_driver/Zombie_boss_driver.scn";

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

	private IZombieBossHost _zombie = null;

	/// <summary>
	/// 宿主还活着（`IZombieBossHost` 不是 `GodotObject`，要拿节点本体判）
	/// </summary>
	private bool _host_valid()
	{
		return _zombie is GodotObject node && GodotObject.IsInstanceValid(node);
	}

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

	/// <summary>
	/// 本关是不是冒险模式（原版 `mApp-&gt;IsAdventureMode()`）：决定待机挑招时砸车的概率
	/// （冒险 1/4、挑战 / 迷你游戏 1/2，见 `rv_odds_denominator()`）
	/// </summary>
	private bool _adventure_mode = true;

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

	/// <summary>
	/// 机甲上挂着的冒烟（原版 `mSmokeParticleID`，二阶段起才有；关的时候逐支 `release()`）
	/// </summary>
	private readonly System.Collections.Generic.List<TodParticle> _smoke = new();

	private bool _flag_done = false;

	/// <summary>
	/// 眼 / 嘴发光被换蓝前的原贴图（`{track: Texture2D}`，吐火球时写回去）
	/// </summary>
	private GodotDictionary _glow_backup = new GodotDictionary {  };

	public void setup(IZombieBossHost host)
	{
		_zombie = host;
		_rng = new RandomNumberGenerator();
		_rng.Randomize();
	}

	/// <summary>
	/// 注入战斗服务与僵王投放表（由 `BattleManager.spawn_boss()` 在入树前调）
	///
	/// 服务键：`is_adventure_mode() -&gt; bool`、`has_plants(row_a,row_b,col_a,col_b) -&gt; bool`、
	/// `squish_plants(同理)`、`spawn_zombie(id,row,x)`、`spawn_bungee(col)`、`spawn_ball(is_fire,row)`、
	/// `kill_all()`、`boss_defeated()`。缺哪个就跳过那条，不抛错。
	/// </summary>
	public void configure(GodotDictionary services, Godot.Collections.Array<StringName> pool)
	{
		_services = (GodotDictionary)services.Duplicate();
		// 没有这个服务时按冒险处理（1/4 砸车），与原版缺省模式一致
		_adventure_mode = !_services.TryGetValue("is_adventure_mode", out var adventure_value)
			|| adventure_value.AsCallable().Call().AsBool();
		_pool = new Godot.Collections.Array<StringName>();
		foreach (StringName item in pool)
		{
			_pool.Add(item);
		}
		// 原版构造：`mBossBungeeCounter = mBossStompCounter = -1`（没解锁），召唤 500 tick
		_bungee_left = -1.0f;
		_stomp_left = -1.0f;
		_summon_left = SUMMON_FIRST;
	}

	/// <summary>
	/// 入树后由 `Zombie._ready()` 调：关掉走路 / 啃食，播入场
	/// </summary>
	public void begin()
	{
		if (_zombie == null)
		{
			return;
		}
		_animator = _zombie.get_animator() as ZombieAnimator;
		if (_animator == null)
		{
			Log.Error("僵王：没有 ZombieAnimator，行为组件停摆");
			return;
		}
		_zombie.enter_boss_stun();
		_zombie.set_z_index(TOP_Z_INDEX);
		_play("enter");
		_phase = Phase.ENTER;
		_install_driver();
		_play_driver("idle", true, DRIVER_IDLE_SPEED);
	}

	/// <summary>
	/// 挂驾驶员：原版 `BossSetup()` 把 `REANIM_BOSS_DRIVER` 挂到 `Boss_head2` 的 track 上
	/// （偏移 28,-84、缩放 1.2、基准帧 = 第 0 帧），之后所有驾驶员动作都由它自己的播放器走
	/// </summary>
	public void _install_driver()
	{
		if (_animator == null)
		{
			return;
		}
		var driver = new ReanimAnimator();
		driver.Name = "Driver";
		if (!driver.setup_scene(DRIVER_SCENE, "BossDriver", false))
		{
			driver.Free();
			return;
		}
		_animator.attach_to_track(driver, DRIVER_TRACK, DRIVER_OFFSET, DRIVER_SCALE, false);
		_driver = driver;
	}

	/// <summary>
	/// 驾驶员动作（动画名是 `Zombie_boss_driver_&lt;名&gt;`）
	/// </summary>
	public void _play_driver(StringName anim, bool loop, float speed)
	{
		if (_driver == null)
		{
			return;
		}
		_driver.play($"Zombie_boss_driver_{anim}", loop, speed);
	}

	/// <summary>
	/// 这一发能不能打到僵王（`EffectedByDamage()`）：只有低头三相位
	/// </summary>
	public bool is_vulnerable()
	{
		return _vulnerable && !_dead;
	}

	/// <summary>
	/// 冻 / 减速门槛（`IZombieChillGate`）：僵王只有低头三相位可吃（原版 `CanBeChilled()` 的 BOSS 分支）
	/// </summary>
	public bool can_be_chilled()
	{
		return is_vulnerable();
	}

	public bool can_be_frozen()
	{
		return is_vulnerable();
	}

	/// <summary>
	/// 受伤结算：非窗口期全免；血量封在 1（最后一下留给下一次低头）
	/// </summary>
	public int modify_damage(int amount)
	{
		if (!is_vulnerable() || amount <= 0 || _zombie == null)
		{
			return 0;
		}
		int left = _zombie.get_health();
		if (left <= 1)
		{
			return 0;
		}
		return Mathf.Min(amount, left - 1);
	}

	public bool is_defeated()
	{
		return _dead;
	}

	public int get_phase()
	{
		return (int)_phase;
	}

	public override void _Process(double delta)
	{
		if (!_host_valid())
		{
			return;
		}
		if (!_dead && _zombie.is_dying())
		{
			return;
		}
		float dt = (float)delta;
		_age += dt;
		if (!_dead)
		{
			// 原版 `EffectedByDamage()` 挨完打当场重算破损指数，贴图当帧就换，不等下一次待机
			_refresh_stage();
			if (_phase != Phase.ENTER)
			{
				_tick_timers(dt);
			}
			_apply_stage_look();
		}
		_phase_time += dt;
		switch (_phase)
		{
			case Phase.ENTER:
				// 原版 `PHASE_BOSS_ENTER`：0.24 / 0.79 两下 thump（入场跺两脚）
				if (_thump_done < 2 && _phase_time >= _phase_length * (_thump_done == 0 ? 0.24f : 0.79f))
				{
					_thump_done += 1;
					_play_sound(SOUND_THUMP);
					_call("boss_shake", new GodotArray {  });
				}
				if (_phase_time >= _phase_length)
				{
					_start_idle();
				}
				break;
			case Phase.IDLE:
				if (_phase_time >= _idle_length)
				{
					_choose_attack();
				}
				break;
			case Phase.SPAWN:
				if (!_done && _phase_time >= _phase_length * 0.6f)
				{
					_done = true;
					_spawn_contact();
				}
				if (_phase_time >= _phase_length)
				{
					_start_idle();
				}
				break;
			case Phase.STOMP:
				if (!_done && _phase_time >= _phase_length * _stomp_trigger())
				{
					_done = true;
					_stomp_contact();
				}
				if (_phase_time >= _phase_length)
				{
					_start_idle();
				}
				break;
			case Phase.BUNGEE_ENTER:
				if (!_done && _phase_time >= _phase_length * 0.4f)
				{
					_done = true;
					_bungee_spawn();
				}
				if (_phase_time >= _phase_length)
				{
					_phase = Phase.BUNGEE_WAIT;
					_phase_time = 0.0f;
					_bungee_wait = 0.0f;
				}
				break;
			case Phase.BUNGEE_WAIT:
				_bungee_wait += dt;
				if (_bungee_wait >= BUNGEE_WAIT_MAX || _bungees_done())
				{
					// 原版 `BossBungeeLeave()`：被黄油定住的那几只当场 `DieWithLoot()`
					_kill_buttered_bungees();
					_play("bungee_1_leave", false, 18.0f / 12.0f);
					_phase = Phase.BUNGEE_LEAVE;
				}
				break;
			case Phase.BUNGEE_LEAVE:
				if (_phase_time >= _phase_length)
				{
					_start_idle();
				}
				break;
			case Phase.RV:
				if (!_done && _phase_time >= _phase_length * 0.65f)
				{
					_done = true;
					_rv_landing();
				}
				if (_phase_time >= _phase_length)
				{
					_start_idle();
				}
				break;
			case Phase.HEAD_ENTER:
				// 原版 `PHASE_BOSS_HEAD_ENTER`：0.55 播液压声；2 档在 0.37 重新点一把冒烟
				if (_stage >= 2 && _smoke.Count == 0 && _phase_time >= _phase_length * 0.37f)
				{
					_enable_smoke();
				}
				if (!_hydraulic_done && _phase_time >= _phase_length * HEAD_ENTER_HYDRAULIC_POINT)
				{
					_hydraulic_done = true;
					_play_sound(SOUND_HYDRAULIC);
				}
				if (_phase_time >= _phase_length)
				{
					_start_head_idle_before();
				}
				break;
			case Phase.HEAD_IDLE_BEFORE:
				if (_zombie.get_health() <= 1)
				{
					_start_death();
				}
				else if (_phase_time >= HEAD_IDLE_BEFORE_SECONDS)
				{
					_start_spit();
				}
				break;
			case Phase.HEAD_SPIT:
				if (!_done && _phase_time >= _phase_length * 0.42f)
				{
					_done = true;
					_spawn_ball();
				}
				if (_phase_time >= _phase_length)
				{
					_start_head_idle_after();
				}
				break;
			case Phase.HEAD_IDLE_AFTER:
				if (_zombie.get_health() <= 1)
				{
					_start_death();
				}
				else if (_phase_time >= HEAD_IDLE_AFTER_SECONDS)
				{
					// 原版 `EffectedByDamage()`：头一收就整段免疫（`mZombiePhase` 不在三个低头相位）
					_vulnerable = false;
					_play("head_leave");
					_phase = Phase.HEAD_LEAVE;
					_thump_done = 0;
				}
				break;
			case Phase.HEAD_LEAVE:
				// 原版 `PHASE_BOSS_HEAD_LEAVE`：0.48 / 0.8 各一下 thump + 抖屏
				if (_thump_done < 2 && _phase_time >= _phase_length * HEAD_LEAVE_THUMPS[_thump_done])
				{
					_thump_done += 1;
					_play_sound(SOUND_THUMP);
					_call("boss_shake", new GodotArray {  });
				}
				if (_phase_time >= _phase_length)
				{
					// 原版 `PHASE_BOSS_HEAD_LEAVE` 收尾：`ApplyBossSmokeParticles(false)`
					_disable_smoke();
					_start_idle();
				}
				break;
			case Phase.DEAD_HEAD:
				if (_phase_time >= _phase_length)
				{
					_start_dead_body();
				}
				break;
			case Phase.DEAD_BODY:
				_tick_dead_body();
				break;
			case Phase.DEAD:
				break;
		}
	}

	public void _tick_timers(float delta)
	{
		// 原版 `UpdateBoss()`：`mIceTrapCounter != 0` 时四个计数器全停（被冰川菇冻住就整只停摆）
		if (_zombie.is_frozen())
		{
			return;
		}
		if (_summon_left > 0.0f)
		{
			_summon_left = Mathf.Max(_summon_left - delta, 0.0f);
		}
		if (_head_left > 0.0f)
		{
			_head_left = Mathf.Max(_head_left - delta, 0.0f);
		}
		if (_bungee_left > 0.0f)
		{
			_bungee_left = Mathf.Max(_bungee_left - delta, 0.0f);
		}
		if (_stomp_left > 0.0f)
		{
			_stomp_left = Mathf.Max(_stomp_left - delta, 0.0f);
		}
	}

	/// <summary>
	/// 三个阶段随血量推进（原版 `GetBodyDamageIndex()`）；只记状态，换阶段动作在待机里发
	/// </summary>
	public void _refresh_stage()
	{
		int health = _zombie.get_health();
		int maximum = Mathf.Max(_zombie.get_max_health(), 1);
		int next = 0;
		if (health < maximum * STAGE_TWO_FRACTION)
		{
			next = 2;
		}
		else if (health < maximum * STAGE_ONE_FRACTION)
		{
			next = 1;
		}
		_stage = next;
	}

	public void _start_idle()
	{
		_phase = Phase.IDLE;
		_phase_time = 0.0f;
		_refresh_stage();
		_play("idle", true, IDLE_SPEED);
		_idle_length = _rng.RandfRange(1.0f, 2.0f);
	}

	/// <summary>
	/// 原版 `UpdateBoss()` 的 IDLE 分支：血只剩 1 → 直接死；阶段变化 → 蹦极 / 砸车；
	/// 然后按「踩踏 → 低头 → 蹦极（1/4 砸车）→ 召唤」的优先级挑下一招
	/// </summary>
	public void _choose_attack()
	{
		if (_zombie.get_health() <= 1)
		{
			_start_death();
			return;
		}
		if (_stage != _applied_stage)
		{
			// 原版：破损指数一变，1 阶段立刻放蹦极（`BossBungeeAttack()`）、
			// 2 阶段立刻放砸车（`BossRVAttack()`）。踩踏不在这里解锁，只在砸车落地时开
			_applied_stage = _stage;
			if (_stage >= 2)
			{
				_start_rv();
			}
			else
			{
				_start_bungee();
			}
			return;
		}
		if (_stomp_left == 0.0f && _find_stomp_row() >= 0)
		{
			_start_stomp();
			return;
		}
		if (_head_left == 0.0f)
		{
			_start_head_attack();
			return;
		}
		if (_bungee_left == 0.0f)
		{
			// 原版 `Rand(mApp->IsAdventureMode() ? 4 : 2)`：冒险模式 1/4 砸车，挑战 / 迷你游戏 1/2
			if (_rng.RandiRange(0, rv_odds_denominator(_adventure_mode) - 1) == 0)
			{
				_start_rv();
			}
			else
			{
				_start_bungee();
			}
			return;
		}
		if (_summon_left == 0.0f)
		{
			_start_spawn();
			return;
		}
		_start_idle();
	}

	/// <summary>
	/// 待机挑招时「砸车」那一支的概率分母（原版 `Rand(mApp-&gt;IsAdventureMode() ? 4 : 2)`：
	/// 冒险 1/4、挑战 / 迷你游戏 1/2）；返回 4 / 2，调用方 `RandiRange(0, n - 1) == 0`
	/// </summary>
	public static int rv_odds_denominator(bool adventure_mode)
	{
		return adventure_mode ? 4 : 2;
	}

	public void _start_spawn()
	{
		_target_row = _pick_row();
		_play($"spawn_{_target_row + 1}");
		_phase = Phase.SPAWN;
		_done = false;
		// 原版 `BossSpawnAttack()`：召唤间隔按阶段抽
		_summon_left = _summon_interval();
	}

	public void _spawn_contact()
	{
		StringName zombie_id = "pvz:normal";
		if (_age < 35.0f)
		{
			zombie_id = "pvz:normal";
		}
		else if (_age < 80.0f)
		{
			zombie_id = "pvz:cone";
		}
		else if (_age < 125.0f)
		{
			zombie_id = "pvz:bucket";
		}
		else if (_pool.Count > 0)
		{
			var candidates = new Godot.Collections.Array<StringName>();
			foreach (StringName item in _pool)
			{
				candidates.Add(item);
			}
			if (_target_row == 0)
			{
				candidates.Remove("pvz:gargantuar");
			}
			if (candidates.Count > 0)
			{
				zombie_id = candidates[_rng.RandiRange(0, candidates.Count - 1)];
			}
		}
		_call("spawn_zombie", new GodotArray { (Variant)zombie_id, _target_row, SPAWN_X });
	}

	public int _find_stomp_row()
	{
		var candidates = new Godot.Collections.Array<int>();
		for (int row = 0; row < 4; row++)
		{
			if (_call("has_plants", new GodotArray { row, row + 1, 5, 8 }).AsBool())
			{
				candidates.Add(row);
			}
		}
		if (candidates.Count == 0)
		{
			return -1;
		}
		return candidates[_rng.RandiRange(0, candidates.Count - 1)];
	}

	public void _start_stomp()
	{
		_target_row = _find_stomp_row();
		if (_target_row < 0)
		{
			_start_idle();
			return;
		}
		_play($"stomp_{_target_row + 1}");
		_phase = Phase.STOMP;
		_done = false;
		_stomp_left = _rng.RandfRange(STOMP_MIN, STOMP_MAX);
		// 原版 `BossStompAttack()`：抬脚那一下播 `FOLEY_HYDRAULIC_SHORT`
		_play_sound(SOUND_HYDRAULIC_SHORT);
	}

	/// <summary>
	/// 原版 `PHASE_BOSS_STOMPING`：第 0~1 行 0.5、第 2~3 行 0.55 才落地
	/// </summary>
	public float _stomp_trigger()
	{
		return _target_row >= 2 ? 0.55f : 0.5f;
	}

	public void _stomp_contact()
	{
		_call("squish_plants", new GodotArray { _target_row, _target_row + 1, 5, 8 });
		// 原版 `BossStompContact()`：`FOLEY_THUMP` + `ShakeBoard(1, 4)`
		_play_sound(SOUND_THUMP);
		_call("boss_shake", new GodotArray {  });
	}

	public void _start_bungee()
	{
		_target_col = _rng.RandiRange(0, 2);
		_play("bungee_1_enter");
		_phase = Phase.BUNGEE_ENTER;
		_done = false;
		_bungee_left = _rng.RandfRange(BUNGEE_MIN, BUNGEE_MAX);
	}

	public void _bungee_spawn()
	{
		for (int index = 0; index < 3; index++)
		{
			_call("spawn_bungee", new GodotArray { _target_col + index });
		}
	}

	/// <summary>
	/// 原版 `BossAreBungeesDone()`：任一只进入上升相位就收，否则等三只全都不在了
	/// </summary>
	public bool _bungees_done()
	{
		int alive = 0;
		foreach (Node child in _zombie.get_host_node().GetParent().GetChildren())
		{
			if (child is not Zombie other || !GodotObject.IsInstanceValid(other) || !other.is_alive())
			{
				continue;
			}
			if (other.bungee != null && other.bungee.has_target()
				&& other.bungee.get_phase() != (int)ZombieBungeeComponent.Phase.DONE)
			{
				if (other.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.RAISING)
				{
					return true;
				}
				alive += 1;
			}
		}
		return alive == 0;
	}

	/// <summary>
	/// 原版 `BossRVAttack()`：起点也重置蹦极计时（`mBossBungeeCounter = 4000~5000`）
	/// </summary>
	public void _start_rv()
	{
		_target_row = _rng.RandiRange(0, 3);
		_target_col = _rng.RandiRange(0, 2);
		_bungee_left = _rng.RandfRange(BUNGEE_MIN, BUNGEE_MAX);
		_play("RV_1", false, 16.0f / 12.0f);
		_phase = Phase.RV;
		_done = false;
		// 原版 `BossRVAttack()`：举车那一下播 `FOLEY_HYDRAULIC_SHORT`
		_play_sound(SOUND_HYDRAULIC_SHORT);
	}

	/// <summary>
	/// 原版 `BossRVLanding()`：压两行 × 三列、召唤重置 5 秒、解锁踩踏（只在还没解锁时）、
	/// 二阶段强制 6.5 秒后蹦极
	/// </summary>
	public void _rv_landing()
	{
		_call("squish_plants", new GodotArray { _target_row, _target_row + 1, _target_col, _target_col + 2 });
		_summon_left = SUMMON_FIRST;
		if (_stage >= 1 && _stomp_left < 0.0f)
		{
			_stomp_left = STOMP_UNLOCK;
		}
		if (_stage >= 2)
		{
			_bungee_left = BUNGEE_AFTER_RV;
		}
		// 原版 `BossRVLanding()`：`SOUND_RVTHROW` + `ShakeBoard(1, 2)`
		_play_sound(SOUND_RV_THROW);
		_call("boss_shake", new GodotArray {  });
	}

	public void _start_head_attack()
	{
		_head_left = _rng.RandfRange(HEAD_MIN, HEAD_MAX);
		_vulnerable = false;
		_hydraulic_done = false;
		_play("head_enter");
		_phase = Phase.HEAD_ENTER;
		// 原版 `BossHeadAttack()`：低头时驾驶员进入 `anim_drive`（rate 36）
		_play_driver("drive", true, DRIVER_DRIVE_SPEED);
	}

	public void _start_head_idle_before()
	{
		// 原版头层在冰封 / 减速时 rate 砍半（`UpdateBoss()` 里 `mChilledCounter > 0 → 6.0`）
		_play("head_idle", true, _zombie.is_chilled() ? 0.5f : 1.0f);
		_phase = Phase.HEAD_IDLE_BEFORE;
		_phase_time = 0.0f;
		_vulnerable = true;
	}

	public void _start_spit()
	{
		_target_row = _rng.RandiRange(0, 4);
		bool fire = _rng.RandiRange(0, 1) == 0;
		_play($"head_attack_{_target_row + 1}");
		_phase = Phase.HEAD_SPIT;
		_done = false;
		_vulnerable = true;
		// 火 / 冰只影响球的贴图；原版在 `BossHeadSpit()` 里定下来
		SetMeta("boss_ball_fire", fire);
		// 原版 `BossHeadAttack()`：冰球把眼 / 嘴发光换成蓝色，火球换回默认（红色）那层
		_override_glow(fire);
	}

	public void _spawn_ball()
	{
		bool fire = GetMeta("boss_ball_fire", true).AsBool();
		_call("spawn_ball", new GodotArray { fire, _target_row });
		// 原版 `BossHeadSpitContact()`：吐出来那一下驾驶员 `anim_laugh`
		_play_driver("laugh", true, DRIVER_REACT_SPEED);
	}

	/// <summary>
	/// 冰川菇冻结全场时收掉已经在飞的**火球**（原版 `IceZombies()` 第二圈 `BossDestroyFireball()`）；
	/// 冰球照飞
	/// </summary>
	public void destroy_fire_ball()
	{
		_call("kill_fire_ball", new GodotArray {  });
	}

	public void _start_head_idle_after()
	{
		_play("head_idle", true, _zombie.is_chilled() ? 0.5f : 1.0f);
		_phase = Phase.HEAD_IDLE_AFTER;
		_phase_time = 0.0f;
		// 原版 `PHASE_BOSS_HEAD_ATTACK` 收尾：驾驶员回到 `anim_idle`（rate 18）
		_play_driver("idle", true, DRIVER_IDLE_SPEED);
	}

	/// <summary>
	/// 原版 `BossStartDeath()`：先烧全场、销毁火球 / 冰球、放那一发大爆炸与音效，再收头（rate 24）。
	/// 收完由 [method _start_dead_body] 接 `PlayDeathAnim()` 的本体死亡（rate 18）。
	/// </summary>
	public void _start_death()
	{
		_vulnerable = false;
		_dead = true;
		_disable_smoke();
		_call("kill_all", new GodotArray {  });
		_call("kill_balls", new GodotArray {  });
		// 原版 `BossStartDeath()` 第一件事：`AddTodParticle(700, 150, 400000, BOSS_EXPLOSION)`
		// + `SOUND_BOSSEXPLOSION` + `FOLEY_GARGANTUDEATH`，再收头
		_call("boss_explosion", new GodotArray {  });
		_play("head_leave", false, DEATH_HEAD_SPEED);
		_phase = Phase.DEAD_HEAD;
		_thump_done = 0;
		_blast_done = 0;
		_finale_done = false;
		_flag_done = false;
	}

	/// <summary>
	/// 头收回完毕：本体死亡动画 + 驾驶员死亡（原版 `PlayDeathAnim()` 对僵王：
	/// `BossDie()` 先判胜、再给驾驶员播 `anim_death`）
	/// </summary>
	public void _start_dead_body()
	{
		_call("boss_defeated", new GodotArray {  });
		_play("death", false, DEATH_BODY_SPEED);
		_phase = Phase.DEAD_BODY;
		_play_driver("death", false, DRIVER_REACT_SPEED);
		Log.Info($"僵王：头收回完毕，播放死亡动画 {_phase_length:F2} 秒");
	}

	/// <summary>
	/// 死亡动画里的定时事件（原版 `PlayDeathAnim()` 的 `ShouldTriggerTimedEvent`）：
	/// 0.26 / 0.3 / 0.4 / 0.42 / 0.5 / 0.58 / 0.61 / 0.71 各一发小爆炸；0.93 抖屏 + thump；
	/// 0.99 驾驶员举旗；播完就收场
	/// </summary>
	public void _tick_dead_body()
	{
		float length = Mathf.Max(_phase_length, 0.001f);
		float progress = _phase_time / length;
		while (_blast_done < DEATH_BLAST_POINTS.Count)
		{
			if (progress < DEATH_BLAST_POINTS[_blast_done])
			{
				break;
			}
			_blast_done += 1;
			_call("boss_small_explosion", new GodotArray {  });
		}
		if (!_finale_done && progress >= DEATH_FINALE_POINT)
		{
			_finale_done = true;
			_call("boss_small_explosion", new GodotArray {  });
			_play_sound(SOUND_THUMP);
			_call("boss_shake", new GodotArray {  });
		}
		if (!_flag_done && progress >= DEATH_FLAG_POINT)
		{
			_flag_done = true;
			// 原版 `PlayReanim("anim_flag", PLAY_ONCE_AND_HOLD, 20, 30)`，播完（`mLoopCount > 0`）
			// 立刻切 `anim_flag_loop`（rate 17）
			_play_driver("flag", false, DRIVER_FLAG_SPEED);
			_death_flag_timeout();
		}
		if (_phase_time >= length)
		{
			_phase = Phase.DEAD;
			Log.Info("僵王：死亡动画播完，判胜");
		}
	}

	/// <summary>
	/// 举旗动画播完切循环（原版 `anim_flag` → `mLoopCount &gt; 0` → `anim_flag_loop`）
	/// </summary>
	public void _death_flag_timeout()
	{
		float wait = 0.3f;
		if (_driver != null)
		{
			float length = _driver.get_animation_length("Zombie_boss_driver_flag");
			if (length > 0.0f)
			{
				wait = length / Mathf.Max(DRIVER_FLAG_SPEED, 0.01f);
			}
		}
		SceneTreeTimer timer = GetTree().CreateTimer(wait);
		timer.Timeout += () =>
		{
			if (!GodotObject.IsInstanceValid(this))
			{
				return;
			}
			_play_driver("flag_loop", true, DRIVER_FLAG_LOOP_SPEED);
		};
	}

	/// <summary>
	/// 三阶段破损贴图（原版 `EffectedByDamage()`：跨过阈值那一发就换，不用等下一次待机）
	/// </summary>
	public void _apply_stage_look()
	{
		if (_stage <= _look_stage || _animator == null)
		{
			return;
		}
		_look_stage = _stage;
		GodotDictionary table = _stage >= 2 ? DAMAGE_TRACKS_STAGE_2 : DAMAGE_TRACKS_STAGE_1;
		foreach (Variant key in table.Keys)
		{
			StringName track = key.AsStringName();
			_animator.set_texture_override(track,
				AssetRegistry.get_texture(table[key].AsString()));
		}
		// 原版 `EffectedByDamage()`：跨到 2 档那一发 `ApplyBossSmokeParticles(true)`
		if (_stage >= 2)
		{
			_enable_smoke();
		}
	}

	/// <summary>
	/// 机甲冒烟（原版 `ApplyBossSmokeParticles()`）：挂在 `Boss_head` 的三个排气口上，
	/// 血量见底（&lt; 1/5）再补第三支；重复调用不会叠加
	/// </summary>
	public void _enable_smoke()
	{
		if (_smoke.Count > 0 || _animator == null || _zombie == null || _dead)
		{
			return;
		}
		Node parent = _zombie.get_host_node().GetParent();
		Sprite2D head = _animator.get_sprite("Boss_head");
		if (parent == null || head == null)
		{
			return;
		}
		int count = BossParticles.SMOKE_ATTACHMENTS.Count;
		if (_zombie.get_health() * 5 >= _zombie.get_max_health())
		{
			count = Mathf.Min(2, count);
		}
		for (int index = 0; index < count; index++)
		{
			var data = BossParticles.SMOKE_ATTACHMENTS[index].AsGodotDictionary();
			TodParticle smoke = BossParticles.attach_smoke(parent, head, data["offset"].AsVector2());
			if (smoke != null)
			{
				_smoke.Add(smoke);
			}
		}
		Log.Info($"僵王：二阶段冒烟 x{_smoke.Count}");
	}

	/// <summary>
	/// 关冒烟（原版 `ApplyBossSmokeParticles(false)` / 收头 / 死亡）：发射器停、已出的烟自己淡完
	/// </summary>
	public void _disable_smoke()
	{
		foreach (TodParticle smoke in _smoke)
		{
			if (GodotObject.IsInstanceValid(smoke))
			{
				smoke.release();
			}
		}
		_smoke.Clear();
	}

	public override void _ExitTree()
	{
		_disable_smoke();
	}

	/// <summary>
	/// 眼 / 嘴发光：冰球换蓝、火球还原（原版 `BossHeadAttack()` 的 `SetImageOverride`）
	///
	/// 原版火球是 `SetImageOverride(..., nullptr)`；这里先把动画原本那张存一份，
	/// 清覆盖时写回去 —— 否则那两条 track 若不是每帧都有贴图键，会一直停在蓝色。
	/// </summary>
	public void _override_glow(bool fire)
	{
		if (_animator == null)
		{
			return;
		}
		StringName[] tracks = { "Boss_eyeglow_red", "Boss_mouthglow_red" };
		string[] blue_paths = { EYEGLOW_BLUE, MOUTHGLOW_BLUE };
		string[] red_paths = { EYEGLOW_RED, MOUTHGLOW_RED };
		for (int index = 0; index < tracks.Length; index++)
		{
			StringName track = tracks[index];
			if (!_glow_backup.ContainsKey(track))
			{
				_glow_backup[(Variant)track] = _animator.get_track_texture(track);
			}
			if (fire)
			{
				var original = _glow_backup[(Variant)track].As<Texture2D>();
				if (original == null)
				{
					original = AssetRegistry.get_texture(red_paths[index]);
				}
				_animator.set_texture_override(track, original);
			}
			else
			{
				_animator.set_texture_override(track, AssetRegistry.get_texture(blue_paths[index]));
			}
		}
	}

	/// <summary>
	/// 播一条音效（pak 路径；取不到就跳过，不抛错）
	/// </summary>
	public void _play_sound(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 原版 `BossBungeeLeave()`：被黄油定住的蹦极当场 `DieWithLoot()`（整只消失、照常掉钱）
	/// </summary>
	public void _kill_buttered_bungees()
	{
		if (!_host_valid() || _zombie.get_host_node().GetParent() == null)
		{
			return;
		}
		foreach (Node child in _zombie.get_host_node().GetParent().GetChildren())
		{
			if (child is not Zombie other || !GodotObject.IsInstanceValid(other) || !other.is_alive())
			{
				continue;
			}
			if (other.bungee == null || !other.is_buttered())
			{
				continue;
			}
			// 原版 `BossBungeeLeave()` 对粘黄油的蹦极是 `DieWithLoot()`：当场不见 + 掉钱
			other.die_with_loot("bungee_leave");
		}
	}

	/// <summary>
	/// 召唤间隔按当前阶段抽（原版 `BossSpawnAttack()` 的 450~550 / 350~450 / 150~250 tick）
	/// </summary>
	public float _summon_interval()
	{
		switch (_stage)
		{
			case 1:
				return _rng.RandfRange(SUMMON_STAGE1_MIN, SUMMON_STAGE1_MAX);
			case 2:
				return _rng.RandfRange(SUMMON_STAGE2_MIN, SUMMON_STAGE2_MAX);
		}
		return _rng.RandfRange(SUMMON_STAGE0_MIN, SUMMON_STAGE0_MAX);
	}

	public void _play(string suffix, bool loop = false, float speed = 1.0f)
	{
		_phase_time = 0.0f;
		_done = false;
		if (_animator == null)
		{
			return;
		}
		StringName anim = ANIM_PREFIX + suffix;
		if (!_animator.play(anim, loop, speed))
		{
			Log.Warn($"僵王：动画 {anim} 播不出来");
			_phase_length = 0.1f;
			return;
		}
		_phase_length = loop ? 0.0f : _animator.get_current_animation_length() / Mathf.Max(speed, 0.01f);
		_phase = _phase_from_anim(suffix);
	}

	/// <summary>
	/// `_play` 只认动画名；相位由调用方在同一帧覆盖，这里给 `.5` 之类的中途切换留一个兜底
	/// </summary>
	public Phase _phase_from_anim(string _suffix)
	{
		return _phase;
	}

	public int _pick_row()
	{
		int rows = 5;
		if (_zombie != null)
		{
			BattleMap map = _zombie.get_battle_map();
			if (map != null)
			{
				rows = Mathf.Max(map.rows, 1);
			}
		}
		return _rng.RandiRange(0, rows - 1);
	}

	public Variant _call(string key, GodotArray args)
	{
		if (!_services.ContainsKey(key))
		{
			return default;
		}
		Callable callable = _services[key].AsCallable();
		if (callable.Target == null && callable.Delegate == null)
		{
			return default;
		}
		var ordered = new Variant[args.Count];
		for (int index = 0; index < args.Count; index++)
		{
			ordered[index] = args[index];
		}
		return callable.Call(ordered);
	}
}
