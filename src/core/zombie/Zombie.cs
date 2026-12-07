using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一只僵尸：`ZombieDef`（`zombie` 表里的 `pvz:&lt;类型&gt;`）+ `ZombieAnimator` + 本体血量。
///
/// 建法（不要 `Zombie.new()` 之后自己接动画）：
///   var zombie := ZombieRegistry.create_zombie(ModLoader.registries, &amp;"pvz:cone")
///   add_child(zombie)          ## 入树后自动朝左、播 `walk`
///   zombie.set_cell(2)         ## 僵尸只占行（列恒为 -1）
///
/// 行为边界（白天五种已接完）：走路（`ZombieWalkComponent`）/ 啃食（`ZombieEatComponent`）/
/// 动画切换 / 本体血量 + 头盔护盾与掉部件 / **掉头后的临界（残血流失，`ZombieCriticalValueComponent`）** /
/// 进屋判负 / 倒地演出后消失 归这里；
/// 撑杆跳另有 `ZombieVaultComponent`，旗帜另有旗杆挂件。
/// 冰车 / 巨人 / 蹦极等其它场景的特殊行为还没移植。
///
/// 朝向：僵尸原画朝左（`_native_facing() = -1`），所以默认 `facing = -1` 是**不镜像**；
/// `set_facing(1)`（掉头往右跑）才翻。与植物正好相反，别按植物那套写。
///
/// 移植自 `src/core/zombie/zombie.gd`（`extends Entity`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Zombie : Entity
{
	/// <summary>
	/// 走进房子（原版 `Board::ZombiesWon()` 的触发点）：由行走组件到 `BOARD_EDGE` 时发一次
	/// </summary>
	[Signal]
	public delegate void reached_houseEventHandler();

	/// <summary>
	/// 护盾被打掉（原版 `TakeDamage()` 的盾归零分支）：读报僵尸据此进入「看傻 → 暴走」
	///
	/// [param kind] 盾的种类（`door` / `newspaper`）；[param damage_index] 破盾前的破损档（0/1/2），
	/// 掉落粒子按这一档取贴图。只有战斗伤害会发；推车 / 烧死整只收场时直接清血，不走这里。
	/// </summary>
	[Signal]
	public delegate void shield_depletedEventHandler(StringName kind, int damage_index);

	/// <summary>
	/// 原版 `Zombie::PlayDeathAnim()` 的倒地帧率：普通僵尸 `RandRangeFloat(24.0, 30.0)`
	/// （数据表 `death_rate` 覆盖定速类型，见 `ZombieDef.death_rate`）
	/// </summary>
	public const float DEATH_ANIM_RATE_MIN = 24.0f;

	public const float DEATH_ANIM_RATE_MAX = 30.0f;

	/// <summary>
	/// 原版换动作的 `theBlendTime = 20`：`Reanimation::Update()` 每个逻辑 tick（100 tick/s）
	/// 把 `mBlendCounter` 减 1，所以 20 = **0.2 秒**（不是 20 个动画帧）
	///
	/// `PlayDeathAnim()` / `StartEating()` / `StopEating()` → `StartWalkAnim(20)` / 撑杆跳起跳
	/// 各级换动作都用这个值。不混的话，循环动画走到一半直接切到另一段第 0 帧，
	/// 手 / 脚 / 头会在一帧内平移十几像素（啃食、倒地起手最明显）。
	/// </summary>
	public const float TRANSITION_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// 原版 `Zombie::UpdateDeath()`：倒地动画播完 `mZombieFade = 100`（tick）后 `DieNoLoot()`；按秒存
	/// </summary>
	public const float DEATH_FADE_SECONDS = 1.0f;

	/// <summary>
	/// 原版 `DrawReanim()` 的 `alpha = 255 * mZombieFade / 10`：只有最后 10 tick（0.1 秒）在淡出
	/// </summary>
	public const float DEATH_FADE_ALPHA_SECONDS = 0.1f;

	/// <summary>
	/// 动画信号兜底：倒地时长之外多留这么多秒，免得信号丢了留个不动的尸体
	/// </summary>
	public const float DIE_FALLBACK_MARGIN = 0.5f;

	/// <summary>
	/// 原版 `LawnMoweredZombie.reanim` 的 8 帧（`mAnimRate = 8` → 每帧 0.125 秒）：
	/// 被碾后本体只做变换（翻滚 + 位移 + 缩扁），播完即 `DieWithLoot()`；
	/// 这里用同一组关键帧插值本体 transform，不额外换贴图。
	/// </summary>
	public const float MOW_FRAME_SECONDS = (1.0f / 8.0f);

	public static readonly Godot.Collections.Array<Vector2> MOW_OFFSETS = new Godot.Collections.Array<Vector2>
	{
		new Vector2(0.0f, 0.0f),
		new Vector2(70.8f, -7.9f),
		new Vector2(134.9f, 22.8f),
		new Vector2(172.5f, 82.9f),
		new Vector2(175.5f, 92.2f),
		new Vector2(178.7f, 101.4f),
		new Vector2(181.8f, 110.6f),
		new Vector2(184.9f, 119.8f),
	};

	public static readonly Godot.Collections.Array<float> MOW_ROTATIONS = new Godot.Collections.Array<float> { 0.0f, 0.569f, 1.138f, 1.707f, 1.707f, 1.707f, 1.707f, 1.707f };

	public static readonly Godot.Collections.Array<Vector2> MOW_SCALES = new Godot.Collections.Array<Vector2>
	{
		new Vector2(1.001f, 1.0f),
		new Vector2(0.999f, 0.999f),
		new Vector2(0.999f, 0.999f),
		new Vector2(1.0f, 1.0f),
		new Vector2(0.815f, 1.010f),
		new Vector2(0.631f, 1.020f),
		new Vector2(0.447f, 1.031f),
		new Vector2(0.263f, 1.042f),
	};

	/// <summary>
	/// 原版逻辑帧率：`mAnimTicksPerFrame` 是「每动画帧占几个逻辑 tick」
	/// </summary>
	public const float LOGIC_TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// R2GA 转出来的动画按 reanim 的 12 fps 生成（`.tres` 的 `step = 1/12`）：
	/// 原版 `mAnimRate` 是「每秒动画帧数」，换算成播放倍率要除以它。
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `UpdateAnimSpeed()`：普通僵尸吃的时候 `ApplyAnimRate(36.0)`
	/// </summary>
	public const float EAT_ANIM_RATE = 36.0f;

	/// <summary>
	/// 原版走路 `mAnimTicksPerFrame`：`mVelX &lt; 0.3` 时 12 tick/帧，否则 15
	/// </summary>
	public const float WALK_TICKS_PER_FRAME_SLOW = 12.0f;

	public const float WALK_TICKS_PER_FRAME_FAST = 15.0f;

	/// <summary>
	/// 原版 `Zombie::UpdateGroan()`：`mGroanCounter` 在 500~1500 tick（5~15 秒）里抽一次；
	/// 到期后 `Rand(zombieCount) == 0` 才真正叫，叫完重置（巨人换 `FOLEY_LOW_GROAN`）
	/// </summary>
	public const float GROAN_SECONDS_MIN = 5.0f;

	public const float GROAN_SECONDS_MAX = 15.0f;

	public static readonly Godot.Collections.Array<string> GROAN_SOUNDS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/groan.ogg",
		"res://pak/sounds/groan2.ogg",
		"res://pak/sounds/groan3.ogg",
		"res://pak/sounds/groan4.ogg",
		"res://pak/sounds/groan5.ogg",
		"res://pak/sounds/groan6.ogg",
	};

	public static readonly Godot.Collections.Array<string> LOW_GROAN_SOUNDS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/lowgroan.ogg",
		"res://pak/sounds/lowgroan2.ogg",
	};

	/// <summary>
	/// 原版 `Zombie::ApplyChill(true)`：`mChilledCounter = 1000` tick = 10 秒
	/// </summary>
	public const float CHILL_SECONDS = 10.0f;

	/// <summary>
	/// 僵王残血闪灰的血量门槛（原版 `BOSS_FLASH_HEALTH_FRACTION`：`&lt; 总量 / 10` 才闪）
	/// </summary>
	public const int BOSS_FLASH_HEALTH_FRACTION = 10;

	/// <summary>
	/// 闪灰一轮的时长（原版 40 tick）
	/// </summary>
	public const float BOSS_FLASH_PERIOD = (40.0f / 60.0f);

	/// <summary>
	/// 原版 `DrawReanim()` 的冰冻染色：整张图先按 `Color(75, 75, 255)` 用普通混合画一遍，
	/// 再以同一颜色 additive 画一遍；对不透明像素等价于「源色 × 2 × (75,75,255)/255」，
	/// 所以这里给整只一个超亮 modulate（R/G 0.588、B 2.0）一次画出来（与 Dream 同口径）。
	/// 差别只在半透明边缘：原版两遍叠加，这里一遍乘法，冰晶 / 掉落防具的边缘会略淡。
	/// </summary>
	public static readonly Color ICE_TINT = new Color(0.5882353f, 0.5882353f, 2.0f);

	/// <summary>
	/// 原版 `ApplyChill()` 首次命中播 `FoleyType::FOLEY_FROZEN`
	/// </summary>
	public const string FROZEN_FOLEY = "res://pak/sounds/frozen.ogg";

	/// <summary>
	/// 进水那一拍的水花声（原版 `PoolSplash(true)` 的 `FoleyType::FOLEY_ZOMBIESPLASH`）
	/// </summary>
	public const string POOL_SPLASH_SOUND = "res://pak/sounds/zombiesplash.ogg";

	/// <summary>
	/// 潜水僵尸跳水入水声（原版 `UpdateZombieSnorkel()` 的 `FOLEY_ZOMBIE_ENTERING_WATER`）
	/// </summary>
	public const string WATER_ENTER_SOUND = "res://pak/sounds/zombie_entering_water.ogg";

	/// <summary>
	/// 出水那一拍（原版 `PoolSplash(false)` 的 `FoleyType::FOLEY_PLANT_WATER`）
	/// </summary>
	public const string WATER_EXIT_SOUND = "res://pak/sounds/plant_water.ogg";

	/// <summary>
	/// 原版 `Zombie::DragUnder()`：`mZombieHeight = HEIGHT_DRAGGED_UNDER`，绘制时整体往下沉
	/// </summary>
	public const float DRAG_UNDER_SINK = 22.0f;

	/// <summary>
	/// 原版 `Zombie::GetZombieRect()` 的默认框（相对僵尸原点；其余僵尸类型共用这一份）
	/// </summary>
	public static readonly Rect2 ZOMBIE_RECT = new Rect2(36.0f, 0.0f, 42.0f, 115.0f);

	/// <summary>
	/// 潜水僵尸泳姿的啃食框（原版 `PHASE_SNORKEL_WALKING_IN_POOL` 的 `Rect(-5, 0, 55, 115)`）
	/// </summary>
	public static readonly Rect2 SNORKEL_POOL_ATTACK_RECT = new Rect2(-5.0f, 0.0f, 55.0f, 115.0f);

	/// <summary>
	/// 腾空时的攻击框（原版 `GetZombieAttackRect()`：`PHASE_POLEVAULTER_IN_VAULT` /
	/// `PHASE_DOLPHIN_JUMPING` 统一给 `(-40, 0, 100, 115)`，盖住起跳前后的整段轨迹）
	/// </summary>
	public static readonly Rect2 AIRBORNE_ATTACK_RECT = new Rect2(-40.0f, 0.0f, 100.0f, 115.0f);

	/// <summary>
	/// 原版 `mWidth`：走回头（`IsWalkingBackwards()`）时受击框按 `mWidth - x - w` 水平镜像
	/// </summary>
	public const float ZOMBIE_BODY_WIDTH = 120.0f;

	/// <summary>
	/// 巨人（含红眼）的 `mWidth`：`ZombieInitialize()` 的巨人分支改成 180，镜像中线跟着右移
	/// </summary>
	public const float GARGANTUAR_BODY_WIDTH = 180.0f;

	/// <summary>
	/// 棋盘宽（原版 `WIDE_BOARD_WIDTH` = 800）：场外僵尸不吃伤害
	/// </summary>
	public const float BOARD_WIDTH = 800.0f;

	/// <summary>
	/// 掉胳膊：原版 `SetupReanimForLostArm()` 按类型分支 —— 只藏**下臂和手**，
	/// 大臂留着并把贴图换成断口（同函数 `SetImageOverride(..., IMAGE_REANIM_ZOMBIE_*_UPPER2)`）。
	/// 表字段：`hidden` 要藏的前缀 / `upper` 留下的大臂 track / `upper_broken` 断口贴图 /
	/// `particle` 手臂粒子出生点 track（原版 `GetTrackPosition()`）。
	/// </summary>
	public static readonly GodotDictionary LOST_ARM_DEFAULT = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_outerarm_lower", (Variant)"Zombie_outerarm_hand" } },
		{ (Variant)"upper", (Variant)"Zombie_outerarm_upper" },
		{ (Variant)"upper_broken", (Variant)"res://pak/reanim/Zombie_outerarm_upper2.png" },
		{ (Variant)"particle", (Variant)"Zombie_outerarm_lower" },
	};

	/// <summary>
	/// 撑杆跳僵尸的掉胳膊分支（节点名带 `polevaulter` 前缀）
	/// </summary>
	public static readonly GodotDictionary LOST_ARM_POLE_VAULTER = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_polevaulter_outerarm_lower", (Variant)"Zombie_outerarm_hand" } },
		{ (Variant)"upper", (Variant)"Zombie_polevaulter_outerarm_upper" },
		{ (Variant)"upper_broken", (Variant)"res://pak/reanim/Zombie_polevaulter_outerarm_upper2.png" },
		{ (Variant)"particle", (Variant)"Zombie_polevaulter_outerarm_lower" },
	};

	/// <summary>
	/// 橄榄球（`Zombie_football_leftarm_*`；原版 `SetupReanimForLostArm()` 的 FOOTBALL 分支）
	/// </summary>
	public static readonly GodotDictionary LOST_ARM_FOOTBALL = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_football_leftarm_lower", (Variant)"Zombie_football_leftarm_hand" } },
		{ (Variant)"upper", (Variant)"Zombie_football_leftarm_upper" },
		{ (Variant)"upper_broken", (Variant)"res://pak/reanim/zombie_football_leftarm_upper2.png" },
		{ (Variant)"particle", (Variant)"Zombie_football_leftarm_hand" },
	};

	/// <summary>
	/// 舞王 / 伴舞（原版 `SetupReanimForLostArm()` 的 DANCER / BACKUP_DANCER 分支：
	/// 只藏下臂和一只外面的手，大臂不换断口贴图）
	/// </summary>
	public static readonly GodotDictionary LOST_ARM_DANCER = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_disco_outerarm_lower", (Variant)"Zombie_disco_outerhand_point" } },
		{ (Variant)"upper", (Variant)"" },
		{ (Variant)"upper_broken", (Variant)"" },
		{ (Variant)"particle", (Variant)"Zombie_disco_outerarm_lower" },
	};

	public static readonly GodotDictionary LOST_ARM_BACKUP_DANCER = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_disco_outerarm_lower", (Variant)"Zombie_disco_outerhand" } },
		{ (Variant)"upper", (Variant)"" },
		{ (Variant)"upper_broken", (Variant)"" },
		{ (Variant)"particle", (Variant)"Zombie_disco_outerarm_lower" },
	};

	/// <summary>
	/// 掉头：原版 `SetupReanimForLostHead()` 的 `anim_head` / `anim_hair` / `anim_tongue`
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> LOST_HEAD_PREFIXES = new Godot.Collections.Array<StringName> { "Anim_head", "Anim_hair", "Anim_tongue" };

	/// <summary>
	/// 头盔 / 护盾部件：原版 `AttachHelmet()` / `AttachShield()` 的 track 名
	/// </summary>
	public static readonly GodotDictionary GEAR_TRACKS = new GodotDictionary
	{
		{ (Variant)"cone", (Variant)"Anim_cone" },
		{ (Variant)"bucket", (Variant)"Anim_bucket" },
		{ (Variant)"door", (Variant)"Anim_screendoor" },
		{ (Variant)"football", (Variant)"Zombie_football_helmet" },
		{ (Variant)"newspaper", (Variant)"Zombie_paper_paper" },
		{ (Variant)"digger_hardhat", (Variant)"Zombie_digger_hardhat" },
	};

	/// <summary>
	/// 读报僵尸的报纸破了：藏报纸 / 报纸手，放回被报纸挡住的左小臂（原版 `DetachShield()`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> NEWSPAPER_HIDDEN = new Godot.Collections.Array<StringName>
	{
		"Zombie_paper_paper",
		"Zombie_paper_hands",
		"Zombie_paper_hands2",
	};

	public static readonly Godot.Collections.Array<StringName> NEWSPAPER_NORMAL_ARMS = new Godot.Collections.Array<StringName> { "Zombie_paper_leftarm_lower" };

	/// <summary>
	/// 铁网门掉了要藏的门 / 门手臂（原版 `DetachShield()` → `ShowDoorArms(false)`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> DOOR_HIDDEN = new Godot.Collections.Array<StringName>
	{
		"Anim_screendoor",
		"Zombie_innerarm_screendoor",
		"Zombie_outerarm_screendoor",
		"Zombie_innerarm_screendoor_hand",
	};

	/// <summary>
	/// 门掉了要放出来的普通手臂（原版 `ShowDoorArms(false)`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> DOOR_NORMAL_ARMS = new Godot.Collections.Array<StringName>
	{
		"Zombie_outerarm_hand",
		"Zombie_outerarm_lower",
		"Zombie_outerarm_upper",
		"Anim_innerarm",
	};

	/// <summary>
	/// 撑杆跳落地后要藏掉的杆（原版 post-vault 不再画 `mHasObject`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> VAULT_POLE_TRACKS = new Godot.Collections.Array<StringName> { "Zombie_polevaulter_pole", "Zombie_polevaulter_pole2" };

	/// <summary>
	/// 梯子架出去 / 梯盾被打碎后要藏掉的扛梯部件（节点名见 `Zombie_ladder.tscn`）
	///
	/// `Zombie_ladder_1` 是整把梯子的合成贴图（`_2`~`_5` 只是同一条 track 的换图）；
	/// 锤子单独一根。藏前缀不会碰到 `Zombie_ladder_body` / `Zombie_ladder_outerarm_upper`。
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> LADDER_VISUAL_PREFIXES = new Godot.Collections.Array<StringName>
	{
		"Zombie_ladder_1",
		"Zombie_ladder_2",
		"Zombie_ladder_3",
		"Zombie_ladder_4",
		"Zombie_ladder_5",
		"Zombie_ladder_hammer",
	};

	/// <summary>
	/// 读报僵尸暴走后的疯脸（原版 `SetImageOverride("anim_head1", IMAGE_REANIM_ZOMBIE_PAPER_MADHEAD)`）
	/// </summary>
	public const string MAD_HEAD_TEXTURE = "res://pak/reanim/Zombie_paper_madhead.png";

	/// <summary>
	/// 撑杆跳起跳动画倍率（原版 `ApplyAnimRate(24.0)` → 24 / 12 fps）
	/// </summary>
	public const float JUMP_ANIM_SPEED = 2.0f;

	/// <summary>
	/// 潜水僵尸上浮动画倍率（原版 `PlayZombieReanim("anim_uptoeat", ..., 24.0f)`）
	/// </summary>
	public const float SURFACE_ANIM_SPEED = (24.0f / REANIM_FPS);

	/// <summary>
	/// 从墓碑里爬出来的时长（原版 `mPhaseCounter = 150`，1.5 秒）
	/// </summary>
	public const float RISE_SECONDS = 1.5f;

	/// <summary>
	/// 爬出时的起始下沉量（原版 `mAltitude` 从 -200 线性抬到 0）
	/// </summary>
	public const float RISE_DEPTH = 200.0f;

	/// <summary>
	/// 出土裁剪线：落点下方多少像素是「地面」（原版 `DrawReanim()` 折出来的 `113`，reanim 里的脚底线）
	/// </summary>
	public const float RISE_CLIP_BOTTOM = 113.0f;

	/// <summary>
	/// 出土后半段多藏几像素（原版 `min(mPhaseCounter, 40)`：脚最后才露出来）
	/// </summary>
	public const float RISE_CLIP_EXTRA = 40.0f;

	/// <summary>
	/// 烧死的阈值（原版 `Zombie::ApplyBurn()`）：**总血量**（本体 + 头盔 + 护盾 + 飞行）
	/// ≥ 1800 的僵尸只吃 1800 点伤害，其余无视剩余血量直接烧死
	/// </summary>
	public const int BURN_DAMAGE = 1800;

	/// <summary>
	/// 烧死后的炭黑尸体（原版 `Zombie::ApplyBurn()` 的 `REANIM_ZOMBIE_CHARRED*` 分支）
	/// </summary>
	public const string CHARRED_SCENE = "res://assets/reanim/zombies/zombie_charred/Zombie_charred.tscn";

	public static readonly GodotDictionary CHARRED_SCENES = new GodotDictionary
	{
		{ (Variant)"pvz:imp", (Variant)"res://assets/reanim/zombies/zombie_charred_imp/Zombie_charred_imp.tscn" },
		{ (Variant)"pvz:digger", (Variant)"res://assets/reanim/zombies/zombie_charred_digger/Zombie_charred_digger.tscn" },
		{ (Variant)"pvz:zamboni", (Variant)"res://assets/reanim/zombies/zombie_charred_zamboni/Zombie_charred_zamboni.tscn" },
		{ (Variant)"pvz:catapult", (Variant)"res://assets/reanim/zombies/zombie_charred_catapult/Zombie_charred_catapult.tscn" },
		{ (Variant)"pvz:gargantuar", (Variant)"res://assets/reanim/zombies/zombie_charred_gargantuar/Zombie_charred_gargantuar.tscn" },
		{ (Variant)"pvz:redeye_gargantuar", (Variant)"res://assets/reanim/zombies/zombie_charred_gargantuar/Zombie_charred_gargantuar.tscn" },
	};

	/// <summary>
	/// 炭黑尸体的基准落点（原版 `mPosX + 22, mPosY - 10`）与按类型的修正
	/// </summary>
	public static readonly Vector2 CHARRED_OFFSET = new Vector2(22.0f, -10.0f);

	public static readonly GodotDictionary CHARRED_OFFSETS = new GodotDictionary
	{
		{ (Variant)"pvz:imp", (Variant)new Vector2(-6.0f, 0.0f) },
		{ (Variant)"pvz:zamboni", (Variant)new Vector2(61.0f, -16.0f) },
		{ (Variant)"pvz:catapult", (Variant)new Vector2(-36.0f, -20.0f) },
		{ (Variant)"pvz:gargantuar", (Variant)new Vector2(-15.0f, -10.0f) },
		{ (Variant)"pvz:redeye_gargantuar", (Variant)new Vector2(-15.0f, -10.0f) },
	};

	/// <summary>
	/// R2GA 场景里「整条 reanim 时间轴」的内联动画名（碎落 / 眨眼都在里面）
	/// </summary>
	public static readonly StringName CHARRED_ANIMATION = "ALL_ANIMS";

	/// <summary>
	/// 炭黑尸体播完后的停留 / 淡出秒数：原版不主动淡出，这里避免残渣一直堆在草坪上
	/// </summary>
	public const float CHARRED_HOLD_SECONDS = 1.2f;

	public const float CHARRED_FADE_SECONDS = 0.5f;

	/// <summary>
	/// 原版 `ZOMBIE_MINDCONTROLLED_COLOR`（128,64,192）：被迷糊菇策反后的紫色
	/// </summary>
	public static readonly Color MIND_CONTROL_TINT = new Color(1.0f, 0.62f, 1.0f);

	/// <summary>
	/// 被策反后的走速（原版 `StartMindControlled()` 的 `mVelX = 0.17`）
	/// </summary>
	public const float MIND_CONTROL_SPEED = 0.17f;

	/// <summary>
	/// 策反僵尸走出棋盘右沿的余量（原版 `CheckForBoardEdge()`：`mPosX &gt; BOARD_WIDTH + 40`）
	/// </summary>
	public const float MIND_CONTROL_EXIT_X = 840.0f;

	/// <summary>
	/// 被吹走的速度（原版每 tick +10 px）与出界线（`mX &gt; 850`）
	/// </summary>
	public const float BLOWN_SPEED = 1000.0f;

	public const float BLOWN_EXIT_X = 850.0f;

	/// <summary>
	/// 黄油定身时长（原版 `ApplyButter()` → `mButteredCounter = 400`）
	/// </summary>
	public const float BUTTER_SECONDS = 4.0f;

	/// <summary>
	/// 黄油贴在头上的图（原版 `IMAGE_REANIM_CORNPULT_BUTTER_SPLAT`）
	/// </summary>
	public const string BUTTER_TEXTURE = "res://pak/reanim/Cornpult_butter_splat.png";

	/// <summary>
	/// 黄油落头那一下（原版 `FOLEY_BUTTER`）
	/// </summary>
	public const string BUTTER_FOLEY = "res://pak/sounds/butter.ogg";

	/// <summary>
	/// 黄油贴图相对头轨的偏移（原版按头部矩阵画，这里折成一个固定偏移）
	/// </summary>
	public static readonly Vector2 BUTTER_OFFSET = new Vector2(6.0f, -10.0f);

	/// <summary>
	/// 大蒜的「恶心」三拍：0.7 秒停下 / 1.7 秒换行 / 2.7 秒清掉（原版 70 / 170 / 270 tick）
	/// </summary>
	public const float GARLIC_STOP_SECONDS = 0.7f;

	public const float GARLIC_SWITCH_SECONDS = 1.7f;

	public const float GARLIC_TOTAL_SECONDS = 2.7f;

	/// <summary>
	/// 大蒜恶心音效（原版 `FOLEY_YUCK`）
	/// </summary>
	public const string YUCK_FOLEY = "res://pak/sounds/yuck.ogg";

	/// <summary>
	/// 僵尸的当前行为状态（动画与互斥口径；位移 / 啃食由组件推进）
	/// </summary>
	public enum State
	{
		WALK,
		EAT,
		VAULT,
		MOWERED,
		DIE,
		STUN,
		RISE,
	}

	/// <summary>
	/// 动画状态名（`Entity.anim_state` 的键）：与行为 `State` 同名，但维度不同 ——
	/// 这里只决定「画面播哪一段」，行为状态仍归上面的 `state`（红线 6）
	/// </summary>
	public static readonly StringName ANIM_WALK = "walk";

	public static readonly StringName ANIM_EAT = "eat";

	public static readonly StringName ANIM_VAULT = "vault";

	public static readonly StringName ANIM_DIE = "die";

	/// <summary>
	/// 原版 `PlayDeathAnim()` 的另两支倒地：`death2`（命中 51~99 且有大段动画）、
	/// `superlongdeath`（命中 99、已通关过冒险或关卡 &gt; 5、没被冻、场上活僵尸 ≤ 5）
	/// </summary>
	public static readonly StringName ANIM_DIE_2 = "die2";

	public static readonly StringName ANIM_DIE_LONG = "die_long";

	/// <summary>
	/// 超长倒地的固定帧率（原版 `aDeathAnimRate = 14.0f`）
	/// </summary>
	public const float SUPERLONG_DEATH_RATE = 14.0f;

	/// <summary>
	/// 「场上活僵尸 ≤ 5」的门槛（原版 `CountZombiesOnScreen() &lt;= 5`）
	/// </summary>
	public const int SUPERLONG_DEATH_MAX_ZOMBIES = 5;

	/// <summary>
	/// 读报：看傻（once-and-hold）与暴走后的两套动作
	/// </summary>
	public static readonly StringName ANIM_GASP = "gasp";

	/// <summary>
	/// 潜水僵尸上浮啃食（`uptoeat` 播完接 `eat`，见 `play_eat()`）
	/// </summary>
	public static readonly StringName ANIM_SURFACE = "surface";

	/// <summary>
	/// 潜水僵尸跳水（`jumpinpool`，播一次停住；跳完由 `ZombiePoolComponent` 接泳姿）
	/// </summary>
	public static readonly StringName ANIM_JUMP_IN = "jumpinpool";

	/// <summary>
	/// 海豚骑士：骑在海豚上（`ride` 循环）、海豚跃过一株（`dolphinjump` 播一次停住）
	/// </summary>
	public static readonly StringName ANIM_RIDE = "ride";

	public static readonly StringName ANIM_DOLPHIN_JUMP = "dolphinjump";

	/// <summary>
	/// 在水里淹死：普通系播 `waterdeath`（只往下沉，不做倒地那一套）
	/// </summary>
	public static readonly StringName ANIM_DIE_WATER = "die_water";

	/// <summary>
	/// 舞王 / 伴舞：太空步入场、指天定格、举手循环
	/// </summary>
	public static readonly StringName ANIM_MOONWALK = "moonwalk";

	public static readonly StringName ANIM_POINT = "point";

	public static readonly StringName ANIM_ARMRAISE = "armraise";

	/// <summary>
	/// 迷雾世界：小丑爆炸 / 气球炸开（`pop`）、矿工挖掘 / 钻出 / 落地 / 眩晕、跳跳高跷
	/// </summary>
	public static readonly StringName ANIM_POP = "pop";

	public static readonly StringName ANIM_DIG = "dig";

	public static readonly StringName ANIM_DRILL = "drill";

	public static readonly StringName ANIM_LANDING = "landing";

	public static readonly StringName ANIM_DIZZY = "dizzy";

	public static readonly StringName ANIM_POGO = "pogo";

	/// <summary>
	/// 蹦极：空降 / 落地待机 / 抓植物 / 升空（原版 `anim_drop` / `anim_idle` /
	/// `anim_grab` / `anim_raise`；没有 walk / idle / death，进场先播 `drop`）
	/// </summary>
	public static readonly StringName ANIM_BUNGEE_DROP = "bungee_drop";

	public static readonly StringName ANIM_BUNGEE_IDLE = "bungee_idle";

	public static readonly StringName ANIM_BUNGEE_GRAB = "bungee_grab";

	public static readonly StringName ANIM_BUNGEE_RAISE = "bungee_raise";

	/// <summary>
	/// 梯子僵尸架梯（原版 `anim_placeladder`，24fps、播一次停住）
	/// </summary>
	public static readonly StringName ANIM_LADDER_PLACE = "ladder_place";

	/// <summary>
	/// 投石车：发射（shoot 播一次停住，24fps）与装填待机（idle 循环，12fps）
	/// </summary>
	public static readonly StringName ANIM_CATAPULT_SHOOT = "catapult_shoot";

	public static readonly StringName ANIM_CATAPULT_IDLE = "catapult_idle";

	/// <summary>
	/// 巨人 / 红眼：砸击（smash 播一次停住，16fps）与投掷（throw 播一次停住，24fps）
	/// </summary>
	public static readonly StringName ANIM_GARG_SMASH = "garg_smash";

	public static readonly StringName ANIM_GARG_THROW = "garg_throw";

	/// <summary>
	/// 小鬼：被扔出（thrown 播一次停住，18fps）与落地（land 播一次停住，24fps）
	/// </summary>
	public static readonly StringName ANIM_IMP_THROWN = "imp_thrown";

	public static readonly StringName ANIM_IMP_LAND = "imp_land";

	/// <summary>
	/// 本只在注册表里的定义（`setup()` 成功后才有）
	/// </summary>
	public ZombieDef definition = null;

	/// <summary>
	/// 这只出自第几波（原版 `mFromWave`；1 起，0 = 非波次生成 / 未知）
	///
	/// 原版拿它算「本波还剩多少血」（`Board::TotalZombiesHealthInWave()`），
	/// 波次提前发波的判据读这个数（见 `BattleFlow._apply_wave_skip()`）。
	/// </summary>
	public int from_wave = 0;

	/// <summary>
	/// 当前行为状态
	/// </summary>
	public State state = State.WALK;

	/// <summary>
	/// 行走组件（速度 / 进屋）
	/// </summary>
	public ZombieWalkComponent walk = null;

	/// <summary>
	/// 啃食组件（找目标 / 咬 / 切动画）
	/// </summary>
	public ZombieEatComponent eat = null;

	/// <summary>
	/// 撑杆跳组件（只有 `pvz:pole_vaulter` 会建）
	/// </summary>
	public ZombieVaultComponent vault = null;

	/// <summary>
	/// 受击闪白 / 护甲回弹组件（三层计时器，状态只存组件里）
	/// </summary>
	public ZombieHitFlashComponent hit_flash = null;

	/// <summary>
	/// 临界值组件（本体血量 &lt; 1/3 掉头后的残血流失；阈值 / 进入状态只存组件里）
	/// </summary>
	public ZombieCriticalValueComponent critical = null;

	/// <summary>
	/// 读报僵尸的报纸行为（只有 `pvz:newspaper` 会建）
	/// </summary>
	public ZombieNewspaperComponent newspaper = null;

	/// <summary>
	/// 舞王 / 伴舞的循环（按类型建各自的组件）
	/// </summary>
	public ZombieDancerComponent dancer = null;

	public ZombieBackupDancerComponent backup_dancer = null;

	/// <summary>
	/// 泳池进出（原版 `CheckForPool()`）：挂鸭子圈 / 潜水僵尸入水，只有水道行会动
	/// </summary>
	public ZombiePoolComponent pool = null;

	/// <summary>
	/// 冰车：碾植物 + 铺冰道（原版 `UpdateZamboni()` / `CheckSquish(ATTACKTYPE_DRIVE_OVER)`）
	/// </summary>
	public ZombieZamboniComponent zamboni = null;

	/// <summary>
	/// 雪橇车：只在冰道上滑，滑完起跳下车（原版 `UpdateZombieBobsled()`）
	/// </summary>
	public ZombieBobsledComponent bobsled = null;

	/// <summary>
	/// 海豚骑士：草地 / 入水 / 骑海豚 / 跃一株 / 水里走（原版 `UpdateZombieDolphinRider()`）
	/// </summary>
	public ZombieDolphinComponent dolphin = null;

	/// <summary>
	/// 迷雾世界五种（按类型建各自的组件，见 `components/zombie_*_component.gd`）
	/// </summary>
	public ZombieJackboxComponent jackbox = null;

	public ZombieBalloonComponent balloon = null;

	public ZombieDiggerComponent digger = null;

	public ZombiePogoComponent pogo = null;

	public ZombieYetiComponent yeti = null;

	/// <summary>
	/// 蹦极（屋顶）：选一格空降 → 抓走最上面的植物 → 升空消失
	/// </summary>
	public ZombieBungeeComponent bungee = null;

	/// <summary>
	/// 屋顶三种：投石车（扔篮球）/ 巨人（砸击 + 投小鬼）/ 小鬼（抛物线落地）
	/// </summary>
	public ZombieCatapultComponent catapult = null;

	public ZombieGargantuarComponent gargantuar = null;

	public ZombieImpComponent imp = null;

	/// <summary>
	/// 梯子僵尸：扛梯子找坚果 / 高坚果 / 南瓜头架梯（只有 `pvz:ladder` 会建）
	/// </summary>
	public ZombieLadderComponent ladder = null;

	/// <summary>
	/// 爬梯：任何地面僵尸遇到已架好的梯子都从上面翻过去（全类型都挂）
	/// </summary>
	public ZombieClimbComponent climb = null;

	/// <summary>
	/// 僵王博士（原版 `Zombie::UpdateBoss()`；只有 `pvz:boss` 会建）
	/// </summary>
	public ZombieBossComponent boss = null;

	/// <summary>
	/// 植物僵尸的植物头（原版 `mSpecialHeadReanim`；迷你游戏 15 / 31 的六种头）
	/// </summary>
	public ZombieZombotanyComponent zombotany = null;

	/// <summary>
	/// 是否处于「空中形态」（气球：受击框抬高 30 px、只吃 DAMAGES_FLYING）
	/// </summary>
	private bool _airborne = false;

	/// <summary>
	/// 是否倒着走（矿工出土 / 雪人逃跑：镜像身体、朝右走、攻击框镜像）
	/// </summary>
	private bool _walking_backwards = false;

	/// <summary>
	/// 梯子已经架出去（原版 `DetachShield()`）：之后不再播扛梯动作，改回普通 walk / eat
	/// </summary>
	private bool _ladder_detached = false;

	/// <summary>
	/// 被三叶草吹走（原版 `mBlowingAway`）：每 tick 往右 10 px，出 850 就死
	/// </summary>
	private bool _blowing_away = false;

	/// <summary>
	/// 定点召唤服务（由 `BattleManager` 注入；舞王召唤伴舞用，业务组件不反向引用战斗管理器）
	/// </summary>
	public Callable summon_service = default;

	/// <summary>
	/// 我是僵尸：这一只属于解谜关（咬植物掉阳光、到左沿不判负、只吃脑子）
	/// </summary>
	public bool is_izombie_mode = false;

	/// <summary>
	/// 我是僵尸：本行的脑子（由 `BattleManager` 在出生时接上；吃完 / 被换轮清掉后失效）
	/// </summary>
	// 待核对：brain_target 的类型拿不准，暂用 Variant
	public Variant brain_target;

	/// <summary>
	/// 我是僵尸：向日葵掉阳光的出口（`BattleManager.drop_izombie_plant_sun`）
	/// </summary>
	public Callable plant_sun_drop_service = default;

	/// <summary>
	/// 蹦极的两个口子（同样由 `BattleManager` 注入）：选目标格 / 抓走一格最上面的植物
	/// </summary>
	public Callable bungee_target_service = default;

	public Callable bungee_steal_service = default;

	/// <summary>
	/// 梯子的两个口子：某格有没有梯子 / 在某格架一把梯子
	/// </summary>
	public Callable ladder_service = default;

	public Callable ladder_add_service = default;

	/// <summary>
	/// 投石车的两个口子：选目标植物 / 打一发篮球（篮球实体归子弹层）
	/// </summary>
	public Callable catapult_target_service = default;

	public Callable catapult_fire_service = default;

	/// <summary>
	/// 本关是不是屋顶（原版 `StageHasRoof()`）：巨人投小鬼的距离要按屋顶缩 180 px
	/// </summary>
	public bool stage_has_roof = false;

	/// <summary>
	/// 掉战利品的口子（`BattleManager` 注入 → 战斗界面真正生成金币）：掉头那一帧就该掉，
	/// 不等倒地（原版 `DropHead()` 里 `DropLoot()`）
	/// </summary>
	public Callable loot_service = default;

	/// <summary>
	/// 这次生命有没有掉过战利品（原版 `mDroppedLoot`）：掉头 / 魅惑 / 死亡三条路只掉一次
	/// </summary>
	private bool _loot_dropped = false;

	/// <summary>
	/// 下一次低吼的倒计时（原版 `mGroanCounter`，5~15 秒）
	/// </summary>
	private float _groan_left = -1.0f;

	/// <summary>
	/// 被迷糊菇策反（原版 `mMindControlled`）：阵营改成植物、朝右走、啃僵尸
	/// </summary>
	public bool mind_controlled = false;

	/// <summary>
	/// 头盔 / 护盾的血量与上限（原版 `mHelmHealth` / `mShieldHealth`；0 = 已经掉了或本来没有）
	/// </summary>
	public int helmet_health = 0;

	public int helmet_max_health = 0;

	public int shield_health = 0;

	public int shield_max_health = 0;

	/// <summary>
	/// 冰冻剩余秒数（原版 `mChilledCounter`；&gt; 0 时走路 / 啃食 / 动画都砍半）
	/// </summary>
	private float _chill_left = 0.0f;

	/// <summary>
	/// 僵王残血闪灰的相位计时（见 `_advance_boss_flash()`）
	/// </summary>
	private float _boss_flash_time = 0.0f;

	/// <summary>
	/// 黄油定身剩余秒数（原版 `mButteredCounter`；&gt; 0 时完全不动、动画也停）
	/// </summary>
	private float _butter_left = 0.0f;

	/// <summary>
	/// 黄油抄底：定身是它开的，结束时才由它放行
	/// </summary>
	private bool _butter_hold = false;

	/// <summary>
	/// 黄油贴图（挂在头轨上的 `Cornpult_butter_splat`）
	/// </summary>
	private Sprite2D _butter_sprite = null;

	/// <summary>
	/// 大蒜恶心：剩余秒数 / 已经停手 / 已经换行
	/// </summary>
	private float _yuck_left = 0.0f;

	private bool _yuck_stopped = false;

	private bool _yuck_switched = false;

	/// <summary>
	/// 从墓碑升起的剩余秒数（原版 `PHASE_RISING_FROM_GRAVE` 的 `mPhaseCounter`）
	/// </summary>
	private float _rise_left = 0.0f;

	/// <summary>
	/// 从墓碑升起的总时长（算高度曲线用）
	/// </summary>
	private float _rise_total = 0.0f;

	/// <summary>
	/// 出土时画面下沉量（原版 `mAltitude` 的负值，即 `GetDrawPos().mBodyY`）：碰撞框跟着走
	/// </summary>
	private float _body_offset_y = 0.0f;

	/// <summary>
	/// 冰封剩余秒数（原版 `mIceTrapCounter`）：大于 0 时完全不动
	/// </summary>
	private float _freeze_left = 0.0f;

	/// <summary>
	/// 整只缩小倍率（原版 `mScaleZombie`）：1.0 = 原尺寸；小小大僵尸 = 0.5
	///
	/// 只影响画面 / 血量 / 走路节奏，**不改碰撞框**（原版 `GetZombieRect()` 也不乘它），
	/// 所以子弹照样打得中、撑杆跳的宽框也不用另算。用 `set_body_scale()` 设。
	/// </summary>
	public float body_scale = 1.0f;

	/// <summary>
	/// 缩小时画面的额外偏移（原版 `GetDrawPos()`：橄榄球 `anOffsetY += 20 - 20 * s`）
	/// </summary>
	private Vector2 _scale_offset = Vector2.Zero;

	/// <summary>
	/// 是否已经进屋（信号只发一次）
	/// </summary>
	private bool _house_reached = false;

	/// <summary>
	/// 是否还留着胳膊 / 头（原版 `mHasArm` / `mHasHead`；掉过就不再掉）
	/// </summary>
	private bool _has_arm = true;

	private bool _has_head = true;

	/// <summary>
	/// 撑杆跳是否已跳过一次（原版 `PHASE_POLEVAULTER_POST_VAULT`）
	/// </summary>
	private bool _vaulted = false;

	/// <summary>
	/// 舞蹈 / 召唤定格时禁止行走组件推进（行为状态仍是 WALK，但这一拍不动）
	/// </summary>
	private bool _motion_hold = false;

	/// <summary>
	/// 读报僵尸：报纸已破、进入暴走（原版 `PHASE_NEWSPAPER_MAD`）
	/// </summary>
	private bool _newspaper_mad = false;

	/// <summary>
	/// 行走时读哪一支 `_ground`：太空步 / 舞蹈走步会临时覆盖（默认 `walk`）
	/// </summary>
	private StringName _walk_role_override = "";

	/// <summary>
	/// 暂时不许啃：雪橇车滑行段（原版 `CheckIfPreyCaught()` 只认 `PHASE_ZOMBIE_NORMAL`）
	/// </summary>
	private bool _eat_blocked = false;

	/// <summary>
	/// 是否已进入水道水面（原版 `mInPool`）：鸭子圈 / 水面波纹只在进水后显示，
	/// 潜水僵尸进水后改播 `swim`。进出判定在 `ZombiePoolComponent`
	/// </summary>
	private bool _in_pool = false;

	/// <summary>
	/// 潜水僵尸当前是不是「泳姿」（原版 `mInPool` 且不在出水那一段）：
	/// 出水 / 呆在岸上时仍是 `_in_pool`，但走路要换回 `walk`
	/// </summary>
	private bool _swimming = false;

	/// <summary>
	/// 是否已被推车碾到（状态单独存一份，避免同一帧多次 `mow_down()`）
	/// </summary>
	private bool _mowed = false;

	/// <summary>
	/// 是否已被缠绕水草抓住 / 正在被拖下水（原版 `HEIGHT_DRAGGED_UNDER`）
	/// </summary>
	private bool _dragged_under = false;

	/// <summary>
	/// 是否已经被烧过（原版 `mZombieBurnt`：同一只只烧一次，活下来的也不再变炭黑）
	/// </summary>
	private bool _burned = false;

	/// <summary>
	/// 倒地动画播完后的尸体淡出（原版 `mZombieFade`）：剩余 tick 数
	/// </summary>
	private float _death_fade_left = 0.0f;

	/// <summary>
	/// 淡出是否已经开始（`_dispose()` 只放行一次由 `Entity` 保证，这里只管别重复开）
	/// </summary>
	private bool _death_fade_started = false;

	private float _mow_elapsed = 0.0f;

	private Vector2 _mow_start_pos = Vector2.Zero;

	private Vector2 _mow_start_scale = Vector2.One;

	/// <summary>
	/// 走路动作的 `_ground` 轨道数据缓存（角色 → `{distance, frames}`；空字典 = 没有这条轨道）
	/// </summary>
	private GodotDictionary _ground_metrics_cache = new GodotDictionary {  };

	/// <summary>
	/// 装配：`ZombieDef` → 身份 / 血量（`ZombieDef.body_health`，不含头盔护盾）+ 动画
	/// </summary>
	public bool setup(ZombieDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:508");
	}

	/// <summary>
	/// 改本体血量上限并回满（原版「只有 I, Zombie 把小鬼改成 70」一类的出生覆写）
	///
	/// 必须在 `setup()` 之后、入树之前调；`set_body_scale()` 之后再调会被缩放覆盖。
	/// </summary>
	public void override_body_health(int value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:533");
	}

	/// <summary>
	/// 头部换图（原版 `SetImageOverride("anim_head1", ...)`）：红眼巨人借普通巨人 reanim，
	/// 只有头是红眼的；掉头后换成带伤口的 `..._HEAD2_REDEYE`
	/// </summary>
	public void _apply_head_override(bool damaged)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:541");
	}

	/// <summary>
	/// 整只缩小（原版 `ZombieInitialize()` 的 `mScaleZombie = 0.5f` 一条龙）
	///
	///   · 画面：reanim 绕脚底 `(30,120)` 缩到 `s`（原版 `GetDrawPos()` 的 `30 - 30s` / `120 - 120s`），
	///     橄榄球僵尸再让 `20 - 20s`；影子缩到 `s`、左让 `20 - 20s`；
	///   · 血量：本体 / 头盔 / 护盾一起乘 `s*s`（原版三处 `/= 4`，正好是 `s = 0.5`）；
	///   · 走路：位移按 `s` 缩、动画帧率按 `1/s` 放（`UpdateZombieWalking()` / `UpdateAnimSpeed()`），
	///     世界速度不变、小腿倒得更快 —— 行走组件读 [member body_scale]。
	///
	/// 必须在 `setup()` 之后、入树之前调；碰撞框 / 啃食框照原版**不缩**。
	/// </summary>
	public void set_body_scale(float value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:562");
	}

	/// <summary>
	/// 当前缩放倍率（行走组件算位移 / 动画帧率用）
	/// </summary>
	public float get_body_scale()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:589");
	}

	/// <summary>
	/// 建行为组件（行走 / 啃食）：只创建、不入树由 `setup()` 的 `add_child()` 完成
	///
	/// 状态仍只存本类（`state`）：组件负责推进与判定，动画切换走 `play_walk()` / `play_eat()`，
	/// 免得「宿主一套状态 + 组件一套状态」（红线 6）。
	/// </summary>
	public void _setup_behavior()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:597");
	}

	/// <summary>
	/// 登记僵尸动画状态：走 / 啃 / 跳 / 倒地（`Entity._setup_entity()` 调，此时播放器已就绪）
	///
	/// 走路角色（撑杆跳 `run` → 落地 `walk`）与倍率（`_ground` 轨道 / 冰冻）都写 `Callable`：
	/// 状态机在每次真正切过去时现算。倒地是终态，播完停在末帧，不许普通切换盖掉。
	/// </summary>
	public override void _setup_animation_states()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:762");
	}

	/// <summary>
	/// 状态机要的走路角色（撑杆跳过之前 `run`）
	/// </summary>
	public StringName _state_walk_role()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:854");
	}

	/// <summary>
	/// 状态机要的啃食角色：读报暴走后用没有报纸的一支（原版 `anim_eat_nopaper`）；
	/// 梯子僵尸架梯前是扛着梯子的 `laddereat`，架出去后回到普通 `eat`
	/// </summary>
	public StringName _state_eat_role()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:860");
	}

	/// <summary>
	/// 僵尸播放器：`ZombieAnimator`（角色别名走 `ZombieDef` + 部件遮罩 + 手动推进）
	/// </summary>
	public override ReanimAnimator _create_animator()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:869");
	}

	/// <summary>
	/// 影子参数：原版 `Zombie::DrawShadow()` / `HasShadow()` 的偏移、缩放与无影子类型，
	/// 见 `ShadowProfile`；冰车 / 投石车 / 僵王本来就没有影子。
	/// </summary>
	public override ShadowProfile _shadow_profile()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:879");
	}

	/// <summary>
	/// 僵尸原画朝左：`facing = -1` 时不镜像，掉头朝右才翻
	/// </summary>
	public override int _native_facing()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:884");
	}

	/// <summary>
	/// 同一行内僵尸压在植物(10)之上、小推车(40)之下（Dream：`row * 50 + 30`）
	/// </summary>
	public override int _z_index_offset()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:889");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:893");
	}

	/// <summary>
	/// 特殊品种进场：默认已经播了走路，这里接管各自的初始姿态（气球飘 / 矿工入地 / 跳跳踩高跷）
	/// </summary>
	public void _start_special_components()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:909");
	}

	/// <summary>
	/// 旗帜僵尸：把旗杆场景挂到 `Zombie_flaghand` 上（原版 `AttachReanim`，偏移 0,0）
	///
	/// 细节都在 `ZombieAnimator.install_flag_pole()`：旗杆的两张图全靠 `AnimLib` 上贴图 + 摆位置，
	/// 不播那条动画就只剩旗手一只「空握」的悬空手。必须在 `play_walk()` 之后挂，基准姿势才取对。
	/// </summary>
	public void _install_flag_pole()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:929");
	}

	/// <summary>
	/// 冰冻 / 冰封只做计时：速度 / 动画倍率由各组件与 `_walk_anim_speed()` / `_eat_anim_speed()` 现算
	/// </summary>
	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:936");
	}

	/// <summary>
	/// 僵王残血闪灰（原版 `Zombie::Draw()` 的 `mBodyHealth &lt; mBodyMaxHealth / BOSS_FLASH_HEALTH_FRACTION` 分支）：
	/// 每 40 帧（0.667 秒）灰度在 155~255 之间来回（`TodAnimateCurve(..., CURVE_BOUNCE)`）；
	/// 被冰冻 / 冰川菇时红绿压到 65~75，只剩蓝通道跟着涨落。
	/// 这一支压过普通的冰蓝染色（原版判定顺序就是这样），所以直接写 `set_body_tint()`。
	/// </summary>
	public void _advance_boss_flash(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:975");
	}

	/// <summary>
	/// 被三叶草吹走：原版 `UpdateZombiePosition()` 的 `mBlowingAway` 分支（10 px/tick，&gt;850 死亡掉钱）
	/// </summary>
	public void _advance_blown(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:993");
	}

	/// <summary>
	/// 环境低吼：原版 `Zombie::UpdateGroan()` —— `mGroanCounter` 每 tick 减 1，
	/// 到期先 `mGroanCounter = RandRangeInt(500, 1500)`，再 `Rand(场上僵尸数) == 0` 才叫：
	/// 场上越多，同一只开口的概率越低（整体维持约每秒一次的密度）。
	/// 只有有头的、非僵王、僵尸还没「掉完颁奖」时才叫；巨人换 `FOLEY_LOW_GROAN`。
	/// </summary>
	public void _advance_groan(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1003");
	}

	#region 动画 / 状态

	/// <summary>
	/// 行走（循环）：默认状态，出场就播；播放倍率按原版走路帧率换算
	///
	/// 从吃 / 跳切回来时混 `TRANSITION_BLEND_SECONDS`（原版 `StartWalkAnim(20)`）：
	/// 啃食姿势到走路第 0 帧是一大跳，硬切会看到手脚一帧内平移十几像素。
	/// [param blend_seconds] 覆盖混合时长：撑杆跳落地原版传的是 0（`StartWalkAnim(0)`）。
	/// </summary>
	public bool play_walk(float blend_seconds = TRANSITION_BLEND_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1025");
	}

	/// <summary>
	/// 换一支走路动作播（雪橇车滑行段播 `push`）：覆盖角色直到下一次 `play_walk()`
	///
	/// `restart = true`：同一支 ANIM_WALK 已经在播时（出场默认就先播了 `walk`）也要按新角色重放
	/// </summary>
	public bool play_walk_as(StringName role, float blend_seconds = TRANSITION_BLEND_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1037");
	}

	/// <summary>
	/// 现在走路该播哪个角色：撑杆跳过之前是 `run`（原版 `ZombieInitialize()` 的 `anim_run`），
	/// 落地后 `_vaulted = true`，改播不带杆的 `walk`
	/// </summary>
	public StringName get_walk_role()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1048");
	}

	/// <summary>
	/// 某个走路角色的 `_ground` 轨道数据：`{distance, frames}`，没有这条轨道时是空字典
	///
	/// 原版 `Reanimation::GetTrackVelocity("_ground")` 与 `UpdateAnimSpeed()` 的 ground 分支
	/// 读的是同一条轨道：行走速度（`ZombieWalkComponent`）与走路动画帧率（`_walk_anim_speed()`）
	/// 必须用同一份数据，脚才踩得住草地。按角色缓存，动画资源是共享的、算一次就够。
	/// </summary>
	public GodotDictionary get_ground_metrics(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1074");
	}

	/// <summary>
	/// 啃食（循环）：啃植物时切过去；伤害结算由 `ZombieEatComponent` 每 4 tick 结一次
	///
	/// 走路姿势 → 吃第 0 帧同样混 `TRANSITION_BLEND_SECONDS`（原版 `StartEating()` 的 20）。
	/// 潜水僵尸在水里要先上浮：先播一次 `uptoeat`（混 0.2 秒），播完由
	/// `_on_animation_state_finished()` 接 `eat`（原版 `PHASE_SNORKEL_UP_TO_EAT` → `EATING_IN_POOL`）。
	/// </summary>
	public bool play_eat()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1089");
	}

	/// <summary>
	/// 开始啃（已在啃或已死时忽略）
	/// </summary>
	public void start_eating()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1104");
	}

	/// <summary>
	/// 暂时不许啃（雪橇车滑行段：原版 `mZombiePhase != PHASE_ZOMBIE_NORMAL` 时
	/// `CheckIfPreyCaught()` 直接返回，车没过完不会停下来吃）
	/// </summary>
	public void set_eat_blocked(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1111");
	}

	/// <summary>
	/// 潜水僵尸跳水（原版 `PHASE_SNORKEL_INTO_POOL` 的 `anim_jumpinpool`，16fps、播一次停住）
	///
	/// 返回这段动画按倍率算的秒数；没有这条动画（模组品种）返回 0，调用方直接接泳姿
	/// </summary>
	public float play_pool_jump()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1120");
	}

	/// <summary>
	/// 海豚骑士跃过一株（原版 `anim_dolphinjump`，`PLAY_ONCE_AND_HOLD`、10 fps）
	///
	/// 返回动画按倍率算的秒数（0 = 没有这条动画）；落地由 `ZombieDolphinComponent` 接 `walk`
	/// </summary>
	public float play_dolphin_jump()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1135");
	}

	#region 迷雾世界：小丑 / 气球 / 矿工 / 跳跳

	/// <summary>
	/// 小丑：匣子炸开前的那段 `anim_pop`（原版 `PlayZombieReanim("anim_pop", PLAY_ONCE_AND_HOLD, 20, 28.0f)`）
	/// </summary>
	public bool play_jackbox_pop()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1149");
	}

	/// <summary>
	/// 气球：飞行段播 `idle`（原版 `PlayZombieReanim("anim_idle", LOOP, 0, mAnimRate)`）
	/// </summary>
	public bool play_balloon_fly()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1157");
	}

	/// <summary>
	/// 气球被打爆的那一段 `anim_pop`（落地后由组件接回 `play_walk(0)`）
	/// </summary>
	public bool play_balloon_pop()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1162");
	}

	/// <summary>
	/// 蹦极空降（`anim_drop` 循环）
	/// </summary>
	public bool play_bungee_drop()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1167");
	}

	/// <summary>
	/// 蹦极落到地面待机（`anim_idle` 循环；原版还把它拨到 0.5 秒相位，这里从头播）
	/// </summary>
	public bool play_bungee_idle()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1172");
	}

	/// <summary>
	/// 蹦极抓植物（`anim_grab` 播一次停住）；返回这段按 24fps 算的秒数，0 = 没有该动作
	/// </summary>
	public float play_bungee_grab()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1177");
	}

	/// <summary>
	/// 蹦极升空（`anim_raise` 播一次停住）
	/// </summary>
	public bool play_bungee_raise()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1184");
	}

	/// <summary>
	/// 梯子僵尸架梯（`anim_placeladder` 播一次停住，24fps）：架梯期间站住不动
	///
	/// 返回这段按 24fps 算的秒数；没有该动作返回 0（模组品种），调用方直接接爬梯
	/// </summary>
	public float play_ladder_place()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1191");
	}

	/// <summary>
	/// 投石车发射（`anim_shoot` 播一次停住，24fps）：返回这段按 24fps 算的秒数
	/// </summary>
	public float play_catapult_shoot()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1203");
	}

	/// <summary>
	/// 投石车装填（`anim_idle` 循环，12fps）
	/// </summary>
	public bool play_catapult_idle()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1213");
	}

	/// <summary>
	/// 巨人砸击（`anim_smash` 播一次停住，16fps）：返回这段按 16fps 算的秒数
	/// </summary>
	public float play_gargantuar_smash()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1219");
	}

	/// <summary>
	/// 巨人投掷（`anim_throw` 播一次停住，24fps）：返回这段按 24fps 算的秒数
	/// </summary>
	public float play_gargantuar_throw()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1229");
	}

	/// <summary>
	/// 小鬼被扔出（`anim_thrown` 播一次停住，18fps）
	/// </summary>
	public bool play_imp_thrown()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1239");
	}

	/// <summary>
	/// 小鬼落地（`anim_land` 播一次停住，24fps）：返回这段按 24fps 算的秒数
	/// </summary>
	public float play_imp_land()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1246");
	}

	/// <summary>
	/// 这一格有没有已经架好的梯子（走 `BattleManager` 注入的服务；没有服务 = 没有梯子）
	/// </summary>
	public bool has_ladder_at(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1255");
	}

	/// <summary>
	/// 遇到梯子就翻过去（`ZombieClimbComponent.try_start()`）：成功返回 true，调用方别再咬
	/// </summary>
	public bool try_climb_ladder(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1262");
	}

	/// <summary>
	/// 正在爬梯（同帧连咬时提前收手）
	/// </summary>
	public bool is_climbing()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1267");
	}

	/// <summary>
	/// 把扛着的梯子架出去（原版 `DetachShield()`）：摘掉 500 梯盾、藏掉身上的梯子部件，
	/// 之后走路 / 啃食改回普通动作（原版 `mZombieHeight = HEIGHT_UP_LADDER`）
	/// </summary>
	public void detach_carried_ladder()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1273");
	}

	/// <summary>
	/// 藏掉扛梯部件（架梯 / 梯盾被打碎共用；梯子本身留在场上）
	/// </summary>
	public void _hide_carried_ladder()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1282");
	}

	/// <summary>
	/// 矿工地下挖掘：`anim_dig` 循环
	/// </summary>
	public bool play_digger_dig()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1289");
	}

	/// <summary>
	/// 矿工钻出：`anim_drill` 循环
	/// </summary>
	public bool play_digger_drill()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1294");
	}

	/// <summary>
	/// 矿工落地那一下：`anim_landing` 播一次停住
	/// </summary>
	public bool play_digger_landing()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1299");
	}

	/// <summary>
	/// 矿工发呆：`anim_dizzy` 循环；返回一圈的秒数（组件按两圈起身，原版 `mLoopCount &gt; 1`）
	/// </summary>
	public float play_digger_dizzy()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1304");
	}

	/// <summary>
	/// 某个角色按给定 fps 播一遍要多少秒（没有动画时返回 0）
	/// </summary>
	public float _role_length_seconds(StringName role, float fps)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1311");
	}

	/// <summary>
	/// 矿工入地时把整只藏起来（原版挖掘段只画泥土粒子）
	/// </summary>
	public void set_animator_hidden(bool hidden)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1321");
	}

	/// <summary>
	/// 按脚底线裁剪画面（矿工出土时只露地面以上那截）
	/// </summary>
	public void set_ground_clip(float extra)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1327");
	}

	public void clear_ground_clip()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1334");
	}

	/// <summary>
	/// 空中形态（气球）：受击 / 啃食框换成 `air_*`，落地后回地面框
	/// </summary>
	public void set_airborne(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1341");
	}

	public bool is_airborne()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1345");
	}

	/// <summary>
	/// 倒着走（矿工出土 / 雪人逃跑）：镜像身体、朝右走，攻击框也跟着镜像
	/// </summary>
	public void set_walking_backwards(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1350");
	}

	public bool is_walking_backwards()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1357");
	}

	/// <summary>
	/// 直接消失、不掉战利品（原版 `DieNoLoot()`）：小丑炸完 / 雪人跑出右沿走这条
	/// </summary>
	public void disappear(StringName cause)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1362");
	}

	/// <summary>
	/// 三叶草吹飞（原版 `Board::BlowAwayFliers()` 置 `mBlowingAway`）：整只往右 10 px/tick 飘走
	/// </summary>
	public void blow_away()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1370");
	}

	public bool is_being_blown_away()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1381");
	}

	#endregion

	#region 磁力菇：金属件剥离

	/// <summary>
	/// 身上还有可以吸走的金属件（铁桶 / 橄榄球头盔 / 铁网门；原版还有梯子 / 跳跳杆 / 镐，未移植）
	/// </summary>
	public bool has_metal_item()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1388");
	}

	/// <summary>
	/// 被磁力菇吸走金属件：藏部件、清血量，返回给磁力菇演出用的
	/// `{kind, damage_index, position(global)}`（原版 `MagnetShroomAttactItem()`）
	/// </summary>
	public GodotDictionary strip_metal_item()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1398");
	}

	/// <summary>
	/// 金属类头盔：铁桶 / 橄榄球头盔 / 矿工安全帽（路障是塑料，不吸）
	/// </summary>
	public bool _is_metal_kind(StringName kind)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1421");
	}

	/// <summary>
	/// 静默摘头盔（不喷粒子）：藏 `Anim_bucket` / `Zombie_football_helmet`，露出头发
	/// </summary>
	public void _strip_helm_visual(StringName track)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1426");
	}

	/// <summary>
	/// 静默摘铁网门（不喷粒子）：和 `_drop_shield()` 的 `door` 分支同一套显隐
	/// </summary>
	public void _strip_shield_visual()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1439");
	}

	/// <summary>
	/// 金属件当前的世界坐标（取部件的 track；取不到就退到身体中心上方）
	/// </summary>
	public Vector2 _gear_global_position(StringName track)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1451");
	}

	#endregion

	/// <summary>
	/// 目标没了 / 走开：切回走路（已在走或已死时忽略）
	/// </summary>
	public void stop_eating()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1462");
	}

	public bool is_eating()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1466");
	}

	#region 水域：被缠绕水草抓住

	/// <summary>
	/// 被缠绕水草缠住（原版 `Zombie::DragUnder()` 之前的「定住」段）：不再走、不再啃
	///
	/// 原版到 `mStateCountdown == 50` 才 `DragUnder()`；在那之前僵尸还会被拽着挪，
	/// 本作的藤蔓画在植物身上、不跟僵尸走，所以抓到的当下就把它钉住（差异记 `docs/模块/植物.md`）。
	/// </summary>
	public void begin_pool_grab()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1475");
	}

	/// <summary>
	/// 往水里沉（原版 `Zombie::DragUnder()`）：整只往下挪一截、收影子、溅水
	/// </summary>
	public void drag_under()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1493");
	}

	/// <summary>
	/// 正在被水草拖着（植物侧据此不重复抓同一只）
	/// </summary>
	public bool is_being_dragged()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1505");
	}

	/// <summary>
	/// 脚下炸开一朵水花（原版 `Zombie::PoolSplash()`）
	/// </summary>
	public void pool_splash()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1510");
	}

	#endregion

	/// <summary>
	/// 现在能不能被行走组件推进：活着、不啃、不在撑杆跳腾空、不在定格（原版 `ZombieNotWalking()`）
	/// </summary>
	public bool can_walk()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1521");
	}

	/// <summary>
	/// 现在能不能开始啃：定格（看傻 / 指天 / 从墓碑里爬出来）期间不找目标
	/// </summary>
	public bool can_eat()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1528");
	}

	/// <summary>
	/// 舞王 / 伴舞的「这一拍站住」：行为状态仍是 WALK，只是行走组件不推进
	/// </summary>
	public void set_motion_hold(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1535");
	}

	/// <summary>
	/// 临时指定走路角色（雪橇车滑行段播 `push`）；`play_walk()` 会把它清掉
	/// </summary>
	public void set_walk_role_override(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1540");
	}

	public bool is_motion_held()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1544");
	}

	#region 墓碑升起

	/// <summary>
	/// 从墓碑里爬出来（原版 `Zombie::RiseFromGrave()` 的陆地分支）
	///
	/// 落点由调用方给（原版 `mPosX = GridToPixelX(col, row) - 25`、`mPosY = GetPosYBasedOnRow(row)`）；
	/// 画面整体从地下 200 px 抬到原位（原版 `mAltitude` 从 -200 线性到 0），
	/// 期间播正常走路动画但**不推进位移 / 不啃**（`can_walk()` / `can_eat()` 都挡着）。
	/// 画面按「脚底那条线」裁掉地面以下半截，影子不画（原版 `HasShadow()` 对 `PHASE_RISING_FROM_GRAVE` 返回 false）。
	/// [param seconds] 出土时长；0 = 普通关的 1.5 秒。打僵尸原版是 0.5 秒（`mPhaseCounter = 50`）
	/// </summary>
	public void rise_from_grave(Vector2 at, float seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1556");
	}

	/// <summary>
	/// 正在从墓碑里往上爬
	/// </summary>
	public bool is_rising()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1572");
	}

	/// <summary>
	/// 推进升起：按剩余时间把画面往下压回去，爬完回走路
	/// </summary>
	public void _advance_rise(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1577");
	}

	/// <summary>
	/// 出土时裁掉地面以下那半截（原版 `DrawReanim()` 的 `g-&gt;SetClipRect()`）
	///
	/// 原版：`clipHeight = mBodyY + min(mPhaseCounter, 40)`、`aDrawHeight = 191 - clipHeight`，
	/// 折到世界坐标就是「裁在落点下方 `RISE_CLIP_BOTTOM`（脚底线），再往上让 0~40 px」——
	/// 地面那条线不随 `mAltitude` 走，所以这里直接用**世界 y**，不碰动画轨道。
	/// 爬完（`_rise_left &lt;= 0`）必须清掉，否则这只僵尸走进草坪也会一直缺一截脚。
	/// </summary>
	public void _apply_rise_clip()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1595");
	}

	/// <summary>
	/// 只挪画面（原版 `mAltitude` 影响 `GetDrawPos()`，不动逻辑坐标 / 影子）；
	/// 同一份下沉量写进 `_body_offset_y`，让碰撞框和画面一起走（原版 `mBodyY`）
	/// </summary>
	public void _apply_rise_offset(float offset)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1608");
	}

	/// <summary>
	/// 泳池的沉浮量（原版 `mAltitude` 取负 = 画面往下沉多少）：
	/// `ZombiePoolComponent` 每帧把 0 / 40 / 90 这类值传进来，碰撞框跟着走
	/// </summary>
	public void set_visual_offset(float offset)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1617");
	}

	#endregion

	/// <summary>
	/// 撑杆跳起跳（由 `ZombieVaultComponent` 调）：宿主只切状态 + 播跳跃动画
	///
	/// 原版 `PlayZombieReanim("anim_jump", ..., 20, 24.0f)` 也混 20；
	/// 腾空期间 `HasShadow()` 为 false（`PHASE_POLEVAULTER_IN_VAULT`），影子要藏起来。
	/// </summary>
	public void start_vault()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1626");
	}

	/// <summary>
	/// 撑杆跳落地：掉杆、藏杆、收回普通攻击框、重抽走路速度，回到走路
	///
	/// 原版落地走 `StartWalkAnim(0)`，里面会再调一次 `PickRandomSpeed()`：此时 phase 已是
	/// POST_VAULT，走**默认分支** 0.23~0.37（不再是起跳前的 0.66~0.68），所以落地后要重抽。
	/// 混 0 秒（原版传的 blend 是 0），影子回到身上。
	/// </summary>
	public void finish_vault()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1641");
	}

	public bool has_vaulted()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1656");
	}

	#region 夜晚特殊动作

	/// <summary>
	/// 读报僵尸报纸破了：切暴走（走路 / 啃食换成 `*_nopaper`，头部换疯脸）
	/// </summary>
	public void set_newspaper_mad()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1662");
	}

	public bool is_newspaper_mad()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1669");
	}

	/// <summary>
	/// 读报看傻（原版 `PHASE_NEWSPAPER_MADDENING`）：播一次 `gasp` 停住，等组件看它播完
	/// </summary>
	public bool play_gasp()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1674");
	}

	/// <summary>
	/// 舞王 / 伴舞：太空步入场（24fps，原版 `anim_moonwalk`）
	/// </summary>
	public bool play_moonwalk()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1682");
	}

	/// <summary>
	/// 舞王 / 伴舞：指天定格（原版 `anim_point`，播一次停住）
	/// </summary>
	public bool play_point()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1690");
	}

	/// <summary>
	/// 舞王 / 伴舞：舞蹈里的走步段（原版 `anim_walk`，18fps 再按 `_ground` 精算）
	/// </summary>
	public bool play_dance_walk()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1698");
	}

	/// <summary>
	/// 舞王 / 伴舞：舞蹈里的举手段（原版 `anim_armraise`，18fps）
	/// </summary>
	public bool play_dance_raise()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1705");
	}

	#endregion

	/// <summary>
	/// 撑杆跳起跳前用宽框 `Rect(-29, 0, 70, 115)`，落地后与普通僵尸一样
	///
	/// 照 `Zombie::GetZombieAttackRect()`：走回头时按 `mWidth` 镜像、再叠 `mBodyY`（出土时框跟着沉下去）。
	/// 返回的是**相对僵尸原点**的框，调用方自己加 `position`。
	/// </summary>
	public Rect2 get_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1716");
	}

	/// <summary>
	/// 原版 `mWidth`：普通 120，巨人 / 红眼 180（镜像中线用）
	/// </summary>
	public float _body_width()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1748");
	}

	/// <summary>
	/// 走路动画倍率：原版 `Zombie::UpdateAnimSpeed()`
	///
	/// 走路动画带 `_ground` 轨道时（普通 / 旗帜 / 撑杆跳…全部都是），帧率由 `mVelX` 反算
	/// （`ZombieWalkComponent.get_anim_rate()`），和行走速度吃同一份轨道数据；没有轨道时才退回
	/// `mAnimTicksPerFrame`（数据表给了就用，没给走 `PickRandomSpeed()` 的默认分支：
	/// `mVelX &lt; 0.3` 走 12 tick/帧，否则 15）。冰冻再砍半。
	/// </summary>
	public float _walk_anim_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1760");
	}

	/// <summary>
	/// 啃食动画倍率：原版普通僵尸吃的时候是固定 36 fps（冰冻减半）；
	/// 撑杆跳在 `UpdateAnimSpeed()` 里单独一条分支，是 20 fps（数据表 `eat_rate`）
	/// </summary>
	public float _eat_anim_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1777");
	}

	/// <summary>
	/// 啃食动画里的两个咬合时间点：默认 0.14 / 0.68，撑杆跳 0.38 / 0.80（数据表 `chew_phases`）
	/// </summary>
	public Godot.Collections.Array<float> get_chew_phases()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1785");
	}

	/// <summary>
	/// 倒地动画倍率：原版 `PlayDeathAnim()` 的 `aDeathAnimRate`（默认 24~30 fps）
	/// </summary>
	public float _die_anim_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1792");
	}

	/// <summary>
	/// 这次倒地该用多少 fps：数据表给了按类型，没给就照原版在 24~30 里随机抽
	/// </summary>
	public float get_death_anim_rate()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1797");
	}

	/// <summary>
	/// 动画倍率变了（冰冻开始 / 结束）：按当前状态重算倍率写进播放器，**不重播**
	///
	/// 原版 `ApplyAnimRate()` 只换 `mAnimRate`，`mAnimTime` 原地继续：走路循环走到一半被冻住，
	/// 后面那半圈直接按半速走完。走 `replay()` 会把动画拉回第 0 帧（看着像「减速时闪了一下」），
	/// 还会把啃食的咬合相位打乱（`ZombieChewEffect` 那两声音效跟着相位走）。
	/// 只动走 / 吃两段：跳跃与倒地中途改倍率会打乱各自的计时。
	/// </summary>
	public void _refresh_anim_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1809");
	}

	#endregion

	#region 被推车碾

	/// <summary>
	/// 被小推车碾到（原版 `Zombie::MowDown()`）—— **三条路**，每条都在原地掉战利品：
	///
	///   1. 投石车 / 冰车（`_mow_vehicle_explodes()`）：驾驶位压不到，炸掉载具直接 `DieWithLoot()`；
	///   2. 不能翻滚的那一大串（`_mow_puffs_instead_of_rolling()`：巨人 / 蹦极 / 矿工 / 小鬼 / 雪人 /
	///      海豚骑士 / 坐在雪橇上 / 飞行 / 池内 / 腾空 / 烧着 / 踩着弹簧棒）：一团 `REANIM_PUFF` 白烟 +
	///      车后两团 `PARTICLE_MOWER_CLOUD` 灰云，甩掉部件直接消失；
	///   3. 其余：打飞盾 / 盔 / 旗、崩掉弹簧棒，播完 8 帧翻滚再 `die()`。
	///
	/// 原版把 `REANIM_LAWN_MOWERED_ZOMBIE` 的空 locator 轨道叠在本体动画上，
	/// 这里直接用同一组关键帧插值本体 transform（见文件头常量），演出口径一致、不改贴图。
	///
	/// 影子不藏：原版 `HasShadow()` 没有排除 `PHASE_ZOMBIE_MOWERED`，影子要留在原地到
	/// `DieWithLoot()` 整只消失（`DrawShadow()` 只挡了 ZOMBIES_WON 与烧死）。
	/// </summary>
	public bool mow_down()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1832");
	}

	/// <summary>
	/// 原版 `MowDown()` 头两支：投石车 / 冰车 —— 车炸了，驾驶位上的僵尸跟着 `DieWithLoot()`
	/// </summary>
	public bool _mow_vehicle_explodes()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1846");
	}

	/// <summary>
	/// 原版 `MowDown()` 里那串「不能翻滚」的相位 / 类型（`PHASE_ZOMBIE_DYING` 与僵王在外层已经挡掉）
	/// </summary>
	public bool _mow_puffs_instead_of_rolling()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1862");
	}

	/// <summary>
	/// 白烟支路：不翻滚，白烟 + 灰云 + 甩件，当帧就消失（原版 `DieWithLoot()`）
	/// </summary>
	public void _mow_with_puff()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1880");
	}

	/// <summary>
	/// 起翻滚（`mow_down()` 与直接 `die(DeathMethods.CRUSH)` 共用）：停行为 → 清黄油 → 打飞盾 / 盔 / 旗 → 计帧
	/// </summary>
	public void _begin_mow()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1895");
	}

	/// <summary>
	/// 被碾时把所有还在走的组件停住（原版切相位后 `UpdateZombie*()` 全部分支都不再跑）
	/// </summary>
	public void _stop_actions_for_mow()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1910");
	}

	/// <summary>
	/// 原版 `MowDown()` 在起翻滚前先把身上的黄油摘掉（`mButteredCounter = 0`）
	/// </summary>
	public void _clear_butter_for_mow()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1925");
	}

	/// <summary>
	/// 原版翻滚只改本体 reanim 的 overlay，`mPosX` 不动 —— 影子（`DrawShadow()` 按 `mPosX` 画）
	/// 留在被碾的位置，不跟着身体滚。本作翻滚改的是节点 transform，影子是子节点会被一起带走，
	/// 所以这里把它提到世界坐标定住（`top_level`：位置 / 旋转 / 缩放都不再跟父节点）。
	/// </summary>
	public void _freeze_shadow_in_place()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1938");
	}

	/// <summary>
	/// 原版 `MowDown()` 在起翻滚前先 `DropShield(0)` / `DropHelm(0)` / `DropFlag()` / `PogoBreak(0)`：
	/// 盾和头盔带粒子飞出去落地，不跟身体一起翻。只对**真戴着**的那层调，`_drop_shield()` 会无条件改门手臂的显隐。
	/// </summary>
	public void _drop_gear_for_mow()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1948");
	}

	/// <summary>
	/// 旗杆脱手（原版 `DropFlag()`）：旗子先甩出去，再把杆从手上摘掉
	/// </summary>
	public void _drop_flag_for_mow()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1964");
	}

	/// <summary>
	/// 弹簧棒崩断（原版 `PogoBreak(0)`）：被碾的跳跳不弹了，棒子脱脚飞出去
	/// </summary>
	public void _break_pogo_for_mow()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1975");
	}

	/// <summary>
	/// 被碾掉的头 / 胳膊（原版 `DropHead()` / `DropArm()` 在 `PHASE_ZOMBIE_MOWERED` 时换成
	/// `PARTICLE_MOWERED_ZOMBIE_HEAD` / `_ARM`：往车后上方甩，落地再滚）
	/// </summary>
	public void _drop_mow_parts()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1984");
	}

	public void _advance_mowed(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:1992");
	}

	public bool is_mowed()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2022");
	}

	#endregion

	#region 冰冻

	/// <summary>
	/// 冰冻（原版 `ApplyChill(true)`）：走路 / 啃食速度与动画都砍半，持续 10 秒，重复命中刷新时长
	///
	/// 首次命中才做表现（原版只在 `mChilledCounter == 0` 那一支里播 `FOLEY_FROZEN`、
	/// 把三层受击计数写成 25）；还在冷状态里再挨一发只刷新时长，不重播音效 / 不重新闪白。
	/// </summary>
	public void apply_chill(float seconds = CHILL_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2032");
	}

	/// <summary>
	/// 原版 `Zombie::CanBeChilled()`：倒下 / 被碾途中 / 冰车不吃减速。
	///
	/// 原版还排除了矿工钻地 / 从墓地升起 / 舞者升起 / 被魅惑 / 僵王（除吐头三阶段）——
	/// 这些行为与状态本作还没移植的只剩舞者升起，僵王按 `is_vulnerable()` 判（只有低头三相位）。
	/// </summary>
	public bool can_be_chilled()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2050");
	}

	/// <summary>
	/// 被冰川菇冰封（原版 `Zombie::HitIceTrap()`）：减速 + 冻住 4~6 秒 + 20 伤害
	///
	/// 原版：`ApplyChill(true)` → 已在减速中冻 300~400 tick，否则 400~600 tick；水里固定 300；
	/// 然后 `TakeDamage(20, 1U)`（不经护盾）。
	/// </summary>
	public void hit_ice_trap()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2073");
	}

	/// <summary>
	/// 能不能被冻成冰块（原版 `CanBeFrozen()`：先过 `CanBeChilled()`；倒下 / 冰车不行；被策反的也不吃）
	/// </summary>
	public bool can_be_frozen()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2098");
	}

	public bool is_frozen()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2109");
	}

	/// <summary>
	/// 被迷糊菇策反：换阵营、掉头朝右，慢慢走、开始啃僵尸（原版 `StartMindControlled()`）
	/// </summary>
	public void start_mind_controlled()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2114");
	}

	public bool is_mind_controlled()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2139");
	}

	/// <summary>
	/// 策反僵尸走出右沿：直接消失（原版 `DieNoLoot()`，不掉战利品）
	/// </summary>
	public void leave_field()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2144");
	}

	/// <summary>
	/// 锤子命中（打僵尸；原版 `Challenge::WhackAZombieMouseDown()`）：
	/// 有头盔先吃 900（路障 370 / 铁桶 1100 都一下打掉，溢出不再伤本体），没有头盔直接死。
	///
	/// 返回是否被打死；头盔碎了但还活着时由关卡脚本补金属 / 塑料命中音效。
	/// </summary>
	public bool take_hammer_hit()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2153");
	}

	/// <summary>
	/// 锤子判定用的框：就是 `GetZombieRect()`（出土期间 `mBodyY` 已经把框压到地下）
	/// </summary>
	public Rect2 get_hit_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2167");
	}

	/// <summary>
	/// 锤僵尸里按波次改走路速度（原版 `mVelX = RandRangeFloat(0.5, maxSpeed)`；
	/// 动画帧率与位移共用 `walk.speed`，改完立刻重算）
	/// </summary>
	public void set_walk_speed(float value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2173");
	}

	public bool is_chilled()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2183");
	}

	/// <summary>
	/// 冰冻减速倍率（走路 / 啃食间隔都乘它）；冰封 = 0（完全不动）
	/// </summary>
	public float get_chill_speed_factor()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2188");
	}

	/// <summary>
	/// 当前行走速度（px/s，已乘冰冻 / 黄油 / 定身）；投手算提前量用
	///
	/// 用 `mVelX` 本体（`walk.speed`，px/tick）乘 100，不用动画轨推算的「平均速度」：
	/// 后者含 `0.47 × 帧数/(帧数-1)` 的摆动系数，拿来算落点会多提前一截。
	/// </summary>
	public float get_walk_speed_per_second()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2198");
	}

	/// <summary>
	/// 从父链上找战斗地图（和大蒜换行 / 屋顶斜面对齐用；组件不反向引用战斗管理器）
	/// </summary>
	// 待核对：返回类型拿不准，暂用 Variant
	public Variant find_battle_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2205");
	}

	#region 黄油

	/// <summary>
	/// 黄油定身（原版 `Zombie::ApplyButter()`）：4 秒不动、不啃、动画定格，头顶贴一块黄油。
	///
	/// 重复命中只续时长，不重播音效、不重新贴图；定身结束后恢复走路。
	/// </summary>
	public void apply_butter(float seconds = BUTTER_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2218");
	}

	public bool is_buttered()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2236");
	}

	/// <summary>
	/// 定身计时：到点摘黄油、放行走路
	/// </summary>
	public void _advance_butter(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2241");
	}

	/// <summary>
	/// 头顶黄油：优先挂到头轨（跟着低头 / 转头走），没有头轨就退回僵尸节点
	/// </summary>
	public void _show_butter(bool on)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2258");
	}

	#endregion

	#region 大蒜

	/// <summary>
	/// 咬到大蒜（原版 `Zombie::AnimateChewSound()` 的 `SEED_GARLIC` 分支）：
	///
	///   0.0 秒：停嘴、停走；
	///   0.7 秒：定格、播 `FOLEY_YUCK`（原版 `mYuckyFaceCounter == 70`）；
	///   1.7 秒：换到相邻一条能走的行道，恢复走路（原版 `SetRow()`）；
	///   2.7 秒：恶心状态清掉。
	/// </summary>
	public void start_garlic_yuck()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2292");
	}

	public bool is_yucky()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2304");
	}

	public void _advance_yuck(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2308");
	}

	/// <summary>
	/// 换到相邻一条「能走且地形同类」的行（原版 `RowCanHaveZombies()` + 水池同类判断）
	/// </summary>
	public void _switch_row_from_garlic()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2335");
	}

	#endregion

	/// <summary>
	/// 冰冻 / 冰封染色开关（原版 `DrawReanim()` 的 `mChilledCounter &gt; 0` 分支）
	///
	/// 只改画面，不参与计时；`_chill_left` / `_freeze_left` 是唯一状态。
	/// 被策反的僵尸恢复紫色，不被寒冷染色盖掉。
	/// </summary>
	public void _set_ice_tint(bool on)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2363");
	}

	/// <summary>
	/// 碰撞用的僵尸矩形（原版 `mZombieRect`）：圆心 / 矩形判定都问这里，别在组件里各写一份
	///
	/// 照 `Zombie::GetZombieRect()` 的三处修正（本作只到前两处）：
	///   · `IsWalkingBackwards()`（魅惑 / 掉头走）时 `x = mWidth - x - w` 水平镜像；
	///   · 叠上 `mBodyY`（出土 / 腾空都是负海拔，框跟着画面一起走）；
	///   · 原版还有 `mClipHeight &gt; CLIP_HEIGHT_LIMIT` 时把 `mHeight` 减掉那一截（出土期间打不到）；
	///     本作出土**只裁画面**（`_apply_rise_clip()`），框仍按全长算 —— `effected_by_damage()` 已经
	///     把 `RISE` 归到「走 OFF_GROUND 才吃」，那一截漏判与否都不影响能不能被打。先不削。
	/// </summary>
	public Rect2 get_zombie_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2382");
	}

	#endregion

	#region 燃烧

	/// <summary>
	/// 原版 `Zombie::ApplyBurn()`：樱桃炸弹 / 火爆辣椒 / 火焰豌豆的「烧死」口径
	///
	/// 和普通扣血的差别（这是伤害语义，不是数值）：
	///   · 总血量（本体 + 头盔 + 护盾）≥ 1800 → 只吃 1800 点（巨人剩 1200），不换尸体；
	///   · 其余**无视剩余血量直接烧死**，先掉头盔 / 护盾，再以炭黑尸体替换本体。
	/// 返回是否「烧死」——少血的死法只可能是 `take_damage()` 打死，不算烧死（成就计数用）。
	/// [param source] 伤害来源（放火的植物），会进 `entity.damage` payload。
	/// </summary>
	public bool apply_burn(Node source = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2405");
	}

	/// <summary>
	/// 原版 `AddReanimation(aCharredPosX, aCharredPosY, mRenderOrder, REANIM_ZOMBIE_CHARRED*)`
	///
	/// 用 R2GA 场景里内联的 `ALL_ANIMS`（眨眼 + 碎落整条时间轴）：单独导出的
	/// `Zombie_charred_crumble.tres` 是坏的（R2GA 把 43 帧压成了 1 帧），别再引它。
	/// </summary>
	public void _spawn_charred()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2435");
	}

	/// <summary>
	/// R2GA 场景的整条时间轴挂在 `AnimLib` 上（动画名 `ALL_ANIMS`）
	/// </summary>
	public static AnimationPlayer _find_all_anims_player(Node root)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2461");
	}

	/// <summary>
	/// 炭黑尸体播完（停在碎渣末帧）等一会儿再淡出，别留一地节点
	/// </summary>
	public static void _schedule_charred_fade(Node2D body, float delay)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2473");
	}

	public static void _fade_charred(Node2D body)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2480");
	}

	#endregion

	#region 数据转发

	/// <summary>
	/// 原版 `mZombieValue`（出怪价值）
	/// </summary>
	public int get_value()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2496");
	}

	/// <summary>
	/// 本体血量上限（不含头盔 / 护盾）
	/// </summary>
	public int get_body_health()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2501");
	}

	public bool is_boss()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2505");
	}

	public bool is_aquatic()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2509");
	}

	/// <summary>
	/// 这一只在不在水里（原版 `mInPool`）
	/// </summary>
	public bool is_in_pool()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2514");
	}

	/// <summary>
	/// 潜水僵尸在水里：走路播 `swim`（只露呼吸管），啃食先 `uptoeat` 再 `eat`
	/// </summary>
	public bool is_swimming()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2519");
	}

	/// <summary>
	/// 是不是潜在水里（原版 `EffectedByDamage()` 的 `submerged`）：
	/// 只有潜水僵尸在泳姿、没在啃（啃食要上浮）时才成立
	/// </summary>
	public bool is_submerged()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2525");
	}

	/// <summary>
	/// 潜水僵尸的泳姿开关（进出水那一段由 `ZombiePoolComponent` 切）
	/// </summary>
	public void set_swimming(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2530");
	}

	/// <summary>
	/// 进水（原版 `Zombie::CheckForPool()` 的 `mInPool = true` 分支）
	///
	/// 非水生僵尸换上鸭子救生圈 + 水面波纹（原版 `ReanimShowPrefix("zombie_duckytube")` /
	/// `SetupWaterTrack()`，本作按部件前缀显示）；影子按原版 `HasShadow()` 藏掉。
	/// [param with_sound] 潜水僵尸跳水那一下有自己的定时水花，不走这里
	/// </summary>
	public void enter_pool(bool with_sound = true)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2539");
	}

	/// <summary>
	/// 在水道行出生就套上鸭子圈（原版 `LoadPlainZombieReanim()` 的 pool row 分支）
	///
	/// 原版不等 `CheckForPool()`：僵尸一落在水道行，读动画时就把 `zombie_duckytube` 亮出来，
	/// 所以它从右侧走进来时已经套着救生圈；水波纹仍等真正入水再显示。
	/// </summary>
	public void show_pool_tube()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2559");
	}

	/// <summary>
	/// 从空中落进泳池（原版 `LandFlyer()` 的池子分支）：直接淹死，不套鸭子圈
	///
	/// 气球僵尸是唯一能「飞过水、在半空被打爆」的种：原版落地那一刻 `IsOnPool()` 就
	/// `mZombieHeight = HEIGHT_IN_TO_POOL` + 水花 + `DieNoLoot()`，不会变成水面行走的普僵。
	/// </summary>
	public void drown(float sink = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2571");
	}

	/// <summary>
	/// 出水（原版 `CheckForPool()` 的 `mInPool = false` 分支）：摘掉鸭子圈 / 波纹，换回走路
	/// </summary>
	public void exit_pool(bool with_sound = true)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2585");
	}

	/// <summary>
	/// 进出水那一拍的水花声：进水 `zombiesplash`、出水 `plant_water`（潜水跳水另有入水声）
	/// </summary>
	public void _play_pool_splash(string stream_path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2604");
	}

	/// <summary>
	/// 定点叫一只僵尸（舞王召唤伴舞）：由 `BattleManager` 注入的 `summon_service` 建，
	/// 这样召唤出来的伴舞也会进战斗管理器的存活表、参与清场判定
	/// </summary>
	public Zombie request_summon(StringName zombie_id, int lane, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2614");
	}

	public bool is_flying()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2622");
	}

	#region 我是僵尸

	/// <summary>
	/// 本行还活着、还没被吃的脑子；没有返回 null
	/// 被地刺扎到（原版 `Plant::CheckSpikeRock` 的载具分支）：目前只有冰车有「爆胎」反应
	/// </summary>
	public void notify_spike_hit()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2633");
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant get_brain_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2638");
	}

	/// <summary>
	/// 脑子判定线（原版 `IZombieGetBrainTarget()` 的 `aZombieRect.mX &lt;= 20`）
	///
	/// 撑杆跳起跳前用 `x + 50`；气球 / 跳跳再 +25；其余用当前攻击框左沿。
	/// </summary>
	public float get_brain_attack_left()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2647");
	}

	public bool is_brain_in_attack_range()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2656");
	}

	/// <summary>
	/// 我是僵尸的蹦极：目标格由玩家点的格子决定（不走随机选格）
	/// </summary>
	public void set_izombie_bungee_target(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2661");
	}

	/// <summary>
	/// 我是僵尸的气球：飞到这条 x 线自动爆（原版固定 50）
	/// </summary>
	public void configure_izombie_balloon(float pop_x)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2667");
	}

	#endregion

	#endregion

	#region 受伤 / 掉部件

	/// <summary>
	/// 本体血量是否低于临界值（满血的 1/3；状态由 `ZombieCriticalValueComponent` 维护）
	/// </summary>
	public bool is_below_critical()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2676");
	}

	/// <summary>
	/// 是否还有头（原版 `mHasHead`）：掉头后 false —— 不触发待命推车、不判进屋负、开始残血流失
	/// </summary>
	public bool has_head()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2681");
	}

	/// <summary>
	/// 掉战利品（原版 `DropLoot()`）：掉头那一帧 / 魅惑雪人当场 / 倒地，三条路只掉一次
	///
	/// [param reason] `head`（掉头提前掉）/ `mind_control`（雪人 4 钻）/ `death`（常规）
	/// </summary>
	public bool request_loot(StringName reason = default)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2688");
	}

	public bool has_dropped_loot()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2695");
	}

	/// <summary>
	/// 由真正生成战利品的一方（战斗界面）回写：之后掉头 / 倒地都不再重复掉
	/// </summary>
	public void mark_loot_dropped()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2700");
	}

	/// <summary>
	/// 这一发伤害能不能落到它身上（原版 `Zombie::EffectedByDamage()`）
	///
	/// 已对齐的判定：已死 / 正在倒地、魅惑（`ONLY_MINDCONTROLLED` 位）、撑杆腾空与墓碑升起（要求
	/// `OFF_GROUND` 位）、潜水僵尸跳水中（要求 `OFF_GROUND` 位）、潜水潜在水里（要求 `SUBMERGED` 位）、
	/// 气球飞行 / 炸开、矿工钻地 / 出土、小丑炸匣、场外（受击框左沿 &gt; `WIDE_BOARD_WIDTH` 不吃伤害）。
	/// 蹦极、冰车等还没移植的相位，等对应僵尸接进来再补。
	/// 位表见 `DamageRangeFlags`，调用方传数据表里的 `damage_flags`。
	/// </summary>
	public bool effected_by_damage(int damage_flags)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2711");
	}

	/// <summary>
	/// 爆炸前把部件全打飞（原版 `Zombie::DropAllParticles(true)`）：只补手臂与头
	///
	/// 盾 / 盔 / 杆 / 旗原版也在里面，但那些走各自的死亡流程（掉地演出），
	/// 已由 `die()` / `mow_down()` 负责；这里只处理还会留在身体上、炸完就被抹掉的部件。
	/// </summary>
	public void drop_all_particles(bool has_body = true)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2770");
	}

	/// <summary>
	/// 本体直伤（原版 `TakeDamage(..., 9)` = `DAMAGE_BYPASSES_SHIELD | DAMAGE_DOESNT_CAUSE_FLASH`）
	///
	/// 残血流失 / 无头僵尸撞线走这条：不经护盾 / 头盔、不闪白；打完仍按 `UpdateDamageStates()` 判掉部件。
	/// </summary>
	public int take_body_damage(int amount, StringName damage_type = default)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2784");
	}

	/// <summary>
	/// 受伤修饰（继承钩子）：护盾 → 头盔 → 本体，返回真正打到本体血量的量
	///
	/// 原版 `Zombie::TakeDamage()` 的扣除顺序；`BYPASSES_SHIELD` 直接打本体，
	/// `HITS_SHIELD_AND_BODY` 让护盾与本体各吃满额（铁网门 / 烧死的 18U），
	/// `ARMOR_ONLY` 让护甲吃完即止（保龄球打路障 / 铁桶，余量不落本体）。
	/// 气球在飞行段先吃 20 点飞行血，溢出才落到本体。
	/// 护甲把这一发吃干净（返回 0）时本体血量不动，也不会掉胳膊 / 掉头 —— 那在 `_on_damaged()` 里判。
	/// </summary>
	public override int _modify_damage(GodotDictionary damage)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2796");
	}

	/// <summary>
	/// 扣血后的宿主反应（继承钩子）：按实际吃伤害的层闪白、认领附加效果、本体掉血再判掉部件
	///
	/// 顺序照原版：`TakeDamage()` 里先亮受击层，`Projectile::DoImpact()` 之后才 `ApplyChill()`
	/// （首次冰冻的 `flash_all()` 要压在我们的受击闪白之后）。
	/// </summary>
	public override void _on_damaged(GodotDictionary damage)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2837");
	}

	/// <summary>
	/// 坚果保龄球命中（原版 `Plant::UpdateBowling()` 的 `FindTargetZombie` 分支）：
	///   · 铁网门（且坚果已在换行途中）→ 1800（直接穿门打本体，门和本体一起扣）；
	///   · 其他护盾（报纸 / 梯子，或直着滚撞到的门）→ 只扣护盾 400（`ARMOR_ONLY`，余量不落本体）；
	///   · 有头盔 → 只扣头盔 900（铁桶 1100 要撞两下才掉，第三次才死）；
	///   · 都没有 → 本体 1800。
	/// 全部走 `take_damage()` 这一条管线：受击闪白 / 模组事件 / 伤害数字都照常，
	/// 不需要在这里补表现回调。
	/// [param source] 伤害来源（滚过来的坚果），会进 `entity.damage` payload。
	/// [param bounced] 这颗坚果是不是已经在换行途中（原版 `mState != STATE_NOTREADY`）：
	///   铁网门只有在**换行之后**才吃 1800（直着滚的第一次撞门仍按「只扣护盾 400」算）。
	/// </summary>
	public void take_bowling_hit(Node source = null, bool bounced = false)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2864");
	}

	/// <summary>
	/// 巨型坚果碾过（原版 `Plant::UpdateBowling()` 的 `SEED_GIANT_WALLNUT` 分支）：
	/// 不吃「保龄球只扣一截护甲」那套规矩，就是 1800 一次性砸下来，
	/// 护盾 → 头盔 → 本体依次吃满（1800 够穿掉铁网门 1100 + 本体 270）
	/// </summary>
	public void take_bowling_crush(Node source = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2884");
	}

	/// <summary>
	/// 按实际吃伤害的那一层点亮受击反馈（护甲吃干净时本体不亮）
	/// </summary>
	public void _play_hit_flash(bool shield_hit, bool helmet_hit, bool body_hit)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2889");
	}

	/// <summary>
	/// 护盾先挨打（铁网门 1100）：破损分档换贴图，归零藏盾和门手臂、露出普通手臂
	/// </summary>
	public int _take_shield_damage(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2901");
	}

	/// <summary>
	/// 头盔挨打（路障 370 / 铁桶 1100）：破损分档换贴图，归零藏头盔、把头发放出来
	/// </summary>
	public int _take_helm_damage(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2919");
	}

	/// <summary>
	/// 原版 `GetHelmDamageIndex()` / `GetShieldDamageIndex()`：血量 &lt; 1/3 → 2、&lt; 2/3 → 1
	/// </summary>
	public int _damage_index(int current, int maximum)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2937");
	}

	/// <summary>
	/// 头盔掉落（原版 `DropHelm()`）：藏 `Anim_cone` / `Anim_bucket`，露出 `Anim_hair`，喷掉落粒子
	/// </summary>
	public void _drop_helm(int damage_index)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2948");
	}

	/// <summary>
	/// 护盾掉落（原版 `DetachShield()` + `DropShield()`）：按盾种恢复手臂、喷掉落粒子
	/// </summary>
	public void _drop_shield(int damage_index)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:2971");
	}

	/// <summary>
	/// 破损贴图覆盖：走 `AssetRegistry`，每帧由 `ZombieAnimator` 按回 track
	/// </summary>
	public void _apply_gear_texture(StringName track, string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3000");
	}

	public int get_helmet_health()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3008");
	}

	public int get_shield_health()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3012");
	}

	public void _update_damage_states()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3016");
	}

	/// <summary>
	/// 原版 `DropArm()`：门 / 报纸僵尸永远不许掉胳膊（盾型一直留着，哪怕盾已经掉了）
	/// </summary>
	public bool can_drop_arm()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3029");
	}

	/// <summary>
	/// 原版整数除法口径：`mBodyHealth &lt; mBodyMaxHealth * 分子 / 分母`
	/// （`270 * 2 / 3 = 180` 时 180 不掉、179 才掉，与 `ratio &lt; 2/3` 差一血的部分对齐）
	/// </summary>
	public bool is_body_below(int numerator, int denominator)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3039");
	}

	/// <summary>
	/// 掉胳膊：藏**下臂 + 手**、大臂留着换断口贴图（原版 `SetupReanimForLostArm()`），
	/// 同时喷手臂粒子 + `limbs_pop`（原版同函数尾部 + `DropArm()` 的 `FOLEY_LIMBS_POP`）
	/// </summary>
	public void _drop_arm()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3049");
	}

	/// <summary>
	/// 本类型的掉胳膊部件表：原版 `SetupReanimForLostArm()` 的 switch；
	/// 目前只接共用 `Zombie.reanim` 的 default 分支与撑杆跳，其余特殊种等各自行为移植
	/// </summary>
	public GodotDictionary _lost_arm_parts()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3068");
	}

	/// <summary>
	/// 掉头：藏 `anim_head` / `anim_hair` / `anim_tongue`（原版 `SetupReanimForLostHead()`），
	/// 同时喷头部粒子 + `limbs_pop`（原版 `DropHead()` 末尾）
	///
	/// 原版 `DropHead()` 里还有三件：`StopZombieSound()`（停掉嘴里那声低吼）、
	/// `DropLoot()`（战利品当场掉，不等倒地）、换红眼「带伤口」的头贴图。
	/// </summary>
	public void _drop_head()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3085");
	}

	/// <summary>
	/// 给部件遮罩追加隐藏前缀（掉头 / 掉胳膊这类运行时变化；静态遮罩仍归 `ZombieDef`）
	/// </summary>
	public void _add_hidden_prefixes(Godot.Collections.Array<StringName> prefixes)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3100");
	}

	#endregion

	#region 进屋

	/// <summary>
	/// 走到棋盘边缘（原版 `CheckForBoardEdge()` → `Board::ZombiesWon()`）：信号只发一次
	///
	/// 停掉行走与啃食组件，剩下的交给宿主（`BattleManager` 订阅 `reached_house` 判负）。
	/// </summary>
	public void on_reached_house()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3112");
	}

	#endregion

	#region 收场

	/// <summary>
	/// 默认收场：按原版 `PlayDeathAnim()` 切 `death`（24~30 fps、混 0.2 秒），播完停在末帧，
	/// 再按 `UpdateDeath()` 让尸体停 0.9 秒、最后 0.1 秒淡出才移除
	/// </summary>
	public override void _play_default_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3129");
	}

	/// <summary>
	/// 倒地三选一（原版 `Zombie::PlayDeathAnim()` 的 `aDeathAnimHit`）：
	/// 先判超长倒地（命中 99 且门槛全过），再 `&gt; 50` 换 `death2`，否则普通 `death`。
	/// 这两段不是每种僵尸都有（冰车 / 投石车 / 蹦极本来就没有 death），状态没登记就退回 `die`。
	/// </summary>
	public StringName _pick_death_state()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3178");
	}

	/// <summary>
	/// 原版 `aCanDoSuperLongDeath = HasFinishedAdventure() || mBoard-&gt;mLevel &gt; 5`，
	/// 另要 `mChilledCounter == 0` 且 `CountZombiesOnScreen() &lt;= 5`。
	/// 本作僵尸拿不到棋盘级 `mLevel`，用个人档关卡近似（二周目恒真）——差异见 `模块/僵尸.md` §6。
	/// </summary>
	public bool _can_play_superlong_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3190");
	}

	/// <summary>
	/// 原版 `Board::CountZombiesOnScreen()`：有头、没死 / 没在倒地、没被魅惑的场上僵尸
	/// </summary>
	public int _count_zombies_on_screen()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3204");
	}

	/// <summary>
	/// 从切倒地到实体消失的秒数：倒地动画本身 + 尸体停留淡出 + 余量（兜底计时用）
	/// </summary>
	public float _death_sequence_seconds(float speed)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3219");
	}

	/// <summary>
	/// 尸体停留 + 淡出的总时长：陆地 0.9 秒停留 + 0.1 秒淡出；
	/// 水里原版 `mZombieFade = 10`，整只 0.1 秒就化掉，只剩一圈水花
	/// </summary>
	public float _death_fade_seconds()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3228");
	}

	/// <summary>
	/// 状态机报「一次性状态播完」：倒地收场；潜水僵尸上浮播完接啃食
	/// </summary>
	public void _on_animation_state_finished(StringName finished_state)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3233");
	}

	/// <summary>
	/// 原版 `UpdateDeath()` 的 `mZombieFade = 100`：尸体按倒地末帧停住，最后一小段才淡出
	/// </summary>
	public void _start_death_fade()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3242");
	}

	/// <summary>
	/// 每帧递减尸体停留计数：1 秒 → 0，计数到 0 才 `DieNoLoot()`（= `_dispose()`）
	/// </summary>
	public void _advance_death_fade(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3251");
	}

	/// <summary>
	/// 原版 `DrawReanim()`：`alpha = ClampInt(255 * mZombieFade / 10, 0, 255)`
	/// → 前 0.9 秒整只不透明，最后 0.1 秒线性淡到 0
	/// </summary>
	public void _apply_death_fade()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3262");
	}

	/// <summary>
	/// 灰烬：本体与影子整只隐藏，换成炭黑尸体，然后立刻移除（原版 `ApplyBurn()` 的换尸体分支）
	///
	/// 掉盔甲 / 清冰冻 / 置 `_burned` 在 `apply_burn()` 里（那是烧的结算）；
	/// 这里只管「画面怎么收」，别的来源也可以直接 `die(DeathMethods.ASH)`。
	/// </summary>
	public override void _play_ash_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3273");
	}

	/// <summary>
	/// 碾压：推车那条路（`mow_down()`）先演完翻滚，末尾才 `die(CRUSH)`，到这里只剩收场；
	/// 直接 `die(DeathMethods.CRUSH)` 时补一段翻滚再消失（原版 `Squish()` 的载具碾过）
	/// </summary>
	public override void _play_crush_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3293");
	}

	public override string _log_tag()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie.gd:3300");
	}

	#endregion
}
