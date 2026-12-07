using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 用户切换列表（原版 `Lawn/Widget/UserDialog.cpp`）
///
/// 三页拆成三个场景，各自一个脚本：
///   · 本文件 / `user_dialog.tscn` —— 列表页 + 编排（选中 / 双击 / 四个按钮）
///   · `new_user_dialog.tscn` / `NewUserDialog` —— 新建 / 改名输入页（原版 `NewUserDialog`）
///   · `confirm_delete_user_dialog.tscn` / `ConfirmDeleteUserDialog` —— 删除确认页
///
/// 后两个在 `_ready()` 里预建成**兄弟节点**（`AddSibling()`）：本页 `visible = false` 时它们
/// 照常显示，三页各带自己的全屏 blocker，谁显示谁挡鼠标；场景切换时随父节点一起销毁。
///
/// 视觉边界：照搬原版 `LawnDialog` —— `dialog_*` 9-slice 石框 + `button_*` 石按钮。
/// **节点、静态样式、行背景全部在 `.tscn` 里**（行背景是 6 个 `StyleBoxFlat` 子资源，
/// 经下面的导出变量接进脚本）；本文件只做「选中用哪一套」「行文本填什么」。
/// </summary>
public partial class UserDialog : Control
{
    /// <summary>面板关闭（用户点了取消 / 切换成功）</summary>
    [Signal]
    public delegate void closedEventHandler();

    /// <summary>原版双击判定：Godot 默认 0.5s，够手速慢的玩家用</summary>
    public const int DOUBLE_CLICK_INTERVAL_MSEC = 500;
    public const string SCENE_NEW_USER = "res://src/menus/start_menu/new_user_dialog.tscn";
    public const string SCENE_CONFIRM_DELETE = "res://src/menus/start_menu/confirm_delete_user_dialog.tscn";
    public const string SFX_TAP = "res://pak/sounds/tap.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

    /// <summary>
    /// 列表行背景（原版 `gUserListWidgetColors`）：六套 StyleBoxFlat 在 `user_dialog.tscn` 里定义，
    /// 未选中深蓝底 / 选中绿底，各带 hover / pressed 一档提亮
    /// </summary>
    [Export] public StyleBox row_style;
    [Export] public StyleBox row_style_hover;
    [Export] public StyleBox row_style_pressed;
    [Export] public StyleBox row_style_selected;
    [Export] public StyleBox row_style_selected_hover;
    [Export] public StyleBox row_style_selected_pressed;
    /// <summary>行文字色（未选中米色 / 选中白），值与 `.tscn` 里的行模板一致</summary>
    [Export] public Color row_text_color = new(0.921569f, 0.882353f, 0.705882f, 1.0f);
    [Export] public Color row_text_color_selected = new(1.0f, 1.0f, 1.0f, 1.0f);

    private Label _title_label;
    private VBoxContainer _rows;
    private Label _list_error;
    private Button _button_create;
    private PvzStoneButton _button_rename;
    private PvzStoneButton _button_delete;
    private PvzStoneButton _button_ok;
    private PvzStoneButton _button_cancel;

    private string _selected_name = "";
    private string _last_clicked_name = "";
    private ulong _last_clicked_msec;
    /// <summary>打开新建页之前有没有档：没有的话建完直接关面板（原版 `FinishUserDialog` 的走向）</summary>
    private bool _had_current_before_create;
    private NewUserDialog _new_user_dialog;
    private ConfirmDeleteUserDialog _confirm_dialog;
    /// <summary>用户名 → 行按钮；`_row_order` 保证列表顺序不依赖 Dictionary 的键序</summary>
    private readonly Dictionary<string, Button> _row_buttons = new();
    private readonly List<string> _row_order = new();

