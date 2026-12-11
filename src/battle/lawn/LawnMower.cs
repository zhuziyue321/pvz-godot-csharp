using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一行的小推车（原版 `Lawn/LawnMower.cpp`）。
///
/// 三条状态：从屏幕外滚进来 → 待命 → 被僵尸触发后向右冲，碾掉这一行碰到的僵尸。
/// 每一行有一辆，用掉之后这一行再进僵尸就判负（原版 `ZombiesWon()` 口径），
/// 判负仍由 `BattleManager` 统一做，本类只在被触发时把「这行已经用掉了」告诉它。
///
/// 触发口径照原版 `LawnMower::Update()`：待命时也每帧扫 `GetLawnMowerAttackRect()`
/// （`Rect(mPosX, mPosY, 50, 80)`）与僵尸框重叠，**没有**「僵尸进屋就补碾一只」的兜底 ——
/// 原版走到 `BOARD_EDGE` 就是 `ZombiesWon()`，留下推车也救不回来。
/// 被碾的僵尸走 `Zombie.mow_down()`（本体 transform 近似原版 `LawnMoweredZombie`），
/// 不再是瞬间 `die()`；差异记在 `docs/模块/关卡1-1.md`。
///
/// 对齐原版的四处细节：
///   · 影子（`Draw()` 的 `IMAGE_PLANTSHADOW`，草地车偏移 `(-7, 47)`、缩放 1.0）；
///   · 入场：起点 `-80`、250 ms、曲线 `CURVE_EASE_IN_OUT`（= `S(S(t))`），见 `CutScene::AnimateBoard()`；
///   · chomp 减速：待命时碾到第一只是 25 tick、冲刺中再碾到是 50 tick（`MowZombie()`）；
///   · 泳池行有两条分支：没买泳池清洁车时是草坪车冲上水面（`mPosX &gt; 50`）溅水自毁；
///     买过之后换成 `PoolCleaner`（`mMowerType == LAWNMOWER_POOL`），会沉进水里、吸走僵尸、
///     从池子另一头爬上岸，永不溺水（见 `_update_pool_height()` / `mow_zombie()`）；
///   · 屋顶关换成 `RoofCleaner`（`mMowerType == LAWNMOWER_ROOF`）：本作没买屋顶清洁车时
///     屋顶根本不摆车（`Board::InitLawnMowers()` 开局就 return），所以这一支只在已购买时出现。
///     它只改画法（落点 / 影子 / 播放倍率），碾僵尸、速度、chomp 减速与草坪车完全一致。
///
/// 移植自 `src/battle/lawn/lawn_mower.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
///
/// **有意偏离移植源**：这里继承 `Entity`（战斗实体基类）而不是裸 `Node2D` —— 层级 / 身份 /
/// 影子 / 动画装配 / `id` 都复用基类那套（原版小推车本身也是 `GameObject`）。
/// 不进 `get_zombies()` 之类的地图循环，也不会被子弹 / 僵尸主动找上，只享受基础设施。
/// </summary>
public partial class LawnMower : Entity
{
	/// <summary>
	/// 触发（传入行号；宿主据此标记该行推车已用）
	/// </summary>
	[Signal]
	public delegate void triggeredEventHandler(int lane);

	/// <summary>
	/// 冲出棋盘（这一行彻底没有推车了）
	/// </summary>
	[Signal]
	public delegate void finishedEventHandler(int lane);

	public enum State
	{
		ROLLING_IN,
		READY,
		TRIGGERED,
		SQUISHED,
		DONE,
	}

	/// <summary>
	/// 车的种类（原版 `LawnMowerType`）：草坪车 / 泳池清洁车 / 屋顶清洁车
	/// </summary>
	public enum Kind
	{
		LAWN,
		POOL,
		ROOF,
	}

	/// <summary>
	/// 清洁车的四种高度（原版 `MowerHeight`）：陆地 / 下沉中 / 水里 / 上浮中
	/// </summary>
	public enum PoolHeight
	{
		LAND,
		DOWN,
		IN_POOL,
		UP,
	}

	/// <summary>
	/// 待命 x（原版滚进来到 `mPosX = -21`，reanim 原点再按贴图偏移画）
	/// </summary>
	public const float STAND_X = -21.0f;

	/// <summary>
	/// 出生点兜底（原版 `LawnMowerInitialize()` 的 `mPosX = -160`，车还不可见；拿不到地图时用）
	/// </summary>
	public const float OFFSCREEN_X = -160.0f;

	/// <summary>
	/// 起点离可见区左沿再让出的余量（车体宽度 + 一点空白），保证整辆车都在视野外
	/// </summary>
	public const float OFFSCREEN_MARGIN = 120.0f;

	/// <summary>
	/// 入场起点：原版开局走 `CutScene::AnimateBoard()` 的 `-80` → `-21`，
	/// 不是 `LawnMower::Update()` 里补车那条 `-160` → `-21` 的 100 tick 分支
	/// （本作没有商店补车，只照开局这条）
	/// </summary>
	public const float ROLL_IN_START_X = -80.0f;

	/// <summary>
	/// 入场时长（原版 `TimeLawnMowerDuration = 250` ms）
	/// </summary>
	public const float ROLL_IN_SECONDS = 0.25f;

	/// <summary>
	/// 入场均速（原版 `-80` → `-21` 用 0.25 秒 = 236 px/s）；
	/// 起点被视口推远时按它把时长拉长，画面上的速度与原版一致
	/// </summary>
	public const float ROLL_IN_SPEED = ((STAND_X - ROLL_IN_START_X) / ROLL_IN_SECONDS);

	/// <summary>
	/// 冲刺速度（原版 `aSpeed = 3.33` / tick = 333 px/s）
	/// </summary>
	public const float MOW_SPEED = 333.0f;

	/// <summary>
	/// 碾到僵尸后的减速下限（原版 chomp 曲线末端 `1.0` / tick = 100 px/s）
	/// </summary>
	public const float CHOPPED_SPEED = 100.0f;

	/// <summary>
	/// 待命中碾到第一只僵尸的减速时长（原版 `MowZombie()`：READY 时 `StartMower()` + 25 tick）
	///
	/// 注意 chomp 曲线的窗口恒为 50 tick，这里的 25 只是「从窗口中点起算」，
	/// 所以待命碾到第一只那一刻就已经是最慢（见 `_chomp_speed()`）。
	/// </summary>
	public const float CHOMP_ON_START_SECONDS = 0.25f;

	/// <summary>
	/// 冲刺中再碾到僵尸的减速时长（原版 `MowZombie()`：TRIGGERED 时写 50 tick）
	/// </summary>
	public const float CHOMP_ON_TRIGGERED_SECONDS = 0.5f;

	/// <summary>
	/// 碾到僵尸时的碎裂音（原版 `MowZombie()` 的 `FOLEY_SPLAT`：三份录音随机挑一条）
	/// </summary>
	public static readonly GodotArray SPLAT_SOUNDS = new GodotArray
	{
		(Variant)"res://pak/sounds/splat.ogg",
		(Variant)"res://pak/sounds/splat2.ogg",
		(Variant)"res://pak/sounds/splat3.ogg",
	};

