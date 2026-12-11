using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 从墓碑里冒出来的一颗脑子：冒头 → 上浮 → 停一下 → 飞进右边的「大脑」计数。
///
/// 贴图与我是僵尸 / 僵尸水族馆同一张（`pak/images/brain.png`，30x30，`centered = false`），
/// 位置也是同一个口径（左上角落在棋盘坐标上）。僵尸方用键盘，所以不做点击收集：
/// 飞到位就自动入账（[signal collected]），不然一个键盘玩家要为了捡脑子放下操作。
/// </summary>
public partial class PvpBrainDrop : Sprite2D
{
    /// <summary>飞到位了：值多少由 [member value] 带出</summary>
    [Signal]
    public delegate void collectedEventHandler(int value);

    private const float APPEAR_SECONDS = 0.18f;

    private const float HOVER_SECONDS = 0.55f;

    private const float HOVER_HEIGHT = 22.0f;

    private const float WAIT_SECONDS = 0.85f;

    private const float FLY_SECONDS = 0.5f;

    private enum Phase
    {
        Appear,
        SkyFall,
        Hover,
        Wait,
        Fly,
        Done,
    }

    /// <summary>这一颗值多少（默认一颗脑子 25）</summary>
    public int value = PvpRules.BRAIN_VALUE;

    private Phase _phase = Phase.Appear;

    private float _elapsed = 0.0f;

    private Vector2 _start = Vector2.Zero;

    private Vector2 _hover_to = Vector2.Zero;

    private Vector2 _target = Vector2.Zero;

    /// <summary>天降时从多高落到多高（只在这颗是天上掉下来的时候有意义）</summary>
    private float _fall_seconds = 0.0f;

    public override void _Ready()
    {
        Texture = AssetRegistry.get_texture(ZombiquariumConst.BRAIN_TEXTURE);
        Centered = false;
        ZAsRelative = false;
        ZIndex = RenderLayers.WORLD_SUN;
        Scale = new Vector2(0.6f, 0.6f);
    }

    /// <summary>
    /// 摆好起点与终点（都是棋盘坐标：起点 = 墓碑上方，终点 = 左边那个大脑计数）
    /// </summary>
    public void setup(Vector2 start_board, Vector2 target_board)
    {
        _start = start_board;
        _hover_to = start_board + new Vector2(0.0f, -HOVER_HEIGHT);
        _target = target_board;
        Position = _start;
        _phase = Phase.Appear;
        _elapsed = 0.0f;
    }

    /// <summary>
    /// 天降脑：从天上（原版 y=60）落到地面附近，落定后再飞进计数。
    /// 少了墓碑那一段「冒头 → 上浮」，换成一段匀速下落（电视版 `COIN_MOTION_FROM_SKY`）。
    /// </summary>
    public void setup_sky(Vector2 start_board, Vector2 target_board, float fall_seconds)
    {
        _start = start_board;
        _hover_to = start_board;
        _target = target_board;
        _fall_seconds = Mathf.Max(0.1f, fall_seconds);
        Position = _start;
        _phase = Phase.SkyFall;
        _elapsed = 0.0f;
    }

    public override void _Process(double delta)
    {
        var step = (float)delta;
        _elapsed += step;
        switch (_phase)
        {
            case Phase.Appear:
            {
                var t = Mathf.Clamp(_elapsed / APPEAR_SECONDS, 0.0f, 1.0f);
                Scale = new Vector2(Mathf.Lerp(0.6f, 1.0f, t), Mathf.Lerp(0.6f, 1.0f, t));
                if (t >= 1.0f)
                {
                    _enter(Phase.Hover);
                }
                break;
            }
            case Phase.SkyFall:
            {
                var t = Mathf.Clamp(_elapsed / _fall_seconds, 0.0f, 1.0f);
                // 落在草坪下半截：原版 y=60 下落，落地后停一会儿再飞进计数
                var ground = new Vector2(_start.X, 360.0f);
                Position = _start.Lerp(ground, t);
                Scale = new Vector2(Mathf.Lerp(0.75f, 1.0f, t), Mathf.Lerp(0.75f, 1.0f, t));
                if (t >= 1.0f)
                {
                    _start = ground;
                    _hover_to = ground;
                    _enter(Phase.Wait);
                }
                break;
            }
            case Phase.Hover:
            {
                var t = Mathf.Clamp(_elapsed / HOVER_SECONDS, 0.0f, 1.0f);
                Position = _start.Lerp(_hover_to, _ease_out(t));
                if (t >= 1.0f)
                {
                    _enter(Phase.Wait);
                }
                break;
            }
            case Phase.Wait:
            {
                if (_elapsed >= WAIT_SECONDS)
                {
                    _enter(Phase.Fly);
                }
                break;
            }
            case Phase.Fly:
            {
                var t = Mathf.Clamp(_elapsed / FLY_SECONDS, 0.0f, 1.0f);
                // 飞的那一段走二次曲线：先慢后快，落到计数上像被吸过去
                Position = _hover_to.Lerp(_target, t * t);
                Scale = new Vector2(Mathf.Lerp(1.0f, 0.55f, t), Mathf.Lerp(1.0f, 0.55f, t));
                if (t >= 1.0f)
                {
                    _phase = Phase.Done;
                    SetProcess(false);
                    EmitSignal(SignalName.collected, value);
                    QueueFree();
                }
                break;
            }
        }
    }

    private void _enter(Phase next)
    {
        _phase = next;
        _elapsed = 0.0f;
    }

    private static float _ease_out(float t)
    {
        return 1.0f - (1.0f - t) * (1.0f - t);
    }
}
