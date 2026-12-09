using Godot;
using System;

namespace Pvz;

/// <summary>
/// 悬浮提示（原版 `Lawn/ToolTipWidget.cpp`）：米黄底 + 黑边，标题一行加粗居中，正文按宽度折行。
///
/// 原版参数：
///   · 底色 `Color(255,255,200)`，1 px 黑框；
///   · 标题 `FONT_TINYBOLD` 居中，正文 `FONT_PICO129`（基线间距 ascent + 2）；
///   · 正文先按 `max(标题宽, 警告宽) - 30`（不小于 100）折行，再按最长行算宽度；
///   · 位置默认「卡片正下方居中」（选卡界面 `mY = aSeedY + 70`），越界贴边。
///
/// 本工程没有位图字，标题用 13 号、正文 12 号方正少儿（与原版 8 px 高近似）。
/// 用法：`ToolTipPanel.For(node).show_tip(标题, 正文)` / `hide_tip()`。
/// </summary>
public partial class ToolTipPanel : Control
{
	/// <summary>
	/// 底色（原版 `Color(255, 255, 200, 255)`）
	/// </summary>
	public static readonly Color BACKGROUND = new Color(1.0f, 1.0f, 200.0f / 255.0f, 1.0f);

	/// <summary>
	/// 正文折行宽度下限（原版 `mGetsLinesWidth = max(aMaxWidth - 30, 100)`）
	/// </summary>
	public const float TEXT_MIN_WIDTH = 100.0f;

	public const float TEXT_MAX_WIDTH = 230.0f;

	public const float PADDING_X = 6.0f;

	public const float PADDING_Y = 6.0f;

	private const string FONT_PATH = "res://assets/fonts/方正少儿_GBK.ttf";

	private Panel _panel = null;

	private Label _title = null;

	private Label _body = null;

	private Label _warning = null;

	private string _pending_title = "";

	private string _pending_body = "";

	private string _pending_warning = "";

	private Vector2 _anchor = Vector2.Zero;

	/// <summary>
	/// 取（必要时建一个）挂在当前场景根下的提示层；每帧位置靠 anchor 重算
	/// </summary>
	public static ToolTipPanel For(Node context)
	{
		if (context == null || !context.IsInsideTree())
		{
			return null;
		}
		Node root = context.GetTree().CurrentScene;
		if (root == null)
		{
			return null;
		}
		var overlay = root.GetNodeOrNull<CanvasLayer>("ToolTipOverlay");
		if (overlay == null)
		{
			overlay = new CanvasLayer { Name = "ToolTipOverlay", Layer = 200 };
			root.AddChild(overlay);
		}
		var tip = overlay.GetNodeOrNull<ToolTipPanel>("ToolTip");
		if (tip == null)
		{
			tip = new ToolTipPanel { Name = "ToolTip", MouseFilter = MouseFilterEnum.Ignore };
			overlay.AddChild(tip);
		}
		return tip;
	}

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Ignore;
		Visible = false;
		_panel = new Panel { Name = "Bg", MouseFilter = MouseFilterEnum.Ignore };
		var style = new StyleBoxFlat
		{
			BgColor = BACKGROUND,
			BorderColor = Colors.Black,
		};
		style.SetBorderWidthAll(1);
		style.SetCornerRadiusAll(0);
		_panel.AddThemeStyleboxOverride("panel", style);
		AddChild(_panel);