	/// <summary>
	/// 车头攻击框（原版 `GetLawnMowerAttackRect()`）
	/// </summary>
	public static readonly Vector2 ATTACK_SIZE = new Vector2(50.0f, 80.0f);

	/// <summary>
	/// 气球僵尸要求的最小重叠（原版 `aOverlap > (type == ZOMBIE_BALLOON ? 20 : 0)`）
	/// </summary>
	public const float BALLOON_MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 影子贴图左上角相对车原点的偏移（原版 `Draw()`：`mPosX - 7` / `mPosY + 47`，草地车）
	/// </summary>
	public static readonly Vector2 SHADOW_OFFSET = new Vector2(-7.0f, 47.0f);

	/// <summary>
	/// 冲出棋盘的 x：照原版 `WIDE_BOARD_WIDTH - WIDESCREEN_OFFSETX = 800 - (-240) = 1040`。
	///
	/// 本作的棋盘层只有 800 宽、16:9 视口右沿在板坐标 ≈933，车跑到 940 就已经出画，
	/// 所以这里取原版的 1040 不会多看见任何东西，只是把「车在右沿外继续走」的时长对齐
	/// （940 → 1040 差 100px ≈ 0.3 秒，这 0.3 秒里车仍能碾到右沿外的僵尸）。
	/// </summary>
	public const float EXIT_X = 1040.0f;

	/// <summary>
	/// R2GA 烘焙的 reanim 场景（`pak/reanim/LawnMower.reanim` → `-om auto`）
	/// </summary>
	public const string ANIM_SCENE = "res://assets/reanim/mowers/lawn_mower/LawnMower.scn";

	/// <summary>
	/// 正常车动作（原版 `SetFramesForLayer("anim_normal")`）
	/// </summary>
	public static readonly StringName ANIM_NORMAL = "LawnMower_normal";

	/// <summary>
	/// 泳池清洁车（`pak/reanim/PoolCleaner.reanim` → `-om auto`）
	/// </summary>
	public const string POOL_ANIM_SCENE = "res://assets/reanim/mowers/pool_cleaner/PoolCleaner.scn";

	public static readonly StringName POOL_ANIM_LAND = "PoolCleaner_land";

	public static readonly StringName POOL_ANIM_WATER = "PoolCleaner_water";

	public static readonly StringName POOL_ANIM_SUCK = "PoolCleaner_suck";

	public static readonly StringName POOL_ANIM_LANDSUCK = "PoolCleaner_landsuck";

	/// <summary>
	/// 清洁车 reanim 缩放：原版 `LawnMowerInitialize()` 对它 `OverrideScale(0.8, 0.8)`
	/// </summary>
	public const float POOL_ANIM_SCALE = 0.8f;

	/// <summary>
	/// 清洁车触发后的 reanim 倍率：原版 `StartMower()` 写 `mAnimRate = 35`（reanim 12 fps）
	/// </summary>
	public const float POOL_ANIM_SPEED = (35.0f / 12.0f);

	/// <summary>
	/// 清洁车待命 / 滚入时的 reanim 落点。
	///
	/// 原版待命这一档**不走 `Draw()` 里的 reanim 分支**，而是 `ReanimatorCache::DrawCachedMower()`：
	/// 缓存图 90x100，里面按 0.8 把 `anim_land` 摆在 `(10, 25)`；外面 `Draw()` 已把画布平移到
	/// `(mPosX + 6, mPosY - 33)`，又把整图摆到 `(-20, 19)` —— 合起来 reanim 原点落在
	/// `(mPosX - 4, mPosY + 11)`，正好和 `MOWER_TRIGGERED` 那一支的 `(6 - 10, 18 - 7)` 重合
	/// （缓存帧就是照触发帧的落点烘的，起车那一下不跳）。
	///
	/// 别按 reanim 分支的 `-33` 推成 `(6, -15)`：那样待命位整体高 26 px（车漂在水面之上、
	/// 起车时又往下掉一截），泳池关一眼就能看出来。
	/// </summary>
	public static readonly Vector2 POOL_READY_OFFSET = new Vector2(-4.0f, 11.0f);

	/// <summary>
	/// 清洁车触发后的 reanim 落点：原版 `Draw()` 在 `(6,18)` 上再 `(-10,-7)`
	/// </summary>
	public static readonly Vector2 POOL_TRIGGERED_OFFSET = new Vector2(-4.0f, 11.0f);

	/// <summary>
	/// 清洁车在水里的影子偏移（原版 `Draw()` 对 POOL 再 `(-17,-8)`）
	/// </summary>
	public static readonly Vector2 POOL_SHADOW_OFFSET = new Vector2(-24.0f, 39.0f);

	/// <summary>
	/// 泳池清洁车速度：原版 `Update()` 对 `LAWNMOWER_POOL` 用 `aSpeed = 2.5`（250 px/s）
	/// </summary>
	public const float POOL_SPEED = 250.0f;

	/// <summary>
	/// 被僵王火球压扁后的残留时长（原版 `SquishMower()` 写 `mSquishedCounter = 500`）
	/// </summary>
	public const float SQUISH_SECONDS = 5.0f;

	/// <summary>
	/// 压扁后的车体变换（原版 `OverrideScale(0.85, 0.22)` + `SetPosition(-11, 65)`）
	/// </summary>
	public static readonly Vector2 SQUISH_SCALE = new Vector2(0.85f, 0.22f);

	public static readonly Vector2 SQUISH_OFFSET = new Vector2(-11.0f, 65.0f);

	/// <summary>
	/// 压扁音（原版 `FOLEY_SQUISH`；pak 里没有同名文件，用碾压的 splat 代替）
	/// </summary>
	public const string SQUISH_SOUND = "res://pak/sounds/splat.ogg";

	/// <summary>
	/// 屋顶清洁车（`pak/reanim/RoofCleaner.reanim` → `-om auto`）。这份 reanim 没有命名动作，
	/// 只有一条 9 帧的整轴循环，R2GA 把它装进 `AnimLib` 的 `ALL_ANIMS`。
	/// </summary>
	public const string ROOF_ANIM_SCENE = "res://assets/reanim/mowers/roof_cleaner/RoofCleaner.scn";

	public static readonly StringName ROOF_ANIM_ALL = "ALL_ANIMS";

	/// <summary>
	/// 触发后的 reanim 倍率：原版 `StartMower()` 对非泳池车一律写 `mAnimRate = 70`（reanim 12 fps）
	/// </summary>
	public const float ROOF_ANIM_SPEED = (70.0f / 12.0f);

