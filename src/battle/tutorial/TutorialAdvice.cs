using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 1-1 教程的提示条 + 箭头（原版 `MessageWidget` 的 TUTORIAL 档 / `Board::TutorialArrowShow()`）。
///
/// 只管「显示什么、指哪」：台词与时机由关卡脚本的 `run_flow()` 一句一句排，
/// 目标在哪由战斗场景算好再传进来（本类不认识卡槽 / 阳光 / 草坪）。
///
/// 提示条照原版 `MessageWidget::Draw()` 的 TUTORIAL_LEVEL1 档（1-1 用的就是这一档）：
/// 通栏纯黑条钉在 `y = 400`、高 110（黑 alpha 128），文字 (253, 245, 173) 28 号、
/// 在条内垂直居中再上移 4px（原版 `aTextOffsetY = -4`）；几何全在 tscn 里，本类不摆位。
///
/// 另有一档底部小提示条（原版 `MESSAGE_STYLE_HINT_FAST`，2-1 第一次捡到钱时用）：
/// 同色同字号，条贴在 `y = 527`、高 55，`mDuration = 500` tick → 5 秒后自己收起
/// （[method show_fast_hint]）。两档各占一个 Panel，互不影响。
/// 文字按原版 `AnimateCurve(75, 0, counter % 75, 192, 255, BOUNCE_SLOW_MIDDLE)` 呼吸。
/// 文字外观：原版这一档也用 `FONT_HOUSEOFTERROR28`，黑描边与右下阴影是烤在位图字模里的
/// （`pak/data/HouseofTerror28.png` 实测：黑边 上/左 3px、下 6px、右 5px）。`方正少儿_GBK`
/// 没有那层，tcn 里用「3px 黑描边 + 带 3px 描边的黑色阴影副本偏移 (2,3)」复刻，两处差值
/// 正好落在下 3+3=6 / 右 3+2=5（与 `HouseNameNotice` 的「{用户名}的房子」同一口径）。
/// 副本自己不描边会被前景的 3px 描边整块盖住（2,3 &lt; 3），所以 `shadow_outline_size = 3` 不能省。
/// 阴影颜色带 alpha，随 `modulate.a` 的呼吸一起明暗，对应原版 `aOutlineColor.mAlpha = aColor.mAlpha`。
///
/// 箭头照原版 `PARTICLE_SEED_PACKET_PICK`（`pak/particles/SeedPacketPick.xml`）**唯一**那个发射器：
///   · `DownArrow.png` 32x26、粒子色 `(1, .9, .4)`，落在「系统原点 + (25, 80)」；
///   · 粒子场 `Position` 是 `0 EaseInOutWeak 10 EaseInOutWeak 0`、寿命 40 tick，
///     也就是每 0.4 秒向下漂 10px 再回位（`SystemLoops` / `ParticleLoops` → 一直循环）；
///   · **`ParticleStretch = -1`**：`RenderParticle()` 把它当 Y 轴缩放传进变换矩阵
///     （`TodScaleRotateTransformMatrix(..., scaleX, stretch * scale)`），负值 = 上下翻过来，
///     于是这枚画着朝下的箭头**尖朝上**，从卡槽栏下面顶指种子包 —— 别按贴图方向想当然。
/// 系统原点 = 种子包左上角（原版 `TutorialArrowShow(mSeedBank-&gt;mX + packet.mX, ...)`），
/// 走 `RENDER_LAYER_TOP`，所以这里就是 Overlay 上的一个 `Sprite2D`：
/// 原版那套粒子只是「静态图 + 一个位移场」，循环发射等价于摆一个精灵 + 本类的浮动驱动，
/// 不必为一颗粒子起一整套 `TodParticle`（那套也没有 `SpawnMinActive` 补员）。
///
/// 原版这一步**没有**光晕：`SeedPacketGlow` 只属于 `SeedPacket.xml`（`PARTICLE_SEED_PACKET`），
/// 不是 `SeedPacketPick.xml`，别混进来。
///
/// 与原版的差异：原版**没有**「指阳光」的箭头（1-1 的太阳只弹提示条），本作的
/// `arrow_sun()` 是自加的一步，沿用同一枚箭头悬在阳光上方、尖朝下（见 `docs/模块/关卡1-1.md` §5）。
///
/// 移植自 `src/battle/tutorial/tutorial_advice.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class TutorialAdvice : Control
{
	/// <summary>
	/// 提示文字变化（空串 = 收起）
	/// </summary>
	[Signal]
	public delegate void advice_changedEventHandler(string text);

	/// <summary>
	/// 箭头指向的目标类型
	/// </summary>
	public enum Mode
	{
		NONE,
		CARD,
		SUN,
		SHOVEL,
		POINT,
	}

	/// <summary>
	/// 呼吸周期（原版 `AnimateCurve(75, 0, counter % 75, 192, 255, ...)` = 0.75 秒）
	/// </summary>
	public const float PULSE_SECONDS = 0.75f;

	public const float ALPHA_MIN = 192.0f;

	public const float ALPHA_MAX = 255.0f;

	/// <summary>
	/// 底部小提示条停多久（原版 `MessageWidget::SetLabel()`：HINT_FAST 的 `mDuration = 500` tick）
	/// </summary>
	public const float FAST_HINT_SECONDS = 5.0f;

	/// <summary>
	/// `SeedPacketPick.xml` 的发射器偏移（系统原点 = 种子包左上角）
	/// </summary>
	public static readonly Vector2 CARD_ARROW_OFFSET = new Vector2(25.0f, 80.0f);

	/// <summary>
	/// `Arrow` 发射器的粒子色（`ParticleRed 1` / `ParticleGreen .9` / `ParticleBlue .4`）
	/// </summary>
	public static readonly Color ARROW_TINT = new Color(1.0f, 0.9f, 0.4f, 1.0f);

	/// <summary>
	/// `Position` 场一轮的秒数（= `ParticleDuration` 40 tick）与最大下漂距离
	/// </summary>
	public const float BOB_SECONDS = 0.4f;

	public const float BOB_DISTANCE = 10.0f;

	/// <summary>
	/// 阳光箭头相对阳光中心的上移（原版没有这一步，取一个不压住阳光的高度）
	/// </summary>
	public const float SUN_ARROW_LIFT = 46.0f;

	private Tween _pulse = null;

	private PanelContainer _panel;
	private Label _label;
	private PanelContainer _fast_panel;
	private Label _fast_label;
	private Control _arrow;
	private Sprite2D _tip;

	/// <summary>
	/// 底部小提示条的倒计时（`mDuration = 500` tick，到点自己收起）
	/// </summary>
	private Tween _fast_tween = null;

	/// <summary>
	/// 当前指向（NONE = 收起）
	/// </summary>
	private Mode _mode = Mode.NONE;

	/// <summary>
	/// 目标锚点（父节点局部坐标）：卡 = 种子包左上角，阳光 = 阳光中心
	/// </summary>
	private Vector2 _anchor = Vector2.Zero;

	/// <summary>
	/// 浮动驱动已经跑了多少秒（切目标时归零，同一目标内连续累加）
	/// </summary>
	private float _bob_elapsed = 0.0f;

	public override void _Ready()
	{
		_panel = GetNode<PanelContainer>("HintPanel");
		_label = GetNode<Label>("HintPanel/HintLabel");
		_fast_panel = GetNode<PanelContainer>("FastHintPanel");
		_fast_label = GetNode<Label>("FastHintPanel/FastHintLabel");
		_arrow = GetNode<Control>("Arrow");
		_tip = GetNode<Sprite2D>("Arrow/Tip");

		MouseFilter = MouseFilterEnum.Ignore;
		_panel.Hide();
		_fast_panel.Hide();
		_arrow.Hide();
		_tip.Modulate = ARROW_TINT;
		SetProcess(false);
	}

	public override void _ExitTree()
	{
		_stop_pulse();
		if (_fast_tween != null && _fast_tween.IsValid())
		{
			_fast_tween.Kill();
		}
		_fast_tween = null;
	}

	public override void _Process(double delta)
	{
		_bob_elapsed += (float)delta;
		_apply_pointer();
	}

	#region 提示条

	/// <summary>
	/// 显示一句台词；空串 = 收起
	/// </summary>
	public void show_advice(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			hide_advice();
			return;
		}
		_label.Text = text;
		_panel.Show();
		_start_pulse();
		EmitSignal(SignalName.advice_changed, text);
	}

	public void hide_advice()
	{
		_panel.Hide();
		_stop_pulse_if_idle();
	}

	/// <summary>
	/// 底部小提示条（原版 `MESSAGE_STYLE_HINT_FAST`）：显示一句；[param seconds] 到点自己收起
	/// （原版 `mDuration = 500` tick）
	///
	/// 用在「第一次捡到钱」这种战斗中临时插入的一句话：它不参与关卡流程，弹完就散，
	/// 所以不占 `HintPanel` 那条通栏（那条由 1-1 的流程事件独占）。
	/// </summary>
	public void show_fast_hint(string text, float seconds = FAST_HINT_SECONDS)
	{
		if (string.IsNullOrEmpty(text))
		{
			hide_fast_hint();
			return;
		}
		if (_fast_tween != null && _fast_tween.IsValid())
		{
			_fast_tween.Kill();
		}
		_fast_label.Text = text;
		_fast_panel.Show();
		_start_pulse();
		EmitSignal(SignalName.advice_changed, text);
		_fast_tween = CreateTween();
		_fast_tween.TweenInterval(Mathf.Max(seconds, 0.01f));
		_fast_tween.TweenCallback(Callable.From(hide_fast_hint));
	}

	public void hide_fast_hint()
	{
		if (_fast_tween != null && _fast_tween.IsValid())
		{
			_fast_tween.Kill();
		}
		_fast_tween = null;
		_fast_panel.Hide();
		_stop_pulse_if_idle();
	}

	/// <summary>
	/// 底部小提示条现在开着没有（探针 / 调试用）
	/// </summary>
	public bool is_fast_hint_visible()
	{
		return _fast_panel.Visible;
	}

	public void _start_pulse()
	{
		_stop_pulse();
		_pulse = CreateTween().SetLoops();
		_pulse.TweenMethod(Callable.From<float>(_apply_pulse), 0.0f, 1.0f, PULSE_SECONDS);
	}

	public void _stop_pulse_if_idle()
	{
		if (_panel.Visible || _fast_panel.Visible)
		{
			return;
		}
		_stop_pulse();
	}

	public void _stop_pulse()
	{
		if (_pulse != null && _pulse.IsValid())
		{
			_pulse.Kill();
		}
		_pulse = null;
		_apply_pulse(0.5f);
	}

	public void _apply_pulse(float t)
	{
		if (!IsInstanceValid(_label) || !IsInstanceValid(_fast_label))
		{
			return;
		}
		var bounce = 1.0f - Mathf.Abs(2.0f * t - 1.0f);
		var warped = 2.0f * bounce - bounce * bounce;
		var alpha = Mathf.Lerp(ALPHA_MIN, ALPHA_MAX, warped) / 255.0f;
		var label_modulate = _label.Modulate;
		label_modulate.A = alpha;
		_label.Modulate = label_modulate;
		var fast_modulate = _fast_label.Modulate;
		fast_modulate.A = alpha;
		_fast_label.Modulate = fast_modulate;
	}

	#endregion

	#region 箭头

	/// <summary>
	/// 箭头指向卡槽里的某张种子包：[param packet_top_left] = 种子包左上角（本控件的局部坐标）
	///
	/// 每帧由宿主重算（卡槽栏滑入 / 窗口改尺寸都跟得上），所以这里只更新锚点不重置浮动相位。
	/// </summary>
	public void point_at_seed_packet(Vector2 packet_top_left)
	{
		_enter_mode(Mode.CARD);
		_anchor = packet_top_left;
		_apply_pointer();
	}

	/// <summary>
	/// 箭头指向场上的一颗阳光：[param sun_center] = 阳光中心（本控件的局部坐标）
	/// </summary>
	public void point_at_sun(Vector2 sun_center)
	{
		_enter_mode(Mode.SUN);
		_anchor = sun_center;
		_apply_pointer();
	}

	/// <summary>
	/// 箭头指向卡槽右边的铲子：[param arrow_origin] = 原版 `TutorialArrowShow()`
	/// 给的系统原点（= 铲子按钮中心 x、按钮底边上方 65px，本控件的局部坐标）
	/// </summary>
	public void point_at_shovel(Vector2 arrow_origin)
	{
		_enter_mode(Mode.SHOVEL);
		_anchor = arrow_origin;
		_apply_pointer();
	}

	/// <summary>
	/// 箭头指向草坪上的**任意一个点**（[param center] 是本控件的局部坐标）：
	/// 格心用「能种那一格的中心」，指植物用「植物头顶」——与指阳光同口径，箭尖朝下
	/// （Dream `arrow_lawn()` / `arrow_plant()` 用的就是这一支）。
	/// </summary>
	public void point_at_point(Vector2 center)
	{
		_enter_mode(Mode.POINT);
		_anchor = center;
		_apply_pointer();
	}

	public void hide_pointer()
	{
		_mode = Mode.NONE;
		_bob_elapsed = 0.0f;
		_arrow.Hide();
		SetProcess(false);
	}

	public bool has_pointer()
	{
		return _mode != Mode.NONE;
	}

	/// <summary>
	/// 换目标：切到有效目标时归零浮动相位并点亮箭头，切回 NONE 时交给 `hide_pointer()`
	/// </summary>
	public void _enter_mode(Mode mode)
	{
		if (_mode == mode)
		{
			return;
		}
		_mode = mode;
		_bob_elapsed = 0.0f;
		_arrow.Position = _anchor;
		_arrow.Show();
		// 原版贴图朝下 + `ParticleStretch = -1` 上下翻转 → 指种子包 / 铲子时箭尖朝上（顶指按钮）；
		// 自加的指阳光那一步不翻，箭尖朝下对着阳光
		_tip.FlipV = mode == Mode.CARD || mode == Mode.SHOVEL;
		SetProcess(true);
	}

	/// <summary>
	/// 按当前目标摆好箭头（浮动相位由 `_process` 推进）
	/// </summary>
	public void _apply_pointer()
	{
		if (_mode == Mode.NONE)
		{
			return;
		}
		_arrow.Position = _anchor;
		var points_up = _mode == Mode.CARD || _mode == Mode.SHOVEL;
		var offset = points_up ? CARD_ARROW_OFFSET : new Vector2(0.0f, -SUN_ARROW_LIFT);
		_tip.Position = offset + new Vector2(0.0f, _bob_offset());
	}

	/// <summary>
	/// 原版粒子场 `0 EaseInOutWeak 10 EaseInOutWeak 0`：前半个寿命漂到 10、后半个寿命回 0，
	/// 段内走 `TodCurveS()`（smoothstep）；粒子一轮 40 tick，循环发射 → 0.4 秒一个来回
	/// </summary>
	public float _bob_offset()
	{
		var t = (_bob_elapsed % BOB_SECONDS) / BOB_SECONDS;
		var curve = t <= 0.5f ? _tod_curve_s(t * 2.0f) : 1.0f - _tod_curve_s((t - 0.5f) * 2.0f);
		return curve * BOB_DISTANCE;
	}

	/// <summary>
	/// 原版 `TodCurveS()`（`TodCommon.cpp`）：`3t² - 2t³`
	/// </summary>
	public static float _tod_curve_s(float t)
	{
		var x = Mathf.Clamp(t, 0.0f, 1.0f);
		return x * x * (3.0f - 2.0f * x);
	}

	#endregion
}
