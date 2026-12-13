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
	/// 贴图 420×65 = 6 格 70 宽，`ImageCol 3` 只取第 4 格；`ParticleStretch 1 .3` 压扁 Y 轴；
	/// `Field Position X 0 15` 走 `pos_x_track`。
	/// 原版 `ParticleAlpha 0,80 0` 直译是全程 0（不可见），这里按可见语义取 1 → 0，
	/// 差异记在 `docs/模块/粒子.md`。
	/// </summary>
	public static readonly GodotDictionary SNOW_PEA_PUFF = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/SnowPea_puff.png" },
		{ (Variant)"cols", (Variant)6 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"frame_start", (Variant)3 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)20.0f },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.2f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.4f, (Variant)0.2f }, (Variant)new GodotArray { (Variant)0.6f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.2f, (Variant)1.0f } } },
		{ (Variant)"stretch_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.3f, (Variant)1.0f } } },
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)15.0f, (Variant)15.0f, (Variant)1.0f } } },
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
		/* `ParticleScale [.8 1.2],70 0,100`：70% 之后才收成 0 */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		/* `ParticleAlpha [.3 .8],80 0`：取中值 0.55 保持到 80% 再淡出 */
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.55f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		/* `Field Position`：X 漂 20~40、Y 漂 -30~20 */
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)20.0f, (Variant)40.0f, (Variant)1.0f } } },
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)(-30.0f), (Variant)20.0f, (Variant)1.0f } } },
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
	/// 香蒲挑目标的距离原点（原版 `FindTargetZombie()`：`(mX + 40, mY + 40)`）
	/// </summary>
	public static readonly Vector2 CATTAIL_WEIGHT_CENTER = new Vector2(40.0f, 40.0f);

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
	/// 大喷菇的气雾（`FumeCloud.xml` 逐字段翻译）：40 tick 里补满 40 颗 puff，铺满行前 20~300 px
	///
	/// 原版只有**一台**持续发射器，观感是一整片雾幕往前罩，而不是一颗颗子弹式地射出去：
	///   · `SpawnMinActive 0 40,40` + `SpawnMaxLaunched 40`：0.4 秒内把存活数补到 40 颗（每 tick 补几个）；
	///   · `Field Position X 0 [20 300],60 [25 310]`：每颗从出气口出发，到 60% 寿命时飘到随机 20~300 px
	///     （雾幕正好铺满 `attack_width` 340 px 的攻击框），末尾再漂 5~10 px；
	///   · `Field Position Y [-5 5] [-20 20]`：纵向从 ±5 px 散到 ±20 px；
	///   · `ParticleAlpha .9,80 0` / `SystemAlpha .9,80 0`：0.9 不透明保持到 80% 寿命再淡出；
	///   · `EmitterOffsetX 21 / Y -2`：相对 `(mX + 85, mY + 31)` 再偏 21 / -2。
	/// 之前折成「开火那一拍撒 10~14 颗、120~300 px/s 往前飞」，少了 Position 场，雾只飞半程就散，
	/// 和大喷菇 3 格多的判定范围对不上 —— 这里按原版轨道还原。
	/// </summary>
	public static readonly GodotDictionary FUME_CLOUD = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/PuffShroom_puff1.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		/* `SpawnMinActive 0 40,40`：系统寿命的 40% 里从 0 补到 40 颗；`SpawnMaxLaunched 40` 封顶 */
		{ (Variant)"spawn_min_active_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)40.0f, (Variant)0.4f } } },
		{ (Variant)"max_launched", (Variant)40 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)100 },
		/* `EmitterOffsetX 21` / `EmitterOffsetY -2` */
		{ (Variant)"offset_x", (Variant)21.0f },
		{ (Variant)"offset_y", (Variant)(-2.0f) },
		/* `ParticleScale [.7 1.1]`：出生缩放到死不变 */
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)1.1f },
		/* `ParticleAlpha .9,80 0`：0.9 保持到 80% 寿命，再线性淡到 0 */
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.9f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.9f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		/* `SystemAlpha .9,80 0` */
		{ (Variant)"alpha", (Variant)0.9f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		/* `Field Position X 0 [20 300],60 [25 310]`：60% 寿命飘到随机 20~300 px 外 */
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)20.0f, (Variant)300.0f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)25.0f, (Variant)310.0f, (Variant)1.0f } } },
		/* `Field Position Y [-5 5] [-20 20]` */
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)(-5.0f), (Variant)5.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)(-20.0f), (Variant)20.0f, (Variant)1.0f } } },
		/* `Field Shake X 1 0 / Y 1 0`：出生 ±1 px 抖动，随寿命收到 0 */
		{ (Variant)"shake_x", (Variant)1.0f },
		{ (Variant)"shake_y", (Variant)1.0f },
	};

	/// <summary>
	/// 多嘴小蘑菇的一台浓烟发射器（`GloomCloud.xml` 八台共用同一套参数，只差 `EmitterOffsetX/Y`）
	///
	/// 逐字段照 `pak/particles/GloomCloud.xml`：
	///   · `SpawnMinActive 0 5,20` + `SpawnMaxLaunched 5`：系统寿命前 20% 里把存活数补到 5 颗，
	///     整台只发 5 颗（`spawn_min_active_track` 的进度是**系统**寿命）；
	///   · `ParticleDuration [20 30]`（0.2~0.3 秒），系统没写 `SystemDuration`，原版回落 t=0 的 20 tick；
	///   · `ParticleAlpha .9,80 0` / `SystemAlpha .9,80 0`：0.9 保持到 80% 再淡出；
	///   · `ParticleScale [.7 1.1]`、`Field Shake 1 0`；
	///   · `Field Away X 400 0`：径向 400 px/秒收到 0（每颗只飘 40~60 px）；`Field Circle X [-100 100]`：
	///     再叠一点切向漂移。两个场都在 `TodParticle` 的 `away_*_track` / `circle_*_track` 里。
	/// </summary>
	private static GodotDictionary _gloom_emitter(float offset_x, float offset_y)
	{
		return new GodotDictionary
		{
			{ (Variant)"texture", (Variant)"res://pak/particles/PuffShroom_puff1.png" },
			{ (Variant)"cols", (Variant)1 },
			{ (Variant)"rows", (Variant)1 },
			{ (Variant)"row", (Variant)0 },
			{ (Variant)"frames", (Variant)1 },
			{ (Variant)"spawn_min_active_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0, (Variant)0.0f }, (Variant)new GodotArray { (Variant)5, (Variant)0.2f } } },
			{ (Variant)"max_launched", (Variant)5 },
			{ (Variant)"duration_min", (Variant)20.0f },
			{ (Variant)"duration_max", (Variant)30.0f },
			{ (Variant)"system_duration", (Variant)20 },
			{ (Variant)"scale_min", (Variant)0.7f },
			{ (Variant)"scale_max", (Variant)1.1f },
			{ (Variant)"alpha", (Variant)0.9f },
			{ (Variant)"alpha_fade_from", (Variant)0.8f },
			{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.9f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.9f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
			/* `Field Away X 400 0`：轨道 `[低, 高, 时间]`，400 → 0 */
			{ (Variant)"away_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)400.0f, (Variant)400.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)1.0f } } },
			/* `Field Circle X [-100 100]`：每颗粒子抽一次区间里的常数 */
			{ (Variant)"circle_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)(-100.0f), (Variant)100.0f, (Variant)0.0f } } },
			{ (Variant)"shake_x", (Variant)1.0f },
			{ (Variant)"shake_y", (Variant)1.0f },
			{ (Variant)"offset_x", (Variant)offset_x },
			{ (Variant)"offset_y", (Variant)offset_y },
		};
	}

	/// <summary>
	/// 多嘴小蘑菇的八台浓烟发射器（东 / 南 / 北 / 西 + 四个斜向，偏移照 `GloomCloud.xml`）
	/// </summary>
	public static readonly Godot.Collections.Array<GodotDictionary> GLOOM_CLOUD_EMITTERS =
		new Godot.Collections.Array<GodotDictionary>
		{
			_gloom_emitter(40.0f, -5.0f),   // Gloom_East
			_gloom_emitter(0.0f, 28.0f),    // Gloom_South
			_gloom_emitter(0.0f, -48.0f),   // Gloom_North
			_gloom_emitter(-40.0f, -5.0f),  // Gloom_West
			_gloom_emitter(28.0f, 17.0f),   // Gloom_SouthEast
			_gloom_emitter(-28.0f, 17.0f),  // Gloom_SouthWest
			_gloom_emitter(34.0f, -34.0f),  // Gloom_NorthEast
			_gloom_emitter(-34.0f, -34.0f), // Gloom_NorthWest
		};

	/// <summary>
	/// 多嘴小蘑菇一团四连击的出膛 tick（原版 `mShootingCounter` 200 倒数 126 / 98 / 70 / 42）
	/// </summary>
	public static readonly Godot.Collections.Array<int> GLOOM_SHOT_TICKS = new Godot.Collections.Array<int> { 74, 102, 130, 158 };

	/// <summary>大喷菇的雾比伤害早 14 tick（原版 `UpdateShooting()`：射击计数 15 冒雾、1 结算）</summary>
	public const int FUME_CLOUD_LEAD_TICKS = 14;

	/// <summary>多嘴小蘑菇每团雾比对应伤害早 10 tick（原版计数 136/108/80/52 → 126/98/70/42）</summary>
	public const int GLOOM_CLOUD_LEAD_TICKS = 10;

	/// <summary>双向射手后向攻击框的右沿：原版 `mX + 16`</summary>
	public const float SPLIT_PEA_BACK_RECT_RIGHT = 16.0f;

	private const int FX_FUME_CLOUD = 0;
	private const int FX_GLOOM_CLOUD = 1;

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
	/// 边路补偿：三重射手站在最上 / 最下一行时，缺的那一侧不在空气里放空枪，
	/// 改成朝本行再打一颗（原版 `LaunchThreepeater()` 的 `aCompensateEdge`）。
	///
	/// 原版只在对战「新平衡」下打开，所以默认关、由模式方调；见 `PvpRules.apply_vs_plant_side()`。
	/// </summary>
	public bool edge_compensation = false;

	/// <summary>当前命中口径（原版 `GetDamageRangeFlags()`；对战里投手会补上 `DAMAGES_FLYING`）</summary>
	public int get_damage_flags()
	{
		return _damage_flags;
	}

	/// <summary>补几条命中口径（按位或）：对战「新平衡」下投手 += `DAMAGES_FLYING`，能打高空目标</summary>
	public void add_damage_flags(int flags)
	{
		_damage_flags |= flags;
	}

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
	/// 玉米投手的黄油 / 玉米粒是同一份 reanim 里的两条互斥轨道：原版 `Plant.cpp`（591 / 4050~4066）
	/// 用 `AssignRenderGroupToPrefix("Cornpult_butter", RENDER_GROUP_HIDDEN)` 在两者之间切换，
	/// R2GA 烘焙不带 render group，只能运行期按前缀压掉不要的那条（见 `ReanimAnimator.set_hidden_part_prefixes()`）
	/// </summary>
	public const string KERNELPULT_BUTTER_PREFIX = "Cornpult_butter";

	public const string KERNELPULT_KERNAL_PREFIX = "Cornpult_kernal";

	private static readonly string[] HIDE_BUTTER = { KERNELPULT_BUTTER_PREFIX };

	private static readonly string[] HIDE_KERNAL = { KERNELPULT_KERNAL_PREFIX };

	/// <summary>
	/// 这一发投手弹是不是黄油（起手时掷好，出膛那一拍按它选弹种 / 出膛点；原版 `Fire()` 同样在起手掷）
	/// </summary>
	private bool _lobbed_butter = false;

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

	/// <summary>待播的雾 / 粒子（秒）：与子弹分开排，因为原版雾比伤害早几拍</summary>
	private Godot.Collections.Array<float> _fx_times = new Godot.Collections.Array<float> {  };

	private Godot.Collections.Array<int> _fx_kinds = new Godot.Collections.Array<int> {  };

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

	/// <summary>
	/// 现在是不是「趴下的胆小菇」（原版 `mState == STATE_SCAREDYSHROOM_SCARED`）。
	///
	/// 只有趴稳那一档算矮植物（僵尸豌豆打不到），趴下 / 起身的半途照原版不算。
	/// </summary>
	public bool is_scared_down()
	{
		return _scare_state == ScareState.SCARED;
	}

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_bullet_id = new StringName(param("bullet", new StringName("pvz:pea")).AsString());
		_burst = Mathf.Max(param("burst", 1).AsInt32(), 1);
		_burst_interval = param("burst_interval", 0.25f).AsSingle();
		_burst_first_shot_ticks = Mathf.Max(param("burst_first_shot_ticks",
				BURST_FIRST_SHOT_TICKS).AsInt32(), 0);
		_replay_burst_anim = param("replay_burst_anim", true).AsBool();
		_shoot_fps = param("shoot_fps", DEFAULT_SHOOT_FPS).AsSingle();
		_damage_flags = param("damage_flags", DamageRangeFlags.GROUND).AsInt32();
		_attack_left = param("attack_left", ATTACK_LEFT).AsSingle();
		_attack_width = param("attack_width", 0.0f).AsSingle();
		_first_shot_ticks = Mathf.Max(param("first_shot_ticks", FIRST_SHOT_TICKS).AsInt32(), 0);
		var raw_muzzle = param("muzzle", default);
		if (raw_muzzle.VariantType == Variant.Type.Vector2)
		{
			_muzzle = raw_muzzle.AsVector2();
			_muzzle_absolute = true;
		}
		_foley = param("foley", "").AsString();
		_fume = param("fume", false).AsBool();
		_fume_damage = param("damage", 20).AsInt32();
		_gloom = param("gloom", false).AsBool();
		var raw_gloom_rect = param("gloom_rect", default);
		if (raw_gloom_rect.VariantType == Variant.Type.Rect2)
		{
			_gloom_rect = raw_gloom_rect.AsRect2();
		}
		_homing = param("homing", false).AsBool();
		_scaredy = param("scaredy", false).AsBool();
		_three_rows = param("three_rows", false).AsBool();
		_star = param("star", false).AsBool();
		_split_pea = param("split_pea", false).AsBool();
		_lobbed = param("lobbed", false).AsBool();
		var raw_butter = param("butter_bullet", default);
		if (raw_butter.VariantType == Variant.Type.StringName || raw_butter.VariantType == Variant.Type.String)
		{
			_butter_bullet = new StringName(raw_butter.AsString());
		}
		_butter_chance = param("butter_chance", 0.0f).AsSingle();
		var raw_butter_muzzle = param("butter_muzzle", default);
		if (raw_butter_muzzle.VariantType == Variant.Type.Vector2)
		{
			_butter_muzzle = raw_butter_muzzle.AsVector2();
		}
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
		// 原版 `PlantInitialize()` 的 `SEED_KERNELPULT`：上场的默认是「举玉米粒」，黄油整条藏掉
		if (_butter_bullet != "")
		{
			_set_butter_pose(false);
		}
	}

	public override void _Ready()
	{
		// 原版 `PlantInitialize()`：`mLaunchCounter = RandRangeInt(0, mLaunchRate)`（闭区间）
		// 香蒲是唯一例外 —— 写死 `mLaunchCounter = 51`、`mShootingCounter = 50`。
		// 出膛计数器（50）是从种下那一刻就开始跑的，第 19 tick 出手，所以首发是 **0.31 秒**后；
		// 它不是在等 `mLaunchCounter` 走完 51 tick 才起手（那会慢到 0.82 秒）。
		if (_homing)
		{
			_reload = ticks_to_seconds(51);
			_homing_has_fired = true;
			// 第 1 tick 的 `mLaunchCounter == 50` 会再 `FindTargetAndFire` 一次（重起动画、重置出膛计数），
			// 这一轮因此只有一颗；标记掉补射，别在同一帧排出第二颗。
			_homing_extra_fired = true;
			if (_has_homing_target())
			{
				_begin_shoot();
			}
			_pending.Add(ticks_to_seconds(_first_shot_ticks));
			_pending_back.Add(false);
			return;
		}
		int rate = definition != null ? definition.launch_rate : 150;
		_reload = ticks_to_seconds(_rng.RandiRange(0, Mathf.Max(rate, 0)));
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		var dt = (float)delta;
		_advance_scaredy(dt);
		_advance_pending(dt);
		_advance_fx(dt);
		// 原版两个计数器各走各的：`mLaunchCounter` 不因「还在出膛」而停
		_reload -= dt;
		if (_homing)
		{
			_maybe_fire_homing_extra();
		}
		if (_reload <= 0.0f)
		{
			_fire_beat();
		}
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
		if (!_scaredy)
		{
			return;
		}
		bool near = _has_zombie_nearby();
		if (_scare_state == ScareState.READY)
		{
			if (near)
			{
				_scare_state = ScareState.LOWERING;
				_scare_left = _role_seconds("scared", 10.0f / REANIM_FPS, 0.6f);
				play_action("scared", false, 10.0f / REANIM_FPS, Plant.SHORT_BLEND_SECONDS);
			}
		}
		else if (_scare_state == ScareState.LOWERING)
		{
			_scare_left -= delta;
			if (_scare_left <= 0.0f)
			{
				_scare_state = ScareState.SCARED;
				play_action("scaredidle", true, 1.0f, Plant.SHORT_BLEND_SECONDS);
			}
		}
		else if (_scare_state == ScareState.SCARED)
		{
			if (!near)
			{
				_scare_state = ScareState.RAISING;
				float raise_speed = _rng.RandfRange(7.0f, 12.0f) / REANIM_FPS;
				_scare_left = _role_seconds("grow", raise_speed, 0.6f);
				play_action("grow", false, raise_speed, Plant.SHORT_BLEND_SECONDS);
			}
		}
		else if (_scare_state == ScareState.RAISING)
		{
			_scare_left -= delta;
			if (_scare_left <= 0.0f)
			{
				_scare_state = ScareState.READY;
				plant.play_idle(Plant.TRANSITION_BLEND_SECONDS);
			}
		}
		if (_scare_state != ScareState.READY)
		{
			int rate = definition != null ? definition.launch_rate : 150;
			_reload = Mathf.Max(_reload, ticks_to_seconds(rate));
		}
	}

	/// <summary>
	/// 80x120 的椭圆范围（用内接矩形近似）里有没有僵尸；上下各容一行（僵王不限行）
	///
	/// 原版 `GetOvalRectOverlap()` 是二维椭圆 × 矩形，不能套 `rect_overlap()`（那只算横轴）。
	/// </summary>
	public bool _has_zombie_nearby()
	{
		var oval = new Rect2(plant.Position + SCAREDY_CENTER - SCAREDY_OVAL * 0.5f, SCAREDY_OVAL);
		foreach (Zombie zombie in get_zombies())
		{
			if (Mathf.Abs(zombie.lane - plant.lane) > 1 && !zombie.is_boss())
			{
				continue;
			}
			if (oval.Intersects(zombie.get_zombie_rect()))
			{
				return true;
			}
		}
		return false;
	}

	#endregion

	#region 内部

	/// <summary>
	/// 一个开火节拍：先重置倒计时，再找同行前方僵尸（没目标就白等一轮）
	/// </summary>
	public void _fire_beat()
	{
		int rate = definition != null ? definition.launch_rate : 150;
		// 原版 `mLaunchCounter = mLaunchRate - Sexy::Rand(15)`：`Rand(n)` 取 `[0, n)`，即减 0~14
		_reload = ticks_to_seconds(rate - _rng.RandiRange(0, 14));
		if (_scaredy && _scare_state != ScareState.READY)
		{
			return;
		}
		if (_gloom)
		{
			// 原版 `SEED_GLOOMSHROOM` 分支：3x3 圈里任一行有僵尸就喷；
			// `mShootingCounter = 200`，四团云分别在 74 / 102 / 130 / 158 tick 出手
			// （原版 126 / 98 / 70 / 42 倒数），伤害 126 / 98 / 70 / 42 各结算一次
			if (!_has_gloom_target())
			{
				return;
			}
			_begin_shoot();
			for (int index = 0; index < GLOOM_SHOT_TICKS.Count; index++)
			{
				_pending.Add(ticks_to_seconds(GLOOM_SHOT_TICKS[index]));
				_pending_back.Add(false);
				// 原版 `UpdateShooting()` 的云在伤害前 10 tick（计数 136/108/80/52 → 伤害 126/98/70/42）
				_schedule_fx(GLOOM_SHOT_TICKS[index] - GLOOM_CLOUD_LEAD_TICKS, FX_GLOOM_CLOUD);
			}
			return;
		}
		if (_homing)
		{
			// 原版香蒲不限行、不限前后：全场上只要还有能打的僵尸就发
			if (!_has_homing_target())
			{
				return;
			}
			_begin_shoot();
			_pending.Add(ticks_to_seconds(_first_shot_ticks));
			_pending_back.Add(false);
			_homing_extra_fired = false;
			_homing_has_fired = true;
			return;
		}
		if (_split_pea)
		{
			_begin_split_pea_shot();
			return;
		}
		if (_star)
		{
			if (!_has_star_target())
			{
				return;
			}
			_begin_shoot();
			_pending.Add(ticks_to_seconds(_first_shot_ticks));
			_pending_back.Add(false);
			return;
		}
		if (_three_rows)
		{
			// 原版 `LaunchThreepeater()`：本行看得到僵尸就三颗一起打（上下两行同行有僵尸才打，
			// 但**动画**是三个头一起播 —— 这里同样一次播三个头的射击）
			if (!_has_row_target())
			{
				return;
			}
		}
		else
		{
			// 投手同样要先在节拍上找到目标：原版 `FindTargetAndFire()` 开头就是
			// `if (FindTargetZombie(...) == nullptr) return;`，没目标连射击动画都不起。
			// 「没目标也抛」只发生在**出膛那一拍**（`mShootingCounter == 1` 的 `Fire(nullptr)`，
			// 落点按 700 兜底）—— 那是这一拍找到过目标、出膛前目标又死了的情况，
			// 由 `_spawn_lobbed()` 按 null 目标处理，不在这里放行。
			if (!_has_target())
			{
				return;
			}
		}
		// 原版 `FindTargetAndFire()` 起手 `StartBlend(20)`（分层是头层、单场景是整株）
		// 投手同一拍就掷黄油（Plant.cpp 4050~4066 的渲染组切换在 `Fire()` 之前），
		// 出手时不再现掷 —— 否则「举黄油」的姿势会比弹种晚 0.3 秒才出现
		if (_lobbed && _butter_bullet != "")
		{
			_lobbed_butter = _butter_chance > 0.0f && _rng.Randf() < _butter_chance;
			_set_butter_pose(_lobbed_butter);
		}
		_begin_shoot();
		if (_fume && !_gloom)
		{
			// 原版：雾在射击计数 15（出膛前 14 tick）撒出，伤害在出膛那一拍
			_schedule_fx(Mathf.Max(_first_shot_ticks - FUME_CLOUD_LEAD_TICKS, 0), FX_FUME_CLOUD);
		}
		for (int index = 0; index < _burst; index++)
		{
			float delay = ticks_to_seconds(_first_shot_ticks);
			if (_burst > 1)
			{
				delay = ticks_to_seconds(_burst_first_shot_ticks) + index * _burst_interval;
			}
			_pending.Add(delay);
			_pending_back.Add(false);
		}
	}

	/// <summary>
	/// 双向射手：前 / 后两个头各判各的目标、各播各的射击
	///
	/// 原版 `UpdateShooter()` 的 `SEED_SPLITPEA` 分支：前脑在第 26 tick、后脑在第 1 / 26 tick 各开一次火；
	/// 这里按一拍各出一颗（前向一颗、后向一颗），差异记在 `docs/模块/植物.md`。
	/// </summary>
	public void _begin_split_pea_shot()
	{
		bool forward = find_zombie_in_rect(get_attack_rect(), _damage_flags) != null;
		bool backward = find_zombie_in_rect(get_back_attack_rect(), _damage_flags) != null;
		if (!forward && !backward)
		{
			return;
		}
		if (forward)
		{
			_begin_shoot();
		}
		if (backward)
		{
			plant.play_back_shoot(_shoot_fps / REANIM_FPS, Plant.TRANSITION_BLEND_SECONDS);
		}
		float delay = ticks_to_seconds(_first_shot_ticks);
		if (forward)
		{
			_pending.Add(delay);
			_pending_back.Add(false);
		}
		if (backward)
		{
			// 原版后脑一拍两发：`mShootingCounter` 在第 26 / 1 tick 各开一次火
			_pending.Add(delay);
			_pending_back.Add(true);
			_pending.Add(ticks_to_seconds(_first_shot_ticks * 2));
			_pending_back.Add(true);
		}
	}

	/// <summary>
	/// 起手一次射击动作（回待机由状态机的 `shoot → idle` 逻辑时钟负责，不再等动画信号）
	/// </summary>
	public void _begin_shoot()
	{
		plant.play_shoot(_shoot_fps / REANIM_FPS, Plant.TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 某角色按给定倍速播完要几秒（按动画资源时长折算；读不到用 [param fallback]）
	/// </summary>
	public float _role_seconds(StringName role, float speed, float fallback)
	{
		if (definition == null || plant == null)
		{
			return fallback;
		}
		float clip = plant.clip_seconds(definition.get_animation_name(role));
		if (clip <= 0.0f)
		{
			return fallback;
		}
		return clip / Mathf.Max(speed, 0.01f);
	}

	/// <summary>
	/// 推进待发子弹：到点就出一颗
	/// </summary>
	public void _advance_pending(float delta)
	{
		if (_pending.Count == 0)
		{
			return;
		}
		for (int index = _pending.Count - 1; index >= 0; index--)
		{
			_pending[index] -= delta;
			if (_pending[index] > 0.0f)
			{
				continue;
			}
			bool back = index < _pending_back.Count && _pending_back[index];
			_pending.RemoveAt(index);
			if (index < _pending_back.Count)
			{
				_pending_back.RemoveAt(index);
			}
			_spawn_bullet(back);
		}
	}

	/// <summary>
	/// 排一团雾：和子弹分开计时，负数按 0 算（不早于起手那一拍）
	/// </summary>
	public void _schedule_fx(int ticks, int kind)
	{
		_fx_times.Add(ticks_to_seconds(Mathf.Max(ticks, 0)));
		_fx_kinds.Add(kind);
	}

	/// <summary>
	/// 推进待播的雾：到点就撒
	/// </summary>
	public void _advance_fx(float delta)
	{
		for (int index = _fx_times.Count - 1; index >= 0; index--)
		{
			_fx_times[index] -= delta;
			if (_fx_times[index] > 0.0f)
			{
				continue;
			}
			int kind = index < _fx_kinds.Count ? _fx_kinds[index] : FX_FUME_CLOUD;
			_fx_times.RemoveAt(index);
			if (index < _fx_kinds.Count)
			{
				_fx_kinds.RemoveAt(index);
			}
			_spawn_fx(kind);
		}
	}

	/// <summary>
	/// 撒雾：大喷菇一团往前飘，多嘴小蘑菇四个方向各一团
	/// </summary>
	public void _spawn_fx(int kind)
	{
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var muzzle = plant.Position + (_muzzle_absolute
				? _muzzle : plant.get_attachment_offset(_muzzle));
		if (kind == FX_GLOOM_CLOUD)
		{
			_spawn_gloom_clouds(parent, muzzle);
			return;
		}
		TodParticle.spawn(parent, muzzle, FUME_CLOUD);
	}

	/// <summary>
	/// 出一颗子弹：挂到植物同一层（战场层），同一行里后加的节点画在上面
	///
	/// 出膛这一刻照原版 `Plant::Fire()`：算当前豌豆口 → `FOLEY_THROW` → 寒冰再加
	/// `FOLEY_SNOW_PEA_SPARKLES` + 枪口白雾 → 生成子弹。双发的第二颗同样走这里。
	/// </summary>
	public void _spawn_bullet(bool back = false)
	{
		if (!is_active())
		{
			return;
		}
		if (_star)
		{
			_spawn_stars();
			return;
		}
		if (back)
		{
			_spawn_back_pea();
			return;
		}
		if (_three_rows)
		{
			_spawn_three_rows();
			return;
		}
		if (_lobbed)
		{
			_spawn_lobbed();
			return;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var muzzle = plant.Position + (_muzzle_absolute
				? _muzzle : plant.get_attachment_offset(_muzzle));
		// 多嘴小蘑菇也带 `fume` 标记（浓烟系），判定必须排在 `_fire_fume` 之前，否则只会喷一行
		if (_gloom)
		{
			_fire_gloom(muzzle);
			return;
		}
		if (_fume)
		{
			_fire_fume(muzzle);
			return;
		}
		if (_homing)
		{
			_spawn_homing(muzzle);
			return;
		}
		_play_throw_sound();
		if (_bullet_id == new StringName("pvz:snowpea"))
		{
			_play_snow_pea_flash(parent, muzzle);
		}
		var bullet = BulletRegistry.spawn(ModLoader.Instance.registries, _bullet_id,
				muzzle, Entity.Faction.PLANT, plant, 0, null, plant.get_bullet_shadow_y());
		if (bullet == null)
		{
			Log.Warn($"植物射击：子弹 {_bullet_id} 建不出来（{plant.id}）");
			return;
		}
		bullet.set_cell(plant.lane);
		parent.AddChild(bullet);
		// 原版双发在第 26 tick 出第一颗、第 25 tick **重起**一次头层 `anim_shooting`
		// （`mShootingCounter` 走到 25 时又设一遍），所以有第二个前冲；单发不重播。
		if (_burst > 1 && _replay_burst_anim && _pending.Count > 0)
		{
			_begin_shoot();
		}
	}

	/// <summary>
	/// 这一拍有没有可打的目标
	///
	/// 传送门关的豌豆 / 双发只看「隔门可见」（原版 `FindTargetZombie()` 的 `needPortalCheck`
	/// 是**替代**本行攻击框，不是兜底），判定在 `has_attack_target()` 里。
	/// </summary>
	public bool _has_target()
	{
		return has_attack_target(get_attack_rect(), _damage_flags);
	}

	/// <summary>
	/// 玉米投手换手：`on = true` 举黄油（藏玉米粒轨道），`false` 举玉米粒（藏黄油轨道）
	///
	/// 对应原版 `Plant.cpp` 591 / 4053~4064 的 `AssignRenderGroupToPrefix`：同一条 `shooting`
	/// 动画里两条轨道都有关键帧，原版靠 render group 只画一条；R2GA 烘焙丢了 render group，
	/// 这里按前缀把那一条按住（见 `ReanimAnimator.set_hidden_part_prefixes()`）。
	/// 黄油那一发之后的姿势会一直保持到下一发起手（原版 `STATE_KERNELPULT_BUTTER` 同样如此）。
	/// </summary>
	public void _set_butter_pose(bool on)
	{
		if (plant == null || plant.animator == null)
		{
			return;
		}
		plant.animator.set_hidden_part_prefixes(on ? HIDE_KERNAL : HIDE_BUTTER);
	}

	/// <summary>
	/// 投手：出膛那一刻才找目标（原版 `Fire(nullptr)` → `FindTargetZombie()`），
	/// 按目标框现算抛物线；玉米投手另有 25% 概率把这一发换成黄油。
	///
	/// 落点只在这个瞬间定一次：目标之后往前走，弹也照旧落在原处（原版同样不追踪）。
	/// </summary>
	public void _spawn_lobbed()
	{
		var target = find_zombie_in_rect(get_attack_rect(), _damage_flags);
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		StringName bullet_id = _bullet_id;
		var muzzle = plant.Position + _muzzle;
		if (_lobbed_butter)
		{
			bullet_id = _butter_bullet;
			muzzle = plant.Position + _butter_muzzle;
			// 姿势在起手那一拍已经换成「举黄油」（见 `_update()`），这里只管出膛
		}
		_play_throw_sound();
		var bullet = BulletRegistry.create(ModLoader.Instance.registries, bullet_id,
				Entity.Faction.PLANT, plant);
		if (bullet == null)
		{
			Log.Warn($"投手：子弹 {bullet_id} 建不出来（{plant.id}）");
			return;
		}
		bullet.set_cell(plant.lane);
		parent.AddChild(bullet);
		BattleMap map = plant.find_battle_map();
		Callable ground_delta = default;
		if (map != null)
		{
			float origin_ground = map.get_zombie_y(muzzle.X, plant.lane);
			ground_delta = Callable.From<float, float>(x =>
					map.get_zombie_y(x, plant.lane) - origin_ground);
		}
		// 抛物线要飞 1.2 秒，目标在这段时间里还在往左走：落点按「它的行走速度 × 飞行时间」
		// 提前收到僵尸当前位置之前（原版 `ZombieTargetLeadX(50)` 只按 0.5 秒提前，屋顶上会偏）
		var aim_rect = new Rect2(new Vector2(LOB_NO_TARGET_X, plant.Position.Y), Vector2.Zero);
		if (target != null)
		{
			aim_rect = target.get_zombie_rect();
			aim_rect.Position = new Vector2(aim_rect.Position.X
					- target.get_walk_speed_per_second() * Bullet.LOB_FLIGHT_SECONDS, aim_rect.Position.Y);
		}
		bullet.launch_lobbed(muzzle, aim_rect, ground_delta, plant.get_bullet_shadow_y());
	}

	/// <summary>
	/// 三重射手：本行 / 上一行 / 下一行里任一有目标就打（原版 `LaunchThreepeater()`）
	/// </summary>
	public bool _has_row_target()
	{
		var rect = get_attack_rect();
		int[] offsets = { 0, -1, 1 };
		foreach (int offset in offsets)
		{
			int lane = plant.lane + offset;
			if (!plant.can_shoot_lane(lane))
			{
				continue;
			}
			if (_find_zombie_in_lane(rect, lane) != null)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 指定行里最靠前的僵尸（不能直接用 `find_zombie_in_rect()`：它写死只找本行）
	/// </summary>
	public Zombie _find_zombie_in_lane(Rect2 rect, int lane)
	{
		Zombie best = null;
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != lane && !zombie.is_boss())
			{
				continue;
			}
			if (!zombie.effected_by_damage(_damage_flags))
			{
				continue;
			}
			if (rect_overlap(rect, zombie.get_zombie_rect()) < 0.0f)
			{
				continue;
			}
			if (best == null
					|| zombie.get_zombie_rect().Position.X < best.get_zombie_rect().Position.X)
			{
				best = zombie;
			}
		}
		return best;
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
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var muzzle = plant.Position + (_muzzle_absolute
				? _muzzle : plant.get_attachment_offset(_muzzle));
		_play_throw_sound();
		// 下、中、上三颗（原版 head1 = 下一行、head2 = 本行、head3 = 上一行）
		int[] offsets = { 1, 0, -1 };
		foreach (int offset in offsets)
		{
			int lane = plant.lane + offset;
			int direction = offset < 0 ? 0 : 1;
			if (!plant.can_shoot_lane(lane))
			{
				// 边路补偿（原版 `aCompensateEdge`）：缺的那一路改打本行，不浪费这一枪
				if (offset == 0 || !edge_compensation)
				{
					continue;
				}
				lane = plant.lane;
				direction = 0;
			}
			var bullet = BulletRegistry.create(ModLoader.Instance.registries, _bullet_id,
					Entity.Faction.PLANT, plant);
			if (bullet == null)
			{
				Log.Warn($"三重射手：子弹 {_bullet_id} 建不出来（{plant.id}）");
				return;
			}
			bullet.set_cell(lane);
			parent.AddChild(bullet);
			if (offset != 0 && lane != plant.lane)
			{
				// 侧向弹道：上 = 0（velY 取负）、下 = 1（velY 取正）
				bullet.set_motion_override("threepeater");
			}
			bullet.launch(muzzle, direction, null, plant.get_bullet_shadow_y(lane));
		}
	}

	/// <summary>
	/// 杨桃：五个方向各一颗（原版 `StarFruitFire()`），出膛点 `(mX + 25, mY + 25)`
	///
	/// 斜飞的星星会换行：把战场格高传给子弹，让它每帧按 y 反算 `lane`。
	/// </summary>
	public void _spawn_stars()
	{
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var muzzle = plant.Position + _muzzle;
		BattleMap map = plant.find_battle_map();
		_play_throw_sound();
		for (int index = 0; index < 5; index++)
		{
			var bullet = BulletRegistry.create(ModLoader.Instance.registries, _bullet_id,
					Entity.Faction.PLANT, plant);
			if (bullet == null)
			{
				Log.Warn($"杨桃：子弹 {_bullet_id} 建不出来（{plant.id}）");
				return;
			}
			bullet.set_cell(plant.lane);
			parent.AddChild(bullet);
			if (map != null)
			{
				float top = map.grid_to_pixel(0, 0).Y;
				bullet.set_star_grid(top, map.cell_height, map.rows);
			}
			bullet.launch(muzzle, index, null, plant.get_bullet_shadow_y());
		}
	}

	/// <summary>
	/// 双向射手后脑：往左打的一颗（原版 `WEAPON_SECONDARY` 的出膛点 = 豌豆口向左 91 px）
	/// </summary>
	public void _spawn_back_pea()
	{
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var muzzle = plant.Position + plant.get_attachment_offset(SPLIT_PEA_BACK_MUZZLE);
		_play_throw_sound();
		var bullet = BulletRegistry.spawn(ModLoader.Instance.registries, _bullet_id,
				muzzle, Entity.Faction.PLANT, plant, 0, null, plant.get_bullet_shadow_y());
		if (bullet == null)
		{
			Log.Warn($"双向射手：子弹 {_bullet_id} 建不出来（{plant.id}）");
			return;
		}
		bullet.set_cell(plant.lane);
		bullet.set_motion_override("backwards");
		parent.AddChild(bullet);
		bullet.launch(muzzle);
	}

	/// <summary>
	/// 杨桃的索敌：本行 ±2、半径内任意僵尸（原版逐个方向判，这里合成一个圆）
	/// </summary>
	public bool _has_star_target()
	{
		var center = plant.Position + new Vector2(40.0f, 40.0f);
		foreach (Zombie zombie in get_zombies())
		{
			if (!zombie.effected_by_damage(_damage_flags))
			{
				continue;
			}
			if (Mathf.Abs(zombie.lane - plant.lane) > 2 && !zombie.is_boss())
			{
				continue;
			}
			if (distance_to_rect(center, zombie.get_zombie_rect()) > STAR_RANGE)
			{
				continue;
			}
			return true;
		}
		return false;
	}

	/// <summary>
	/// 后向攻击框（原版 `GetPlantAttackRect(WEAPON_SECONDARY)`：`Rect(0, mY, mX + 16, mHeight)`）
	///
	/// 左沿压到棋盘 0，右沿只到植物本体右 16 px，不是按 `_attack_left` 推
	/// </summary>
	public Rect2 get_back_attack_rect()
	{
		return new Rect2(plant.Position + new Vector2(-plant.Position.X, 0.0f),
				new Vector2(plant.Position.X + SPLIT_PEA_BACK_RECT_RIGHT, CELL_HEIGHT));
	}

	/// <summary>
	///
	/// 2U = `HITS_SHIELD_AND_BODY`：铁网门和本体各吃满额，所以气泡能穿门。
	/// </summary>
	public void _fire_fume(Vector2 _muzzle)
	{
		// 雾已由 `_spawn_fx()` 提前 14 tick 撒出，这一拍只结算伤害
		var rect = get_attack_rect();
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != plant.lane)
			{
				continue;
			}
			if (!zombie.effected_by_damage(_damage_flags))
			{
				continue;
			}
			if (rect_overlap(rect, zombie.get_zombie_rect()) <= 0.0f)
			{
				continue;
			}
			zombie.take_damage(DamageKeys.create(_fume_damage, plant,
					(int)Entity.DamageFlag.HITS_SHIELD_AND_BODY, DamageKeys.TYPE_NORMAL));
		}
		_fume_hit_grid_item();
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(FUME_SOUND));
	}

	/// <summary>
	/// 浓烟顺带打掉本行前方 1~3 格里的**第一个**格子物件（墓碑 / 召唤墓碑 / 靶子 / 骷髅堆）。
	///
	/// 出处：原作 `Plant::DoRowAreaDamage()`（TV `Plant.cpp` 2000-2021）里只给大喷菇开的分支 ——
	/// 僵尸照常先结算（同函数 1994 行），然后从 `PixelToGridX(mX)+1` 逐格找到 +3，
	/// 命中第一个 `GridItem::IsPlantAttackTarget()` 的就 `TakeDamage(theDamage, theDamageFlags)` 并 `return`。
	/// `IsPlantAttackTarget()` 在 VS 里认墓碑 / 埋骨堆 / 靶子（`GridItem.cpp` 388-399），所以“浓烟只结算僵尸”
	/// 是**本作曾经的缺口**，不是原版口径。多嘴小蘑菇不走这条（原作里它落在下面的通用格物件循环，
	/// 靠 3x3 攻击框 + 上下各一行的判定）。
	///
	/// 本作没有 VS 物件层，等价物是挂在 [constant IBulletTarget.GROUP] 里的 `PvpGraveWard` / `PvpTarget`；
	/// 组为空时（非对战关卡）零开销。
	/// </summary>
	private void _fume_hit_grid_item()
	{
		SceneTree tree = plant.GetTree();
		if (tree == null || tree.GetNodeCountInGroup(IBulletTarget.GROUP) == 0)
		{
			return;
		}
		float origin = plant.Position.X;
		Entity best = null;
		float best_dx = float.MaxValue;
		foreach (Node node in tree.GetNodesInGroup(IBulletTarget.GROUP))
		{
			if (node is not Entity target || node is not IBulletTarget hittable || !target.is_alive())
			{
				continue;
			}
			if (target.lane != plant.lane)
			{
				continue;
			}
			Rect2 rect = hittable.get_bullet_rect();
			float dx = rect.Position.X - origin;
			// 只打前方、且不超过 3 格（原作 `aDist <= 3`）
			if (dx <= 0.0f || dx > CELL_WIDTH * 3.0f)
			{
				continue;
			}
			if (dx < best_dx)
			{
				best = target;
				best_dx = dx;
			}
		}
		best?.take_damage(DamageKeys.create(_fume_damage, plant,
				(int)Entity.DamageFlag.HITS_SHIELD_AND_BODY, DamageKeys.TYPE_NORMAL));
	}

	#region 多嘴小蘑菇 / 猫尾草

	/// <summary>
	/// 多嘴小蘑菇的 3x3 攻击框（板坐标）
	/// </summary>
	public Rect2 get_gloom_attack_rect()
	{
		return new Rect2(plant.Position + _gloom_rect.Position, _gloom_rect.Size);
	}

	/// <summary>
	/// 3x3 圈里（上下各一行）有没有能打的僵尸
	/// </summary>
	public bool _has_gloom_target()
	{
		var rect = get_gloom_attack_rect();
		foreach (Zombie zombie in get_zombies())
		{
			if (!zombie.is_boss() && Mathf.Abs(zombie.lane - plant.lane) > 1)
			{
				continue;
			}
			if (!zombie.effected_by_damage(_damage_flags))
			{
				continue;
			}
			if (rect_overlap(rect, zombie.get_zombie_rect()) < 0.0f)
			{
				continue;
			}
			return true;
		}
		return false;
	}

	/// <summary>
	/// 多嘴小蘑菇开喷：3x3 圈里每只 20（`DoRowAreaDamage(20, 2U)`，穿盾）
	///
	/// 原版 `Fire()` 的这一支只做 `DoRowAreaDamage`，**不播 `FOLEY_FUME`**（那是大喷菇专有），
	/// 浓烟由 `UpdateShooting()` 在伤害前 10 tick 另挂。
	/// </summary>
	public void _fire_gloom(Vector2 muzzle)
	{
		// 八向浓烟已由 `_spawn_fx()` 每团提前 10 tick 撒出，这一拍只结算伤害
		var rect = get_gloom_attack_rect();
		foreach (Zombie zombie in get_zombies())
		{
			if (!zombie.is_boss() && Mathf.Abs(zombie.lane - plant.lane) > 1)
			{
				continue;
			}
			if (!zombie.effected_by_damage(_damage_flags))
			{
				continue;
			}
			// 原版 `GetRectOverlap(...) > 0` 才算命中（贴边不算）
			if (rect_overlap(rect, zombie.get_zombie_rect()) <= 0.0f)
			{
				continue;
			}
			zombie.take_damage(DamageKeys.create(_fume_damage, plant,
					(int)Entity.DamageFlag.HITS_SHIELD_AND_BODY, DamageKeys.TYPE_NORMAL));
		}
	}

	/// <summary>
	/// 八台浓烟发射器：原版 `AddAttachedParticle(mX + 40, mY + 40, …, PARTICLE_GLOOMCLOUD)`，
	/// 每台只负责一个方向的 `EmitterOffsetX/Y`（见 [constant GLOOM_CLOUD_EMITTERS]）
	/// </summary>
	public void _spawn_gloom_clouds(Node parent, Vector2 muzzle)
	{
		foreach (GodotDictionary data in GLOOM_CLOUD_EMITTERS)
		{
			TodParticle.spawn(parent, muzzle, data);
		}
	}

	/// <summary>
	/// 香蒲：全场还有没有能打的僵尸（不限行）
	/// </summary>
	public bool _has_homing_target()
	{
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.effected_by_damage(_damage_flags))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 香蒲挑目标：优先打飞行僵尸（原版权重给飞行 +10000），同档取离**植株中心** `(mX+40, mY+40)`
	/// 最近的那只（原版 `FindTargetZombie()` 的 cattail 分支；距离量到受击框中心，不是打到框边）
	/// </summary>
	public Zombie _find_homing_target(Vector2 muzzle)
	{
		Vector2 origin = plant.Position + CATTAIL_WEIGHT_CENTER;
		Zombie best = null;
		float best_distance = Mathf.Inf;
		bool best_flying = false;
		foreach (Zombie zombie in get_zombies())
		{
			if (!zombie.effected_by_damage(_damage_flags))
			{
				continue;
			}
			bool flying = zombie.is_flying();
			if (best != null && best_flying && !flying)
			{
				continue;
			}
			Vector2 center = zombie.get_zombie_rect().GetCenter();
			float distance = origin.DistanceTo(center);
			if ((flying && !best_flying) || distance < best_distance)
			{
				best_distance = distance;
				best_flying = flying;
				best = zombie;
			}
		}
		return best;
	}

	/// <summary>
	/// 香蒲补射：原版 `mLaunchCounter == 50` 时再打一发（下一拍前 19 tick 出手）
	/// </summary>
	public void _maybe_fire_homing_extra()
	{
		if (!_homing_has_fired || _homing_extra_fired || _reload <= 0.0f
				|| _reload > CATTAIL_EXTRA_LEAD_SECONDS)
		{
			return;
		}
		if (!_has_homing_target())
		{
			return;
		}
		_homing_extra_fired = true;
		_begin_shoot();
		_pending.Add(ticks_to_seconds(_first_shot_ticks));
		_pending_back.Add(false);
	}

	/// <summary>
	/// 香蒲开火：发一颗追踪尖刺；`lane` 先按目标行摆，追踪途中会飞过去
	/// </summary>
	public void _spawn_homing(Vector2 muzzle)
	{
		var target = _find_homing_target(muzzle);
		if (target == null)
		{
			return;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		_play_throw_sound();
		var bullet = BulletRegistry.create(ModLoader.Instance.registries, _bullet_id,
				Entity.Faction.PLANT, plant);
		if (bullet == null)
		{
			Log.Warn($"猫尾草：子弹 {_bullet_id} 建不出来（{plant.id}）");
			return;
		}
		/* 出膛行 = 植株这一行（原版 `AddProjectile(..., theRow)`），飞行中逐帧按 y 换行 */
		bullet.set_cell(plant.lane);
		parent.AddChild(bullet);
		/* 原版 `mShadowY = GridToPixelY(gridX, mRow) + 67`：影子从**植株这一行**起算，
		   之后跟着弹体升降（`Projectile::UpdateNormalMotion()` 里 `mShadowY += mVelY`） */
		bullet.launch(muzzle, 0, target, plant.get_bullet_shadow_y());
	}

	#endregion

	/// <summary>
	/// 开火音效（原版 `FOLEY_THROW` 四元素采样随机；小喷菇 / 大喷菇各用专属音效）
	/// </summary>
	public void _play_throw_sound()
	{
		string path = _foley;
		if (path == "")
		{
			path = THROW_FOLEYS[_rng.RandiRange(0, THROW_FOLEYS.Count - 1)];
		}
		// 两段采样在同一个 FoleyType 下共享 0.1 秒限流（`play_foley()` 的 gate_key）
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(path), 0.0f, "foley_throw");
	}

	/// <summary>
	/// 寒冰射手出膛的冷气：`FOLEY_SNOW_PEA_SPARKLES` + 枪口白雾 + 小白点
	/// </summary>
	public void _play_snow_pea_flash(Node parent, Vector2 muzzle)
	{
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(SNOW_PEA_SPARKLES));
		if (parent == null)
		{
			return;
		}
		var at = muzzle + SNOW_PEA_PUFF_OFFSET;
		TodParticle.spawn(parent, at, SNOW_PEA_PUFF);
		TodParticle.spawn(parent, at, SNOW_PEA_BITS);
	}

	/// <summary>
	/// 攻击框：从植物右侧 [param _attack_left] 处起，宽 [param _attack_width]
	/// （&lt;=0 时照原版 `GetPlantAttackRect()` 默认分支给满 `BOARD_WIDTH`=800，会越过棋盘右沿到 `mX+860`）
	/// </summary>
	public Rect2 get_attack_rect()
	{
		float width = _attack_width > 0.0f ? _attack_width : BOARD_WIDTH;
		return new Rect2(plant.Position + new Vector2(_attack_left, 0.0f),
				new Vector2(width, CELL_HEIGHT));
	}

	/// <summary>
	/// 播一个动作（没有该动作时静默返回 false）
	///
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		if (definition == null || plant == null)
		{
			return false;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == new StringName(""))
		{
			return false;
		}
		return plant.play_animation(anim_name, loop, speed, blend_seconds);
	}

	#endregion
}
