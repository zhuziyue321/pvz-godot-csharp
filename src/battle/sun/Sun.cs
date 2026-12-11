using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一颗阳光：原版 `Coin` 里的 `COIN_SUN` 那一支（`Lawn/Coin.cpp`）。
///
/// 只负责这一颗自己的一生：
///   · **下落**：匀速（原版 `mVelY = 0.67` / tick，100 tick 每秒 → 67 px/s），落到 `mGroundY`；
///   · **停留**：落地后 `GetDisappearTime()` = 750 tick = 7.5 秒，超时淡出（`StartFade` 15 tick = 0.15 秒）；
///   · **点击 / 收走**：判定框 = 60x60 外扩 15（原版 `MouseHitTest`，**不随缩放变**），
///     点一下就从当前位置飞向卡槽（`UpdateCollected()`：每 tick 走掉剩余距离的 1/21，
///     到 8 px 内算入账，边飞边缩到 0.5 倍、边飞边淡到 0.35）；到点发 `collected(value)`。
///
/// 坐标口径：原版 `Coin` 的 `mPosX/mPosY` 是 **60x60 框的左上角**，reanim 原点在框中心
/// （`SetPosition(mPosX + 30, mPosY + 30)`）。本场景的根节点就是 reanim 原点，所以外部摆位、
/// 落点、入槽目标点都要加 [constant CENTER_OFFSET]。
///
/// 生成走 `SkySunSpawner`（判断白天 / 场景、随机横向与落点、计时都在那边），
/// 本类不自己计时生成，也不认识 `BattleManager` 与 HUD：只把「被点走」「飞到」两件事发出去。
///
/// 移植自 `src/battle/sun/sun.gd`（`extends DropItem`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Sun : DropItem
{
	/// <summary>
	/// 被点走 / 被自动收走的那一刻发一次（还在飞）：参数是这颗的价值
	///
	/// 入账方要先把这笔记进「在途」（原版 `CountSunBeingCollected()`），
	/// 这样点下去的那一拍卡面就能解灰、种子包也能拿起来 —— 不必等 0.x 秒飞到位。
	/// </summary>
	[Signal]
	public delegate void pickingEventHandler(int value);

	/// <summary>
	/// 飞到卡槽时发一次：参数是这颗的价值
	/// </summary>
	[Signal]
	public delegate void collectedEventHandler(int value);

	/// <summary>
	/// 画在所有行实体 / 粒子之上（`Suns` 层，见 <see cref="RenderLayers.WORLD_SUN"/>；行实体最高 296、粒子 1000）
	/// </summary>
	public const int Z_INDEX = RenderLayers.WORLD_SUN;

	/// <summary>
	/// 阳光面值（天降阳光 = 原版 `GetSunValue()` 的 `COIN_SUN` = 25）
	/// </summary>
	public const int DEFAULT_VALUE = 25;

	/// <summary>
	/// 默认倍率（原版 `GetSunScale()`：普通阳光 1.0 / 小阳光 0.5 / 大阳光 2.0）
	/// </summary>
	public const float DEFAULT_SCALE = 1.0f;

	/// <summary>
	/// 原版 60x60 框中心相对左上角的偏移；根节点是 reanim 原点，所以外部摆位要加它
	/// </summary>
	public static readonly Vector2 CENTER_OFFSET = new Vector2(30.0f, 30.0f);

	/// <summary>
	/// 点击框 = 60x60 框各边外扩 15（原版 `aExtraClickSize`，只给 `COIN_SUN`）；`_ready()` 交给
	/// 基类 `fit_hit_box()`。关键：原版判定框跟 `mWidth/mHeight` 走，**不随 `mScale` 变**，
	/// 所以向日葵刚冒出的阳光（0.4 倍）与将来的大阳光（2 倍）判定范围相同。
	/// 下落速度（原版每 tick 0.67 像素 × 100 tick/s）
	/// </summary>
	public const float FALL_SPEED = 67.0f;

	/// <summary>
	/// 原版逻辑帧率（100 tick/s）：植物产阳光的初速 / 加速度都是每 tick 口径
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 棋盘宽（原版 `BOARD_WIDTH`）：植物阳光的横向反弹边界
	/// </summary>
	public const float BOARD_WIDTH = 800.0f;

	/// <summary>
	/// 植物产阳光（原版 `COIN_MOTION_FROM_PLANT`）：向上初速 `-1.7 - Rand(1.7)` px/tick
	/// </summary>
	public const float POP_VEL_Y_BASE = -1.7f;

	public const float POP_VEL_Y_RANDOM = 1.7f;

	/// <summary>
	/// 横向初速 `-0.4 + Rand(0.8)` px/tick
	/// </summary>
	public const float POP_VEL_X_BASE = -0.4f;

	public const float POP_VEL_X_RANDOM = 0.8f;

	/// <summary>
	/// 抛物线加速度（每 tick +0.09）
	/// </summary>
	public const float POP_ACCEL_PER_TICK = 0.09f;

	/// <summary>
	/// 落地 y = 起点 + 15 + Rand(20)（原版 `mGroundY = mPosY + 15 + Rand(20)`）
	/// </summary>
	public const int POP_GROUND_MIN = 15;

	public const int POP_GROUND_MAX = 34;

	/// <summary>
	/// 起始缩放 0.4，每 tick 长大 0.02（长到 `sun_scale` 为止）
	/// </summary>
	public const float POP_START_SCALE = 0.4f;

	public const float POP_GROW_PER_TICK = 0.02f;

	/// <summary>
	/// 落地后停留多久开始淡出（原版 `GetDisappearTime()` = 750 tick）
	/// </summary>
	public const float LINGER_SECONDS = 7.5f;

	/// <summary>
	/// 到这个距离内算入账（原版 `mCollectionDistance &lt; 8.0`；钱的 12 在 `CoinBase`）
	/// 飞行缩放 / 透明度 / 每 tick 步长都在基类 `DropItem`
	/// </summary>
	public const float FLY_SCORE_DISTANCE = 8.0f;

	/// <summary>
	/// 收走音效（原版 `FOLEY_SUN`；pak 里没有同名 ogg，Dream 同样用 `points.ogg`）
	/// </summary>
	public const string PICK_SOUND = "res://pak/sounds/points.ogg";

	/// <summary>
	/// 这一颗的状态
	/// </summary>
	public enum State
	{
		FALLING,
		LANDED,
		COLLECTED,
		FADING,
		POPPING,
		DONE,
	}

	/// <summary>
	/// 面值（天降 25；小 / 大阳光以后由生成方传值）
	/// </summary>
	public int value = DEFAULT_VALUE;

	/// <summary>
	/// 这一颗的倍率（原版 `GetSunScale()`：视觉缩放与飞行缩放的基准，判定框不受它影响）
	/// </summary>
	public float sun_scale = DEFAULT_SCALE;

	/// <summary>
	/// 落地的 y（reanim 原点坐标；生成方写进 `begin_fall()`）
	/// </summary>
	private float _ground_y = 0.0f;

	/// <summary>
	/// 落地后停留多久开始淡出；&lt;= 0 = 不淡出、一直留着等玩家点（教程那颗，见 `begin_fall()`）
	/// </summary>
	private float _linger = LINGER_SECONDS;

	/// <summary>
	/// 飞到哪儿（卡槽附近的 reanim 原点坐标）
	/// </summary>
	private Vector2 _collect_target = Vector2.Zero;

	/// <summary>
	/// 当前状态
	/// </summary>
	private State _state = State.FALLING;

	/// <summary>
	/// 落地后还剩多久开始淡出
	/// </summary>
	private float _linger_left = LINGER_SECONDS;

	/// <summary>
	/// 植物产阳光的当前速度（px/s）与竖向加速度（px/s²）
	/// </summary>
	private Vector2 _vel = Vector2.Zero;

	private float _accel_y = 0.0f;

	public override void _Ready()
	{
		base._Ready();
		fit_hit_box(new Vector2(60.0f, 60.0f), 15.0f, 90.0f);
		SetProcess(true);
	}

	/// <summary>
	/// 这一颗的层号（原版 `Suns`，见 <see cref="RenderLayers.WORLD_SUN"/>）
	/// </summary>
	public override int z_layer()
	{
		return Z_INDEX;
	}

	/// <summary>
	/// 现在能不能被点：没被点走、没在收集 / 结束（淡出的 0.15 秒仍可点，原版同）
	/// </summary>
	public override bool can_be_picked()
	{
		return !is_picked() && _state != State.COLLECTED && _state != State.DONE;
	}

	/// <summary>
	/// 被点 / 被滑动到时：飞向卡槽
	/// </summary>
	public override void request_collect()
	{
		_start_collect();
	}

	#region 装配

	/// <summary>
	/// 生成方在 `add_child()` 之前调用：面值 + 卡槽目标点 + 倍率
	/// </summary>
	public void setup(int sun_value, Vector2 collect_target, float spawn_scale = DEFAULT_SCALE)
	{
		value = Mathf.Max(sun_value, 1);
		_collect_target = collect_target;
		sun_scale = Mathf.Max(spawn_scale, 0.01f);
		Scale = Vector2.One * sun_scale;
	}

	/// <summary>
	/// 开始下落：从当前 y 匀速落到 [param ground_y]（reanim 原点坐标）
	///
	/// [param linger_seconds] = 落地后停留多久开始淡出；传 `&lt;= 0` 就**不淡出**，一直留着等玩家点。
	/// 只有教程那颗这么用（`SkySunSpawner.spawn_tutorial()`）：教程流程是「等玩家收走这颗」的线性 await，
	/// 阳光自己淡出就等于把进度卡死 —— 原版那颗也是 750 tick 后消失，但原版进程不等它，这里必须留住。
	/// </summary>
	public void begin_fall(float ground_y, float linger_seconds = LINGER_SECONDS)
	{
		_ground_y = ground_y;
		_linger = linger_seconds;
		_linger_left = _linger;
		_state = State.FALLING;
	}

	/// <summary>
	/// 联机客户端用：直接落在房主给的位置（不跑下落 / 弹跳 tween，立即可点）
	///
	/// 位置每帧由快照覆盖，所以这里只把状态摆成「已落地 + 开始淡出计时」，
	/// 免得客户端自己跑一条和房主不同步的时间轴（Dream 也是"位置归快照管"）。
	/// </summary>
	public void begin_remote_landed()
	{
		_ground_y = Position.Y;
		_linger = LINGER_SECONDS;
		_linger_left = _linger;
		Scale = Vector2.One * sun_scale;
		_state = State.LANDED;
	}

	/// <summary>
	/// 植物产阳光：从当前位置向上冒一下再落回（原版 `COIN_MOTION_FROM_PLANT`）
	///
	/// 位置由调用方写成「阳光根节点」坐标（植物组件按 `(30, 30)` 偏移算好）。
	/// </summary>
	public void begin_pop()
	{
		_ground_y = Position.Y + (float)GD.RandRange(POP_GROUND_MIN, POP_GROUND_MAX);
		_vel = new Vector2(
			(POP_VEL_X_BASE + (float)GD.Randf() * POP_VEL_X_RANDOM) * TICKS_PER_SECOND,
			(POP_VEL_Y_BASE - (float)GD.Randf() * POP_VEL_Y_RANDOM) * TICKS_PER_SECOND);
		_accel_y = POP_ACCEL_PER_TICK * TICKS_PER_SECOND * TICKS_PER_SECOND;
		Scale = Vector2.One * (POP_START_SCALE * sun_scale);
		_state = State.POPPING;
		_linger_left = LINGER_SECONDS;
	}

	#endregion

	#region 取用（探针 / 调试用）

	public int get_value()
	{
		return value;
	}

	public State get_state()
	{
		return _state;
	}

	/// <summary>
	/// 落地后会不会淡出（教程阳光 `linger &lt;= 0` = 不淡出、等玩家自己点）
	///
	/// 只读：自动收集（`AutoCollector`）靠它区分「普通阳光」与「教程那颗」。
	/// </summary>
	public bool will_fade()
	{
		return _linger > 0.0f;
	}

	#endregion

	/// <summary>
	/// 落地后的消失计时要不要先停住（原版 `Coin.cpp:618`：坚不可摧摆阵态不涨
	/// `mDisappearCounter`，按「开始进攻」之后才接着走）
	///
	/// 由宿主挂：单机 / 房主在坚不可摧里挂，其余关卡与联机客户端不挂（null）。
	/// </summary>
	public static System.Func<bool> linger_hold_gate = null;

	public override void _Process(double delta)
	{
		var d = (float)delta;
		switch (_state)
		{
			case State.FALLING:
				Position = new Vector2(Position.X, Mathf.Min(Position.Y + FALL_SPEED * d, _ground_y));
				if (Position.Y >= _ground_y)
				{
					_state = State.LANDED;
					_linger_left = _linger;
				}
				break;
			case State.POPPING:
				_drive_pop(d);
				break;
			case State.LANDED:
				// `_linger <= 0`（教程阳光）= 不淡出，等玩家自己点；
				// 坚不可摧摆阵态由 `linger_hold_gate()` 把计时停住（原版那颗也一直留着）
				if (_linger > 0.0f && (linger_hold_gate == null || !linger_hold_gate()))
				{
					_linger_left -= d;
					if (_linger_left <= 0.0f)
					{
						_fade_out();
					}
				}
				break;
			case State.COLLECTED:
				_drive_collected(d);
				break;
			default:
				break;
		}
	}

	/// <summary>
	/// 植物阳光的抛物线：竖直加速、横向撞边反弹、边长边长大
	/// </summary>
	public void _drive_pop(float delta)
	{
		_vel.Y += _accel_y * delta;
		Position += _vel * delta;
		if (Position.X < CENTER_OFFSET.X)
		{
			Position = new Vector2(CENTER_OFFSET.X, Position.Y);
			_vel.X = Mathf.Abs(_vel.X);
		}
		else if (Position.X > BOARD_WIDTH - CENTER_OFFSET.X)
		{
			Position = new Vector2(BOARD_WIDTH - CENTER_OFFSET.X, Position.Y);
			_vel.X = -Mathf.Abs(_vel.X);
		}
		var grew = Mathf.Min(Scale.X + POP_GROW_PER_TICK * TICKS_PER_SECOND * delta, sun_scale);
		Scale = Vector2.One * grew;
		if (Position.Y < _ground_y)
		{
			return;
		}
		Position = new Vector2(Position.X, _ground_y);
		_vel = Vector2.Zero;
		_state = State.LANDED;
		_linger_left = LINGER_SECONDS;
	}

	/// <summary>
	/// 飞向卡槽：指数逼近，同时按距离缩 / 淡（缩放再乘这一颗自己的倍率）
	///
	/// 原版没有固定时长：远的飞得久一点（300 px 约 0.74 秒，100 px 约 0.52 秒）。
	/// </summary>
	public void _drive_collected(float delta)
	{
		var distance = fly_step(_collect_target, delta, sun_scale);
		if (distance < FLY_SCORE_DISTANCE)
		{
			_finish_collect();
		}
	}

	/// <summary>
	/// 过关时自动收走（原版 `Coin::TryAutoCollectAfterLevelAward()`：一样出收集音、一样飞）
	/// </summary>
	public void auto_collect()
	{
		_start_collect();
	}

	public void _start_collect()
	{
		if (is_picked() || _state == State.COLLECTED || _state == State.DONE)
		{
			return;
		}
		// 淡出中也能被点走（原版 `Collect()` 只挡 `mDead`）：掐掉淡出、恢复不透明再飞
		cancel_fade();
		mark_picked();
		_state = State.COLLECTED;
		play_sfx(PICK_SOUND);
		EmitSignal(SignalName.picking, value);
	}

	/// <summary>
	/// 飞到卡槽：入账（交给生成方）后立刻消失（原版 `ScoreCoin()` → `Die()`，没有淡出）
	/// </summary>
	public void _finish_collect()
	{
		if (_state != State.COLLECTED)
		{
			return;
		}
		_state = State.DONE;
		EmitSignal(SignalName.collected, value);
		CoreEvents.emit(CoreEvents.BATTLE_SUN_COLLECTED, new GodotDictionary
		{
			{ "value", value },
			{ "position", GlobalPosition },
		});
		QueueFree();
	}

	/// <summary>
	/// 超时：原版先淡 15 tick 再 `Die()`；淡化只是视觉，判定框这期间仍然有效
	/// </summary>
	public void _fade_out()
	{
		if (_state == State.FADING)
		{
			return;
		}
		_state = State.FADING;
		start_fade(FADE_SECONDS);
	}
}
