using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 「打僵尸」的锤子光标（原版 `CursorObject` 的 `CURSOR_TYPE_HAMMER`）。
///
/// 原版是一整段 `Hammer.reanim`（锤头 / 锤柄 / 小件三条轨道，`anim_whack_zombie` 30 帧）。
/// R2GA 管线还没转这个 reanim，这里按第 9 帧（命中帧）的轨道变换把两张关键贴图
/// **静态合起来**：锤头 `hammer_1.png` 在鼠标点、锤柄 `Hammer_2.png` 接在左下方，
/// 两者都转 63.9°、缩 0.8；挥击靠整组绕锤头转 -0.2→0.25 rad 再回位近似。
///
/// 与原版的差异：
///   · 没有逐帧的锤柄弯折 / 小件抖动，挥击只有一次旋转；
///   · 锤子露出来时藏掉系统箭头（原版换光标后箭头就不见了），收起 / 退场时还原。
///
/// 移植自 `src/battle/whack/hammer_cursor.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class HammerCursor : Node2D
{
	/// <summary>
	/// 锤头贴图 / 锤柄贴图（`pak/reanim/` 下的原版素材）
	/// </summary>
	public const string HEAD_TEXTURE = "res://pak/reanim/hammer_1.png";

	public const string HANDLE_TEXTURE = "res://pak/reanim/Hammer_2.png";

	/// <summary>
	/// 原版第 9 帧的两条轨道变换
	/// </summary>
	public const float SPRITE_ROTATION = 1.115f;

	public const float SPRITE_SCALE = 0.8f;

	/// <summary>
	/// 锤柄中心相对锤头中心（第 9 帧 65.3,4.1 - 74.6,-29.3，乘 0.8）
	/// </summary>
	public static readonly Vector2 HANDLE_OFFSET = new Vector2(-7.4f, 26.7f);

	/// <summary>
	/// 挥击角度与时长（原版 `anim_whack_zombie` 命中段约 0.1 秒，这里放慢到 0.2 秒看得清）
	/// </summary>
	public const float SWING_BACK = -0.2f;

	public const float SWING_FORWARD = 0.25f;

	public const float SWING_SECONDS = 0.2f;

	/// <summary>
	/// 压在手持物 4092 之下、HUD 之上
	/// </summary>
	public const int CURSOR_Z_INDEX = 4091;

	/// <summary>
	/// 现在该不该显示（宿主给：操作已放开、空手、没被面板挡住）
	/// </summary>
	private Callable _can_show = default;

	private Node2D _art = null;

	private Tween _tween = null;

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

	public void _build_art()
	{
		if (_art != null)
		{
			return;
		}
		_art = new Node2D { Name = "Art" };
		AddChild(_art);
		var head = _make_sprite(HEAD_TEXTURE, "Head");
		if (head != null)
		{
			head.Position = Vector2.Zero;
		}
		var handle = _make_sprite(HANDLE_TEXTURE, "Handle");
		if (handle != null)
		{
			handle.Position = HANDLE_OFFSET;
		}
	}

	public Sprite2D _make_sprite(string path, string node_name)
	{
		var texture = AssetRegistry.get_texture(path);
		if (texture == null)
		{
			Log.Error($"锤子光标：取不到贴图 {path}");
			return null;
		}
		var sprite = new Sprite2D
		{
			Name = node_name,
			Texture = texture,
			Rotation = SPRITE_ROTATION,
			Scale = new Vector2(SPRITE_SCALE, SPRITE_SCALE),
		};
		_art.AddChild(sprite);
		return sprite;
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
	/// 点下的那一下：锤头往前压一下再回位
	/// </summary>
	public void play_swing()
	{
		if (_art == null)
		{
			return;
		}
		if (_tween != null && _tween.IsValid())
		{
			_tween.Kill();
		}
		_art.Rotation = SWING_BACK;
		_tween = CreateTween();
		_tween.TweenProperty(_art, "rotation", SWING_FORWARD, SWING_SECONDS * 0.35f)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
		_tween.TweenProperty(_art, "rotation", SWING_BACK, SWING_SECONDS * 0.65f)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
	}
}
