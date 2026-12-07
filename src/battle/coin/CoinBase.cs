using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 钱币基类：金币 / 银币 / 钻石共用的「一枚钱」。
///
/// 三种来源，运动都照原版 `CoinMotion`：
///   · `COIN_MOTION_FROM_PRESENT`（`Coin::FanOutCoins()`）：点开奖励时向上扇开，
///     `5 * (sinθ, cosθ)` 每 tick、摩擦 ×0.95，`mCoinAge &gt;= 80` 转收集；
///   · `COIN_MOTION_COIN`（僵尸掉钱，`Board::DropLootPiece()`）：往上抛、`velY += 0.15` 落下，
///     落地停在草坪上停 750 tick（钻石 1500）、最后 15 tick 淡掉，点一下才收（原版也这样）；
///   · `COIN_MOTION_LAWNMOWER_COIN`（小推车换钱）：原版 `Collect()` 当场进收集，不扇开。
///
/// 收集（`Coin::UpdateCollected()` 的钱那一支）：飞向钱袋右下角的 `(49, 558)`，
/// 每 tick 走掉剩余距离的 1/21，边飞边按距离缩到 0.5 倍、淡到 0.35；进 12 px 就 `ScoreCoin()`：
/// 发 [signal scored] 交给宿主记账、自己消失。飞行中也还能点（原版钱在收集前一直可点）。
///
/// 子类只给「长什么样 / 值多少 / 多久消失」：
///   · `GoldCoin`   金币 5，R2GA 金币场景循环播转面，落地补一声闷响；
///   · `SilverCoin` 银币 1，同款银色场景（转面动画）；
///   · `DiamondCoin` 钻石 100，R2GA 钻石场景循环播，停 15 秒。
///
/// 三种币都是原版的挂件动画（`REANIM_COIN_SILVER` / `REANIM_COIN_GOLD` / `REANIM_DIAMOND`）：
/// 「转」不是贴图旋转，而是 reanim 里逐帧改横向 `sx`（立面绕竖轴翻），见 `Coin_silver.reanim`。
///
/// 坐标：挂在战斗场景的 `UILayer`（屏幕坐标），节点原点 = 这枚币的中心；
/// 钱袋落点、草坪高度、左右边界都由宿主按棋盘原点换算好传进来（[method setup] / [method setup_ground]）。
///
/// 移植自 `src/battle/coin/coin_base.gd`（`extends DropItem`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class CoinBase : DropItem
{
	/// <summary>
	/// 飞进钱袋、算进账：参数是这枚币的面值
	/// </summary>
	[Signal]
	public delegate void scoredEventHandler(int value);

	/// <summary>
	/// 没人点、自己淡掉了（原版 `Die()`，这一枚不算钱）
	/// </summary>
	[Signal]
	public delegate void expiredEventHandler();

	/// <summary>
	/// 这一枚的状态
	/// </summary>
	public enum State
	{
		FAN,
		FALL,
		IDLE,
		FLY,
		DONE,
	}

	/// <summary>
	/// 扇开后多少秒转收集（原版 `if (mCoinAge &gt;= 80) Collect();`）
	/// </summary>
	public const float FAN_SECONDS = 0.8f;

	/// <summary>
	/// 扇开时的摩擦（原版 `mVelX *= 0.95`；折成秒是 `0.95^(100*delta)`）
	/// </summary>
	public const float FAN_FRICTION = 0.95f;

	/// <summary>
	/// 到这个距离内算收走（原版钱的 `aScoringDistance = 12`）
	/// </summary>
	public const float SCORE_DISTANCE = 12.0f;

	/// <summary>
	/// 落草坪后的重力（原版 `COIN_MOTION_COIN` 每 tick `mVelY += 0.15`）
	/// </summary>
	public const float GROUND_GRAVITY = 0.15f;

	/// <summary>
	/// 撞到左右边反弹的速度区间（原版 `±(0.4 + Rand(0.4))`，px/tick）
	/// </summary>
	public const float WALL_BOUNCE_MIN = 0.4f;

	public const float WALL_BOUNCE_MAX = 0.8f;

	/// <summary>
	/// 落地后多久自己淡掉（原版 `GetDisappearTime()`：750 tick，钻石 1500）
	/// </summary>
	public const float DISAPPEAR_SECONDS = 7.5f;

	public const float DISAPPEAR_DIAMOND_SECONDS = 15.0f;

	/// <summary>
	/// 落地的闷响（原版 `FOLEY_MONEYFALLS`，只有金币播）
	/// </summary>
	public const string LAND_SOUND = "res://pak/sounds/moneyfalls.ogg";

	/// <summary>
	/// 拾取箭头（原版 `PARTICLE_COIN_PICKUP_ARROW` = `CoinPickupArrow.xml`，
	/// 只给 2-1 的第一枚钱）；色 `(1, .9, .4)`，1 秒里 0 → 10 → 0 上下浮动
	/// </summary>
	public const string ARROW_TEXTURE = "res://pak/particles/DownArrow.png";

	public static readonly Color ARROW_TINT = new Color(1.0f, 0.9f, 0.4f);

	public const float ARROW_BOB = 10.0f;

	public const float ARROW_PERIOD_SECONDS = 1.0f;

	/// <summary>
	/// 压在战利品（4093）之上，仍让开白场（4095）
	/// </summary>
	public const int Z_INDEX = 4094;

	/// <summary>
	/// 金币 / 银币 / 钻石转面动画的动画名（R2GA 把整条时间轴叫 `ALL_ANIMS`）
	/// </summary>
	public static readonly StringName COIN_ANIM = "ALL_ANIMS";

	/// <summary>
	/// 原版 `mAnimRate *= RandRangeFloat(0.6, 1.0)`：每枚币的转速略有差别
	/// </summary>
	public const float COIN_ANIM_RATE_MIN = 0.6f;

	public const float COIN_ANIM_RATE_MAX = 1.0f;

	/// <summary>
	/// 原版钱的判定框（`mWidth = mHeight = 60`）：动画的柔光比它略宽，判定仍按这格算
	/// </summary>
	public static readonly Vector2 COIN_BOX_SIZE = new Vector2(60.0f, 60.0f);

	/// <summary>
	/// 点走的音效（原版钱是 `FOLEY_COIN`）
	/// </summary>
	public const string PICK_SOUND = "res://pak/sounds/coin.ogg";

	/// <summary>
	/// 点击框最小边长（原版钱的 `MouseHitTest()` 用 60x60 框 + `aExtraClickSize`）
	/// </summary>
	public const float HIT_MIN_SIZE = 60.0f;

	/// <summary>
	/// 面值（子类给）
	/// </summary>
	private int _value = 1;

	/// <summary>
	/// 收走的落点（屏幕坐标，钱袋那个角落）
	/// </summary>
	private Vector2 _target = Vector2.Zero;

	/// <summary>
	/// 速度（px/秒；装配时由原版的 px/tick 换过来）
	/// </summary>
	private Vector2 _velocity = Vector2.Zero;

	/// <summary>
	/// 已经活了多少秒
	/// </summary>
	private float _age = 0.0f;

	private State _state = State.FAN;

	/// <summary>
	/// 贴图尺寸（缩放 / 淡出按它算基准）
	/// </summary>
	private Vector2 _size = new Vector2(45.0f, 45.0f);

	/// <summary>
	/// 落地高度 / 左右边界（屏幕坐标，宿主换算好传进来）
	/// </summary>
	private float _ground_y = 0.0f;

	private Rect2 _bounds = new Rect2();

	/// <summary>
	/// 落地后还剩多少秒就淡出（原版 `mDisappearCounter`）
	/// </summary>
	private float _disappear_left = 0.0f;

	/// <summary>
	/// 要不要挂拾取箭头（原版 `mNeedsBouncyArrow`）
	/// </summary>
	private bool _needs_arrow = false;

	private Sprite2D _arrow = null;

	/// <summary>
	/// `_ready()` 之前就装配好了（落草坪 / 推车那些一进场就该跑）
	/// </summary>
	private bool _armed = false;

	/// <summary>
	/// 转面动画（金币 / 银币才有；钻石的动画在自己那个场景里）
	/// </summary>
	private AnimationPlayer _anim_player = null;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:99");
	}

	/// <summary>
	/// 这一层的层号（原版钱在战利品之上、白场之下）
	/// </summary>
	public override int z_layer()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:107");
	}

	/// <summary>
	/// 现在能不能被点：扇开中 / 下落中 / 停在草坪上都算（原版钱在收集前一直可点）
	/// </summary>
	public override bool can_be_picked()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:112");
	}

	/// <summary>
	/// 被点 / 被滑动到时：飞向钱袋
	/// </summary>
	public override void request_collect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:117");
	}

	#region 子类接口

	/// <summary>
	/// 面值（原版 `Coin::GetCoinValue()`：金币 5 / 银币 1 / 钻石 100）
	/// </summary>
	public virtual int coin_value()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:124");
	}

	/// <summary>
	/// 币种 id（日志 / 宿主分流用：`gold` / `silver` / `diamond`）
	/// </summary>
	public virtual StringName coin_kind()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:129");
	}

	/// <summary>
	/// 中文名（日志用）
	/// </summary>
	public virtual string coin_label()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:134");
	}

	/// <summary>
	/// 落地后停多久开始淡出（原版 `GetDisappearTime()`）
	/// </summary>
	public virtual float disappear_seconds()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:139");
	}

	/// <summary>
	/// 落地要不要补一声闷响（原版只给金币）
	/// </summary>
	public virtual bool plays_land_sound()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:144");
	}

	/// <summary>
	/// 建外观并把固有尺寸写进 `_size`（子类实现，装配时调）
	/// </summary>
	public virtual void build_face()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:149");
	}

	#endregion

	#region 装配

	/// <summary>
	/// 装配一枚「点开奖励扇出来」的币（**在 `add_child()` 之前调**）
	///
	/// [param bank_target] 收走时飞向哪（屏幕坐标，钱袋角落）。
	/// </summary>
	public void setup(Vector2 bank_target)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:158");
	}

	/// <summary>
	/// 装配一枚「掉在草坪上」的币（原版 `COIN_MOTION_COIN`，**在 `add_child()` 之前调**）
	///
	/// [param ground_y] 落地高度（屏幕坐标，宿主已按棋盘 80~521 钳过）；
	/// [param bounds] 左右的中心点允许范围（屏幕坐标；撞边按原版反弹）；
	/// [param with_arrow] 要不要挂拾取箭头（原版只给 2-1 的第一枚钱）。
	/// </summary>
	public void setup_ground(float ground_y, Rect2 bounds, Variant with_arrow = default)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:170");
	}

	/// <summary>
	/// 扇开：原版 `FanOutCoins()` 写进 `mVelX/mVelY` 的那个初速（px/tick，转成 px/秒）
	/// </summary>
	public void launch(Vector2 velocity)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:186");
	}

	/// <summary>
	/// 小推车换钱：原版 `COIN_MOTION_LAWNMOWER_COIN` 构造里直接 `Collect()`，不扇开
	/// </summary>
	public void collect_now()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:195");
	}

	#endregion

	#region 取用（宿主 / 探针）

	public int get_value()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:205");
	}

	public StringName get_kind()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:209");
	}

	public string get_label()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:213");
	}

	public State get_state()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:217");
	}

	/// <summary>
	/// 已经落地停在草坪上了（原版 `mHitGround`）
	/// </summary>
	public bool has_hit_ground()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:222");
	}

	#endregion

	#region 推进

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:228");
	}

	/// <summary>
	/// 原版 `UpdateFall()` 的非 `FROM_PRESENT` 分支：抛物线落下，撞墙反弹
	/// </summary>
	public void _fall_step(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:252");
	}

	/// <summary>
	/// 停在草坪上：原地等，到点淡出（原版 `GetDisappearTime()`）
	/// </summary>
	public void _idle_step(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:278");
	}

	/// <summary>
	/// 原版 `StartFade()`：最后 0.15 秒线性淡掉，淡完直接消失（不给钱）
	/// </summary>
	public void _start_fade()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:286");
	}

	/// <summary>
	/// 淡完 / 超时收走：原版 `Die()`（这一枚不算钱；释放由基类 `start_fade()` 收尾）
	/// </summary>
	public void _expire()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:294");
	}

	/// <summary>
	/// 原版 `UpdateCollected()` 的钱那一支：指数逼近钱袋，缩 / 淡按剩余距离
	/// </summary>
	public void _fly_step(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:303");
	}

	/// <summary>
	/// 原版 `ScoreCoin()`：进账后立刻 `Die()`（没有淡出）
	/// </summary>
	public void _score()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:309");
	}

	#endregion

	#region 拾取箭头

	/// <summary>
	/// 原版 `PARTICLE_COIN_PICKUP_ARROW`：一枚染成 (1, .9, .4) 的下箭头，挂在币中心上下浮动
	/// </summary>
	public void _add_pickup_arrow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:326");
	}

	/// <summary>
	/// y 走 `0 → 10 → 0`（1 秒一个来回，缓入缓出）
	/// </summary>
	public void _bob_arrow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:341");
	}

	#endregion

	#region 内部

	/// <summary>
	/// 挂一段「挂件动画」：原版三枚币都不是静态贴图，而是 `Coin::CoinInitialize()` 里
	/// 挂的 Reanimation（`REANIM_COIN_SILVER` / `REANIM_COIN_GOLD` / `REANIM_DIAMOND`）。
	/// 这里放 R2GA 转出来的场景（`Coin_silver` / `Coin_gold` / `Diamond`，场景里要有 `AnimLib`）。
	///
	/// **只摆位置、不在这里播**：`AnimationPlayer.play()` 要求节点已经入树，
	/// 而 `setup()` / `setup_ground()` 都在 `add_child()` 之前调，播放在 [method _ready] 里做。
	///
	/// [param face_size] 判定框（原版 `mWidth`/`mHeight`）；
	/// [param rate_min] / [param rate_max] 播放速率的随机区间（原版 `mAnimRate` 的随机，见调用方）。
	/// </summary>
	public void make_face_anim(string scene_path, Vector2 face_size, float rate_min = COIN_ANIM_RATE_MIN, float rate_max = COIN_ANIM_RATE_MAX)
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:359");
	}

	/// <summary>
	/// 原版 `CoinInitialize()` 的另一笔随机：`mAnimTime = RandRangeFloat(0, 0.99)` ——
	/// 一把币同时落地时不会整齐划一地转；转面 / 钻石这一段都在这里起播。
	/// </summary>
	public void _start_face_anim()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:380");
	}

	/// <summary>
	/// 原版 `UpdateCollected()` 的收走那一拍（点 / 扇开结束 / 推车 / 自动收集共用）
	/// </summary>
	public void _start_collect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/coin_base.gd:390");
	}

	#endregion
}
