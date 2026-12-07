using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 自制 UI 的统一样式工厂（静态方法，跨界面复用）
///
/// 移植自 `src/ui/ui_style.gd`。项目里没有 Theme 资源（`docs/模块/主菜单.md` 记了「没搬 Dream 的 pvz_theme.tres」），
/// 自制面板一律用 `StyleBoxFlat` + `theme_override_*` 现场拼。这里把「半透明黑底 /
/// 白色边框 / 白字 / 圆角矩形」这一套集中成常量与工厂，改风格只改本文件。
///
/// 用法：`UiStyle.make_button("确定")` / `UiStyle.panel_box()` / `UiStyle.label("标题", 26)`
/// 字体取 `assets/fonts/方正少儿_GBK.ttf`，走 `AssetRegistry`（红线：不写裸 `load()`）。
/// </summary>
public static partial class UiStyle
{
    //region 配色

    /// <summary>正文白字</summary>
    public static readonly Color TEXT = new(1.0f, 1.0f, 1.0f, 1.0f);
    /// <summary>次要说明文字（半透明白）</summary>
    public static readonly Color TEXT_MUTED = new(1.0f, 1.0f, 1.0f, 0.62f);
    /// <summary>等待玩家按键时的提示色</summary>
    public static readonly Color TEXT_CAPTURING = new(1.0f, 0.92f, 0.45f, 1.0f);
    /// <summary>面板底：半透明黑</summary>
    public static readonly Color PANEL_BG = new(0.0f, 0.0f, 0.0f, 0.75f);
    /// <summary>面板边框：白</summary>
    public static readonly Color PANEL_BORDER = new(1.0f, 1.0f, 1.0f, 0.9f);
    /// <summary>未选中页签的底色 / 边框</summary>
    public static readonly Color TAB_BG = new(0.0f, 0.0f, 0.0f, 0.45f);
    public static readonly Color TAB_BORDER = new(1.0f, 1.0f, 1.0f, 0.45f);
    /// <summary>按钮三态</summary>
    public static readonly Color BUTTON_BG = new(0.0f, 0.0f, 0.0f, 0.4f);
    public static readonly Color BUTTON_BG_HOVER = new(1.0f, 1.0f, 1.0f, 0.14f);
    public static readonly Color BUTTON_BG_PRESSED = new(1.0f, 1.0f, 1.0f, 0.26f);

    //endregion

    //region 尺寸

    public const string FONT_PATH = "res://assets/fonts/方正少儿_GBK.ttf";
    public const int FONT_SIZE = 18;
    public const int FONT_SIZE_SMALL = 14;
    public const int FONT_SIZE_SECTION = 20;
    public const int FONT_SIZE_TITLE = 26;
    public const int RADIUS = 12;
    public const int BUTTON_RADIUS = 8;
    public const int BORDER_WIDTH = 2;

    //endregion

    //region 字体与文字

    /// <summary>自绘图标缓存：勾选框图标每帧重画没必要，按「勾选 / 未勾选」各存一份</summary>
    private static readonly Dictionary<string, ImageTexture> _checkIcons = new();

    /// <summary>统一字体（AssetRegistry 里有缓存，重复取不会重复加载）</summary>
    public static Font font()
    {
        return AssetRegistry.get_font(FONT_PATH);
    }

    /// <summary>一个套好字体 / 字号 / 颜色的 Label（正文白字）</summary>
    public static Label label(string text)
    {
        return label(text, FONT_SIZE, TEXT);
    }

    /// <summary>一个套好字体 / 字号 / 颜色的 Label（正文白字）</summary>
    public static Label label(string text, int font_size)
    {
        return label(text, font_size, TEXT);
    }

    /// <summary>一个套好字体 / 字号 / 颜色的 Label</summary>
    public static Label label(string text, int font_size, Color color)
    {
        var node = new Label
        {
            Text = text,
        };
        node.AddThemeColorOverride("font_color", color);
        node.AddThemeFontSizeOverride("font_size", font_size);
        var face = font();
        if (face != null)
        {
            node.AddThemeFontOverride("font", face);
        }
        return node;
    }

