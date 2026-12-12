using Godot;
using System;

namespace Pvz;

/// <summary>
/// 设置面板（autoload: SettingsPanel）
///
/// 移植自 `src/core/autoload/settings_panel.gd`。为什么是 autoload 而不是场景：
/// `GlobalUtils.change_scene()` 会把 `current_scene` 整棵换掉，挂在场景里的面板会随之销毁；
/// 做成常驻层才能在任何界面（默认点右下角按钮）呼出、关掉后回到原状态。
///
/// 分工：
///   · 本文件 —— 生命周期、层号、输入拦截（开关 / 面板开着时吃掉按键）
///   · `SettingsScreen` —— 界面壳（样式、页签、页路由）
///   · `KeyBindings` —— 快捷键数据（默认值 / 改绑 / 存档）
///   · 模组 —— 走 `register_page()` 挂自己的页签（`unregister_page()` 摘）
///
/// 输入拦截的两个要点：
///   1. 开关走 `_input`（早于下层的 `_unhandled_input`），否则标题画面「任意按键进主菜单」
///      会抢在面板前面把场景切走；
///   2. 面板打开时把按键全部吃掉，避免穿透 —— 鼠标靠 `SettingsScreen` 铺满全屏的
///      `MOUSE_FILTER_STOP` 拦截。
///
/// 唯一的例外是**输入框里的编辑键**：`_input` 早于 GUI（与 `new_user_dialog` 里那句注释同口径），
/// 面板如果连字符键一起吞，`LineEdit` 一个字节都收不到（模组设置项 / 调试页的输入框都在这条路上）。
/// `_is_text_editing_key()` 只给「打字 / 编辑」放行，功能键仍被吞掉，不会漏到下层界面。
/// </summary>
public partial class SettingsPanel : CanvasLayer
{
    /// <summary>画布层号：盖在所有场景与弹窗之上</summary>
    public const int LAYER = 128;

    /// <summary>输入框里要放行的编辑键（字符键看 `unicode`，其余看这些键码）</summary>
    private static readonly Key[] TEXT_EDIT_KEYS =
    {
        Key.Backspace, Key.Delete, Key.Left, Key.Right, Key.Home, Key.End,
        Key.Enter, Key.KpEnter,
    };

    /// <summary>输入框里要放行的 Ctrl / Cmd 组合键（复制 / 粘贴 / 剪切 / 全选 / 撤销）</summary>
    private static readonly Key[] TEXT_EDIT_MODIFIER_KEYS =
    {
        Key.A, Key.C, Key.V, Key.X, Key.Z, Key.Y,
    };

    public static SettingsPanel Instance { get; private set; }

    public SettingsScreen screen;

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public override void _Ready()
    {
        Layer = LAYER;
        // 以后进关卡暂停时（`get_tree().paused`）面板和它的输入仍然可用
        ProcessMode = ProcessModeEnum.Always;
        SetProcessInput(true);
        screen = new SettingsScreen
        {
            Name = "SettingsScreen",
            Visible = false,
        };
        AddChild(screen);
        Log.Info("设置面板：已就绪（" + KeyBindings.Instance.action_text(KeyBindings.ACTION_TOGGLE_SETTINGS) + " 呼出）");
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey key)
        {
            return;
        }
        if (key.Echo || !key.Pressed)
        {
            return;
        }
        if (screen == null)
        {
            return;
        }
        // 正在等玩家按新键：按键归 `KeyBindingRow`，这里不插手
        if (screen.is_capturing())
        {
            return;
        }
        if (key.IsActionPressed(KeyBindings.ACTION_TOGGLE_SETTINGS))
        {
            toggle();
            GetViewport().SetInputAsHandled();
            return;
        }
        // 面板开着时吃掉其它按键，免得穿透到下层界面；输入框有焦点时把编辑键让过去
        if (screen.Visible)
        {
            if (_is_text_editing_key(key))
            {
                return;
            }
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>
    /// 这一下按键该不该交给输入框（焦点在 `LineEdit` / `TextEdit` 里，且是打字 / 编辑键）
    ///
    /// 不是「有焦点就全放」：F1~F12、Esc 这类功能键仍由面板吞掉，
    /// 否则会漏到下层（标题画面「任意键进主菜单」、战斗里的暂停 / 卡槽快捷键）。
    /// </summary>
    private bool _is_text_editing_key(InputEventKey key)
    {
        var focus = GetViewport().GuiGetFocusOwner();
        if (focus is not LineEdit && focus is not TextEdit)
        {
            return false;
        }
        if (key.CtrlPressed || key.MetaPressed)
        {
            return Array.IndexOf(TEXT_EDIT_MODIFIER_KEYS, key.Keycode) >= 0;
        }
        if (key.AltPressed)
        {
            return false;
        }
        if (key.Unicode > 0)
        {
            return true;
        }
        return Array.IndexOf(TEXT_EDIT_KEYS, key.Keycode) >= 0;
    }

    //region 开关

    public void toggle()
    {
        if (screen.Visible)
        {
            close();
        }
        else
        {
            open();
        }
    }

    public void open()
    {
        // 面板按视口摆（安卓上 CanvasLayer 下的父级可能停在 0 尺寸）：开之前再钉一次
        PvzViewportFit.fit(screen);
        screen.open();
        Log.Info("设置面板：打开（" + KeyBindings.Instance.action_text(KeyBindings.ACTION_TOGGLE_SETTINGS) + " 关闭）");
    }

    public void close()
    {
        if (!screen.Visible)
        {
            return;
        }
        screen.close();
        Log.Info("设置面板：关闭");
    }

    public bool is_open()
    {
        return screen.Visible;
    }

    //endregion

    //region 页签注册（模组用）

    /// <summary>
    /// 给设置面板加一个页签 + 一页，返回是否成功
    ///
    /// 模组在自己的 `on_load()` 里调；`key` 全局唯一（建议 `&lt;模组id&gt;:&lt;用途&gt;`），
    /// 重复注册只告警不覆盖。`builder` 收到 `SettingsPage`，用它的 `add_*` 拼内容；
    /// 不传就是一个空页（内容以后再补）。
    /// </summary>
    public bool register_page(StringName key, string tab_title, Action<SettingsPage> builder = null)
    {
        if (screen == null)
        {
            Log.Error($"设置面板：界面尚未就绪，无法注册页签「{tab_title}」");
            return false;
        }
        return screen.add_page(key, tab_title, builder);
    }

    /// <summary>摘掉模组注册的页签（模组 `on_unload()` 里调；核心页签不能用这个摘）</summary>
    public bool unregister_page(StringName key)
    {
        if (screen == null)
        {
            return false;
        }
        if (!screen.remove_page(key))
        {
            Log.Warn($"设置面板：页签 key「{key}」不存在，无法移除");
            return false;
        }
        return true;
    }

    //endregion
}