		var font = ResourceLoader.Exists(FONT_PATH) ? GD.Load<Font>(FONT_PATH) : null;
		_title = _make_label(font, 13, HorizontalAlignment.Center);
		_warning = _make_label(font, 12, HorizontalAlignment.Center);
		_warning.AddThemeColorOverride("font_color", new Color(1.0f, 0.0f, 0.0f));
		_body = _make_label(font, 12, HorizontalAlignment.Center);
		if (_pending_title != "" || _pending_body != "" || _pending_warning != "")
		{
			_layout(_pending_title, _pending_body, _pending_warning, _anchor);
		}
	}

	private Label _make_label(Font font, int font_size, HorizontalAlignment align)
	{
		var label = new Label
		{
			MouseFilter = MouseFilterEnum.Ignore,
			HorizontalAlignment = align,
			VerticalAlignment = VerticalAlignment.Top,
			AutowrapMode = TextServer.AutowrapMode.Off,
		};
		if (font != null)
		{
			label.AddThemeFontOverride("font", font);
		}
		label.AddThemeFontSizeOverride("font_size", font_size);
		label.AddThemeColorOverride("font_color", Colors.Black);
		AddChild(label);
		return label;
	}

	/// <summary>
	/// 在 [param card_bottom_center] 正下方居中显示提示（屏幕坐标）
	/// </summary>
	public void show_tip(string title, string body, Vector2 card_bottom_center, string warning = "")
	{
		if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(body))
		{
			hide_tip();
			return;
		}
		_pending_title = title ?? "";
		_pending_body = body ?? "";
		_pending_warning = warning ?? "";
		_anchor = card_bottom_center;
		if (_panel == null)
		{
			// 还没入树：先记下，`_Ready` 再排版
			return;
		}
		_layout(_pending_title, _pending_body, _pending_warning, _anchor);
	}

	/// <summary>
	/// 用卡定义直接出提示（标题 = 植物名，正文 = 图鉴描述）
	/// </summary>
	public void show_card(CardDef card, Vector2 card_bottom_center, string warning = "")
	{
		if (card == null)
		{
			hide_tip();
			return;
		}
		string body = card.plant_def != null ? card.plant_def.desc : "";
		show_tip(card.display_name, body, card_bottom_center, warning);
	}

	public void hide_tip()
	{
		_pending_title = "";
		_pending_body = "";
		_pending_warning = "";
		Visible = false;
	}

	public bool is_showing()
	{
		return Visible;
	}

	public void _layout(string title, string body, string warning, Vector2 anchor)
	{
		_title.Text = title;
		_title.Visible = title != "";
		_warning.Text = warning;
		_warning.Visible = warning != "";
		_body.Text = body;
		_body.Visible = body != "";

		_title.Size = new Vector2(TEXT_MAX_WIDTH, 0.0f);
		_title.Position = new Vector2(PADDING_X, PADDING_Y);
		float text_width = TEXT_MAX_WIDTH;
		_title.Size = new Vector2(text_width, 18.0f);
		_warning.Size = new Vector2(text_width, 0.0f);
		_title.ResetSize();
		_warning.ResetSize();

		float width = Mathf.Max(text_width,
			Mathf.Max(_title.GetMinimumSize().X, _warning.GetMinimumSize().X));
		width = Mathf.Clamp(width, TEXT_MIN_WIDTH, TEXT_MAX_WIDTH);

		_body.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_body.CustomMinimumSize = new Vector2(width, 0.0f);
		_body.Size = new Vector2(width, 0.0f);
		_body.ResetSize();

		float y = PADDING_Y;
		_title.Position = new Vector2(PADDING_X, y);
		_title.Size = new Vector2(width, _title.GetMinimumSize().Y);
		if (_title.Visible)
		{
			y += _title.Size.Y + 2.0f;
		}
		_warning.Position = new Vector2(PADDING_X, y);
		_warning.Size = new Vector2(width, _warning.GetMinimumSize().Y);
		if (_warning.Visible)
		{
			y += _warning.Size.Y + 2.0f;
		}
		_body.Position = new Vector2(PADDING_X, y);
		_body.Size = new Vector2(width, _body.GetMinimumSize().Y);

		var size = new Vector2(width + PADDING_X * 2.0f,
			y + (_body.Visible ? _body.GetMinimumSize().Y : 0.0f) + PADDING_Y);
		Size = size;
		_panel.Position = Vector2.Zero;
		_panel.Size = size;

		// 原版：卡片正下方 = `aSeedY + 70`（卡片高 70，正好贴底），越界贴边
		var viewport = GetViewportRect().Size;
		var pos = new Vector2(anchor.X - size.X * 0.5f, anchor.Y);
		pos.X = Mathf.Clamp(pos.X, 0.0f, Mathf.Max(0.0f, viewport.X - size.X));
		pos.Y = Mathf.Clamp(pos.Y, 0.0f, Mathf.Max(0.0f, viewport.Y - size.Y));
		Position = pos;
		Visible = true;
	}
}