	/// <summary>
	/// 待命 / 滚入时的 reanim 落点：原版这一档画的是 `ReanimatorCache::DrawCachedMower()` 的预烘焙帧
	/// （`MakeCachedMowerFrame(LAWNMOWER_ROOF)`：90x100 图，`anim_land` 摆 `(10, 0)`、缩放 0.85），
	/// 外面 `Draw()` 先把画布平移到 `(mPosX + 6, mPosY - 40)`，再把整图摆到 `(-20, 19)`
	/// → reanim 原点落在 `(mPosX - 4, mPosY - 21)`。
	/// 触发后改 `(-10, -4)`（`mTransX -= 10` / `mTransY -= 4`）+ reanim 自身 `(0, 18)` = `(-4, 14)`，
	/// 起车那一下原版就是往下掉 35 px（缓存帧把车画在屋脊上，触发后落到屋面）。
	/// </summary>
	public static readonly Vector2 ROOF_READY_OFFSET = new Vector2(-4.0f, -21.0f);

	public static readonly Vector2 ROOF_TRIGGERED_OFFSET = new Vector2(-4.0f, 14.0f);

	/// <summary>
	/// 屋顶车的影子偏移（原版 `Draw()` 对 ROOF 再 `(-9, -36)`、`aScaleY = 1.2`；
	/// 触发后 `aShadowY += 36` 落回地面那一档）
	/// </summary>
	public static readonly Vector2 ROOF_SHADOW_OFFSET = new Vector2(-16.0f, 11.0f);

	public static readonly Vector2 ROOF_SHADOW_TRIGGERED_OFFSET = new Vector2(-16.0f, 47.0f);

	public const float ROOF_SHADOW_SCALE_Y = 1.2f;

	/// <summary>
	/// 下水 / 上岸的垂直速度：原版 `mAltitude ±= 2` / tick（120 px/s）
	/// </summary>
	public const float POOL_SINK_SPEED = 120.0f;

	/// <summary>
	/// 水里下沉深度（原版 `mAltitude &lt;= -28` 切 `MOWER_HEIGHT_IN_POOL`）
	/// </summary>
	public const float POOL_SINK_DEPTH = 28.0f;

	/// <summary>
	/// 水面在棋盘坐标里的左右沿（原版 `UpdatePool()` 写死的 `mPosX &gt; 26 &amp;&amp; mPosX &lt; 660`）
	/// </summary>
	public const float POOL_RANGE_MIN = 26.0f;

	public const float POOL_RANGE_MAX = 660.0f;

	/// <summary>
	/// 草皮车冲进水里自毁的那朵水花（原版 `AddReanimation(mPosX, mPosY + 25, mRenderOrder + 1,
	/// REANIM_SPLASH)` + `OverrideScale(1.2, 0.8)`）
	/// </summary>
	public static readonly Vector2 POOL_SPLASH_OFFSET = new Vector2(0.0f, 25.0f);

	public static readonly Vector2 POOL_SPLASH_SCALE = new Vector2(1.2f, 0.8f);

	public const string POOL_SPLASH_SOUND = "res://pak/sounds/zombiesplash.ogg";

	/// <summary>
	/// 清洁车下水 / 上岸那朵水花的水滴落点（原版 `AddTodParticle(mPosX + 50, mPosY + 42, ...)`，
	/// 水环在 `mPosY + 25`，所以相对水环原点是 `(50, 17)`）
	/// </summary>
	public static readonly Vector2 POOL_SPLASH_DROPS_OFFSET = new Vector2(50.0f, 17.0f);

	/// <summary>
	/// 草皮车溺水上岸那一朵的水滴落点（原版 `AddTodParticle(mPosX + 50, mPosY + 67, ...)`，
	/// 水环在 `mPosY + 25` → 相对 `(50, 42)`）
	/// </summary>
	public static readonly Vector2 POOL_DROWN_DROPS_OFFSET = new Vector2(50.0f, 42.0f);

	/// <summary>
	/// 清洁车从水里爬上岸那一下的 foley（原版 `FOLEY_PLANT_WATER`）
	/// </summary>
	public const string POOL_EXIT_SOUND = "res://pak/sounds/plant_water.ogg";

	/// <summary>
	/// 下沉 / 上浮时的裁剪框（原版 `Draw()` 对 POOL 的
	/// `SetClipRect(-50, -50, 150, 132 + mAltitude)`，坐标是车的局部空间）；
	/// 水面以下那截靠它切掉，`anim_water` 自己的轨道会把车画进水里
	/// </summary>
	public static readonly Vector2 POOL_CLIP_POSITION = new Vector2(-50.0f, -50.0f);

	public static readonly Vector2 POOL_CLIP_SIZE = new Vector2(150.0f, 182.0f);

	/// <summary>
	/// 裁剪容器在车局部空间里的原点补偿：容器摆在 `(-50, -50)`，子节点坐标要加回 `(50, 50)`
	/// </summary>
	public static readonly Vector2 POOL_CLIP_CHILD_OFFSET = new Vector2(50.0f, 50.0f);

	/// <summary>
	/// 冲刺时的落点 / 缩放：原版 `LawnMower::Draw()` 把 reanim 画在
	/// `mPosX + 6`、`mPosY`，而 reanim 自身位置是 `AddReanimation(0, 18)`，
	/// 再叠 `OverrideScale(0.85, 0.85)` —— 合成后动画根偏移 (6, 18)、缩放 0.85
	/// </summary>
	public static readonly Vector2 ANIM_OFFSET = new Vector2(6.0f, 18.0f);

	/// <summary>
	/// 待命 / 滚入时的落点：原版这一档画的是 `ReanimatorCache::DrawCachedMower()` 的预烘焙帧
	/// （`MakeCachedMowerFrame(LAWNMOWER_LAWN)`：90x100 图，`anim_normal` 摆 `(10, 0)`、缩放 0.85），
	/// 外面 `Draw()` 平移到 `(mPosX + 6, mPosY)` 后把整图摆到 `(-20, 19)`
	/// → reanim 原点落在 `(mPosX - 4, mPosY + 19)`，比冲刺那一支左 10 px、下 1 px
	/// （原版起车时就有这一下轻推，不是错位）
	/// </summary>
	public static readonly Vector2 LAWN_READY_OFFSET = new Vector2(-4.0f, 19.0f);

	public const float ANIM_SCALE = 0.85f;

	/// <summary>
	/// 触发时的播放倍率：原版 `StartMower()` 写 `mAnimRate = 70`，reanim 是 20 fps
	/// </summary>
	public const float ANIM_SPEED = 3.5f;

	/// <summary>
	/// 当前状态
	/// </summary>
	public State state = State.ROLLING_IN;

	/// <summary>
	/// 本场管理器（碾僵尸 / 通知用）
	/// </summary>
	public BattleManager manager = null;

	/// <summary>
	/// 这辆是哪种车（原版 `LawnMowerType`）
	/// </summary>
	public Kind kind = Kind.LAWN;

	/// <summary>
	/// 这辆是不是泳池清洁车（泳池行 + 买过 `STORE_ITEM_POOL_CLEANER`）
	/// </summary>
	public bool pool_cleaner = false;

	/// <summary>
	/// 这辆是不是屋顶清洁车（屋顶场景 + 买过 `STORE_ITEM_ROOF_CLEANER`）
	/// </summary>
	public bool roof_cleaner = false;

