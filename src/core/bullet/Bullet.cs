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
	/// 追踪弹每 tick 的固定速度（原版 `UpdateNormalMotion()`：`aMotion.Normalize() * 2.0f`）
	/// </summary>
	public const float HOMING_SPEED = 2.0f;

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
	/// 玉米炮上升段飞出屏幕的高度（原版 `UpdateLobMotion()` 的 `displaceX = -700`：
	/// `mPosZ` 低于这个值就传送到落点上方，转成下落段）
	/// </summary>
	public const float COB_RISE_LIMIT_Z = -700.0f;

	/// <summary>
	/// 玉米炮「落地」的高度线（原版 `aGroundZ = -40`：`mPosZ` 高过它就引爆）
	/// </summary>
	public const float COB_GROUND_Z = -40.0f;

	/// <summary>
	/// 下落段每 tick 的下坠速度（原版 `mVelZ = 8.0f`，与上升段 `lob_vz` 对称）
	/// </summary>
	public const float COB_FALL_VZ = 8.0f;

	/// <summary>
	/// 玉米炮贴图按飞行高度缩小（原版 `Draw()`：`200 / (Clamp(-mPosZ, 0, 200) + 200)`）
	/// </summary>
	public const float COB_SCALE_HEIGHT = 200.0f;

	/// <summary>
	/// 落点格左上角（原版 `mCobTargetX`）到爆炸圈圆心的横向距离：
	/// `KillAllZombiesInRadius(mRow, mPosX + 80, mPosY + 40, ...)`
	/// </summary>
	public const float COB_TARGET_OFFSET_X = 80.0f;

	/// <summary>
	/// 落点格顶（原版 `mPosY = GridToPixelY(落点列, 落点行)`）到爆炸圈圆心的纵向距离（`mPosY + 40`）
	/// </summary>
	public const float COB_TARGET_OFFSET_Y = 40.0f;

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
	/// 屋顶的影子再抬 12（原版 `Projectile::Projectile()` 的 `if (mBoard->StageHasRoof()) mShadowY -= 12.0f`）。
	///
	/// 别把它当成纯视觉：`mShadowY` 同时是「弹体离地高度」的基准，屋顶坡面挡弹的判定
	/// （`_track_ground()`）就是拿它减弹体 y，抬不抬这 12 会差出半格射程。
	/// </summary>
	public const float ROOF_SHADOW_LIFT = 12.0f;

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
	/// 联机镜像：客户端只画这一颗（不自己飞、不判命中、不判过期），位置 / 存亡全听房主快照
	///
	/// 由 `NetplaySnapshot` 建出来后置位；本体的开火方从不碰它，单机恒 false。
	/// </summary>
	public bool puppet = false;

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
	/// 已经被哪一列的火炬树桩换过弹（原版 `mHitTorchwoodGridX`；-1 = 还没换过）。
	/// 换出来的豌豆不能在同一根火炬上再被换成火球，所以换弹时要记下那根火炬的列。
	/// </summary>
	public int hit_torchwood_col = -1;

	/// <summary>
	/// 静态贴图子弹的 `Sprite` 子节点（与 `Animator` 二选一）
	/// </summary>
	private Sprite2D _sprite = null;

	/// <summary>
	/// 贴图原始尺寸（未乘缩放）：`centered` 精灵按它补到中心，也是原版 `mWidth / mHeight` 的口径
	/// </summary>
	private Vector2 _cel_size = Vector2.Zero;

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
	/// 玉米加农炮：出膛点（节点原点 = 贴图左上角）/ 伤害圈圆心（板坐标）
	/// </summary>
	private Vector2 _cob_muzzle = Vector2.Zero;

	private Vector2 _cob_impact = Vector2.Zero;

	/// <summary>
	/// 玉米炮当前高度（原版 `mPosZ`：负值 = 在空中，0 = 贴地）
	/// </summary>
	private float _cob_pos_z = 0.0f;

	private float _cob_vel_z = 0.0f;

	private float _cob_acc_z = 0.0f;

	/// <summary>
	/// 上升段（往屏幕外飞）/ 下落段（在落点上方竖直落下）
	/// </summary>
	private bool _cob_falling = false;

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
		if (def == null)
		{
			Log.Error("Bullet：子弹定义为空，无法装配");
			return false;
		}
		if (def.id == "")
		{
			Log.Error($"Bullet：子弹定义缺 id（{def.display_name}），装配被拒绝");
			return false;
		}
		definition = def;
		source = source_;
		damage = def.damage;
		if (faction_ == Entity.Faction.NONE && source_ != null)
		{
			faction_ = source_.faction;
		}
		if (!_setup_entity(def.id, def.display_name, 1))
		{
			return false;
		}
		set_faction(faction_);
		pierce_left = def.pierces() ? -1 : 0;
		return _setup_visual();
	}

	/// <summary>
	/// 外观：静态贴图（场景里预置或补建 `Sprite`）或 R2GA 动画（`_create_animator()` 已挂好）
	/// </summary>
	public bool _setup_visual()
	{
		if (definition.texture_path != "")
		{
			Texture2D texture = AssetRegistry.get_texture(definition.texture_path);
			if (texture == null)
			{
				Log.Error($"Bullet：取不到贴图 {definition.texture_path}（{definition.id}）");
				return false;
			}
			_sprite = GetNodeOrNull<Sprite2D>("Sprite");
			if (_sprite == null)
			{
				_sprite = new Sprite2D();
				_sprite.Name = "Sprite";
				AddChild(_sprite);
			}
			_sprite.Texture = texture;
			_sprite.Centered = true;
			_sprite.Scale = new Vector2(definition.scale_factor, definition.scale_factor);
			_cel_size = texture.GetSize();
			_setup_bullet_shadow();
			return true;
		}
		if (definition.reanim_path != "")
		{
			if (animator == null)
			{
				Log.Error($"Bullet：动画建立失败（{definition.id}）");
				return false;
			}
			_setup_bullet_shadow();
			return true;
		}
		Log.Error($"Bullet：{definition.id} 既没有贴图也没有动画场景");
		return false;
	}

	/// <summary>
	/// 子弹不强制要有动画：没有 reanim 的子弹返回 null，`_requires_animator()` 放行
	/// </summary>
	public override ReanimAnimator _create_animator()
	{
		if (definition == null || definition.reanim_path == "")
		{
			return null;
		}
		ReanimAnimator animator_node = GetNodeOrNull<ReanimAnimator>("Animator");
		if (animator_node == null)
		{
			animator_node = new ReanimAnimator();
		}
		if (!animator_node.setup_scene(definition.reanim_path, "Bullet"))
		{
			if (animator_node.GetParent() == null)
			{
				animator_node.Free();
			}
			return null;
		}
		if (!animator_node.play(definition.animation, true))
		{
			Log.Warn($"Bullet：动画场景里没有 {definition.animation}（{definition.id}）");
		}
		return animator_node;
	}

	public override bool _requires_animator()
	{
		return false;
	}

	/// <summary>
	/// 子弹原画朝右（植物子弹的方向）；倒飞 / 僵尸子弹靠 `launch()` 镜像
	/// </summary>
	public override int _native_facing()
	{
		return 1;
	}

	public override string _log_tag()
	{
		return "Bullet";
	}

	#endregion

	/// <summary>
	/// 子弹压在同一行的僵尸(30)之上、小推车(46)之下（原版 `PROJECTILE` 305000 < `LAWN_MOWER` 306000）
	/// </summary>
	public override int _z_index_offset()
	{
		return RenderLayers.ROW_BULLET;
	}

	#region 发射 / 运动

	/// <summary>
	/// 单发覆盖弹道（三重射手）：在 `launch()` 之前设，空 = 照定义
	/// </summary>
	public void set_motion_override(StringName motion)
	{
		_motion_override = motion;
	}

	/// <summary>
	/// 本颗子弹实际用的弹道
	/// </summary>
	public StringName get_motion()
	{
		if (_motion_override != "")
		{
			return _motion_override;
		}
		return definition != null ? definition.motion : BulletDef.MOTION_STRAIGHT;
	}

	/// <summary>
	/// 杨桃星星的换行口径（`BattleMap` 的格高 / 行数）：斜飞时按 y 重算 `lane`
	/// </summary>
	public void set_star_grid(float top, float row_height, int rows)
	{
		_star_grid_top = top;
		_star_row_height = row_height;
		_star_rows = rows;
	}

	/// <summary>
	/// 从 `from` 发射。`direction_index` 给杨桃选 5 个方向之一；`target` 给追踪弹用；
	/// `shadow_y_arg` 是影子落点（见 `Plant.get_bullet_shadow_y()`；不传就在入场后按所在行现算）
	/// </summary>
	public void launch(Vector2 from, int direction_index = 0, Node2D target = null, float shadow_y_arg = float.NaN)
	{
		if (definition == null)
		{
			Log.Warn("Bullet：还没 setup，launch 被忽略");
			return;
		}
		Position = from;
		age = 0.0f;
		_hit_targets.Clear();
		_target = target;
		shadow_y = shadow_y_arg;
		float speed = definition.speed_per_tick * TICKS_PER_SECOND;
		_accel_y = definition.lob_acc * TICKS_PER_SECOND * TICKS_PER_SECOND;
		_spin_deg = definition.rotation_deg;
		_spin_rate_deg = definition.spin_per_tick() * TICKS_PER_SECOND;
		bool backwards = false;
		StringName motion = get_motion();
		if (motion == BulletDef.MOTION_STRAIGHT || motion == BulletDef.MOTION_PUFF)
		{
			velocity = new Vector2(speed, 0.0f);
		}
		else if (motion == BulletDef.MOTION_BACKWARDS)
		{
			velocity = new Vector2(-speed, 0.0f);
			backwards = true;
		}
		else if (motion == BulletDef.MOTION_STAR)
		{
			/* 原版 `Star`：`mAngle = randi() % 5 * PI / 3`，`mVelX/Y` 各带 3.33 */
			float angle = 0.0f;
			if (definition.star_angles.Length > 0)
			{
				angle = definition.star_angles[direction_index % definition.star_angles.Length];
			}
			velocity = Vector2.Right.Rotated(Mathf.DegToRad(angle)) * speed;
		}
		else if (motion == BulletDef.MOTION_LOBBED)
		{
			velocity = new Vector2(speed, definition.lob_vz * TICKS_PER_SECOND);
		}
		else if (motion == BulletDef.MOTION_THREEPEATER)
		{
			float side = direction_index % 2 == 0 ? -1.0f : 1.0f;
			velocity = new Vector2(speed, side * 3.0f * TICKS_PER_SECOND);
		}
		else if (motion == BulletDef.MOTION_HOMING)
		{
			velocity = new Vector2(speed, 0.0f);
		}
		else if (motion == BulletDef.MOTION_COB)
		{
			/* 玉米炮不走 `mVelX`：`_drive_cob()` 按飞行进度插值 */
			velocity = Vector2.Zero;
		}
		else
		{
			velocity = new Vector2(speed, 0.0f);
		}
		set_facing(backwards ? -1 : 1);
		if (_sprite != null)
		{
			_sprite.FlipH = backwards;
		}
		_update_visual();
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
		if (definition == null)
		{
			Log.Warn("Bullet：还没 setup，launch_lobbed 被忽略");
			return;
		}
		Position = from;
		age = 0.0f;
		_hit_targets.Clear();
		_lob_aimed = true;
		_lob_origin_y = from.Y;
		_lob_ground_delta = ground_delta;
		/* 出膛点的「行顶 → 地面」高度差（屋顶斜坡用；平地是 0） */
		_lob_ground_origin = _callable_valid(ground_delta) ? ground_delta.Call(from.X).AsSingle() : 0.0f;
		shadow_y = shadow_y_arg;
		_lob_pos_z = 0.0f;
		_lob_hittable = false;
		_lob_min_z = definition.lob_min_z;
		_lob_ground_z = definition.lob_ground_z;
		_accel_y = definition.lob_acc * TICKS_PER_SECOND * TICKS_PER_SECOND;
		Vector2 target_center = target_rect.GetCenter();
		/* 目标处的地面高度（相对出膛点那一行）：z_target 是「还得往下掉多少才贴地」 */
		float ground_at_target = 0.0f;
		if (_callable_valid(ground_delta))
		{
			ground_at_target = ground_delta.Call(target_center.X).AsSingle();
		}
		float z_target = target_center.Y - from.Y - ground_at_target;
		_lob_vel_z = z_target / LOB_FLIGHT_SECONDS - LOB_VZ_BIAS * TICKS_PER_SECOND;
		/* 原版固定 120 tick；这里按同一组抛物线方程解出真实落地时刻（保证一定砸中目标高度） */
		float flight = LOB_FLIGHT_SECONDS;
		if (_accel_y > 0.0f)
		{
			float discriminant = _lob_vel_z * _lob_vel_z + 2.0f * _accel_y * z_target;
			if (discriminant >= 0.0f)
			{
				flight = (-_lob_vel_z + Mathf.Sqrt(discriminant)) / _accel_y;
			}
		}
		flight = Mathf.Clamp(flight, 0.5f, 2.5f);
		float dx = target_center.X - from.X;
		float direction = dx >= 0.0f ? 1.0f : -1.0f;
		velocity = new Vector2(direction * Mathf.Max(Mathf.Abs(dx), LOB_MIN_RANGE_X) / flight, 0.0f);
		_spin_deg = definition.rotation_deg;
		_spin_rate_deg = 0.0f;
		/* 原版投手弹「向右飞不镜像」：抛射物素材朝右，往左飞才翻 */
		set_facing(direction > 0.0f ? 1 : -1);
		if (_sprite != null)
		{
			_sprite.FlipH = direction < 0.0f;
		}
		_update_lob_rotation();
		_update_visual();
	}

	/// <summary>
	/// 玉米加农炮：先竖直向上飞出屏幕上沿，再传送到落点正上方竖直落下，砸到 `COB_GROUND_Z` 引爆
	///
	/// 照原版 `Projectile::UpdateLobMotion()` 的两段式（不是弧线）：
	///   · 出膛点在炮口（原版 `(mX-44, mY-184)`），`mPosZ` 从 0 起按 `lob_vz = -8` / tick 上升；
	///   · `mPosZ &lt; -700` 时传送到落点：`mPosX = cobTargetX`、`mPosY = GridToPixelY(落点列, 落点行)`，
	///     并把 `mVelZ` 翻成 `+8`、`mRotation` 转成 `-PI/2`（竖直落下）；
	///   · `mPosZ &gt; -40` 就算砸地，伤害圈圆心 = `(mPosX + 80, mPosY + 40)`。
	///
	/// [param from] 炮口（节点原点，等价原版 `(mX, mY)` 口径）；[param impact_center] 伤害圈圆心
	/// （板坐标，由发射方按 `mCobTargetX + 80 / GridToPixelY + 40` 算好）；[param row] 落点行。
	/// </summary>
	public void launch_cob(Vector2 from, Vector2 impact_center, int row)
	{
		Position = from;
		age = 0.0f;
		_hit_targets.Clear();
		_cob_muzzle = from;
		_cob_impact = impact_center;
		_cob_pos_z = 0.0f;
		_cob_vel_z = definition != null ? definition.lob_vz : -8.0f;
		_cob_acc_z = definition != null ? definition.lob_acc : 0.0f;
		_cob_falling = false;
		_cob_arrived = false;
		lane = row;
		_lob_aimed = false;
		/* 上升段原版不改 mRotation（横着飞），落到落点上方才转成竖直 */
		_spin_deg = 0.0f;
		_spin_rate_deg = 0.0f;
		set_facing(1);
		_update_visual();
	}

	/// <summary>
	/// 推进一帧；宿主也可以关掉 `_process` 自己每 tick 调
	/// </summary>
	public void advance(float delta)
	{
		if (definition == null || !is_alive())
		{
			return;
		}
		if (puppet)
		{
			// 联机镜像：只推进表现（出场缩放 / 地面影子），位置与存亡由快照给
			age += delta;
			_update_visual();
			return;
		}
		age += delta;
		/* 原版按 60Hz 逐 tick 走，这里按秒积分一次 */
		_drive(delta);
		if (!_lob_aimed)
		{
			_spin_deg += _spin_rate_deg * delta;
		}
		if (definition.lifetime > 0.0f && age >= definition.lifetime)
		{
			die();
			return;
		}
		_update_visual();
	}

	/// <summary>
	/// 弹道：默认按 `BulletDef.motion` 推进；新运动类型覆盖它
	/// </summary>
	public void _drive(float delta)
	{
		float ticks = delta * TICKS_PER_SECOND;
		/* 原版 `UpdateMotion()` 的 `aOldY = GetPosYBasedOnRow(mPosX, mRow)`：坡度差与换行判定都用**推进前**的
		   位置 / 行，免得星星果斜飞换行时按整行高度跳一下（原版也是传 `aOldRow`） */
		float prev_x = Position.X;
		float prev_y = Position.Y;
		int prev_lane = lane;
		StringName motion = get_motion();
		if (motion == BulletDef.MOTION_LOBBED)
		{
			if (_lob_aimed)
			{
				/* 原版 `UpdateLobMotion()`：带 mPosZ 的投手弹走抛物线 + 地面跟随 */
				_drive_lobbed(delta);
			}
			else
			{
				/* 没有瞄准点的投手弹（关卡直接丢的）只按重力落，不做地面跟随 */
				velocity.Y += _accel_y * delta;
				Position += velocity * delta;
			}
		}
		else if (motion == BulletDef.MOTION_THREEPEATER)
		{
			/* 原版三重射手：上下两颗 y 方向每 tick 乘 0.97 收敛（`pow(0.97, ticks)`） */
			Position += velocity * delta;
			velocity = new Vector2(velocity.X, velocity.Y * Mathf.Pow(0.97f, ticks));
		}
		else if (motion == BulletDef.MOTION_HOMING)
		{
			float before_y = Position.Y;
			_steer(delta);
			Position += velocity * delta;
			/* 原版 `mShadowY += mVelY`：影子跟着弹体一起升降，而不是钉在某一行的地面 */
			if (!float.IsNaN(shadow_y))
			{
				shadow_y += Position.Y - before_y;
			}
			_spin_deg = Mathf.RadToDeg(velocity.Angle());
			_sync_homing_lane();
		}
		else if (motion == BulletDef.MOTION_STAR)
		{
			Position += velocity * delta;
			_sync_star_lane();
		}
		else if (motion == BulletDef.MOTION_COB)
		{
			_drive_cob(delta);
		}
		else
		{
			Position += velocity * delta;
		}
		_track_ground(prev_x, prev_y, prev_lane);
	}

	/// <summary>
	/// 地面线跟随 + 「坡面挡弹」（原版 `Projectile::UpdateMotion()` 的 `mShadowY += aSlopeHeightChange`
	/// 与 `Projectile::CheckForHighGround()`）。
	///
	/// 屋顶的地面往右抬高（`BattleMap.get_ground_y()` 在 x &lt; 440 时按 0.25 px/px 收），
	/// 平射弹的 y 不变、影子（= 地面线 `mShadowY`）却一路往上跟 —— 两者一旦差到门限以内，
	/// 就算这发弹**撞在坡面上**：播撞击音 + 世界坐标溅痕，然后收场。
	/// 平地这条差值是常数，永远触发不了；屋顶左边（第 0~4 列）的直射植物因此只有一格多的射程，
	/// 这也是屋顶世界必须靠投手的原因（原版同）。
	///
	/// [param prev_x] / [param prev_y] / [param prev_lane]：这一帧推进前的位置与所在行
	/// </summary>
	private void _track_ground(float prev_x, float prev_y, int prev_lane)
	{
		StringName motion = get_motion();
		if (motion == BulletDef.MOTION_LOBBED || motion == BulletDef.MOTION_COB)
		{
			/* 这两条自己管地面：抛物线把 mPosZ 抵回来（`_drive_lobbed`）、玉米炮按落点重算，
			   原版对 COBBIG 也把 `aSlopeHeightChange` 写死成 0 —— 别再叠一次 */
			return;
		}
		if (definition == null || !is_alive() || float.IsNaN(shadow_y))
		{
			return;
		}
		if (motion == BulletDef.MOTION_THREEPEATER || motion == BulletDef.MOTION_STAR)
		{
			/* 原版 `mShadowY += mVelY`：上下斜飞的弹影子跟着弹体一起升降，不按地面收
			   （所以星星果斜下飞不会平白撞地，只有坡度才收得动它） */
			shadow_y += Position.Y - prev_y;
		}
		BattleMap map = _find_battle_map();
		if (map != null && prev_lane >= 0)
		{
			shadow_y += map.get_ground_y(Position.X, prev_lane) - map.get_ground_y(prev_x, prev_lane);
		}
		float limit = _ground_impact_limit();
		if (!float.IsNaN(limit) && shadow_y - Position.Y < limit)
		{
			_impact_ground();
		}
	}

	/// <summary>
	/// 原版 `Projectile::CheckForHighGround()` 的 `aShadowDelta` 门限（`mShadowY - mPosY` 小于它就撞地）：
	/// 豌豆 / 寒冰豌豆 / 火豌豆 / 仙人掌尖刺 28、孢子 0、星星 23；投手弹 / 篮球 / 僵尸豌豆原版不判。
	/// 玉米炮在原版名单里，但它的坡度项被写死成 0（且走 `cob` 弹道，`_track_ground` 直接跳过）。
	/// </summary>
	private float _ground_impact_limit()
	{
		StringName id = definition.id;
		if (id == "pvz:pea" || id == "pvz:snowpea" || id == "pvz:fireball" || id == "pvz:spike")
		{
			return 28.0f;
		}
		if (id == "pvz:puff")
		{
			return 0.0f;
		}
		if (id == "pvz:star")
		{
			return 23.0f;
		}
		return float.NaN;
	}

	/// <summary>
	/// 弹体自己撞在坡面 / 地面上（原版 `DoImpact(nullptr)`）：没有被打中的僵尸，
	/// 照样播撞击音与世界坐标溅痕，然后收场。
	/// </summary>
	private void _impact_ground()
	{
		BulletImpactEffect.play_ground(this);
		die();
	}

	/// <summary>
	/// 玉米炮的一帧：照原版 `UpdateLobMotion()` 积 `mPosZ`
	/// （`mPosZ += mVelZ + 0.5 * mAccZ`、`mVelZ += mAccZ`，都是每 tick 一步）
	///
	/// 上升段只动 y，不做任何命中判定；越过 `COB_RISE_LIMIT_Z` 后传到落点上方转下落，
	/// 落进 `COB_GROUND_Z` 就引爆。
	///
	/// 下落段的位置口径照原版：`mPosX = mCobTargetX`、`mPosY = GridToPixelY(落点列, 落点行)`，
	/// 只有 `mPosZ` 在动 —— 节点原点是**未缩放贴图左上角**（`_sprite.Position = cel 中心`），
	/// 贴图围绕自己的中心缩放，所以不能拿爆炸圈圆心减半张贴图去反推位置。
	/// 原版绘制中心 = `(mPosX + celW/2, mPosY + mPosZ + celH/2)`，`mPosZ = -40` 时正好停在落点格顶。
	/// </summary>
	public void _drive_cob(float delta)
	{
		float ticks = delta * TICKS_PER_SECOND;
		if (!_cob_falling)
		{
			_cob_pos_z += _cob_vel_z * ticks + 0.5f * _cob_acc_z * ticks * ticks;
			_cob_vel_z += _cob_acc_z * ticks;
			Position = _cob_muzzle + new Vector2(0.0f, _cob_pos_z);
			if (_cob_pos_z >= COB_RISE_LIMIT_Z)
			{
				return;
			}
			/* 原版：mVelZ = 8、mRow = mCobTargetRow、mRotation = -PI/2
			 * （`set_cell()` 顺手把 row 也换了；这里只在换行时调，免得每帧刷渲染层） */
			_cob_falling = true;
			_cob_vel_z = COB_FALL_VZ;
			_spin_deg = -90.0f;
		}
		_cob_pos_z += _cob_vel_z * ticks;
		_cob_vel_z += _cob_acc_z * ticks;
		Position = new Vector2(
				_cob_impact.X - COB_TARGET_OFFSET_X,
				_cob_impact.Y - COB_TARGET_OFFSET_Y + _cob_pos_z);
		if (_cob_pos_z > COB_GROUND_Z && !_cob_arrived)
		{
			_explode_cob();
		}
	}

	/// <summary>
	/// 玉米炮落地：半径 115、上下各扩一行，圈内僵尸全部 `ApplyBurn()`（原版 `KillAllZombiesInRadius(..., theBurn = true)`）
	///
	/// 原版这里是**烧死**口径（`Board.cpp:11832` 的 `theBurn` 分支调 `Zombie::ApplyBurn()`），
	/// 不是普通 1800 平伤：总血 ≥ 1800 的只吃 1800（巨人剩一截），其余直接换成炭黑尸体。
	/// 之前按 `take_damage()` 结算，被炸死的僵尸走普通死亡、不出焦尸，和樱桃 / 火爆辣椒的口径也不一致。
	/// </summary>
	public void _explode_cob()
	{
		_cob_arrived = true;
		Node parent = get_effect_layer();
		/* 原版 `KillAllZombiesInRadius(mRow, mPosX + 80, mPosY + 40, ...)`：圆心在落点格中心附近 */
		Vector2 center = _cob_impact;
		if (parent != null)
		{
			foreach (Node child in parent.GetChildren())
			{
				Zombie zombie = child as Zombie;
				if (zombie == null || !zombie.is_alive())
				{
					continue;
				}
				/* 原版 `KillAllZombiesInRadius(..., 1)`：上下各扩一行，boss 不受行限制 */
				if (!zombie.is_boss() && Mathf.Abs(zombie.lane - lane) > COB_ROW_RANGE)
				{
					continue;
				}
				if (!zombie.effected_by_damage(get_damage_flags()))
				{
					continue;
				}
				if (_distance_to_rect(center, zombie.get_zombie_rect()) > COB_RADIUS)
				{
					continue;
				}
				zombie.apply_burn(this);
			}
		}
		/* 原版 `DoImpact(nullptr)`：BLASTMARK + POPCORNSPLASH 粒子、`SOUND_DOOMSHROOM`、震屏（本作暂无板级 shake） */
		BulletImpactEffect.play_cob(this);
		/* `KillAllZombiesInRadius()` 末尾：落点格 ±1 内的梯子一起拆 */
		BattleMap map = _find_battle_map();
		if (map != null)
		{
			int impact_col = Mathf.RoundToInt((center.X - BattleMap.LAWN_XMIN) / map.cell_width);
			Ladder.die_in_area(this, lane, impact_col, COB_ROW_RANGE);
		}
		die();
	}

	/// <summary>
	/// 玉米炮的伤害圈圆心（板坐标）：上升段还没换算时是发射方传来的落点圆心
	/// </summary>
	public Vector2 get_cob_impact_center()
	{
		return _cob_impact;
	}

	/// <summary>
	/// 点到矩形的最短距离（玉米炮圆形伤害圈用）
	/// </summary>
	public static float _distance_to_rect(Vector2 point, Rect2 rect)
	{
		Vector2 closest = new Vector2(
			Mathf.Clamp(point.X, rect.Position.X, rect.Position.X + rect.Size.X),
			Mathf.Clamp(point.Y, rect.Position.Y, rect.Position.Y + rect.Size.Y));
		return point.DistanceTo(closest);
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
		_lob_vel_z += _accel_y * delta;
		_lob_pos_z += _lob_vel_z * delta;
		Position = new Vector2(Position.X + velocity.X * delta, Position.Y);
		float ground_delta_value = 0.0f;
		if (_callable_valid(_lob_ground_delta))
		{
			ground_delta_value = _lob_ground_delta.Call(Position.X).AsSingle();
		}
		Position = new Vector2(Position.X, _lob_origin_y + _lob_pos_z + ground_delta_value);
		_update_lob_rotation();
		/* 原版 `mMinCollisionZ`：落到这条高度线以下才允许结算命中 */
		if (age >= LOB_HIT_MIN_AGE && _lob_vel_z > 0.0f)
		{
			_lob_hittable = true;
		}
		if (_lob_pos_z > _lob_ground_z)
		{
			die();
		}
	}

	/// <summary>
	/// 原版 `mRotation = 0.3f - 0.7f * mVelZ * PI * 0.25f`：投手弹按竖直速度翻跟头
	/// </summary>
	public void _update_lob_rotation()
	{
		float vel_z_per_tick = _lob_vel_z / TICKS_PER_SECOND;
		_spin_deg = Mathf.RadToDeg(0.3f - 0.7f * vel_z_per_tick * Mathf.Pi * 0.25f);
	}

	/// <summary>
	/// 星星换行：原版 `PixelToGridYKeepOnBoard()`；飞出上下边界就收场（原版 `mPosY &gt; 600 || &lt; 0`）
	/// </summary>
	public void _sync_star_lane()
	{
		if (_star_rows <= 0 || _star_row_height <= 0.0f)
		{
			return;
		}
		/* 原版 `PixelToGridYKeepOnBoard()`：飞出上下边就消失 */
		if (Position.Y < -40.0f || Position.Y > _star_grid_top + _star_rows * _star_row_height)
		{
			die();
			return;
		}
		int new_lane = Mathf.Clamp((int)Mathf.Floor((Position.Y - _star_grid_top) / _star_row_height), 0, _star_rows - 1);
		if (new_lane != lane)
		{
			set_cell(new_lane);
		}
	}

	public override void _Process(double delta)
	{
		advance((float)delta);
	}

	/// <summary>
	/// 追踪：照原版 `Projectile::UpdateNormalMotion()` 的 `MOTION_HOMING` 支
	///
	///   · 目标点 = `ZombieTargetLeadX(0)`（受击框中心 x）+ 受击框中心 y；
	///   · 弹体点 = 40×40 框中心；
	///   · `motion += toTarget * (0.001 * mProjectileAge)` 后归一化、再乘固定 2 px/tick
	///     —— 飞得越久转向越猛（不是简单的 lerp 追点）。
	/// </summary>
	public void _steer(float delta)
	{
		if (_target == null || !GodotObject.IsInstanceValid(_target))
		{
			return;
		}
		Zombie zombie = _target as Zombie;
		if (zombie == null || !zombie.is_alive() || !zombie.effected_by_damage(get_damage_flags()))
		{
			return;
		}
		Rect2 zombie_rect = zombie.get_zombie_rect();
		var target_center = new Vector2(
				zombie_rect.Position.X + zombie_rect.Size.X * 0.5f,
				zombie_rect.Position.Y + zombie_rect.Size.Y * 0.5f);
		Vector2 center = Position + get_collision_rect().Size * 0.5f;
		Vector2 to_target = target_center - center;
		if (to_target.LengthSquared() < 1.0f)
		{
			return;
		}
		float age_ticks = age * TICKS_PER_SECOND;
		Vector2 motion = velocity / TICKS_PER_SECOND;
		motion += to_target.Normalized() * (0.001f * age_ticks);
		if (motion.LengthSquared() < 0.000001f)
		{
			return;
		}
		motion = motion.Normalized() * HOMING_SPEED;
		velocity = motion * TICKS_PER_SECOND;
	}

	/// <summary>
	/// 追踪弹当前锁定的目标（原版 `mTargetZombieID`）；没有返回 null
	/// </summary>
	public Entity get_homing_target()
	{
		return _target as Entity;
	}

	/// <summary>
	/// 目标还在不在（原版 `ZombieTryToGet(mTargetZombieID)` 判空）：不在就不再卡出屏回收
	/// </summary>
	public bool has_homing_target()
	{
		if (_target == null || !GodotObject.IsInstanceValid(_target))
		{
			return false;
		}
		return _target is not Entity entity || entity.is_alive();
	}

	/// <summary>
	/// 追踪弹换行：原版 `mRow = PixelToGridYKeepOnBoard(mPosX, mPosY)`
	/// （只影响渲染层级；命中只认锁定的那只僵尸，见 `BulletCollision`）
	/// </summary>
	public void _sync_homing_lane()
	{
		BattleMap map = _find_battle_map();
		if (map == null || map.rows <= 0)
		{
			return;
		}
		int new_lane = 0;
		for (int row = 0; row < map.rows; row++)
		{
			if (Position.Y >= map.grid_to_pixel(0, row).Y)
			{
				new_lane = row;
			}
		}
		if (new_lane != lane)
		{
			set_cell(new_lane);
		}
	}

	public void _update_visual()
	{
		if (_sprite != null)
		{
			/* 原版贴图按左上角画在 (mPosX, mPosY)，这里把子节点补到中心 */
			_sprite.Position = _cel_size * 0.5f;
			_sprite.Rotation = Mathf.DegToRad(_spin_deg);
			/* 出场缩放：原版孢子 `TodAnimateCurveFloat(0, 30, age, 0.3, 1.0, LINEAR)` */
			float factor = definition.scale_factor;
			if (definition.scale_from > 0.0f && definition.scale_ramp > 0.0f)
			{
				factor = Mathf.Lerp(definition.scale_from, definition.scale_factor,
					Mathf.Clamp(age / definition.scale_ramp, 0.0f, 1.0f));
			}
			/* 玉米炮飞得越高越小（原版 `Draw()`：`200 / (Clamp(-mPosZ, 0, 200) + 200)`） */
			if (get_motion() == BulletDef.MOTION_COB)
			{
				float height = Mathf.Clamp(-_cob_pos_z, 0.0f, COB_SCALE_HEIGHT);
				factor *= COB_SCALE_HEIGHT / (height + COB_SCALE_HEIGHT);
			}
			_sprite.Scale = new Vector2(factor, factor);
		}
		if (animator != null)
		{
			animator.Position = definition.reanim_offset;
		}
		_update_bullet_shadow();
	}

	/// <summary>
	/// 地面影子（原版 `Projectile::DrawShadow()`）：贴在所在行地面上，跟着弹体 x 走、按飞行高度缩小
	/// </summary>
	public void _setup_bullet_shadow()
	{
		if (definition == null || SHADOW_EXCLUDED.Contains(definition.id) || _bullet_shadow != null)
		{
			return;
		}
		Texture2D texture = AssetRegistry.get_texture(SHADOW_TEXTURE);
		if (texture == null)
		{
			Log.Warn($"Bullet：影子贴图取不到（{SHADOW_TEXTURE}）");
			return;
		}
		_bullet_shadow = new Sprite2D();
		_bullet_shadow.Name = "BulletShadow";
		_bullet_shadow.Texture = texture;
		_bullet_shadow.Hframes = SHADOW_COLUMNS;
		_bullet_shadow.Centered = false;
		_bullet_shadow.ZIndex = -1;
		_bullet_shadow.Visible = false;
		AddChild(_bullet_shadow);
		MoveChild(_bullet_shadow, 0);
	}

	/// <summary>
	/// 白天 / 夜晚两张影子（原版 `IMAGE_PEA_SHADOWS` 的帧 0 / 1）
	/// </summary>
	public void _sync_bullet_shadow_frame()
	{
		if (_bullet_shadow == null)
		{
			return;
		}
		Variant map = _find_battle_map();
		bool night = false;
		if (map.VariantType != Variant.Type.Nil)
		{
			GodotObject map_node = map.AsGodotObject();
			if (map_node != null)
			{
				night = map_node.Call("is_night").AsBool();
			}
		}
		_bullet_shadow.Frame = night ? 1 : 0;
	}

	public void _update_bullet_shadow()
	{
		if (_bullet_shadow == null || definition == null)
		{
			return;
		}
		if (float.IsNaN(shadow_y))
		{
			shadow_y = _compute_shadow_y();
		}
		if (float.IsNaN(shadow_y))
		{
			_bullet_shadow.Visible = false;
			return;
		}
		GodotDictionary style = SHADOW_STYLES.TryGetValue(definition.id, out Variant style_v)
			? (GodotDictionary)style_v
			: new GodotDictionary();
		float factor = style.TryGetValue("scale", out Variant scale_v) ? scale_v.AsSingle() : 1.0f;
		if (_lob_aimed)
		{
			/* 抛物线按「离地高度」缩小（原版 200 / (clamp(-mPosZ, 0, 200) + 200)） */
			factor *= 200.0f / (Mathf.Clamp(-_lob_pos_z, 0.0f, 200.0f) + 200.0f);
		}
		Vector2 offset = new Vector2(
			style.TryGetValue("x", out Variant x_v) ? x_v.AsSingle() : 0.0f,
			style.TryGetValue("y", out Variant y_v) ? y_v.AsSingle() : 0.0f);
		float ground = shadow_y;
		if (_callable_valid(_lob_ground_delta))
		{
			ground += _lob_ground_delta.Call(Position.X).AsSingle() - _lob_ground_origin;
		}
		_bullet_shadow.Position = new Vector2(offset.X, ground - Position.Y + offset.Y);
		_bullet_shadow.Scale = new Vector2(factor, factor);
		_bullet_shadow.Visible = true;
	}

	/// <summary>
	/// 没显式传落点时按自己所在行现算（原版 `GridToPixelY(gridX, row) + 67`，屋顶再 -12）：
	/// 取的是弹体当前 x 处的**地面线**，屋顶斜坡因此也能贴住
	/// </summary>
	public float _compute_shadow_y()
	{
		BattleMap map = _find_battle_map();
		if (map == null || lane < 0)
		{
			return float.NaN;
		}
		float y = map.get_ground_y(Position.X, lane) + SHADOW_GROUND_OFFSET;
		if (map.is_roof_stage())
		{
			y -= ROOF_SHADOW_LIFT;
		}
		return y;
	}

	/// <summary>往上找所在棋盘（`BattleMap`）；不在战场里（图鉴 / 预览）返回 null</summary>
	public BattleMap _find_battle_map()
	{
		if (context != null && context.map != null && IsInstanceValid(context.map))
		{
			return context.map;
		}
		Node node = GetParent();
		while (node != null)
		{
			if (node is BattleMap map)
			{
				return map;
			}
			node = node.GetParent();
		}
		return null;
	}

	#endregion

	#region 拖尾

	public override void _Ready()
	{
		base._Ready();
		_spawn_trail();
		_sync_bullet_shadow_frame();
	}

	/// <summary>
	/// 拖尾：原版 `Projectile::Projectile()` 里 `AttachParticle(mAttachmentID, ..., 13, 13)`；
	/// 跟着弹体走，参数表的 `follow` 由这里补（相对草坪层的坐标）
	/// </summary>
	public void _spawn_trail()
	{		if (definition == null || definition.trail.Count == 0 || _trail != null)
		{
			return;
		}
		Node parent = get_effect_layer();
		if (parent == null)
		{
			return;
		}
		Vector2 offset = definition.trail_offset;
		/* 原版 `Projectile::Projectile()` 的 `AttachParticle(mAttachmentID, ..., 13, 13)`：
		   别直接让拖尾拿住弹体（弹体先收场、拖尾还活的那几帧会拿到已释放节点），
		   所以捕获一个「最后位置」数组，弹体有效就刷新它，失效就停在最后位置。 */
		var anchor = new Godot.Collections.Array<Vector2> { Position };
		Bullet self_ref = this;
		GodotDictionary trail_def = (GodotDictionary)definition.trail.Duplicate();
		trail_def["follow"] = Callable.From(() =>
		{
			if (self_ref != null && GodotObject.IsInstanceValid(self_ref) && !self_ref.IsQueuedForDeletion())
			{
				anchor[0] = self_ref.Position;
			}
			return anchor[0] + offset;
		});
		_trail = TodParticle.spawn(parent, Position + offset, trail_def);
	}

	/// <summary>
	/// 拖尾是 `loop` 的发射器（`PuffShroomTrail.xml` / `SnowPeaTrail.xml` 的 `SystemLoops 1`），
	/// 弹体一收场就把它一起收掉（原版跟随宿主 `DetachParticle`）
	/// </summary>
	public override void _ExitTree()
	{
		if (_trail != null && GodotObject.IsInstanceValid(_trail))
		{
			_trail.release();
		}
		_trail = null;
		base._ExitTree();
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
		if (definition == null)
		{
			return new Rect2(Position, new Vector2(40.0f, 40.0f));
		}
		if (definition.id == "pvz:pea" || definition.id == "pvz:snowpea" || definition.id == "pvz:zombie_pea")
		{
			return new Rect2(Position + new Vector2(-15.0f, 0.0f), new Vector2(55.0f, 40.0f));
		}
		if (definition.id == "pvz:melon" || definition.id == "pvz:wintermelon")
		{
			return new Rect2(Position + new Vector2(20.0f, 0.0f), new Vector2(60.0f, 40.0f));
		}
		if (definition.id == "pvz:spike")
		{
			return new Rect2(Position + new Vector2(-25.0f, 0.0f), new Vector2(65.0f, 40.0f));
		}
		if (definition.id == "pvz:fireball")
		{
			return new Rect2(Position, new Vector2(30.0f, 40.0f));
		}
		if (definition.id == "pvz:cobbig")
		{
			/* 原版 `Rect(mX + mWidth/2 - 115, mY + mHeight/2 - 115, 230, 230)`：mWidth / mHeight 是贴图原始尺寸 */
			return new Rect2(Position + _cel_size * 0.5f - new Vector2(115.0f, 115.0f), new Vector2(230.0f, 230.0f));
		}
		return new Rect2(Position, new Vector2(40.0f, 40.0f));
	}

	/// <summary>
	/// 本次伤害用哪套范围位：有单颗覆盖就用覆盖，否则取数据表
	/// </summary>
	public int get_damage_flags()
	{
		if (damage_flags_override >= 0)
		{
			return damage_flags_override;
		}
		return definition != null ? definition.damage_flags : 0;
	}

	/// <summary>
	/// 这颗弹是不是「按目标点起算的投手抛物线」（命中要连 y 一起判）
	/// </summary>
	public bool is_lob_aimed()
	{
		return _lob_aimed;
	}

	/// <summary>
	/// 这个目标现在能不能打：活着 + 敌对 + 本次飞行还没打过 + 伤害范围位放行
	/// </summary>
	public bool can_hit(Entity target)
	{
		if (target == null || !is_alive())
		{
			return false;
		}
		/* 投手弹要等过了最高点、开始下落才允许打（否则会在上升段擦到前面的僵尸） */
		if (_lob_aimed && !_lob_hittable)
		{
			return false;
		}
		/* 玉米炮飞行途中不碰任何僵尸，落点才结算 */
		if (get_motion() == BulletDef.MOTION_COB && !_cob_arrived)
		{
			return false;
		}
		if (!target.is_alive())
		{
			return false;
		}
		if (!is_hostile_to(target))
		{
			return false;
		}
		if (_hit_targets.Contains((int)target.GetInstanceId()))
		{
			return false;
		}
		Zombie zombie = target as Zombie;
		if (zombie != null && !zombie.effected_by_damage(get_damage_flags()))
		{
			return false;
		}
		return true;
	}

	/// <summary>
	/// 命中：自检 → 扣血（子弹本身是这次伤害的直接来源）→ `hit_target` → 子类扩展 → 按穿透决定继续飞还是收场
	///
	/// 返回是否真的结算了（同阵营 / 中立 / 重复命中 / 已死不结算，返回 false）。
	/// </summary>
	public bool hit(Entity target)
	{
		if (!can_hit(target))
		{
			return false;
		}
		/* 带穿透的子弹不能对同一个目标打两次（原版 `mHitTargets`） */
		_hit_targets.Add((int)target.GetInstanceId());
		StringName damage_type = _damage_type();
		GodotDictionary damage_effects = _damage_effects();
		/* 原版 `Projectile::GetDamageFlags()`：追踪弹从背后绕回来命中时穿盾
		   （`considerateHoming = mVelX < 0`，与僵尸朝向不同就打本体） */
		int damage_flags = 0;
		if (get_motion() == BulletDef.MOTION_HOMING && target is Zombie homing_target
				&& (velocity.X < 0.0f) != homing_target.is_walking_backwards())
		{
			damage_flags |= (int)Entity.DamageFlag.BYPASSES_SHIELD;
		}
		target.take_damage(DamageKeys.create(damage, this, damage_flags, damage_type, damage_effects));
		EmitSignal(SignalName.hit_target, target);
		/* 发射者可能在这发弹飞的时候就没了（被啃死 / 被铲 / 关卡清场）：C# 包装成了 disposed，
		   再塞进 Variant 会抛 ObjectDisposedException。事件里按「无来源」上报，不影响这发弹的结算。 */
		Entity live_source = _live_source();
		CoreEvents.emit(CoreEvents.BULLET_HIT, new GodotDictionary
		{
			{ "bullet", this },
			{ "target", target },
			{ "damage", damage },
			{ "source", live_source },
			{ "type", damage_type },
			{ "effects", damage_effects },
		});
		_after_hit(target);
		if (pierce_left < 0)
		{
			return true;
		}
		if (pierce_left > 0)
		{
			pierce_left -= 1;
			return true;
		}
		die();
		return true;
	}

	/// <summary>
	/// 发射者现在还活着吗：已经被回收的宿主（`is_instance_valid() == false`）一律当「没有来源」，
	/// 顺手把引用清掉（`source` 只作「谁打的」上报，不参与结算，清空无副作用）
	/// </summary>
	private Entity _live_source()
	{
		if (source != null && !IsInstanceValid(source))
		{
			source = null;
		}
		return source;
	}

	/// <summary>
	/// 这发子弹的伤害类型（给模组 / 宿主判断用；结算本身不靠它）
	/// </summary>
	public StringName _damage_type()
	{
		if (definition == null)
		{
			return DamageKeys.TYPE_NORMAL;
		}
		if (definition.chills())
		{
			return DamageKeys.TYPE_CHILL;
		}
		if (definition.burns())
		{
			return DamageKeys.TYPE_FIRE;
		}
		if (definition.id == "pvz:cobbig" || definition.is_splash())
		{
			return DamageKeys.TYPE_EXPLOSION;
		}
		return DamageKeys.TYPE_NORMAL;
	}

	/// <summary>
	/// 骑在伤害上的附加效果（受伤实体自己认领，僵尸认 `pvz:chill` / `pvz:butter`）
	///
	/// 效果现在是字典顶层键，不再有 `pvz:effects` 子字典。
	/// </summary>
	public GodotDictionary _damage_effects()
	{
		var effects = new GodotDictionary();
		if (definition == null)
		{
			return effects;
		}
		if (definition.chills())
		{
			effects[DamageKeys.CHILL] = Zombie.CHILL_SECONDS;
		}
		if (definition.butters())
		{
			effects[DamageKeys.BUTTER] = Zombie.BUTTER_SECONDS;
		}
		return effects;
	}

	/// <summary>
	/// 命中后的表现层效果（溅射 / 撞击音 / 火焰）；伤害本身已经在 `take_damage()` 里结算完
	///
	/// 命中演出照原版 `Projectile::DoImpact()`；受击闪白与冰冻由僵尸的 `_on_damaged()` 负责。
	/// 打植物的弹（僵尸豌豆 / 投石车篮球）走另一支：原版只顶植物的 `mEatenFlashCountdown`（闪白、不定身），
	/// 再播 `FOLEY_SPLAT`，僵尸豌豆另补一发 `PARTICLE_PEA_SPLAT`（见 `BulletImpactEffect.play_plant`）。
	/// </summary>
	public void _after_hit(Entity target)
	{
		Zombie zombie = target as Zombie;
		if (zombie != null)
		{
			ZombieParticles.hit(zombie, this);
		}
		else if (target is Plant plant)
		{
			plant.flash_eaten();
			BulletImpactEffect.play_plant(this);
		}
		if (definition != null && definition.is_splash())
		{
			_apply_splash(target);
		}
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
		Node parent = get_effect_layer();
		if (parent == null || definition == null)
		{
			return;
		}
		Rect2 rect = get_collision_rect();
		if (definition.burns())
		{
			rect.Size = new Vector2(100.0f, rect.Size.Y);
		}
		int splash_damage = damage / 3;
		if (definition.burns() && splash_damage > FIREBALL_SPLASH_CAP)
		{
			splash_damage = FIREBALL_SPLASH_CAP;
		}
		if (splash_damage <= 0)
		{
			return;
		}
		int row_span = definition.burns() ? 0 : 1;
		var splash_targets = new Godot.Collections.Array<Zombie>();
		foreach (Node child in parent.GetChildren())
		{
			Zombie zombie = child as Zombie;
			if (zombie == null || zombie == primary || !zombie.is_alive())
			{
				continue;
			}
			if (!zombie.is_boss() && Mathf.Abs(zombie.lane - lane) > row_span)
			{
				continue;
			}
			if (!zombie.effected_by_damage(get_damage_flags()))
			{
				continue;
			}
			if (rect_overlap_x(rect, zombie.get_zombie_rect()) < 0.0f)
			{
				continue;
			}
			splash_targets.Add(zombie);
		}
		/* 原版：普通溅射的总量上限是「1/3 伤害 × 7」，火球的上限是**原始伤害**
		   （`aMaxSplashDamageAmount = aOriginalDamage`），所以火球溅到 4 只以上时单发会被压到 10 左右 */
		int max_total = definition.burns() ? damage : splash_damage * 7;
		if (splash_damage * splash_targets.Count > max_total)
		{
			splash_damage = Mathf.Max(damage * max_total / (splash_targets.Count * 3), 1);
		}
		StringName damage_type = definition.burns() ? DamageKeys.TYPE_FIRE : DamageKeys.TYPE_EXPLOSION;
		GodotDictionary effects = _damage_effects();
		foreach (Zombie zombie in splash_targets)
		{
			zombie.take_damage(DamageKeys.create(splash_damage, this, 0, damage_type, effects));
		}
	}

	/// <summary>
	/// 只算横轴的重叠量（溅射沿用原版 `GetRectOverlap()` 的口径）
	/// </summary>
	public static float rect_overlap_x(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
			- Mathf.Max(a.Position.X, b.Position.X);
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
		Visible = false;
		stop_animation();
		_dispose();
	}

	/// <summary>
	/// 对应 GDScript 的 `callable.is_valid()`：4.7 的 C# `Callable` 没有 `IsValid()`，
	/// 只有 `Target` / `Method` / `Delegate`，绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Delegate != null || callable.Target != null;
	}

	#endregion
}
