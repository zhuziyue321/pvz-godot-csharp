using Godot;

namespace Pvz;

/// <summary>
/// 图鉴描述框右侧那根 8px 竖滚动条（原版 `Lawn/Widget/ScrollbarWidget.cpp` 的 VERTICAL 分支）。
///
/// 原版是纯代码画的，没有贴图：轨道浅紫 (152,149,188)，滑块 8px 宽，底色 (63,64,86)，
/// 再叠 1px 的内高光 / 内阴影 / 外阴影（颜色逐条照抄）。这里只负责画面和拖动，
/// 滚动值由 <see cref="AlmanacScreen"/> 的惯性滚动负责。
/// </summary>
public partial class AlmanacScrollBar : Control
{
    [Signal]
    public delegate void scrolledEventHandler(float value);

    private static readonly Color BackgroundColor = new(152.0f / 255.0f, 149.0f / 255.0f, 188.0f / 255.0f);
    private static readonly Color ThumbColor = new(63.0f / 255.0f, 64.0f / 255.0f, 86.0f / 255.0f);
    private static readonly Color ThumbInnerHighlight = new(80.0f / 255.0f, 81.0f / 255.0f, 108.0f / 255.0f);
    private static readonly Color ThumbInnerHighlight2 = new(84.0f / 255.0f, 85.0f / 255.0f, 113.0f / 255.0f);
    private static readonly Color ThumbInnerHighlightShadow = new(44.0f / 255.0f, 45.0f / 255.0f, 59.0f / 255.0f);
    private static readonly Color ThumbInnerShadow = new(40.0f / 255.0f, 41.0f / 255.0f, 54.0f / 255.0f);
    private static readonly Color ThumbInnerShadow2 = new(34.0f / 255.0f, 35.0f / 255.0f, 46.0f / 255.0f);
    private static readonly Color ThumbOuterShadow = new(30.0f / 255.0f, 28.0f / 255.0f, 34.0f / 255.0f);
    private static readonly Color ThumbOuterShadow2 = new(22.0f / 255.0f, 19.0f / 255.0f, 21.0f / 255.0f);

    public float scroll_range = 0.0f;
    public float scroll_value = 0.0f;
    public bool disabled = false;

    private float _drag_offset = -1.0f;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
    }

    /// <summary>宿主每次滚完 / 换页时写一次</summary>
    public void configure(float range, float value)
    {
        scroll_range = Mathf.Max(0.0f, range);
        scroll_value = Mathf.Clamp(value, 0.0f, scroll_range);
        QueueRedraw();
    }

    /// <summary>滑块位置 / 高度（原版 `mThumbY` / `mThumbHeight`）</summary>
    private (float y, float height) _thumb()
    {
        if (scroll_range <= 0.0f || Size.Y <= 0.0f)
        {
            return (0.0f, Size.Y);
        }
        var viewport = Size.Y;
        var height = viewport / (viewport + scroll_range) * Size.Y;
        height = Mathf.Max(4.0f, height);
        var y = scroll_value / scroll_range * (Size.Y - height);
        return (y, height);
    }

    public override void _Draw()
    {
        if (disabled || scroll_range <= 0.0f || Size.X <= 0.0f || Size.Y <= 0.0f)
        {
            return;
        }
        var (thumb_y, thumb_height) = _thumb();
        var width = Size.X;

        // 轨道：只画滑块外的那两段
        DrawRect(new Rect2(0.0f, 0.0f, width, thumb_y), BackgroundColor);
        DrawRect(new Rect2(0.0f, thumb_y + thumb_height, width, Size.Y - thumb_y - thumb_height),
            BackgroundColor);

        // 滑块底
        DrawLine(new Vector2(0.0f, thumb_y), new Vector2(width - 2.0f, thumb_y), ThumbColor);
        DrawLine(new Vector2(0.0f, thumb_y + 1.0f), new Vector2(0.0f, thumb_y + thumb_height - 2.0f), ThumbColor);
        DrawRect(new Rect2(2.0f, thumb_y + 2.0f, width - 4.0f, thumb_height - 3.0f), ThumbColor);

        // 内高光
        DrawLine(new Vector2(2.0f, thumb_y + 1.0f), new Vector2(width - 3.0f, thumb_y + 1.0f),
            ThumbInnerHighlight);
        DrawLine(new Vector2(1.0f, thumb_y + 2.0f), new Vector2(1.0f, thumb_y + thumb_height - 3.0f),
            ThumbInnerHighlight);
        DrawRect(new Rect2(1.0f, thumb_y + 1.0f, 1.0f, 1.0f), ThumbInnerHighlight2);
        DrawRect(new Rect2(width - 2.0f, thumb_y + 1.0f, 1.0f, 1.0f), ThumbInnerHighlightShadow);
        DrawRect(new Rect2(1.0f, thumb_y + thumb_height - 2.0f, 1.0f, 1.0f), ThumbInnerHighlightShadow);

        // 内阴影
        DrawLine(new Vector2(width - 2.0f, thumb_y + 1.0f), new Vector2(width - 2.0f, thumb_y + thumb_height - 3.0f),
            ThumbInnerShadow);
        DrawLine(new Vector2(1.0f, thumb_y + thumb_height - 2.0f), new Vector2(width - 3.0f, thumb_y + thumb_height - 2.0f),
            ThumbInnerShadow);
        DrawRect(new Rect2(width - 2.0f, thumb_y + thumb_height - 2.0f, 1.0f, 1.0f), ThumbInnerShadow2);

        // 外阴影
        DrawLine(new Vector2(width - 1.0f, thumb_y), new Vector2(width - 1.0f, thumb_y + thumb_height - 2.0f),
            ThumbOuterShadow);
        DrawLine(new Vector2(0.0f, thumb_y + thumb_height - 1.0f),
            new Vector2(width - 2.0f, thumb_y + thumb_height - 1.0f), ThumbOuterShadow);
        DrawRect(new Rect2(width - 1.0f, thumb_y + thumb_height - 1.0f, 1.0f, 1.0f), ThumbOuterShadow2);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (disabled || scroll_range <= 0.0f)
        {
            return;
        }
        if (@event is InputEventMouseButton button && button.ButtonIndex == MouseButton.Left)
        {
            if (button.Pressed)
            {
                var (thumb_y, thumb_height) = _thumb();
                if (button.Position.Y >= thumb_y && button.Position.Y <= thumb_y + thumb_height)
                {
                    _drag_offset = button.Position.Y - thumb_y;
                }
                else
                {
                    _drag_offset = thumb_height * 0.5f;
                    _set_from_pointer(button.Position.Y);
                }
            }
            else
            {
                _drag_offset = -1.0f;
            }
            AcceptEvent();
        }
        else if (@event is InputEventMouseMotion motion && _drag_offset >= 0.0f)
        {
            _set_from_pointer(motion.Position.Y);
            AcceptEvent();
        }
    }

    private void _set_from_pointer(float pointer_y)
    {
        var (_, thumb_height) = _thumb();
        var span = Size.Y - thumb_height;
        if (span <= 0.0f)
        {
            return;
        }
        scroll_value = Mathf.Clamp((pointer_y - _drag_offset) / span * scroll_range, 0.0f, scroll_range);
        QueueRedraw();
        EmitSignal(SignalName.scrolled, scroll_value);
    }
}
