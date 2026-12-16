using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 植物僵尸的「植物头」：迷你游戏 植物僵尸 / 植物僵尸 2（挑战 15 / 31）的六种头。
///
/// 照原版 `Zombie::ZombieInitialize()` 的 `ZOMBIE_*_HEAD` 分支：本体仍是普通僵尸的 reanim，
/// 把 `anim_head1` / `anim_head2` / `anim_hair`（坚果类再加 `Zombie_tie`）藏掉，
/// 再在 `anim_head1`（豌豆 / 机枪 / 窝瓜）或 `Zombie_body`（坚果 / 高坚果 / 辣椒）上
/// 挂一份植物 reanim。原版用 `mOffsetX` / `mOverlayMatrix` 摆的头，这里用一个
/// 「挂件外层（跟 track 走）+ 姿势内层（旋转 / 镜像 / 缩放）」两层节点还原。
///
/// 行为（`Zombie::UpdateZombiePeaHead()` 等，tick 按 100/s 折成时间）：
///   · 豌豆：150 tick 一轮，剩 35 播 `shooting`，到 0 回 `head_idle` 并朝左发一颗僵尸豌豆；
///   · 机枪：150 tick 一轮，剩 100 播 `shooting`，100/68/51/35/18 各发一颗（一轮 4 发）；
///   · 辣椒：走 `275 + Rand(175)` 像素的路（×2 慢速系数）后原地爆炸，烧掉本行所有植物、
///     铺 12 团火、震屏，自己当场死；
///   · 窝瓜：啃到植物就起跳，砸下去把那一格植物砸扁，再把自己砸死；
///   · 坚果 / 高坚果：头盔就是植物头，血量跌破 2/3、1/3 换裂纹贴图，头盔打空时整颗头消失。
///
/// 差异（本仓库没有原版 `Zombie_zombotany` reanim / `Zombie_zombotany_body` 轨道）：
/// 六种头统一挂到普通僵尸的 `Anim_head1`（它的基准位就在头顶，与原版那根专用轨道的落点最接近），
/// 头的偏移仍用原版 `TodScaleRotateTransformMatrix` 的数字。
///
/// 移植自 `src/core/zombie/components/zombie_zombotany_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieZombotanyComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// R2GA 导出的动画按 reanim 的 12 fps 打帧
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `ZOMBIE_LIMP_SPEED_FACTOR`：辣椒倒计时按走速再乘 2
	/// </summary>
	public const int LIMP_SPEED_FACTOR = 2;

	/// <summary>
	/// 原版 `aDistance = 275 + Rand(175)`（辣椒僵尸要走多远才炸）
	/// </summary>
	public const float JALAPENO_DISTANCE_MIN = 275.0f;

	public const float JALAPENO_DISTANCE_RANGE = 175.0f;

	/// <summary>
	/// 原版对战辣椒点火后的 `mPhaseCounter = 100`（tick，烧整行前播爆炸动画）
	/// </summary>
	public const int JALAPENO_BURN_TICKS = 100;

	/// <summary>
	/// 原版 `FindJalapenoHeadTarget()`：植物要在僵尸左边至少 40 px（`mX >= 植物 mX + 40`）
	/// </summary>
	public const float JALAPENO_TARGET_AHEAD = 40.0f;

	/// <summary>
	/// 原版 `UpdateZombiePeaHead()`：150 tick 一轮、剩 35 播射击
	/// </summary>
	public const int PEA_CYCLE_TICKS = 150;

	public const int PEA_SHOOT_TICK = 35;

	/// <summary>
	/// 原版 `UpdateZombieGatlingHead()`：150 tick 一轮、剩 100 播射击、四个出膛点
	/// </summary>
	public const int GATLING_CYCLE_TICKS = 150;

	public const int GATLING_SHOOT_TICK = 100;

	public static readonly Godot.Collections.Array<int> GATLING_FIRE_TICKS = new Godot.Collections.Array<int> { 68, 51, 35, 18 };

	/// <summary>
	/// 原版窝瓜：起跳 95 tick、下落 10 tick、落地后停 100 tick 再自毁
	/// </summary>
	public const int SQUASH_RISE_TICKS = 95;

	public const int SQUASH_FALL_TICKS = 10;

	public const int SQUASH_DONE_TICKS = 100;

	/// <summary>
	/// 窝瓜起跳高度 / 砸下多深（原版 `aPosY` 0 → -20，再 -20 → +74）
	/// </summary>
	public const float SQUASH_LIFT = 20.0f;

	public const float SQUASH_DROP = 74.0f;

	/// <summary>
	/// 砸击伤害（原版 `DoSquashDamage()` 的 1800，见 `Plant::SquashZombies`）
	/// </summary>
	public const int SQUASH_DAMAGE = 1800;

	/// <summary>
	/// 对战砸僵尸的矩形（原版 `Rect(..., 45, 80)`）
	/// </summary>
	public const float SQUASH_CRUSH_WIDTH = 45.0f;

	public const float SQUASH_CRUSH_HEIGHT = 80.0f;

	/// <summary>
	/// 窝瓜砸下去走 `TYPE_SQUISH`（原版 `SquishAllInSquare(...)` → `Plant::Squish()`，不看血量）
	/// 辣椒烧植物按「打掉剩余血量」结算（原版 `Plant::ApplyBurn()` 也是直接烧死）
	/// 原版 `DoFwoosh()`：12 团火、`x = 750 * i / 11 + 10`、`y = 行 y - 10`
	/// </summary>
	public const int FWOOSH_COUNT = 12;

	public const float FWOOSH_SPAN = 750.0f;

	public const float FWOOSH_X_OFFSET = 10.0f;

	public const float FWOOSH_Y_OFFSET = -10.0f;

	public const float FWOOSH_SWITCH_SECONDS = 0.5f;

	public const float FWOOSH_TOTAL_SECONDS = 1.0f;

	/// <summary>
	/// 辣椒爆炸震屏（原版 `ShakeBoard(3, -4)`）
	/// </summary>
	public static readonly Vector2 JALAPENO_SHAKE = new Vector2(3.0f, -4.0f);

	/// <summary>
	/// 窝瓜落地震屏（原版 `ShakeBoard(1, 4)`）
	/// </summary>
	public static readonly Vector2 SQUASH_SHAKE = new Vector2(1.0f, 4.0f);

	/// <summary>
	/// 植物脚下的土台节点名（`_ground`）：不压掉就是一块悬空的土台
	/// </summary>
	public const string GROUND_NODE = "_ground";

	/// <summary>
	/// 原版 `TodScaleRotateTransformMatrix(mOffset, x, y, 0.2f, sx, sy)` 的那个 0.2 rad。
	///
	/// **符号是负的**：原版矩阵按 `SexyMatrix3::operator*(SexyVector2)` 是
	/// `x' = cos·sx·x + sin·sy·y`、`y' = −sin·sx·x + cos·sy·y`，
	/// 而 Godot 的 `Transform2D(rot, scale)` 是 `x' = cos·sx·x − sin·sy·y`、`y' = sin·sx·x + cos·sy·y`，
	/// 两者差一个符号（`L_sexy(θ) ≡ L_godot(−θ)`）。照抄 0.2 头会往后仰 11.5°，原版是前倾。
	/// </summary>
	public const float HEAD_TILT = -0.2f;

	/// <summary>
	/// 体检阈值：头的底边与脖子线差超过这么多像素就报一行日志（只报，不改位置）
	/// </summary>
	public const float HEAD_GAP_WARN = 24.0f;

	public const string THROW_SOUND = "res://pak/sounds/throw.ogg";

	public const string REVERSE_EXPLOSION_SOUND = "res://pak/sounds/reverse_explosion.ogg";

	public const string JALAPENO_IGNITE_SOUND = "res://pak/sounds/jalapeno.ogg";

	public const string JUICY_SOUND = "res://pak/sounds/juicy.ogg";

	/// <summary>
	/// 压扁落地：原版 `FOLEY_THUMP` → `SOUND_GARGANTUAR_THUMP`（`pak/sounds/gargantuar_thump.ogg`）
	/// </summary>
	public const string THUMP_SOUND = "res://pak/sounds/gargantuar_thump.ogg";

	public static readonly StringName ZOMBIE_PEA_BULLET = "pvz:zombie_pea";

	/// <summary>
	/// 六种头的挂载参数：scene/anim/label + 挂点 track + 原版 `TodScaleRotateTransformMatrix` 的
	/// 平移 / 镜像缩放。`offset` 是 track 基准姿势下的平移，`scale.x` 负值 = 头朝左（原版镜像）。
	///
	/// 这里**只有原版数字**，一个补偿项都没有：`offset` / `0.2 rad` / 镜像缩放照抄
	/// `Lawn\Zombie.cpp:765-914` 的 `TodScaleRotateTransformMatrix`。唯一要换算的是原点——
	/// 原版 `mOffset` 相对骨**贴图中心**，本作挂点相对骨 `position`，差额由
	/// `_bone_centre_offset()` 按原版公式（半个骨贴图）补，不是手调的补偿量。
	/// </summary>
	public static readonly GodotDictionary HEADS = new GodotDictionary
	{
		{ (Variant)"pea", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/peashooter/PeaShooterSingle.scn" }, { (Variant)"label", (Variant)"PeaShooterSingle" }, { (Variant)"anim", (Variant)"PeaShooterSingle_head_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(65.0f, -5.0f) }, { (Variant)"scale", (Variant)new Vector2(-1.0f, 1.0f) } } },
		{ (Variant)"gatling", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/gatling_pea/GatlingPea.scn" }, { (Variant)"label", (Variant)"GatlingPea" }, { (Variant)"anim", (Variant)"GatlingPea_head_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(65.0f, -5.0f) }, { (Variant)"scale", (Variant)new Vector2(-1.0f, 1.0f) } } },
		{ (Variant)"wallnut", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/wall_nut/Wallnut.scn" }, { (Variant)"label", (Variant)"Wallnut" }, { (Variant)"anim", (Variant)"Wallnut_idle" }, { (Variant)"track", (Variant)"Zombie_body" }, { (Variant)"offset", (Variant)new Vector2(50.0f, 0.0f) }, { (Variant)"scale", (Variant)new Vector2(-0.8f, 0.8f) } } },
		{ (Variant)"tallnut", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/tall_nut/Tallnut.scn" }, { (Variant)"label", (Variant)"Tallnut" }, { (Variant)"anim", (Variant)"Tallnut_idle" }, { (Variant)"track", (Variant)"Zombie_body" }, { (Variant)"offset", (Variant)new Vector2(37.0f, 0.0f) }, { (Variant)"scale", (Variant)new Vector2(-0.8f, 0.8f) } } },
		{ (Variant)"jalapeno", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/jalapeno/Jalapeno.scn" }, { (Variant)"label", (Variant)"Jalapeno" }, { (Variant)"anim", (Variant)"Jalapeno_idle" }, { (Variant)"track", (Variant)"Zombie_body" }, { (Variant)"offset", (Variant)new Vector2(55.0f, -5.0f) }, { (Variant)"scale", (Variant)new Vector2(-1.0f, 1.0f) } } },
		{ (Variant)"squash", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/squash/Squash.scn" }, { (Variant)"label", (Variant)"Squash" }, { (Variant)"anim", (Variant)"Squash_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(55.0f, -15.0f) }, { (Variant)"scale", (Variant)new Vector2(-0.75f, 0.75f) } } },
	};

	/// <summary>
	/// 头的三种状态（窝瓜会用后三种，其余两种只用 PRE_LAUNCH 与 DONE）
	/// </summary>
	public enum Phase
	{
		PRE_LAUNCH,
		SQUASH_RISING,
		SQUASH_FALLING,
		SQUASH_DONE,
		DONE,
	}

	private IZombieZombotanyHost _zombie = null;

	/// <summary>
	/// 预览模式用的动画器（开场展示 / 图鉴）：这些地方只建 `ZombieAnimator`、不建真 `Zombie`，
	/// 拿它代替 `_zombie.get_animator()` 挂头。见 [method setup_preview]。
	/// </summary>
	private ZombieAnimator _preview_animator = null;

	/// <summary>预览模式：挂上头、对完位就停，不推进豌豆 / 窝瓜 / 辣椒那套战斗状态机</summary>
	private bool _preview = false;

	private StringName _kind = "";

	private GodotDictionary _config = new GodotDictionary {  };

	/// <summary>
	/// 跟 track 走的外层节点（`ZombieAnimator.attach_to_track` 管它的 transform）
	/// </summary>
	private Node2D _attach = null;

	/// <summary>
	/// 姿势内层：原版的旋转 + 镜像 + 缩放，挂件的层级不受 animator 每帧覆盖
	/// </summary>
	private Node2D _pose = null;

	/// <summary>
	/// 植物头的动画器
	/// </summary>
	private ReanimAnimator _head = null;

	/// <summary>
	/// 坚果裂纹贴图用的 sprite（`Anim_idle`）
	/// </summary>
	private Sprite2D _nut_sprite = null;

	/// <summary>
	/// 挂点骨（`anim_head1`）的贴图节点：出膛点要它的**绝对**位置（原版 `mPos + 骨当前平移`），
	/// 而不是挂点相对第 0 帧的变化量
	/// </summary>
	private StringName _neck_track = "";

	/// <summary>头的可见包围盒中心（`_head`/`_pose` 坐标系，= 原版 reanim 坐标），砸击矩形用</summary>
	private Vector2 _head_centre = Vector2.Zero;

	private int _cracked_index = 0;

	private Phase _phase = Phase.PRE_LAUNCH;

	/// <summary>
	/// 当前阶段的剩余 tick（原版 `mPhaseCounter`）
	/// </summary>
	private int _phase_ticks = 0;

	private float _tick_accum = 0.0f;

	private bool _started = false;

	/// <summary>植物头没对位（等动画第一帧把贴图写进来）</summary>
	private bool _need_align = false;

	/// <summary>对位后的姿势基准（辣椒抖动 / 出膛点在它上面叠偏移）</summary>
	private Vector2 _pose_base = Vector2.Zero;

	/// <summary>植物头的枢轴已经挪到脑袋上（只做一次）</summary>
	private bool _pivot_set = false;

	private bool _finished = false;

	/// <summary>
	/// 对战口径（电视版 VS）：窝瓜「半血及以下才碾压」、辣椒改成「倒计时到点且前方有目标 /
	/// 啃到有效植物就炸」。核心不认识对战，由模组在放下僵尸那一刻打开。
	/// </summary>
	public bool vs_mode = false;

	/// <summary>
	/// 辣椒已进入引燃（`PHASE_JALAPENO_BURNNING`，100 tick 后烧整行）
	/// </summary>
	private bool _jalapeno_burning = false;

	/// <summary>
	/// 窝瓜起跳前的头位置（lawn 坐标）与落点
	/// </summary>
	private Vector2 _squash_from = Vector2.Zero;

	private Vector2 _squash_to = Vector2.Zero;

	private int _squash_col = -1;

	public void setup(IZombieZombotanyHost host, StringName kind)
	{
		_zombie = host;
		_kind = kind;
		_config = HEADS.ContainsKey(kind) ? (GodotDictionary)HEADS[kind] : new GodotDictionary {  };
		if (_config.Count == 0)
		{
			Log.Error($"植物僵尸：未知的植物头种类 {kind}");
			return;
		}
		if (kind == "jalapeno")
		{
			// 原版 `mPhaseCounter = (int)(aDistance / mVelX) * ZOMBIE_LIMP_SPEED_FACTOR`
			float distance = JALAPENO_DISTANCE_MIN + GD.Randf() * JALAPENO_DISTANCE_RANGE;
			float speed = host.get_walk_speed();
			if (speed <= 0.0f)
			{
				speed = ZombieDef.DEFAULT_WALK_SPEED_MIN;
			}
			_phase_ticks = (int)(distance / Mathf.Max(speed, 0.01f)) * LIMP_SPEED_FACTOR;
		}
		else
		{
			_phase_ticks = kind == "pea" ? PEA_CYCLE_TICKS : GATLING_CYCLE_TICKS;
		}
	}

	public void set_vs_mode(bool value)
	{
		vs_mode = value;
	}

	/// <summary>
	/// 预览装配：开场展示（`ZombiePreview`）/ 图鉴这类「只建动画器、不建真僵尸」的场合，
	/// 借 `ZombieAnimator` 挂一颗站着不动的植物头。
	///
	/// 原版预览建的是真 `Zombie`，`ZombieInitialize()` 一样走 `ZOMBIE_*_HEAD` 分支挂头；
	/// 本作预览只建 animator，所以走这条路补上，行为状态机一律不跑（[method _Process] 里提前返回）。
	/// 辣椒的引燃倒计时按默认走速算，反正预览不烧。
	/// </summary>
	public void setup_preview(ZombieAnimator animator, StringName kind)
	{
		_preview = true;
		_preview_animator = animator;
		_kind = kind;
		_config = HEADS.ContainsKey(kind) ? (GodotDictionary)HEADS[kind] : new GodotDictionary {  };
		if (_config.Count == 0)
		{
			Log.Error($"植物僵尸：预览里出现未知的植物头种类 {kind}");
			return;
		}
		_phase_ticks = kind == "pea" ? PEA_CYCLE_TICKS : GATLING_CYCLE_TICKS;
	}

	/// <summary>
	/// 窝瓜起跳的血量闸门：对战要求本体半血及以下（原作 `mBodyHealth <= mBodyMaxHealth / 2`），
	/// 非对战恒开。探针单独问这一条。
	/// </summary>
	public bool squash_allowed()
	{
		if (!vs_mode)
		{
			return true;
		}
		return _zombie == null || _zombie.is_body_half_dead();
	}

	/// <summary>
	/// 入树后挂头：必须在 `Zombie._ready()` 的 `play_walk()` 之后调，基准姿势才取对
	/// </summary>
	public void start()
	{
		var host_animator = _zombie != null ? _zombie.get_animator() as ZombieAnimator : _preview_animator;
		if (_config.Count == 0 || _started || host_animator == null)
		{
			return;
		}
		_started = true;
		var zombie_animator = host_animator;
		_attach = new Node2D();
		_attach.Name = "ZombotanyHead";
		_pose = new Node2D();
		_pose.Name = "Pose";
		_pose.Rotation = HEAD_TILT;
		_pose.Scale = _config["scale"].AsVector2();
		_head = new ReanimAnimator { force_legacy_backend = true };
		_head.Name = "Head";
		_pose.AddChild(_head);
		_attach.AddChild(_pose);
		// 原版的平移写在 `mOffset` 里（`T·R·S`，平移在旋转外侧）；这里同理塞进 `_pose.Position`，
		// 挂点本身**不带 offset**。坐标按骨骼本地系写：原版那套 offset / 0.2 rad / 镜像
		// 全是相对 `anim_head1` 这根骨量的。
		// 基准姿势取「当前动画第 0 帧」（`mFrameBasePose = 0`）：跟变化量，不跟骨的绝对姿势。
		zombie_animator.attach_to_track_frame0(_attach, _config["track"].AsStringName());
		if (!_head.setup_scene(_config["scene"].AsString(), _config["label"].AsString(), false))
		{
			Log.Warn($"植物僵尸：{_config["label"].AsString()} 的植物头建不起来");
			return;
		}
		// 场景坐标保持在 R2Ga 口径（与僵尸本体一致），锚点差额由 `_bone_centre_offset()` 精确补
		_hide_ground();
		_head.play(_config["anim"].AsStringName(), true, 15.0f / REANIM_FPS);
		_need_align = true;
		_cache_nut_sprite();
		// 僵尸死亡时把飞出去的头（窝瓜）一起收掉；头一般挂在本体上，会跟着一起释放
		_zombie?.connect_died(release);
	}

	/// <summary>
	/// 植物头的落位：按原版口径摆一次 `T·R·S`，不做「按包围盒贴脖子」的二次修位置。
	///
	/// 原版 `AddReanimation` 之后只做一件事：
	/// `TodScaleRotateTransformMatrix(mOffset, offsetX, offsetY, 0.2f, sx, sy)`，
	/// 而 `Attachment::SetMatrix` 把它乘在挂点矩阵**内侧**（`aPosition = theMatrix * mOffset`，
	/// `Attachment.cpp:323`），即 `p_body = 骨overlay · (offset + R·S·p_植物)`。
	/// 挂点走 `attach_to_track_frame0`（原版 `mFrameBasePose = 0`）：`overlay = 当前骨位 · 第0帧骨位⁻¹`，
	/// 头跟着「相对第 0 帧的变化量」走，所以这份 `T·R·S` 是**骨头第 0 帧坐标系**里的数——
	/// 骨的静止平移 / 0.797 缩放不再乘进来（照「相对变化量」写才对得上原版的头尺寸）。
	///
	/// `_pose` 的平移就是原版 `offset`，一个补偿项都不加：本作场景与僵尸本体同口径（R2Ga 原样），
	/// 头场景的原点与骨 `position` 的两处锚点差正好相消（骨贴图 53×48×0.8 与荚果 70×65×0.555/0.5
	/// 各差半个自己、量级相当）。任何额外补偿都会把整颗头推出领口。
	/// </summary>
	public bool _align_head(ZombieAnimator zombie_animator)
	{
		if (_attach == null || _pose == null || _head == null || _config.Count == 0)
		{
			return false;
		}
		StringName resolved_track = zombie_animator.resolve_track_name(_config["track"].AsStringName());
		if (resolved_track == "")
		{
			return false;
		}
		// 场景里的贴图是动画第一帧才写进来的：这一帧还没贴图就等一下，别拿空包围盒体检
		if (!_visible_bounds(_head, _head.GetGlobalTransform().AffineInverse(), out Rect2 local_box))
		{
			return false;
		}
		if (!_pivot_set)
		{
			_pose.Position = _config["offset"].AsVector2();
			_pose_base = _pose.Position;
			_pivot_set = true;
		}
		_neck_track = resolved_track;
		// 荚果中心（原版 reanim 坐标）：砸击矩形 / 落点用它，别用 `_pose` 原点
		_head_centre = local_box.GetCenter();
		// 只做体检，不再改位置：落点按原版 offset 走，头离脖子差太多说明参数/资源不对。
		// 只有挂在 `Anim_head1` 上的三种（豌豆 / 机枪 / 窝瓜）跟脖子线有可比性：
		// 坚果 / 高坚果 / 辣椒照原版挂 `Zombie_body`，本来就盖住整个胸口。
		if (_config["track"].AsString() == "Anim_head1")
		{
			Transform2D to_attach = _attach.GetGlobalTransform().AffineInverse();
			StringName neck_track = zombie_animator.resolve_track_name("Anim_head1");
			if (neck_track != ""
				&& _visible_bounds(_attach, to_attach, out Rect2 head_box)
				&& _track_bounds(zombie_animator, neck_track, to_attach, out Rect2 neck_box))
			{
				float gap = head_box.End.Y - neck_box.End.Y;
				if (Mathf.Abs(gap) > HEAD_GAP_WARN)
				{
					Log.Warn($"植物僵尸：{_config["label"].AsString()} 的头底与脖子线差 {gap:0.#} px，" +
						"检查 offset / 贴图资源是否与原版对得上");
				}
			}
		}
		return true;
	}

	/// <summary>动画器某条 track 的贴图四角，换算到 `to_local` 后的轴对齐包围盒</summary>
	private bool _track_bounds(ZombieAnimator animator, StringName track, Transform2D to_local, out Rect2 box)
	{
		box = default;
		Vector2[] corners = new Vector2[4];
		if (!animator.get_track_global_corners(track, corners))
		{
			return false;
		}
		box = new Rect2(to_local * corners[0], Vector2.Zero);
		for (int index = 1; index < corners.Length; index++)
		{
			box = box.Expand(to_local * corners[index]);
		}
		return true;
	}

	/// <summary>挂件子树里可见贴图的并集包围盒（`to_local` 把全局点换到挂件坐标系）</summary>
	private bool _visible_bounds(Node2D root, Transform2D to_local, out Rect2 box, string skip_node = "")
	{
		box = default;
		bool has = false;
		var stack = new Stack<Node>();
		stack.Push(root);
		while (stack.Count > 0)
		{
			var node = stack.Pop();
			if (!string.IsNullOrEmpty(skip_node) && node.Name.ToString() == skip_node)
			{
				continue;
			}
			if (node is Sprite2D sprite)
			{
				// `_ground`（脚下土台）已压成透明但还 visible，算进去会把底边拖到土台上
				bool hidden = !sprite.Visible || sprite.Texture == null
					|| sprite.Modulate.A <= 0.01f || sprite.Name == GROUND_NODE;
				if (!hidden && _sprite_bounds(sprite, to_local, out Rect2 sprite_box))
				{
					box = has ? box.Merge(sprite_box) : sprite_box;
					has = true;
				}
			}
			foreach (Node child in node.GetChildren())
			{
				stack.Push(child);
			}
		}
		return has;
	}

	/// <summary>一张 `Sprite2D` 贴图矩形的全局包围盒，换算到 `to_local` 坐标系</summary>
	private bool _sprite_bounds(Sprite2D sprite, Transform2D to_local, out Rect2 box)
	{
		box = default;
		if (sprite.Texture == null)
		{
			return false;
		}
		Vector2 size = sprite.Texture.GetSize() * sprite.Scale.Abs();
		Vector2 top_left = sprite.Offset + (sprite.Centered ? -size * 0.5f : Vector2.Zero);
		Transform2D transform = to_local * sprite.GetGlobalTransform();
		Vector2[] corners =
		{
			transform * top_left,
			transform * (top_left + new Vector2(size.X, 0.0f)),
			transform * (top_left + new Vector2(0.0f, size.Y)),
			transform * (top_left + size),
		};
		box = new Rect2(corners[0], Vector2.Zero);
		for (int index = 1; index < corners.Length; index += 1)
		{
			box = box.Expand(corners[index]);
		}
		return true;
	}

	/// <summary>
	/// 坚果 / 高坚果：缓存 `Anim_idle`，按头盔血量换裂纹贴图
	/// </summary>
	public void _cache_nut_sprite()
	{
		if (_kind != "wallnut" && _kind != "tallnut")
		{
			return;
		}
		_nut_sprite = _head.FindChild("Anim_idle", true, false) as Sprite2D;
		if (_nut_sprite == null)
		{
			Log.Warn($"植物僵尸：{_config["label"].AsString()} 没有 Anim_idle，裂纹贴图跳过");
		}
	}

	public void _hide_ground()
	{
		var ground = _head.FindChild(GROUND_NODE, true, false) as Sprite2D;
		if (ground != null)
		{
			Color modulate = ground.Modulate;
			modulate.A = 0.0f;
			ground.Modulate = modulate;
		}
	}

	public override void _Process(double delta)
	{
		if (!_started || _finished)
		{
			return;
		}
		// 植物头的贴图由动画第一帧写入，`start()` 那一刻还量不到：等第一次能量出包围盒再对位
		if (_need_align)
		{
			var align_animator = _zombie != null && _is_valid(_zombie)
				? _zombie.get_animator() as ZombieAnimator
				: _preview_animator;
			if (align_animator != null && GodotObject.IsInstanceValid(align_animator)
				&& _align_head(align_animator))
			{
				_need_align = false;
			}
		}
		// 预览：挂颗头站着，对完位就够，不推进下面那套战斗状态机
		if (_preview)
		{
			return;
		}
		if (_zombie == null || !_is_valid(_zombie))
		{
			return;
		}
		if (!_zombie.is_alive())
		{
			return;
		}
		if (_nut_sprite != null)
		{
			_update_nut_cracks();
		}
		if (_kind == "squash" && _phase == Phase.PRE_LAUNCH)
		{
			_try_launch_squash();
			return;
		}
		if (!_zombie.has_head() && _phase != Phase.SQUASH_RISING
			&& _phase != Phase.SQUASH_FALLING && _phase != Phase.SQUASH_DONE)
		{
			return;
		}
		_tick_accum += (float)delta * TICKS_PER_SECOND;
		int steps = Mathf.Min((int)_tick_accum, 20);
		if (steps <= 0)
		{
			return;
		}
		_tick_accum -= (float)steps;
		for (int index = 0; index < steps; index++)
		{
			_step();
			if (_finished)
			{
				return;
			}
		}
	}

	/// <summary>
	/// 一 tick 的行为推进（原版 `Zombie::Update()` 先 mPhaseCounter-- 再调各 UpdateZombie*）
	/// </summary>
	public void _step()
	{
		switch (_kind)
		{
			case "pea":
				_advance_pea();
				break;
			case "gatling":
				_advance_gatling();
				break;
			case "jalapeno":
				_advance_jalapeno();
				break;
			case "squash":
				_advance_squash();
				break;
		}
	}

	#region 豌豆 / 机枪

	public void _advance_pea()
	{
		if (_phase_ticks > 0)
		{
			_phase_ticks -= 1;
		}
		if (_phase_ticks == PEA_SHOOT_TICK)
		{
			_head.play("PeaShooterSingle_shooting", false, 35.0f / REANIM_FPS);
		}
		else if (_phase_ticks == 0)
		{
			// 原版 `PlayReanim("anim_head_idle", PLAY_ONCE_AND_HOLD, 20, 15.0f)`：播一次停在末帧，
			// 等下一轮开火再切 `anim_shooting`（不是循环）
			_head.play("PeaShooterSingle_head_idle", false, 15.0f / REANIM_FPS);
			_fire_pea();
			_phase_ticks = PEA_CYCLE_TICKS;
		}
	}

	public void _advance_gatling()
	{
		if (_phase_ticks > 0)
		{
			_phase_ticks -= 1;
		}
		if (_phase_ticks == GATLING_SHOOT_TICK)
		{
			_head.play("GatlingPea_shooting", false, 38.0f / REANIM_FPS);
		}
		else if (GATLING_FIRE_TICKS.Contains(_phase_ticks))
		{
			_fire_pea();
		}
		else if (_phase_ticks == 0)
		{
			_head.play("GatlingPea_head_idle", false, 15.0f / REANIM_FPS);
			_phase_ticks = GATLING_CYCLE_TICKS;
		}
	}

	/// <summary>
	/// 原版出膛点：`mPos + headTrack 当前平移 + (-9, +6)`，往左飞（`MOTION_BACKWARDS`）
	/// </summary>
	public void _fire_pea()
	{
		// 战场层是 `Node`（前院是 Control，`battle_manager.get_battlefield()` 只保证 Node），
		// 坐标统一用 `CanvasItem.get_global_transform()` 换算，别假设 Node2D
		var parent = _zombie.get_effect_layer() as CanvasItem;
		if (parent == null)
		{
			return;
		}
		_play(THROW_SOUND);
		// 原版 `mPos + 骨当前平移 + (-9, +6)`：取挂点骨的**绝对**位置（`Anim_head1` 的 position
		// 就是动画写进去的骨平移），不能用 `_pose`（它是植物原点，还叠了 offset）
		Vector2 muzzle_origin = _pose.GlobalPosition;
		if (_neck_track != "")
		{
			ReanimAnimator animator = _zombie.get_animator();
			StringName resolved = animator != null ? animator.resolve_track_name(_neck_track) : "";
			if (resolved != "")
			{
				muzzle_origin = animator.get_track_global_position(resolved);
			}
		}
		Vector2 from = muzzle_origin + new Vector2(-9.0f, 6.0f);
		// 僵尸没列，影子按自己这一行的行顶算（原版 `GridToPixelY(gridX, row) + 67`）
		BattleMap map = _zombie.find_battle_map();
		float shadow = float.NaN;
		if (map != null && _zombie.get_lane() >= 0)
		{
			shadow = map.grid_to_pixel(0, _zombie.get_lane()).Y + Bullet.SHADOW_GROUND_OFFSET;
		}
		Bullet bullet = BulletRegistry.spawn(ModLoader.Instance.registries, ZOMBIE_PEA_BULLET,
			parent.GetGlobalTransform().AffineInverse() * from, Entity.Faction.ZOMBIE,
			_zombie.get_host_node() as Entity, 0,
			null, shadow);
		if (bullet == null)
		{
			Log.Warn("植物僵尸：僵尸豌豆建不出来");
			return;
		}
		bullet.set_cell(_zombie.get_lane());
		parent.AddChild(bullet);
	}

	#endregion

	#region 辣椒

	public void _advance_jalapeno()
	{
		if (vs_mode)
		{
			_advance_jalapeno_vs();
			return;
		}
		if (_phase_ticks > 0)
		{
			_phase_ticks -= 1;
		}
		if (_phase_ticks <= 100 && _pose != null)
		{
			// 原版 `mShakeOffsetX/Y = RandRangeFloat(-1, 1)`：头开始抖
			_pose.Position = _pose_base + new Vector2((float)GD.RandRange(-1.0, 1.0),
				(float)GD.RandRange(-1.0, 1.0));
			if (_phase_ticks == 100)
			{
				_head.play("Jalapeno_explode", false, 35.0f / REANIM_FPS);
				_play(REVERSE_EXPLOSION_SOUND);
			}
		}
		if (_phase_ticks == 0)
		{
			_explode_jalapeno();
		}
	}

	/// <summary>
	/// 对战口径的辣椒头（原作 `UpdateZombieJalapenoHead()` 的 `IsVSMode()` 分支）：
	///   · `PHASE_ZOMBIE_NORMAL` → 抽 `275 + Rand(175)` 按走速折 tick，进 `PRE_BURN`；
	///   · `PRE_BURN`：倒计时归零**且**前方有可烧的植物（`FindJalapenoHeadTarget()`：
	///     本行、`mX >= 植物X + 40`、站在地上、不是地刺）才点火；另外正在啃时，只要啃的植物
	///     不是「无敌 / 催眠菇 / 大蒜 / 阳光豆」也立刻点火（原版读到能啃的有效目标就炸）；
	///   · 点火后 `mPhaseCounter = 100`，播 `anim_explode`、`FOLEY_REVERSE_EXPLOSION`，
	///     100 tick 后 `DoSpecial()` 烧整行。
	///
	/// 工程没有「僵尸被魅惑后去啃僵尸」那条支路（`FindZombieTarget()`），所以魅惑分支只在
	/// 目标确实是僵尸时才点火——这里保留判定口径但不额外造啃僵尸的行为。
	/// </summary>
	public void _advance_jalapeno_vs()
	{
		if (_jalapeno_burning)
		{
			if (_phase_ticks > 0)
			{
				_phase_ticks -= 1;
			}
			if (_phase_ticks == 0)
			{
				_explode_jalapeno();
			}
			return;
		}
		if (_phase_ticks > 0)
		{
			_phase_ticks -= 1;
		}
		bool burn = false;
		if (_zombie.is_mind_controlled())
		{
			// 原版：魅惑辣椒啃到僵尸才炸；本作不实现「啃僵尸」，于是这条恒不成立
			burn = false;
		}
		else
		{
			burn = _phase_ticks <= 0 && _find_jalapeno_target();
			if (!burn && _zombie.is_eating() && _zombie.get_eat_target() is Plant plant
				&& !_is_ignored_eat_target(plant))
			{
				burn = true;
			}
		}
		if (!burn)
		{
			return;
		}
		_jalapeno_burning = true;
		_phase_ticks = JALAPENO_BURN_TICKS;
		if (_head != null)
		{
			_head.play("Jalapeno_explode", false, 35.0f / REANIM_FPS);
		}
		_play(REVERSE_EXPLOSION_SOUND);
	}

	/// <summary>
	/// 原版 `FindJalapenoHeadTarget()`：本行、在僵尸左边至少 40 px、站在地上、不是地刺
	/// （地刺贴地不挡路；花盆 / 莲叶这类「驮着别的植物」的也不算）
	/// </summary>
	public bool _find_jalapeno_target()
	{
		Node parent = _zombie.get_effect_layer();
		if (parent == null)
		{
			return false;
		}
		float zombie_x = _zombie.get_host_node().GlobalPosition.X;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive() || plant.lane != _zombie.get_lane())
			{
				continue;
			}
			if (plant.is_spiky() || plant.is_carrier())
			{
				continue;
			}
			if (zombie_x >= plant.GlobalPosition.X + JALAPENO_TARGET_AHEAD)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 原版点火判定里「啃了也不炸」的目标：无敌 / 催眠菇 / 大蒜 / 阳光豆（清醒时）。
	/// 本作没有无敌植物与阳光豆，催眠菇 / 大蒜照原版排除。
	/// </summary>
	public bool _is_ignored_eat_target(Plant plant)
	{
		if (plant == null)
		{
			return true;
		}
		if (plant.is_asleep())
		{
			return false;
		}
		return plant.is_garlic() || (plant.definition != null && plant.definition.id == "pvz:hypno_shroom");
	}

	public void _explode_jalapeno()
	{
		_finished = true;
		_play(JALAPENO_IGNITE_SOUND);
		_play(JUICY_SOUND);
		// 原版魅惑辣椒走 `BurnRow(mRow)`（烧僵尸），非魅惑才烧植物
		if (_zombie.is_mind_controlled())
		{
			_burn_row_zombies();
		}
		else
		{
			_burn_row_plants();
		}
		_spawn_fwoosh();
		_shake_camera(JALAPENO_SHAKE);
		// 原版 `DieNoLoot()`：僵尸当场不见（不留尸体、不掉战利品）
		_zombie.die(DeathMethods.VANISH);
	}

	/// <summary>
	/// 原版 `Zombie::BurnRow(mRow)`（魅惑辣椒）：整行僵尸全部 `ApplyBurn()`
	/// </summary>
	public void _burn_row_zombies()
	{
		Node parent = _zombie.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is Zombie other && other.is_alive() && other.lane == _zombie.get_lane())
			{
				other.apply_burn(_zombie.get_host_node());
			}
		}
		BattleMap map = _zombie.find_battle_map();
		if (map != null)
		{
			map.melt_ice_row(_zombie.get_lane());
		}
	}

	/// <summary>
	/// 原版 `UpdateZombieJalapenoHead()`：把本行所有「站在地上」的植物烧死
	/// </summary>
	public void _burn_row_plants()
	{
		Node parent = _zombie.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive() || plant.lane != _zombie.get_lane())
			{
				continue;
			}
			// 原版 `ApplyBurn()` 直接把这株植物判死，不按血量扣
			plant.take_damage(DamageKeys.create(Mathf.Max(plant.health.current, 1), _zombie.get_host_node(), 0,
				DamageKeys.TYPE_FIRE));
		}
		BattleMap map = _zombie.find_battle_map();
		if (map != null)
		{
			map.melt_ice_row(_zombie.get_lane());
		}
	}

	/// <summary>
	/// 整行 12 团火（与火爆辣椒同一套 `DoFwoosh` 表现）
	/// </summary>
	public void _spawn_fwoosh()
	{
		var parent = _zombie.get_effect_layer() as Node;
		if (parent == null)
		{
			return;
		}
		float row_y = _zombie.get_host_node().Position.Y;
		BattleMap map = _zombie.find_battle_map();
		if (map != null)
		{
			row_y = map.grid_to_pixel(0, _zombie.get_lane()).Y;
		}
		// `row_y` 是地图坐标；战场层可能是 Control，折到父节点本地坐标再摆
		var to_parent = Transform2D.Identity;
		var parent_canvas = parent as CanvasItem;
		var map_canvas = map as CanvasItem;
		if (parent_canvas != null && map_canvas != null)
		{
			to_parent = parent_canvas.GetGlobalTransform().AffineInverse()
				* map_canvas.GetGlobalTransform();
		}
		for (int index = 0; index < FWOOSH_COUNT; index++)
		{
			var at = new Vector2(FWOOSH_X_OFFSET + FWOOSH_SPAN * index / (float)(FWOOSH_COUNT - 1),
				row_y + FWOOSH_Y_OFFSET);
			OneShotEffect.spawn_fire(parent, to_parent * at, _zombie.get_host_node().ZIndex + 1,
				FWOOSH_SWITCH_SECONDS, FWOOSH_TOTAL_SECONDS);
		}
	}

	#endregion

	#region 窝瓜

	/// <summary>
	/// 只在「正在啃植物」时起跳（原版 `mHasHead &amp;&amp; mIsEating &amp;&amp; PHASE_SQUASH_PRE_LAUNCH`）
	/// </summary>
	public void _try_launch_squash()
	{
		if (!_zombie.has_head() || !_zombie.is_eating())
		{
			return;
		}
		// 对战：本体半血及以下才碾压（原作 `UpdateZombieSquashHead()` 的
		// `!mApp->IsVSMode() || mBodyHealth <= mBodyMaxHealth / 2`）
		if (!squash_allowed())
		{
			return;
		}
		if (_zombie.get_eat_target() is not Plant target)
		{
			return;
		}
		_squash_col = target.col;
		_zombie.stop_eating();
		_zombie.enter_plant_head_stun();
		_head.play("Squash_jumpup", false, 24.0f / REANIM_FPS);
		// 原版 `AttachmentDetach()`：头从 body 上摘下来，自己飞
		_detach_head();
		_phase = Phase.SQUASH_RISING;
		_phase_ticks = SQUASH_RISE_TICKS;
		_squash_from = _attach.Position;
		_squash_to = _squash_from;
		BattleMap map = _zombie.find_battle_map();
		if (map != null && _squash_col >= 0)
		{
			Vector2 cell = map.grid_to_pixel(_squash_col, _zombie.get_lane());
			_squash_to = new Vector2(cell.X + 70.0f, _squash_to.Y);
		}
	}

	/// <summary>
	/// 把挂件从僵尸 reanim 上摘下来，改挂到战场层（原版头变成独立 reanim）
	/// </summary>
	public void _detach_head()
	{
		var zombie_animator = _zombie.get_animator() as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.detach_from_track(_attach);
		}
		// 战场层是 Node（可能为 Control），只要求能挂子节点；坐标靠 global_transform 保持
		Node lawn = _zombie.get_effect_layer();
		if (lawn == null || _attach.GetParent() == null)
		{
			return;
		}
		Transform2D world = _attach.GlobalTransform;
		_attach.GetParent().RemoveChild(_attach);
		lawn.AddChild(_attach);
		_attach.GlobalTransform = world;
		_attach.ZIndex = _zombie.get_host_node().ZIndex + 1;
	}

	public void _advance_squash()
	{
		switch (_phase)
		{
			case Phase.SQUASH_RISING:
			{
				_phase_ticks -= 1;
				float t = 1.0f - (float)_phase_ticks / (float)SQUASH_RISE_TICKS;
				float e = t * t * (3.0f - 2.0f * t);
				_attach.Position = _squash_from.Lerp(_squash_to, e)
					+ new Vector2(0.0f, -SQUASH_LIFT * e);
				if (_phase_ticks == 0)
				{
					_head.play("Squash_jumpdown", false, 60.0f / REANIM_FPS);
					_phase = Phase.SQUASH_FALLING;
					_phase_ticks = SQUASH_FALL_TICKS;
				}
				break;
			}
			case Phase.SQUASH_FALLING:
			{
				_phase_ticks -= 1;
				float t = 1.0f - (float)_phase_ticks / (float)SQUASH_FALL_TICKS;
				_attach.Position = new Vector2(_squash_to.X,
					_squash_from.Y - SQUASH_LIFT + SQUASH_DROP * t);
				if (_phase_ticks == 2)
				{
					// 对战口径多打一条「砸僵尸」：原版 VS / 魅惑下 `mPhaseCounter == 2` 先按
					// `(落点 + 头中心 - 22.5, 行底 + 4, 45, 80)` 的矩形给僵尸 1800
					if (vs_mode)
					{
						_crush_zombies_in_rect();
					}
					_squish_cell();
				}
				if (_phase_ticks == 0)
				{
					_phase = Phase.SQUASH_DONE;
					_phase_ticks = SQUASH_DONE_TICKS;
					_shake_camera(SQUASH_SHAKE);
					_play(THUMP_SOUND);
				}
				break;
			}
			case Phase.SQUASH_DONE:
				_phase_ticks -= 1;
				if (_phase_ticks == 0)
				{
					_finished = true;
					_free_head();
					// 原版 `TakeDamage(1800, 9U)`：9 = 绕过护盾 + 不闪白，就是 `take_body_damage()` 的口径，
					// 走伤害管线才会按「血量归零 = 掉头」喷头（直接 die() 会让头焊在尸体上）
					_zombie.take_body_damage(SQUASH_DAMAGE);
				}
				break;
		}
	}

	/// <summary>
	/// 对战口径：砸落时把矩形内的僵尸一起砸了（原作 `Rect(aDestX + aHeadCenterOffsetX - 22.5,
	/// mPosY + 4, 45, 80)`，`TakeDamage(1800, 18U)`）。
	///
	/// 矩形按「头顶挂件的当前位置」在父节点坐标系里摊开（宽 45、高 80，以头为中心上下各 40）——
	/// 原版锚的是行底 `mPosY + 4`，这里用头的实际落点更贴近工程里挂件的摆法。
	/// </summary>
	public void _crush_zombies_in_rect()
	{
		Node parent = _zombie.get_effect_layer();
		if (parent == null || _attach == null || !GodotObject.IsInstanceValid(_attach))
		{
			return;
		}
		Vector2 head = _pose.GetGlobalTransform() * _head_centre;
		var rect = new Rect2(new Vector2(head.X - SQUASH_CRUSH_WIDTH / 2.0f, head.Y - SQUASH_CRUSH_HEIGHT / 2.0f),
			new Vector2(SQUASH_CRUSH_WIDTH, SQUASH_CRUSH_HEIGHT));
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Zombie other || ReferenceEquals(other.get_host_node(), _zombie.get_host_node()) || !other.is_alive())
			{
				continue;
			}
			if (other.lane != _zombie.get_lane())
			{
				continue;
			}
			if (!rect.Intersects(other.get_zombie_rect()))
			{
				continue;
			}
			other.take_damage(DamageKeys.create(SQUASH_DAMAGE, _zombie.get_host_node(), 0, DamageKeys.TYPE_SQUISH));
		}
	}

	/// <summary>
	/// 原版 `SquishAllInSquare()`：砸那一格上的植物（含叠在花盆 / 莲叶上的）
	/// </summary>
	public void _squish_cell()
	{
		Node parent = _zombie.get_effect_layer();
		if (parent == null || _squash_col < 0)
		{
			return;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane == _zombie.get_lane() && plant.col == _squash_col)
			{
				// 原版 `Plant::Squish()` 不看血量：走 `TYPE_SQUISH` 才会压扁而不是扣血。
				// 数量取原版 `SquishAllInSquare` 的 1800 —— `take_damage()` 会先掐掉 <= 0 的伤害
				plant.take_damage(DamageKeys.create(SQUASH_DAMAGE, _zombie.get_host_node(), 0,
					DamageKeys.TYPE_SQUISH));
			}
		}
	}

	#endregion

	#region 坚果裂纹

	/// <summary>
	/// 原版 `GetHelmDamageIndex()`：&lt; 1/3 → 2、&lt; 2/3 → 1；只有坚果 / 高坚果有
	/// </summary>
	public void _update_nut_cracks()
	{
		if (_zombie.get_helmet_max_health() <= 0)
		{
			return;
		}
		int index = 0;
		if ((float)_zombie.get_helmet_health() < (float)_zombie.get_helmet_max_health() / 3.0f)
		{
			index = 2;
		}
		else if ((float)_zombie.get_helmet_health() < (float)_zombie.get_helmet_max_health() * 2.0f / 3.0f)
		{
			index = 1;
		}
		if (index == _cracked_index)
		{
			return;
		}
		_cracked_index = index;
		_nut_sprite.Texture = AssetRegistry.get_texture(_crack_path(index));
	}

	public string _crack_path(int index)
	{
		string prefix = _kind == "wallnut" ? "Wallnut" : "Tallnut";
		return $"res://pak/reanim/{prefix}_cracked{Mathf.Clamp(index, 1, 2)}.png";
	}

	#endregion

	#region 收场

	/// <summary>
	/// 头被打掉（僵尸本体掉头）：照原版 `Zombie::DropHead()` 的 zombotany 分支处理
	///
	/// `Zombie.cpp:3895-3902`：`IsZombotany() && mSpecialHeadReanimID != NULL` 时，
	/// 对植物头那颗 reanim 调 `ReanimationDie()` 然后直接 return —— 也就是
	/// **植物头瞬间消失**（`Reanimator.cpp:1120` 的 `ReanimationDie` 只把 reanim 标记死亡、
	/// 连同它的 attachment 一起不再绘制，没有死亡动画），并且**不生成飞头粒子**
	/// （宿主 `Zombie._drop_head()` 的 zombotany 分支已 `return` 跳过 `ZombieParticles.drop_head()`）。
	///
	/// 后续行为也跟着停：原版每个 `UpdateZombie*Head()` 开头都有 `if (!mHasHead) return;`
	/// （豌豆 `Zombie.cpp:2581-2582`），头没了就不再射击 / 引爆，本作由 `_finished` 挡住 `_Process`。
	/// 窝瓜已经跳到空中的那颗头也一并不见 —— 原版 die 的就是同一个 `mSpecialHeadReanimID`。
	/// </summary>
	public void on_head_lost()
	{
		_finished = true;
		_free_head();
	}

	/// <summary>
	/// 头盔（坚果壳）被打碎：摘掉植物头，连裂纹贴图一起消失
	/// </summary>
	public void break_head()
	{
		_finished = true;
		_free_head();
	}

	/// <summary>
	/// 掉落清理（僵尸死亡 / 收场时由宿主调）
	/// </summary>
	public void release()
	{
		_finished = true;
		_free_head();
	}

	public void _free_head()
	{
		if (_attach == null || !GodotObject.IsInstanceValid(_attach))
		{
			return;
		}
		if (_zombie != null && _is_valid(_zombie))
		{
			var zombie_animator = _zombie.get_animator() as ZombieAnimator;
			if (zombie_animator != null)
			{
				zombie_animator.detach_from_track(_attach);
			}
		}
		_attach.QueueFree();
		_attach = null;
	}

	#endregion

	/// <summary>宿主节点还在树上且没被释放（接口拿不到 `GodotObject.IsInstanceValid`，走节点判）</summary>
	private static bool _is_valid(IZombieZombotanyHost host)
	{
		return host != null && GodotObject.IsInstanceValid(host.get_host_node());
	}

	public void _play(string path)
	{
		if (_zombie == null || !_zombie.get_host_node().IsInsideTree())
		{
			return;
		}
		var stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}

	public void _shake_camera(Vector2 amount)
	{
		if (_zombie == null || !_zombie.get_host_node().IsInsideTree())
		{
			return;
		}
		if (_zombie.get_host_node().GetViewport().GetCamera2D() is BattleCamera camera)
		{
			camera.shake(amount);
		}
	}
}