    public override void _Ready()
    {
        _title_label = GetNode<Label>("Panel/Title");
        _rows = GetNode<VBoxContainer>("Panel/ListView/ListFrame/Scroll/Rows");
        _list_error = GetNode<Label>("Panel/ListView/ListError");
        _button_create = GetNode<Button>("Panel/ListView/ListFrame/Scroll/Rows/CreateRow");
        _button_rename = GetNode<PvzStoneButton>("Panel/ActionGrid/Rename");
        _button_delete = GetNode<PvzStoneButton>("Panel/ActionGrid/Delete");
        _button_ok = GetNode<PvzStoneButton>("Panel/ActionGrid/Ok");
        _button_cancel = GetNode<PvzStoneButton>("Panel/ActionGrid/Cancel");

        Visible = false;
        _style_row(_button_create, false);
        _button_create.Pressed += _on_create_pressed;
        _button_rename.Pressed += _on_rename_pressed;
        _button_delete.Pressed += _on_delete_pressed;
        _button_ok.Pressed += _confirm_switch;
        _button_cancel.Pressed += _on_cancel_pressed;
        foreach (var button in new BaseButton[] { _button_create, _button_rename, _button_delete, _button_ok, _button_cancel })
        {
            button.MouseEntered += () => _play_sfx(SFX_BLEEP);
            button.Pressed += () => _play_sfx(SFX_TAP);
        }
        _build_sibling_dialogs();
    }

    //region 对外入口

    /// <summary>打开用户列表，默认选中当前用户</summary>
    public void open_list()
    {
        Visible = true;
        _title_label.Text = "你是谁？";
        _open_list(UserManager.Instance.get_current_user_name());
    }

    /// <summary>打开「建立新用户」。首次启动没有任何用户时由主菜单直接调这个</summary>
    public void open_create()
    {
        _had_current_before_create = UserManager.Instance.get_current_profile() != null;
        _open_new_user(false, "");
    }

    public void close()
    {
        Visible = false;
        _list_error.Visible = false;
        EmitSignal(SignalName.closed);
    }

    //endregion

    //region 输入

    public override void _Input(InputEvent @event)
    {
        if (!Visible)
        {
            return;
        }
        if (@event.IsActionPressed("ui_cancel"))
        {
            _on_cancel_pressed();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (@event.IsActionPressed("ui_accept"))
        {
            _confirm_switch();
            GetViewport().SetInputAsHandled();
        }
    }

    //endregion

    //region 列表页

    private void _open_list(string preferred_name)
    {
        _title_label.Text = "你是谁？";
        _rebuild_rows();
        _last_clicked_name = "";

        var target = preferred_name;
        if (string.IsNullOrEmpty(target) || !_row_buttons.ContainsKey(target))
        {
            target = UserManager.Instance.get_current_user_name();
        }
        if (string.IsNullOrEmpty(target) || !_row_buttons.ContainsKey(target))
        {
            target = _row_order.Count > 0 ? _row_order[0] : "";
        }
        _select_name(target);
        _list_error.Visible = false;
    }

    /// <summary>重建用户行：保留「建立新用户」那一行，其余行按 `UserManager` 的顺序重造</summary>
    private void _rebuild_rows()
    {
        foreach (var child in _rows.GetChildren())
        {
            if (child != _button_create)
            {
                child.Free();
            }
        }
        _row_buttons.Clear();
        _row_order.Clear();

        // 原版列表当前用户排第一，其余按名字不区分大小写排序（ProfileMgr 的 StringLessNoCase）
        var names = new List<string>();
        foreach (var name in UserManager.Instance.get_user_names())
        {
            names.Add(name);
        }
        var current_name = UserManager.Instance.get_current_user_name();
        var has_current = !string.IsNullOrEmpty(current_name) && names.Contains(current_name);
        if (has_current)
        {
            names.Remove(current_name);
        }
        // StringLessNoCase：两边都 to_lower() 后按序号比较，与源版一致
        names.Sort((a, b) => string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant()));
        if (has_current)
        {
            names.Insert(0, current_name);
        }
        foreach (var user_name in names)
        {
            var row = _make_row_button(user_name);
            var row_name = user_name;
            row.Pressed += () => _on_row_pressed(row_name);
            _rows.AddChild(row);
            _row_buttons[user_name] = row;
            _row_order.Add(user_name);
        }

        if (_button_create.GetParent() == null)
        {
            _rows.AddChild(_button_create);
        }
        _button_create.Visible = _row_order.Count < UserManager.MAX_USERS;
        _rows.MoveChild(_button_create, -1);
    }

