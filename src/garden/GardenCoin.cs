using Godot;
using System;

namespace Pvz;

/// <summary>
/// 花园里掉在地上的一枚钱：银 / 金 / 钻石，点一下飞进右上角钱袋再落账。
///
/// 只借战斗钱币那三套 **R2GA 币面场景**（`assets/reanim/coins/*`，见 `GardenDefs.COIN_SCENES`）
/// 播转面动画，**不另写一套金币动画**；也**不**继承 `CoinBase`——那套挂在战斗 `UILayer`
/// （屏幕坐标）、自带透明 `Button` 抢点击、按棋盘钱袋与战利品结算走，
/// 花园里的钱是躺在花园画布上由界面自己判点击的（源版同一取舍）。
///
/// 花园里钱最多躺 60 秒（原版 `Coin::GetDisappearTime()` 在花园分支恒给 6000 tick，
/// 100 tick/s = 60 秒，钻石也一样）；翻页或离开花园时地上没点的直接消失（原版 `Die()`）。
///
/// 移植自 `src/garden/garden_coin.gd`（`extends Node2D`）。
/// </summary>
public partial class GardenCoin : Node2D
{
    /// <summary>飞进钱袋、算进账：参数是这枚币的面值</summary>
    [Signal]
    public delegate void scoredEventHandler(int value);

    public static readonly StringName FACE_ANIM = "ALL_ANIMS";
    public const float LIFETIME = 60.0f;
    public const float LIFETIME_DIAMOND = 60.0f;
    public const float FLY_SPEED = 900.0f;

    /// <summary>
    /// 原版 `Coin::CoinInitialize()` 的 `mWidth = mHeight = 60`，钱的贴图按 1:1 画（`mScale` 1），
    /// 战斗里的钱和花园里的钱**一样大**。所以判定照 `Coin::MouseHitTest()` 用 60×60 的方框，
    /// 不再用半径：早先按 0.44 缩放后的 26px 圆算 22px 半径，点的范围和看到的差一截。
    /// </summary>
    public const float HIT_HALF = 30.0f;

    public int value = 1;
    public int kind = 0;

    private Node2D _visual = null;
    private float _age = 0.0f;
    private float _lifetime = LIFETIME;
    private bool _picked = false;
    private Vector2 _target = Vector2.Zero;
    private float _bob_phase = 0.0f;
    private Vector2 _spawn_pos = Vector2.Zero;

    /// <summary>已经被点走（蜗牛 / 界面据此跳过这一枚）</summary>
    public bool is_picked => _picked;

    /// <summary>
    /// 这枚钱还剩多少寿命（0 = 刚落地，1 = 马上消失）。
    /// 蜗牛挑目标时按剩余时间给“快消失的那枚”加权（原版 `StinkyPickGoal` 的
    /// `TodAnimateCurve(3000, 6000, mDisappearCounter, 0, -40)` 那一段）。
    /// </summary>
    public float age_ratio => _lifetime <= 0.0f ? 1.0f : Mathf.Clamp(_age / _lifetime, 0.0f, 1.0f);

    /// <summary>装配一枚花园钱（**在 `add_child()` 之前调**）</summary>
    public void setup(int p_kind, Vector2 world_position)
    {
        kind = Math.Clamp(p_kind, 0, 2);
        value = GardenDefs.COIN_VALUES[kind];
        Position = world_position;
        _spawn_pos = world_position;
        _bob_phase = GD.Randf() * Mathf.Tau;
        _lifetime = kind == 2 ? LIFETIME_DIAMOND : LIFETIME;
        _visual = AssetRegistry.instantiate(GardenDefs.COIN_SCENES[kind]) as Node2D;
        if (_visual == null)
        {
            Log.Error($"花园：钱币场景实例化失败 {GardenDefs.COIN_SCENES[kind]}");
            return;
        }
        // 三套币面场景（`CoinSilver` / `CoinGold` / `Diamond`）烘出来就是原版像素尺寸：
        // 实测内容盒 60×60（银）/ 70.86×70.86（金），和战斗里 `CoinBase` 的 `COIN_BOX_SIZE = 60`
        // 同一口径。原版花园里的钱也按 1:1 画（`mScaleX/Y` 恒 1），所以这里**不缩**。
        _visual.Scale = Vector2.One;
        AddChild(_visual);
        foreach (var child in _visual.GetChildren())
        {
            if (child is not AnimationPlayer player || !player.HasAnimation(FACE_ANIM))
            {
                continue;
            }
            // 银 / 金两枚的 `ALL_ANIMS` 烘出来是 `loop = Linear`，钻石那份是 `None`：不改成循环的话
            // 钻石转一圈（1.7 秒）就定住，和战斗里一直转的钻石不是一个东西。改法同 `GardenPlant`。
            _make_looping(player, FACE_ANIM);
            player.Play(FACE_ANIM);
            player.SpeedScale = (float)GD.RandRange(0.8, 1.15);
        }
        ZIndex = 60;
    }

    /// <summary>把币面动画改成循环（同一份场景资源共用，重复调用无副作用）</summary>
    private static void _make_looping(AnimationPlayer player, StringName anim_name)
    {
        var anim = player.GetAnimation(anim_name);
        if (anim == null || anim.LoopMode == Animation.LoopModeEnum.Linear)
        {
            return;
        }
        anim.LoopMode = Animation.LoopModeEnum.Linear;
    }

    public override void _Process(double delta)
    {
        var d = (float)delta;
        _age += d;
        if (_picked)
        {
            var dist = Position.DistanceTo(_target);
            if (dist <= 12.0f)
            {
                EmitSignal(SignalName.scored, value);
                QueueFree();
                return;
            }
            Position = Position.MoveToward(_target, FLY_SPEED * d);
            Scale = Scale.Lerp(new Vector2(0.5f, 0.5f), d * 6.0f);
            var modulate = Modulate;
            modulate.A = Mathf.Lerp(modulate.A, 0.5f, d * 4.0f);
            Modulate = modulate;
            return;
        }
        Position = new Vector2(Position.X, _spawn_pos.Y + Mathf.Sin(_age * 4.0f + _bob_phase) * 2.0f);
        if (_age > _lifetime)
        {
            QueueFree();
        }
    }

    /// <summary>点中了就飞向钱袋（target_world 是花园画布里的坐标）</summary>
    public void collect_to(Vector2 target_world)
    {
        if (_picked)
        {
            return;
        }
        _picked = true;
        _target = target_world;
        Scale = Vector2.One;
    }

    public bool contains_point(Vector2 point)
    {
        if (_picked)
        {
            return false;
        }
        var d = point - Position;
        return Mathf.Abs(d.X) <= HIT_HALF && Mathf.Abs(d.Y) <= HIT_HALF;
    }
}
