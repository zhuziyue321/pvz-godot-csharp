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
	/// 压在战利品之上，仍让开白场（见 <see cref="RenderLayers.UI_COIN"/>）
	/// </summary>
	public const int Z_INDEX = RenderLayers.UI_COIN;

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
	/// 联机客户端：这一枚只是房主那枚的画面镜像 —— 不跑物理、不淡出、不入账
	///
	/// 位置由快照每拍给（[method NetplaySnapshot 的 _apply_coins]）；点它走 `DropItem.collect_gate`
	/// 把坐标交上去，真正进账在房主那边。跟 `Bullet.puppet` 是同一套分工。
	/// </summary>
	public bool puppet = false;

	/// <summary>
	/// 转面动画（金币 / 银币才有；钻石的动画在自己那个场景里）
	/// </summary>
	private AnimationPlayer _anim_player = null;

	public override void _Ready()
	{
		base._Ready();
		SetProcess(_armed);
		set_button_enabled(_armed);
		_start_face_anim();
	}

	/// <summary>
	/// 这一层的层号（原版钱在战利品之上、白场之下）
	/// </summary>
	public override int z_layer()
	{
		return Z_INDEX;
	}

	/// <summary>
	/// 现在能不能被点：扇开中 / 下落中 / 停在草坪上都算（原版钱在收集前一直可点）
	/// </summary>
	public override bool can_be_picked()
	{
		return !is_picked() && (_state == State.FAN || _state == State.FALL || _state == State.IDLE);
	}

	/// <summary>
	/// 被点 / 被滑动到时：飞向钱袋
	/// </summary>
	public override void request_collect()
	{
		// 镜像不自作主张进账：它该走 collect_gate（联机上传），漏到这里就当没点
		if (puppet)
		{
			return;
		}
		play_sfx(pick_sound());
		_start_collect();
	}

	#region 子类接口

	/// <summary>
	/// 面值（原版 `Coin::GetCoinValue()`：金币 5 / 银币 1 / 钻石 100）
	/// </summary>
	public virtual int coin_value()
	{
		return 1;
	}

	/// <summary>
	/// 币种 id（日志 / 宿主分流用：`gold` / `silver` / `diamond`）
	/// </summary>
	public virtual StringName coin_kind()
	{
		return "coin";
	}

	/// <summary>
	/// 中文名（日志用）
	/// </summary>
	public virtual string coin_label()
	{
		return "钱币";
	}

	/// <summary>
	/// 落地后停多久开始淡出（原版 `GetDisappearTime()`）
	/// </summary>
	public virtual float disappear_seconds()
	{
		return DISAPPEAR_SECONDS;
	}

	/// <summary>
	/// 落地要不要补一声闷响（原版只给金币）
	/// </summary>
	public virtual bool plays_land_sound()
	{
		return false;
	}

	/// <summary>
	/// 被点走时响什么（原版 `Coin::PlayCollectSound()`：金币 / 银币 `FOLEY_COIN`、
	/// 钻石 `SOUND_DIAMOND`、可用种子包 `SOUND_SEEDLIFT`…）。默认是钱的 `FOLEY_COIN`。
	/// </summary>
	public virtual string pick_sound()
	{
		return PICK_SOUND;
	}

	/// <summary>
	/// 建外观并把固有尺寸写进 `_size`（子类实现，装配时调）
	/// </summary>
	public virtual void build_face()
	{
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
		_target = bank_target;
		_value = coin_value();
		build_face();
		fit_hit_box(_size, 0.0f, HIT_MIN_SIZE);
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
		_value = coin_value();
		build_face();
		fit_hit_box(_size, 0.0f, HIT_MIN_SIZE);
		_ground_y = ground_y;
		_bounds = bounds;
		var want_arrow = with_arrow.VariantType != Variant.Type.Nil && with_arrow.AsBool();
		// 原版：`mVelY = -3 - Rand(2)`、`mVelX = -0.5 + Rand(1)`（px/tick → px/s）
		_velocity = new Vector2((float)GD.RandRange(-0.5, 0.5), -3.0f - (float)GD.RandRange(0.0, 2.0)) * TICK_RATE;
		// 原版 `GetDisappearTime()`：钻石 / 挂了拾取箭头的钱停 15 秒，其余 7.5 秒
		_disappear_left = want_arrow ? DISAPPEAR_DIAMOND_SECONDS : disappear_seconds();
		_needs_arrow = want_arrow;
		_state = State.FALL;
		_armed = true;
	}

	/// <summary>
	/// 是从奖励里扇出来的（原版 `COIN_MOTION_FROM_PRESENT`）：换批的
	/// `TryAutoCollectAfterLevelAward()` 不收这种，要玩家自己点
	/// </summary>
	public bool from_present = false;

	/// <summary>
	/// 扇开：原版 `FanOutCoins()` 写进 `mVelX/mVelY` 的那个初速（px/tick，转成 px/秒）
	/// </summary>
	public void launch(Vector2 velocity)
	{
		from_present = true;
		_velocity = velocity * TICK_RATE;
		_state = State.FAN;
		_armed = true;
		set_button_enabled(true);
		SetProcess(true);
	}

	/// <summary>
	/// 小推车换钱：原版 `COIN_MOTION_LAWNMOWER_COIN` 构造里直接 `Collect()`，不扇开
	/// </summary>
	public void collect_now()
	{
		_state = State.FLY;
		_armed = true;
		set_button_enabled(false);
		SetProcess(true);
		_start_collect();
	}

	/// <summary>
	/// 装配一枚「联机镜像」的币（**在 `add_child()` 之前调**）：只建外观与点击框，不摆落点
	///
	/// 外观 / 转面动画照常起播（看着和房主那一枚一样），但 [member puppet] 一支的 `_Process`
	/// 直接早退，所以不落、不淡、不进账。
	/// </summary>
	public void setup_puppet()
	{
		_value = coin_value();
		build_face();
		fit_hit_box(_size, 0.0f, HIT_MIN_SIZE);
		_state = State.IDLE;
		puppet = true;
		_armed = true;
	}

	#endregion

	#region 取用（宿主 / 探针）

	public int get_value()
	{
		return _value;
	}

	public StringName get_kind()
	{
		return coin_kind();
	}

	public string get_label()
	{
		return coin_label();
	}

	public State get_state()
	{
		return _state;
	}

	/// <summary>
	/// 已经落地停在草坪上了（原版 `mHitGround`）
	/// </summary>
	public bool has_hit_ground()
	{
		return _state == State.IDLE || _state == State.FLY;
	}

	#endregion

	#region 推进

	public override void _Process(double delta)
	{
		var d = (float)delta;
		if (d <= 0.0f || puppet)
		{
			// 镜像的位置由快照给：落 / 淡 / 收集一律不在本端跑
			return;
		}
		_age += d;
		// 原版 `Coin::Update()`：`mFadeCount != 0` 时只走淡出，压过抛落 / 收集
		if (is_fading())
		{
			return;
		}
		switch (_state)
		{
			case State.FAN:
				Position += _velocity * d;
				_velocity *= Mathf.Pow(FAN_FRICTION, d * TICK_RATE);
				if (_age >= FAN_SECONDS)
				{
					_start_collect();
				}
				break;
			case State.FALL:
				_fall_step(d);
				break;
			case State.IDLE:
				_idle_step(d);
				break;
			case State.FLY:
				_fly_step(d);
				break;
			default:
				break;
		}
	}

	/// <summary>
	/// 原版 `UpdateFall()` 的非 `FROM_PRESENT` 分支：抛物线落下，撞墙反弹
	/// </summary>
	public void _fall_step(float delta)
	{
		if (Position.Y + _velocity.Y * delta < _ground_y)
		{
			Position += _velocity * delta;
			_velocity.Y += GROUND_GRAVITY * TICK_RATE * TICK_RATE * delta;
			if (_bounds.Size.X > 0.0f)
			{
				if (Position.X > _bounds.End.X)
				{
					Position = new Vector2(_bounds.End.X, Position.Y);
					_velocity.X = -(WALL_BOUNCE_MIN + (float)GD.Randf() * (WALL_BOUNCE_MAX - WALL_BOUNCE_MIN))
						* TICK_RATE;
				}
				else if (Position.X < _bounds.Position.X)
				{
					Position = new Vector2(_bounds.Position.X, Position.Y);
					_velocity.X = (WALL_BOUNCE_MIN + (float)GD.Randf() * (WALL_BOUNCE_MAX - WALL_BOUNCE_MIN))
						* TICK_RATE;
				}
			}
			return;
		}
		// 落地：钉在草坪高度，金币补一声闷响（原版 `PlayGroundSound()` 只给金币）
		Position = new Vector2(Mathf.Round(Position.X), _ground_y);
		_state = State.IDLE;
		_bob_arrow();
		if (plays_land_sound())
		{
			play_sfx(LAND_SOUND);
		}
		if (_needs_arrow)
		{
			_add_pickup_arrow();
		}
	}

	/// <summary>
	/// 停在草坪上：原地等，到点淡出（原版 `GetDisappearTime()`）
	/// </summary>
	public void _idle_step(float delta)
	{
		_bob_arrow();
		_disappear_left -= delta;
		if (_disappear_left <= 0.0f)
		{
			_start_fade();
		}
	}

	/// <summary>
	/// 原版 `StartFade()`：最后 0.15 秒线性淡掉，淡完直接消失（不给钱）
	/// </summary>
	public void _start_fade()
	{
		if (is_fading())
		{
			return;
		}
		set_button_enabled(false);
		start_fade(FADE_SECONDS, Callable.From(_expire));
	}

	/// <summary>
	/// 淡完 / 超时收走：原版 `Die()`（这一枚不算钱；释放由基类 `start_fade()` 收尾）
	/// </summary>
	public void _expire()
	{
		if (_state == State.DONE)
		{
			return;
		}
		_state = State.DONE;
		SetProcess(false);
		EmitSignal(SignalName.expired);
	}

	/// <summary>
	/// 原版 `UpdateCollected()` 的钱那一支：指数逼近钱袋，缩 / 淡按剩余距离
	/// </summary>
	public void _fly_step(float delta)
	{
		if (fly_step(_target, delta) < SCORE_DISTANCE)
		{
			_score();
		}
	}

	/// <summary>
	/// 原版 `ScoreCoin()`：进账后立刻 `Die()`（没有淡出）
	/// </summary>
	public void _score()
	{
		if (_state == State.DONE)
		{
			return;
		}
		_state = State.DONE;
		SetProcess(false);
		EmitSignal(SignalName.scored, _value);
		CoreEvents.emit(CoreEvents.BATTLE_COIN_COLLECTED, new GodotDictionary
		{
			{ "value", _value },
			{ "kind", get_kind() },
			{ "position", GlobalPosition },
		});
		QueueFree();
	}

	#endregion

	#region 拾取箭头

	/// <summary>
	/// 原版 `PARTICLE_COIN_PICKUP_ARROW`：一枚染成 (1, .9, .4) 的下箭头，挂在币中心上下浮动
	/// </summary>
	public void _add_pickup_arrow()
	{
		if (_arrow != null && IsInstanceValid(_arrow))
		{
			return;
		}
		var texture = AssetRegistry.get_texture(ARROW_TEXTURE);
		if (texture == null)
		{
			return;
		}
		_arrow = new Sprite2D
		{
			Name = "PickupArrow",
			Texture = texture,
			Modulate = ARROW_TINT,
			ZIndex = 1,
		};
		AddChild(_arrow);
	}

	/// <summary>
	/// y 走 `0 → 10 → 0`（1 秒一个来回，缓入缓出）
	/// </summary>
	public void _bob_arrow()
	{
		if (_arrow == null || !IsInstanceValid(_arrow))
		{
			return;
		}
		var phase = Mathf.PosMod(_age, ARROW_PERIOD_SECONDS) / ARROW_PERIOD_SECONDS;
		_arrow.Position = new Vector2(_arrow.Position.X, ARROW_BOB * 0.5f * (1.0f - Mathf.Cos(Mathf.Tau * phase)));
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
		_size = face_size;
		var instance = AssetRegistry.instantiate(scene_path);
		var face = instance as Node2D;
		if (face == null)
		{
			Log.Error($"钱币：挂件动画场景实例化失败（{scene_path}）");
			if (instance != null)
			{
				instance.Free();
			}
			return;
		}
		face.Name = "Face";
		AddChild(face);
		_anim_player = face.GetNodeOrNull<AnimationPlayer>("AnimLib");
		if (_anim_player == null)
		{
			Log.Error($"钱币：挂件动画场景里没有 AnimLib（{scene_path}）");
			return;
		}
		_anim_player.SpeedScale = (float)GD.RandRange(rate_min, rate_max);
	}

	/// <summary>
	/// 挂一张静态贴图当币面（礼盒这种原版不是 reanim 的掉落物用）
	/// </summary>
	public void make_face_texture(string texture_path, Vector2 face_size)
	{
		_size = face_size;
		var texture = AssetRegistry.get_texture(texture_path);
		if (texture == null)
		{
			Log.Error($"钱币：贴图读不到（{texture_path}）");
			return;
		}
		var face = new Sprite2D { Name = "Face", Texture = texture };
		AddChild(face);
	}

	/// <summary>
	/// 原版 `CoinInitialize()` 的另一笔随机：`mAnimTime = RandRangeFloat(0, 0.99)` ——
	/// 一把币同时落地时不会整齐划一地转；转面 / 钻石这一段都在这里起播。
	/// </summary>
	public void _start_face_anim()
	{
		if (_anim_player == null || !IsInstanceValid(_anim_player))
		{
			return;
		}
		_anim_player.Play(COIN_ANIM);
		var length = _anim_player.CurrentAnimationLength;
		if (length > 0.0f)
		{
			_anim_player.Seek((float)GD.Randf() * length, true);
		}
	}

	/// <summary>
	/// 原版 `UpdateCollected()` 的收走那一拍（点 / 扇开结束 / 推车 / 自动收集共用）
	/// </summary>
	public void _start_collect()
	{
		if (_state == State.DONE)
		{
			return;
		}
		cancel_fade();
		_state = State.FLY;
		mark_picked();
		set_button_enabled(false);
		_velocity = Vector2.Zero;
		// 原版转收集那一拍还会让钱袋亮一次（`Board::ShowCoinBank()`），宿主在 `scored` 里做
	}

	#endregion
}
