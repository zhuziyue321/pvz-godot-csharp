using Godot;

namespace Pvz;

/// <summary>
/// 原版 `LawnDialog` 的两按钮确认框（`DIALOG_CONFIRM_RESTART` / `DIALOG_CONFIRM_BACK_TO_MAIN`）。
///
/// 移植自 `src/ui/widgets/pvz_confirm_dialog.gd`。只做「是 / 否」：`open()` 换三行文字，
/// 点按钮发 `confirmed` / `canceled`，具体动作由宿主接（战斗场景里分别是重开关卡 / 回主菜单）。
/// 视觉：节点与静态样式全在 `pvz_confirm_dialog.tscn`（同款石框 413x344 + 石按钮）。
///
/// 键盘照原版 `LawnDialog::KeyDown()`：`空格 / 回车 / Y` = 是，`Esc / N` = 否。
/// 注意暂停中也要能点：场景根节点的 `process_mode` 是 ALWAYS，别改回继承。
/// </summary>
public partial class PvzConfirmDialog : Control
{
    /// <summary>点了「是」</summary>
    [Signal]
    public delegate void confirmedEventHandler();

    /// <summary>点了「否」/ 键盘取消</summary>
    [Signal]
    public delegate void canceledEventHandler();

    public const string SFX_HOVER = "res://pak/sounds/bleep.ogg";
    public const string SFX_PRESS = "res://pak/sounds/gravebutton.ogg";

    private Label _title;
    private Label _body;
    private PvzStoneButton _yes;
    private PvzStoneButton _no;

    public override void _Ready()
    {
        _title = GetNode<Label>("Panel/Title");
        _body = GetNode<Label>("Panel/Body");
        _yes = GetNode<PvzStoneButton>("Panel/Yes");
        _no = GetNode<PvzStoneButton>("Panel/No");

        Visible = false;
        // 与暂停面板同口径：`open()` 里改成左上锚 + 视口尺寸，改比例时自己跟一次
        GetViewport().SizeChanged += _on_viewport_resized;
        _yes.Pressed += _on_yes;
        _no.Pressed += _on_no;
        foreach (var button in new[] { _yes, _no })
        {
            button.MouseEntered += () => _play_sfx(SFX_HOVER);
            button.Pressed += () => _play_sfx(SFX_PRESS);
        }
    }

    /// <summary>打开并换文案；<paramref name="yes_text"/> / <paramref name="no_text"/> 传给两颗石按钮</summary>
    public void open(string header, string body, string yes_text, string no_text)
    {
        _title.Text = header;
        _body.Text = body;
        _yes.label_text = yes_text;
        _no.label_text = no_text;
        // 与暂停面板同一条链路（`UILayer/Overlay` 下的全屏 Control）：父级可能是 0 尺寸，
        // 弹之前按视口钉正，见 `PvzViewportFit`。
        PvzViewportFit.fit(this);
        Visible = true;
    }

    public void close()
    {
        Visible = false;
    }

    private void _on_viewport_resized()
    {
        if (Visible)
        {
            PvzViewportFit.fit(this);
        }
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
            return;
        }
        if (@event.IsActionPressed("ui_accept"))
        {
            _on_yes();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (@event is not InputEventKey key || !key.Pressed || key.Echo)
        {
            return;
        }
        switch (key.Keycode)
        {
            case Key.Y:
                _on_yes();
                GetViewport().SetInputAsHandled();
                break;
            case Key.N:
                _on_no();
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    private void _on_yes()
    {
        if (!Visible)
        {
            return;
        }
        Visible = false;
        EmitSignal(SignalName.confirmed);
    }

    private void _on_no()
    {
        if (!Visible)
        {
            return;
        }
        Visible = false;
        EmitSignal(SignalName.canceled);
    }

    private static void _play_sfx(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream != null)
        {
            SoundManager.Instance.play_sfx_with_pool(stream);
        }
    }
}
