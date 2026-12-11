using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 落子光标：在草坪上框出「回车 / 左键会放在哪一格」。
///
/// 素材是电视版原图（`IMAGE_GAMEPAD_CURSOR_FRAME` / `IMAGE_GAMEPAD_CURSOR_FRAME_BLUE` →
/// `board_selector.png` / `board_selector_BLUE.png`，104×144 的四角框）：原作在
/// `GamepadControls::Draw()` 里画它，黄 = 1P、蓝 = 2P。本作照同一张图 —— 植物方黄框、僵尸方蓝框，
/// 以前自绘的红 / 绿矩形不再画。
///
/// 落点：原图是给 80×100 的格子配的（TV 版截图里框约 72×100，正好一格大小），这里按
/// 「格高对格高」缩放再居中，5 行（100）与 6 行（85）的格子都对得上。
/// 能放 = 原色，不能放（钱不够 / 冷却 / 这行没草皮）= 压灰 —— 原版框本身不变色，
/// 变灰的是手里的植物预览，本作没有那层预览，就拿框的灰度顶上。
///
/// 挂在战场层（与墓碑 / 僵尸同一个 `Node2D`），坐标就是原版棋盘坐标；
/// `ZIndex` 拉高到实体之上、HUD 之下（HUD 在 `CanvasLayer`，天然盖住它）。
/// </summary>
public partial class PvpCellCursor : Node2D
{
    /// <summary>植物方（1P / 黄框）：原版 `IMAGE_GAMEPAD_CURSOR_FRAME`</summary>
    public const string FRAME_PLANT = "res://mods/pvp/assets/image/pvp/board_selector.png";

    /// <summary>僵尸方（2P / 蓝框）：原版 `IMAGE_GAMEPAD_CURSOR_FRAME_BLUE`</summary>
    public const string FRAME_ZOMBIE = "res://mods/pvp/assets/image/pvp/board_selector_BLUE.png";

    /// <summary>原图尺寸（104×144；框内的空当就是那一格 + 上下各 22 px 的余量）</summary>
    public const float FRAME_WIDTH = 104.0f;

    public const float FRAME_HEIGHT = 144.0f;

    /// <summary>不能放时压灰的那档（黄 / 蓝框都变暗灰，跟卡槽里禁用卡一个意思；仍是实心，别调透明）</summary>
    public static readonly Color INVALID_TINT = new Color(0.55f, 0.55f, 0.55f, 1.0f);

    /// <summary>true = 植物方的框（黄），false = 僵尸方的框（蓝）</summary>
    public bool plant_side = false;

    private Sprite2D _frame = null;

    private Rect2 _cell = new Rect2();

    private bool _valid = true;

    private bool _visible_cell = false;

    public override void _Ready()
    {
        // 不随行的 `ZIndex` 叠加：固定压在植物 / 僵尸之上，仍在阳光 / 雾之下
        ZAsRelative = false;
        ZIndex = RenderLayers.WORLD_SELECT;

        var texture = AssetRegistry.get_texture(plant_side ? FRAME_PLANT : FRAME_ZOMBIE);
        if (texture == null)
        {
            Log.Error($"[pvp] 光标框贴图取不到：{(plant_side ? FRAME_PLANT : FRAME_ZOMBIE)}");
            return;
        }
        _frame = new Sprite2D
        {
            Name = "Frame",
            Texture = texture,
            Centered = false,
            Visible = false,
        };
        AddChild(_frame);
        _apply();
    }

    /// <summary>框住一格（[param cell] 用棋盘坐标，来自 `BattleMap.get_cell_rect()`）</summary>
    public void set_cell(Rect2 cell, bool valid)
    {
        if (_visible_cell && _cell.Position == cell.Position && _cell.Size == cell.Size && _valid == valid)
        {
            return;
        }
        _cell = cell;
        _valid = valid;
        _visible_cell = true;
        _apply();
    }

    /// <summary>藏起来（没开战 / 已分胜负）</summary>
    public void hide_cell()
    {
        if (!_visible_cell)
        {
            return;
        }
        _visible_cell = false;
        _apply();
    }

    /// <summary>
    /// 把图摆到格子上：格高一格 = 图高一格（`cell_height / 144`），水平垂直都居中
    /// </summary>
    private void _apply()
    {
        if (_frame == null || !IsInstanceValid(_frame))
        {
            return;
        }
        var show = _visible_cell && _cell.Size.Y > 0.0f;
        _frame.Visible = show;
        if (!show)
        {
            return;
        }
        var scale = _cell.Size.Y / FRAME_HEIGHT;
        var size = new Vector2(FRAME_WIDTH * scale, FRAME_HEIGHT * scale);
        _frame.Scale = new Vector2(scale, scale);
        _frame.Position = _cell.Position + (_cell.Size - size) * 0.5f;
        _frame.Modulate = _valid ? Colors.White : INVALID_TINT;
    }
}
