using Godot;

namespace Pvz;

/// <summary>
/// 原版 `DrawStoneButton` 的石按钮（`GameButton.cpp`）
///
/// 移植自 `src/ui/widgets/pvz_stone_button.gd`。外观全在 `pvz_stone_button.tscn`：
/// 左 36 / 中 46（`TILE` 平铺）/ 右 35 三段贴图 + 叠一个居中 Label。
/// 旧版是脚本 `_draw()` 自绘 —— 非 `@tool` 时编辑器不跑 `_ready()`，贴图取不到、按钮一片空白；
/// 改成场景节点后编辑器里就能看见，脚本只剩状态切换。
///
/// 本脚本负责三件事：
///   · `label_text` 转发给场景里的 Label（按钮在 `.tscn` 里就是 163x46 的固定体积）
///   · 按下换 `button_down_*` 贴图，并把内容整体右 / 下挪 1px（原版手感）
///   · 悬停提亮文字色、禁用压暗（正常色由场景里 Label 的 `font_color` 决定）
/// </summary>
public partial class PvzStoneButton : BaseButton
{
    /// <summary>悬停 / 禁用时的文字色（正常色从场景读，不在这里重复）</summary>
    public static readonly Color TEXT_HOVER = new(0.82f, 1.0f, 0.62f, 1.0f);
    public static readonly Color TEXT_DISABLED = new(0.55f, 0.55f, 0.55f, 1.0f);
    /// <summary>按下时内容整体位移（原版 `DrawStoneButton` 的 +1/+1）</summary>
    public static readonly Vector2 PRESS_OFFSET = new(1.0f, 1.0f);

    /// <summary>按下时换的三段贴图；正常态直接用场景里 TextureRect 的 texture</summary>
    [Export]
    public Texture2D down_left;
    [Export]
    public Texture2D down_middle;
    [Export]
    public Texture2D down_right;

    private string _labelText = "";

    /// <summary>
    /// 按钮文字：转发给场景里的 Label（`.tscn` 会在实例化时赋值，那时还没 `_ready()`，
    /// 所以这里只在节点就绪后才真正写 Label）
    /// </summary>
    [Export]
    public string label_text
    {
        get => _labelText;
        set
        {
            _labelText = value;
            if (IsNodeReady() && _label != null)
            {
                _label.Text = value;
            }
        }
    }

    private Control _content;
    private TextureRect _left;
    private TextureRect _middle;
    private TextureRect _right;
    private Label _label;

    private bool _isDown;
    /// <summary>正常态贴图（`.tscn` 里 TextureRect 绑的那三张）与正常文字色</summary>
    private Texture2D _upLeft;
    private Texture2D _upMiddle;
    private Texture2D _upRight;
    private Color _normalTextColor = Colors.White;

    public override void _Ready()
    {
        _content = GetNode<Control>("Content");
        _left = GetNode<TextureRect>("Content/Left");
        _middle = GetNode<TextureRect>("Content/Middle");
        _right = GetNode<TextureRect>("Content/Right");
        _label = GetNode<Label>("Content/Label");

        _upLeft = _left.Texture;
        _upMiddle = _middle.Texture;
        _upRight = _right.Texture;
        _normalTextColor = _label.GetThemeColor("font_color");
        _label.Text = _labelText;
        ButtonDown += _on_button_down;
        ButtonUp += _on_button_up;
        MouseEntered += _refresh_text_color;
        MouseExited += _on_mouse_exited;
        _refresh_text_color();
    }

    /// <summary>按选中 / 可用状态开关按钮：`disabled` 改完顺带把文字压暗（`disabled` 本身没有信号）</summary>
    public void set_action_enabled(bool enabled)
    {
        Disabled = !enabled;
        _refresh_text_color();
    }

    public bool is_action_enabled()
    {
        return !Disabled;
    }

    private void _on_button_down()
    {
        _isDown = true;
        _swap_textures(true);
        _content.Position = PRESS_OFFSET;
        _refresh_text_color();
    }

    private void _on_button_up()
    {
        _release();
    }

    private void _on_mouse_exited()
    {
        _release();
    }

    private void _release()
    {
        _isDown = false;
        _swap_textures(false);
        _content.Position = Vector2.Zero;
        _refresh_text_color();
    }

    private void _swap_textures(bool down)
    {
        _left.Texture = down ? down_left : _upLeft;
        _middle.Texture = down ? down_middle : _upMiddle;
        _right.Texture = down ? down_right : _upRight;
    }

    private void _refresh_text_color()
    {
        var color = _normalTextColor;
        if (Disabled)
        {
            color = TEXT_DISABLED;
        }
        else if (IsHovered() && !_isDown)
        {
            color = TEXT_HOVER;
        }
        _label.AddThemeColorOverride("font_color", color);
    }
}