    private void _select_name(string user_name)
    {
        _selected_name = user_name;
        foreach (var row_name in _row_order)
        {
            if (_row_buttons.TryGetValue(row_name, out var button))
            {
                _style_row(button, row_name == user_name);
            }
        }
        _refresh_action_buttons();
    }

    private void _refresh_action_buttons()
    {
        var has_selection = !string.IsNullOrEmpty(_selected_name) && _row_buttons.ContainsKey(_selected_name);
        _set_action_enabled(_button_rename, has_selection);
        _set_action_enabled(_button_delete, has_selection);
        _set_action_enabled(_button_ok, has_selection);
    }

    private static void _set_action_enabled(PvzStoneButton button, bool enabled)
    {
        button.set_action_enabled(enabled);
    }

    private void _show_list_error(string text)
    {
        _list_error.Text = text;
        _list_error.Visible = true;
    }

    private void _on_row_pressed(string user_name)
    {
        var now = Time.GetTicksMsec();
        var is_double_click = _last_clicked_name == user_name
            && now - _last_clicked_msec <= DOUBLE_CLICK_INTERVAL_MSEC;
        // 触发过双击就清记录，免得连点三下又算一次双击
        _last_clicked_name = is_double_click ? "" : user_name;
        _last_clicked_msec = now;

        _select_name(user_name);
        if (is_double_click)
        {
            _confirm_switch();
        }
    }

    private void _on_create_pressed()
    {
        open_create();
    }

    private void _on_rename_pressed()
    {
        if (string.IsNullOrEmpty(_selected_name))
        {
            _show_list_error("请选择一个用户");
            return;
        }
        _open_new_user(true, _selected_name);
    }

    private void _on_delete_pressed()
    {
        if (string.IsNullOrEmpty(_selected_name))
        {
            _show_list_error("请选择一个用户");
            return;
        }
        if (_confirm_dialog == null)
        {
            Log.Error("用户面板：删除确认页尚未就绪");
            return;
        }
        Visible = false;
        _confirm_dialog.open(_selected_name);
    }

    /// <summary>点「好」/ 双击：切到选中用户并关面板</summary>
    private void _confirm_switch()
    {
        if (string.IsNullOrEmpty(_selected_name))
        {
            _show_list_error("请选择一个用户");
            return;
        }
        var error = UserManager.Instance.switch_user(_selected_name);
        if (!string.IsNullOrEmpty(error))
        {
            _show_list_error(error);
            return;
        }
        close();
    }

    private void _on_cancel_pressed()
    {
        // 原版没有当前用户时点取消会弹创建提示；这里直接转去创建页
        if (UserManager.Instance.get_current_profile() == null)
        {
            open_create();
            return;
        }
        close();
    }

    //endregion

    //region 另两页的开关与回传

    /// <summary>预建另两页：放在本节点的父节点下（兄弟），本页隐藏时它们不受 `visible` 牵连</summary>
    private void _build_sibling_dialogs()
    {
        if (GetParent() == null)
        {
            Log.Error("用户面板：需挂进场景树后再用（另两页要作为兄弟节点摆放）");
            return;
        }

        _new_user_dialog = AssetRegistry.instantiate(SCENE_NEW_USER) as NewUserDialog;
        if (_new_user_dialog == null)
        {
            Log.Error($"用户面板：新建用户页加载失败（{SCENE_NEW_USER}）");
        }
        else
        {
            _new_user_dialog.Name = "NewUserDialog";
            AddSibling(_new_user_dialog);
            _new_user_dialog.created += _on_user_created;
            _new_user_dialog.user_renamed += _on_user_renamed;
            _new_user_dialog.canceled += _on_new_user_canceled;
        }

        _confirm_dialog = AssetRegistry.instantiate(SCENE_CONFIRM_DELETE) as ConfirmDeleteUserDialog;
        if (_confirm_dialog == null)
        {
            Log.Error($"用户面板：删除确认页加载失败（{SCENE_CONFIRM_DELETE}）");
        }
        else
        {
            _confirm_dialog.Name = "ConfirmDeleteUserDialog";
            AddSibling(_confirm_dialog);
            _confirm_dialog.confirmed += _on_user_deleted;
            _confirm_dialog.canceled += _on_delete_canceled;
        }
    }

