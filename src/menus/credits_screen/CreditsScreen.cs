using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 制作名单屏（原版 `Lawn/Widget/CreditScreen.cpp`）。
///
/// 原版是整段 `Credits` reanim 演出（大脑袋、迪斯科灯、僵尸纸条……三段 phase 播完才出按钮）。
/// 那套素材 `pak/` 里**是齐的**：`Credits_Main/2/3`、`Credits_BigBrain`、`Credits_Stage`、
/// `Credits_DiscoLights`、`Credits_Throat`、`Credits_WeAreTheUndead` 等 20 余份 `.reanim` 都在，
/// 通关曲 `ZombiesOnYourLawn.ogg` 也在 `pak/sounds/`；缺的是「烘成场景 + 三段 phase 状态机」这一层，
/// 所以本屏先用**简化版**：`Credits_BigBrain.jpg` 压暗当背景 + 文字卷轴自下而上滚过，
/// 滚完露出「重放 / 主菜单」两个按钮。文案全部照 LawnStrings 的 `CREDITS_ROLES*/CREDITS_NAMES*`
/// （键里 `^` 开头的行是居中标题，比如 `^植物大战僵尸` / `^Steam版汉化`）。
///
/// 入口：颁奖屏最后一张制作名单纸条按「继续」（原版 `AwardScreen::ShowCreditScreen()`）。
/// 原版这一段还带 `MusicLoadCreditsSong()` + `MUSIC_TUNE_CREDITS_ZOMBIES_ON_YOUR_LAWN`；
/// 本屏没换曲（原版那支 ogg 在 pak 里，只是没接）。
/// </summary>
public partial class CreditsScreen : Control
{
	/// <summary>场景路径</summary>
	public const string SCENE_PATH = "res://src/menus/credits_screen/credits_screen.tscn";

	/// <summary>主菜单场景</summary>
	public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";

	/// <summary>800x600 板（与原版一致；宽屏两侧留黑）</summary>
	public static readonly Vector2 BOARD_SIZE = new Vector2(800.0f, 600.0f);

	public const string BACK_TEXTURE = "res://pak/images/Credits_BigBrain.jpg";

	public const string PLAY_BUTTON_TEXTURE = "res://pak/images/Credits_PlayButton.png";

	public const string MENU_BUTTON_TEXTURE = "res://pak/images/SeedChooser_Button2.png";

	public const string MENU_BUTTON_GLOW_TEXTURE = "res://pak/images/SeedChooser_Button2_Glow.png";

	/// <summary>按钮坐标（原版 `mReplayButton->Resize(10, 530, 125, 65)` / `mMainMenuButton->Resize(298, 554, 209, 46)`）</summary>
	public static readonly Rect2 REPLAY_RECT = new Rect2(10.0f, 530.0f, 125.0f, 65.0f);

	public static readonly Rect2 MENU_RECT = new Rect2(298.0f, 554.0f, 209.0f, 46.0f);

	/// <summary>卷轴速度（像素 / 秒）；原版整段演出约三分钟，这里按可读速度收短</summary>
	public const float SCROLL_SPEED = 46.0f;

	/// <summary>标题色（原版制作名单的米黄）</summary>
	public static readonly Color TITLE_COLOR = new Color(0.835f, 0.624f, 0.169f);

	private Control _stage = null;

	private Control _view = null;

	private Control _scroll = null;

	private VBoxContainer _lines = null;

	private TextureButton _replay = null;

	private TextureButton _menu = null;

	private Tween _tween = null;

	public override void _Ready()
	{
		_build();
		_fill_lines();
		// 等一帧让 VBoxContainer 算出内容高度，再起卷轴
		CallDeferred(nameof(_start_scroll));
	}

	#region 装配

	private void _build()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;

