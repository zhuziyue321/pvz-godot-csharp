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
/// （`Rect(mPosX, mPosY, 50, 80)`）与僵尸框重叠；僵尸走到 `BOARD_EDGE` 的进屋回调
/// 只作为兜底（车已冲出去 / 判定慢了一帧时仍要把那只碾掉）。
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
/// </summary>
public partial class LawnMower : Node2D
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
	/// 影子贴图左上角相对车原点的偏移（原版 `Draw()`：`mPosX - 7` / `mPosY + 47`，草地车）
	/// </summary>
	public static readonly Vector2 SHADOW_OFFSET = new Vector2(-7.0f, 47.0f);

	/// <summary>
	/// 冲出棋盘的 x：原版 `WIDE_BOARD_WIDTH - WIDESCREEN_OFFSETX = 1040`，
	/// 本作棋盘层只有 800 宽、16:9 视口右沿在板坐标 ≈933，取 940 免得早退场
	/// </summary>
	public const float EXIT_X = 940.0f;

	/// <summary>
	/// R2GA 烘焙的 reanim 场景（`pak/reanim/LawnMower.reanim` → `-om auto`）
	/// </summary>
	public const string ANIM_SCENE = "res://assets/reanim/mowers/lawn_mower/LawnMower.tscn";

	/// <summary>
	/// 正常车动作（原版 `SetFramesForLayer("anim_normal")`）
	/// </summary>
	public static readonly StringName ANIM_NORMAL = "LawnMower_normal";

	/// <summary>
	/// 泳池清洁车（`pak/reanim/PoolCleaner.reanim` → `-om auto`）
	/// </summary>
	public const string POOL_ANIM_SCENE = "res://assets/reanim/mowers/pool_cleaner/PoolCleaner.tscn";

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
	/// 清洁车待命 / 冲刺时的 reanim 落点：原版 `Draw()` 在 (6,18) 上再 `-33` / `(-10,-7)`
	/// </summary>
	public static readonly Vector2 POOL_READY_OFFSET = new Vector2(6.0f, -15.0f);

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
	public const string ROOF_ANIM_SCENE = "res://assets/reanim/mowers/roof_cleaner/RoofCleaner.tscn";

	public static readonly StringName ROOF_ANIM_ALL = "ALL_ANIMS";

	/// <summary>
	/// 触发后的 reanim 倍率：原版 `StartMower()` 对非泳池车一律写 `mAnimRate = 70`（reanim 12 fps）
	/// </summary>
	public const float ROOF_ANIM_SPEED = (70.0f / 12.0f);

	/// <summary>
	/// 待命 / 冲刺时的 reanim 落点：原版 `Draw()` 在 (6,18) 上再 `mTransY -= 40`；
	/// 触发后改 `(-10, -4)`（`mTransX -= 10` / `mTransY -= 4`）
	/// </summary>
	public static readonly Vector2 ROOF_READY_OFFSET = new Vector2(6.0f, -22.0f);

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
	/// 场景在车节点里的落点 / 缩放：原版 `LawnMower::Draw()` 把 reanim 画在
	/// `mPosX + 6`、`mPosY`，而 reanim 自身位置是 `AddReanimation(0, 18)`，
	/// 再叠 `OverrideScale(0.85, 0.85)` —— 合成后动画根偏移 (6, 18)、缩放 0.85
	/// </summary>
	public static readonly Vector2 ANIM_OFFSET = new Vector2(6.0f, 18.0f);

	public const float ANIM_SCALE = 0.85f;

	/// <summary>
	/// 触发时的播放倍率：原版 `StartMower()` 写 `mAnimRate = 70`，reanim 是 20 fps
	/// </summary>
	public const float ANIM_SPEED = 3.5f;

	/// <summary>
	/// 本车负责的行
	/// </summary>
	public int lane = 0;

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
	// 待核对：pool_cleaner 的类型拿不准，暂用 Variant
	public Variant pool_cleaner;

	/// <summary>
	/// 这辆是不是屋顶清洁车（屋顶场景 + 买过 `STORE_ITEM_ROOF_CLEANER`）
	/// </summary>
	// 待核对：roof_cleaner 的类型拿不准，暂用 Variant
	public Variant roof_cleaner;

	/// <summary>
	/// 清洁车当前高度 / 离地高度（原版 `mMowerHeight` / `mAltitude`）
	/// </summary>
	private PoolHeight _pool_height = PoolHeight.LAND;

	private float _altitude = 0.0f;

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

	/// <summary>
	/// 动画播放器（R2GA 烘焙场景）
	/// </summary>
	private ReanimAnimator _animator = null;

	/// <summary>
	/// 影子（清洁车下水后要藏起来）
	/// </summary>
	private ShadowSprite _shadow = null;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:176");
	}

	/// <summary>
	/// 入场起点 x：原版 `-160` 是按「可见区左沿 = 棋盘左沿」量的；本作 16:9 视口比棋盘宽
	/// （1066 下棋盘左沿在 133），照搬 -160 会让车屁股露在屏幕左沿。
	/// 相机归位时可见区左沿在世界 0，换算到板坐标是 `-origin.x`，再往左让出车宽才是视野外。
	/// </summary>
	public float get_offscreen_x()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:192");
	}

	/// <summary>
	/// 装 R2GA 场景：待命 / 入场时原版 `mAnimRate = 0`（轮子不转），先定格在首帧
	/// </summary>
	public void _setup_animator()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:200");
	}

	/// <summary>
	/// 清洁车：`PoolCleaner.reanim`，待命定格 `anim_land`，缩放 0.8、原点比草坪车再抬 33 px
	/// （原版 `LawnMowerInitialize()` 的 `OverrideScale(0.8)` + `Draw()` 的 `mTransY -= 33`）
	/// </summary>
	public void _setup_pool_animator()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:215");
	}

	/// <summary>
	/// 屋顶清洁车：`RoofCleaner.reanim` 没有命名动作（整轴 9 帧一条循环），待命定格首帧；
	/// 缩放仍是草坪车的 0.85（原版只在 POOL 分支 `OverrideScale(0.8)`），落点比草坪车再抬 40 px
	/// </summary>
	public void _setup_roof_animator()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:230");
	}

	/// <summary>
	/// 影子：原版 `LawnMower::Draw()` 先画 `IMAGE_PLANTSHADOW` 再画车，夜里换 `IMAGE_PLANTSHADOW2`；
	/// 车体 0.85 缩放不影响影子（原版影子 `aScale` 保持 1.0）
	/// </summary>
	public void _setup_shadow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:245");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:268");
	}

	/// <summary>
	/// 收场（冲过右沿 / 水里自毁 / 压扁后超时）
	///
	/// 原版 `LawnMower::Update()` 里「草皮车冲上水道、`mPosX &gt; 50`」那一支会先铺一朵 `REANIM_SPLASH`
	/// 水花 + `PARTICLE_PLANTING_POOL` 水滴，再播 `SOUND_ZOMBIE_ENTERING_WATER` 才 `Die()`。
	/// </summary>
	public void _finish(bool drowned = false)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:309");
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
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:329");
	}

	/// <summary>
	/// 从屏幕外滚到待命位（原版开局`CutScene::AnimateBoard()`：`-80` → `-21`、250 ms、
	/// `TodCurves::CURVE_EASE_IN_OUT`）
	///
	/// 起点被视口推远时按 [constant ROLL_IN_SPEED] 把时长拉长，别让车在固定时间里横穿整个画面。
	/// </summary>
	public void play_intro(float delay = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:343");
	}

	/// <summary>
	/// 入场逐帧推进：`t ∈ [0,1]` 走原版曲线，到 1 就切待命
	/// </summary>
	public void _advance_intro(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:355");
	}

	/// <summary>
	/// 原版 `TodCurveS()`（`TodCommon.cpp`）：`3t² - 2t³`，即 smoothstep
	/// </summary>
	public static float _tod_curve_s(float t)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:369");
	}

	/// <summary>
	/// 原版 `TodCurves::CURVE_EASE_IN_OUT` = `TodCurveS(TodCurveS(t))`（两次 smoothstep，两端更缓）
	/// </summary>
	public static float _tod_ease_in_out(float t)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:374");
	}

	/// <summary>
	/// 原版 `TodCurveBounce()`：`1 - |2t - 1|`（中点抬到 1，两端回 0）
	/// </summary>
	public static float _tod_curve_bounce(float t)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:379");
	}

	/// <summary>
	/// 原版 `TodCurveInvQuad()`：`2t - t²`（缓出）
	/// </summary>
	public static float _tod_curve_inv_quad(float t)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:384");
	}

	/// <summary>
	/// 原版 `TodCurves::CURVE_BOUNCE_SLOW_MIDDLE` = `TodCurveInvQuad(TodCurveBounce(t))`
	/// </summary>
	public static float _tod_bounce_slow_middle(float t)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:389");
	}

	public void _on_rolled_in()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:393");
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
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:405");
	}

	/// <summary>
	/// 清洁车的水面进出（原版 `UpdatePool()`）：进池下沉 28 px 换 `anim_water`，
	/// 出池上浮换回 `anim_land`；水里不画影子。
	/// </summary>
	public void _update_pool_height(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:415");
	}

	/// <summary>
	/// 清洁车每帧的 reanim 落点：待命 / 冲刺两套偏移，再按 `mAltitude` 上下浮
	/// </summary>
	public void _apply_pool_draw()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:445");
	}

	public void _play_pool_splash(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:454");
	}

	/// <summary>
	/// 车 y 跟着当前 x 重算（原版 `Update()`：`mPosY = GetPosYBasedOnRow(mPosX + 40, mRow) + 23`）。
	/// 平地上是定值；屋顶斜坡这类随 x 变的地形才看得出，泳池水面同理
	/// </summary>
	public void _align_to_row()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:462");
	}

	/// <summary>
	/// 这一行还能不能救（进屋判定用它）
	/// </summary>
	public bool can_save()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:472");
	}

	/// <summary>
	/// 被僵王火球压扁（原版 `LawnMower::SquishMower()`）：车不再能救场，压成薄片留 5 秒再消失。
	///
	/// 原版只改 reanim 的缩放 / 落点并播 `FOLEY_SQUISH`，不触发冲刺、也不掉钱。
	/// </summary>
	public void squish_by_ball()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:479");
	}

	/// <summary>
	/// 被触发：开始向右冲，并立刻碾掉撞上来的那只
	/// </summary>
	public bool trigger()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:498");
	}

	/// <summary>
	/// 原地报废（原版 `LawnMower::Die()`）：过关时没用掉的车逐辆折金币，走的就是这一下
	/// </summary>
	public void die()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:507");
	}

	public void _begin_trigger()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:513");
	}

	/// <summary>
	/// 扫这一行、车头攻击框碰到的僵尸（原版 `Update()` 里逐帧扫 `GetLawnMowerAttackRect()`）
	/// </summary>
	public void _mow_in_lane()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:548");
	}

	/// <summary>
	/// 攻击框与僵尸框相交（原版 `GetRectOverlap(...) &gt; 0`；浮点不能走 `mini`，会被截成整数）
	/// </summary>
	public bool _hits(Zombie zombie, Rect2 attack)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:567");
	}

	/// <summary>
	/// 碾掉一只僵尸（进屋兜底也走这里，绕过攻击框直接结算）
	///
	/// 去重靠 `Zombie.is_mowed()`（原版判 `mZombiePhase != PHASE_ZOMBIE_MOWERED`），
	/// 不再自己存 instance_id —— 节点释放后 id 会被复用，字典会把新僵尸当旧的跳过。
	///
	/// 清洁车不碾，是「吸」：原版 `MowZombie()` 对 `LAWNMOWER_POOL` 播 `anim_suck` /
	/// `anim_landsuck` + `FOLEY_SHOOP`，然后 `DieWithLoot()`（直接死、照常掉钱）。
	/// </summary>
	public void mow_zombie(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:583");
	}

	/// <summary>
	/// 清洁车吸僵尸的动作：水里 `anim_suck`、岸上 `anim_landsuck`（原版播一次停住）
	/// </summary>
	public void _play_pool_suck()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:607");
	}

	/// <summary>
	/// 原版 `MowZombie()` 的 `FOLEY_SPLAT`：每碾一只播一声，三份录音随机挑一条
	/// </summary>
	public void _play_splat()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/lawn_mower.gd:618");
	}

	#endregion
}
