using Godot;
using System;
using System.Globalization;

namespace Pvz;

/// <summary>
/// 设置面板里的一个页面（可滚动）
///
/// 移植自 `src/ui/widgets/settings_page.gd`。组件清单（后续加功能直接拼，不用碰面板壳）：
///   · `add_section(title)`            分组标题 + 分隔线
///   · `add_row("名称")`               名称 + 右侧控件槽
///   · `add_hint("说明")`              灰色说明文字（自动换行）
///   · `add_toggle(...)`               开关行（bool）
///   · `add_slider(...)`               滑条 + 数值显示行（float）
///   · `add_option(...)`               下拉框行（枚举下标 int）
///   · `add_text(...)`                 单行输入行（String）
///   · `add_gap(8)` / `add_node(x)`    空白 / 任意控件
///   · `add_footer_node(x)`            页脚（固定贴在页面底部，不随内容滚动）
///   · `set_body(x)`                   整页换成自定义布局（左右分栏这类，藏掉默认滚动列表）
///
/// 两种搭法：
///   · `setup()`        —— 独占一页，自带 ScrollContainer（设置面板的页签页）
///   · `setup_inline()` —— 内嵌，不建滚动区，`add_*` 直接落在本节点下（模组详情里嵌设置项）
///
/// 横向滚动关掉：内容宽度跟着面板走；纵向由 ScrollContainer 兜住。
///
/// 与源版唯一的类型差异：GDScript 的 `Callable` 回调在这里是 C# 委托（`Action&lt;T&gt;`），
/// 语义不变（为空 = 不接回调）。
/// </summary>
public partial class SettingsPage : VBoxContainer
{
    private VBoxContainer _list;
    private ScrollContainer _scroll;
    private HBoxContainer _footer;

    /// <summary>独占一页：内容超长时由自己的 ScrollContainer 滚动</summary>
    public void setup()
    {
        _apply_common();

        _scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        AddChild(_scroll);

        _list = _make_list();
        _scroll.AddChild(_list);
        _build_footer();
    }

    /// <summary>
    /// 内嵌用：外层已经有滚动容器时用这个，避免 ScrollContainer 套 ScrollContainer
    /// （内层算不出高度，内容会被压扁）。模组详情里的设置项就是这样嵌进去的。
    /// </summary>
    public void setup_inline()
    {
        _apply_common();
        _list = _make_list();
        AddChild(_list);
        _build_footer();
    }

