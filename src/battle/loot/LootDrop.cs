using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 关卡结束时掉在草坪上的战利品（原版 `Coin` 的关卡奖励那几支：`Coin::IsLevelAward()`）。
///
/// 一件战利品只负责自己的一生，业务（掉什么 / 入账 / 结算）全归宿主：
///   1. **掉落**：原版 `COIN_MOTION_COIN` —— 先向上弹（`mVelY = -3 ~ -5` 每 tick），
///      重力 `0.15` 每 tick 拉回来，落到 `落点 + 45 + rand(20)`（奖励再 -30，夹 80..521），
///      横向带一点随机速度、撞到草坪两边反弹；
///   2. **停留**：周期闪光（`Coin::Draw()` 的 `GetFlashingColor(mCoinAge, 75)`：半周期 75 tick，
///      灰度在 55/255 与 1 之间来回）+ 头顶拾取光效（原版 `PARTICLE_AWARD_PICKUP_ARROW`：
///      `IMAGE_AWARDPICKUPGLOW` 柔光呼吸 + `IMAGE_DOWNARROW` 下箭头上下浮动）；
///      **不会自己消失**（原版奖励不在消失计时里）；
///   3. **点击**：立刻 `picked` 交给宿主（入账 / 散钱 / 开始淡出），自己按原版
///      `Coin::UpdateCollected()` 飞向棋盘 `(400, 200)`：位置 350 tick、缩放 400 tick 到 2 倍，
///      到了就**停在中心**——原版这一段没有 `Die()`，奖励要等 600 tick 的白场把他连棋盘一起
///      盖掉；所以本类也**不自己 `queue_free()`**，跟着场景一起被释放。
///
/// 坐标口径：本节点挂在 `UILayer`（屏幕坐标），原点 = 战利品中心；
/// 物理仍按原版板坐标算（宿主传 [member board_rect] = 800x600 在屏幕上的矩形）。
///
/// 战利品图标由宿主建好传进来（贴图类 / 种子包的植物卡面），本类不认识植物与注册表。
///
/// 移植自 `src/battle/loot/loot_drop.gd`（`extends DropItem`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class LootDrop : DropItem
{
	/// <summary>
	/// 点开（`Coin::Collect()` 那一拍）：参数是这件战利品的定义
	/// </summary>
	[Signal]
	public delegate void pickedEventHandler(LootDef def);

	/// <summary>
	/// 与手持物（4092）/ 全屏面板（4096）之间的层号：战利品压住手持物，让给结算面板
	/// </summary>
	public const int Z_INDEX = 4093;

	/// <summary>
	/// 原版 tick 频率（`Coin::Update()` 100 次/秒）在基类 `DropItem.TICK_RATE`
	/// 原版 `COIN_MOTION_COIN` 的竖直初速（每 tick，向上）与重力
	/// </summary>
	public const float VEL_Y_MIN = -5.0f;

	public const float VEL_Y_MAX = -3.0f;

	public const float GRAVITY = 0.15f;

	/// <summary>
	/// 原版横向初速 `-0.5 + rand(1.0)`（每 tick）
	/// </summary>
	public const float VEL_X_HALF = 0.5f;

	/// <summary>
	/// 落地高度：`mGroundY = mPosY + 45 + Rand(20)`，奖励类再 -30
	/// </summary>
	public const float GROUND_OFFSET = 45.0f;

	public const float GROUND_RAND = 20.0f;

	public const float GROUND_LIFT = 30.0f;

	/// <summary>
	/// 落地的板坐标夹取范围（原版 `mGroundY` 夹 80..521）
	/// </summary>
	public const float GROUND_MIN = 80.0f;

	public const float GROUND_MAX = 521.0f;

	/// <summary>
	/// 闪光半周期（`GetFlashingColor(mCoinAge, 75)`：0.75 秒一个来回）
	/// </summary>
	public const float FLASH_HALF_SECONDS = 0.75f;

	public const float FLASH_MIN = (55.0f / 255.0f);

	/// <summary>
	/// 点开后飞向棋盘中心：位置 350 tick（3.5 s）走 `CURVE_EASE_OUT`，
	/// 缩放 400 tick（4 s）走 `CURVE_EASE_IN_OUT`，1.01→2.0（原版 `mDisappearCounter` 0→350 / 0→400）
	/// </summary>
	public const float FLY_MOVE_SECONDS = 3.5f;

	public const float FLY_SCALE_SECONDS = 4.0f;

	public const float FLY_SCALE_START = 1.01f;

	public const float FLY_SCALE_END = 2.0f;

	/// <summary>
	/// 点击框的最小边长与图标外的留白（原版 `MouseHitTest()` 用 `mWidth/mHeight` + `aExtraClickSize`）
	/// </summary>
	public const float HIT_MIN_SIZE = 100.0f;

	public const float HIT_PADDING = 16.0f;

	/// <summary>
	/// 头顶拾取光效（原版 `PARTICLE_AWARD_PICKUP_ARROW`）：一圈柔光 + 一个上下浮动的下箭头
	/// </summary>
	public const string GLOW_TEXTURE = "res://pak/particles/AwardPickupGlow.png";

	public const float GLOW_ALPHA_MIN = 0.35f;

	public const float GLOW_ALPHA_MAX = 0.7f;

	public const float GLOW_PERIOD = 1.0f;

	/// <summary>
	/// 下箭头（`IMAGE_DOWNARROW`）：原版那个发射器给它染 (1, .9, .4)，y 走 `0 → 10 → 0`
	/// </summary>
	public const string ARROW_TEXTURE = "res://pak/particles/DownArrow.png";

	public static readonly Color ARROW_TINT = new Color(1.0f, 0.9f, 0.4f);

	public const float ARROW_GAP = 10.0f;

	public const float ARROW_BOB = 10.0f;

	public const float ARROW_PERIOD = 1.0f;

	/// <summary>
	/// 这一件的状态
	/// </summary>
	public enum State
	{
		DROPPING,
		LANDED,
		FLYING,
		DONE,
	}

	/// <summary>
	/// 这件战利品的数据（宿主在 `setup()` 里给）
	/// </summary>
	private LootDef _def = null;

	/// <summary>
	/// 落地后画的那个图标（贴图类由本类建；种子包类是宿主传进来的整张卡面）
	/// </summary>
	private CanvasItem _icon = null;

	/// <summary>
	/// 图标的固有缩放（飞走时整体再乘 `FLY_SCALE_*` 那一段）
	/// </summary>
	private Vector2 _icon_final_scale = Vector2.One;

	/// <summary>
	/// 落地 / 飞行用的板坐标矩形（屏幕坐标；宿主给 800x600 那块）
	/// </summary>
	private Rect2 _board_rect = new Rect2();

	/// <summary>
	/// 当前状态
	/// </summary>
	private State _state = State.DROPPING;

	/// <summary>
	/// 是否已经点过（防连点 / 防重复结算）
	/// </summary>
	private bool _clicked = false;

	/// <summary>
	/// 已经活了多少秒（原版 `mCoinAge`，闪光相位用它）
	/// </summary>
	private float _age = 0.0f;

	/// <summary>
	/// 落地的屏幕 y
	/// </summary>
	private float _ground_y = 0.0f;

	/// <summary>
	/// 速度（px/秒；装配时由原版的 px/tick 换过来）
	/// </summary>
	private Vector2 _velocity = Vector2.Zero;

	/// <summary>
	/// 头顶光效
	/// </summary>
	private Sprite2D _glow = null;

	/// <summary>
	/// 头顶下箭头（原版那个上下浮动的发射器）
	/// </summary>
	private Sprite2D _arrow = null;

	private float _arrow_base_y = 0.0f;

	/// <summary>
	/// 飞向哪儿（屏幕坐标，通常是棋盘中心）
	/// </summary>
	private Vector2 _fly_target = Vector2.Zero;

	/// <summary>
	/// 飞行起点 / 终点（原版 `mCollectX/mCollectY` → `aDestX/aDestY`）
	/// </summary>
	private Vector2 _fly_from = Vector2.Zero;

	private Vector2 _fly_to = Vector2.Zero;

	public override void _Ready()
	{
		base._Ready();
		set_button_enabled(false);
		SetProcess(false);
	}

	/// <summary>
	/// 这一件的层号（压住手持物 4092，让给结算面板 4095）
	/// </summary>
	public override int z_layer()
	{
		return Z_INDEX;
	}

	/// <summary>
	/// 现在能不能被点：已经落地、还没点过
	/// </summary>
	public override bool can_be_picked()
	{
		return !_clicked && _state == State.LANDED;
	}

	/// <summary>
	/// 被点 / 被滑动到时：通知宿主入账，自己飞向棋盘中心
	/// </summary>
	public override void request_collect()
	{
		_collect();
	}

	#region 装配

	/// <summary>
	/// 装配一件战利品（**在 `add_child()` 之前调**）：
	///
	/// [param def] 战利品定义；[param icon] 落地与飞行时显示的节点（贴图类传 null，本类自己建贴图）；
	/// [param board_rect] 棋盘 800x600 在屏幕上的矩形（物理 / 飞行目标都按它算）。
	/// 返回 false = 这一件建不起来（宿主只记日志、直接结算）。
	/// </summary>
	public bool setup(LootDef def, CanvasItem icon, Rect2 board_rect)
	{
		if (def == null)
		{
			Log.Error("战利品：定义为空，掉落物没有建出来");
			return false;
		}
		_def = def;
		_board_rect = board_rect;
		var slot = GetNodeOrNull<Node2D>("IconSlot");
		if (slot == null)
		{
			Log.Error("战利品：场景缺 IconSlot，掉落物没有建出来");
			return false;
		}
		_icon = icon;
		if (_icon == null)
		{
			_icon = _make_texture_icon(def);
		}
		if (_icon != null)
		{
			_icon_final_scale = _icon_scale();
			_icon.Visible = true;
			// 宿主可能已经把图标挂在自己身上（种子包卡面要先进树才能装配），这里统一挪进槽里
			Node parent = _icon.GetParent();
			if (parent != null)
			{
				parent.RemoveChild(_icon);
			}
			slot.AddChild(_icon);
		}
		_resize_hit_box();
		_fly_target = _board_rect.Position + new Vector2(400.0f, 200.0f);
		if (def.glow)
		{
			_make_glow();
		}
		return true;
	}

	/// <summary>
	/// 开始下落：节点站在 [param spawn]（屏幕坐标），按原版 `COIN_MOTION_COIN` 起跳
	/// </summary>
	public void begin_drop(Vector2 spawn)
	{
		Position = spawn;
		_velocity = new Vector2(
			_randf_range(-VEL_X_HALF, VEL_X_HALF),
			_randf_range(VEL_Y_MIN, VEL_Y_MAX)) * TICK_RATE;
		float ground = spawn.Y + GROUND_OFFSET + GD.Randf() * GROUND_RAND - GROUND_LIFT;
		float top = _board_rect.Position.Y + GROUND_MIN;
		float bottom = _board_rect.Position.Y + GROUND_MAX;
		_ground_y = Mathf.Clamp(ground, Mathf.Min(top, bottom), Mathf.Max(top, bottom));
		_state = State.DROPPING;
		SetProcess(true);
	}

	/// <summary>
	/// 点击框跟着图标大小走（原版 `MouseHitTest()` 拿 `mWidth/mHeight` + 额外留白）
	///
	/// `setup()` 在入树之前调，基类 `fit_hit_box()` 自己查一次 `Button`，所以这里不用等 `_ready()`。
	/// </summary>
	public void _resize_hit_box()
	{
		fit_hit_box(_size(), HIT_PADDING, HIT_MIN_SIZE);
	}

	/// <summary>
	/// 头顶光效：一张居中柔光（明暗呼吸）+ 一个下箭头（上下浮动 0→10→0）
	///
	/// 照 `AwardPickupArrow.xml` 的两个发射器：光效固定、箭头 1 秒一个来回。
	/// </summary>
	public void _make_glow()
	{
		var slot = GetNodeOrNull<Node2D>("IconSlot");
		if (slot == null)
		{
			return;
		}
		Texture2D texture = AssetRegistry.get_texture(GLOW_TEXTURE);
		if (texture != null)
		{
			_glow = new Sprite2D();
			_glow.Name = "PickupGlow";
			_glow.Texture = texture;
			_glow.ZIndex = -1;
			_glow.Modulate = new Color(1.0f, 1.0f, 1.0f, GLOW_ALPHA_MIN);
			slot.AddChild(_glow);
		}
		Texture2D arrow_texture = AssetRegistry.get_texture(ARROW_TEXTURE);
		if (arrow_texture == null)
		{
			return;
		}
		_arrow = new Sprite2D();
		_arrow.Name = "PickupArrow";
		_arrow.Texture = arrow_texture;
		_arrow.Modulate = ARROW_TINT;
		_arrow.ZIndex = 1;
		// 原版的发射点在图上方（`mPosY + mHeight/2 - 60`），这里按图标尺寸顶到图顶外留一点缝
		Vector2 size = _size();
		_arrow_base_y = -size.Y * 0.5f - ARROW_GAP - arrow_texture.GetHeight() * 0.5f;
		_arrow.Position = new Vector2(0.0f, _arrow_base_y);
		slot.AddChild(_arrow);
	}

	#endregion

	#region 推进

	/// <summary>
	/// 每帧按秒推进：下落 → 落地（闪光 / 光效）→ 点开后飞行
	/// </summary>
	public override void _Process(double delta)
	{
		float dt = (float)delta;
		if (dt <= 0.0f)
		{
			return;
		}
		_age += dt;
		switch (_state)
		{
			case State.DROPPING:
				_step_drop(dt);
				break;
			case State.LANDED:
				_update_flash();
				break;
		}
	}

	/// <summary>
	/// 原版 `Coin::UpdateFall()`：先按速度走一步，再按重力加速；到地面就落地
	/// </summary>
	public void _step_drop(float delta)
	{
		Position += _velocity * delta;
		_velocity.Y += GRAVITY * TICK_RATE * TICK_RATE * delta;
		_step_bounce();
		if (_velocity.Y > 0.0f && Position.Y >= _ground_y)
		{
			_land();
		}
	}

	/// <summary>
	/// 原版 `UpdateFall()` 的左右边界：贴边反弹并换向
	/// </summary>
	public void _step_bounce()
	{
		float left = _board_rect.Position.X;
		float right = _board_rect.Position.X + _board_rect.Size.X;
		float half = _hit_radius();
		if (Position.X > right - half)
		{
			Position = new Vector2(right - half, Position.Y);
			_velocity.X = -Mathf.Abs(_velocity.X);
		}
		else if (Position.X < left + half)
		{
			Position = new Vector2(left + half, Position.Y);
			_velocity.X = Mathf.Abs(_velocity.X);
		}
	}

	/// <summary>
	/// 落地：定住、开闪光、开点击框（原版 `mHitGround` 那一拍，`PlayGroundSound()` 只给金币，奖励没有）
	/// </summary>
	public void _land()
	{
		Position = new Vector2(Position.X, _ground_y);
		_velocity = Vector2.Zero;
		_state = State.LANDED;
		set_button_enabled(true);
	}

	/// <summary>
	/// 停留闪光：`GetFlashingColor(mCoinAge, 75)` 的三角波（1 → 55/255 → 1）
	/// </summary>
	public void _update_flash()
	{
		float period = FLASH_HALF_SECONDS * 2.0f;
		float phase = (_age % period) / FLASH_HALF_SECONDS;
		float value = phase <= 1.0f ? phase : 2.0f - phase;
		float gray = Mathf.Lerp(1.0f, FLASH_MIN, value);
		// 只闪图标本身：头顶光效是独立粒子层，不跟着闪
		if (_icon != null && GodotObject.IsInstanceValid(_icon))
		{
			_icon.Modulate = new Color(gray, gray, gray, 1.0f);
		}
		if (_glow != null && GodotObject.IsInstanceValid(_glow))
		{
			float glow_swing = 0.5f - 0.5f * Mathf.Cos(_age / GLOW_PERIOD * Mathf.Tau);
			Color glow_color = _glow.Modulate;
			glow_color.A = Mathf.Lerp(GLOW_ALPHA_MIN, GLOW_ALPHA_MAX, glow_swing);
			_glow.Modulate = glow_color;
		}
		if (_arrow != null && GodotObject.IsInstanceValid(_arrow))
		{
			// 原版 `0 EaseInOutWeak 10 EaseInOutWeak 0`：上去再回来
			float bob = 0.5f - 0.5f * Mathf.Cos(_age / ARROW_PERIOD * Mathf.Tau);
			_arrow.Position = new Vector2(_arrow.Position.X, _arrow_base_y - ARROW_BOB * bob);
		}
	}

	#endregion

	#region 取用（宿主轮询）

	public LootDef get_def()
	{
		return _def;
	}

	public State get_state()
	{
		return _state;
	}

	/// <summary>
	/// 是否已经被点过（宿主据此刻开始淡出 / 入账）
	/// </summary>
	public bool is_clicked()
	{
		return _clicked;
	}

	/// <summary>
	/// 飞行是否已经播完（播完就停在棋盘中心，节点还活着，等白场 / 场景切换收走）
	/// </summary>
	public bool is_finished()
	{
		return _state == State.DONE;
	}

	#endregion

	#region 点击

	/// <summary>
	/// 点开：立刻通知宿主（原版 `Coin::MouseDown()` → `PlayCollectSound()` + `Collect()`），
	/// 自己转成飞行状态（`Coin::UpdateCollected()`）
	/// </summary>
	public void _collect()
	{
		if (_clicked || _state != State.LANDED)
		{
			return;
		}
		_clicked = true;
		mark_picked();
		_state = State.FLYING;
		if (_icon != null && GodotObject.IsInstanceValid(_icon))
		{
			_icon.Modulate = Colors.White;
		}
		play_sfx(_def.sound_path);
		if (_glow != null && GodotObject.IsInstanceValid(_glow))
		{
			_glow.QueueFree();
			_glow = null;
		}
		if (_arrow != null && GodotObject.IsInstanceValid(_arrow))
		{
			_arrow.QueueFree();
			_arrow = null;
		}
		EmitSignal(SignalName.picked, _def);
		_start_fly();
	}

	/// <summary>
	/// 原版 `UpdateCollected()` 的奖励分支：位置 0→350 tick 飞到 `(400, 200)`、缩放 0→400 tick 到 2 倍
	///
	/// 两条轨道在原版是分开的（位置 350 tick、缩放 400 tick），所以这里也拆成两个 tween；
	/// 曲线照 `TodAnimateCurveFloat` 的 `CURVE_EASE_OUT`（`2t - t²`）与
	/// `CURVE_EASE_IN_OUT`（`TodCurveS(TodCurveS(t))`，两次 smoothstep），见 [method _apply_fly_move]。
	/// </summary>
	public void _start_fly()
	{
		Vector2 half = _size();
		_fly_from = Position;
		_fly_to = _fly_target - half * 0.5f;
		Scale = Vector2.One * FLY_SCALE_START;
		Tween move = CreateTween();
		move.TweenMethod(Callable.From<float>(_apply_fly_move), 0.0f, 1.0f, FLY_MOVE_SECONDS);
		Tween grow = CreateTween();
		grow.TweenMethod(Callable.From<float>(_apply_fly_scale), 0.0f, 1.0f, FLY_SCALE_SECONDS);
		grow.Finished += _on_fly_finished;
		SetProcess(false);
	}

	/// <summary>
	/// 位置轨道：原版 `TodAnimateCurveFloat(0, 350, ..., CURVE_EASE_OUT)`，`TodCurveInvQuad` = `2t - t²`
	/// </summary>
	public void _apply_fly_move(float t)
	{
		Position = _fly_from.Lerp(_fly_to, 2.0f * t - t * t);
	}

	/// <summary>
	/// 缩放轨道：原版 `TodAnimateCurveFloat(0, 400, ..., CURVE_EASE_IN_OUT)`，
	/// `TodCurveS(t) = t²(3-2t)`，套两次再插值
	/// </summary>
	public void _apply_fly_scale(float t)
	{
		float eased = t * t * (3.0f - 2.0f * t);
		eased = eased * eased * (3.0f - 2.0f * eased);
		Scale = Vector2.One * Mathf.Lerp(FLY_SCALE_START, FLY_SCALE_END, eased);
	}

	/// <summary>
	/// 飞到棋盘中央：停在中心不再动（原版 `UpdateCollected()` 到 400 tick 就没有后续）
	///
	/// **不要在这里 `queue_free()`**：原版奖励收进中心后一直画着，等 `FadeOutLevel()` 的白场
	/// 把他连棋盘一起盖住；提前删掉会让玩家看到「卡面凭空消失、光团还在」。
	/// </summary>
	public void _on_fly_finished()
	{
		_state = State.DONE;
	}

	#endregion

	#region 内部

	/// <summary>
	/// 图标在屏幕上的实际大小（飞行落点与点击框都按它算）
	/// </summary>
	public Vector2 _size()
	{
		if (_icon is Sprite2D sprite)
		{
			if (sprite.Texture != null)
			{
				return sprite.Texture.GetSize() * sprite.Scale.Abs();
			}
		}
		if (_icon is Control control)
		{
			return control.Size * control.Scale.Abs();
		}
		return new Vector2(50.0f, 70.0f);
	}

	/// <summary>
	/// 点击框半径：图标半边长与最小边长取大
	/// </summary>
	public float _hit_radius()
	{
		return Mathf.Max(_size().X, _size().Y) * 0.5f + HIT_PADDING;
	}

	/// <summary>
	/// 贴图类战利品：按定义建一个居中 `Sprite2D`（走基类 `add_sprite`，图集裁切也在那边）
	///
	/// 先挂在本节点上，`setup()` 再统一挪进 `IconSlot`。
	/// </summary>
	public Sprite2D _make_texture_icon(LootDef def)
	{
		Sprite2D sprite = add_sprite(def.texture_path, def.texture_scale, def.texture_region);
		if (sprite != null)
		{
			sprite.Name = "Icon";
		}
		return sprite;
	}

	/// <summary>
	/// 区间随机 float（`GD.RandRange` 返回 double，这里统一折成 float）
	/// </summary>
	private static float _randf_range(float from, float to)
	{
		return (float)GD.RandRange((double)from, (double)to);
	}

	/// <summary>
	/// 图标当前的缩放（`CanvasItem` 本身没有 `Scale`，只有 `Node2D` / `Control` 各带一份）
	/// </summary>
	private Vector2 _icon_scale()
	{
		if (_icon is Node2D node2d)
		{
			return node2d.Scale;
		}
		if (_icon is Control control)
		{
			return control.Scale;
		}
		return Vector2.One;
	}

	#endregion
}
