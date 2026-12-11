using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 快捷键设置行：名称 + 「当前按键」按钮 + 「恢复默认」按钮（`src/ui/widgets/` 的组件）
///
/// 移植自 `src/ui/widgets/key_binding_row.gd`。交互（都点在右边那个按钮上）：
///   · **点一下** → 进入捕获态（文字变「按任意键…（再点=按钮）」），下一次按键即新绑定，Esc 取消；
///     捕获期间所有按键都被这一行吞掉，不会触发面板开关或穿透到下层界面；
///   · **捕获中再点一下** → 不设键，改成「屏幕按钮」：绑定变成
///     `KeyBindings.BUTTON_KEYCODE`，屏幕右下角出现这个动作的按钮，由它代替键盘
///     （键盘按原键不响）。再点一次收掉，绑定回到「未设置」。
///
/// 本组件不写数据，只发信号：
///   · `binding_changed(action, binding)` —— 由宿主转交给 `KeyBindings.set_binding()`
///   · `capture_state_changed(capturing)` —— 宿主据此决定要不要放行按键
/// </summary>
public partial class KeyBindingRow : SettingsRow
{
    [Signal]
    public delegate void binding_changedEventHandler(StringName action, GodotDictionary binding);

    [Signal]
    public delegate void capture_state_changedEventHandler(bool capturing);

    public const string TEXT_CAPTURING = "按任意键…（再点=按钮）";
    public const float KEY_BUTTON_WIDTH = 240.0f;
    public const string KEY_BUTTON_TOOLTIP = "点一下：按下任意键设置\n"
        + "捕获中再点一下：改用屏幕按钮（右下角；按钮代替键盘）\n"
        + "Esc：取消";

    /// <summary>这个行对应的动作 id（宿主按它回写）</summary>
    public StringName action;

    private GodotDictionary _binding = new();
    private Button _keyButton;
    private Button _resetButton;
    private bool _capturing;

    /// <summary>注意：不能叫 `setup()` —— 子类重写父类方法必须签名一致，这里参数多一个 action</summary>
    public void setup_key(StringName row_action, string label_text, GodotDictionary binding)
    {
        action = row_action;
        setup(label_text);
        _keyButton = UiStyle.make_button("", KEY_BUTTON_WIDTH);
        _keyButton.TooltipText = KEY_BUTTON_TOOLTIP;
        _keyButton.Pressed += _on_key_button_pressed;
        add_control(_keyButton);
        _resetButton = UiStyle.make_button("恢复默认");
        _resetButton.Pressed += _on_reset_pressed;
        add_control(_resetButton);
        set_binding(binding);
    }

    /// <summary>外部同步绑定（恢复默认 / 别人改了键之后）</summary>
    public void set_binding(GodotDictionary binding)
    {
        _binding = (GodotDictionary)binding.Duplicate();
        if (_capturing)
        {
            return;
        }
        _keyButton.Text = KeyBindings.Instance.binding_to_text(_binding);
        _keyButton.AddThemeColorOverride("font_color", UiStyle.TEXT);
    }

    public bool is_capturing()
    {
        return _capturing;
    }

    /// <summary>强制退出捕获态（面板关闭 / 切页签时调，否则下次打开还停在「按下新按键…」）</summary>
    public void cancel_capture()
    {
        if (!_capturing)
        {
            return;
        }
        _capturing = false;
        set_binding(_binding);
        EmitSignal(SignalName.capture_state_changed, false);
    }

    //region 捕获

    /// <summary>点按钮：没在捕获就进捕获；捕获中再点一次就换成「屏幕按钮」</summary>
    private void _on_key_button_pressed()
    {
        if (_capturing)
        {
            _toggle_screen_button();
            return;
        }
        _start_capture();
    }

    /// <summary>
    /// 捕获中再点一下：不设键，改成 / 收掉「屏幕按钮」
    ///
    /// 开 = 绑定变 `BUTTON_KEYCODE`，右下角出现这个动作的按钮（键盘按原键不响）；
    /// 关 = 变成未绑定，等玩家按一个新键（不把旧键捡回来）。
    /// </summary>
    private void _toggle_screen_button()
    {
        _capturing = false;
        var on = !KeyBindings.Instance.is_screen_button_on(action);
        var binding = new GodotDictionary
        {
            { "keycode", on ? KeyBindings.BUTTON_KEYCODE : 0 },
            { "ctrl", false },
            { "shift", false },
            { "alt", false },
        };
        set_binding(binding);
        EmitSignal(SignalName.capture_state_changed, false);
        EmitSignal(SignalName.binding_changed, action, binding);
    }

    private void _start_capture()
    {
        if (_capturing)
        {
            return;
        }
        _capturing = true;
        _keyButton.Text = TEXT_CAPTURING;
        _keyButton.AddThemeColorOverride("font_color", UiStyle.TEXT_CAPTURING);
        EmitSignal(SignalName.capture_state_changed, true);
    }

    public override void _Input(InputEvent @event)
    {
        if (!_capturing)
        {
            return;
        }
        if (@event is not InputEventKey key || !key.Pressed)
        {
            return;
        }
        // 捕获期间吞掉按键：既不让它触发面板开关，也不让它穿透到下层界面
        GetViewport().SetInputAsHandled();
        if (key.Echo)
        {
            return;
        }
        var keycode = (int)key.Keycode;
        if (keycode == 0)
        {
            keycode = (int)key.PhysicalKeycode;
        }
        if (keycode == 0)
        {
            return;
        }
        // 单按修饰键本身不算快捷键，继续等主键
        if (keycode == (int)Key.Ctrl || keycode == (int)Key.Shift
            || keycode == (int)Key.Alt || keycode == (int)Key.Meta)
        {
            return;
        }
        if (keycode == (int)Key.Escape && !(key.CtrlPressed || key.ShiftPressed || key.AltPressed))
        {
            cancel_capture();
            return;
        }
        _capturing = false;
        var binding = new GodotDictionary
        {
            { "keycode", keycode },
            { "ctrl", key.CtrlPressed },
            { "shift", key.ShiftPressed },
            { "alt", key.AltPressed },
        };
        set_binding(binding);
        EmitSignal(SignalName.capture_state_changed, false);
        EmitSignal(SignalName.binding_changed, action, binding);
    }

    //endregion

    private void _on_reset_pressed()
    {
        var fallback = KeyBindings.Instance.get_default(action);
        if (fallback.Count == 0)
        {
            return;
        }
        cancel_capture();
        set_binding(fallback);
        EmitSignal(SignalName.binding_changed, action, fallback);
    }
}
