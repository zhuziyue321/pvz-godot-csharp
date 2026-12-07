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
///   · 跑马灯字幕 `MESSAGE_STYLE_SLOT_MACHINE`：黄色 16 号、居中在 `x = 340`、基线 `y = 93`，
///     透明度按 0.75 秒一周期在 64..255 之间脉动。
///
/// 拉杆动画照 `SlotMachine.reanim`：
///   `anim_pull` 帧 0→5（36fps，约 0.14s），`anim_return` 帧 4→9（24fps；9 环绕回 0 = 帧 4），
///   帧间线性插值；摆臂绕贴图中心旋转（`kx` 296°→422°），球柄跟着换位换大小。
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
	/// 跑马灯字幕：机身条中心 / 基线 / 宽度（原版 `MessageWidget::Draw()` 的拉霸分支）
	/// </summary>
	public const float MESSAGE_CENTER_X = 340.0f;

	public const float MESSAGE_BASELINE_Y = 93.0f;

	public const float MESSAGE_WIDTH = 400.0f;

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
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:105");
	}

	/// <summary>
	/// 第 [param index] 根卷轴（0..2）
	/// </summary>
	public SlotReel get_reel(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:141");
	}

	/// <summary>
	/// 跑马灯字幕（空串 = 清空）
	/// </summary>
	public void set_message(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:146");
	}

	/// <summary>
	/// 跑马灯字幕当前文本（空串 = 没有提示）
	/// </summary>
	public string get_message()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:154");
	}

	/// <summary>
	/// 前三次拉杆之前让手柄闪（原版 `DrawSlotMachine()` 的 `GetFlashingColor(mMainCounter, 75)`）
	/// </summary>
	public void set_lever_flash(bool enabled)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:159");
	}

	/// <summary>
	/// 拉杆：拉到底（`anim_pull` 播一遍后停住，等卷轴停稳再 [method play_return]）
	/// </summary>
	public void play_pull()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:166");
	}

	/// <summary>
	/// 拉杆：弹回（`anim_return`）
	/// </summary>
	public void play_return()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:172");
	}

	/// <summary>
	/// 拉杆现在能不能点（动画中不接受连点）
	/// </summary>
	public bool is_lever_ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:178");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:182");
	}

	#region 内部：拉杆 / 字幕

	/// <summary>
	/// 手柄闪烁：灰度三角波在 55..255 之间来回（原版 75 tick 一个来回）
	/// </summary>
	public void _update_lever_flash(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:207");
	}

	public void _set_lever_modulate(Color color)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:218");
	}

	/// <summary>
	/// 摆到帧 [param frame_pos]（0..8，小数 = 两帧间线性插值；回弹段经 9 环绕回 0）
	/// </summary>
	public void _apply_lever_pose(float frame_pos)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:228");
	}

	public void _build_lever()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:246");
	}

	public TextureRect _make_part(string texture_path, string node_name, Vector2 part_size, int z)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:271");
	}

	public void _build_message()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_view.gd:286");
	}

	#endregion
}
