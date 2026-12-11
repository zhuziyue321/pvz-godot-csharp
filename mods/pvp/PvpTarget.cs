using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Pvp;

/// <summary>
/// **靶子僵尸**：对战模式里植物方的胜利条件（TV 版 `GRIDITEM_MP_TARGET_ZOMBIE`）。
///
/// 原作口径（`ZombieYetis/PlantsVsZombies-AndroidTV`，反编译 TV 版）：
///   · 每行右边缘立一个靶子，血量 `mVSTargetZombieHealth` 上限 10（头顶显示数字）；
///   · **只有飞行物打得到它** —— `Projectile::DoImpactGridItem()` 扣血；灰烬植物 / 冰川菇这类
///     范围与秒杀对它无效（它不是僵尸，进不了 `IterateZombies()`）；
///   · 打到 0 血时：若场上还剩 >3 个靶子，先播倒地（`anim_death2`）留 300 tick（3 秒）尸体，
///     尸体到期才真正 `GridItemDie()`；剩到 3 个（本作 5 行 → 剩 2 个）时当场判植物方胜。
///
/// 本作实现：`Entity` 子类 + `IBulletTarget`（`BulletCollision` 在僵尸之后扫它），
/// 这样豌豆 / 寒冰 / 西瓜都打得到，而爆炸、樱桃、土豆雷这些走僵尸清单的手段碰不到它 ——
/// 与原作「只有远程攻击有效」同一结果，且不需要核心认识「对战」。
/// </summary>
public partial class PvpTarget : Entity, IBulletTarget
{
    /// <summary>行内 z 偏移：压在僵尸（30）后面一点，别盖住走进来的僵尸</summary>
    public const int Z_OFFSET = 25;

    /// <summary>身体缩放（跟本关 `BattleLevel.zombie_scale` 走，和场上僵尸同大）</summary>
    private float _body_scale = 1.0f;

    /// <summary>脚下的靶心</summary>
    private PvpBullseye _ring = null;

    /// <summary>头顶血量数字（原作也画）</summary>
    private Label _hp_label = null;

    /// <summary>
    /// 靶板兜底（只有 reanim 建不出来时才用）相对脚下点的位置：
    /// 复刻烘出来的 reanim 里 `target` 轨的落点（靶板底边 x≈-13..31、y≈118），
    /// 这样兜底图和正常图踩同一个地面点。
    /// </summary>
    private static readonly Vector2 RING_OFFSET = new Vector2(9.0f, 118.0f);

    /// <summary>中弹闪白的剩余秒数（`_Process` 里回白）</summary>
    private float _flash_left = 0.0f;

    /// <summary>`anim_hit` 还要播多久才回待机（原作挨打闪一下，很快自己回 idle）</summary>
    private float _hit_back_left = 0.0f;

    /// <summary>倒地尸体还要留多久（原作 `mVSTargetZombieDieCounter = 300` 帧 ≈ 3 秒）</summary>
    private float _corpse_left = 0.0f;

    private bool _dying = false;

    /// <summary>
    /// 本行有立着的墓碑：子弹先打碑，打不到靶子（原作 `Projectile::FindCollisionTarget()` 的
    /// `aHasGravestoneInRow … return nullptr`）。导演每帧写这一位。
    /// </summary>
    private bool _blocked_by_grave = false;

    /// <summary>本行墓碑挡住了靶子（子弹不再命中它）</summary>
    public void set_blocked_by_grave(bool blocked)
    {
        _blocked_by_grave = blocked;
    }

    public bool is_blocked_by_grave()
    {
        return _blocked_by_grave;
    }

    /// <summary>所在格（棋盘坐标）：子弹框与站位都从它算</summary>
    private Rect2 _cell = new Rect2();

