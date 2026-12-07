using Godot;

namespace Pvz;

/// <summary>
/// 删除用户确认页（原版 `Lawn/Widget/UserDialog.cpp` 的 `ConfirmDeleteUserDialog`）
///
/// 只做「是 / 否」：删除动作在这里调 `UserManager.delete_user()`，成功发 `confirmed`，
/// 失败发 `canceled(错误)` 让列表页把原因显示在列表下方（原版删除失败也是回 `UserDialog` 报错）。
/// 「删光之后只能先建一个」属于流程，归 `UserDialog` 管，这里不碰。
///
/// 视觉：节点与静态样式全在 `confirm_delete_user_dialog.tscn`（同款石框 413x344）。
/// </summary>
public partial class ConfirmDeleteUserDialog : Control
{
    /// <summary>删除成功（参数是被删掉的名字）</summary>
    [Signal]
    public delegate void confirmedEventHandler(string user_name);

    /// <summary>玩家点了「否」，或删除被 `UserManager` 拒绝（<paramref name="error"/> 为空表示是主动取消）</summary>
    [Signal]
    public delegate void canceledEventHandler(string error);

    public const string SFX_TAP = "res://pak/sounds/tap.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

    private string _user_name = "";

    private Label _prompt;
    private PvzStoneButton _yes;
    private PvzStoneButton _no;

    public override void _Ready()
    {
        _prompt = GetNode<Label>("Panel/Prompt");
        _yes = GetNode<PvzStoneButton>("Panel/Yes");
        _no = GetNode<PvzStoneButton>("Panel/No");

        Visible = false;
        _yes.Pressed += _on_yes;
        _no.Pressed += _on_no;
        foreach (var button in new PvzStoneButton[] { _yes, _no })
        {
            button.MouseEntered += () => _play_sfx(SFX_BLEEP);
            button.Pressed += () => _play_sfx(SFX_TAP);
        }
    }

    public void open(string user_name)
    {
        _user_name = user_name;
        Visible = true;
        // 原版 `DoConfirmDeleteUserDialog`：This will permanently remove '%s' from the player roster!
        _prompt.Text = "这会把「" + user_name + "」从玩家名册里永久删除！";
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible)
        {
            return;
        }
        if (@event.IsActionPressed("ui_cancel"))
        {
            _on_no();
            GetViewport().SetInputAsHandled();
        }
        else if (@event.IsActionPressed("ui_accept"))
        {
            _on_yes();
            GetViewport().SetInputAsHandled();
        }
    }

    private void _on_yes()
    {
        var error = UserManager.Instance.delete_user(_user_name);
        if (!string.IsNullOrEmpty(error))
        {
            Visible = false;
            EmitSignal(SignalName.canceled, error);
            return;
        }
        Visible = false;
        EmitSignal(SignalName.confirmed, _user_name);
    }

    private void _on_no()
    {
        Visible = false;
        EmitSignal(SignalName.canceled, "");
    }

    private void _play_sfx(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream != null)
        {
            SoundManager.Instance.play_sfx_with_pool(stream);
        }
    }
}
