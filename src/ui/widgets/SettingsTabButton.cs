using Godot;

namespace Pvz;

/// <summary>
/// 贴在面板右侧的竖排页签（`src/ui/widgets/` 的通用组件）
///
/// 移植自 `src/ui/widgets/settings_tab_button.gd`。左边贴住面板：左两角不圆、左边框为 0
/// （样式见 `UiStyle.tab_box()`）；选中态用面板同色底 + 全白边，未选中态压暗文字。
/// </summary>
public partial class SettingsTabButton : Button
{
    public const float MIN_HEIGHT = 48.0f;

    private bool _active;

    public void setup(string label_text)
    {
        Text = label_text;
        FocusMode = Control.FocusModeEnum.None;
        Alignment = HorizontalAlignment.Center;
        CustomMinimumSize = new Vector2(0.0f, MIN_HEIGHT);
        AddThemeFontSizeOverride("font_size", UiStyle.FONT_SIZE);
        var face = UiStyle.font();
        if (face != null)
        {
            AddThemeFontOverride("font", face);
        }
        AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        set_active(false);
    }

    public void set_active(bool value)
    {
        _active = value;
        AddThemeColorOverride("font_color", value ? UiStyle.TEXT : UiStyle.TEXT_MUTED);
        AddThemeColorOverride("font_hover_color", UiStyle.TEXT);
        AddThemeColorOverride("font_pressed_color", UiStyle.TEXT);
        AddThemeColorOverride("font_focus_color", UiStyle.TEXT);
        AddThemeStyleboxOverride("normal", UiStyle.tab_box(value, false));
        AddThemeStyleboxOverride("hover", UiStyle.tab_box(value, true));
        AddThemeStyleboxOverride("pressed", UiStyle.tab_box(value, true));
    }

    public bool is_active()
    {
        return _active;
    }
}