    /// <summary>
    /// 立一个靶子：[param cell] 是最右列那一格（棋盘坐标），[param rows] 是全场行数（透视微调用），
    /// [param body_scale] 取本关僵尸缩放
    /// </summary>
    public bool setup(int lane, int col, Rect2 cell, int rows, float body_scale)
    {
        _body_scale = Mathf.Max(body_scale, 0.01f);
        _cell = cell;
        Position = PvpRules.target_origin(cell, lane, rows);
        set_cell(lane, col);
        set_faction(Faction.ZOMBIE);
        if (!_setup_entity(new StringName("pvp:target"), "靶子僵尸", PvpRules.TARGET_HP))
        {
            return false;
        }
        AddToGroup(IBulletTarget.GROUP);
        SetProcess(true);
        if (animator == null)
        {
            _build_ring();
        }
        _build_hp_label();
        _play_idle();
        return true;
    }

    /// <summary>当前血量（头顶数字同源）</summary>
    public int get_target_health()
    {
        return get_health();
    }

    /// <summary>
    /// 子弹命中框：原作 `GridItem::GetItemRect()` 的 `GRIDITEM_MP_TARGET_ZOMBIE` 分支 ——
    /// `Rect(GridToPixelX + 格宽/2, GridToPixelY, 54, 97)`，也就是**从格子中线到右侧 14 px、行顶往下 97**，
    /// 刚好把靶板（54×97）与靶板后面那只僵尸一起罩住。
    ///
    /// 注意它跟节点的画点不是同一个点：画点（reanim 原点）在「列左沿 + 26 + 透视微调、行顶 - 54」，
    /// 命中框是格子中线起算的，所以这里直接按格子算绝对矩形，别再拿 `Position` 加偏移。
    /// 本行有墓碑时收成空框。
    /// </summary>
    public Rect2 get_bullet_rect()
    {
        if (_blocked_by_grave)
        {
            return new Rect2(new Vector2(-100000.0f, -100000.0f), Vector2.Zero);
        }
        return new Rect2(
            _cell.Position.X + _cell.Size.X * 0.5f,
            _cell.Position.Y,
            PvpRules.TARGET_RECT_W,
            PvpRules.TARGET_RECT_H
        );
    }

    #region 血量

    /// <summary>
    /// 一发只吃 1 点：原作头顶那个数字是 10，玩家看到的就是「打十下打穿」；
    /// 豌豆在别处的伤害是 20，直接放行会一发秒掉靶子，和原作差得离谱。
    /// </summary>
    public override int _modify_damage(GodotDictionary damage)
    {
        return Mathf.Min(DamageKeys.amount(damage), PvpRules.TARGET_DAMAGE_PER_HIT);
    }

    public override void _on_damaged(GodotDictionary damage)
    {
        _refresh_hp_label();
        if (!is_alive())
        {
            return;
        }
        _flash_left = 0.08f;
        Modulate = new Color(1.35f, 1.18f, 1.18f);
        // 原版挨打会闪一下 `anim_hit`，播完自己回待机
        if (animator != null && IsInstanceValid(animator) && animator.play(ANIM_HIT, false, 1.0f))
        {
            _hit_back_left = 0.5f;
        }
    }

    /// <summary>倒地：留 3 秒尸体再收（原作 `mVSTargetZombieDieCounter`），期间不能再被打</summary>
    public override void _play_default_death()
    {
        _dying = true;
        _corpse_left = PvpRules.TARGET_CORPSE_SECONDS;
        if (_hp_label != null && IsInstanceValid(_hp_label))
        {
            _hp_label.Visible = false;
        }
        if (_ring != null && IsInstanceValid(_ring))
        {
            _ring.set_dead();
        }
        if (animator != null && IsInstanceValid(animator))
        {
            animator.play(ANIM_DIE, false, 1.0f);
        }
        Modulate = new Color(0.72f, 0.66f, 0.66f);
    }

    #endregion

    #region 每帧

