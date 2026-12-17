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
	///
	/// 只有坚果一族真的会定住 —— 原版唯一读这个计数去压 `mAnimRate` 的是 `Plant::AnimateNuts()`，
	/// 见 [method freezes_anim_when_eaten]。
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
	/// 原版 `PARTICLE_MINDCONTROL`：20 颗光点从半径 30 的圆上均分一圈向外散开
	/// （`MindControl.xml`：`CircleEvenSpacing` + `AlignLaunchSpin` + `ParticleSpinAngle 180`，
	/// 缩放是 `[.3 .6] → [.4 .8] → [.3 .6]` 的随机区间）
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
		{ (Variant)"even_spacing", (Variant)20 },
		{ (Variant)"align_launch_spin", (Variant)true },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.7f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)0.7f, (Variant)0.85f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"scale_range_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.6f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.4f, (Variant)0.8f, (Variant)0.5f }, (Variant)new GodotArray { (Variant)0.3f, (Variant)0.6f, (Variant)1.0f } } },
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
	/// 爆炸坚果（保龄球专用的红坚果）
	/// </summary>
	public static readonly StringName EXPLODE_O_NUT_ID = "pvz:explode_o_nut";

	/// <summary>
	/// 南瓜头（原版 `SEED_PUMPKINSHELL`）：罩在已有植物外面的壳
	/// </summary>
	public static readonly StringName PUMPKIN_ID = "pvz:pumpkin";

	/// <summary>
	/// 南瓜壳的背壳轨道（原版 `AssignRenderGroupToTrack("Pumpkin_back", 1)`，单独一个渲染组）
	///
	/// 原版 `Plant::Draw()` 里背壳不是和 front 一起画的：内层植物绘制时先
	/// `DrawRenderGroup(g, 1)` 把壳的后壁画在自己身后，南瓜自己的 Draw 只画 front 组。
	/// 这里用「背壳 Sprite 相对本体降 3 级」复刻同一个先后关系（见 [method _sync_pumpkin_back_layer]）。
	/// </summary>
	public static readonly StringName PUMPKIN_BACK_TRACK = "Pumpkin_back";

	/// <summary>
	/// 南瓜背壳相对本体的层级：本体在 `10 + 2 × stack_level`，内层植物低 2 级，
	/// 取 −3 刚好落在「内层植物之下、再下一层（莲叶 / 花盆）之上」。
	/// </summary>
	public const int PUMPKIN_BACK_Z_DELTA = -3;

	/// <summary>
	/// 爆炸坚果的「红」：原版 `Plant::UpdateReanimColor()` 的 `mColorOverride = Color(255, 64, 64)`
	/// （`ReanimatorCache` 烘卡面时用的也是这一支，碎屑 `OverrideColor` 同样）
	///
	/// 是**乘算**：红通道不动，绿 / 蓝压到 64/255 ≈ 0.251 —— 不是「往白里调一点粉」。
	/// 本体 / 卡面 / 跟手预览 / 落格幽灵全走这一个值，别再各处手写。
	/// </summary>
	public static readonly Color EXPLODE_O_NUT_TINT = new Color(1.0f, 64.0f / 255.0f, 64.0f / 255.0f);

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
	/// 压扁的竖向倍率（原版 `Plant::Draw()` 的 `g->SetScale(1.0f, 0.25f, ...)`）
	/// </summary>
	public const float SQUISH_SCALE_Y = 0.25f;

	/// <summary>
	/// 压扁时把底边钉回原位的位移（`80 − 80 × 0.25`，与唤醒压弹同一套换算）：
	/// 尸体贴着地面摊平，不是悬在格子中间
	/// </summary>
	public const float SQUISH_ANCHOR_Y = 80.0f;

	/// <summary>尸体最后 10 tick（0.1 秒）淡出（原版 `255 × mDisappearCountdown / 10`）</summary>
	public const float SQUISH_FADE_SECONDS = 0.1f;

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

	/// <summary>
	/// 正被蹦极拎着（原版 `mOnBungeeState != NOT_ON_BUNGEE`）
	/// </summary>
	private bool _bungee_carried = false;

	private float _squish_left = 0.0f;

	/// <summary>
	/// 花盆 / 莲叶落地 100 tick 无敌（原版 `STATE_FLOWERPOT_INVULNERABLE` / `STATE_LILYPAD_INVULNERABLE`）
	/// </summary>
	private float _invul_left = 0.0f;

	/// <summary>
	/// 咖啡豆唤醒的 100 tick 弹跳（原版 `mWakeUpCounter`，每 tick 减 1）
	/// </summary>
	private int _wake_ticks = 0;

	/// <summary>
	/// 攒够 1 tick 就扣一次 [member _wake_ticks]（原版那 100 tick 是 100 Hz 的逻辑拍，
	/// 必须按整数拍走，压弹曲线的每一档才和原版逐帧对得上）
	/// </summary>
	private float _wake_tick_accum = 0.0f;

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
	/// 这株是在坚不可摧第几阶的摆阵里种下的（原版 `Plant::mLastStandFlagPlaced`；-1 = 非坚不可摧 / 未记）
	///
	/// 只有一个用处：摆阵阶段铲掉**本阶**种的植物，原版把买价折成阳光币退回来
	/// （`Board::MouseDown` 铲子分支，`Board.cpp:4815`）。上一阶留下来的一铲就没了，不退。
	/// 由 `BattleScreen` 在种下成功后写，别的关卡不读。
	/// </summary>
	public int last_stand_stage_placed = -1;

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
	/// 被啃停摆剩余秒数（原版 `mRecentlyEatenCountdown`；只有坚果一族真的会因此定帧）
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
	/// 南瓜壳的后壁 Sprite（`Pumpkin_back`）；只查一次，见 `_sync_pumpkin_back_layer()`
	/// </summary>
	private bool _pumpkin_back = false;

	private bool _pumpkin_back_looked_up = false;

	/// <summary>
	/// 南瓜壳下面压着的是一株「普通位」植物（不是空花盆 / 空莲叶）。
	///
	/// 原版 `Plant::Draw()` 只在这一种情况下让内层植物绘制时先 `DrawRenderGroup(g, 1)`
	/// 把背壳补在自己身后；空垫底上罩南瓜时背壳仍跟本体一起画（盖住莲叶 / 花盆）。
	/// </summary>
	private bool _pumpkin_covers_normal = false;

	/// <summary>
	/// 眨眼期间按住了「眨眼 + 待机」的可见并集（见 `_play_blink_animation()`）
	/// </summary>
	private bool _blink_union_held = false;

	/// <summary>
	/// 装配：`PlantDef` → 身份 / 血量（`PlantDef.health`，原版 `mPlantHealth`）+ 动画 + 行为组件
	/// </summary>
	public bool setup(PlantDef def)
	{
		if (def == null)
		{
			Log.Error("Plant：植物定义为空，无法装配实体");
			return false;
		}
		if (def.id == "")
		{
			Log.Error($"Plant：植物定义缺 id（{def.display_name}），装配被拒绝");
			return false;
		}
		definition = def;
		var ok = _setup_entity(def.id, def.display_name, def.health);
		if (ok)
		{
			set_faction(Entity.Faction.PLANT);
			_setup_behavior();
		}
		return ok;
	}

	/// <summary>
	/// 按 `PlantDef.behavior` 挂行为组件（只创建、`setup()` 之后再 `add_child`，组件的 `_ready()` 才有参数）
	///
	/// 没写 `behavior` 的植物只是站着 —— 表里是全植物，行为分批补，不因缺行为报错。
	/// </summary>
	public void _setup_behavior()
	{
		if (definition == null || !definition.has_behavior())
		{
			return;
		}
		PlantBehaviorComponent component = null;
		var behavior_key = definition.behavior;
		if (behavior_key == PlantDef.BEHAVIOR_SHOOTER)
		{
			component = new PlantShooterComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_SUN_PRODUCER)
		{
			component = new PlantSunComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_BOMB || behavior_key == PlantDef.BEHAVIOR_MINE)
		{
			component = new PlantBombComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_CHOMPER)
		{
			component = new PlantChomperComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_NUT || behavior_key == PlantDef.BEHAVIOR_PUMPKIN)
		{
			// 坚果 / 高坚果 / 南瓜头同一套裂纹覆盖（南瓜头核 `Pumpkin_front`、不撒碎屑）
			component = new PlantNutComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_SQUASH)
		{
			component = new PlantSquashComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_FREEZE_BOMB || behavior_key == PlantDef.BEHAVIOR_DOOM)
		{
			component = new PlantInstantComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_GRAVE_BUSTER)
		{
			component = new PlantGraveBusterComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_WAKE)
		{
			component = new PlantWakeComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_SPIKE)
		{
			component = new PlantSpikeComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_TORCHWOOD)
		{
			component = new PlantTorchwoodComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_TANGLE_KELP)
		{
			component = new PlantTangleKelpComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_ROW_FIRE)
		{
			component = new PlantJalapenoComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_LIGHT)
		{
			component = new PlantPlanternComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_BLOVER)
		{
			component = new PlantBloverComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_CACTUS)
		{
			component = new PlantCactusComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_MAGNET)
		{
			component = new PlantMagnetComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_UMBRELLA)
		{
			component = new PlantUmbrellaComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_MARIGOLD)
		{
			component = new PlantMarigoldComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_COIN_MAGNET)
		{
			component = new PlantCoinMagnetComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_COB_CANNON)
		{
			component = new PlantCobCannonComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_IMITATER)
		{
			component = new PlantImitaterComponent();
		}
		else if (behavior_key == PlantDef.BEHAVIOR_HYPNOSIS || behavior_key == PlantDef.BEHAVIOR_LILY_PAD)
		{
			// 没有每帧行为：迷糊菇等被吃、莲叶等别人叠上来
			component = new PlantBehaviorComponent();
		}
		else
		{
			Log.Warn($"Plant：{definition.id} 的行为 {definition.behavior} 还没实现，按「只站着」处理");
			return;
		}
		component.setup(this, definition);
		component.Name = "BehaviorComponent";
		AddChild(component);
		behavior = component;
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
		var plant_animator = new PlantAnimator();
		if (plant_animator.setup_layered(definition))
		{
			return plant_animator;
		}
		plant_animator.Free();
		return null;
	}

	/// <summary>
	/// 影子参数：原版 `Plant::DrawShadow()` 的偏移 / 缩放 / 无影子名单，见 `ShadowProfile`
	/// </summary>
	public override ShadowProfile _shadow_profile()
	{
		return ShadowProfile.for_plant(id);
	}

	/// <summary>
	/// 同一行内植物压在钉耙(20)之上、僵尸(30)之下（Dream：`row * 50 + 10`）
	///
	/// 叠种（莲叶 / 咖啡豆）每高一层多 2，同格时上层盖住下层，仍低于僵尸。
	/// </summary>
	public override int _z_index_offset()
	{
		return RenderLayers.ROW_PLANT + stack_level * 2;
	}

	#region 绘制高度（原版 `PlantDrawHeightOffset()`）

	/// <summary>莲叶在格子里往下压 25 px（原版 `Plant.cpp` 的 `SEED_LILYPAD → +25`）</summary>
	private const float LILYPAD_DRAW_Y = 25.0f;

	/// <summary>花盆往下压 26 px（原版 `SEED_FLOWERPOT → +26`）</summary>
	private const float FLOWERPOT_DRAW_Y = 26.0f;

	/// <summary>种在花盆里的植物往上抬 5 px（原版 `PlantFlowerPotHeightOffset()` 的基准 `-5`）</summary>
	private const float FLOWERPOT_PLANT_DRAW_Y = -5.0f;

	/// <summary>咬咬碑往上抬 40 px（原版 `PlantDrawHeightOffset()` 的 `SEED_GRAVEBUSTER → -40`）；预览也用它</summary>
	public const float GRAVE_BUSTER_DRAW_Y = -40.0f;

	/// <summary>南瓜壳往下压 15 px（原版 `PlantDrawHeightOffset()` 的 `SEED_PUMPKINSHELL → +15`）</summary>
	private const float PUMPKIN_DRAW_Y = 15.0f;

	/// <summary>南瓜壳被压扁时再往上抬 9 px（原版 `Plant::Draw()` 的 `mSquished` 分支 `aOffsetY -= 9`）</summary>
	private const float PUMPKIN_SQUISH_DRAW_Y = -9.0f;

	/// <summary>花盆被压扁时再往上抬 15 px（原版同分支 `SEED_FLOWERPOT → aOffsetY -= 15`）</summary>
	private const float FLOWER_POT_SQUISH_DRAW_Y = -15.0f;

	/// <summary>
	/// 咖啡豆被压扁时净往下 10 px：原版 `IsFlying()` 先 `aOffsetY += 30`，同分支 `SEED_INSTANT_COFFEE`
	/// 再 `aOffsetY -= 20`，两笔合起来是 +10
	/// </summary>
	private const float COFFEE_BEAN_SQUISH_DRAW_Y = 10.0f;

	/// <summary>水池格浮动幅度 ±2 px（原版 `sin(...) * 2`）</summary>
	private const float POOL_FLOAT_AMPLITUDE = 2.0f;

	/// <summary>水池格浮动周期 2 秒（原版 `aCounter * 2π / 200`，200 tick = 2 s）</summary>
	private const float POOL_FLOAT_PERIOD = 2.0f;

	/// <summary>
	/// 这株是不是种在花盆里（屋顶）；由 `BattleManager` 种下时判定后写入
	/// （原版靠 `GetFlowerPotAt()` 现查，本作一格一栈，种下那一刻就能定）
	/// </summary>
	private bool _on_flower_pot = false;

	public void set_on_flower_pot(bool value)
	{
		_on_flower_pot = value;
	}

	/// <summary>
	/// 每帧算一次绘制高度偏移（原版 `PlantDrawHeightOffset()`）：
	/// 花盆 +26 / 莲叶 +25、盆里的植物 −5、南瓜壳 +15、咬咬碑 −40、水池格再叠一层 ±2 的浮动。
	///
	/// 顺序照原版：先叠 `PlantFlowerPotHeightOffset()`（盆里的那一档），再按**这一株自己的类型**加
	/// 一档 —— 所以南瓜头罩在盆里的植物上时是 `−5 + 15`，不是二选一。
	///
	/// 只影响画面（`Entity.set_draw_offset_y()`），`Position` 仍是格子原点。
	/// 原版还有一批单体微调（杨桃 +10、水草 +24、海蘑菇 +28、咖啡豆 −20…）这里仍按 0。
	/// </summary>
	private void _update_draw_offset()
	{
		if (definition == null)
		{
			return;
		}
		float y = 0.0f;
		if (_on_flower_pot)
		{
			y += FLOWERPOT_PLANT_DRAW_Y;
		}
		if (definition.behavior == PlantDef.BEHAVIOR_LILY_PAD)
		{
			y += LILYPAD_DRAW_Y;
		}
		else if (definition.id == FLOWER_POT_ID)
		{
			y += FLOWERPOT_DRAW_Y;
		}
		else if (definition.id == PUMPKIN_ID)
		{
			// 原版 `SEED_PUMPKINSHELL → +15`：壳要往下坐 15 px 才正好罩住里面的植物
			y += PUMPKIN_DRAW_Y;
		}
		else if (definition.behavior == PlantDef.BEHAVIOR_GRAVE_BUSTER)
		{
			// 原版 `SEED_GRAVEBUSTER → -40`：整株抬上去，嘴才咬在碑面上；
			// 啃食时的 0→30 下沉是 `Entity.set_extra_draw_offset_y()` 在这一档之上叠加
			y += GRAVE_BUSTER_DRAW_Y;
		}
		_sync_pumpkin_back_layer();
		y += _pool_float_y();
		if (!_draw_offset_synced || y != _last_draw_offset_y)
		{
			_draw_offset_synced = true;
			_last_draw_offset_y = y;
			set_draw_offset_y(y);
		}
	}

	/// <summary>上一次写进 `Entity.set_draw_offset_y` 的基础绘制偏移（每帧重算，值没变就不写引擎节点）</summary>
	private bool _draw_offset_synced = false;

	private float _last_draw_offset_y = 0.0f;

	/// <summary>水池格缓存：-1 未知 / 0 非水池 / 1 水池（格子固定不动，只查一次地图）</summary>
	private int _pool_float_cache = -1;

	/// <summary>
	/// 南瓜壳的后壁（`Pumpkin_back`）压到「内层植物之下」：原版重写绘制顺序，
	/// 这里把背壳 Sprite 相对本体降 3 级（见 [constant PUMPKIN_BACK_Z_DELTA]）。
	///
	/// 只有「罩着一株普通位植物」时才降层；单独种下 / 只罩着空花盆、空莲叶时背壳与 front 同层，
	/// 按场景顺序先画、盖住垫底 —— 和原版 `GetTopPlantAt(TOPPLANT_ONLY_NORMAL_POSITION)` 一致。
	/// </summary>
	private void _sync_pumpkin_back_layer()
	{
		if (!_pumpkin_back_looked_up)
		{
			_pumpkin_back_looked_up = true;
			if (definition != null && definition.id == PUMPKIN_ID && animator != null)
			{
				_pumpkin_back = animator.has_track(PUMPKIN_BACK_TRACK);
				if (!_pumpkin_back)
				{
					Log.Warn("南瓜头：场景里没有 Pumpkin_back 轨道，背壳会跟着本体一起画在前面");
				}
			}
		}
		if (!_pumpkin_back)
		{
			return;
		}
		int want = _pumpkin_covers_normal ? PUMPKIN_BACK_Z_DELTA : 0;
		if (animator.get_track_z_delta(PUMPKIN_BACK_TRACK) != want)
		{
			animator.set_track_z_delta(PUMPKIN_BACK_TRACK, want);
		}
	}

	/// <summary>
	/// 由 `BattleManager` 落格时告诉南瓜壳：下面压的是不是一株普通位植物
	/// （空花盆 / 空莲叶不算，见 [member _pumpkin_covers_normal]）
	/// </summary>
	public void set_pumpkin_covers_normal(bool value)
	{
		_pumpkin_covers_normal = value;
	}

	/// <summary>
	/// 水池格浮动：原版 `sin(行π + 列¼π + 主循环×2π/200) × 2`
	///
	/// 整个泳池的植物用同一个全局时钟，相邻格错开相位；不在水里返回 0。
	/// 主循环用引擎时钟代（本作没有原版那个 `mMainCounter`），相位起点不同但节拍一致。
	/// </summary>
	private float _pool_float_y()
	{
		if (_pool_float_cache == 0)
		{
			return 0.0f;
		}
		if (_pool_float_cache < 0)
		{
			BattleMap map_probe = find_battle_map();
			if (map_probe == null)
			{
				return 0.0f;
			}
			_pool_float_cache = map_probe.is_pool_cell(col, lane) ? 1 : 0;
			if (_pool_float_cache == 0)
			{
				return 0.0f;
			}
		}
		float t = (float)Godot.Time.GetTicksMsec() / 1000.0f;
		float phase = lane * Mathf.Pi + col * 0.25f * Mathf.Pi;
		return Mathf.Sin(phase + t * Mathf.Tau / POOL_FLOAT_PERIOD) * POOL_FLOAT_AMPLITUDE;
	}

	/// <summary>
	/// 偏移变了：眨眼叠层是独立实例，`Entity` 只搬主播放器，这里补上
	/// </summary>
	protected override void _on_draw_offset(float y)
	{
		if (_blink_layer != null && IsInstanceValid(_blink_layer))
		{
			_blink_layer.Position = new Vector2(_blink_layer.Position.X, y);
		}
	}

	#endregion

	/// <summary>
	/// 镜像：眨眼叠层是独立实例，`Entity._apply_facing()` 只翻主播放器，这里补上（魅惑朝左）
	/// </summary>
	public override void _apply_facing()
	{
		base._apply_facing();
		if (_blink_layer != null && IsInstanceValid(_blink_layer))
		{
			_blink_layer.set_facing_left(facing != _native_facing());
		}
	}

	public override void _Ready()
	{
		base._Ready();
		if (definition != null)
		{
			play_idle();
			if (definition.id == EXPLODE_O_NUT_ID && animator != null)
			{
				// 原版 `Plant::UpdateReanimColor()`：爆炸坚果的本体常驻红滤镜（保龄球那颗走 `BowlingNut`）
				animator.Modulate = EXPLODE_O_NUT_TINT;
			}
		}
		_blink_countdown = _roll_blink_delay();
		var layers_cb = Callable.From<StringName>(_on_blink_finished);
		if (animator != null && !animator.IsConnected("animation_finished", layers_cb))
		{
			animator.Connect("animation_finished", layers_cb);
		}
		// 白天蘑菇要睡：延后一拍，别被 `play_idle()` 覆盖
		if (is_mushroom() && !_stage_is_night)
		{
			Callable.From(_apply_day_sleep).CallDeferred();
		}
		// 花盆 / 莲叶落地 100 tick 不可被啃（原版 `STATE_*_INVULNERABLE`；只在实际战场里给）
		if (definition != null && find_battle_map() != null
				&& (definition.id == FLOWER_POT_ID || definition.behavior == PlantDef.BEHAVIOR_LILY_PAD))
		{
			_invul_left = 100.0f / TICKS_PER_SECOND;
		}
	}

	#region 动画

	/// <summary>
	/// 登记植物动画状态：待机 / 射击 / 睡眠（`Entity._setup_entity()` 调）
	///
	/// 射击是**一次性**动作，播完自动回待机。
	/// **不登记可见并集**：单场景植物的 `shooting` 本来就写全整株的 `visible`（R2GA 的转出口径），
	/// 而并集是「整段白名单」—— 会把投手在出手后关掉的弹丸（卷心菜 / 玉米粒 / 黄油）一直按住，
	/// 看起来像一团残留贴图浮在植物旁边。分层实例（豌豆系）三层各播各的，也用不到并集。
	/// 眨眼**不走状态机**：它要按「眨眼 + 待机」全帧可见并集播（见 `_play_blink_animation()`），
	/// 而状态机的并集只读第 0 帧，闭眼帧会被压掉。入口只有 `play_blink()`。
	/// </summary>
	public override void _setup_animation_states()
	{
		if (anim_state == null)
		{
			return;
		}
		// 待机倍率按实例随机（原版非豌豆系 `RandRangeFloat(10, 15)`；见 `PlantAnimator.get_idle_speed()`）
		anim_state.register(PlantDef.ROLE_IDLE, PlantDef.ROLE_IDLE, true,
				Callable.From(_idle_anim_speed));
		anim_state.register(PlantDef.ROLE_SHOOT, PlantDef.ROLE_SHOOT, false, 1.0f,
				PlantDef.ROLE_IDLE);
		anim_state.register(PlantDef.ROLE_SLEEP, PlantDef.ROLE_SLEEP, true);
	}

	/// <summary>
	/// 直连播动画（组件播 `grow` / `bite` / `explode` …）：先撤掉眨眼按住的那套可见并集
	///
	/// 眨眼期间按的是「眨眼 + 待机」的并集（见 `_play_blink_animation()`）；别的动作这时起手，
	/// 若不撤掉，新动作只会按那两条的并集显示 —— 整株缺件。
	/// </summary>
	public override bool play_animation(StringName anim_name, bool loop = true, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		_clear_blink_union();
		return base.play_animation(anim_name, loop, speed, blend_seconds);
	}

	/// <summary>
	/// 待机（`idle` 循环；别名表优先 `full_idle`，豌豆系才有头）
	///
	/// [param blend_seconds] 见 `Entity.play_animation()`：原版 `PlayIdleAnim()` 用
	/// `PlayBodyReanim(..., 20, rate)`，回到待机也带 0.2 秒混合（大嘴花吞完尤其明显）。
	/// </summary>
	public bool play_idle(float blend_seconds = 0.0f)
	{
		var ok = false;
		if (idle_role == PlantDef.ROLE_IDLE)
		{
			ok = play_state(idle_role, false, false,
					AnimationStateMachine.NO_SPEED, blend_seconds);
		}
		else
		{
			// 大小形态切换（阳光菇 `bigidle`）：状态机只登记了 `idle`，这里直接播；
			// 播完把状态机对齐成 `idle`，否则眨眼（看 `ROLE_IDLE`）会以为还在动作里，从此不再眨
			var idle_anim = definition.get_animation_name(idle_role);
			ok = play_animation(idle_anim, true, 1.0f, blend_seconds);
			if (ok && anim_state != null)
			{
				anim_state.mark_state(PlantDef.ROLE_IDLE, idle_anim);
			}
		}
		// 待机自己会写全部件的 `visible`，按住的那套并集这时候才撤
		_clear_blink_union();
		return ok;
	}

	/// <summary>
	/// 射击 / 产阳光等一次性动作：播完回待机
	///
	/// 单场景植物直接播 `shooting`（R2GA 转出的这条写全整株，含出手后关闭弹丸的 `visible` 关键帧）；
	/// 豌豆系分层实例只把 `shooting` 交给头层，身体留在 `idle` —— 两边都不需要可见并集。
	/// [param speed] 原版 `mAnimRate / 12`（豌豆 35 fps → 2.92）。
	/// [param blend_seconds] 原版 `FindTargetAndFire()` 起手就是 `StartBlend(20)`：
	/// 头从待机任意相位硬切到 `shooting` 第 0 帧会跳一下，必须混 0.2 秒。
	/// </summary>
	public bool play_shoot(float speed = 1.0f, float blend_seconds = 0.0f)
	{
		// 原版 `FindTargetAndFire()` 起手先 `EndBlink()`：闭眼层不能叠在开火上
		end_blink();
		// 三线射手走的是 `LaunchThreepeater()`（`Plant.cpp` 1160~1195），不是通用的
		// `FindTargetAndFire()`：三个头各判自己那一行能不能打，起手只 `StartBlend(10)`
		if (_is_three_rows())
		{
			if (animator is PlantAnimator three_rows_animator)
			{
				three_rows_animator.set_shoot_heads(can_shoot_lane(lane + 1), true, can_shoot_lane(lane - 1));
			}
			blend_seconds = PlantAnimator.MULTI_SHOOT_BLEND_SECONDS;
		}
		return play_state(PlantDef.ROLE_SHOOT, false, true, speed, blend_seconds);
	}

	/// <summary>
	/// 这株是不是「一个头打一行」的三线射手（数据表 `three_rows`，`PlantShooterComponent` 也按它分行）
	/// </summary>
	public bool _is_three_rows()
	{
		return definition != null && definition.get_param("three_rows", false).AsBool();
	}

	/// <summary>
	/// 后脑勺开火（双向射手）：原版 `mHeadReanimID2` 播 `anim_splitpea_shooting`，
	/// 与正面的头各播各的、互不打断（见 `PlantAnimator.play_back_shoot()`）。
	///
	/// 只有双向射手有这一层；其它植物 / 单场景实例静默返回 false。
	/// </summary>
	public bool play_back_shoot(float speed = 1.0f, float blend_seconds = 0.0f)
	{
		end_blink();
		var plant_animator = animator as PlantAnimator;
		if (plant_animator == null)
		{
			return false;
		}
		return plant_animator.play_back_shoot(speed, blend_seconds);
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
		_blink_anim = "";
		_clear_blink_union();
	}

	/// <summary>
	/// 睡眠（白天蘑菇）：循环
	///
	/// 原版 `SetSleeping()` 里 `StartBlend(20)` 后才换 `anim_sleep` —— 待机与睡姿差得远，
	/// 硬切会看到蘑菇「啪」地换了个姿势。
	/// </summary>
	public bool play_sleep(float blend_seconds = 0.0f)
	{
		var ok = play_state(PlantDef.ROLE_SLEEP, false, false,
				AnimationStateMachine.NO_SPEED, blend_seconds);
		_clear_blink_union();
		return ok;
	}

	/// <summary>
	/// 眨眼（一次性，播完回待机）
	/// </summary>
	public bool play_blink()
	{
		return _start_blink_animation(_pick_blink_animation());
	}

	/// <summary>
	/// 挂在茎轨上的点（豌豆口）按**当前姿势**换算；原版 `GetPeaHeadOffset()` 取的是 `mTransX/mTransY`
	///
	/// [param point] 是按基准帧量的坐标（`PlantShooterComponent.PEA_MUZZLE`）；
	/// 呼吸时茎在动，出膛点要跟着动 1 px 左右，不能拿常量直接当板坐标。
	/// </summary>
	public Vector2 get_attachment_offset(Vector2 point)
	{
		var plant_animator = animator as PlantAnimator;
		if (plant_animator == null)
		{
			return point;
		}
		return plant_animator.map_through_stem(point);
	}

	/// <summary>
	/// 白闪（0 = 原样，1 = 最亮）：原版 `mEatenFlashCountdown` 折算的 additive 提亮
	///
	/// 产阳光植物「冒阳光前憋亮」就靠它（见 `PlantSunComponent`），被啃的白闪走
	/// `flash_eaten()`；两条来源取**大值**（原版 `Plant::Draw()` 里是 else-if 互斥的同一份计数）。
	/// </summary>
	public void set_flash(float amount)
	{
		float clamped = Mathf.Clamp(amount, 0.0f, 1.0f);
		if (Mathf.IsEqualApprox(_flash_amount, clamped))
		{
			return;
		}
		_flash_amount = clamped;
		_apply_flash();
	}

	/// <summary>
	/// 模仿者本体记下「要变成谁」（`BattleManager.place_plant()` 在入树前写）
	/// </summary>
	public void set_imitater_target(StringName target)
	{
		imitater_target = target;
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
		is_imitater_copy = value;
		var tint = Colors.White;
		if (value)
		{
			tint = less_washed ? IMITATER_LESS_WASHED_TINT : IMITATER_WASHED_TINT;
		}
		if (animator != null)
		{
			animator.Modulate = tint;
		}
		// 染色也照 `PropogateColorToAttachments()` 传给眨眼叠层（晚建的在 `_ensure_blink_layer()` 里补）
		if (_blink_layer != null && IsInstanceValid(_blink_layer))
		{
			_blink_layer.Modulate = tint;
		}
	}

	/// <summary>
	/// 碾压（原版 `Plant::Squish()`）：不扣血，按规则改成「整株压扁 / 触发爆炸 / 免疫」
	///
	/// 压扁伤害由冰车等载具用 `DamageKeys.TYPE_SQUISH` 发；这一钩子把血条完全让开，
	/// 只决定演出（原版 `Squish()` 根本不走 `TakeDamage`）。
	///
	/// 顺序照抄原版：`if (!mIsAsleep)` **只包住**「灰烬植物 / 已起身土豆雷先 `DoSpecial()`」这两条；
	/// 睡着的蘑菇照样被压扁（只是不引爆），所以「醒着」这个条件必须收进这两个分支里，
	/// 不能把 `mIsAsleep` 当成碾压免疫。
	/// </summary>
	public override int _modify_damage(GodotDictionary damage)
	{
		var damage_type = damage.ContainsKey(DamageKeys.TYPE) ? damage[DamageKeys.TYPE].AsString() : "";
		if (new StringName(damage_type) != DamageKeys.TYPE_SQUISH)
		{
			return base._modify_damage(damage);
		}
		if (_squished)
		{
			return 0;
		}
		// 原版 `if (!mIsAsleep) { 灰烬植物 → DoSpecial(); 已起身土豆雷 → DoSpecial(); }`
		if (!_asleep && definition != null && SQUISH_EXPLOSIVE_IDS.Contains(definition.id))
		{
			// 灰烬植物被压先炸（原版 `DoSpecial()`）；冰菇 / 末日菇走 `PlantInstantComponent`
			if (behavior is PlantBombComponent bomb)
			{
				bomb.detonate();
			}
			else if (behavior is PlantInstantComponent instant)
			{
				instant.detonate();
			}
			return 0;
		}
		if (!_asleep && definition != null && definition.id == "pvz:potato_mine"
				&& behavior is PlantBombComponent mine && mine.is_armed_mine())
		{
			// 原版：已起身的土豆雷被压先炸；还埋着的走普通压扁
			mine.detonate();
			return 0;
		}
		// 原版 `if (mSeedType == SEED_SQUASH && mState != STATE_NOTREADY) return;`：已起跳的窝瓜免疫
		if (behavior is PlantSquashComponent squash && !squash.is_ready())
		{
			return 0;
		}
		_squish();
		return 0;
	}

	/// <summary>
	/// 原版 `Squish()` 的收场：停行为、压成薄片、冻在当前帧、500 tick 后消失
	///
	/// 视觉三项全照原版：竖向压到 0.25（底边钉地）、渲染层压到墓碑层（南瓜头 +1 / 花盆 −1）、
	/// 最后 0.1 秒淡出（见 `_advance_squish()`）。**砸击（`pvz:smash`）也走这一套**：
	/// 原版 `SquishAllInSquare()` 对同格植物调的就是 `Plant::Squish()`。
	/// </summary>
	public void _squish()
	{
		if (_squished)
		{
			return;
		}
		_squished = true;
		_squish_left = (float)SQUISH_TICKS / TICKS_PER_SECOND;
		_asleep = false;
		_reset_wake();
		_hide_sleep_z();
		_blink_anim = "";
		_clear_blink_union();
		if (behavior != null)
		{
			behavior.SetProcess(false);
			behavior.SetPhysicsProcess(false);
		}
		if (animator != null)
		{
			animator.set_frozen(true);
		}
		_apply_squish_visual();
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(SQUISH_SOUND));
	}

	/// <summary>
	/// 压扁后的画面：竖向缩到 [constant SQUISH_SCALE_Y]、底边钉回原位、渲染层压到墓碑层
	///
	/// 原版 `Plant::Draw()` 的 `mSquished` 分支是 `SetScale(1, 0.25)` + 若干 `aOffsetY` 微调，
	/// 并把 `mRenderOrder` 改成 `RENDER_LAYER_GRAVE_STONE`（南瓜头 +1、花盆 −1）——
	/// 尸体比所有活植物都靠后，但仍在草地之上。缩放走 `animator.Scale`，位移走
	/// `set_extra_draw_offset_y()`（和唤醒压弹同一套：`80 − 80 × factor` 保住底边）。
	/// </summary>
	private void _apply_squish_visual()
	{
		if (animator != null)
		{
			animator.Scale = new Vector2(animator.Scale.X, SQUISH_SCALE_Y);
		}
		float offset = SQUISH_ANCHOR_Y * (1.0f - SQUISH_SCALE_Y);
		int layer = RenderLayers.ROW_GROUND;
		if (definition != null)
		{
			if (definition.id == PUMPKIN_ID)
			{
				layer += 1;
				offset += PUMPKIN_SQUISH_DRAW_Y;
			}
			else if (definition.id == FLOWER_POT_ID)
			{
				layer -= 1;
				offset += FLOWER_POT_SQUISH_DRAW_Y;
			}
			else if (definition.id == "pvz:coffee_bean")
			{
				offset += COFFEE_BEAN_SQUISH_DRAW_Y;
			}
		}
		set_extra_draw_offset_y(offset);
		ZIndex = RenderLayers.row(lane, layer);
	}

	/// <summary>
	/// 尸体倒计时：原版 `mDisappearCountdown >= 0` 时
	/// `alpha = Clamp(255 × countdown / 10, 0, 255)` —— 前 4.9 秒不透明，最后 0.1 秒线性淡出
	/// </summary>
	private void _advance_squish()
	{
		if (animator == null || _squish_left <= 0.0f)
		{
			return;
		}
		float alpha = _squish_left >= SQUISH_FADE_SECONDS
			? 1.0f
			: Mathf.Clamp(_squish_left / SQUISH_FADE_SECONDS, 0.0f, 1.0f);
		var tint = animator.Modulate;
		if (!Mathf.IsEqualApprox(tint.A, alpha))
		{
			tint.A = alpha;
			animator.Modulate = tint;
		}
	}

	/// <summary>
	/// 被压扁了没有（僵尸不再啃它、别的系统也别再把它当活植物）
	/// </summary>
	public bool is_squished()
	{
		return _squished;
	}

	/// <summary>
	/// 被僵尸咬一口：整株 additive 闪一下白；**只有坚果一族**顺带把待机动画定住 0.5 秒
	///
	/// 原版两个计数在两个函数里一起被顶满：`Zombie::AnimateChewEffect()` 把
	/// `mEatenFlashCountdown` 顶到 25（所有植物都闪）、`Zombie::EatPlant()` 把
	/// `mRecentlyEatenCountdown` 置 50；但读这个计数去 `mAnimRate = 0` 的只有
	/// `Plant::AnimateNuts()` —— 坚果墙 / 高坚果 / 爆炸坚果 / 巨型坚果被啃时不再摇晃，
	/// 其余植物（向日葵、豌豆、大嘴花…）照常播待机、照常出手，只闪白。
	/// 由 `ZombieChewEffect` 每口调一次。
	/// </summary>
	public void note_eaten()
	{
		flash_eaten();
		if (freezes_anim_when_eaten())
		{
			keep_eaten_freeze();
		}
	}

	/// <summary>
	/// 被啃时会定住待机动画的四种坚果（原版 `Plant::AnimateNuts()` 的
	/// `SEED_WALLNUT / SEED_TALLNUT / SEED_EXPLODE_O_NUT / SEED_GIANT_WALLNUT`）
	///
	/// 不能直接用 `is_nut_family()`：那一份是「冒碎屑 / 坚果过敏」口径，不含爆炸坚果（它不是防守卡）。
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> EATEN_FREEZE_IDS = new Godot.Collections.Array<StringName>
	{
		"pvz:wall_nut",
		"pvz:tall_nut",
		"pvz:explode_o_nut",
		"pvz:giant_wall_nut",
	};

	/// <summary>
	/// 被啃时要不要把待机动画定住：原版只有 `Plant::AnimateNuts()` 那四个坚果；
	/// 甜薯 / 花生 / 铁榴莲不在本作，南瓜壳走 `AnimatePumpkin()`、也不定帧。
	/// </summary>
	public bool freezes_anim_when_eaten()
	{
		return definition != null && EATEN_FREEZE_IDS.Contains(definition.id);
	}

	/// <summary>
	/// 只闪白、不定身（原版 `mEatenFlashCountdown = max(mEatenFlashCountdown, 25)`）
	///
	/// 两个调用方：僵尸豌豆 / 投石车篮球打中植物（`Projectile::CheckForCollision()`，
	/// 原版**只**顶闪白计数，不动 `mRecentlyEatenCountdown`——植物照样晃）；
	/// 被啃那一路走 `note_eaten()`（坚果一族才再叠定身）。
	/// </summary>
	public void flash_eaten()
	{
		_eaten_flash_ticks = EATEN_FLASH_TICKS;
		_apply_flash();
	}

	/// <summary>
	/// 被啃定身续期（原版 `Zombie::EatPlant()`：**每一口** 4 tick 都把 `mRecentlyEatenCountdown` 顶回 50）
	///
	/// 只对坚果一族生效（见 [method freezes_anim_when_eaten]）：原版 `Plant::AnimateNuts()`
	/// 每帧见计数 &gt; 0 就压 `mAnimRate = 0`，所以被啃期间要**每口**续期，不能只靠咬合音效那两拍 ——
	/// 两口之间会漏出 0.1 秒的晃动。其它植物被啃时根本不解帧，这里直接返回。
	/// </summary>
	public void keep_eaten_freeze()
	{
		if (!freezes_anim_when_eaten())
		{
			return;
		}
		_eaten_freeze_left = EATEN_FREEZE_SECONDS;
		if (animator != null && !animator.is_frozen())
		{
			animator.set_frozen(true);
		}
	}

	public override void _Process(double delta)
	{
		var dt = (float)delta;
		if (_squished)
		{
			_squish_left -= dt;
			_advance_squish();
			if (_squish_left <= 0.0f)
			{
				// 碾压：压扁时还活着，到点才 `die()`；砸击：`die(SMASH)` 已经走过一遍，
				// 这里只把演出收掉（再 `die()` 会被 `_death_started` 挡住、尸体留在场上）
				if (is_alive())
				{
					die();
				}
				else
				{
					_dispose();
				}
			}
			return;
		}
		if (_invul_left > 0.0f)
		{
			_invul_left = Mathf.Max(_invul_left - dt, 0.0f);
		}
		_update_draw_offset();
		_advance_wake(dt);
		_advance_sleep_z(dt);
		_advance_eaten(dt);
		_advance_blink(dt);
	}

	/// <summary>
	/// 被啃闪白 / 定身的计时
	/// </summary>
	public void _advance_eaten(float delta)
	{
		if (_eaten_freeze_left > 0.0f)
		{
			_eaten_freeze_left = Mathf.Max(_eaten_freeze_left - delta, 0.0f);
			if (_eaten_freeze_left <= 0.0f && animator != null)
			{
				animator.set_frozen(false);
			}
		}
		if (_eaten_flash_ticks > 0.0f)
		{
			_eaten_flash_ticks = Mathf.Max(_eaten_flash_ticks - delta * TICKS_PER_SECOND, 0.0f);
			_apply_flash();
		}
	}

	/// <summary>咖啡豆叫醒的 `mWakeUpCounter` 起点（100 tick = 1 秒）</summary>
	private const int WAKE_TICKS = 100;

	/// <summary>唤醒音落在这一拍（原版 `mWakeUpCounter == 60`，即叫醒后 0.4 秒）</summary>
	private const int WAKE_FOLEY_TICK = 60;

	/// <summary>压弹曲线的起点拍（原版 `TodAnimateCurveFloat(70, 0, ...)`：最后 70 tick 才动）</summary>
	private const int WAKE_CURVE_TICKS = 70;

	/// <summary>压弹幅度（原版 1.0 → 0.8）</summary>
	private const float WAKE_SQUASH = 0.2f;

	/// <summary>
	/// 咖啡豆唤醒的弹跳（原版 `Plant::UpdateAbilities()` 的 `mWakeUpCounter` 分支 +
	/// `Plant::UpdateReanim()` 的压弹分支）
	///
	/// 100 tick 里最后 70 tick 走 `EASE_SIN_WAVE` 的竖向压弹（1.0 → 0.8），
	/// 第 60 tick 播 `FOLEY_WAKEUP`（即唤醒后 0.4 秒）。
	///
	/// 这 1 秒里**还是睡姿**：原版只在 `mWakeUpCounter` 归零那一刻才 `SetSleeping(false)`，
	/// 压弹量也随之消失。弹完必须先清干净再醒，否则缩放会留在植株身上（小喷菇醒完会一直扁着）。
	/// </summary>
	public void _advance_wake(float delta)
	{
		if (_wake_ticks <= 0)
		{
			return;
		}
		_wake_tick_accum += delta * TICKS_PER_SECOND;
		while (_wake_tick_accum >= 1.0f && _wake_ticks > 0)
		{
			_wake_tick_accum -= 1.0f;
			_wake_ticks--;
			if (_wake_ticks == WAKE_FOLEY_TICK)
			{
				SoundManager.Instance.play_foley(AssetRegistry.get_audio("res://pak/sounds/wakeup.ogg"));
			}
		}
		if (_wake_ticks <= 0)
		{
			// 原版 counter == 0 才 `SetSleeping(false)`：先收压弹，再换回待机
			_wake_tick_accum = 0.0f;
			_clear_wake_squash();
			set_asleep(false);
			return;
		}
		_apply_wake_squash(_wake_scale_factor(_wake_ticks));
	}

	/// <summary>
	/// 唤醒压弹倍率：原版 `TodAnimateCurveFloat(70, 0, mWakeUpCounter, 1.0f, 0.8f, CURVE_EASE_SIN_WAVE)`
	///
	/// `CURVE_EASE_SIN_WAVE` 的取值是 `sin(2π · smoothstep(t))`（`TodCommon.cpp` 的
	/// `TodCurveEvaluate()`），`t` 从 0 走到 1：**0.3 秒压到 0.8、回到 1.0，再抻到 1.2、落回 1.0**
	/// —— 一整下「先压扁再弹高」的弹簧，不是单调压到底。
	/// （早先按 `sin(t·π/2)` 近似，整段都在往下压、压到底后一跳回原样，看着像被按住。）
	/// </summary>
	private static float _wake_scale_factor(int counter)
	{
		if (counter >= WAKE_CURVE_TICKS)
		{
			return 1.0f;
		}
		float t = (float)(WAKE_CURVE_TICKS - counter) / (float)WAKE_CURVE_TICKS;
		float warped = Mathf.Sin(Mathf.Tau * (3.0f * t * t - 2.0f * t * t * t));
		return 1.0f - WAKE_SQUASH * warped;
	}

	/// <summary>
	/// 压弹：竖向缩到 [param factor]，同时下移 `80 - 80 × factor` 把底边钉回原位
	/// （原版 `aScaleY *= aScaleFactor` + `aOffsetY += 80 - 80 × aScaleFactor`）
	///
	/// [param factor] 会走过 1.0 两头：压到 0.8 时补 `+16`、抻到 1.2 时补 `−16`，底边始终不动。
	/// 位移走 `Entity.set_extra_draw_offset_y()` 叠加在每帧重算的基础绘制高度上；
	/// 不能直接写 `animator.Position`，那一格 `_update_draw_offset()` 每帧都要用。
	/// </summary>
	private void _apply_wake_squash(float factor)
	{
		if (animator != null)
		{
			animator.Scale = new Vector2(animator.Scale.X, factor);
		}
		set_extra_draw_offset_y(80.0f - 80.0f * factor);
	}

	/// <summary>
	/// 收掉压弹（竖向缩放回 1、临时偏移回 0），不留残量
	/// </summary>
	private void _clear_wake_squash()
	{
		if (animator != null)
		{
			animator.Scale = new Vector2(animator.Scale.X, 1.0f);
		}
		set_extra_draw_offset_y(0.0f);
	}

	/// <summary>
	/// 丢掉唤醒流程本身（计时 + 压弹画面）：直接醒 / 被压扁 / 死亡时用
	/// </summary>
	private void _reset_wake()
	{
		_wake_ticks = 0;
		_wake_tick_accum = 0.0f;
		_clear_wake_squash();
	}

	/// <summary>
	/// 睡觉头顶的 Z：三个 Sprite 按 3 秒一轮错开淡入淡出（原版 `REANIM_SLEEPING` 的近似）
	/// </summary>
	public void _advance_sleep_z(float delta)
	{
		if (_sleep_z_sprites.Count == 0)
		{
			return;
		}
		_sleep_z_phase = Mathf.PosMod(_sleep_z_phase + delta, 3.0f);
		for (int index = 0; index < _sleep_z_sprites.Count; index++)
		{
			var sprite = _sleep_z_sprites[index];
			if (!IsInstanceValid(sprite))
			{
				continue;
			}
			float phase = Mathf.PosMod(_sleep_z_phase / 3.0f + (float)index * 0.33f, 1.0f);
			float alpha = Mathf.Sin(phase * Mathf.Pi);
			var tint = sprite.Modulate;
			tint.A = Mathf.Clamp(alpha, 0.0f, 1.0f);
			sprite.Modulate = tint;
			sprite.Scale = Vector2.One * SLEEP_Z_SCALE * (0.8f + 0.2f * phase);
			sprite.Position = SLEEP_Z_OFFSETS[index] + new Vector2(0.0f, -8.0f * phase);
		}
	}

	/// <summary>
	/// 开始睡：挂三个 Z
	/// </summary>
	public void _show_sleep_z()
	{
		if (_sleep_z_sprites.Count != 0)
		{
			return;
		}
		var texture = AssetRegistry.get_texture(SLEEP_Z_TEXTURE);
		if (texture == null)
		{
			return;
		}
		_sleep_z_root = new Node2D();
		_sleep_z_root.Name = "SleepZ";
		AddChild(_sleep_z_root);
		for (int index = 0; index < SLEEP_Z_OFFSETS.Count; index++)
		{
			var sprite = new Sprite2D();
			sprite.Texture = texture;
			sprite.Centered = true;
			sprite.Scale = Vector2.One * SLEEP_Z_SCALE;
			sprite.Position = SLEEP_Z_OFFSETS[index];
			sprite.ZIndex = 1;
			_sleep_z_root.AddChild(sprite);
			_sleep_z_sprites.Add(sprite);
		}
		_sleep_z_phase = 0.0f;
	}

	/// <summary>
	/// 醒来 / 死亡：收掉 Z
	/// </summary>
	public void _hide_sleep_z()
	{
		if (_sleep_z_root != null && IsInstanceValid(_sleep_z_root))
		{
			_sleep_z_root.QueueFree();
		}
		_sleep_z_root = null;
		_sleep_z_sprites.Clear();
	}

	/// <summary>
	/// 通用眨眼（原版 `Plant::UpdateBlink()` → `DoBlink()`）
	///
	/// 只管单场景植物：豌豆系的眨眼在 `PlantAnimator` 三层里自己走，地雷待发有自己的节拍
	/// （`PlantBombComponent`），两者都跳过。需要素材里有眨眼动画，没有就静默不眨。
	/// 只在待机状态眨眼 —— 咬 / 吞 / 引信这些一次性动作播到一半不能被眨眼打断；
	/// 备用待机（阳光菇 `bigidle` / 玉米加农炮 `unarmed_idle`）靠 `mark_state()` 对齐回 `idle`，
	/// 地刺的攻击段由 `allows_idle_blink()` 单独放行。
	/// </summary>
	public void _advance_blink(float delta)
	{
		if (animator == null || !is_alive() || _asleep)
		{
			return;
		}
		if (_blink_anim != "")
		{
			// 兜底：眨眼叠层被停掉 / 播不动时补一次收尾（主层不参与眨眼，比对动画名已无意义）
			if (_blink_layer == null || !_blink_layer.is_playing())
			{
				_blink_anim = "";
				_clear_blink_union();
			}
			return;
		}
		var plant_animator = animator as PlantAnimator;
		if (plant_animator == null || plant_animator.is_layered())
		{
			return;
		}
		if (behavior != null && behavior.handles_own_blink())
		{
			return;
		}
		if (anim_state != null && !anim_state.is_in_state(PlantDef.ROLE_IDLE)
				&& (behavior == null || !behavior.allows_idle_blink()))
		{
			return;
		}
		if (_eaten_freeze_left > 0.0f)
		{
			return;
		}
		_blink_countdown -= delta;
		if (_blink_countdown > 0.0f)
		{
			return;
		}
		_blink_countdown = _roll_blink_delay();
		_start_blink_animation(_pick_blink_animation());
	}

	/// <summary>
	/// 开始一次眨眼：记下动画名，按「眨眼 + 待机」的可见并集播；播不起来就不算在眨
	/// </summary>
	public bool _start_blink_animation(StringName anim_name)
	{
		if (anim_name == "")
		{
			return false;
		}
		_blink_anim = anim_name;
		if (_play_blink_animation(anim_name, BLINK_FPS * _blink_step(anim_name)))
		{
			return true;
		}
		_blink_anim = "";
		return false;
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
		var layer = _ensure_blink_layer();
		if (layer == null)
		{
			return false;
		}
		if (!layer.play(anim_name, false, speed))
		{
			return false;
		}
		// 全帧并集：多数植物的闭眼帧在 blink 中段才亮（`Plantern_blink` / `Cactus_blink` …），
		// 只按第 0 帧收会把闭眼帧本身压掉，等于不眨眼
		layer.set_visible_union(new Godot.Collections.Array<StringName> { anim_name }, true);
		layer.Show();
		_blink_union_held = true;
		return true;
	}

	/// <summary>
	/// 眨眼叠层：同场景的第二个实例，只画 blink 里亮着的部件（懒建，整株共用一份）
	/// </summary>
	public ReanimAnimator _ensure_blink_layer()
	{
		if (_blink_layer != null && IsInstanceValid(_blink_layer))
		{
			return _blink_layer;
		}
		if (animator == null || definition == null || definition.scene_path == "")
		{
			return null;
		}
		var layer = new ReanimAnimator();
		layer.Name = "BlinkLayer";
		if (!layer.setup_scene(definition.scene_path, "Plant/BlinkLayer", true))
		{
			layer.Free();
			return null;
		}
		layer.set_draw_scale(definition.draw_scale);
		layer.set_facing_left(facing != _native_facing());
		layer.Connect("animation_finished", Callable.From<StringName>(_on_blink_finished));
		AddChild(layer);
		/* 原版 `PropogateColorToAttachments()`：眨眼 reanim 是挂在身体上的附件，继承主体的
		   染色 / additive / 滤镜。叠层是懒建的，建的时候把当下已经在生效的那几样补一次
		   （之后闪白每帧由 `_apply_flash()` 续写，染色走 `set_imitater_copy()`）。 */
		layer.Modulate = animator.Modulate;
		if (paper_plant)
		{
			layer.set_paper_filter(true);
		}
		layer.set_flash(_flash_amount_now());
		layer.Position = new Vector2(0.0f, get_draw_offset_y());
		layer.Hide();
		_blink_layer = layer;
		return layer;
	}

	/// <summary>
	/// 撤掉眨眼的可见并集（没按住时什么都不做）
	/// </summary>
	public void _clear_blink_union()
	{
		if (!_blink_union_held)
		{
			return;
		}
		_blink_union_held = false;
		if (animator != null)
		{
			animator.clear_visible_union();
		}
		if (_blink_layer != null)
		{
			_blink_layer.clear_visible_union();
			_blink_layer.Hide();
		}
	}

	/// <summary>
	/// 眨眼播完：收掉叠层（主层一直在待机，不用重播）
	/// </summary>
	public void _on_blink_finished(StringName anim_name)
	{
		if (anim_name != _blink_anim)
		{
			return;
		}
		_blink_anim = "";
		_clear_blink_union();
	}

	/// <summary>
	/// 下一次眨眼的间隔（原版 `400 + Rand(400)` tick）
	/// </summary>
	public float _roll_blink_delay()
	{
		return (float)GD.RandRange(BLINK_TICKS_MIN, BLINK_TICKS_MAX) / TICKS_PER_SECOND;
	}

	/// <summary>
	/// 这一株眨眼播哪一段：坚果按原版权重挑 twitch / twice / thrice，其余用别名表里的 `blink`
	/// </summary>
	public StringName _pick_blink_animation()
	{
		if (definition == null)
		{
			return "";
		}
		if (id == "pvz:wall_nut")
		{
			int hit = (int)(GD.Randi() % 10u);
			if (hit < 1)
			{
				return _animation_name("blink_twitch");
			}
			if (hit < 7)
			{
				return _animation_name("blink_twice");
			}
			return _animation_name("blink_thrice");
		}
		// 高坚果没有 `anim_blink_twitch`（原版 `AttachBlinkAnim()` 的同一套权重，
		// 只是 twitch 分支在 `TrackExists()` 上就过不去），只剩 twice / thrice 两档
		if (id == "pvz:tall_nut")
		{
			int hit = (int)(GD.Randi() % 10u);
			if (hit < 7)
			{
				return _animation_name("blink_twice");
			}
			return _animation_name("blink_thrice");
		}
		return _animation_name("blink");
	}

	/// <summary>
	/// `&lt;reanim&gt;_&lt;后缀&gt;` 这条动画；场景里没有就返回空
	/// </summary>
	public StringName _animation_name(StringName suffix)
	{
		if (definition == null || animator == null)
		{
			return "";
		}
		var anim_name = new StringName(definition.reanim_name + "_" + suffix.ToString());
		if (!animator.has_animation(anim_name))
		{
			return "";
		}
		return anim_name;
	}

	/// <summary>
	/// 眨眼动画的源帧长（速度 = 15 fps × step，30 fps 的源不会播快）
	/// </summary>
	public float _blink_step(StringName anim_name)
	{
		float step = animator != null ? animator.get_animation_step(anim_name) : 0.0f;
		if (step <= 0.0f)
		{
			return 1.0f / REANIM_FPS;
		}
		return step;
	}

	/// <summary>
	/// 待机倍率（状态机 `ROLE_IDLE` 用；随机值 / `idle_rate` 都在 `PlantAnimator` 里算好）
	/// </summary>
	public float _idle_anim_speed()
	{
		var plant_animator = animator as PlantAnimator;
		if (plant_animator == null)
		{
			return 1.0f;
		}
		return plant_animator.get_idle_speed();
	}

	/// <summary>
	/// 当前该有多亮：外部强度与被啃白闪取较大值（原版两份来源落在同一个 `mEatenFlashCountdown`）
	/// </summary>
	private float _flash_amount_now()
	{
		var eaten = Mathf.Clamp(_eaten_flash_ticks * EATEN_FLASH_GRAYNESS_PER_TICK / FLASH_FULL_GRAYNESS,
				0.0f, 1.0f);
		return Mathf.Max(_flash_amount, eaten);
	}

	/// <summary>
	/// 实际写进动画层：产阳光的白闪与被啃的白闪取较大值
	///
	/// 原版本体只有一份 `mExtraAdditiveColor`，`Plant::Draw()` 末尾的
	/// `PropogateColorToAttachments()`（→ `Attachment::PropogateColor()`）会把它连同
	/// `mColorOverride` / 滤镜一起发给挂在上面的头 / 眨眼 reanim。
	/// 分层实例由 `PlantAnimator.set_flash()` 自己铺到三层；单场景的眨眼叠层是本类另起的
	/// 实例，这里必须跟着写 —— 否则泛白期间眨眼层会用**没提亮**的贴图盖住发亮的头
	/// （向日葵冒阳光前那 1 秒正撞上 4~8 秒一次的眨眼，看着就是「发光和眨眼打架」）。
	/// </summary>
	public void _apply_flash()
	{
		if (animator == null)
		{
			return;
		}
		float amount = _flash_amount_now();
		animator.set_flash(amount);
		if (_blink_layer != null && IsInstanceValid(_blink_layer))
		{
			_blink_layer.set_flash(amount);
		}
	}

	#endregion

	#region 数据转发

	/// <summary>
	/// 碰撞矩形（原版 `Plant::GetPlantRect()`；坐标 = 草坪层坐标）
	///
	/// 默认左右各内缩 10（`Rect(mX+10, mY, mWidth-20, mHeight)`），三个特型照原版单独给：
	/// 高坚果 `(mX+10, 80 宽)`、南瓜壳 `(mX, 100 宽)`、玉米炮 `(mX, 140x80)`。
	/// 僵尸啃食的「重叠 ≥ 20」和撑杆跳的落点判定都吃这个框，别按 80x80 重算。
	///
	/// 南瓜壳的 `mWidth` 是 120（`Plant::PlantInitialize()` 的 `SEED_PUMPKINSHELL → mWidth = 120`），
	/// 所以框从 `mX` 起、宽 `120-20 = 100`，比一格还宽 —— 壳本身就把两格缝都压住了。
	/// 早先按 60 给，僵尸会多走进壳里 40 px 才开口。
	/// </summary>
	public Rect2 get_collision_rect()
	{
		if (id == "pvz:tall_nut")
		{
			return new Rect2(Position + new Vector2(10.0f, 0.0f), COLLISION_SIZE);
		}
		if (id == "pvz:pumpkin")
		{
			return new Rect2(Position, new Vector2(COLLISION_SIZE.X + 20.0f, COLLISION_SIZE.Y));
		}
		if (id == "pvz:cob_cannon")
		{
			return new Rect2(Position, new Vector2(140.0f, COLLISION_SIZE.Y));
		}
		return new Rect2(Position + new Vector2(10.0f, 0.0f),
				new Vector2(COLLISION_SIZE.X - 20.0f, COLLISION_SIZE.Y));
	}

	/// <summary>
	/// 种子包阳光消耗（原版 `mSeedCost`）
	/// </summary>
	public int get_sun_cost()
	{
		return definition != null ? definition.sun_cost : 0;
	}

	/// <summary>
	/// 冷却时间（秒，原版 `mRefreshTime`）
	/// </summary>
	public float get_refresh_seconds()
	{
		return definition != null ? definition.refresh_seconds : 0.0f;
	}

	/// <summary>
	/// 蘑菇类（白天会睡觉）
	/// </summary>
	public bool is_mushroom()
	{
		return definition != null && definition.is_mushroom();
	}

	/// <summary>
	/// 水生（只能种水里，或需要睡莲）
	/// </summary>
	public bool is_aquatic()
	{
		return definition != null && definition.is_aquatic();
	}

	/// <summary>
	/// 我是僵尸的纸板植物（原版 `IZombieDrawPlant()` 的棕褐剪影）：不产阳光，
	/// 改成被啃掉血时掉（`IzombieDirector._on_plant_damaged()`）
	/// </summary>
	public bool paper_plant = false;

	/// <summary>
	/// 子弹影子的落点（原版 `mShadowY = GridToPixelY(gridX, row) + 67`，贴图左上角）。
	///
	/// [param row] 影子所在行：射自己这一行传空，猫尾草 / 投石车这种跨行弹传目标行。
	/// 不在战场里（图鉴 / 卡面）返回 `NAN`，子弹那边就当没有影子。
	/// </summary>
	public float get_bullet_shadow_y(int row = -1)
	{
		BattleMap map = find_battle_map();
		int target_row = row < 0 ? lane : row;
		if (map == null || target_row < 0)
		{
			return float.NaN;
		}
		// 屋顶的影子要跟格子一起倾斜，所以列也要给真列
		float y = map.grid_to_pixel(Mathf.Max(col, 0), target_row).Y + Bullet.SHADOW_GROUND_OFFSET;
		// 原版 `Projectile::Projectile()`：屋顶的 `mShadowY` 再减 12（坡面挡弹的判定基准跟着一起走）
		if (map.is_roof_stage())
		{
			y -= Bullet.ROOF_SHADOW_LIFT;
		}
		return y;
	}

	/// <summary>
	/// 所在战场的棋盘（植物挂在 `BattleMap.get_lawn()` 下，往上找）；不在战场里返回 null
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

	/// <summary>
	/// 往上找战斗流程（`BattleManager.get_flow()`）；图鉴 / 卡面里没有，返回 null
	/// </summary>
	public BattleFlow find_battle_flow()
	{
		if (context != null && context.manager != null && IsInstanceValid(context.manager))
		{
			return context.manager.get_flow();
		}
		Node node = GetParent();
		while (node != null)
		{
			if (node is BattleManager manager)
			{
				return manager.get_flow();
			}
			node = node.GetParent();
		}
		return null;
	}

	/// <summary>
	/// 本关战利品是否已经掉了（原版 `Board::HasLevelAwardDropped()`）：
	/// 最后一波清完 → 流程进 WIN，此时产阳光 / 产钱的植物停手
	/// </summary>
	public bool is_level_award_dropped()
	{
		BattleFlow flow = find_battle_flow();
		return flow != null && flow.phase == BattleFlow.Phase.WIN;
	}

	/// <summary>
	/// 这一行能不能出弹（三重射手的上下两行）：越过棋盘 / 本关没开这一行都不打
	/// </summary>
	public bool can_shoot_lane(int lane)
	{
		BattleMap map = find_battle_map();
		if (map == null)
		{
			return lane >= 0;
		}
		return lane >= 0 && lane < map.rows && map.can_use_row(lane);
	}

	/// <summary>
	/// 莲叶 / 花盆这类「可以往上叠」的载体（原版 `GetPlantsOnLawn()` 的
	/// `mUnderPlant`：莲叶上能放**非水生**植物，屋顶的花盆上能放任何植物）
	/// </summary>
	public static readonly StringName FLOWER_POT_ID = "pvz:flower_pot";

	/// <summary>
	/// 莲叶（原版 `SEED_LILYPAD`）：载体的一种，但比花盆多两条地面限制
	/// （土豆雷 / 地刺类不能种上去），见 `BattleManager._get_def_place_reject_reason()`
	/// </summary>
	public bool is_lily_pad()
	{
		return definition != null && definition.behavior == PlantDef.BEHAVIOR_LILY_PAD;
	}

	public bool is_carrier()
	{
		if (definition == null)
		{
			return false;
		}
		return is_lily_pad() || definition.id == FLOWER_POT_ID;
	}

	/// <summary>
	/// 地刺类（原版 `Plant::IsSpiky()`）：僵尸不啃、撑杆跳也不跳它
	/// </summary>
	public bool is_spiky()
	{
		return definition != null && definition.behavior == PlantDef.BEHAVIOR_SPIKE;
	}

	/// <summary>
	/// 仙人掌抬到高位打气球（原版 `mState == STATE_CACTUS_HIGH`）：海豚骑士跃不过去
	/// </summary>
	public bool is_cactus_high()
	{
		var cactus = behavior as PlantCactusComponent;
		return cactus != null && cactus.is_high();
	}

	/// <summary>
	/// 大蒜（原版 `SEED_GARLIC`）：僵尸咬一口就被恶心到换行，不继续啃
	/// </summary>
	public bool is_garlic()
	{
		return definition != null && definition.has_tag(PlantDef.TAG_GARLIC);
	}

	/// <summary>
	/// 坚果一族（原版 `SEED_WALLNUT / SEED_TALLNUT / SEED_GIANT_WALLNUT`）：
	/// 啃一口要冒坚果碎屑；0.1% 的「对坚果过敏」僵尸咬到当场倒地
	/// </summary>
	public bool is_nut_family()
	{
		return definition != null && definition.has_tag(PlantDef.TAG_NUT_FAMILY);
	}

	/// <summary>
	/// 原版 `Plant::IsDefender()`：坚果 / 高坚果 / 南瓜（原版还含甜薯 / 花生 / 铁榴莲，本作没有）
	///
	/// 对战「新平衡」下这类植物被啃时一口顶两口，见 `Zombie.defender_bite_bonus`。
	/// </summary>
	public bool is_defender()
	{
		return definition != null && definition.has_tag(PlantDef.TAG_DEFENDER);
	}

	/// <summary>
	/// 矮植物：僵尸豌豆**打不到**（原版 `Projectile::FindCollisionTargetPlant()` 里
	/// `if (mProjectileType == PROJECTILE_ZOMBIE_PEA)` 那张排除表）
	///
	/// 原版逐条：小喷菇 / 海蘑菇 / 没长大的阳光菇 / 土豆雷 / 地刺 / 钢地刺 / 莲叶 /
	/// 趴下的胆小菇 / 缠绕水草 / 花盆（外加未发布的洋伞，本作没有）。
	/// 僵尸豌豆从僵尸头的离地高度平飞，矮到这层的植物连碰撞框都够不到，所以**整格跳过**：
	/// 花盆 / 莲叶上压着植物时打上面那株（见 `BulletCollision._resolve_plants`）。
	/// </summary>
	public bool is_low_profile()
	{
		if (definition == null)
		{
			return false;
		}
		if (definition.id == "pvz:puff_shroom" || definition.id == "pvz:sea_shroom"
			|| definition.id == "pvz:potato_mine" || definition.id == FLOWER_POT_ID
			|| definition.id == "pvz:lily_pad" || definition.id == "pvz:tangle_kelp")
		{
			return true;
		}
		if (is_spiky())
		{
			return true;
		}
		if (definition.id == "pvz:sun_shroom")
		{
			var sun = behavior as PlantSunComponent;
			return sun == null || !sun.is_big();
		}
		if (definition.id == "pvz:scaredy_shroom")
		{
			var shooter = behavior as PlantShooterComponent;
			return shooter != null && shooter.is_scared_down();
		}
		return false;
	}

	/// <summary>
	/// 僵尸能不能把这一株当啃食 / 撑杆跳目标（原版 `Zombie::CanTargetPlant()`）
	///
	/// 地刺与缠绕水草不在 `mPlants` 的可选目标里（僵尸踩过去 / 踩进来被缠），
	/// 其它植物照常。地刺类在 4-1 还会多出「钢地刺」，同样按 `is_spiky()` 收口。
	/// 刚种下的花盆 / 莲叶 100 tick 内**照样是目标**（原版僵尸会停下来啃、只是咬不动），
	/// 不扣血那一条在 `accepts_zombie_bite()`。
	/// </summary>
	public bool can_be_eaten()
	{
		if (definition == null || _squished)
		{
			return false;
		}
		return !is_spiky() && definition.behavior != PlantDef.BEHAVIOR_TANGLE_KELP;
	}

	/// <summary>
	/// 僵尸这一口能不能真的咬下去（原版 `Zombie::EatPlant()` 的白名单）
	///
	/// 原版对几类植物「咬了也 return、不扣血」：
	///   · 醒着的灰烬 / 定时炸弹（樱桃、火爆辣椒）—— 反正马上要炸；
	///   · 已经起身的土豆雷 —— 一碰就炸，咬不动；
	///   · 还没就绪的窝瓜（`mState != NOTREADY`）—— 已经在起跳，压不到；
	///   · 醒着的迷糊菇 —— 第一口咬合音里就策反，植物自己 `Die()`，从不受啃食伤害；
	///   · 醒着的冰川菇 —— 咬到就 `DoSpecial()` 冻全场（见 `try_do_special_on_bite()`），同样不扣血。
	/// 埋着的土豆雷 / 待命的窝瓜照常可以咬。
	/// 另外刚种下 100 tick 内的花盆 / 莲叶（原版 `STATE_FLOWERPOT_INVULNERABLE` /
	/// `STATE_LILYPAD_INVULNERABLE`）也咬不动：僵尸照样停在原地啃，只是不掉血。
	/// </summary>
	public bool accepts_zombie_bite(Zombie _zombie)
	{
		if (_invul_left > 0.0f)
		{
			return false;
		}
		if (behavior is PlantBombComponent bomb)
		{
			if (bomb.is_mine())
			{
				return !bomb.is_armed_mine();
			}
			return false;
		}
		if (behavior is PlantSquashComponent squash)
		{
			return squash.is_ready();
		}
		if (definition != null && definition.behavior == PlantDef.BEHAVIOR_HYPNOSIS && !_asleep)
		{
			// 原版 `EatPlant()` 白名单：醒着的迷糊菇不掉血（策反在咬合音那一拍）
			return false;
		}
		if (behavior is PlantInstantComponent instant && instant.is_freeze() && !_asleep)
		{
			// 原版 `EatPlant()` 白名单：醒着的冰川菇咬一口就 `DoSpecial()`，不扣血
			return false;
		}
		return true;
	}

	/// <summary>
	/// 白天睡着的蘑菇不干活（原版 `mIsAsleep`）；行为组件与眨眼都看它
	/// </summary>
	public bool is_asleep()
	{
		return _asleep;
	}

	/// <summary>
	/// 设置昼夜：夜晚不睡；白天蘑菇立刻趴下（原版 `Plant::SetSleeping()`）
	/// </summary>
	public void set_stage_night(bool night)
	{
		_stage_is_night = night;
		if (!IsInsideTree() || !is_mushroom())
		{
			return;
		}
		if (night)
		{
			if (_asleep)
			{
				wake_up();
			}
		}
		else if (is_alive())
		{
			_apply_day_sleep();
		}
	}

	/// <summary>
	/// 白天一到就睡（`_ready()` 里延后一拍调，等 `play_idle()` 先落地）
	/// </summary>
	public void _apply_day_sleep()
	{
		if (is_mushroom() && !_stage_is_night && is_alive())
		{
			set_asleep(true);
		}
	}

	/// <summary>
	/// 睡 / 醒：切换动作，并停掉正在眨的那一段（原版 `SetSleeping()` 只换 body 层）
	/// </summary>
	public void set_asleep(bool value)
	{
		if (_asleep == value || !is_alive())
		{
			return;
		}
		_asleep = value;
		_blink_anim = "";
		_clear_blink_union();
		if (animator != null)
		{
			animator.set_frozen(false);
		}
		if (_asleep)
		{
			if (!play_sleep(TRANSITION_BLEND_SECONDS))
			{
				play_idle(TRANSITION_BLEND_SECONDS);
			}
			_show_sleep_z();
		}
		else
		{
			play_idle(TRANSITION_BLEND_SECONDS);
			_hide_sleep_z();
		}
	}

	/// <summary>
	/// 直接醒（原版 `SetSleeping(false)`）：昼夜切换走这里，不弹
	/// </summary>
	public void wake_up()
	{
		if (!_asleep)
		{
			return;
		}
		_reset_wake();
		set_asleep(false);
	}

	/// <summary>
	/// 咖啡豆叫醒（原版 `SEED_INSTANT_COFFEE` 分支：`mWakeUpCounter = 100`）
	///
	/// 这 1 秒里仍是睡姿：只做竖向压弹、第 60 tick 播 `FOLEY_WAKEUP`，
	/// 弹完（`_advance_wake()` 里 counter 归零）才 `SetSleeping(false)` 换回待机。
	/// </summary>
	public void wake_up_from_coffee()
	{
		if (!_asleep || _wake_ticks > 0)
		{
			return;
		}
		_wake_ticks = WAKE_TICKS;
		_wake_tick_accum = 0.0f;
	}

	/// <summary>
	/// 被僵尸咬到嘴里的瞬间：迷糊菇策反那只僵尸，自己消失
	///
	/// 原版在 `Zombie::AnimateChewSound()` 第一口咬合音里判 `SEED_HYPNOSHROOM`（且没睡着），
	/// 顺序是 `FOLEY_FLOOP` → 植物 `Die()` → 僵尸 `StartMindControlled()` →
	/// `PARTICLE_MINDCONTROL`（僵尸 `mPosX + 60, mPosY + 40`、`mRenderOrder + 1`）。
	/// 返回 true = 已经生效，啃食组件这一口不要再扣血。
	/// </summary>
	public bool try_hypnotize(Zombie eater)
	{
		if (definition == null || definition.behavior != PlantDef.BEHAVIOR_HYPNOSIS)
		{
			return false;
		}
		if (eater == null || !IsInstanceValid(eater) || !eater.is_alive() || eater.is_mind_controlled())
		{
			return false;
		}
		if (_asleep || !is_alive())
		{
			return false;
		}
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(HYPNOSIS_SOUND));
		die();
		eater.start_mind_controlled();
		var parent = eater.GetParent();
		if (parent != null)
		{
			// 原版锚在僵尸身上（不是植物格子），层级正好压在僵尸上面
			var particle = TodParticle.spawn(parent, eater.Position + new Vector2(60.0f, 40.0f), MIND_CONTROL_PARTICLE);
			if (particle != null)
			{
				particle.ZIndex = eater.ZIndex + 1;
			}
		}
		return true;
	}

	/// <summary>
	/// 被僵尸咬到的瞬间：醒着的冰川菇当场引爆（原版 `Zombie::EatPlant()` 的 `SEED_ICESHROOM` 分支）
	///
	/// 原版顺序：`StartEating()` → 灰烬 / 冰川菇这类在「咬了也不掉血」的白名单里先 `return`，
	/// 紧接着 `SEED_ICESHROOM &amp;&amp; !mIsAsleep` 就把 `DoSpecial()` 叫起来 ——
	/// 所以点到即冻全场，这一口不扣血。睡着的（白天 / 没咖啡豆）照样能被啃掉。
	/// 返回 true = 已引爆，啃食组件这一口不要再扣血。
	/// </summary>
	public bool try_do_special_on_bite()
	{
		if (_asleep || !is_alive())
		{
			return false;
		}
		if (behavior is PlantInstantComponent instant && instant.is_freeze())
		{
			instant.detonate();
			return true;
		}
		return false;
	}

	#endregion

	#region 收场

	/// <summary>
	/// 被蹦极拎起来（原版 `mOnBungeeState = GETTING_GRABBED_BY_BUNGEE`）：整棵停摆
	///
	/// `Plant::Update()` 对 `mOnBungeeState != NOT_ON_BUNGEE` 直接 return —— 不再射击 / 产阳光、
	/// 动画冻在抓住那一拍（原版 `mAnimRate = 0.1f`）、影子不画，位置改由蹦极每帧摆。
	/// </summary>
	public void begin_bungee_carry()
	{
		_bungee_carried = true;
		ProcessMode = ProcessModeEnum.Disabled;
		if (shadow != null && IsInstanceValid(shadow))
		{
			shadow.Visible = false;
		}
	}

	/// <summary>
	/// 蹦极在「刚抓住、还没抬起来」那段被打死：植物回原位继续正常
	/// （原版 `BungeeDropPlant()` 的 `GETTING_GRABBED_BY_BUNGEE → NOT_ON_BUNGEE`）
	/// </summary>
	public void end_bungee_carry()
	{
		_bungee_carried = false;
		ProcessMode = ProcessModeEnum.Inherit;
		if (shadow != null && IsInstanceValid(shadow))
		{
			shadow.Visible = true;
		}
		update_z_index();
	}

	/// <summary>正被蹦极拎着（影子 / 位置都不归自己管）</summary>
	public bool is_bungee_carried()
	{
		return _bungee_carried;
	}

	/// <summary>
	/// 植物没有倒地动作：死了立刻从场上消失（原版 `Plant::Die()` 先清格子再销毁）
	///
	/// 灰烬 / 吞噬这些死亡方法也走这一套（`Entity._play_*_death()` 默认汇到这里）；
	/// 碾压 / 砸击各自覆盖成压扁尸体（见 `_squish()` / `_play_smash_death()`）。
	/// </summary>
	public override void _play_default_death()
	{
		stop_animation();
		// 压扁尸体的缩放和底边补偿要留到最后一帧：`_reset_wake()` 会把 Scale 拉回 1，
		// `queue_free()` 又要等本帧画完，先清就会闪一帧站立的植物
		if (!_squished)
		{
			_reset_wake();
		}
		_hide_sleep_z();
		_dispose();
	}

	/// <summary>
	/// 砸击（原版 `Zombie::SquishAllInSquare()` → `Plant::Squish()`）：和碾压同一套压扁尸体
	///
	/// 巨人砸下来的那一拍已经 `die(SMASH)` 把血量清零了，这里的 `_squish()` 只负责演出；
	/// 500 tick 倒计时走到头时 `_Process` 看见 `is_alive()` 为 false，直接 `_dispose()`。
	/// </summary>
	public override void _play_smash_death()
	{
		_squish();
	}

	public override string _log_tag()
	{
		return "Plant";
	}

	#endregion
}
