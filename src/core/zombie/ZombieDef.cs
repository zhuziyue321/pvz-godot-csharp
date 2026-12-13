using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一种僵尸的静态定义：`zombie` 注册表里登记的值。
///
/// 只放**数据**，不放行为：移动 / 啃食 / 掉头 / 掉胳膊都归未来的僵尸组件，这里回答
/// 「这是什么僵尸、多少血、什么时候出、动画在哪个场景里、有哪些动作、哪些部件要藏」。
///
/// 动画由 R2GA 从 `pak/reanim/&lt;名&gt;.reanim` 转成场景 + 每个动作一份 `.tres`：
/// `animations` 存的是**动作后缀**（`walk` / `eat` / `death` …），
/// 完整动画名 = `&lt;reanim&gt;_&lt;后缀&gt;`，取它走 `get_animation_name()`。
///
/// `hidden` / `shown` 是部件名前缀（节点名 = reanim track 名），对应原版
/// `Zombie::SetupReanimLayers()` 的 render group 显隐 —— 普通 / 旗帜 / 路障 / 铁桶 /
/// 铁网门 / 鸭圈共用同一份 `Zombie.reanim` 场景，只靠这两张表区分。
///
/// 移植自 `src/core/zombie/zombie_def.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieDef : RefCounted
{
	/// <summary>
	/// 常用动作角色
	/// </summary>
	public static readonly StringName ROLE_IDLE = "idle";

	public static readonly StringName ROLE_WALK = "walk";

	/// <summary>
	/// 走路第二支（原版 `anim_walk2`）：普通僵尸每次重播走路 `Rand(2)` 抽，抽到 0 就播这支
	/// （`Zombie::StartWalkAnim()`，`Zombie.cpp:8011-8028`）
	/// </summary>
	public static readonly StringName ROLE_WALK_2 = "walk2";

	public static readonly StringName ROLE_EAT = "eat";

	public static readonly StringName ROLE_DIE = "die";

	/// <summary>
	/// 原版 `Zombie::PlayDeathAnim()` 的另外两支倒地：一半概率换 `death2`，
	/// 1% 概率（还要关卡 / 场上人数门槛）换 `superlongdeath`；没有这两段的僵尸退回 `die`
	/// </summary>
	public static readonly StringName ROLE_DIE_2 = "die2";

	public static readonly StringName ROLE_DIE_LONG = "die_long";

	public static readonly StringName ROLE_RISE = "rise";

	/// <summary>
	/// 撑杆跳：起跳前跑（`run`）、腾空（`jump`）；落地后回到 `walk`
	/// </summary>
	public static readonly StringName ROLE_RUN = "run";

	public static readonly StringName ROLE_JUMP = "jump";

	/// <summary>
	/// 读报僵尸：报纸破了以后没有报纸的两套动作
	/// </summary>
	public static readonly StringName ROLE_WALK_NOPAPER = "walk_nopaper";

	public static readonly StringName ROLE_EAT_NOPAPER = "eat_nopaper";

	public static readonly StringName ROLE_GASP = "gasp";

	/// <summary>
	/// 泳池：潜水僵尸在水里游（`swim`，只露呼吸管）、上浮啃食（`uptoeat` 播完接 `eat`）、
	/// 跳水（`jumpinpool`）；普通系在水里被淹死时改播 `waterdeath`（只沉不倒地）
	/// </summary>
	public static readonly StringName ROLE_SWIM = "swim";

	public static readonly StringName ROLE_SURFACE = "uptoeat";

	public static readonly StringName ROLE_JUMP_IN_POOL = "jumpinpool";

	public static readonly StringName ROLE_WATER_DEATH = "waterdeath";

	/// <summary>
	/// 舞王 / 伴舞：入场太空步、召唤定格、举手的循环
	/// </summary>
	public static readonly StringName ROLE_MOONWALK = "moonwalk";

	public static readonly StringName ROLE_POINT = "point";

	public static readonly StringName ROLE_ARMRAISE = "armraise";

	/// <summary>
	/// 海豚骑士：带着海豚在草地上走（`walkdolphin`）、骑在游着的海豚上（`ride`）、
	/// 海豚跃过一株（`dolphinjump`，播一次停住，落水后接 `walk`）
	/// </summary>
	public static readonly StringName ROLE_WALK_DOLPHIN = "walkdolphin";

	public static readonly StringName ROLE_RIDE = "ride";

	public static readonly StringName ROLE_DOLPHIN_JUMP = "dolphinjump";

	/// <summary>
	/// 雪橇车滑行：原版 `PlayZombieReanim("anim_push")`（四人推着雪橇滑）
	/// </summary>
	public static readonly StringName ROLE_PUSH = "push";

	/// <summary>
	/// 迷雾世界：小丑爆炸（`pop`）、矿工挖 / 钻出 / 落地 / 眩晕、跳跳的高跷弹跳
	/// </summary>
	public static readonly StringName ROLE_POP = "pop";

	public static readonly StringName ROLE_DIG = "dig";

	public static readonly StringName ROLE_DRILL = "drill";

	public static readonly StringName ROLE_LANDING = "landing";

	public static readonly StringName ROLE_DIZZY = "dizzy";

	public static readonly StringName ROLE_POGO = "pogo";

	/// <summary>
	/// 梯子僵尸：扛着梯子走 / 啃（`ladderwalk` / `laddereat`）、架梯（`placeladder`）；
	/// 梯子架出去以后改回普通 `walk` / `eat`
	/// </summary>
	public static readonly StringName ROLE_LADDER_WALK = "ladderwalk";

	public static readonly StringName ROLE_LADDER_EAT = "laddereat";

	public static readonly StringName ROLE_LADDER_PLACE = "placeladder";

	/// <summary>
	/// 投石车：发射（`shoot`，播一次停住）、装填待机（`idle`）
	/// </summary>
	public static readonly StringName ROLE_CATAPULT_SHOOT = "shoot";

	public static readonly StringName ROLE_CATAPULT_IDLE = "idle";

	/// <summary>
	/// 巨人 / 红眼：砸击（`smash`）、投掷（`throw`），都是播一次停住
	/// </summary>
	public static readonly StringName ROLE_GARG_SMASH = "smash";

	public static readonly StringName ROLE_GARG_THROW = "throw";

	/// <summary>
	/// 小鬼：被扔出（`thrown`）、落地（`land`），都是播一次停住
	/// </summary>
	public static readonly StringName ROLE_IMP_THROWN = "thrown";

	public static readonly StringName ROLE_IMP_LAND = "land";

	/// <summary>
	/// 默认走路速度区间（原版 `Zombie::PickRandomSpeed()` 的兜底分支 `RandRangeFloat(0.23f, 0.37f)`）
	///
	/// 单位是**原版 `mVelX`（px/tick，逻辑 100 tick/s）**，每只僵尸出场时在区间里抽一个；
	/// 其余类型（撑杆 0.66~0.68 / 旗帜 0.45 / 冰车 0.6 …）等各自行为移植时在数据表里覆盖。
	/// </summary>
	public const float DEFAULT_WALK_SPEED_MIN = 0.23f;

	public const float DEFAULT_WALK_SPEED_MAX = 0.37f;

	/// <summary>
	/// 原版 `Zombie::CanLoseBodyParts()` 排除的僵尸：这些类型 `mHasHead` 恒 true，不会掉头掉手
	/// （冰车 / 蹦极 / 投石车 / 巨人 / 红眼 / 雪橇队；飞行与僵王由 flags 判）。
	/// 其中冰车 / 投石车另有本体 &lt; 200 的残血流失，见 `get_drain_health_threshold()`。
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> NO_BODY_PARTS_IDS = new Godot.Collections.Array<StringName>
	{
		"pvz:zomboni",
		"pvz:bungee",
		"pvz:catapult",
		"pvz:gargantuar",
		"pvz:redeye_gargantuar",
		"pvz:bobsled",
	};

	/// <summary>
	/// 原版 `Zombie::GetDrawPos()` 里 `mImageOffsetX/Y` 的按类型再偏移（画的时候整体挪，不影响逻辑坐标）
	///
	/// 撑杆跳 `(-6, -11)`：原版 `mZombieType == ZOMBIE_POLEVAULTER` 那一支，让站姿比普通僵尸高一点。
	/// 冰车 `(68, -23)`：`ZOMBIE_ZAMBONI` 那一支。冰车的美术原点在车尾、逻辑原点在车头，
	/// 原版整车要往右挪 68、往上挪 23 才算落到 `mPosX` 上；漏掉这条，车会画在逻辑位左后 68px，
	/// 于是 `mPosX + 118` 铺出来的冰道看起来离车尾空出一大片（`Board::DrawIce()` 的坐标没错）。
	/// 同一张表也喂影子（`DrawShadow()` 的起点就是这份 `mImageOffset`），所以漏一条 = 影子和身体错位。
	/// 投石车 `(-25, -18)`：`ZOMBIE_CATAPULT` 那一支，同理（尾巴长，要往左收 25、往上收 18）。
	/// 落格虚影（`PlantPlacementPreview` 的 `ZombieGhost`）与图鉴 / 开场预览（`ZombiePreview`）
	/// 建的都是裸 `ZombieAnimator`，也得自己叠这份偏移，否则虚影和真僵尸差这 68 / 25 px。
	/// 蹦极另有一条 `mImageOffsetX -= 18`（`GetDrawPos()` 结尾，`mZombieType == ZOMBIE_BUNGEE` 那支），
	/// 和这里的类型表等价，一起写进来。
	/// </summary>
	public static readonly GodotDictionary DRAW_OFFSETS = new GodotDictionary
	{
		{ (Variant)"pvz:pole_vaulter", (Variant)new Vector2(-6.0f, -11.0f) },
		{ (Variant)"pvz:football", (Variant)new Vector2(0.0f, -16.0f) },
		{ (Variant)"pvz:pogo", (Variant)new Vector2(0.0f, 16.0f) },
		{ (Variant)"pvz:balloon", (Variant)new Vector2(0.0f, 17.0f) },
		{ (Variant)"pvz:yeti", (Variant)new Vector2(0.0f, -20.0f) },
		{ (Variant)"pvz:gargantuar", (Variant)new Vector2(0.0f, -8.0f) },
		{ (Variant)"pvz:redeye_gargantuar", (Variant)new Vector2(0.0f, -8.0f) },
		{ (Variant)"pvz:bobsled", (Variant)new Vector2(0.0f, -12.0f) },
		{ (Variant)"pvz:zomboni", (Variant)new Vector2(68.0f, -23.0f) },
		{ (Variant)"pvz:catapult", (Variant)new Vector2(-25.0f, -18.0f) },
		{ (Variant)"pvz:bungee", (Variant)new Vector2(-18.0f, 0.0f) },
	};

	/// <summary>
	/// 角色 → 依次尝试的动作后缀
	///
	/// 特殊种没有通用动作名：舞王 / 蹦极 / 僵王 / 冰车没有 `walk`（`moonwalk` / `bungi_drop` /
	/// `boss_stomp_1` / `zamboni_drive` 顶替），冰车和蹦极也没有 `idle`。别名表把这些收口，
	/// 调用方仍然只写 `play_walk()` / `play_idle()`。
	/// </summary>
	public static readonly GodotDictionary ANIM_ALIASES = new GodotDictionary
	{
		{ (Variant)"idle", (Variant)new GodotArray { (Variant)"idle", (Variant)"idle2", (Variant)"moonwalk", (Variant)"armraise", (Variant)"drive", (Variant)"land", (Variant)"walk" } },
		{ (Variant)"walk", (Variant)new GodotArray { (Variant)"walk", (Variant)"walk2", (Variant)"walk_nopaper", (Variant)"walkdolphin", (Variant)"walk_stopped", (Variant)"drive", (Variant)"drop", (Variant)"stomp_1" } },
		{ (Variant)"eat", (Variant)new GodotArray { (Variant)"eat", (Variant)"eat2", (Variant)"eat_nopaper", (Variant)"smash", (Variant)"grab" } },
		{ (Variant)"die", (Variant)new GodotArray { (Variant)"death", (Variant)"die", (Variant)"death2", (Variant)"superlongdeath" } },
		{ (Variant)"die2", (Variant)new GodotArray { (Variant)"death2" } },
		{ (Variant)"die_long", (Variant)new GodotArray { (Variant)"superlongdeath" } },
		{ (Variant)"rise", (Variant)new GodotArray { (Variant)"rise", (Variant)"rise2" } },
		{ (Variant)"dance", (Variant)new GodotArray { (Variant)"dance", (Variant)"moonwalk" } },
		{ (Variant)"run", (Variant)new GodotArray { (Variant)"run", (Variant)"walk" } },
		{ (Variant)"jump", (Variant)new GodotArray { (Variant)"jump", (Variant)"walk" } },
	};

	/// <summary>
	/// 带命名空间的僵尸 id（`pvz:normal`）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 界面显示名（中文）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// reanim 名（`Zombie`），动画命名前缀
	/// </summary>
	public string reanim_name = "";

	/// <summary>
	/// 由 R2GA 生成、可直接实例化的动画场景
	/// </summary>
	public string scene_path = "";

	/// <summary>
	/// 可用的动作后缀（`walk` / `eat` / …），顺序 = R2GA 生成顺序
	/// </summary>
	public Godot.Collections.Array<StringName> animations = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 原版 `mZombieValue`（出怪价值）
	/// </summary>
	public int value = 0;

	/// <summary>
	/// 原版 `mStartingLevel`
	/// </summary>
	public int starting_level = 0;

	/// <summary>
	/// 原版 `mFirstAllowedWave`
	/// </summary>
	public int first_wave = 0;

	/// <summary>
	/// 原版 `mPickWeight`（出怪权重）
	/// </summary>
	public int pick_weight = 0;

	/// <summary>
	/// 本体血量（原版 `mBodyHealth`，不含头盔 / 护盾）
	/// </summary>
	public int body_health = 0;

	/// <summary>
	/// 走路速度下界 / 上界（原版 `mVelX`，px/tick；出场时在这个区间里随机抽）
	/// </summary>
	public float walk_speed_min = DEFAULT_WALK_SPEED_MIN;

	public float walk_speed_max = DEFAULT_WALK_SPEED_MAX;

	/// <summary>
	/// 走路动画每帧占几个逻辑 tick（原版 `mAnimTicksPerFrame`）
	///
	/// 0 = 原版 `PickRandomSpeed()` 的默认分支：速度 &lt; 0.3 走 12，否则 15。
	/// 定速类型（旗帜 0.45 / 撑杆跳 0.66~0.68 / 橄榄球 …）原版不进那个分支、仍是 12；
	/// 撑杆跳在 `ZombieInitialize()` 里单独改成 6，所以这里按类型覆盖。
	/// </summary>
	public int ticks_per_frame = 0;

	/// <summary>
	/// 倒地动画帧率（原版 `Zombie::PlayDeathAnim()` 的 `aDeathAnimRate`）
	///
	/// 0 = 原版默认分支 `RandRangeFloat(24.0, 30.0)`（每次死亡现抽）；
	/// 橄榄球 / 蹦极 24、巨人 14、矿工 18、雪人 14、僵王 18 … 这些定速类型显式写。
	/// </summary>
	public float death_rate = 0.0f;

	/// <summary>
	/// 啃食动画帧率（原版 `Zombie::UpdateAnimSpeed()` 的 `ApplyAnimRate`）
	///
	/// 0 = 普通僵尸的 36 fps；撑杆跳 20（`UpdateAnimSpeed()` 里单独一条类型分支）。
	/// </summary>
	public float eat_rate = 0.0f;

	/// <summary>
	/// 一口咬掉多少血（原版 `Zombie::GetBiteDamage()` = `DAMAGE_PER_EAT × aDamageMultiplier`）
	///
	/// 0 = 普通僵尸的 4；鸽子 `ZOMBIE_PIGEON` 是 0.5 倍，也就是 2。
	/// </summary>
	public int bite_damage = 0;

	/// <summary>
	/// 啃食动画里的两个咬合时间点（原版 `Zombie::Animate()` 的 `aLeftHandTime` / `aRightHandTime`）
	///
	/// 空 = 0.14 / 0.68（普通僵尸的 `Zombie_eat` 骨架）；撑杆跳 0.38 / 0.80（手臂长、动作慢）。
	/// </summary>
	public Godot.Collections.Array<float> chew_phases = new Godot.Collections.Array<float> {  };

	/// <summary>
	/// 头盔血量上限（原版 `mHelmHealth`；0 = 没有头盔：路障 370 / 铁桶 1100）
	/// </summary>
	public int helmet_health = 0;

	/// <summary>
	/// 头盔种类（`cone` / `bucket`）：决定藏哪个部件、掉落粒子和破损贴图
	/// </summary>
	public StringName helmet_kind = "";

	/// <summary>
	/// 护盾血量上限（原版 `mShieldHealth`；0 = 没有护盾：铁网门 1100）
	/// </summary>
	public int shield_health = 0;

	/// <summary>
	/// 护盾种类（`door` / `newspaper` / `ladder`）：同上
	/// </summary>
	public StringName shield_kind = "";

	/// <summary>
	/// 撑杆跳起跳判定框（原版 `mZombieAttackRect = Rect(-29, 0, 70, 115)`）；
	/// `Vector2.ZERO` 尺寸 = 不是撑杆跳，按普通攻击框
	/// </summary>
	public Rect2 vault_rect = new Rect2();

	/// <summary>
	/// 啃食 / 咬合判定框（原版 `mZombieAttackRect`）；空矩形 = 普通僵尸 `Rect(50, 0, 20, 115)`
	///
	/// 读报僵尸读报时是 `Rect(20, 0, 50, 115)`（报纸伸得更远），橄榄球是 `Rect(50, 0, 57, 115)`。
	/// </summary>
	public Rect2 attack_rect = new Rect2();

	/// <summary>
	/// 受击 / 子弹碰撞框（原版 `mZombieRect`）；空矩形 = 普通僵尸 `Rect(36, 0, 42, 115)`
	///
	/// 橄榄球比普通僵尸宽（`Rect(50, 0, 57, 115)`），子弹更容易擦到。
	/// </summary>
	public Rect2 zombie_rect = new Rect2();

	/// <summary>
	/// 空中形态的受击 / 啃食框（只给气球僵尸；空尺寸 = 与地面形态共用）
	///
	/// 原版气球 `mZombieRect = Rect(36, 30, 42, 115)` / `mZombieAttackRect = Rect(20, 30, 50, 115)`，
	/// 整只抬高了 30 px；落地后回到普通框。
	/// </summary>
	public Rect2 air_zombie_rect = new Rect2();

	public Rect2 air_attack_rect = new Rect2();

	/// <summary>
	/// 进屋 / 无头撞线的判定线（原版 `CheckForBoardEdge()` 的 `aEdgeX`，棋盘 px）
	///
	/// 普通 -100；巨人 / 撑杆跳 -150；投石车 / 橄榄球 / 冰车 -175；舞王 / 伴舞 / 潜水 -130。
	/// 无头僵尸的 1800 撞线是这条 + 70。
	/// </summary>
	public float board_edge = DEFAULT_BOARD_EDGE;

	public const float DEFAULT_BOARD_EDGE = -100.0f;

	/// <summary>
	/// 冰封贴图相对身体的偏移（原版 `DrawIceTrap()` 的 switch，单位棋盘 px）
	///
	/// 默认 `(46, 92)`；撑杆跳 / 巨人 / 蹦极 / 矿工 / 投石车 / 气球各写各的。
	/// </summary>
	public Vector2 ice_trap_offset = new Vector2(46.0f, 92.0f);

	/// <summary>
	/// 冰封贴图的额外缩放（巨人 1.6 / 蹦极 1.2，其余 1）
	///
	/// 原版 `aScale != 1` 时贴图按中心落点画，`_show_ice_trap()` 靠它决定锚点。
	/// </summary>
	public float ice_trap_scale = 1.0f;

	/// <summary>
	/// 黄油相对头轨贴图中心的偏移（原版 `DrawButter()` 末尾的按类型 switch）
	/// </summary>
	public Vector2 butter_offset = Vector2.Zero;

	/// <summary>
	/// 黄油贴图倍率（原版 `DrawButter()` 的 `aScale`：巨人 1.2，其余 1.0）
	/// </summary>
	public float butter_scale = 1.0f;

	/// <summary>
	/// 倒地砸地的相位（原版 `UpdateDeath()` 的 `aFallTime`）；&lt; 0 = 这一型没有这一拍
	///
	/// 普通系不写这条、改标 [field falls_like_normal]：三档相位按当前倒地动画现判。
	/// </summary>
	public float fall_phase = -1.0f;

	/// <summary>
	/// 整体缩放时补偿的 Y 偏移（橄榄球 20：大头小身往上收，脚才踩在原位）
	///
	/// 原版 `GetDrawPos()` 的 `mScaleZombie` 分支；0 = 不补偿。
	/// </summary>
	public float scale_offset_y = 0.0f;

	/// <summary>
	/// 烧死后的炭黑尸体场景；空 = 通用 `Zombie_charred.scn`
	/// </summary>
	public string charred_scene = "";

	/// <summary>
	/// 炭黑尸体相对僵尸落点的偏移（默认 `(22, -10)`，原版 `mPosX + 22, mPosY - 10`）
	/// </summary>
	public Vector2 charred_offset = new Vector2(22.0f, -10.0f);

	/// <summary>
	/// 额外标记：`is_boss` / `is_aquatic` / `is_flying` / `is_pole_vaulter` / `has_flag_pole`
	/// </summary>
	public GodotDictionary flags = new GodotDictionary {  };

	/// <summary>
	/// 能力标签（`StringName` 集合）：能不能冻 / 能不能减速 / 防守卡啃食是否加成 …
	///
	/// 核心代码只问 [method has_tag]（`def.has_tag(&amp;"no_freeze")`），不再按 id 点名；
	/// 新增一只「换皮 + 一个标签」的僵尸只改自己的数据条目，不动 `Zombie.cs`。
	/// 标签名一次定好、不造同义词（`air` vs `flying` 只用后者）。
	/// </summary>
	public Godot.Collections.Array<StringName> tags = new Godot.Collections.Array<StringName> {  };

	/// <summary>不吃减速（原版 `CanBeChilled()` 排除的冰车）</summary>
	public static readonly StringName TAG_NO_CHILL = "no_chill";

	/// <summary>不能被冻成冰块（原版 `CanBeFrozen()` 排除的冰车）</summary>
	public static readonly StringName TAG_NO_FREEZE = "no_freeze";

	/// <summary>对战防守卡啃一口顶两口的排除名单（普通 / 雪橇车 / 豌豆头）</summary>
	public static readonly StringName TAG_NO_DEFENDER_BITE_BONUS = "no_defender_bite_bonus";

	/// <summary>千分之一概率「对坚果过敏」，咬到坚果当场倒地（只有普通僵尸抽这一条）</summary>
	public static readonly StringName TAG_ALLERGIC_TO_NUTS = "allergic_to_nuts";

	/// <summary>被迷糊菇策反时掉奖励（雪人掉钻石，原版 `TrySpawnLevelAward()` 前的特判）</summary>
	public static readonly StringName TAG_LOOT_ON_MIND_CONTROL = "loot_on_mind_control";

	/// <summary>倒地砸地那一声之外再叠一声 `FOLEY_THUMP`（两只巨人）</summary>
	public static readonly StringName TAG_HEAVY_FALL = "heavy_fall";

	/// <summary>
	/// 默认隐藏的部件名前缀（原版 render group HIDDEN）
	/// </summary>
	public string[] hidden_prefixes = new string[] {  };

	/// <summary>
	/// 强制显示的部件名前缀（压过 `hidden_prefixes`）
	/// </summary>
	public string[] shown_prefixes = new string[] {  };

	/// <summary>
	/// 头部换图（原版 `SetImageOverride("anim_head1", ...)`）；空 = 用 reanim 自带贴图
	///
	/// 红眼巨人借普通巨人的 reanim，只把头换成 `Zombie_gargantuar_head_redeye.png`。
	/// </summary>
	public string head_override = "";

	/// <summary>
	/// 掉头后头部换图（原版 `SetImageOverride("anim_head1", ..._HEAD2_REDEYE)`）
	/// </summary>
	public string head_override_damaged = "";

	/// <summary>
	/// 这一种固定播哪支走路动作（角色名，如 `walk2`）；空 = 每次重播走路现抽 `walk` / `walk2`
	///
	/// 原版 `Zombie::StartWalkAnim()` 每次重播走路都 `Rand(2)` 抽 `anim_walk` / `anim_walk2`，
	/// 但豌豆头 / 机枪头 / 旗帜僵尸的 `aWalkAnimVariant` 被钉成 0（`Zombie.cpp:8012-8019`），
	/// 所以这三种永远播 `anim_walk2`。
	/// </summary>
	public StringName walk_role = "";

	/// <summary>
	/// 植物僵尸的「头」种类（迷你游戏 植物僵尸 / 植物僵尸 2）
	///
	/// 原版 `ZombieType::ZOMBIE_PEA_HEAD` 等六种，`ZombieInitialize()` 里各挂一份植物 reanim。
	/// 空 = 普通僵尸。取值见 `WAR_AND_PEAS_HEADS`：`pea` / `wallnut` / `jalapeno` /
	/// `tallnut` / `gatling` / `squash`。见 `docs/模块/植物僵尸.md`。
	/// </summary>
	public StringName zombotany_head = "";

	/// <summary>
	/// 倒地时按「普通系」三档相位走（原版 `Zombie::UpdateDeath()` 的普通分支）：
	/// `anim_superlongdeath` 0.788 / `anim_death2` 0.71 / 其余 0.77。
	///
	/// 给扩展类型用：数据里写 `"falls_like_normal": true`，核心不再按具体 id 认类型。
	/// </summary>
	public bool falls_like_normal = false;

	public static ZombieDef from_dict(GodotDictionary data)
	{
		var def = new ZombieDef();
		def.id = new StringName(_str(data, "id", ""));
		def.display_name = _str(data, "name", "");
		def.reanim_name = _str(data, "reanim", "");
		def.scene_path = _str(data, "scene", "");
		def.animations = new Godot.Collections.Array<StringName>();
		foreach (Variant item in _var(data, "animations", new GodotArray()).AsGodotArray())
		{
			def.animations.Add(new StringName(item.AsString()));
		}
		def.value = _int(data, "value", 0);
		def.starting_level = _int(data, "level", 0);
		def.first_wave = _int(data, "wave", 0);
		def.pick_weight = _int(data, "weight", 0);
		def.body_health = _int(data, "health", 0);
		def.walk_speed_min = _float(data, "speed_min", DEFAULT_WALK_SPEED_MIN);
		def.walk_speed_max = _float(data, "speed_max", DEFAULT_WALK_SPEED_MAX);
		if (def.walk_speed_min > def.walk_speed_max)
		{
			// 写反了当数据错误修回来（速度 0 / 负数没有意义，夹到最小值）
			float swap = def.walk_speed_min;
			def.walk_speed_min = def.walk_speed_max;
			def.walk_speed_max = swap;
		}
		def.walk_speed_min = Mathf.Max(def.walk_speed_min, 0.01f);
		def.walk_speed_max = Mathf.Max(def.walk_speed_max, def.walk_speed_min);
		def.ticks_per_frame = Math.Max(_int(data, "ticks_per_frame", 0), 0);
		def.death_rate = Mathf.Max(_float(data, "death_rate", 0.0f), 0.0f);
		def.eat_rate = Mathf.Max(_float(data, "eat_rate", 0.0f), 0.0f);
		def.bite_damage = Math.Max(_int(data, "bite_damage", 0), 0);
		def.chew_phases = _to_floats(_var(data, "chew_phases", new GodotArray()));
		def.helmet_health = Math.Max(_int(data, "helmet_health", 0), 0);
		def.helmet_kind = new StringName(_str(data, "helmet", ""));
		def.shield_health = Math.Max(_int(data, "shield_health", 0), 0);
		def.shield_kind = new StringName(_str(data, "shield", ""));
		def.vault_rect = _to_rect(_var(data, "vault_rect", new GodotArray()));
		def.attack_rect = _to_rect(_var(data, "attack_rect", new GodotArray()));
		def.zombie_rect = _to_rect(_var(data, "zombie_rect", new GodotArray()));
		def.air_zombie_rect = _to_rect(_var(data, "air_zombie_rect", new GodotArray()));
		def.air_attack_rect = _to_rect(_var(data, "air_attack_rect", new GodotArray()));
		Variant raw_flags = _var(data, "flags", new GodotDictionary());
		if (raw_flags.VariantType == Variant.Type.Dictionary)
		{
			def.flags = (GodotDictionary)raw_flags.AsGodotDictionary().Duplicate();
		}
		def.hidden_prefixes = _to_names(_var(data, "hidden", new GodotArray()));
		def.shown_prefixes = _to_names(_var(data, "shown", new GodotArray()));
		def.head_override = _str(data, "head_override", "");
		def.head_override_damaged = _str(data, "head_override_damaged", "");
		def.zombotany_head = new StringName(_str(data, "zombotany", ""));
		def.walk_role = new StringName(_str(data, "walk_role", ""));
		def.falls_like_normal = _bool(data, "falls_like_normal", false);
		def.tags = _to_name_set(_var(data, "tags", new GodotArray()));
		def.board_edge = _float(data, "board_edge", DEFAULT_BOARD_EDGE);
		def.ice_trap_offset = _vec2(data, "ice_trap_offset", new Vector2(46.0f, 92.0f));
		def.ice_trap_scale = Mathf.Max(_float(data, "ice_trap_scale", 1.0f), 0.01f);
		def.butter_offset = _vec2(data, "butter_offset", Vector2.Zero);
		def.butter_scale = Mathf.Max(_float(data, "butter_scale", 1.0f), 0.01f);
		def.fall_phase = _float(data, "fall_phase", -1.0f);
		def.scale_offset_y = _float(data, "scale_offset_y", 0.0f);
		def.charred_scene = _str(data, "charred_scene", "");
		def.charred_offset = _vec2(data, "charred_offset", new Vector2(22.0f, -10.0f));
		return def;
	}

	/// <summary>
	/// 有没有某个能力标签（见 `TAG_*`）；没登记 `tags` 时恒 false
	/// </summary>
	public bool has_tag(StringName tag)
	{
		return tags.Contains(tag);
	}

	/// <summary>
	/// `["no_freeze", ...]` → `Array[StringName]`；结构不对时返回空集合
	/// </summary>
	public static Godot.Collections.Array<StringName> _to_name_set(Variant raw)
	{
		var out_arr = new Godot.Collections.Array<StringName>();
		if (raw.VariantType == Variant.Type.Array)
		{
			foreach (Variant item in raw.AsGodotArray())
			{
				out_arr.Add(new StringName(item.AsString()));
			}
		}
		return out_arr;
	}

	/// <summary>
	/// `Vector2` 或 `[x, y]` → `Vector2`；结构不对时用兜底值
	/// </summary>
	public static Vector2 _vec2(GodotDictionary data, string key, Vector2 fallback)
	{
		Variant raw = _var(data, key, fallback);
		if (raw.VariantType == Variant.Type.Vector2)
		{
			return raw.AsVector2();
		}
		if (raw.VariantType == Variant.Type.Array && raw.AsGodotArray().Count == 2)
		{
			GodotArray values = raw.AsGodotArray();
			return new Vector2(values[0].AsSingle(), values[1].AsSingle());
		}
		return fallback;
	}

	/// <summary>
	/// `["Anim_cone", ...]` → `string[]`；结构不对时返回空数组
	/// </summary>
	public static string[] _to_names(Variant raw)
	{
		var out_list = new System.Collections.Generic.List<string>();
		if (raw.VariantType == Variant.Type.Array)
		{
			foreach (Variant item in raw.AsGodotArray())
			{
				out_list.Add(item.AsString());
			}
		}
		return out_list.ToArray();
	}

	/// <summary>
	/// `[0.38, 0.8]` → `Array[float]`；结构不对时返回空数组（= 用默认时间点）
	/// </summary>
	public static Godot.Collections.Array<float> _to_floats(Variant raw)
	{
		var out_arr = new Godot.Collections.Array<float>();
		if (raw.VariantType == Variant.Type.Array)
		{
			foreach (Variant item in raw.AsGodotArray())
			{
				out_arr.Add(item.AsSingle());
			}
		}
		return out_arr;
	}

	/// <summary>
	/// `[x, y, w, h]` → `Rect2`；结构不对时返回空矩形（= 没有单独判定框）
	/// </summary>
	public static Rect2 _to_rect(Variant raw)
	{
		if (raw.VariantType == Variant.Type.Array && raw.AsGodotArray().Count == 4)
		{
			GodotArray values = raw.AsGodotArray();
			return new Rect2(values[0].AsSingle(), values[1].AsSingle(), values[2].AsSingle(), values[3].AsSingle());
		}
		return new Rect2();
	}

	/// <summary>
	/// 这个角色有没有可用动画（走别名表）
	/// </summary>
	public bool has_animation(StringName role)
	{
		return get_animation_name(role) != "";
	}

	/// <summary>
	/// 角色 → 完整动画名（`&lt;reanim&gt;_&lt;后缀&gt;`）；没有时返回空 `StringName`
	///
	/// 别名表里没有的角色按同名后缀直接找，所以 `&amp;"pogo"` / `&amp;"drop"` 这类
	/// 单种僵尸专属动作也能直接点名播。
	/// </summary>
	public StringName get_animation_name(StringName role)
	{
		if (animations.Count == 0)
		{
			return "";
		}
		GodotArray candidates = ANIM_ALIASES.ContainsKey(role)
			? ANIM_ALIASES[role].AsGodotArray()
			: new GodotArray { (Variant)role };
		foreach (Variant item in candidates)
		{
			var suffix = new StringName(item.AsString());
			if (animations.Contains(suffix))
			{
				return new StringName(reanim_name + "_" + suffix.ToString());
			}
		}
		return "";
	}

	/// <summary>
	/// 全部可用动作的完整动画名（调试 / 动画预览用）
	/// </summary>
	public Godot.Collections.Array<StringName> get_animation_full_names()
	{
		var names = new Godot.Collections.Array<StringName>();
		foreach (StringName suffix in animations)
		{
			names.Add(new StringName(reanim_name + "_" + suffix.ToString()));
		}
		return names;
	}

	public bool is_boss()
	{
		return flags.ContainsKey("is_boss") && flags["is_boss"].AsBool();
	}

	public bool is_aquatic()
	{
		return flags.ContainsKey("is_aquatic") && flags["is_aquatic"].AsBool();
	}

	public bool is_flying()
	{
		return flags.ContainsKey("is_flying") && flags["is_flying"].AsBool();
	}

	public bool is_pole_vaulter()
	{
		return flags.ContainsKey("is_pole_vaulter") && flags["is_pole_vaulter"].AsBool();
	}

	/// <summary>
	/// 潜水僵尸（原版 `ZOMBIE_SNORKEL`）：泳池行走到水边跳水，之后只露呼吸管
	/// </summary>
	public bool is_snorkel()
	{
		return flags.ContainsKey("is_snorkel") && flags["is_snorkel"].AsBool();
	}

	/// <summary>
	/// 蹦极僵尸（原版 `ZOMBIE_BUNGEE`）：没有 walk / idle / death，空降后抓走一格植物
	/// </summary>
	public bool is_bungee()
	{
		return id == "pvz:bungee";
	}

	/// <summary>
	/// 梯子僵尸（原版 `ZOMBIE_LADDER`）：扛梯子只架在坚果 / 高坚果 / 南瓜头上
	/// </summary>
	public bool is_ladder()
	{
		return id == "pvz:ladder";
	}

	/// <summary>
	/// 投石车僵尸（原版 `ZOMBIE_CATAPULT`）：停在 650 之前往植物扔篮球，20 发打完再走
	/// </summary>
	public bool is_catapult()
	{
		return id == "pvz:catapult";
	}

	/// <summary>
	/// 巨人 / 红眼（原版 `ZOMBIE_GARGANTUAR` / `ZOMBIE_REDEYE_GARGANTUAR`）：砸扁植物、半血投小鬼
	/// </summary>
	public bool is_gargantuar()
	{
		return id == "pvz:gargantuar" || id == "pvz:redeye_gargantuar";
	}

	/// <summary>
	/// 小鬼僵尸（原版 `ZOMBIE_IMP`）：被巨人扔出后落地行走。
	///
	/// 扩展类型里凡是要走同一套抛物线 / `anim_land` 的（例如电视版爆炸小鬼），数据里给
	/// `flags.is_imp = true` 即可，核心不认具体类型名。
	/// </summary>
	public bool is_imp()
	{
		return id == "pvz:imp" || has_flag("is_imp");
	}

	/// <summary>
	/// 任意布尔标记（`flags` 里的键）；没写 / 值为假都返回 false
	///
	/// 给模组扩展类型用：核心只认通用行为开关（`is_imp` / `has_flag_pole` …），
	/// 具体是哪一只扩展僵尸由模组数据自己标记。
	/// </summary>
	public bool has_flag(StringName flag)
	{
		return flags.ContainsKey(flag) && flags[flag].AsBool();
	}

	/// <summary>
	/// 冰车（原版 `ZOMBIE_ZAMBONI`）：开过去碾植物、车头铺冰道，没有 `_ground` 轨道
	/// </summary>
	public bool is_zamboni()
	{
		return flags.ContainsKey("is_zamboni") && flags["is_zamboni"].AsBool();
	}

	/// <summary>
	/// 雪橇车（原版 `ZOMBIE_BOBSLED`）：只在冰道上滑，滑完起跳下车变普通僵尸
	/// </summary>
	public bool is_bobsled()
	{
		return flags.ContainsKey("is_bobsled") && flags["is_bobsled"].AsBool();
	}

	/// <summary>
	/// 海豚骑士（原版 `ZOMBIE_DOLPHIN_RIDER`）：带着海豚走 / 骑 / 跃过一株后落水行走
	/// </summary>
	public bool is_dolphin_rider()
	{
		return flags.ContainsKey("is_dolphin_rider") && flags["is_dolphin_rider"].AsBool();
	}

	/// <summary>
	/// 夜晚三种：读报 / 橄榄球 / 舞王（伴舞由舞王召唤，不单独出怪）
	/// </summary>
	public bool is_newspaper()
	{
		return id == "pvz:newspaper";
	}

	public bool is_football()
	{
		return id == "pvz:football";
	}

	public bool is_dancer()
	{
		return id == "pvz:dancer";
	}

	/// <summary>
	/// 挂不挂舞王那套「太空步 → 指天 → 召唤 4 只伴舞 → 舞蹈循环」的组件。
	///
	/// 和 [method is_dancer] 分开：那个还管「掉了手臂换成 disco 骨头贴图」这类只属于本体舞王的美术，
	/// 换皮僵尸（电视版 `ZOMBIE_JACKSON`，行为就是原版 `UpdateZombieJackson()` =
	/// `UpdateZombieDancer()` 的变体）只需要行为契约，数据里打 `flags.is_dancer = true` 即可。
	/// </summary>
	public bool has_dancer_behavior()
	{
		return is_dancer() || has_flag("is_dancer");
	}

	/// <summary>
	/// 迷雾世界五种：小丑 / 气球 / 矿工 / 跳跳 / 雪人
	/// </summary>
	public bool is_jackbox()
	{
		return id == "pvz:jack_in_the_box";
	}

	public bool is_balloon()
	{
		return id == "pvz:balloon";
	}

	/// <summary>
	/// 鸭子救生圈僵尸（原版 `ZOMBIE_DUCKY_TUBE`）：只给图鉴 / 选卡预览用的展示壳，
	/// 出怪表里 weight 0 永远抽不到；它在原版里**既不在 `ZombieTypeCanGoInPool()` 里**，
	/// 也不靠 `CheckForPool()` 沉浮 —— 只要类型是它就无条件挂圈（`LoadPlainZombieReanim()` 的 `||` 分支）
	/// </summary>
	public bool is_ducky_tube()
	{
		return id == "pvz:ducky_tube";
	}

	public bool is_digger()
	{
		return id == "pvz:digger";
	}

	public bool is_pogo()
	{
		return id == "pvz:pogo";
	}

	public bool is_yeti()
	{
		return id == "pvz:yeti";
	}

	public bool is_backup_dancer()
	{
		return id == "pvz:backup_dancer";
	}

	/// <summary>
	/// 原版 `mVariant` 的适用范围：只有不在初始化分支里写 `mVariant = false` 的类型
	/// 才有 20% 概率吐舌头（普通 / 旗帜 / 路障 / 铁桶 / 铁网门 / 鸭子圈 / 雪人 / 梯子 / 小丑 / 小鬼 / 僵王）
	/// </summary>
	private static readonly string[] VARIANT_TYPES =
	{
		"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:screen_door", "pvz:ducky_tube",
		"pvz:yeti", "pvz:ladder", "pvz:jack_in_the_box", "pvz:imp", "pvz:boss",
	};

	public bool can_be_variant()
	{
		return System.Array.IndexOf(VARIANT_TYPES, id.ToString()) >= 0;
	}

	/// <summary>
	/// 原版 `Zombie::HasYuckyFaceImage()`：啃大蒜作呕时能把头换成 `Zombie_head_grossout` 的品种
	/// （普通 / 路障 / 铁桶 / 旗帜 / 铁网门 / 鸭子圈 + 舞王 / 伴舞 / 读报 / 撑杆）
	/// </summary>
	private static readonly string[] YUCKY_FACE_TYPES =
	{
		"pvz:normal", "pvz:cone", "pvz:bucket", "pvz:flag", "pvz:screen_door", "pvz:ducky_tube",
		"pvz:dancer", "pvz:backup_dancer", "pvz:newspaper", "pvz:pole_vaulter",
	};

	public bool has_yucky_face_image()
	{
		return System.Array.IndexOf(YUCKY_FACE_TYPES, id.ToString()) >= 0;
	}

	/// <summary>
	/// 植物僵尸（原版 `ZOMBIE_PEA_HEAD` 一族，挑战 15 / 31）：头是植物 reanim
	/// </summary>
	public bool is_zombotany()
	{
		return zombotany_head != "";
	}

	/// <summary>
	/// 坚果头 / 高坚果头：原版拿 `SetHelmType(HELMTYPE_WALLNUT / TALLNUT)` 当头盔，
	/// 没有 `anim_cone` / `anim_bucket`，靠植物头自身的裂纹贴图表现破损
	/// </summary>
	public bool is_nut_helmet()
	{
		return helmet_kind == "wallnut" || helmet_kind == "tallnut";
	}

	/// <summary>
	/// 原版 `Zombie::CanLoseBodyParts()`：会不会掉胳膊 / 掉头
	///
	/// 排除冰车 / 蹦极 / 投石车 / 巨人 / 红眼巨人 / 僵王 / 飞行 / 带雪橇的雪橇队；
	/// 这些类型 `mHasHead` 恒 true，不会掉头（冰车 / 投石车的 &lt;200 流失另算）。
	/// </summary>
	public bool can_lose_body_parts()
	{
		return !is_boss() && !is_flying() && !NO_BODY_PARTS_IDS.Contains(id);
	}

	/// <summary>
	/// 原版 `Zombie::Update()` 的 `isDying` 附加线：冰车 / 投石车本体 &lt; 200 也开始残血流失
	///
	/// 这两种不能掉头（`mHasHead` 恒 true），但原版单独补了 `mBodyHealth < 200` 的 dying 分支；
	/// 返回 0 表示只看掉头。
	/// </summary>
	public int get_drain_health_threshold()
	{
		if (id == "pvz:zomboni" || id == "pvz:catapult")
		{
			return 200;
		}
		return 0;
	}

	/// <summary>
	/// 旗帜僵尸：要往 `Zombie_flaghand` 上挂旗杆（原版 `AttachReanim`）
	/// </summary>
	public bool has_flag_pole()
	{
		return flags.ContainsKey("has_flag_pole") && flags["has_flag_pole"].AsBool();
	}

	/// <summary>
	/// 按类型取绘制偏移；没有就是 `Vector2.ZERO`
	/// </summary>
	public static Vector2 get_draw_offset(StringName zombie_id)
	{
		if (DRAW_OFFSETS.ContainsKey(zombie_id))
		{
			return DRAW_OFFSETS[zombie_id].AsVector2();
		}
		return Vector2.Zero;
	}

	public bool has_helmet()
	{
		return helmet_health > 0 && helmet_kind != "";
	}

	public bool has_shield()
	{
		return shield_health > 0 && shield_kind != "";
	}

	public GodotDictionary get_stats()
	{
		return new GodotDictionary
		{
			{ "id", (Variant)id.ToString() },
			{ "name", (Variant)display_name },
			{ "health", (Variant)body_health },
			{ "speed_min", (Variant)walk_speed_min },
			{ "speed_max", (Variant)walk_speed_max },
			{ "value", (Variant)value },
			{ "level", (Variant)starting_level },
			{ "weight", (Variant)pick_weight },
			{ "animations", (Variant)animations.Count },
		};
	}

	#region 取值辅助

	/// <summary>
	/// 字典取值（缺键时用兜底值，等价 GDScript 的 `data.get(key, fallback)`）
	/// </summary>
	private static Variant _var(GodotDictionary data, string key, Variant fallback)
	{
		return data.ContainsKey(key) ? data[key] : fallback;
	}

	private static string _str(GodotDictionary data, string key, string fallback)
	{
		Variant value = _var(data, key, fallback);
		return value.VariantType == Variant.Type.Nil ? fallback : value.AsString();
	}

	private static int _int(GodotDictionary data, string key, int fallback)
	{
		Variant value = _var(data, key, fallback);
		return value.VariantType == Variant.Type.Nil ? fallback : value.AsInt32();
	}

	private static float _float(GodotDictionary data, string key, float fallback)
	{
		Variant value = _var(data, key, fallback);
		return value.VariantType == Variant.Type.Nil ? fallback : value.AsSingle();
	}

	private static bool _bool(GodotDictionary data, string key, bool fallback)
	{
		Variant value = _var(data, key, fallback);
		return value.VariantType == Variant.Type.Nil ? fallback : value.AsBool();
	}

	#endregion
}
