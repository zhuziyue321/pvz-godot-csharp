using Godot;

namespace Pvz;

/// <summary>
/// 帮助页（原版 `AwardScreen` 的 `AWARD_HELP_ZOMBIENOTE` 分支，实现见 `Lawn/Widget/AwardScreen.cpp`）
///
/// 主菜单的「帮助」按钮走的就是这一支：`KillGameSelector()` + `ShowAwardScreen(AWARD_HELP_ZOMBIENOTE)`。
/// 画面构成与坐标照 C++：
///   · `IMAGE_BACKGROUND1` 拉伸 3.5 倍画在 `(-700,-300)`、尺寸 2800x1200（铺满 800x600 并出血）
///   · 纸条 `IMAGE_ZOMBIE_NOTE` 画在 `(80,80)`（654x427）
///   · 纸条上的说明 `IMAGE_ZOMBIE_NOTE_HELP` 叠在 `(131,132)`（529x323）
///   · 唯一按钮「主菜单」在 `(324,520)`（`IsPaperNote()` 会让按钮下移 20px）
///
/// 两张纸条图在 pak 里都是「颜色图 1bpp + alphagrid 灰度蒙版」分开存的，
/// 这里铺的是烘好的 RGBA：`assets/image/ui/ui_common/zombie_note.png` /
/// `zombie_note_help.png`（直接铺 `ZombieNote.jpg` 会带出矩形底，铺 `ZombieNoteHelp.png`
/// 会是一块黑底白字——那张只是蒙版）。
///
/// 原版这张纸条是静态图，没有可滚动文字；这里也不额外加字。
///
/// 移植自 `src/menus/help_screen/help_screen.gd`（`extends Control`）。
/// </summary>
public partial class HelpScreen : Control
{
    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";

    public const string SFX_PAPER = "res://pak/sounds/paper.ogg";
    public const string SFX_GRAVEBUTTON = "res://pak/sounds/gravebutton.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

    private TextureButton _menu_button;

    public override void _Ready()
    {
        _menu_button = GetNode<TextureButton>("Stage/MenuButton");
        _menu_button.Pressed += _on_menu_pressed;
        _menu_button.MouseEntered += () => _play_sfx(SFX_BLEEP);
        // 原版打开纸条时播 `FOLEY_PAPER`
        _play_sfx(SFX_PAPER);
        Log.Info("帮助页：僵尸笔记");
    }

    private void _on_menu_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        GlobalUtils.Instance.change_scene(START_MENU_SCENE);
    }

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }
}
