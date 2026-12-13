using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 鸽子（电视版 `ZOMBIE_PIGEON`）：`Zombie::UpdatePigeon()`（`Zombie.cpp` 1164-1193）+ `SetPigeonPhase()`。
///
/// 状态机（原版 100 tick/s）：
///
///   · `WAITING` 100 tick：刚被召唤出来还看不见（原版 `Draw()` / `DrawShadow()` 对 WAITING 直接 return）；
///   · `ENTERING` 播 `anim_enter`（一次停住）、带 0.5 秒振翅音；播完转 `FLYING`；
///   · `FLYING` 循环 `anim_fly`，一路往左；这一整段「有对象」（`mHasObject = true`）——
///     受击框抬到 `air_zombie_rect`、只吃 `DAMAGES_FLYING`，所以直线豌豆打不到它；
///   · 前方攻击框压到目标 → `LANDING`（`anim_land`，站住）；播完 `GROUNDED`：
///     受击框回地面、`anim_idle_peck` 循环、啃食重新打开（每口 2 血，见 `bite_damage`）；
///   · `GROUNDED` 时目标没了 → `TAKING_OFF`（`anim_take_off`）→ 回到 `FLYING`。
///
/// 原版 `mHasObject` 的口径是「相位 != GROUNDED」，所以落地段还没开始之前（进场 / 飞行 / 降落）
/// 都算飞；本组件用 `Zombie.set_airborne()` 表达这一位，`Zombie.is_flying()` 会跟着它走。
/// </summary>
public partial class PvpPigeonComponent : Node
{
    public const string NODE_NAME = "PvpPigeon";

    /// <summary>场景里的完整动画名是 `<reanim>_<后缀>`</summary>
    public const string REANIM_NAME = "Zombie_pigeon";

    /// <summary>原版 `mPhaseCounter = 100`（1 秒隐身等待）</summary>
    public const float WAITING_SECONDS = 1.0f;

    /// <summary>没有动画资源时（无头 / 缺轨道）的兜底时长</summary>
    public const float ENTER_FALLBACK_SECONDS = 0.9f;

    public const float LAND_FALLBACK_SECONDS = 0.5f;

    public const float TAKEOFF_FALLBACK_SECONDS = 0.5f;

    /// <summary>
    /// 原版 `SetPigeonPhase(ENTERING)` 里随机播一支 `SOUND_CROW_FLAP1/2/3`。
    /// PC 的 `pak/sounds` 里没有这三支，从电视版 `assets/files/sounds/` 补进模组（`pak/` 只读）
    /// </summary>
    public static readonly string[] FLAP_SOUNDS =
    {
        "res://mods/pvp/assets/sounds/crow_flap1.ogg",
        "res://mods/pvp/assets/sounds/crow_flap2.ogg",
        "res://mods/pvp/assets/sounds/crow_flap3.ogg",
    };

    private enum Phase
    {
        Waiting,
        Entering,
        Flying,
        Landing,
        Grounded,
        TakingOff,
    }

    private Zombie _zombie = null;

    private Phase _phase = Phase.Waiting;

    private float _left = WAITING_SECONDS;

    /// <summary>本批召唤里由它负责播振翅音（原版 `mSummonCounter` 的这个用途）</summary>
    private bool _play_arrival_sound = true;

    public static PvpPigeonComponent of(Zombie zombie)
    {
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        return zombie.GetNodeOrNull<PvpPigeonComponent>(NODE_NAME);
    }

    public static PvpPigeonComponent attach(Zombie zombie, bool play_arrival_sound = true)
    {
        PvpPigeonComponent existing = of(zombie);
        if (existing != null)
        {
            // 先由出生事件挂上（默认要放声）的话，喂食者这一轮的第一只仍按它的口径来
            existing.set_arrival_sound(play_arrival_sound);
            return existing;
        }
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        var component = new PvpPigeonComponent { Name = NODE_NAME };
        zombie.AddChild(component);
        component.setup(zombie, play_arrival_sound);
        return component;
    }

    public void setup(Zombie zombie, bool play_arrival_sound = true)
    {
        _zombie = zombie;
        _play_arrival_sound = play_arrival_sound;
        // 原版在 `ZombieInitialize()` 里就直接进 WAITING / ENTERING 了；这里出生即接管
        _phase = Phase.Waiting;
        _left = WAITING_SECONDS;
        _zombie.set_motion_hold(true);
        _zombie.set_eat_blocked(true);
        _zombie.set_airborne(true);
        // 原版 `Draw()` 对 WAITING 直接 return：这一秒整只是看不见的
        _zombie.Visible = false;
    }

    /// <summary>探针 / 其它组件问状态</summary>
    public void set_arrival_sound(bool value)
    {
        _play_arrival_sound = value;
    }

    public bool is_grounded()
    {
        return _phase == Phase.Grounded;
    }