		var backdrop = new ColorRect
		{
			Name = "Backdrop",
			Color = Colors.Black,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(backdrop);

		_stage = new Control
		{
			Name = "Stage",
			MouseFilter = MouseFilterEnum.Ignore,
			ClipContents = true,
		};
		_stage.Size = BOARD_SIZE;
		AddChild(_stage);
		_center_stage();
		Resized += _center_stage;

		var back = new TextureRect
		{
			Name = "Back",
			Texture = AssetRegistry.get_texture(BACK_TEXTURE),
			Size = BOARD_SIZE,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
			Modulate = new Color(1.0f, 1.0f, 1.0f, 0.35f),
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_stage.AddChild(back);

		_view = new Control
		{
			Name = "ScrollView",
			Size = BOARD_SIZE,
			ClipContents = true,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_stage.AddChild(_view);

		_scroll = new Control
		{
			Name = "Scroll",
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_scroll.Position = new Vector2(0.0f, BOARD_SIZE.Y);
		_view.AddChild(_scroll);

		_lines = new VBoxContainer
		{
			Name = "Lines",
			Position = new Vector2(40.0f, 0.0f),
			Size = new Vector2(BOARD_SIZE.X - 80.0f, 0.0f),
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_lines.AddThemeConstantOverride("separation", 6);
		_scroll.AddChild(_lines);

		_replay = _make_texture_button(REPLAY_RECT, PLAY_BUTTON_TEXTURE);
		_replay.Name = "ReplayButton";
		_replay.Pressed += _restart;
		var replay_label = UiStyle.label(LawnStrings.get("CREDITS_REPLAY_BUTTON", "重放"), 16, Colors.White);
		replay_label.Position = new Vector2(33.0f, -5.0f);
		replay_label.Size = REPLAY_RECT.Size;
		replay_label.HorizontalAlignment = HorizontalAlignment.Center;
		replay_label.VerticalAlignment = VerticalAlignment.Center;
		replay_label.MouseFilter = MouseFilterEnum.Ignore;
		_replay.AddChild(replay_label);
		_stage.AddChild(_replay);

		_menu = _make_texture_button(MENU_RECT, MENU_BUTTON_TEXTURE);
		_menu.Name = "MenuButton";
		_menu.Pressed += _go_menu;
		var menu_label = UiStyle.label(LawnStrings.get("CREDITS_MAIN_MENU_BUTTON", "主菜单"), 18,
			new Color(0.165f, 0.165f, 0.353f));
		menu_label.Size = MENU_RECT.Size;
		menu_label.HorizontalAlignment = HorizontalAlignment.Center;
		menu_label.VerticalAlignment = VerticalAlignment.Center;
		menu_label.MouseFilter = MouseFilterEnum.Ignore;
		_menu.AddChild(menu_label);
		_stage.AddChild(_menu);

		_replay.Visible = false;
		_menu.Visible = false;
	}

	private void _center_stage()
	{
		if (_stage != null)
		{
			_stage.Position = ((Size - BOARD_SIZE) * 0.5f).Round();
		}
	}

	/// <summary>
	/// 一块纯贴图按钮（`panel_node` 用悬停高光）
	/// </summary>
	private TextureButton _make_texture_button(Rect2 rect, string texture_path)
	{
		var button = new TextureButton
		{
			Position = rect.Position,
			Size = rect.Size,
			FocusMode = FocusModeEnum.None,
			MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		var texture = AssetRegistry.get_texture(texture_path);
		button.TextureNormal = texture;
		button.TextureHover = texture;
		button.TexturePressed = texture;
		button.IgnoreTextureSize = true;
		button.StretchMode = TextureButton.StretchModeEnum.Scale;
		return button;
	}

	#endregion

	#region 文案与卷轴

	/// <summary>
	/// 按 LawnStrings 的 `CREDITS_ROLES1..N` / `CREDITS_NAMES1..N` 铺行：
	/// 键不存在就停；`^` 开头的是居中标题；角色行与名字行**行数一致**时左右配对，否则先角色后名字。
	/// </summary>
	private void _fill_lines()
	{
		string game_name = LawnStrings.get("CREDITS_GAMENAME", "植物大战僵尸");
		for (int i = 1; i <= 64; i++)
		{
			string roles_key = $"CREDITS_ROLES{i}";
			if (!LawnStrings.has(roles_key))
			{
				break;
			}
			string names_key = $"CREDITS_NAMES{i}";
			var roles = _split_lines(LawnStrings.has(roles_key) ? LawnStrings.get(roles_key) : "");
			var names = _split_lines(LawnStrings.has(names_key) ? LawnStrings.get(names_key) : "");
			if (i == 1)
			{
				_add_heading(game_name, 40);
				continue;
			}
			if (roles.Count == 1 && roles[0].StartsWith("^"))
			{
				string heading = roles[0].Substring(1).Trim();
				if (heading.Length == 0)
				{
					continue;
				}
				_add_heading(heading, 26);
				continue;
			}
			if (roles.Count > 0 && roles.Count == names.Count)
			{
				for (int r = 0; r < roles.Count; r++)
				{
					_add_row(roles[r], names[r]);
				}
			}
			else
			{
				foreach (var role in roles)
				{
					_add_row(role, "");
				}
				foreach (var name in names)
				{
					_add_row("", name);
				}
			}
			_add_gap(22.0f);
		}
	}

	private static List<string> _split_lines(string text)
	{
		var result = new List<string>();
		if (string.IsNullOrEmpty(text))
		{
			return result;
		}
		foreach (var raw in text.Split('\n'))
		{
			var line = raw.Trim();
			if (line.Length > 0)
			{
				result.Add(line);
			}
		}
		return result;
	}

	private void _add_heading(string text, int font_size)
	{
		var label = UiStyle.label(text, font_size, TITLE_COLOR);
		label.HorizontalAlignment = HorizontalAlignment.Center;
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		label.Size = new Vector2(BOARD_SIZE.X - 80.0f, 0.0f);
		_lines.AddChild(label);
		_add_gap(18.0f);
	}

	private void _add_row(string role, string name)
	{
		var row = new HBoxContainer
		{
			MouseFilter = MouseFilterEnum.Ignore,
		};
		row.AddThemeConstantOverride("separation", 12);
		var role_label = UiStyle.label(role, 15, TITLE_COLOR);
		role_label.CustomMinimumSize = new Vector2(320.0f, 0.0f);
		role_label.HorizontalAlignment = HorizontalAlignment.Right;
		role_label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		role_label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		role_label.MouseFilter = MouseFilterEnum.Ignore;
		row.AddChild(role_label);
		var name_label = UiStyle.label(name, 17, Colors.White);
		name_label.CustomMinimumSize = new Vector2(320.0f, 0.0f);
		name_label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		name_label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		name_label.MouseFilter = MouseFilterEnum.Ignore;
		row.AddChild(name_label);
		_lines.AddChild(row);
	}

	private void _add_gap(float height)
	{
		var gap = new Control
		{
			CustomMinimumSize = new Vector2(0.0f, height),
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_lines.AddChild(gap);
	}

	/// <summary>
	/// 起卷轴：从舞台底边滚到内容整体出画，滚完露按钮（原版 `CREDITS_END` 后 `SetVisible(true)`）
	/// </summary>
	private void _start_scroll()
	{
		if (_lines == null || _scroll == null)
		{
			return;
		}
		float height = _lines.GetCombinedMinimumSize().Y;
		_scroll.Position = new Vector2(0.0f, BOARD_SIZE.Y);
		if (_tween != null && _tween.IsValid())
		{
			_tween.Kill();
		}
		float distance = BOARD_SIZE.Y + height;
		_tween = CreateTween();
		_tween.TweenProperty(_scroll, "position:y", -height, distance / SCROLL_SPEED);
		_tween.Finished += _on_scroll_finished;
	}

	private void _on_scroll_finished()
	{
		_replay.Visible = true;
		_menu.Visible = true;
	}

	private void _restart()
	{
		_replay.Visible = false;
		_menu.Visible = false;
		_start_scroll();
	}

	#endregion

	#region 按钮

	private void _go_menu()
	{
		GlobalUtils.Instance.change_scene(START_MENU_SCENE);
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event.IsActionPressed("ui_cancel"))
		{
			GetViewport().SetInputAsHandled();
			_go_menu();
		}
	}

	#endregion
}
