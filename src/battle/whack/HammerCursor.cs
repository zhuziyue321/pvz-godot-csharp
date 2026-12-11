using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 「打僵尸」的锤子光标（原版 `CursorObject` 的 `CURSOR_TYPE_HAMMER`）。
///
/// 原版是一整段 `Hammer.reanim`：`CursorObject()` 里 `AddReanimation(-25, 16)` 造一只
/// 挂件，`PlayReanim("anim_whack_zombie", PLAY_ONCE_AND_HOLD, 0, 24)` 后把 `mAnimTime`
/// 定在 1.0（举锤定格）；点一下 `Challenge::MouseDownWhackAZombie()` 只把 `mAnimTime`
/// 拨回 0.2 让它自己挥到 8 帧末，再原地停住。这里整段交给 R2Ga 烘出来的场景，
/// 不再拼关键贴图。
///
/// 落点照原版两级偏移叠起来：光标控件在 `(鼠标 - 25, 鼠标 - 35)`，reanim 再摆 `(-25, 16)`，
/// 所以锤子原点相对鼠标是 `(-50, -19)`；挥击速度与起始相位换算见下面的常量。
///
/// 与原版的差异：
///   · 锤子露出来时藏掉系统箭头（原版换光标后箭头就不见了），收起 / 退场时还原。
///
/// 移植自 `src/battle/whack/hammer_cursor.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class HammerCursor : Node2D
{
	/// <summary>
	/// R2Ga 烘焙场景（`pak/reanim/Hammer.reanim`，三条轨道 Hammer_3 / Hammer_2 / hammer1）
	/// </summary>
	public const string ANIM_SCENE = "res://assets/reanim/battle/hammer/Hammer.scn";

	/// <summary>
	/// 挥击动作（原版 `PlayReanim("anim_whack_zombie", ...)`）
	/// </summary>
	public static readonly StringName ANIM = "Hammer_whack_zombie";

	/// <summary>
	/// 播放倍率：原版 `mAnimRate = 24`，`mAnimTime` 每 tick 加 `0.01 * 24 / 9`（9 = 该段的帧数），
	/// 帧跨 `mFrameCount - 1 = 8` 步 → 21.3 帧 / 秒；reanim 原生 12 fps，所以是 1.78 倍
	/// </summary>
	public const float ANIM_SPEED = 1.78f;

	/// <summary>
	/// 点击瞬间的起始相位：原版把 `mAnimTime = 0.2` 拨回去（归一化时间 × 8 帧 ÷ 12 fps）
	/// </summary>
	public const float SWING_START_SECONDS = 0.1333f;

	/// <summary>
	/// 锤子原点相对鼠标（原版光标控件 `(-25, -35)` + `AddReanimation(-25, 16)`）
	/// </summary>
	public static readonly Vector2 DRAW_OFFSET = new Vector2(-50.0f, -19.0f);

	/// <summary>
	/// 压在手持物之下、HUD 之上（见 <see cref="RenderLayers.UI_CURSOR"/>）
	/// </summary>
	public const int CURSOR_Z_INDEX = RenderLayers.UI_CURSOR;

	/// <summary>
	/// 现在该不该显示（宿主给：操作已放开、空手、没被面板挡住）
	/// </summary>
	private Callable _can_show = default;

	private Node2D _art = null;

	private ReanimAnimator _animator = null;

	/// <summary>
	/// 系统箭头现在是藏着的（退场 / 收起时负责还原）
	/// </summary>
	private bool _cursor_hidden = false;

	/// <summary>
	/// [param can_show] 每帧问一次；无效 Callable = 一直显示
	/// </summary>
	public void setup(Callable can_show)
	{
		_can_show = can_show;
		ZIndex = CURSOR_Z_INDEX;
		Visible = false;
		_build_art();
		SetProcess(true);
	}

	/// <summary>
	/// 装 R2Ga 场景，并按原版 `mAnimTime = 1.0` 定格在举锤那一帧
	/// </summary>
	public void _build_art()
	{
		if (_art != null)
		{
			return;
		}
		_art = new Node2D { Name = "Art", Position = DRAW_OFFSET };
		AddChild(_art);
		_animator = new ReanimAnimator { Name = "Animator" };
		if (!_animator.setup_scene(ANIM_SCENE, "Hammer"))
		{
			_animator.Free();
			_animator = null;
			return;
		}
		_art.AddChild(_animator);
		_hold_rest();
	}

	/// <summary>
	/// 举锤定格：整段播完（末帧 = 原版第 8 帧）再压成 0 倍速；原版是直接写 `mAnimTime = 1.0`
	/// </summary>
	public void _hold_rest()
	{
		if (_animator == null)
		{
			return;
		}
		_animator.set_frozen(false);
		if (!_animator.play(ANIM, false, ANIM_SPEED))
		{
			return;
		}
		float length = _animator.get_animation_length(ANIM);
		if (length > 0.0f)
		{
			_animator.seek_animation(ANIM, length);
		}
		_animator.set_frozen(true);
	}

	public override void _Process(double _delta)
	{
		var allowed = true;
		var can_show_valid = _can_show.Delegate != null || _can_show.Target != null;
		if (can_show_valid)
		{
			allowed = (bool)_can_show.Call();
		}
		Visible = allowed;
		// 游戏内箭头一律藏掉
		_set_system_cursor_hidden(allowed);
		if (Visible)
		{
			Position = GetViewport().GetMousePosition();
		}
	}

	public void _set_system_cursor_hidden(bool hidden)
	{
		if (hidden == _cursor_hidden)
		{
			return;
		}
		_cursor_hidden = hidden;
		Input.MouseMode = hidden ? Input.MouseModeEnum.Hidden : Input.MouseModeEnum.Visible;
	}

	public override void _ExitTree()
	{
		_set_system_cursor_hidden(false);
	}

	/// <summary>
	/// 点下的那一下：把相位拨回 0.2 再放开，整段挥完自己停在举锤帧（原版 `mAnimTime = 0.2`）
	/// </summary>
	public void play_swing()
	{
		if (_animator == null)
		{
			return;
		}
		_animator.set_frozen(false);
		if (!_animator.play(ANIM, false, ANIM_SPEED))
		{
			return;
		}
		_animator.seek_animation(ANIM, SWING_START_SECONDS);
	}
}
