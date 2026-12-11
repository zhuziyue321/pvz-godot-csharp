using Godot;
using System.Collections.Generic;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 僵尸方的操作面板：一条原版僵尸卡槽（`IMAGE_ZOMBIE_SEEDBANK` = `zombie_seedbank.png` 446x87）
/// 钉在屏幕右上角，卡是原版僵尸卡（`IMAGE_ZOMBIE_SEEDPACKET`），右端徽章里画大脑数。
///
/// 版式照原版对战：植物卡槽贴左上（`BattleHud` 自己摆，`SeedBank.png` 446x87），
/// 僵尸卡槽贴右上，两块横条并排压在草坪上沿——这就是电视版一开局看到的那一张。
/// 卡位起点也照原版 `Board::GetSeedPacketPositionX()` 的僵尸那支：`59*i + 85 - 70`（≤6 张）、
/// `51*i + 79 - 68`（7 张），所以卡片从卡槽左边 15 px 起排，右端那圈留给脑子徽章。
/// 脑子数字照 `SeedBank::Draw()`：`mIsZombie` 时画在 `x = 408`、基线 `y = 78`。
/// 计时 / 靶子进度 / 键位提示压在卡槽下面那两行（原版没有这块，是本作的补充）。
/// </summary>
public partial class PvpZombieBar : Control
{
    /// <summary>僵尸卡槽条宽度（`zombie_seedbank.png` 原尺寸）</summary>
    public const float BANK_W = 446.0f;

    /// <summary>卡槽条高度（原尺寸）</summary>
    public const float BANK_H = 87.0f;

    /// <summary>卡槽条 + 下面两行字的总高（导演拿它算靶子进度板挂哪）</summary>
    public const float PANEL_H = 143.0f;

    private const string BANK_TEXTURE = "res://mods/pvp/assets/image/pvp/zombie_seedbank.png";

    private const string HINT_DEFAULT = "方向键 选框 · Z / X 换卡 · 回车 放置";

    /// <summary>卡片起点 / 步长：≤6 张 `59*i + 15`，7 张 `51*i + 11`（见类注释）</summary>
    private const float CARD_X = 15.0f;

    private const float CARD_X_TIGHT = 11.0f;

    private const float CARD_Y = 8.0f;

    private const float CARD_STEP = 59.0f;

    private const float CARD_STEP_TIGHT = 51.0f;

    /// <summary>脑子徽章（卡槽条右端那颗）中心 / 计数数字的位置（原版 `SeedBank::Draw()` 408, 78）</summary>
    private const float BRAIN_X = 416.0f;

    private const float BRAIN_Y = 36.0f;

    private const float COUNT_CENTER_X = 408.0f;

    private const float COUNT_TOP = 62.0f;

    /// <summary>状态行 / 键位提示往右让出靶子进度板（122 宽 + 两个 8 px 边距）</summary>
    private const float TEXT_RIGHT_INSET = 138.0f;

    /// <summary>死斗时的状态行颜色（橙，和植物方的胜利绿、僵尸方的胜利红分开）</summary>
    private static readonly Color SUDDEN_COLOR = new Color(1.0f, 0.72f, 0.28f);

    /// <summary>鼠标打僵尸时点了一张卡（导演接过去改选中；键盘模式不接鼠标）</summary>
    [Signal]
    public delegate void card_clickedEventHandler(int index);

    private readonly List<SeedPacketWidget> _packets = new List<SeedPacketWidget>();

    /// <summary>卡片起点 / 步长（装配时按张数定，点击命中要用同一套）</summary>
    private float _cards_x = CARD_X;

    private float _cards_step = CARD_STEP;

    private int _cards_count = 0;

    /// <summary>键位提示那一行（鼠标 / 键盘两套说法，导演按输入路由换）</summary>
    private string _hint_default = HINT_DEFAULT;

    private TextureRect _brain_icon = null;

    private Label _brain_label = null;

    private Label _status_label = null;

    private Label _hint_label = null;

    private string _flash_hint = "";

    private float _flash_left = 0.0f;

    /// <summary>装配：按 [param specs] 的顺序摆卡，[param states] 是导演每帧推进的那一份</summary>
    public bool setup(IReadOnlyList<PvpRules.CardSpec> specs, IReadOnlyList<SeedPacketState> states)
    {
        if (specs == null || states == null || specs.Count != states.Count)
        {
            Log.Error("[pvp] 僵尸卡槽装配参数不一致");
            return false;
        }

        var view_w = GetViewport().GetVisibleRect().Size.X;
        if (view_w < BANK_W + 200.0f)
        {
            view_w = 1066.0f;
        }
        Position = new Vector2(view_w - BANK_W, 0.0f);
        Size = new Vector2(BANK_W, PANEL_H);
        MouseFilter = MouseFilterEnum.Pass;

        var back = new TextureRect
        {
            Name = "Bank",
            Texture = AssetRegistry.get_texture(BANK_TEXTURE),
            Position = Vector2.Zero,
            Size = new Vector2(BANK_W, BANK_H),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(back);

        // 脑子徽章：卡槽条右端那颗红脑子（图里已经画好了，这里只补数字）
        _brain_icon = new TextureRect
        {
            Name = "BrainIcon",
            Texture = AssetRegistry.get_texture(ZombiquariumConst.BRAIN_TEXTURE),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            Position = new Vector2(BRAIN_X - 20.0f, BRAIN_Y - 20.0f),
            Size = new Vector2(40.0f, 40.0f),
            Visible = false,
        };
        AddChild(_brain_icon);

        _brain_label = UiStyle.label("0", 14);
        _brain_label.Position = new Vector2(COUNT_CENTER_X - 40.0f, COUNT_TOP);
        _brain_label.Size = new Vector2(80.0f, 20.0f);
        _brain_label.HorizontalAlignment = HorizontalAlignment.Center;
        _brain_label.VerticalAlignment = VerticalAlignment.Center;
        _brain_label.AddThemeColorOverride("font_color", Colors.White);
        _brain_label.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.9f));
        _brain_label.AddThemeConstantOverride("outline_size", 4);
        AddChild(_brain_label);

