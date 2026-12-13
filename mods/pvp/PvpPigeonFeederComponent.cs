using Godot;
using GodotArray = Godot.Collections.Array;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 鸽子喂食者（电视版 `ZOMBIE_PIGEON_FEEDER`）：`Zombie::UpdatePigeonFeeder()`（`Zombie.cpp` 1128-1161）
/// + `SummonPigeons()`（1081-1126）。
///
/// 时间轴（原版 100 tick/s）：
///
///   · 平时就是普通僵尸：走到 `mPosX &lt;= 650` 且 `mPhaseCounter == 0`、脚下那一格还在场（列 0~8）时，
///     进 `PHASE_PIGEON_FEEDER_FEEDING` —— 播 `anim_feed`（一次停住）、站住，`mPhaseCounter` 归零；
///   · `anim_feed` 播到 0.55 秒：撒面包屑粒子 + `SummonPigeons()`；
///   · 播完（原版 `mLoopCount > 0`）：回普通走路，`mPhaseCounter = RandRangeInt(600, 800)`（6~8 秒）；
///   · 掉了头就不再喂，喂到一半也直接收手。
///
/// `SummonPigeons()` 的口径：以自身为中心 3 行 × 3 列共 8 个候选点（跳过自己那格、跳过 x ≤ -50），
/// 抽 `RandRangeInt(4, 5)` 只、不重位；行不合法 / 是水路的直接不参与（鸽子不会游泳）。
/// </summary>
public partial class PvpPigeonFeederComponent : Node
{
    public const string NODE_NAME = "PvpPigeonFeeder";

    public const string REANIM_NAME = "Zombie_pigeon_feeder";

    /// <summary>原版逻辑帧率</summary>
    public const float TICKS_PER_SECOND = 100.0f;

    /// <summary>原版 `UpdatePigeonFeeder()` 开头：`mPosX > 650` 时完全不判定</summary>
    public const float FEED_MAX_X = 650.0f;

    /// <summary>原版 `mPhaseCounter = RandRangeInt(600, 800)`：两次喂食之间 6~8 秒</summary>
    public const int FEED_INTERVAL_TICKS_MIN = 600;

    public const int FEED_INTERVAL_TICKS_MAX = 800;

    /// <summary>原版 `ShouldTriggerTimedEvent(0.55f)`：吃到 0.55 秒那一拍撒面包屑 + 召唤</summary>
    public const float SUMMON_AT_SECONDS = 0.55f;

    /// <summary>没有动画资源时的兜底</summary>
    public const float FEED_FALLBACK_SECONDS = 1.4f;

    /// <summary>召唤只数：原版 `std::min(RandRangeInt(4, 5), aCount)`</summary>
    public const int SUMMON_MIN = 4;

    public const int SUMMON_MAX = 5;

    /// <summary>候选点相对自己的横向偏移（原版 `dx * 100`）</summary>
    public const float SUMMON_X_STEP = 100.0f;

    /// <summary>召唤出来的鸽子 id</summary>
    public static readonly StringName PIGEON_ID = new("pvp:pigeon");

    private Zombie _zombie = null;

    private bool _feeding = false;

    /// <summary>两次喂食之间的倒计时（秒）</summary>
    private float _feed_left = 0.0f;

    /// <summary>`anim_feed` 已经播了多久</summary>
    private float _feed_elapsed = 0.0f;

    private float _feed_seconds = FEED_FALLBACK_SECONDS;

    private bool _summoned = false;

    public static PvpPigeonFeederComponent of(Zombie zombie)
    {
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        return zombie.GetNodeOrNull<PvpPigeonFeederComponent>(NODE_NAME);
    }

    public static PvpPigeonFeederComponent attach(Zombie zombie)
    {
        PvpPigeonFeederComponent existing = of(zombie);
        if (existing != null)
        {
            return existing;
        }
        if (zombie == null || !GodotObject.IsInstanceValid(zombie))
        {
            return null;
        }
        var component = new PvpPigeonFeederComponent { Name = NODE_NAME };
        zombie.AddChild(component);
        component.setup(zombie);
        return component;
    }

    public void setup(Zombie zombie)
    {
        _zombie = zombie;
        // 原版出生时 `mPhaseCounter` 还是 0：走进 `mPosX <= 650` 的那一格就能开第一顿
        _feed_left = 0.0f;
        _feeding = false;
        _summoned = false;
    }

    public bool is_feeding()
    {
        return _feeding;
    }

    /// <summary>下一次喂食还要多久（探针用；喂食中是 0）</summary>
    public float get_feed_left()
    {
        return _feed_left;
    }

    public override void _Process(double delta)
    {
        if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
        {
            return;
        }
        if (_zombie.state == Zombie.State.MOWERED || _zombie.state == Zombie.State.DIE
            || _zombie.state == Zombie.State.STUN || _zombie.state == Zombie.State.EAT)
        {
            return;
        }
        if (_zombie.is_frozen() || _zombie.is_buttered())
        {
            return;
        }
        float dt = (float)delta;
        if (_feeding)
        {
            _advance_feeding(dt);
            return;
        }
        // 原版：`mPosX > 650` 直接 return（还在往左走，先不判）
        if (_zombie.Position.X > FEED_MAX_X)
        {
            return;
        }
        _feed_left -= dt;
        if (_feed_left > 0.0f)
        {
            return;
        }
        if (!_zombie.has_head())
        {
            return;
        }
        if (!_column_in_board())
        {
            return;
        }
        _begin_feeding();
    }

