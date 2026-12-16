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
	/// 三线射手走的是 `LaunchThreepeater()`（不是 `FindTargetAndFire()`）：三颗豌豆在第 1 tick 一起出膛，
	/// `mShootingCounter = 35`，到 0 才把三个头 `StartBlend(20)` 混回 `anim_head_idleN`
	/// （`Plant.cpp` 1160~1195 / 4016~4117）。也就是说射击动画只播 0.35 秒就被切走，
	/// 不会播满 13 帧（20 fps 下 0.65 秒）。
	/// </summary>
	public const float MULTI_SHOOT_SECONDS = 0.35f;

	/// <summary>
	/// 同上 `LaunchThreepeater()`：三个头起手只 `StartBlend(10)`（0.1 秒），比豌豆系 `FindTargetAndFire()`
	/// 的 20 tick 短一半
	/// </summary>
	public const float MULTI_SHOOT_BLEND_SECONDS = 0.1f;

	/// <summary>
	/// 三头版本默认三个头都射击（位 0/1/2 对应头 1/2/3）
	/// </summary>
	public const int SHOOT_ALL_HEADS = 0b111;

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
	/// 双向射手两个头挂的锚点：原版
	/// `AttachToAnotherReanimation(aBodyReanim, "anim_idle")`。
	///
	/// 这是一条只有 x/y 的「茎中点」标记轨道，R2GA 给它建的是没有贴图的占位 `Sprite2D`；
	/// 二进制重烘时被 `tools/rebake_prune.py` 当死节点剪掉了（连动画里的轨道一起），
	/// 所以现在的 `.scn` 里取不到它。
	/// </summary>
	public static readonly StringName SPLIT_ANCHOR_TRACK = "Anim_idle";

	/// <summary>
	/// 锚点被剪枝后的替身：`anim_idle` 就等于茎上下两截的中点（逐帧对比原轨道差 ≤1 px），
	/// 两根茎的位移均值还原同一条摆动，见 [method _collect_translation_anchors]
	/// </summary>
	public static readonly StringName STEM_BOTTOM_TRACK = "Stalk_bottom";

	public static readonly StringName STEM_TOP_TRACK = "Stalk_top";

	/// <summary>
	/// 后脑（`SplitPea_head`）的贴图轨道：确认后脑层装的是对的那个场景
	/// </summary>
	public static readonly StringName BACK_HEAD_TRACK = "SplitPea_head";

	/// <summary>
	/// 豌豆系挂头的第二选择：原版 `Plant.cpp` 3653~3661 先找 `anim_stem`，
	/// 没有就找 `anim_idle`（机枪射手只有 `anim_idle`）。两条都是没贴图的占位轨道。
	/// </summary>
	public static readonly StringName IDLE_ANCHOR_TRACK = "Anim_idle";

	/// <summary>
	/// 三重射手三个头各挂自己那根茎：身体里画茎的轨道叫 `&lt;Reanim&gt;_stem1..3`。
	/// 原版的 `anim_head1..3` 就是这三根茎顶上的挂点（同样只有 x/y、没有贴图、已被重烘剪枝）。
	/// </summary>
	public const string MULTI_STEM_TRACK_FORMAT = "{0}_stem{1}";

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
	/// 三头版本的射击窗口还剩几秒（原版 `mShootingCounter`，`LaunchThreepeater()` 设 35 tick）
	///
	/// 窗口没到之前头一直停在射击姿势（原版 `REANIM_PLAY_ONCE_AND_HOLD`），
	/// 到点才 `StartBlend(20)` 混回 `head_idle` —— 不是等动画自己播完。
	/// </summary>
	private float _shoot_hold = 0.0f;

	/// <summary>
	/// 三头版本这一拍哪几个头射击：位 0 = 头1（下一行）、位 1 = 头2（本行）、位 2 = 头3（上一行）
	/// </summary>
	private int _shoot_head_mask = SHOOT_ALL_HEADS;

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

	/// <summary>
	/// 双向射手 / 机枪射手这类「挂点被剪枝」的替补：只取位移的几根锚点（茎上下两截、或原版标记，见 [method _collect_translation_anchors]）
	/// 与其基准帧位置
	/// </summary>
	private Godot.Collections.Array<StringName> _anchor_sprites = new Godot.Collections.Array<StringName> {  };

	private Godot.Collections.Array<Vector2> _anchor_bases = new Godot.Collections.Array<Vector2> {  };

	/// <summary>
	/// 三重射手三个头的挂点：`Anim_headN` 还在就用它，被剪枝时退回那根茎（`&lt;Reanim&gt;_stemN`）
	/// </summary>
	private Godot.Collections.Array<StringName> _head_anchors = new Godot.Collections.Array<StringName> { "", "", "" };

	private Godot.Collections.Array<StringName> _head_stems = new Godot.Collections.Array<StringName> { "", "", "" };

	/// <summary>
	/// 茎替换模型的输入：茎在基准帧的姿势、头脸基准点在茎局部空间的偏移，以及那个基准点本身
	/// </summary>
	private Godot.Collections.Array<Transform2D> _head_stem_bases = new Godot.Collections.Array<Transform2D>
	{
		Transform2D.Identity,
		Transform2D.Identity,
		Transform2D.Identity,
	};

	private Godot.Collections.Array<Vector2> _head_stem_locals = new Godot.Collections.Array<Vector2>
	{
		Vector2.Zero,
		Vector2.Zero,
		Vector2.Zero,
	};

	private Godot.Collections.Array<bool> _head_stem_local_ready = new Godot.Collections.Array<bool> { false, false, false };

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
	/// 静态姿势（卡面 / 图鉴 / 放置幽灵）补出来的头层实例。
	///
	/// 原版 `ReanimatorCache::MakeCachedPlantFrame()` 在身体 `anim_idle` 之外还会再叠画几趟头；
	/// 本工程的 R2GA 产物里，`PeaShooterSingle` / `SnowPea` / `PeaShooter` 带一条把整株画全的
	/// `full_idle`，单场景播就够；`GatlingPea` / `SplitPea` / `ThreePeater` 的 reanim 没有
	/// `anim_full_idle`，只播 `idle` 会缺头，这里一个头补一个单场景实例（见
	/// [method get_static_face_suffixes]）。
	/// </summary>
	private Godot.Collections.Array<PlantAnimator> _static_layers = new Godot.Collections.Array<PlantAnimator> {  };

	/// <summary>
	/// 已经补过层的那条静态动画名（同一条重复 `play_static()` 不重建）
	/// </summary>
	private StringName _static_face_anim = "";

	/// <summary>
	/// 水线层节点名（缠绕水草 / 海蘑菇的 `anim_waterline`）：
	/// 原版烘缓存图时整条隐藏，见 [method play_static] 的说明
	/// </summary>
	private const string WATERLINE_TRACK = "Anim_waterline";

	/// <summary>
	/// 静态卡面要不要每帧把水线层按回去（`AnimationPlayer` 会把 `visible` 写回来）
	/// </summary>
	private bool _static_hide_waterline = false;

	/// <summary>
	/// 实例化并挂上动画场景；失败返回 false（已打日志，调用方不必判空后再打）
	/// </summary>
	public bool setup(PlantDef def)
	{
		if (def == null)
		{
			Log.Error("PlantAnimator：植物定义为空，无法建立动画");
			return false;
		}
		if (def.scene_path == "")
		{
			Log.Error($"PlantAnimator：植物 {def.id} 没有动画场景路径");
			return false;
		}
		// 手动推进：单场景射击要靠「可见并集」把身体一起画出来（见 `Plant.play_shoot()`）
		if (!_setup_scene(def.scene_path, "PlantAnimator", true))
		{
			return false;
		}
		definition = def;
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
		_idle_speed = _resolve_idle_speed(def);
		// 整株绘制倍率（极少数偏大的植物，见 `PlantDef.draw_scale`）
		set_draw_scale(def.draw_scale);
		return true;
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
		var raw = def.get_param("idle_rate", 0.0f);
		float fps = 0.0f;
		if (raw.VariantType == Variant.Type.Array && raw.AsGodotArray().Count >= 2)
		{
			var range = raw.AsGodotArray();
			fps = _rng.RandfRange(range[0].AsSingle(), range[1].AsSingle());
		}
		else if (raw.VariantType == Variant.Type.Float || raw.VariantType == Variant.Type.Int)
		{
			fps = raw.AsSingle();
		}
		if (fps <= 0.0f)
		{
			fps = _rng.RandfRange(10.0f, 15.0f);
		}
		return fps * _animation_step(def.get_animation_name(PlantDef.ROLE_IDLE));
	}

	/// <summary>
	/// 某条动画的源帧长（秒）；取不到按 12 fps 兜底
	/// </summary>
	public float _animation_step(StringName anim_name)
	{
		if (anim_name == "")
		{
			return 1.0f / REANIM_FPS;
		}
		float step = get_animation_step(anim_name);
		if (step <= 0.0f)
		{
			return 1.0f / REANIM_FPS;
		}
		return step;
	}

	/// <summary>
	/// 本实例的待机播放倍率（状态机 `ROLE_IDLE` 的倍率就是它）
	/// </summary>
	public float get_idle_speed()
	{
		return _idle_speed;
	}

	/// <summary>
	/// 是否分层实例（战斗里的豌豆系）；单场景返回 false
	/// </summary>
	public bool is_layered()
	{
		return _layered;
	}

	/// <summary>
	/// 豌豆口这类挂在茎上的点，按茎轨**当前**姿势换算（原版 `GetPeaHeadOffset()` 取 `mTransX/mTransY`）
	///
	/// [param point] 是茎轨在基准帧下的坐标（`PEA_MUZZLE` 那个常量）；
	/// 茎轨被重烘剪枝（机枪射手）时只叠挂点的那份位移；单场景原样返回。
	/// </summary>
	public Vector2 map_through_stem(Vector2 point)
	{
		if (!_layered || _body_layer == null)
		{
			return point;
		}
		if (!_body_layer.has_track(_stem_track))
		{
			if (_anchor_delta(out Vector2 delta))
			{
				return point + delta;
			}
			return point;
		}
		return _body_layer.get_track_transform(_stem_track) * _stem_base.AffineInverse() * point;
	}

	/// <summary>
	/// 分层装法：身体 + 头 + 眨眼三层叠播（原版豌豆系的三个 reanim 实例）
	///
	/// 没有 `idle` / `head_idle` / `shooting` / `blink` 四段动画的植物退回 `setup()` 的单场景播放。
	/// 挂点口径照原版：身体上先找 `anim_stem`、再找 `anim_idle`，两条都被重烘剪枝时用茎上下两截
	/// 求中点（见 [method _setup_stem_anchor]）。
	/// </summary>
	public bool setup_layered(PlantDef def)
	{
		if (def == null)
		{
			Log.Error("PlantAnimator：植物定义为空，无法建立分层动画");
			return false;
		}
		if (def.scene_path == "")
		{
			Log.Error($"PlantAnimator：植物 {def.id} 没有动画场景路径");
			return false;
		}
		if (_layered || _body_layer != null)
		{
			Log.Warn($"PlantAnimator：{def.id} 已经装过动画，本次 setup_layered 被忽略");
			return true;
		}
		if (_is_multi_head(def))
		{
			return _setup_multi_head(def);
		}
		if (_is_split_pea(def))
		{
			return _setup_split_pea(def);
		}
		if (!_can_layer(def))
		{
			return setup(def);
		}
		definition = def;
		_body_anim = new StringName(def.reanim_name + "_idle");
		_head_anim = new StringName(def.reanim_name + "_head_idle");
		_shoot_anim = new StringName(def.reanim_name + "_shooting");
		_blink_anim = new StringName(def.reanim_name + "_blink");
		_body_layer = _create_layer(BODY_LAYER_NAME);
		_head_layer = _create_layer(HEAD_LAYER_NAME);
		_blink_layer = _create_layer(BLINK_LAYER_NAME);
		if (_body_layer == null || _head_layer == null || _blink_layer == null
				|| !_setup_stem_anchor()
				|| !_head_layer.has_track(FACE_TRACK))
		{
			Log.Warn($"PlantAnimator：{def.id} 的层挂点不全（Body/Head/Blink 或 Anim_stem/Anim_face 缺），退回单场景播放");
			_drop_layers();
			return setup(def);
		}
		_layered = true;
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
		_idle_speed = _rng.RandfRange(IDLE_RATE_MIN, IDLE_RATE_MAX) / REANIM_FPS;
		// 整株绘制倍率：分层实例缩的是三层各自的场景根（本节点只管镜像，见 `set_facing_left()`）
		foreach (var layer in new[] { _body_layer, _head_layer, _blink_layer })
		{
			layer.set_draw_scale(def.draw_scale);
		}
		// 子层先推进（priority 0），本节点后贴头 / 眨眼（见 `_process`）
		ProcessPriority = 10;
		_blink_countdown = _roll_blink_delay();
		if (!_play_idle_layers())
		{
			Log.Error($"PlantAnimator：{def.id} 的分层待机播不起来");
			return false;
		}
		return true;
	}

	/// <summary>
	/// 三重射手这种「一个身体 + 三个头」的装法：
	/// 身体 `idle`（只画茎叶，静态头由这里按帧藏掉）、三个头 `head_idle1..3`、
	/// 三个眨眼 `blink1..3`；三个头各挂在身体的 `Anim_head1..3`，眨眼挂在该头的 `Anim_face1..3`。
	/// </summary>
	public bool _is_multi_head(PlantDef def)
	{
		if (!def.animations.Contains("idle"))
		{
			return false;
		}
		for (int index = 0; index < 3; index++)
		{
			int n = index + 1;
			if (!def.animations.Contains(new StringName($"head_idle{n}"))
					|| !def.animations.Contains(new StringName($"shooting{n}"))
					|| !def.animations.Contains(new StringName($"blink{n}")))
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// 装三头分层；挂点不全时退回单场景（整株静态，至少不会缺件）
	/// </summary>
	public bool _setup_multi_head(PlantDef def)
	{
		definition = def;
		_multi = true;
		_body_anim = new StringName(def.reanim_name + "_idle");
		for (int index = 0; index < 3; index++)
		{
			int n = index + 1;
			_head_anims.Add(new StringName($"{def.reanim_name}_head_idle{n}"));
			_shoot_anims.Add(new StringName($"{def.reanim_name}_shooting{n}"));
			_blink_anims.Add(new StringName($"{def.reanim_name}_blink{n}"));
		}
		_body_layer = _create_layer(BODY_LAYER_NAME);
		if (_body_layer == null)
		{
			_drop_layers();
			_multi = false;
			return setup(def);
		}
		for (int index = 0; index < 3; index++)
		{
			var head = _create_layer($"HeadLayer{index + 1}");
			var blink = _create_layer($"BlinkLayer{index + 1}");
			if (head == null || blink == null)
			{
				Log.Warn($"PlantAnimator：{def.id} 的头 / 眨眼层建不起来，退回单场景播放");
				_drop_layers();
				_multi = false;
				return setup(def);
			}
			_head_layers.Add(head);
			_blink_layers.Add(blink);
		}
		if (!_collect_multi_anchors())
		{
			Log.Warn($"PlantAnimator：{def.id} 的身体上三个头的挂点都不全，退回单场景播放");
			_drop_layers();
			_multi = false;
			return setup(def);
		}
		_layered = true;
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
		_idle_speed = _rng.RandfRange(IDLE_RATE_MIN, IDLE_RATE_MAX) / REANIM_FPS;
		foreach (ReanimAnimator layer in _all_layers())
		{
			layer.set_draw_scale(def.draw_scale);
		}
		ProcessPriority = 10;
		_blink_countdown = _roll_blink_delay();
		if (!_play_idle_layers())
		{
			Log.Error($"PlantAnimator：{def.id} 的三头待机播不起来");
			return false;
		}
		return true;
	}

	/// <summary>
	/// 双向射手这种「身体 + 前后两个头」的装法：
	/// 原版 `PlantInitialize()` 的 `SEED_SPLITPEA` 分支建两个头 reanim，**都挂在身体的 `anim_idle`**：
	/// 前脑 `anim_head_idle` / `anim_shooting`，后脑 `anim_splitpea_idle` / `anim_splitpea_shooting`，
	/// 眨眼只挂在前脑的 `anim_face`（后脑不眨眼）。
	/// </summary>
	public bool _is_split_pea(PlantDef def)
	{
		return def.animations.Contains("splitpea_idle") && def.animations.Contains("splitpea_shooting")
				&& _can_layer(def);
	}

	/// <summary>
	/// 装双向射手分层；挂点不全时退回单场景（至少不会缺件）
	/// </summary>
	public bool _setup_split_pea(PlantDef def)
	{
		definition = def;
		_split_pea = true;
		_stem_track = SPLIT_ANCHOR_TRACK;
		_body_anim = new StringName(def.reanim_name + "_idle");
		_head_anim = new StringName(def.reanim_name + "_head_idle");
		_shoot_anim = new StringName(def.reanim_name + "_shooting");
		_blink_anim = new StringName(def.reanim_name + "_blink");
		_back_anim = new StringName(def.reanim_name + "_splitpea_idle");
		_back_shoot_anim = new StringName(def.reanim_name + "_splitpea_shooting");
		_body_layer = _create_layer(BODY_LAYER_NAME);
		_head_layer = _create_layer(HEAD_LAYER_NAME);
		_back_layer = _create_layer("BackHeadLayer");
		_blink_layer = _create_layer(BLINK_LAYER_NAME);
		/* `Anim_idle` / `Anim_splitpea_idle` 这两条挂点轨道没有贴图，重烘时被剪掉了，
		   不能再拿 `get_sprite()` 判空（那样整株会静默退回单场景、两个头都不画）。
		   挂点改成：有 `Anim_idle` 就用它，没有就用茎上下两截求中点。 */
		if (_body_layer == null || _head_layer == null || _back_layer == null || _blink_layer == null
				|| !_head_layer.has_track(FACE_TRACK)
				|| !_back_layer.has_track(BACK_HEAD_TRACK)
				|| !_collect_translation_anchors(SPLIT_ANCHOR_TRACK))
		{
			Log.Warn($"PlantAnimator：{def.id} 的双向射手挂点不全，退回单场景播放");
			_drop_layers();
			_split_pea = false;
			_stem_track = STEM_TRACK;
			return setup(def);
		}
		_layered = true;
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
		_idle_speed = _rng.RandfRange(IDLE_RATE_MIN, IDLE_RATE_MAX) / REANIM_FPS;
		foreach (ReanimAnimator layer in _all_layers())
		{
			layer.set_draw_scale(def.draw_scale);
		}
		ProcessPriority = 10;
		_blink_countdown = _roll_blink_delay();
		if (!_play_idle_layers())
		{
			Log.Error($"PlantAnimator：{def.id} 的双向射手待机播不起来");
			return false;
		}
		return true;
	}

	/// <summary>
	/// 全部层（身体 + 头 + 眨眼 [+ 后脑]），遍历口径统一在这里
	/// </summary>
	public Godot.Collections.Array<ReanimAnimator> _all_layers()
	{
		var layers = new Godot.Collections.Array<ReanimAnimator> {  };
		if (_body_layer != null)
		{
			layers.Add(_body_layer);
		}
		if (_multi)
		{
			layers.AddRange(_head_layers);
			layers.AddRange(_blink_layers);
		}
		else
		{
			if (_head_layer != null)
			{
				layers.Add(_head_layer);
			}
			if (_back_layer != null)
			{
				layers.Add(_back_layer);
			}
			if (_blink_layer != null)
			{
				layers.Add(_blink_layer);
			}
		}
		return layers;
	}

	/// <summary>
	/// 身体基准帧下三条头轨道的姿势（之后每帧用「当前 × 基准⁻¹」贴头）
	///
	/// 挂点被剪枝的头只记那根茎的基准姿势（替身模型见 [method _head_stem_offset]）。
	/// </summary>
	public void _read_head_bases()
	{
		for (int index = 0; index < 3; index++)
		{
			if (index < _head_anchors.Count && _head_anchors[index] != "" && _body_layer.has_track(_head_anchors[index]))
			{
				_head_bases[index] = _body_layer.get_track_transform(_head_anchors[index]);
				continue;
			}
			if (index < _head_stems.Count && _head_stems[index] != "" && _body_layer.has_track(_head_stems[index]))
			{
				_head_stem_bases[index] = _body_layer.get_track_transform(_head_stems[index]);
				_head_stem_local_ready[index] = false;
			}
		}
	}

	/// <summary>
	/// 收三个头的挂点：原版 `anim_head1..3` 还在就用它；被 `tools/rebake_prune.py` 剪枝的
	/// 那几条退回同一根茎（`&lt;Reanim&gt;_stemN`）。三个头都凑不齐才判失败（调用方退回单场景）
	/// </summary>
	public bool _collect_multi_anchors()
	{
		_head_anchors.Clear();
		_head_stems.Clear();
		_head_stem_local_ready.Clear();
		for (int index = 0; index < 3; index++)
		{
			int n = index + 1;
			StringName anchor = _body_layer.has_track(_head_tracks[index]) ? _head_tracks[index] : "";
			StringName stem = "";
			if (anchor == "" && definition != null)
			{
				StringName stem_candidate = string.Format(MULTI_STEM_TRACK_FORMAT, definition.reanim_name, n);
				if (_body_layer.has_track(stem_candidate))
				{
					stem = stem_candidate;
				}
			}
			if (anchor == "" && stem == "")
			{
				Log.Warn($"PlantAnimator：{definition?.id} 的第 {n} 个头既没有 {_head_tracks[index]} 挂点也没有茎");
				return false;
			}
			_head_anchors.Add(anchor);
			_head_stems.Add(stem);
			_head_stem_local_ready.Add(false);
			_head_stem_bases[index] = Transform2D.Identity;
			_head_stem_locals[index] = Vector2.Zero;
		}
		return true;
	}

	/// <summary>
	/// 回待机（`idle` 循环）；没有 idle 时返回 false
	/// </summary>
	public bool play_idle()
	{
		return play_role(PlantDef.ROLE_IDLE, true);
	}

	public override StringName _resolve_role(StringName role)
	{
		if (definition == null)
		{
			return "";
		}
		return definition.get_animation_name(role);
	}

	#region 分层播放

	/// <summary>
	/// 角色播放：分层实例把角色分给对应的层，其余口径与单场景一致
	/// </summary>
	public override bool play_role(StringName role, bool loop = true, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		if (!_layered)
		{
			return base.play_role(role, loop, speed, blend_seconds);
		}
		if (role == PlantDef.ROLE_IDLE)
		{
			return _play_idle_layers();
		}
		if (role == PlantDef.ROLE_SHOOT)
		{
			return _play_shoot_layers(speed, blend_seconds);
		}
		if (role == PlantDef.ROLE_BLINK)
		{
			return _play_blink_layer();
		}
		// 豌豆系没有睡眠这类动作；真遇到就只播身体层（头留在待机）
		var anim_name = resolve_role_name(role);
		if (anim_name == "")
		{
			Log.Warn($"PlantAnimator：{definition.id} 没有角色 {role} 对应的动画");
			return false;
		}
		return _body_layer.play(anim_name, loop, speed, 0.0f, blend_seconds);
	}

	/// <summary>
	/// 完整动画名直通：分层实例按「射击 / 眨眼 / 其它」分到对应层
	/// </summary>
	public override bool play(StringName anim_name, bool loop = true, float speed = 1.0f, float start_time = 0.0f, float blend_seconds = 0.0f)
	{
		if (!_layered)
		{
			// 真播动画时把卡面补出来的头层收掉，别让它们留在身上
			_clear_static_face_layers();
			bool had_waterline_hide = _static_hide_waterline;
			_static_hide_waterline = false;
			if (had_waterline_hide)
			{
				clear_track_visible(WATERLINE_TRACK);
			}
			return base.play(anim_name, loop, speed, start_time, blend_seconds);
		}
		if (anim_name == _shoot_anim || (_multi && _shoot_anims.Contains(anim_name)))
		{
			return _play_shoot_layers(speed, blend_seconds);
		}
		if (_split_pea && anim_name == _back_shoot_anim)
		{
			return play_back_shoot(speed, blend_seconds);
		}
		if (_split_pea && anim_name == _back_anim)
		{
			float back_body_pos = _body_layer.get_playback_position(_body_anim);
			return _play_back_idle(back_body_pos >= 0.0f ? back_body_pos : 0.0f, blend_seconds);
		}
		if (anim_name == _blink_anim || (_multi && _blink_anims.Contains(anim_name)))
		{
			return _play_blink_layer();
		}
		if (anim_name == "")
		{
			return false;
		}
		return _body_layer.play(anim_name, loop, speed, start_time, blend_seconds);
	}

	/// <summary>
	/// 卡面这类静态姿势：单场景定格到 [param anim_name] 首帧；分层实例不提供。
	///
	/// 只播 `idle`（茎叶那条）而植物又没有 `full_idle` 时，按原版
	/// `ReanimatorCache::MakeCachedPlantFrame()` 再把头叠上来（见 [method get_static_face_suffixes]）。
	///
	/// 另外照原版 `ReanimatorCache::DrawReanimatorFrame()` 的
	/// `AssignRenderGroupToTrack("anim_waterline", RENDER_GROUP_HIDDEN)`：烘缓存图时把水线层
	/// 整条藏掉。水草 / 海蘑菇的 `idle` 自己会写「水线层可见」，藏一次会被下一帧写回来，
	/// 所以记个标记在 [method _after_advance] 里每帧按回去；真播动画时由 [method play] 清掉。
	/// </summary>
	public override bool play_static(StringName anim_name)
	{
		if (_layered)
		{
			Log.Warn("PlantAnimator：分层实例不支持静态卡面，请用 setup() 建预览用播放器");
			return false;
		}
		if (!base.play_static(anim_name))
		{
			return false;
		}
		_static_hide_waterline = has_track(WATERLINE_TRACK);
		if (_static_hide_waterline)
		{
			set_track_visible(WATERLINE_TRACK, false);
		}
		_build_static_face_layers(anim_name);
		return true;
	}

	/// <summary>
	/// 手动推进模式每帧的后处理：静态卡面把水线层按回不可见（原版缓存图口径）
	/// </summary>
	public override void _after_advance()
	{
		if (!_static_hide_waterline || is_view_backend())
		{
			return;
		}
		if (has_track(WATERLINE_TRACK))
		{
			set_track_visible(WATERLINE_TRACK, false);
		}
	}

	/// <summary>
	/// 静态姿势要叠的头层后缀（画序 = 原版 `MakeCachedPlantFrame()` 的先后）
	///
	/// · 双向射手：`anim_head_idle` → `anim_splitpea_idle`（前脑、后脑）；
	/// · 三线射手：`anim_head_idle1` → `anim_head_idle3` → `anim_head_idle2`（原版就这个顺序）；
	/// · 机枪射手：`anim_head_idle`；
	/// · 带 `full_idle` 的（豌豆 / 寒冰 / 双发）整株在一条动画里，不补。
	///
	/// 表里没点名的植物返回空 —— 它们的 `idle` 本来就是整株。
	/// </summary>
	public static Godot.Collections.Array<StringName> get_static_face_suffixes(PlantDef def)
	{
		var suffixes = new Godot.Collections.Array<StringName>();
		if (def == null || def.animations.Contains("full_idle"))
		{
			return suffixes;
		}
		if (def.animations.Contains("splitpea_idle"))
		{
			suffixes.Add("head_idle");
			suffixes.Add("splitpea_idle");
		}
		else if (def.animations.Contains("head_idle1")
				&& def.animations.Contains("head_idle2")
				&& def.animations.Contains("head_idle3"))
		{
			suffixes.Add("head_idle1");
			suffixes.Add("head_idle3");
			suffixes.Add("head_idle2");
		}
		else if (def.animations.Contains("head_idle"))
		{
			suffixes.Add("head_idle");
		}
		return suffixes;
	}

	/// <summary>
	/// 按需补头层：只在「播的是植物自己的待机」时才补，重复同一条不重建
	///
	/// 补出来的层都是独立的单场景实例（场景里每条动画都会写全部部件的可见性，一层只能一个实例），
	/// 都挂在同一原点、同一 `draw_scale`，叠起来就是原版离屏画的那张静态图。
	/// </summary>
	public void _build_static_face_layers(StringName anim_name)
	{
		if (definition == null || anim_name == "")
		{
			return;
		}
		if (_static_face_anim == anim_name && _static_layers.Count > 0)
		{
			return;
		}
		_clear_static_face_layers();
		_static_face_anim = anim_name;
		// `full_idle` 那条本身就是整株，`ROLE_IDLE` 解析出来也不会是 `idle`
		if (anim_name != definition.get_animation_name(PlantDef.ROLE_IDLE))
		{
			return;
		}
		foreach (StringName suffix in get_static_face_suffixes(definition))
		{
			StringName layer_anim = definition.get_animation_name(suffix);
			if (layer_anim == "")
			{
				continue;
			}
			var layer = new PlantAnimator();
			layer.Name = $"StaticFace_{suffix}";
			if (!layer.setup(definition))
			{
				layer.Free();
				continue;
			}
			AddChild(layer);
			if (!layer.play_static(layer_anim))
			{
				layer.QueueFree();
				continue;
			}
			_static_layers.Add(layer);
		}
	}

	/// <summary>
	/// 拆掉补出来的头层（换姿势 / 真播动画 / 节点释放前）
	/// </summary>
	public void _clear_static_face_layers()
	{
		if (_static_layers.Count == 0)
		{
			_static_face_anim = "";
			return;
		}
		foreach (PlantAnimator layer in _static_layers)
		{
			if (layer != null && IsInstanceValid(layer))
			{
				layer.QueueFree();
			}
		}
		_static_layers.Clear();
		_static_face_anim = "";
	}

	public override void stop()
	{
		if (!_layered)
		{
			base.stop();
			return;
		}
		foreach (ReanimAnimator layer in _all_layers())
		{
			if (layer != null)
			{
				layer.stop();
			}
		}
		// 原版这里一并清 `_current_name`；C# 侧基类字段私有，`get_current_animation()`
		// 改由「正在播哪一层」现算（见该方法的实现），不需要单独记一份
		_shooting = false;
		_back_shooting = false;
		_blinking = false;
		_blink_head = -1;
	}

	public override bool is_playing()
	{
		if (!_layered)
		{
			return base.is_playing();
		}
		if (_multi)
		{
			return _body_layer.is_playing() || (_head_layers.Count > 0 && _head_layers[0].is_playing());
		}
		if (_split_pea)
		{
			return _body_layer.is_playing() || _head_layer.is_playing() || _back_layer.is_playing();
		}
		return _body_layer.is_playing() || _head_layer.is_playing();
	}

	public override StringName get_current_animation()
	{
		if (!_layered)
		{
			return base.get_current_animation();
		}
		// 原版 `_current_name` 的等价现算：射击中是射击段，后脑射击是后脑段，其余看身体层
		if (_shooting)
		{
			return _multi && _shoot_anims.Count > 0 ? _shoot_anims[0] : _shoot_anim;
		}
		if (_back_shooting)
		{
			return _back_shoot_anim;
		}
		if (_body_layer != null && _body_layer.is_playing())
		{
			return _body_anim;
		}
		return "";
	}

	public override Godot.Collections.Array<StringName> get_animation_names()
	{
		if (!_layered)
		{
			return base.get_animation_names();
		}
		return _body_layer.get_animation_names();
	}

	/// <summary>
	/// 朝左 / 朝右：分层实例翻整个播放器（三层一起镜像），不翻单层
	/// </summary>
	public override void set_facing_left(bool face_left)
	{
		if (!_layered)
		{
			base.set_facing_left(face_left);
			return;
		}
		Scale = new Vector2(face_left ? -1.0f : 1.0f, Scale.Y);
	}

	/// <summary>
	/// 白闪：分层实例要三层一起亮（原版只有身体一份 `mExtraAdditiveColor`，头 / 眨眼是挂在它上面的）
	/// </summary>
	public override void set_flash(float amount)
	{
		base.set_flash(amount);
		if (!_layered)
		{
			return;
		}
		foreach (ReanimAnimator layer in _all_layers())
		{
			if (layer != null)
			{
				layer.set_flash(amount);
			}
		}
	}

	/// <summary>
	/// 纸板剪影：分层实例要三层一起换（原版 I 僵尸是对整组 reanim 连画四遍，不是只染身体）
	/// </summary>
	public override void set_paper_filter(bool on)
	{
		base.set_paper_filter(on);
		if (!_layered)
		{
			return;
		}
		foreach (ReanimAnimator layer in _all_layers())
		{
			if (layer != null)
			{
				layer.set_paper_filter(on);
			}
		}
	}

	/// <summary>
	/// 被啃定身：原版只把**身体** reanim 的 `mAnimRate` 归零，头照常（射击不受影响）
	/// </summary>
	public override void set_frozen(bool frozen)
	{
		if (!_layered)
		{
			base.set_frozen(frozen);
			return;
		}
		if (_body_layer != null)
		{
			_body_layer.set_frozen(frozen);
		}
		if (_multi)
		{
			foreach (ReanimAnimator layer in _blink_layers)
			{
				layer.set_frozen(frozen);
			}
		}
		else if (_blink_layer != null)
		{
			_blink_layer.set_frozen(frozen);
		}
	}

	#endregion

	#region 层内部

	/// <summary>
	/// 身体待机 + 头待机；身体已经在待机就不重启（开火播完回 idle 不能把身体相位打回 0）
	/// </summary>
	public bool _play_idle_layers()
	{
		if (_shooting)
		{
			return true;
		}
		float body_pos = _body_layer.get_playback_position(_body_anim);
		if (body_pos < 0.0f)
		{
			if (!_body_layer.play(_body_anim, true, _idle_speed))
			{
				return false;
			}
			_body_layer.seek_animation(_body_anim, 0.0f);
			if (_multi)
			{
				_read_head_bases();
			}
			else if (_split_pea || _stem_track == "")
			{
				_read_anchor_bases();
			}
			else
			{
				_stem_base = _read_transform(_body_layer, _stem_track);
			}
			body_pos = 0.0f;
		}
		if (_split_pea)
		{
			if (_head_layer.get_playback_position(_head_anim) < 0.0f
					&& !_play_head_idle(body_pos, SHOOT_BLEND_SECONDS))
			{
				return false;
			}
			if (!_back_shooting && _back_layer.get_playback_position(_back_anim) < 0.0f
					&& !_play_back_idle(body_pos, SHOOT_BLEND_SECONDS))
			{
				return false;
			}
			return true;
		}
		if (_multi)
		{
			for (int index = 0; index < _head_layers.Count; index++)
			{
				if (_head_layers[index].get_playback_position(_head_anims[index]) < 0.0f
						&& !_play_head_idle_at(index, body_pos, SHOOT_BLEND_SECONDS))
				{
					return false;
				}
			}
			return true;
		}
		if (_head_layer.get_playback_position(_head_anim) < 0.0f
				&& !_play_head_idle(body_pos, SHOOT_BLEND_SECONDS))
		{
			return false;
		}
		return true;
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
		if (_head_layer == null)
		{
			return false;
		}
		if (!_face_base_ready)
		{
			// 首次：必须先停在第 0 帧读挂点基准姿势，之后才谈得上切相位（这趟也没有上一段可混）
			if (!_head_layer.play(_head_anim, true, _idle_speed))
			{
				return false;
			}
			_head_layer.seek_animation(_head_anim, 0.0f);
			_face_base = _read_transform(_head_layer, FACE_TRACK);
			_face_base_ready = true;
			if (at_seconds > 0.0f)
			{
				_head_layer.seek_animation(_head_anim, at_seconds);
			}
			return true;
		}
		return _head_layer.play(_head_anim, true, _idle_speed, at_seconds, blend_seconds);
	}

	/// <summary>
	/// 双向射手后脑回待机：相位同样接身体 `anim_idle`
	/// </summary>
	public bool _play_back_idle(float at_seconds, float blend_seconds = 0.0f)
	{
		if (_back_layer == null)
		{
			return false;
		}
		return _back_layer.play(_back_anim, true, _idle_speed, at_seconds, blend_seconds);
	}

	/// <summary>
	/// 后脑开火（原版 `mHeadReanimID2` 播 `anim_splitpea_shooting`，45 fps、一次性）
	/// </summary>
	public bool play_back_shoot(float speed = 1.0f, float blend_seconds = SHOOT_BLEND_SECONDS)
	{
		if (!_split_pea || _back_layer == null)
		{
			return false;
		}
		if (!_back_layer.play(_back_shoot_anim, false, speed, 0.0f, blend_seconds))
		{
			Log.Warn($"PlantAnimator：{definition.id} 没有后脑射击动画 {_back_shoot_anim}");
			return false;
		}
		_back_shooting = true;
		return true;
	}

	/// <summary>
	/// 三头版本的头待机：每个头各有一层、各接身体相位、各自记 `Anim_faceN` 基准
	/// </summary>
	public bool _play_head_idle_at(int index, float at_seconds, float blend_seconds = 0.0f)
	{
		var layer = _head_layers[index];
		if (layer == null)
		{
			return false;
		}
		var anim_name = _head_anims[index];
		if (!_head_face_base_ready[index])
		{
			if (!layer.play(anim_name, true, _idle_speed))
			{
				return false;
			}
			layer.seek_animation(anim_name, 0.0f);
			_head_face_bases[index] = _read_transform(layer, _face_tracks[index]);
			_head_face_base_ready[index] = true;
			if (at_seconds > 0.0f)
			{
				layer.seek_animation(anim_name, at_seconds);
			}
			return true;
		}
		return layer.play(anim_name, true, _idle_speed, at_seconds, blend_seconds);
	}

	/// <summary>
	/// 头层播射击（原版 `mAnimRate = 35`，一次性）；身体层不动
	///
	/// 原版 `FindTargetAndFire()` 起手先 `EndBlink()`：正在眨眼的闭眼层要当场收掉，
	/// 否则闭眼会叠在射击动作上（眨眼只 3 帧，但正好卡在开火那一拍很显眼）。
	/// </summary>
	public bool _play_shoot_layers(float speed, float blend_seconds = SHOOT_BLEND_SECONDS)
	{
		if (_multi)
		{
			return _play_shoot_heads(speed, blend_seconds);
		}
		if (_head_layer == null)
		{
			return false;
		}
		if (_blinking)
		{
			_blinking = false;
			_blink_layer.stop();
			_blink_layer.hide_sprites();
		}
		if (!_head_layer.play(_shoot_anim, false, speed, 0.0f, blend_seconds))
		{
			Log.Warn($"PlantAnimator：{definition.id} 没有射击动画 {_shoot_anim}");
			return false;
		}
		_shooting = true;
		return true;
	}

	/// <summary>
	/// 三个头按同一拍起手射击（原版 `LaunchThreepeater()`：三个头各自 `SetFramesForLayer("anim_shootingN")`、
	/// `mAnimRate = 20`、`PLAY_ONCE_AND_HOLD`，`mShootingCounter = 35`）
	///
	/// 只让 [member _shoot_head_mask] 里点到的头起手：原版按 `RowCanHaveZombies()` 判，
	/// 上下没有僵尸行时那个头继续 loop 它自己的 `anim_head_idleN`（`Plant.cpp` 1173~1192）。
	/// </summary>
	public bool _play_shoot_heads(float speed, float blend_seconds)
	{
		_end_blink_layers();
		int played = 0;
		for (int index = 0; index < _head_layers.Count; index++)
		{
			if ((_shoot_head_mask & (1 << index)) == 0)
			{
				continue;
			}
			if (_head_layers[index].play(_shoot_anims[index], false, speed, 0.0f, blend_seconds))
			{
				played += 1;
			}
		}
		if (played <= 0)
		{
			Log.Warn($"PlantAnimator：{definition.id} 三个头都没有射击动画");
			return false;
		}
		_shooting = true;
		_shoot_hold = MULTI_SHOOT_SECONDS;
		return true;
	}

	/// <summary>
	/// 三头版本：下一拍哪几个头射击（原版 `LaunchThreepeater()` 的 `RowCanHaveZombies()` 判断）
	///
	/// 头 1 打下一行、头 2 打本行、头 3 打上一行；本行永远打，所以位 1 传 false 也会被兜回 true。
	/// </summary>
	public void set_shoot_heads(bool below, bool own, bool above)
	{
		_shoot_head_mask = (below ? 1 : 0) | (own ? 2 : 0) | (above ? 4 : 0);
		if ((_shoot_head_mask & 0b010) == 0)
		{
			_shoot_head_mask |= 0b010;
		}
	}

	/// <summary>
	/// 射击窗口到点（原版 `mShootingCounter` 归零）：三个头 `StartBlend(20)` 混回 `anim_head_idleN`，
	/// 相位接身体（`aHeadReanim-&gt;mAnimTime = aBodyReanim-&gt;mAnimTime`，`Plant.cpp` 4080~4117）
	/// </summary>
	public void _finish_multi_shoot()
	{
		_shoot_hold = 0.0f;
		_shooting = false;
		float body_pos = _body_layer.get_playback_position(_body_anim);
		for (int index = 0; index < _head_layers.Count; index++)
		{
			if (!_play_head_idle_at(index, body_pos >= 0.0f ? body_pos : 0.0f, SHOOT_BLEND_SECONDS))
			{
				Log.Warn($"PlantAnimator：{definition.id} 射击播完回不了头待机");
			}
		}
		EmitSignal("animation_finished", _shoot_anims[0]);
	}

	/// <summary>
	/// 眨眼层播一次（原版 15 fps，3 帧）
	/// </summary>
	public bool _play_blink_layer()
	{
		if (_multi)
		{
			return _play_blink_head();
		}
		if (_blink_layer == null)
		{
			return false;
		}
		if (_blinking)
		{
			return true;
		}
		if (!_blink_layer.play(_blink_anim, false, BLINK_FPS / REANIM_FPS))
		{
			return false;
		}
		_blink_layer.seek_animation(_blink_anim, 0.0f);
		_blinking = true;
		return true;
	}

	/// <summary>
	/// 三头版本：原版随机挑一个头眨眼（三个 `anim_blink1..3` 是各挂各的）
	/// </summary>
	public bool _play_blink_head()
	{
		if (_blinking)
		{
			return true;
		}
		if (_blink_layers.Count == 0)
		{
			return false;
		}
		int index = _rng.RandiRange(0, _blink_layers.Count - 1);
		if (!_blink_layers[index].play(_blink_anims[index], false, BLINK_FPS / REANIM_FPS))
		{
			return false;
		}
		_blink_layers[index].seek_animation(_blink_anims[index], 0.0f);
		_blinking = true;
		_blink_head = index;
		return true;
	}

	/// <summary>
	/// 收掉正在眨眼的那一层（开火前先睁眼）
	/// </summary>
	public void _end_blink_layers()
	{
		if (!_blinking)
		{
			return;
		}
		_blinking = false;
		if (_multi)
		{
			if (_blink_head >= 0 && _blink_head < _blink_layers.Count)
			{
				_blink_layers[_blink_head].stop();
				_blink_layers[_blink_head].hide_sprites();
			}
			_blink_head = -1;
		}
		else if (_blink_layer != null)
		{
			_blink_layer.stop();
			_blink_layer.hide_sprites();
		}
	}

	/// <summary>
	/// 某层播完一段动画：射击回待机（并把相位接回身体），眨眼收掉这一层
	/// </summary>
	public void _on_layer_animation_finished(StringName anim_name)
	{
		if (_multi)
		{
			_on_multi_layer_finished(anim_name);
			return;
		}
		if (_split_pea && anim_name == _back_shoot_anim && _back_shooting)
		{
			_back_shooting = false;
			float back_pos = _body_layer.get_playback_position(_body_anim);
			if (!_play_back_idle(back_pos >= 0.0f ? back_pos : 0.0f, SHOOT_BLEND_SECONDS))
			{
				Log.Warn($"PlantAnimator：{definition.id} 后脑射击播完回不了待机");
			}
			return;
		}
		if (anim_name == _shoot_anim && _shooting)
		{
			_shooting = false;
			float body_pos = _body_layer.get_playback_position(_body_anim);
			if (!_play_head_idle(body_pos >= 0.0f ? body_pos : 0.0f, SHOOT_BLEND_SECONDS))
			{
				Log.Warn($"PlantAnimator：{definition.id} 射击播完回不了头待机");
			}
			EmitSignal("animation_finished", anim_name);
		}
		else if (anim_name == _blink_anim && _blinking)
		{
			_blinking = false;
			_blink_layer.stop();
			_blink_layer.hide_sprites();
			EmitSignal("animation_finished", anim_name);
		}
	}

	/// <summary>
	/// 三头版本：射击层播完不算完（原版是 `PLAY_ONCE_AND_HOLD`，姿势停在末帧），
	/// 回待机由射击窗口 [method _finish_multi_shoot] 负责；这里只管眨眼
	/// </summary>
	public void _on_multi_layer_finished(StringName anim_name)
	{
		if (_shooting && _shoot_anims.Contains(anim_name))
		{
			return;
		}
		if (_blinking && _blink_head >= 0 && _blink_head < _blink_anims.Count
				&& anim_name == _blink_anims[_blink_head])
		{
			_blink_layers[_blink_head].stop();
			_blink_layers[_blink_head].hide_sprites();
			_blinking = false;
			_blink_head = -1;
			EmitSignal("animation_finished", anim_name);
		}
	}

	/// <summary>
	/// 每帧把头的挂点姿势贴到身体茎上，眨眼再贴到头的脸上（原版 `AttachmentUpdateAndSetMatrix`）
	/// </summary>
	public void _update_layer_attachment()
	{
		if (_multi)
		{
			_update_multi_attachment();
			return;
		}
		if (_split_pea)
		{
			_update_split_pea_attachment();
			return;
		}
		Transform2D head_transform;
		if (!_body_layer.has_track(_stem_track))
		{
			// 茎轨被剪枝：只剩挂点那份位移（原版机枪射手就是挂 `anim_idle`）
			if (!_anchor_delta(out Vector2 delta))
			{
				return;
			}
			head_transform = new Transform2D(0.0f, delta);
		}
		else
		{
			head_transform = _body_layer.get_track_transform(_stem_track) * _stem_base.AffineInverse();
		}
		_head_layer.Transform = head_transform;
		if (!_head_layer.has_track(FACE_TRACK))
		{
			return;
		}
		_blink_layer.Transform = head_transform * _head_layer.get_track_transform(FACE_TRACK) * _face_base.AffineInverse();
	}

	/// <summary>
	/// 三头版本：三个头各自贴身体挂点，眨眼贴该头；身体 idle 里的静态头要藏掉
	/// （`head_idle` 自己会画头，静态头不藏就会两个头叠在一起）
	///
	/// 挂点口径：有 `Anim_headN`（原版标记轨道）就用它；被重烘剪枝时退回**那根茎**
	/// （`&lt;Reanim&gt;_stemN`），按「茎的头是固定一点」的刚体模型还原——原版 `anim_headN`
	/// 就是茎顶那个点，逐帧误差 ≤2.3 px（见 `docs/模块/植物-原版对照.md`）。
	/// </summary>
	public void _update_multi_attachment()
	{
		if (_body_layer == null)
		{
			return;
		}
		for (int index = 0; index < _head_layers.Count; index++)
		{
			var head_layer = _head_layers[index];
			if (head_layer == null)
			{
				continue;
			}
			Transform2D head_transform;
			StringName anchor = index < _head_anchors.Count ? _head_anchors[index] : "";
			if (anchor != "" && _body_layer.has_track(anchor))
			{
				// 静态头：`Anim_head1..3` 是身体 idle 画的整颗头
				_body_layer.set_track_visible(anchor, false);
				head_transform = _body_layer.get_track_transform(anchor) * _head_bases[index].AffineInverse();
			}
			else
			{
				if (!_head_stem_offset(index, out Vector2 stem_point, out Vector2 anchor_point))
				{
					continue;
				}
				// 原版标记只有 x/y（纯位移），所以这里也只给平移
				head_transform = new Transform2D(0.0f, stem_point - anchor_point);
			}
			head_layer.Transform = head_transform;
			if (!head_layer.has_track(_face_tracks[index]) || index >= _blink_layers.Count || _blink_layers[index] == null)
			{
				continue;
			}
			_blink_layers[index].Transform = head_transform * head_layer.get_track_transform(_face_tracks[index])
					* _head_face_bases[index].AffineInverse();
		}
	}

	/// <summary>
	/// 头挂点被剪枝时的替身：把「头脸的基准点」当成茎上的一颗固定点，算它这一帧被茎带到哪
	///
	/// 局部偏移在头层第一次摆到基准帧后才拿得到（那时脸贴图才在基准位），之前返回 false、
	/// 头先不跟着动（最多一帧）。
	/// </summary>
	public bool _head_stem_offset(int index, out Vector2 stem_point, out Vector2 anchor_point)
	{
		stem_point = Vector2.Zero;
		anchor_point = Vector2.Zero;
		if (index >= _head_stems.Count || _head_stems[index] == "" || !_body_layer.has_track(_head_stems[index]))
		{
			return false;
		}
		if (!_head_stem_local_ready[index])
		{
			if (index >= _head_face_base_ready.Count || !_head_face_base_ready[index])
			{
				return false;
			}
			anchor_point = _head_face_bases[index].Origin;
			_head_stem_locals[index] = _head_stem_bases[index].AffineInverse() * anchor_point;
			_head_stem_local_ready[index] = true;
		}
		/* 精灵坐标在层根里面（被 `draw_scale` 缩过），层根的平移不受那份缩放影响 */
		stem_point = _body_layer.get_draw_scale() * (_body_layer.get_track_transform(_head_stems[index]) * _head_stem_locals[index]);
		anchor_point = _body_layer.get_draw_scale() * _head_face_bases[index].Origin;
		return true;
	}

	/// <summary>
	/// 双向射手：前后两个头都贴身体的 `anim_idle`，眨眼再贴前脑的脸
	///
	/// 原版 `anim_idle` 只有 x/y 关键帧（没有旋转 / 缩放），挂上来的就是一条纯位移；
	/// 锚点被剪枝时用茎上下两截的中点代替（见 [method _collect_translation_anchors]）。
	/// </summary>
	public void _update_split_pea_attachment()
	{
		if (_body_layer == null || _head_layer == null || _back_layer == null
				|| !_anchor_delta(out Vector2 delta))
		{
			return;
		}
		var head_transform = new Transform2D(0.0f, delta);
		_head_layer.Transform = head_transform;
		_back_layer.Transform = head_transform;
		if (!_head_layer.has_track(FACE_TRACK) || _blink_layer == null)
		{
			return;
		}
		_blink_layer.Transform = head_transform * _head_layer.get_track_transform(FACE_TRACK) * _face_base.AffineInverse();
	}

	/// <summary>
	/// 只取位移的挂点位移量（几根锚点的平均位移，乘上层根的绘制倍率）
	///
	/// 精灵坐标在层根里面（被 `draw_scale` 缩过），层根的平移不受那份缩放影响，
	/// 乘回去才是和身体同一像素量的位移。
	/// </summary>
	public bool _anchor_delta(out Vector2 delta)
	{
		delta = Vector2.Zero;
		if (_body_layer == null || _anchor_sprites.Count == 0
				|| _anchor_bases.Count != _anchor_sprites.Count)
		{
			return false;
		}
		foreach (StringName anchor in _anchor_sprites)
		{
			if (anchor == "" || !_body_layer.has_track(anchor))
			{
				return false;
			}
		}
		for (int index = 0; index < _anchor_sprites.Count; index++)
		{
			delta += _body_layer.get_track_position(_anchor_sprites[index]) - _anchor_bases[index];
		}
		delta /= _anchor_sprites.Count;
		delta *= _body_layer.get_draw_scale();
		return true;
	}

	/// <summary>
	/// 收「只取位移」的挂点：优先原版那条标记轨道（`marker_track` 非空时）；
	/// 标记被重烘剪枝就退回茎上下两截（求中点）
	///
	/// 原版双向射手的两个头、机枪射手的头都挂 `anim_idle`（`Plant.cpp` 的 `SEED_SPLITPEA`
	/// 分支与 3658 行）。R2GA 的占位节点被 `tools/rebake_prune.py` 剪掉后场景里没有这条轨道了，
	/// 而 `anim_idle` 的逐帧坐标正是 `stalk_bottom` 与 `stalk_top` 的中点（逐帧误差 ≤2 px），
	/// 拿两根茎的平均位移继续还原同一条摆动。
	/// </summary>
	public bool _collect_translation_anchors(StringName marker_track)
	{
		_anchor_sprites.Clear();
		_anchor_bases.Clear();
		if (_body_layer == null)
		{
			return false;
		}
		if (marker_track != "" && _body_layer.has_track(marker_track))
		{
			_anchor_sprites.Add(marker_track);
			return true;
		}
		if (!_body_layer.has_track(STEM_BOTTOM_TRACK) || !_body_layer.has_track(STEM_TOP_TRACK))
		{
			return false;
		}
		_anchor_sprites.Add(STEM_BOTTOM_TRACK);
		_anchor_sprites.Add(STEM_TOP_TRACK);
		return true;
	}

	/// <summary>
	/// 选身体上的挂头轨道：照原版先 `anim_stem`、再 `anim_idle`（`Plant.cpp` 3653~3661）；
	/// 两条都被重烘剪枝时把 `_stem_track` 留空，改用茎中点（见 [method _collect_translation_anchors]）
	/// </summary>
	public bool _setup_stem_anchor()
	{
		_stem_track = "";
		string[] candidates = { STEM_TRACK.ToString(), IDLE_ANCHOR_TRACK.ToString() };
		foreach (string candidate in candidates)
		{
			if (_body_layer.has_track(candidate))
			{
				_stem_track = candidate;
				return true;
			}
		}
		return _collect_translation_anchors("");
	}

	/// <summary>
	/// 记挂点在基准帧（身体 `idle` 第 0 帧）的位置；之后每帧只取位移，不整体平移一次
	/// </summary>
	public void _read_anchor_bases()
	{
		_anchor_bases.Clear();
		foreach (StringName anchor in _anchor_sprites)
		{
			_anchor_bases.Add(anchor != "" && _body_layer.has_track(anchor)
					? _body_layer.get_track_position(anchor)
					: Vector2.Zero);
		}
	}

	/// <summary>
	/// 下一次眨眼的间隔（原版 400~800 tick）
	/// </summary>
	public float _roll_blink_delay()
	{
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		return _rng.RandiRange(BLINK_TICKS_MIN, BLINK_TICKS_MAX) / 100.0f;
	}

	/// <summary>
	/// 某个层里某条轨道的当前姿势；没有这条轨道返回单位阵
	/// </summary>
	public Transform2D _read_transform(ReanimAnimator layer, StringName track_name)
	{
		return layer.has_track(track_name) ? layer.get_track_transform(track_name) : Transform2D.Identity;
	}

	/// <summary>
	/// 这株植物能不能分层：四段动画齐 + 场景里有身体/头（挂点建层后再查）
	/// </summary>
	public bool _can_layer(PlantDef def)
	{
		foreach (StringName suffix in new Godot.Collections.Array<StringName> { "idle", "head_idle", "shooting", "blink" })
		{
			if (!def.animations.Contains(suffix))
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// 建一层：一个 `ReanimAnimator` 子节点，一个独立场景实例（动画会写全场景，只能一层一份）
	/// </summary>
	public ReanimAnimator _create_layer(string layer_name)
	{
		var layer = new ReanimAnimator();
		layer.Name = layer_name;
		if (!layer.setup_scene(definition.scene_path, "PlantAnimator/" + layer_name, true))
		{
			layer.Free();
			return null;
		}
		layer.Connect("animation_finished", Callable.From<StringName>(_on_layer_animation_finished));
		AddChild(layer);
		return layer;
	}

	public void _drop_layers()
	{
		foreach (ReanimAnimator layer in _all_layers())
		{
			if (layer == null)
			{
				continue;
			}
			var finished_cb = Callable.From<StringName>(_on_layer_animation_finished);
			if (layer.IsConnected("animation_finished", finished_cb))
			{
				layer.Disconnect("animation_finished", finished_cb);
			}
			RemoveChild(layer);
			layer.QueueFree();
		}
		_body_layer = null;
		_head_layer = null;
		_blink_layer = null;
		_back_layer = null;
		_back_shooting = false;
		_shoot_hold = 0.0f;
		_shoot_head_mask = SHOOT_ALL_HEADS;
		_head_layers.Clear();
		_blink_layers.Clear();
		_head_anims.Clear();
		_shoot_anims.Clear();
		_blink_anims.Clear();
		_head_bases = new Godot.Collections.Array<Transform2D> { Transform2D.Identity, Transform2D.Identity, Transform2D.Identity };
		_head_face_bases = new Godot.Collections.Array<Transform2D> { Transform2D.Identity, Transform2D.Identity, Transform2D.Identity };
		_head_face_base_ready = new Godot.Collections.Array<bool> { false, false, false };
		_face_base_ready = false;
		_anchor_sprites.Clear();
		_anchor_bases.Clear();
		_head_anchors.Clear();
		_head_stems.Clear();
		_head_stem_bases = new Godot.Collections.Array<Transform2D> { Transform2D.Identity, Transform2D.Identity, Transform2D.Identity };
		_head_stem_locals = new Godot.Collections.Array<Vector2> { Vector2.Zero, Vector2.Zero, Vector2.Zero };
		_head_stem_local_ready = new Godot.Collections.Array<bool> { false, false, false };
	}

	public override void _Process(double delta)
	{
		if (!_layered)
		{
			base._Process(delta);
			return;
		}
		// 三头版本：射击窗口（原版 `mShootingCounter`）到点才回待机，定格期间不倒数
		if (_multi && _shooting && _shoot_hold > 0.0f && !is_frozen())
		{
			_shoot_hold -= (float)delta;
			if (_shoot_hold <= 0.0f)
			{
				_finish_multi_shoot();
			}
		}
		// 子层（priority 0）已经推进完，这里再贴挂点
		_update_layer_attachment();
		if (_shooting || _blinking)
		{
			// 原版 `DoBlink()`：开火 / 眨眼期间不叠加新的眨眼
			return;
		}
		_blink_countdown -= (float)delta;
		if (_blink_countdown > 0.0f)
		{
			return;
		}
		_blink_countdown = _roll_blink_delay();
		_play_blink_layer();
	}

	#endregion
}
