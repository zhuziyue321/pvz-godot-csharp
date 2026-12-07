using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一次性爆破植物：定时炸弹（樱桃炸弹）与地雷（土豆雷）。
///
/// 两种模式共用「到点 → 圆形范围伤害 → 本体消失」，差别只在触发条件（原版口径）：
///   · 定时炸弹：`Plant::PlantInitialize()` 里 `mDoSpecialCountdown = 100`（1 秒），
///     种下就播 `explode`；到点 `DoSpecial()` 以 `(mX + 40, mY + 40)` 为圆心、半径 115、
///     上下各一行全灭（`KillAllZombiesInRadius(..., 115, 1, ...)`）。
///     引信动画要**铺满这 1 秒**：原版本体 reanim 的 `mAnimRate = RandRangeFloat(10, 15)`
///     （`Plant::PlantInitialize()` 通用口径），14 帧的 `anim_explode` 约 0.93~1.4 秒，
///     和引信基本同长；而 R2GA 转出的 `CherryBomb_explode.tres` 按 reanim 的 30 fps 播只要
///     0.43 秒 —— 按 1.0 倍速播会先「炸开」再定格半秒才响，所以这里按引信长度反算倍率。
///   · 地雷（`Plant::UpdatePotato()`）：
///       埋 `mStateCountdown = 1500` tick（15 秒）→ 播 `anim_rise`（**18 fps**、混 20 帧）
///       + `PARTICLE_POTATO_MINE_RISE` + `FOLEY_DIRT_RISE` → 播完 `anim_armed`（12~15 fps 随机循环）
///       → 同行僵尸踩进触发框就 `DoSpecial()`：`SOUND_POTATO_MINE` + `PARTICLE_POTATO_MINE` +
///       `ShakeBoard(3, -4)`，圆心 `(mX + 20, mY + 40)`、半径 60、只打同行，1800 伤害。
///     待发时红灯泡按「离最近僵尸越近闪得越快」循环（原版独立 light reanim 的
///     `mFrameCount = TodAnimateCurve(200, 50, dist, 10, 3)`），并恢复眨眼
///     （首次 `400 + Rand(4000)` tick，之后 `400 + Rand(400)`）。
///
/// 伤害：樱桃炸弹走 `Zombie.apply_burn()`（原版 `KillAllZombiesInRadius(..., theBurn = true)`）——
/// 总血量 ≥1800 的吃 1800，其余无视剩余血量直接烧死并换炭黑尸体；土豆地雷走
/// `TakeDamage(1800, 18U)`（`HITS_SHIELD_AND_BODY | DOESNT_LEAVE_BODY`，护盾与本体各吃满额；
/// 后一位本项目还没接），血量 / 掉部件由僵尸自己处理。
///
/// 爆炸演出照 `Plant::DoSpecial()` 的樱桃分支：`FOLEY_CHERRYBOMB` + `FOLEY_JUICY` +
/// `PARTICLE_POWIE`（三个发射器）+ `ShakeBoard(3, -4)`；种下时另有 `FOLEY_REVERSE_EXPLOSION`。
///
/// 移植自 `src/core/plant/components/plant_bomb_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantBombComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版樱桃炸弹 / 火爆辣椒的 `mDoSpecialCountdown`
	/// </summary>
	public const float DEFAULT_FUSE_SECONDS = 1.0f;

	/// <summary>
	/// 原版土豆雷的 `mStateCountdown = 1500`
	/// </summary>
	public const float DEFAULT_ARM_SECONDS = 15.0f;

	/// <summary>
	/// 原版 `UpdatePotato()`：`PlayBodyReanim("anim_rise", ..., 20, 18.0f)`
	/// </summary>
	public const float RISE_ANIM_FPS = 18.0f;

	/// <summary>
	/// 原版 `UpdatePotato()` 待发循环：`RandRangeFloat(12.0f, 15.0f)`
	/// </summary>
	public const float ARMED_RATE_MIN = 12.0f;

	public const float ARMED_RATE_MAX = 15.0f;

	/// <summary>
	/// 原版 `DrawShadow()`：埋着 / 顶出土时影子缩到 0.65，出土过程按动画进度长回 1.0
	/// </summary>
	public const float BURIED_SHADOW_SCALE = 0.65f;

	/// <summary>
	/// 原版独立 light reanim：`mAnimRate = aRate - 2.0f`
	/// </summary>
	public const float GLOW_RATE_OFFSET = 2.0f;

	/// <summary>
	/// 原版 `TodAnimateCurve(200, 50, DistanceToClosestZombie(), 10, 3)`：远处 10 帧一圈，贴近 3 帧
	/// </summary>
	public const float GLOW_FRAMES_FAR = 10.0f;

	public const float GLOW_FRAMES_NEAR = 3.0f;

	public const float GLOW_DISTANCE_FAR = 200.0f;

	public const float GLOW_DISTANCE_NEAR = 50.0f;

	/// <summary>
	/// 原版 `UpdatePotato()` 待发那刻：`mBlinkCountdown = 400 + Rand(4000)`（tick，Rand(n) 取 0~n-1）
	/// </summary>
	public const int BLINK_FIRST_TICKS_MIN = 400;

	public const int BLINK_FIRST_TICKS_MAX = 4399;

	/// <summary>
	/// 原版 `Plant::DoBlink()`：`mBlinkCountdown = 400 + Rand(400)`（tick）
	/// </summary>
	public const int BLINK_TICKS_MIN = 400;

	public const int BLINK_TICKS_MAX = 799;

	/// <summary>
	/// 原版 `Plant::AttachBlinkAnim()`：`aBlinkReanim-&gt;mAnimRate = 15.0`
	/// </summary>
	public const float BLINK_FPS = 15.0f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `Plant::DoSpecial()` 樱桃分支的三条音效 / 震屏幅度
	/// </summary>
	public const string FUSE_SOUND = "res://pak/sounds/reverse_explosion.ogg";

	public const string EXPLOSION_SOUND = "res://pak/sounds/cherrybomb.ogg";

	public const string JUICY_SOUND = "res://pak/sounds/juicy.ogg";

	public static readonly Vector2 SHAKE_AMOUNT = new Vector2(3.0f, -4.0f);

	/// <summary>
	/// 原版 `SOUND_POTATO_MINE` / `FOLEY_DIRT_RISE`
	/// </summary>
	public const string MINE_SOUND = "res://pak/sounds/potato_mine.ogg";

	public const string DIRT_RISE_SOUND = "res://pak/sounds/dirt_rise.ogg";

	/// <summary>
	/// `PARTICLE_POWIE` 的三张贴图（`Powie.xml`）
	/// </summary>
	public const string POWIE_CLOUD_TEXTURE = "res://pak/particles/ExplosionCloud.png";

	public const string POWIE_WORD_TEXTURE = "res://pak/images/ExplosionPowie.png";

	/// <summary>
	/// `Powie.xml` 的小云：14 颗、橙红、飞得快、0.4~0.6 秒
	/// </summary>
	public static readonly GodotDictionary POWIE_SMALL_CLOUDS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)POWIE_CLOUD_TEXTURE },
		{ (Variant)"count", (Variant)14 },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)2000.0f },
		{ (Variant)"speed_max", (Variant)2500.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.15f },
		{ (Variant)"friction_y", (Variant)0.18f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_start_min", (Variant)0.5f },
		{ (Variant)"scale_start_max", (Variant)0.5f },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.5f },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"tint", (Variant)new Color(1.0f, 0.7f, 0.0f) },
	};

	/// <summary>
	/// `Powie.xml` 的大云：14 颗、黄橙、飞得慢、铺满爆炸半径
	/// </summary>
	public static readonly GodotDictionary POWIE_BIG_CLOUDS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)POWIE_CLOUD_TEXTURE },
		{ (Variant)"count", (Variant)14 },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)500.0f },
		{ (Variant)"speed_max", (Variant)1200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.12f },
		{ (Variant)"friction_y", (Variant)0.18f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_start_min", (Variant)1.2f },
		{ (Variant)"scale_start_max", (Variant)1.6f },
		{ (Variant)"scale_min", (Variant)1.2f },
		{ (Variant)"scale_max", (Variant)1.6f },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"tint", (Variant)new Color(1.0f, 0.9f, 0.0f) },
	};

	/// <summary>
	/// `Powie.xml` 的「嘭!!」：1 张、0.5 秒、不动
	/// </summary>
	public static readonly GodotDictionary POWIE_WORD = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)POWIE_WORD_TEXTURE },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
	};

	/// <summary>
	/// Mashed：炸完留在地上的土豆泥，2 秒后淡出（`ParticleScale .9`、`EmitterOffsetY 20`）
	/// </summary>
	public static readonly GodotDictionary MINE_MASHED = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/reanim/PotatoMine_mashed.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)200.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"scale_min", (Variant)0.9f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.95f },
	};

	/// <summary>
	/// LowParts：10 块慢速碎土，圆发射器（半径 0~50）、摩擦 + 自转
	/// </summary>
	public static readonly GodotDictionary MINE_LOW_PARTS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/PotatoMine_particles.png" },
		{ (Variant)"cols", (Variant)6 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)6 },
		{ (Variant)"count", (Variant)10 },
		{ (Variant)"duration", (Variant)200.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"scale_min", (Variant)1.0f },
		{ (Variant)"scale_max", (Variant)1.3f },
		{ (Variant)"speed_min", (Variant)200.0f },
		{ (Variant)"speed_max", (Variant)300.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.2f },
		{ (Variant)"friction_y", (Variant)0.2f },
		{ (Variant)"accel_y", (Variant)0.0f },
		{ (Variant)"spin_min", (Variant)(-100.0f) },
		{ (Variant)"spin_max", (Variant)100.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.95f },
	};

	/// <summary>
	/// HighParts：30 块飞得高的碎土，向上 110°~250°、0.7~0.8 秒
	/// </summary>
	public static readonly GodotDictionary MINE_HIGH_PARTS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/PotatoMine_particles.png" },
		{ (Variant)"cols", (Variant)6 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)6 },
		{ (Variant)"count", (Variant)30 },
		{ (Variant)"duration_min", (Variant)70.0f },
		{ (Variant)"duration_max", (Variant)80.0f },
		{ (Variant)"system_duration", (Variant)90 },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"scale_min", (Variant)1.0f },
		{ (Variant)"scale_max", (Variant)1.3f },
		{ (Variant)"speed_min", (Variant)1300.0f },
		{ (Variant)"speed_max", (Variant)2000.0f },
		{ (Variant)"angle_min", (Variant)110.0f },
		{ (Variant)"angle_max", (Variant)250.0f },
		{ (Variant)"friction_x", (Variant)0.2f },
		{ (Variant)"friction_y", (Variant)0.2f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"spin_min", (Variant)(-600.0f) },
		{ (Variant)"spin_max", (Variant)600.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.90f },
	};

	/// <summary>
	/// Word：「轰」字（`IMAGE_EXPLOSIONSPUDOW`），上移 30、0.7 秒淡出
	/// </summary>
	public static readonly GodotDictionary MINE_WORD = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ExplosionSpudow.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)70.0f },
		{ (Variant)"system_duration", (Variant)70 },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.90f },
	};

	/// <summary>
	/// Flash：黄色闪光，放大到 10~15 倍、0.4 秒内淡出（`ParticleRed/Green/Blue 1,1,.5`）
	/// </summary>
	public static readonly GodotDictionary MINE_FLASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/PotatoMineFlash.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"scale_min", (Variant)10.0f },
		{ (Variant)"scale_max", (Variant)15.0f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"tint", (Variant)new Color(1.0f, 1.0f, 0.5f) },
	};

	/// <summary>
	/// `PotatoMineRise.xml`：方框发射的 8 帧碎土，1.2 秒
	/// </summary>
	public static readonly GodotDictionary MINE_RISE_PARTICLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_rate", (Variant)50.0f },
		{ (Variant)"spawn_rate_end", (Variant)70.0f },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)120 },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-40.0f), (Variant)40.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)25.0f } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)150.0f },
		{ (Variant)"angle_max", (Variant)210.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"spin_min", (Variant)(-1720.0f) },
		{ (Variant)"spin_max", (Variant)1720.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.70f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
	};

	/// <summary>
	/// 成就「火爆兄弟」（`AchievementsDefs.ENTRIES` 下标 5）：一次炸到 ≥10 只
	/// </summary>
	public const int EXPLODONATOR_ACHIEVEMENT = 5;

	public const int EXPLODONATOR_KILLS = 10;

	/// <summary>
	/// 成就「土豆泥」（下标 4）：地雷炸到 ≥1 只（原版 `AchievementId::Spudow`）
	/// </summary>
	public const int SPUDOW_ACHIEVEMENT = 4;

	/// <summary>
	/// 原版 `GetDamageRangeFlags()`：樱桃 `127`（除「只打被魅惑」以外全部）、地雷 `77`（含钻地 / 水下 / 狗）
	/// </summary>
	public const int CHERRY_DAMAGE_FLAGS = DamageRangeFlags.ALL;

	public const int MINE_DAMAGE_FLAGS = (((DamageRangeFlags.GROUND | DamageRangeFlags.SUBMERGED) | DamageRangeFlags.DOG) | DamageRangeFlags.UNDERGROUND);

	/// <summary>
	/// 原版 `Plant::Animate()` 对樱桃 / 辣椒每 tick 随机 ±1 px 的抖动（`mShakeOffsetX/Y`）
	/// </summary>
	public const int SHAKE_PIXELS = 1;

	/// <summary>
	/// 待发红灯的部件名（R2GA 场景里 `anim_glow` 轨道那个 `Sprite2D`）
	/// </summary>
	public static readonly StringName GLOW_TRACK = "Anim_glow";

	/// <summary>
	/// 模式
	/// </summary>
	public enum Mode
	{
		TIMED,
		MINE,
	}

	/// <summary>
	/// 地雷的三个阶段
	/// </summary>
	public enum MineState
	{
		BURIED,
		RISING,
		ARMED,
	}

	private Mode _mode = Mode.TIMED;

	private int _damage = 1800;

	private float _radius = 115.0f;

	private int _row_range = 1;

	/// <summary>
	/// 圆心相对植物原点的偏移
	/// </summary>
	private Vector2 _center_offset = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 炸弹引信 / 地雷埋设剩余秒数
	/// </summary>
	private float _countdown = 0.0f;

	private MineState _mine_state = MineState.BURIED;

	private bool _exploded = false;

	/// <summary>
	/// 待发循环的动画帧率（原版 `RandRangeFloat(12, 15)`）
	/// </summary>
	private float _armed_rate = ARMED_RATE_MIN;

	/// <summary>
	/// 距下一次眨眼还有多少秒
	/// </summary>
	private float _blink_countdown = 0.0f;

	/// <summary>
	/// 眨眼层正在播（一次性动作，播完回 `armed`）
	/// </summary>
	private bool _blinking = false;

	/// <summary>
	/// 待发红灯（原版独立 light reanim 的 `anim_glow`；这里直接开关已烘进 `armed` 的那个部件）
	/// </summary>
	private Sprite2D _glow_sprite = null;

	private float _glow_left = 0.0f;

	private float _glow_flash_left = 0.0f;

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:295");
	}

	/// <summary>
	/// 待发地雷的眨眼有独立节拍（首次 `400 + Rand(4000)`、之后 `400 + Rand(400)`），宿主不要插手
	/// </summary>
	public override bool handles_own_blink()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:313");
	}

	/// <summary>
	/// 外部强制引爆（原版 `Squish()` 里灰烬植物被压先 `DoSpecial()`）
	/// </summary>
	public void detonate()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:318");
	}

	/// <summary>
	/// 土豆雷是否已起身待发（原版 `mState != STATE_NOTREADY`；埋着的被压不炸）
	/// </summary>
	public bool is_armed_mine()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:323");
	}

	/// <summary>
	/// 是土豆雷（地雷分支）还是定时炸弹（樱桃 / 辣椒）
	/// </summary>
	public bool is_mine()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:328");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:332");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:345");
	}

	#region 内部

	/// <summary>
	/// 点燃引信：播 `explode`（倍率等宿主装好动画再来算）
	/// </summary>
	public void _start_fuse()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:373");
	}

	/// <summary>
	/// 引信抖动：原版 `Plant::Animate()` 每 tick 把 `mShakeOffsetX/Y` 随机成 `RandRangeFloat(-1, 1)`，
	/// `Draw()` 再叠到本体上 —— 樱桃炸弹在烧的 1 秒里整株一直在抖。
	///
	/// 只挪动画层（影子留在原地，原版抖的也只有 reanim 本体）；`Animator` 是植物的子节点，偏移不会影响落格。
	/// </summary>
	public void _shake_body()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:383");
	}

	/// <summary>
	/// 引信动画的播放倍率：把 `explode` 拉满整条引信（1 秒）
	///
	/// 原版种下那帧就 `SetFramesForLayer("anim_explode")`，用的还是本体 reanim 建好时的
	/// `mAnimRate = RandRangeFloat(10, 15)`（`Plant::PlantInitialize()`），14 帧正好 0.93~1.4 秒，
	/// 和 100 tick 的引信同长 —— 演出一直在往前走，响的那一刻才刚炸开。
	/// 我们这份 `.tres` 是 reanim `&lt;fps&gt;30&lt;/fps&gt;` 直转的 0.433 秒，按 1.0 倍速播会在
	/// 0.43 秒就「炸开」然后定格半秒多，所以按引信长度反算倍率（`Dream` 的 explode 同样拉成 1.0 秒）。
	/// </summary>
	public float _fuse_animation_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:399");
	}

	/// <summary>
	/// 影子跟着阶段缩（原版 `DrawShadow()`：埋着 0.65、起身 `0.65 + 0.35 * mAnimTime`、待发 1.0）
	/// </summary>
	public void _update_shadow()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:409");
	}

	/// <summary>
	/// 埋设时间到：撒土 + 播 `anim_rise`（原版 `UpdatePotato()` 的 NOTREADY 分支）
	/// </summary>
	public void _start_rise()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:426");
	}

	/// <summary>
	/// 动画播完：起身 → 待发；眨眼 → 回待发
	/// </summary>
	public void _on_animation_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:437");
	}

	/// <summary>
	/// 起身播完：随机 12~15 fps 循环 `anim_armed`，红灯开始闪，眨眼计时从 `400 + Rand(4000)` 起
	/// </summary>
	public void _arm()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:448");
	}

	/// <summary>
	/// 待发循环
	/// </summary>
	public void _play_armed()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:460");
	}

	/// <summary>
	/// 地雷触发框（原版 `GetPlantAttackRect(WEAPON_PRIMARY)`：`Rect(mX, mY, mWidth - 25, mHeight)`）
	/// </summary>
	public Rect2 get_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:465");
	}

	/// <summary>
	/// 找踩上来的僵尸（原版 `FindTargetZombie(mRow, WEAPON_PRIMARY)` 的土豆雷分支）
	///
	/// 与普通攻击框的差别：
	///   · 没头的僵尸不踩雷（原版 `!mHasHead` 直接跳）；
	///   · 普通僵尸把攻击框左边扩 40（`Rect(mX - 40, mY, 95, 80)`）——
	///     原版经典「僵尸脚还没进格就引爆」的判定；撑杆跳（及其它倒退走的僵尸）反而右缩 40；
	///   · 正在啃植物的僵尸左右多容 30 px；
	///   · 撑杆跳未落地不踩雷（原版跳过 `PRE_VAULT` / `IN_VAULT`）。
	/// </summary>
	public Zombie find_mine_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:478");
	}

	/// <summary>
	/// 原版 `aZombie-&gt;mZombieType != ZOMBIE_POLEVAULTER &amp;&amp; !aZombie-&gt;IsWalkingBackwards()`：
	/// 不成立时攻击框右缩 40（撑杆跳、被策反掉头走的僵尸都走这一支）
	/// </summary>
	public bool _uses_narrow_rect(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:507");
	}

	/// <summary>
	/// 撑杆跳起跳前 / 腾空中都不踩雷（原版 `PHASE_POLEVAULTER_PRE_VAULT` / `IN_VAULT`）
	/// </summary>
	public bool _is_pole_vaulter_in_air(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:513");
	}

	/// <summary>
	/// 原版 `Plant::DistanceToClosestZombie()`：同行僵尸与本株基础攻击框的「负重叠」，最小 0
	/// </summary>
	public float distance_to_closest_zombie()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:519");
	}

	/// <summary>
	/// 待发红灯：原版独立 light reanim 按 `mFrameCount`（10 → 3）循环，越近闪得越快
	///
	/// R2GA 把 `anim_glow` 烘进了 `armed`（10 帧里亮 1 帧），这里每帧按距离重算节奏再开关它：
	/// 组件排在 Animator 之后，`AnimationPlayer` 写完的 `visible` 会被这里覆盖。
	/// </summary>
	public void _update_glow(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:535");
	}

	/// <summary>
	/// 原版 `TodAnimateCurve(200, 50, DistanceToClosestZombie(), 10, 3, CURVE_LINEAR)`
	/// </summary>
	public float _glow_frame_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:549");
	}

	/// <summary>
	/// 眨眼计时（原版 `UpdateBlink()` 每 tick 减一，到 0 就 `DoBlink()`）
	/// </summary>
	public void _update_blink(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:556");
	}

	/// <summary>
	/// 播一次眨眼（原版 `AttachBlinkAnim()`：15 fps；眨眼期间不叠新的）
	///
	/// `blink` 这段只画闭眼的两帧，单播会把整株藏掉 —— 和射击一样用「眨眼 + 待发」的可见并集兜住。
	/// </summary>
	public void _start_blink()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:569");
	}

	/// <summary>
	/// 眨眼播完：撤并集，回待发循环
	/// </summary>
	public void _end_blink()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:585");
	}

	/// <summary>
	/// `BLINK_*` / `BLINK_FIRST_*` 的 tick 区间 → 秒
	/// </summary>
	public float _roll_ticks(int min_ticks, int max_ticks)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:593");
	}

	/// <summary>
	/// 爆炸：圆范围内逐个结算，然后本体消失（原版 `DoSpecial()` 末尾 `Die()`）
	/// </summary>
	public virtual void _explode()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:598");
	}

	/// <summary>
	/// 爆炸演出（原版樱桃分支）：`PARTICLE_POWIE` 三个发射器 + 两条音效 + `ShakeBoard(3, -4)`
	/// </summary>
	public void _play_explosion(Vector2 center)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:632");
	}

	/// <summary>
	/// 土豆雷爆炸（原版 `DoSpecial()` 的土豆雷分支）：
	/// `SOUND_POTATO_MINE` + `PARTICLE_POTATO_MINE`（泥、碎土、轰字、闪光）+ `ShakeBoard(3, -4)`
	///
	/// 粒子系统原点 `(aPosX + 20, aPosY)` = 植物原点 + (40, 40)，各发射器的 `EmitterOffsetY` 再叠上去。
	/// </summary>
	public void _play_mine_explosion(Vector2 center)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:649");
	}

	/// <summary>
	/// 在植物原点 + [param offset] 撒一组粒子（挂在草坪层，坐标 = 原版板坐标）
	/// </summary>
	public void _spawn_particle(GodotDictionary definition, Vector2 offset)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:663");
	}

	/// <summary>
	/// 原版 `mBoard-&gt;ShakeBoard(3, -4)`：整块棋盘晃 0.12 秒（HUD 是 CanvasLayer，不跟着晃）
	/// </summary>
	public void _shake_board()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:671");
	}

	/// <summary>
	/// 原版：`KillAllZombiesInRadius(...) &gt;= 10` → `GiveAchievement(Explodonator)`
	/// </summary>
	public void _report_explodonator(int kills)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:680");
	}

	/// <summary>
	/// 原版：`GetKilledlZombiesInRadius(...) &gt;= 1` → `GiveAchievement(Spudow)`
	/// </summary>
	public void _report_spudow(int hits)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:687");
	}

	/// <summary>
	/// 记一条成就（已达成 / 没有档案时静默跳过）
	/// </summary>
	public void _give_achievement(int index, string message)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:694");
	}

	public void _play_sound(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:703");
	}

	/// <summary>
	/// 播放一个动作（没有该动作时静默返回 false，不因为动画缺失而不爆炸）
	///
	/// [param blend_seconds] &gt; 0 时走播放器直通的混帧（原版 `theBlendTime`，起身要混 20 tick）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_bomb_component.gd:712");
	}

	#endregion
}
