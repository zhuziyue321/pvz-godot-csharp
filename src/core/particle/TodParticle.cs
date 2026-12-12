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
///   · `spawn_rate_end_at`：`SpawnRate 50,60 0,80` 的第二个节点位置（0.8）：速率在系统寿命的
///     80% 处就爬到终点、后面持平，省略 = 铺满整段寿命；
///   · `max_active`：`SpawnMaxActive` 的常量上限（存活粒子不超过这么多；原版是轨道，这里取稳态值）；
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
///   · `scale_range_track`：区间版 `ParticleScale`，节点 `[[低, 高, 进度, 曲线?]]`，
///     每颗粒子出生抽一个固定 interp、节点值 = `lerp(低, 高, interp)`；
///     `MindControl.xml` 的 `ParticleScale [.3 .6] [.4 .8] [.3 .6]` 用它，粒子的粗细才不齐；
///   · `alpha_track`：同上语义，作用在 `ParticleAlpha` 上（`alpha` / 两个 fade 键的替代品）；
///   · `alpha_range_track`：区间版 `ParticleAlpha`（`LanternShine.xml` 的 `.5 Bounce [.3 .5]`），
///     节点 `[[低, 高, 时间, 曲线?]]`，每颗抽一个固定 interp，适合「每次脉动谷值各不相同」；
///   · `spawn_min_active_track`：同上语义，但进度是 **系统寿命的百分比**，
///     值是小数（原版取整），所以「1→4 在 20% 里长开」会一档一档补出来。
///   它们在场时优先于对应的旧键；旧键不动，别处的发射器照旧。
///
/// 常驻光点（`LanternShine.xml`）还用到一个原版标志：
///   · `random_start_time`（`RandomStartTime`）：每颗粒子出生时随机一个年龄，整把不会同相一起闪。
///
/// 朝向的两个原版标志：`random_launch_spin`（`RandomLaunchSpin`，随机 [0,2π)）与
/// `align_launch_spin`（`AlignLaunchSpin`，直接取发射角）；`spin_start` 是
/// `ParticleSpinAngle` 的常量值，和 `align_launch_spin` 同时给时叠在发射角上
/// （`MindControl.xml` = 发射角 + 180°）。
///
/// 还有一个键 `follow`：一个 `Callable`，每帧把整个系统摆到它返回的点上（原版 `AttachParticle()`）：
///   · 返回 `Vector2` = 只挪位置；
///   · 返回 `Vector3` = `(x, y)` 位置 + `z` 等比缩放 —— 对应原版
///     `AttachmentUpdateAndMove()` + `AttachmentOverrideScale()`（战利品飞到中心放大到 2 倍时，
///     挂在它身上的光芒也跟着一起长大）。
///
/// 对齐原版剩下那批机制的键（2026-12 补齐，旧调用方不给时行为不变）：
///   · `max_launched`：`SpawnMaxLaunched`，**整条发射器总共**只发这么多颗（云类靠它封顶，
///     和 `spawn_rate` 一起用才等价原版「150/s 撒 14 颗就停」）；
///   · `loop`：`SystemLoops`，系统寿命到点后 `age` 归零重来、粒子不删（拖尾一直冒）；
///   · `dont_follow`：`ParticlesDontFollow`，`follow` 挪系统时已经出生的粒子钉在原地（拖尾留在身后）；
///   · `spin_track`：`ParticleSpinSpeed` 的**倍率**轨道（`[[1,0],[0,0.4]]` = 40% 寿命内转到停）；
///   · `stretch` / `stretch_track`：`ParticleStretch`，只压 Y 轴（`TodScaleRotateTransformMatrix`）；
///   · `scale_ramp_from`：缩放爬升段的起点进度（`ParticleScale [.2 .3] [.6 .8],70` 从 70% 开始长）；
///   · `scale_ramp_end`：爬升段的终点进度（`ParticleScale 0,0 [.7 .9],10` 爬到 10% 就到位，省略 = 1.0）；
///   · `shake_x` / `shake_y`：`FieldType.Shake` 的起始振幅（`2` = 整段寿命一直 ±2 px，`2 0` = 收到 0）；
///   · `shake_x_end` / `shake_y_end`：`FieldType.Shake` 的终点振幅（省略 = 0，即旧行为随寿命收到 0；
///     原版 `DoomWord` 的 `X 2 / Y 2` 是**恒抖 2 px**，写 `shake_x 2` + `shake_x_end 2`）；
///   · `brightness_min` / `brightness_max`：`ParticleBrightness [.3 .6]`，每颗粒子出生抽一个亮度
///     乘进 RGB（原版 `mRed = mRed * 亮度`，不动 alpha）；省略 = 1（不改色）；
///   · `pos_x_track` / `pos_y_track`：`FieldType.Position`，节点写 `[低, 高, 时间, 曲线?]`，
///     每颗粒子抽一次 `interp`（`X 0 EaseOut [10 20]` = 随机漂 10~20 px）；
///     只写了 `[值, 时间]` 的旧参数表也认（高 = 低，时间读第 2 位）；
///   · `vel_x` / `vel_y`：`FieldType.Velocity`，每秒位移（`Velocity X 100` = 每秒右移 100 px）；
///   · `away_x` / `away_y` 轨道：`FieldType.Away`，绕系统中心**径向**漂（`Away X 400 0`
///     = 出生 400 px/秒、随寿命线性收到 0），`y` 那一项是「半径倍率」；`circle_x` / `circle_y`
///     同理但取**切向**（`GloomCloud.xml` 的 `Circle X [-100 100]`）；
///   · `bounce_track` / `collision_spin_track`：`CollisionReflect` / `CollisionSpin` 的倍率轨道
///     （`CollisionReflect .3 .3,40 0,50` = 50% 寿命后不再反弹）；
///   · `die_fade_ticks`：`CrossFadeDuration` 的等价物 —— 寿命走完后再留这么多 tick 的
///     淡出鬼影（原版那段 `FadeOut` 发射器 `ParticleAlpha 1 0`）。
///   · `frame_start`：`ImageCol`，从贴图第几列开始取帧（`ImageCol 2` + `ImageFrames 1` = 只取第 3 格）。
///
/// `ParticleDuration` 缺省按原版回落 100 tick；`SystemDuration` 缺省回落 `ParticleDuration` 在 t=0 的值。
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
	/// 原版 `ParticleDuration` 缺省值（`Definition.cpp` 里默认 100 tick）
	/// </summary>
	public const float DEFAULT_PARTICLE_DURATION = 100.0f;

	/// <summary>
	/// 画在所有行实体之上（`RENDER_LAYER_TOP`，与 `PlantingEffect.Z_INDEX` 同值）。
	/// 取 <see cref="RenderLayers.WORLD_TOP"/>：行实体最高 `5 * 50 + 46 = 296`，留足余量。
	/// </summary>
	public const int DEFAULT_Z_INDEX = RenderLayers.WORLD_TOP;

	/// <summary>
	/// Godot 的 `z_index` 硬上限区间：超出 `CanvasItem.ZIndex` 直接报
	/// `Tried to set Z index to an invalid value` 并丢弃这次赋值（特效就埋到实体堆里去了）。
	/// 下面 `_Ready()` 拿它做**兜底夹取**，别当可用层号用：参数表一般不写 `z_index`
	/// （缺省 `DEFAULT_Z_INDEX` 已经在粒子带、压在行实体之上），同层先后靠入树顺序解决，
	/// 不要贴着上限取值。
	/// </summary>
	public const int Z_INDEX_MIN = RenderLayers.Z_MIN;

	public const int Z_INDEX_MAX = RenderLayers.Z_MAX;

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
	/// 跟着谁走（原版 `AttachParticle()`）：每帧返回 `Vector2`（位置）或 `Vector3`（位置 + 缩放）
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

	/// <summary>
	/// 这条发射器总共已经发了几颗（原版 `mParticlesSpawned`，配 `SpawnMaxLaunched`）
	/// </summary>
	private int _spawned_total = 0;

	/// <summary>
	/// 原版 `SystemLoops`：系统寿命到点后从头再来，不销毁
	/// </summary>
	private bool _loop = false;

	/// <summary>
	/// 贴图总帧数（`ImageFrames`）与是否按时间逐帧（`Animated` / `AnimationRate`）
	/// </summary>
	private int _frame_count = 1;

	private bool _animated = false;

	private float _animation_rate = 0.0f;

	/// <summary>
	/// 原版 `ParticlesDontFollow`：系统跟着目标走时，已经出生的粒子钉在原地
	/// </summary>
	private bool _dont_follow = false;

	private GodotArray _scale_track = null;

	/// <summary>
	/// `ParticleScale [.3 .6] [.4 .8] [.3 .6]` 这种「每颗粒子随机区间」的缩放轨道
	/// （节点 `[低, 高, 时间, 曲线?]`，每颗粒子出生抽一个固定 interp）
	/// </summary>
	private GodotArray _scale_range_track = null;

	private GodotArray _alpha_track = null;

	/// <summary>
	/// `ParticleAlpha .5 Bounce [.3 .5]` 这种「每颗粒子随机区间」的不透明度轨道
	/// （节点 `[低, 高, 时间, 曲线?]`，每颗粒子出生抽一个固定 interp）
	/// </summary>
	private GodotArray _alpha_range_track = null;

	private GodotArray _spin_track = null;

	private GodotArray _stretch_track = null;

	private GodotArray _pos_x_track = null;

	private GodotArray _pos_y_track = null;

	/// <summary>
	/// `FieldType.Away` / `FieldType.Circle` 的径向 / 切向速度轨道（节点 `[低, 高, 时间, 曲线?]`）
	/// </summary>
	private GodotArray _away_x_track = null;

	private GodotArray _away_y_track = null;

	private GodotArray _circle_x_track = null;

	private GodotArray _circle_y_track = null;

	private GodotArray _bounce_track = null;

	private GodotArray _collision_spin_track = null;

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
		if (parent == null || definition.Count == 0)
		{
			return null;
		}
		var effect = new TodParticle();
		effect.Name = "TodParticle";
		effect._definition = definition;
		effect._foley = foley;
		effect._origin = at;
		effect._follow = definition.TryGetValue("follow", out Variant follow_v) ? follow_v.AsCallable() : default;
		effect.Position = at;
		parent.AddChild(effect);
		return effect;
	}

	#endregion

	public override void _Ready()
	{
		ZIndex = RenderLayers.clamp(_get_int("z_index", DEFAULT_Z_INDEX));
		_loop = _get_bool("loop", false);
		_dont_follow = _get_bool("dont_follow", false);
		_scale_track = _get_array_or_null("scale_track");
		_scale_range_track = _get_array_or_null("scale_range_track");
		_alpha_track = _get_array_or_null("alpha_track");
		_alpha_range_track = _get_array_or_null("alpha_range_track");
		_spin_track = _get_array_or_null("spin_track");
		_stretch_track = _get_array_or_null("stretch_track");
		_pos_x_track = _get_array_or_null("pos_x_track");
		_pos_y_track = _get_array_or_null("pos_y_track");
		_away_x_track = _get_array_or_null("away_x_track");
		_away_y_track = _get_array_or_null("away_y_track");
		_circle_x_track = _get_array_or_null("circle_x_track");
		_circle_y_track = _get_array_or_null("circle_y_track");
		_bounce_track = _get_array_or_null("bounce_track");
		_collision_spin_track = _get_array_or_null("collision_spin_track");
		/* `Additive`：原版发光粒子（星爆 / 光线）走加色混合 */
		if (_get_bool("additive", false))
		{
			var additive = new CanvasItemMaterial();
			additive.BlendMode = CanvasItemMaterial.BlendModeEnum.Add;
			Material = additive;
		}
		_play_foley();
		if (!_setup_particles())
		{
			QueueFree();
			return;
		}
		SetProcess(true);
	}

	#region 装配

	/// <summary>
	/// 取贴图、切帧、撒第一批粒子；取不到贴图返回 false（已打日志）
	/// </summary>
	public bool _setup_particles()
	{
		string path = _get_string("texture", "");
		_texture = AssetRegistry.get_texture(path);
		if (_texture == null)
		{
			Log.Error($"粒子：取不到贴图 {path}");
			return false;
		}
		int cols = Mathf.Max(_get_int("cols", 1), 1);
		int rows = Mathf.Max(_get_int("rows", 1), 1);
		Vector2 texture_size = _texture.GetSize();
		_cel_size = new Vector2(texture_size.X / cols, texture_size.Y / rows);
		int frames = Mathf.Min(_get_int("frames", cols), cols);
		int row = Mathf.Clamp(_get_int("row", 0), 0, rows - 1);
		/* 原版 `ImageCol`：从第几列起取帧（`ZombiePogo.xml` 的 `ImageCol 2` = 三连图里的第 3 格） */
		int frame_start = Mathf.Clamp(_get_int("frame_start", 0), 0, cols - 1);
		frames = Mathf.Min(frames, cols - frame_start);
		_frame_count = Mathf.Max(frames, 1);
		/* 原版 `Animated` / `AnimationRate`：开着的粒子按时间逐帧播，没开的整条命定格在随机一帧 */
		_animated = _get_bool("animated", false);
		_animation_rate = _get_float("animation_rate", 0.0f);
		_regions.Clear();
		for (int frame = frame_start; frame < frame_start + frames; frame++)
		{
			_regions.Add(new Rect2(new Vector2(frame * _cel_size.X, row * _cel_size.Y), _cel_size));
		}
		if (_regions.Count == 0)
		{
			Log.Error($"粒子：帧表为空（{path}）");
			return false;
		}
		/* 原版一次「补足到 SpawnMinActive 个」，这批粒子同时出生；
		   SodRoll.xml 只有 SpawnRate，没有 SpawnMinActive，所以初始批次数为 0 */
		int count = _get_int("count", 0);
		if (_definition.ContainsKey("count_min") || _definition.ContainsKey("count_max"))
		{
			count = GD.RandRange(_get_int("count_min", count), _get_int("count_max", count));
		}
		if (_definition.ContainsKey("spawn_min_active") || _definition.ContainsKey("spawn_min_active_track"))
		{
			/* 有时间轴的那支从 0 起，交给 `_spawn_min_active()` 逐 tick 补 */
			count = 0;
		}
		int max_launched = _get_int("max_launched", -1);
		if (max_launched >= 0)
		{
			count = Mathf.Min(count, max_launched);
		}
		for (int i = 0; i < count; i++)
		{
			_particles.Add(_make_particle());
		}
		QueueRedraw();
		return true;
	}

	/// <summary>
	/// 造一颗粒子：随机帧 / 缩放 / 发射角与初速 / 自转；建完当帧先走一步
	/// （原版 `SpawnParticle()` 末尾也调一次 `UpdateParticle()`）
	/// </summary>
	public Particle _make_particle()
	{
		var particle = new Particle();
		/* 原版 `FloatTrackIsConstantZero(mLaunchAngle)` 时圆发射器随机取角度 */
		float angle = Mathf.DegToRad((float)GD.RandRange(_get_float("angle_min", 0.0f), _get_float("angle_max", 0.0f)));
		if (_get_bool("random_angle", false))
		{
			angle = GD.Randf() * Mathf.Tau;
		}
		/* 原版 `EmitterType CircleEvenSpacing`：按槽位均分一圈，每颗只抖一点点 */
		int spacing = _get_int("even_spacing", 0);
		if (spacing > 0)
		{
			angle = Mathf.Tau * (_spawn_serial % spacing) / spacing
				+ (float)GD.RandRange(-0.08, 0.08);
			_spawn_serial += 1;
		}
		Vector2 direction = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
		float radius = (float)GD.RandRange(_get_float("radius_min", 0.0f), _get_float("radius_max", 0.0f));
		/* `.xml` 的 `LaunchSpeed` 是「px/0.01 秒」：直接就是 px/秒 */
		float speed = (float)GD.RandRange(_get_float("speed_min", 0.0f), _get_float("speed_max", 0.0f));
		particle.region = (_animated || _animation_rate > 0.0f)
			? _regions[0]
			: _regions[(int)(GD.Randi() % (uint)_regions.Count)];
		particle.frame_index = _regions.IndexOf(particle.region);
		if (_definition.ContainsKey("box_x") || _definition.ContainsKey("box_y"))
		{
			particle.offset = _random_box_offset();
		}
		else
		{
			particle.offset = direction * radius;
		}
		particle.velocity = direction * speed;
		/* 原版 `EmitterOffsetX/Y`：整个发射器相对系统中心的偏移（`PortalCircle.xml` 的 30 / [40 100]） */
		float emitter_x = _get_float("offset_x", 0.0f);
		float emitter_y = _definition.ContainsKey("offset_y_min") || _definition.ContainsKey("offset_y_max")
			? (float)GD.RandRange(_get_float("offset_y_min", 0.0f), _get_float("offset_y_max", 0.0f))
			: _get_float("offset_y", 0.0f);
		particle.offset += new Vector2(emitter_x, emitter_y);
		/* 原版 `ParticleBrightness [.3 .6]`：每颗粒子出生抽一次亮度，乘进 RGB（不动 alpha） */
		particle.brightness = (float)GD.RandRange(
			_get_float("brightness_min", 1.0f), _get_float("brightness_max", 1.0f));
		particle.spawn_origin = Position;
		particle.pos_interp_x = GD.Randf();
		particle.pos_interp_y = GD.Randf();
		particle.stretch = _get_float("stretch", 1.0f);
		particle.scale_end = (float)GD.RandRange(_get_float("scale_min", 1.0f), _get_float("scale_max", 1.0f));
		if (_definition.ContainsKey("scale_start_min") || _definition.ContainsKey("scale_start_max"))
		{
			particle.scale_start = (float)GD.RandRange(_get_float("scale_start_min", 1.0f), _get_float("scale_start_max", 1.0f));
		}
		else
		{
			particle.scale_start = particle.scale_end;
		}
		float duration_base = _get_float("duration", DEFAULT_PARTICLE_DURATION);
		float duration_min = _get_float("duration_min", duration_base);
		float duration_max = _get_float("duration_max", duration_min);
		float duration_ticks = (float)GD.RandRange(duration_min, duration_max);
		particle.duration = Mathf.Max(duration_ticks, 1.0f) / TICKS_PER_SECOND;
		/* 原版 `RandomStartTime`：出生年龄随机（`Sexy::Rand(mParticleDuration)`），
		   整把光点一开始就错开相位，不会同时亮灭 */
		if (_get_bool("random_start_time", false))
		{
			int duration_int = Mathf.Max(Mathf.RoundToInt(particle.duration * TICKS_PER_SECOND), 1);
			particle.age = (float)GD.RandRange(0, duration_int - 1) / TICKS_PER_SECOND;
		}
		particle.scale_ramp = Mathf.Max(_get_float("scale_ramp_ticks", duration_ticks), 1.0f) / TICKS_PER_SECOND;
		particle.scale = particle.scale_start;
		if (_scale_range_track != null)
		{
			/* 原版 `ParticleScale [.3 .6] ...`：每颗粒子抽一个固定 interp，节点内按区间取值 */
			particle.scale_interp = GD.Randf();
			particle.scale = _track_eval_range(_scale_range_track, 0.0f, particle.scale_interp);
		}
		else if (_scale_track != null)
		{
			particle.scale = _track_eval(_scale_track, 0.0f);
		}
		if (_alpha_range_track != null)
		{
			particle.alpha_interp = GD.Randf();
		}
		if (_stretch_track != null)
		{
			particle.stretch = _track_eval(_stretch_track, 0.0f);
		}
		/* 原版 `CrossFadeDuration`：寿命走完后留一层等时长的淡出鬼影（`FadeOut` 发射器同一效果） */
		float die_fade = _get_float("die_fade_ticks", 0.0f);
		if (die_fade > 0.0f)
		{
			particle.ghost_duration = die_fade / TICKS_PER_SECOND;
		}
		if (_get_bool("random_launch_spin", false))
		{
			particle.spin = GD.Randf() * Mathf.Tau;
		}
		else
		{
			/* 原版 `AlignLaunchSpin`：粒子朝向直接取发射角；`ParticleSpinAngle` 再叠一个常量偏移
			   （`MindControl.xml` = 对齐发射角 + 180°） */
			particle.spin = _get_bool("align_launch_spin", false) ? angle : 0.0f;
			particle.spin += Mathf.DegToRad(_get_float("spin_start", 0.0f));
		}
		particle.spin_speed = _random_spin_speed(_get_float("spin_min", 0.0f), _get_float("spin_max", 0.0f));
		particle.spin_speed0 = particle.spin_speed;
		/* 原版 `CollisionSpin` 轨道按 `mParticleInterp` 每颗粒子取一个固定随机值，
		   落地那一下才用；这里同样整条命只抽一次 */
		particle.collision_spin = (float)GD.RandRange(
			_get_float("collision_spin_min", 0.0f), _get_float("collision_spin_max", 0.0f));
		/* 原版 `SpawnParticle()` 末尾也调一次更新，这里按一个 tick 的量先走一步 */
		_spawned_total++;
		_advance(particle, 1.0f / TICKS_PER_SECOND);
		return particle;
	}

	/// <summary>
	/// 播一条 foley（走 `AssetRegistry` 缓存 + 音效池）
	/// </summary>
	public void _play_foley()
	{
		if (_foley.Length == 0)
		{
			return;
		}
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(_foley));
	}

	/// <summary>
	/// `.xml` 里的角速度是「度/秒」，这里直接换成弧度/秒
	/// </summary>
	public float _random_spin_speed(float min_deg, float max_deg)
	{
		return Mathf.DegToRad((float)GD.RandRange(min_deg, max_deg));
	}

	#endregion

	#region 推进

	public override void _Process(double delta)
	{
		float step = (float)delta;
		if (step <= 0.0f)
		{
			return;
		}
		_sync_follow();
		_system_age += step;
		if (_system_age >= _system_duration())
		{
			/* 原版 `SystemLoops`：发射器寿命到点后 `mSystemAge = 0` 从头再来，粒子不删 */
			if (_loop)
			{
				_system_age = Mathf.Max(_system_age - _system_duration(), 0.0f);
			}
			else
			{
				/* 原版活到 `SystemDuration` 就整个删掉（此时 `SystemAlpha` 一般已淡到 0） */
				QueueFree();
				return;
			}
		}
		_alpha = _evaluate_alpha();
		_apply_system_position();
		var alive = new System.Collections.Generic.List<Particle>();
		foreach (Particle particle in _particles)
		{
			if (_advance(particle, step))
			{
				alive.Add(particle);
			}
		}
		_particles = alive;
		_spawn_by_rate(step);
		_spawn_min_active();
		/* 还有「按时间轴要补」的发射器（比如第 0.1 秒才出第一颗）不能因为一时空着就自毁 */
		if (_particles.Count == 0 && !_has_pending_spawn())
		{
			QueueFree();
			return;
		}
		QueueRedraw();
	}

	/// <summary>
	/// 系统寿命（秒）。原版没写 `SystemDuration` 时回落「`ParticleDuration` 在 t=0 的取值」（≥1 tick）
	/// </summary>
	public float _system_duration()
	{
		float ticks;
		if (_definition.ContainsKey("system_duration"))
		{
			ticks = _get_float("system_duration", 1.0f);
		}
		else if (_definition.ContainsKey("duration"))
		{
			ticks = _get_float("duration", 1.0f);
		}
		else
		{
			ticks = _get_float("duration_min", DEFAULT_PARTICLE_DURATION);
		}
		return Mathf.Max(ticks, 1.0f) / TICKS_PER_SECOND;
	}

	/// <summary>
	/// 原版 `AttachParticle()`：整个系统跟着某个点走（战利品点开后飞向棋盘中心，光芒得跟着）
	///
	/// 跟随者返回 `Vector2` 只挪位置；返回 `Vector3` 的第 3 个分量当等比缩放用
	/// （原版 `AttachmentOverrideScale(aScale)` —— 挂件随宿主一起放大，比如战利品 1.01→2 倍）。
	///
	/// 跟随者自己必须扛住「被跟随对象先没」：Lambda 里别直接捕获那个节点（节点释放后捕获值变
	/// null，每帧报 `Lambda capture at index 0 was freed`），要么捕获 `WeakRef`、要么捕获一个
	/// 记最后位置的数组（`Bullet._spawn_trail()` / `BattleScreen._follow_anchor()` 就是这套）。
	/// 这里是第二道闸：绑定的对象已经释放的 Callable 直接丢掉，停在最后位置。
	/// </summary>
	public void _sync_follow()
	{
		if (!_callable_valid(_follow))
		{
			return;
		}
		/* 绑在对象方法上的 Callable 有 `Target`；目标已释放就丢掉，停在最后位置 */
		GodotObject bound = _follow.Target;
		if (bound != null && !GodotObject.IsInstanceValid(bound))
		{
			_follow = default;
			return;
		}
		Variant point = _follow.Call();
		if (point.VariantType == Variant.Type.Vector2)
		{
			_origin = point.AsVector2();
			Position = _origin;
		}
		else if (point.VariantType == Variant.Type.Vector3)
		{
			Vector3 anchor = point.AsVector3();
			_origin = new Vector2(anchor.X, anchor.Y);
			Position = _origin;
			/* 原版 `AttachmentOverrideScale()` 是**覆盖**而不是累乘：每帧直接写宿主的当前缩放 */
			float uniform = Mathf.Max(anchor.Z, 0.0f);
			Scale = new Vector2(uniform, uniform);
		}
	}

	/// <summary>
	/// 系统还没到寿命、且后面还有粒子要补（`SystemLoops` 的发射器永远「还没完」）
	/// </summary>
	public bool _has_pending_spawn()
	{
		if (!_definition.ContainsKey("spawn_rate") && !_definition.ContainsKey("spawn_min_active")
			&& !_definition.ContainsKey("spawn_min_active_track"))
		{
			return false;
		}
		return _loop || _system_age < _system_duration();
	}

	/// <summary>
	/// 推进一颗粒子（顺序照原版 `TodParticleEmitter::UpdateParticle()`）；
	/// 返回 false = 这一颗到此为止
	/// </summary>
	public bool _advance(Particle particle, float delta)
	{
		if (particle.age >= particle.duration)
		{
			/* 原版 `CrossFadeDuration`：寿命到点后粒子停在最后一帧，由 `FadeOut` 发射器
			   用同一段时长把它淡到 0（这里直接在原粒子上做鬼影淡出） */
			if (particle.ghost_duration <= 0.0f)
			{
				return false;
			}
			particle.ghost_age = particle.ghost_age < 0.0f ? delta : particle.ghost_age + delta;
			return particle.ghost_age < particle.ghost_duration;
		}
		/* 原版先算 `mParticleTimeValue = age / (duration - 1)`，再更新场、最后 age++
		   ——所以「画出来的这一帧」用的是加一之前的年龄 */
		particle.time_value = Mathf.Clamp(
			particle.age / Mathf.Max(particle.duration - 1.0f / TICKS_PER_SECOND, 1.0f / TICKS_PER_SECOND),
			0.0f, 1.0f);
		/* 粒子场：先摩擦（速度 ×(1-f)），后加速度（原版每 tick `mVelocity += 0.01a`）
		   摩擦是「每 tick 乘一次」，折成秒就是 `(1-f)^(delta*100)` */
		float friction_x = Mathf.Clamp(_get_float("friction_x", 0.0f), 0.0f, 1.0f);
		float friction_y = Mathf.Clamp(_get_float("friction_y", 0.0f), 0.0f, 1.0f);
		float tick_step = delta * TICKS_PER_SECOND;
		particle.velocity = new Vector2(
			particle.velocity.X * Mathf.Pow(1.0f - friction_x, tick_step),
			particle.velocity.Y * Mathf.Pow(1.0f - friction_y, tick_step));
		/* 加速度的「每 tick」口径折成 px/秒² 要 ×100（见文件头）：
		   少了它重力小 100 倍，掉头喷出来的头会一直往上飞、飞出屏幕 */
		particle.velocity += new Vector2(_get_float("accel_x", 0.0f), _get_float("accel_y", 0.0f))
			* TICKS_PER_SECOND * delta;
		/* 原版 `FieldType.Velocity`：每 tick 直接把 `0.01 * 值` 加进坐标，所以值本身就是 px/秒 */
		float vel_x = _get_float("vel_x", 0.0f);
		float vel_y = _get_float("vel_y", 0.0f);
		if (!Mathf.IsZeroApprox(vel_x) || !Mathf.IsZeroApprox(vel_y))
		{
			particle.offset += new Vector2(vel_x, vel_y) * delta;
		}
		particle.offset += particle.velocity * delta;
		/* 原版 `FieldType.Away` / `FieldType.Circle`：绕系统中心往外 / 切向漂（`GloomCloud.xml`） */
		if (_away_x_track != null || _away_y_track != null || _circle_x_track != null || _circle_y_track != null)
		{
			_apply_radial_fields(particle, delta);
		}
		/* 原版 `FieldType.Position`：坐标加的是「轨道求值差量」，所以最终位移 = 轨道终点值 */
		if (_pos_x_track != null || _pos_y_track != null)
		{
			var current = new Vector2(
				_pos_x_track != null ? _track_eval_range(_pos_x_track, particle.time_value, particle.pos_interp_x) : 0.0f,
				_pos_y_track != null ? _track_eval_range(_pos_y_track, particle.time_value, particle.pos_interp_y) : 0.0f);
			if (particle.pos_field_started)
			{
				particle.offset += current - particle.pos_field_last;
			}
			particle.pos_field_last = current;
			particle.pos_field_started = true;
		}
		/* 原版 `FieldType.Shake`（`Shake 2 0` / `Shake 2`）：每个 tick 先撤掉上一 tick 的随机偏移，
		   再按当前振幅抽一个新的。振幅是**轨道**：`X 2` 单个值 = 整段寿命恒 2，`X 2 0` = 收到 0，
		   所以这里按 `shake_*_end`（缺省 0）在寿命内插值，别写死成「一定衰减」 */
		float shake_x = _get_float("shake_x", 0.0f);
		float shake_y = _get_float("shake_y", 0.0f);
		if (!Mathf.IsZeroApprox(shake_x) || !Mathf.IsZeroApprox(shake_y))
		{
			float shake_x_now = Mathf.Lerp(shake_x, _get_float("shake_x_end", 0.0f), particle.time_value);
			float shake_y_now = Mathf.Lerp(shake_y, _get_float("shake_y_end", 0.0f), particle.time_value);
			Vector2 shaken = new Vector2(
				(GD.Randf() * 2.0f - 1.0f) * shake_x_now,
				(GD.Randf() * 2.0f - 1.0f) * shake_y_now);
			particle.offset += shaken - particle.shake_last;
			particle.shake_last = shaken;
		}
		/* 原版 `ParticleSpinSpeed` 是轨道：`spin_track` 是倍率，乘在出生抽到的角速度上 */
		if (_spin_track != null)
		{
			particle.spin_speed = particle.spin_speed0 * _track_eval(_spin_track, particle.time_value);
		}
		particle.spin += particle.spin_speed * delta;
		/* 原版 `Animated` / `AnimationRate`：帧号 = 时间值 × 总帧数；开速率时时间值按 `rate/100` 每 tick 推进并循环 */
		if (_animated || _animation_rate > 0.0f)
		{
			if (_animation_rate > 0.0f)
			{
				particle.anim_time = Mathf.PosMod(particle.anim_time + _animation_rate * delta, 1.0f);
			}
			float frame_time = _animation_rate > 0.0f ? particle.anim_time : particle.time_value;
			int frame = Mathf.Clamp((int)(frame_time * _frame_count), 0, _frame_count - 1);
			frame = Mathf.Min(frame, _regions.Count - 1);
			if (frame != particle.frame_index)
			{
				particle.frame_index = frame;
				particle.region = _regions[frame];
			}
		}
		particle.age += delta;
		if (_scale_range_track != null)
		{
			particle.scale = _track_eval_range(_scale_range_track, particle.time_value, particle.scale_interp);
		}
		else if (_scale_track != null)
		{
			particle.scale = _track_eval(_scale_track, particle.time_value);
		}
		else if (!Mathf.IsEqualApprox(particle.scale_start, particle.scale_end))
		{
			float ramp_from = Mathf.Clamp(_get_float("scale_ramp_from", 0.0f), 0.0f, 1.0f);
			/* 原版 `ParticleScale 0,0 [.7 .9],10`：爬到寿命的 10% 就到位，后面保持不变。
			   省略 `scale_ramp_end` 时依旧是「整段寿命慢慢长」的老行为 */
			float ramp_end = Mathf.Clamp(_get_float("scale_ramp_end", 1.0f), ramp_from, 1.0f);
			float span = Mathf.Max(ramp_end - ramp_from, 0.0001f);
			float t = Mathf.Clamp((particle.time_value - ramp_from) / span, 0.0f, 1.0f);
			particle.scale = Mathf.Lerp(particle.scale_start, particle.scale_end, t);
		}
		if (_stretch_track != null)
		{
			particle.stretch = _track_eval(_stretch_track, particle.time_value);
		}
		_apply_ground_constraint(particle);
		return true;
	}

	/// <summary>
	/// `FieldType.Away` / `FieldType.Circle`（`TodParticle.cpp` 550~567 的 `FIELD_CIRCLE` / `FIELD_AWAY`）
	///
	/// 两者都取 `mPosition - mSystemCenter`：Away 用归一化后的**径向**，Circle 用它的法向（切向），
	/// 再乘 `0.01 * (x + 半径 * y)` 直接加进坐标 —— 是位移不是加速度，所以场值本身就是 px/秒。
	/// 这里 `x` 走 `away_x_track` / `circle_x_track`，`y` 是「半径倍率」，缺省 0。
	/// </summary>
	private void _apply_radial_fields(Particle particle, float delta)
	{
		Vector2 radial = particle.offset;
		float radius = radial.Length();
		if (radius <= 0.0001f)
		{
			/* 正好压在被发射器偏移挪过的中心点上时没有方向，原版 `Normalize()` 也是零向量 */
			return;
		}
		Vector2 outward = radial / radius;
		if (_away_x_track != null || _away_y_track != null)
		{
			float away = (_away_x_track != null
					? _track_eval_range(_away_x_track, particle.time_value, particle.pos_interp_x) : 0.0f)
				+ radius * (_away_y_track != null
					? _track_eval_range(_away_y_track, particle.time_value, particle.pos_interp_y) : 0.0f);
			particle.offset += outward * away * delta;
			radial = particle.offset;
			radius = radial.Length();
			if (radius <= 0.0001f)
			{
				return;
			}
			outward = radial / radius;
		}
		if (_circle_x_track != null || _circle_y_track != null)
		{
			float circle = (_circle_x_track != null
					? _track_eval_range(_circle_x_track, particle.time_value, particle.pos_interp_x) : 0.0f)
				+ radius * (_circle_y_track != null
					? _track_eval_range(_circle_y_track, particle.time_value, particle.pos_interp_y) : 0.0f);
			particle.offset += new Vector2(-outward.Y, outward.X) * circle * delta;
		}
	}

	/// <summary>
	/// 原版 `GroundConstraint` + `CollisionReflect` / `CollisionSpin`：掉到地面就夹住，
	/// 按系数反弹并把自转换成「落地自转」。原版这个场**每个 tick 都判一次**（`mPosition.y`
	/// 一旦又低于地面就再弹），所以头会在地面上越弹越低，而不是贴住不动、也不会再飞回去。
	///
	/// `bounce_track` / `collision_spin_track` 是倍率轨道（`CollisionReflect .3 .3,40 0,50`
	/// 就是 0.3 保持到 40%、50% 后不再反弹），按落地那一刻的粒子进度取值。
	/// </summary>
	public void _apply_ground_constraint(Particle particle)
	{
		if (!_definition.ContainsKey("ground_y"))
		{
			return;
		}
		float ground_y = _get_float("ground_y", 0.0f);
		if (particle.offset.Y <= ground_y)
		{
			return;
		}
		particle.offset = new Vector2(particle.offset.X, ground_y);
		float bounce = Mathf.Clamp(_get_float("bounce", 0.0f), 0.0f, 1.0f);
		float collision_spin = particle.collision_spin;
		if (_bounce_track != null)
		{
			bounce = Mathf.Clamp(bounce * _track_eval(_bounce_track, particle.time_value), 0.0f, 1.0f);
		}
		if (_collision_spin_track != null)
		{
			collision_spin *= _track_eval(_collision_spin_track, particle.time_value);
		}
		/* 原版 `mSpinVelocity = mVelocity.y * (CollisionSpin / 1000)`（px/tick × 弧度/tick）；
		   本作速度是 px/秒、自转是弧度/秒，两边各差 100 倍正好抵消，公式数值不变 */
		particle.spin_speed = particle.velocity.Y * collision_spin / 1000.0f;
		particle.velocity = new Vector2(particle.velocity.X * bounce, -particle.velocity.Y * bounce);
	}

	/// <summary>
	/// 外部收场：`loop` 的发射器不会自己死，弹体消失时要把它一起收掉
	/// （原版 `AttachParticle` 挂的拖尾跟随宿主 `DetachParticle`，这里等价）
	/// </summary>
	public void release()
	{
		if (GodotObject.IsInstanceValid(this) && !IsQueuedForDeletion())
		{
			QueueFree();
		}
	}

	/// <summary>
	/// 原版 `SystemAlpha` 轨道：`alpha_fade_from`（0.95）之前恒 1，之后线性淡到 0
	/// </summary>
	public float _evaluate_alpha()
	{
		float fade_from = Mathf.Clamp(_get_float("alpha_fade_from", 1.0f), 0.0f, 1.0f);
		float value = _system_progress();
		if (value <= fade_from)
		{
			return 1.0f;
		}
		if (fade_from >= 1.0f)
		{
			return 1.0f;
		}
		return 1.0f - (value - fade_from) / (1.0f - fade_from);
	}

	/// <summary>
	/// 原版 `SystemDuration` 上的归一化进度（0~1）；给发射器轨道共用
	/// </summary>
	public float _system_progress()
	{
		return Mathf.Clamp(_system_age / Mathf.Max(_system_duration() - 1.0f / TICKS_PER_SECOND,
			1.0f / TICKS_PER_SECOND), 0.0f, 1.0f);
	}

	/// <summary>
	/// 原版 `EmitterBox`：两个值 = 固定区间，四个值 = 起点区间→终点区间，按系统进度插值
	/// </summary>
	public Vector2 _random_box_offset()
	{
		float t = _system_progress();
		GodotArray box_x = _get_array("box_x", new GodotArray { 0.0f, 0.0f });
		GodotArray box_y = _get_array("box_y", new GodotArray { 0.0f, 0.0f });
		float x_min = Mathf.Lerp(box_x[0].AsSingle(), box_x.Count > 2 ? box_x[2].AsSingle() : box_x[0].AsSingle(), t);
		float x_max = Mathf.Lerp(box_x[1].AsSingle(), box_x.Count > 3 ? box_x[3].AsSingle() : box_x[1].AsSingle(), t);
		float y_min = Mathf.Lerp(box_y[0].AsSingle(), box_y.Count > 2 ? box_y[2].AsSingle() : box_y[0].AsSingle(), t);
		float y_max = Mathf.Lerp(box_y[1].AsSingle(), box_y.Count > 3 ? box_y[3].AsSingle() : box_y[1].AsSingle(), t);
		return new Vector2((float)GD.RandRange(x_min, x_max), (float)GD.RandRange(y_min, y_max));
	}

	/// <summary>
	/// 原版 `SystemPosition` 场：整个发射器随时间平移（铺草皮的泥点跟着草皮卷走）
	/// </summary>
	public void _apply_system_position()
	{
		if (!_definition.ContainsKey("system_position_x") && !_definition.ContainsKey("system_position_y"))
		{
			return;
		}
		float t = _system_progress();
		GodotArray pos_x = _get_array("system_position_x", new GodotArray { 0.0f, 0.0f });
		GodotArray pos_y = _get_array("system_position_y", new GodotArray { 0.0f, 0.0f });
		Position = _origin + new Vector2(
			Mathf.Lerp(pos_x[0].AsSingle(), pos_x[1].AsSingle(), t),
			Mathf.Lerp(pos_y[0].AsSingle(), pos_y[1].AsSingle(), t));
	}

	/// <summary>
	/// 原版 `SpawnMinActive` 时间轴：`[[15, 0], [30, 20], [45, 40]]` 就是「第 0 秒起存活 15 个，
	/// 第 0.2 秒起 30 个，第 0.4 秒起 45 个」；每帧把不足的补出来
	/// </summary>
	public void _spawn_min_active()
	{
		if (_definition.TryGetValue("spawn_min_active_track", out Variant track_v) && track_v.VariantType == Variant.Type.Array)
		{
			/* 原版 `FloatTrackEvaluate(..., mSystemTimeValue, ...)` → 取整后补到这么多 */
			int target = (int)_track_eval(track_v.AsGodotArray(), _system_progress());
			while (_particles.Count < target && _remaining_launch() > 0)
			{
				_particles.Add(_make_particle());
			}
			return;
		}
		if (!_definition.ContainsKey("spawn_min_active"))
		{
			return;
		}
		GodotArray track = _get_array("spawn_min_active", new GodotArray());
		int step_target = 0;
		foreach (Variant entry_v in track)
		{
			GodotArray entry = entry_v.AsGodotArray();
			if (entry.Count < 2)
			{
				continue;
			}
			if (_system_age >= entry[1].AsSingle() / TICKS_PER_SECOND)
			{
				step_target = Mathf.Max(step_target, entry[0].AsInt32());
			}
		}
		while (_particles.Count < step_target && _remaining_launch() > 0)
		{
			_particles.Add(_make_particle());
		}
	}

	/// <summary>
	/// 原版 `FloatTrackEvaluate`：节点是 `[[值, 时间(0~1), 曲线]]`，时间在该节点的**前一段**上生效；
	/// 两点同时间就是原版那种「阶跃」写法（`SpawnMinActive 0,18 1,18`）
	/// </summary>
	public static float _track_eval(GodotArray track, float t)
	{
		if (track.Count == 0)
		{
			return 0.0f;
		}
		float clamped = Mathf.Clamp(t, 0.0f, 1.0f);
		GodotArray first = track[0].AsGodotArray();
		if (clamped < first[1].AsSingle())
		{
			return first[0].AsSingle();
		}
		for (int index = 1; index < track.Count; index++)
		{
			GodotArray node = track[index].AsGodotArray();
			float node_time = node[1].AsSingle();
			if (clamped > node_time)
			{
				continue;
			}
			GodotArray prev = track[index - 1].AsGodotArray();
			float prev_time = prev[1].AsSingle();
			if (Mathf.IsEqualApprox(prev_time, node_time))
			{
				return node[0].AsSingle();
			}
			float fraction = (clamped - prev_time) / (node_time - prev_time);
			return _track_curve(prev, fraction, prev[0].AsSingle(), node[0].AsSingle());
		}
		return track[track.Count - 1].AsGodotArray()[0].AsSingle();
	}

	/// <summary>
	/// 区间轨道的求值（原版 `FloatTrackEvaluate(..., theInterp)`）：节点写
	/// `[低, 高, 时间(0~1), 曲线?]`，每颗粒子开局抽一个固定的 `interp`（0~1），
	/// 节点取值 = `lerp(低, 高, interp)`，节点之间按前一个节点的曲线过渡。
	///
	/// `Position` 场用它（`X 0 EaseOut [10 20]` = 每颗随机漂 10~20 px）。
	/// </summary>
	public static float _track_eval_range(GodotArray track, float t, float interp)
	{
		if (track.Count == 0)
		{
			return 0.0f;
		}
		float clamped = Mathf.Clamp(t, 0.0f, 1.0f);
		if (clamped < _range_node_time(track[0].AsGodotArray()))
		{
			return _node_range_value(track[0].AsGodotArray(), interp);
		}
		for (int index = 1; index < track.Count; index++)
		{
			GodotArray node = track[index].AsGodotArray();
			float node_time = _range_node_time(node);
			if (clamped > node_time)
			{
				continue;
			}
			GodotArray prev = track[index - 1].AsGodotArray();
			float prev_time = _range_node_time(prev);
			if (Mathf.IsEqualApprox(prev_time, node_time))
			{
				return _node_range_value(node, interp);
			}
			float fraction = (clamped - prev_time) / (node_time - prev_time);
			return _track_curve(prev, fraction, _node_range_value(prev, interp), _node_range_value(node, interp));
		}
		return _node_range_value(track[track.Count - 1].AsGodotArray(), interp);
	}

	/// <summary>
	/// 区间轨道节点的时间位：标准写法是 `[低, 高, 时间]` 的第 3 位；也容忍早期只写了
	/// `[值, 时间]` 的两段式定义（`[值, 高]` 与 `[值, 时间]` 靠长度区分不了，故只在长度 &lt; 3 时回落到第 2 位）。
	/// </summary>
	private static float _range_node_time(GodotArray node)
	{
		if (node.Count >= 3)
		{
			return node[2].AsSingle();
		}
		return node.Count == 2 ? node[1].AsSingle() : 0.0f;
	}

	/// <summary>
	/// 区间轨道一个节点的取值：`[低, 高, 时间]` → `lerp(低, 高, interp)`
	/// </summary>
	public static float _node_range_value(GodotArray node, float interp)
	{
		if (node.Count == 0)
		{
			return 0.0f;
		}
		float low = node[0].AsSingle();
		float high = node.Count >= 3 ? node[1].AsSingle() : low;
		return Mathf.Lerp(low, high, Mathf.Clamp(interp, 0.0f, 1.0f));
	}

	/// <summary>
	/// 原版 `TodCurveEvaluate` 的几种曲线（`EaseIn` = t²、`EaseOut` = 2t-t²、`Bounce` = 1-|2t-1|）。
	/// 节点里曲线名可以落在第 3 位（`[值, 时间, 曲线]`）或第 4 位（`[低, 高, 时间, 曲线]`）。
	/// </summary>
	public static float _track_curve(GodotArray node, float t, float from_value, float to_value)
	{
		string curve = "linear";
		for (int index = 2; index < node.Count; index++)
		{
			if (node[index].VariantType == Variant.Type.String)
			{
				curve = node[index].AsString();
				break;
			}
		}
		float warped = t;
		if (curve == "ease_in")
		{
			warped = t * t;
		}
		else if (curve == "ease_out")
		{
			warped = 2.0f * t - t * t;
		}
		else if (curve == "constant")
		{
			warped = 0.0f;
		}
		else if (curve == "bounce")
		{
			/* 原版 `TodCurveBounce`：1 - |2t-1|，到中点再折回来 */
			warped = 1.0f - Mathf.Abs(2.0f * t - 1.0f);
		}
		return from_value + (to_value - from_value) * warped;
	}

	/// <summary>
	/// 原版 `SpawnRate`：每秒粒子数，直接按秒积；`max_launched` 是这条发射器总共能发几颗
	/// （`SpawnMaxLaunched`，云类只靠它封顶），`max_active` 是同时存活的上限（`SpawnMaxActive`）
	/// </summary>
	public void _spawn_by_rate(float delta)
	{
		if (!_definition.ContainsKey("spawn_rate"))
		{
			return;
		}
		if (_system_age >= _system_duration())
		{
			return;
		}
		/* 原版 `SpawnRate 50,60 0,80`：第二个节点在系统寿命的 80% 处，后面持平 */
		float ramp_at = Mathf.Clamp(_get_float("spawn_rate_end_at", 1.0f), 0.0001f, 1.0f);
		float progress = Mathf.Min(_system_progress() / ramp_at, 1.0f);
		float rate = Mathf.Lerp(_get_float("spawn_rate", 0.0f),
			_get_float("spawn_rate_end", _get_float("spawn_rate", 0.0f)), progress);
		_spawn_accum += rate * delta;
		int count = (int)_spawn_accum;
		_spawn_accum -= count;
		int max_active = _get_int("max_active", -1);
		if (max_active >= 0)
		{
			count = Mathf.Min(count, max_active - _particles.Count);
		}
		count = Mathf.Min(count, _remaining_launch());
		for (int i = 0; i < count; i++)
		{
			_particles.Add(_make_particle());
		}
	}

	/// <summary>
	/// 还能再发几颗（`max_launched` 缺省 / -1 = 不限）
	/// </summary>
	private int _remaining_launch()
	{
		int max_launched = _get_int("max_launched", -1);
		if (max_launched < 0)
		{
			return int.MaxValue;
		}
		return Mathf.Max(max_launched - _spawned_total, 0);
	}

	#endregion

	#region 绘制

	/// <summary>
	/// 每颗粒子画一张居中、旋转、缩放的 cel（原版 `RenderParticle()` 的变换）。
	///
	/// 三个细节照原版：
	///   · `ParticleStretch` 只压 Y 轴（`TodScaleRotateTransformMatrix` 的 scaleY = stretch × scale）；
	///   · `ParticlesDontFollow`：系统跟着目标走时，粒子按**出生那一刻**的系统位置定位；
	///   · `CrossFadeDuration`：淡出鬼影阶段不透明度 1→0（`FadeOut` 发射器那条 `ParticleAlpha 1 0`）。
	/// </summary>
	public override void _Draw()
	{
		if (_texture == null)
		{
			return;
		}
		float system_alpha = _alpha * _get_float("alpha", 1.0f);
		/* 原版 `ParticleRed/Green/Blue` 只做恒色：这里折成一个 `tint`（缺省白） */
		Color tint = _definition.TryGetValue("tint", out Variant tint_v) ? tint_v.AsColor() : Colors.White;
		float particle_fade_from = Mathf.Clamp(_get_float("particle_alpha_fade_from", 1.0f), 0.0f, 1.0f);
		int particle_fade_in = Mathf.Max(_get_int("particle_alpha_fade_in", 0), 0);
		foreach (Particle particle in _particles)
		{
			float particle_alpha = 1.0f;
			if (particle.ghost_age >= 0.0f)
			{
				particle_alpha = 1.0f - Mathf.Clamp(particle.ghost_age / Mathf.Max(particle.ghost_duration, 0.0001f), 0.0f, 1.0f);
			}
			else if (_alpha_track != null)
			{
				/* 原版 `ParticleAlpha` 轨道（`ParticleAlpha .7 .9,50`） */
				particle_alpha = _track_eval(_alpha_track, particle.time_value);
			}
			else if (_alpha_range_track != null)
			{
				/* 原版 `ParticleAlpha .5 Bounce [.3 .5]`：每颗抽一个固定 interp 的区间轨道 */
				particle_alpha = _track_eval_range(_alpha_range_track, particle.time_value, particle.alpha_interp);
			}
			else if (particle_fade_from < 1.0f)
			{
				float life = Mathf.Clamp(particle.age / Mathf.Max(particle.duration, 0.0001f), 0.0f, 1.0f);
				particle_alpha = life <= particle_fade_from ? 1.0f
					: 1.0f - (life - particle_fade_from) / (1.0f - particle_fade_from);
			}
			/* 原版 `ParticleAlpha 0 1,20 ...`：开头这段从 0 淡进来 */
			if (particle_fade_in > 0 && particle.ghost_age < 0.0f)
			{
				particle_alpha *= Mathf.Clamp(particle.age / (particle_fade_in / TICKS_PER_SECOND), 0.0f, 1.0f);
			}
			float final_alpha = system_alpha * particle_alpha;
			if (final_alpha <= 0.002f)
			{
				continue;
			}
			Color color = tint;
			/* 原版 `ParticleBrightness` 乘进 RGB，alpha 另算 */
			color.R *= particle.brightness;
			color.G *= particle.brightness;
			color.B *= particle.brightness;
			color.A = final_alpha;
			Vector2 draw_offset = particle.offset;
			if (_dont_follow)
			{
				draw_offset += particle.spawn_origin - Position;
			}
			DrawSetTransform(draw_offset, particle.spin, new Vector2(particle.scale, particle.scale * particle.stretch));
			DrawTextureRectRegion(_texture, new Rect2(-_cel_size * 0.5f, _cel_size), particle.region, color);
		}
	}

	#endregion

	/// <summary>
	/// 字典取值的 C# 小工具：缺键 / 类型不符都回落默认值（语义同 GDScript `_definition.get()`）
	/// </summary>
	private string _get_string(string key, string fallback)
	{
		return _definition.TryGetValue(key, out Variant value) ? value.AsString() : fallback;
	}

	private int _get_int(string key, int fallback)
	{
		return _definition.TryGetValue(key, out Variant value) ? value.AsInt32() : fallback;
	}

	private float _get_float(string key, float fallback)
	{
		return _definition.TryGetValue(key, out Variant value) ? value.AsSingle() : fallback;
	}

	private bool _get_bool(string key, bool fallback)
	{
		return _definition.TryGetValue(key, out Variant value) ? value.AsBool() : fallback;
	}

	private GodotArray _get_array(string key, GodotArray fallback)
	{
		return _definition.TryGetValue(key, out Variant value) && value.VariantType == Variant.Type.Array
			? value.AsGodotArray()
			: fallback;
	}

	private GodotArray _get_array_or_null(string key)
	{
		return _definition.TryGetValue(key, out Variant value) && value.VariantType == Variant.Type.Array
			? value.AsGodotArray()
			: null;
	}

	/// <summary>
	/// 对应 GDScript 的 `callable.is_valid()`：4.7 的 C# `Callable` 没有 `IsValid()`，
	/// 绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Delegate != null || callable.Target != null;
	}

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
		/// 当前帧号（`Animated` / `AnimationRate` 时逐帧推进，否则固定）
		/// </summary>
		public int frame_index = 0;
		/// <summary>
		/// 相对特效原点的位置，原版 `mPosition`
		/// </summary>
		public Vector2 offset = Vector2.Zero;
		/// <summary>
		/// 出生抽定的亮度（原版 `ParticleBrightness`，乘进 RGB，缺省 1）
		/// </summary>
		public float brightness = 1.0f;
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
		/// 出生时抽到的旋转速度（`spin_track` 是倍率轨道，乘在它上面）
		/// </summary>
		public float spin_speed0 = 0.0f;
		/// <summary>
		/// 出生那一刻的节点位置（`dont_follow` 用它把粒子钉在世界坐标上）
		/// </summary>
		public Vector2 spawn_origin = Vector2.Zero;
		/// <summary>
		/// `Position` 场上一次求值的结果（原版只把轨道插值差量加进坐标）
		/// </summary>
		public Vector2 pos_field_last = Vector2.Zero;
		public bool pos_field_started = false;
		/// <summary>
		/// `FieldType.Shake` 上一次加进去的随机偏移（每帧先减掉旧的、再抽新的）
		/// </summary>
		public Vector2 shake_last = Vector2.Zero;
		/// <summary>
		/// 两轴各抽一次的 `Position` 场插值（原版 `mParticleFieldInterp`）
		/// </summary>
		public float pos_interp_x = 0.0f;
		public float pos_interp_y = 0.0f;
		/// <summary>
		/// 非等比拉伸（原版 `ParticleStretch`，乘在 Y 轴上）
		/// </summary>
		public float stretch = 1.0f;
		/// <summary>
		/// 淡出鬼影：粒子寿命走完后还留多少秒、以及已经留了多少秒（原版 `CrossFadeDuration`）
		/// 负数 = 没在淡出
		/// </summary>
		public float ghost_duration = -1.0f;
		public float ghost_age = -1.0f;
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
		/// `scale_range_track` 的每颗粒子固定插值（原版 `mParticleInterp[TRACK_PARTICLE_SCALE]`）
		/// </summary>
		public float scale_interp = 0.5f;
		/// <summary>
		/// 原版 `mParticleTimeValue` = age / (duration - 1 tick)，轨道求值都用它
		/// </summary>
		public float time_value = 0.0f;
		/// <summary>
		/// `alpha_range_track` 的每颗粒子固定插值（原版 `mParticleInterp[TRACK_PARTICLE_ALPHA]`）
		/// </summary>
		public float alpha_interp = 0.5f;
		/// <summary>
		/// 动画时间值（原版 `mAnimationTimeValue`，`AnimationRate` 时按 0~1 循环）
		/// </summary>
		public float anim_time = 0.0f;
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