    private void _open_new_user(bool is_rename, string old_name)
    {
        if (_new_user_dialog == null)
        {
            Log.Error("用户面板：新建用户页尚未就绪");
            return;
        }
        Visible = false;
        if (is_rename)
        {
            _new_user_dialog.open_rename(old_name);
        }
        else
        {
            _new_user_dialog.open_create();
        }
    }

    private void _on_user_created(string user_name)
    {
        Visible = true;
        if (_had_current_before_create)
        {
            _open_list(user_name);
        }
        else
        {
            close();
        }
    }

    private void _on_user_renamed(string _old_name, string new_name)
    {
        Visible = true;
        _open_list(new_name);
    }

    private void _on_new_user_canceled()
    {
        Visible = true;
        _open_list(_selected_name);
    }

    /// <summary>删除成功：回到列表并选中上一行；删光之后只能先建一个（原版 `FinishConfirmDeleteUserDialog`）</summary>
    private void _on_user_deleted(string deleted_name)
    {
        Visible = true;
        if (UserManager.Instance.get_current_profile() == null)
        {
            open_create();
            return;
        }
        _open_list(_previous_name(deleted_name));
    }

    private void _on_delete_canceled(string error)
    {
        Visible = true;
        _open_list(_selected_name);
        if (!string.IsNullOrEmpty(error))
        {
            _show_list_error(error);
        }
    }

    /// <summary>删除后选中上一行（原版 FinishDeleteUser 的 aSelIdx--），第一行则回到第一行</summary>
    private string _previous_name(string user_name)
    {
        var index = _row_order.IndexOf(user_name);
        return index > 0 ? _row_order[index - 1] : "";
    }

    //endregion

    //region 动态行

    /// <summary>
    /// 动态用户行：尺寸 / 对齐 / 字体 / focus 样式全从 `.tscn` 里那行「建立一位新用户」复刻，
    /// 只有文本是按用户名填的
    /// </summary>
    private Button _make_row_button(string text)
    {
        var button = new Button();
        button.Text = text;
        button.FocusMode = _button_create.FocusMode;
        button.Alignment = _button_create.Alignment;
        button.CustomMinimumSize = _button_create.CustomMinimumSize;
        button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        var face = _button_create.GetThemeFont("font");
        if (face != null)
        {
            button.AddThemeFontOverride("font", face);
        }
        button.AddThemeFontSizeOverride("font_size", _button_create.GetThemeFontSize("font_size"));
        var focus_style = _button_create.GetThemeStylebox("focus");
        if (focus_style != null)
        {
            button.AddThemeStyleboxOverride("focus", (StyleBox)focus_style.Duplicate());
        }
        button.MouseEntered += () => _play_sfx(SFX_BLEEP);
        button.Pressed += () => _play_sfx(SFX_TAP);
        _style_row(button, false);
        return button;
    }

    /// <summary>换一套行背景：6 个 StyleBoxFlat 都在 `.tscn` 里，这里只挑「选中 / 未选中」</summary>
    private void _style_row(Button button, bool selected)
    {
        button.AddThemeStyleboxOverride("normal", selected ? row_style_selected : row_style);
        button.AddThemeStyleboxOverride("hover", selected ? row_style_selected_hover : row_style_hover);
        button.AddThemeStyleboxOverride("pressed", selected ? row_style_selected_pressed : row_style_pressed);
        var text_color = selected ? row_text_color_selected : row_text_color;
        foreach (var key in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
        {
            button.AddThemeColorOverride(key, text_color);
        }
    }

    private void _play_sfx(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream != null)
        {
            SoundManager.Instance.play_sfx_with_pool(stream);
        }
    }

    //endregion
}
