using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 爆炸小鬼自爆（电视版 `ZOMBIE_SUPER_FAN_IMP` 的 `DoSpecial()`）。
///
/// 核心只保留小鬼的抛物线 / 落地（`ZombieImpComponent`）；「啃够 11~16.5 秒 → 半径 40 清场」
/// 这条是对战专属行为，跟僵尸数据一起放在模组里。挂载方式：
///  - `battle.zombie_spawned` 时按 `flags.is_super_fan_imp` 自动挂（[Main] 里 listen）；
///  - `PvpRules.apply_vs_zombie_balance()` 再用 [method arm_on] 打开计时（只有 VS 模式要炸）。
///
/// 原版细节：
///  - `PHASE_IMP_RUNNING` 时 `mPhaseCounter = RandRangeInt(1100, 1650)`，只有 `mIsEating` 才走表；
///  - 归零进 `PHASE_IMP_POPPING`，`anim_explode` 播 0.20 秒后 `DoSpecial()` + `DieNoLoot()`；
///  - 半径 40：僵尸清场（魅惑时只清僵尸）、植物吃 301、`ShakeBoard(4, -6)`。
/// </summary>
public partial class PvpSuperFanImpComponent : Node
{
    /// <summary>挂在僵尸下面的节点名（`of()` 按这个名字找）</summary>
    public const string NODE_NAME = "PvpSuperFanImp";

    /// <summary>原版逻辑帧率</summary>
    public const float TICKS_PER_SECOND = 100.0f;

    /// <summary>落地起跑后一边啃一边倒计时，啃着啃着归零就自爆（不啃不爆）</summary>
    public const int POP_TRIGGER_TICKS_MIN = 1100;

    public const int POP_TRIGGER_TICKS_MAX = 1650;

    /// <summary>`anim_explode` 播到 0.20 秒才引爆</summary>
    public const float POP_DELAY_SECONDS = 0.2f;

    /// <summary>
    /// 电视版 `anim_whistle` 的长度：第 104~123 帧、12 fps（R2Ga 烘出来的 `whistle.tres`
    /// 长度就是 19/12 = 1.583 秒）；104 起才是吹哨蓄力，0~103 帧仍是小鬼那几段
    /// </summary>
    public const float WHISTLE_SECONDS = 19.0f / 12.0f;

    /// <summary>原版 `SuperFanImpPlantRadius` / `SuperFanImpZombieRadius`</summary>
    public const float POP_PLANT_RADIUS = 40.0f;

    public const float POP_ZOMBIE_RADIUS = 40.0f;

    /// <summary>原版 `SUPER_FAN_IMP_POP_DAMAGE`（打植物 301；僵尸那半边是一发必死）</summary>
    public const int POP_DAMAGE = 301;

    /// <summary>僵尸被半径清场时的伤害（原版 `KillAllZombiesInRadius` 走必死）</summary>
    public const int POP_ZOMBIE_DAMAGE = 1800;

    /// <summary>原版 `ShakeBoard(4, -6)`</summary>
    public static readonly Vector2 POP_SHAKE = new(4.0f, -6.0f);

    public const string SOUND_EXPLOSION = "res://pak/sounds/explosion.ogg";

    /// <summary>本模组给这只僵尸烘的 reanim 名；完整动画名是 `<reanim>_<后缀>`</summary>
    public const string REANIM_NAME = "Zombie_super_fan_imp";

    private Zombie _zombie = null;

    private bool _armed = false;

    /// <summary>自爆两段：先 `whistle` 蓄力，再 `explode` 炸开（原版 `PHASE_IMP_POPPING`）</summary>
    private enum PopPhase
    {
        None,
        Whistle,
        Explode,
    }

    private PopPhase _phase = PopPhase.None;

    private bool _exploded = false;

    private float _pop_left = 0.0f;

    private float _pop_wait = 0.0f;

    private int _pop_plant_damage = POP_DAMAGE;

    private float _pop_plant_radius = POP_PLANT_RADIUS;

    private float _pop_zombie_radius = POP_ZOMBIE_RADIUS;

    /// <summary>僵尸节点上的自爆组件（没挂返回 null）</summary>
    public static PvpSuperFanImpComponent of(Zombie zombie)
    {
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        return zombie.GetNodeOrNull<PvpSuperFanImpComponent>(NODE_NAME);
    }

    /// <summary>确保僵尸身上挂着组件（入树 / 未入树都能挂）</summary>
    public static PvpSuperFanImpComponent attach(Zombie zombie)
    {
        PvpSuperFanImpComponent existing = of(zombie);
        if (existing != null)
        {
            return existing;
        }
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        var component = new PvpSuperFanImpComponent { Name = NODE_NAME };
        zombie.AddChild(component);
        component.setup(zombie);
        return component;
    }

    /// <summary>给这只僵尸装自爆并开表（对战里由 `PvpRules.apply_vs_zombie_balance()` 调）</summary>
    public static bool arm_on(Zombie zombie, int plant_damage = POP_DAMAGE,
        float plant_radius = POP_PLANT_RADIUS, float zombie_radius = POP_ZOMBIE_RADIUS)
    {
        PvpSuperFanImpComponent component = attach(zombie);
        if (component == null)
        {
            return false;
        }
        component.arm(plant_damage, plant_radius, zombie_radius);
        return true;
    }

    public void setup(Zombie zombie)
    {
        _zombie = zombie;
    }