    public bool is_flying_phase()
    {
        return _phase == Phase.Entering || _phase == Phase.Flying || _phase == Phase.TakingOff
            || _phase == Phase.Landing;
    }

    public override void _Process(double delta)
    {
        if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
        {
            return;
        }
        if (_zombie.state == Zombie.State.MOWERED || _zombie.state == Zombie.State.DIE
            || _zombie.state == Zombie.State.STUN)
        {
            return;
        }
        // 原版 `UpdatePigeon()` 开头：`IsImmobilizied()`（冰封 / 黄油）整段不跑
        if (_zombie.is_frozen() || _zombie.is_buttered())
        {
            return;
        }
        float dt = (float)delta;
        switch (_phase)
        {
            case Phase.Waiting:
                _left -= dt;
                if (_left <= 0.0f)
                {
                    _enter();
                }
                break;
            case Phase.Entering:
                _left -= dt;
                if (_left <= 0.0f)
                {
                    _start_flying();
                }
                break;
            case Phase.Flying:
                _advance_flying();
                break;
            case Phase.Landing:
                _left -= dt;
                if (_left <= 0.0f)
                {
                    _ground();
                }
                break;
            case Phase.Grounded:
                _advance_grounded();
                break;
            case Phase.TakingOff:
                _left -= dt;
                if (_left <= 0.0f)
                {
                    _start_flying();
                }
                break;
        }
    }

    /// <summary>WAITING 到点：现身、播 `anim_enter`、放一声振翅，边播边往前飞</summary>
    private void _enter()
    {
        _phase = Phase.Entering;
        _zombie.Visible = true;
        _zombie.set_airborne(true);
        _zombie.set_eat_blocked(true);
        _zombie.set_motion_hold(false);
        _zombie.state = Zombie.State.WALK;
        _left = _play_once("enter", ENTER_FALLBACK_SECONDS);
        if (_play_arrival_sound)
        {
            _play_sample(FLAP_SOUNDS[(int)(GD.Randi() % (uint)FLAP_SOUNDS.Length)]);
            _play_arrival_sound = false;
        }
    }

    /// <summary>循环 `anim_fly`；这一帧前方有目标就落下去（原版 `FindPlantTarget()` 那一下）</summary>
    private void _start_flying()
    {
        _phase = Phase.Flying;
        _zombie.set_airborne(true);
        _zombie.set_eat_blocked(true);
        _zombie.set_motion_hold(false);
        _sync_loop("fly");
    }

    private void _advance_flying()
    {
        _sync_loop("fly");
        _zombie.set_motion_hold(false);
        if (_has_prey())
        {
            _phase = Phase.Landing;
            _zombie.set_motion_hold(true);
            _left = _play_once("land", LAND_FALLBACK_SECONDS);
        }
    }

    /// <summary>落地：受击框回地面、开始啄食（原版 `PHASE_PIGEON_GROUNDED` 的 `mHasObject = false`）</summary>
    private void _ground()
    {
        _phase = Phase.Grounded;
        _zombie.set_airborne(false);
        _zombie.set_eat_blocked(false);
        _zombie.set_motion_hold(true);
    }

    private void _advance_grounded()
    {
        if (_zombie.is_eating())
        {
            return;
        }
        if (!_has_prey())
        {
            _phase = Phase.TakingOff;
            _zombie.set_airborne(true);
            _zombie.set_eat_blocked(true);
            _zombie.set_motion_hold(true);
            _left = _play_once("take_off", TAKEOFF_FALLBACK_SECONDS);
            return;
        }
        _sync_loop("idle_peck");
        _zombie.set_motion_hold(true);
    }

    /// <summary>攻击框里有没有能啄的东西（吃 / 啃同一条判定，原版 `FindPlantTarget(ATTACKTYPE_CHEW)`）</summary>
    private bool _has_prey()
    {
        return _zombie.eat != null && _zombie.eat._find_prey() != null;
    }

    /// <summary>循环动作：当前不在这一段就切过去（啃完植物 / `stop_eating()` 会把 walk 抢回来）</summary>
    private void _sync_loop(string suffix)
    {
        StringName wanted = new StringName(REANIM_NAME + "_" + suffix);
        if (_zombie.get_current_animation() == wanted)
        {
            return;
        }
        _zombie.play_animation(wanted, true);
    }

    /// <summary>播一段只放一次的，返回它该持续多少秒（查不到资源就用兜底）</summary>
    private float _play_once(string suffix, float fallback)
    {
        StringName name = new StringName(REANIM_NAME + "_" + suffix);
        _zombie.play_animation(name, false);
        float seconds = _zombie.clip_seconds(name);
        return seconds > 0.0f ? seconds : fallback;
    }

    private void _play_sample(string path)
    {
        if (!_zombie.IsInsideTree())
        {
            return;
        }
        AudioStream stream = AssetRegistry.get_audio(path);
        if (stream == null)
        {
            return;
        }
        SoundManager.Instance.play_foley(stream);
    }
}