    /// <summary>一条 1px 白色分隔线（颜色靠 alpha 调淡）</summary>
    public static ColorRect divider(float alpha = 0.22f)
    {
        var line = new ColorRect
        {
            Color = new Color(1.0f, 1.0f, 1.0f, alpha),
            CustomMinimumSize = new Vector2(0.0f, 1.0f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        return line;
    }

    //endregion

    //region StyleBox

    /// <summary>圆角矩形：半透明底 + 白边 + 默认半径 / 边宽</summary>
    public static StyleBoxFlat box(Color bg)
    {
        return box(bg, RADIUS, PANEL_BORDER, BORDER_WIDTH, 0.0f);
    }

    /// <summary>圆角矩形：指定圆角半径</summary>
    public static StyleBoxFlat box(Color bg, int radius)
    {
        return box(bg, radius, PANEL_BORDER, BORDER_WIDTH, 0.0f);
    }

    /// <summary>圆角矩形：指定圆角半径与边框色</summary>
    public static StyleBoxFlat box(Color bg, int radius, Color border)
    {
        return box(bg, radius, border, BORDER_WIDTH, 0.0f);
    }

    /// <summary>圆角矩形：半透明底 + 可选边框</summary>
    public static StyleBoxFlat box(Color bg, int radius, Color border, int border_width, float padding = 0.0f)
    {
        var style = new StyleBoxFlat
        {
            BgColor = bg,
        };
        style.SetCornerRadiusAll(radius);
        style.SetBorderWidthAll(border_width);
        style.BorderColor = border;
        if (padding > 0.0f)
        {
            style.SetContentMarginAll(padding);
        }
        style.AntiAliasing = true;
        return style;
    }

    /// <summary>面板主体：半透明黑 + 白边 + 圆角 + 内边距</summary>
    public static StyleBoxFlat panel_box(float padding = 18.0f)
    {
        var style = box(PANEL_BG, RADIUS, PANEL_BORDER, BORDER_WIDTH, padding);
        style.ShadowColor = new Color(0.0f, 0.0f, 0.0f, 0.35f);
        style.ShadowSize = 8;
        style.ShadowOffset = new Vector2(0.0f, 3.0f);
        return style;
    }

    /// <summary>页签：左侧贴住面板 → 左边两角不圆、左边框为 0，看起来和面板连成一体</summary>
    public static StyleBoxFlat tab_box(bool active, bool hover = false)
    {
        var bg = active ? PANEL_BG : TAB_BG;
        var border = active ? PANEL_BORDER : (hover ? new Color(1.0f, 1.0f, 1.0f, 0.75f) : TAB_BORDER);
        var style = new StyleBoxFlat
        {
            BgColor = bg,
            CornerRadiusTopLeft = 0,
            CornerRadiusBottomLeft = 0,
            CornerRadiusTopRight = RADIUS,
            CornerRadiusBottomRight = RADIUS,
            BorderWidthLeft = 0,
            BorderWidthTop = BORDER_WIDTH,
            BorderWidthRight = BORDER_WIDTH,
            BorderWidthBottom = BORDER_WIDTH,
            BorderColor = border,
            ContentMarginLeft = 10.0f,
            ContentMarginRight = 12.0f,
            ContentMarginTop = 8.0f,
            ContentMarginBottom = 8.0f,
            AntiAliasing = true,
        };
        return style;
    }

    /// <summary>小圆角按钮底</summary>
    public static StyleBoxFlat button_box(Color bg)
    {
        var style = box(bg, BUTTON_RADIUS, new Color(1.0f, 1.0f, 1.0f, 0.7f), 1, 0.0f);
        style.ContentMarginLeft = 14.0f;
        style.ContentMarginRight = 14.0f;
        style.ContentMarginTop = 6.0f;
        style.ContentMarginBottom = 6.0f;
        return style;
    }

    //endregion

    //region 常用控件

    /// <summary>白字按钮（三态都是白字，靠底色区分）</summary>
    public static Button make_button(string text, float min_width = 0.0f)
    {
        var button = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None,
        };
        if (min_width > 0.0f)
        {
            button.CustomMinimumSize = new Vector2(min_width, 0.0f);
        }
        button.AddThemeFontSizeOverride("font_size", FONT_SIZE);
        var face = font();
        if (face != null)
        {
            button.AddThemeFontOverride("font", face);
        }
        foreach (var key in new[]
                 {
                     "font_color", "font_hover_color", "font_pressed_color",
                     "font_focus_color", "font_disabled_color",
                 })
        {
            button.AddThemeColorOverride(key, TEXT);
        }
        button.AddThemeStyleboxOverride("normal", button_box(BUTTON_BG));
        button.AddThemeStyleboxOverride("hover", button_box(BUTTON_BG_HOVER));
        button.AddThemeStyleboxOverride("pressed", button_box(BUTTON_BG_PRESSED));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        return button;
    }

    /// <summary>
    /// 白字勾选框（开关型设置项）
    ///
    /// 图标自绘：引擎默认主题的空方框在面板暗底上几乎看不见（等于没控件），
    /// 这里画一个 18px 的白边方框 —— **关闭状态也始终有边框**，勾选后再叠一个对勾。
    /// </summary>
    public static CheckBox make_check_box(string text)
    {
        var check = new CheckBox
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None,
        };
        check.AddThemeFontSizeOverride("font_size", FONT_SIZE);
        var face = font();
        if (face != null)
        {
            check.AddThemeFontOverride("font", face);
        }
        foreach (var key in new[]
                 {
                     "font_color", "font_hover_color", "font_pressed_color", "font_focus_color",
                 })
        {
            check.AddThemeColorOverride(key, TEXT);
        }
        check.AddThemeIconOverride("unchecked", check_box_icon(false));
        check.AddThemeIconOverride("checked", check_box_icon(true));
        return check;
    }

