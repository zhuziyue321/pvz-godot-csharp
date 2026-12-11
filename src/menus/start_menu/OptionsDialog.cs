using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 选项面板（原版 `NewOptionsDialog`，实现见 `Lawn/Widget/NewOptionsDialog.cpp`）
///
/// 两种模式，对应原版构造参数 `theFromGameSelector`：
///   · **主菜单**（默认，`true`）：没有「重新开始关卡」/「查看图鉴」，
///     底部大按钮是「好的」；「主菜单」那一格原版在没通关冒险时也隐藏 ——
///     这里一律隐藏，因为制作人员（`CreditScreen`）还没移植。
///   · **战斗中**（`setup_in_game()`，`false`）：多出「查看图鉴 / 重新开始关卡 / 主菜单」三格，
///     底部大按钮是「返回游戏」；三格只发信号，动作由宿主（`battle_screen`）执行。
///
/// 尺寸 / 坐标照 C++：面板 423x498（`options_menuback_.png`），滑条 `(199,116)` /
/// `(199,143)`，勾选框 `(283,175)` / `(284,206)`，菜单按钮列 `(107,241/284/327)`，
/// 底部大按钮 `(30,381)`；`theFromGameSelector` 时滑条与勾选框分别再 +5/+10/+15/+20。
///
/// 音量落 `SoundManager`（写 `user://settings.cfg` 的 `[audio]`），
/// 全屏 / 垂直同步直接改 `DisplayServer`（与 Dream 一样不落盘，靠引擎默认值）。
/// </summary>
public partial class OptionsDialog : Control
{
    /// <summary>面板关闭（「好的」/「返回游戏」/`Esc`）</summary>
    [Signal]
    public delegate void closedEventHandler();

    /// <summary>战斗中点了「查看图鉴」（宿主把图鉴当覆盖层叠上来）</summary>
    [Signal]
    public delegate void almanac_requestedEventHandler();

    /// <summary>战斗中点了「重新开始关卡」</summary>
    [Signal]
    public delegate void restart_requestedEventHandler();

    /// <summary>战斗中点了「主菜单」</summary>
    [Signal]
    public delegate void main_menu_requestedEventHandler();

    public const string SFX_GRAVEBUTTON = "res://pak/sounds/gravebutton.ogg";
    public const string SFX_BUTTONCLICK = "res://pak/sounds/buttonclick.ogg";
    /// <summary>三格菜单按钮的落点（原版 `Resize()`，主菜单 / 战斗共用）</summary>
    public static readonly float[] MENU_BUTTON_Y = { 241.0f, 284.0f, 327.0f };

    /// <summary>主菜单模式下的控件位置（原版 +5/+10/+15/+20 之后的值）</summary>
    public static readonly float[] MENU_MODE_SLIDER_Y = { 121.0f, 153.0f };
    public static readonly float[] MENU_MODE_CHECK_Y = { 190.0f, 226.0f };
    public static readonly float[] MENU_MODE_LABEL_Y = { 118.0f, 150.0f, 192.0f, 224.0f };
    /// <summary>战斗模式下的控件位置（偏移全部归零，即原版 `theFromGameSelector = false`）</summary>
    public static readonly float[] GAME_MODE_SLIDER_Y = { 116.0f, 143.0f };
    public static readonly float[] GAME_MODE_CHECK_Y = { 175.0f, 206.0f };
    public static readonly float[] GAME_MODE_LABEL_Y = { 113.0f, 140.0f, 177.0f, 204.0f };

    private HSlider _music_slider;
    private HSlider _sfx_slider;
    private TextureButton _vsync_check;
    private TextureButton _fullscreen_check;
    private TextureButton _back_button;
    private Label _back_label;
    private PvzStoneButton _almanac_button;
    private PvzStoneButton _restart_button;
    private PvzStoneButton _main_menu_button;
    private Label[] _labels;

    /// <summary>是否战斗中打开（原版 `theFromGameSelector = false`）</summary>
    private bool _in_game;
    /// <summary>额外认的关闭动作（战斗里的「暂停 / 游戏菜单」由宿主写进来；默认空 = 只认 ui_cancel / ui_accept）</summary>
    public List<StringName> close_actions = new();

