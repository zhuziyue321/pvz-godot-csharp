using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 直线射手（豌豆 / 寒冰 / 双发）：照原版 `Plant::FindTargetZombie()` + `Plant::Fire()`。
///
/// 节拍（原版 `mLaunchCounter`）：
///   · 出场时 `mLaunchCounter = Rand(0, mLaunchRate)`，所以第一发是随机的；
///   · 每次结算后 `mLaunchCounter = mLaunchRate - Rand(15)`（1.5 秒 ± 0.15）；
///   · **先重置倒计时、再找目标**：前方没僵尸也照常重新计时（不攒发）。
///
/// 开火（原版 `mShootingCounter`）：起手先播 `shooting` 动画，第一颗在 32 tick（0.32 秒）后
/// 从豌豆口出来；双发是 51 tick 的计数器在第 26 / 1 tick 各出一颗（0.25s、0.50s）。
/// 本组件只发**同一行**的直线弹；三线 / 裂荚在下面 / `split_pea` 分支，
/// 投手走 `_lobbed` 抛物线分支（`Bullet.launch_lobbed()`）。
///
/// 移植自 `src/core/plant/components/plant_shooter_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantShooterComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 首颗的出膛延迟（原版 `mShootingCounter = 33`，第 1 tick 开火 → 32 tick）
	/// </summary>
	public const int FIRST_SHOT_TICKS = 32;

	/// <summary>
	/// 双发第一颗的延迟（`mShootingCounter = 51`，第 26 tick 开火 → 25 tick）
	/// </summary>
	public const int BURST_FIRST_SHOT_TICKS = 25;

	/// <summary>
	/// 原版射击动画帧率（豌豆 35 fps / 双发 45 fps），数据表可用 `shoot_fps` 覆盖
	/// </summary>
	public const float DEFAULT_SHOOT_FPS = 35.0f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `Plant::Fire()` 的豌豆口：`GetPeaHeadOffset()`（stem 轨道 37.6/48.7）+ (24, -33)，
	/// 豌豆系三株共用同一套头部骨架 → 板坐标偏移（相对植物原点 = 格子左上）
	///
	/// 这是**基准帧**的坐标：实际出膛点每发按茎轨当前姿势换算（`Plant.get_attachment_offset()`），
	/// 原版取的是 `GetTrackTransform("anim_stem")` 的 `mTransX/mTransY`，呼吸时会晃 1 px 左右。
	/// </summary>
	public static readonly Vector2 PEA_MUZZLE = new Vector2(61.6f, 15.7f);

	/// <summary>
	/// 攻击框：原版 `GetPlantAttackRect(WEAPON_PRIMARY)` 的默认分支 = `Rect(mX + 60, mY, 棋盘余下宽度, 格高)`
	/// </summary>
	public const float ATTACK_LEFT = 60.0f;

	/// <summary>
	/// 原版 `Plant::Fire()` 起手 `mApp-&gt;PlayFoley(FoleyType::FOLEY_THROW)`
	///
	/// 采样表照 `Sexy.TodLib/TodFoley.cpp` 的四元素写：`{THROW, THROW, THROW, THROW2}`，
	/// 即 3/4 `throw.ogg` + 1/4 `throw2.ogg`（不是两段等概率）。
	/// </summary>
	public static readonly Godot.Collections.Array<string> THROW_FOLEYS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/throw.ogg",
		"res://pak/sounds/throw.ogg",
		"res://pak/sounds/throw.ogg",
		"res://pak/sounds/throw2.ogg",
	};

	/// <summary>
	/// 寒冰射手额外播 `FOLEY_SNOW_PEA_SPARKLES`
	/// </summary>
	public const string SNOW_PEA_SPARKLES = "res://pak/sounds/snow_pea_sparkles.ogg";

	/// <summary>
	/// `PARTICLE_SNOWPEA_PUFF` 的枪口白雾（`SnowPeaPuff.xml` 第一个发射器）
	///
	/// 原版 `ParticleAlpha 0,80 0` 直译是全程 0（不可见），这里按可见语义取 1 → 0，
	/// 差异记在 `docs/模块/植物.md`。
	/// </summary>
	public static readonly GodotDictionary SNOW_PEA_PUFF = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/SnowPea_puff.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)20.0f },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.2f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.4f, (Variant)0.2f }, (Variant)new GodotArray { (Variant)0.6f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.2f, (Variant)1.0f } } },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.7f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.9f } } },
	};

	/// <summary>
	/// `SnowPeaPuff.xml` 第二个发射器：8~12 颗小白点（贴图 3 帧、向下 5 px/秒²、随机自转）
	/// </summary>
	public static readonly GodotDictionary SNOW_PEA_BITS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/SnowPea_particles.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count_min", (Variant)8 },
		{ (Variant)"count_max", (Variant)12 },
		{ (Variant)"duration", (Variant)20.0f },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)5.0f },
		{ (Variant)"scale_start_min", (Variant)0.8f },
		{ (Variant)"scale_start_max", (Variant)1.2f },
		{ (Variant)"scale_min", (Variant)0.0f },
		{ (Variant)"scale_max", (Variant)0.0f },
		{ (Variant)"scale_ramp_ticks", (Variant)14 },
		{ (Variant)"friction_x", (Variant)0.1f },
		{ (Variant)"friction_y", (Variant)0.1f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
	};

	/// <summary>
	/// 枪口白雾相对出膛点的偏移（原版粒子的 `Field Position X [20 40] / Y [-30 20]` 取中值）
	/// </summary>
	public static readonly Vector2 SNOW_PEA_PUFF_OFFSET = new Vector2(30.0f, -5.0f);

	/// <summary>
	/// 小喷菇孢子的出膛点（原版 `DoSpecial`：`(mX + 40, mY + 40)`）
	/// </summary>
	public static readonly Vector2 PUFF_MUZZLE = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 香蒲补射的提前量（原版 `mLaunchCounter == 50`，即下一拍前 50 tick 再打一发）
	/// </summary>
	public const float CATTAIL_EXTRA_LEAD_SECONDS = 0.5f;

	/// <summary>
	/// 投手没目标也照抛（原版 `FindTargetZombie()` 失败时按 `rangeX = 700 - mX` 兜底）
	/// </summary>
	public const float LOB_NO_TARGET_X = 700.0f;

	/// <summary>
	/// 胆小菇害怕范围（原版 `GetOvalRectOverlap(mX + 40, mY + 40, 80, 120, ...)`）
	/// </summary>
	public static readonly Vector2 SCAREDY_CENTER = new Vector2(40.0f, 40.0f);

	public static readonly Vector2 SCAREDY_OVAL = new Vector2(80.0f, 120.0f);

	/// <summary>
	/// 原版 `FOLEY_PUFF` / `FOLEY_FUME`
	/// </summary>
	public const string PUFF_SOUND = "res://pak/sounds/puff.ogg";

	public const string FUME_SOUND = "res://pak/sounds/fume.ogg";

	/// <summary>
	/// 小喷菇 / 大喷菇的伤害判定范围标记（原版 `GetDamageRangeFlags()` = `GROUND | DOG` = 9）
	/// </summary>
	public const int MUSHROOM_DAMAGE_FLAGS = (DamageRangeFlags.GROUND | DamageRangeFlags.DOG);

	/// <summary>
	/// 大喷菇的气泡（`FumeCloud.xml`）：一团 puff 贴图沿行往前飘，寿命 0.5~0.6 秒
	///
	/// 原版是持续发射器（40 tick 里补到 40 颗、X 方向 20~300 的 Position 场），
	/// 这里折成**开火那一拍撒一把**、初速 120~300 px/s，视觉上同样是一股气往前推；
	/// 差异记在 `docs/模块/植物.md`。
	/// </summary>
	public static readonly GodotDictionary FUME_CLOUD = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/PuffShroom_puff1.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count_min", (Variant)10 },
		{ (Variant)"count_max", (Variant)14 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)60 },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)1.1f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-4.0f), (Variant)12.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-20.0f), (Variant)20.0f } },
		{ (Variant)"speed_min", (Variant)120.0f },
		{ (Variant)"speed_max", (Variant)300.0f },
		{ (Variant)"angle_min", (Variant)82.0f },
		{ (Variant)"angle_max", (Variant)98.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
	};

	/// <summary>
	/// 多嘴小蘑菇四向浓烟的朝向（`FUME_CLOUD` 的 82~98° 各转一份）
	/// </summary>
	public static readonly Godot.Collections.Array<float> GLOOM_CLOUD_ANGLES = new Godot.Collections.Array<float> { 0.0f, 90.0f, 180.0f, -90.0f };

	/// <summary>
	/// 多嘴小蘑菇一团四连击的出膛 tick（原版 `mShootingCounter` 200 倒数 126 / 98 / 70 / 42）
	/// </summary>
	public static readonly Godot.Collections.Array<int> GLOOM_SHOT_TICKS = new Godot.Collections.Array<int> { 74, 102, 130, 158 };

	private StringName _bullet_id = "pvz:pea";

	private int _burst = 1;

	/// <summary>
	/// 连发时每一颗的间隔（秒）；机枪射手 = 17 tick，双发 = 25 tick
	/// </summary>
	private float _burst_interval = 0.25f;

	/// <summary>
	/// 连发第一颗的 tick（原版 `mShootingCounter` 初值：双发 51 → 25 tick，机枪 100 → 32 tick）
	/// </summary>
	private int _burst_first_shot_ticks = BURST_FIRST_SHOT_TICKS;

	/// <summary>
	/// 连发时每颗是否重起一次 shooting（双发需要、机枪射手不需要：原版一枪四发只播一条 38fps 的动画）
	/// </summary>
	private bool _replay_burst_anim = true;

	private float _shoot_fps = DEFAULT_SHOOT_FPS;

	/// <summary>
	/// 原版 `GetDamageRangeFlags()`：直线射手只打 `DAMAGES_GROUND`
	/// </summary>
	private int _damage_flags = DamageRangeFlags.GROUND;

	/// <summary>
	/// 攻击框起点（相对植物原点）；默认 60
	/// </summary>
	private float _attack_left = ATTACK_LEFT;

	/// <summary>
	/// 攻击框宽度；&lt;= 0 = 一直延伸到棋盘右沿
	/// </summary>
	private float _attack_width = 0.0f;

	/// <summary>
	/// 出膛点（基准帧板坐标偏移）
	/// </summary>
	private Vector2 _muzzle = PEA_MUZZLE;

	/// <summary>
	/// 出膛点直接按植物原点加偏移（小喷菇不走茎轨）
	/// </summary>
	private bool _muzzle_absolute = false;

	/// <summary>
	/// 第一次开火到出膛的 tick 数（原版 `mShootingCounter` 的初值：豌豆 32、小喷菇 28、大喷菇 49）
	/// </summary>
	private int _first_shot_ticks = FIRST_SHOT_TICKS;

	/// <summary>
	/// 开火音效（空 = `FOLEY_THROW` 两段随机）
	/// </summary>
	private string _foley = "";

	/// <summary>
	/// 雾状喷射（大喷菇）：不出子弹，开火那一拍直接结算一片矩形
	/// </summary>
	private bool _fume = false;

	private int _fume_damage = 20;

	/// <summary>
	/// 多嘴小蘑菇：3x3 一圈一起喷（原版 `DoRowAreaDamage(20, 2U)`）
	/// </summary>
	private bool _gloom = false;

	/// <summary>
	/// 多嘴小蘑菇的攻击框（相对植物原点；攻击框 `Rect(mX - 80, mY - 80, 240, 240)`）
	/// </summary>
	private Rect2 _gloom_rect = new Rect2(-80.0f, -80.0f, 240.0f, 240.0f);

	/// <summary>
	/// 猫尾草：全场索敌、追踪弹（原版 `MOTION_HOMING`）
	/// </summary>
	private bool _homing = false;

	/// <summary>
	/// 香蒲一拍的补射是否已经打完（原版 `mLaunchCounter == 50` 那次）
	/// </summary>
	private bool _homing_extra_fired = false;

	/// <summary>
	/// 香蒲至少开过一拍（否则出场随机到 &lt;50 tick 时会凭空多打一发）
	/// </summary>
	private bool _homing_has_fired = false;

	/// <summary>
	/// 胆小菇：附近有僵尸就趴下
	/// </summary>
	private bool _scaredy = false;

	/// <summary>
	/// 三重射手：同一次开火往本行 + 上下各一行各出一颗（原版 `LaunchThreepeater()`）
	/// </summary>
	private bool _three_rows = false;

	/// <summary>
	/// 杨桃：一次 5 颗、五个方向（原版 `StarFruitFire()`）
	/// </summary>
	private bool _star = false;

	/// <summary>
	/// 双向射手：前脑打前方、后脑打后方（原版 `SEED_SPLITPEA` 的两套索敌）
	/// </summary>
	private bool _split_pea = false;

	/// <summary>
	/// 投手：子弹走抛物线（原版 `motion = MOTION_LOBBED`，落点按目标僵尸现算）
	/// </summary>
	private bool _lobbed = false;

	/// <summary>
	/// 玉米投手 25% 概率换成黄油：另一套弹种 / 出膛点 / 伤害
	/// </summary>
	private StringName _butter_bullet = "";

	private float _butter_chance = 0.0f;

	private Vector2 _butter_muzzle = Vector2.Zero;

	/// <summary>
	/// 双向射手后脑的出膛点（原版 `(mX + aOffsetX - 67, mY + aOffsetY - 33)`）
	/// </summary>
	public static readonly Vector2 SPLIT_PEA_BACK_MUZZLE = new Vector2(-29.4f, 15.7f);

	/// <summary>
	/// 杨桃的索敌半径（5 个方向最远打到的距离；原版逐个方向判，这里合成一个圆）
	/// </summary>
	public const float STAR_RANGE = 480.0f;

	private ScareState _scare_state = ScareState.READY;

	/// <summary>
	/// 趴下 / 起身的兜底计时（动画缺失时也能走完）
	/// </summary>
	private float _scare_left = 0.0f;

	/// <summary>
	/// 距下一次开火判定还有多少秒
	/// </summary>
	private float _reload = 0.0f;

	/// <summary>
	/// 本轮的待发子弹（还剩多少秒出膛，按先后顺序）
	/// </summary>
	private Godot.Collections.Array<float> _pending = new Godot.Collections.Array<float> {  };

	/// <summary>
	/// 与 `_pending` 一一对应：true = 双向射手后脑的后向弹
	/// </summary>
	private Godot.Collections.Array<bool> _pending_back = new Godot.Collections.Array<bool> {  };

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 胆小菇姿势（原版 `STATE_SCAREDYSHROOM_*`）
	/// </summary>
	public enum ScareState
	{
		READY,
		LOWERING,
		SCARED,
		RAISING,
	}

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:202");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:242");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:250");
	}

	#region 胆小菇

	/// <summary>
	/// 附近有僵尸就趴下（原版 `UpdateScaredyShroom()`）
	///
	/// 非 READY 期间每帧把 `mLaunchCounter` 顶回满值 —— 趴着的时候不发孢子，
	/// 站起来也从头等一轮，不会「刚抬头就喷」。
	/// </summary>
	public void _advance_scaredy(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:268");
	}

	/// <summary>
	/// 80x120 的椭圆范围（用内接矩形近似）里有没有僵尸；上下各容一行（僵王不限行）
	///
	/// 原版 `GetOvalRectOverlap()` 是二维椭圆 × 矩形，不能套 `rect_overlap()`（那只算横轴）。
	/// </summary>
	public bool _has_zombie_nearby()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:302");
	}

	#endregion

	#region 内部

	/// <summary>
	/// 一个开火节拍：先重置倒计时，再找同行前方僵尸（没目标就白等一轮）
	/// </summary>
	public void _fire_beat()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:315");
	}

	/// <summary>
	/// 双向射手：前 / 后两个头各判各的目标、各播各的射击
	///
	/// 原版 `UpdateShooter()` 的 `SEED_SPLITPEA` 分支：前脑在第 26 tick、后脑在第 1 / 26 tick 各开一次火；
	/// 这里按一拍各出一颗（前向一颗、后向一颗），差异记在 `docs/模块/植物.md`。
	/// </summary>
	public void _begin_split_pea_shot()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:374");
	}

	/// <summary>
	/// 推进待发子弹：到点就出一颗
	/// </summary>
	public void _advance_pending(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:396");
	}

	/// <summary>
	/// 出一颗子弹：挂到植物同一层（战场层），同一行里后加的节点画在上面
	///
	/// 出膛这一刻照原版 `Plant::Fire()`：算当前豌豆口 → `FOLEY_THROW` → 寒冰再加
	/// `FOLEY_SNOW_PEA_SPARKLES` + 枪口白雾 → 生成子弹。双发的第二颗同样走这里。
	/// </summary>
	public void _spawn_bullet(bool back = false)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:414");
	}

	/// <summary>
	/// 投手：出膛那一刻才找目标（原版 `Fire(nullptr)` → `FindTargetZombie()`），
	/// 按目标框现算抛物线；玉米投手另有 25% 概率把这一发换成黄油。
	///
	/// 落点只在这个瞬间定一次：目标之后往前走，弹也照旧落在原处（原版同样不追踪）。
	/// </summary>
	public void _spawn_lobbed()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:464");
	}

	/// <summary>
	/// 三重射手：本行 / 上一行 / 下一行里任一有目标就打（原版 `LaunchThreepeater()`）
	/// </summary>
	public bool _has_row_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:499");
	}

	/// <summary>
	/// 指定行里最靠前的僵尸（不能直接用 `find_zombie_in_rect()`：它写死只找本行）
	/// </summary>
	public Zombie _find_zombie_in_lane(Rect2 rect, int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:511");
	}

	/// <summary>
	/// 三颗豌豆：同一出膛点，分别飞本行 / 下一行 / 上一行
	///
	/// 照原版 `Plant::Fire()`：三颗都从 `(mX + 45, mY + 10)` 出发，上下两行是
	/// `MOTION_THREEPEATER`（初速 ±3 px/tick、每帧 ×0.97 衰减），**y 从出膛点弧过去**，
	/// 所以位置不按目标格对齐，只把 `lane` 设成目标行（判定 / 绘制层级用行）。
	/// </summary>
	public void _spawn_three_rows()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:530");
	}

	/// <summary>
	/// 杨桃：五个方向各一颗（原版 `StarFruitFire()`），出膛点 `(mX + 25, mY + 25)`
	///
	/// 斜飞的星星会换行：把战场格高传给子弹，让它每帧按 y 反算 `lane`。
	/// </summary>
	public void _spawn_stars()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:561");
	}

	/// <summary>
	/// 双向射手后脑：往左打的一颗（原版 `WEAPON_SECONDARY` 的出膛点 = 豌豆口向左 91 px）
	/// </summary>
	public void _spawn_back_pea()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:582");
	}

	/// <summary>
	/// 杨桃的索敌：本行 ±2、半径内任意僵尸（原版逐个方向判，这里合成一个圆）
	/// </summary>
	public bool _has_star_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:600");
	}

	/// <summary>
	/// 后向攻击框：从植物左侧 [param _attack_left] 一直延伸到棋盘左沿
	/// </summary>
	public Rect2 get_back_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:614");
	}

	/// <summary>
	///
	/// 2U = `HITS_SHIELD_AND_BODY`：铁网门和本体各吃满额，所以气泡能穿门。
	/// </summary>
	public void _fire_fume(Vector2 _muzzle)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:620");
	}

	#region 多嘴小蘑菇 / 猫尾草

	/// <summary>
	/// 多嘴小蘑菇的 3x3 攻击框（板坐标）
	/// </summary>
	public Rect2 get_gloom_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:639");
	}

	/// <summary>
	/// 3x3 圈里（上下各一行）有没有能打的僵尸
	/// </summary>
	public bool _has_gloom_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:644");
	}

	/// <summary>
	/// 多嘴小蘑菇开喷：四向浓烟 + 3x3 圈里每只 20（`2U` = 穿盾）
	/// </summary>
	public void _fire_gloom(Vector2 muzzle)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:658");
	}

	/// <summary>
	/// 四向浓烟：`FumeCloud.xml` 只有「向右 82~98°」一条，这里转四个方向各撒一把
	/// </summary>
	public void _spawn_gloom_clouds(Node parent, Vector2 muzzle)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:676");
	}

	/// <summary>
	/// 香蒲：全场还有没有能打的僵尸（不限行）
	/// </summary>
	public bool _has_homing_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:687");
	}

	/// <summary>
	/// 香蒲挑目标：优先打飞行僵尸（原版权重给飞行 +10000），同档取离出膛点最近的
	/// </summary>
	public Zombie _find_homing_target(Vector2 muzzle)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:695");
	}

	/// <summary>
	/// 香蒲补射：原版 `mLaunchCounter == 50` 时再打一发（下一拍前 19 tick 出手）
	/// </summary>
	public void _maybe_fire_homing_extra()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:714");
	}

	/// <summary>
	/// 香蒲开火：发一颗追踪尖刺；`lane` 先按目标行摆，追踪途中会飞过去
	/// </summary>
	public void _spawn_homing(Vector2 muzzle)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:727");
	}

	#endregion

	/// <summary>
	/// 开火音效（原版 `FOLEY_THROW` 四元素采样随机；小喷菇 / 大喷菇各用专属音效）
	/// </summary>
	public void _play_throw_sound()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:747");
	}

	/// <summary>
	/// 寒冰射手出膛的冷气：`FOLEY_SNOW_PEA_SPARKLES` + 枪口白雾 + 小白点
	/// </summary>
	public void _play_snow_pea_flash(Node parent, Vector2 muzzle)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:756");
	}

	/// <summary>
	/// 射击动作播完回待机（`shooting` 是一次性动画，播完停在末帧）；胆小菇的趴下 / 起身也在这里换段
	/// </summary>
	public void _on_animation_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:766");
	}

	/// <summary>
	/// 攻击框：从植物右侧 [param _attack_left] 处起，宽 [param _attack_width]
	/// （&lt;=0 时照原版 `GetPlantAttackRect()` 默认分支给满 `BOARD_WIDTH`=800，会越过棋盘右沿到 `mX+860`）
	/// </summary>
	public Rect2 get_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:788");
	}

	/// <summary>
	/// 播一个动作（没有该动作时静默返回 false）
	///
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_shooter_component.gd:797");
	}

	#endregion
}
