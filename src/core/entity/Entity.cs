using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 战斗实体基类：场上一切「有位置、有朝向、有血量、会消失」的东西，植物 / 僵尸都继承它。
///
/// 管什么（共性）：
///   · 身份：`entity_id`（进程内自增编号，跨进程稳定标识）/ `id`（注册表 id）/ `display_name`；
///   · 落位：`lane` / `col` 与按行给的 `z_index`；
///   · 朝向：`facing`（1 右 / -1 左）→ 镜像动画（原画朝向由子类的 `_native_facing()` 声明）；
///   · 动画：持有 `animator`（具体播放器由子类给），`play_role()` / `play_animation()` 转发；
///   · 血量：状态本体在 `HealthComponent` 子节点，本类只转发（红线 6）；
///   · 伤害：唯一入口 `take_damage()`，管线 = 事件总线（模组）→ `_modify_damage()`（宿主继承）
///     → 扣血 → 事件总线 `entity.damaged` → `_on_damaged()`；整次伤害装在一个字典里（键见 `DamageKeys`）；
///   · 生命周期：`died` / `removed` 两个信号，`die(death_method)` → 一次性的 `_on_died()`
///     → 查 `death_method` 注册表 → 调本类的 `_play_*_death()` 收场（默认 `pvz:default`）。
///
/// 不做什么：行走 / 啃食 / 开火 / 产阳光 / 爆炸 / 睡眠判定一律不在这里 ——
/// 那是各角色子类与组件的事，基类不认识任何具体玩法。
///
/// 像素坐标还没接：草坪几何（`BattleSceneSetting` 只给行数与地形）还没有关卡层，
/// `lane` / `col` 先当**格子坐标**存着；未来的草坪层按它换算 `position`，本类不越权。
///
/// 场景结构约定（子类 `setup()` 之后）：
///   Entity
///     ├─ HealthComponent（血量）
///     ├─ Shadow（`ShadowSprite`，原版 DrawShadow；子弹这类没有）
///     └─ Animator（ReanimAnimator：内部再挂 R2GA 生成的 `Body`）
///
/// 装配流程：`XxxRegistry.create_xxx()` → `setup(def)` → `add_child()` → `_ready()` 领 `entity_id`。
/// `setup()` 里已经把动画场景实例化好了（子节点的 `add_child` 不要求入树）。
///
/// 移植自 `src/core/entity/entity.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Entity : Node2D, IEntityPose, IEntityAnim, IEntityCombat
{
	/// <summary>
	/// 每行给 `z_index` 留的步长（原版按行绘制，行号越大越靠前）。
	/// 别改这里，改 <see cref="RenderLayers.ROW_STEP"/>；本常量只是历史引用入口。
	/// </summary>
	public const int Z_INDEX_STEP = RenderLayers.ROW_STEP;

	/// <summary>
	/// 死亡（血量归零 / 被 `die()` 处决）时发一次
	/// </summary>
	[Signal]
	public delegate void diedEventHandler();

	/// <summary>
	/// 从场上移除时发一次（`_dispose()` 里发，随后 `queue_free()`）
	/// </summary>
	[Signal]
	public delegate void removedEventHandler();

	/// <summary>
	/// 下一个待分配的实体编号（静态：全场一份编号器，与具体实体无关）
	/// </summary>
	private static int _next_entity_id = 1;

	/// <summary>
	/// 实体编号（0 = 未分配；出战实体在 `_ready()` 自动领，展示 / 预览态可以不领）
	/// </summary>
	public int entity_id = 0;

	/// <summary>
	/// 带命名空间的注册表 id（`pvz:peashooter` / `pvz:cone`）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 界面显示名（中文，来自定义数据）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 所在行（-1 = 未落位；原版 `mRow`）
	/// </summary>
	public int lane = -1;

	/// <summary>
	/// 所在列（-1 = 未落位 / 不适用：僵尸只占行，列恒为 -1）
	/// </summary>
	public int col = -1;

	/// <summary>
	/// 朝向：1 = 右，-1 = 左（原版默认朝右，僵尸覆盖成朝左）
	/// </summary>
	public int facing = 1;

	/// <summary>
	/// 上一次穿过的传送门列号（-1 = 没穿过；原版 `mLastPortalX`）
	///
	/// 只用来挡住「从出口门原地穿回入口」：出口刚好压在门框里，不做标记会来回弹。
	/// </summary>
	public int last_portal_col = -1;

	/// <summary>
	/// 阵营：植物 / 僵尸 / 未指定（子弹按发射方给；魅惑这类「换边」直接改它）
	/// </summary>
	public Faction faction = Faction.NONE;

	/// <summary>
	/// 本场共享上下文（地图 / 战场层 / 管理器 / 关卡；入场前由 `BattleManager` 注入）
	///
	/// P1-2：要「往上找战场」的代码先问它，别反向 `GetParent()` 硬摸；null = 还没入场。
	/// </summary>
	public BattleContext context = null;

	/// <summary>
	/// 粒子 / 特效该挂的层（`context.battlefield`；没注入时退回父节点，保持旧行为）
	/// </summary>
	public Node get_effect_layer()
	{
		if (context != null && context.battlefield != null && IsInstanceValid(context.battlefield))
		{
			return context.battlefield;
		}
		return GetParent();
	}

	/// <summary>
	/// 动画宿主（`PlantAnimator` / `ZombieAnimator`），由子类 `_create_animator()` 给
	/// </summary>
	public ReanimAnimator animator = null;

	/// <summary>
	/// 动画状态机：**与播放器无关地**建好，记「逻辑在走哪一段」（角色 / 循环 / 回退 / 终态锁）
	///
	/// 一次性状态的结束由它自己的逻辑时钟判定（见 `AnimationStateMachine`），
	/// 不监听 `animator.animation_finished` —— 没有播放器（无头测试 / 纯逻辑）时照样推进。
	/// </summary>
	public AnimationStateMachine anim_state = null;

	/// <summary>
	/// 动画片段时长缓存（秒，1.0 倍速）；查不到是 -1
	/// </summary>
	private readonly System.Collections.Generic.Dictionary<StringName, float> _clip_seconds_cache = new System.Collections.Generic.Dictionary<StringName, float>();

	/// <summary>
	/// 没有播放器时只提醒一次（逻辑照走，别每帧刷日志）
	/// </summary>
	private bool _warned_no_animator = false;

	/// <summary>
	/// 血量组件（状态本体），由 `_setup_entity()` 建好
	/// </summary>
	public HealthComponent health = null;

	/// <summary>
	/// 影子（原版 `Plant::DrawShadow` / `Zombie::DrawShadow`）；`_shadow_profile()` 返回 null 时为 null
	/// </summary>
	public ShadowSprite shadow = null;

	/// <summary>
	/// 本场是否夜晚（影子贴图用）；宿主建好实体后调 `set_shadow_night()`
	/// </summary>
	private bool _shadow_night = false;

	/// <summary>
	/// 当前「绘制高度偏移」（原版 `PlantDrawHeightOffset()` 的那一档，正数 = 往下画）
	///
	/// 只动画面，**不动 `Position`**：碰撞框、子弹出膛点、僵尸索敌都用 `Position`，
	/// 那里必须一直是格子原点。见 `set_draw_offset_y()`。
	/// </summary>
	private float _draw_offset_y = 0.0f;

	/// <summary>
	/// 在 `_draw_offset_y` 之上再叠的临时偏移（原版 `Plant::Draw()` / `UpdateReanim()` 里
	/// `aOffsetY += ...` 的那些分支：咬咬碑啃食下沉 0→30 等）。
	///
	/// 单独存一份：`_draw_offset_y` 每帧都会被 `PlantDrawHeightOffset()` 重算，
	/// 啃食下沉要是也写进那一档，下一帧就被抹掉了。
	/// </summary>
	private float _extra_draw_offset_y = 0.0f;

	/// <summary>
	/// 影子在「偏移 0」时的位置（`ShadowSprite.apply()` 算好的那份），偏移时拿它加
	/// </summary>
	private Vector2 _shadow_base_position = Vector2.Zero;

	/// <summary>
	/// 影子基准位置是否已经记过（影子是懒建的，第一帧可能还没有）
	/// </summary>
	private bool _shadow_base_captured = false;

	/// <summary>
	/// 死亡原因（`&amp;"shovel"` = 被铲 / 主动拔掉；空 = 被吃 / 被打死 / 清场）
	///
	/// 只用于事件区分，不参与玩法判定：宿主在 `die()` 之前用 `set_death_cause()` 标记。
	/// </summary>
	public StringName death_cause = "";

	/// <summary>
	/// 死亡方法（`death_method` 注册表的 id，默认 `pvz:default`）：决定收场演哪一套
	///
	/// 结算 / 信号与它无关，只有「怎么消失」看它：`die(DeathMethods.ASH)` 可直接覆盖；
	/// 需要先标记再统一 `die()` 的地方用 `set_death_method()`（同 `set_death_cause()` 的用法）。
	/// </summary>
	public StringName death_method = DeathMethods.DEFAULT;

	/// <summary>
	/// 死亡流程是否已经开始（`die()` 只放行一次）
	/// </summary>
	private bool _death_started = false;

	/// <summary>
	/// 是否已经从场上移除（`_dispose()` 只放行一次）
	/// </summary>
	private bool _disposed = false;

	public override void _Ready()
	{
		if (entity_id == 0)
		{
			entity_id = take_next_entity_id();
		}
		RegisterLive(this);
		update_z_index();
	}

	public override void _ExitTree()
	{
		UnregisterLive(this);
	}

	#region 编号

	/// <summary>
	/// 在场实体：编号 → 节点（联机镜像按房主给的编号找对端实体；入树登记、离树摘除）
	///
	/// 只增删不遍历：同一个编号被新实体领走时直接覆盖旧的（旧的那个已经不在场上了）。
	/// </summary>
	private static readonly System.Collections.Generic.Dictionary<int, Entity> _live = new();

	/// <summary>按编号找在场实体（找不到 / 已被释放返回 null）</summary>
	public static Entity find_by_id(int id)
	{
		if (!_live.TryGetValue(id, out Entity entity))
		{
			return null;
		}
		if (entity == null || !GodotObject.IsInstanceValid(entity))
		{
			_live.Remove(id);
			return null;
		}
		return entity;
	}

	/// <summary>
	/// 套用外部给的编号（联机：客户端把房主分配的编号安到镜像实体上，两端的 id 才对得上）
	///
	/// 只在入树之前 / 联机镜像生成时调；会把自己的旧号从表里摘掉。
	/// </summary>
	public void adopt_entity_id(int id)
	{
		if (id <= 0 || id == entity_id)
		{
			return;
		}
		UnregisterLive(this);
		entity_id = id;
		if (IsInsideTree())
		{
			RegisterLive(this);
		}
	}

	private static void RegisterLive(Entity entity)
	{
		if (entity == null || entity.entity_id <= 0)
		{
			return;
		}
		_live[entity.entity_id] = entity;
	}

	private static void UnregisterLive(Entity entity)
	{
		if (entity == null || entity.entity_id <= 0)
		{
			return;
		}
		if (_live.TryGetValue(entity.entity_id, out Entity current) && current == entity)
		{
			_live.Remove(entity.entity_id);
		}
	}

	/// <summary>
	/// 领下一个实体编号（自增）
	/// </summary>
	public static int take_next_entity_id()
	{
		var value = _next_entity_id;
		_next_entity_id += 1;
		return value;
	}

	/// <summary>
	/// 重置编号器（新的一局 / 回放开始时调，让两端从同一个号开始）
	/// </summary>
	public static void reset_entity_id_allocator(int start_id = 1)
	{
		_next_entity_id = Math.Max(start_id, 1);
	}

	#endregion

	#region 落位

	/// <summary>
	/// 设置格子坐标（列不适用时传 -1）并刷新层级
	/// </summary>
	public void set_cell(int lane_, int col_ = -1)
	{
		lane = lane_;
		col = col_;
		update_z_index();
	}

	/// <summary>
	/// 是否已经落到格子上
	/// </summary>
	public bool has_cell()
	{
		return lane >= 0;
	}

	/// <summary>
	/// 所在行（`IEntityPose` 窄口：组件只认接口，不拿实体类型）
	/// </summary>
	public int get_lane()
	{
		return lane;
	}

	/// <summary>
	/// 节点本体（`IEntityPose` 窄口）：组件要场景层级，或只收 `Node` 的旧口
	/// （如伤害字典的 `pvz:source`）时用它
	/// </summary>
	public Node2D get_host_node()
	{
		return this;
	}

	/// <summary>
	/// 同一行内的层级偏移（见 <see cref="RenderLayers.ROW_PLANT"/> / `ROW_ZOMBIE` / `ROW_BULLET` 等）
	///
	/// 基类默认 0；`Entity` 的子类按类型覆盖，行与行之间靠 <see cref="RenderLayers.ROW_STEP"/> 拉开。
	/// </summary>
	public virtual int _z_index_offset()
	{
		return 0;
	}

	/// <summary>
	/// 按行刷新 `z_index`：`行 * ROW_STEP + 类型偏移`，同一行互相之间保持节点顺序，行号越大越靠前
	/// </summary>
	public void update_z_index()
	{
		ZIndex = RenderLayers.row(lane, _z_index_offset());
	}

	#endregion

	#region 朝向

	/// <summary>
	/// 设置朝向并应用镜像（1 = 右，其余按左处理）
	/// </summary>
	public void set_facing(int direction)
	{
		facing = direction < 0 ? -1 : 1;
		_apply_facing();
	}

	/// <summary>
	/// 当前朝向（`IEntityPose` 窄口；1 = 右，-1 = 左）
	/// </summary>
	public int get_facing()
	{
		return facing;
	}

	/// <summary>
	/// 本体缩放倍率（`IEntityPose` 窄口）：位移 / 动画帧率 / 影子都跟着它走。
	/// 基类默认 1（植物不按倍率缩放）；`Zombie` 覆盖成 `body_scale`（原版 `mScaleZombie`）
	/// </summary>
	public virtual float get_body_scale()
	{
		return 1.0f;
	}

	/// <summary>
	/// 原画朝向：1 = 原画朝右（植物），-1 = 原画朝左（僵尸，`Zombie` 覆盖）
	/// </summary>
	public virtual int _native_facing()
	{
		return 1;
	}

	/// <summary>
	/// 按原画朝向决定要不要镜像（朝向与原画一致时不翻）
	/// </summary>
	public virtual void _apply_facing()
	{
		var mirrored = facing != _native_facing();
		if (animator != null)
		{
			animator.set_facing_left(mirrored);
		}
		if (shadow != null)
		{
			// 影子不挂在 Body 下，「倒着走」得单独告诉它：僵尸改用 `IsWalkingBackwards()` 那一支偏移，
			// 植物原版没有这一支（`Plant::DrawShadow` 与朝向无关），所以位置不动
			shadow.set_backwards(mirrored);
		}
	}

	#endregion

	#region 影子

	/// <summary>
	/// 子类覆盖：影子参数；null = 这个实体不画影子（子弹 / 展示物）
	/// </summary>
	public virtual ShadowProfile _shadow_profile()
	{
		return null;
	}

	/// <summary>
	/// 子类覆盖：影子要不要换成泳池水面那张（原版 `DrawShadow()` 的 `mInPool` 分支）
	/// </summary>
	public virtual bool _shadow_in_water()
	{
		return false;
	}

	/// <summary>
	/// 子类覆盖：影子跟不跟着离地高度走（原版 `aShadowOffsetY += mAltitude` 的那几种状态）
	/// </summary>
	public virtual bool _shadow_follows_altitude()
	{
		return false;
	}

	/// <summary>
	/// 子类覆盖：当前离地高度（正数 = 影子往上抬；默认取画面上抬量）
	/// </summary>
	public virtual float _shadow_altitude()
	{
		return 0.0f;
	}

	/// <summary>
	/// 每帧刷新影子的水面 / 高度（状态变了才真正动子节点）
	/// </summary>
	public void _refresh_shadow_state()
	{
		if (shadow == null || !IsInstanceValid(shadow))
		{
			return;
		}
		shadow.set_water(_shadow_in_water());
		shadow.set_altitude(_shadow_follows_altitude() ? _shadow_altitude() : 0.0f);
	}

	/// <summary>
	/// 蹦极影子的缩放（原版 `aScale = TodAnimateCurveFloat(BUNGEE_HEIGHT-1000, 100, mAltitude, 0.1, 1.5)`）：
	/// 高度 2000 → 0.1、100 → 1.5，落地（高度 0）取到 1.5，升空后再缩回去。
	///
	/// 影子本身不跟高度上抬：原版 `DrawShadow()` 的 `aShadowOffsetY += mAltitude` 和
	/// `GetDrawPos()` 的 `mBodyY = -mAltitude` 正好抵消，影子一直贴在地面。
	/// </summary>
	public void _refresh_bungee_shadow_scale()
	{
		if (shadow == null || !IsInstanceValid(shadow))
		{
			return;
		}
		float altitude = _shadow_altitude();
		float t = Mathf.Clamp((2000.0f - altitude) / 1900.0f, 0.0f, 1.0f);
		shadow.set_scale_factor(Mathf.Lerp(0.1f, 1.5f, t));
	}

	/// <summary>
	/// 夜晚场景换夜影（原版 `StageIsNight()` → `IMAGE_PLANTSHADOW2`）；建好实体后、入树前调
	/// </summary>
	public void set_shadow_night(bool night)
	{
		_shadow_night = night;
		if (shadow != null)
		{
			shadow.set_night(night);
		}
	}

	/// <summary>
	/// 建影子并排在动画之前：原版先画影子再画身体，同层兄弟按子节点顺序绘制
	/// </summary>
	public void _setup_shadow()
	{
		var profile = _shadow_profile();
		if (profile == null || !profile.visible)
		{
			return;
		}
		shadow = new ShadowSprite();
		shadow.Name = "Shadow";
		AddChild(shadow);
		shadow.apply(profile);
		shadow.set_night(_shadow_night);
		shadow.set_water(_shadow_in_water());
		_shadow_base_position = shadow.Position;
		_shadow_base_captured = true;
	}

	/// <summary>
	/// 设绘制高度偏移（原版 `PlantDrawHeightOffset()`）：正数把整株往下画
	///
	/// 只搬画面（`Animator` / 影子 / 子类补的叠层），`Position` 保持格子原点不变 ——
	/// 原版也是 `mX/mY` 不动的，偏移只在 `Plant::Draw()` 里加到绘制坐标上。
	/// </summary>
	public void set_draw_offset_y(float y)
	{
		_draw_offset_y = y;
		_apply_draw_offset();
	}

	/// <summary>
	/// 设「基础绘制偏移之上」的临时叠加（原版 `aOffsetY += ...`）：咬咬碑啃食下沉 0→30 走这里，
	/// `PlantDrawHeightOffset()` 那档不受影响。
	/// </summary>
	public void set_extra_draw_offset_y(float y)
	{
		_extra_draw_offset_y = y;
		_apply_draw_offset();
	}

	/// <summary>
	/// 把两档偏移合起来落到画面（`Animator` / 影子 / 子类叠层）；`Position` 永远不动
	///
	/// 影子只吃基础档（原版 `DrawShadow()` 里只有 `PlantDrawHeightOffset()`，`aOffsetY +=` 的
	/// 临时叠加全不算）：引信抖动 / 咬咬碑下沉 / 唤醒弹跳时影子留在原地，不跟着上下窜。
	/// </summary>
	private void _apply_draw_offset()
	{
		var y = _draw_offset_y + _extra_draw_offset_y;
		if (animator != null)
		{
			animator.Position = new Vector2(animator.Position.X, y);
		}
		if (shadow != null)
		{
			if (!_shadow_base_captured)
			{
				_shadow_base_position = shadow.Position;
				_shadow_base_captured = true;
			}
			shadow.Position = _shadow_base_position + new Vector2(0.0f, _draw_offset_y);
		}
		_on_draw_offset(y);
	}

	/// <summary>
	/// 当前绘制高度偏移（基础档 + 临时叠加；子类建自己的叠层时要把这个值跟上）
	/// </summary>
	public float get_draw_offset_y()
	{
		return _draw_offset_y + _extra_draw_offset_y;
	}

	/// <summary>
	/// 子类覆盖：偏移变了以后，把自己额外建的画面层（如植物的眨眼叠层）也搬过去
	/// </summary>
	protected virtual void _on_draw_offset(float y)
	{
	}

	#endregion

	#region 阵营

	/// <summary>
	/// 阵营。`NONE` = 未指定（展示物 / 还没初始化的实体），**不参与敌我判定**：
	/// `is_hostile_to()` 遇到 `NONE` 一律返回 false，免得中立物互相追着打。
	///
	/// 为什么放在基类而不是各角色自己存：子弹要问「我该打谁」、植物要问「这只僵尸是不是同阵营」，
	/// 双方都只认这一个字段（红线 6：状态只存一份，谁都不复制）。
	/// </summary>
	public enum Faction
	{
		NONE,
		PLANT,
		ZOMBIE,
	}

	/// <summary>
	/// 设置阵营（魅惑 / 召唤 / 关卡剧本直接改边都走这里）
	/// </summary>
	public void set_faction(Faction value)
	{
		faction = value;
	}

	/// <summary>
	/// 双方是否敌对：两边都指定了阵营且不同。`other` 为空 / 同阵营 / 任一方 `NONE` → false
	/// </summary>
	public bool is_hostile_to(Entity other)
	{
		return other != null && faction != Faction.NONE
			&& other.faction != Faction.NONE && faction != other.faction;
	}

	/// <summary>
	/// 是否同阵营（`NONE` 不与任何东西同盟，包括另一个 `NONE`）
	/// </summary>
	public bool is_friend_of(Entity other)
	{
		return other != null && faction != Faction.NONE && faction == other.faction;
	}

	public bool is_plant_side()
	{
		return faction == Faction.PLANT;
	}

	public bool is_zombie_side()
	{
		return faction == Faction.ZOMBIE;
	}

	#endregion

	#region 动画

	/// <summary>
	/// 动画播放器（`IEntityAnim` 窄口；装配失败 / 无头测试时可能为 null）
	/// </summary>
	public ReanimAnimator get_animator()
	{
		return animator;
	}

	/// <summary>
	/// 动画状态机（`IEntityAnim` 窄口；与播放器解耦，永远非空）
	/// </summary>
	public AnimationStateMachine get_anim_state()
	{
		return anim_state;
	}

	/// <summary>
	/// 按完整动画名播放；`loop = false` 时播完停在末帧
	///
	/// 这是**绕过状态机**的直通口（大嘴花这类自带行为状态机的地方）：播完记得切回状态，
	/// 状态机会因为「播的不是它记的那一段」而正常重播。
	/// [param blend_seconds] &gt; 0 时把切换前那一帧的姿势混到新动画上（原版
	/// `PlayBodyReanim()` 的 `theBlendTime`；硬切会让整株在一帧内挪十几像素）。
	/// </summary>
	public virtual bool play_animation(StringName anim_name, bool loop = true, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		if (anim_state != null)
		{
			anim_state.mark_external();
		}
		if (animator == null)
		{
			// 逻辑不依赖画面：没播放器也认「动作已经开始」，时长由调用方的计时器管
			_warn_no_animator("play_animation", anim_name);
			return true;
		}
		return animator.play(anim_name, loop, speed, 0.0f, blend_seconds);
	}

	/// <summary>
	/// 按角色直接播放（不走状态机；状态机内部也是这个口径）
	/// </summary>
	public bool play_role(StringName role, bool loop = true, float speed = 1.0f)
	{
		if (animator == null)
		{
			_warn_no_animator("play_role", role);
			return true;
		}
		return animator.play_role(role, loop, speed);
	}

	/// <summary>
	/// 某段动画按 1.0 倍速播完要多久（秒，读的是动画资源本身，不是播放进度）；查不到 -1
	///
	/// 这是**数据**不是**事件**：行为组件只拿它当「这次动作该持续多久」的秒数，
	/// 不依赖动画真的在播（无播放器时返回 -1，调用方用自己的 tick 常量兜底）。
	/// </summary>
	public float clip_seconds(StringName anim_name)
	{
		if (GlobalUtils.is_empty_name(anim_name))
		{
			return -1.0f;
		}
		if (_clip_seconds_cache.TryGetValue(anim_name, out float cached))
		{
			return cached;
		}
		float length = animator != null ? animator.get_animation_length(anim_name) : -1.0f;
		_clip_seconds_cache[anim_name] = length;
		return length;
	}

	/// <summary>
	/// 装配阶段没给播放器时的统一提示（每个实体只打一次）
	/// </summary>
	private void _warn_no_animator(string what, StringName anim_name)
	{
		if (_warned_no_animator)
		{
			return;
		}
		_warned_no_animator = true;
		Log.Info($"{_log_tag()}：没有动画宿主，{what}({anim_name}) 只走逻辑（画面缺省）");
	}

	/// <summary>
	/// 按动画状态播放（子类在 `_setup_animation_states()` 里登记状态）
	///
	/// [param force] 越过终态锁；[param restart] 同状态也重播；[param speed] &gt;= 0 覆盖登记倍率
	/// [param blend_seconds] &gt; 0 时从当前姿势混过去（原版换动作的 `theBlendTime`）
	/// </summary>
	public bool play_state(StringName state, bool force = false, bool restart = false, float speed = AnimationStateMachine.NO_SPEED, float blend_seconds = 0.0f)
	{
		if (anim_state == null)
		{
			Log.Warn($"{_log_tag()}：还没有动画状态机，状态 {state} 被忽略");
			return false;
		}
		return anim_state.play(state, force, restart, speed, blend_seconds);
	}

	public void stop_animation()
	{
		if (anim_state != null)
		{
			anim_state.reset();
		}
		if (animator != null)
		{
			animator.stop();
		}
	}

	/// <summary>
	/// 当前播放的完整动画名；没在播是空
	/// </summary>
	public StringName get_current_animation()
	{
		return animator != null ? animator.get_current_animation() : "";
	}

	/// <summary>
	/// 当前动画状态名（空 = 不在任何状态）
	/// </summary>
	public StringName get_current_state()
	{
		return anim_state != null ? anim_state.get_current_state() : "";
	}

	#endregion

	#region 血量

	/// <summary>
	/// 伤害标记：位号照原版 `DamageFlags`（`ConstEnums.h`），未接的位先空着
	///
	/// 伤害类型不在这个枚举里：`pvz:type` 是 `pvz:` 命名空间的 id，注册表见 `DamageKeys.TYPES`。
	/// </summary>
	public enum DamageFlag
	{
		BYPASSES_SHIELD = (1 << 0),
		HITS_SHIELD_AND_BODY = (1 << 1),
		ARMOR_ONLY = (1 << 2),
		NO_FLASH = (1 << 3),
	}

	public bool is_alive()
	{
		return health != null && health.is_alive() && !_death_started;
	}

	public int get_health()
	{
		return health != null ? health.current : 0;
	}

	public int get_max_health()
	{
		return health != null ? health.maximum : 0;
	}

	/// <summary>
	/// 血量组件（`IEntityCombat` 窄口）：状态唯一真相源，要听 `health_changed` /
	/// 读 `maximum` 的地方用它，不要另抄一份数字
	/// </summary>
	public HealthComponent get_health_component()
	{
		return health;
	}

	/// <summary>
	/// 扣血（唯一入口）：所有伤害都从这里过，管线的唯一实现（见 `模块/伤害.md` §2）
	///
	/// [param damage] 就是那本伤害字典（`DamageKeys.create()` 或模组自建；核心键会自动补齐），
	/// 也是 `entity.damage` / `entity.damaged` 的 payload —— 没有第二份上下文对象。
	/// ① 模组：`entity.damage`（可取消 / 改 `pvz:amount`、`pvz:flags`、`pvz:type` 与效果键如 `pvz:chill`，
	///    也可以往里面加自己命名空间的键）
	/// ② 宿主：`_modify_damage(damage)`（继承钩子：护盾 / 无敌 / 减伤，返回真正打到血量的量）
	/// ③ 扣血：`HealthComponent.apply_damage()`（纯血量，不再发事件）
	/// ④ `entity.damaged`（同一本字典，已写入 `pvz:absorbed` / `pvz:applied` / `pvz:health` /
	///    `pvz:maximum`）+ `_on_damaged(damage)`（受击反应 / 附加效果）
	///
	/// 返回剩余血量；死亡由血量组件的 `died` 信号接管（走 `die()`）。
	/// </summary>
	public int take_damage(GodotDictionary damage)
	{
		if (health == null)
		{
			Log.Warn($"{_log_tag()}：还没有血量组件，扣血被忽略");
			return 0;
		}
		DamageKeys.normalize(damage, this);
		if (DamageKeys.amount(damage) <= 0 || !is_alive())
		{
			return get_health();
		}
		// ① 模组：事件总线。payload 就是这本字典，监听可在原地增删改。
		// 没人听就整条跳过：这是每帧可能几十次的路径，省掉分发与字典访问
		if (CoreEvents.has_listeners(CoreEvents.ENTITY_DAMAGE))
		{
			CoreEvents.emit(CoreEvents.ENTITY_DAMAGE, damage);
			if (CoreEvents.is_cancelled(damage))
			{
				return get_health();
			}
			if (DamageKeys.amount(damage) <= 0)
			{
				return get_health();
			}
		}
		// ② 宿主：继承钩子。护甲 / 无敌在这里扣，剩下的才落到血量
		var body_damage = Math.Max(_modify_damage(damage), 0);
		damage[DamageKeys.ABSORBED] = Math.Max(DamageKeys.amount(damage) - body_damage, 0);
		// ③ 扣血（纯血量，不发事件）
		var before = health.current;
		var left = body_damage > 0 ? health.apply_damage(body_damage) : before;
		damage[DamageKeys.APPLIED] = before - left;
		damage[DamageKeys.HEALTH] = left;
		damage[DamageKeys.MAXIMUM] = health.maximum;
		// ④ 扣血之后：事件 + 宿主反应。死亡流程可能已在 apply 里跑完，两个回调都允许碰到已死实体
		if (CoreEvents.has_listeners(CoreEvents.ENTITY_DAMAGED))
		{
			CoreEvents.emit(CoreEvents.ENTITY_DAMAGED, damage);
		}
		_on_damaged(damage);
		return left;
	}

	/// <summary>
	/// 受伤修饰（继承钩子）：模组事件之后、扣血之前，受伤实体自己决定「这一发实际吃多少」
	///
	/// 默认原样放行。护甲 / 无敌 / 比例减伤在这里扣，返回真正打到血量的量（&lt;= 0 = 全被吃掉）。
	/// **不要覆盖 `take_damage()`**：那会跳过事件总线与结算结果，模组就看不到这一发了。
	/// </summary>
	public virtual int _modify_damage(GodotDictionary damage)
	{
		return DamageKeys.amount(damage);
	}

	/// <summary>
	/// 扣血之后的宿主反应（继承钩子）：受击闪白 / 掉部件 / 状态变化 / 认领附加效果
	///
	/// 无论打了多少都会调：护甲吃干净时 `pvz:applied == 0`，但仍是「挨了一下」。
	/// </summary>
	public virtual void _on_damaged(GodotDictionary damage)
	{
	}

	public int heal(int amount)
	{
		if (health == null)
		{
			return 0;
		}
		return health.heal(amount);
	}

	/// <summary>
	/// 标记这次死亡的来源（要在 `die()` 之前调；铲子 = `&amp;"shovel"`）
	/// </summary>
	public void set_death_cause(StringName cause)
	{
		death_cause = cause;
	}

	/// <summary>
	/// 标记死亡方法（要在 `die()` 之前调；不传参的 `die()` 会用它）
	/// </summary>
	public void set_death_method(StringName method)
	{
		if (!GlobalUtils.is_empty_name(method))
		{
			death_method = method;
		}
	}

	/// <summary>
	/// 处决 / 主动死亡：把血量一并归零（不留「实体死了但血量还有」），再按死亡方法收场
	///
	/// 用当前的 `death_method`（默认 `pvz:default`）；要换收场演出走带参那支 `die(method)`。
	/// 结算 / 信号与死亡方法无关，只有 `_on_died()` 之后的收场演出看它。
	/// </summary>
	public void die()
	{
		_begin_death(death_method);
	}

	/// <summary>
	/// 处决 / 主动死亡，并覆盖死亡方法（收场演出看它；空值 = 不改）
	///
	/// 拆成两个重载是为了不拿 `default(StringName)` 当哨兵：那种未初始化的 StringName
	/// 一调 `ToString()` 就 NRE（见 `GlobalUtils.is_empty_name()`）。
	/// </summary>
	public void die(StringName method)
	{
		_begin_death(method);
	}

	private void _begin_death(StringName method)
	{
		if (_death_started)
		{
			return;
		}
		if (!GlobalUtils.is_empty_name(method))
		{
			death_method = method;
		}
		_death_started = true;
		if (health != null && health.is_alive())
		{
			health.kill();
		}
		EmitSignal(SignalName.died);
		CoreEvents.emit(CoreEvents.ENTITY_DIED, new GodotDictionary
		{
			{ (Variant)"entity", (Variant)this },
			{ (Variant)"cause", (Variant)death_cause },
			{ (Variant)"death_method", (Variant)death_method },
		});
		_on_died();
	}

	/// <summary>
	/// 死亡收场：查 `death_method` 注册表并派发到本类的 `_play_*_death()`（子类不要覆盖这里）
	///
	/// 找不到登记 / 钩子没实现时退回默认收场并记一条 warn —— 死亡流程不能因此中断。
	/// </summary>
	public void _on_died()
	{
		var method = DeathMethods.find(ModLoader.Instance?.registries, death_method);
		if (method == null)
		{
			Log.Warn($"{_log_tag()}：死亡方法 {death_method} 没有登记，按默认收场");
		}
		else if (method.apply(this))
		{
			return;
		}
		else
		{
			Log.Warn($"{_log_tag()}：死亡方法 {death_method} 的钩子 {method.hook} 没有实现，按默认收场");
		}
		_play_default_death();
	}

	/// <summary>
	/// 默认收场：植物 / 子弹立刻消失；僵尸覆盖成倒地动画
	/// </summary>
	public virtual void _play_default_death()
	{
		_dispose();
	}

	/// <summary>
	/// 灰烬：默认等同默认收场；僵尸覆盖成炭黑尸体
	/// </summary>
	public virtual void _play_ash_death()
	{
		_play_default_death();
	}

	/// <summary>
	/// 吞噬：被一口吞掉，整只立刻不见（不留尸体、不播倒地）
	/// </summary>
	public void _play_devour_death()
	{
		_dispose();
	}

	/// <summary>
	/// 消失：原版 `DieNoLoot()` / `DieWithLoot()` 的「当场不见」—— 摘掉本体 reanim、不留尸体、
	/// 不播倒地，本帧就移除（战利品由调用方在 `die()` 之前 `request_loot()` 决定掉不掉）
	/// </summary>
	public void _play_vanish_death()
	{
		_dispose();
	}

	/// <summary>
	/// 爆胎：载具轮胎爆掉（原版 `ZamboniDeath()` / `CatapultDeath()`）；僵尸覆盖成爆车消失
	/// </summary>
	public virtual void _play_burst_death()
	{
		_play_default_death();
	}

	/// <summary>
	/// 砸击：被重物砸扁；植物覆盖成压扁尸体（原版 `SquishAllInSquare()` → `Plant::Squish()`），
	/// 其余实体暂时退回默认收场
	/// </summary>
	public virtual void _play_smash_death()
	{
		_play_default_death();
	}

	/// <summary>
	/// 碾压：被小推车碾过；僵尸覆盖成翻滚
	/// </summary>
	public virtual void _play_crush_death()
	{
		_play_default_death();
	}

	/// <summary>
	/// 从场上移除：发 `removed` 后 `queue_free()`（幂等，重复调用只生效一次）
	/// </summary>
	public void _dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		EmitSignal(SignalName.removed);
		CoreEvents.emit(CoreEvents.ENTITY_REMOVED, new GodotDictionary
		{
			{ (Variant)"entity", (Variant)this },
			{ (Variant)"cause", (Variant)death_cause },
		});
		QueueFree();
	}

	public void _on_health_died()
	{
		die();
	}

	#endregion

	#region 装配（子类 setup 用）

	/// <summary>
	/// 所有实体共用的装配：身份 + 血量 + 动画；失败返回 false（已打日志）
	///
	/// 子类 `setup()` 里先落下自己的 `definition`，再调这里。
	/// [param entity_key] 注册表 id，空 id 视为坏数据
	/// [param max_health] &lt;= 0 时按 1 兜底（宁可看得见的不合理，也不要静默当成不死）
	/// </summary>
	public bool _setup_entity(StringName entity_key, string name_text, int max_health)
	{
		if (GlobalUtils.is_empty_name(entity_key))
		{
			Log.Error($"{_log_tag()}：注册表 id 为空，装配被拒绝");
			return false;
		}
		if (health != null || animator != null)
		{
			Log.Warn($"{_log_tag()}：已经装配过（{id}），重复 setup 被忽略");
			return true;
		}
		id = entity_key;
		display_name = name_text;
		health = new HealthComponent();
		health.Name = "HealthComponent";
		AddChild(health);
		health.setup(max_health);
		// 信号事件名沿用源版 snake_case（C0 契约：`diedEventHandler died` → 事件 `died`）
		health.died += _on_health_died;
		// 影子先建：它要排在 Animator 之前，才会画在身体下面
		_setup_shadow();
		var created = _create_animator();
		if (created == null)
		{
			if (_requires_animator())
			{
				Log.Error($"{_log_tag()}：动画建立失败（{entity_key}）");
				return false;
			}
		}
		else
		{
			animator = created;
			if (created.GetParent() == null)
			{
				created.Name = "Animator";
				AddChild(created);
			}
		}
		// 状态机与播放器解耦：没有播放器也建（逻辑照样推进，画面缺省）
		anim_state = new AnimationStateMachine();
		anim_state.Name = "AnimationStateMachine";
		AddChild(anim_state);
		anim_state.setup(this);
		_setup_animation_states();
		_apply_facing();
		return true;
	}

	/// <summary>
	/// 子类必须覆盖：建好具体播放器（要已经 `setup(def)` 过），失败返回 null
	/// </summary>
	public virtual ReanimAnimator _create_animator()
	{
		return null;
	}

	/// <summary>
	/// 子类覆盖：往 `anim_state` 登记本角色的动画状态（此时 `animator` 已就绪）
	/// </summary>
	public virtual void _setup_animation_states()
	{
	}

	/// <summary>
	/// 这个实体是否**必须**有动画：植物 / 僵尸必须；子弹这类可以只有逻辑 / 一张贴图，覆盖成 false
	/// </summary>
	public virtual bool _requires_animator()
	{
		return true;
	}

	/// <summary>
	/// 日志前缀（子类覆盖成 "Plant" / "Zombie"，日志里才分得清是谁）
	/// </summary>
	public virtual string _log_tag()
	{
		return "Entity";
	}

	#endregion
}
