using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一次性原版粒子系统（`Sexy.TodLib::TodParticleSystem` 的简化版）：播完自己 `queue_free()`。
///
/// 与 `PlantingEffect`（`src/battle/plant/planting_effect.gd`）同一套口径 —— 参数逐项照原版
/// `.xml`，**原版 tick 100 次/秒**。`.xml` 里的量都是「每 tick」口径（原版 `SpawnParticle()` 拿到
/// 后统一 ×0.01 写进 `mVelocity` / `mSpinPosition`），折成本作的「每秒」单位是：
///   · `LaunchSpeed` → px/秒（数值不变：0.01 px/tick × 100 tick/秒）；
///   · `ParticleSpinSpeed` → 度/秒（同前，数值不变）；
///   · `Acceleration` → px/秒²，**×100**（每 tick 加 0.01a px/tick = 每 tick 加 a px/秒 = a × 100 px/秒²）。
///     漏掉这个 ×100 重力会小两个数量级，掉头 / 掉胳膊 / 掉头盔的粒子会一路往上飘出屏幕；
///   · `LaunchAngle` 单位是度，`0` = 正下方（方向 = `(sin θ, cos θ)`，180° 即正上方）；
///   · `Friction` 每 tick 先把速度乘 `1 - f`，再加速度；
///   · `SystemAlpha "1,95 0,100"` → 前 95% 全不透明，最后 5% 线性淡到 0；
///   · 每颗粒子开局随机定格一帧（原版没开 `Animated`）。
///
/// 命中溅射那批 emitter 还用到四个可选键（旧调用方不给时行为不变）：
///   · `random_angle`：原版 `LaunchAngle` 恒 0 时按圆发射器随机取 0~360°；
///   · `count_min` / `count_max`：`SpawnMinActive [6 10]` 这种区间撒点；
///   · `scale_start_min/max` + `scale_ramp_ticks`：`ParticleScale [.4 .6] [.8 1.2]`
///     这类从起始区间长到 `scale_min/max` 的轨道（`scale_ramp_ticks` 省略时按整段寿命）；
///   · `alpha`：`ParticleAlpha .9,70 0` 这类**恒定**不透明度（寿命短于轨道起点时不会淡出），
///     与 `alpha_fade_from`（`SystemAlpha` 轨道）相乘。
///
/// 比种植特效多出来的两样（`ZombieHead.xml` / `ZombieArm.xml` 用到）：
///   · `ground_y`（原版 `GroundConstraint`）：粒子掉到这个本地 y 就停在地面；
///   · `bounce` / `collision_spin_min/max`（原版 `CollisionReflect` / `CollisionSpin`）：
///     落地反弹系数与落地后的自转（度/秒，同样 ×0.01 转弧度/tick）。
///
/// 铺草皮粒子（`SodRoll.xml`）再补四样持续发射器的键（旧调用方不给时行为不变）：
///   · `spawn_rate` / `spawn_rate_end`：`SpawnRate 200 100` = 每秒 200→100 个，按 0.01 积到每 tick；
///   · `box_x` / `box_y`：`EmitterBoxX` / `EmitterBoxY`，[min,max] 或
///     [起点min,起点max,终点min,终点max]，按系统进度插值后随机取点；
///   · `system_position_x` / `system_position_y`：`SystemPosition` 的 [起点,终点]，
///     整个系统随铺草皮向前移动；
///   · `particle_alpha_fade_from`：`ParticleAlpha 1,70 0` 的每颗粒子淡出起点。
///
/// 发光类（`Starburst.xml` 那种）再加两个键：
///   · `additive`：原版 `Additive`，走加色混合；
///   · `tint`：原版 `ParticleRed/Green/Blue` 折成一个恒色（缺省白）。
///
/// 战利品光芒那支（`Award.xml`）早期补了四样：
///   · `spawn_min_active`：`SpawnMinActive 15,0 30,20 45,40` 这种「时间轴保底数量」，
///     每个 tick 把存活数补到当前档位（原版就是一直补，不是一次性撒一把）；**按 tick 的简化写法**，
///     原版轨道是百分比，新代码用下面的 `spawn_min_active_track`；
///   · `even_spacing`：原版 `EmitterType CircleEvenSpacing`，按槽位均匀分角度、再抖一点；
///   · `particle_alpha_fade_in`：`ParticleAlpha 0 1,20 1,90 0` 开头的「淡入」段；
///   · `spin_start`：`ParticleSpinAngle 270` 这种固定初始角度（`RandomLaunchSpin 0` 时用）。
///
/// 上面那套「按 tick 数」的键是早期简写，跟原版轨道语义不完全等价。所以补三条**原版轨道原语**
/// （`Definition.cpp::DefinitionReadFloatTrackField` / `FloatTrackEvaluate`）：
///   · `scale_track`：`[[值, 进度, 曲线]]`，进度 = **该粒子寿命的百分比**（0~1），
///     曲线 `ease_in`（= t²）/ `ease_out`（= 2t-t²）/ `linear` / `constant`；
///     `ParticleScale .4 EaseIn 10,10` 就是 `[[0.4, 0.0, "ease_in"], [10.0, 0.1]]`；
///   · `alpha_track`：同上语义，作用在 `ParticleAlpha` 上（`alpha` / 两个 fade 键的替代品）；
///   · `spawn_min_active_track`：同上语义，但进度是 **系统寿命的百分比**，
///     值是小数（原版取整），所以「1→4 在 20% 里长开」会一档一档补出来。
///   三者在场时优先于对应的旧键；旧键不动，别处的发射器照旧。
///
/// 还有一个键 `follow`：一个返回 `Vector2` 的 `Callable`，每帧把整个系统挪到那个点
/// （原版 `AttachParticle()` —— 战利品被点开后飞向棋盘中心，光芒得跟着走）。
///
/// 绘制：`draw_set_transform()` + `draw_texture_rect_region()`，挂在实体层（原版板坐标），
/// `z_index` 默认压在植物 / 僵尸之上（原版 `RENDER_LAYER_TOP`）。
///
/// 移植自 `src/core/particle/tod_particle.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class TodParticle : Node2D
{
	/// <summary>
	/// 原版粒子系统的刷新率（`TodParticle` 每 tick 更新一次；这里全部换成秒，
	/// 只在把 `.xml` 的 tick 口径换成秒时用得到）
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 画在所有行实体之上（`RENDER_LAYER_TOP`，与 `PlantingEffect.Z_INDEX` 同值）。
	/// 取 4000 是 Dream 的顶层基准：行实体最高 `5 * 50 + 45 = 295`，留足余量。
	/// </summary>
	public const int DEFAULT_Z_INDEX = 4000;

	private GodotDictionary _definition = new GodotDictionary {  };

	/// <summary>
	/// 本次播的音效路径（空 = 不播）
	/// </summary>
	private string _foley = "";

	private Texture2D _texture = null;

	private Vector2 _cel_size = Vector2.One;

	private Godot.Collections.Array<Rect2> _regions = new Godot.Collections.Array<Rect2> {  };

	private System.Collections.Generic.List<Particle> _particles = new System.Collections.Generic.List<Particle> {  };

	/// <summary>
	/// 系统已经活了多少秒（原版 `mSystemAge`）
	/// </summary>
	private float _system_age = 0.0f;

	private float _alpha = 1.0f;

	/// <summary>
	/// 发射器原点（SystemPosition 在其上加偏移）
	/// </summary>
	private Vector2 _origin = Vector2.Zero;

	/// <summary>
	/// 跟着谁走（原版 `AttachParticle()`）：每帧返回一个 `Vector2`
	/// </summary>
	private Callable _follow = default;

	/// <summary>
	/// SpawnRate 的未取整余量
	/// </summary>
	private float _spawn_accum = 0.0f;

	/// <summary>
	/// 均匀分角度已经用到第几个槽位（原版 `CircleEvenSpacing`）
	/// </summary>
	private int _spawn_serial = 0;

	#region 对外入口

	/// <summary>
	/// 在原地播一次粒子（节点立即入树，播完自毁）
	///
	/// [param parent] 挂哪：草坪层（`BattleMap.get_lawn()`，坐标 = 原版 800x600 板坐标）
	/// [param at] 粒子系统中心（相对 `parent`）
	/// [param definition] `TodParticle` 参数表（键见文件头；缺省键按原版默认值兜底）
	/// [param foley] 同一时刻播的音效路径（`res://pak/sounds/...`；空 = 不播）
	/// </summary>
	public static TodParticle spawn(Node parent, Vector2 at, GodotDictionary definition, string foley = "")
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:128");
	}

	#endregion

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:144");
	}

	#region 装配

	/// <summary>
	/// 取贴图、切帧、撒第一批粒子；取不到贴图返回 false（已打日志）
	/// </summary>
	public bool _setup_particles()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:160");
	}

	/// <summary>
	/// 造一颗粒子：随机帧 / 缩放 / 发射角与初速 / 自转；建完当帧先走一步
	/// （原版 `SpawnParticle()` 末尾也调一次 `UpdateParticle()`）
	/// </summary>
	public Particle _make_particle()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:196");
	}

	/// <summary>
	/// 播一条 foley（走 `AssetRegistry` 缓存 + 音效池）
	/// </summary>
	public void _play_foley()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:257");
	}

	/// <summary>
	/// `.xml` 里的角速度是「度/秒」，这里直接换成弧度/秒
	/// </summary>
	public float _random_spin_speed(float min_deg, float max_deg)
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:264");
	}

	#endregion

	#region 推进

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:270");
	}

	/// <summary>
	/// 系统寿命（秒）
	/// </summary>
	public float _system_duration()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:296");
	}

	/// <summary>
	/// 原版 `AttachParticle()`：整个系统跟着某个点走（战利品点开后飞向棋盘中心，光芒得跟着）
	///
	/// 跟随者自己必须扛住「被跟随对象先没」：Lambda 里别直接捕获那个节点（节点释放后捕获值变
	/// null，每帧报 `Lambda capture at index 0 was freed`），要么捕获 `WeakRef`、要么捕获一个
	/// 记最后位置的数组（`Bullet._spawn_trail()` / `BattleScreen._follow_anchor()` 就是这套）。
	/// 这里是第二道闸：绑定的对象已经释放的 Callable 直接丢掉，停在最后位置。
	/// </summary>
	public void _sync_follow()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:306");
	}

	/// <summary>
	/// 系统还没到寿命、且后面还有粒子要补
	/// </summary>
	public bool _has_pending_spawn()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:320");
	}

	/// <summary>
	/// 推进一颗粒子（顺序照原版 `TodParticleEmitter::UpdateParticle()`）；
	/// 返回 false = 这一颗到此为止
	/// </summary>
	public bool _advance(Particle particle, float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:329");
	}

	/// <summary>
	/// 原版 `GroundConstraint` + `CollisionReflect` / `CollisionSpin`：掉到地面就夹住，
	/// 按系数反弹并把自转换成「落地自转」。原版这个场**每个 tick 都判一次**（`mPosition.y`
	/// 一旦又低于地面就再弹），所以头会在地面上越弹越低，而不是贴住不动、也不会再飞回去。
	/// </summary>
	public void _apply_ground_constraint(Particle particle)
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:365");
	}

	/// <summary>
	/// 原版 `SystemAlpha` 轨道：`alpha_fade_from`（0.95）之前恒 1，之后线性淡到 0
	/// </summary>
	public float _evaluate_alpha()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:380");
	}

	/// <summary>
	/// 原版 `SystemDuration` 上的归一化进度（0~1）；给发射器轨道共用
	/// </summary>
	public float _system_progress()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:391");
	}

	/// <summary>
	/// 原版 `EmitterBox`：两个值 = 固定区间，四个值 = 起点区间→终点区间，按系统进度插值
	/// </summary>
	public Vector2 _random_box_offset()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:397");
	}

	/// <summary>
	/// 原版 `SystemPosition` 场：整个发射器随时间平移（铺草皮的泥点跟着草皮卷走）
	/// </summary>
	public void _apply_system_position()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:409");
	}

	/// <summary>
	/// 原版 `SpawnMinActive` 时间轴：`[[15, 0], [30, 20], [45, 40]]` 就是「第 0 秒起存活 15 个，
	/// 第 0.2 秒起 30 个，第 0.4 秒起 45 个」；每帧把不足的补出来
	/// </summary>
	public void _spawn_min_active()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:422");
	}

	/// <summary>
	/// 原版 `FloatTrackEvaluate`：节点是 `[[值, 时间(0~1), 曲线]]`，时间在该节点的**前一段**上生效；
	/// 两点同时间就是原版那种「阶跃」写法（`SpawnMinActive 0,18 1,18`）
	/// </summary>
	public static float _track_eval(GodotArray track, float t)
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:444");
	}

	/// <summary>
	/// 原版 `TodCurveEvaluate` 的四种曲线（`EaseIn` = t²、`EaseOut` = 2t-t²）
	/// </summary>
	public static float _track_curve(GodotArray node, float t, float from_value, float to_value)
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:466");
	}

	/// <summary>
	/// 原版 `SpawnRate`：每秒粒子数，直接按秒积
	/// </summary>
	public void _spawn_by_rate(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:480");
	}

	#endregion

	#region 绘制

	/// <summary>
	/// 每颗粒子画一张居中、旋转、缩放的 cel（原版 `RenderParticle()` 的变换）
	/// </summary>
	public override void _Draw()
	{
		throw new NotImplementedException("TODO 移植 src/core/particle/tod_particle.gd:498");
	}

	#endregion

	/// <summary>
	/// 参数表（调用方给的 `.xml` 翻译结果）
	/// </summary>
	public class Particle
	{
		/// <summary>
		/// 这一帧在贴图上的取图矩形
		/// </summary>
		public Rect2 region = new Rect2();
		/// <summary>
		/// 相对特效原点的位置，原版 `mPosition`
		/// </summary>
		public Vector2 offset = Vector2.Zero;
		/// <summary>
		/// 速度（px/秒），原版 `mVelocity` 是 px/tick
		/// </summary>
		public Vector2 velocity = Vector2.Zero;
		/// <summary>
		/// 当前旋转（弧度），原版 `mSpinPosition`
		/// </summary>
		public float spin = 0.0f;
		/// <summary>
		/// 旋转速度（弧度/秒），原版是弧度/tick
		/// </summary>
		public float spin_speed = 0.0f;
		/// <summary>
		/// 等比缩放，原版 `ParticleScale` 当前值
		/// </summary>
		public float scale = 1.0f;
		/// <summary>
		/// 缩放轨道的起点 / 终点 / 爬升秒数（没给轨道时三者相同）
		/// </summary>
		public float scale_start = 1.0f;
		public float scale_end = 1.0f;
		public float scale_ramp = 0.01f;
		/// <summary>
		/// 原版 `mParticleTimeValue` = age / (duration - 1 tick)，轨道求值都用它
		/// </summary>
		public float time_value = 0.0f;
		/// <summary>
		/// 已经活了多少秒
		/// </summary>
		public float age = 0.0f;
		/// <summary>
		/// 总共能活多少秒（`ParticleDuration` 折成秒）
		/// </summary>
		public float duration = 0.01f;
		/// <summary>
		/// 落地自转系数（原版 `CollisionSpin` 轨道的每颗粒子插值）：整条命里不变，落地时乘上速度 y
		/// </summary>
		public float collision_spin = 0.0f;
	}
}