    /// <summary>打开自爆计时：参数是打植物的伤害与两个半径，方便以后接巨人小鬼（151 伤害）一类的扩展类型</summary>
    public void arm(int plant_damage = POP_DAMAGE, float plant_radius = POP_PLANT_RADIUS,
        float zombie_radius = POP_ZOMBIE_RADIUS)
    {
        _armed = true;
        _pop_plant_damage = plant_damage;
        _pop_plant_radius = plant_radius;
        _pop_zombie_radius = zombie_radius;
        _pop_left = (float)GD.RandRange(POP_TRIGGER_TICKS_MIN, POP_TRIGGER_TICKS_MAX) / TICKS_PER_SECOND;
    }

    /// <summary>是否开着自爆（探针 / 其它组件问状态用）</summary>
    public bool is_pop_armed()
    {
        return _armed && !_exploded;
    }

    public bool is_popping()
    {
        return _phase != PopPhase.None;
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
        _advance_pop((float)delta);
    }

    /// <summary>自爆计时：只有「正在啃植物」才走表（原版 `if (mIsEating) { ... }`）</summary>
    public void _advance_pop(float delta)
    {
        if (!_armed || _exploded)
        {
            return;
        }
        if (_phase == PopPhase.Whistle)
        {
            _pop_wait -= delta;
            if (_pop_wait <= 0.0f)
            {
                _begin_explode();
            }
            return;
        }
        if (_phase == PopPhase.Explode)
        {
            _pop_wait -= delta;
            if (_pop_wait <= 0.0f)
            {
                _explode();
            }
            return;
        }
        if (!_zombie.is_eating())
        {
            return;
        }
        _pop_left -= delta;
        if (_pop_left <= 0.0f)
        {
            _begin_pop();
        }
    }

    /// <summary>
    /// 原版 `PHASE_IMP_POPPING` 第一段：停步停啃，播 `anim_whistle` 蓄力
    /// （电视版 `Zombie_super_fan_imp.reanim` 第 104~123 帧；0~103 帧仍是小鬼那几段）
    /// </summary>
    public void _begin_pop()
    {
        _phase = PopPhase.Whistle;
        _pop_wait = WHISTLE_SECONDS;
        if (_zombie.walk != null)
        {
            _zombie.walk.passive = true;
        }
        _zombie.set_eat_blocked(true);
        if (_zombie.eat != null)
        {
            _zombie.eat.target = null;
        }
        _play_role_once("whistle");
    }

    /// <summary>
    /// 第二段：吹完哨播 `anim_explode`（第 124~174 帧），0.20 秒后 `DoSpecial()`
    /// 换成电视版的场景后这根轨道就有了，不再像以前那样干站着
    /// </summary>
    public void _begin_explode()
    {
        _phase = PopPhase.Explode;
        _pop_wait = POP_DELAY_SECONDS;
        _play_role_once("explode");
    }

    /// <summary>
    /// 播一段只放一次的动作：场景里的动画名是 `<reanim>_<后缀>`，先让动画器按角色解析，
    /// 拿不到（还没 setup / 定义里没登记）再按约定名兜底
    /// </summary>
    private void _play_role_once(StringName role)
    {
        StringName full = _zombie.animator != null ? _zombie.animator.resolve_role_name(role) : "";
        if (full == "")
        {
            full = new StringName(REANIM_NAME + "_" + role.ToString());
        }
        _zombie.play_animation(full, false);
    }

    /// <summary>
    /// 原版 `DoSpecial()` 的 `SUPER_FAN_IMP` 分支：音效 + 震屏 + 半径 40 清僵尸 + 半径 40 打植物 301
    /// （魅惑时只清僵尸、不打植物），最后 `DieNoLoot()` 不留尸体
    /// </summary>
    public void _explode()
    {
        _exploded = true;
        _play_sound(SOUND_EXPLOSION);
        _shake_camera(POP_SHAKE);
        Node parent = _zombie.GetParent();
        Vector2 center = _zombie.get_zombie_rect().GetCenter();
        bool mind_controlled = _zombie.is_mind_controlled();
        if (parent != null)
        {
            foreach (Node child in parent.GetChildren())
            {
                if (child is Zombie other && other != _zombie && other.is_alive() && other.lane == _zombie.lane
                    && Bullet._distance_to_rect(center, other.get_zombie_rect()) <= _pop_zombie_radius)
                {
                    other.take_damage(DamageKeys.create(POP_ZOMBIE_DAMAGE, _zombie, 0,
                        DamageKeys.TYPE_EXPLOSION));
                }
            }
            if (!mind_controlled)
            {
                foreach (Node child in parent.GetChildren())
                {
                    if (child is not Plant plant || !plant.is_alive())
                    {
                        continue;
                    }
                    // 原版 `PlantsTakeDamageInRadius()` 按圆心距离算，跨行也算
                    if (center.DistanceTo(plant.get_collision_rect().GetCenter()) <= _pop_plant_radius)
                    {
                        plant.take_damage(DamageKeys.create(_pop_plant_damage, _zombie, 0,
                            DamageKeys.TYPE_EXPLOSION));
                    }
                }
            }
            ZombieParticles.jackbox_explode(parent, center, _zombie.ZIndex);
        }
        _zombie.disappear("super_fan_imp_explode");
    }

    private void _play_sound(string path)
    {
        if (!_zombie.IsInsideTree())
        {
            return;
        }
        AudioStream stream = AssetRegistry.get_audio(path);
        if (stream == null)
        {
            Log.Warn($"爆炸小鬼：缺少音效 {path}");
            return;
        }
        SoundManager.Instance.play_foley(stream);
    }

    private void _shake_camera(Vector2 amount)
    {
        if (!_zombie.IsInsideTree())
        {
            return;
        }
        if (_zombie.GetViewport().GetCamera2D() is BattleCamera camera)
        {
            camera.shake(amount);
        }
    }
}