    public override void _Ready()
    {
        _music_slider = GetNode<HSlider>("Panel/MusicSlider");
        _sfx_slider = GetNode<HSlider>("Panel/SfxSlider");
        _vsync_check = GetNode<TextureButton>("Panel/VsyncCheck");
        _fullscreen_check = GetNode<TextureButton>("Panel/FullscreenCheck");
        _back_button = GetNode<TextureButton>("Panel/BackButton");
        _back_label = GetNode<Label>("Panel/BackButton/Label");
        _almanac_button = GetNode<PvzStoneButton>("Panel/AlmanacButton");
        _restart_button = GetNode<PvzStoneButton>("Panel/RestartButton");
        _main_menu_button = GetNode<PvzStoneButton>("Panel/MainMenuButton");
        _labels = new[]
        {
            GetNode<Label>("Panel/MusicLabel"),
            GetNode<Label>("Panel/SfxLabel"),
            GetNode<Label>("Panel/VsyncLabel"),
            GetNode<Label>("Panel/FullscreenLabel"),
        };

        _refresh_values();
        _connect_controls();
        _apply_mode();
        // 面板在 `open()` 里改成左上锚 + 视口尺寸（见 `PvzViewportFit`），
        // 窗口比例变化要自己跟一次，否则开着面板改比例会留在旧尺寸
        GetViewport().SizeChanged += _on_viewport_resized;
        Visible = false;
        Log.Info("选项面板：已就绪");
    }

    private void _on_viewport_resized()
    {
        if (Visible)
        {
            PvzViewportFit.fit(this);
        }
    }

    /// <summary>切成战斗中模式（必须在 `_ready()` 之前或 `_ready()` 之后都能生效）</summary>
    public void setup_in_game()
    {
        _in_game = true;
        if (IsNodeReady())
        {
            _apply_mode();
        }
    }

    private void _connect_controls()
    {
        _music_slider.ValueChanged += _on_music_changed;
        _sfx_slider.ValueChanged += _on_sfx_changed;
        _sfx_slider.DragEnded += _on_sfx_drag_ended;
        _vsync_check.Toggled += _on_vsync_toggled;
        _fullscreen_check.Toggled += _on_fullscreen_toggled;
        _back_button.Pressed += _on_back_pressed;
        _almanac_button.Pressed += _on_almanac_pressed;
        _restart_button.Pressed += _on_restart_pressed;
        _main_menu_button.Pressed += _on_main_menu_pressed;
    }

    /// <summary>每次打开都重新读当前音量 / 显示状态（原版每次 `new` 一份对话框，值总是最新的）</summary>
    private void _refresh_values()
    {
        if (_music_slider == null)
        {
            return;
        }
        _music_slider.SetValueNoSignal(SoundManager.Instance.get_music_volume());
        _sfx_slider.SetValueNoSignal(SoundManager.Instance.get_sfx_volume());
        _vsync_check.SetPressedNoSignal(
            DisplayServer.WindowGetVsyncMode() != DisplayServer.VSyncMode.Disabled);
        _fullscreen_check.SetPressedNoSignal(
            DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Fullscreen);
    }

