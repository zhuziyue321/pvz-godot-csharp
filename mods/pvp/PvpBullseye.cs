using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 靶子僵尸脚下立的靶板（红白同心圆）：写在僵尸身体后面，谁都能一眼看出「这是要被打破的靶子」。
///
/// 素材是电视版原图（`IMAGE_MP_TARGET` → `target.png`，54x97），以前 `pak/` 里没有才自绘同心圆。
/// 画法照原作：靶板**底边中点**踩在格子底线上（`GridItem::GetItemRect()` 里
/// `GRIDITEM_MP_TARGET_ZOMBIE` 那条拿 `IMAGE_MP_TARGET` 的 cel 尺寸），所以节点原点就是地面点，
/// 贴图往上 97 像素、左右各 27 像素（`Sprite2D.Offset`）。
/// 打穿后整块压暗，并盖一张 `vs_targets_x.png`（和原版进度条上给死靶子打叉是同一张）。
/// </summary>
public partial class PvpBullseye : Node2D
{
    /// <summary>原版 `IMAGE_MP_TARGET`：`target.png`</summary>
    public const string TEXTURE_PATH = "res://mods/pvp/assets/image/pvp/target.png";

    /// <summary>原版 cel 尺寸（54x97）</summary>
    public const float WIDTH = 54.0f;

    public const float HEIGHT = 97.0f;

    /// <summary>打叉用的原版图（`IMAGE_MP_TARGETS_X`）</summary>
    private const string CROSS_TEXTURE_PATH = "res://mods/pvp/assets/image/pvp/vs_targets_x.png";

    /// <summary>叉子画在靶板正中（18x24，和原版进度条给死靶子打的叉同尺寸）</summary>
    private const float CROSS_W = 18.0f;

    private const float CROSS_H = 24.0f;

    private Sprite2D _board = null;

    private Sprite2D _cross = null;

    private bool _dead = false;

    public override void _Ready()
    {
        var texture = AssetRegistry.get_texture(TEXTURE_PATH);
        if (texture == null)
        {
            Log.Error($"[pvp] 靶板贴图取不到：{TEXTURE_PATH}");
            return;
        }
        _board = new Sprite2D
        {
            Name = "Board",
            Texture = texture,
            Centered = false,
            Offset = new Vector2(-WIDTH * 0.5f, -HEIGHT),
            ZIndex = -1,
        };
        AddChild(_board);

        var cross = AssetRegistry.get_texture(CROSS_TEXTURE_PATH);
        if (cross != null)
        {
            _cross = new Sprite2D
            {
                Name = "DeadCross",
                Texture = cross,
                Centered = false,
                Offset = new Vector2(-CROSS_W * 0.5f, -HEIGHT * 0.5f - CROSS_H * 0.5f),
                ZIndex = 0,
                Visible = false,
            };
            AddChild(_cross);
        }
        _apply_state();
    }

    /// <summary>被打穿了：整块压暗并打叉，尸体还看得见是靶子</summary>
    public void set_dead()
    {
        _dead = true;
        _apply_state();
    }

    private void _apply_state()
    {
        if (_board != null && IsInstanceValid(_board))
        {
            _board.Modulate = _dead ? new Color(0.58f, 0.52f, 0.50f, 0.85f) : Colors.White;
        }
        if (_cross != null && IsInstanceValid(_cross))
        {
            _cross.Visible = _dead;
        }
    }
}
