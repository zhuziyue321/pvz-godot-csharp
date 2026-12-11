using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 拉霸的机身 / 三根卷轴 / 拉杆 / 跑马灯字幕，一个节点画完。
///
/// 坐标系挂在卡槽控件上（与 `SeedBankWidget` 同一套局部坐标），全部照原版 + 实机截图校准：
///   · 卡槽底板换 `SunBank.png`（78x87，`SeedBank.cpp:1015` 的拉霸分支）；
///   · 三张卡从 `x = 257 + 59i`、`y = 8` 摆，机身图 `SlotMachine_Overlay.png` 压 `(199,-2)`
///     （`Pack` 口径的 247/189 再按截图 +10 —— 三张卡必须和机身窗口对齐）；
///   · 拉杆挂件 `SlotMachine.reanim` 的 base / shaft / ball 三轨，挂件原点
///     `(106, -20)` = `handleRect(mX 483) - 377, mY - 20`；点热区 `(483, 0, 55, 80)`；
///     挂件要压在机身**下面**（原版 `DrawBackdrop` 先画手柄、`SeedBank::Draw()` 再压机身），
///     所以兄弟顺序是 卷轴 → 拉杆 → 机身 → 字幕，零件不设 ZIndex；
///   · 球柄落在 `(509, 24)`（球心）= 轨道 x/y 补半个球径；摆臂按「杆尖顶到球心」反推，
///     球和杆永远连成一根（细节见 `_apply_lever_pose()`）；
///   · 跑马灯字幕 `MESSAGE_STYLE_SLOT_MACHINE`：黄色 16 号、居中在 `x = 340`、基线 `y = 93`，
///     透明度按 0.75 秒一周期在 64..255 之间脉动；每次上屏只停 7.5 秒（`mDuration = 750` tick），
///     到点自己消失，什么时候再上是 `Challenge::UpdateSlotMachine()` 的事。
///
/// 拉杆动画照 `SlotMachine.reanim`：
///   `anim_pull` 帧 0→5（36fps，约 0.14s），`anim_return` 帧 4→9（24fps；9 环绕回 0 = 帧 4），
///   帧间线性插值；摆臂取 `kx` 296°→422° 与 `sx/sy` 的透视缩短，球柄按 `ball` 轨道换位换大小。
///   前三次拉杆之前整根手柄按原版灰度三角波闪烁（55..255，周期 75 tick）。
///
/// 移植自 `src/battle/slot/slot_machine_view.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SlotMachineView : Control
{
	/// <summary>
	/// 机身图（285x108，三个窗口透明）
	/// </summary>
	public const string OVERLAY_TEXTURE = "res://pak/images/SlotMachine_Overlay.png";

	/// <summary>
	/// 拉杆三截（base / shaft / ball）
	/// </summary>
	public const string BASE_TEXTURE = "res://pak/reanim/SlotMachine_base.png";

	public const string SHAFT_TEXTURE = "res://pak/reanim/SlotMachine_shaft.png";

	public const string BALL_TEXTURE = "res://pak/reanim/SlotMachine_ball.png";

	/// <summary>
	/// 卷轴卡面场景由 `SlotReel` 自己建
	/// </summary>
	public const int REEL_COUNT = 3;

	/// <summary>
	/// 卷轴窗位置（卡槽局部坐标；原版 `GetSeedPacketPositionX()` 的拉霸分支 + 截图校准）
	/// </summary>
	public static readonly Vector2 REEL_ORIGIN = new Vector2(257.0f, 8.0f);

	public const float REEL_GAP = 59.0f;

	/// <summary>
	/// 机身图落点（卡槽局部坐标）
	/// </summary>
	public static readonly Vector2 OVERLAY_POS = new Vector2(199.0f, -2.0f);

	/// <summary>
	/// 拉杆挂件原点：`handleRect.x - 377, handleRect.y - 20`（卡槽局部坐标）
	/// </summary>
	public static readonly Vector2 LEVER_ROOT = new Vector2(106.0f, -20.0f);

	/// <summary>
	/// 拉杆点击区：`Challenge::SlotMachineGetHandleRect()`（卡槽局部坐标，55x80）
	/// </summary>
	public static readonly Rect2 LEVER_RECT = new Rect2(483.0f, 0.0f, 55.0f, 80.0f);

	/// <summary>
	/// 跑马灯字幕：机身条中心 / 基线 / 宽度（原版 `MessageWidget::Draw()` 的拉霸分支：
	/// 画在 `Rect(aPosX - mX - BOARD_WIDTH / 2, aPosY - ascent, BOARD_WIDTH, BOARD_HEIGHT)` 里居中）
	/// </summary>
	public const float MESSAGE_CENTER_X = 340.0f;

	public const float MESSAGE_BASELINE_Y = 93.0f;

	public const float MESSAGE_WIDTH = 800.0f;

	/// <summary>
	/// 字幕字号（原版 `FONT_HOUSEOFTERROR16`；本工程没有位图字，按全工程口径用方正少儿 16）
	/// </summary>
	public const int MESSAGE_FONT_SIZE = 16;

	/// <summary>
	/// 字幕停留时长：原版 `MessageWidget::SetLabel()` 的 SLOT_MACHINE 档 `mDuration = 750` tick = 7.5 秒，
	/// 到点 `mDuration == 0` 就不再画（`MessageWidget::Update()`），下一次由 `UpdateSlotMachine()` 重新上屏
	/// </summary>
	public const float MESSAGE_SECONDS = 7.5f;

	public const string MESSAGE_FONT = "res://assets/fonts/方正少儿_GBK.ttf";

	/// <summary>
	/// 字幕 alpha：原版 64..255、周期 75 tick = 0.75 秒
	/// </summary>
	public const float MESSAGE_ALPHA_MIN = (64.0f / 255.0f);

	public const float MESSAGE_PULSE_SECONDS = 0.75f;

	/// <summary>
	/// 拉杆零件贴图尺寸（reanim 轨道里的原图尺寸，绘制时再乘轨道缩放）
	/// </summary>
	public static readonly Vector2 BASE_SIZE = new Vector2(57.0f, 156.0f);

	public static readonly Vector2 SHAFT_SIZE = new Vector2(95.0f, 18.0f);

	public static readonly Vector2 BALL_SIZE = new Vector2(44.0f, 44.0f);

	/// <summary>
	/// 拉杆三截的帧数据：base 恒一帧；shaft = [中心, 旋转(度), 缩放]；ball = [中心, 缩放]
	/// </summary>
	public static readonly Vector3 BASE_FRAME = new Vector3(378.5f, 34.3f, 0.6f);

	public static readonly GodotArray SHAFT_FRAMES = new GodotArray
	{
		(Variant)new GodotArray { (Variant)new Vector2(378.3f, 83.3f), (Variant)296.0f, (Variant)new Vector2(0.599f, 0.599f) },
		(Variant)new GodotArray { (Variant)new Vector2(376.4f, 80.3f), (Variant)317.7f, (Variant)new Vector2(0.355f, 0.598f) },
		(Variant)new GodotArray { (Variant)new Vector2(378.4f, 76.1f), (Variant)356.0f, (Variant)new Vector2(0.263f, 0.599f) },
		(Variant)new GodotArray { (Variant)new Vector2(383.4f, 73.8f), (Variant)400.8f, (Variant)new Vector2(0.336f, 0.598f) },
		(Variant)new GodotArray { (Variant)new Vector2(388.0f, 73.4f), (Variant)422.2f, (Variant)new Vector2(0.464f, 0.598f) },
		(Variant)new GodotArray { (Variant)new Vector2(383.4f, 73.8f), (Variant)400.8f, (Variant)new Vector2(0.336f, 0.598f) },
		(Variant)new GodotArray { (Variant)new Vector2(378.4f, 76.1f), (Variant)356.0f, (Variant)new Vector2(0.263f, 0.599f) },
		(Variant)new GodotArray { (Variant)new Vector2(376.4f, 80.3f), (Variant)317.7f, (Variant)new Vector2(0.355f, 0.598f) },
		(Variant)new GodotArray { (Variant)new Vector2(378.3f, 83.3f), (Variant)296.0f, (Variant)new Vector2(0.599f, 0.599f) },
	};

	public static readonly GodotArray BALL_FRAMES = new GodotArray
	{
		(Variant)new GodotArray { (Variant)new Vector2(390.4f, 31.2f), (Variant)0.6f },
		(Variant)new GodotArray { (Variant)new Vector2(388.9f, 46.4f), (Variant)0.67f },
		(Variant)new GodotArray { (Variant)new Vector2(387.3f, 61.6f), (Variant)0.741f },
		(Variant)new GodotArray { (Variant)new Vector2(391.0f, 87.7f), (Variant)0.643f },
		(Variant)new GodotArray { (Variant)new Vector2(390.4f, 101.1f), (Variant)0.6f },
		(Variant)new GodotArray { (Variant)new Vector2(391.0f, 87.7f), (Variant)0.643f },
		(Variant)new GodotArray { (Variant)new Vector2(387.3f, 61.6f), (Variant)0.741f },
		(Variant)new GodotArray { (Variant)new Vector2(388.9f, 46.4f), (Variant)0.67f },
		(Variant)new GodotArray { (Variant)new Vector2(390.4f, 31.2f), (Variant)0.6f },
	};

	/// <summary>
	/// 帧数 / 两段动画的帧率（reanim 里 anim_pull rate=36、anim_return rate=24，基础 fps=12）
	/// </summary>
	public const int LEVER_FRAME_COUNT = 9;

	public const float PULL_FRAMES = 5.0f;

	public const float RETURN_FRAMES = 5.0f;

	public const float PULL_FPS = 36.0f;

	public const float RETURN_FPS = 24.0f;

	/// <summary>
	/// 前三次拉杆之前手柄闪烁（原版 `mSlotMachineRollCount &lt; 3` 时给整根 reanim 刷灰度三角波）
	/// </summary>
	public const int LEVER_FLASH_TICKS = 75;

	public const float LEVER_FLASH_GRAY_MIN = (55.0f / 255.0f);

	public const float LEVER_FLASH_GRAY_MAX = 1.0f;

	[Signal]
	public delegate void lever_pressedEventHandler();

	public enum LeverState
	{
		IDLE,
		PULL,
		HOLD,
		RETURN,
	}

	private Godot.Collections.Array<SlotReel> _reels = new Godot.Collections.Array<SlotReel> {  };

	private TextureRect _overlay = null;

	private Label _message = null;

	private float _message_clock = 0.0f;

	/// <summary>
	/// 字幕还剩几秒（原版 `MessageWidget::mDuration`，750 tick 到点自己消失）
	/// </summary>
	private float _message_left = 0.0f;

	private Node2D _lever_root = null;

	private TextureRect _shaft = null;

	private TextureRect _ball = null;

	private TextureRect _base = null;

	private Button _lever_button = null;

	private LeverState _lever_state = LeverState.IDLE;

	private float _lever_time = 0.0f;

	private float _lever_frame = 0.0f;

	/// <summary>
	/// 拉杆闪烁（前三次拉杆之前）
	/// </summary>
	private bool _lever_flash = false;

	private float _flash_clock = 0.0f;

	/// <summary>
	/// 装配：机身、三根卷轴、拉杆、字幕（`add_child` 之后再调；尺寸 0）
	/// </summary>
	public bool setup()
	{
		Name = "SlotMachineView";
		MouseFilter = MouseFilterEnum.Ignore;
		Position = Vector2.Zero;
		Size = Vector2.Zero;

		var reel_layer = new Control();
		reel_layer.Name = "Reels";
		reel_layer.MouseFilter = MouseFilterEnum.Ignore;
		reel_layer.Size = Vector2.Zero;
		AddChild(reel_layer);
		for (var i = 0; i < REEL_COUNT; i++)
		{
			var reel = new SlotReel();
			reel_layer.AddChild(reel);
			if (!reel.setup())
			{
				return false;
			}
			reel.Position = REEL_ORIGIN + new Vector2(REEL_GAP * i, 0.0f);
			_reels.Add(reel);
		}

		// 拉杆要压在机身**下面**：原版 `Challenge::DrawSlotMachine()` 在 `DrawBackdrop`
		// 里画手柄、`SeedBank::Draw()` 后才把 `IMAGE_SLOTMACHINE_OVERLAY` 压上去，手柄的
		// 杆根与底座（`base`）本来就是被机身右沿盖住的。本作按兄弟顺序还原这条：卷轴 →
		// 拉杆 → 机身 → 字幕，谁都别再设 ZIndex（一设就跳出手动叠放顺序）。
		_build_lever();

		_overlay = new TextureRect();
		_overlay.Name = "Overlay";
		_overlay.Texture = AssetRegistry.get_texture(OVERLAY_TEXTURE);
		_overlay.Position = OVERLAY_POS;
		_overlay.MouseFilter = MouseFilterEnum.Ignore;
		if (_overlay.Texture != null)
		{
			_overlay.Size = _overlay.Texture.GetSize();
		}
		AddChild(_overlay);

		_build_message();
		_apply_lever_pose(0.0f);
		SetProcess(true);
		return true;
	}

	/// <summary>
	/// 第 [param index] 根卷轴（0..2）
	/// </summary>
	public SlotReel get_reel(int index)
	{
		return index >= 0 && index < _reels.Count ? _reels[index] : null;
	}

	/// <summary>
	/// 跑马灯字幕（空串 = 清空；非空 = 上屏并重新计 7.5 秒，原版 `MessageWidget::SetLabel()`）
	/// </summary>
	public void set_message(string text)
	{
		if (_message == null)
		{
			return;
		}
		if (string.IsNullOrEmpty(text))
		{
			_message.Text = "";
			_message.Hide();
			_message_left = 0.0f;
			return;
		}
		_message.Text = text;
		_message.Show();
		_message_clock = 0.0f;
		_message_left = MESSAGE_SECONDS;
	}

	/// <summary>
	/// 跑马灯字幕当前文本（空串 = 没有提示 / 已经到点收起）
	/// </summary>
	public string get_message()
	{
		return _message != null && _message_left > 0.0f ? _message.Text : "";
	}

	/// <summary>
	/// 字幕现在还在屏上吗（原版 `MessageWidget::IsBeingDisplayed()`：`mDuration > 0`）
	/// </summary>
	public bool is_message_displayed()
	{
		return _message != null && _message_left > 0.0f;
	}

	/// <summary>
	/// 鼠标是不是停在拉杆点击区里（原版 `Challenge::UpdateToolTip()` 的命中框）
	/// </summary>
	public bool is_lever_hovered()
	{
		return LEVER_RECT.HasPoint(GetLocalMousePosition());
	}

	/// <summary>
	/// 拉杆提示的锚点：原版 `SetPosition(handleRect.mX + 15, handleRect.mY + 65)`（屏幕坐标）
	/// </summary>
	public Vector2 get_tooltip_anchor()
	{
		return GlobalPosition + LEVER_RECT.Position + new Vector2(15.0f, 65.0f);
	}

	/// <summary>
	/// 前三次拉杆之前让手柄闪（原版 `DrawSlotMachine()` 的 `GetFlashingColor(mMainCounter, 75)`）
	/// </summary>
	public void set_lever_flash(bool enabled)
	{
		_lever_flash = enabled;
		if (!enabled)
		{
			_set_lever_modulate(Colors.White);
		}
	}

	/// <summary>
	/// 拉杆：拉到底（`anim_pull` 播一遍后停住，等卷轴停稳再 [method play_return]）
	/// </summary>
	public void play_pull()
	{
		_lever_state = LeverState.PULL;
		_lever_time = 0.0f;
	}

	/// <summary>
	/// 拉杆：弹回（`anim_return`）
	/// </summary>
	public void play_return()
	{
		_lever_state = LeverState.RETURN;
		_lever_time = 0.0f;
	}

	/// <summary>
	/// 拉杆现在能不能点（动画中不接受连点）
	/// </summary>
	public bool is_lever_ready()
	{
		return _lever_state == LeverState.IDLE;
	}

	public override void _Process(double delta)
	{
		var step = (float)delta;
		_message_clock += step;
		if (_message != null)
		{
			// 原版 `MessageWidget::Update()`：mDuration 每 tick 减 1，到 0 就不再画
			if (_message_left > 0.0f)
			{
				_message_left = Mathf.Max(_message_left - step, 0.0f);
				if (_message_left <= 0.0f)
				{
					_message.Text = "";
					_message.Hide();
				}
			}
			var bounce = 1.0f - Mathf.Abs(Mathf.PosMod(_message_clock, MESSAGE_PULSE_SECONDS)
				/ MESSAGE_PULSE_SECONDS * 2.0f - 1.0f);
			var warped = 2.0f * bounce - bounce * bounce;
			_message.Modulate = new Color(1.0f, 1.0f, 1.0f, Mathf.Lerp(MESSAGE_ALPHA_MIN, 1.0f, warped));
		}
		if (_lever_state == LeverState.PULL)
		{
			_lever_time += step;
			if (_lever_time >= PULL_FRAMES / PULL_FPS)
			{
				_lever_time = PULL_FRAMES / PULL_FPS;
				_lever_state = LeverState.HOLD;
			}
			_apply_lever_pose(Mathf.Min(_lever_time * PULL_FPS, PULL_FRAMES));
		}
		else if (_lever_state == LeverState.RETURN)
		{
			_lever_time += step;
			var frame = Mathf.Min(_lever_time * RETURN_FPS, RETURN_FRAMES);
			if (frame >= RETURN_FRAMES)
			{
				_lever_state = LeverState.IDLE;
			}
			_apply_lever_pose(4.0f + frame);
		}
		_update_lever_flash(step);
	}

	#region 内部：拉杆 / 字幕

	/// <summary>
	/// 手柄闪烁：灰度三角波在 55..255 之间来回（原版 75 tick 一个来回）
	/// </summary>
	public void _update_lever_flash(float delta)
	{
		if (!_lever_flash || _lever_state != LeverState.IDLE)
		{
			_set_lever_modulate(Colors.White);
			return;
		}
		_flash_clock += delta;
		var phase = Mathf.PosMod(_flash_clock / 0.75f, 1.0f);
		var gray = Mathf.Lerp(LEVER_FLASH_GRAY_MIN, LEVER_FLASH_GRAY_MAX,
			1.0f - Mathf.Abs(phase * 2.0f - 1.0f));
		_set_lever_modulate(new Color(gray, gray, gray));
	}

	public void _set_lever_modulate(Color color)
	{
		if (_base != null)
		{
			_base.Modulate = color;
		}
		if (_shaft != null)
		{
			_shaft.Modulate = color;
		}
		if (_ball != null)
		{
			_ball.Modulate = color;
		}
	}

	/// <summary>
	/// 摆到帧 [param frame_pos]（0..8，小数 = 两帧间线性插值；回弹段经 9 环绕回 0）
	///
	/// 球柄位置：`ball` 轨道的 x/y 实测是**贴球左上角**记的（照着当中心摆，球会整体偏左上
	/// 半个球径，实机就是球顶到屏幕上沿、摆臂从球底下一截露出来），所以先补半个球径再当球心。
	/// 摆臂只取 `shaft` 轨道的**角度与缩放**，杆心反推成「杆尖顶到球心」：
	/// `杆心 = 球心 - 方向 × 半长`。reanim 里 shaft 的 x/y 是照 3D 透视手调的（杆一边转一边
	/// 缩短），照着摆的话杆尖会停在球心下方 10~26 px，实机就是「球浮在杆上面」；杆根那一头
	/// 照样落到机身右沿（机身盖住），所以这么反推不影响外观，反而和原版手柄连成一根。
	/// </summary>
	public void _apply_lever_pose(float frame_pos)
	{
		_lever_frame = frame_pos;
		if (_shaft == null || _ball == null)
		{
			return;
		}
		var f0 = Mathf.Clamp((int)Mathf.Floor(frame_pos), 0, LEVER_FRAME_COUNT - 1);
		var f1 = (f0 + 1) % LEVER_FRAME_COUNT;
		var frac = Mathf.Clamp(frame_pos - f0, 0.0f, 1.0f);
		var ball_a = BALL_FRAMES[f0].AsGodotArray();
		var ball_b = BALL_FRAMES[f1].AsGodotArray();
		var ball_scale = Mathf.Lerp(ball_a[1].AsSingle(), ball_b[1].AsSingle(), frac);
		var ball_center = ball_a[0].AsVector2().Lerp(ball_b[0].AsVector2(), frac)
			+ Vector2.One * (BALL_SIZE.X * ball_scale * 0.5f);
		_ball.Position = ball_center - BALL_SIZE * 0.5f;
		_ball.Scale = Vector2.One * ball_scale;

		var shaft_a = SHAFT_FRAMES[f0].AsGodotArray();
		var shaft_b = SHAFT_FRAMES[f1].AsGodotArray();
		var angle = Mathf.Lerp(shaft_a[1].AsSingle(), shaft_b[1].AsSingle(), frac);
		var scale = shaft_a[2].AsVector2().Lerp(shaft_b[2].AsVector2(), frac);
		var radians = Mathf.DegToRad(angle);
		var axis = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
		var half_length = SHAFT_SIZE.X * scale.X * 0.5f;
		_shaft.RotationDegrees = angle;
		_shaft.Scale = scale;
		_shaft.Position = ball_center - axis * half_length - SHAFT_SIZE * 0.5f;
	}

	public void _build_lever()
	{
		_lever_root = new Node2D();
		_lever_root.Name = "Lever";
		_lever_root.Position = LEVER_ROOT;
		AddChild(_lever_root);

		// 原版 track 顺序：shaft 在 base 下面（底座压住杆根），ball 最上。兄弟顺序即叠放顺序，
		// 不再给零件设 ZIndex —— 设了会连机身一起压过去（机身也是本控件的兄弟）。
		_shaft = _make_part(SHAFT_TEXTURE, "Shaft", SHAFT_SIZE);
		_base = _make_part(BASE_TEXTURE, "Base", BASE_SIZE);
		_ball = _make_part(BALL_TEXTURE, "Ball", BALL_SIZE);
		var base_scale = BASE_FRAME.Z;
		_base.Position = new Vector2(BASE_FRAME.X, BASE_FRAME.Y) - BASE_SIZE * 0.5f;
		_base.Scale = new Vector2(base_scale, base_scale);

		_lever_button = new Button();
		_lever_button.Name = "LeverButton";
		_lever_button.Position = LEVER_RECT.Position;
		_lever_button.Size = LEVER_RECT.Size;
		_lever_button.Flat = true;
		_lever_button.FocusMode = FocusModeEnum.None;
		_lever_button.MouseDefaultCursorShape = CursorShape.PointingHand;
		_lever_button.Pressed += () => EmitSignal(SignalName.lever_pressed);
		AddChild(_lever_button);
	}

	public TextureRect _make_part(string texture_path, string node_name, Vector2 part_size)
	{
		var part = new TextureRect();
		part.Name = node_name;
		part.Texture = AssetRegistry.get_texture(texture_path);
		part.Size = part_size;
		part.PivotOffset = part_size * 0.5f;
		part.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
		part.StretchMode = TextureRect.StretchModeEnum.Scale;
		part.MouseFilter = MouseFilterEnum.Ignore;
		_lever_root.AddChild(part);
		return part;
	}

	public void _build_message()
	{
		var font = AssetRegistry.get_font(MESSAGE_FONT);
		// 原版按「基线 = aPosY」摆：矩形顶 = aPosY - ascent，所以这里也用字体的 ascent 反推 Label 顶
		var ascent = font != null ? (float)font.GetAscent(MESSAGE_FONT_SIZE) : 12.0f;
		_message = new Label();
		_message.Name = "Marquee";
		_message.Position = new Vector2(MESSAGE_CENTER_X - MESSAGE_WIDTH * 0.5f,
			MESSAGE_BASELINE_Y - ascent);
		_message.Size = new Vector2(MESSAGE_WIDTH, 24.0f);
		_message.HorizontalAlignment = HorizontalAlignment.Center;
		_message.VerticalAlignment = VerticalAlignment.Top;
		_message.AutowrapMode = TextServer.AutowrapMode.Off;
		_message.MouseFilter = MouseFilterEnum.Ignore;
		_message.Hide();
		if (font != null)
		{
			_message.AddThemeFontOverride("font", font);
		}
		_message.AddThemeFontSizeOverride("font_size", MESSAGE_FONT_SIZE);
		_message.AddThemeColorOverride("font_color", new Color(250.0f / 255.0f, 250.0f / 255.0f, 0.0f));
		AddChild(_message);
	}

	#endregion
}