    /// <summary>按模式摆控件 / 开关三格菜单按钮、换底部按钮文字（原版 `Resize()` + 构造里的分支）</summary>
    private void _apply_mode()
    {
        var slider_y = _in_game ? GAME_MODE_SLIDER_Y : MENU_MODE_SLIDER_Y;
        var check_y = _in_game ? GAME_MODE_CHECK_Y : MENU_MODE_CHECK_Y;
        var label_y = _in_game ? GAME_MODE_LABEL_Y : MENU_MODE_LABEL_Y;
        _music_slider.Position = new Vector2(_music_slider.Position.X, slider_y[0]);
        _sfx_slider.Position = new Vector2(_sfx_slider.Position.X, slider_y[1]);
        _vsync_check.Position = new Vector2(_vsync_check.Position.X, check_y[0]);
        _fullscreen_check.Position = new Vector2(_fullscreen_check.Position.X, check_y[1]);
        for (var i = 0; i < _labels.Length; i++)
        {
            _labels[i].Position = new Vector2(_labels[i].Position.X, label_y[i]);
        }
        _almanac_button.Position = new Vector2(_almanac_button.Position.X, MENU_BUTTON_Y[0]);
        _restart_button.Position = new Vector2(_restart_button.Position.X, MENU_BUTTON_Y[1]);
        _main_menu_button.Position = new Vector2(_main_menu_button.Position.X, MENU_BUTTON_Y[2]);
        if (_in_game)
        {
            _back_label.Text = "返回游戏";
            _main_menu_button.label_text = "主菜单";
            foreach (var button in new BaseButton[] { _almanac_button, _restart_button, _main_menu_button })
            {
                button.Visible = true;
            }
        }
        else
        {
            _back_label.Text = "好的";
            foreach (var button in new BaseButton[] { _almanac_button, _restart_button, _main_menu_button })
            {
                button.Visible = false;
            }
        }
    }

    /// <summary>
    /// 原版 `NewOptionsDialog::KeyDown()`：SPACE / RETURN / ESC 都等于按「返回游戏 / 好的」
    ///
    /// 另外认宿主给的 <see cref="close_actions"/>：战斗里把「暂停 / 游戏菜单」的当前绑定写进来，
    /// 这样玩家把这两个键改掉之后，停了树暂停仍然能用新键关掉这块面板。
    /// </summary>
    public override void _Input(InputEvent @event)
    {
        if (!Visible)
        {
            return;
        }
        if (@event.IsActionPressed("ui_cancel") || @event.IsActionPressed("ui_accept")
            || _matches_close_action(@event))
        {
            close();
            GetViewport().SetInputAsHandled();
        }
    }

    private bool _matches_close_action(InputEvent @event)
    {
        foreach (var action in close_actions)
        {
            if (@event.IsActionPressed(action))
            {
                return true;
            }
        }
        return false;
    }

    //region 开关

    public void open()
    {
        _refresh_values();
        // 安卓实机反馈：战斗中这块面板会缩在屏幕左上角 —— 父级（`UILayer/Overlay`）的矩形是 0，
        // 0.5 锚点居中就落到原点。弹之前按视口把自己钉正，见 `PvzViewportFit`。
        PvzViewportFit.fit(this);
        Visible = true;
        _music_slider.GrabFocus();
    }

    public void close()
    {
        if (!Visible)
        {
            return;
        }
        Visible = false;
        EmitSignal(SignalName.closed);
    }

    //endregion

    //region 交互

    private void _on_music_changed(double value)
    {
        SoundManager.Instance.set_music_volume((float)value);
    }

    private void _on_sfx_changed(double value)
    {
        SoundManager.Instance.set_sfx_volume((float)value);
    }

    /// <summary>松开滑条时试听一声（原版只在非拖动状态下响）</summary>
    private void _on_sfx_drag_ended(bool value_changed)
    {
        if (value_changed)
        {
            _play_sfx(SFX_BUTTONCLICK);
        }
    }

    private void _on_vsync_toggled(bool pressed)
    {
        _play_sfx(SFX_BUTTONCLICK);
        DisplayServer.WindowSetVsyncMode(
            pressed ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
    }

    private void _on_fullscreen_toggled(bool pressed)
    {
        _play_sfx(SFX_BUTTONCLICK);
        DisplayServer.WindowSetMode(
            pressed ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
    }

    private void _on_back_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        close();
    }

    /// <summary>三格菜单按钮（只有战斗中模式可见）：原版直接动作，这里只发信号，由宿主执行</summary>
    private void _on_almanac_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        EmitSignal(SignalName.almanac_requested);
    }

    private void _on_restart_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        EmitSignal(SignalName.restart_requested);
    }

    private void _on_main_menu_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        EmitSignal(SignalName.main_menu_requested);
    }

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }

    //endregion
}
