using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 普通小鬼在 VS 里的自灭（电视版 `Zombie::UpdateZombieImp()` 的 `ZOMBIE_IMP` 分支）。
///
/// 核心只保留小鬼的抛物线 / 落地走路（`ZombieImpComponent`）；「落地后 11~16.5 秒、啃着植物就
/// 自己消失」这条是对战专属行为，放在模组里。挂载方式：
///  - `battle.zombie_spawned` 时按 id 自动挂（[Main] 里 listen）—— 巨人扔出来的小鬼也走这个事件；
///  - 只在 `PvpRules.vs_active`（对战导演装着）时打开计时；`apply_vs_zombie_balance()` 再补一手，
///    免得召唤路径错过事件顺序。
///
/// 原版细节（`Zombie.cpp` 2429-2474）：
///  - 落地进 `PHASE_IMP_RUNNING` 时 `mPhaseCounter = RandRangeInt(1100, 1650)`；
///  - `mPhaseCounter` 每 tick 减一（`Zombie.cpp` 630-631，冻住时不减），**只有 `mIsEating` 且已经
///    归零**才进 `PHASE_IMP_POPPING`；
///  - `PHASE_IMP_POPPING` 播 `anim_explode`（0.20 秒）后 `DoSpecial()` + `DieNoLoot()`；
///    小鬼的 reanim 里没有 `anim_explode`（PC / 电视版都没有这一段），所以画面就是定格 0.2 秒
///    再当场消失，**不造成任何伤害、不掉战利品**。
/// </summary>
public partial class PvpImpPopComponent : Node
{
    /// <summary>挂在僵尸下面的节点名（`of()` 按这个名字找）</summary>
    public const string NODE_NAME = "PvpImpPop";

    /// <summary>原版逻辑帧率</summary>
    public const float TICKS_PER_SECOND = 100.0f;

    /// <summary>`PHASE_IMP_RUNNING` 的倒计时区间（11~16.5 秒）</summary>
    public const int POP_TRIGGER_TICKS_MIN = 1100;

    public const int POP_TRIGGER_TICKS_MAX = 1650;

    /// <summary>`PHASE_IMP_POPPING` 在 `DoSpecial()` 之前停的那 0.20 秒</summary>
    public const float POP_HOLD_SECONDS = 0.2f;

    /// <summary>僵尸节点上的自灭组件（没挂返回 null）</summary>
    public static PvpImpPopComponent of(Zombie zombie)
    {
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        return zombie.GetNodeOrNull<PvpImpPopComponent>(NODE_NAME);
    }

    /// <summary>确保僵尸身上挂着组件（入树 / 未入树都能挂）</summary>
    public static PvpImpPopComponent attach(Zombie zombie)
    {
        PvpImpPopComponent existing = of(zombie);
        if (existing != null)
        {
            return existing;
        }
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        var component = new PvpImpPopComponent { Name = NODE_NAME };
        zombie.AddChild(component);
        component.setup(zombie);
        return component;
    }

    /// <summary>给这只小鬼装自灭并开表（对战里由 `PvpRules.apply_vs_zombie_balance()` / 出生事件调）</summary>
    public static bool arm_on(Zombie zombie, int min_ticks = POP_TRIGGER_TICKS_MIN,
        int max_ticks = POP_TRIGGER_TICKS_MAX)
    {
        PvpImpPopComponent component = attach(zombie);
        if (component == null)
        {
            return false;
        }
        component.arm(min_ticks, max_ticks);
        return true;
    }

    private Zombie _zombie = null;

    private bool _armed = false;

    /// <summary>0.20 秒定格（原版 `PHASE_IMP_POPPING`）</summary>
    private bool _holding = false;

    private bool _popped = false;

    /// <summary>倒计时（秒）：`mPhaseCounter` 除了 100</summary>
    private float _left = 0.0f;

    private float _hold_left = 0.0f;

    public void setup(Zombie zombie)
    {
        _zombie = zombie;
    }

    /// <summary>打开自灭计时；参数是倒计时的 tick 区间（探针拿 0/0 直接触发）</summary>
    public void arm(int min_ticks = POP_TRIGGER_TICKS_MIN, int max_ticks = POP_TRIGGER_TICKS_MAX)
    {
        _armed = true;
        _holding = false;
        _popped = false;
        _hold_left = 0.0f;
        int low = Mathf.Min(min_ticks, max_ticks);
        int high = Mathf.Max(min_ticks, max_ticks);
        _left = (float)GD.RandRange(low, high) / TICKS_PER_SECOND;
    }

    /// <summary>是否开着自灭（探针 / 其它组件问状态用）</summary>
    public bool is_pop_armed()
    {
        return _armed && !_popped;
    }

    /// <summary>是不是已经进了那 0.20 秒定格</summary>
    public bool is_popping()
    {
        return _holding;
    }

    /// <summary>倒计时还剩多少秒（探针用）</summary>
    public float get_pop_left()
    {
        return _left;
    }

    public override void _Process(double delta)
    {
        if (_zombie == null || !GodotObject.IsInstanceValid(_zombie))
        {
            return;
        }
        if (!_zombie.is_alive() || _zombie.is_frozen())
        {
            return;
        }
        _advance((float)delta);
    }

    /// <summary>
    /// 走表：倒计时无条件减（原版每次 `Zombie::Update()` 的 `--mPhaseCounter`），
    /// 归零后**只有正在啃植物**才进定格；定格走完就 `DieNoLoot()`。
    /// </summary>
    public void _advance(float delta)
    {
        if (!_armed || _popped)
        {
            return;
        }
        if (_holding)
        {
            _hold_left -= delta;
            if (_hold_left <= 0.0f)
            {
                _pop();
            }
            return;
        }
        if (_left > 0.0f)
        {
            _left -= delta;
        }
        if (_left <= 0.0f && _zombie.is_eating())
        {
            _begin_pop();
        }
    }

    /// <summary>
    /// 进 `PHASE_IMP_POPPING`：停步停啃，有 `anim_explode` 就播（小鬼 reanim 里没有，
    /// 那就保持原地定格），0.20 秒后收场。
    /// </summary>
    public void _begin_pop()
    {
        _holding = true;
        _hold_left = POP_HOLD_SECONDS;
        if (_zombie.walk != null)
        {
            _zombie.walk.passive = true;
        }
        _zombie.set_eat_blocked(true);
        if (_zombie.eat != null)
        {
            _zombie.eat.target = null;
        }
        StringName explode = _zombie.animator != null
            ? _zombie.animator.resolve_role_name("explode")
            : new StringName("");
        if (explode != "")
        {
            _zombie.play_animation(explode, false);
        }
    }

    /// <summary>原版 `DieNoLoot()`：当场消失，不掉战利品</summary>
    public void _pop()
    {
        _popped = true;
        _holding = false;
        _zombie.disappear("imp_pop");
    }
}
