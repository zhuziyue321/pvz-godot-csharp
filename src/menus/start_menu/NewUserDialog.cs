using Godot;

namespace Pvz;

/// <summary>
/// 新建 / 改名输入页（原版 `Lawn/Widget/NewUserDialog.cpp`）
///
/// 新建与改名共用一个场景：原版就是同一个 `NewUserDialog`（改名时 `SetName()` 预填旧名字），
/// 标题与提示行换字，提交时按 `_mode` 走 `UserManager.add_user()` / `rename_user()`。
///
/// 校验（空名 / 重名 / 超长）由 `UserManager` 判，错误原样显示在输入框下方；
/// 提交成功先收起自己再发信号，让调用方（`UserDialog`）回到列表时不会闪一帧输入页。
///
/// 视觉：节点与静态样式全在 `new_user_dialog.tscn`（原版石框 413x344 + 石按钮），
/// 本文件只管状态与校验；不用 `UiStyle`（那套是 `MessageBox` / 设置面板的）。
/// </summary>
public partial class NewUserDialog : Control
{
    /// <summary>建好了一个用户（参数是落库后的实际名字）</summary>
    [Signal]
    public delegate void createdEventHandler(string user_name);

    /// <summary>改名成功（旧名 → 新名）。不能叫 `renamed`：`Node` 自 4.x 起自带同名信号</summary>
    [Signal]
    public delegate void user_renamedEventHandler(string old_name, string new_name);

    /// <summary>玩家取消（没有当前档时不会发：那时取消按钮隐藏、ESC 只提示）</summary>
    [Signal]
    public delegate void canceledEventHandler();

    public enum Mode
    {
        CREATE,
        RENAME,
    }

    /// <summary>原版输入框正文色 / 选中态照 `gLawnEditWidgetColors`（颜色本体写在 .tscn 的 theme_override）</summary>
    public const string SFX_TAP = "res://pak/sounds/tap.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

    private Mode _mode = Mode.CREATE;
    private string _old_name = "";

    private Label _title;
    private Label _prompt;
    private LineEdit _name_edit;
    private Label _error;
    private PvzStoneButton _ok;
    private PvzStoneButton _cancel;

    public override void _Ready()
    {
        _title = GetNode<Label>("Panel/Title");
        _prompt = GetNode<Label>("Panel/Prompt");
        _name_edit = GetNode<LineEdit>("Panel/NameEdit");
        _error = GetNode<Label>("Panel/Error");
        _ok = GetNode<PvzStoneButton>("Panel/Ok");
        _cancel = GetNode<PvzStoneButton>("Panel/Cancel");

        Visible = false;
        _name_edit.MaxLength = UserManager.MAX_NAME_LENGTH;
        _ok.Pressed += _submit;
        _cancel.Pressed += _on_cancel;
        _name_edit.TextChanged += _on_text_changed;
        _name_edit.TextSubmitted += _on_text_submitted;
        foreach (var button in new PvzStoneButton[] { _ok, _cancel })
        {
            button.MouseEntered += () => _play_sfx(SFX_BLEEP);
            button.Pressed += () => _play_sfx(SFX_TAP);
        }
    }

    //region 对外入口

    public void open_create()
    {
        _mode = Mode.CREATE;
        _old_name = "";
        Visible = true;
        _title.Text = "建立新用户";
        _prompt.Text = "请输入你的名字：";
        _error.Visible = false;
        _name_edit.Text = "";
        // 没有当前用户时不允许取消（原版会再弹「请输入名字」，这里直接不给退路）
        var has_current = UserManager.Instance.get_current_profile() != null;
        _cancel.Visible = has_current;
        _layout_buttons(!has_current);
        _name_edit.CallDeferred(Control.MethodName.GrabFocus);
    }

    /// <summary>原版 `LawnDialog` 的按钮摆法：两个按钮时左 31 / 右 207、宽 163；只剩「好」时居中</summary>
    private void _layout_buttons(bool single)
    {
        var width = _ok.CustomMinimumSize.X;
        _ok.OffsetLeft = single ? 125.0f : 31.0f;
        _ok.OffsetRight = _ok.OffsetLeft + width;
    }

    public void open_rename(string user_name)
    {
        _mode = Mode.RENAME;
        _old_name = user_name;
        Visible = true;
        _title.Text = "重命名用户";
        _prompt.Text = "请输入新的名字：";
        _error.Visible = false;
        _name_edit.Text = user_name;
        _cancel.Visible = true;
        _layout_buttons(false);
        _name_edit.GrabFocus();
        _name_edit.CaretColumn = user_name.Length;
    }

    //endregion

    public override void _Input(InputEvent @event)
    {
        if (!Visible)
        {
            return;
        }
        // 回车在这里统一收口：`_input` 早于 GUI，标记已处理就不会再触发 LineEdit 的
        // `text_submitted`，避免提交两次。
        if (@event.IsActionPressed("ui_cancel"))
        {
            _on_cancel();
            GetViewport().SetInputAsHandled();
        }
        else if (@event.IsActionPressed("ui_accept"))
        {
            _submit();
            GetViewport().SetInputAsHandled();
        }
    }

    //region 提交

    private void _submit()
    {
        var entered = UserManager.Instance.normalize_name(_name_edit.Text);
        if (_mode == Mode.CREATE)
        {
            var error = UserManager.Instance.add_user(entered);
            if (!string.IsNullOrEmpty(error))
            {
                _show_error(error);
                return;
            }
            _finish();
            EmitSignal(SignalName.created, _canonical_name(entered));
            return;
        }

        var rename_error = UserManager.Instance.rename_user(_old_name, entered);
        if (!string.IsNullOrEmpty(rename_error))
        {
            _show_error(rename_error);
            return;
        }
        var new_name = _canonical_name(entered);
        _finish();
        EmitSignal(SignalName.user_renamed, _old_name, new_name);
    }

    /// <summary>用户名的实际大小写（输入大小写不一致时，列表键要对得上）</summary>
    private static string _canonical_name(string user_name)
    {
        var profile = UserManager.Instance.get_profile(user_name);
        return profile != null ? profile.name : user_name;
    }

    private void _on_cancel()
    {
        // 首次启动没有档：原版会再弹一次，这里留在输入页并说明原因
        if (UserManager.Instance.get_current_profile() == null)
        {
            _show_error("请先创建一个用户");
            return;
        }
        _finish();
        EmitSignal(SignalName.canceled);
    }

    private void _on_text_changed(string _text)
    {
        _error.Visible = false;
    }

    private void _on_text_submitted(string _text)
    {
        _submit();
    }

    private void _show_error(string text)
    {
        _error.Text = text;
        _error.Visible = true;
    }

    private void _finish()
    {
        Visible = false;
        _error.Visible = false;
    }

    //endregion

    private void _play_sfx(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream != null)
        {
            SoundManager.Instance.play_sfx_with_pool(stream);
        }
    }
}
