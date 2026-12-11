using Godot;

namespace Pvz.Mods.Pvp;

/// <summary>
/// **墓碑的受击代理**：电视版对战里墓碑是一块 350 血的「格子道具」，
/// 植物方的子弹能一点点把它打塌（原作 `GridItem::TakeDamage()` 的
/// `GRIDITEM_GRAVESTONE` 分支，`mVSGraveStoneHealth` 初值 350）。
///
/// 本作核心的 `GraveStone` 只是画 + 占格（挡种植），不进子弹碰撞；这里给它挂一个
/// 隐形 `Entity` + `IBulletTarget`：子弹照常走 `BulletCollision` 的额外目标那一层，
/// 命中就转成「碑变矮一点」，血量见底再真正拆碑 —— 核心不用认识「对战」。
///
/// 表现：换成电视版 reanim 碑身时按血量播 `anim_break1..5`、挨打 additive 闪一下
/// （原作 `mVSGraveStoneBreakStage` / `mGraveJustGotShotCounter`）；
/// 动画没装起来才退回旧的「碑顶按比例裁矮」。
/// </summary>
public partial class PvpGraveWard : Entity, IBulletTarget
{
    /// <summary>墓碑被打塌时发一次（导演据此掉脑子，`gVSResourseDropMode`）</summary>
    [Signal]
    public delegate void brokenEventHandler();

    /// <summary>被守护的墓碑</summary>
    private GraveStone _grave = null;

    private int _max_hp = PvpRules.GRAVE_HP;

    private float _flash_left = 0.0f;

    /// <summary>挂在 [param grave] 下面并接管它的血量</summary>
    public bool setup(GraveStone grave, int max_hp)
    {
        if (grave == null || !GodotObject.IsInstanceValid(grave))
        {
            return false;
        }
        _grave = grave;
        _max_hp = Mathf.Max(1, max_hp);
        Position = grave.Position;
        lane = grave.lane;
        col = grave.col;
        set_cell(grave.lane, grave.col);
        set_faction(Faction.ZOMBIE);
        if (!_setup_entity(new StringName("pvp:grave_ward"), "墓碑", _max_hp))
        {
            return false;
        }
        AddToGroup(IBulletTarget.GROUP);
        SetProcess(true);
        return true;
    }

    /// <summary>墓碑的命中框：比碑面略宽，够高（贴图 86×91）</summary>
    public Rect2 get_bullet_rect()
    {
        return new Rect2(Position + new Vector2(-40.0f, -88.0f), new Vector2(80.0f, 88.0f));
    }

    /// <summary>墓碑不压缩伤害：豌豆 20 一发，350 血要打十八发（原作同样吃满 `theDamage`）</summary>
    public override int _modify_damage(Godot.Collections.Dictionary damage)
    {
        return DamageKeys.amount(damage);
    }

    public override void _on_damaged(Godot.Collections.Dictionary damage)
    {
        if (_grave != null && GodotObject.IsInstanceValid(_grave))
        {
            if (_grave.has_anim_body())
            {
                // 原版 `TakeDamage()`：`aBreakStage = 6 - clamp(health / max * 6, 0, 6)`，
                // 档位涨了就 `PlayReanim("anim_breakN", PLAY_ONCE_AND_HOLD, 4, 10.0)`
                var applied = damage.ContainsKey(DamageKeys.APPLIED) ? damage[DamageKeys.APPLIED].AsInt32() : 0;
                var stage = _break_stage_for(get_health() + Mathf.Max(applied, 0));
                if (stage > 0)
                {
                    _grave.play_break(stage);
                }
            }
            else
            {
                var left = Mathf.Clamp((float)get_health() / _max_hp, 0.0f, 1.0f);
                _grave.set_eat_progress(1.0f - left);
                _grave.Modulate = new Color(1.4f, 1.3f, 1.3f);
            }
        }
        _flash_left = PvpRules.GRAVE_FLASH_SECONDS;
    }

    /// <summary>当前的挨打闪白量（0~1；导演每帧取它和「产脑前脉冲」的较大值写进碑身）</summary>
    public float get_flash()
    {
        if (_flash_left <= 0.0f)
        {
            return 0.0f;
        }
        return Mathf.Clamp(_flash_left / PvpRules.GRAVE_FLASH_SECONDS, 0.0f, 1.0f);
    }

    /// <summary>
    /// 原版 `mVSGraveStoneBreakStage` 的计算：6 档血线，按**剩下的血**取整；
    /// 0 = 还没到第一档（不播），6 = 已经打穿（播 `anim_break5`，随后拆碑）。
    /// </summary>
    private int _break_stage_for(int health)
    {
        var ratio = Mathf.Clamp((float)health / _max_hp, 0.0f, 1.0f);
        var stage = (int)(6.0f - ratio * 6.0f);
        return Mathf.Clamp(stage, 0, 6);
    }

    public override void _Process(double delta)
    {
        if (_flash_left <= 0.0f)
        {
            return;
        }
        _flash_left -= (float)delta;
        if (_flash_left <= 0.0f)
        {
            _flash_left = 0.0f;
            if (is_alive() && _grave != null && GodotObject.IsInstanceValid(_grave) && !_grave.has_anim_body())
            {
                _grave.Modulate = Colors.White;
            }
        }
    }

    /// <summary>血量见底：拆碑（原作 `GridItemDie()`，没有淡出）</summary>
    public override void _play_default_death()
    {
        if (_grave != null && GodotObject.IsInstanceValid(_grave))
        {
            _grave.clear_eat_progress();
            _grave.die();
        }
        EmitSignal(SignalName.broken);
        _dispose();
    }

    public override ReanimAnimator _create_animator()
    {
        return null;
    }

    public override bool _requires_animator()
    {
        return false;
    }

    public override string _log_tag()
    {
        return "PvpGraveWard";
    }
}