    public override void _Process(double delta)
    {
        var step = (float)delta;
        if (_flash_left > 0.0f)
        {
            _flash_left -= step;
            if (_flash_left <= 0.0f && is_alive())
            {
                Modulate = Colors.White;
            }
        }
        if (_hit_back_left > 0.0f && !_dying)
        {
            _hit_back_left -= step;
            if (_hit_back_left <= 0.0f)
            {
                _play_idle();
            }
        }
        if (!_dying)
        {
            return;
        }
        _corpse_left -= step;
        if (_corpse_left <= 0.0f)
        {
            _dying = false;
            _dispose();
        }
    }

    #endregion

    #region 外观

    /// <summary>电视版专用 reanim（PopStudio 转 XML → R2Ga 烘出来的整只靶子）</summary>
    public const string SCENE = "res://mods/pvp/assets/reanim/pvp/target_zombie/Zombie_Target.tscn";

    public static readonly StringName ANIM_IDLE = "Zombie_Target_idle";

    public static readonly StringName ANIM_HIT = "Zombie_Target_hit";

    /// <summary>倒地（原版 `anim_death2`：靶纸连架子一起倒）</summary>
    public static readonly StringName ANIM_DIE = "Zombie_Target_death2";

    private void _build_ring()
    {
        _ring = new PvpBullseye
        {
            Name = "Bullseye",
            Position = RING_OFFSET,
            ZIndex = -1,
        };
        AddChild(_ring);
    }

    private void _build_hp_label()
    {
        _hp_label = UiStyle.label(PvpRules.TARGET_HP.ToString(), 13);
        _hp_label.Name = "HpLabel";
        // 数字压在靶纸正中：原著画在头顶，但本作最上一行的靶子头顶已经贴着画布上沿，
        // 挂头顶的话第 0 行那颗永远看不见；reanim 的 `target` 轨靶纸中心在 (9, 80)，数字就落这里。
        _hp_label.Position = new Vector2(9.0f - 12.0f, 80.0f - 10.0f);
        _hp_label.Size = new Vector2(24.0f, 20.0f);
        _hp_label.HorizontalAlignment = HorizontalAlignment.Center;
        _hp_label.VerticalAlignment = VerticalAlignment.Center;
        _hp_label.AddThemeConstantOverride("outline_size", 6);
        _hp_label.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.85f));
        _hp_label.MouseFilter = Control.MouseFilterEnum.Ignore;
        AddChild(_hp_label);
    }

    private void _refresh_hp_label()
    {
        if (_hp_label != null && IsInstanceValid(_hp_label))
        {
            _hp_label.Text = Mathf.Max(get_health(), 0).ToString();
        }
    }

    private void _play_idle()
    {
        if (animator == null || !IsInstanceValid(animator))
        {
            return;
        }
        if (animator.play(ANIM_IDLE, true, 1.0f) && !Mathf.IsEqualApprox(_body_scale, 1.0f))
        {
            animator.set_draw_scale(_body_scale);
        }
    }

    #endregion

    #region Entity 钩子

    /// <summary>
    /// 身体就是电视版那只专用 reanim（`Zombie_Target`：靶纸 + 架子 + 一只套着靶子的僵尸），
    /// 靶板已经画在它自己的 `target` 轨里，所以不再叠 `PvpBullseye`（只在动画建不出来时当兜底）。
    /// </summary>
    public override ReanimAnimator _create_animator()
    {
        var player = new ReanimAnimator { Name = "Animator" };
        if (!player.setup_scene(SCENE, "Zombie_Target"))
        {
            player.Free();
            Log.Error($"[pvp] 靶子动画场景装配失败：{SCENE}");
            return null;
        }
        return player;
    }

    public override ShadowProfile _shadow_profile()
    {
        return ShadowProfile.for_zombie(new StringName("pvz:normal"));
    }

    public override int _z_index_offset()
    {
        return Z_OFFSET;
    }

    public override string _log_tag()
    {
        return "PvpTarget";
    }

    #endregion
}
