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
public partial class Entity : Node2D
{
	/// <summary>
	/// 每行给 `z_index` 留的步长（Dream：原版按行绘制，行号越大越靠前；每行 50）
	/// </summary>
	public const int Z_INDEX_STEP = 50;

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
	/// 阵营：植物 / 僵尸 / 未指定（子弹按发射方给；魅惑这类「换边」直接改它）
	/// </summary>
	public Faction faction = Faction.NONE;

	/// <summary>
	/// 动画宿主（`PlantAnimator` / `ZombieAnimator`），由子类 `_create_animator()` 给
	/// </summary>
	public ReanimAnimator animator = null;

	/// <summary>
	/// 动画状态机：有播放器时自动建，记「画面在播哪一段」（角色 / 循环 / 回退 / 终态锁）
	/// </summary>
	public AnimationStateMachine anim_state = null;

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
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:85");
	}

	#region 编号

	/// <summary>
	/// 领下一个实体编号（自增）
	/// </summary>
	public static int take_next_entity_id()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:93");
	}

	/// <summary>
	/// 重置编号器（新的一局 / 回放开始时调，让两端从同一个号开始）
	/// </summary>
	public static void reset_entity_id_allocator(int start_id = 1)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:100");
	}

	#endregion

	#region 落位

	/// <summary>
	/// 设置格子坐标（列不适用时传 -1）并刷新层级
	/// </summary>
	public void set_cell(int lane_, int col_ = -1)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:107");
	}

	/// <summary>
	/// 是否已经落到格子上
	/// </summary>
	public bool has_cell()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:114");
	}

	/// <summary>
	/// 同一行内的层级偏移（原版植物 10 / 僵尸 30 / 子弹 45；钉耙 20 / 小推车 40 由各自类给）
	///
	/// 基类默认 0；`Entity` 的子类按类型覆盖，行与行之间靠 `Z_INDEX_STEP` 拉开。
	/// </summary>
	public virtual int _z_index_offset()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:121");
	}

	/// <summary>
	/// 按行刷新 `z_index`：`行 * 50 + 类型偏移`，同一行互相之间保持节点顺序，上方的行画在下方之后
	/// </summary>
	public void update_z_index()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:126");
	}

	#endregion

	#region 朝向

	/// <summary>
	/// 设置朝向并应用镜像（1 = 右，其余按左处理）
	/// </summary>
	public void set_facing(int direction)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:133");
	}

	/// <summary>
	/// 原画朝向：1 = 原画朝右（植物），-1 = 原画朝左（僵尸，`Zombie` 覆盖）
	/// </summary>
	public virtual int _native_facing()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:139");
	}

	/// <summary>
	/// 按原画朝向决定要不要镜像（朝向与原画一致时不翻）
	/// </summary>
	public virtual void _apply_facing()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:144");
	}

	#endregion

	#region 影子

	/// <summary>
	/// 子类覆盖：影子参数；null = 这个实体不画影子（子弹 / 展示物）
	/// </summary>
	public virtual ShadowProfile _shadow_profile()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:156");
	}

	/// <summary>
	/// 夜晚场景换夜影（原版 `StageIsNight()` → `IMAGE_PLANTSHADOW2`）；建好实体后、入树前调
	/// </summary>
	public void set_shadow_night(bool night)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:161");
	}

	/// <summary>
	/// 建影子并排在动画之前：原版先画影子再画身体，同层兄弟按子节点顺序绘制
	/// </summary>
	public void _setup_shadow()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:168");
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
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:194");
	}

	/// <summary>
	/// 双方是否敌对：两边都指定了阵营且不同。`other` 为空 / 同阵营 / 任一方 `NONE` → false
	/// </summary>
	public bool is_hostile_to(Entity other)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:199");
	}

	/// <summary>
	/// 是否同阵营（`NONE` 不与任何东西同盟，包括另一个 `NONE`）
	/// </summary>
	public bool is_friend_of(Entity other)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:205");
	}

	public bool is_plant_side()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:209");
	}

	public bool is_zombie_side()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:213");
	}

	#endregion

	#region 动画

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
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:225");
	}

	/// <summary>
	/// 按角色直接播放（不走状态机；状态机内部也是这个口径）
	/// </summary>
	public bool play_role(StringName role, bool loop = true, float speed = 1.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:236");
	}

	/// <summary>
	/// 按动画状态播放（子类在 `_setup_animation_states()` 里登记状态）
	///
	/// [param force] 越过终态锁；[param restart] 同状态也重播；[param speed] &gt;= 0 覆盖登记倍率
	/// [param blend_seconds] &gt; 0 时从当前姿势混过去（原版换动作的 `theBlendTime`）
	/// </summary>
	public bool play_state(StringName state, bool force = false, bool restart = false, float speed = AnimationStateMachine.NO_SPEED, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:247");
	}

	public void stop_animation()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:256");
	}

	/// <summary>
	/// 当前播放的完整动画名；没在播是空
	/// </summary>
	public StringName get_current_animation()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:264");
	}

	/// <summary>
	/// 当前动画状态名（空 = 不在任何状态）
	/// </summary>
	public StringName get_current_state()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:269");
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
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:286");
	}

	public int get_health()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:290");
	}

	public int get_max_health()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:294");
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
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:310");
	}

	/// <summary>
	/// 受伤修饰（继承钩子）：模组事件之后、扣血之前，受伤实体自己决定「这一发实际吃多少」
	///
	/// 默认原样放行。护甲 / 无敌 / 比例减伤在这里扣，返回真正打到血量的量（&lt;= 0 = 全被吃掉）。
	/// **不要覆盖 `take_damage()`**：那会跳过事件总线与结算结果，模组就看不到这一发了。
	/// </summary>
	public virtual int _modify_damage(GodotDictionary damage)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:342");
	}

	/// <summary>
	/// 扣血之后的宿主反应（继承钩子）：受击闪白 / 掉部件 / 状态变化 / 认领附加效果
	///
	/// 无论打了多少都会调：护甲吃干净时 `pvz:applied == 0`，但仍是「挨了一下」。
	/// </summary>
	public virtual void _on_damaged(GodotDictionary damage)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:349");
	}

	public int heal(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:353");
	}

	/// <summary>
	/// 标记这次死亡的来源（要在 `die()` 之前调；铲子 = `&amp;"shovel"`）
	/// </summary>
	public void set_death_cause(StringName cause)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:360");
	}

	/// <summary>
	/// 标记死亡方法（要在 `die()` 之前调；不传参的 `die()` 会用它）
	/// </summary>
	public void set_death_method(StringName method)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:365");
	}

	/// <summary>
	/// 处决 / 主动死亡：把血量一并归零（不留「实体死了但血量还有」），再按死亡方法收场
	///
	/// [param method] 省略时用 `death_method`（默认 `pvz:default`）；传了就覆盖它。
	/// 结算 / 信号与死亡方法无关，只有 `_on_died()` 之后的收场演出看它。
	/// </summary>
	public void die(StringName method = default)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:374");
	}

	/// <summary>
	/// 死亡收场：查 `death_method` 注册表并派发到本类的 `_play_*_death()`（子类不要覆盖这里）
	///
	/// 找不到登记 / 钩子没实现时退回默认收场并记一条 warn —— 死亡流程不能因此中断。
	/// </summary>
	public void _on_died()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:394");
	}

	/// <summary>
	/// 默认收场：植物 / 子弹立刻消失；僵尸覆盖成倒地动画
	/// </summary>
	public virtual void _play_default_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:407");
	}

	/// <summary>
	/// 灰烬：默认等同默认收场；僵尸覆盖成炭黑尸体
	/// </summary>
	public virtual void _play_ash_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:412");
	}

	/// <summary>
	/// 吞噬：被一口吞掉，整只立刻不见（不留尸体、不播倒地）
	/// </summary>
	public void _play_devour_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:417");
	}

	/// <summary>
	/// 爆胎：载具轮胎爆掉（演出未接，先退回默认收场）
	/// </summary>
	public void _play_burst_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:422");
	}

	/// <summary>
	/// 砸击：被重物砸扁（演出未接，先退回默认收场）
	/// </summary>
	public void _play_smash_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:427");
	}

	/// <summary>
	/// 碾压：被小推车碾过；僵尸覆盖成翻滚
	/// </summary>
	public virtual void _play_crush_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:432");
	}

	/// <summary>
	/// 从场上移除：发 `removed` 后 `queue_free()`（幂等，重复调用只生效一次）
	/// </summary>
	public void _dispose()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:437");
	}

	public void _on_health_died()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:446");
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
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:457");
	}

	/// <summary>
	/// 子类必须覆盖：建好具体播放器（要已经 `setup(def)` 过），失败返回 null
	/// </summary>
	public virtual ReanimAnimator _create_animator()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:495");
	}

	/// <summary>
	/// 子类覆盖：往 `anim_state` 登记本角色的动画状态（此时 `animator` 已就绪）
	/// </summary>
	public virtual void _setup_animation_states()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:500");
	}

	/// <summary>
	/// 这个实体是否**必须**有动画：植物 / 僵尸必须；子弹这类可以只有逻辑 / 一张贴图，覆盖成 false
	/// </summary>
	public virtual bool _requires_animator()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:505");
	}

	/// <summary>
	/// 日志前缀（子类覆盖成 "Plant" / "Zombie"，日志里才分得清是谁）
	/// </summary>
	public virtual string _log_tag()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/entity.gd:510");
	}

	#endregion
}
