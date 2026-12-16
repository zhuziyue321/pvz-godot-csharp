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
///
/// P0-2 起按能力接口拆依赖（`docs/架构/重构路线.md`）：通用三项（位姿 `IEntityPose` /
/// 动画 `IEntityAnim` / 战斗 `IEntityCombat`）由 `Entity` 实现，本类只补僵尸特有的
/// `IZombieBattle`；泳池那一块给 `ZombiePoolComponent` 单独收成 `IZombiePoolHost`；冻 / 减速的门槛由各组件实现 `IZombieChillGate` 自答。
/// </summary>
public partial class Zombie : Entity, IZombieBattle, IZombiePoolHost, IZombieBobsledHost, IZombieZamboniHost, IZombieDolphinHost, IZombieGargantuarHost, IZombieBossHost, IZombieClimbHost, IZombieImpHost, IZombieLadderHost, IZombieNewspaperHost, IZombieJackboxHost, IZombieVaultHost, IZombieCatapultHost, IZombiePogoHost, IZombieBackupDancerHost, IZombieDancerHost, IZombieBackupDancerMember, IZombieDiggerHost, IZombieBalloonHost, IZombieBungeeHost, IZombieZombotanyHost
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
	internal const float DEATH_ANIM_RATE_MIN = 24.0f;

	internal const float DEATH_ANIM_RATE_MAX = 30.0f;

	/// <summary>
	/// 原版换动作的 `theBlendTime = 20`：`Reanimation::Update()` 每个逻辑 tick（100 tick/s）
	/// 把 `mBlendCounter` 减 1，所以 20 = **0.2 秒**（不是 20 个动画帧）
	///
	/// `PlayDeathAnim()` / `StartEating()` / `StopEating()` → `StartWalkAnim(20)` / 撑杆跳起跳
	/// 各级换动作都用这个值。不混的话，循环动画走到一半直接切到另一段第 0 帧，
	/// 手 / 脚 / 头会在一帧内平移十几像素（啃食、倒地起手最明显）。
	/// </summary>
	internal const float TRANSITION_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// 原版 `Zombie::UpdateDeath()`：倒地动画播完 `mZombieFade = 100`（tick）后 `DieNoLoot()`；按秒存
	/// </summary>
	internal const float DEATH_FADE_SECONDS = 1.0f;

	/// <summary>
	/// 原版 `DrawReanim()` 的 `alpha = 255 * mZombieFade / 10`：只有最后 10 tick（0.1 秒）在淡出
	/// </summary>
	internal const float DEATH_FADE_ALPHA_SECONDS = 0.1f;

	/// <summary>
	/// 动画信号兜底：倒地时长之外多留这么多秒，免得信号丢了留个不动的尸体
	/// </summary>
	internal const float DIE_FALLBACK_MARGIN = 0.5f;

	/// <summary>
	/// 原版 `LawnMoweredZombie.reanim` 的 8 帧（`mAnimRate = 8` → 每帧 0.125 秒）：
	/// 被碾后本体只做变换（翻滚 + 位移 + 缩扁），播完即 `DieWithLoot()`；
	/// 这里用同一组关键帧插值本体 transform，不额外换贴图。
	/// </summary>
	internal const float MOW_FRAME_SECONDS = (1.0f / 8.0f);

	internal static readonly Godot.Collections.Array<Vector2> MOW_OFFSETS = new Godot.Collections.Array<Vector2>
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

	internal static readonly Godot.Collections.Array<float> MOW_ROTATIONS = new Godot.Collections.Array<float> { 0.0f, 0.569f, 1.138f, 1.707f, 1.707f, 1.707f, 1.707f, 1.707f };

	internal static readonly Godot.Collections.Array<Vector2> MOW_SCALES = new Godot.Collections.Array<Vector2>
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
	internal const float LOGIC_TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// R2GA 转出来的动画按 reanim 的 12 fps 生成（`.tres` 的 `step = 1/12`）：
	/// 原版 `mAnimRate` 是「每秒动画帧数」，换算成播放倍率要除以它。
	/// </summary>
	internal const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 跳跳的 `anim_pogo` 播放倍率：原版 `PlayZombieReanim("anim_pogo", ..., 40.0f)` 的 40 fps
	/// </summary>
	internal const float POGO_ANIM_RATE = 40.0f / REANIM_FPS;

	/// <summary>
	/// 原版 `UpdateAnimSpeed()`：普通僵尸吃的时候 `ApplyAnimRate(36.0)`
	/// </summary>
	internal const float EAT_ANIM_RATE = 36.0f;

	/// <summary>
	/// 原版走路 `mAnimTicksPerFrame`：`mVelX &lt; 0.3` 时 12 tick/帧，否则 15
	/// </summary>
	internal const float WALK_TICKS_PER_FRAME_SLOW = 12.0f;

	internal const float WALK_TICKS_PER_FRAME_FAST = 15.0f;

	/// <summary>
	/// 原版 `Zombie::UpdateGroan()`：`mGroanCounter` 在 500~1500 tick（5~15 秒）里抽一次；
	/// 到期后 `Rand(zombieCount) == 0` 才真正叫，叫完重置（巨人换 `FOLEY_LOW_GROAN`）
	/// </summary>
	internal const float GROAN_SECONDS_MIN = 5.0f;

	internal const float GROAN_SECONDS_MAX = 15.0f;

	/// <summary>
	/// 原版 `ZombieInitialize()`：`if (!IsOnBoard() || mBoard->mLevel == 48) aPoleVariant = 0`
	/// （`mLevel` 0 起：48 = 5-9；本作 `adventure_level` 1 起，所以是 49）
	/// </summary>
	internal const int GARGANTUAR_NO_POLE_VARIANT_LEVEL = 49;

	internal const string GARGANTUAR_ZOMBIE_SIGN_TEXTURE = "res://pak/reanim/Zombie_gargantuar_zombie.png";

	internal const string GARGANTUAR_DUCKXING_TEXTURE = "res://pak/reanim/Zombie_gargantuar_duckxing.png";

	/// <summary>
	/// 原版坚果保龄球关：撑杆跳攻击框 `Rect(-229, 0, 270, 115)`（普通关是 `(-29,0,70,115)`）
	/// </summary>
	internal static readonly Rect2 BOWLING_VAULT_ATTACK_RECT = new Rect2(-229.0f, 0.0f, 270.0f, 115.0f);

	internal static readonly Godot.Collections.Array<string> GROAN_SOUNDS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/groan.ogg",
		"res://pak/sounds/groan2.ogg",
		"res://pak/sounds/groan3.ogg",
		"res://pak/sounds/groan4.ogg",
		"res://pak/sounds/groan5.ogg",
		"res://pak/sounds/groan6.ogg",
	};

	internal static readonly Godot.Collections.Array<string> LOW_GROAN_SOUNDS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/lowgroan.ogg",
		"res://pak/sounds/lowgroan2.ogg",
	};

	/// <summary>
	/// 普通减速：原版 `Zombie::ApplyChill(false)` 把 `mChilledCounter` 顶到 1000 tick = 10 秒
	/// </summary>
	internal const float CHILL_SECONDS = 10.0f;

	/// <summary>
	/// 冰陷阱（冰川菇 / 冰面）附带的长减速：原版 `ApplyChill(true)` 顶的是 **2000 tick = 20 秒**
	/// （比冰封本身长，化冻后还会再慢一段时间）
	/// </summary>
	internal const float ICE_TRAP_CHILL_SECONDS = 20.0f;

	/// <summary>
	/// 僵王残血闪灰的血量门槛（原版 `BOSS_FLASH_HEALTH_FRACTION`：`&lt; 总量 / 10` 才闪）
	/// </summary>
	internal const int BOSS_FLASH_HEALTH_FRACTION = 10;

	/// <summary>
	/// 闪灰一轮的时长（原版 40 tick）
	/// </summary>
	internal const float BOSS_FLASH_PERIOD = (40.0f / 60.0f);

	/// <summary>
	/// 原版 `DrawReanim()` 的冰冻染色：整张图先按 `Color(75, 75, 255)` 用普通混合画一遍，
	/// 再以同一颜色 additive 画一遍；对不透明像素等价于「源色 × 2 × (75,75,255)/255」，
	/// 所以这里给整只一个超亮 modulate（R/G 0.588、B 2.0）一次画出来（与 Dream 同口径）。
	/// 差别只在半透明边缘：原版两遍叠加，这里一遍乘法，冰晶 / 掉落防具的边缘会略淡。
	/// </summary>
	internal static readonly Color ICE_TINT = new Color(0.5882353f, 0.5882353f, 2.0f);

	/// <summary>
	/// 原版 `ApplyChill()` 首次命中播 `FoleyType::FOLEY_FROZEN`
	/// </summary>
	internal const string FROZEN_FOLEY = "res://pak/sounds/frozen.ogg";

	/// <summary>
	/// 进水那一拍的水花声（原版 `PoolSplash(true)` 的 `FoleyType::FOLEY_ZOMBIESPLASH`）
	/// </summary>
	internal const string POOL_SPLASH_SOUND = "res://pak/sounds/zombiesplash.ogg";

	/// <summary>
	/// 潜水僵尸跳水入水声（原版 `UpdateZombieSnorkel()` 的 `FOLEY_ZOMBIE_ENTERING_WATER`）
	/// </summary>
	internal const string WATER_ENTER_SOUND = "res://pak/sounds/zombie_entering_water.ogg";

	/// <summary>
	/// 出水那一拍（原版 `PoolSplash(false)` 的 `FoleyType::FOLEY_PLANT_WATER`）
	/// </summary>
	internal const string WATER_EXIT_SOUND = "res://pak/sounds/plant_water.ogg";

	/// <summary>
	/// 原版 `Zombie::DragUnder()`：`mZombieHeight = HEIGHT_DRAGGED_UNDER`，绘制时整体往下沉
	/// </summary>
	internal const float DRAG_UNDER_SINK = 22.0f;

	/// <summary>
	/// 原版 `Zombie::GetZombieRect()` 的默认框（相对僵尸原点；其余僵尸类型共用这一份）
	/// </summary>
	internal static readonly Rect2 ZOMBIE_RECT = new Rect2(36.0f, 0.0f, 42.0f, 115.0f);

	/// <summary>
	/// 潜水僵尸泳姿的啃食框（原版 `PHASE_SNORKEL_WALKING_IN_POOL` 的 `Rect(-5, 0, 55, 115)`）
	/// </summary>
	internal static readonly Rect2 SNORKEL_POOL_ATTACK_RECT = new Rect2(-5.0f, 0.0f, 55.0f, 115.0f);

	/// <summary>
	/// 腾空时的攻击框（原版 `GetZombieAttackRect()`：`PHASE_POLEVAULTER_IN_VAULT` /
	/// `PHASE_DOLPHIN_JUMPING` 统一给 `(-40, 0, 100, 115)`，盖住起跳前后的整段轨迹）
	/// </summary>
	internal static readonly Rect2 AIRBORNE_ATTACK_RECT = new Rect2(-40.0f, 0.0f, 100.0f, 115.0f);

	/// <summary>
	/// 原版 `mWidth`：走回头（`IsWalkingBackwards()`）时受击框按 `mWidth - x - w` 水平镜像
	/// </summary>
	internal const float ZOMBIE_BODY_WIDTH = 120.0f;

	/// <summary>
	/// 巨人（含红眼）的 `mWidth`：`ZombieInitialize()` 的巨人分支改成 180，镜像中线跟着右移
	/// </summary>
	internal const float GARGANTUAR_BODY_WIDTH = 180.0f;

	/// <summary>
	/// 棋盘宽（原版 `WIDE_BOARD_WIDTH` = 800）：场外僵尸不吃伤害
	/// </summary>
	internal const float BOARD_WIDTH = 800.0f;

	/// <summary>
	/// 掉胳膊：原版 `SetupReanimForLostArm()` 按类型分支 —— 只藏**下臂和手**，
	/// 大臂留着并把贴图换成断口（同函数 `SetImageOverride(..., IMAGE_REANIM_ZOMBIE_*_UPPER2)`）。
	/// 表字段：`hidden` 要藏的前缀 / `upper` 留下的大臂 track / `upper_broken` 断口贴图 /
	/// `particle` 手臂粒子出生点 track（原版 `GetTrackPosition()`）。
	/// </summary>
	internal static readonly GodotDictionary LOST_ARM_DEFAULT = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_outerarm_lower", (Variant)"Zombie_outerarm_hand" } },
		{ (Variant)"upper", (Variant)"Zombie_outerarm_upper" },
		{ (Variant)"upper_broken", (Variant)"res://pak/reanim/Zombie_outerarm_upper2.png" },
		{ (Variant)"particle", (Variant)"Zombie_outerarm_lower" },
	};

	/// <summary>
	/// 撑杆跳僵尸的掉胳膊分支（节点名带 `polevaulter` 前缀）
	/// </summary>
	internal static readonly GodotDictionary LOST_ARM_POLE_VAULTER = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_polevaulter_outerarm_lower", (Variant)"Zombie_outerarm_hand" } },
		{ (Variant)"upper", (Variant)"Zombie_polevaulter_outerarm_upper" },
		{ (Variant)"upper_broken", (Variant)"res://pak/reanim/Zombie_polevaulter_outerarm_upper2.png" },
		{ (Variant)"particle", (Variant)"Zombie_polevaulter_outerarm_lower" },
	};

	/// <summary>
	/// 橄榄球（`Zombie_football_leftarm_*`；原版 `SetupReanimForLostArm()` 的 FOOTBALL 分支）
	/// </summary>
	internal static readonly GodotDictionary LOST_ARM_FOOTBALL = new GodotDictionary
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
	internal static readonly GodotDictionary LOST_ARM_DANCER = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_disco_outerarm_lower", (Variant)"Zombie_disco_outerhand_point" } },
		{ (Variant)"upper", (Variant)"" },
		{ (Variant)"upper_broken", (Variant)"" },
		{ (Variant)"particle", (Variant)"Zombie_disco_outerarm_lower" },
	};

	internal static readonly GodotDictionary LOST_ARM_BACKUP_DANCER = new GodotDictionary
	{
		{ (Variant)"hidden", (Variant)new GodotArray { (Variant)"Zombie_disco_outerarm_lower", (Variant)"Zombie_disco_outerhand" } },
		{ (Variant)"upper", (Variant)"" },
		{ (Variant)"upper_broken", (Variant)"" },
		{ (Variant)"particle", (Variant)"Zombie_disco_outerarm_lower" },
	};

	/// <summary>
	/// 掉头：原版 `SetupReanimForLostHead()` 的 `anim_head` / `anim_hair` / `anim_tongue`
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> LOST_HEAD_PREFIXES = new Godot.Collections.Array<StringName> { "Anim_head", "Anim_hair", "Anim_tongue" };

	/// <summary>
	/// 头盔 / 护盾部件：原版 `AttachHelmet()` / `AttachShield()` 的 track 名
	/// </summary>
	internal static readonly GodotDictionary GEAR_TRACKS = new GodotDictionary
	{
		{ (Variant)"cone", (Variant)"Anim_cone" },
		{ (Variant)"bucket", (Variant)"Anim_bucket" },
		{ (Variant)"door", (Variant)"Anim_screendoor" },
		{ (Variant)"football", (Variant)"Zombie_football_helmet" },
		{ (Variant)"newspaper", (Variant)"Zombie_paper_paper" },
		{ (Variant)"digger_hardhat", (Variant)"Zombie_digger_hardhat" },
	};

	/// <summary>
	/// 头盔 / 护盾种类 → 部件 track：先查本体表，再查模组通过
	/// `ZombieParticles.register_gear()` 登记的扩展件（如电视版垃圾桶）；都没有返回空。
	/// </summary>
	internal static StringName get_gear_track(StringName kind)
	{
		if (GEAR_TRACKS.ContainsKey(kind))
		{
			return GEAR_TRACKS[kind].AsStringName();
		}
		return ZombieParticles.get_gear_track(kind);
	}

	/// <summary>
	/// 读报僵尸的报纸破了：藏报纸 / 报纸手，放回被报纸挡住的左小臂（原版 `DetachShield()`）
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> NEWSPAPER_HIDDEN = new Godot.Collections.Array<StringName>
	{
		"Zombie_paper_paper",
		"Zombie_paper_hands",
		"Zombie_paper_hands2",
	};

	internal static readonly Godot.Collections.Array<StringName> NEWSPAPER_NORMAL_ARMS = new Godot.Collections.Array<StringName> { "Zombie_paper_leftarm_lower" };

	/// <summary>
	/// 铁网门 / 垃圾桶在持盾期被**强制显示**的部件（`ZombieDef.shown_prefixes` 的同一份）
	///
	/// 遮罩里 `shown` 压过 `hidden`，所以摘盾时必须把这三条**全部**撤掉；
	/// 只撤 `Anim_screendoor` 的话两条门手臂会一直亮着，再放回普通手臂就是「四只手」。
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> DOOR_SHOWN = new Godot.Collections.Array<StringName>
	{
		"Anim_screendoor",
		"Zombie_innerarm_screendoor",
		"Zombie_outerarm_screendoor",
	};

	/// <summary>
	/// 铁网门掉了要藏的门 / 门手臂（原版 `DetachShield()` → `ShowDoorArms(false)`）
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> DOOR_HIDDEN = new Godot.Collections.Array<StringName>
	{
		"Anim_screendoor",
		"Zombie_innerarm_screendoor",
		"Zombie_outerarm_screendoor",
		"Zombie_innerarm_screendoor_hand",
	};

	/// <summary>
	/// 门掉了要放出来的普通手臂（原版 `ShowDoorArms(false)`）
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> DOOR_NORMAL_ARMS = new Godot.Collections.Array<StringName>
	{
		"Zombie_outerarm_hand",
		"Zombie_outerarm_lower",
		"Zombie_outerarm_upper",
		"Anim_innerarm",
	};

	/// <summary>
	/// 撑杆跳落地后要藏掉的杆（原版 post-vault 不再画 `mHasObject`）
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> VAULT_POLE_TRACKS = new Godot.Collections.Array<StringName> { "Zombie_polevaulter_pole", "Zombie_polevaulter_pole2" };

	/// <summary>
	/// 梯子架出去 / 梯盾被打碎后要藏掉的扛梯部件（节点名见 `Zombie_ladder.tscn`）
	///
	/// `Zombie_ladder_1` 是整把梯子的合成贴图（`_2`~`_5` 只是同一条 track 的换图）；
	/// 锤子单独一根。藏前缀不会碰到 `Zombie_ladder_body` / `Zombie_ladder_outerarm_upper`。
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> LADDER_VISUAL_PREFIXES = new Godot.Collections.Array<StringName>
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
	internal const string MAD_HEAD_TEXTURE = "res://pak/reanim/Zombie_paper_madhead.png";

	/// <summary>
	/// 撑杆跳起跳动画倍率（原版 `ApplyAnimRate(24.0)` → 24 / 12 fps）
	/// </summary>
	internal const float JUMP_ANIM_SPEED = 2.0f;

	/// <summary>
	/// 潜水僵尸上浮动画倍率（原版 `PlayZombieReanim("anim_uptoeat", ..., 24.0f)`）
	/// </summary>
	internal const float SURFACE_ANIM_SPEED = (24.0f / REANIM_FPS);

	/// <summary>
	/// 潜水僵尸泳姿动画帧率（原版 `PlayZombieReanim("anim_swim", ..., 12.0f)`）
	///
	/// 这条走 `mOriginalAnimRate`，`UpdateAnimSpeed()` 的 `PHASE_SNORKEL_WALKING_IN_POOL`
	/// 分支直接写回 12，不跟 `mVelX`、也不吃冰冻减速
	/// </summary>
	internal const float SWIM_ANIM_RATE = 12.0f;

	/// <summary>
	/// 从墓碑里爬出来的时长（原版 `mPhaseCounter = 150`，1.5 秒）
	/// </summary>
	internal const float RISE_SECONDS = 1.5f;

	/// <summary>
	/// 抬升占用的时长（原版 `TodAnimateCurve(50, 0, mPhaseCounter, -200, 0)`：
	/// 只有最后 50 tick 在动，前面 100 tick 一直埋在 -200）
	/// </summary>
	internal const float RISE_SPAN_SECONDS = 0.5f;

	/// <summary>
	/// 爬出时的起始下沉量（原版 `mAltitude` 从 -200 抬到 0）
	/// </summary>
	internal const float RISE_DEPTH = 200.0f;

	/// <summary>
	/// 从水里爬出来的下沉量（原版泳池分支 `mAltitude = -150`：只有 150 px，比陆地浅一半）
	/// </summary>
	internal const float RISE_POOL_DEPTH = 150.0f;

	/// <summary>
	/// 从水里爬出来的时长（原版泳池分支 `mPhaseCounter = 50`：0.5 秒，整段都在抬，没有前摇）
	/// </summary>
	internal const float RISE_POOL_SECONDS = 0.5f;

	/// <summary>
	/// 从水里爬出来后仍要沉住的量（原版泳池分支抬到 `mAltitude = -40`，和普通下水僵尸一样半沉）
	/// </summary>
	internal const float RISE_POOL_SINK = 40.0f;

	/// <summary>
	/// 出土裁剪线：落点下方多少像素是「地面」（原版 `DrawReanim()` 折出来的 `113`，reanim 里的脚底线）
	/// </summary>
	internal const float RISE_CLIP_BOTTOM = 113.0f;

	/// <summary>
	/// 出土后半段多藏几像素（原版 `min(mPhaseCounter, 40)`：脚最后才露出来）
	/// </summary>
	internal const float RISE_CLIP_EXTRA = 40.0f;

	/// <summary>
	/// 烧死的阈值（原版 `Zombie::ApplyBurn()`）：**总血量**（本体 + 头盔 + 护盾 + 飞行）
	/// ≥ 1800 的僵尸只吃 1800 点伤害，其余无视剩余血量直接烧死
	/// </summary>
	internal const int BURN_DAMAGE = 1800;

	/// <summary>
	/// 烧死后的炭黑尸体（原版 `Zombie::ApplyBurn()` 的 `REANIM_ZOMBIE_CHARRED*` 分支）；
	/// 每型换哪份场景 / 往哪偏，写在 `ZombieDef.charred_scene` / `charred_offset`
	/// </summary>
	internal const string CHARRED_SCENE = "res://assets/reanim/zombies/zombie_charred/Zombie_charred.scn";

	/// <summary>
	/// R2GA 场景里「整条 reanim 时间轴」的内联动画名（碎落 / 眨眼都在里面）
	/// </summary>
	internal static readonly StringName CHARRED_ANIMATION = "ALL_ANIMS";

	/// <summary>
	/// 炭黑尸体播完后的停留 / 淡出秒数：原版不主动淡出，这里避免残渣一直堆在草坪上
	/// </summary>
	internal const float CHARRED_HOLD_SECONDS = 1.2f;

	internal const float CHARRED_FADE_SECONDS = 0.5f;

	/// <summary>
	/// 原版 `ZOMBIE_MINDCONTROLLED_COLOR`（128,64,192）：被迷糊菇策反后的紫色
	///
	/// 原版 `DrawReanim()` 先按这个色 colorize 画一遍、再 additive 画一遍；
	/// 对不透明像素等价于「源色 × 2 × (128,64,192)/255」，这里给整只一个超亮 modulate：
	/// R 1.004 / G 0.502 / B 1.506（与冰冻染色同一套折法，见 `ICE_TINT`）。
	/// 差别只在半透明边缘：原版两遍叠加，这里一遍乘法，会略淡。
	/// </summary>
	internal static readonly Color MIND_CONTROL_TINT = new Color(1.0039216f, 0.5019608f, 1.5058824f);

	/// <summary>
	/// 被策反那一拍的人声（原版 `SOUND_MINDCONTROLLED`）
	/// </summary>
	internal const string MIND_CONTROL_SOUND = "res://pak/sounds/mindcontrolled.ogg";

	/// <summary>
	/// 被策反后的走速（原版 `StartMindControlled()` 的 `mVelX = 0.17`）
	/// </summary>
	internal const float MIND_CONTROL_SPEED = 0.17f;

	/// <summary>
	/// 被策反后走路动画的帧间隔（原版 `mAnimTicksPerFrame = 18`，本次按 ~5.5 fps 走）：
	/// 只有 reanim 没有 ground 轨道时才拿它推帧率
	/// </summary>
	internal const float MIND_CONTROL_ANIM_TICKS = 18.0f;

	/// <summary>
	/// 策反僵尸走出棋盘右沿的余量（原版 `CheckForBoardEdge()`：`mPosX &gt; BOARD_WIDTH + 40`）
	/// </summary>
	internal const float MIND_CONTROL_EXIT_X = IZombieBattle.MIND_CONTROL_EXIT_X;

	/// <summary>
	/// 被吹走的速度（原版每 tick +10 px）与出界线（`mX &gt; 850`）
	/// </summary>
	internal const float BLOWN_SPEED = 1000.0f;

	internal const float BLOWN_EXIT_X = 850.0f;

	/// <summary>
	/// 黄油定身时长（原版 `ApplyButter()` → `mButteredCounter = 400`）
	/// </summary>
	internal const float BUTTER_SECONDS = 4.0f;

	/// <summary>
	/// 黄油贴在头上的图（原版 `IMAGE_REANIM_CORNPULT_BUTTER_SPLAT`）
	/// </summary>
	internal const string BUTTER_TEXTURE = "res://pak/reanim/Cornpult_butter_splat.png";

	/// <summary>
	/// 黄油落头那一下（原版 `FOLEY_BUTTER`）
	/// </summary>
	internal const string BUTTER_FOLEY = "res://pak/sounds/butter.ogg";

	/// <summary>
	/// 大蒜的「恶心」三拍：0.7 秒停下 / 1.7 秒换行 / 2.7 秒清掉（原版 70 / 170 / 270 tick）
	/// </summary>
	internal const float GARLIC_STOP_SECONDS = 0.7f;

	internal const float GARLIC_SWITCH_SECONDS = 1.7f;

	internal const float GARLIC_TOTAL_SECONDS = 2.7f;

	/// <summary>
	/// 大蒜恶心音效（原版 `FOLEY_YUCK`：两个 `yuck` 样本 + 一个 `yuck2`）
	/// </summary>
	internal static readonly Godot.Collections.Array<string> YUCK_FOLEY = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/yuck.ogg",
		"res://pak/sounds/yuck.ogg",
		"res://pak/sounds/yuck2.ogg",
	};

	/// <summary>
	/// 原版 `UpdateYuckyFace()` 的响度门槛：`CountZombiesOnScreen() &lt;= 5` 必响、
	/// `&lt;= 10` 一半概率响，再多不响（免得一片僵尸同时作呕）
	/// </summary>
	internal const int YUCK_FOLEY_MAX_ZOMBIES = 5;

	internal const int YUCK_FOLEY_HALF_ZOMBIES = 10;

	/// <summary>
	/// 恶心脸贴图（原版 `IMAGE_REANIM_ZOMBIE_HEAD_GROSSOUT`）与它顶掉的那条头轨
	/// </summary>
	internal const string YUCKY_FACE_TEXTURE = "res://pak/reanim/Zombie_head_grossout.png";

	internal static readonly StringName YUCKY_FACE_TRACK = "Anim_head1";

	/// <summary>
	/// 恶心脸自带后脑 / 下颚 / 舌头，原版用 `AssignRenderGroupToTrack(..., RENDER_GROUP_HIDDEN)` 盖掉
	/// </summary>
	internal static readonly Godot.Collections.Array<StringName> YUCKY_FACE_HIDDEN_TRACKS =
		new Godot.Collections.Array<StringName> { "Anim_head2", "Anim_head_jaw", "Anim_tongue" };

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
	internal static readonly StringName ANIM_WALK = "walk";

	internal static readonly StringName ANIM_EAT = "eat";

	internal static readonly StringName ANIM_VAULT = "vault";

	internal static readonly StringName ANIM_DIE = "die";

	/// <summary>
	/// 原版 `PlayDeathAnim()` 的另两支倒地：`death2`（命中 51~99 且有大段动画）、
	/// `superlongdeath`（命中 99、已通关过冒险或关卡 &gt; 5、没被冻、场上活僵尸 ≤ 5）
	/// </summary>
	internal static readonly StringName ANIM_DIE_2 = "die2";

	internal static readonly StringName ANIM_DIE_LONG = "die_long";

	/// <summary>
	/// 超长倒地的固定帧率（原版 `aDeathAnimRate = 14.0f`）
	/// </summary>
	internal const float SUPERLONG_DEATH_RATE = 14.0f;

	/// <summary>
	/// 「场上活僵尸 ≤ 5」的门槛（原版 `CountZombiesOnScreen() &lt;= 5`）
	/// </summary>
	internal const int SUPERLONG_DEATH_MAX_ZOMBIES = 5;

	/// <summary>
	/// 读报：看傻（once-and-hold）与暴走后的两套动作
	/// </summary>
	internal static readonly StringName ANIM_GASP = "gasp";

	/// <summary>
	/// 潜水僵尸上浮啃食（`uptoeat` 播完接 `eat`，见 `play_eat()`）
	/// </summary>
	internal static readonly StringName ANIM_SURFACE = "surface";

	/// <summary>
	/// 潜水僵尸吃完沉回水里（原版 `PHASE_SNORKEL_DOWN_FROM_EAT`：`anim_uptoeat` 倒放，rate -24）
	/// </summary>
	internal static readonly StringName ANIM_SINK = "surface_down";

	/// <summary>
	/// 潜水僵尸跳水（`jumpinpool`，播一次停住；跳完由 `ZombiePoolComponent` 接泳姿）
	/// </summary>
	internal static readonly StringName ANIM_JUMP_IN = "jumpinpool";

	/// <summary>
	/// 海豚骑士：骑在海豚上（`ride` 循环）、海豚跃过一株（`dolphinjump` 播一次停住）
	/// </summary>
	internal static readonly StringName ANIM_RIDE = "ride";

	internal static readonly StringName ANIM_DOLPHIN_JUMP = "dolphinjump";

	/// <summary>
	/// 在水里淹死：普通系播 `waterdeath`（只往下沉，不做倒地那一套）
	/// </summary>
	internal static readonly StringName ANIM_DIE_WATER = "die_water";

	/// <summary>
	/// 舞王 / 伴舞：太空步入场、指天定格、举手循环
	/// </summary>
	internal static readonly StringName ANIM_MOONWALK = "moonwalk";

	internal static readonly StringName ANIM_POINT = "point";

	internal static readonly StringName ANIM_ARMRAISE = "armraise";

	/// <summary>
	/// 迷雾世界：小丑爆炸 / 气球炸开（`pop`）、矿工挖掘 / 钻出 / 落地 / 眩晕、跳跳高跷
	/// </summary>
	internal static readonly StringName ANIM_POP = "pop";

	internal static readonly StringName ANIM_DIG = "dig";

	internal static readonly StringName ANIM_DRILL = "drill";

	internal static readonly StringName ANIM_LANDING = "landing";

	internal static readonly StringName ANIM_DIZZY = "dizzy";

	internal static readonly StringName ANIM_POGO = "pogo";

	/// <summary>
	/// 蹦极：空降 / 落地待机 / 抓植物 / 升空（原版 `anim_drop` / `anim_idle` /
	/// `anim_grab` / `anim_raise`；没有 walk / idle / death，进场先播 `drop`）
	/// </summary>
	internal static readonly StringName ANIM_BUNGEE_DROP = "bungee_drop";

	internal static readonly StringName ANIM_BUNGEE_IDLE = "bungee_idle";

	internal static readonly StringName ANIM_BUNGEE_GRAB = "bungee_grab";

	internal static readonly StringName ANIM_BUNGEE_RAISE = "bungee_raise";

	/// <summary>
	/// 梯子僵尸架梯（原版 `anim_placeladder`，24fps、播一次停住）
	/// </summary>
	internal static readonly StringName ANIM_LADDER_PLACE = "ladder_place";

	/// <summary>
	/// 投石车：发射（shoot 播一次停住，24fps）与装填待机（idle 循环，12fps）
	/// </summary>
	internal static readonly StringName ANIM_CATAPULT_SHOOT = "catapult_shoot";

	internal static readonly StringName ANIM_CATAPULT_IDLE = "catapult_idle";

	/// <summary>
	/// 冰车爆胎：`wheelie1`（12fps）/ `wheelie2`（10fps），都是播一次停住
	/// （原版 `ZamboniDeath()` 的 `PlayZombieReanim("anim_wheelie1/2", REANIM_PLAY_ONCE_AND_HOLD, 10, …)`）
	/// </summary>
	internal static readonly StringName ANIM_ZAMBONI_WHEELIE1 = "zamboni_wheelie1";

	internal static readonly StringName ANIM_ZAMBONI_WHEELIE2 = "zamboni_wheelie2";

	/// <summary>
	/// 投石车爆胎：`bounce` 播一次停住，12fps（原版 `CatapultDeath()` 的 `PlayZombieReanim("anim_bounce", …, 12.0f)`）
	/// </summary>
	internal static readonly StringName ANIM_CATAPULT_BOUNCE = "catapult_bounce";

	/// <summary>
	/// 巨人 / 红眼：砸击（smash 播一次停住，16fps）与投掷（throw 播一次停住，24fps）
	/// </summary>
	internal static readonly StringName ANIM_GARG_SMASH = "garg_smash";

	internal static readonly StringName ANIM_GARG_THROW = "garg_throw";

	/// <summary>
	/// 小鬼：被扔出（thrown 播一次停住，18fps）与落地（land 播一次停住，24fps）
	/// </summary>
	internal static readonly StringName ANIM_IMP_THROWN = "imp_thrown";

	internal static readonly StringName ANIM_IMP_LAND = "imp_land";

	/// <summary>
	/// 本只在注册表里的定义（`setup()` 成功后才有）
	/// </summary>
	internal ZombieDef definition = null;

	/// <summary>
	/// 这只出自第几波（原版 `mFromWave`；1 起，0 = 非波次生成 / 未知）
	///
	/// 原版拿它算「本波还剩多少血」（`Board::TotalZombiesHealthInWave()`），
	/// 波次提前发波的判据读这个数（见 `BattleFlow._apply_wave_skip()`）。
	/// </summary>
	internal int from_wave = 0;

	/// <summary>
	/// 原版 `mVariant`：20% 的僵尸吐舌头（`anim_tongue`）；初始化分支里写 `mVariant = false`
	/// 的类型不会有（见 `ZombieDef.can_be_variant()`）
	/// </summary>
	internal bool variant = false;

	/// <summary>
	/// 本场冒险关序号（原版 `mBoard->mLevel`）：巨人电线杆换牌的 48 关特例读它。
	/// 现问现答（`level_def`），不再由管理器抄一份进来；非冒险关是 0。
	/// </summary>
	internal int adventure_level => level_def != null ? level_def.adventure_level : 0;

	/// <summary>
	/// 雪橇车散架 / 下车时跟着下来的队员数（原版 `NUM_BOBSLED_FOLLOWERS = 3`）；
	/// 由 `BattleManager.spawn_zombie()` 按当前关卡写，0 = 只散架不下人（3-6~3-9 的现状）
	/// </summary>
	public int bobsled_rider_count { get; set; } = 0;

	/// <summary>
	/// 整只不画（原版 `Zombie::Draw()` 的隐形战争分支）：本体与影子都不画，碰撞 / 索敌 / 血量照旧。
	///
	/// 由 `BattleManager._admit_zombie()` 按关卡 `BattleLevel.zombies_invisible` 写，入树时生效。
	/// 矿工入地那种「临时藏一下」仍走 `set_animator_hidden()`，与此无关。
	/// </summary>
	internal bool body_hidden = false;

	/// <summary>
	/// 本关定义（只读引用，由 `BattleManager._admit_zombie()` 挂上）：
	/// 「是不是保龄球 / 砸罐子 / 我是僵尸」这些口径直接问它，别再把布尔抄到僵尸身上
	/// </summary>
	internal BattleLevel level_def = null;

	/// <summary>
	/// 本场是不是坚果保龄球（原版 `IsWallnutBowlingLevel()`）：撑杆跳的攻击框换 `(-229,0,270,115)`
	/// </summary>
	internal bool is_bowling_level => level_def != null && level_def.is_bowling;

	/// <summary>
	/// 本场是不是砸罐子（原版 `IsScaryPotterLevel()`）：小丑僵尸落地 10 tick 即炸
	/// </summary>
	public bool is_potter_level => level_def != null && level_def.is_pot_mode;

	/// <summary>
	/// 原版 `mIsAllergicToNuts`：普通僵尸 0.1%（`RandRangeInt(0,1000)==0`）「对坚果过敏」，
	/// 咬坚果第一口当场倒地（`mBodyHealth = 0; PlayDeathAnim(0)`），彩蛋
	/// </summary>
	public bool allergic_to_nuts { get; set; } = false;

	/// <summary>
	/// 当前行为状态
	/// </summary>
	internal State state = State.WALK;

	/// <summary>
	/// 行走组件（速度 / 进屋）
	/// </summary>
	internal ZombieWalkComponent walk = null;

	/// <summary>
	/// 啃食组件（找目标 / 咬 / 切动画）
	/// </summary>
	internal ZombieEatComponent eat = null;

	/// <summary>
	/// 撑杆跳组件（只有 `pvz:pole_vaulter` 会建）
	/// </summary>
	internal ZombieVaultComponent vault = null;

	/// <summary>
	/// 受击闪白 / 护甲回弹组件（三层计时器，状态只存组件里）
	/// </summary>
	internal ZombieHitFlashComponent hit_flash = null;

	/// <summary>
	/// 临界值组件（本体血量 &lt; 1/3 掉头后的残血流失；阈值 / 进入状态只存组件里）
	/// </summary>
	internal ZombieCriticalValueComponent critical = null;

	/// <summary>
	/// 读报僵尸的报纸行为（只有 `pvz:newspaper` 会建）
	/// </summary>
	internal ZombieNewspaperComponent newspaper = null;

	/// <summary>
	/// 舞王 / 伴舞的循环（按类型建各自的组件）
	/// </summary>
	internal ZombieDancerComponent dancer = null;

	internal ZombieBackupDancerComponent backup_dancer = null;

	/// <summary>
	/// 泳池进出（原版 `CheckForPool()`）：挂鸭子圈 / 潜水僵尸入水，只有水道行会动
	/// </summary>
	internal ZombiePoolComponent pool = null;

	/// <summary>
	/// 冰车：碾植物 + 铺冰道（原版 `UpdateZamboni()` / `CheckSquish(ATTACKTYPE_DRIVE_OVER)`）
	/// </summary>
	internal ZombieZamboniComponent zamboni = null;

	/// <summary>
	/// 雪橇车：只在冰道上滑，滑完起跳下车（原版 `UpdateZombieBobsled()`）
	/// </summary>
	internal ZombieBobsledComponent bobsled = null;

	/// <summary>
	/// 海豚骑士：草地 / 入水 / 骑海豚 / 跃一株 / 水里走（原版 `UpdateZombieDolphinRider()`）
	/// </summary>
	internal ZombieDolphinComponent dolphin = null;

	/// <summary>
	/// 迷雾世界五种（按类型建各自的组件，见 `components/zombie_*_component.gd`）
	/// </summary>
	internal ZombieJackboxComponent jackbox = null;

	internal ZombieBalloonComponent balloon = null;

	internal ZombieDiggerComponent digger = null;

	internal ZombiePogoComponent pogo = null;

	internal ZombieYetiComponent yeti = null;

	/// <summary>
	/// 蹦极（屋顶）：选一格空降 → 抓走最上面的植物 → 升空消失
	/// </summary>
	internal ZombieBungeeComponent bungee = null;

	/// <summary>
	/// 屋顶三种：投石车（扔篮球）/ 巨人（砸击 + 投小鬼）/ 小鬼（抛物线落地）
	/// </summary>
	internal ZombieCatapultComponent catapult = null;

	internal ZombieGargantuarComponent gargantuar = null;

	internal ZombieImpComponent imp = null;

	/// <summary>
	/// 梯子僵尸：扛梯子找坚果 / 高坚果 / 南瓜头架梯（只有 `pvz:ladder` 会建）
	/// </summary>
	internal ZombieLadderComponent ladder = null;

	/// <summary>
	/// 爬梯：任何地面僵尸遇到已架好的梯子都从上面翻过去（全类型都挂）
	/// </summary>
	internal ZombieClimbComponent climb = null;

	/// <summary>
	/// 僵王博士（原版 `Zombie::UpdateBoss()`；只有 `pvz:boss` 会建）
	/// </summary>
	internal ZombieBossComponent boss = null;

	/// <summary>
	/// 植物僵尸的植物头（原版 `mSpecialHeadReanim`；迷你游戏 15 / 31 的六种头）
	/// </summary>
	internal ZombieZombotanyComponent zombotany = null;

	/// <summary>
	/// 是否处于「空中形态」（气球：受击框抬高 30 px、只吃 DAMAGES_FLYING）
	/// </summary>
	private bool _airborne = false;

	/// <summary>
	/// 冻 / 减速门槛（`IZombieChillGate`）：装配时按类型登记，判定时按顺序问一遍。
	/// 具体门槛留在各组件里，本类不再认识「哪种僵尸有什么例外」。
	/// </summary>
	private readonly System.Collections.Generic.List<IZombieChillGate> _chill_gates = new System.Collections.Generic.List<IZombieChillGate>();

	/// <summary>
	/// 距离上一次挨伤害过了多少秒（原版 `mJustGotShotCounter` 的正向版本：受击清零、每帧累加）
	/// </summary>
	private float _seconds_since_damage = 999.0f;

	/// <summary>
	/// 啃防守卡（坚果 / 高坚果 / 南瓜）时多啃一倍 —— **对战平衡开关**，默认关，由模式方打开。
	///
	/// 照原版 `Zombie::EatPlant()` 的 `absorbedEating()`：对战「新平衡」下，
	/// 除普通 / 雪橇 / 豌豆头 / 狗 / 鸽子以外，啃 `Plant::IsDefender()` 的植物一口顶两口；
	/// 但**这只僵尸 5 秒内挨过射击就不算**（原版 `mJustGotShotCounter >= -500` 直接返回），
	/// 免得刚被豌豆压制又瞬间啃穿坚果。判定见 `ZombieEatComponent._bite()`。
	/// </summary>
	internal bool defender_bite_bonus = false;

	/// <summary>
	/// 「刚挨过射击」的窗口（原版 `mJustGotShotCounter` 的 500 tick）：窗口内不享受防守卡翻倍
	/// </summary>
	internal const float DEFENDER_BITE_BONUS_SHOT_SECONDS = IZombieBattle.DEFENDER_BITE_BONUS_SHOT_SECONDS;

	/// <summary>
	/// 这只僵尸能不能享受「啃防守卡一口顶两口」。模式方开了 [field defender_bite_bonus] 也不一定轮得到它：
	/// 原作 `Zombie::EatPlant()` 的 `absorbedEating()`（TV `Zombie.cpp` 6393-6396）在
	/// `IsVSMode() && !msVSLegacyMode` 下把 `ZOMBIE_NORMAL` / `ZOMBIE_BOBSLED` / `ZOMBIE_PEA_HEAD` /
	/// `ZOMBIE_DOG` / `ZOMBIE_PIGEON` 剔掉（普通僵尸连防守卡都不该有这待遇）。
	/// 本作没有狗 / 鸽子这两种，只按 id 认前三条。
	/// </summary>
	public bool gets_defender_bite_bonus()
	{
		if (!defender_bite_bonus)
		{
			return false;
		}
		// 原版 `absorbedEating()` 里被剔掉的还有狗 / 鸽子（电视版 `Zombie.cpp` 6393-6396）
		if (definition != null && definition.has_flag("is_pigeon"))
		{
			return false;
		}
		return definition == null || !definition.has_tag(ZombieDef.TAG_NO_DEFENDER_BITE_BONUS);
	}

	/// <summary>距离上一次挨伤害过了多少秒（0 = 刚挨打）</summary>
	public float get_seconds_since_damage()
	{
		return _seconds_since_damage;
	}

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
	internal Callable summon_service = default;

	/// <summary>
	/// 砸罐子：某格有没有没开的罐子 / 原地开一只（由 `ScaryPotDirector` 注入）。
	/// 巨人砸罐用（原版 `UpdateZombieGargantuar()` 直接查 `GetScaryPotAt()`），组件不反向引用罐子层。
	/// </summary>
	internal Callable scary_pot_probe = default;

	internal Callable scary_pot_open = default;

	/// <summary>
	/// 这一格有没有没开的罐子（没有服务 = 不是砸罐子关）
	/// </summary>
	public bool has_scary_pot_at(int pot_lane, int pot_col)
	{
		if (scary_pot_probe.Target == null && scary_pot_probe.Delegate == null)
		{
			return false;
		}
		return scary_pot_probe.Call(pot_lane, pot_col).AsBool();
	}

	/// <summary>
	/// 原地开一只罐子（巨人砸击 0.64 相位）
	/// </summary>
	public void open_scary_pot_at(int pot_lane, int pot_col)
	{
		if (scary_pot_open.Target == null && scary_pot_open.Delegate == null)
		{
			return;
		}
		scary_pot_open.Call(pot_lane, pot_col);
	}

	/// <summary>
	/// 我是僵尸：这一只属于解谜关（咬植物掉阳光、到左沿不判负、只吃脑子）
	/// —— 直接读关卡定义，不再由经理在出生时抄一份布尔
	/// </summary>
	public bool is_izombie_mode => level_def != null && level_def.is_izombie;

	/// <summary>
	/// 我是僵尸：本行的脑子（由 `IzombieDirector` 在出生时接上；吃完 / 被换轮清掉后失效）
	/// </summary>
	internal IzombieBrain brain_target = null;

	/// <summary>
	/// 我是僵尸：向日葵掉阳光的出口（`BattleManager.drop_izombie_plant_sun`）
	/// </summary>
	internal Callable plant_sun_drop_service = default;

	/// <summary>
	/// 蹦极的三个口子（同样由 `BattleManager` 注入）：选目标格 / 拎起一株植物 /
	/// 没抓成（`GRABBING` 段被打死）把植物放回格子
	/// </summary>
	internal Callable bungee_target_service = default;

	internal Callable bungee_steal_service = default;

	internal Callable bungee_return_service = default;

	/// <summary>
	/// 梯子的两个口子：某格有没有梯子 / 在某格架一把梯子
	/// </summary>
	internal Callable ladder_service = default;

	internal Callable ladder_add_service = default;

	/// <summary>
	/// 投石车的两个口子：选目标植物 / 打一发篮球（篮球实体归子弹层）
	/// </summary>
	internal Callable catapult_target_service = default;

	internal Callable catapult_fire_service = default;

	/// <summary>
	/// 本关是不是屋顶（原版 `StageHasRoof()`）：巨人投小鬼的距离要按屋顶缩 180 px
	/// </summary>
	public bool stage_has_roof { get; set; } = false;

	/// <summary>
	/// 掉战利品的口子（`BattleManager` 注入 → 战斗界面真正生成金币）：掉头那一帧就该掉，
	/// 不等倒地（原版 `DropHead()` 里 `DropLoot()`）
	/// </summary>
	internal Callable loot_service = default;

	/// <summary>
	/// 判胜的口子（`BattleManager` 注入）：原版 `StartMindControlled()` 之后紧跟的
	/// `TrySpawnLevelAward()` —— 策反掉最后一只敌方僵尸就当场结算，奖励落在它脚下
	/// </summary>
	internal Callable level_award_service = default;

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
	internal bool mind_controlled = false;

	/// <summary>
	/// 头盔 / 护盾的血量与上限（原版 `mHelmHealth` / `mShieldHealth`；0 = 已经掉了或本来没有）
	/// </summary>
	internal int helmet_health = 0;

	internal int helmet_max_health = 0;

	internal int shield_health = 0;

	internal int shield_max_health = 0;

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
	/// 恶心脸现在是不是顶在头上（收场只撤自己顶的那一张）
	/// </summary>
	private bool _yuck_face_shown = false;

	/// <summary>
	/// 这轮大蒜恶心是不是由本组件把动画器定格的（解冻前要确认没被冰封 / 黄油接管）
	/// </summary>
	private bool _yuck_frozen = false;

	/// <summary>
	/// 从墓碑升起的剩余秒数（原版 `PHASE_RISING_FROM_GRAVE` 的 `mPhaseCounter`）
	/// </summary>
	private float _rise_left = 0.0f;

	/// <summary>
	/// 抬升前先埋着的秒数（= 总时长 - 0.5 秒；打僵尸关 0）
	/// </summary>
	private float _rise_hold = 0.0f;

	/// <summary>
	/// 本次抬升占用时长（0.5 秒，打僵尸关只有 0.5 秒时就是全长）
	/// </summary>
	private float _rise_span = 0.0f;

	/// <summary>
	/// 本次出土的起始下沉量（陆地墓碑 200；从水里冒出来 150，原版 `mAltitude`）
	/// </summary>
	private float _rise_depth = RISE_DEPTH;

	/// <summary>
	/// 本次出土抬到位后停在哪个下沉量（陆地 0；泳池照原版停在 -40 → 画面下沉 40）
	/// </summary>
	private float _rise_end_offset = 0.0f;

	/// <summary>
	/// 出土时画面下沉量（原版 `mAltitude` 的负值，即 `GetDrawPos().mBodyY`）：碰撞框跟着走
	/// </summary>
	private float _body_offset_y = 0.0f;

	/// <summary>
	/// 纯绘制补偿（原版 `GetDrawPos()` 的 `mImageOffsetX/Y`）：只挪画面，不进碰撞框
	/// </summary>
	private Vector2 _image_draw_offset = Vector2.Zero;

	/// <summary>
	/// 冰封的两层冰块（原版 `DrawIceTrap()`：`IMAGE_ICETRAP2` 画在身体后面、`IMAGE_ICETRAP` 画在前面）
	/// </summary>
	private Sprite2D _ice_trap_back = null;

	private Sprite2D _ice_trap_front = null;

	/// <summary>
	/// 按实例覆盖的受击框（原版可写的 `mZombieRect`）：海豚骑士跃完改成 `(20,0,42,115)`
	/// </summary>
	private Rect2 _zombie_rect_override = default;

	/// <summary>
	/// 按实例覆盖的啃食 / 判定框（原版可写的 `mZombieAttackRect`）：跳跳崩断后改成 `(20,17,50,115)`
	/// </summary>
	private Rect2 _attack_rect_override = default;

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
	internal float body_scale = 1.0f;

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
	/// 舞王 / 伴舞共用的「全局拍」（秒）
	///
	/// 原版 `Zombie::GetDancerFrame()` 读的是 `mBoard->mMainCounter`（整局共用的 100 Hz 计数），
	/// 所以场上所有舞者天然同拍、伴舞一出土就落在老大那一拍上。本作没有 `mMainCounter`
	/// （见 `模块/僵尸.md`），这里由 `_Process()` 每帧推进一次当成替代：暂停时没有 `_Process`，
	/// 时钟跟着停，和原版一致。
	/// </summary>
	private static float _dance_beat = 0.0f;

	private static ulong _dance_beat_frame = ulong.MaxValue;

	/// <summary>舞王 / 伴舞的全局拍（秒，只增不减）</summary>
	internal static float get_dance_beat()
	{
		return _dance_beat;
	}

	/// <summary>
	/// 读报僵尸：报纸已破、进入暴走（原版 `PHASE_NEWSPAPER_MAD`）
	/// </summary>
	private bool _newspaper_mad = false;

	/// <summary>
	/// 行走时读哪一支 `_ground`：太空步 / 舞蹈走步会临时覆盖（默认 `walk`）
	/// </summary>
	private StringName _walk_role_override = "";

	/// <summary>
	/// 走路变体（原版 `StartWalkAnim()` 里的局部变量 `aWalkAnimVariant`）：0 = `anim_walk2`、1 = `anim_walk`
	///
	/// 原版每次重播走路都 `Rand(2)` 抽一次，抽到什么就是这一轮走路的步态（不逐帧变）；
	/// 抽签只发生在 [method play_walk] 真的要重播时，否则动画没换、脚速却换了会打滑。
	/// 豌豆 / 机枪 / 旗帜僵尸的 `walk_role` 把变体钉死，不走这里。
	/// </summary>
	private int _walk_variant = 1;

	/// <summary>
	/// 暂时不许啃：雪橇车滑行段（原版 `CheckIfPreyCaught()` 只认 `PHASE_ZOMBIE_NORMAL`）
	/// </summary>
	private bool _eat_blocked = false;

	/// <summary>联机客户端：只做画面（见 `set_puppet()`）</summary>
	private bool _puppet = false;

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
	/// 战斗地图缓存（`get_battle_map()` 首次爬父链后记住；场景切换时整只一起没了，不用清）
	/// </summary>
	private BattleMap _battle_map = null;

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

	/// <summary>
	/// 倒地信号只连一次（`_play_default_death()` 可能被多次调用的路数兜底）
	/// </summary>
	private bool _death_signal_bound = false;

	/// <summary>
	/// 倒地尸体落地那一声是否已经播过（原版 `UpdateDeath()` 每帧判 `ShouldTriggerTimedEvent(aFallTime)`，
	/// 一圈只成立一次；这里用标志卡住，免得 `_Process` 判重）
	/// </summary>
	private bool _fall_sound_played = false;

	/// <summary>
	/// 上一帧倒地动画的归一化进度（&lt; 0 = 还没接到这一圈），用来判「这一帧跨过了落地相位」
	/// </summary>
	private float _fall_phase_prev = -1.0f;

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
	internal bool setup(ZombieDef def)
	{
		if (def == null)
		{
			Log.Error("Zombie：僵尸定义为空，无法装配实体");
			return false;
		}
		if (def.id == "")
		{
			Log.Error($"Zombie：僵尸定义缺 id（{def.display_name}），装配被拒绝");
			return false;
		}
		definition = def;
		// 护盾 / 头盔是本体之外的两条血条（原版 `TakeDamage()` 的扣除顺序：盾 → 盔 → 本体）
		shield_health = def.shield_health;
		shield_max_health = def.shield_health;
		helmet_health = def.helmet_health;
		helmet_max_health = def.helmet_health;
		bool ok = _setup_entity(def.id, def.display_name, def.body_health);
		if (ok)
		{
			set_faction(Faction.ZOMBIE);
			_setup_behavior();
			_apply_head_override(false);
			// 护盾的出生贴图（如电视版垃圾桶第 1 档）由模组登记后、`ZombieAnimator.setup()` 统一套；
			// 换档走 `_take_shield_damage()` → `get_gear_track()` 找 track（预览 / 图鉴同样生效）。
			// 原版 `mGroanCounter = RandRangeInt(300, 400)`（3~4 秒），之后每次播完再抽 500~1500
			_groan_left = (float)GD.RandRange(300.0, 400.0) / LOGIC_TICKS_PER_SECOND;
			// 原版初始化末尾：`if (mVariant) ReanimShowPrefix("anim_tongue", RENDER_GROUP_NORMAL)`
			if (def.can_be_variant() && GD.RandRange(0, 4) == 0)
			{
				variant = true;
				if (animator is ZombieAnimator zombie_animator)
				{
					zombie_animator.remove_hidden_prefix("Anim_tongue");
				}
			}
			// 原版：只有普通僵尸抽这一条，千分之一
			if (def.has_tag(ZombieDef.TAG_ALLERGIC_TO_NUTS) && GD.RandRange(0, 1000) == 0)
			{
				allergic_to_nuts = true;
			}
		}
		return ok;
	}

	/// <summary>
	/// 改本体血量上限并回满（原版「只有 I, Zombie 把小鬼改成 70」一类的出生覆写）
	///
	/// 必须在 `setup()` 之后、入树之前调；`set_body_scale()` 之后再调会被缩放覆盖。
	/// </summary>
	internal void override_body_health(int value)
	{
		if (health == null || value <= 0)
		{
			return;
		}
		health.setup(value);
	}

	/// <summary>
	/// 头部换图（原版 `SetImageOverride("anim_head1", ...)`）：红眼巨人借普通巨人 reanim，
	/// 只有头是红眼的；掉头后换成带伤口的 `..._HEAD2_REDEYE`
	/// </summary>
	internal void _apply_head_override(bool damaged)
	{
		if (definition == null)
		{
			return;
		}
		string path = damaged ? definition.head_override_damaged : definition.head_override;
		if (path == "")
		{
			return;
		}
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		zombie_animator.set_texture_override("anim_head1", AssetRegistry.get_texture(path));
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
		if (value <= 0.0f || Mathf.IsEqualApprox(value, body_scale))
		{
			return;
		}
		body_scale = value;
		float factor = value * value;
		if (health != null && definition != null)
		{
			health.setup(Mathf.Max((int)Mathf.Floor((float)definition.body_health * factor), 1));
		}
		if (helmet_max_health > 0)
		{
			helmet_max_health = Mathf.Max((int)Mathf.Floor((float)helmet_max_health * factor), 1);
			helmet_health = helmet_max_health;
		}
		if (shield_max_health > 0)
		{
			shield_max_health = Mathf.Max((int)Mathf.Floor((float)shield_max_health * factor), 1);
			shield_health = shield_max_health;
		}
		// 原版 `SetScaleZombie()` 连飞行血一起 ÷4
		if (balloon != null)
		{
			balloon.scale_flying_health(factor);
		}
		if (animator != null)
		{
			animator.set_draw_scale(value);
		}
		// 原版 `GetDrawPos()`：橄榄球的大头小身要往上收一点，脚才踩在原位
		_scale_offset = Vector2.Zero;
		if (definition != null && definition.scale_offset_y != 0.0f)
		{
			_scale_offset.Y = definition.scale_offset_y * (1.0f - value);
		}
		_apply_rise_offset(_body_offset_y);
		if (shadow != null)
		{
			ShadowProfile profile = _shadow_profile();
			if (profile != null)
			{
				shadow.set_scale_factor(profile.scale_factor * value);
			}
			_refresh_shadow_offset();
		}
	}

	/// <summary>
	/// 按当前 `_shadow_profile()` 重算影子正 / 反两支偏移：补上原版 `DrawShadow()` 的
	/// `aShadowOffsetX += mScaleZombie * 20 - 20`（缩小后影子往左收），
	/// 其余（类型分支 + `GetDrawPos()` 的贴图偏移）已经在 profile 里。
	/// </summary>
	private void _refresh_shadow_offset()
	{
		if (shadow == null || !IsInstanceValid(shadow))
		{
			return;
		}
		ShadowProfile profile = _shadow_profile();
		if (profile == null)
		{
			return;
		}
		var scale_offset = new Vector2(20.0f * body_scale - 20.0f, 0.0f);
		shadow.set_shadow_offset(profile.offset + scale_offset);
		shadow.set_shadow_backwards_offset(profile.backwards_offset + scale_offset, profile.has_backwards_offset);
	}

	/// <summary>
	/// 当前缩放倍率（行走组件算位移 / 动画帧率用）
	/// </summary>
	public override float get_body_scale()
	{
		return body_scale;
	}

	/// <summary>
	/// 建行为组件（行走 / 啃食）：只创建、不入树由 `setup()` 的 `add_child()` 完成
	///
	/// 状态仍只存本类（`state`）：组件负责推进与判定，动画切换走 `play_walk()` / `play_eat()`，
	/// 免得「宿主一套状态 + 组件一套状态」（红线 6）。
	/// </summary>
	internal void _setup_behavior()
	{
		walk = new ZombieWalkComponent();
		walk.Name = "WalkComponent";
		AddChild(walk);
		walk.setup(this, definition);

		eat = new ZombieEatComponent();
		eat.Name = "EatComponent";
		AddChild(eat);
		eat.setup(this);

		if (definition.is_pole_vaulter())
		{
			vault = new ZombieVaultComponent();
			vault.Name = "VaultComponent";
			AddChild(vault);
			vault.setup(this);
		}

		if (definition.shield_kind == "newspaper")
		{
			newspaper = new ZombieNewspaperComponent();
			newspaper.Name = "NewspaperComponent";
			AddChild(newspaper);
			newspaper.setup(this);
		}

		if (definition.has_dancer_behavior())
		{
			dancer = new ZombieDancerComponent();
			dancer.Name = "DancerComponent";
			AddChild(dancer);
			dancer.setup(this);
		}
		else if (definition.is_backup_dancer())
		{
			backup_dancer = new ZombieBackupDancerComponent();
			backup_dancer.Name = "BackupDancerComponent";
			AddChild(backup_dancer);
			backup_dancer.setup(this);
		}

		// 泳池进出：每只都挂，组件自己判「本场是不是泳池 / 这一行是不是水道」后直接退场，
		// 这样前院 / 屋顶关没有额外分支，模组换地图也不用再改这里
		pool = new ZombiePoolComponent();
		pool.Name = "PoolComponent";
		AddChild(pool);
		pool.setup(this);

		if (definition.is_zamboni())
		{
			zamboni = new ZombieZamboniComponent();
			zamboni.Name = "ZamboniComponent";
			AddChild(zamboni);
			zamboni.setup(this);
		}

		if (definition.is_bobsled())
		{
			bobsled = new ZombieBobsledComponent();
			bobsled.Name = "BobsledComponent";
			AddChild(bobsled);
			bobsled.setup(this);
		}

		if (definition.is_dolphin_rider())
		{
			dolphin = new ZombieDolphinComponent();
			dolphin.Name = "DolphinComponent";
			AddChild(dolphin);
			dolphin.setup(this);
		}

		if (definition.is_jackbox())
		{
			jackbox = new ZombieJackboxComponent();
			jackbox.Name = "JackboxComponent";
			AddChild(jackbox);
			jackbox.setup(this);
			add_chill_gate(jackbox);
		}

		if (definition.is_balloon())
		{
			balloon = new ZombieBalloonComponent();
			balloon.Name = "BalloonComponent";
			AddChild(balloon);
			balloon.setup(this);
		}

		if (definition.is_digger())
		{
			digger = new ZombieDiggerComponent();
			digger.Name = "DiggerComponent";
			AddChild(digger);
			digger.setup(this);
			add_chill_gate(digger);
		}

		if (definition.is_pogo())
		{
			pogo = new ZombiePogoComponent();
			pogo.Name = "PogoComponent";
			AddChild(pogo);
			pogo.setup(this);
			add_chill_gate(pogo);
		}

		if (definition.is_yeti())
		{
			yeti = new ZombieYetiComponent();
			yeti.Name = "YetiComponent";
			AddChild(yeti);
			yeti.setup(this);
		}

		if (definition.is_bungee())
		{
			bungee = new ZombieBungeeComponent();
			bungee.Name = "BungeeComponent";
			AddChild(bungee);
			bungee.setup(this);
			add_chill_gate(bungee);
		}

		// 爬梯全类型都挂：场上只要有梯子，地面僵尸走到那一格就不啃、改从梯子上翻过去
		climb = new ZombieClimbComponent();
		climb.Name = "ClimbComponent";
		AddChild(climb);
		climb.setup(this);

		// 梯子僵尸自己扛梯 / 架梯（只有这一种建；普通僵尸只走上面的爬梯）
		if (definition.is_ladder())
		{
			ladder = new ZombieLadderComponent();
			ladder.Name = "LadderComponent";
			AddChild(ladder);
			ladder.setup(this);
		}

		// 屋顶三种：投石车 / 巨人 / 小鬼
		if (definition.is_catapult())
		{
			// 投石车不啃植物（原版 `CanTargetPlant()` 只认砸 / 吃两类），固定关掉啃食
			set_eat_blocked(true);
			catapult = new ZombieCatapultComponent();
			catapult.Name = "CatapultComponent";
			AddChild(catapult);
			catapult.setup(this);
		}

		if (definition.is_gargantuar())
		{
			// 巨人不啃任何植物，只砸（原版 `CanTargetPlant()`）：把啃食固定关掉
			set_eat_blocked(true);
			gargantuar = new ZombieGargantuarComponent();
			gargantuar.Name = "GargantuarComponent";
			AddChild(gargantuar);
			gargantuar.setup(this);
		}

		if (definition.is_imp())
		{
			imp = new ZombieImpComponent();
			imp.Name = "ImpComponent";
			AddChild(imp);
			imp.setup(this);
		}

		// 僵王：本体不走路不啃食，全部招式都在组件状态机里（见 `ZombieBossComponent`）
		if (definition.is_boss())
		{
			set_eat_blocked(true);
			boss = new ZombieBossComponent();
			boss.Name = "BossComponent";
			AddChild(boss);
			boss.setup(this);
			add_chill_gate(boss);
		}

		// 植物僵尸：六种「头顶植物」按 `zombotany` 字段装配（原版 `mSpecialHeadReanim`）
		if (definition.is_zombotany())
		{
			zombotany = new ZombieZombotanyComponent();
			zombotany.Name = "ZombotanyComponent";
			AddChild(zombotany);
			zombotany.setup(this, definition.zombotany_head);
		}

		// 动画已经在 `_setup_entity()` 里挂好，这里只接计时器；它排在 Animator 之后，
		// 每帧由它的 `_process()` 在播放器推进完再写闪白 / 回弹参数
		hit_flash = new ZombieHitFlashComponent();
		hit_flash.Name = "HitFlashComponent";
		AddChild(hit_flash);
		hit_flash.setup(this);

		// 临界值与掉头同一刻开始：组件只按血量判阈并推进残血流失，
		// 掉部件的贴图 / 粒子仍归 `_update_damage_states()`
		critical = new ZombieCriticalValueComponent();
		critical.Name = "CriticalValueComponent";
		AddChild(critical);
		critical.setup(this);
	}

	/// <summary>
	/// 登记僵尸动画状态：走 / 啃 / 跳 / 倒地（`Entity._setup_entity()` 调，此时播放器已就绪）
	///
	/// 走路角色（撑杆跳 `run` → 落地 `walk`）与倍率（`_ground` 轨道 / 冰冻）都写 `Callable`：
	/// 状态机在每次真正切过去时现算。倒地是终态，播完停在末帧，不许普通切换盖掉。
	/// </summary>
	public override void _setup_animation_states()
	{
		if (anim_state == null)
		{
			return;
		}
		// 原版 `GetDrawPos()` 的按类型绘制偏移（撑杆跳 -6/-11）：只挪画面，不动逻辑坐标；
		// 影子也吃这份偏移（`DrawShadow()` 的起点同样是 `mImageOffset`），见 `_shadow_profile()`
		if (animator != null)
		{
			animator.Position = ZombieDef.get_draw_offset(id) + _scale_offset;
		}
		anim_state.register(ANIM_WALK, Callable.From(() => _state_walk_role()), true,
			Callable.From(() => _walk_anim_speed()));
		anim_state.register(ANIM_EAT, Callable.From(() => _state_eat_role()), true,
			Callable.From(() => _eat_anim_speed()));
		anim_state.register(ANIM_VAULT, ZombieDef.ROLE_JUMP, false, JUMP_ANIM_SPEED);
		anim_state.register(ANIM_DIE, ZombieDef.ROLE_DIE, false,
			Callable.From(() => _die_anim_speed(ZombieDef.ROLE_DIE)), "", true);
		// 倒地另两支：只给真的转了这两段动画的僵尸登记（普通僵尸有，冰车 / 蹦极没有）
		if (definition != null && definition.has_animation(ZombieDef.ROLE_DIE_2))
		{
			anim_state.register(ANIM_DIE_2, ZombieDef.ROLE_DIE_2, false,
				Callable.From(() => _die_anim_speed(ZombieDef.ROLE_DIE_2)), "", true);
		}
		if (definition != null && definition.has_animation(ZombieDef.ROLE_DIE_LONG))
		{
			anim_state.register(ANIM_DIE_LONG, ZombieDef.ROLE_DIE_LONG, false,
				Callable.From(() => _role_anim_rate(ZombieDef.ROLE_DIE_LONG, SUPERLONG_DEATH_RATE)), "", true);
		}
		// 读报：看傻是「播一次停住」（原版 `REANIM_PLAY_ONCE_AND_HOLD`, rate 8）
		anim_state.register(ANIM_GASP, ZombieDef.ROLE_GASP, false, 8.0f / REANIM_FPS);
		// 舞王 / 伴舞：这三段 reanim 是 24fps 导出的（关键帧步长 1/24），
		// 按 `目标帧率 / 24` 播：太空步 24fps、指天 24fps、举手 18fps
		anim_state.register(ANIM_MOONWALK, ZombieDef.ROLE_MOONWALK, true, 24.0f / 24.0f);
		anim_state.register(ANIM_POINT, ZombieDef.ROLE_POINT, false, 24.0f / 24.0f);
		anim_state.register(ANIM_ARMRAISE, ZombieDef.ROLE_ARMRAISE, true, 18.0f / 24.0f);
		// 潜水僵尸出水面啃食（原版 `PHASE_SNORKEL_UP_TO_EAT` 的 `anim_uptoeat`，rate 24）：
		// 播完在 `_on_animation_state_finished()` 里切 `eat`，所以这里不给 fallback
		if (definition != null && definition.is_snorkel())
		{
			anim_state.register(ANIM_SURFACE, ZombieDef.ROLE_SURFACE, false, SURFACE_ANIM_SPEED);
			// 吃完沉回水里：原版 `PlayZombieReanim("anim_uptoeat", PLAY_ONCE_AND_HOLD, 0, -24.0f)`
			// —— 同一段动画倒放，播完由 `_on_animation_state_finished()` 接回泳姿
			anim_state.register(ANIM_SINK, ZombieDef.ROLE_SURFACE, false, -SURFACE_ANIM_SPEED);
			// 跳水：原版 `PlayZombieReanim("anim_jumpinpool", PLAY_ONCE_AND_HOLD, 20, 16.0f)`
			anim_state.register(ANIM_JUMP_IN, ZombieDef.ROLE_JUMP_IN_POOL, false, 16.0f / REANIM_FPS);
			if (!anim_state.IsConnected(AnimationStateMachine.SignalName.state_finished,
				Callable.From<StringName>(_on_animation_state_finished)))
			{
				anim_state.state_finished += _on_animation_state_finished;
			}
		}
		// 海豚骑士：入水跳水与潜水同一段 `jumpinpool`；骑海豚（`ride` 循环）与
		// 海豚跃一株（`dolphinjump` 播一次停住，落地由 `ZombieDolphinComponent` 接 `walk`）
		if (definition != null && definition.is_dolphin_rider())
		{
			anim_state.register(ANIM_JUMP_IN, ZombieDef.ROLE_JUMP_IN_POOL, false, 16.0f / REANIM_FPS);
			anim_state.register(ANIM_RIDE, ZombieDef.ROLE_RIDE, true,
				Callable.From(() => _walk_anim_speed()));
			anim_state.register(ANIM_DOLPHIN_JUMP, ZombieDef.ROLE_DOLPHIN_JUMP, false, 10.0f / REANIM_FPS);
		}
		// 迷雾世界五种：小丑 / 气球共用 `pop`；矿工四段；跳跳一段高跷
		if (definition != null && definition.is_jackbox())
		{
			anim_state.register(ANIM_POP, ZombieDef.ROLE_POP, false, 28.0f / REANIM_FPS);
		}
		if (definition != null && definition.is_balloon())
		{
			anim_state.register(ANIM_POP, ZombieDef.ROLE_POP, false, 24.0f / REANIM_FPS);
		}
		if (definition != null && definition.is_digger())
		{
			anim_state.register(ANIM_DIG, ZombieDef.ROLE_DIG, true, 1.0f);
			anim_state.register(ANIM_DRILL, ZombieDef.ROLE_DRILL, true, 20.0f / REANIM_FPS);
			anim_state.register(ANIM_LANDING, ZombieDef.ROLE_LANDING, false, 1.0f);
			anim_state.register(ANIM_DIZZY, ZombieDef.ROLE_DIZZY, true, 1.0f);
		}
		if (definition != null && definition.is_pogo())
		{
			// 原版 `PlayZombieReanim("anim_pogo", REANIM_PLAY_ONCE_AND_HOLD, 0, 40.0f)`：
			// 一次性播完停住，由 `ZombiePogoComponent` 每程第 7 tick 直连 `play_pogo_anim()` 重播
			anim_state.register(ANIM_POGO, ZombieDef.ROLE_POGO, false, 40.0f / REANIM_FPS);
		}
		// 蹦极：drop 循环（原版出场就是 `StartWalkAnim` → 退 `drop`）、落地 idle @24、
		// 抓 / 升空各播一次停住（grab @24、raise @36）
		if (definition != null && definition.is_bungee())
		{
			// 原版 `ZombieInitialize()` 的 `StartWalkAnim` → `anim_drop` 按 24 fps 循环（不是 12）
			anim_state.register(ANIM_BUNGEE_DROP, "drop", true, 24.0f / REANIM_FPS);
			anim_state.register(ANIM_BUNGEE_IDLE, "idle", true, 24.0f / REANIM_FPS);
			anim_state.register(ANIM_BUNGEE_GRAB, "grab", false, 24.0f / REANIM_FPS);
			anim_state.register(ANIM_BUNGEE_RAISE, "raise", false, 36.0f / REANIM_FPS);
		}
		// 梯子僵尸架梯：`placeladder` 播一次停住，24fps（原版 `ApplyAnimRate(24.0)`）
		if (definition != null && definition.is_ladder())
		{
			anim_state.register(ANIM_LADDER_PLACE, ZombieDef.ROLE_LADDER_PLACE, false,
				24.0f / REANIM_FPS);
		}
		// 投石车：shoot 24fps 播一次停住、idle 12fps 循环（原版 `ZombieInitialize()` 的覆盖值）
		if (definition != null && definition.is_catapult())
		{
			anim_state.register(ANIM_CATAPULT_SHOOT, ZombieDef.ROLE_CATAPULT_SHOOT, false,
				24.0f / REANIM_FPS);
			anim_state.register(ANIM_CATAPULT_IDLE, ZombieDef.ROLE_CATAPULT_IDLE, true,
				12.0f / REANIM_FPS);
			// 爆胎：`anim_bounce` 播一次停住，12fps（原版 `CatapultDeath()` 的 spike 分支）
			anim_state.register(ANIM_CATAPULT_BOUNCE, "bounce", false, 12.0f / REANIM_FPS);
		}
		// 冰车爆胎：`anim_wheelie1` 12fps / `anim_wheelie2` 10fps，都是播一次停住
		// （`Zombie_zamboni.reanim` 里真有这两条，`ZamboniDeath()` 抽 `Rand(4)` 选一支）。
		// 倍率现算：这段资源按 30 fps 烘，除 30 才是原版的帧率，见 [method _zamboni_wheelie_anim_speed]
		if (definition != null && definition.is_zamboni())
		{
			anim_state.register(ANIM_ZAMBONI_WHEELIE1, ZombieZamboniComponent.WHEELIE1_ROLE, false,
				Callable.From(() => _zamboni_wheelie_anim_speed(false)));
			anim_state.register(ANIM_ZAMBONI_WHEELIE2, ZombieZamboniComponent.WHEELIE2_ROLE, false,
				Callable.From(() => _zamboni_wheelie_anim_speed(true)));
		}
		// 巨人 / 红眼：smash 16fps、throw 24fps，都是播一次停住（原版混 20 tick）
		if (definition != null && definition.is_gargantuar())
		{
			anim_state.register(ANIM_GARG_SMASH, ZombieDef.ROLE_GARG_SMASH, false,
				16.0f / REANIM_FPS);
			anim_state.register(ANIM_GARG_THROW, ZombieDef.ROLE_GARG_THROW, false,
				24.0f / REANIM_FPS);
		}
		// 小鬼：thrown 18fps、land 24fps（都是原版 PLAY_ONCE_AND_HOLD）
		if (definition != null && definition.is_imp())
		{
			anim_state.register(ANIM_IMP_THROWN, ZombieDef.ROLE_IMP_THROWN, false,
				18.0f / REANIM_FPS);
			anim_state.register(ANIM_IMP_LAND, ZombieDef.ROLE_IMP_LAND, false,
				24.0f / REANIM_FPS);
		}
		// 水里淹死：普通系播 `waterdeath`（潜水僵尸原版不播，仍是 `death`）
		if (definition != null && !definition.is_snorkel()
			&& definition.has_animation(ZombieDef.ROLE_WATER_DEATH))
		{
			anim_state.register(ANIM_DIE_WATER, ZombieDef.ROLE_WATER_DEATH, false,
				Callable.From(() => _die_anim_speed(ZombieDef.ROLE_WATER_DEATH)), "", true);
		}
	}

	/// <summary>
	/// 状态机要的走路角色（撑杆跳过之前 `run`）
	/// </summary>
	internal StringName _state_walk_role()
	{
		return get_walk_role();
	}

	/// <summary>
	/// 状态机要的啃食角色：读报暴走后用没有报纸的一支（原版 `anim_eat_nopaper`）；
	/// 梯子僵尸架梯前是扛着梯子的 `laddereat`，架出去后回到普通 `eat`
	/// </summary>
	internal StringName _state_eat_role()
	{
		if (_newspaper_mad)
		{
			return ZombieDef.ROLE_EAT_NOPAPER;
		}
		if (definition != null && definition.is_ladder() && !_ladder_detached)
		{
			return ZombieDef.ROLE_LADDER_EAT;
		}
		return ZombieDef.ROLE_EAT;
	}

	/// <summary>
	/// 僵尸播放器：`ZombieAnimator`（角色别名走 `ZombieDef` + 部件遮罩 + 手动推进）
	/// </summary>
	public override ReanimAnimator _create_animator()
	{
		var zombie_animator = new ZombieAnimator();
		if (definition != null && definition.is_boss())
		{
			// 僵王组件直接拿 `Boss_head` 的 Sprite2D 当粒子挂点，暂留旧后端
			zombie_animator.force_legacy_backend = true;
		}
		if (!zombie_animator.setup(definition))
		{
			zombie_animator.Free();
			return null;
		}
		return zombie_animator;
	}

	/// <summary>
	/// 影子参数：原版 `Zombie::DrawShadow()` / `HasShadow()` 的偏移、缩放与无影子类型，
	/// 见 `ShadowProfile`；冰车 / 投石车 / 僵王本来就没有影子。
	///
	/// 原版 `DrawShadow()` 的 `aShadowOffsetX/Y` 起点就是 `GetDrawPos()` 的 `mImageOffsetX/Y`
	/// （撑杆跳 `-6/-11`、橄榄球 `-16`、气球 `17`……），所以这里要把 `ZombieDef.get_draw_offset()`
	/// 叠进去 —— 漏掉它影子就会比原版低/偏出这么多（`ShadowProfile` 表里只写类型分支那一段）。
	/// 运行时随状态变的 `mImageOffset`（海豚 `±70`）走 `set_image_draw_offset()` 再补。
	/// </summary>
	public override ShadowProfile _shadow_profile()
	{
		ShadowProfile profile = ShadowProfile.for_zombie(id);
		if (profile != null)
		{
			// 原版 `DrawShadow()` 的起点 `mImageOffset` 正反两支都含，一起叠
			Vector2 draw_offset = ZombieDef.get_draw_offset(id) + _image_draw_offset;
			profile.offset += draw_offset;
			profile.backwards_offset += draw_offset;
		}
		return profile;
	}

	/// <summary>
	/// 泳池里的僵尸影子换 `whitewater_shadow`（原版 `DrawShadow()` 的 `mInPool` 分支）
	/// </summary>
	public override bool _shadow_in_water()
	{
		return _in_pool;
	}

	/// <summary>
	/// 影子跟不跟离地高度走：僵尸侧**一律不跟**，影子始终贴在脚下那条线。
	///
	/// 原版 `DrawShadow()` 里那句 `aShadowOffsetY += mAltitude`（跳跳弹跳 / `HEIGHT_FALLING` /
	/// `HEIGHT_UP_LADDER` / 被抛的小鬼 / 蹦极 / 气球飞行）**不是把影子抬上去**，而是把
	/// `GetDrawPos()` 已经减掉的 `mBodyY = -mAltitude` 补回来：加完正好回到 `mImageOffsetY`，
	/// 影子一点没动。本作影子是根节点的兄弟、本来就没吃 `mBodyY`，再叠一次高度反而把它抬到
	/// 半空（跳跳一弹影子跟着飞 —— 2026-12-12 修的就是这个）。
	///
	/// 高度只影响影子缩放的两处另算：蹦极 `_refresh_bungee_shadow_scale()`。
	/// </summary>
	public override bool _shadow_follows_altitude()
	{
		return false;
	}

	/// <summary>
	/// 离地高度 = 画面上抬量（`set_visual_offset` 传的是负数）
	/// </summary>
	public override float _shadow_altitude()
	{
		return -_body_offset_y;
	}

	/// <summary>
	/// 僵尸原画朝左：`facing = -1` 时不镜像，掉头朝右才翻
	/// </summary>
	public override int _native_facing()
	{
		return -1;
	}

	/// <summary>
	/// 影子的正 / 反两支跟着原版 `IsWalkingBackwards()` 走，不跟 `facing != _native_facing()`
	///
	/// 两者大部分时候同值（掉头 / 魅惑 / 矿工出土都会 `set_facing(±1)`），但原版判据是
	/// `mMindControlled || mZombieHeight == HEIGHT_UP_FROM_GRAVE || ...`，`facing` 只是它的副作用；
	/// 舞王太空步那种「只翻画面」的 `set_draw_mirror()` 又刻意不动 `facing`，所以这里按原版谓词补一次。
	/// </summary>
	public override void _apply_facing()
	{
		base._apply_facing();
		if (shadow != null)
		{
			shadow.set_backwards(is_walking_backwards());
		}
	}

	/// <summary>
	/// 同一行内僵尸压在植物(10)之上、小推车(40)之下（Dream：`row * 50 + 30`）
	/// </summary>
	public override int _z_index_offset()
	{
		return RenderLayers.ROW_ZOMBIE;
	}

	public override void _Ready()
	{
		base._Ready();
		set_facing(-1);
		if (definition != null)
		{
			// 僵王没有 walk 段：由行为组件直接播入场，不先播走路（原版 `BossSpawn()`）
			if (boss == null)
			{
				play_walk();
			}
			else
			{
				boss.begin();
			}
			_install_flag_pole();
			if (dancer != null)
			{
				dancer.begin();
			}
			_start_special_components();
			// 隐形战争：动画 / 影子建好之后再藏（`_admit_zombie()` 在入树前写好字段）
			if (body_hidden)
			{
				set_body_hidden(true);
			}
		}
	}

	/// <summary>
	/// 特殊品种进场：默认已经播了走路，这里接管各自的初始姿态（气球飘 / 矿工入地 / 跳跳踩高跷）
	/// </summary>
	internal void _start_special_components()
	{
		if (jackbox != null)
		{
			jackbox.start();
		}
		if (balloon != null)
		{
			balloon.start();
		}
		if (digger != null)
		{
			digger.start();
		}
		if (pogo != null)
		{
			pogo.start();
		}
		if (bungee != null)
		{
			bungee.start();
		}
		// 植物头必须在 `play_walk()` 之后挂：`attach_to_track` 要拿走路首帧的头部姿势当基准
		if (zombotany != null)
		{
			zombotany.start();
		}
		_apply_gargantuar_pole_variant();
	}

	/// <summary>
	/// 巨人手里的电线杆换牌（原版 `ZombieInitialize()` 的 `aPoleVariant`）：
	/// 10% 换成「僵尸路牌」、再 25% 换成「鸭子过街牌」；5-6（第 48 关）和非棋盘不换。
	/// 换的是 `Zombie_gargantuar_telephonepole` 这一条 track 的贴图。
	/// </summary>
	internal void _apply_gargantuar_pole_variant()
	{
		if (definition == null || !definition.is_gargantuar() || animator == null)
		{
			return;
		}
		if (adventure_level == GARGANTUAR_NO_POLE_VARIANT_LEVEL)
		{
			return;
		}
		int roll = GD.RandRange(0, 99);
		string path = "";
		if (roll < 10)
		{
			path = GARGANTUAR_ZOMBIE_SIGN_TEXTURE;
		}
		else if (roll < 35)
		{
			path = GARGANTUAR_DUCKXING_TEXTURE;
		}
		if (path == "")
		{
			return;
		}
		(animator as ZombieAnimator).set_texture_override("Zombie_gargantuar_telephonepole",
			AssetRegistry.get_texture(path));
	}

	/// <summary>
	/// 旗帜僵尸：把旗杆场景挂到 `Zombie_flaghand` 上（原版 `AttachReanim`，偏移 0,0）
	///
	/// 细节都在 `ZombieAnimator.install_flag_pole()`：旗杆的两张图全靠 `AnimLib` 上贴图 + 摆位置，
	/// 不播那条动画就只剩旗手一只「空握」的悬空手。必须在 `play_walk()` 之后挂，基准姿势才取对。
	/// </summary>
	internal void _install_flag_pole()
	{
		if (!definition.has_flag_pole() || animator == null)
		{
			return;
		}
		(animator as ZombieAnimator).install_flag_pole();
	}

	/// <summary>
	/// 冰冻 / 冰封只做计时：速度 / 动画倍率由各组件与 `_walk_anim_speed()` / `_eat_anim_speed()` 现算
	/// </summary>
	public override void _Process(double delta)
	{
		float dt = (float)delta;
		// 舞王 / 伴舞的全局拍：一帧只推一次（原版 `mMainCounter`，同一帧进 `_Process` 的僵尸共用）
		ulong process_frame = Engine.GetProcessFrames();
		if (process_frame != _dance_beat_frame)
		{
			_dance_beat_frame = process_frame;
			_dance_beat += dt;
		}
		_seconds_since_damage += dt;
		_refresh_shadow_state();
		if (bungee != null)
		{
			_refresh_bungee_shadow_scale();
		}
		if (state == State.MOWERED)
		{
			_advance_mowed(dt);
			return;
		}
		if (state == State.DIE)
		{
			_check_fall_sound();
			_advance_death_fade(dt);
			return;
		}
		_advance_groan(dt);
		if (boss != null)
		{
			_advance_boss_flash(dt);
		}
		if (_blowing_away)
		{
			_advance_blown(dt);
		}
		if (state == State.RISE)
		{
			_advance_rise(dt);
			return;
		}
		// 大蒜恶心：原版 `UpdateYuckyFace()` 挂在 `UpdateAnimation()` 里，而那一支在
		// `IsImmobilizied()`（冰封 / 黄油）时整段 return —— 定身期间三拍也一起暂停
		if (_yuck_left > 0.0f && !is_frozen() && !is_buttered())
		{
			_advance_yuck(dt);
		}
		if (_butter_left > 0.0f)
		{
			_advance_butter(dt);
		}
		if (_freeze_left > 0.0f)
		{
			_freeze_left = Mathf.Max(_freeze_left - dt, 0.0f);
			if (_freeze_left <= 0.0f)
			{
				_release_ice_trap();
			}
		}
		if (_chill_left <= 0.0f)
		{
			return;
		}
		_chill_left = Mathf.Max(_chill_left - dt, 0.0f);
		if (_chill_left <= 0.0f)
		{
			_set_ice_tint(is_frozen());
			if (state != State.DIE)
			{
				_refresh_anim_speed();
			}
		}
	}

	/// <summary>
	/// 僵王残血闪灰（原版 `Zombie::Draw()` 的 `mBodyHealth &lt; mBodyMaxHealth / BOSS_FLASH_HEALTH_FRACTION` 分支）：
	/// 每 40 帧（0.667 秒）灰度在 155~255 之间来回（`TodAnimateCurve(..., CURVE_BOUNCE)`）；
	/// 被冰冻 / 冰川菇时红绿压到 65~75，只剩蓝通道跟着涨落。
	/// 这一支压过普通的冰蓝染色（原版判定顺序就是这样），所以直接写 `set_body_tint()`。
	/// </summary>
	internal void _advance_boss_flash(float delta)
	{
		if (animator == null || !is_alive())
		{
			return;
		}
		int maximum = Mathf.Max(get_max_health(), 1);
		if (get_health() >= maximum / BOSS_FLASH_HEALTH_FRACTION)
		{
			return;
		}
		_boss_flash_time = Mathf.PosMod(_boss_flash_time + delta, BOSS_FLASH_PERIOD);
		float phase = _boss_flash_time / BOSS_FLASH_PERIOD;
		float bounce = 1.0f - Mathf.Abs(phase * 2.0f - 1.0f);
		float gray = Mathf.Lerp(155.0f, 255.0f, bounce) / 255.0f;
		if (is_chilled() || is_frozen())
		{
			float cold = Mathf.Lerp(65.0f, 75.0f, bounce) / 255.0f;
			animator.set_body_tint(new Color(cold, cold, gray));
		}
		else
		{
			animator.set_body_tint(new Color(gray, gray, gray));
		}
	}

	/// <summary>
	/// 被三叶草吹走：原版 `UpdateZombiePosition()` 的 `mBlowingAway` 分支（10 px/tick，&gt;850 死亡掉钱）
	/// </summary>
	internal void _advance_blown(float delta)
	{
		Position = new Vector2(Position.X + BLOWN_SPEED * delta, Position.Y);
		if (Position.X > BLOWN_EXIT_X)
		{
			// 原版 `UpdateZombiePosition()`：吹出 850 是 `DieWithLoot()` —— 当场不见、照常掉钱
			die_with_loot("blown_away");
		}
	}

	/// <summary>
	/// 环境低吼：原版 `Zombie::UpdateGroan()` —— `mGroanCounter` 每 tick 减 1，
	/// 到期先 `mGroanCounter = RandRangeInt(500, 1500)`，再 `Rand(场上僵尸数) == 0` 才叫：
	/// 场上越多，同一只开口的概率越低（整体维持约每秒一次的密度）。
	/// 只有有头的、非僵王、僵尸还没「掉完颁奖」时才叫；巨人换 `FOLEY_LOW_GROAN`。
	/// </summary>
	internal void _advance_groan(float delta)
	{
		if (_groan_left < 0.0f)
		{
			_groan_left = (float)GD.RandRange((double)GROAN_SECONDS_MIN, (double)GROAN_SECONDS_MAX);
		}
		_groan_left -= delta;
		if (_groan_left > 0.0f)
		{
			return;
		}
		_groan_left = (float)GD.RandRange((double)GROAN_SECONDS_MIN, (double)GROAN_SECONDS_MAX);
		if (!is_alive() || !has_head() || is_boss() || _dragged_under)
		{
			return;
		}
		int count = _count_zombies_on_screen() + 1;
		if (count <= 0 || (int)(GD.Randi() % (uint)count) != 0)
		{
			return;
		}
		Godot.Collections.Array<string> sounds = gargantuar != null ? LOW_GROAN_SOUNDS : GROAN_SOUNDS;
		SoundManager.Instance.play_foley(
			AssetRegistry.get_audio(sounds[(int)(GD.Randi() % (uint)sounds.Count)]));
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
		if (state == State.DIE)
		{
			return false;
		}
		state = State.WALK;
		_walk_role_override = "";
		// 原版 `StartWalkAnim()`：**每次重播**走路现抽 `Rand(2)`（0 = `anim_walk2`）。
		// 已经在走的时候调过来（状态机不会重播）就别换签，否则动画还是旧的那支、脚速换了会打滑。
		if (anim_state == null || !anim_state.is_in_state(ANIM_WALK))
		{
			_walk_variant = (int)(GD.Randi() % 2);
		}
		return play_state(ANIM_WALK, false, false, AnimationStateMachine.NO_SPEED,
			blend_seconds);
	}

	/// <summary>
	/// 换一支走路动作播（雪橇车滑行段播 `push`）：覆盖角色直到下一次 `play_walk()`
	///
	/// `restart = true`：同一支 ANIM_WALK 已经在播时（出场默认就先播了 `walk`）也要按新角色重放
	/// </summary>
	public bool play_walk_as(StringName role, float blend_seconds = TRANSITION_BLEND_SECONDS)
	{
		if (state == State.DIE)
		{
			return false;
		}
		state = State.WALK;
		_walk_role_override = role;
		return play_state(ANIM_WALK, false, true, AnimationStateMachine.NO_SPEED,
			blend_seconds);
	}

	/// <summary>
	/// 播跳跳的 `anim_pogo`：原版 `PlayZombieReanim("anim_pogo", REANIM_PLAY_ONCE_AND_HOLD, 0, 40.0f)`
	///
	/// 一次性播完停在末帧，不循环：原版每程第 7 tick 才把 `mAnimTime` 归零重播一次
	/// （`UpdateZombiePogo()`），平时定格。出场时原版直接把 `mAnimTime` 摆到 1.0 秒
	/// （`ZombieInitialize()`），所以也支持起始相位。
	/// </summary>
	public bool play_pogo_anim(float start_time = 0.0f)
	{
		if (state == State.DIE)
		{
			return false;
		}
		state = State.WALK;
		_walk_role_override = ZombieDef.ROLE_POGO;
		if (anim_state != null)
		{
			anim_state.mark_external();
		}
		if (animator == null)
		{
			return false;
		}
		StringName anim_name = animator.resolve_role_name(ZombieDef.ROLE_POGO);
		if (anim_name == "")
		{
			return false;
		}
		float length = animator.get_animation_length(anim_name);
		float start = start_time > 0.0f && length > 0.0f ? Mathf.Min(start_time, length) : 0.0f;
		return animator.play(anim_name, false, POGO_ANIM_RATE, start);
	}

	/// <summary>
	/// 现在走路该播哪个角色：撑杆跳过之前是 `run`（原版 `ZombieInitialize()` 的 `anim_run`），
	/// 落地后 `_vaulted = true`，改播不带杆的 `walk`
	/// </summary>
	public StringName get_walk_role()
	{
		if (_walk_role_override != "")
		{
			return _walk_role_override;
		}
		// 梯子僵尸架梯前扛着梯子走（`ladderwalk`）；架出去后梯子已从身上摘掉，改回 `walk`
		if (definition != null && definition.is_ladder() && !_ladder_detached)
		{
			return ZombieDef.ROLE_LADDER_WALK;
		}
		// 海豚骑士按相位换动作：草地 `walkdolphin`、骑海豚 `ride`、落水后 `walk`
		if (dolphin != null)
		{
			StringName dolphin_role = dolphin.get_walk_role();
			if (dolphin_role != "")
			{
				return dolphin_role;
			}
		}
		// 潜水僵尸跳水途中（原版 `PHASE_SNORKEL_INTO_POOL`）：位移读 `anim_jumpinpool` 的
		// `_ground`（这条轨迹是静止的 → 走「匀速 mVelX」口径），别继续拿 `walk` 的迈步曲线
		if (pool != null && pool.is_jump_phase() && has_animation(ZombieDef.ROLE_JUMP_IN_POOL))
		{
			return ZombieDef.ROLE_JUMP_IN_POOL;
		}
		// 潜水僵尸在水里只露呼吸管（原版 `PHASE_SNORKEL_WALKING_IN_POOL` 播 `anim_swim`）
		if (is_swimming())
		{
			return ZombieDef.ROLE_SWIM;
		}
		// 平系僵尸沉到水面后也切 `anim_swim`（原版 `StartWalkAnim()` 的
		// `mInPool && mZombieHeight != IN/OUT && TrackExists("anim_swim")` 分支）：
		// 这条动画带的是 `Zombie_duckytube_inwater`（圈底下那圈水花）和可见的白水尾迹，
		// 只靠整体下沉 40px 是画不出「泡在水里」的。
		// 该 reanim 没有 `swim` 的品种（豌豆头这类专用骨架）按原版 `TrackExists()` 的语义继续用 `walk`。
		if (pool != null && pool.is_settled_in_pool() && has_animation(ZombieDef.ROLE_SWIM))
		{
			return ZombieDef.ROLE_SWIM;
		}
		if (definition != null && definition.is_pole_vaulter() && !_vaulted)
		{
			return ZombieDef.ROLE_RUN;
		}
		if (_newspaper_mad)
		{
			return ZombieDef.ROLE_WALK_NOPAPER;
		}
		// 植物僵尸（豌豆 / 机枪）与旗帜僵尸：原版把 `aWalkAnimVariant` 钉成 0，只能播 `anim_walk2`
		// （`Zombie.cpp:8012-8019`），不是走 `walk` 别名表的默认第一支。
		if (definition != null && definition.walk_role != "" && has_animation(definition.walk_role))
		{
			return definition.walk_role;
		}
		// 其余：`StartWalkAnim()` 每次重播现抽 `Rand(2)`，0 = `anim_walk2`、1 = `anim_walk`
		// （条件照原版：`TrackExists("anim_walk2")` 才走 walk2）。抽签在 [method play_walk] 里做，
		// 这里只读结果——脚速 / `_ground` 度量都读同一个结果，不能每帧重抽。
		if (_walk_variant == 0 && has_animation(ZombieDef.ROLE_WALK_2))
		{
			return ZombieDef.ROLE_WALK_2;
		}
		return ZombieDef.ROLE_WALK;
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
		if (_ground_metrics_cache.ContainsKey(role))
		{
			return _ground_metrics_cache[role].AsGodotDictionary();
		}
		var metrics = new GodotDictionary();
		if (animator != null && definition != null)
		{
			metrics = animator.get_ground_metrics(definition.get_animation_name(role));
		}
		_ground_metrics_cache[role] = metrics;
		return metrics;
	}

	/// <summary>
	/// 这只僵尸的骨架里有没有某个动作（原版 `Reanimation::TrackExists("anim_xxx")`）
	///
	/// 只看角色能不能解析出动画名：`ZombieAnimator` 的别名表里没有这一段就是没有。
	/// 给泳池 `swim` 这类「按骨架分支」的判定用 —— 普通平系都有 `anim_swim`，
	/// 豌豆头那种专用骨架没有，原版靠 `TrackExists()` 跳过，这里同一口径。
	/// </summary>
	internal bool has_animation(StringName role)
	{
		if (animator == null || definition == null || role.ToString().Length == 0)
		{
			return false;
		}
		return animator.resolve_role_name(role).ToString().Length > 0;
	}

	/// <summary>
	/// 啃食（循环）：啃植物时切过去；伤害结算由 `ZombieEatComponent` 每 4 tick 结一次
	///
	/// 走路姿势 → 吃第 0 帧同样混 `TRANSITION_BLEND_SECONDS`（原版 `StartEating()` 的 20）。
	/// 潜水僵尸在水里要先上浮：先播一次 `uptoeat`（混 0.2 秒），播完由
	/// `_on_animation_state_finished()` 接 `eat`（原版 `PHASE_SNORKEL_UP_TO_EAT` → `EATING_IN_POOL`）。
	/// </summary>
	internal bool play_eat()
	{
		if (state == State.DIE)
		{
			return false;
		}
		bool entering = state != State.EAT;
		state = State.EAT;
		if (entering && is_swimming())
		{
			// 原版 `PHASE_SNORKEL_UP_TO_EAT` 的 `PlayZombieReanim(..., 0, 24.0f)`：混合 0 tick
			if (play_state(ANIM_SURFACE, false, false, AnimationStateMachine.NO_SPEED, 0.0f))
			{
				return true;
			}
			// 没有 `uptoeat` 的品种（模组）直接出水啃：宁可少一段过渡也别站着不动
		}
		return play_state(ANIM_EAT, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 开始啃（已在啃或已死时忽略）
	/// </summary>
	public void start_eating()
	{
		if (state == State.WALK && (pool == null || !pool.is_down_from_eat()))
		{
			play_eat();
		}
	}

	/// <summary>
	/// 潜水僵尸吃完沉回水里（原版 `PHASE_SNORKEL_DOWN_FROM_EAT`：`anim_uptoeat` 倒放，rate -24）
	///
	/// 播完由 `_on_animation_state_finished()` 交回 `ZombiePoolComponent` 接泳姿；
	/// 返回 false 表示这条品种没有 `uptoeat`（模组），调用方退回直接走。
	/// </summary>
	public bool play_sink()
	{
		if (state == State.DIE)
		{
			return false;
		}
		state = State.WALK;
		_walk_role_override = "";
		return play_state(ANIM_SINK, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 暂时不许啃（雪橇车滑行段：原版 `mZombiePhase != PHASE_ZOMBIE_NORMAL` 时
	/// `CheckIfPreyCaught()` 直接返回，车没过完不会停下来吃）
	/// </summary>
	public void set_eat_blocked(bool value)
	{
		_eat_blocked = value;
		if (value && state == State.EAT)
		{
			play_walk(0.0f);
		}
	}

	/// <summary>
	/// 潜水僵尸跳水（原版 `PHASE_SNORKEL_INTO_POOL` 的 `anim_jumpinpool`，16fps、播一次停住）
	///
	/// 返回这段动画按倍率算的秒数；没有这条动画（模组品种）返回 0，调用方直接接泳姿
	/// </summary>
	public float play_pool_jump()
	{
		if (state == State.DIE)
		{
			return 0.0f;
		}
		// 原版 `PlayZombieReanim("anim_jumpinpool", PLAY_ONCE_AND_HOLD, 20, 16.0f)`：混 20 tick
		if (!play_state(ANIM_JUMP_IN, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS))
		{
			return 0.0f;
		}
		if (animator == null || definition == null)
		{
			return 0.0f;
		}
		StringName anim_name = definition.get_animation_name(ZombieDef.ROLE_JUMP_IN_POOL);
		float length = animator.get_animation_length(anim_name);
		return length / (16.0f / REANIM_FPS);
	}

	/// <summary>
	/// 海豚骑士跃过一株（原版 `anim_dolphinjump`，`PLAY_ONCE_AND_HOLD`、10 fps）
	///
	/// 返回动画按倍率算的秒数（0 = 没有这条动画）；落地由 `ZombieDolphinComponent` 接 `walk`
	/// </summary>
	public float play_dolphin_jump()
	{
		if (state == State.DIE)
		{
			return 0.0f;
		}
		if (!play_state(ANIM_DOLPHIN_JUMP, false, false, AnimationStateMachine.NO_SPEED, 0.0f))
		{
			return 0.0f;
		}
		if (animator == null || definition == null)
		{
			return 0.0f;
		}
		StringName anim_name = definition.get_animation_name(ZombieDef.ROLE_DOLPHIN_JUMP);
		float length = animator.get_animation_length(anim_name);
		return length / (10.0f / REANIM_FPS);
	}

	#region 迷雾世界：小丑 / 气球 / 矿工 / 跳跳

	/// <summary>
	/// 小丑：匣子炸开前的那段 `anim_pop`（原版 `PlayZombieReanim("anim_pop", PLAY_ONCE_AND_HOLD, 20, 28.0f)`）
	/// </summary>
	public bool play_jackbox_pop()
	{
		state = State.STUN;
		set_motion_hold(true);
		return play_state(ANIM_POP, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 气球：飞行段播 `idle`（原版 `PlayZombieReanim("anim_idle", LOOP, 0, mAnimRate)`）
	/// </summary>
	public bool play_balloon_fly()
	{
		return play_walk_as(ZombieDef.ROLE_IDLE, 0.0f);
	}

	/// <summary>
	/// 气球被打爆的那一段 `anim_pop`（落地后由组件接回 `play_walk(0)`）
	/// </summary>
	public bool play_balloon_pop()
	{
		return play_state(ANIM_POP, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 蹦极空降（`anim_drop` 循环）
	/// </summary>
	public bool play_bungee_drop()
	{
		return play_state(ANIM_BUNGEE_DROP, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 蹦极落到地面待机（`anim_idle` 循环；原版还把它拨到 0.5 秒相位，这里从头播）
	/// </summary>
	public bool play_bungee_idle()
	{
		return play_state(ANIM_BUNGEE_IDLE, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 蹦极抓植物（`anim_grab` 播一次停住）；返回这段按 24fps 算的秒数，0 = 没有该动作
	/// </summary>
	public float play_bungee_grab()
	{
		play_state(ANIM_BUNGEE_GRAB, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
		return _role_length_seconds("grab", 24.0f);
	}

	/// <summary>
	/// 蹦极升空（`anim_raise` 播一次停住）
	/// </summary>
	public bool play_bungee_raise()
	{
		return play_state(ANIM_BUNGEE_RAISE, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 梯子僵尸架梯（`anim_placeladder` 播一次停住，24fps）：架梯期间站住不动
	///
	/// 返回这段按 24fps 算的秒数；没有该动作返回 0（模组品种），调用方直接接爬梯
	/// </summary>
	public float play_ladder_place()
	{
		if (state == State.DIE)
		{
			return 0.0f;
		}
		set_motion_hold(true);
		if (!play_state(ANIM_LADDER_PLACE, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS))
		{
			set_motion_hold(false);
			return 0.0f;
		}
		return _role_length_seconds(ZombieDef.ROLE_LADDER_PLACE, 24.0f);
	}

	/// <summary>
	/// 投石车发射（`anim_shoot` 播一次停住，24fps）：返回这段按 24fps 算的秒数
	/// </summary>
	public float play_catapult_shoot()
	{
		if (state == State.DIE)
		{
			return 0.0f;
		}
		if (!play_state(ANIM_CATAPULT_SHOOT, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS))
		{
			return 0.0f;
		}
		return _role_length_seconds(ZombieDef.ROLE_CATAPULT_SHOOT, 24.0f);
	}

	/// <summary>
	/// 投石车装填（`anim_idle` 循环，12fps）
	/// </summary>
	public bool play_catapult_idle()
	{
		return play_state(ANIM_CATAPULT_IDLE, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 投石车爆胎（原版 `CatapultDeath()` 的 spike 分支：`PlayZombieReanim("anim_bounce", …)`）
	/// </summary>
	public bool play_catapult_bounce()
	{
		if (state == State.DIE)
		{
			return false;
		}
		return play_state(ANIM_CATAPULT_BOUNCE, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 冰车爆胎（原版 `ZamboniDeath()` 的 spike 分支）：[param flipped] 为真播 `anim_wheelie2`
	/// （车头翘起、10fps），否则 `anim_wheelie1`（12fps）—— 两支都是播一次停住，
	/// 之后由组件数完 280 tick 再 `die(DeathMethods.BURST)`
	/// </summary>
	public bool play_zamboni_wheelie(bool flipped)
	{
		if (state == State.DIE)
		{
			return false;
		}
		StringName name = flipped ? ANIM_ZAMBONI_WHEELIE2 : ANIM_ZAMBONI_WHEELIE1;
		return play_state(name, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 爆胎两支的播放倍率：原版 `ZamboniDeath()` 给 `anim_wheelie1` 的是 12.0f、
	/// `anim_wheelie2` 是 10.0f（帧/秒）；`Zombie_zamboni.reanim` 头里是 `<fps>30</fps>`，
	/// R2GA 按 30 fps 烘的关键帧，所以倍率 = 帧率 / 30，不然这两段会快 2.5~3 倍
	/// （`wheelie1` 16 帧应是 1.33 秒，`wheelie2` 33 帧应是 3.3 秒）
	/// </summary>
	internal float _zamboni_wheelie_anim_speed(bool flipped)
	{
		StringName role = flipped ? ZombieZamboniComponent.WHEELIE2_ROLE : ZombieZamboniComponent.WHEELIE1_ROLE;
		StringName name = animator != null ? animator.resolve_role_name(role) : new StringName("");
		float fps = flipped ? ZombieZamboniComponent.WHEELIE2_ANIM_FPS : ZombieZamboniComponent.WHEELIE1_ANIM_FPS;
		return _anim_rate_for(name, fps);
	}

	/// <summary>
	/// 冰车组件的窄口版折算倍率（`IZombieZamboniHost`；语义同 `_zamboni_wheelie_anim_speed()`）
	/// </summary>
	public float get_zamboni_wheelie_anim_speed(bool flipped)
	{
		return _zamboni_wheelie_anim_speed(flipped);
	}

	/// <summary>
	/// 本体破损档位（`IZombieZamboniHost`）：0 完好 / 1 &lt;2/3 / 2 &lt;1/3
	/// </summary>
	public int get_body_damage_index()
	{
		if (health == null)
		{
			return 0;
		}
		return _damage_index(health.current, health.maximum);
	}

	/// <summary>
	/// 巨人砸击（`anim_smash` 播一次停住，16fps）：返回这段按 16fps 算的秒数
	/// </summary>
	public float play_gargantuar_smash()
	{
		if (state == State.DIE)
		{
			return 0.0f;
		}
		if (!play_state(ANIM_GARG_SMASH, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS))
		{
			return 0.0f;
		}
		return _role_length_seconds(ZombieDef.ROLE_GARG_SMASH, 16.0f);
	}

	/// <summary>
	/// 巨人投掷（`anim_throw` 播一次停住，24fps）：返回这段按 24fps 算的秒数
	/// </summary>
	public float play_gargantuar_throw()
	{
		if (state == State.DIE)
		{
			return 0.0f;
		}
		if (!play_state(ANIM_GARG_THROW, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS))
		{
			return 0.0f;
		}
		return _role_length_seconds(ZombieDef.ROLE_GARG_THROW, 24.0f);
	}

	/// <summary>
	/// 小鬼被扔出（`anim_thrown` 播一次停住，18fps）
	/// </summary>
	public bool play_imp_thrown()
	{
		if (state == State.DIE)
		{
			return false;
		}
		return play_state(ANIM_IMP_THROWN, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 小鬼落地（`anim_land` 播一次停住，24fps）：返回这段按 24fps 算的秒数
	/// </summary>
	public float play_imp_land()
	{
		if (state == State.DIE)
		{
			return 0.0f;
		}
		if (!play_state(ANIM_IMP_LAND, false, false, AnimationStateMachine.NO_SPEED, 0.0f))
		{
			return 0.0f;
		}
		return _role_length_seconds(ZombieDef.ROLE_IMP_LAND, 24.0f);
	}

	/// <summary>
	/// 这一格有没有已经架好的梯子（走 `BattleManager` 注入的服务；没有服务 = 没有梯子）
	/// </summary>
	public bool has_ladder_at(Plant plant)
	{
		if (plant == null || !_callable_valid(ladder_service))
		{
			return false;
		}
		return ladder_service.Call(plant.lane, plant.col).AsBool();
	}

	/// <summary>
	/// 把梯子架到这一格（`IZombieLadderHost`）：宿主没有落梯服务时返回 false，
	/// 组件据此判断「梯子白扛了」。
	/// </summary>
	public bool add_ladder_at(int lane, int col)
	{
		if (!_callable_valid(ladder_add_service))
		{
			return false;
		}
		ladder_add_service.Call(lane, col);
		return true;
	}

	/// <summary>
	/// 订阅「护盾破了」（`IZombieNewspaperHost`）：信号本体是 `shield_depleted(kind, index)`，
	/// 组件不直接碰 `SignalName` 表。
	/// </summary>
	public void connect_shield_depleted(Callable handler)
	{
		Connect(SignalName.shield_depleted, handler);
	}

	/// <summary>
	/// 当前走速（`IZombieJackboxHost`；没建行走组件时返回 -1，由调用方兜底）
	/// </summary>
	public float get_walk_speed()
	{
		return walk != null ? walk.speed : -1.0f;
	}

	/// <summary>
	/// 当前啃食目标（`IZombieJackboxHost`；没在啃返回 null）
	/// </summary>
	public Plant get_eat_target()
	{
		return eat != null ? eat.target : null;
	}

	/// <summary>
	/// 断掉啃食目标（`IZombieJackboxHost`；爆盒瞬间松口）
	/// </summary>
	public void clear_eat_target()
	{
		if (eat != null)
		{
			eat.target = null;
		}
	}

	/// <summary>
	/// 伴舞组件（`IZombieBackupDancerMember`；不是伴舞返回 null）
	/// </summary>
	public IZombieBackupDancer get_backup_dancer()
	{
		return backup_dancer;
	}

	/// <summary>
	/// 这一口有没有能咬的植物（`IZombieDancerHost`：入场太空步撞上就转指天）
	/// </summary>
	public bool has_eat_prey()
	{
		return eat != null && eat._find_prey() != null;
	}

	/// <summary>
	/// 当前这一口能咬的植物（`IZombieBalloonHost`：对战悬停判高坚果）；没有返回 null
	/// </summary>
	public Plant find_eat_prey()
	{
		return eat != null ? eat._find_prey() : null;
	}

	/// <summary>
	/// 死亡通知（`IZombieBungeeHost`）：Godot 信号不能在接口里声明，转一道回调
	/// </summary>
	public void connect_died(Action callback)
	{
		died += () => callback();
	}

	/// <summary>`IZombieBungeeHost`：选目标服务</summary>
	public Callable get_bungee_target_service()
	{
		return bungee_target_service;
	}

	/// <summary>`IZombieBungeeHost`：偷植物服务</summary>
	public Callable get_bungee_steal_service()
	{
		return bungee_steal_service;
	}

	/// <summary>`IZombieBungeeHost`：植物放回服务</summary>
	public Callable get_bungee_return_service()
	{
		return bungee_return_service;
	}

	/// <summary>
	/// 召唤一只伴舞（`IZombieDancerHost`）：转给 `request_summon()`，宫格 / 波次记账都在它里面
	/// </summary>
	public IZombieBackupDancerMember summon_backup(StringName zombie_id, int lane, Vector2 at)
	{
		return request_summon(zombie_id, lane, at) as IZombieBackupDancerMember;
	}

	/// <summary>
	/// 行为状态切回普通走路（`IZombieDancerHost`；指天 / 定格结束回舞蹈）
	/// </summary>
	public void set_behavior_walk()
	{
		state = State.WALK;
	}

	/// <summary>
	/// 有没有投石车开火服务（`IZombieCatapultHost`）
	/// </summary>
	public bool can_fire_catapult()	{
		return _callable_valid(catapult_fire_service);
	}

	/// <summary>
	/// 投石车开火（`IZombieCatapultHost`）：服务自己建子弹，宿主只转发
	/// </summary>
	public void fire_catapult(Plant target)
	{
		if (_callable_valid(catapult_fire_service))
		{
			catapult_fire_service.Call(this, target);
		}
	}

	/// <summary>
	/// 投石车找目标（`IZombieCatapultHost`）：按本行 + 当前 x 问服务
	/// </summary>
	public Plant find_catapult_target()
	{
		if (!_callable_valid(catapult_target_service))
		{
			return null;
		}
		return catapult_target_service.Call(get_lane(), Position.X).AsGodotObject() as Plant;
	}

	/// <summary>
	/// 遇到梯子就翻过去（`ZombieClimbComponent.try_start()`）：成功返回 true，调用方别再咬
	/// </summary>
	public bool try_climb_ladder(Plant plant)
	{
		return climb != null && climb.try_start(plant);
	}

	/// <summary>
	/// 正在爬梯（同帧连咬时提前收手）
	/// </summary>
	public bool is_climbing()
	{
		return climb != null && climb.is_active();
	}

	/// <summary>
	/// 把扛着的梯子架出去（原版 `DetachShield()`）：摘掉 500 梯盾、藏掉身上的梯子部件，
	/// 之后走路 / 啃食改回普通动作（原版 `mZombieHeight = HEIGHT_UP_LADDER`）
	/// </summary>
	public void detach_carried_ladder()
	{
		_ladder_detached = true;
		shield_health = 0;
		shield_max_health = 0;
		_hide_carried_ladder();
		play_walk(0.0f);
	}

	/// <summary>
	/// 藏掉扛梯部件（架梯 / 梯盾被打碎共用；梯子本身留在场上）
	/// </summary>
	internal void _hide_carried_ladder()
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.add_hidden_prefixes(LADDER_VISUAL_PREFIXES);
		}
	}

	/// <summary>
	/// 矿工地下挖掘：`anim_dig` 循环
	/// </summary>
	public bool play_digger_dig()
	{
		return play_state(ANIM_DIG, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 矿工钻出：`anim_drill` 循环
	/// </summary>
	public bool play_digger_drill()
	{
		return play_state(ANIM_DRILL, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 矿工落地那一下：`anim_landing` 播一次停住
	/// </summary>
	public bool play_digger_landing()
	{
		return play_state(ANIM_LANDING, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
	}

	/// <summary>
	/// 矿工发呆：`anim_dizzy` 循环；返回一圈的秒数（组件按两圈起身，原版 `mLoopCount &gt; 1`）
	/// </summary>
	public float play_digger_dizzy()
	{
		state = State.STUN;
		play_state(ANIM_DIZZY, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
		return _role_length_seconds(ZombieDef.ROLE_DIZZY, 12.0f);
	}

	/// <summary>
	/// 某个角色按给定 fps 播一遍要多少秒（没有动画时返回 0）
	/// </summary>
	internal float _role_length_seconds(StringName role, float fps)
	{
		if (animator == null || definition == null)
		{
			return 0.0f;
		}
		StringName anim_name = definition.get_animation_name(role);
		if (anim_name == "")
		{
			return 0.0f;
		}
		return animator.get_animation_length(anim_name) * (REANIM_FPS / Mathf.Max(fps, 1.0f));
	}

	/// <summary>
	/// 矿工入地时把整只藏起来（原版挖掘段只画泥土粒子）
	/// </summary>
	public void set_animator_hidden(bool hidden)
	{
		if (animator != null)
		{
			animator.Visible = !hidden;
		}
	}

	/// <summary>
	/// 本体连同影子一起藏起来（原版 `Zombie::Draw()` 在隐形战争里跳过 `DrawReanim()`）：
	/// 只藏 reanim 那一棵（`Body`），动画器根上的冰封两层冰块照样画 —— 原版 `DrawIceTrap()`
	/// 排在这个判断前后各一遍（`Zombie.cpp:7300 / 7315`），所以「一块冰在路上飘」是对的。
	/// 黄油 / 旗杆挂在 `Body` 里，仍跟着一起看不见（原版这几种也画，差异记在模块文档）。
	/// </summary>
	internal void set_body_hidden(bool hidden)
	{
		body_hidden = hidden;
		var zombie_animator = animator as ZombieAnimator;
		// 解析不出 `Body`（动画没搭起来）时退回整只藏，宁可不画也别让本体露出来
		if (zombie_animator == null || !zombie_animator.set_body_visible(!hidden))
		{
			set_animator_hidden(hidden);
		}
		if (shadow != null && GodotObject.IsInstanceValid(shadow))
		{
			shadow.Visible = !hidden;
		}
	}

	/// <summary>
	/// 按脚底线裁剪画面（矿工出土时只露地面以上那截）
	/// </summary>
	public void set_ground_clip(float extra)
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		zombie_animator.set_rise_clip(GlobalPosition.Y + RISE_CLIP_BOTTOM - extra);
	}

	public void clear_ground_clip()
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.clear_rise_clip();
		}
	}

	/// <summary>
	/// 空中形态（气球）：受击 / 啃食框换成 `air_*`，落地后回地面框
	/// </summary>
	public void set_airborne(bool value)
	{
		_airborne = value;
	}

	internal bool is_airborne()
	{
		return _airborne;
	}

	/// <summary>
	/// 倒着走（矿工出土 / 雪人逃跑）：镜像身体、朝右走，攻击框也跟着镜像
	/// </summary>
	public void set_walking_backwards(bool value)
	{
		if (_walking_backwards == value)
		{
			return;
		}
		_walking_backwards = value;
		set_facing(value ? 1 : -1);
	}

	public bool is_walking_backwards()
	{
		return _walking_backwards || mind_controlled;
	}

	/// <summary>
	/// 行走组件被动模式（`IZombieYetiHost`）：被动时组件不再自己推 `Position`，
	/// 改由外部一段动画 / 状态驱动（雪人掉头跑、蹦极升降都用）。
	/// </summary>
	public void set_walk_passive(bool passive)
	{
		if (walk != null)
		{
			walk.passive = passive;
		}
	}

	/// <summary>
	/// 直接消失、不掉战利品（原版 `DieNoLoot()`）：小丑炸完 / 雪人跑出右沿走这条
	/// </summary>
	public void disappear(StringName cause)
	{
		if (!is_alive())
		{
			return;
		}
		set_death_cause(cause);
		_dispose();
	}

	/// <summary>
	/// 当场消失**并照常掉战利品**（原版 `DieWithLoot()` = `DieNoLoot()` + `DropLoot()`）：
	/// 锤子敲死 / 僵王把粘黄油的蹦极清掉 / 泳池清洁车把僵尸吸走都走这条 ——
	/// 原版是摘掉本体 reanim 当场不见，**不播倒地、也不掉头**，所以这里不能退化成 `die()` 的默认收场。
	/// </summary>
	public void die_with_loot(StringName cause)
	{
		if (!is_alive())
		{
			return;
		}
		set_death_cause(cause);
		request_loot("death");
		die(DeathMethods.VANISH);
	}

	/// <summary>
	/// 对坚果过敏（原版 `EatPlant()` 的 `mIsAllergicToNuts` 分支）：咬坚果第一口 `mBodyHealth = 0`
	/// 当场倒地，坚果照样挨这一口。掉头 / 掉胳膊的残血演出一律跳过
	/// </summary>
	public void die_of_nut_allergy()
	{
		if (!is_alive())
		{
			return;
		}
		take_damage(DamageKeys.create(9999, this, (int)DamageFlag.BYPASSES_SHIELD, DamageKeys.TYPE_EAT));
	}

	/// <summary>
	/// 三叶草吹飞（原版 `Board::BlowAwayFliers()` 置 `mBlowingAway`）：整只往右 10 px/tick 飘走
	/// </summary>
	internal void blow_away()
	{
		if (_blowing_away || !is_alive())
		{
			return;
		}
		_blowing_away = true;
		set_eat_blocked(true);
		if (eat != null)
		{
			eat.target = null;
		}
		if (walk != null)
		{
			walk.passive = true;
		}
	}

	internal bool is_being_blown_away()
	{
		return _blowing_away;
	}

	#endregion

	#region 磁力菇：金属件剥离

	/// <summary>
	/// 身上还有可以吸走的金属件（铁桶 / 橄榄球头盔 / 铁网门 / 跳跳杆 / 矿工镐；原版还有梯子、
	/// 杰克盒子，前者盾牌表里没有梯子道具，后者未移植）
	/// </summary>
	internal bool has_metal_item()
	{
		if (!is_alive() || !has_head() || definition == null)
		{
			return false;
		}
		if (helmet_health > 0 && _is_metal_kind(definition.helmet_kind))
		{
			return true;
		}
		if (shield_health > 0 && _is_screen_shield_kind(definition.shield_kind))
		{
			return true;
		}
		if (pogo != null && pogo.is_bouncing())
		{
			return true;
		}
		return digger != null && digger.has_pickaxe();
	}

	/// <summary>
	/// 被磁力菇吸走金属件：藏部件、清血量，返回给磁力菇演出用的
	/// `{kind, damage_index, position(global)}`（原版 `MagnetShroomAttactItem()`）
	/// </summary>
	internal GodotDictionary strip_metal_item()
	{
		if (!has_metal_item())
		{
			return new GodotDictionary();
		}
		StringName kind = "";
		int index = 0;
		StringName track = "";
		Vector2 at = Vector2.Zero;
		if (helmet_health > 0 && _is_metal_kind(definition.helmet_kind))
		{
			kind = definition.helmet_kind;
			index = _damage_index(helmet_health, helmet_max_health);
			track = get_gear_track(kind);
			helmet_health = 0;
			at = _gear_global_position(track);
			_strip_helm_visual(track);
		}
		else if (shield_health > 0 && _is_screen_shield_kind(definition.shield_kind))
		{
			kind = definition.shield_kind;
			index = _damage_index(shield_health, shield_max_health);
			track = "Anim_screendoor";
			at = _gear_global_position(track);
			shield_health = 0;
			_strip_shield_visual();
		}
		else if (pogo != null && pogo.is_bouncing())
		{
			// 原版 `MagnetShroomAttactItem()` 的 `ZOMBIE_POGO`：`PogoBreak(16)` 后再取杆的位置
			kind = "pogo";
			index = _has_arm ? 0 : 2;
			at = _gear_global_position("Zombie_pogo_stick") + new Vector2(40.0f, 84.0f);
			pogo.break_now();
		}
		else if (digger != null && digger.has_pickaxe())
		{
			// 原版 `ZOMBIE_DIGGER`：`DiggerLoseAxe()` 后镐飞向磁力菇
			kind = "pickaxe";
			index = 0;
			at = _gear_global_position("Zombie_digger_pickaxe");
			digger.lose_pickaxe();
		}
		else
		{
			return new GodotDictionary();
		}
		return new GodotDictionary
		{
			{ "kind", (Variant)kind },
			{ "damage_index", (Variant)index },
			{ "position", (Variant)at },
		};
	}

	/// <summary>
	/// 金属类头盔：铁桶 / 橄榄球头盔 / 矿工安全帽（路障是塑料，不吸）
	/// </summary>
	internal bool _is_metal_kind(StringName kind)
	{
		return kind == "bucket" || kind == "football";
	}

	/// <summary>
	/// 挂在 `anim_screendoor` 槽位上的整块护盾：铁网门（原版 `SHIELDTYPE_DOOR`），以及
	/// 模组登记为同类槽位的扩展护盾（`ZombieParticles.register_gear(..., screen_shield: true)`）
	/// </summary>
	internal bool _is_screen_shield_kind(StringName kind)
	{
		return kind == "door" || ZombieParticles.is_screen_shield_gear(kind);
	}

	/// <summary>
	/// 静默摘头盔（不喷粒子）：藏 `Anim_bucket` / `Zombie_football_helmet`，露出头发
	/// </summary>
	internal void _strip_helm_visual(StringName track)
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		if (track != "")
		{
			zombie_animator.remove_shown_prefix(track);
			var hidden = new Godot.Collections.Array<StringName> { track };
			zombie_animator.add_hidden_prefixes(hidden);
			zombie_animator.set_texture_override(track, null);
		}
		zombie_animator.remove_hidden_prefix("Anim_hair");
	}

	/// <summary>
	/// 静默摘铁网门（不喷粒子）：和 `_drop_shield()` 的 `door` 分支同一套显隐
	/// </summary>
	internal void _strip_shield_visual()
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		foreach (StringName prefix in DOOR_SHOWN)
		{
			zombie_animator.remove_shown_prefix(prefix);
		}
		zombie_animator.add_hidden_prefixes(DOOR_HIDDEN);
		foreach (StringName prefix in DOOR_NORMAL_ARMS)
		{
			zombie_animator.remove_hidden_prefix(prefix);
		}
		zombie_animator.set_texture_override("Anim_screendoor", null);
	}

	/// <summary>
	/// 金属件当前的世界坐标（取部件的 track；取不到就退到身体中心上方）
	/// </summary>
	internal Vector2 _gear_global_position(StringName track)
	{
		if (animator != null && track != "")
		{
			StringName resolved = animator.resolve_track_name(track);
			if (resolved != "")
			{
				return animator.get_track_global_position(resolved);
			}
		}
		Rect2 hit_rect = get_zombie_rect();
		return new Vector2(hit_rect.GetCenter().X, hit_rect.Position.Y + 20.0f);
	}

	#endregion

	/// <summary>
	/// 目标没了 / 走开：切回走路（已在走或已死时忽略）
	/// </summary>
	public void stop_eating()
	{
		if (state != State.EAT)
		{
			return;
		}
		// 水里吃完：原版 `PHASE_SNORKEL_DOWN_FROM_EAT` —— 先按 `anim_uptoeat` 倒放沉回去，
		// 播完才回 `WALKING_IN_POOL` 继续游，不是直接切泳姿
		if (pool != null && pool.begin_down_from_eat())
		{
			return;
		}
		play_walk();
	}

	public bool is_eating()
	{
		return state == State.EAT;
	}

	#region 水域：被缠绕水草抓住

	/// <summary>
	/// 被缠绕水草缠住（原版 `Zombie::DragUnder()` 之前的「定住」段）：不再走、不再啃
	///
	/// 原版到 `mStateCountdown == 50` 才 `DragUnder()`；在那之前僵尸还会被拽着挪，
	/// 本作的藤蔓画在植物身上、不跟僵尸走，所以抓到的当下就把它钉住（差异记 `docs/模块/植物.md`）。
	/// </summary>
	internal void begin_pool_grab()
	{
		if (!is_alive() || _dragged_under)
		{
			return;
		}
		_dragged_under = true;
		if (state == State.EAT)
		{
			state = State.WALK;
			play_walk(0.0f);
		}
		state = State.STUN;
		_motion_hold = true;
		if (walk != null)
		{
			walk.passive = true;
		}
		if (eat != null)
		{
			eat.target = null;
		}
		if (vault != null)
		{
			vault.SetProcess(false);
		}
	}

	/// <summary>
	/// 往水里沉（原版 `Zombie::DragUnder()`）：整只往下挪一截、收影子、溅水
	/// </summary>
	internal void drag_under()
	{
		if (!is_alive())
		{
			return;
		}
		begin_pool_grab();
		if (animator != null)
		{
			animator.Position = new Vector2(animator.Position.X, animator.Position.Y + DRAG_UNDER_SINK);
		}
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		pool_splash();
	}

	/// <summary>
	/// 正在被水草拖着（植物侧据此不重复抓同一只）
	/// </summary>
	internal bool is_being_dragged()
	{
		return _dragged_under;
	}

	/// <summary>
	/// 脚下炸开一朵水花（原版 `Zombie::PoolSplash()`）
	/// </summary>
	internal void pool_splash()
	{
		if (!IsInsideTree())
		{
			return;
		}
		Node parent = get_effect_layer();
		if (parent == null)
		{
			return;
		}
		OneShotEffect.spawn_splash(parent, Position + new Vector2(0.0f, 10.0f), ZIndex + 1);
	}

	#endregion

	/// <summary>
	/// 现在能不能被行走组件推进：活着、不啃、不在撑杆跳腾空、不在定格（原版 `ZombieNotWalking()`）
	/// </summary>
	public bool can_walk()
	{
		return is_alive() && state != State.EAT && state != State.VAULT
			&& state != State.MOWERED && state != State.STUN
			&& state != State.RISE && !_motion_hold;
	}

	/// <summary>
	/// 现在能不能开始啃：定格（看傻 / 指天 / 从墓碑里爬出来）期间不找目标；
	/// 大蒜恶心（原版 `mYuckyFace`）整段 —— 直到 270 tick 摘脸 —— 都不许啃
	/// </summary>
	public bool can_eat()
	{
		return !_eat_blocked && is_alive() && has_head() && state != State.VAULT
			&& state != State.MOWERED && state != State.STUN
			&& state != State.RISE && !is_yucky()
			// 原版 `CheckIfPreyCaught()` 把 `SNAPPING_FINGERS*` / `DANCER_RISING` 都挡在门外：
			// 舞王太空步（撞到植物走 `EatPlant()` 的例外分支）、指天、定格三拍都不开啃
			&& !(dancer != null && dancer.blocks_eating())
			&& !(backup_dancer != null && backup_dancer.blocks_eating());
	}

	/// <summary>
	/// 舞王 / 伴舞的「这一拍站住」：行为状态仍是 WALK，只是行走组件不推进
	/// </summary>
	public void set_motion_hold(bool value)
	{
		_motion_hold = value;
	}

	/// <summary>
	/// 临时指定走路角色（雪橇车滑行段播 `push`）；`play_walk()` 会把它清掉
	/// </summary>
	internal void set_walk_role_override(StringName role)
	{
		_walk_role_override = role;
	}

	internal bool is_motion_held()
	{
		return _motion_hold;
	}

	#region 墓碑升起

	/// <summary>
	/// 从墓碑里爬出来（原版 `Zombie::RiseFromGrave()` 的陆地分支）
	///
	/// 落点由调用方给（原版 `mPosX = GridToPixelX(col, row) - 25`、`mPosY = GetPosYBasedOnRow(row)`）；
	/// 画面整体从地下 200 px 抬到原位（原版 `mAltitude = TodAnimateCurve(50, 0, mPhaseCounter, -200, 0)`：
	/// **前 1 秒一直埋在 -200，最后 0.5 秒才线性抬上来**），
	/// 期间播正常走路动画但**不推进位移 / 不啃**（`can_walk()` / `can_eat()` 都挡着）。
	/// 画面按「脚底那条线」裁掉地面以下半截，影子不画（原版 `HasShadow()` 对 `PHASE_RISING_FROM_GRAVE` 返回 false）。
	/// [param seconds] 出土总时长；0 = 普通关的 1.5 秒。打僵尸原版是 0.5 秒（`mPhaseCounter = 50`，
	/// 这时整段都在抬升）。
	/// [param hold_underground] 普通关的墓碑僵尸先埋 1 秒再抬（原版 `TodAnimateCurve(50, 0, ...)`）；
	/// 伴舞是另一条曲线（`TodAnimateCurve(150, 0, ...)`，全程线性），传 false。
	/// </summary>
	/// <summary>
	/// 伴舞升起段冻在 `anim_armraise` 第 0 帧（`IZombieBackupDancerHost`；原版 `SetAnimRate(0)`）
	/// </summary>
	public void pose_rise_armraise()
	{
		state = State.RISE;
		play_state(ANIM_ARMRAISE, false, true, 0.0f, 0.0f);
	}

	public void rise_from_grave(Vector2 at, float seconds = 0.0f, bool hold_underground = true)
	{
		if (state == State.DIE || !is_alive())
		{
			return;
		}		// 原版 `TOD_ASSERT(mZombiePhase == PHASE_ZOMBIE_NORMAL)`：只对刚入场的普通状态生效，
		// 啃食 / 撑杆 / 定格中的僵尸不该被拽回墓碑重演一遍
		if (state != State.WALK)
		{
			Log.Warn($"墓碑：{definition?.id} 当前状态 {state} 不是走路，跳过出土");
			return;
		}
		float duration = seconds > 0.0f ? seconds : RISE_SECONDS;
		Position = at;
		_rise_left = duration;
		_rise_span = hold_underground ? Mathf.Min(duration, RISE_SPAN_SECONDS) : duration;
		_rise_hold = Mathf.Max(duration - _rise_span, 0.0f);
		_rise_depth = RISE_DEPTH;
		_rise_end_offset = 0.0f;
		state = State.RISE;
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		_apply_rise_offset(_rise_depth);
		_apply_rise_clip();
	}

	/// <summary>
	/// 正在从墓碑里往上爬
	/// </summary>
	public bool is_rising()
	{
		return state == State.RISE;
	}

	/// <summary>
	/// 从泳池水面里爬出来（原版 `Zombie::RiseFromGrave()` 的泳池分支）
	///
	/// 泳池 / 浓雾关的最后一波（原版 `Board::SpawnZombiesFromPool()`）走这一支，和陆地墓碑不同：
	///   · `mAltitude = -150`（不是 -200）、`mPhaseCounter = 50` —— 0.5 秒直线抬上来，**没有先埋一秒的前摇**；
	///   · 出水即 `mInPool = true`：套鸭子圈 + 水面波纹（原版那几句 `ReanimIgnoreClipRect` 就是把这几个部件放出来）；
	///   · 脚下炸一朵水花（原版 `PoolSplash(false)`：水环 + 水滴 + 水面碎花）并播 `plant_water`。
	///
	/// 差异：原版还往头 / 救生圈 / 外臂 / 内臂挂 `Zombie_seaweed` 水草粒子，
	/// 本作粒子不跟随骨架 track（挂在草坪层），未接。
	/// </summary>
	internal void rise_from_pool(Vector2 at)
	{
		if (state == State.DIE || !is_alive())
		{
			return;
		}
		Position = at;
		// 原版 `mInPool = true`：鸭子圈 / 波纹在这一拍就亮出来（不带进水声，水花声走自己的）
		enter_pool(false);
		_rise_left = RISE_POOL_SECONDS;
		_rise_span = RISE_POOL_SECONDS;
		_rise_hold = 0.0f;
		_rise_depth = RISE_POOL_DEPTH;
		// 原版泳池分支抬到 `mAltitude = -40`（不是 0）：出水后和普通下水僵尸一样半沉，
		// 这里把 40 记账到池子组件，避免它以为自己还浮在水面（`ZombiePoolComponent` 出土期间不接管）
		_rise_end_offset = RISE_POOL_SINK;
		pool?.adopt_altitude(-RISE_POOL_SINK);
		play_walk(0.0f);
		state = State.RISE;
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		_apply_rise_offset(_rise_depth);
		_apply_rise_clip();
		pool_splash();
		_play_pool_splash(WATER_EXIT_SOUND);
	}

	/// <summary>
	/// 推进升起：前 `_rise_hold` 秒埋在土里不动，最后 0.5 秒把画面线性抬回来，爬完回走路
	/// </summary>
	internal void _advance_rise(float delta)
	{
		_rise_left = Mathf.Max(_rise_left - delta, 0.0f);
		// 原版 `TodAnimateCurve(50, 0, mPhaseCounter, -200, 0)`：counter > 50 时钳在起点
		var span_left = Mathf.Clamp(_rise_left - _rise_hold, 0.0f, _rise_span);
		var progress = span_left / Mathf.Max(_rise_span, 0.001f);
		// 起点 `_rise_depth` → 终点 `_rise_end_offset`（陆地 0，泳池 40：原版 -150 → -40）
		_apply_rise_offset(Mathf.Lerp(_rise_end_offset, _rise_depth, progress));
		_apply_rise_clip();
		if (_rise_left <= 0.0f)
		{
			state = State.WALK;
			_apply_rise_offset(_rise_end_offset);
			// 水里不出影子（原版 `HasShadow()` 对 `mInPool` 也是 false）
			if (shadow != null && is_alive() && !_in_pool)
			{
				shadow.Visible = true;
			}
		}
	}

	/// <summary>
	/// 出土时裁掉地面以下那半截（原版 `DrawReanim()` 的 `g-&gt;SetClipRect()`）
	///
	/// 原版：`clipHeight = mBodyY + min(mPhaseCounter, 40)`、`aDrawHeight = 191 - clipHeight`，
	/// 折到世界坐标就是「裁在落点下方 `RISE_CLIP_BOTTOM`（脚底线），再往上让 0~40 px」——
	/// 地面那条线不随 `mAltitude` 走，所以这里直接用**世界 y**，不碰动画轨道。
	/// 爬完（`_rise_left &lt;= 0`）必须清掉，否则这只僵尸走进草坪也会一直缺一截脚。
	/// </summary>
	internal void _apply_rise_clip()
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		if (_rise_left <= 0.0f || state != State.RISE)
		{
			zombie_animator.clear_rise_clip();
			return;
		}
		float extra = Mathf.Min(_rise_left * LOGIC_TICKS_PER_SECOND, RISE_CLIP_EXTRA);
		zombie_animator.set_rise_clip(GlobalPosition.Y + RISE_CLIP_BOTTOM - extra);
	}

	/// <summary>
	/// 只挪画面（原版 `mAltitude` 影响 `GetDrawPos()`，不动逻辑坐标 / 影子）；
	/// 同一份下沉量写进 `_body_offset_y`，让碰撞框和画面一起走（原版 `mBodyY`）
	/// </summary>
	internal void _apply_rise_offset(float offset)
	{
		_body_offset_y = offset;
		if (animator == null)
		{
			return;
		}
		animator.Position = ZombieDef.get_draw_offset(id) + _scale_offset + _image_draw_offset
			+ new Vector2(0.0f, offset);
	}

	/// <summary>
	/// 纯绘制补偿（原版 `GetDrawPos()` 的 `mImageOffsetX/Y`）：只挪画面，**不进碰撞框**
	///
	/// 和 `set_visual_offset()` 的区别：后者是 `mAltitude` 折出来的 `mBodyY`，原版会把
	/// `mBodyY` 叠进 `GetZombieRect()` / `GetZombieAttackRect()`，所以碰撞框要跟着走；
	/// `mImageOffset` 原版只喂给绘制坐标，判定不读。海豚骑士的 ±70 / +50 全属于这一类。
	/// </summary>
	public void set_image_draw_offset(Vector2 offset)
	{
		_image_draw_offset = offset;
		_apply_rise_offset(_body_offset_y);
		_refresh_shadow_offset();
	}

	internal Vector2 get_image_draw_offset()
	{
		return _image_draw_offset;
	}

	/// <summary>
	/// 泳池的沉浮量（原版 `mAltitude` 取负 = 画面往下沉多少）：
	/// `ZombiePoolComponent` 每帧把 0 / 40 / 90 这类值传进来，碰撞框跟着走
	/// </summary>
	public void set_visual_offset(float offset)
	{
		_apply_rise_offset(offset);
	}

	/// <summary>
	/// 当前画面抬降量（`set_visual_offset()` 写进去的那个值；0 = 站地上，负数 = 悬空）
	/// </summary>
	internal float get_visual_offset()
	{
		return _body_offset_y;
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
		if (state == State.DIE || _vaulted)
		{
			return;
		}
		state = State.VAULT;
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		play_state(ANIM_VAULT, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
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
		if (_vaulted)
		{
			return;
		}
		_vaulted = true;
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.add_hidden_prefixes(VAULT_POLE_TRACKS);
		}
		ZombieParticles.drop_pole(this);
		if (shadow != null)
		{
			shadow.Visible = true;
		}
		if (walk != null)
		{
			walk.roll_default_speed();
		}
		play_walk(0.0f);
	}

	public bool has_vaulted()
	{
		return _vaulted;
	}

	#region 夜晚特殊动作

	/// <summary>
	/// 读报僵尸报纸破了：切暴走（走路 / 啃食换成 `*_nopaper`，头部换疯脸）
	/// </summary>
	public void set_newspaper_mad()
	{
		_newspaper_mad = true;
		if (animator is ZombieAnimator zombie_animator)
		{
			zombie_animator.set_texture_override("Anim_head1",
				AssetRegistry.get_texture(MAD_HEAD_TEXTURE));
		}
	}

	internal bool is_newspaper_mad()
	{
		return _newspaper_mad;
	}

	/// <summary>
	/// 读报看傻（原版 `PHASE_NEWSPAPER_MADDENING`）：播一次 `gasp` 停住，等组件看它播完
	/// </summary>
	public bool play_gasp()
	{
		state = State.STUN;
		_motion_hold = true;
		return play_state(ANIM_GASP, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 舞王 / 伴舞：太空步入场（24fps，原版 `anim_moonwalk`）
	/// </summary>
	public bool play_moonwalk()
	{
		state = State.WALK;
		_walk_role_override = ZombieDef.ROLE_MOONWALK;
		return play_state(ANIM_MOONWALK, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 舞王 / 伴舞：指天定格（原版 `anim_point`，播一次停住）
	/// </summary>
	public bool play_point()
	{
		state = State.STUN;
		_motion_hold = true;
		return play_state(ANIM_POINT, false, false, AnimationStateMachine.NO_SPEED,
			TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 舞王 / 伴舞：舞蹈里的走步段（原版 `anim_walk`，18fps 再按 `_ground` 精算）
	/// </summary>
	public bool play_dance_walk()
	{
		state = State.WALK;
		_walk_role_override = ZombieDef.ROLE_WALK;
		return play_state(ANIM_WALK, false, false, AnimationStateMachine.NO_SPEED, 0.1f);
	}

	/// <summary>
	/// 舞王 / 伴舞：舞蹈里的举手段（原版 `anim_armraise`，18fps）
	/// </summary>
	public bool play_dance_raise()
	{
		state = State.WALK;
		_walk_role_override = ZombieDef.ROLE_WALK;
		return play_state(ANIM_ARMRAISE, false, false, AnimationStateMachine.NO_SPEED, 0.1f);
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
		if (is_boss())
		{
			return new Rect2();
		}
		// 原版蹦极的攻击框是 `Rect(0,0,0,0)`：任何相位都不会「啃」，判定一律空
		if (definition != null && definition.is_bungee())
		{
			return new Rect2();
		}
		// 按实例写过的 `mZombieAttackRect`（跳跳崩断后 `(20,17,50,115)`）优先于数据表
		if (_attack_rect_override.Size != Vector2.Zero)
		{
			Rect2 override_rect = _attack_rect_override;
			if (is_walking_backwards())
			{
				override_rect.Position = new Vector2(
					_body_width() - override_rect.Position.X - override_rect.Size.X,
					override_rect.Position.Y);
			}
			override_rect.Position = new Vector2(override_rect.Position.X,
				override_rect.Position.Y + _body_offset_y);
			return override_rect;
		}
		Rect2 rect;
		if (state == State.VAULT)
		{
			rect = AIRBORNE_ATTACK_RECT;
		}
		else if (definition != null && definition.is_pole_vaulter() && !_vaulted)
		{
			rect = is_bowling_level ? BOWLING_VAULT_ATTACK_RECT : definition.vault_rect;
		}
		else if (pool != null && (pool.is_swimming_phase() || pool.is_down_from_eat()))
		{
			// 原版沉回去那一段仍沿用泳姿的 `Rect(-5, 0, 55, 115)`
			rect = SNORKEL_POOL_ATTACK_RECT;
		}
		else if (dolphin != null)
		{
			rect = dolphin.is_jumping() ? AIRBORNE_ATTACK_RECT : dolphin.get_attack_rect();
		}
		else if (_airborne && definition != null && definition.air_attack_rect.Size != Vector2.Zero)
		{
			rect = definition.air_attack_rect;
		}
		else if (definition != null && definition.attack_rect.Size != Vector2.Zero)
		{
			rect = definition.attack_rect;
		}
		else
		{
			rect = ZombieEatComponent.ATTACK_RECT;
		}
		if (is_walking_backwards())
		{
			rect.Position = new Vector2(_body_width() - rect.Position.X - rect.Size.X, rect.Position.Y);
		}
		rect.Position = new Vector2(rect.Position.X, rect.Position.Y + _body_offset_y);
		return rect;
	}

	/// <summary>
	/// 原版 `mWidth`：普通 120，巨人 / 红眼 180（镜像中线用）
	/// </summary>
	internal float _body_width()
	{
		if (definition != null && definition.is_gargantuar())
		{
			return GARGANTUAR_BODY_WIDTH;
		}
		return ZOMBIE_BODY_WIDTH;
	}

	/// <summary>
	/// 原版「这段动画按 [param fps] 帧/秒 播」折成本作 `play()` 的倍率 —— 除的是**这段资源自己**的帧率
	///
	/// R2GA 按各 `.reanim` 头的 `<fps>` 烘关键帧（普通僵尸 12、矿工 16、雪人 20、舞王 24、冰车 30），
	/// 所以不能一律除 `REANIM_FPS`：冰车的 `drive` 是按 30 fps 烘的，除 12 会快 2.5 倍
	/// （13 帧的摇摆循环 0.4 秒转一圈，原版是 1.083 秒）。见 `ReanimAnimator.get_native_frame_rate()`。
	/// </summary>
	internal float _anim_rate_for(StringName anim_name, float fps)
	{
		float native = animator != null ? animator.get_native_frame_rate(anim_name) : REANIM_FPS;
		return fps / Mathf.Max(native, 1.0f);
	}

	/// <summary>
	/// 走路动画倍率：原版 `Zombie::UpdateAnimSpeed()`
	///
	/// 走路动画带 `_ground` 轨道时（普通 / 旗帜 / 撑杆跳…全部都是），帧率由 `mVelX` 反算
	/// （`ZombieWalkComponent.get_anim_rate()`），和行走速度吃同一份轨道数据；没有轨道时才退回
	/// `mAnimTicksPerFrame`（数据表给了就用，没给走 `PickRandomSpeed()` 的默认分支：
	/// `mVelX &lt; 0.3` 走 12 tick/帧，否则 15）。冰冻再砍半。
	/// </summary>
	internal float _walk_anim_speed()
	{
		// 原版 `UpdateAnimSpeed()` 开头：`IsImmobilizied()`（冰封 / 黄油）或大蒜恶心脸没摘之前
		// 一律 `ApplyAnimRate(0)`。**必须先判**：走路位移是拿 `_ground` 轨道这一帧走了多少算的，
		// 倍率不归零的话动画照走、僵尸就带着冰块往前飘（冰封 / 黄油都靠这一句定住）
		if (is_frozen() || is_buttered() || is_yucky())
		{
			return 0.0f;
		}
		// 泳姿固定 12fps（原版 `PHASE_SNORKEL_WALKING_IN_POOL` 走 `mOriginalAnimRate`，不吃冰冻）
		if (is_swimming())
		{
			return _role_anim_rate(get_walk_role(), SWIM_ANIM_RATE);
		}
		// 冰车：原版 `ZombieInitialize()` 是 `PlayZombieReanim("anim_drive", ..., 12.0f)`，而
		// `UpdateAnimSpeed()` 对它一句都不改 —— 它没有 `_ground` 轨道（走 `mVelX` 位移那一支），
		// 也不在「按 `mOriginalAnimRate` 走」的白名单里，所以车速再慢动画也是恒 12 fps。
		// 注意这段资源是按 `<fps>30</fps>` 烘的：倍率要除 30，播出来才是原版那 12 帧/秒
		//（`drive` 只有 13 帧，原版一循环 = 13/12 = 1.083 秒，轮子是原地来回摆 ±10°，不是整圈转）。
		if (definition != null && definition.is_zamboni())
		{
			StringName drive = animator != null ? animator.resolve_role_name(get_walk_role()) : new StringName("");
			return _anim_rate_for(drive, ZombieZamboniComponent.DRIVE_ANIM_FPS);
		}
		// 投石车：原版初始化 `PlayZombieReanim("anim_walk", ..., 5.5f)`，打完 20 发后是 `6.0f`；
		// 两条都是硬编码，不走 `_ground` 轨道反算
		if (definition != null && definition.is_catapult())
		{
			float catapult_rate = (catapult != null && catapult.get_ammo() < ZombieCatapultComponent.AMMO) ? 6.0f : 5.5f;
			return _role_anim_rate(get_walk_role(), catapult_rate);
		}
		float rate = walk != null ? walk.get_anim_rate() : 0.0f;
		if (rate <= 0.0f)
		{
			float mvelx = walk != null ? walk.speed : ZombieDef.DEFAULT_WALK_SPEED_MIN;
			float ticks_per_frame = WALK_TICKS_PER_FRAME_SLOW;
			// 原版 `StartMindControlled()` 把 `mAnimTicksPerFrame` 统一定成 18：
			// 没有 ground 轨道的角色（橄榄球 / 巨人这类）也按 18 走，而不是各自数据表那一档
			if (mind_controlled)
			{
				ticks_per_frame = MIND_CONTROL_ANIM_TICKS;
			}
			else if (definition != null && definition.ticks_per_frame > 0)
			{
				ticks_per_frame = (float)definition.ticks_per_frame;
			}
			else if (mvelx >= 0.3f)
			{
				ticks_per_frame = WALK_TICKS_PER_FRAME_FAST;
			}
			rate = LOGIC_TICKS_PER_SECOND / ticks_per_frame;
		}
		if (is_moving_at_chilled_speed())
		{
			// 原版 `ApplyAnimRate()`：`IsMovingAtChilledSpeed()` 为真时整条动画倍率减半
			rate *= 0.5f;
		}
		// 除的是这段走路动画**自己**的帧率（舞王 / 伴舞 24fps、矿工 16、雪人 20），不是 `REANIM_FPS`
		return _role_anim_rate(get_walk_role(), rate);
	}

	/// <summary>
	/// 啃食动画倍率：原版普通僵尸吃的时候是固定 36 fps（冰冻减半）；
	/// 撑杆跳在 `UpdateAnimSpeed()` 里单独一条分支，是 20 fps（数据表 `eat_rate`）
	/// </summary>
	internal float _eat_anim_speed()
	{
		// 原版 `UpdateAnimSpeed()` 的 `IsImmobilizied()` 门：冰封 / 黄油 / 大蒜恶心期间定格
		if (is_frozen() || is_buttered() || is_yucky())
		{
			return 0.0f;
		}
		float rate = EAT_ANIM_RATE;
		if (definition != null && definition.eat_rate > 0.0f)
		{
			rate = definition.eat_rate;
		}
		// 原版啃食倍率同样过 `ApplyAnimRate()`，舞王全组的寒冷口径
		// 除的是这段啃食动画**自己**的帧率（舞王 / 伴舞 24fps），除 12 会啃快一倍
		float fps = rate * (is_moving_at_chilled_speed() ? 0.5f : 1.0f);
		return _role_anim_rate(_state_eat_role(), fps);
	}

	/// <summary>
	/// 啃食动画里的两个咬合时间点：默认 0.14 / 0.68，撑杆跳 0.38 / 0.80（数据表 `chew_phases`）
	/// </summary>
	public Godot.Collections.Array<float> get_chew_phases()
	{
		if (definition != null && definition.chew_phases.Count > 0)
		{
			return definition.chew_phases;
		}
		return ZombieEatComponent.CHEW_EVENT_PHASES;
	}

	/// <summary>
	/// 原版 `mAnimRate`（帧/秒）折成 `play()` 倍率：先拿角色对应的完整动画名，再除**这段资源自己**的帧率
	///
	/// 不能一律除 `REANIM_FPS`（12）：舞王 / 伴舞的 `.reanim` 头是 `&lt;fps&gt;24&lt;/fps&gt;`，R2GA 照 24 烘，
	/// 除 12 会让舞王全组的走 / 啃 / 倒地动画快一倍 —— 走路位移是拿 `_ground` 逐帧差算的，
	/// 动画快一倍世界速度也跟着快一倍（舞王会把伴舞甩开、咀嚼声、脚步都乱）。
	/// 12fps 的资源（普通僵尸等）算出来仍是原值，行为不变；矿工 16 / 雪人 20 一并算对。
	/// </summary>
	internal float _role_anim_rate(StringName role, float fps)
	{
		if (animator == null)
		{
			return fps / REANIM_FPS;
		}
		float native = animator.get_native_frame_rate(animator.resolve_role_name(role));
		return fps / Mathf.Max(native, 1.0f);
	}

	/// <summary>
	/// 倒地动画倍率：原版 `PlayDeathAnim()` 的 `aDeathAnimRate`（默认 24~30 fps）
	///
	/// 除的是**倒地动画自己**的帧率：舞王 / 伴舞资源按 24fps 烘，除 12 会倒快一倍
	/// </summary>
	internal float _die_anim_speed(StringName role = default)
	{
		if (role.ToString().Length == 0)
		{
			role = ZombieDef.ROLE_DIE;
		}
		return _role_anim_rate(role, get_death_anim_rate());
	}

	/// <summary>
	/// 这次倒地该用多少 fps：数据表给了按类型，没给就照原版在 24~30 里随机抽
	/// </summary>
	internal float get_death_anim_rate()
	{
		if (definition != null && definition.death_rate > 0.0f)
		{
			return definition.death_rate;
		}
		return (float)GD.RandRange(DEATH_ANIM_RATE_MIN, DEATH_ANIM_RATE_MAX);
	}

	/// <summary>
	/// 动画倍率变了（冰冻开始 / 结束）：按当前状态重算倍率写进播放器，**不重播**
	///
	/// 原版 `ApplyAnimRate()` 只换 `mAnimRate`，`mAnimTime` 原地继续：走路循环走到一半被冻住，
	/// 后面那半圈直接按半速走完。走 `replay()` 会把动画拉回第 0 帧（看着像「减速时闪了一下」），
	/// 还会把啃食的咬合相位打乱（`ZombieChewEffect` 那两声音效跟着相位走）。
	/// 只动走 / 吃两段：跳跃与倒地中途改倍率会打乱各自的计时。
	/// </summary>
	internal void _refresh_anim_speed()
	{
		if (anim_state == null)
		{
			return;
		}
		if (!(anim_state.is_in_state(ANIM_WALK) || anim_state.is_in_state(ANIM_EAT)))
		{
			return;
		}
		anim_state.refresh_speed();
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
	internal bool mow_down()
	{
		if (!is_alive() || _mowed || is_boss())
		{
			return false;
		}
		set_death_cause("mower");
		if (_mow_vehicle_explodes())
		{
			return true;
		}
		if (_mow_puffs_instead_of_rolling())
		{
			_mow_with_puff();
			return true;
		}
		_begin_mow();
		return true;
	}

	/// <summary>
	/// 原版 `MowDown()` 头两支：投石车 / 冰车 —— 车炸了，驾驶位上的僵尸跟着 `DieWithLoot()`
	/// </summary>
	internal bool _mow_vehicle_explodes()
	{
		if (definition == null)
		{
			return false;
		}
		bool zamboni = definition.is_zamboni();
		if (!zamboni && !definition.is_catapult())
		{
			return false;
		}
		_mowed = true;
		state = State.MOWERED;
		_stop_actions_for_mow();
		// 原版 `MowDown()` 那两支都是「粒子 + `FOLEY_EXPLOSION`」成对出现（10326 / 10334），
		// 爆炸声由 `vehicle_explosion()` 里一起播（别在这里再补一次，会叠成两声）
		ZombieParticles.vehicle_explosion(this, zamboni);
		request_loot();
		die(DeathMethods.CRUSH);
		return true;
	}

	/// <summary>
	/// 原版 `MowDown()` 里那串「不能翻滚」的相位 / 类型（`PHASE_ZOMBIE_DYING` 与僵王在外层已经挡掉）
	/// </summary>
	internal bool _mow_puffs_instead_of_rolling()
	{
		if (_burned || state == State.VAULT || state == State.RISE)
		{
			return true;
		}
		if (is_in_pool() || is_flying())
		{
			return true;
		}
		// 原版 `MowDown()` 的 puff 名单里**没有** `IsBouncingPogo()`：跳跳被碾照样
		// `PogoBreak(0U)` → `REANIM_LAWN_MOWERED_ZOMBIE` 翻滚（见 `_begin_mow()`）
		if (bungee != null)
		{
			return true;
		}
		if (bobsled != null && bobsled.has_sled())
		{
			return true;
		}
		if (definition == null)
		{
			return false;
		}
		return definition.is_gargantuar() || definition.is_digger() || definition.is_imp()
			|| definition.is_yeti() || definition.is_dolphin_rider();
	}

	/// <summary>
	/// 白烟支路：不翻滚，白烟 + 灰云 + 甩件，当帧就消失（原版 `DieWithLoot()`）
	/// </summary>
	internal void _mow_with_puff()
	{
		_mowed = true;
		state = State.MOWERED;
		clear_yuck();
		_stop_actions_for_mow();
		_freeze_shadow_in_place();
		ZombieParticles.mow_puff(this);
		if (!is_in_pool())
		{
			_drop_gear_for_mow();
			_drop_mow_parts();
		}
		request_loot();
		die(DeathMethods.CRUSH);
	}

	/// <summary>
	/// 起翻滚（`mow_down()` 与直接 `die(DeathMethods.CRUSH)` 共用）：停行为 → 清黄油 → 打飞盾 / 盔 / 旗 → 计帧
	/// </summary>
	internal void _begin_mow()
	{
		_mowed = true;
		state = State.MOWERED;
		clear_yuck();
		_stop_actions_for_mow();
		_clear_butter_for_mow();
		_drop_gear_for_mow();
		// 跳跳的 `PogoBreak()` 里带一句 `StartWalkAnim(0)`，本作的 `play_walk()` 会顺手把
		// `State` 写回 `WALK`，把上面那句 MOWERED 顶掉。原版 `MowDown()` 是**先** PogoBreak、
		// **后**写 `PHASE_ZOMBIE_MOWERED`（相位只有一个，不会被覆盖），所以这里按原版顺序补回：
		// 漏了它 `_Process()` 就不进 `_advance_mowed()` —— 跳跳被碾后既不翻滚也不死，
		// 还按 PogoBreak 重抽的步速继续往前走，最后自己走进房子判负。
		state = State.MOWERED;
		if (walk != null)
		{
			walk.passive = true;
		}
		_freeze_shadow_in_place();
		_mow_elapsed = 0.0f;
		_mow_start_pos = Position;
		_mow_start_scale = Scale;
		request_loot();
	}

	/// <summary>
	/// 被碾时把所有还在走的组件停住（原版切相位后 `UpdateZombie*()` 全部分支都不再跑）
	/// </summary>
	internal void _stop_actions_for_mow()
	{
		if (walk != null)
		{
			walk.passive = true;
		}
		if (eat != null)
		{
			eat.SetProcess(false);
		}
		if (vault != null)
		{
			vault.SetProcess(false);
		}
		if (hit_flash != null)
		{
			hit_flash.SetProcess(false);
		}
		Node[] components = { digger, bungee, balloon, bobsled, dolphin, pogo, imp };
		foreach (Node component in components)
		{
			if (component != null)
			{
				component.SetProcess(false);
			}
		}
	}

	/// <summary>
	/// 原版 `MowDown()` 在起翻滚前先把身上的黄油摘掉（`mButteredCounter = 0`）
	/// </summary>
	internal void _clear_butter_for_mow()
	{
		if (!is_buttered())
		{
			return;
		}
		_butter_left = 0.0f;
		_butter_hold = false;
		_show_butter(false);
		if (animator != null)
		{
			animator.SetFrozen(false);
		}
	}

	/// <summary>
	/// 原版翻滚只改本体 reanim 的 overlay，`mPosX` 不动 —— 影子（`DrawShadow()` 按 `mPosX` 画）
	/// 留在被碾的位置，不跟着身体滚。本作翻滚改的是节点 transform，影子是子节点会被一起带走，
	/// 所以这里把它提到世界坐标定住（`top_level`：位置 / 旋转 / 缩放都不再跟父节点）。
	/// </summary>
	internal void _freeze_shadow_in_place()
	{
		if (shadow == null)
		{
			return;
		}
		Transform2D world = shadow.GlobalTransform;
		shadow.TopLevel = true;
		shadow.GlobalTransform = world;
	}

	/// <summary>
	/// 原版 `MowDown()` 在起翻滚前先 `DropShield(0)` / `DropHelm(0)` / `DropFlag()` / `PogoBreak(0)`：
	/// 盾和头盔带粒子飞出去落地，不跟身体一起翻。只对**真戴着**的那层调，`_drop_shield()` 会无条件改门手臂的显隐。
	/// </summary>
	internal void _drop_gear_for_mow()
	{
		_drop_armor();
		_drop_flag_for_mow();
		_break_pogo_for_mow();
	}

	/// <summary>
	/// 防具脱手（原版 `DropShield()` / `DropHelm()`）：盾按种类恢复手臂、盔藏掉并露出头发，
	/// 两样都带掉落粒子。只对**真戴着**的那层调 —— `_drop_shield()` 会无条件改门手臂的显隐。
	/// </summary>
	internal void _drop_armor()
	{
		if (definition == null)
		{
			return;
		}
		if (shield_health > 0 && definition.shield_kind != "")
		{
			int shield_index = _damage_index(shield_health, shield_max_health);
			shield_health = 0;
			_drop_shield(shield_index);
		}
		if (helmet_health > 0 && definition.helmet_kind != ""
			&& (definition.is_nut_helmet() || get_gear_track(definition.helmet_kind) != ""))
		{
			// 雪橇车的 `bobsled` 盔原版走 `BobsledCrash()`（拆队），不是普通的藏件 + 粒子，
			// 那条机制还没接；这里先跳过，别把雪橇盔当普通头盔摘掉。
			int helm_index = _damage_index(helmet_health, helmet_max_health);
			helmet_health = 0;
			_drop_helm(helm_index);
		}
	}

	/// <summary>
	/// 旗杆脱手（原版 `DropFlag()`）：旗子先甩出去，再把杆从手上摘掉
	/// </summary>
	internal void _drop_flag_for_mow()
	{
		if (definition == null || !definition.has_flag_pole())
		{
			return;
		}
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null || !zombie_animator.has_flag_pole())
		{
			return;
		}
		ZombieParticles.drop_flag(this);
		zombie_animator.release_flag_pole();
	}

	/// <summary>
	/// 弹簧棒崩断（原版 `MowDown()` 先 `PogoBreak(0)`）：被碾的跳跳不弹了，棒子脱脚飞出去
	///
	/// `PogoBreak()` 除了掉棒还会把相位切回普通行走、清掉 `mHasObject`、把两个框改回普通尺寸；
	/// 随后 `MowDown()` 才把相位改成 `MOWERED`。这里照同一顺序走一次，别只停组件。
	/// </summary>
	internal void _break_pogo_for_mow()
	{
		if (pogo == null || !pogo.is_bouncing())
		{
			return;
		}
		pogo.break_for_mow();
		ZombieParticles.pogo_break(this);
	}

	/// <summary>
	/// 被碾掉的头 / 胳膊（原版 `DropHead()` / `DropArm()` 在 `PHASE_ZOMBIE_MOWERED` 时换成
	/// `PARTICLE_MOWERED_ZOMBIE_HEAD` / `_ARM`：往车后上方甩，落地再滚）
	/// </summary>
	internal void _drop_mow_parts()
	{
		if (_has_head)
		{
			_has_head = false;
			_add_hidden_prefixes(LOST_HEAD_PREFIXES);
			ZombieParticles.mowered_head(this);
		}
		ZombieParticles.mowered_arm(this);
	}

	internal void _advance_mowed(float delta)
	{
		_mow_elapsed += delta;
		float progress = Mathf.Clamp(_mow_elapsed / MOW_FRAME_SECONDS, 0.0f,
			(float)(MOW_OFFSETS.Count - 1));
		int index = (int)Mathf.Floor(progress);
		int next_index = Math.Min(index + 1, MOW_OFFSETS.Count - 1);
		float weight = progress - (float)index;
		Position = _mow_start_pos + MOW_OFFSETS[index].Lerp(MOW_OFFSETS[next_index], weight);
		Rotation = Mathf.Lerp(MOW_ROTATIONS[index], MOW_ROTATIONS[next_index], weight);
		Vector2 from_scale = MOW_SCALES[index];
		Vector2 to_scale = MOW_SCALES[next_index];
		Scale = new Vector2(
			_mow_start_scale.X * Mathf.Lerp(from_scale.X, to_scale.X, weight),
			_mow_start_scale.Y * Mathf.Lerp(from_scale.Y, to_scale.Y, weight));
		if (_mow_elapsed >= MOW_FRAME_SECONDS * (float)MOW_OFFSETS.Count)
		{
			if (!is_in_pool())
			{
				_drop_mow_parts();
			}
			if (is_alive())
			{
				die(DeathMethods.CRUSH);
			}
			else
			{
				_dispose();
			}
		}
	}

	internal bool is_mowed()
	{
		return _mowed;
	}

	#endregion

	#region 冰冻

	/// <summary>
	/// 冰冻（原版 `ApplyChill()`）：走路 / 啃食速度与动画都砍半；普通减速 10 秒，冰陷阱（冰川菇 /
	/// 冰面）走 `ICE_TRAP_CHILL_SECONDS` = 20 秒，重复命中刷新时长
	///
	/// 首次命中才做表现（原版只在 `mChilledCounter == 0` 那一支里播 `FOLEY_FROZEN`、
	/// 把三层受击计数写成 25）；还在冷状态里再挨一发只刷新时长，不重播音效 / 不重新闪白。
	/// </summary>
	public void apply_chill(float seconds = CHILL_SECONDS)
	{
		if (seconds <= 0.0f || !can_be_chilled())
		{
			return;
		}
		if (is_chilled())
		{
			_chill_left = Mathf.Max(_chill_left, seconds);
			return;
		}
		_chill_left = seconds;
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(FROZEN_FOLEY));
		if (hit_flash != null)
		{
			hit_flash.flash_all();
		}
		_set_ice_tint(true);
		_refresh_anim_speed();
	}

	/// <summary>
	/// 原版 `Zombie::CanBeChilled()`：倒下 / 被碾途中 / 冰车不吃减速。
	///
	/// 类型门槛交给组件（`IZombieChillGate`）：僵王只有低头三相位可吃、矿工在地下 / 出土中不吃、
	/// 小丑炸盒中不吃、蹦极没进可打段不吃。原版剩的「舞者升起」本作未移植，不写在这里；
	/// 「冰车不吃」走数据标签（`ZombieDef.TAG_NO_CHILL`）。
	/// </summary>
	public bool can_be_chilled()
	{
		if (!is_alive() || state == State.MOWERED || mind_controlled)
		{
			return false;
		}
		for (int i = 0; i < _chill_gates.Count; i++)
		{
			if (!_chill_gates[i].can_be_chilled())
			{
				return false;
			}
		}
		return definition == null || !definition.has_tag(ZombieDef.TAG_NO_CHILL);
	}

	/// <summary>
	/// 登记一个「冻 / 减速门槛」组件（装配时本类调，组件自己不知道被谁问）
	/// </summary>
	internal void add_chill_gate(IZombieChillGate gate)
	{
		if (gate != null && !_chill_gates.Contains(gate))
		{
			_chill_gates.Add(gate);
		}
	}

	/// <summary>
	/// 被冰川菇冰封（原版 `Zombie::HitIceTrap()`）：长减速 + 冻住 4~6 秒 + 20 伤害
	///
	/// 原版：`ApplyChill(true)`（`mChilledCounter = max(2000, ...)`，即 20 秒）→ 已在减速中冻
	/// 300~400 tick，否则 400~600 tick；水里固定 300；然后 `TakeDamage(20, 1U)`（不经护盾）。
	/// </summary>
	internal void hit_ice_trap()
	{
		if (!is_alive())
		{
			return;
		}
		bool was_cold = is_chilled() || is_frozen();
		apply_chill(ICE_TRAP_CHILL_SECONDS);
		if (!can_be_frozen())
		{
			return;
		}
		float seconds;
		if (_in_pool)
		{
			seconds = 3.0f;
		}
		else if (was_cold)
		{
			seconds = (float)GD.RandRange(3.0f, 4.0f);
		}
		else
		{
			seconds = (float)GD.RandRange(4.0f, 6.0f);
		}
		_freeze_left = Mathf.Max(_freeze_left, seconds);
		if (animator != null)
		{
			animator.SetFrozen(true);
		}
		_show_ice_trap();
		_set_ice_tint(true);
		_refresh_anim_speed();
		take_damage(DamageKeys.create(20, null, (int)DamageFlag.BYPASSES_SHIELD,
			DamageKeys.TYPE_NORMAL));
	}

	/// <summary>
	/// 冰川菇把池面冻住时走进水格（原版 `CheckForPool()` 的 `mBoard->mIceTrapCounter &gt; 0` 分支）：
	/// **不进水**，把板上剩余时间抄给 `mIceTrapCounter` + `ApplyChill(true)`（没有伤害），
	/// 僵尸就站在冰面上被冻住；板上计时归零后它才继续沉进水里。
	///
	/// 原版每 tick 是**直接赋值**（不是取 max）：水面化开那一拍僵尸的计数器刚好也清零，同步解冻。
	/// </summary>
	public void freeze_on_ice(float seconds)
	{
		if (!is_alive())
		{
			return;
		}
		apply_chill(ICE_TRAP_CHILL_SECONDS);
		bool started = !is_frozen();
		_freeze_left = Mathf.Max(seconds, 0.0f);
		if (started && _freeze_left > 0.0f)
		{
			if (animator != null)
			{
				animator.SetFrozen(true);
			}
			_show_ice_trap();
			_set_ice_tint(true);
			_refresh_anim_speed();
		}
	}

	/// <summary>
	/// 冰封到点（原版 `RemoveIceTrap()` + `AddAttachedParticle(75, 106, PARTICLE_ICE_TRAP_RELEASE)`）：
	/// 化冻、碎冰四溅，再恢复动画倍率；寒意没退就继续挂着蓝白染色
	/// </summary>
	internal void _release_ice_trap()
	{
		_hide_ice_trap();
		ZombieParticles.ice_trap_release(this);
		// 原版解冻后倍率由 `UpdateAnimSpeed()` 重算；大蒜 170 tick 前它仍会压成 0
		if (animator != null && !_yuck_holds_anim())
		{
			animator.set_frozen(false);
		}
		_set_ice_tint(is_chilled());
		_refresh_anim_speed();
	}

	/// <summary>
	/// 挂上冰封的两层冰块（原版 `DrawIceTrap()`，`Update()` 里 `mIceTrapCounter &gt; 0` 时前后各画一遍）
	///
	/// 原版口径：泳池里的、僵王都不画；摆位默认 `(mX+46, mBodyY+92)`、缩放 1，
	/// 撑杆跳 / 巨人 / 蹦极 / 矿工 / 投石车 / 气球各写在自己的数据条目里
	/// （`ZombieDef.ice_trap_offset` / `ice_trap_scale`）。
	/// 锚点跟着缩放走（1 倍左上角、放大居中，见下方注释），冰块也不随 `mScaleZombie` 缩放。
	/// </summary>
	internal void _show_ice_trap()
	{
		if (animator == null || _in_pool || is_boss())
		{
			return;
		}
		_ensure_ice_trap();
		if (_ice_trap_back == null || _ice_trap_front == null)
		{
			return;
		}
		Vector2 offset = definition != null ? definition.ice_trap_offset : new Vector2(46.0f, 92.0f);
		float extra_scale = definition != null ? definition.ice_trap_scale : 1.0f;
		/* 原版 `DrawIceTrap()` 两档走的是**两套锚点**：
		   · `aScale == 1` → `TodDrawImageScaledF` 抄近路调 `DrawImageF`，贴图**左上角**落在 (x, y)；
		   · `aScale != 1`（巨人 1.6 / 蹦极 1.2）→ 走 `TodBltMatrix`，贴图**中心**落在 (x, y)。
		   一律居中会让默认那档整体偏左上半个贴图（54x30 → 差 27 / 15 px），冰块就跑到小腿上；
		   一律左上又会把巨人 / 蹦极的冰块甩到右下。按缩放分开设才是原版位置。 */
		bool centered = !Mathf.IsEqualApprox(extra_scale, 1.0f);
		Vector2 scale = Vector2.One * extra_scale;
		_ice_trap_back.Centered = centered;
		_ice_trap_back.Position = offset;
		_ice_trap_back.Scale = scale;
		_ice_trap_back.Visible = true;
		_ice_trap_front.Centered = centered;
		_ice_trap_front.Position = offset;
		_ice_trap_front.Scale = scale;
		_ice_trap_front.Visible = true;
	}

	/// <summary>
	/// 化冻时摘掉两层冰块（原版 `RemoveIceTrap()` 之后就不再画）
	/// </summary>
	internal void _hide_ice_trap()
	{
		if (_ice_trap_back != null)
		{
			_ice_trap_back.Visible = false;
		}
		if (_ice_trap_front != null)
		{
			_ice_trap_front.Visible = false;
		}
	}

	/// <summary>
	/// 首次冰封时才建冰块节点：挂在 animator 下，跟着 `set_image_draw_offset()` / 出土下沉一起走；
	/// 后层 `ZIndex = -1`、前层 `+1`，正好卡在身体 reanim 的前后
	/// </summary>
	internal void _ensure_ice_trap()
	{
		if (_ice_trap_back != null || animator == null)
		{
			return;
		}
		_ice_trap_back = _make_ice_trap_sprite("res://pak/images/icetrap2.png", -1, "IceTrapBack");
		_ice_trap_front = _make_ice_trap_sprite("res://pak/images/icetrap.png", 1, "IceTrapFront");
	}

	private Sprite2D _make_ice_trap_sprite(string texture_path, int z, string node_name)
	{
		var sprite = new Sprite2D();
		sprite.Name = node_name;
		sprite.Texture = AssetRegistry.get_texture(texture_path);
		// 锚点由 `_show_ice_trap()` 按该体型的缩放决定（原版 1 倍走左上角、放大才走中心）
		sprite.Centered = false;
		sprite.ZIndex = z;
		sprite.Visible = false;
		animator.AddChild(sprite);
		return sprite;
	}

	/// <summary>
	/// 能不能被冻成冰块（原版 `CanBeFrozen()`：先过 `CanBeChilled()`；倒下 / 冰车不行；被策反的也不吃）
	/// </summary>
	public bool can_be_frozen()
	{
		if (mind_controlled || !is_alive() || state == State.MOWERED)
		{
			return false;
		}
		if (!can_be_chilled())
		{
			return false;
		}
		// 冻住比减速多一层：跳跳弹跳中不吃冰封（原版 `IsBouncingPogo()`，由组件自答）
		for (int i = 0; i < _chill_gates.Count; i++)
		{
			if (!_chill_gates[i].can_be_frozen())
			{
				return false;
			}
		}
		return definition == null || !definition.has_tag(ZombieDef.TAG_NO_FREEZE);
	}

	public bool is_frozen()
	{
		return _freeze_left > 0.0f;
	}

	/// <summary>
	/// 被迷糊菇策反：换阵营、掉头朝右，慢慢走、开始啃僵尸（原版 `StartMindControlled()`）
	///
	/// 顺序照原版：`SOUND_MINDCONTROLLED` → 换阵营 / 紫色 / 掉头 / 0.17 速 →
	/// 舞王与伴舞互相摘关系 → 雪人当场掉 4 钻 → 最后交给关卡判「是不是最后一只」。
	/// 原版**不**清寒冷 / 冰冻计数，这里也不清。
	/// </summary>
	public void start_mind_controlled()
	{
		if (mind_controlled)
		{
			return;
		}
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(MIND_CONTROL_SOUND));
		mind_controlled = true;
		set_faction(Faction.PLANT);
		if (animator != null)
		{
			animator.SetBodyTint(MIND_CONTROL_TINT);
		}
		set_facing(1);
		if (walk != null)
		{
			walk.speed = MIND_CONTROL_SPEED;
			walk.passive = false;
		}
		if (state == State.EAT)
		{
			stop_eating();
		}
		if (eat != null)
		{
			eat.forget_target();
		}
		// 原版把 `mFollowerZombieID[]`（舞王）和 `mRelatedZombieID`（伴舞）互相清掉
		if (dancer != null)
		{
			dancer.detach_all_backups();
		}
		if (backup_dancer != null)
		{
			backup_dancer.detach_leader();
		}
		if (definition != null && definition.has_tag(ZombieDef.TAG_LOOT_ON_MIND_CONTROL))
		{
			request_loot("mind_control");
		}
		_refresh_anim_speed();
		// 原版 `AnimateChewSound()` 紧接着 `TrySpawnLevelAward()`：
		// 策反掉的正好是最后一只敌方僵尸 → 当场判胜、奖励落在这只脚下
		if (_callable_valid(level_award_service))
		{
			level_award_service.Call(this);
		}
	}

	public bool is_mind_controlled()
	{
		return mind_controlled;
	}

	/// <summary>
	/// 只翻画面、不翻走位（原版 `DrawZombie()` 里的 `anOpposite`）
	///
	/// 舞王太空步是「画朝右、人朝左」，原版只改绘制矩阵、`mFacing` 不动；本作 `facing` 同时决定
	/// 行走组件往哪边走（`_forward_sign()`），所以不能拿 `set_facing()` 兼职，否则舞王一入场就往右走。
	/// </summary>
	public void set_draw_mirror(bool mirrored)
	{
		if (animator != null)
		{
			animator.set_facing_left(mirrored);
		}
		// 影子**不吃**这一翻：原版 `DrawShadow()` 只读 `IsWalkingBackwards()`，
		// 舞王太空步那种「画朝右、人朝左」的 `anOpposite` 不改影子偏移 —— 跟着翻会把影子
		// 甩到脚下左边 100 多像素。影子只跟 `is_walking_backwards()`（魅惑 / 矿工出土 / 雪人逃跑）。
		if (shadow != null)
		{
			shadow.set_backwards(is_walking_backwards());
		}
	}

	/// <summary>
	/// 按当前 `facing` 重新应用镜像（撤掉 [method set_draw_mirror] 的临时翻转时用）
	/// </summary>
	public void refresh_facing_mirror()
	{
		_apply_facing();
	}

	/// <summary>
	/// 召唤出来的同类直接带上老大的阵营（原版 `SummonBackupDancer()` 里
	/// `aZombie->mMindControlled = mMindControlled`）
	///
	/// 和 [method start_mind_controlled] 的区别：原版这里只是**拷标志**，不放 `mindcontrolled.ogg`、
	/// 不重抽速度、也不判胜 —— 被策反的舞王补出来的伴舞是「一出生就站在植物这边」。
	/// </summary>
	public void inherit_mind_control()
	{
		if (mind_controlled)
		{
			return;
		}
		mind_controlled = true;
		set_faction(Faction.PLANT);
		if (animator != null)
		{
			animator.SetBodyTint(MIND_CONTROL_TINT);
		}
		set_facing(1);
		if (walk != null)
		{
			walk.passive = false;
		}
		_refresh_anim_speed();
	}

	/// <summary>
	/// 策反僵尸走出右沿：直接消失（原版 `DieNoLoot()`，不掉战利品）
	/// </summary>
	public void leave_field()
	{
		set_death_cause("mind_control_exit");
		_dispose();
	}

	/// <summary>
	/// 锤子命中（打僵尸；原版 `Challenge::MouseDownWhackAZombie()`）：
	/// 有头盔先吃 900（路障 370 一锤破盔、本体还在；铁桶 1100 要**两锤**才破盔、第三锤才死），
	/// 每锤的溢出都不伤本体（`ARMOR_ONLY`）；没有头盔直接死。
	///
	/// 「直接死」在原版是 `DieWithLoot()`：本体 reanim 当场摘掉、僵尸**立刻不见**（只留光标位置的
	/// `PARTICLE_POW`），不是倒地动画 —— 所以走 `die_with_loot()`，别退回 `die()` 播尸体。
	/// 返回是否被打死；头盔碎了但还活着时由关卡脚本补金属 / 塑料命中音效。
	/// </summary>
	internal bool take_hammer_hit()
	{
		if (!is_alive() || is_boss())
		{
			return false;
		}
		if (helmet_health > 0)
		{
			take_damage(DamageKeys.create(Math.Min(900, helmet_health), null,
				(int)DamageFlag.ARMOR_ONLY));
			return false;
		}
		die_with_loot("hammer");
		return true;
	}

	/// <summary>
	/// 锤子判定用的框：就是 `GetZombieRect()`（出土期间 `mBodyY` 已经把框压到地下）
	/// </summary>
	internal Rect2 get_hit_rect()
	{
		return get_zombie_rect();
	}

	/// <summary>
	/// 锤僵尸里按波次改走路速度（原版 `mVelX = RandRangeFloat(0.5, maxSpeed)`；
	/// 动画帧率与位移共用 `walk.speed`，改完立刻重算）
	/// </summary>
	public void set_walk_speed(float value)
	{
		if (walk == null)
		{
			return;
		}
		walk.speed = value;
		if (anim_state != null)
		{
			anim_state.refresh_speed();
		}
	}

	/// <summary>
	/// 按本品种默认档重抽走速（原版 `PickRandomSpeed()`；雪橇下车恢复普通档）
	/// </summary>
	public void roll_default_walk_speed()
	{
		walk?.roll_default_speed();
	}

	/// <summary>
	/// 把走路停死（原版 `mVelX = 0`；冰车爆胎要停死，不是 `set_walk_speed(0.01)` 的极慢）
	/// </summary>
	public void halt_walk()
	{
		walk?.halt();
	}

	public bool is_chilled()
	{
		return _chill_left > 0.0f;
	}

	/// <summary>
	/// 原版 `Zombie::IsMovingAtChilledSpeed()`：自己冷，或者（舞王 / 伴舞）**全组**有一只冷。
	///
	/// 原版 `ApplyAnimRate()` 与 `UpdateZombieWalking()` 的减速分支都读它 —— 寒冰打中一只伴舞，
	/// 整组连同动画一起慢半拍；只让自己走 `is_chilled()` 会变成「老大动画快、伴舞位移慢」的脱节。
	/// </summary>
	public bool is_moving_at_chilled_speed()
	{
		if (is_chilled())
		{
			return true;
		}
		if (dancer == null && backup_dancer == null)
		{
			return false;
		}
		if (backup_dancer != null)
		{
			// 伴舞看老大：老大自己是舞王时，它那支会把整组（含自己）的寒冷一起算进来
			IZombieBattle leader = backup_dancer.get_leader();
			return leader != null && leader.is_alive() && leader.is_moving_at_chilled_speed();
		}
		if (dancer == null)
		{
			return false;
		}
		for (int i = 0; i < ZombieDancerComponent.BACKUP_ROW_OFFSETS.Count; i++)
		{
			IZombieBattle backup = dancer.get_backup_slot(i);
			if (backup == null || !GodotObject.IsInstanceValid(backup.get_host_node()) || !backup.is_alive())
			{
				continue;
			}
			if (backup.is_chilled())
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 冰冻减速倍率（啃食间隔 / 提前量这类「按自己冷不冷」的地方读它）；冰封 = 0（完全不动）
	///
	/// 走位与动画倍率读的是 [method is_moving_at_chilled_speed]（舞王全组口径），别混用。
	/// </summary>
	public float get_chill_speed_factor()
	{
		if (is_frozen())
		{
			return 0.0f;
		}
		return is_chilled() ? 0.5f : 1.0f;
	}

	/// <summary>
	/// 走位位移用的冰冻系数：原版 `PHASE_SNORKEL_INTO_POOL` 分支直接写 `aSpeed = 0.2f`，
	/// 不吃 `mChilled`（冻住时照样按 0.2 漂），只有 `mBodyHealth <= 0` 才 0
	/// </summary>
	public float get_walk_chill_factor()
	{
		if (pool != null && pool.is_jump_phase())
		{
			return is_frozen() ? 0.0f : 1.0f;
		}
		if (is_frozen())
		{
			return 0.0f;
		}
		// 原版 `UpdateZombieWalking()` 的减速分支读 `IsMovingAtChilledSpeed()`（舞王全组）
		return is_moving_at_chilled_speed() ? 0.5f : 1.0f;
	}

	/// <summary>
	/// 当前行走速度（px/s，已乘冰冻 / 黄油 / 定身）；投手算提前量用
	///
	/// 用 `mVelX` 本体（`walk.speed`，px/tick）乘 100，不用动画轨推算的「平均速度」：
	/// 后者含 `0.47 × 帧数/(帧数-1)` 的摆动系数，拿来算落点会多提前一截。
	/// </summary>
	internal float get_walk_speed_per_second()
	{
		if (walk == null || !can_walk())
		{
			return 0.0f;
		}
		return walk.speed * LOGIC_TICKS_PER_SECOND * get_chill_speed_factor();
	}

	/// <summary>
	/// 从父链上找战斗地图（和大蒜换行 / 屋顶斜面对齐用；组件不反向引用战斗管理器）
	/// </summary>
	public BattleMap find_battle_map()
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

	#region 黄油

	/// <summary>
	/// 黄油定身（原版 `Zombie::ApplyButter()`）：4 秒不动、不啃、动画定格，头顶贴一块黄油。
	///
	/// 重复命中只续时长，不重播音效、不重新贴图；定身结束后恢复走路。
	/// </summary>
	internal void apply_butter(float seconds = BUTTER_SECONDS)
	{
		if (seconds <= 0.0f || !is_alive() || state == State.MOWERED || state == State.DIE)
		{
			return;
		}
		if (boss != null)
		{
			return;
		}
		/* 原版 `ApplyButter()` 的排除清单：无头 / 不可冻 / 冰车 / 僵王 / 水草目标 / 带橇的车队 / 飞行 */
		if (!has_head() || !can_be_frozen())
		{
			return;
		}
		if (definition != null && definition.is_zamboni())
		{
			return;
		}
		if (is_being_dragged() || is_flying())
		{
			return;
		}
		if (bobsled != null && bobsled.has_sled())
		{
			return;
		}
		_butter_left = Mathf.Max(_butter_left, seconds);
		if (_butter_hold)
		{
			return;
		}
		_butter_hold = true;
		state = State.STUN;
		_motion_hold = true;
		if (animator != null)
		{
			animator.SetFrozen(true);
		}
		_show_butter(true);
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(BUTTER_FOLEY));
	}

	public bool is_buttered()
	{
		return _butter_left > 0.0f;
	}

	/// <summary>
	/// 定身计时：到点摘黄油、放行走路
	/// </summary>
	internal void _advance_butter(float delta)
	{
		_butter_left = Mathf.Max(_butter_left - delta, 0.0f);
		if (_butter_left > 0.0f)
		{
			return;
		}
		_show_butter(false);
		if (!_butter_hold)
		{
			return;
		}
		_butter_hold = false;
		// 大蒜 170 tick 前原版 `mAnimRate` 仍是 0：黄油到期也别把这只僵尸放起来
		if (animator != null && !_yuck_holds_anim())
		{
			animator.SetFrozen(false);
		}
		if (state == State.STUN && !_yuck_holds_anim())
		{
			_motion_hold = false;
			state = State.WALK;
			play_walk();
		}
	}

	/// <summary>
	/// 头顶黄油（原版 `Zombie::DrawButter()`）：中心压在 `Anim_head1` 这一帧的贴图中心上，
	/// 再按类型微调位置 / 倍率；跟着低头、前倾走，但不跟头一起转（原版也是横着画的）
	/// </summary>
	internal void _show_butter(bool on)
	{
		if (!on)
		{
			if (_butter_sprite != null && IsInstanceValid(_butter_sprite))
			{
				if (animator is ZombieAnimator zombie_animator)
				{
					zombie_animator.detach_from_track(_butter_sprite);
				}
				_butter_sprite.QueueFree();
			}
			_butter_sprite = null;
			return;
		}
		if (_butter_sprite != null && IsInstanceValid(_butter_sprite))
		{
			return;
		}
		Texture2D texture = AssetRegistry.get_texture(BUTTER_TEXTURE);
		if (texture == null)
		{
			return;
		}
		var sprite = new Sprite2D
		{
			Name = "ButterSplat",
			Texture = texture,
			Centered = true,
			ZIndex = 2,
		};
		_butter_sprite = sprite;
		if (animator is ZombieAnimator butter_animator)
		{
			Vector2 offset = butter_offset();
			float scale = butter_scale();
			// 原版 `DrawButter()` 按 `anim_head1` 的头轨落点画；这里钉在头轨贴图中心，
			// 每帧由 `ZombieAnimator._sync_attachments()` 重算，低头 / 前倾都跟得上
			butter_animator.attach_to_track_center(sprite, "Anim_head1", offset, scale);
		}
		else
		{
			AddChild(sprite);
			sprite.Position = new Vector2(30.0f, -70.0f);
		}
	}

	/// <summary>
	/// 黄油相对头轨贴图中心的偏移（原版 `DrawButter()` 末尾那个按类型的 switch，数值在
	/// `ZombieDef.butter_offset`）
	///
	/// 普通僵尸 / 跳跳 / 巨人都在 `anim_head1` 上直接画；植物头僵尸（`zombotany_head`）
	/// 仍然锚在 `anim_head1`，只是窝瓜 / 坚果 / 高坚果三种头各补一点。
	/// </summary>
	internal Vector2 butter_offset()
	{
		Vector2 offset = definition != null ? definition.butter_offset : Vector2.Zero;
		if (definition != null && definition.is_zombotany())
		{
			switch (definition.zombotany_head.ToString())
			{
				case "squash":
					return offset + new Vector2(6.0f, -9.0f);
				case "wallnut":
					return offset + new Vector2(-6.0f, -1.0f);
				case "tallnut":
					return offset + new Vector2(-24.0f, -39.0f);
			}
		}
		return offset;
	}

	/// <summary>
	/// 黄油贴图倍率（原版 `DrawButter()` 的 `aScale`：巨人 1.2，其余 1.0；数值在 `ZombieDef.butter_scale`）
	/// </summary>
	internal float butter_scale()
	{
		return definition != null ? definition.butter_scale : 1.0f;
	}

	#endregion

	#region 大蒜

	/// <summary>
	/// 这个品种有没有「恶心脸」贴图（原版 `Zombie::HasYuckyFaceImage()`）
	/// </summary>
	internal bool has_yucky_face_image()
	{
		return definition != null && definition.has_yucky_face_image();
	}

	/// <summary>
	/// 咬到大蒜（原版 `AnimateChewSound()` 的 `SEED_GARLIC` 分支：`mYuckyFace = true`、
	/// `mYuckyFaceCounter = 0`、`UpdateAnimSpeed()`）：
	///
	///   0.0 秒：`mIsEating` 还是 true，只是不再结算伤害 / 不再响咬合音（原版 `EatPlant()` 开头
	///           `if (mYuckyFace) return;`），啃食动画照原样把这圈播完；
	///   0.7 秒：`StopEating()` → 换走路姿势并被 `mAnimRate = 0` 定住、戴恶心脸、播 `FOLEY_YUCK`
	///           （原版 `mYuckyFaceCounter == 70`）；
	///   1.7 秒：`StartWalkAnim(20)` + `SetRow()` 换到相邻一条能走的行道，动画解冻
	///           （原版 `mYuckyFaceCounter == 170`）；
	///   2.7 秒：摘掉恶心脸（原版 `mYuckyFaceCounter > 270`）。
	///
	/// 恶心期间（一直到 2.7 秒）都不能再啃东西，见 `can_eat()` 的 `!is_yucky()`。
	/// </summary>
	public void start_garlic_yuck()
	{
		if (_yuck_left > 0.0f || !is_alive() || state == State.DIE)
		{
			return;
		}
		_yuck_left = GARLIC_TOTAL_SECONDS;
		_yuck_stopped = false;
		_yuck_switched = false;
		// 0~0.7 秒：原版 mIsEating 还在，这里用 STUN 让行走 / 找目标都停住，
		// 但**不**定格动画器 —— 啃食动画还要照着 mFrame 把这圈嚼完
		state = State.STUN;
		_motion_hold = true;
		if (eat != null)
		{
			eat.forget_target();
		}
	}

	internal bool is_yucky()
	{
		return _yuck_left > 0.0f;
	}

	/// <summary>
	/// 0~170 tick 这一段原版 `mAnimRate` 被 `UpdateAnimSpeed()` 压成 0：
	/// 冰封解冻 / 黄油到期都不该把这只僵尸的动画放起来
	/// </summary>
	internal bool _yuck_holds_anim()
	{
		return _yuck_left > 0.0f && !_yuck_switched;
	}

	internal void _advance_yuck(float delta)
	{
		_yuck_left = Mathf.Max(_yuck_left - delta, 0.0f);
		float elapsed = GARLIC_TOTAL_SECONDS - _yuck_left;
		if (!_yuck_stopped && elapsed >= GARLIC_STOP_SECONDS)
		{
			_yuck_stopped = true;
			// 原版 70 tick：`StopEating()` 先回走路姿势，再被 mAnimRate = 0 定住；戴鬼脸 + FOLEY_YUCK
			state = State.WALK;
			play_walk(TRANSITION_BLEND_SECONDS);
			_set_yuck_frozen(true);
			_show_yucky_face(true);
			_play_yuck_foley();
		}
		if (!_yuck_switched && elapsed >= GARLIC_SWITCH_SECONDS)
		{
			// 原版 170 tick：`StartWalkAnim(20)` + `SetRow()`
			_yuck_switched = true;
			_switch_row_from_garlic();
			_set_yuck_frozen(false);
			_motion_hold = false;
			play_walk(TRANSITION_BLEND_SECONDS);
		}
		if (_yuck_left <= 0.0f)
		{
			// 原版 > 270 tick：`ShowYuckyFace(false)`、`mYuckyFace = false`
			_show_yucky_face(false);
		}
	}

	/// <summary>
	/// 摘掉大蒜恶心状态（原版 `mYuckyFace = false` 的三处收场：自然到期 / 掉头死亡 /
	/// 读报破纸时 `StopEating() + ShowYuckyFace(false)`）
	/// </summary>
	public void clear_yuck()
	{
		if (_yuck_left <= 0.0f && !_yuck_face_shown)
		{
			return;
		}
		_yuck_left = 0.0f;
		_yuck_stopped = true;
		_yuck_switched = true;
		_show_yucky_face(false);
		_set_yuck_frozen(false);
		// 还在 0~0.7 秒的 STUN 里：交回走路（被黄油 / 水草接管时不动，让它们自己收场）
		if (!is_alive() || state != State.STUN || is_buttered() || _dragged_under || is_frozen())
		{
			return;
		}
		_motion_hold = false;
		play_walk(0.0f);
	}

	/// <summary>
	/// 把动画器定格 / 解冻（大蒜专用）：解冻前确认没被冰封 / 黄油 / 水草接管
	/// </summary>
	private void _set_yuck_frozen(bool frozen)
	{
		if (animator == null)
		{
			_yuck_frozen = frozen;
			return;
		}
		if (frozen)
		{
			_yuck_frozen = true;
			animator.SetFrozen(true);
			return;
		}
		if (!_yuck_frozen)
		{
			return;
		}
		_yuck_frozen = false;
		if (_freeze_left > 0.0f || _butter_left > 0.0f || _dragged_under)
		{
			return;
		}
		animator.SetFrozen(false);
	}

	/// <summary>
	/// 戴 / 摘恶心脸（原版 `ShowYuckyFace()`）：头轨换成 `Zombie_head_grossout`，
	/// 藏掉后脑 / 下颚 / 舌头；摘的时候只在有头时把头轨覆盖清回 null
	/// </summary>
	internal void _show_yucky_face(bool show)
	{
		if (animator is not ZombieAnimator zombie_animator || !has_yucky_face_image())
		{
			return;
		}
		if (show)
		{
			if (_yuck_face_shown)
			{
				return;
			}
			_yuck_face_shown = true;
			zombie_animator.set_texture_override(YUCKY_FACE_TRACK,
				AssetRegistry.get_texture(YUCKY_FACE_TEXTURE));
			zombie_animator.add_temp_hidden_prefixes(YUCKY_FACE_HIDDEN_TRACKS);
			return;
		}
		if (!_yuck_face_shown)
		{
			return;
		}
		_yuck_face_shown = false;
		// 原版 `else if (mHasHead)`：头已经飞了就别去动头轨
		if (has_head())
		{
			zombie_animator.set_texture_override(YUCKY_FACE_TRACK, null);
		}
		zombie_animator.remove_temp_hidden_prefixes();
	}

	/// <summary>
	/// 原版 `UpdateYuckyFace()` 的 `FOLEY_YUCK`：场上 ≤ 5 只必响、≤ 10 只一半概率
	/// （`mBoard->CountZombiesOnScreen()` 含自己，所以这里 +1）
	/// </summary>
	private void _play_yuck_foley()
	{
		if (!has_head())
		{
			return;
		}
		int count = _count_zombies_on_screen() + 1;
		if (count > YUCK_FOLEY_MAX_ZOMBIES
			&& (count > YUCK_FOLEY_HALF_ZOMBIES || GD.Randi() % 2 != 0))
		{
			return;
		}
		SoundManager.Instance.play_foley(
			AssetRegistry.get_audio(YUCK_FOLEY[(int)(GD.Randi() % (uint)YUCK_FOLEY.Count)]));
	}

	/// <summary>
	/// 换到相邻一条「能走且地形同类」的行（原版 `RowCanHaveZombies()` + 水池同类判断）
	///
	/// 只改 `SetRow()`（原版也只改行号 + 绘制序），`y` 交给行走组件按原版 `UpdateZombiePosition()`
	/// 每 tick 1 px 贴过去 —— 那 1 秒正好是 170~270 tick 剩下的那段，僵尸边走边降行。
	/// </summary>
	internal void _switch_row_from_garlic()
	{
		BattleMap map = find_battle_map();
		bool up_ok = true;
		bool down_ok = true;
		if (map != null)
		{
			bool is_pool = map.is_pool_row(lane);
			up_ok = lane - 1 >= 0 && map.can_use_row(lane - 1)
				&& map.is_pool_row(lane - 1) == is_pool;
			down_ok = lane + 1 < map.rows && map.can_use_row(lane + 1)
				&& map.is_pool_row(lane + 1) == is_pool;
			if (!up_ok && !down_ok)
			{
				return;
			}
			int target = up_ok && (!down_ok || GD.Randf() < 0.5f) ? lane - 1 : lane + 1;
			set_cell(target);
			return;
		}
		if (lane > 0 && (lane + 1 >= 6 || GD.Randf() < 0.5f))
		{
			set_cell(lane - 1);
		}
		else
		{
			set_cell(lane + 1);
		}
	}

	#endregion

	/// <summary>
	/// 冰冻 / 冰封染色开关（原版 `DrawReanim()` 的 `mChilledCounter &gt; 0` 分支）
	///
	/// 只改画面，不参与计时；`_chill_left` / `_freeze_left` 是唯一状态。
	/// 被策反的僵尸恢复紫色，不被寒冷染色盖掉。
	/// </summary>
	internal void _set_ice_tint(bool on)
	{
		if (animator == null)
		{
			return;
		}
		if (on)
		{
			animator.SetBodyTint(ICE_TINT);
		}
		else if (mind_controlled)
		{
			animator.SetBodyTint(MIND_CONTROL_TINT);
		}
		else
		{
			animator.SetBodyTint(Colors.White);
		}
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
		if (is_boss())
		{
			return new Rect2(Position + new Vector2(700.0f, 80.0f), new Vector2(90.0f, 430.0f));
		}
		Rect2 rect = ZOMBIE_RECT;
		if (_zombie_rect_override.Size != Vector2.Zero)
		{
			rect = _zombie_rect_override;
		}
		else if (_airborne && definition != null && definition.air_zombie_rect.Size != Vector2.Zero)
		{
			rect = definition.air_zombie_rect;
		}
		else if (definition != null && definition.zombie_rect.Size != Vector2.Zero)
		{
			rect = definition.zombie_rect;
		}
		if (is_walking_backwards())
		{
			rect.Position = new Vector2(_body_width() - rect.Position.X - rect.Size.X, rect.Position.Y);
		}
		return new Rect2(Position + rect.Position + new Vector2(0.0f, _body_offset_y), rect.Size);
	}

	/// <summary>
	/// 按实例改受击框（原版 `mZombieRect = Rect(...)` 是普通字段，谁都能写）：
	/// 海豚骑士跃完那一帧改成 `(20,0,42,115)`，之后一直用它
	/// </summary>
	public void set_zombie_rect_override(Rect2 rect)
	{
		_zombie_rect_override = rect;
	}

	/// <summary>
	/// 按实例改啃食 / 判定框（原版 `mZombieAttackRect` 是普通字段）：
	/// 跳跳崩断那一帧改成 `(20,17,50,115)`，之后一直用它
	/// </summary>
	public void set_attack_rect_override(Rect2 rect)
	{
		_attack_rect_override = rect;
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
	internal bool apply_burn(Node source = null)
	{
		if (!is_alive() || _burned)
		{
			return false;
		}
		int total = get_health() + helmet_health + shield_health;
		if (is_boss() || total >= BURN_DAMAGE)
		{
			return take_damage(DamageKeys.create(BURN_DAMAGE, source,
				(int)DamageFlag.HITS_SHIELD_AND_BODY, DamageKeys.TYPE_BURN)) <= 0;
		}
		_burned = true;
		if (helmet_health > 0)
		{
			helmet_health = 0;
			_drop_helm(0);
		}
		if (shield_health > 0)
		{
			shield_health = 0;
			_drop_shield(0);
		}
		_chill_left = 0.0f;
		_set_ice_tint(false);
		_refresh_anim_speed();
		die(DeathMethods.ASH);
		return true;
	}

	/// <summary>
	/// 原版 `AddReanimation(aCharredPosX, aCharredPosY, mRenderOrder, REANIM_ZOMBIE_CHARRED*)`
	///
	/// 用 R2GA 场景里内联的 `ALL_ANIMS`（眨眼 + 碎落整条时间轴）：单独导出的
	/// `Zombie_charred_crumble.tres` 是坏的（R2GA 把 43 帧压成了 1 帧），别再引它。
	/// </summary>
	internal void _spawn_charred()
	{
		Node parent = get_effect_layer();
		if (parent == null)
		{
			return;
		}
		string scene_path = definition != null && definition.charred_scene != ""
			? definition.charred_scene
			: CHARRED_SCENE;
		var body = AssetRegistry.instantiate(scene_path) as Node2D;
		if (body == null)
		{
			Log.Warn($"Zombie：炭黑尸体 {scene_path} 建不起来，跳过");
			return;
		}
		body.Name = "ZombieCharred";
		Vector2 extra = definition != null ? definition.charred_offset : new Vector2(22.0f, -10.0f);
		body.Position = Position + extra;
		body.ZIndex = ZIndex;
		parent.AddChild(body);
		AnimationPlayer player = _find_all_anims_player(body);
		if (player == null)
		{
			Log.Warn($"Zombie：炭黑尸体 {scene_path} 没有 {CHARRED_ANIMATION} 动画");
			_schedule_charred_fade(body, CHARRED_HOLD_SECONDS);
			return;
		}
		player.SpeedScale = (float)GD.RandRange(0.9f, 1.1f);
		player.Play(CHARRED_ANIMATION);
		float length = (float)player.GetAnimation(CHARRED_ANIMATION).Length / player.SpeedScale;
		_schedule_charred_fade(body, length + CHARRED_HOLD_SECONDS);
	}

	/// <summary>
	/// R2GA 场景的整条时间轴挂在 `AnimLib` 上（动画名 `ALL_ANIMS`）
	/// </summary>
	internal static AnimationPlayer _find_all_anims_player(Node root)
	{
		var direct = root.GetNodeOrNull<AnimationPlayer>("AnimLib");
		if (direct != null && direct.HasAnimation(CHARRED_ANIMATION))
		{
			return direct;
		}
		foreach (Node node in root.FindChildren("*", "AnimationPlayer", true, false))
		{
			if (node is AnimationPlayer player && player.HasAnimation(CHARRED_ANIMATION))
			{
				return player;
			}
		}
		return null;
	}

	/// <summary>
	/// 炭黑尸体播完（停在碎渣末帧）等一会儿再淡出，别留一地节点
	/// </summary>
	internal static void _schedule_charred_fade(Node2D body, float delay)
	{
		SceneTree tree = body.GetTree();
		if (tree == null)
		{
			return;
		}
		SceneTreeTimer timer = tree.CreateTimer(Mathf.Max(delay, 0.0f));
		timer.Timeout += () => _fade_charred(body);
	}

	internal static void _fade_charred(Node2D body)
	{
		if (!GodotObject.IsInstanceValid(body) || !body.IsInsideTree())
		{
			return;
		}
		Tween tween = body.CreateTween();
		tween.SetParallel(true);
		foreach (Node node in body.FindChildren("*", "Sprite2D", true, false))
		{
			if (node is Sprite2D sprite)
			{
				tween.TweenProperty(sprite, "modulate:a", 0.0f, CHARRED_FADE_SECONDS);
			}
		}
		tween.SetParallel(false);
		tween.TweenCallback(Callable.From(body.QueueFree));
	}

	#endregion

	#region 数据转发

	/// <summary>
	/// 原版 `mZombieValue`（出怪价值）
	/// </summary>
	internal int get_value()
	{
		return definition != null ? definition.value : 0;
	}

	/// <summary>
	/// 本体血量上限（不含头盔 / 护盾）
	/// </summary>
	internal int get_body_health()
	{
		return definition != null ? definition.body_health : 0;
	}

	public bool is_boss()
	{
		return definition != null && definition.is_boss();
	}

	internal bool is_aquatic()
	{
		return definition != null && definition.is_aquatic();
	}

	/// <summary>
	/// 这一只在不在水里（原版 `mInPool`）
	/// </summary>
	public bool is_in_pool()
	{
		return _in_pool;
	}

	/// <summary>
	/// 潜水僵尸在水里：走路播 `swim`（只露呼吸管），啃食先 `uptoeat` 再 `eat`
	/// </summary>
	internal bool is_swimming()
	{
		return _swimming && definition != null && definition.is_snorkel();
	}

	/// <summary>
	/// 是不是潜在水里（原版 `EffectedByDamage()` 的 `submerged`）：
	/// 潜水僵尸只要还在池子里、没在啃就成立（不看相位：跳水尚未 `mInPool`，上浮出水期间仍是）
	/// </summary>
	internal bool is_submerged()
	{
		return pool != null && pool.is_submerged();
	}

	/// <summary>
	/// 潜水僵尸的泳姿开关（进出水那一段由 `ZombiePoolComponent` 切）
	/// </summary>
	public void set_swimming(bool value)
	{
		_swimming = value;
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
		if (_in_pool)
		{
			return;
		}
		_in_pool = true;
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.add_shown_prefix("Zombie_whitewater");
			zombie_animator.add_shown_prefix("Zombie_whitewater2");
			if (!is_aquatic())
			{
				zombie_animator.add_shown_prefix("Zombie_duckytube");
			}
		}
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		if (with_sound)
		{
			_play_pool_splash(POOL_SPLASH_SOUND);
		}
	}

	/// <summary>
	/// 在水道行出生就套上鸭子圈（原版 `LoadPlainZombieReanim()` 的 pool row 分支）
	///
	/// 原版不等 `CheckForPool()`：僵尸一落在水道行，读动画时就把 `zombie_duckytube` 亮出来，
	/// 所以它从右侧走进来时已经套着救生圈；水波纹仍等真正入水再显示。
	/// [param force] 鸭子圈类型自己（`ZOMBIE_DUCKY_TUBE` 那只展示壳）走这条：
	/// 原版那个 `|| mZombieType == ZOMBIE_DUCKY_TUBE` 不管在不在水道行、是不是水生都无条件挂圈。
	/// </summary>
	public void show_pool_tube(bool force = false)
	{
		if (is_aquatic() && !force)
		{
			return;
		}
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.add_shown_prefix("Zombie_duckytube");
		}
	}

	/// <summary>
	/// 从空中落进泳池（原版 `LandFlyer()` 的池子分支）：直接淹死，不套鸭子圈
	///
	/// 气球僵尸是唯一能「飞过水、在半空被打爆」的种：原版落地那一刻 `IsOnPool()` 就
	/// `mZombieHeight = HEIGHT_IN_TO_POOL` + 水花 + `DieNoLoot()`，不会变成水面行走的普僵。
	/// </summary>
	public void drown(float sink = 0.0f)
	{
		if (!is_alive())
		{
			return;
		}
		_in_pool = true;
		_airborne = false;
		set_visual_offset(sink);
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		pool_splash();
		_play_pool_splash(POOL_SPLASH_SOUND);
		die();
	}

	/// <summary>
	/// 出水（原版 `CheckForPool()` 的 `mInPool = false` 分支）：把影子放回来、换回走路
	///
	/// 原版出水**不摘救生圈**：render group 一直是 NORMAL，波浪那两条 track 的显隐也只由动画帧决定，
	/// 所以被大蒜换到草地行、被吹回右沿再走进来，救生圈都还挂在身上 —— 这里照抄，不 `remove_shown_prefix`。
	/// </summary>
	public void exit_pool(bool with_sound = true)
	{
		if (!_in_pool)
		{
			return;
		}
		_in_pool = false;
		_swimming = false;
		if (shadow != null && is_alive())
		{
			shadow.Visible = true;
		}
		if (with_sound)
		{
			_play_pool_splash(WATER_EXIT_SOUND);
		}
		if (state == State.WALK)
		{
			play_walk(0.0f);
		}
	}

	/// <summary>
	/// 潜水僵尸开始上浮出水（原版 `PHASE_SNORKEL_OUT_OF_POOL` 起手）
	///
	/// 这一段只有 0.45 秒，但原版这时 **还没** 把 `mInPool` 清掉：`IsSubmerged()` 仍为真、
	/// `HasShadow()` 仍返回 false，直到 `+90` 的 `mAltitude` 抬到 0（爬升播完）才算真正上岸。
	/// 所以这里只「藏影子 + 播 walk（出水这一拍是 `anim_walk` 的原地起步）+ 出水声」，
	/// `_in_pool` 留给 `finish_pool_climb()` 收尾。也不能直接调 `exit_pool()`：
	/// 那会重复播 `plant_water` 并且再 `play_walk()` 一次打断刚起头的迈步。
	/// </summary>
	public void begin_pool_climb()
	{
		_swimming = false;
		if (shadow != null && is_alive())
		{
			shadow.Visible = false;
		}
		if (state == State.WALK)
		{
			play_walk(0.0f);
		}
		_play_pool_splash(WATER_EXIT_SOUND);
	}

	/// <summary>
	/// 潜水僵尸爬升播完：原版 `mInPool = false`（影子恢复），相位回 `WALKING`
	///
	/// 只收状态，不再出声 / 不重播 walk —— 走速由调用方（`ZombiePoolComponent`）按
	/// `PickRandomSpeed()` 的 0.66~0.68 重抽后再 `play_walk(0)`。
	/// </summary>
	public void finish_pool_climb()
	{
		_in_pool = false;
		_swimming = false;
		if (shadow != null && is_alive())
		{
			shadow.Visible = true;
		}
	}

	/// <summary>
	/// 现在是不是普通走路段（`IZombiePoolHost` 窄口：组件不读 `State`，只要「能不能切 walk」）
	/// </summary>
	public bool is_walking()
	{
		return state == State.WALK;
	}

	/// <summary>
	/// 已经在倒地收场（`IZombiePoolHost` 窄口：池子逻辑这期间不碰位置 / 沉浮）
	/// </summary>
	public bool is_dying()
	{
		return state == State.DIE;
	}

	/// <summary>
	/// 是否被眩晕 / 定身（`IZombiePogoHost` 窄口：弹跳段整段不推进）
	/// </summary>
	public bool is_stunned()
	{
		return state == State.STUN;
	}

	/// <summary>
	/// 气球在爆气 / 下落 / 落水自沉那几段（`IZombiePoolHost` 窄口：竖直位置归气球组件，池子别抢）
	/// </summary>
	public bool is_balloon_airborne()
	{
		return balloon != null && balloon.is_airborne_phase();
	}

	/// <summary>
	/// 显 / 藏影子（`IZombiePoolHost` 窄口：进水藏、出水放回来）
	/// </summary>
	public void set_shadow_visible(bool visible)
	{
		if (shadow != null)
		{
			shadow.Visible = visible;
		}
	}

	/// <summary>
	/// 战斗地图（`IZombiePoolHost` 窄口）：首次爬父链，之后缓存；入树前调用返回 null，下一帧再取
	/// </summary>
	public BattleMap get_battle_map()
	{
		if (_battle_map != null && IsInstanceValid(_battle_map))
		{
			return _battle_map;
		}
		_battle_map = find_battle_map();
		return _battle_map;
	}

	/// <summary>
	/// 进水那一下的入水声（`IZombiePoolHost` 窄口：潜水跳水的定时水花用）
	/// </summary>
	public void play_water_enter_sound()
	{
		if (!IsInsideTree())
		{
			return;
		}
		AudioStream stream = AssetRegistry.get_audio(WATER_ENTER_SOUND);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 普通进出水的溅水声（`IZombiePoolHost` 窄口：气球沉水等收场用）
	/// </summary>
	public void play_pool_splash_sound()
	{
		_play_pool_splash(POOL_SPLASH_SOUND);
	}

	/// <summary>
	/// 进出水那一拍的水花声：进水 `zombiesplash`、出水 `plant_water`（潜水跳水另有入水声）
	/// </summary>
	internal void _play_pool_splash(string stream_path)
	{
		if (!IsInsideTree())
		{
			return;
		}
		AudioStream stream = AssetRegistry.get_audio(stream_path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 定点叫一只僵尸（舞王召唤伴舞）：由 `BattleManager` 注入的 `summon_service` 建，
	/// 这样召唤出来的伴舞也会进战斗管理器的存活表、参与清场判定
	/// </summary>
	public Zombie request_summon(StringName zombie_id, int lane, Vector2 at)
	{
		if (!_callable_valid(summon_service))
		{
			Log.Warn($"Zombie：没有召唤服务，{id} 叫不出 {zombie_id}");
			return null;
		}
		Variant summoned = summon_service.Call(zombie_id, lane, at, from_wave);
		return summoned.AsGodotObject() as Zombie;
	}

	/// <summary>
	/// 召唤服务（`IZombieGargantuarHost` 窄口）：巨人投小鬼时自己调，保留原版的「服务 + 波次」口径
	/// </summary>
	public Callable get_summon_service()
	{
		return summon_service;
	}

	/// <summary>
	/// 本只所属波次（`IZombieGargantuarHost` 窄口）：召唤出来的小鬼算进同一波
	/// </summary>
	public int get_wave_number()
	{
		return from_wave;
	}

	/// <summary>
	/// 僵王进眩晕（`IZombieBossHost` 窄口）：行为切 `STUN`、停啃、停行走组件
	/// </summary>
	public void enter_boss_stun()
	{
		state = State.STUN;
		set_eat_blocked(true);
		if (walk != null)
		{
			walk.SetProcess(false);
			walk.SetPhysicsProcess(false);
		}
		if (eat != null)
		{
			eat.SetProcess(false);
		}
	}

	/// <summary>
	/// 抬到指定层级（`IZombieBossHost` 窄口；僵王要压在整行之上）
	/// </summary>
	public void set_z_index(int value)
	{
		ZIndex = value;
	}

	/// <summary>
	/// 现在算「飞」吗（原版 `Zombie::IsFlying()`）：气球飞行 + 爆气/下落整段都算，
	/// 只有真正落地变普通僵尸才不算（地刺 / 大嘴花 / 土豆雷据此跳过它）
	/// </summary>
	public bool is_flying()
	{
		if (balloon != null)
		{
			return balloon.is_flying_phase() || balloon.is_popping();
		}
		// `_airborne`：自己抬空 / 落地的（鸽子 `ZOMBIE_PIGEON` 的 `mHasObject`），
		// 数据里的 `is_flying` 是气球那种常飞型
		if (_airborne)
		{
			return true;
		}
		return definition != null && definition.is_flying();
	}

	#region 我是僵尸

	/// <summary>
	/// 本行还活着、还没被吃的脑子；没有返回 null
	/// 被地刺扎到（原版 `Plant::CheckSpikeRock` 的载具分支）：冰车 / 投石车都会爆胎
	/// </summary>
	internal void notify_spike_hit()
	{
		if (zamboni != null)
		{
			zamboni.on_spike_hit();
		}
		if (catapult != null)
		{
			catapult.on_spike_hit();
		}
	}

	/// <summary>我是僵尸：这一行还没被吃掉的脑子（已吃完 / 已被换轮清掉时返回 null）</summary>
	public IzombieBrain get_brain_target()
	{
		if (brain_target == null || !GodotObject.IsInstanceValid(brain_target) || !brain_target.is_alive())
		{
			return null;
		}
		return brain_target;
	}

	/// <summary>
	/// 脑子判定线（原版 `IZombieGetBrainTarget()` 的 `aZombieRect.mX &lt;= 20`）
	///
	/// 撑杆跳起跳前用 `x + 50`；气球 / 跳跳再 +25；其余用当前攻击框左沿。
	/// </summary>
	internal float get_brain_attack_left()
	{
		float left = Position.X + get_attack_rect().Position.X;
		if (definition != null && definition.is_pole_vaulter() && !_vaulted)
		{
			left = Position.X + 50.0f;
		}
		else if (definition != null && (definition.is_balloon() || definition.is_pogo()))
		{
			left += 25.0f;
		}
		return left;
	}

	public bool is_brain_in_attack_range()
	{
		return get_brain_target() != null && get_brain_attack_left() <= 20.0f;
	}

	/// <summary>
	/// 我是僵尸的蹦极：目标格由玩家点的格子决定（不走随机选格）
	/// </summary>
	internal void set_izombie_bungee_target(Vector2I cell)
	{
		if (bungee != null)
		{
			bungee.target_cell = cell;
		}
	}

	/// <summary>
	/// 我是僵尸的气球：飞到这条 x 线自动爆（原版固定 50）
	/// </summary>
	internal void configure_izombie_balloon(float pop_x)
	{
		if (balloon != null)
		{
			balloon.izombie_pop_x = pop_x;
		}
	}

	#endregion

	#endregion

	#region 受伤 / 掉部件

	/// <summary>
	/// 本体血量是否低于临界值（满血的 1/3；状态由 `ZombieCriticalValueComponent` 维护）
	/// </summary>
	internal bool is_below_critical()
	{
		return critical != null && critical.is_below_critical();
	}

	/// <summary>
	/// 是否还有头（原版 `mHasHead`）：掉头后 false —— 不触发待命推车、不判进屋负、开始残血流失
	/// </summary>
	public bool has_head()
	{
		return _has_head;
	}

	/// <summary>
	/// 掉战利品（原版 `DropLoot()`）：掉头那一帧 / 魅惑雪人当场 / 倒地，三条路只掉一次
	///
	/// [param reason] `head`（掉头提前掉）/ `mind_control`（雪人 4 钻）/ `death`（常规）
	/// </summary>
	internal bool request_loot(StringName reason = default)
	{
		if (_loot_dropped || !_callable_valid(loot_service))
		{
			return false;
		}
		StringName actual = GlobalUtils.is_empty_name(reason) ? "death" : reason;
		loot_service.Call(this, actual);
		return true;
	}

	internal bool has_dropped_loot()
	{
		return _loot_dropped;
	}

	/// <summary>
	/// 由真正生成战利品的一方（战斗界面）回写：之后掉头 / 倒地都不再重复掉
	/// </summary>
	internal void mark_loot_dropped()
	{
		_loot_dropped = true;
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
	internal bool effected_by_damage(int damage_flags)
	{
		if ((damage_flags & DamageRangeFlags.DYING) == 0 && !is_alive())
		{
			return false;
		}
		if ((damage_flags & DamageRangeFlags.ONLY_MINDCONTROLLED) != 0)
		{
			if (!mind_controlled)
			{
				return false;
			}
		}
		else if (mind_controlled)
		{
			return false;
		}
		if (boss != null)
		{
			return is_alive() && boss.is_vulnerable();
		}
		if ((state == State.VAULT || state == State.RISE)
			&& (damage_flags & DamageRangeFlags.OFF_GROUND) == 0)
		{
			return false;
		}
		if (pool != null && pool.is_jump_phase()
			&& (damage_flags & DamageRangeFlags.OFF_GROUND) == 0)
		{
			return false;
		}
		if (is_submerged() && (damage_flags & DamageRangeFlags.SUBMERGED) == 0)
		{
			return false;
		}
		if (balloon != null)
		{
			if (balloon.is_flying_phase())
			{
				// 正常模式只有 `FLYING` 位能碰；贴地飞行（原版对战 `mAltitude = 0`）时什么都行
				return balloon.accepts_hit(damage_flags);
			}
			if (balloon.is_popping())
			{
				return (damage_flags & DamageRangeFlags.OFF_GROUND) != 0;
			}
		}
		if (digger != null)
		{
			if (digger.is_underground())
			{
				return (damage_flags & DamageRangeFlags.UNDERGROUND) != 0;
			}
			if (digger.is_rising_phase())
			{
				return (damage_flags & DamageRangeFlags.OFF_GROUND) != 0;
			}
		}
		if (jackbox != null && jackbox.is_popping())
		{
			return (damage_flags & (DamageRangeFlags.OFF_GROUND
				| DamageRangeFlags.FLYING)) != 0;
		}
		if (bungee != null && !bungee.is_hittable())
		{
			return false;
		}
		if (imp != null && imp.is_thrown()
			&& (damage_flags & DamageRangeFlags.OFF_GROUND) == 0)
		{
			return false;
		}
		if (get_zombie_rect().Position.X > BOARD_WIDTH)
		{
			return false;
		}
		// 原版末尾三连是「带这个位就当场返回 true」，不是只当过滤条件：
		// 潜水僵尸潜在水里（`mInPool && !mIsEating`）带 `SUBMERGED` 位就该吃到这一发，
		// 别再被最后的 `!submerged` 挡掉（否则 127 的樱桃 / 辣椒 / 推车都打不到它）
		if ((damage_flags & DamageRangeFlags.SUBMERGED) != 0 && is_submerged())
		{
			return true;
		}
		if ((damage_flags & DamageRangeFlags.FLYING) != 0 && is_flying())
		{
			return true;
		}
		return (damage_flags & DamageRangeFlags.GROUND) != 0 && !is_flying()
			&& !is_submerged();
	}

	/// <summary>
	/// 爆炸前把部件全打飞（原版 `Zombie::DropAllParticles(true)`）：只补手臂与头
	///
	/// 盾 / 盔 / 杆 / 旗原版也在里面，但那些走各自的死亡流程（掉地演出），
	/// 已由 `die()` / `mow_down()` 负责；这里只处理还会留在身体上、炸完就被抹掉的部件。
	/// </summary>
	internal void drop_all_particles(bool has_body = true)
	{
		if (!has_body || !is_alive())
		{
			return;
		}
		if (definition != null && !definition.can_lose_body_parts())
		{
			return;
		}
		if (_has_arm)
		{
			_drop_arm();
		}
		if (_has_head)
		{
			_drop_head();
		}
	}

	/// <summary>
	/// 本体直伤（原版 `TakeDamage(..., 9)` = `DAMAGE_BYPASSES_SHIELD | DAMAGE_DOESNT_CAUSE_FLASH`）
	///
	/// 残血流失 / 无头僵尸撞线走这条：不经护盾 / 头盔、不闪白；打完仍按 `UpdateDamageStates()` 判掉部件。
	/// </summary>
	public int take_body_damage(int amount, StringName damage_type = default)
	{
		StringName actual = GlobalUtils.is_empty_name(damage_type) ? DamageKeys.TYPE_LOSS : damage_type;
		return take_damage(DamageKeys.create(amount, null,
			(int)DamageFlag.BYPASSES_SHIELD | (int)DamageFlag.NO_FLASH, actual));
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
		int amount = DamageKeys.amount(damage);
		// 地刺扎载具（原版 `Plant::DoRowAreaDamage()` 的 1800 + `DAMAGE_SPIKE` 位）：在
		// `Zombie::TakeBodyDamage()` 里这两支只看 spike 位就进「爆胎 → 2.8 秒后爆车」，
		// 血量归不归零**不参与判断**（`ZamboniDeath()` / `CatapultDeath()` 在 `mBodyHealth <= 0`
		// 那一支之前）。这里同样不落本体血量，交给载具组件自己数那 280 tick —— 否则 1800 一发
		// 就把 1350 血打穿，wheelie / 翘头那段演出会被当场爆车的分支顶掉。
		if (definition != null && (definition.is_zamboni() || definition.is_catapult())
			&& damage.ContainsKey(DamageKeys.TYPE)
			&& damage[DamageKeys.TYPE].AsStringName() == DamageKeys.TYPE_SPIKE)
		{
			return 0;
		}
		if (boss != null)
		{
			return boss.modify_damage(amount);
		}
		if (balloon != null && balloon.is_flying_phase())
		{
			int remaining_fly = balloon.take_flying_damage(amount);
			if (remaining_fly < amount)
			{
				DamageKeys.add_hit_layer(damage, "balloon");
			}
			amount = remaining_fly;
			if (amount <= 0)
			{
				return 0;
			}
		}
		if (DamageKeys.has_flag(damage, (int)DamageFlag.BYPASSES_SHIELD))
		{
			_drop_head_if_lethal(amount);
			return amount;
		}
		int remaining = amount;
		bool armor_hit = false;
		if (shield_health > 0)
		{
			int shield_before = shield_health;
			remaining = _take_shield_damage(remaining);
			if (shield_health < shield_before)
			{
				armor_hit = true;
				DamageKeys.add_hit_layer(damage, "shield");
			}
			if (DamageKeys.has_flag(damage, (int)DamageFlag.HITS_SHIELD_AND_BODY))
			{
				remaining = amount;
			}
		}
		if (remaining > 0 && helmet_health > 0)
		{
			int helmet_before = helmet_health;
			remaining = _take_helm_damage(remaining);
			if (helmet_health < helmet_before)
			{
				armor_hit = true;
				DamageKeys.add_hit_layer(damage, "helm");
			}
		}
		if (armor_hit && DamageKeys.has_flag(damage, (int)DamageFlag.ARMOR_ONLY))
		{
			return 0;
		}
		_drop_head_if_lethal(remaining);
		return remaining;
	}

	/// <summary>
	/// 一击必杀时**先把头摘下来**（原版 `Zombie::TakeBodyDamage()` 的顺序：
	/// `mBodyHealth -= dmg; UpdateDamageStates(); if (mBodyHealth <= 0) PlayDeathAnim();`）
	///
	/// `UpdateDamageStates()` 只看血量阈值，不过 `IsDeadOrDying()`：这一发把血打到 0，
	/// `0 &lt; mBodyMaxHealth / 3` 成立 → `DropHead()` 在**还站着**的时候就把头粒子喷出去，
	/// 之后 `PlayDeathAnim()` 演的才是无头尸体（保龄球 1800 / 巨人 1800 / 一次性爆炸都是这一支）。
	/// 胳膊不吃这一支：原版 `DropArm` 另有 `mBodyHealth &gt; 0` 的门槛，必杀那一发不掉胳膊。
	///
	/// 本作死亡演出由血量组件的 `died` 信号在 `apply_damage()` 里先跑，等 `_on_damaged()`
	/// 走到 `_update_damage_states()` 时尸体已经在倒地、`health.is_alive()` 早就是 false，
	/// 那条路会直接返回 —— 所以致命那一击的掉头必须在这里补，时序才对得上原版。
	/// [param body_damage] 这一发真正落到本体血量的量（`_modify_damage` 的返回值）
	/// </summary>
	private void _drop_head_if_lethal(int body_damage)
	{
		if (body_damage <= 0 || health == null || !health.is_alive() || !_has_head)
		{
			return;
		}
		if (health.current - body_damage > 0)
		{
			return;
		}
		if (definition != null && !definition.can_lose_body_parts())
		{
			return;
		}
		_drop_head();
	}

	/// <summary>
	/// 扣血后的宿主反应（继承钩子）：按实际吃伤害的层闪白、认领附加效果、本体掉血再判掉部件
	///
	/// 顺序照原版：`TakeDamage()` 里先亮受击层，`Projectile::DoImpact()` 之后才 `ApplyChill()`
	/// （首次冰冻的 `flash_all()` 要压在我们的受击闪白之后）。
	/// </summary>
	public override void _on_damaged(GodotDictionary damage)
	{
		_seconds_since_damage = 0.0f;
		int applied = damage.ContainsKey(DamageKeys.APPLIED)
			? damage[DamageKeys.APPLIED].AsInt32()
			: 0;
		if (!DamageKeys.has_flag(damage, (int)DamageFlag.NO_FLASH))
		{
			_play_hit_flash(DamageKeys.has_hit_layer(damage, "shield"),
				DamageKeys.has_hit_layer(damage, "helm"), applied > 0);
		}
		if (applied > 0 && boss == null)
		{
			_update_damage_states();
		}
		// 原版 `TakeBodyDamage()` 的冰车分支：车壳是铁皮，**每挨一下**都 `PlayFoley(FOLEY_SHIELD_HIT)`
		// （`DAMAGE_DOESNT_CAUSE_FLASH` 的那几支不响：残血流失 / 直伤）。豌豆打上去是金属声，不是肉声。
		if (definition != null && definition.is_zamboni()
			&& !DamageKeys.has_flag(damage, (int)DamageFlag.NO_FLASH))
		{
			BulletImpactEffect._play_one(BulletImpactEffect.SHIELD_FOLEY);
		}
		if (damage.ContainsKey(DamageKeys.CHILL))
		{
			float seconds = DamageKeys.effect_seconds(damage, DamageKeys.CHILL);
			apply_chill(seconds > 0.0f ? seconds : CHILL_SECONDS);
		}
		if (damage.ContainsKey(DamageKeys.BUTTER))
		{
			float butter_seconds = DamageKeys.effect_seconds(damage, DamageKeys.BUTTER);
			apply_butter(butter_seconds > 0.0f ? butter_seconds : BUTTER_SECONDS);
		}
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
	internal void take_bowling_hit(Node source = null, bool bounced = false)
	{
		if (shield_health > 0)
		{
			if (definition != null && definition.shield_kind == "door" && bounced)
			{
				take_damage(DamageKeys.create(1800, source,
					(int)DamageFlag.HITS_SHIELD_AND_BODY, DamageKeys.TYPE_EXPLOSION));
			}
			else
			{
				take_damage(DamageKeys.create(Math.Min(400, shield_health), source,
					(int)DamageFlag.ARMOR_ONLY, DamageKeys.TYPE_EXPLOSION));
			}
			return;
		}
		if (helmet_health > 0)
		{
			take_damage(DamageKeys.create(Math.Min(900, helmet_health), source,
				(int)DamageFlag.ARMOR_ONLY, DamageKeys.TYPE_EXPLOSION));
			return;
		}
		take_damage(DamageKeys.create(1800, source, 0, DamageKeys.TYPE_EXPLOSION));
	}

	/// <summary>
	/// 巨型坚果碾过（原版 `Plant::UpdateBowling()` 的 `SEED_GIANT_WALLNUT` 分支）：
	/// 不吃「保龄球只扣一截护甲」那套规矩，就是 1800 一次性砸下来，
	/// 护盾 → 头盔 → 本体依次吃满（1800 够穿掉铁网门 1100 + 本体 270）
	/// </summary>
	internal void take_bowling_crush(Node source = null)
	{
		take_damage(DamageKeys.create(1800, source, 0, DamageKeys.TYPE_EXPLOSION));
	}

	/// <summary>
	/// 按实际吃伤害的那一层点亮受击反馈（护甲吃干净时本体不亮）
	/// </summary>
	internal void _play_hit_flash(bool shield_hit, bool helmet_hit, bool body_hit)
	{
		if (hit_flash == null)
		{
			return;
		}
		if (shield_hit)
		{
			hit_flash.flash_shield();
		}
		else if (helmet_hit)
		{
			hit_flash.flash_helmet();
		}
		else if (body_hit)
		{
			hit_flash.flash_body();
		}
	}

	/// <summary>
	/// 护盾先挨打（铁网门 1100）：破损分档换贴图，归零藏盾和门手臂、露出普通手臂
	/// </summary>
	internal int _take_shield_damage(int amount)
	{
		int before = _damage_index(shield_health, shield_max_health);
		int actual = Math.Min(shield_health, amount);
		shield_health -= actual;
		if (shield_health == 0)
		{
			StringName kind = definition != null ? definition.shield_kind : "";
			_drop_shield(before);
			EmitSignal(SignalName.shield_depleted, kind, before);
		}
		else if (definition != null)
		{
			int after = _damage_index(shield_health, shield_max_health);
			if (after != before)
			{
				_apply_gear_texture(
					get_gear_track(definition.shield_kind),
					ZombieParticles.get_gear_texture(definition.shield_kind, after));
			}
		}
		return amount - actual;
	}

	/// <summary>
	/// 头盔挨打（路障 370 / 铁桶 1100）：破损分档换贴图，归零藏头盔、把头发放出来
	/// </summary>
	internal int _take_helm_damage(int amount)
	{
		int before = _damage_index(helmet_health, helmet_max_health);
		int actual = Math.Min(helmet_health, amount);
		helmet_health -= actual;
		if (helmet_health == 0)
		{
			_drop_helm(before);
		}
		else if (definition != null && definition.is_nut_helmet())
		{
			// 坚果 / 高坚果：没有 `anim_cone` 换图轨道，裂纹由植物头自己按血量换（组件每帧轮询）
		}
		else if (definition != null)
		{
			int after = _damage_index(helmet_health, helmet_max_health);
			if (after != before)
			{
				_apply_gear_texture(
					get_gear_track(definition.helmet_kind),
					ZombieParticles.get_gear_texture(definition.helmet_kind, after));
			}
		}
		return amount - actual;
	}

	/// <summary>
	/// 原版 `GetHelmDamageIndex()` / `GetShieldDamageIndex()`：血量 &lt; 1/3 → 2、&lt; 2/3 → 1
	/// </summary>
	internal int _damage_index(int current, int maximum)
	{
		if (maximum <= 0)
		{
			return 0;
		}
		if ((float)current < (float)maximum / 3.0f)
		{
			return 2;
		}
		if ((float)current < (float)maximum * 2.0f / 3.0f)
		{
			return 1;
		}
		return 0;
	}

	/// <summary>
	/// 头盔掉落（原版 `DropHelm()`）：藏 `Anim_cone` / `Anim_bucket`，露出 `Anim_hair`，喷掉落粒子
	/// </summary>
	internal void _drop_helm(int damage_index)
	{
		if (definition == null)
		{
			return;
		}
		StringName kind = definition.helmet_kind;
		if (definition.is_nut_helmet())
		{
			if (zombotany != null)
			{
				zombotany.break_head();
			}
			return;
		}
		StringName track = get_gear_track(kind);
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			if (track != "")
			{
				var hidden = new Godot.Collections.Array<StringName> { track };
				zombie_animator.remove_shown_prefix(track);
				zombie_animator.add_hidden_prefixes(hidden);
				zombie_animator.set_texture_override(track, null);
			}
			zombie_animator.remove_hidden_prefix("Anim_hair");
		}
		ZombieParticles.drop_gear(this, kind, damage_index);
	}

	/// <summary>
	/// 护盾掉落（原版 `DetachShield()` + `DropShield()`）：按盾种恢复手臂、喷掉落粒子
	/// </summary>
	internal void _drop_shield(int damage_index)
	{
		if (definition == null)
		{
			return;
		}
		StringName kind = definition.shield_kind;
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			if (kind == "newspaper")
			{
				zombie_animator.remove_shown_prefix("Zombie_paper_paper");
				zombie_animator.remove_shown_prefix("Zombie_paper_hands");
				zombie_animator.add_hidden_prefixes(NEWSPAPER_HIDDEN);
				foreach (StringName prefix in NEWSPAPER_NORMAL_ARMS)
				{
					zombie_animator.remove_hidden_prefix(prefix);
				}
				zombie_animator.set_texture_override("Zombie_paper_paper", null);
			}
			else if (_is_screen_shield_kind(kind))
			{
				foreach (StringName prefix in DOOR_SHOWN)
				{
					zombie_animator.remove_shown_prefix(prefix);
				}
				zombie_animator.add_hidden_prefixes(DOOR_HIDDEN);
				foreach (StringName prefix in DOOR_NORMAL_ARMS)
				{
					zombie_animator.remove_hidden_prefix(prefix);
				}
				zombie_animator.set_texture_override("Anim_screendoor", null);
			}
			else if (kind == "ladder")
			{
				_ladder_detached = true;
				_hide_carried_ladder();
			}
		}
		ZombieParticles.drop_gear(this, kind, damage_index);
	}

	/// <summary>
	/// 破损贴图覆盖：走 `AssetRegistry`，每帧由 `ZombieAnimator` 按回 track
	/// </summary>
	internal void _apply_gear_texture(StringName track, string path)
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null || track == "")
		{
			return;
		}
		zombie_animator.set_texture_override(track,
			path != "" ? AssetRegistry.get_texture(path) : null);
	}

	public int get_helmet_health()
	{
		return helmet_health;
	}

	public int get_helmet_max_health()
	{
		return helmet_max_health;
	}

	/// <summary>
	/// 本体血量是否已到一半及以下（`IZombieZombotanyHost`：对战窝瓜头起跳闸门）
	/// </summary>
	public bool is_body_half_dead()
	{
		return health == null || health.current <= health.maximum / 2;
	}

	/// <summary>
	/// 窝瓜头起跳：本体定身（`IZombieZombotanyHost`）——停行为、停走、松口
	/// </summary>
	public void enter_plant_head_stun()
	{
		state = State.STUN;
		set_walk_passive(true);
		set_eat_blocked(true);
	}

	public int get_shield_health()
	{
		return shield_health;
	}

	internal void _update_damage_states()
	{
		if (health == null || !health.is_alive())
		{
			return;
		}
		if (definition != null && !definition.can_lose_body_parts())
		{
			return;
		}
		if (_has_arm && is_body_below(2, 3))
		{
			_drop_arm();
		}
		if (_has_head && critical != null && critical.is_below_critical())
		{
			_drop_head();
		}
	}

	/// <summary>
	/// 原版 `DropArm()`：门 / 报纸僵尸永远不许掉胳膊（盾型一直留着，哪怕盾已经掉了）
	/// </summary>
	internal bool can_drop_arm()
	{
		if (definition == null)
		{
			return false;
		}
		if (_is_screen_shield_kind(definition.shield_kind) || definition.shield_kind == "newspaper")
		{
			return false;
		}
		return true;
	}

	/// <summary>
	/// 原版整数除法口径：`mBodyHealth &lt; mBodyMaxHealth * 分子 / 分母`
	/// （`270 * 2 / 3 = 180` 时 180 不掉、179 才掉，与 `ratio &lt; 2/3` 差一血的部分对齐）
	/// </summary>
	internal bool is_body_below(int numerator, int denominator)
	{
		if (health == null || denominator <= 0)
		{
			return false;
		}
		int threshold = health.maximum * numerator / denominator;
		return health.current < threshold;
	}

	/// <summary>
	/// 掉胳膊：藏**下臂 + 手**、大臂留着换断口贴图（原版 `SetupReanimForLostArm()`），
	/// 同时喷手臂粒子 + `limbs_pop`（原版同函数尾部 + `DropArm()` 的 `FOLEY_LIMBS_POP`）
	/// </summary>
	internal void _drop_arm()
	{
		if (!can_drop_arm())
		{
			return;
		}
		_has_arm = false;
		GodotDictionary parts = _lost_arm_parts();
		var hidden = new Godot.Collections.Array<StringName>();
		foreach (Variant prefix in parts["hidden"].AsGodotArray())
		{
			hidden.Add(prefix.AsStringName());
		}
		_add_hidden_prefixes(hidden);
		if (parts["upper"].AsStringName() != "")
		{
			_apply_gear_texture(parts["upper"].AsStringName(), parts["upper_broken"].AsString());
		}
		if (!is_in_pool())
		{
			ZombieParticles.drop_arm(this, parts["particle"].AsStringName());
		}
	}

	/// <summary>
	/// 本类型的掉胳膊部件表：原版 `SetupReanimForLostArm()` 的 switch；
	/// 目前只接共用 `Zombie.reanim` 的 default 分支与撑杆跳，其余特殊种等各自行为移植
	/// </summary>
	internal GodotDictionary _lost_arm_parts()
	{
		if (definition != null && definition.is_pole_vaulter())
		{
			return LOST_ARM_POLE_VAULTER;
		}
		if (definition != null && definition.is_football())
		{
			return LOST_ARM_FOOTBALL;
		}
		if (definition != null && definition.is_dancer())
		{
			return LOST_ARM_DANCER;
		}
		if (definition != null && definition.is_backup_dancer())
		{
			return LOST_ARM_BACKUP_DANCER;
		}
		return LOST_ARM_DEFAULT;
	}

	/// <summary>
	/// 掉头：藏 `anim_head` / `anim_hair` / `anim_tongue`（原版 `SetupReanimForLostHead()`），
	/// 同时喷头部粒子 + `limbs_pop`（原版 `DropHead()` 末尾）
	///
	/// 原版 `DropHead()` 里还有三件：`StopZombieSound()`（停掉嘴里那声低吼）、
	/// `DropLoot()`（战利品当场掉，不等倒地）、换红眼「带伤口」的头贴图。
	/// </summary>
	internal void _drop_head()
	{
		_has_head = false;
		_add_hidden_prefixes(LOST_HEAD_PREFIXES);
		if (zombotany != null)
		{
			// 原版 `Zombie.cpp:3895-3902`：植物头那颗 reanim 直接 `ReanimationDie()`（瞬间消失、
			// 无死亡动画），然后 return——不喷 `PARTICLE_ZOMBIE_HEAD`，也不换红眼伤口头。
			zombotany.on_head_lost();
			request_loot("head");
			return;
		}
		ZombieParticles.drop_head(this);
		_apply_head_override(true);
		request_loot("head");
	}

	/// <summary>
	/// 给部件遮罩追加隐藏前缀（掉头 / 掉胳膊这类运行时变化；静态遮罩仍归 `ZombieDef`）
	/// </summary>
	internal void _add_hidden_prefixes(Godot.Collections.Array<StringName> prefixes)
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		zombie_animator.add_hidden_prefixes(prefixes);
	}

	#endregion

	#region 进屋

	/// <summary>
	/// 联机客户端：这一只只是「房主那一只的画面」
	///
	/// 不自己走路（`walk.passive`，位置每帧由快照写）、不啃植物、不触发进屋判负 ——
	/// 血量 / 位置 / 存活由房主快照拉齐。死亡仍走本体的 `die()`，倒地动画照播。
	/// 见 Dream `NetplayStateSync` 的「客户端僵尸只渲染、判定组件禁用」。
	/// </summary>
	internal void set_puppet(bool value)
	{
		_puppet = value;
		if (!value)
		{
			return;
		}
		if (walk != null)
		{
			walk.passive = true;
		}
		if (eat != null)
		{
			eat.SetProcess(false);
		}
		set_eat_blocked(true);
		if (vault != null)
		{
			vault.SetProcess(false);
		}
	}

	/// <summary>
	/// 走到棋盘边缘（原版 `CheckForBoardEdge()` → `Board::ZombiesWon()`）：信号只发一次
	///
	/// 停掉行走与啃食组件，剩下的交给宿主（`BattleManager` 订阅 `reached_house` 判负）。
	/// </summary>
	public void on_reached_house()
	{
		if (_puppet)
		{
			// 木偶：进屋与否由房主说了算（快照会把 x 拉回去），本地不许判负
			return;
		}
		if (_house_reached)
		{
			return;
		}
		_house_reached = true;
		if (walk != null)
		{
			walk.passive = true;
		}
		if (eat != null)
		{
			eat.SetProcess(false);
		}
		if (vault != null)
		{
			vault.SetProcess(false);
		}
		EmitSignal(SignalName.reached_house);
	}

	#endregion

	#region 收场

	/// <summary>
	/// 默认收场：按原版 `PlayDeathAnim()` 切 `death`（24~30 fps、混 0.2 秒），播完停在末帧，
	/// 再按 `UpdateDeath()` 让尸体停 0.9 秒、最后 0.1 秒淡出才移除
	/// </summary>
	/// <summary>
	/// 原版 `FOLEY_ZOMBIE_FALLING`：倒地尸体砸到地面那一声（两个样本随机）
	/// </summary>
	internal static readonly Godot.Collections.Array<string> FALL_SOUNDS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/zombie_falling_1.ogg",
		"res://pak/sounds/zombie_falling_2.ogg",
	};

	/// <summary>
	/// 落地音的限流键（口径同 `ZombieChewEffect`：一个 FoleyType 一条）
	/// </summary>
	internal static readonly StringName FALL_GATE_KEY = "foley:zombie_falling";

	/// <summary>普通系倒地动画「普通 / 超长 / death2」三档的落地相位（原版 0.77 / 0.788 / 0.71）</summary>
	internal const float DEATH_FALL_PHASE = 0.77f;
	internal const float SUPERLONG_FALL_PHASE = 0.788f;
	internal const float DEATH_2_FALL_PHASE = 0.71f;

	/// <summary>
	/// 原版 `Zombie::UpdateDeath()` 的 `aFallTime`：倒地动画播到这个相位、尸体砸地，响一声。
	/// `-1` = 这一型没有这一拍（水池里的尸体，以及冰车 / 蹦极 / 投石车 / 小鬼 / 僵王）。
	/// 普通系按倒地动画的分支三选一（`anim_superlongdeath` 0.788 / `anim_death2` 0.71 / 其余 0.77）。
	/// </summary>
	private float _fall_phase()
	{
		if (definition == null)
		{
			return -1.0f;
		}
		if (definition.falls_like_normal)
		{
			return _normal_fall_phase();
		}
		return definition.fall_phase;
	}

	/// <summary>普通系三档倒地相位（`anim_superlongdeath` / `anim_death2` / 其余）</summary>
	private float _normal_fall_phase()
	{
		if (anim_state != null && anim_state.is_in_state(ANIM_DIE_LONG))
		{
			return SUPERLONG_FALL_PHASE;
		}
		if (anim_state != null && anim_state.is_in_state(ANIM_DIE_2))
		{
			return DEATH_2_FALL_PHASE;
		}
		return DEATH_FALL_PHASE;
	}

	/// <summary>
	/// 倒地动画里判「这一帧尸体砸地了」：跨过 `aFallTime` 那拍播 `FOLEY_ZOMBIE_FALLING`，
	/// 两只巨人再叠一声 `FOLEY_THUMP`（原版 `UpdateDeath()` 11113~11119）。
	/// </summary>
	private void _check_fall_sound()
	{
		if (_fall_sound_played || _in_pool || animator == null)
		{
			return;
		}
		float fall_time = _fall_phase();
		if (fall_time <= 0.0f)
		{
			return;
		}
		StringName anim_name = animator.get_current_animation();
		if (anim_name == "")
		{
			return;
		}
		float length = animator.get_animation_length(anim_name);
		float playback = animator.get_playback_position(anim_name);
		if (length <= 0.0f || playback < 0.0f)
		{
			return;
		}
		float phase = Mathf.PosMod(playback, length) / length;
		float previous = _fall_phase_prev;
		_fall_phase_prev = phase;
		if (previous < 0.0f)
		{
			return;
		}
		float advance = phase - previous;
		if (advance < 0.0f)
		{
			advance += 1.0f;
		}
		if (advance <= 0.0f || advance > 0.5f)
		{
			return;
		}
		float distance = fall_time - previous;
		if (distance < 0.0f)
		{
			distance += 1.0f;
		}
		if (distance >= advance)
		{
			return;
		}
		_fall_sound_played = true;
		string path = FALL_SOUNDS[(int)(GD.Randi() % (uint)FALL_SOUNDS.Count)];
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(path), 0.0f, FALL_GATE_KEY);
		if (definition != null && definition.has_tag(ZombieDef.TAG_HEAVY_FALL))
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(ZombieGargantuarComponent.SOUND_SMASH), 0.0f);
		}
	}

	/// <summary>
	/// 爆胎收场（原版 `ZamboniDeath()` / `CatapultDeath()` 的非 spike 分支 + `UpdateDeath()` 里
	/// 冰车 `mPhaseCounter` 归零那一发，`Zombie.cpp` 7682~7685 / 7704~7706 / 11174~11220）：
	/// `PARTICLE_ZAMBONI_EXPLOSION` / `PARTICLE_CATAPULT_EXPLOSION` at `(mPosX+80, mPosY+60)`、
	/// `FOLEY_EXPLOSION`、`DieWithLoot()` —— **不留尸体**，当场摘掉。
	///
	/// 两条路会走进来：① 本体血量打空（普通伤害致死，原版 `TakeBodyDamage()` 直接 `*Death()`）；
	/// ② 地刺扎破轮胎后 2.8 秒（组件数完 `mPhaseCounter` 再 `die(DeathMethods.BURST)`）。
	/// 冰车爆胎抽到 `anim_wheelie2` 时原版换 `PARTICLE_ZAMBONI_EXPLOSION2`（甩件箱右移 100、
	/// 车头 / 轮子 / 刷子从车头那一侧飞出来），见 `ZombieParticles.vehicle_explosion()` 的 `flipped`。
	/// </summary>
	public override void _play_burst_death()
	{
		state = State.DIE;
		_stop_actions_for_mow();
		bool is_zamboni = definition != null && definition.is_zamboni();
		bool flipped = is_zamboni && zamboni != null && zamboni.is_flipped();
		// 爆炸声由 `vehicle_explosion()` 一起播（`EXPLOSION_FOLEY`），别重复
		ZombieParticles.vehicle_explosion(this, is_zamboni, flipped);
		request_loot("death");
		_dispose();
	}

	public override void _play_default_death()
	{
		state = State.DIE;
		// 原版 `DieNoLoot()` 起手就清 `mYuckyFace` + `ShowYuckyFace(false)`：
		// 恶心脸不能带进尸体，恶心期间定格的动画器也得放开，否则倒地动画停在第一帧
		clear_yuck();
		if (_mowed || _burned)
		{
			_dispose();
			return;
		}
		// 冰车 / 投石车：原版 `TakeBodyDamage()` 的 `mBodyHealth <= 0` 两支直接走
		// `ZamboniDeath()` / `CatapultDeath()`（爆车 + `DieWithLoot()`，不播倒地），
		// 所以这里不能落进下面的倒地动画
		if (definition != null && (definition.is_zamboni() || definition.is_catapult()))
		{
			_play_burst_death();
			return;
		}
		// 原版 `PlayDeathAnim()` 只有 `TakeBodyDamage()` 一支会调，而它前面必过
		// `UpdateDamageStates()` —— 血量 ≤ 0 一定 < 1/3，头早就飞了，所以原版的倒地尸体
		// 一律无头。伤害致死那一发已由 `_drop_head_if_lethal()` 摘过头；调试「全部杀死」
		// 这类**非伤害致死**直接 `die(DEFAULT)` 时没人补，尸体就会带着头倒下。
		// 这里统一补齐（冰车 / 蹦极 / 投石车 / 巨人 / 飞行 / 僵王本来就不能掉部件，照旧跳过）。
		if (_has_head && definition != null && definition.can_lose_body_parts())
		{
			_drop_head();
		}
		// 防具同理：原版 `PlayDeathAnim()` 起手就有 `DropShield(1U)`，而头盔在那条路上必然
		// 先被伤害打掉（护甲先吃伤害才轮到本体），所以倒地时两样都不在身上。非伤害致死
		// 没有这两步，这里一起补，别让尸体顶着路障 / 铁桶 / 铁网门倒下。
		_drop_armor();
		bool pole_dropped = false;
		if (definition != null && definition.is_pole_vaulter() && !_vaulted)
		{
			_vaulted = true;
			pole_dropped = true;
			var pole_animator = animator as ZombieAnimator;
			if (pole_animator != null)
			{
				pole_animator.add_hidden_prefixes(VAULT_POLE_TRACKS);
			}
			ZombieParticles.drop_pole(this);
		}
		// 原版 `PlayDeathAnim()` 对 `ZOMBIE_FLAG` 先 `DropFlag()`：旗子甩出去、杆脱手，
		// 别让尸体举着旗倒下
		if (definition != null && definition.has_flag_pole())
		{
			_drop_flag_for_mow();
		}
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		_swimming = false;
		bool drown = _in_pool && anim_state != null && anim_state.has_state(ANIM_DIE_WATER);
		StringName die_state = drown ? ANIM_DIE_WATER : _pick_death_state();
		float rate = die_state == ANIM_DIE_LONG ? SUPERLONG_DEATH_RATE : get_death_anim_rate();
		// 除的是倒地动画**自己**的帧率（舞王 / 伴舞 24fps），不是 `REANIM_FPS`
		float speed = _role_anim_rate(ZombieDef.ROLE_DIE, rate);
		float blend = pole_dropped ? 0.0f : TRANSITION_BLEND_SECONDS;
		if (!play_state(die_state, false, false, speed, blend))
		{
			_dispose();
			return;
		}
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.set_attachments_visible(false);
			if (_in_pool)
			{
				zombie_animator.remove_shown_prefix("Zombie_whitewater");
				zombie_animator.remove_shown_prefix("Zombie_whitewater2");
			}
		}
		if (anim_state != null && !_death_signal_bound)
		{
			_death_signal_bound = true;
			anim_state.state_finished += _on_animation_state_finished;
		}
		if (IsInsideTree())
		{
			SceneTreeTimer timer = GetTree().CreateTimer(_death_sequence_seconds(speed));
			timer.Timeout += _dispose;
		}
	}

	/// <summary>
	/// 倒地三选一（原版 `Zombie::PlayDeathAnim()` 的 `aDeathAnimHit`）：
	/// 先判超长倒地（命中 99 且门槛全过），再 `&gt; 50` 换 `death2`，否则普通 `death`。
	/// 这两段不是每种僵尸都有（冰车 / 投石车 / 蹦极本来就没有 death），状态没登记就退回 `die`。
	/// </summary>
	internal StringName _pick_death_state()
	{
		int roll = GD.RandRange(0, 99);
		if (roll == 99 && _can_play_superlong_death())
		{
			return ANIM_DIE_LONG;
		}
		if (roll > 50 && anim_state != null && anim_state.has_state(ANIM_DIE_2))
		{
			return ANIM_DIE_2;
		}
		return ANIM_DIE;
	}

	/// <summary>
	/// 原版 `aCanDoSuperLongDeath = HasFinishedAdventure() || mBoard-&gt;mLevel &gt; 5`，
	/// 另要 `mChilledCounter == 0` 且 `CountZombiesOnScreen() &lt;= 5`。
	/// 本作僵尸拿不到棋盘级 `mLevel`，用个人档关卡近似（二周目恒真）——差异见 `模块/僵尸.md` §6。
	/// </summary>
	internal bool _can_play_superlong_death()
	{
		if (anim_state == null || !anim_state.has_state(ANIM_DIE_LONG))
		{
			return false;
		}
		if (is_chilled())
		{
			return false;
		}
		if (_count_zombies_on_screen() > SUPERLONG_DEATH_MAX_ZOMBIES)
		{
			return false;
		}
		PlayerProfile profile = UserManager.Instance.get_current_profile();
		if (profile == null)
		{
			return false;
		}
		return profile.finished_adventure > 0 || profile.level > 5;
	}

	/// <summary>
	/// 原版 `Board::CountZombiesOnScreen()`：有头、没死 / 没在倒地、没被魅惑的场上僵尸
	/// </summary>
	internal int _count_zombies_on_screen()
	{
		Node parent = get_effect_layer();
		if (parent == null)
		{
			return 0;
		}
		int count = 0;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Zombie other || other == this)
			{
				continue;
			}
			if (other.is_alive() && other.has_head() && !other.is_mind_controlled())
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 从切倒地到实体消失的秒数：倒地动画本身 + 尸体停留淡出 + 余量（兜底计时用）
	/// </summary>
	internal float _death_sequence_seconds(float speed)
	{
		float length = 0.0f;
		if (animator is ZombieAnimator zombie_animator)
		{
			length = zombie_animator.get_current_animation_length();
		}
		return length / Mathf.Max(speed, 0.01f) + _death_fade_seconds() + DIE_FALLBACK_MARGIN;
	}

	/// <summary>
	/// 尸体停留 + 淡出的总时长：陆地 0.9 秒停留 + 0.1 秒淡出；
	/// 水里原版 `mZombieFade = 10`，整只 0.1 秒就化掉，只剩一圈水花
	/// </summary>
	internal float _death_fade_seconds()
	{
		return _in_pool ? DEATH_FADE_ALPHA_SECONDS : DEATH_FADE_SECONDS;
	}

	/// <summary>
	/// 状态机报「一次性状态播完」：倒地收场；潜水僵尸上浮播完接啃食
	/// </summary>
	internal void _on_animation_state_finished(StringName finished_state)
	{
		if (finished_state == ANIM_DIE || finished_state == ANIM_DIE_WATER
			|| finished_state == ANIM_DIE_2 || finished_state == ANIM_DIE_LONG)
		{
			_start_death_fade();
		}
		else if (finished_state == ANIM_SURFACE && state == State.EAT && is_alive())
		{
			play_state(ANIM_EAT, false, false, AnimationStateMachine.NO_SPEED, 0.0f);
		}
		else if (finished_state == ANIM_SINK && pool != null)
		{
			pool.finish_down_from_eat();
		}
	}

	/// <summary>
	/// 原版 `UpdateDeath()` 的 `mZombieFade = 100`：尸体按倒地末帧停住，最后一小段才淡出
	/// </summary>
	internal void _start_death_fade()
	{
		if (_death_fade_started)
		{
			return;
		}
		_death_fade_started = true;
		_death_fade_left = _death_fade_seconds();
		_apply_death_fade();
	}

	/// <summary>
	/// 每帧递减尸体停留计数：1 秒 → 0，计数到 0 才 `DieNoLoot()`（= `_dispose()`）
	/// </summary>
	internal void _advance_death_fade(float delta)
	{
		if (!_death_fade_started || _death_fade_left <= 0.0f)
		{
			return;
		}
		_death_fade_left = Mathf.Max(_death_fade_left - delta, 0.0f);
		_apply_death_fade();
		if (_death_fade_left <= 0.0f)
		{
			_dispose();
		}
	}

	/// <summary>
	/// 原版 `DrawReanim()`：`alpha = ClampInt(255 * mZombieFade / 10, 0, 255)`
	/// → 前 0.9 秒整只不透明，最后 0.1 秒线性淡到 0
	/// </summary>
	internal void _apply_death_fade()
	{
		var zombie_animator = animator as ZombieAnimator;
		if (zombie_animator == null)
		{
			return;
		}
		zombie_animator.set_body_alpha(_death_fade_left / DEATH_FADE_ALPHA_SECONDS);
	}

	/// <summary>
	/// 灰烬：本体与影子整只隐藏，换成炭黑尸体，然后立刻移除（原版 `ApplyBurn()` 的换尸体分支）
	///
	/// 掉盔甲 / 清冰冻 / 置 `_burned` 在 `apply_burn()` 里（那是烧的结算）；
	/// 这里只管「画面怎么收」，别的来源也可以直接 `die(DeathMethods.ASH)`。
	/// </summary>
	public override void _play_ash_death()
	{
		state = State.DIE;
		clear_yuck();
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		if (walk != null)
		{
			walk.passive = true;
		}
		if (eat != null)
		{
			eat.SetProcess(false);
		}
		if (vault != null)
		{
			vault.SetProcess(false);
		}
		if (hit_flash != null)
		{
			hit_flash.SetProcess(false);
		}
		if (animator != null)
		{
			animator.Visible = false;
		}
		_spawn_charred();
		_dispose();
	}

	/// <summary>
	/// 碾压：推车那条路（`mow_down()`）先演完翻滚，末尾才 `die(CRUSH)`，到这里只剩收场；
	/// 直接 `die(DeathMethods.CRUSH)` 时补一段翻滚再消失（原版 `Squish()` 的载具碾过）
	/// </summary>
	public override void _play_crush_death()
	{
		if (_mowed || is_boss())
		{
			_dispose();
			return;
		}
		_begin_mow();
	}

	public override string _log_tag()
	{
		return "Zombie";
	}

	/// <summary>
	/// 注入的服务 `Callable` 有没有真接上（GDScript `Callable.is_valid()` 的等价判断）
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Target != null || callable.Delegate != null;
	}

	#endregion

	#region P0-2 窄接口（IZombieBattle 的宿主侧实现）

	/// <summary>
	/// 本只的注册表定义（组件过 `IZombieBattle` 读，别直拿字段）
	/// </summary>
	public ZombieDef get_def()
	{
		return definition;
	}

	/// <summary>
	/// 是否已被小推车碾过（行为状态记在 `state`；这一状态不再吃残血流失）
	/// </summary>
	public bool is_mowered()
	{
		return state == State.MOWERED;
	}

	/// <summary>
	/// 矿工是否还在地下（地面僵尸的索敌不该咬他）
	/// </summary>
	public bool is_underground()
	{
		return digger != null && digger.is_underground();
	}

	/// <summary>
	/// 蹦极是否还在空中段（地面僵尸的索敌不该咬他）
	/// </summary>
	public bool is_bungee_airborne()
	{
		return bungee != null && bungee.is_airborne_phase();
	}

	/// <summary>
	/// 僵王当前是否可打（没低头时不可打）
	/// </summary>
	public bool is_boss_vulnerable()
	{
		return boss != null && boss.is_vulnerable();
	}

	/// <summary>
	/// 脑子吃完 / 换轮：断开本行的脑子目标
	/// </summary>
	public void clear_brain_target()
	{
		brain_target = null;
	}

	/// <summary>
	/// 原版 `EatPlant()` 的白名单：这一口能不能咬（植物侧口径，组件不直接认识 `Plant` 的那半套）
	/// </summary>
	public bool accepts_plant_bite(Plant plant)
	{
		return plant != null && plant.accepts_zombie_bite(this);
	}

	/// <summary>
	/// 迷糊菇策反（植物侧口径）：成功返回 true，植物当场 `Die()`
	/// </summary>
	public bool try_hypnotize_plant(Plant plant)
	{
		return plant != null && plant.try_hypnotize(this);
	}

	/// <summary>
	/// 咬合演出（组件过接口触发，不直接认识 `ZombieChewEffect`）
	/// </summary>
	public void play_chew_effect(Plant prey)
	{
		ZombieChewEffect.play(this, prey);
	}

	/// <summary>
	/// 橄榄球脚下扬尘（组件过接口触发，不直接认识 `ZombieParticles`）
	/// </summary>
	public void spawn_foot_dust()
	{
		ZombieParticles.dust_foot(this);
	}

	#endregion
}