    /// <summary>
    /// 勾选框图标（18×18，带缓存）：白边方框 + 可选对勾
    ///
    /// 不用 `UiStyle.box()` 那种 StyleBox：`CheckBox` 的方框是 icon 画的，
    /// 主题里的 stylebox 只当背景，改边框改不到它。
    /// </summary>
    public static ImageTexture check_box_icon(bool is_checked)
    {
        var key = is_checked ? "checked" : "unchecked";
        if (_checkIcons.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var side = 18;
        var img = Image.CreateEmpty(side, side, false, Image.Format.Rgba8);
        img.Fill(new Color(0.0f, 0.0f, 0.0f, 0.0f));
        // 边框 2px：勾选时略亮，未勾选也留边（否则暗底上看不见控件）
        var border = new Color(1.0f, 1.0f, 1.0f, is_checked ? 0.95f : 0.75f);
        for (var i = 0; i < side; i++)
        {
            for (var t = 0; t < 2; t++)
            {
                img.SetPixel(i, t, border);
                img.SetPixel(i, side - 1 - t, border);
                img.SetPixel(t, i, border);
                img.SetPixel(side - 1 - t, i, border);
            }
        }
        if (is_checked)
        {
            _paint_line(img, new Vector2I(4, 9), new Vector2I(8, 12), TEXT);
            _paint_line(img, new Vector2I(8, 12), new Vector2I(13, 5), TEXT);
        }
        var tex = ImageTexture.CreateFromImage(img);
        _checkIcons[key] = tex;
        return tex;
    }

    /// <summary>在 Image 上画 2px 粗的线（Bresenham + 每点 2×2）</summary>
    private static void _paint_line(Image img, Vector2I from, Vector2I to, Color color)
    {
        var dx = Mathf.Abs(to.X - from.X);
        var dy = -Mathf.Abs(to.Y - from.Y);
        var sx = from.X < to.X ? 1 : -1;
        var sy = from.Y < to.Y ? 1 : -1;
        var err = dx + dy;
        var point = from;
        while (true)
        {
            _paint_dot(img, point, color);
            if (point == to)
            {
                break;
            }
            var doubled = err * 2;
            if (doubled >= dy)
            {
                err += dy;
                point.X += sx;
            }
            if (doubled <= dx)
            {
                err += dx;
                point.Y += sy;
            }
        }
    }

    private static void _paint_dot(Image img, Vector2I point, Color color)
    {
        for (var ox = 0; ox < 2; ox++)
        {
            for (var oy = 0; oy < 2; oy++)
            {
                var x = point.X + ox;
                var y = point.Y + oy;
                if (x >= 0 && y >= 0 && x < img.GetWidth() && y < img.GetHeight())
                {
                    img.SetPixel(x, y, color);
                }
            }
        }
    }

    /// <summary>白字滑条（数值型设置项）</summary>
    public static HSlider make_slider(float min_value, float max_value, float step)
    {
        var slider = new HSlider
        {
            MinValue = min_value,
            MaxValue = max_value,
            Step = step,
            FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new Vector2(160.0f, 0.0f),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        return slider;
    }

    /// <summary>
    /// 白字下拉框（选项型设置项）；候选项在返回的按钮上用 `AddItem()` 补也行
    ///
    /// 弹出列表走引擎默认主题（深色底 + 亮字），不单独覆盖：`PopupMenu` 的配色在
    /// `OptionButton` 上改不动，硬套本项目样式反而会出现「暗底暗字」。
    /// </summary>
    public static OptionButton make_option_button(Godot.Collections.Array<string> items = null)
    {
        var option = new OptionButton
        {
            FocusMode = Control.FocusModeEnum.None,
            CustomMinimumSize = new Vector2(160.0f, 0.0f),
        };
        option.AddThemeFontSizeOverride("font_size", FONT_SIZE);
        var face = font();
        if (face != null)
        {
            option.AddThemeFontOverride("font", face);
        }
        foreach (var key in new[]
                 {
                     "font_color", "font_hover_color", "font_pressed_color", "font_focus_color",
                 })
        {
            option.AddThemeColorOverride(key, TEXT);
        }
        option.AddThemeStyleboxOverride("normal", button_box(BUTTON_BG));
        option.AddThemeStyleboxOverride("hover", button_box(BUTTON_BG_HOVER));
        option.AddThemeStyleboxOverride("pressed", button_box(BUTTON_BG_PRESSED));
        option.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        if (items != null)
        {
            foreach (var item in items)
            {
                option.AddItem(item);
            }
        }
        return option;
    }

    /// <summary>白字单行输入框（文本型设置项）；`placeholder` 为空就不显示占位文案</summary>
    public static LineEdit make_line_edit(string text, string placeholder = "")
    {
        var edit = new LineEdit
        {
            Text = text,
            PlaceholderText = placeholder,
            CustomMinimumSize = new Vector2(200.0f, 0.0f),
        };
        edit.AddThemeFontSizeOverride("font_size", FONT_SIZE);
        var face = font();
        if (face != null)
        {
            edit.AddThemeFontOverride("font", face);
        }
        edit.AddThemeColorOverride("font_color", TEXT);
        edit.AddThemeColorOverride("font_placeholder_color", TEXT_MUTED);
        edit.AddThemeColorOverride("font_selected_color", TEXT);
        edit.AddThemeColorOverride("caret_color", TEXT);
        edit.AddThemeColorOverride("selection_color", new Color(1.0f, 1.0f, 1.0f, 0.25f));
        edit.AddThemeStyleboxOverride("normal", box(BUTTON_BG, BUTTON_RADIUS, TAB_BORDER, 1, 8.0f));
        edit.AddThemeStyleboxOverride("focus", box(BUTTON_BG_HOVER, BUTTON_RADIUS, PANEL_BORDER, 1, 8.0f));
        return edit;
    }

    //endregion
}