	/// <summary>
	/// 清洁车当前高度 / 离地高度（原版 `mMowerHeight` / `mAltitude`）
	/// </summary>
	private PoolHeight _pool_height = PoolHeight.LAND;

	private float _altitude = 0.0f;

	/// <summary>
	/// 下沉 / 上浮时的裁剪容器（原版 `Draw()` 的 `SetClipRect`）；只有清洁车才有
	/// </summary>
	private Control _sink_clip = null;

	/// <summary>
	/// 吸僵尸的那一口还要演多久（原版 `PLAY_ONCE_AND_HOLD` 停住后 `UpdatePool()` 换回 `anim_water`）
	/// </summary>
	private float _pool_suck_left = 0.0f;

	private float _chomp_left = 0.0f;

	/// <summary>
	/// 被压扁后还要留多久（原版 `mSquishedCounter`）
	/// </summary>
	private float _squish_left = 0.0f;

	/// <summary>
	/// 入场插值（手写而非 `Tween`：原版曲线 `S(S(t))` 在 Godot 里没有对应的 ease/trans）
	/// </summary>
	private bool _intro_running = false;

	private float _intro_delay = 0.0f;

	private float _intro_elapsed = 0.0f;

	private float _intro_seconds = ROLL_IN_SECONDS;

	private float _intro_start_x = 0.0f;

	/// 动画播放器 / 影子用的是基类 `Entity.animator` / `Entity.shadow`（不另存一份，红线 6）：
	/// 清洁车的播放器还挂在 `SinkClip` 这个裁剪容器里，见 `_build_pool_animator()`。

	public override void _Ready()
	{
		// 基类：领 `entity_id` + 按行刷 `z_index`（`_z_index_offset()` = 46，压在同排僵尸(30)与子弹(45)之上）
		base._Ready();
		// 兜底：模组直接摆 `lawn_mower.tscn` 没走 `setup()` 时也要有车样子（基类装配自己防重复）
		_ensure_entity_setup();
		Position = new Vector2(get_offscreen_x(), Position.Y);
	}

	/// <summary>
	/// 同一行内的层级偏移：原版小推车 `RENDER_LAYER_LAWN_MOWER`(306000) 在子弹(`PROJECTILE` 305000) 之上
	/// </summary>
	public override int _z_index_offset()
	{
		return RenderLayers.ROW_MOWER;
	}

	/// <summary>
	/// 装配成实体（原版 `LawnMowerInitialize()`）：身份 + 血量 + 影子 + 动画
	///
	/// 走基类 `_setup_entity()`：`id` / `display_name` 按车种给，血量只是个占位（小推车没有
	/// 「被打掉」这条玩法，僵王火球压车走 `squish_by_ball()` 自己的演出）。
	/// 装配是幂等的（基类见 `health != null` 直接返回）。
	/// </summary>
	public void _ensure_entity_setup()
	{
		if (health != null)
		{
			// 已经装过（`setup()` 与 `_ready()` 各会调一次）
			return;
		}
		var key = new StringName("pvz:lawn_mower");
		var name_text = "小推车";
		if (pool_cleaner)
		{
			key = "pvz:pool_cleaner";
			name_text = "泳池清洁车";
		}
		else if (roof_cleaner)
		{
			key = "pvz:roof_cleaner";
			name_text = "屋顶清洁车";
		}
		_setup_entity(key, name_text, 1);
	}

	/// <summary>
	/// 按车种建播放器（基类 `_setup_entity()` 会调；池车的还套在 `SinkClip` 里，返回时已有父节点）
	/// </summary>
	public override ReanimAnimator _create_animator()
	{
		if (pool_cleaner)
		{
			return _build_pool_animator();
		}
		if (roof_cleaner)
		{
			return _build_roof_animator();
		}
		return _build_animator();
	}

	/// <summary>
	/// 待命定格：原版 `mAnimRate = 0`（轮子 / 刷子不转），三种车各定格自己的首帧
	/// </summary>
	public override void _setup_animation_states()
	{
		if (animator == null)
		{
			return;
		}
		if (pool_cleaner)
		{
			animator.play_static(POOL_ANIM_LAND);
		}
		else if (roof_cleaner)
		{
			animator.play_static(ROOF_ANIM_ALL);
		}
		else
		{
			animator.play_static(ANIM_NORMAL);
		}
	}

	/// <summary>
	/// 影子：原版 `LawnMower::Draw()` 先画 `IMAGE_PLANTSHADOW` 再画车，夜里换 `IMAGE_PLANTSHADOW2`；
	/// 车体 0.85 缩放不影响影子（原版影子 `aScale` 保持 1.0，只有屋顶车 `ScaleY` 多 1.2）
	/// </summary>
	public override ShadowProfile _shadow_profile()
	{
		var profile = new ShadowProfile();
		if (pool_cleaner)
		{
			profile.offset = POOL_SHADOW_OFFSET;
		}
		else if (roof_cleaner)
		{
			profile.offset = ROOF_SHADOW_OFFSET;
			profile.scale_y_factor = ROOF_SHADOW_SCALE_Y;
		}
		else
		{
			profile.offset = SHADOW_OFFSET;
		}
		return profile;
	}

	/// <summary>
	/// 报废（原地消失，不 `queue_free`）：过关时没用掉的车逐辆折金币、压扁超时都走这里
	/// </summary>
	public void retire()
	{
		if (state == State.DONE)
		{
			return;
		}
		_finish(false);
	}

	/// <summary>
	/// 万一被当成普通实体打死（目前没有伤害源能打到它）：同样收成「报废」，
	/// 不走基类的 `_dispose()` / `queue_free()` —— `BattleManager` 还按行数着这辆车
	/// </summary>
	public override void _play_default_death()
	{
		_finish(false);
	}

	/// <summary>
	/// 入场起点 x：原版 `-160` 是按「可见区左沿 = 棋盘左沿」量的；本作 16:9 视口比棋盘宽
	/// （1066 下棋盘左沿在 133），照搬 -160 会让车屁股露在屏幕左沿。
	/// 相机归位时可见区左沿在世界 0，换算到板坐标是 `-origin.x`，再往左让出车宽才是视野外。
	/// </summary>
	public float get_offscreen_x()
	{
		float view_left = OFFSCREEN_X;
		if (manager != null && manager.get_map() != null)
		{
			view_left = -manager.get_map().get_battle_origin().X;
		}
		return Mathf.Min(OFFSCREEN_X, view_left - OFFSCREEN_MARGIN);
	}

	/// <summary>
	/// 草坪车：`LawnMower.tscn`（R2GA 烘焙），待命落点 `(-4, 19)`、冲刺换 `(6, 18)`，缩放 0.85
	/// </summary>
	public ReanimAnimator _build_animator()
	{
		var built = new ReanimAnimator();
		built.Name = "Animator";
		built.Position = LAWN_READY_OFFSET;
		built.Scale = new Vector2(ANIM_SCALE, ANIM_SCALE);
		if (!built.setup_scene(ANIM_SCENE, "LawnMower"))
		{
			built.Free();
			return null;
		}
		return built;
	}

