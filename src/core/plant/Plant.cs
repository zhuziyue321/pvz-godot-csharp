using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一株植物：`PlantDef`（`plant` 表里的 `pvz:&lt;plant_id&gt;`）+ `PlantAnimator` + 血量。
///
/// 建法（不要 `Plant.new()` 之后自己接动画）：
///   var plant := PlantRegistry.create_plant(ModLoader.registries, &amp;"pvz:peashooter")
///   add_child(plant)          ## 入树后自动播 `idle`
///   plant.set_cell(2, 4)      ## 行 / 列；像素位置等草坪层接上再换算
///
/// 行为边界：落位 / 待机 · 射击 · 睡眠 · 眨眼动画 / 血量 / 死亡即消失 / 行为组件装配 归这里；
/// 开火 / 产阳光 / 爆炸 / 吞食在 `components/` 里（`PlantShooterComponent` 等），
/// 咖啡豆唤醒、卡片与图鉴还没移植。
///
/// 朝向：植物原画朝右（`_native_facing() = 1`），被魅惑朝左由 `set_facing(-1)` 镜像，
/// 本类不收口「魅惑」这件事本身。
///
/// 移植自 `src/core/plant/plant.gd`（`extends Entity`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Plant : Entity
{
	/// <summary>
	/// 占格碰撞框尺寸（原版 `Plant::PlantInitialize()` 的 `mWidth/mHeight = 80x80`）
	///
	/// 吃植物（`ZombieEatComponent`）/ 撑杆跳（`ZombieVaultComponent`）/ 调试框都以它为准，
	/// 组件别再各存一份 `PLANT_RECT_SIZE`。
	/// </summary>
	public static readonly Vector2 COLLISION_SIZE = new Vector2(80.0f, 80.0f);

	/// <summary>
	/// 原版逻辑帧率（100 tick/s）：闪白计数是 tick 口径
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 被啃闪白的峰值与衰减（原版 `Zombie::AnimateChewEffect()` 每口顶到 25 tick，每 tick 掉 1）
	/// </summary>
	public const float EATEN_FLASH_TICKS = 25.0f;

	/// <summary>
	/// 亮度 = 计数 × 3（原版 `ClampInt(mEatenFlashCountdown * 3, 0, 255)`）
	/// </summary>
	public const float EATEN_FLASH_GRAYNESS_PER_TICK = 3.0f;

	/// <summary>
	/// additive 灰度的满值口径（原版 255）
	/// </summary>
	public const float FLASH_FULL_GRAYNESS = 255.0f;

	/// <summary>
	/// 被啃后待机动画定住多久（原版 `Zombie::EatPlant()` 的 `mRecentlyEatenCountdown = 50`）
	/// </summary>
	public const float EATEN_FREEZE_SECONDS = 0.5f;

	/// <summary>
	/// 原版 `Plant::DoBlink()`：`mBlinkCountdown = 400 + Rand(400)` tick（4~8 秒一次）
	/// </summary>
	public const int BLINK_TICKS_MIN = 400;

	public const int BLINK_TICKS_MAX = 800;

	/// <summary>
	/// 原版 `Plant::AttachBlinkAnim()`：`aBlinkReanim-&gt;mAnimRate = 15.0`
	/// </summary>
	public const float BLINK_FPS = 15.0f;

	/// <summary>
	/// 原版 `PlayBodyReanim()` 的 `theBlendTime = 20`：20 tick（100 tick/s）= 0.2 秒的换动作混合。
	/// 原版几乎每个换动作点都传它（射击 20 / 回待机 20 / 睡眠 20 / 土豆雷起身 20），
	/// 只有咀嚼、窝瓜下砸、爆炸这类「接缝本来就是同一姿势」的传 0。
	/// </summary>
	public const float TRANSITION_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// 原版少数换动作只混 10 tick（胆小菇趴下 / 起身、窝瓜回头、咬咬碑落地后转啃）
	/// </summary>
	public const float SHORT_BLEND_SECONDS = 0.1f;

	/// <summary>
	/// R2GA 转出的 `.tres` 默认 12 fps（实际按动画自己的 `step` 折算）
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `PARTICLE_MINDCONTROL`：20 颗光点向外散开（`MindControl.xml`）
	/// </summary>
	public static readonly GodotDictionary MIND_CONTROL_PARTICLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/MindControl.png" },
		{ (Variant)"count_min", (Variant)20 },
		{ (Variant)"count_max", (Variant)20 },
		{ (Variant)"duration", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"radius_min", (Variant)30.0f },
		{ (Variant)"radius_max", (Variant)30.0f },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)110.0f },
		{ (Variant)"even_spacing", (Variant)true },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.7f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)0.7f, (Variant)0.85f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.8f, (Variant)0.5f }, (Variant)new GodotArray { (Variant)0.3f, (Variant)1.0f } } },
		{ (Variant)"friction_x", (Variant)0.1f },
		{ (Variant)"friction_y", (Variant)0.1f },
		{ (Variant)"spin_start", (Variant)180.0f },
	};

	/// <summary>
	/// 原版 `FOLEY_FLOOP`：迷糊菇生效
	/// </summary>
	public const string HYPNOSIS_SOUND = "res://pak/sounds/floop.ogg";

	/// <summary>
	/// 模仿者复制体的洗淡近似（原版 `FILTERVARIATION_WASHED_OUT`）：整体压到 62% 灰
	/// </summary>
	public static readonly Color IMITATER_WASHED_TINT = new Color(0.62f, 0.62f, 0.62f, 1.0f);

	/// <summary>
	/// 原版 `FILTERVARIATION_LESS_WASHED_OUT` 的近似：75% 灰
	/// </summary>
	public static readonly Color IMITATER_LESS_WASHED_TINT = new Color(0.75f, 0.75f, 0.75f, 1.0f);

	/// <summary>
	/// 原版 `Plant::DrawSeedType()` 里用「轻洗淡」的五张：迷糊菇 / 窝瓜 / 土豆雷 / 大蒜 / 莲叶
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> IMITATER_LESS_WASHED_IDS = new Godot.Collections.Array<StringName>
	{
		"pvz:hypno_shroom",
		"pvz:squash",
		"pvz:potato_mine",
		"pvz:garlic",
		"pvz:lily_pad",
	};

	/// <summary>
	/// 原版 `Plant::Squish()`：被碾后尸体留在场上 `mDisappearCountdown = 500` tick
	/// </summary>
	public const int SQUISH_TICKS = 500;

	/// <summary>
	/// 原版 `FOLEY_SQUISH`（pak 里没有 squish 音，用最接近的 splat2）
	/// </summary>
	public const string SQUISH_SOUND = "res://pak/sounds/splat2.ogg";

	/// <summary>
	/// 原版 `Squish()` 里「一压就炸」的灰烬植物
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> SQUISH_EXPLOSIVE_IDS = new Godot.Collections.Array<StringName>
	{
		"pvz:cherry_bomb",
		"pvz:jalapeno",
		"pvz:doom_shroom",
		"pvz:ice_shroom",
		"pvz:explode_o_nut",
	};

	/// <summary>
	/// 睡眠 Z 的贴图（`Dream` 自制素材；原版是 `REANIM_SLEEPING` 里那三个 Z）
	/// </summary>
	public const string SLEEP_Z_TEXTURE = "res://assets/image/plant/zzz.png";

	/// <summary>
	/// 三个 Z 的基准位置（相对格子左上；原版睡眠 reanim 挂在 `(mX + 50, mY + 40)`）
	/// </summary>
	public static readonly Godot.Collections.Array<Vector2> SLEEP_Z_OFFSETS = new Godot.Collections.Array<Vector2>
	{
		new Vector2(50.0f, 18.0f),
		new Vector2(58.0f, 0.0f),
		new Vector2(66.0f, -18.0f),
	};

	/// <summary>
	/// 原版 Z 的尺寸约 24x36（200x300 的原图缩到 0.12）
	/// </summary>
	public const float SLEEP_Z_SCALE = 0.12f;

	/// <summary>
	/// 本株在注册表里的定义（`setup()` 成功后才有）
	/// </summary>
	public PlantDef definition = null;

	/// <summary>
	/// 行为组件（射击 / 产阳光 / 爆炸 / 吞食；没有行为的植物为 null）
	/// </summary>
	public PlantBehaviorComponent behavior = null;

	/// <summary>
	/// 白天蘑菇睡着（原版 `mIsAsleep`）：行为停摆、画面播 `sleep`
	/// </summary>
	private bool _asleep = false;

	/// <summary>
	/// 被碾扁（原版 `mSquished`）：行为停摆、尸体留在场上 500 tick 再消失
	/// </summary>
	private bool _squished = false;

	private float _squish_left = 0.0f;

	/// <summary>
	/// 花盆 / 莲叶落地 100 tick 无敌（原版 `STATE_FLOWERPOT_INVULNERABLE` / `STATE_LILYPAD_INVULNERABLE`）
	/// </summary>
	private float _invul_left = 0.0f;

	/// <summary>
	/// 咖啡豆唤醒的 100 tick 弹跳（原版 `mWakeUpCounter`）
	/// </summary>
	private float _wake_left = 0.0f;

	private float _wake_sound_left = 0.0f;

	/// <summary>
	/// 睡觉时头顶的三个 Z（原版 `REANIM_SLEEPING` 的近似）
	/// </summary>
	private Node2D _sleep_z_root = null;

	private Godot.Collections.Array<Sprite2D> _sleep_z_sprites = new Godot.Collections.Array<Sprite2D> {  };

	private float _sleep_z_phase = 0.0f;

	/// <summary>
	/// 本场是不是夜晚（原版 `mBoard` 的昼夜）；没有地图（图鉴 / 卡面）按夜晚，免得预览里睡成一片
	/// </summary>
	private bool _stage_is_night = true;

	/// <summary>
	/// 同格叠种层数（0 = 直接种在格上；1 = 种在莲叶 / 咖啡豆下面那株之上）
	/// </summary>
	public int stack_level = 0;

	/// <summary>
	/// 本株是不是模仿者变出来的（原版 `mImitaterType != SEED_NONE` 的同一件事）
	///
	/// 只有 `BattleManager.morph_plant()` 建的那株会是 true；本体永远是 false（原版本体只是
	/// `SEED_IMITATER`，洗淡的是「变出来的那株」）。
	/// </summary>
	public bool is_imitater_copy = false;

	/// <summary>
	/// 模仿者本体的「被模仿植物」id（`pvz:peashooter`；空 = 不是模仿者 / 还没挑）
	///
	/// 由 `BattleManager.place_plant()` 按卡面写入，`PlantImitaterComponent` 变身时读它。
	/// 注意：**模仿者本体自己的 `id` 仍是 `pvz:imitater`**（原版 `mSeedType = SEED_IMITATER` +
	/// `mImitaterType` 两个字段），所以被吃 / 被铲 / 图鉴都按「模仿者本体」算。
	/// </summary>
	public StringName imitater_target = "";

	/// <summary>
	/// 待机用的动作名（阳光菇长大后切成 `bigidle`；默认 `idle`）
	/// </summary>
	public StringName idle_role = PlantDef.ROLE_IDLE;

	/// <summary>
	/// 外部给的闪白强度（0~1；产阳光的「憋亮」走这里）
	/// </summary>
	private float _flash_amount = 0.0f;

	/// <summary>
	/// 被啃闪白剩余 tick（原版 `mEatenFlashCountdown`）
	/// </summary>
	private float _eaten_flash_ticks = 0.0f;

	/// <summary>
	/// 被啃停摆剩余秒数（原版 `mRecentlyEatenCountdown`）
	/// </summary>
	private float _eaten_freeze_left = 0.0f;

	/// <summary>
	/// 距下一次眨眼还有多少秒（单场景植物；豌豆系由 `PlantAnimator` 管，地雷由行为组件管）
	/// </summary>
	private float _blink_countdown = 0.0f;

	/// <summary>
	/// 正在播的眨眼动画名（空 = 没在眨）
	/// </summary>
	private StringName _blink_anim = "";

	/// <summary>
	/// 眨眼叠层（单场景植物专用：主层照常播待机，这层只画闭眼 / 表情部件）
	/// </summary>
	private ReanimAnimator _blink_layer = null;

	/// <summary>
	/// 眨眼期间按住了「眨眼 + 待机」的可见并集（见 `_play_blink_animation()`）
	/// </summary>
	private bool _blink_union_held = false;

	/// <summary>
	/// 装配：`PlantDef` → 身份 / 血量（`PlantDef.health`，原版 `mPlantHealth`）+ 动画 + 行为组件
	/// </summary>
	public bool setup(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:145");
	}

	/// <summary>
	/// 按 `PlantDef.behavior` 挂行为组件（只创建、`setup()` 之后再 `add_child`，组件的 `_ready()` 才有参数）
	///
	/// 没写 `behavior` 的植物只是站着 —— 表里是全植物，行为分批补，不因缺行为报错。
	/// </summary>
	public void _setup_behavior()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:163");
	}

	/// <summary>
	/// 植物播放器：`PlantAnimator`（角色别名走 `PlantDef`；战斗里优先分层播放）
	///
	/// 豌豆系（有 `idle` + `head_idle` + `shooting` + `blink`）走 `setup_layered()`：
	/// 身体 / 头 / 眨眼三层叠播，等于原版 `mBodyReanimID` + `mHeadReanimID` + `mBlinkReanimID`。
	/// 其它植物（以及分层场景缺挂点）退回单场景 `setup()`，行为与原来一致。
	/// </summary>
	public override ReanimAnimator _create_animator()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:230");
	}

	/// <summary>
	/// 影子参数：原版 `Plant::DrawShadow()` 的偏移 / 缩放 / 无影子名单，见 `ShadowProfile`
	/// </summary>
	public override ShadowProfile _shadow_profile()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:239");
	}

	/// <summary>
	/// 同一行内植物压在钉耙(20)之上、僵尸(30)之下（Dream：`row * 50 + 10`）
	///
	/// 叠种（莲叶 / 咖啡豆）每高一层多 2，同格时上层盖住下层，仍低于僵尸。
	/// </summary>
	public override int _z_index_offset()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:246");
	}

	/// <summary>
	/// 镜像：眨眼叠层是独立实例，`Entity._apply_facing()` 只翻主播放器，这里补上（魅惑朝左）
	/// </summary>
	public override void _apply_facing()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:251");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:257");
	}

	#region 动画

	/// <summary>
	/// 登记植物动画状态：待机 / 射击 / 睡眠（`Entity._setup_entity()` 调）
	///
	/// 射击是**一次性**动作，播完自动回待机；「动作 + 待机」的可见并集也登记在这里，
	/// 由状态机在进入 / 退出时整体开关（见 `AnimationStateMachine._enter_state()`）。
	/// 眨眼**不走状态机**：它要按「眨眼 + 待机」全帧可见并集播（见 `_play_blink_animation()`），
	/// 而状态机的并集只读第 0 帧，闭眼帧会被压掉。入口只有 `play_blink()`。
	/// </summary>
	public override void _setup_animation_states()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:280");
	}

	/// <summary>
	/// 直连播动画（组件播 `grow` / `bite` / `explode` …）：先撤掉眨眼按住的那套可见并集
	///
	/// 眨眼期间按的是「眨眼 + 待机」的并集（见 `_play_blink_animation()`）；别的动作这时起手，
	/// 若不撤掉，新动作只会按那两条的并集显示 —— 整株缺件。
	/// </summary>
	public override bool play_animation(StringName anim_name, bool loop = true, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:296");
	}

	/// <summary>
	/// 待机（`idle` 循环；别名表优先 `full_idle`，豌豆系才有头）
	///
	/// [param blend_seconds] 见 `Entity.play_animation()`：原版 `PlayIdleAnim()` 用
	/// `PlayBodyReanim(..., 20, rate)`，回到待机也带 0.2 秒混合（大嘴花吞完尤其明显）。
	/// </summary>
	public bool play_idle(float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:306");
	}

	/// <summary>
	/// 射击 / 产阳光等一次性动作：播完回待机
	///
	/// 豌豆系的 `shooting` 只画头（原版是「身体 idle + 头部 shooting」两条 reanim 叠着播），
	/// 状态机把「动作 + 待机」的可见部件并起来，身体不会在开火那一瞬间消失。
	/// [param speed] 原版 `mAnimRate / 12`（豌豆 35 fps → 2.92）。
	/// [param blend_seconds] 原版 `FindTargetAndFire()` 起手就是 `StartBlend(20)`：
	/// 头从待机任意相位硬切到 `shooting` 第 0 帧会跳一下，必须混 0.2 秒。
	/// </summary>
	public bool play_shoot(float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:326");
	}

	/// <summary>
	/// 后脑勺开火（双向射手）：原版 `mHeadReanimID2` 播 `anim_splitpea_shooting`，
	/// 与正面的头各播各的、互不打断（见 `PlantAnimator.play_back_shoot()`）。
	///
	/// 只有双向射手有这一层；其它植物 / 单场景实例静默返回 false。
	/// </summary>
	public bool play_back_shoot(float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:336");
	}

	/// <summary>
	/// 收掉正在播的眨眼（原版 `Plant::EndBlink()`）
	///
	/// 单场景植物的眨眼是自己播的一条动画，被别的动作顶掉后 `_blink_anim` 还挂着，
	/// `_advance_blink()` 下一帧会误判「眨眼被顶掉」再拉回待机 —— 于是吞掉刚刚起手的动作。
	/// 所以起手动作前必须显式清掉；分层实例由 `PlantAnimator._play_shoot_layers()` 收眨眼层。
	/// </summary>
	public void end_blink()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:349");
	}

	/// <summary>
	/// 睡眠（白天蘑菇）：循环
	///
	/// 原版 `SetSleeping()` 里 `StartBlend(20)` 后才换 `anim_sleep` —— 待机与睡姿差得远，
	/// 硬切会看到蘑菇「啪」地换了个姿势。
	/// </summary>
	public bool play_sleep(float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:358");
	}

	/// <summary>
	/// 眨眼（一次性，播完回待机）
	/// </summary>
	public bool play_blink()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:366");
	}

	/// <summary>
	/// 挂在茎轨上的点（豌豆口）按**当前姿势**换算；原版 `GetPeaHeadOffset()` 取的是 `mTransX/mTransY`
	///
	/// [param point] 是按基准帧量的坐标（`PlantShooterComponent.PEA_MUZZLE`）；
	/// 呼吸时茎在动，出膛点要跟着动 1 px 左右，不能拿常量直接当板坐标。
	/// </summary>
	public Vector2 get_attachment_offset(Vector2 point)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:374");
	}

	/// <summary>
	/// 白闪（0 = 原样，1 = 最亮）：原版 `mEatenFlashCountdown` 折算的 additive 提亮
	///
	/// 产阳光植物「冒阳光前憋亮」就靠它（见 `PlantSunComponent`），被啃的白闪走
	/// `flash_eaten()`；两条来源取**大值**（原版 `Plant::Draw()` 里是 else-if 互斥的同一份计数）。
	/// </summary>
	public void set_flash(float amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:385");
	}

	/// <summary>
	/// 模仿者本体记下「要变成谁」（`BattleManager.place_plant()` 在入树前写）
	/// </summary>
	public void set_imitater_target(StringName target)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:391");
	}

	/// <summary>
	/// 模仿者复制出来的植株：原版画的时候挂 `FILTERVARIATION_WASHED_OUT`（洗淡）
	///
	/// 这里用动画根节点的 `modulate` 近似压成灰；闪白 / 冰冻仍走 `Plant.set_flash()` 那套，
	/// 两者叠着看问题不大（原版也是滤镜与 additive 叠加）。
	///
	/// [param less_washed] 对应原版 `FILTERVARIATION_LESS_WASHED_OUT`：迷糊菇 / 窝瓜 / 土豆雷 /
	/// 大蒜 / 莲叶这五张原画本来就偏暗，洗淡轻一档（由 `BattleManager.morph_plant()` 按 id 判断）。
	/// </summary>
	public void set_imitater_copy(bool value, bool less_washed = false)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:402");
	}

	/// <summary>
	/// 碾压（原版 `Plant::Squish()`）：不扣血，按规则改成「整株压扁 / 触发爆炸 / 免疫」
	///
	/// 压扁伤害由冰车等载具用 `DamageKeys.TYPE_SQUISH` 发；这一钩子把血条完全让开，
	/// 只决定演出（原版 `Squish()` 根本不走 `TakeDamage`）。
	/// </summary>
	public override int _modify_damage(GodotDictionary damage)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:415");
	}

	/// <summary>
	/// 原版 `Squish()` 的收场：停行为、冻在当前帧、500 tick 后消失
	/// </summary>
	public void _squish()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:442");
	}

	/// <summary>
	/// 被压扁了没有（僵尸不再啃它、别的系统也别再把它当活植物）
	/// </summary>
	public bool is_squished()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:464");
	}

	/// <summary>
	/// 被僵尸咬一口：整株 additive 闪一下白 + 待机动画定住 0.5 秒
	///
	/// 原版两个计数在两个函数里一起被顶满：`Zombie::AnimateChewEffect()` 把
	/// `mEatenFlashCountdown` 顶到 25，`Zombie::EatPlant()` 把 `mRecentlyEatenCountdown` 置 50；
	/// `Plant::Animate()` 见后者 &gt; 0 就 `mAnimRate = 0` —— 于是被啃的植物「僵住不晃、每口闪白」。
	/// 由 `ZombieChewEffect` 每口调一次。
	/// 被啃白闪（原版 `Zombie::AnimateChewEffect()`，跟**咬合音效**的两个相位走，约 2 次/秒）
	/// </summary>
	public void note_eaten()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:475");
	}

	/// <summary>
	/// 被啃定身续期（原版 `Zombie::EatPlant()`：**每一口** 4 tick 都把 `mRecentlyEatenCountdown` 顶回 50）
	///
	/// 被啃期间动画是持续定住的，不能只靠咬合音效那两拍续 —— 两口之间会漏出 0.1 秒的晃动。
	/// </summary>
	public void keep_eaten_freeze()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:484");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:490");
	}

	/// <summary>
	/// 被啃闪白 / 定身的计时
	/// </summary>
	public void _advance_eaten(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:505");
	}

	/// <summary>
	/// 咖啡豆唤醒的弹跳（原版 `Plant::Draw()` 的 `mWakeUpCounter` 分支）
	///
	/// 100 tick 里最后 70 tick 做一次 `EASE_SIN_WAVE` 的竖向压弹（1.0 → 0.8），
	/// 第 60 tick 播 `FOLEY_WAKEUP`（即唤醒后 0.4 秒）。
	/// </summary>
	public void _advance_wake(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:519");
	}

	/// <summary>
	/// 睡觉头顶的 Z：三个 Sprite 按 3 秒一轮错开淡入淡出（原版 `REANIM_SLEEPING` 的近似）
	/// </summary>
	public void _advance_sleep_z(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:539");
	}

	/// <summary>
	/// 开始睡：挂三个 Z
	/// </summary>
	public void _show_sleep_z()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:555");
	}

	/// <summary>
	/// 醒来 / 死亡：收掉 Z
	/// </summary>
	public void _hide_sleep_z()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:577");
	}

	/// <summary>
	/// 通用眨眼（原版 `Plant::UpdateBlink()` → `DoBlink()`）
	///
	/// 只管单场景植物：豌豆系的眨眼在 `PlantAnimator` 三层里自己走，地雷待发有自己的节拍
	/// （`PlantBombComponent`），两者都跳过。需要素材里有眨眼动画，没有就静默不眨。
	/// 只在待机状态眨眼 —— 咬 / 吞 / 引信这些一次性动作播到一半不能被眨眼打断。
	/// </summary>
	public void _advance_blink(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:589");
	}

	/// <summary>
	/// 开始一次眨眼：记下动画名，按「眨眼 + 待机」的可见并集播；播不起来就不算在眨
	/// </summary>
	public bool _start_blink_animation(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:615");
	}

	/// <summary>
	/// 播眨眼：**不动主层**，另起一个小实例只显示 blink 动画里真正亮着的部件
	///
	/// R2GA 转出的 `blink` 是一条独立动作：身体部件的轨道全是空白帧（坐标 0,0、隐藏），
	/// 真正有画面的只有眼睛 / 表情那一两条（向日葵 `Anim_blink`、坚果 `Anim_blink_twice`）。
	/// 拿它去替换整株动画 —— 不管加不加可见并集 —— 都会把整株拽到 (0,0)（实测瞬移 80 px），
	/// 或者把整株藏掉。所以照原版 `AttachBlinkAnim()` 的做法：眨眼单独一层叠在身体上。
	/// </summary>
	public bool _play_blink_animation(StringName anim_name, float speed)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:631");
	}

	/// <summary>
	/// 眨眼叠层：同场景的第二个实例，只画 blink 里亮着的部件（懒建，整株共用一份）
	/// </summary>
	public ReanimAnimator _ensure_blink_layer()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:646");
	}

	/// <summary>
	/// 撤掉眨眼的可见并集（没按住时什么都不做）
	/// </summary>
	public void _clear_blink_union()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:666");
	}

	/// <summary>
	/// 眨眼播完：收掉叠层（主层一直在待机，不用重播）
	/// </summary>
	public void _on_blink_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:678");
	}

	/// <summary>
	/// 下一次眨眼的间隔（原版 `400 + Rand(400)` tick）
	/// </summary>
	public float _roll_blink_delay()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:686");
	}

	/// <summary>
	/// 这一株眨眼播哪一段：坚果按原版权重挑 twitch / twice / thrice，其余用别名表里的 `blink`
	/// </summary>
	public StringName _pick_blink_animation()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:691");
	}

	/// <summary>
	/// `&lt;reanim&gt;_&lt;后缀&gt;` 这条动画；场景里没有就返回空
	/// </summary>
	public StringName _animation_name(StringName suffix)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:712");
	}

	/// <summary>
	/// 眨眼动画的源帧长（速度 = 15 fps × step，30 fps 的源不会播快）
	/// </summary>
	public float _blink_step(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:722");
	}

	/// <summary>
	/// 待机倍率（状态机 `ROLE_IDLE` 用；随机值 / `idle_rate` 都在 `PlantAnimator` 里算好）
	/// </summary>
	public float _idle_anim_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:730");
	}

	/// <summary>
	/// 实际写进动画层：产阳光的白闪与被啃的白闪取较大值
	/// </summary>
	public void _apply_flash()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:738");
	}

	#endregion

	#region 数据转发

	/// <summary>
	/// 碰撞矩形（原版 `Plant::GetPlantRect()`；坐标 = 草坪层坐标）
	///
	/// 默认左右各内缩 10（`Rect(mX+10, mY, mWidth-20, mHeight)`），三个特型照原版单独给：
	/// 高坚果 `(mX+10, 80 宽)`、南瓜壳 `(mX, 60 宽)`、玉米炮 `(mX, 140x80)`。
	/// 僵尸啃食的「重叠 ≥ 20」和撑杆跳的落点判定都吃这个框，别按 80x80 重算。
	/// </summary>
	public Rect2 get_collision_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:753");
	}

	/// <summary>
	/// 种子包阳光消耗（原版 `mSeedCost`）
	/// </summary>
	public int get_sun_cost()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:765");
	}

	/// <summary>
	/// 冷却时间（秒，原版 `mRefreshTime`）
	/// </summary>
	public float get_refresh_seconds()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:770");
	}

	/// <summary>
	/// 蘑菇类（白天会睡觉）
	/// </summary>
	public bool is_mushroom()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:775");
	}

	/// <summary>
	/// 水生（只能种水里，或需要睡莲）
	/// </summary>
	public bool is_aquatic()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:780");
	}

	/// <summary>
	/// 子弹影子的落点（原版 `mShadowY = GridToPixelY(gridX, row) + 67`，贴图左上角）。
	///
	/// [param row] 影子所在行：射自己这一行传空，猫尾草 / 投石车这种跨行弹传目标行。
	/// 不在战场里（图鉴 / 卡面）返回 `NAN`，子弹那边就当没有影子。
	/// </summary>
	public float get_bullet_shadow_y(int row = -1)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:788");
	}

	/// <summary>
	/// 所在战场的棋盘（植物挂在 `BattleMap.get_lawn()` 下，往上找）；不在战场里返回 null
	/// </summary>
	// 待核对：返回类型拿不准，暂用 Variant
	public Variant find_battle_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:798");
	}

	/// <summary>
	/// 往上找战斗流程（`BattleManager.get_flow()`）；图鉴 / 卡面里没有，返回 null
	/// </summary>
	// 待核对：返回类型拿不准，暂用 Variant
	public Variant find_battle_flow()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:808");
	}

	/// <summary>
	/// 本关战利品是否已经掉了（原版 `Board::HasLevelAwardDropped()`）：
	/// 最后一波清完 → 流程进 WIN，此时产阳光 / 产钱的植物停手
	/// </summary>
	public bool is_level_award_dropped()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:821");
	}

	/// <summary>
	/// 这一行能不能出弹（三重射手的上下两行）：越过棋盘 / 本关没开这一行都不打
	/// </summary>
	public bool can_shoot_lane(int lane)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:827");
	}

	/// <summary>
	/// 莲叶 / 花盆这类「可以往上叠」的载体（原版 `GetPlantsOnLawn()` 的
	/// `mUnderPlant`：莲叶上能放水生植物，屋顶的花盆上能放任何非水生植物）
	/// </summary>
	public static readonly StringName FLOWER_POT_ID = "pvz:flower_pot";

	public bool is_carrier()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:837");
	}

	/// <summary>
	/// 地刺类（原版 `Plant::IsSpiky()`）：僵尸不啃、撑杆跳也不跳它
	/// </summary>
	public bool is_spiky()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:844");
	}

	/// <summary>
	/// 大蒜（原版 `SEED_GARLIC`）：僵尸咬一口就被恶心到换行，不继续啃
	/// </summary>
	public bool is_garlic()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:849");
	}

	/// <summary>
	/// 僵尸能不能把这一株当啃食 / 撑杆跳目标（原版 `Zombie::CanTargetPlant()`）
	///
	/// 地刺与缠绕水草不在 `mPlants` 的可选目标里（僵尸踩过去 / 踩进来被缠），
	/// 其它植物照常。地刺类在 4-1 还会多出「钢地刺」，同样按 `is_spiky()` 收口。
	/// </summary>
	public bool can_be_eaten()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:857");
	}

	/// <summary>
	/// 僵尸这一口能不能真的咬下去（原版 `Zombie::EatPlant()` 的白名单）
	///
	/// 原版对三类植物「咬了也 return、不扣血」：
	///   · 醒着的灰烬 / 定时炸弹（樱桃、火爆辣椒）—— 反正马上要炸；
	///   · 已经起身的土豆雷 —— 一碰就炸，咬不动；
	///   · 还没就绪的窝瓜（`mState != NOTREADY`）—— 已经在起跳，压不到。
	/// 埋着的土豆雷 / 待命的窝瓜照常可以咬。
	/// </summary>
	public bool accepts_zombie_bite(Zombie _zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:870");
	}

	/// <summary>
	/// 白天睡着的蘑菇不干活（原版 `mIsAsleep`）；行为组件与眨眼都看它
	/// </summary>
	public bool is_asleep()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:882");
	}

	/// <summary>
	/// 设置昼夜：夜晚不睡；白天蘑菇立刻趴下（原版 `Plant::SetSleeping()`）
	/// </summary>
	public void set_stage_night(bool night)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:887");
	}

	/// <summary>
	/// 白天一到就睡（`_ready()` 里延后一拍调，等 `play_idle()` 先落地）
	/// </summary>
	public void _apply_day_sleep()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:899");
	}

	/// <summary>
	/// 睡 / 醒：切换动作，并停掉正在眨的那一段（原版 `SetSleeping()` 只换 body 层）
	/// </summary>
	public void set_asleep(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:905");
	}

	/// <summary>
	/// 咖啡豆叫醒（原版 `mWakeUpCounter = 100`：1 秒弹跳 + 第 60 tick 播唤醒音）
	/// </summary>
	public void wake_up()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:923");
	}

	/// <summary>
	/// 被僵尸咬到嘴里的瞬间：迷糊菇策反那只僵尸，自己消失
	///
	/// 原版在 `Zombie::AnimateChewSound()` 第一口咬合音里判 `SEED_HYPNOSHROOM`（且没睡着），
	/// 植物直接 `Die()`、僵尸 `StartMindControlled()` + `PARTICLE_MINDCONTROL` + `FOLEY_FLOOP`。
	/// 返回 true = 已经生效，啃食组件这一口不要再扣血。
	/// </summary>
	public bool try_hypnotize(Zombie eater)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:936");
	}

	#endregion

	#region 收场

	/// <summary>
	/// 植物没有倒地动作：死了立刻从场上消失（原版 `Plant::Die()` 先清格子再销毁）
	///
	/// 灰烬 / 吞噬 / 碾压这些死亡方法也走这一套（`Entity._play_*_death()` 默认汇到这里）；
	/// 以后要加「烧成灰」「被砸扁」的植物演出，再按方法单独覆盖对应钩子。
	/// </summary>
	public override void _play_default_death()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:958");
	}

	public override string _log_tag()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant.gd:964");
	}

	#endregion
}