    private void _apply_common()
    {
        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 10);
    }

    private VBoxContainer _make_list()
    {
        var list = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        list.AddThemeConstantOverride("separation", 10);
        return list;
    }

    /// <summary>页脚放在滚动区外面：内容再长也贴着页面底部</summary>
    private void _build_footer()
    {
        _footer = new HBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.End,
        };
        _footer.AddThemeConstantOverride("separation", 8);
        _footer.Visible = false;
        AddChild(_footer);
    }

    //region 内容

    public SettingsSection add_section(string title)
    {
        var section = new SettingsSection();
        section.setup(title);
        _list.AddChild(section);
        return section;
    }

    public SettingsRow add_row(string label_text)
    {
        var row = new SettingsRow();
        row.setup(label_text);
        _list.AddChild(row);
        return row;
    }

    /// <summary>
    /// 灰色说明文字；换行交给 Godot（`AUTOWRAP_WORD_SMART` 对中文按字断，长了会断在词中间，
    /// 需要固定断点时在文案里手写 `\n`）
    /// </summary>
    public Label add_hint(string text)
    {
        var hint = UiStyle.label(text, UiStyle.FONT_SIZE_SMALL, UiStyle.TEXT_MUTED);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _list.AddChild(hint);
        return hint;
    }

    /// <summary>空白间隔（名字不能叫 `add_spacer`：BoxContainer 自带同名方法，重写会签名冲突）</summary>
    public Control add_gap(float height)
    {
        var gap = new Control
        {
            CustomMinimumSize = new Vector2(0.0f, height),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _list.AddChild(gap);
        return gap;
    }

    public Control add_node(Control control)
    {
        _list.AddChild(control);
        return control;
    }

    /// <summary>页脚控件（右对齐、贴页面底部；放了东西才显示）</summary>
    public Control add_footer_node(Control control)
    {
        _footer.AddChild(control);
        _footer.Visible = true;
        return control;
    }

    /// <summary>
    /// 整页换成自定义布局：藏掉默认的滚动列表，插一个撑满页面的控件（页脚位置不变）
    ///
    /// 用于左右分栏这类「自己管滚动」的页面（如模组列表 `ModsBrowser`）。
    /// 换完之后不要再调本页的 `add_*` —— 那些会落到已隐藏的默认列表里，看不见。
    /// 只在 `setup()` 模式下有意义；`setup_inline()` 没有自己的滚动区，这里只挪位置。
    /// </summary>
    public Control set_body(Control control)
    {
        if (_scroll != null)
        {
            _scroll.Visible = false;
        }
        control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        control.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        AddChild(control);
        // 插在页脚前面，页脚才还在最底下
        MoveChild(control, _footer.GetIndex());
        return control;
    }

    /// <summary>开关型设置项；<paramref name="on_toggled"/> 收到 bool</summary>
    public SettingsRow add_toggle(string label_text, bool value, Action<bool> on_toggled = null)
    {
        var row = add_row(label_text);
        var check = UiStyle.make_check_box("");
        check.ButtonPressed = value;
        if (on_toggled != null)
        {
            check.Toggled += pressed => on_toggled(pressed);
        }
        row.add_control(check);
        return row;
    }

    /// <summary>数值型设置项（滑条 + 右侧数值）；<paramref name="on_changed"/> 收到 float</summary>
    public SettingsRow add_slider(string label_text, float min_value, float max_value, float step,
        float value, Action<float> on_changed = null)
    {
        var row = add_row(label_text);
        var slider = UiStyle.make_slider(min_value, max_value, step);
        slider.Value = value;
        var value_label = UiStyle.label(FormatNumber(Mathf.Snapped(value, step)),
            UiStyle.FONT_SIZE_SMALL, UiStyle.TEXT_MUTED);
        value_label.CustomMinimumSize = new Vector2(48.0f, 0.0f);
        value_label.HorizontalAlignment = HorizontalAlignment.Right;
        slider.ValueChanged += new_value =>
        {
            value_label.Text = FormatNumber(Mathf.Snapped((float)new_value, step));
            on_changed?.Invoke((float)new_value);
        };
        row.add_control(slider);
        row.add_control(value_label);
        return row;
    }

    /// <summary>
    /// 选项型设置项（下拉框）；<paramref name="on_changed"/> 收到选中项的下标（int）
    ///
    /// 下标与 `items` 一一对应，文案改了下标不变；要存的是「第几项」而不是文案。
    /// </summary>
    public SettingsRow add_option(string label_text, Godot.Collections.Array<string> items, int selected,
        Action<int> on_changed = null)
    {
        var row = add_row(label_text);
        var option = UiStyle.make_option_button(items);
        if (option.ItemCount > 0)
        {
            option.Select(Mathf.Clamp(selected, 0, option.ItemCount - 1));
        }
        if (on_changed != null)
        {
            option.ItemSelected += index => on_changed((int)index);
        }
        row.add_control(option);
        return row;
    }

    /// <summary>
    /// 文本型设置项（单行输入框）；<paramref name="on_changed"/> 每次改动都来（逐字），
    /// <paramref name="on_submitted"/> 只在回车确认时来一次（适合记日志 / 落盘，别在逐字回调里写盘）
    /// </summary>
    public SettingsRow add_text(string label_text, string value, string placeholder = "",
        Action<string> on_changed = null, Action<string> on_submitted = null)
    {
        var row = add_row(label_text);
        var edit = UiStyle.make_line_edit(value, placeholder);
        if (on_changed != null)
        {
            edit.TextChanged += text => on_changed(text);
        }
        if (on_submitted != null)
        {
            edit.TextSubmitted += text => on_submitted(text);
        }
        row.add_control(edit);
        return row;
    }

    /// <summary>数值显示文案：与 GDScript 的 `str(snappedf(...))` 同口径（不带多余小数）</summary>
    private static string FormatNumber(float value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    //endregion
}
