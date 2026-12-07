using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一颗子弹 / 投掷物实体：外观 + 原版弹道 + 阵营 + 伤害 + 命中收场，**整套逻辑都在这一个类里**。
///
/// 数据来自 `BulletDef`（`bullet` 注册表，见 `BulletData`），实例由 `BulletRegistry.create()` /
/// `spawn()` 按每颗子弹自己的 `.tscn` 建：场景里预置 `Sprite`（静态贴图）或 `Animator`
/// （`ReanimAnimator`，火豌豆 / 孢子）。
///
/// 本类收口：
///   · 身份 / 阵营（`Entity`）/ 发射者（`source`）/ 伤害（`damage`）；
///   · 外观：静态贴图（旋转 / 缩放照原版）或 R2GA 动画（偏移照原版）；
///   · 运动：`straight` / `lobbed` / `threepeater` / `puff` / `backwards` / `star` / `homing`
///     （照原版 `ProjectileMotion`，表里是每 tick 口径，运行时 × `TICKS_PER_SECOND`）；
///   · 生命周期：`lifetime` 到期 / 命中后按穿透决定收场；
///   · 命中：阵营自检 → 扣血（伤害带类型 / 来源 / 附加效果）→ `hit_target` → `_after_hit()` → 穿透 / `die()`。
///
/// 效果：`chills` 这类**数据标记**不在这里结算 —— 它们随伤害字典（`DamageKeys`）交给受伤实体
/// （僵尸的 `_on_damaged()` 认 `chill`），模组因此能在 `entity.damage` 里增删效果。
/// 溅射（`is_splash()`）在 `_after_hit()` 里按原版 `DoSplashDamage()` 结算（同行 1/3 伤害、火球上限 40）；
/// 眩晕等还没接的效果、命中演出（`_after_hit()`）与收场（`_play_default_death()`）留给子类覆盖。
/// **本类不认识任何具体子弹**。
///
/// 建法：
///   var bullet := BulletRegistry.spawn(ModLoader.registries, &amp;"pvz:pea", global_position,
///           Entity.Faction.PLANT, peashooter)
///   add_child(bullet)
/// 也可以 `Bullet.new()` + `setup(def, faction, source)` + `launch(...)`（探针 / 测试用）。
///
/// 血量：子弹恒为 1（`Entity` 的通用装配要求），**不要**拿 `take_damage()` 打子弹；
/// 要它消失一律走 `die()` / `hit()` / 过期，那是唯一的收场通道。
///
/// 移植自 `src/core/bullet/bullet.gd`（`extends Entity`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Bullet : Entity
{
	/// <summary>
	/// 命中一个敌对目标时发（扣血之后、收场之前）
	/// </summary>
	[Signal]
	public delegate void hit_targetEventHandler(Entity target);

	/// <summary>
	/// 原版逻辑帧率（100 tick/s）：数据表里的速度 / 自转 / 抛物线加速度都是每 tick 口径
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 溅射框在原弹体框基础上向右加宽的量（原版 `DoSplashDamage()`：`aDamageRect.mWidth += 100`）
	/// </summary>
	public const float SPLASH_EXTRA_WIDTH = 100.0f;

	/// <summary>
	/// 火球单目标溅射伤害上限（原版 `if (fireball &amp;&amp; aSplashDamage &gt; 40) aSplashDamage = 40`）
	/// </summary>
	public const int FIREBALL_SPLASH_CAP = 40;

	/// <summary>
	/// 投手抛物线的飞行时长（原版 `Fire()` 用 120 tick 反推水平速度，即 1.2 秒）
	/// </summary>
	public const float LOB_FLIGHT_SECONDS = 1.2f;

	/// <summary>
	/// 原版抛物线的初速修正 `mVelZ = aRangeY / 120 - 7`（px/tick）
	/// </summary>
	public const float LOB_VZ_BIAS = 7.0f;

	/// <summary>
	/// 抛物线落到这条高度以下就算砸地（原版 `if (mPosZ &gt; 80) Die()`）
	/// </summary>
	public const float LOB_GROUND_Z = 80.0f;

	/// <summary>
	/// 抛物线出生后至少飞这么久才允许命中（原版 `if (mProjectileAge &lt; 20) return`）
	/// </summary>
	public const float LOB_HIT_MIN_AGE = 0.2f;

	/// <summary>
	/// 落点相对目标僵尸的提前量（原版 `aPosX = 目标 x + 50 - 出膛 x - 30`）
	/// </summary>
	public const float LOB_LEAD_X = 50.0f;

	public const float LOB_TRAIL_X = 30.0f;

	/// <summary>
	/// 最近也要飞这么远（原版 `ClampFloat(aVelX, 40.0f, ...)` 的下限）
	/// </summary>
	public const float LOB_MIN_RANGE_X = 40.0f;

	/// <summary>
	/// 玉米加农炮：爆炸半径 / 行扩 / 伤害（原版 `KillAllZombiesInRadius(..., 115, 1, ..., 1800)`）
	/// </summary>
	public const float COB_RADIUS = 115.0f;

	public const int COB_ROW_RANGE = 1;

	public const int COB_DAMAGE = 1800;

	/// <summary>
	/// 玉米炮飞行弧的抬升高度（本作近似，原版是直接飞出屏幕）
	/// </summary>
	public const float COB_ARC_HEIGHT = 180.0f;

	/// <summary>
	/// 子弹影子的贴图（原版 `IMAGE_PEA_SHADOWS`：42x9，两列 = 白天 / 夜晚，每格 21x9）
	/// </summary>
	public const string SHADOW_TEXTURE = "res://pak/images/pea_shadows.png";

	/// <summary>
	/// 影子贴图的列数（0 = 白天，1 = 夜晚）
	/// </summary>
	public const int SHADOW_COLUMNS = 2;

	/// <summary>
	/// 影子落点：原版 `mShadowY = GridToPixelY(gridX, row) + 67`（贴图左上角）
	/// </summary>
	public const float SHADOW_GROUND_OFFSET = 67.0f;

	/// <summary>
	/// 每类弹的光影偏移 / 缩放（原版 `Projectile::DrawShadow()` 的 switch；
	/// 没列到的弹种走默认 `偏移 (0, 0) / 缩放 1`，原版同样如此）
	/// </summary>
	public static readonly GodotDictionary SHADOW_STYLES = new GodotDictionary
	{
		{ (Variant)"pvz:pea", (Variant)new GodotDictionary { { (Variant)"x", (Variant)3.0f }, { (Variant)"scale", (Variant)1.0f } } },
		{ (Variant)"pvz:zombie_pea", (Variant)new GodotDictionary { { (Variant)"x", (Variant)3.0f }, { (Variant)"scale", (Variant)1.0f } } },
		{ (Variant)"pvz:snowpea", (Variant)new GodotDictionary { { (Variant)"x", (Variant)(-1.0f) }, { (Variant)"scale", (Variant)1.3f } } },
		{ (Variant)"pvz:star", (Variant)new GodotDictionary { { (Variant)"x", (Variant)7.0f }, { (Variant)"scale", (Variant)1.0f } } },
		{ (Variant)"pvz:cabbage", (Variant)new GodotDictionary { { (Variant)"x", (Variant)3.0f }, { (Variant)"y", (Variant)10.0f }, { (Variant)"scale", (Variant)1.6f } } },
		{ (Variant)"pvz:kernel", (Variant)new GodotDictionary { { (Variant)"x", (Variant)3.0f }, { (Variant)"y", (Variant)10.0f }, { (Variant)"scale", (Variant)1.6f } } },
		{ (Variant)"pvz:butter", (Variant)new GodotDictionary { { (Variant)"x", (Variant)3.0f }, { (Variant)"y", (Variant)10.0f }, { (Variant)"scale", (Variant)1.6f } } },
		{ (Variant)"pvz:melon", (Variant)new GodotDictionary { { (Variant)"x", (Variant)3.0f }, { (Variant)"y", (Variant)10.0f }, { (Variant)"scale", (Variant)1.6f } } },
		{ (Variant)"pvz:wintermelon", (Variant)new GodotDictionary { { (Variant)"x", (Variant)3.0f }, { (Variant)"y", (Variant)10.0f }, { (Variant)"scale", (Variant)1.6f } } },
		{ (Variant)"pvz:fireball", (Variant)new GodotDictionary { { (Variant)"x", (Variant)0.0f }, { (Variant)"scale", (Variant)1.4f } } },
	};

	/// <summary>
	/// 原版不画 pea 影子的弹种：孢子直接 return；玉米炮另有 `CobCannon_target_shadow`（本作未接）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> SHADOW_EXCLUDED = new Godot.Collections.Array<StringName> { "pvz:puff", "pvz:cobbig" };

	/// <summary>
	/// 定义（`setup()` 成功后才有）
	/// </summary>
	public BulletDef definition = null;

	/// <summary>
	/// 发射者（可为空：关卡 / 测试直接生成；只作「谁打的」依据，不参与结算）
	/// </summary>
	public Entity source = null;

	/// <summary>
	/// 伤害（默认取 `BulletDef.damage`，允许调用方覆盖）
	/// </summary>
	public int damage = 0;

	/// <summary>
	/// 当前速度（px/s）
	/// </summary>
	public Vector2 velocity = Vector2.Zero;

	/// <summary>
	/// 已存活秒数（配合 `BulletDef.lifetime`）
	/// </summary>
	public float age = 0.0f;

	/// <summary>
	/// 还能再打穿几个目标：0 = 命中即收场；-1 = 无限穿透（原版星星）
	/// </summary>
	public int pierce_left = 0;

	/// <summary>
	/// 单颗子弹的伤害范围位覆盖；-1 = 用 `definition.damage_flags`。
	/// 仙人掌同一颗「尖刺」数据要在低姿态只打地面、高姿态只打空中，靠这个分叉（原版同一份数据、
	/// 两个 `GetDamageRangeFlags()` 返回值）。
	/// </summary>
	public int damage_flags_override = -1;

	/// <summary>
	/// 静态贴图子弹的 `Sprite` 子节点（与 `Animator` 二选一）
	/// </summary>
	private Sprite2D _sprite = null;

	/// <summary>
	/// 贴图原始尺寸（未乘缩放）：`centered` 精灵按它补到中心
	/// </summary>
	private Vector2 _cel_size = Vector2.Zero;

	private Vector2 _base_size = Vector2.Zero;

	/// <summary>
	/// 拖尾粒子（原版 `AttachParticle()`）：跟着弹体走，播完自毁
	/// </summary>
	private TodParticle _trail = null;

	/// <summary>
	/// 地面影子（原版 `Projectile::DrawShadow()`）；`shadow_y` 是贴图左上角的行地面 y
	/// </summary>
	private Sprite2D _bullet_shadow = null;

	/// <summary>
	/// 影子落点（由发射方按行算，`NAN` = 不画；见 `Plant.get_bullet_shadow_y()`）
	/// </summary>
	public float shadow_y = float.NaN;

	/// <summary>
	/// 抛物线影子的坡度基准：`launch_lobbed()` 记下出膛点的 `ground_delta`
	/// </summary>
	private float _lob_ground_origin = 0.0f;

	private float _spin_deg = 0.0f;

	private float _spin_rate_deg = 0.0f;

	private float _accel_y = 0.0f;

	/// <summary>
	/// 追踪弹的目标（`MOTION_HOMING`）
	/// </summary>
	private Node2D _target = null;

	/// <summary>
	/// 本次飞行已结算过的目标（实例 id；带穿透的子弹不能对同一个目标打两次）
	/// </summary>
	private Godot.Collections.Array<int> _hit_targets = new Godot.Collections.Array<int> {  };

	/// <summary>
	/// 单发弹道覆盖（三重射手的上下两颗是 `MOTION_THREEPEATER`，中间那颗照豌豆直线）
	/// </summary>
	private StringName _motion_override = "";

	/// <summary>
	/// 杨桃星星的换行口径：原版 `UpdateStarMotion()` 每帧用像素 y 反算 `mRow`
	/// （`PixelToGridYKeepOnBoard()`），斜飞的星星因此能打到别的行
	/// </summary>
	private float _star_grid_top = 0.0f;

	private float _star_row_height = 0.0f;

	private int _star_rows = 0;

	/// <summary>
	/// 投手抛物线：是否按「目标点」起算（`launch_lobbed()` 打开）
	/// </summary>
	private bool _lob_aimed = false;

	/// <summary>
	/// 抛物线高度（相对出膛点，px；负数 = 在空中，`mPosZ`）
	/// </summary>
	private float _lob_pos_z = 0.0f;

	/// <summary>
	/// 抛物线竖直速度（px/s，`mVelZ`）
	/// </summary>
	private float _lob_vel_z = 0.0f;

	/// <summary>
	/// 允许撞僵尸的高度门限（`mPosZ &gt; 它`；原版卷心菜 -30 / 西瓜 -35 / 黄油 -32）
	/// </summary>
	private float _lob_min_z = -30.0f;

	/// <summary>
	/// 落到多深算「已经入地」直接收场（原版 80；篮球这种大落差弹种单独放宽）
	/// </summary>
	private float _lob_ground_z = 80.0f;

	/// <summary>
	/// 出膛点的 y（`mPosY` 的初值）
	/// </summary>
	private float _lob_origin_y = 0.0f;

	/// <summary>
	/// 屋顶坡度补偿：给 x，返回这段水平位移对应的行高度变化（`mPosY` 跟着走、`mPosZ` 反补）
	/// </summary>
	private Callable _lob_ground_delta = default;

	/// <summary>
	/// 已经落到「可命中高度」以下（`mPosZ &gt; mMinCollisionZ`），才允许结算命中
	/// </summary>
	private bool _lob_hittable = false;

	/// <summary>
	/// 玉米加农炮：出膛点 / 落点 / 飞行时长（`MOTION_COB`）
	/// </summary>
	private Vector2 _cob_from = Vector2.Zero;

	private Vector2 _cob_to = Vector2.Zero;

	private float _cob_flight = 1.2f;

	/// <summary>
	/// 玉米炮已经落地结算过（避免同帧重复爆）
	/// </summary>
	private bool _cob_arrived = false;

	#region 装配

	/// <summary>
	/// 装配：定义 → 身份 / 阵营 / 血量 / 外观；失败返回 false（已打日志）
	///
	/// [param faction_] 阵营；传 `NONE` 且给了 `source_` 时取发射者阵营
	/// </summary>
	public bool setup(BulletDef def, Entity.Faction faction_ = Entity.Faction.NONE, Entity source_ = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:155");
	}

	/// <summary>
	/// 外观：静态贴图（场景里预置或补建 `Sprite`）或 R2GA 动画（`_create_animator()` 已挂好）
	/// </summary>
	public bool _setup_visual()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:176");
	}

	/// <summary>
	/// 子弹不强制要有动画：没有 reanim 的子弹返回 null，`_requires_animator()` 放行
	/// </summary>
	public override ReanimAnimator _create_animator()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:206");
	}

	public override bool _requires_animator()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:222");
	}

	/// <summary>
	/// 子弹原画朝右（植物子弹的方向）；倒飞 / 僵尸子弹靠 `launch()` 镜像
	/// </summary>
	public override int _native_facing()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:227");
	}

	public override string _log_tag()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:231");
	}

	#endregion

	/// <summary>
	/// 子弹压在同一行的僵尸(30) / 小推车(40)之上（Dream：`lane * 50 + 45`）
	/// </summary>
	public override int _z_index_offset()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:237");
	}

	#region 发射 / 运动

	/// <summary>
	/// 单发覆盖弹道（三重射手）：在 `launch()` 之前设，空 = 照定义
	/// </summary>
	public void set_motion_override(StringName motion)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:243");
	}

	/// <summary>
	/// 本颗子弹实际用的弹道
	/// </summary>
	public StringName get_motion()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:248");
	}

	/// <summary>
	/// 杨桃星星的换行口径（`BattleMap` 的格高 / 行数）：斜飞时按 y 重算 `lane`
	/// </summary>
	public void set_star_grid(float top, float row_height, int rows)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:255");
	}

	/// <summary>
	/// 从 `from` 发射。`direction_index` 给杨桃选 5 个方向之一；`target` 给追踪弹用；
	/// `shadow_y_arg` 是影子落点（见 `Plant.get_bullet_shadow_y()`；不传就在入场后按所在行现算）
	/// </summary>
	public void launch(Vector2 from, int direction_index = 0, Node2D target = null, float shadow_y_arg = float.NaN)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:263");
	}

	/// <summary>
	/// 投手抛物线：按目标框中心反解「下落到该高度的时刻」，再反推水平 / 竖直初速。
	///
	/// [param from] 出膛点（已经含当前茎轨姿势）；
	/// [param target_rect] 目标僵尸的判定框（原版 `aZombieRect`）；
	/// [param ground_delta] 屋顶坡度：给 x 返回 `GetPosYBasedOnRow(x)` 相对出膛点的变化，平地传空。
	///
	/// 原版先用 `ZombieTargetLeadX(50) - 30` 估水平落点、再按 120 tick 反推两轴速度；
	/// 本项目屋顶格高 85 / 斜坡 20 一格，两套近似会错开，这里改成同一组方程的解（见函数体）。
	/// </summary>
	public void launch_lobbed(Vector2 from, Rect2 target_rect, Callable ground_delta = default, float shadow_y_arg = float.NaN)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:315");
	}

	/// <summary>
	/// 玉米加农炮：从炮口飞到落点（`MOTION_COB`），到点结算 115 半径 / 1800 伤害
	///
	/// 原版 `CobCannonFire()` 是「先向上飞出屏幕 → 传送到 `mTargetX/mTargetY` 上方 → 竖直落下」，
	/// 本作没有越屏这一步，换成 1.2 秒的抛物线弧，落点与伤害圈照原版。
	/// </summary>
	public void launch_cob(Vector2 from, Vector2 target_center, float flight_seconds = 1.2f)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:369");
	}

	/// <summary>
	/// 推进一帧；宿主也可以关掉 `_process` 自己每 tick 调
	/// </summary>
	public void advance(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:388");
	}

	/// <summary>
	/// 弹道：默认按 `BulletDef.motion` 推进；新运动类型覆盖它
	/// </summary>
	public void _drive(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:402");
	}

	/// <summary>
	/// 玉米炮的一帧：按飞行进度在出膛点 / 落点之间插值，并抬一条弧；到点就炸
	/// </summary>
	public void _drive_cob(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:428");
	}

	/// <summary>
	/// 玉米炮落地：半径 115、上下各扩一行、每只 1800（原版 `KillAllZombiesInRadius`）
	/// </summary>
	public void _explode_cob()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:439");
	}

	/// <summary>
	/// 点到矩形的最短距离（玉米炮圆形伤害圈用）
	/// </summary>
	public static float _distance_to_rect(Vector2 point, Rect2 rect)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:460");
	}

	/// <summary>
	/// 投手抛物线的一帧：`mPosZ` 积高度、`mPosY` 跟地面（屋顶坡）、
	/// 落到 `mMinCollisionZ` 以下才允许命中，砸到 `mPosZ &gt; 80` 就收场。
	///
	/// 原版 `Projectile::UpdateLobMotion()` + `UpdateMotion()` 的坡度补偿：
	///   · `mPosZ += mVelZ + 0.5 * mAccZ`、`mVelZ += mAccZ`；
	///   · `mPosX += mVelX`；
	///   · `mPosY += 新地面 - 旧地面`，同时 `mPosZ -= 同样的差`，画面 y 保持连续。
	/// </summary>
	public void _drive_lobbed(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:474");
	}

	/// <summary>
	/// 原版 `mRotation = 0.3f - 0.7f * mVelZ * PI * 0.25f`：投手弹按竖直速度翻跟头
	/// </summary>
	public void _update_lob_rotation()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:491");
	}

	/// <summary>
	/// 星星换行：原版 `PixelToGridYKeepOnBoard()`；飞出上下边界就收场（原版 `mPosY &gt; 600 || &lt; 0`）
	/// </summary>
	public void _sync_star_lane()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:497");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:509");
	}

	/// <summary>
	/// 追踪：朝目标转（原版 `UpdateHomingMotion` 的近似实现）
	/// </summary>
	public void _steer(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:514");
	}

	public void _update_visual()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:524");
	}

	/// <summary>
	/// 地面影子（原版 `Projectile::DrawShadow()`）：贴在所在行地面上，跟着弹体 x 走、按飞行高度缩小
	/// </summary>
	public void _setup_bullet_shadow()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:541");
	}

	/// <summary>
	/// 白天 / 夜晚两张影子（原版 `IMAGE_PEA_SHADOWS` 的帧 0 / 1）
	/// </summary>
	public void _sync_bullet_shadow_frame()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:560");
	}

	public void _update_bullet_shadow()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:567");
	}

	/// <summary>
	/// 没显式传落点时按自己所在行现算（平地格高 100：行顶 + 67 就是原版 `mShadowY`）
	/// </summary>
	public float _compute_shadow_y()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:590");
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _find_battle_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:597");
	}

	#endregion

	#region 拖尾

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:608");
	}

	/// <summary>
	/// 拖尾：原版 `Projectile::Projectile()` 里 `AttachParticle(mAttachmentID, ..., 13, 13)`；
	/// 跟着弹体走，参数表的 `follow` 由这里补（相对草坪层的坐标）
	/// </summary>
	public void _spawn_trail()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:616");
	}

	#endregion

	#region 命中

	/// <summary>
	/// 碰撞矩形（原版 `Projectile::GetProjectileRect()`）；位置口径与原版一致：`position` 是 40x40 框左上角
	///
	/// 原版只给几种弹型开特例，其余都是 `Rect(mX, mY, mWidth=40, mHeight=40)`：
	///   · 豌豆 / 寒冰 / 僵尸豌豆：`(mX-15, mWidth+15=55)`；
	///   · 西瓜 / 冰西瓜：`(mX+20, 60)`；尖刺：`(mX-25, 65)`；火豌豆：`(mWidth-10=30)`
	///     （火豌豆的贴图比 40 宽，原版按 40 的框打，别拿贴图尺寸算）；
	///   · 玉米炮：以画面中心为心的 `230x230`（原版 `mWidth/mHeight` 是贴图尺寸）；
	///   · **孢子（puff）走 default 40x40**，不享受豌豆的加宽。
	/// </summary>
	public Rect2 get_collision_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:648");
	}

	/// <summary>
	/// 本次伤害用哪套范围位：有单颗覆盖就用覆盖，否则取数据表
	/// </summary>
	public int get_damage_flags()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:667");
	}

	/// <summary>
	/// 这颗弹是不是「按目标点起算的投手抛物线」（命中要连 y 一起判）
	/// </summary>
	public bool is_lob_aimed()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:674");
	}

	/// <summary>
	/// 这个目标现在能不能打：活着 + 敌对 + 本次飞行还没打过 + 伤害范围位放行
	/// </summary>
	public bool can_hit(Entity target)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:679");
	}

	/// <summary>
	/// 命中：自检 → 扣血（子弹本身是这次伤害的直接来源）→ `hit_target` → 子类扩展 → 按穿透决定继续飞还是收场
	///
	/// 返回是否真的结算了（同阵营 / 中立 / 重复命中 / 已死不结算，返回 false）。
	/// </summary>
	public bool hit(Entity target)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:703");
	}

	/// <summary>
	/// 这发子弹的伤害类型（给模组 / 宿主判断用；结算本身不靠它）
	/// </summary>
	public StringName _damage_type()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:730");
	}

	/// <summary>
	/// 骑在伤害上的附加效果（受伤实体自己认领，僵尸认 `pvz:chill` / `pvz:butter`）
	///
	/// 效果现在是字典顶层键，不再有 `pvz:effects` 子字典。
	/// </summary>
	public GodotDictionary _damage_effects()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:745");
	}

	/// <summary>
	/// 命中后的表现层效果（溅射 / 撞击音 / 火焰）；伤害本身已经在 `take_damage()` 里结算完
	///
	/// 命中演出照原版 `Projectile::DoImpact()`；受击闪白与冰冻由僵尸的 `_on_damaged()` 负责。
	/// </summary>
	public void _after_hit(Entity target)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:759");
	}

	/// <summary>
	/// 溅射（原版 `Projectile::DoSplashDamage()`）：主目标之外再算一圈，西瓜 / 冰西瓜允许上下各一行
	///
	/// 判定口径（`IsZombieHitBySplash()`）：
	///   · 火球把弹体框改成 100 宽、只溅本行；西瓜 / 冰西瓜用原框（60 宽）、行差 ±1；
	///   · 每个副目标吃 1/3 伤害；同时命中的副目标超过 7 个时，按原版把总量压回 `伤害/3*7`；
	///   · 冰西瓜的溅射也带减速（`PVZ:CHILL`）。
	/// </summary>
	public void _apply_splash(Entity primary)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:773");
	}

	/// <summary>
	/// 只算横轴的重叠量（溅射沿用原版 `GetRectOverlap()` 的口径）
	/// </summary>
	public static float rect_overlap_x(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:809");
	}

	#endregion

	#region 收场

	/// <summary>
	/// 命中 / 过期：先隐藏并停动画，再移除（子类要播命中特效就覆盖这里，播完再 `_dispose()`）
	///
	/// 子弹没有别的死法，其它死亡方法也都汇到默认收场。
	/// </summary>
	public override void _play_default_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet.gd:819");
	}

	#endregion
}
