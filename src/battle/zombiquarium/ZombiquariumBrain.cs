using Godot;

namespace Pvz;

/// <summary>
/// 僵尸水族馆里喂僵尸的「脑子」。
///
/// 原版口径（`../stabledecompile-master/Lawn/`）：
///   · 投放：点击点 - (15,15)（`Challenge.cpp:3355-3356`），贴图左上角在 mPos；
///   · 判定中心：mPos + (15,15)（贴图 30x30）；
///   · 下沉：每 tick +0.15（`Challenge.cpp:3436`），到 y ≥ 500 就死（`3437`）；
///   · 落地 15 tick 之后才吃得掉（`Zombie.cpp:3090`）。
///
/// 本节点 `Position` 就是原版 `mPos`；贴图 `centered = false`，左上角对齐原点。
/// </summary>
public partial class ZombiquariumBrain : Sprite2D
{
    /// <summary>脑子没了（沉底 / 被吃），管理器据此把它从列表里摘掉</summary>
    [Signal]
    public delegate void brain_goneEventHandler(ZombiquariumBrain brain);

    /// <summary>是否已经被吃掉（供宠物跳过）</summary>
    public bool is_eaten = false;

    private int _alive_tick = 0;

    private double _tick_accumulator = 0.0;

    public override void _Ready()
    {
        Texture = AssetRegistry.get_texture(ZombiquariumConst.BRAIN_TEXTURE);
        Centered = false;
        ZIndex = 1;
    }

    public override void _Process(double delta)
    {
        _tick_accumulator += delta;
        // 一帧最多补 15 tick，防止卡顿后一次性狂跑
        _tick_accumulator = Mathf.Min(_tick_accumulator, ZombiquariumConst.TICK_SECONDS * 15.0f);
        while (_tick_accumulator >= ZombiquariumConst.TICK_SECONDS)
        {
            _tick_accumulator -= ZombiquariumConst.TICK_SECONDS;
            _tick();
        }
    }

    private void _tick()
    {
        _alive_tick += 1;
        Position += new Vector2(0.0f, ZombiquariumConst.BRAIN_SINK_PER_TICK);
        if (Position.Y < ZombiquariumConst.BRAIN_DEATH_Y)
        {
            return;
        }
        SetProcess(false);
        EmitSignal(SignalName.brain_gone, this);
        QueueFree();
    }

    /// <summary>判定中心（原版 mPos + (15,15)）</summary>
    public Vector2 get_center()
    {
        return Position + ZombiquariumConst.BRAIN_OFFSET;
    }

    /// <summary>已经存在了多少 tick（原版 mGridItemCounter）</summary>
    public int get_alive_tick()
    {
        return _alive_tick;
    }

    /// <summary>被僵尸吃掉：发信号后直接消失</summary>
    public void be_eaten()
    {
        if (is_eaten)
        {
            return;
        }
        is_eaten = true;
        SetProcess(false);
        EmitSignal(SignalName.brain_gone, this);
        QueueFree();
    }
}
