using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 播放一株植物由 R2GA 转换出来的动画场景（`PlantDef.scene_path`）。
///
/// 场景结构 / 播放器查找 / 镜像都在 `ReanimAnimator` 里；这里补三件事：
/// 角色名走 `PlantDef` 的别名表（`shoot` → `shooting` / `shoot` …）、`play_idle()`，
/// 以及**豌豆系的分层播放**。
///
/// 两种装法：
///   · `setup()`：一个场景装一株（卡面 / 选卡 / 放置预览，播 `full_idle` 的静态姿势）；
///   · `setup_layered()`：照原版 `Plant::PlantInitialize()` 把一株拆成三层叠播，战斗里的
///     `Plant` 用这个。原版豌豆系是「身体 reanim + 头 reanim + 眨眼 reanim」三个实例：
///       - 身体层：`anim_idle` 循环，`mAnimRate = RandRangeFloat(15, 20)`；
///       - 头层：`anim_head_idle` 循环，倍率跟身体一样、相位跟身体对齐，挂在身体的
///         `anim_stem` 轨道上（原版 `aHeadReanim-&gt;AttachToAnotherReanimation(aBodyReanim, "anim_stem")`）；
///       - 眨眼层：`anim_blink` 播一次，挂在头层的 `anim_face` 轨道上（原版
///         `Plant::AttachBlinkAnim()`，`mAnimRate = 15`，`400 + Rand(400)` tick 一次）。
///     开火只动头层（原版 `FindTargetAndFire()` 把 `anim_shooting` 设在 head reanim 上，
///     `mAnimRate = 35`），播完回 `anim_head_idle` 并把相位接回身体；身体层全程不打断。
///
/// 挂点的算法照原版 `Reanimation::GetAttachmentOverlayMatrix()`：`轨道当前姿势 × 基准帧姿势⁻¹`
/// —— 基准帧是该层起始帧（`mFrameBasePose = mFrameStart`），所以头只跟着茎的呼吸晃，
/// 不会被整体平移一次。
///
/// 用法：
///   var animator := PlantRegistry.create_animator(ModLoader.registries, &amp;"pvz:peashooter")
///   add_child(animator)
///   animator.play_role(PlantDef.ROLE_SHOOT, false)   ## 打一发，播完回待机
///
/// 注意：`loop` 写在 `Animation` 资源上（不是播放器），而动画 `.tres` 由
/// `AssetRegistry` 缓存共享 —— 同一株植物的所有实例共用同一份动画，最后调用的
/// `loop` 值生效。植物的动作在全局是同一套口径（idle 循环、射击一次性），够用。
///
/// 移植自 `src/core/plant/plant_animator.gd`（`extends ReanimAnimator`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantAnimator : ReanimAnimator
{
	/// <summary>
	/// 原版 `Plant::PlantInitialize()`：豌豆系的 `aBodyReanim-&gt;mAnimRate = RandRangeFloat(15.0, 20.0)`
	/// </summary>
	public const float IDLE_RATE_MIN = 15.0f;

	public const float IDLE_RATE_MAX = 20.0f;

	/// <summary>
	/// 原版 `Plant::DoBlink()`：`mBlinkCountdown = 400 + Rand(400)`（单位 tick，1/100 秒）
	/// </summary>
	public const int BLINK_TICKS_MIN = 400;

	public const int BLINK_TICKS_MAX = 800;

	/// <summary>
	/// 原版 `Plant::AttachBlinkAnim()`：`aBlinkReanim-&gt;mAnimRate = 15.0`
	/// </summary>
	public const float BLINK_FPS = 15.0f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 原始的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FindTargetAndFire()`：`aHeadReanim-&gt;StartBlend(20)` —— 头层起手射击、
	/// 射击播完回 `anim_head_idle` 都混 20 tick（0.2 秒），否则头会从待机相位「啪」地跳到第 0 帧
	/// </summary>
	public const float SHOOT_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// 层节点名（挂在播放器下的三个 `ReanimAnimator`，调试时按名字找）
	/// </summary>
	public const string BODY_LAYER_NAME = "BodyLayer";

	public const string HEAD_LAYER_NAME = "HeadLayer";

	public const string BLINK_LAYER_NAME = "BlinkLayer";

	/// <summary>
	/// 身体上的茎轨道 / 头上的脸轨道：原版挂头、挂眨眼的两个挂点
	/// </summary>
	public static readonly StringName STEM_TRACK = "Anim_stem";

	public static readonly StringName FACE_TRACK = "Anim_face";

	/// <summary>
	/// 本实例对应的植物定义（`setup()` / `setup_layered()` 成功后才有）
	/// </summary>
	public PlantDef definition = null;

	/// <summary>
	/// 是否分层播放（`setup_layered()` 成功）
	/// </summary>
	private bool _layered = false;

	/// <summary>
	/// 三头叠播（三重射手）：身体 + 三个头 + 三个眨眼，共 7 层
	///
	/// 原版三重射手是「身体 reanim + 三个头 reanim + 任选一个头挂眨眼」：
	/// 头挂在身体的 `anim_head1..3` 轨道上，头里的 `anim_face1..3` 再挂眨眼。
	/// </summary>
	private bool _multi = false;

	/// <summary>
	/// 双向射手：身体 + 前脑 + 后脑 + 眨眼（前后两个头都挂在身体的 `anim_idle` 上）
	/// </summary>
	private bool _split_pea = false;

	/// <summary>
	/// 三层（各是一个单场景实例；场景里每条动画都会写全部部件，只能一层一个实例）
	/// </summary>
	private ReanimAnimator _body_layer = null;

	private ReanimAnimator _head_layer = null;

	private ReanimAnimator _blink_layer = null;

	/// <summary>
	/// 双向射手的后脑层（`anim_splitpea_idle` / `anim_splitpea_shooting`）
	/// </summary>
	private ReanimAnimator _back_layer = null;

	/// <summary>
	/// 三重射手的三个头 / 三个眨眼层
	/// </summary>
	private Godot.Collections.Array<ReanimAnimator> _head_layers = new Godot.Collections.Array<ReanimAnimator> {  };

	private Godot.Collections.Array<ReanimAnimator> _blink_layers = new Godot.Collections.Array<ReanimAnimator> {  };

	private Godot.Collections.Array<StringName> _head_anims = new Godot.Collections.Array<StringName> {  };

	private Godot.Collections.Array<StringName> _shoot_anims = new Godot.Collections.Array<StringName> {  };

	private Godot.Collections.Array<StringName> _blink_anims = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 头挂在身体哪条轨道（`Anim_head1..3`）、眨眼挂在头哪条轨道（`Anim_face1..3`）
	/// </summary>
	private Godot.Collections.Array<StringName> _head_tracks = new Godot.Collections.Array<StringName> { "Anim_head1", "Anim_head2", "Anim_head3" };

	private Godot.Collections.Array<StringName> _face_tracks = new Godot.Collections.Array<StringName> { "Anim_face1", "Anim_face2", "Anim_face3" };

	/// <summary>
	/// 身体 / 头在基准帧的挂点姿势（逐个头的）
	/// </summary>
	private Godot.Collections.Array<Transform2D> _head_bases = new Godot.Collections.Array<Transform2D>
	{
		Transform2D.Identity,
		Transform2D.Identity,
		Transform2D.Identity,
	};

	private Godot.Collections.Array<Transform2D> _head_face_bases = new Godot.Collections.Array<Transform2D>
	{
		Transform2D.Identity,
		Transform2D.Identity,
		Transform2D.Identity,
	};

	private Godot.Collections.Array<bool> _head_face_base_ready = new Godot.Collections.Array<bool> { false, false, false };

	/// <summary>
	/// 还剩几个头没播完射击 / 正在眨眼的是哪个头
	/// </summary>
	private int _shots_left = 0;

	private int _blink_head = -1;

	/// <summary>
	/// 三层各播哪一段（完整动画名）
	/// </summary>
	private StringName _body_anim = "";

	private StringName _head_anim = "";

	private StringName _shoot_anim = "";

	private StringName _blink_anim = "";

	/// <summary>
	/// 双向射手的后脑待机 / 后脑射击
	/// </summary>
	private StringName _back_anim = "";

	private StringName _back_shoot_anim = "";

	/// <summary>
	/// 头挂在身体哪条轨道上：豌豆系是 `Anim_stem`，双向射手是 `Anim_idle`（原版两处都挂 `anim_idle`）
	/// </summary>
	private StringName _stem_track = STEM_TRACK;

	/// <summary>
	/// 待机倍率（`Rand(15,20) / 12`，身体与头共用）
	/// </summary>
	private float _idle_speed = 1.0f;

	/// <summary>
	/// 挂点基准帧姿势（身体茎在 `anim_idle` 第 0 秒 / 头脸在 `anim_head_idle` 第 0 秒）
	/// </summary>
	private Transform2D _stem_base = Transform2D.Identity;

	private Transform2D _face_base = Transform2D.Identity;

	private bool _face_base_ready = false;

	/// <summary>
	/// 头层正在播射击（身体层不受影响）
	/// </summary>
	private bool _shooting = false;

	/// <summary>
	/// 后脑层正在播射击（与 `_shooting` 各自独立）
	/// </summary>
	private bool _back_shooting = false;

	/// <summary>
	/// 眨眼层正在播
	/// </summary>
	private bool _blinking = false;

	/// <summary>
	/// 距下一次眨眼还有多少秒
	/// </summary>
	private float _blink_countdown = 0.0f;

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 实例化并挂上动画场景；失败返回 false（已打日志，调用方不必判空后再打）
	/// </summary>
	public bool setup(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:117");
	}

	/// <summary>
	/// 单场景待机倍率：原版非豌豆系是 `RandRangeFloat(10, 15)`，`params.idle_rate` 可定死
	///
	/// `idle_rate` 写数字 = 定死；写 `[min, max]` = 每株随机（模仿者原版 `RandRangeFloat(25, 30)`）。
	/// 倍率口径按**这条动画自己的 `step`** 反算（`fps × step`），
	/// 所以 12 fps 转出的 `.tres` 是 `fps / 12`，30 fps 的樱桃炸弹是 `fps / 30`（12 fps → 0.4），
	/// 不会因为源帧率不同而整体播快。
	/// </summary>
	public float _resolve_idle_speed(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:141");
	}

	/// <summary>
	/// 某条动画的源帧长（秒）；取不到按 12 fps 兜底
	/// </summary>
	public float _animation_step(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:154");
	}

	/// <summary>
	/// 本实例的待机播放倍率（状态机 `ROLE_IDLE` 的倍率就是它）
	/// </summary>
	public float get_idle_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:164");
	}

	/// <summary>
	/// 是否分层实例（战斗里的豌豆系）；单场景返回 false
	/// </summary>
	public bool is_layered()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:169");
	}

	/// <summary>
	/// 豌豆口这类挂在茎上的点，按茎轨**当前**姿势换算（原版 `GetPeaHeadOffset()` 取 `mTransX/mTransY`）
	///
	/// [param point] 是茎轨在基准帧下的坐标（`PEA_MUZZLE` 那个常量）；
	/// 单场景 / 没有茎轨时原样返回。
	/// </summary>
	public Vector2 map_through_stem(Vector2 point)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:177");
	}

	/// <summary>
	/// 分层装法：身体 + 头 + 眨眼三层叠播（原版豌豆系的三个 reanim 实例）
	///
	/// 没有 `idle` / `head_idle` / `shooting` / `blink` 四段动画、或场景里没有 `Anim_stem` /
	/// `Anim_face` 两个挂点的植物，退回 `setup()` 的单场景播放（其它植物本来就不分层）。
	/// </summary>
	public bool setup_layered(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:190");
	}

	/// <summary>
	/// 三重射手这种「一个身体 + 三个头」的装法：
	/// 身体 `idle`（只画茎叶，静态头由这里按帧藏掉）、三个头 `head_idle1..3`、
	/// 三个眨眼 `blink1..3`；三个头各挂在身体的 `Anim_head1..3`，眨眼挂在该头的 `Anim_face1..3`。
	/// </summary>
	public bool _is_multi_head(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:239");
	}

	/// <summary>
	/// 装三头分层；挂点不全时退回单场景（整株静态，至少不会缺件）
	/// </summary>
	public bool _setup_multi_head(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:252");
	}

	/// <summary>
	/// 双向射手这种「身体 + 前后两个头」的装法：
	/// 原版 `PlantInitialize()` 的 `SEED_SPLITPEA` 分支建两个头 reanim，**都挂在身体的 `anim_idle`**：
	/// 前脑 `anim_head_idle` / `anim_shooting`，后脑 `anim_splitpea_idle` / `anim_splitpea_shooting`，
	/// 眨眼只挂在前脑的 `anim_face`（后脑不眨眼）。
	/// </summary>
	public bool _is_split_pea(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:300");
	}

	/// <summary>
	/// 装双向射手分层；挂点不全时退回单场景（至少不会缺件）
	/// </summary>
	public bool _setup_split_pea(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:306");
	}

	/// <summary>
	/// 全部层（身体 + 头 + 眨眼 [+ 后脑]），遍历口径统一在这里
	/// </summary>
	public Godot.Collections.Array<ReanimAnimator> _all_layers()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:343");
	}

	/// <summary>
	/// 身体基准帧下三条头轨道的姿势（之后每帧用「当前 × 基准⁻¹」贴头）
	/// </summary>
	public void _read_head_bases()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:361");
	}

	/// <summary>
	/// 回待机（`idle` 循环）；没有 idle 时返回 false
	/// </summary>
	public bool play_idle()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:367");
	}

	public override StringName _resolve_role(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:371");
	}

	#region 分层播放

	/// <summary>
	/// 角色播放：分层实例把角色分给对应的层，其余口径与单场景一致
	/// </summary>
	public override bool play_role(StringName role, bool loop = true, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:379");
	}

	/// <summary>
	/// 完整动画名直通：分层实例按「射击 / 眨眼 / 其它」分到对应层
	/// </summary>
	public override bool play(StringName anim_name, bool loop = true, float speed = 1.0f, float start_time = 0.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:400");
	}

	/// <summary>
	/// 卡面这类静态姿势只走单场景（`setup()`）；分层实例不提供
	/// </summary>
	public override bool play_static(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:419");
	}

	public override void stop()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:426");
	}

	public override bool is_playing()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:440");
	}

	public override StringName get_current_animation()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:450");
	}

	public override Godot.Collections.Array<StringName> get_animation_names()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:456");
	}

	/// <summary>
	/// 朝左 / 朝右：分层实例翻整个播放器（三层一起镜像），不翻单层
	/// </summary>
	public override void set_facing_left(bool face_left)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:463");
	}

	/// <summary>
	/// 白闪：分层实例要三层一起亮（原版只有身体一份 `mExtraAdditiveColor`，头 / 眨眼是挂在它上面的）
	/// </summary>
	public override void set_flash(float amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:471");
	}

	/// <summary>
	/// 被啃定身：原版只把**身体** reanim 的 `mAnimRate` 归零，头照常（射击不受影响）
	/// </summary>
	public override void set_frozen(bool frozen)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:481");
	}

	#endregion

	#region 层内部

	/// <summary>
	/// 身体待机 + 头待机；身体已经在待机就不重启（开火播完回 idle 不能把身体相位打回 0）
	/// </summary>
	public bool _play_idle_layers()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:497");
	}

	/// <summary>
	/// 头层回待机：`at_seconds` 接身体层的相位（原版 `aHeadReanim-&gt;mAnimTime = aBodyReanim-&gt;mAnimTime`）
	///
	/// [param blend_seconds] 射击播完回待机时传 0.2（原版同一处先 `StartBlend(20)`）。
	/// 定位相位走 `start_time` 而不是播完再 `seek_animation()`：**seek 会重写一遍姿势，
	/// 把混合首帧（停在上一个动作的姿势上）冲掉**，画面就变成「先跳过去、再弹回来」。
	/// </summary>
	public bool _play_head_idle(float at_seconds, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:538");
	}

	/// <summary>
	/// 双向射手后脑回待机：相位同样接身体 `anim_idle`
	/// </summary>
	public bool _play_back_idle(float at_seconds, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:555");
	}

	/// <summary>
	/// 后脑开火（原版 `mHeadReanimID2` 播 `anim_splitpea_shooting`，45 fps、一次性）
	/// </summary>
	public bool play_back_shoot(float speed = 1.0f, float blend_seconds = SHOOT_BLEND_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:562");
	}

	/// <summary>
	/// 三头版本的头待机：每个头各有一层、各接身体相位、各自记 `Anim_faceN` 基准
	/// </summary>
	public bool _play_head_idle_at(int index, float at_seconds, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:574");
	}

	/// <summary>
	/// 头层播射击（原版 `mAnimRate = 35`，一次性）；身体层不动
	///
	/// 原版 `FindTargetAndFire()` 起手先 `EndBlink()`：正在眨眼的闭眼层要当场收掉，
	/// 否则闭眼会叠在射击动作上（眨眼只 3 帧，但正好卡在开火那一拍很显眼）。
	/// </summary>
	public bool _play_shoot_layers(float speed, float blend_seconds = SHOOT_BLEND_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:595");
	}

	/// <summary>
	/// 三个头一起播射击（原版 `mShootingCounter = 35` 时三颗豌豆同一拍出去）
	/// </summary>
	public bool _play_shoot_heads(float speed, float blend_seconds)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:614");
	}

	/// <summary>
	/// 眨眼层播一次（原版 15 fps，3 帧）
	/// </summary>
	public bool _play_blink_layer()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:629");
	}

	/// <summary>
	/// 三头版本：原版随机挑一个头眨眼（三个 `anim_blink1..3` 是各挂各的）
	/// </summary>
	public bool _play_blink_head()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:644");
	}

	/// <summary>
	/// 收掉正在眨眼的那一层（开火前先睁眼）
	/// </summary>
	public void _end_blink_layers()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:659");
	}

	/// <summary>
	/// 某层播完一段动画：射击回待机（并把相位接回身体），眨眼收掉这一层
	/// </summary>
	public void _on_layer_animation_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:674");
	}

	/// <summary>
	/// 三头版本：三个射击层都播完才回待机；眨眼只收那一个头
	/// </summary>
	public void _on_multi_layer_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:699");
	}

	/// <summary>
	/// 每帧把头的挂点姿势贴到身体茎上，眨眼再贴到头的脸上（原版 `AttachmentUpdateAndSetMatrix`）
	/// </summary>
	public void _update_layer_attachment()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:723");
	}

	/// <summary>
	/// 三头版本：三个头各自贴身体轨道，眨眼贴该头；身体 idle 里的静态头要藏掉
	/// （`head_idle` 自己会画头，静态头不藏就会两个头叠在一起）
	/// </summary>
	public void _update_multi_attachment()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:743");
	}

	/// <summary>
	/// 双向射手：前后两个头都贴身体的 `Anim_idle`，眨眼再贴前脑的脸
	/// </summary>
	public void _update_split_pea_attachment()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:763");
	}

	/// <summary>
	/// 下一次眨眼的间隔（原版 400~800 tick）
	/// </summary>
	public float _roll_blink_delay()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:779");
	}

	/// <summary>
	/// 某个层里某条轨道的当前姿势；没有这条轨道返回单位阵
	/// </summary>
	public Transform2D _read_transform(ReanimAnimator layer, StringName track_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:784");
	}

	/// <summary>
	/// 这株植物能不能分层：四段动画齐 + 场景里有身体/头（挂点建层后再查）
	/// </summary>
	public bool _can_layer(PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:790");
	}

	/// <summary>
	/// 建一层：一个 `ReanimAnimator` 子节点，一个独立场景实例（动画会写全场景，只能一层一份）
	/// </summary>
	public ReanimAnimator _create_layer(string layer_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:798");
	}

	public void _drop_layers()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:809");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_animator.gd:832");
	}

	#endregion
}
