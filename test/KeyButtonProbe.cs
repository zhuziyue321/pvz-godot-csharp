using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 探针：快捷键页「点两次 → 屏幕按钮」这条链路
///
/// 验四件事：
///   1. 绑成按钮后 InputMap 里没有事件（键盘按原键不响）；
///   2. 右上角那一列里出现这个动作的按钮；
///   3. `trigger_action()` 合成的按键能被 `_input` 里的 `IsActionPressed()` 认到；
///   4. 收掉按钮后回到「未设置」，InputMap 仍然没有事件。
///
/// 跑法：`godot --headless --path . res://test/key_button_probe.tscn`（退出码 0 = PASS）。
/// 探针会把改动还原（写回原来的绑定），不污染 `user://settings.cfg`。
/// </summary>
public partial class KeyButtonProbe : Node
{
    private readonly StringName _action = KeyBindings.ACTION_SHOVEL;
    private int _hits;
    private bool _ok = true;

    public override async void _Ready()
    {
        var bindings = KeyBindings.Instance;
        var original = bindings.get_binding(_action);

        // 1. 绑成「按钮」：InputMap 摘事件，按钮出现
        bindings.set_screen_button_on(_action, true);
        Check(bindings.is_screen_button_on(_action), "绑定变成按钮");
        Check(InputMap.ActionGetEvents(_action).Count == 0, "按钮模式不挂键盘事件");
        var button = bindings.GetNodeOrNull<Button>(
            $"ScreenShortcuts/Margin/Buttons/ScreenButton_{ButtonName()}");
        Check(button != null, "右上角出现按钮");
        if (button != null)
        {
            Check(button.Text == bindings.get_label(_action), "按钮文字 = 动作名");
        }

        // 2. 点按钮：合成的按键要能被 _input 认到
        bindings.trigger_action(_action);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(_hits == 1, $"合成按键命中一次（实际 {_hits}）");
        Check(InputMap.ActionGetEvents(_action).Count == 0, "松手后临时事件已摘掉");

        // 3. 再点两次收掉：回到未设置
        bindings.set_screen_button_on(_action, false);
        Check(!bindings.is_screen_button_on(_action), "按钮模式已收掉");
        Check(bindings.binding_to_text(bindings.get_binding(_action)) == "未设置",
            "收掉后显示未设置");
        Check(bindings.GetNodeOrNull<Button>(
            $"ScreenShortcuts/Margin/Buttons/ScreenButton_{ButtonName()}") == null, "按钮节点已移除");

        // 还原成探针跑之前的绑定
        bindings.set_binding(_action,
            original.GetValueOrDefault("keycode", 0).AsInt32(),
            original.GetValueOrDefault("ctrl", false).AsBool(),
            original.GetValueOrDefault("shift", false).AsBool(),
            original.GetValueOrDefault("alt", false).AsBool());

        Log.Info(_ok ? "probe: key button PASS" : "probe: key button FAIL");
        GetTree().Quit(_ok ? 0 : 1);
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey key && key.Pressed && !key.Echo && key.IsActionPressed(_action))
        {
            _hits += 1;
        }
    }

    /// <summary>屏幕按钮的节点名（`KeyBindings` 里把 action 的 `.` 换成了 `_`）</summary>
    private string ButtonName()
    {
        return _action.ToString().Replace('.', '_');
    }

    private void Check(bool condition, string what)
    {
        if (condition)
        {
            Log.Info($"probe: ok — {what}");
            return;
        }
        _ok = false;
        Log.Error($"probe: FAIL — {what}");
    }
}
