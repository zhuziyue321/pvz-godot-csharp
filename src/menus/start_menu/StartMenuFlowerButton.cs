using Godot;

namespace Pvz;

/// <summary>
/// 主菜单草丛里的小花：点一下花瓣脱落飘走（移植自 Dream 的 `start_menu_flower_button.gd`）
///
/// 原版是 `GameSelector::MouseDown` 里按「点中花心 20px 内」触发花 reanim 播一次
/// （`mAnimRate = 24`），播完复位。这里用一张自己的贴图当花瓣往下飘来代替 reanim，
/// 落完复位、可以再点。差异待收口记入 `docs/备忘.md`。
/// </summary>
public partial class StartMenuFlowerButton : TextureButton
{
    /// <summary>花瓣下落总时长（秒）</summary>
    [Export] public float fall_time = 1.6f;
    /// <summary>下落距离（像素）</summary>
    [Export] public float fall_distance = 60.0f;
    /// <summary>左右摆动的幅度范围（像素）</summary>
    [Export] public Vector2 sway_range = new(4.0f, 12.0f);

    private bool _falling;

    /// <summary>
    /// 用虚函数 `_Pressed()` 而不是外接信号：花瓣是装饰，点一次就该有反馈，
    /// 不需要调用方记得接线。
    /// </summary>
    public override void _Pressed()
    {
        if (_falling)
        {
            return;
        }
        _falling = true;
        _spawn_petal();
    }

    private void _spawn_petal()
    {
        var petal = new Sprite2D();
        petal.Texture = TextureNormal;
        petal.Centered = false;
        petal.Rotation = Rotation;
        petal.Position = GlobalPosition;
        // 贴在场景根下：它是「掉出去的小东西」，不该跟着 BG_Right 的入场位移再动一次
        var host = GetTree().CurrentScene;
        if (host == null)
        {
            host = this;
        }
        host.AddChild(petal);

        Visible = false;
        var sway = (float)GD.RandRange(sway_range.X, sway_range.Y);
        var start = petal.Position;
        var base_rotation = Rotation;
        var tween = CreateTween();
        tween.TweenMethod(Callable.From<float>(t =>
        {
            petal.Position = start + new Vector2(Mathf.Sin(t * Mathf.Tau) * sway, fall_distance * t);
            petal.Rotation = base_rotation + t * 2.0f;
            var modulate = petal.Modulate;
            modulate.A = 1.0f - t;
            petal.Modulate = modulate;
        }), 0.0, 1.0, fall_time);
        tween.Finished += () => _on_fall_finished(petal);
    }

    private void _on_fall_finished(Sprite2D petal)
    {
        if (IsInstanceValid(petal))
        {
            petal.QueueFree();
        }
        Visible = true;
        _falling = false;
    }
}