	/// <summary>
	/// 清洁车：`PoolCleaner.reanim`，待命定格 `anim_land`，缩放 0.8；
	/// 待命落点见 `POOL_READY_OFFSET`（原版缓存帧换算下来和冲刺同一处，`mTransY -= 33` 被
	/// 缓存帧里的 `+25` / `+19` 抵掉了）
	/// </summary>
	public ReanimAnimator _build_pool_animator()
	{
		// 裁剪容器：原版 `Draw()` 对清洁车在「下沉 / 上浮」两档 `SetClipRect(-50, -50, 150, 132 + mAltitude)`，
		// 水面以下那截切掉。Godot 侧没有 Sexy 的 SetClipRect，用 `Control.clip_contents` 等价：
		// 容器对齐到 reanim 原点再往左上让 `(50, 50)`，高度 `182 + mAltitude`，就是原版那个矩形。
		_sink_clip = new Control
		{
			Name = "SinkClip",
			Position = POOL_READY_OFFSET + POOL_CLIP_POSITION,
			Size = POOL_CLIP_SIZE,
			ClipContents = false,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		AddChild(_sink_clip);
		var built = new ReanimAnimator();
		built.Name = "Animator";
		// 容器原点比 reanim 原点多让了 (50, 50)，子节点补回来才落在原版的局部原点上
		built.Position = POOL_CLIP_CHILD_OFFSET;
		built.Scale = new Vector2(POOL_ANIM_SCALE, POOL_ANIM_SCALE);
		if (!built.setup_scene(POOL_ANIM_SCENE, "PoolCleaner"))
		{
			built.Free();
			_sink_clip.QueueFree();
			_sink_clip = null;
			return null;
		}
		// 已经有父节点：基类 `_setup_entity()` 不会再把它挂到车身上
		_sink_clip.AddChild(built);
		_place_pool_anim(POOL_READY_OFFSET);
		return built;
	}

	/// <summary>
	/// 屋顶清洁车：`RoofCleaner.reanim` 没有命名动作（整轴 9 帧一条循环），待命定格首帧；
	/// 缩放仍是草坪车的 0.85（原版只在 POOL 分支 `OverrideScale(0.8)`），落点比草坪车再抬 40 px
	/// </summary>
	public ReanimAnimator _build_roof_animator()
	{
		var built = new ReanimAnimator();
		built.Name = "Animator";
		built.Position = ROOF_READY_OFFSET;
		built.Scale = new Vector2(ANIM_SCALE, ANIM_SCALE);
		if (!built.setup_scene(ROOF_ANIM_SCENE, "RoofCleaner"))
		{
			built.Free();
			return null;
		}
		return built;
	}

	public override void _Process(double delta)
	{
		if (manager == null)
		{
			return;
		}
		float dt = (float)delta;
		switch (state)
		{
			case State.ROLLING_IN:
				_advance_intro(dt);
				break;
			case State.READY:
				// 原版 READY 时也扫攻击框；埋在房子边上的僵尸还没走到 BOARD_EDGE 就会被碾。
				// 原版 `Update()` 是「先扫、再判状态推进」，所以这一帧刚被撞出来的车同一 tick
				// 就会往前走一步 `aSpeed`，不是等下一帧（见 `_advance_triggered()`）
				_mow_in_lane();
				if (state == State.TRIGGERED)
				{
					_advance_triggered(dt);
				}
				break;
			case State.TRIGGERED:
				_advance_triggered(dt);
				break;
			case State.SQUISHED:
				// 原版 `Update()` 的 `MOWER_SQUISHED` 分支：压扁后数 500 tick 才彻底消失
				_squish_left -= dt;
				if (_squish_left <= 0.0f)
				{
					_finish(false);
				}
				break;
		}
	}

	/// <summary>
	/// 冲刺中的一帧（原版 `Update()` 的 `MOWER_TRIGGERED` 段）：减速 → 前进 → 贴行 y →
	/// 清洁车的水面进出 → 扫碾 → 判出场
	/// </summary>
	public void _advance_triggered(float dt)
	{
		float speed = _chomp_speed();
		if (_chomp_left > 0.0f)
		{
			_chomp_left = Mathf.Max(_chomp_left - dt, 0.0f);
		}
		Position = new Vector2(Position.X + speed * dt, Position.Y);
		_align_to_row();
		if (pool_cleaner)
		{
			_update_pool_height(dt);
		}
		_mow_in_lane();
		if (pool_cleaner)
		{
			// 清洁车不溺水，从池子另一头上岸后一直冲到棋盘右沿
			if (Position.X >= EXIT_X)
			{
				_finish(false);
			}
		}
		else
		{
			var map = manager.get_map();
			bool in_pool = map != null && map.is_pool_row(lane);
			// 原版 LAWNMOWER_LAWN 冲上水道会在 x>50 时溅水自毁（没买泳池清洁车）
			if (in_pool && Position.X > 50.0f)
			{
				_finish(true);
			}
			else if (Position.X >= EXIT_X)
			{
				_finish(false);
			}
		}
	}

	/// <summary>
	/// 收场（冲过右沿 / 水里自毁 / 压扁后超时）
	///
	/// 原版 `LawnMower::Update()` 里「草皮车冲上水道、`mPosX &gt; 50`」那一支会先铺一朵 `REANIM_SPLASH`
	/// 水花 + `PARTICLE_PLANTING_POOL` 水滴，再播 `SOUND_ZOMBIE_ENTERING_WATER` 才 `Die()`。
	/// </summary>
	public void _finish(bool drowned = false)
	{
		state = State.DONE;
		Visible = false;
		if (drowned)
		{
			Node parent = GetParent();
			if (parent != null)
			{
				// 原版：水环 `(mPosX, mPosY + 25)`、缩放 `(1.2, 0.8)`，水滴在 `(mPosX + 50, mPosY + 67)`
				ZombiePoolSplash.spawn_at(parent, Position + POOL_SPLASH_OFFSET, ZIndex + 1,
					POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL, POOL_DROWN_DROPS_OFFSET);
			}
			AudioStream splash = AssetRegistry.get_audio(POOL_SPLASH_SOUND);
			if (splash != null)
			{
				SoundManager.Instance.play_sfx_with_pool(splash);
			}
		}
		EmitSignal(SignalName.finished, lane);
		SetProcess(false);
	}

	#region 装配 / 入场

	/// <summary>
	/// 交给本场管理器，按行的 y 摆好；车先在屏幕外等 `play_intro()`
	///
	/// [param as_kind] 车种：屋顶场景传 [constant Kind.ROOF]、泳池行且买过清洁车传 [constant Kind.POOL]，
	/// 其余 [constant Kind.LAWN]（必须在 `add_child()` 前设好，`_ready()` 要按它选场景）
	/// </summary>
	public void setup(BattleManager battle_manager, int row, float y, Kind as_kind = Kind.LAWN)
	{
		manager = battle_manager;
		lane = row;
		col = -1;
		kind = as_kind;
		pool_cleaner = kind == Kind.POOL;
		roof_cleaner = kind == Kind.ROOF;
		// 原版 `StageIsNight()` 选 `IMAGE_PLANTSHADOW2`：影子要在建之前定好，之后不再变
		var map = manager != null ? manager.get_map() : null;
		if (map != null)
		{
			set_shadow_night(map.is_night());
		}
		Position = new Vector2(get_offscreen_x(), y);
		state = State.ROLLING_IN;
		// 身份 / 血量 / 影子 / 动画一次装齐（`_ready()` 里还会兜一次，基类防重复）
		_ensure_entity_setup();
		SetProcess(true);
	}

	/// <summary>
	/// 从屏幕外滚到待命位（原版开局`CutScene::AnimateBoard()`：`-80` → `-21`、250 ms、
	/// `TodCurves::CURVE_EASE_IN_OUT`）
	///
	/// 起点被视口推远时按 [constant ROLL_IN_SPEED] 把时长拉长，别让车在固定时间里横穿整个画面。
	/// </summary>
	public void play_intro(float delay = 0.0f)
	{
		if (state != State.ROLLING_IN)
		{
			return;
		}
		_intro_running = true;
		_intro_delay = Mathf.Max(delay, 0.0f);
		_intro_elapsed = 0.0f;
		_intro_start_x = Position.X;
		_intro_seconds = Mathf.Max((STAND_X - _intro_start_x) / ROLL_IN_SPEED, 0.05f);
		SetProcess(true);
	}

	/// <summary>
	/// 入场逐帧推进：`t ∈ [0,1]` 走原版曲线，到 1 就切待命
	/// </summary>
	public void _advance_intro(float delta)
	{
		if (!_intro_running)
		{
			return;
		}
		if (_intro_delay > 0.0f)
		{
			_intro_delay = Mathf.Max(_intro_delay - delta, 0.0f);
			return;
		}
		_intro_elapsed += delta;
		float t = Mathf.Clamp(_intro_elapsed / _intro_seconds, 0.0f, 1.0f);
		Position = new Vector2(Mathf.Lerp(_intro_start_x, STAND_X, _tod_ease_in_out(t)), Position.Y);
		if (t >= 1.0f)
		{
			_on_rolled_in();
		}
	}

	/// <summary>
	/// 原版 `TodCurveS()`（`TodCommon.cpp`）：`3t² - 2t³`，即 smoothstep
	/// </summary>
	public static float _tod_curve_s(float t)
	{
		return t * t * (3.0f - 2.0f * t);
	}

	/// <summary>
	/// 原版 `TodCurves::CURVE_EASE_IN_OUT` = `TodCurveS(TodCurveS(t))`（两次 smoothstep，两端更缓）
	/// </summary>
	public static float _tod_ease_in_out(float t)
	{
		return _tod_curve_s(_tod_curve_s(t));
	}

	/// <summary>
	/// 原版 `TodCurveBounce()`：`1 - |2t - 1|`（中点抬到 1，两端回 0）
	/// </summary>
	public static float _tod_curve_bounce(float t)
	{
		return 1.0f - Mathf.Abs(2.0f * t - 1.0f);
	}

	/// <summary>
	/// 原版 `TodCurveInvQuad()`：`2t - t²`（缓出）
	/// </summary>
	public static float _tod_curve_inv_quad(float t)
	{
		return 2.0f * t - t * t;
	}

	/// <summary>
	/// 原版 `TodCurves::CURVE_BOUNCE_SLOW_MIDDLE` = `TodCurveInvQuad(TodCurveBounce(t))`
	/// </summary>
	public static float _tod_bounce_slow_middle(float t)
	{
		return _tod_curve_inv_quad(_tod_curve_bounce(t));
	}

	public void _on_rolled_in()
	{
		_intro_running = false;
		if (state == State.ROLLING_IN)
		{
			state = State.READY;
		}
	}

	#endregion

	#region 触发 / 碾僵尸

	/// <summary>
	/// 冲刺中的车速（原版 `Update()`）：chomp 计数 &gt; 0 时按
	/// `TodAnimateCurveFloat(50, 0, mChompCounter, aSpeed, 1.0f, CURVE_BOUNCE_SLOW_MIDDLE)`
	/// 从 333 压到 100 再回到 333。窗口固定 50 tick，待命碾到第一只是从 25 tick 起算
	/// （t 从 0.5 开始，一上来就最慢），冲刺中再碾到才是完整的一趟减速
	/// </summary>
	public float _chomp_speed()
	{
		float base_speed = pool_cleaner ? POOL_SPEED : MOW_SPEED;
		if (_chomp_left <= 0.0f)
		{
			return base_speed;
		}
		float t = 1.0f - Mathf.Clamp(_chomp_left / CHOMP_ON_TRIGGERED_SECONDS, 0.0f, 1.0f);
		return Mathf.Lerp(base_speed, CHOPPED_SPEED, _tod_bounce_slow_middle(t));
	}

	/// <summary>
	/// 清洁车的水面进出（原版 `UpdatePool()`）：进池下沉 28 px 换 `anim_water`，
	/// 出池上浮换回 `anim_land`；水里不画影子。
	///
	/// 两处口径照原版：
	///   · 沉到 `-28` 时原版把 `mAltitude` **归零**再切 `IN_POOL`（`anim_water` 自己的轨道
	///     已经把车画低，再留着 -28 会多压 28px）；上浮时再写回 `-28` 重新走一遍；
	///   · 吸完僵尸那一口是 `PLAY_ONCE_AND_HOLD`，末段 `UpdatePool()` 会把它换回 `anim_water`
	///     （本作按动画时长折一个倒计时，见 `_play_pool_suck()`）。
	/// </summary>
	public void _update_pool_height(float delta)
	{
		bool in_range = Position.X > POOL_RANGE_MIN && Position.X < POOL_RANGE_MAX;
		switch (_pool_height)
		{
			case PoolHeight.LAND:
				if (in_range)
				{
					// 原版：水环 + 水滴 + FOLEY_ZOMBIESPLASH
					_spawn_pool_splash();
					_play_pool_splash(POOL_SPLASH_SOUND);
					_pool_height = PoolHeight.DOWN;
				}
				break;
			case PoolHeight.DOWN:
				_altitude = Mathf.Max(_altitude - POOL_SINK_SPEED * delta, -POOL_SINK_DEPTH);
				if (_altitude <= -POOL_SINK_DEPTH)
				{
					_altitude = 0.0f;
					_pool_height = PoolHeight.IN_POOL;
					if (animator != null)
					{
						animator.play(POOL_ANIM_WATER, true, POOL_ANIM_SPEED);
					}
				}
				break;
			case PoolHeight.IN_POOL:
				if (!in_range)
				{
					_altitude = -POOL_SINK_DEPTH;
					_pool_height = PoolHeight.UP;
					_spawn_pool_splash();
					_play_pool_splash(POOL_EXIT_SOUND);
					if (animator != null)
					{
						animator.play(POOL_ANIM_LAND, true, POOL_ANIM_SPEED);
					}
				}
				break;
			case PoolHeight.UP:
				_altitude = Mathf.Min(_altitude + POOL_SINK_SPEED * delta, 0.0f);
				if (_altitude >= 0.0f)
				{
					_altitude = 0.0f;
					_pool_height = PoolHeight.LAND;
				}
				break;
		}
		// 原版 `UpdatePool()` 末段：水里那一口吸完（`PLAY_ONCE_AND_HOLD` 停住）→ 回 `anim_water`
		if (_pool_suck_left > 0.0f)
		{
			_pool_suck_left = Mathf.Max(_pool_suck_left - delta, 0.0f);
			if (_pool_suck_left <= 0.0f && _pool_height == PoolHeight.IN_POOL && animator != null)
			{
				animator.play(POOL_ANIM_WATER, true, POOL_ANIM_SPEED);
			}
		}
		_apply_pool_draw();
	}

	/// <summary>
	/// 把 reanim 摆到 [param base_pos]（车局部空间）；清洁车的容器跟着套上去 ——
	/// 原版 `SetClipRect(-50, -50, 150, 132 + mAltitude)` 是相对 reanim 原点的
	/// </summary>
	public void _place_pool_anim(Vector2 base_pos)
	{
		if (animator == null)
		{
			return;
		}
		if (_sink_clip == null)
		{
			animator.Position = base_pos;
			return;
		}
		animator.Position = POOL_CLIP_CHILD_OFFSET;
		_sink_clip.Position = base_pos + POOL_CLIP_POSITION;
	}

	/// <summary>
	/// 清洁车每帧的 reanim 落点：待命 / 冲刺两套偏移，再按 `mAltitude` 上下浮；
	/// 同时把裁剪容器的高度按 `132 + mAltitude` 收放（原版 `SetClipRect`）
	/// </summary>
	public void _apply_pool_draw()
	{
		if (animator == null)
		{
			return;
		}
		Vector2 base_pos = state == State.TRIGGERED ? POOL_TRIGGERED_OFFSET : POOL_READY_OFFSET;
		_place_pool_anim(base_pos + new Vector2(0.0f, -_altitude));
		if (_sink_clip != null)
		{
			// 原版只在「下沉 / 上浮」两档 `SetClipRect`；`mAltitude == 0` 时那圈裁剪正好套住整车，
			// 干脆关掉，免得贴图边角被误切
			_sink_clip.ClipContents = _altitude < 0.0f;
			_sink_clip.Size = new Vector2(POOL_CLIP_SIZE.X, POOL_CLIP_SIZE.Y + _altitude);
		}
		if (shadow != null)
		{
			// 原版 `Draw()`：`UP_TO_LAND` / `DOWN_TO_POOL` / `IN_POOL` 三档都不画影子
			shadow.Visible = _pool_height == PoolHeight.LAND;
		}
	}

	/// <summary>
	/// 清洁车下水 / 上岸那一朵水花（原版 `AddReanimation(REANIM_SPLASH)` + `PARTICLE_PLANTING_POOL`，
	/// 缩放 `(1.2, 0.8)`；水滴在 `(mPosX + 50, mPosY + 42)`，相对水环原点是 `(50, 17)`）
	/// </summary>
	public void _spawn_pool_splash()
	{
		Node parent = GetParent();
		if (parent == null)
		{
			return;
		}
		ZombiePoolSplash.spawn_at(parent, Position + POOL_SPLASH_OFFSET, ZIndex + 1,
			POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL, POOL_SPLASH_DROPS_OFFSET);
	}

	public void _play_pool_splash(string path)
	{
		AudioStream stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 车 y 跟着当前 x 重算（原版 `Update()`：`mPosY = GetPosYBasedOnRow(mPosX + 40, mRow) + 23`）。
	/// 平地上是定值；屋顶斜坡这类随 x 变的地形才看得出，泳池水面同理
	///
	/// 基准是 `Board::GetPosYBasedOnRow()`（格子），不是僵尸的 `get_zombie_y()` ——
	/// 后者多减了 30（脚底对齐），直接拿来 +23 会让车整体浮高一整块，见 `BattleMap.get_mower_y()`。
	/// </summary>
	public void _align_to_row()
	{
		if (manager == null)
		{
			return;
		}
		var map = manager.get_map();
		if (map == null)
		{
			return;
		}
		Position = new Vector2(Position.X, map.get_mower_y(Position.X, lane));
	}

	/// <summary>
	/// 这一行还能不能救（进屋判定用它）
	/// </summary>
	public bool can_save()
	{
		return state == State.READY || state == State.ROLLING_IN;
	}

	/// <summary>
	/// 被僵王火球压扁（原版 `LawnMower::SquishMower()`）：车不再能救场，压成薄片留 5 秒再消失。
	///
	/// 原版只改 reanim 的缩放 / 落点并播 `FOLEY_SQUISH`，不触发冲刺、也不掉钱。
	/// </summary>
	public void squish_by_ball()
	{
		if (state == State.DONE || state == State.SQUISHED)
		{
			return;
		}
		_intro_running = false;
		state = State.SQUISHED;
		_squish_left = SQUISH_SECONDS;
		_chomp_left = 0.0f;
		if (animator != null)
		{
			animator.Scale = SQUISH_SCALE;
			_place_pool_anim(SQUISH_OFFSET);
		}
		if (shadow != null)
		{
			shadow.Visible = false;
		}
		AudioStream stream = AssetRegistry.get_audio(SQUISH_SOUND);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
		SetProcess(true);
	}

	/// <summary>
	/// 被触发：开始向右冲，并立刻碾掉撞上来的那只
	/// </summary>
	public bool trigger()
	{
		if (!can_save())
		{
			return false;
		}
		_begin_trigger();
		_mow_in_lane();
		return true;
	}

	public void _begin_trigger()
	{
		state = State.TRIGGERED;
		_intro_running = false;
		EmitSignal(SignalName.triggered, lane);
		if (pool_cleaner)
		{
			// 原版 `StartMower()`：清洁车 `mAnimRate = 35` + `FOLEY_POOL_CLEANER`；
			// Draw 里冲刺帧再往左下挪 `(-10,-7)`
			if (animator != null)
			{
				_place_pool_anim(POOL_TRIGGERED_OFFSET);
				animator.play(POOL_ANIM_LAND, true, POOL_ANIM_SPEED);
			}
			AudioStream cleaner_stream = AssetRegistry.get_audio("res://pak/sounds/pool_cleaner.ogg");
			if (cleaner_stream != null)
			{
				SoundManager.Instance.play_sfx_with_pool(cleaner_stream);
			}
		}
		else if (roof_cleaner)
		{
			// 原版 `StartMower()` 对非泳池车都走这一支：`mAnimRate = 70` + FOLEY_LAWNMOWER。
			// 屋顶车的轮子 / 刷子从这一拍开始转；影子同时落回地面那一档（`aShadowY += 36`）
			if (animator != null)
			{
				animator.Position = ROOF_TRIGGERED_OFFSET;
				animator.play(ROOF_ANIM_ALL, true, ROOF_ANIM_SPEED);
			}
			if (shadow != null)
			{
				shadow.set_shadow_offset(ROOF_SHADOW_TRIGGERED_OFFSET);
			}
			AudioStream roof_stream = AssetRegistry.get_audio("res://pak/sounds/lawnmower.ogg");
			if (roof_stream != null)
			{
				SoundManager.Instance.play_sfx_with_pool(roof_stream);
			}
		}
		else
		{
			// 原版 `StartMower()`：`mAnimRate = 70`（轮子飞转）+ FOLEY_LAWNMOWER；
			// Draw 里冲刺那一支不再走缓存帧，落点从待命的 `(-4, 19)` 挪回 `(6, 18)`
			if (animator != null)
			{
				animator.Position = ANIM_OFFSET;
				animator.play(ANIM_NORMAL, true, ANIM_SPEED);
			}
			AudioStream stream = AssetRegistry.get_audio("res://pak/sounds/lawnmower.ogg");
			if (stream != null)
			{
				SoundManager.Instance.play_sfx_with_pool(stream);
			}
		}
		SetProcess(true);
	}

	/// <summary>
	/// 扫这一行、车头攻击框碰到的僵尸（原版 `Update()` 里逐帧扫 `GetLawnMowerAttackRect()`）
	/// </summary>
	public void _mow_in_lane()
	{
		if (manager == null)
		{
			return;
		}
		var attack = new Rect2(Position.X, Position.Y, ATTACK_SIZE.X, ATTACK_SIZE.Y);
		foreach (Zombie zombie in manager.get_zombies())
		{
			if (!GodotObject.IsInstanceValid(zombie) || !zombie.is_alive() || zombie.is_boss())
			{
				continue;
			}
			if (zombie.lane != lane || zombie.is_mowed())
			{
				continue;
			}
			// 原版 `!aZombie->IsTangleKelpTarget()`：被缠绕水草抓着的那一秒不碾
			if (zombie.is_being_dragged())
			{
				continue;
			}
			// 原版 `EffectedByDamage(127U)`：魅惑、腾空、潜水、钻地这些相位该不该吃这一车
			if (!zombie.effected_by_damage(DamageRangeFlags.ALL))
			{
				continue;
			}
			// 原版 `mMowerState != MOWER_READY || (type != BUNGEE && mHasHead)`：
			// 待命中的车不会被「掉头僵尸」或「蹦极僵尸」主动撞出来；已经冲起来的车照碾
			if (state == State.READY
				&& (zombie.definition != null && zombie.definition.is_bungee()))
			{
				continue;
			}
			if (state == State.READY && !zombie.has_head())
			{
				continue;
			}
			// 原版 `aOverlap > (type == BALLOON ? 20 : 0)`：气球要压进去 20px 才算
			float need = zombie.balloon != null ? BALLOON_MIN_OVERLAP : 0.0f;
			if (_overlap(zombie, attack) <= need)
			{
				continue;
			}
			mow_zombie(zombie);
		}
	}

	/// <summary>
	/// 攻击框与僵尸框的重叠量（原版 `GetRectOverlap()`：取横竖向重叠的较小值，可为负）
	/// </summary>
	public float _overlap(Zombie zombie, Rect2 attack)
	{
		return _overlap_of(attack, zombie.get_zombie_rect());
	}

	public float _overlap_of(Rect2 attack, Rect2 rect)
	{
		float overlap_x = Mathf.Min(attack.Position.X + attack.Size.X, rect.Position.X + rect.Size.X)
			- Mathf.Max(attack.Position.X, rect.Position.X);
		float overlap_y = Mathf.Min(attack.Position.Y + attack.Size.Y, rect.Position.Y + rect.Size.Y)
			- Mathf.Max(attack.Position.Y, rect.Position.Y);
		return Mathf.Min(overlap_x, overlap_y);
	}

	/// <summary>
	/// 碾掉一只僵尸（只由 `_mow_in_lane()` 的攻击框判定调用，口径同原版 `LawnMower::MowZombie()`）
	///
	/// 去重靠 `Zombie.is_mowed()`（原版判 `mZombiePhase != PHASE_ZOMBIE_MOWERED`），
	/// 不再自己存 instance_id —— 节点释放后 id 会被复用，字典会把新僵尸当旧的跳过。
	///
	/// 清洁车不碾，是「吸」：原版 `MowZombie()` 对 `LAWNMOWER_POOL` 播 `anim_suck` /
	/// `anim_landsuck` + `FOLEY_SHOOP`，然后 `DieWithLoot()`（直接死、照常掉钱）。
	/// </summary>
	public void mow_zombie(Zombie zombie)
	{
		if (zombie == null || !GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
		{
			return;
		}
		if (zombie.is_boss() || zombie.is_mowed())
		{
			return;
		}
		// 原版 `MowZombie()`：待命中碾到第一只先 `StartMower()`，减速只给 25；
		// 冲刺中再碾到的才按 50 算
		bool was_ready = can_save();
		if (was_ready)
		{
			_begin_trigger();
		}
		if (pool_cleaner)
		{
			_play_pool_suck();
			zombie.set_death_cause("pool_cleaner");
			// 原版 `DieWithLoot()`：整只被吸进去、立刻不见，但照常掉钱
			zombie.die_with_loot("pool_cleaner");
			_chomp_left = was_ready ? CHOMP_ON_START_SECONDS : CHOMP_ON_TRIGGERED_SECONDS;
			return;
		}
		if (!zombie.mow_down())
		{
			return;
		}
		_play_splat();
		_chomp_left = was_ready ? CHOMP_ON_START_SECONDS : CHOMP_ON_TRIGGERED_SECONDS;
	}

	/// <summary>
	/// 清洁车吸僵尸的动作：水里 `anim_suck`、岸上 `anim_landsuck`（原版 `PLAY_ONCE_AND_HOLD`）
	///
	/// 原版这两段都是「播一次停住」，停住以后由 `UpdatePool()` 的末段把水里的那口换回
	/// `anim_water`；这里按 `length / rate` 折一个倒计时，交给 `_update_pool_height()` 收尾。
	/// </summary>
	public void _play_pool_suck()
	{
		AudioStream suck_stream = AssetRegistry.get_audio("res://pak/sounds/shoop.ogg");
		if (suck_stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(suck_stream);
		}
		if (animator == null)
		{
			return;
		}
		StringName anim = _pool_height == PoolHeight.IN_POOL ? POOL_ANIM_SUCK : POOL_ANIM_LANDSUCK;
		animator.play(anim, false, POOL_ANIM_SPEED);
		float length = animator.get_animation_length(anim);
		_pool_suck_left = length > 0.0f ? length / POOL_ANIM_SPEED : 0.0f;
	}

	/// <summary>
	/// 原版 `MowZombie()` 的 `FOLEY_SPLAT`：每碾一只播一声，三份录音随机挑一条
	/// </summary>
	public void _play_splat()
	{
		AudioStream stream = AssetRegistry.get_audio(SPLAT_SOUNDS[(int)(GD.Randi() % (uint)SPLAT_SOUNDS.Count)].AsString());
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	#endregion
}
