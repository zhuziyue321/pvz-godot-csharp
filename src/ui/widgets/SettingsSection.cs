using Godot;

namespace Pvz;

/// <summary>
/// 设置页里的一个分组：标题 + 分隔线 + 内容槽
///
/// 移植自 `src/ui/widgets/settings_section.gd`。页面里用 `SettingsPage.add_section("快捷键")`
/// 拿一个，再 `add_content()` 塞行。
/// </summary>
public partial class SettingsSection : VBoxContainer
{
    private VBoxContainer _body;

    public void setup(string title)
    {
        AddThemeConstantOverride("separation", 8);
        AddChild(UiStyle.label(title, UiStyle.FONT_SIZE_SECTION));
        AddChild(UiStyle.divider());
        _body = new VBoxContainer();
        _body.AddThemeConstantOverride("separation", 6);
        AddChild(_body);
    }

    /// <summary>往分组里加一行 / 说明 / 任意控件</summary>
    public Control add_content(Control control)
    {
        _body.AddChild(control);
        return control;
    }
}