        var slots = specs.Count;
        var dense = slots > 6;
        var step = dense ? CARD_STEP_TIGHT : CARD_STEP;
        var start_x = dense ? CARD_X_TIGHT : CARD_X;
        _cards_x = start_x;
        _cards_step = step;
        _cards_count = slots;
        for (var index = 0; index < slots; index++)
        {
            var packet = AssetRegistry.instantiate("res://src/battle/card/seed_packet_ui.tscn") as SeedPacketWidget;
            if (packet == null)
            {
                Log.Error("[pvp] 种子包场景取不到，僵尸卡槽装配失败");
                return false;
            }
            packet.Name = $"Packet{index}";
            packet.Position = new Vector2(start_x + index * step, CARD_Y);
            packet.MouseFilter = MouseFilterEnum.Ignore;
            AddChild(packet);
            packet.setup(index, specs[index].card);
            _packets.Add(packet);
        }

        var text_w = BANK_W - 12.0f - TEXT_RIGHT_INSET;
        _status_label = UiStyle.label("靶子 0/-- · --:--", 12, UiStyle.TEXT_MUTED);
        _status_label.Position = new Vector2(12.0f, BANK_H + 2.0f);
        _status_label.Size = new Vector2(text_w, 18.0f);
        _status_label.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.9f));
        _status_label.AddThemeConstantOverride("outline_size", 4);
        AddChild(_status_label);

        _hint_label = UiStyle.label(HINT_DEFAULT, 10, UiStyle.TEXT_MUTED);
        _hint_label.Position = new Vector2(12.0f, BANK_H + 20.0f);
        _hint_label.Size = new Vector2(text_w, 34.0f);
        _hint_label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _hint_label.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.9f));
        _hint_label.AddThemeConstantOverride("outline_size", 4);
        AddChild(_hint_label);

        return true;
    }

    /// <summary>每帧刷新（冷却 / 价格 / 选中态 / 状态行）</summary>
    /// <param name="status">卡槽下面那行文字：靶子进度 + 计时，由导演组好（死斗时正计时）</param>
    /// <param name="sudden">死斗中：状态行转成橙色</param>
    public void refresh(IReadOnlyList<SeedPacketState> states, int brains, string status, int selected, bool sudden)
    {
        _brain_label.Text = brains.ToString();
        if (_status_label != null)
        {
            _status_label.Text = status ?? "";
            _status_label.AddThemeColorOverride("font_color", sudden ? SUDDEN_COLOR : UiStyle.TEXT_MUTED);
        }
        for (var index = 0; index < _packets.Count && index < states.Count; index++)
        {
            _packets[index].refresh(states[index], brains, index == selected);
        }
    }

    /// <summary>闪一条提示（默认键位提示会在 2 秒后回来）</summary>
    public void show_hint(string text)
    {
        _flash_hint = text ?? "";
        _flash_left = text == null || text.Length == 0 ? 0.0f : 2.0f;
        if (_hint_label != null)
        {
            _hint_label.Text = _flash_left > 0.0f ? _flash_hint : _hint_default;
            _hint_label.Modulate = _flash_left > 0.0f ? new Color(1.0f, 0.82f, 0.55f) : Colors.White;
        }
    }

    /// <summary>换掉那行常驻键位提示（鼠标打僵尸 / 键盘打僵尸两套说法）</summary>
    public void set_hint_default(string text)
    {
        _hint_default = string.IsNullOrEmpty(text) ? HINT_DEFAULT : text;
        if (_hint_label != null && _flash_left <= 0.0f)
        {
            _hint_label.Text = _hint_default;
        }
    }

    /// <summary>面板内的局部坐标落在第几张卡上（-1 = 没点到卡）</summary>
    public int hit_test_card(Vector2 local)
    {
        if (_cards_count <= 0 || local.Y < CARD_Y || local.Y > CARD_Y + SeedPacketWidget.CARD_SIZE.Y)
        {
            return -1;
        }
        var index = Mathf.FloorToInt((local.X - _cards_x) / _cards_step);
        if (index < 0 || index >= _cards_count)
        {
            return -1;
        }
        return index;
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton button || !button.Pressed || button.ButtonIndex != MouseButton.Left)
        {
            return;
        }
        // 面板上的点击一律吃掉：不然会漏到草坪上被当成「放僵尸」
        AcceptEvent();
        var index = hit_test_card(button.Position);
        if (index >= 0)
        {
            EmitSignal(SignalName.card_clicked, index);
        }
    }

    /// <summary>面板底沿（观感坐标）：靶子进度板挂在它下面</summary>
    public float get_panel_bottom()
    {
        return Position.Y + Size.Y;
    }

    /// <summary>大脑计数徽章中心（观感坐标，脑子飞向这里）</summary>
    public Vector2 get_brain_icon_center()
    {
        return Position + new Vector2(BRAIN_X, BRAIN_Y);
    }

    public override void _Process(double delta)
    {
        if (_flash_left <= 0.0f)
        {
            return;
        }
        _flash_left -= (float)delta;
        if (_flash_left <= 0.0f && _hint_label != null && IsInstanceValid(_hint_label))
        {
            _hint_label.Text = _hint_default;
            _hint_label.Modulate = Colors.White;
        }
    }
}
