using Godot;

namespace Pvz;

/// <summary>
/// 设置项的一行：左侧名称 + 右侧控件槽（`src/ui/widgets/` 的通用组件）
///
/// 移植自 `src/ui/widgets/settings_row.gd`。后续任何「名称 + 控件」型设置项都从它拼：
///     var row := SettingsRow.new()
///     row.setup("全屏")
///     row.add_control(UiStyle.make_check_box(""))
/// 右侧槽是右对齐的 HBox，可以连续挂多个控件（如「滑条 + 数值」）。
/// 名称 Label 开了 `clip_text`，最小宽度返回 0，长文案不会把面板撑宽。
/// </summary>
public partial class SettingsRow : HBoxContainer
{
    public const float MIN_HEIGHT = 40.0f;

    private Label _nameLabel;
    private HBoxContainer _content;

    public void setup(string label_text)
    {
        CustomMinimumSize = new Vector2(0.0f, MIN_HEIGHT);
        AddThemeConstantOverride("separation", 12);
        _nameLabel = UiStyle.label(label_text);
        _nameLabel.ClipText = true;
        _nameLabel.VerticalAlignment = VerticalAlignment.Center;
        _nameLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        AddChild(_nameLabel);
        _content = new HBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.End,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd,
        };
        _content.AddThemeConstantOverride("separation", 8);
        AddChild(_content);
    }

    /// <summary>往右侧槽里加控件（返回它自己，方便接着调属性）</summary>
    public Control add_control(Control control)
    {
        _content.AddChild(control);
        return control;
    }

    /// <summary>行名称（设置项标题）</summary>
    public void set_label_text(string text)
    {
        if (_nameLabel != null)
        {
            _nameLabel.Text = text;
        }
    }
}
