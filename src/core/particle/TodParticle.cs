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

	/// <summary>
	/// Godot 的 `z_index` 硬上限区间：超出 `CanvasItem.ZIndex` 直接报
	/// `Tried to set Z index to an invalid value` 并丢弃这次赋值（特效就埋到实体堆里去了）。
	/// 下面 `_Ready()` 拿它做**兜底夹取**，别当可用层号用：参数表一般不写 `z_index`
	/// （缺省 `DEFAULT_Z_INDEX` 已经在粒子带、压在行实体之上），同层先后靠入树顺序解决，
	/// 不要贴着上限取值。
	/// </summary>
	public const int Z_INDEX_MIN = -4096;

	public const int Z_INDEX_MAX = 4096;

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
		ZIndex = Mathf.Clamp(_get_int("z_index", DEFAULT_Z_INDEX), Z_INDEX_MIN, Z_INDEX_MAX);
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
		_regions.Clear();
		for (int frame = 0; frame < frames; frame++)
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
		particle.region = _regions[(int)(GD.Randi() % (uint)_regions.Count)];
		if (_definition.ContainsKey("box_x") || _definition.ContainsKey("box_y"))
		{
			particle.offset = _random_box_offset();
		}
		else
		{
			particle.offset = direction * radius;
		}
		particle.velocity = direction * speed;
		particle.scale_end = (float)GD.RandRange(_get_float("scale_min", 1.0f), _get_float("scale_max", 1.0f));
		if (_definition.ContainsKey("scale_start_min") || _definition.ContainsKey("scale_start_max"))
		{
			particle.scale_start = (float)GD.RandRange(_get_float("scale_start_min", 1.0f), _get_float("scale_start_max", 1.0f));
		}
		else
		{
			particle.scale_start = particle.scale_end;
		}
		float duration_base = _get_float("duration", _get_float("system_duration", 1.0f));
		float duration_min = _get_float("duration_min", duration_base);
		float duration_max = _get_float("duration_max", duration_min);
		float duration_ticks = (float)GD.RandRange(duration_min, duration_max);
		particle.duration = Mathf.Max(duration_ticks, 1.0f) / TICKS_PER_SECOND;
		particle.scale_ramp = Mathf.Max(_get_float("scale_ramp_ticks", duration_ticks), 1.0f) / TICKS_PER_SECOND;
		particle.scale = particle.scale_start;
		if (_definition.TryGetValue("scale_track", out Variant scale_track) && scale_track.VariantType == Variant.Type.Array)
		{
			particle.scale = _track_eval(scale_track.AsGodotArray(), 0.0f);
		}
		if (_get_bool("random_launch_spin", false))
		{
			particle.spin = GD.Randf() * Mathf.Tau;
		}
		else if (_definition.ContainsKey("spin_start"))
		{
			particle.spin = Mathf.DegToRad(_get_float("spin_start", 0.0f));
		}
		particle.spin_speed = _random_spin_speed(_get_float("spin_min", 0.0f), _get_float("spin_max", 0.0f));
		/* 原版 `CollisionSpin` 轨道按 `mParticleInterp` 每颗粒子取一个固定随机值，
		   落地那一下才用；这里同样整条命只抽一次 */
		particle.collision_spin = (float)GD.RandRange(
			_get_float("collision_spin_min", 0.0f), _get_float("collision_spin_max", 0.0f));
		/* 原版 `SpawnParticle()` 末尾也调一次更新，这里按一个 tick 的量先走一步 */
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
		/* 原版系统活到 `SystemDuration` 就整个删掉（此时 `SystemAlpha` 一般已淡到 0） */
		if (_system_age >= _system_duration())
		{
			QueueFree();
			return;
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
	/// 系统寿命（秒）
	/// </summary>
	public float _system_duration()
	{
		return Mathf.Max(_get_float("system_duration", 1.0f), 1.0f) / TICKS_PER_SECOND;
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
	}

	/// <summary>
	/// 系统还没到寿命、且后面还有粒子要补
	/// </summary>
	public bool _has_pending_spawn()
	{
		if (!_definition.ContainsKey("spawn_rate") && !_definition.ContainsKey("spawn_min_active")
			&& !_definition.ContainsKey("spawn_min_active_track"))
		{
			return false;
		}
		return _system_age < _system_duration();
	}

	/// <summary>
	/// 推进一颗粒子（顺序照原版 `TodParticleEmitter::UpdateParticle()`）；
	/// 返回 false = 这一颗到此为止
	/// </summary>
	public bool _advance(Particle particle, float delta)
	{
		if (particle.age >= particle.duration)
		{
			return false;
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
		particle.offset += particle.velocity * delta;
		particle.spin += particle.spin_speed * delta;
		particle.age += delta;
		if (_definition.TryGetValue("scale_track", out Variant scale_track) && scale_track.VariantType == Variant.Type.Array)
		{
			particle.scale = _track_eval(scale_track.AsGodotArray(), particle.time_value);
		}
		else if (!Mathf.IsEqualApprox(particle.scale_start, particle.scale_end))
		{
			float t = Mathf.Clamp(particle.age / particle.scale_ramp, 0.0f, 1.0f);
			particle.scale = Mathf.Lerp(particle.scale_start, particle.scale_end, t);
		}
		_apply_ground_constraint(particle);
		return true;
	}

	/// <summary>
	/// 原版 `GroundConstraint` + `CollisionReflect` / `CollisionSpin`：掉到地面就夹住，
	/// 按系数反弹并把自转换成「落地自转」。原版这个场**每个 tick 都判一次**（`mPosition.y`
	/// 一旦又低于地面就再弹），所以头会在地面上越弹越低，而不是贴住不动、也不会再飞回去。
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
		/* 原版 `mSpinVelocity = mVelocity.y * (CollisionSpin / 1000)`（px/tick × 弧度/tick）；
		   本作速度是 px/秒、自转是弧度/秒，两边各差 100 倍正好抵消，公式数值不变 */
		particle.spin_speed = particle.velocity.Y * particle.collision_spin / 1000.0f;
		particle.velocity = new Vector2(particle.velocity.X * bounce, -particle.velocity.Y * bounce);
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
			while (_particles.Count < target)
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
		while (_particles.Count < step_target)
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
	/// 原版 `TodCurveEvaluate` 的四种曲线（`EaseIn` = t²、`EaseOut` = 2t-t²）
	/// </summary>
	public static float _track_curve(GodotArray node, float t, float from_value, float to_value)
	{
		string curve = node.Count > 2 ? node[2].AsString() : "linear";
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
		return from_value + (to_value - from_value) * warped;
	}

	/// <summary>
	/// 原版 `SpawnRate`：每秒粒子数，直接按秒积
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
		float rate = Mathf.Lerp(_get_float("spawn_rate", 0.0f),
			_get_float("spawn_rate_end", _get_float("spawn_rate", 0.0f)), _system_progress());
		_spawn_accum += rate * delta;
		int count = (int)_spawn_accum;
		_spawn_accum -= count;
		for (int i = 0; i < count; i++)
		{
			_particles.Add(_make_particle());
		}
	}

	#endregion

	#region 绘制

	/// <summary>
	/// 每颗粒子画一张居中、旋转、缩放的 cel（原版 `RenderParticle()` 的变换）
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
		GodotArray alpha_track = _definition.TryGetValue("alpha_track", out Variant alpha_track_v) && alpha_track_v.VariantType == Variant.Type.Array
			? alpha_track_v.AsGodotArray()
			: null;
		foreach (Particle particle in _particles)
		{
			float particle_alpha = 1.0f;
			if (alpha_track != null)
			{
				/* 原版 `ParticleAlpha` 轨道（`ParticleAlpha .7 .9,50`） */
				particle_alpha = _track_eval(alpha_track, particle.time_value);
			}
			else if (particle_fade_from < 1.0f)
			{
				float life = Mathf.Clamp(particle.age / Mathf.Max(particle.duration, 0.0001f), 0.0f, 1.0f);
				particle_alpha = life <= particle_fade_from ? 1.0f
					: 1.0f - (life - particle_fade_from) / (1.0f - particle_fade_from);
			}
			/* 原版 `ParticleAlpha 0 1,20 ...`：开头这段从 0 淡进来 */
			if (particle_fade_in > 0)
			{
				particle_alpha *= Mathf.Clamp(particle.age / (particle_fade_in / TICKS_PER_SECOND), 0.0f, 1.0f);
			}
			Color color = tint;
			color.A = system_alpha * particle_alpha;
			DrawSetTransform(particle.offset, particle.spin, new Vector2(particle.scale, particle.scale));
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