    private void _begin_feeding()
    {
        _feeding = true;
        _summoned = false;
        _feed_elapsed = 0.0f;
        _zombie.set_motion_hold(true);
        _zombie.set_eat_blocked(true);
        if (_zombie.eat != null)
        {
            _zombie.eat.target = null;
        }
        _zombie.state = Zombie.State.WALK;
        StringName name = new StringName(REANIM_NAME + "_feed");
        _zombie.play_animation(name, false);
        float seconds = _zombie.clip_seconds(name);
        _feed_seconds = seconds > 0.0f ? seconds : FEED_FALLBACK_SECONDS;
    }

    private void _advance_feeding(float dt)
    {
        // 原版 `if (!mHasHead) { ... SetPigeonPhase(PHASE_ZOMBIE_NORMAL) }`：掉了头当场收手
        if (!_zombie.has_head())
        {
            _finish_feeding();
            return;
        }
        _feed_elapsed += dt;
        if (!_summoned && _feed_elapsed >= SUMMON_AT_SECONDS)
        {
            _summoned = true;
            // 原版这一拍还撒一把 `PARTICLE_PIGEON_FEEDER_BREADCRUMBS`；本作还没有这套粒子素材，
            // 召唤照走，粒子的缺口记在 `模块/僵尸.md` §4
            _summon_pigeons();
        }
        if (_feed_elapsed >= _feed_seconds)
        {
            _finish_feeding();
        }
    }

    private void _finish_feeding()
    {
        _feeding = false;
        _summoned = false;
        _feed_left = (float)GD.RandRange(FEED_INTERVAL_TICKS_MIN, FEED_INTERVAL_TICKS_MAX)
            / TICKS_PER_SECOND;
        _zombie.set_motion_hold(false);
        _zombie.set_eat_blocked(false);
        _zombie.state = Zombie.State.WALK;
        _zombie.play_walk();
    }

    /// <summary>
    /// 原版 `PixelToGridX(mPosX + 40, mPosY)` 落在 0~8 才喂（不喂场外 / 越界那格）
    /// </summary>
    private bool _column_in_board()
    {
        BattleMap map = _zombie.find_battle_map();
        if (map == null)
        {
            return true;
        }
        Vector2 at = new Vector2(_zombie.Position.X + 40.0f, _zombie.Position.Y);
        Vector2I cell = map.cell_at_board(at);
        return cell.X >= 0 && cell.X < 9;
    }

    /// <summary>
    /// 原版 `SummonPigeons()`：3 行 × 3 列 8 个候选点，抽 4~5 只不重位
    /// </summary>
    public void _summon_pigeons()
    {
        BattleMap map = _zombie.find_battle_map();
        var xs = new Godot.Collections.Array<float>();
        var rows = new Godot.Collections.Array<int>();
        int base_row = _zombie.lane;
        for (int dy = -1; dy <= 1; dy++)
        {
            int row = base_row + dy;
            if (!_row_can_host(map, row))
            {
                continue;
            }
            for (int dx = -1; dx <= 1; dx++)
            {
                float x = _zombie.Position.X + dx * SUMMON_X_STEP;
                if ((dx == 0 && dy == 0) || x <= -50.0f)
                {
                    continue;
                }
                xs.Add(x);
                rows.Add(row);
            }
        }
        int count = Mathf.Min((int)GD.RandRange(SUMMON_MIN, SUMMON_MAX), xs.Count);
        bool play_arrival_sound = true;
        for (int i = 0; i < count && xs.Count > 0; i++)
        {
            int pick = (int)(GD.Randi() % (uint)xs.Count);
            int row = rows[pick];
            float x = xs[pick];
            Zombie pigeon = _zombie.request_summon(PIGEON_ID, row, new Vector2(x, 0.0f));
            // 原版「移除已选点位，避免同一轮召唤的位置重复」
            xs.RemoveAt(pick);
            rows.RemoveAt(pick);
            if (pigeon == null)
            {
                continue;
            }
            if (_zombie.is_mind_controlled())
            {
                pigeon.inherit_mind_control();
            }
            if (pigeon.definition != null && pigeon.definition.has_flag("is_pigeon"))
            {
                PvpPigeonComponent.attach(pigeon, play_arrival_sound);
            }
            play_arrival_sound = false;
        }
    }

    /// <summary>
    /// 原版 `RowCanHaveZombieType(row, ZOMBIE_PIGEON)`：行号在界内、这一行能用、且不是水路
    /// （`ZombieTypeCanGoInPool(PIGEON)` 为 false）
    /// </summary>
    private bool _row_can_host(BattleMap map, int row)
    {
        if (row < 0)
        {
            return false;
        }
        if (map == null)
        {
            return true;
        }
        if (row >= map.rows || !map.can_use_row(row))
        {
            return false;
        }
        return !map.is_pool_row(row);
    }

    /// <summary>
    /// 原版 `PARTICLE_PIGEON_FEEDER_BREADCRUMBS` 还没接（缺素材）；留这个口子给以后补粒子
    /// </summary>
    private void _breadcrumbs()
    {
    }
}
