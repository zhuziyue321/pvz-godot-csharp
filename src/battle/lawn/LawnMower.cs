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
		// 压在同一行的僵尸(30)之上、子弹(45)之下（Dream：`lane * 50 + 40`）
		ZIndex = lane * Entity.Z_INDEX_STEP + 40;
		Position = new Vector2(get_offscreen_x(), Position.Y);
		// `pool_cleaner` / `roof_cleaner` 在源版是按 `kind` 现算的属性，D0 收成了 Variant 字段，
		// 这里在装配时写一次，后面统一用 `.AsBool()` 读
		pool_cleaner = kind == Kind.POOL;
		roof_cleaner = kind == Kind.ROOF;
		if (pool_cleaner.AsBool())
		{
			_setup_pool_animator();
		}
		else if (roof_cleaner.AsBool())
		{
			_setup_roof_animator();
		}
		else
		{
			_setup_animator();
		}
		_setup_shadow();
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
	/// 装 R2GA 场景：待命 / 入场时原版 `mAnimRate = 0`（轮子不转），先定格在首帧
	/// </summary>
	public void _setup_animator()
	{
		_animator = new ReanimAnimator();
		_animator.Name = "Animator";
		_animator.Position = ANIM_OFFSET;
		_animator.Scale = new Vector2(ANIM_SCALE, ANIM_SCALE);
		if (!_animator.setup_scene(ANIM_SCENE, "LawnMower"))
		{
			_animator.Free();
			_animator = null;
			return;
		}
		AddChild(_animator);
		_animator.play_static(ANIM_NORMAL);
	}

	/// <summary>
	/// 清洁车：`PoolCleaner.reanim`，待命定格 `anim_land`，缩放 0.8、原点比草坪车再抬 33 px
	/// （原版 `LawnMowerInitialize()` 的 `OverrideScale(0.8)` + `Draw()` 的 `mTransY -= 33`）
	/// </summary>
	public void _setup_pool_animator()
	{
		_animator = new ReanimAnimator();
		_animator.Name = "Animator";
		_animator.Position = POOL_READY_OFFSET;
		_animator.Scale = new Vector2(POOL_ANIM_SCALE, POOL_ANIM_SCALE);
		if (!_animator.setup_scene(POOL_ANIM_SCENE, "PoolCleaner"))
		{
			_animator.Free();
			_animator = null;
			return;
		}
		AddChild(_animator);
		_animator.play_static(POOL_ANIM_LAND);
	}

	/// <summary>
	/// 屋顶清洁车：`RoofCleaner.reanim` 没有命名动作（整轴 9 帧一条循环），待命定格首帧；
	/// 缩放仍是草坪车的 0.85（原版只在 POOL 分支 `OverrideScale(0.8)`），落点比草坪车再抬 40 px
	/// </summary>
	public void _setup_roof_animator()
	{
		_animator = new ReanimAnimator();
		_animator.Name = "Animator";
		_animator.Position = ROOF_READY_OFFSET;
		_animator.Scale = new Vector2(ANIM_SCALE, ANIM_SCALE);
		if (!_animator.setup_scene(ROOF_ANIM_SCENE, "RoofCleaner"))
		{
			_animator.Free();
			_animator = null;
			return;
		}
		AddChild(_animator);
		_animator.play_static(ROOF_ANIM_ALL);
	}

	/// <summary>
	/// 影子：原版 `LawnMower::Draw()` 先画 `IMAGE_PLANTSHADOW` 再画车，夜里换 `IMAGE_PLANTSHADOW2`；
	/// 车体 0.85 缩放不影响影子（原版影子 `aScale` 保持 1.0）
	/// </summary>
	public void _setup_shadow()
	{
		var profile = new ShadowProfile();
		if (pool_cleaner.AsBool())
		{
			profile.offset = POOL_SHADOW_OFFSET;
		}
		else if (roof_cleaner.AsBool())
		{
			profile.offset = ROOF_SHADOW_OFFSET;
			profile.scale_y_factor = ROOF_SHADOW_SCALE_Y;
		}
		else
		{
			profile.offset = SHADOW_OFFSET;
		}
		var shadow = new ShadowSprite();
		shadow.Name = "Shadow";
		AddChild(shadow);
		// 影子排在 Body 之前（同层兄弟按子节点顺序绘制，先加的是下面那层）
		MoveChild(shadow, 0);
		shadow.apply(profile);
		_shadow = shadow;
		// 原版 `StageIsNight()` 选 `IMAGE_PLANTSHADOW2`；地图在推车之前装配好，这里直接问它
		if (manager != null)
		{
			var map = manager.get_map();
			if (map != null)
			{
				shadow.set_night(map.is_night());
			}
		}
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
				// 原版 READY 时也扫攻击框；埋在房子边上的僵尸还没走到 BOARD_EDGE 就会被碾
				_mow_in_lane();
				break;
			case State.TRIGGERED:
				float speed = _chomp_speed();
				if (_chomp_left > 0.0f)
				{
					_chomp_left = Mathf.Max(_chomp_left - dt, 0.0f);
				}
				Position = new Vector2(Position.X + speed * dt, Position.Y);
				_align_to_row();
				if (pool_cleaner.AsBool())
				{
					_update_pool_height(dt);
				}
				_mow_in_lane();
				if (pool_cleaner.AsBool())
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
				ZombiePoolSplash.spawn_at(parent, Position + POOL_SPLASH_OFFSET, ZIndex + 1,
					POOL_SPLASH_SCALE);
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
		kind = as_kind;
		pool_cleaner = kind == Kind.POOL;
		roof_cleaner = kind == Kind.ROOF;
		Position = new Vector2(get_offscreen_x(), y);
		state = State.ROLLING_IN;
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
		float base_speed = pool_cleaner.AsBool() ? POOL_SPEED : MOW_SPEED;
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
	/// </summary>
	public void _update_pool_height(float delta)
	{
		bool in_range = Position.X > POOL_RANGE_MIN && Position.X < POOL_RANGE_MAX;
		switch (_pool_height)
		{
			case PoolHeight.LAND:
				if (in_range)
				{
					_play_pool_splash("res://pak/sounds/zombiesplash.ogg");
					_pool_height = PoolHeight.DOWN;
				}
				break;
			case PoolHeight.DOWN:
				_altitude = Mathf.Max(_altitude - POOL_SINK_SPEED * delta, -POOL_SINK_DEPTH);
				if (_altitude <= -POOL_SINK_DEPTH)
				{
					_altitude = -POOL_SINK_DEPTH;
					_pool_height = PoolHeight.IN_POOL;
					if (_animator != null)
					{
						_animator.play(POOL_ANIM_WATER, true, POOL_ANIM_SPEED);
					}
				}
				break;
			case PoolHeight.IN_POOL:
				if (!in_range)
				{
					_altitude = -POOL_SINK_DEPTH;
					_pool_height = PoolHeight.UP;
					_play_pool_splash("res://pak/sounds/plant_water.ogg");
					if (_animator != null)
					{
						_animator.play(POOL_ANIM_LAND, true, POOL_ANIM_SPEED);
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
		_apply_pool_draw();
	}

	/// <summary>
	/// 清洁车每帧的 reanim 落点：待命 / 冲刺两套偏移，再按 `mAltitude` 上下浮
	/// </summary>
	public void _apply_pool_draw()
	{
		if (_animator == null)
		{
			return;
		}
		Vector2 base_pos = state == State.TRIGGERED ? POOL_TRIGGERED_OFFSET : POOL_READY_OFFSET;
		_animator.Position = base_pos + new Vector2(0.0f, -_altitude);
		if (_shadow != null)
		{
			_shadow.Visible = _pool_height == PoolHeight.LAND;
		}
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
		Position = new Vector2(Position.X, map.get_zombie_y(Position.X + 40.0f, lane) + 23.0f);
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
		if (_animator != null)
		{
			_animator.Scale = SQUISH_SCALE;
			_animator.Position = SQUISH_OFFSET;
		}
		if (_shadow != null)
		{
			_shadow.Visible = false;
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

	/// <summary>
	/// 原地报废（原版 `LawnMower::Die()`）：过关时没用掉的车逐辆折金币，走的就是这一下
	/// </summary>
	public void die()
	{
		if (state == State.DONE)
		{
			return;
		}
		_finish(false);
	}

	public void _begin_trigger()
	{
		state = State.TRIGGERED;
		_intro_running = false;
		EmitSignal(SignalName.triggered, lane);
		if (pool_cleaner.AsBool())
		{
			// 原版 `StartMower()`：清洁车 `mAnimRate = 35` + `FOLEY_POOL_CLEANER`；
			// Draw 里冲刺帧再往左下挪 `(-10,-7)`
			if (_animator != null)
			{
				_animator.Position = POOL_TRIGGERED_OFFSET;
				_animator.play(POOL_ANIM_LAND, true, POOL_ANIM_SPEED);
			}
			AudioStream cleaner_stream = AssetRegistry.get_audio("res://pak/sounds/pool_cleaner.ogg");
			if (cleaner_stream != null)
			{
				SoundManager.Instance.play_sfx_with_pool(cleaner_stream);
			}
		}
		else if (roof_cleaner.AsBool())
		{
			// 原版 `StartMower()` 对非泳池车都走这一支：`mAnimRate = 70` + FOLEY_LAWNMOWER。
			// 屋顶车的轮子 / 刷子从这一拍开始转；影子同时落回地面那一档（`aShadowY += 36`）
			if (_animator != null)
			{
				_animator.Position = ROOF_TRIGGERED_OFFSET;
				_animator.play(ROOF_ANIM_ALL, true, ROOF_ANIM_SPEED);
			}
			if (_shadow != null)
			{
				_shadow.set_shadow_offset(ROOF_SHADOW_TRIGGERED_OFFSET);
			}
			AudioStream roof_stream = AssetRegistry.get_audio("res://pak/sounds/lawnmower.ogg");
			if (roof_stream != null)
			{
				SoundManager.Instance.play_sfx_with_pool(roof_stream);
			}
		}
		else
		{
			// 原版 `StartMower()`：`mAnimRate = 70`（轮子飞转）+ FOLEY_LAWNMOWER
			if (_animator != null)
			{
				_animator.play(ANIM_NORMAL, true, ANIM_SPEED);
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
			// 原版 `LawnMower::Update()`：待命中的车只被「有头」僵尸主动触发；
			// 掉头（临界以下）的僵尸走到车头也不发车。已经冲起来的车照碾。
			if (state == State.READY && !zombie.has_head())
			{
				continue;
			}
			if (!_hits(zombie, attack))
			{
				continue;
			}
			mow_zombie(zombie);
		}
	}

	/// <summary>
	/// 攻击框与僵尸框相交（原版 `GetRectOverlap(...) &gt; 0`；浮点不能走 `mini`，会被截成整数）
	/// </summary>
	public bool _hits(Zombie zombie, Rect2 attack)
	{
		Rect2 rect = zombie.get_zombie_rect();
		float overlap_x = Mathf.Min(attack.Position.X + attack.Size.X, rect.Position.X + rect.Size.X)
			- Mathf.Max(attack.Position.X, rect.Position.X);
		float overlap_y = Mathf.Min(attack.Position.Y + attack.Size.Y, rect.Position.Y + rect.Size.Y)
			- Mathf.Max(attack.Position.Y, rect.Position.Y);
		return overlap_x > 0.0f && overlap_y > 0.0f;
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
		if (pool_cleaner.AsBool())
		{
			_play_pool_suck();
			zombie.set_death_cause("pool_cleaner");
			// 原版 `DieWithLoot()`：整只被吸进去、立刻不见，但照常掉钱
			zombie.die(DeathMethods.DEVOUR);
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
	/// 清洁车吸僵尸的动作：水里 `anim_suck`、岸上 `anim_landsuck`（原版播一次停住）
	/// </summary>
	public void _play_pool_suck()
	{
		AudioStream suck_stream = AssetRegistry.get_audio("res://pak/sounds/shoop.ogg");
		if (suck_stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(suck_stream);
		}
		if (_animator == null)
		{
			return;
		}
		StringName anim = _pool_height == PoolHeight.IN_POOL ? POOL_ANIM_SUCK : POOL_ANIM_LANDSUCK;
		_animator.play(anim, false, POOL_ANIM_SPEED);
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
