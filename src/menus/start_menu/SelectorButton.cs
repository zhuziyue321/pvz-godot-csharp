using Godot;

namespace Pvz;

/// <summary>
/// 主菜单按钮：移植原版 `GameButton` 的两条交互表现
///
/// 1. 按下时整块往右下挪 `press_offset`（原版 `GameSelector` 里各按钮的
///    `mButtonOffsetX/Y` 是入场时的常驻偏移，这里的 2px 是按下反馈）。
/// 2. 命中判定可裁成多边形（原版 `mUsePolygonShape` + `mPolygonShape`）：
///    木牌是斜边梯形，矩形判定会点到相邻木牌的空白角上。
///
/// 悬停 / 点击音效不在这里放：由 `StartMenu` 统一接线（未解锁的模式按钮不响）。
/// </summary>
public partial class SelectorButton : TextureButton
{
    /// <summary>自定义命中多边形（本地坐标，尺寸口径与 `size` 一致）；少于 3 个点 = 整块矩形</summary>
    [Export] public Vector2[] hit_polygon = System.Array.Empty<Vector2>();
    /// <summary>按下时往右下挪的像素</summary>
    [Export] public Vector2 press_offset = new(2.0f, 2.0f);

    private Vector2 _home_position;
    private Tween _press_tween;

    public override void _Ready()
    {
        _home_position = Position;
        ButtonDown += _on_button_down;
        ButtonUp += _on_button_up;
    }

    /// <summary>原版多边形命中：点在多边形内才算命中；没配多边形就用整块矩形</summary>
    public override bool _HasPoint(Vector2 point)
    {
        if (hit_polygon == null || hit_polygon.Length < 3)
        {
            return new Rect2(Vector2.Zero, Size).HasPoint(point);
        }
        return Geometry2D.IsPointInPolygon(point, hit_polygon);
    }

    private void _on_button_down()
    {
        _tween_position(_home_position + press_offset);
    }

    private void _on_button_up()
    {
        _tween_position(_home_position);
    }

    private void _tween_position(Vector2 target)
    {
        if (_press_tween != null && _press_tween.IsValid())
        {
            _press_tween.Kill();
        }
        _press_tween = CreateTween();
        _press_tween.TweenProperty(this, "position", target, 0.08);
    }
}
