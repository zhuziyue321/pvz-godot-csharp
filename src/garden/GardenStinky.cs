using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 蜗牛「臭臭」：在阳光房里捡钱、被点醒、吃巧克力后加速。
///
/// 外观是 R2Ga 烘焙的整只 `Stinky.reanim`（`assets/reanim/garden/stinky/Stinky.scn`），
/// 不再手拼部件图。原版口径：
///   · `AddStinky()` 里 `OverrideScale(0.8, 0.8)`，所以整只按 0.8 画；
///   · 朝右 = `OverrideScale(-0.8, 0.8)` + `SetPosition(mPosX + 69, mPosY)`（reanim 原画朝左），
///     对应这里 `set_facing_left(朝右)` + `mirror_shift_x = 69 / 0.8`；
///   · 动作全部来自 reanim：`anim_crawl` / `turn` / `anim_in`（进壳）/ `anim_out`（出壳）/ `anim_idle`；
///     睡着时停在 `anim_out` 第 0 帧（= 缩在壳里），壳上挂 `Z.reanim` 的 Zzz；
///   · 移动速度照 `StinkyUpdate()`：横速 = `GetTrackVelocity("_ground") * 15`（逐帧查 `_ground`
///     轨道的 x 差），纵速 0.5 px/tick、离目标越近越慢（`TodAnimateCurveFloatTime` 20→5 压到 1.0→0.2）；
///     吃巧克力后横速按 `mAnimRate 12` 翻倍、纵速 1.0 px/tick。
///
/// 行为收敛成三条：找最近的钱 → 爬过去捡（没零钱就去花盆边转悠）；长时间没人点 → 进壳睡；
/// 点它 / 巧克力 → 出壳醒。计时一律按 `_process(delta)` 的**秒**口径（源版同）：
/// `SLEEP_AFTER = 180` 秒、巧克力加速 1 小时、醒着时每摸一下好感-2 秒（`_idle_time` 减 2）。
///
/// 光标感知（原版 `Board::MouseMove` 与 `StinkyUpdate()` 里那两处）：
/// 拿着巧克力停在蜗牛头上时它会停下播 `anim_idle`（已吃过巧克力、正在加速时不停），
/// 睡着时把巧克力移到它身上会把壳上的 Zzz 收起来。
///
/// 移植自 `src/garden/garden_stinky.gd`（`extends Node2D`）。源版的 `coins_provider: Callable`
/// 在 C# 里换成 `Func&lt;List&lt;GardenCoin&gt;&gt;`（界面传 `_get_coins`）。
/// </summary>
public partial class GardenStinky : Node2D
{
    /// <summary>被点醒（睡着 → 醒着那一刻发一次）</summary>
    [Signal]
    public delegate void wokeEventHandler();

    /// <summary>
    /// 整只 reanim（`pak/reanim/Stinky.reanim`，R2Ga 烘焙）
    /// </summary>
    public const string SCENE = "res://assets/reanim/garden/stinky/Stinky.scn";

    /// <summary>
    /// 睡着时挂在壳上的 Zzz（`pak/reanim/Z.reanim` = 原版 `REANIM_SLEEPING`）
    /// </summary>
    public const string SLEEP_SCENE = "res://assets/reanim/garden/sleeping_z/Z.scn";

    public static readonly StringName ANIM_CRAWL = "Stinky_crawl";

    /// <summary>
    /// 原版 `PlayReanim("turn", ...)`：转身那一层
    /// </summary>
    public static readonly StringName ANIM_TURN = "Stinky_turn";

    /// <summary>
    /// 原版 `anim_in`：缩进壳里
    /// </summary>
    public static readonly StringName ANIM_IN = "Stinky_in";

    /// <summary>
    /// 原版 `anim_out`：从壳里钻出来（停在第 0 帧就是睡姿）
    /// </summary>
    public static readonly StringName ANIM_OUT = "Stinky_out";

    public static readonly StringName ANIM_IDLE = "Stinky_idle";

    /// <summary>
    /// `Z.reanim` 只有一整段，R2Ga 落在 `ALL_ANIMS`
    /// </summary>
    public static readonly StringName ANIM_SLEEP_Z = "ALL_ANIMS";

    /// <summary>
    /// 原版 `OverrideScale(0.8, 0.8)`
    /// </summary>
    public const float DRAW_SCALE = 0.8f;

    /// <summary>
    /// 朝右时整体右移 69px（原版 `SetPosition(mPosX + 69, mPosY)`）；`_apply_body_transform()`
    /// 会再乘一次 `DRAW_SCALE`，所以这里给 69 / 0.8
    /// </summary>
    public const float MIRROR_SHIFT_X = 69.0f / DRAW_SCALE;

    /// <summary>
    /// Zzz 挂点：原版 `AttachReanim(shell, sleepingReanim, 34, 39)`
    /// </summary>
    public static readonly Vector2 SLEEP_Z_OFFSET = new Vector2(34.0f, 39.0f);

    /// <summary>
    /// 倍率 = 原版 `mAnimRate * (N - 1) / (12 * N)`（N = 该段关键帧数，12 = reanim 原生 fps）
    /// </summary>
    public const float SPEED_CRAWL = 0.4688f;   // rate 6,  N=16
    public const float SPEED_CRAWL_FAST = 0.9375f; // rate 12, N=16
    public const float SPEED_TURN = 0.4375f;    // rate 6,  N=8
    public const float SPEED_TURN_FAST = 0.875f;   // rate 12, N=8
    public const float SPEED_IN = 0.4737f;      // rate 6,  N=19
    public const float SPEED_OUT = 0.4667f;     // rate 6,  N=15
    public const float SPEED_IDLE = 0.4615f;    // rate 6,  N=13
    public const float SPEED_SLEEP_Z = 0.2353f; // rate 3,  N=17

    /// <summary>
    /// 横速系数：原版 `aSpeedX = GetTrackVelocity("_ground") * 15`，`GetTrackVelocity` 取的是
    /// 当前帧与下一帧 `_ground` 的 x 差。这里按 crawl 逐帧的 x 差列表查（单位 px/帧）：
    /// 一整个循环里前段小碎步、7~11 帧大步走，末段 4 帧不动（对应原版「走两步停一下」）。
    /// 换算成 px/秒 = x 差 * mAnimRate * 15。
    /// </summary>
    public static readonly float[] GROUND_DX =
    {
        0.2f, 0.1f, 0.1f, 0.1f, 0.2f, 0.1f, 0.7f, 0.7f,
        0.7f, 0.7f, 0.7f, 0.0f, 0.0f, 0.0f, 0.0f,
    };

    /// <summary>
    /// 原版 `aSpeedX = GetTrackVelocity("_ground") * 15` 的系数 15
    /// </summary>
    public const float GROUND_SPEED_FACTOR = 15.0f;

    /// <summary>
    /// 纵速：原版 0.5 px/tick，吃巧克力 1.0 px/tick
    /// </summary>
    public const float SPEED_Y = 50.0f;

    public const float SPEED_Y_FAST = 100.0f;

    /// <summary>
    /// 原版 `STINKY_SLEEP_POS_Y`
    /// </summary>
    public const float SLEEP_POS_Y = 461.0f;

    public const float SLEEP_AFTER = 180.0f;

    /// <summary>原版 `StinkyUpdate()` 的捡钱半径：`Distance2D(钱 +30y, 蜗牛) < 20`</summary>
    public const float PICK_RADIUS = 20.0f;

    /// <summary>
    /// 原版 `StinkyPickGoal()` 里所有距离都拿 `coin->mPosY + 30` 算（钱在蜗牛眼里“偏下 30”），
    /// 目标点也定在钱下方 30px
    /// </summary>
    public const float COIN_GOAL_OFFSET_Y = 30.0f;

    public static readonly Rect2 BOUNDS = new(36.0f, 180.0f, 728.0f, 370.0f);

    public bool asleep = false;

    public bool high_on_chocolate = false;

    /// <summary>
    /// 原版 `GridItemState` 里跟蜗牛有关的那几个
    /// </summary>
    public enum StinkyState
    {
        WalkingLeft,
        WalkingRight,
        TurningLeft,
        TurningRight,
        WakingUp,
        FallingAsleep,
        Sleeping,
    }

    public StinkyState state = StinkyState.WalkingLeft;

    private ReanimAnimator _animator = null;

    private ReanimAnimator _sleep_z = null;

    private float _idle_time = 0.0f;

    private float _chocolate_left = 0.0f;

    private Vector2 _goal = Vector2.Zero;

    private GardenCoin _goal_coin = null;

    private bool _going_to_sleep = false;

    /// <summary>原版 `mCursorObject->mCursorType == CURSOR_TYPE_CHOCOLATE`：界面拿着巧克力就是 true</summary>
    private bool _cursor_chocolate = false;

    private Func<List<GardenCoin>> _coins_provider = null;

    /// <summary>当前页哪些格位有植物（原版溜达加权要「有植物的格子更想去」）；空 = 全按空格算</summary>
    private Func<HashSet<int>> _plants_provider = null;

    private Vector2 _money_target = new(700.0f, 20.0f);

    //region 装配

    public void setup(Vector2 start_position, Func<List<GardenCoin>> coins_provider, Vector2 money_target,
        Func<HashSet<int>> plants_provider = null)
    {
        Position = start_position;
        _coins_provider = coins_provider;
        _plants_provider = plants_provider;
        _money_target = money_target;
        _goal = start_position;
        ZIndex = 50;
        _build_art();
        set_asleep(false);
    }

    private void _build_art()
    {
        _animator = new ReanimAnimator { Name = "Animator", force_legacy_backend = true };
        if (!_animator.setup_scene(SCENE, "Stinky"))
        {
            _animator.Free();
            _animator = null;
            return;
        }
        AddChild(_animator);
        // 原版绕 reanim 原点缩 0.8（不是绕身体中心），镜像时再右移 69
        _animator.set_draw_pivot(Vector2.Zero);
        _animator.set_draw_scale(DRAW_SCALE);
        _animator.mirror_shift_x = MIRROR_SHIFT_X;
        _animator.animation_finished += _on_anim_finished;
        _build_sleep_z();
        _refresh_facing();
    }

    /// <summary>
    /// Zzz 挂在壳上（原版 `AttachReanim(shell, ..., 34, 39)`），壳的缩放/旋转会自动带上
    /// </summary>
    private void _build_sleep_z()
    {
        var shell = _animator.get_sprite("Shell");
        if (shell == null)
        {
            Log.Warn("蜗牛：Stinky 场景里没有 Shell，Zzz 挂不上");
            return;
        }
        _sleep_z = new ReanimAnimator { Name = "SleepZ", Position = SLEEP_Z_OFFSET };
        if (!_sleep_z.setup_scene(SLEEP_SCENE, "StinkyZ"))
        {
            _sleep_z.Free();
            _sleep_z = null;
            return;
        }
        shell.AddChild(_sleep_z);
        _sleep_z.play(ANIM_SLEEP_Z, true, SPEED_SLEEP_Z);
        _sleep_z.Visible = false;
    }

    /// <summary>
    /// 朝右 = 镜像那套（reanim 原画朝左）：`WalkingRight` / `TurningLeft` 走镜像 + 右移 69
    /// </summary>
    private void _refresh_facing()
    {
        if (_animator == null)
        {
            return;
        }
        var face_right = state == StinkyState.WalkingRight || state == StinkyState.TurningLeft;
        _animator.set_facing_left(face_right);
    }

    //endregion

    //region 推进

    public override void _Process(double delta)
    {
        var d = (float)delta;
        if (_animator == null)
        {
            return;
        }
        if (high_on_chocolate)
        {
            _chocolate_left -= d;
            if (_chocolate_left <= 0.0f)
            {
                high_on_chocolate = false;
                _refresh_crawl_speed();
            }
        }
        switch (state)
        {
            case StinkyState.Sleeping:
            case StinkyState.WakingUp:
            case StinkyState.FallingAsleep:
                return;
        }
        _idle_time += d;
        if (_idle_time >= (high_on_chocolate ? GardenDefs.STINKY_CHOCOLATE_LASTS : SLEEP_AFTER))
        {
            _going_to_sleep = true;
        }
        _collect_touched_coins();
        if (state == StinkyState.TurningLeft || state == StinkyState.TurningRight)
        {
            return;
        }
        _track_goal();
        if (_going_to_sleep)
        {
            _walk_to_sleep(d);
            return;
        }
        _walk(d);
    }

    /// <summary>
    /// 走过的钱直接捡走（原版 `StinkyUpdate()` 里每 tick 扫一遍 20px 内的钱）
    /// </summary>
    private void _collect_touched_coins()
    {
        var coins = _coins_provider?.Invoke();
        if (coins == null)
        {
            return;
        }
        foreach (var coin in coins)
        {
            if (coin == null || !IsInstanceValid(coin) || coin.is_picked)
            {
                continue;
            }
            if (new Vector2(coin.Position.X, coin.Position.Y + COIN_GOAL_OFFSET_Y).DistanceTo(Position) <= PICK_RADIUS)
            {
                coin.collect_to(_money_target);
            }
        }
    }

    /// <summary>
    /// 原版 `StinkyPickGoal()`：给每枚钱算一个「越小越想去」的权重 ——
    /// 到蜗牛的距离，金币 −40、钻石 −80；正好压在上一趟目标上再 −20，并按剩余寿命在
    /// 3000→6000 tick 之间从 0 补到 −40（快消失的钱更值得先捡）。取权重最小的那枚。
    /// </summary>
    private GardenCoin _best_coin()
    {
        var coins = _coins_provider?.Invoke();
        if (coins == null)
        {
            return null;
        }
        GardenCoin best = null;
        var best_weight = float.MaxValue;
        foreach (var coin in coins)
        {
            if (coin == null || !IsInstanceValid(coin) || coin.is_picked)
            {
                continue;
            }
            var probe = new Vector2(coin.Position.X, coin.Position.Y + COIN_GOAL_OFFSET_Y);
            var weight = probe.DistanceTo(Position);
            if (coin.kind == 1)
            {
                weight -= 40.0f;
            }
            else if (coin.kind == 2)
            {
                weight -= 80.0f;
            }
            if (probe.DistanceTo(_goal) < 5.0f)
            {
                weight -= 20.0f;
                // 原版 `TodAnimateCurve(3000, 6000, mDisappearCounter, 0, -40)`
                var late = Mathf.Clamp((coin.age_ratio - 0.5f) / 0.5f, 0.0f, 1.0f);
                weight += Mathf.Lerp(0.0f, -40.0f, late);
            }
            if (best == null || weight < best_weight)
            {
                best = coin;
                best_weight = weight;
            }
        }
        return best;
    }

    /// <summary>
    /// 有钱就盯「最划算」那枚（值钱、顺路、快消失的优先），没有就去花盆边转悠
    /// （原版 `StinkyPickGoal()` 的兜底分支）
    /// </summary>
    private void _track_goal()
    {
        var coin = _best_coin();
        if (coin != null)
        {
            if (coin != _goal_coin)
            {
                _goal_coin = coin;
                _goal = new Vector2(coin.Position.X, coin.Position.Y + COIN_GOAL_OFFSET_Y);
                _maybe_turn();
            }
            return;
        }
        if (_goal_coin != null)
        {
            _goal_coin = null;
            _pick_wander_goal();
            return;
        }
        if (_goal.DistanceTo(Position) <= 5.0f)
        {
            _pick_wander_goal();
        }
    }

    /// <summary>
    /// 没零钱时的溜达点：原版按「有植物的格子 2000 − |目标 y − 蜗牛 y|、空格子 1」加权抽一个
    /// </summary>
    private void _pick_wander_goal()
    {
        var cells = GardenDefs.get_cells(GardenDefs.Area.GREENHOUSE);
        if (cells.Length == 0)
        {
            return;
        }
        var plants = _plants_provider?.Invoke();
        var total = 0.0f;
        var weights = new float[cells.Length];
        for (var i = 0; i < cells.Length; i++)
        {
            var goal_y = Mathf.Min(cells[i].Y + 80.0f, BOUNDS.End.Y);
            var occupied = plants != null && plants.Contains(i);
            weights[i] = occupied ? Mathf.Max(2000.0f - Mathf.Abs(goal_y - Position.Y), 1.0f) : 1.0f;
            total += weights[i];
        }
        var roll = GD.Randf() * total;
        var pick = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            roll -= weights[i];
            if (roll <= 0.0f)
            {
                pick = i;
                break;
            }
            pick = i;
        }
        _goal = new Vector2(
            cells[pick].X + 15.0f,
            Mathf.Min(cells[pick].Y + 80.0f, BOUNDS.End.Y));
        _maybe_turn();
    }

    /// <summary>
    /// 目标在反方向就先转身（原版 `StinkyPickGoal()` 末尾的 `TURNING_LEFT/RIGHT`）
    /// </summary>
    private void _maybe_turn()
    {
        if (state == StinkyState.WalkingRight && _goal.X < Position.X)
        {
            _start_turn(StinkyState.TurningLeft);
        }
        else if (state == StinkyState.WalkingLeft && _goal.X > Position.X)
        {
            _start_turn(StinkyState.TurningRight);
        }
    }

    private void _start_turn(StinkyState turn_state)
    {
        state = turn_state;
        _refresh_facing();
        _play(ANIM_TURN, false, _turn_speed());
    }

    private void _walk(float d)
    {
        if (state == StinkyState.TurningLeft || state == StinkyState.TurningRight)
        {
            return;
        }
        if (state != StinkyState.WalkingLeft && state != StinkyState.WalkingRight)
        {
            _play_loop(ANIM_IDLE, SPEED_IDLE);
            return;
        }
        // 原版 `StinkyUpdate()`：手里举着巧克力（且没正在加速）时速度清零、播 `anim_idle`
        if (_cursor_chocolate && !high_on_chocolate)
        {
            _play_loop(ANIM_IDLE, SPEED_IDLE);
            return;
        }
        _play_loop(ANIM_CRAWL, _crawl_speed());
        var dir = state == StinkyState.WalkingLeft ? -1.0f : 1.0f;
        var speed_x = _speed_x() * d;
        var x = Position.X + dir * speed_x;
        if (dir < 0.0f)
        {
            x = Mathf.Max(x, _goal.X);
        }
        else
        {
            x = Mathf.Min(x, _goal.X);
        }
        var y = Position.Y;
        var dy = _goal.Y - y;
        var speed_y = _speed_y() * d;
        y = Mathf.Abs(dy) <= speed_y ? _goal.Y : y + Mathf.Sign(dy) * speed_y;
        Position = new Vector2(
            Mathf.Clamp(x, BOUNDS.Position.X, BOUNDS.End.X),
            Mathf.Clamp(y, BOUNDS.Position.Y, BOUNDS.End.Y));
        if (Mathf.Abs(_goal.X - Position.X) <= 5.0f && Mathf.Abs(_goal.Y - Position.Y) <= 5.0f)
        {
            _goal_coin = null;
            _pick_wander_goal();
        }
    }

    /// <summary>
    /// 困了先往睡线（`STINKY_SLEEP_POS_Y`）沉，落到底再进壳（原版 `StinkyUpdate()` 的前半段）
    /// </summary>
    private void _walk_to_sleep(float d)
    {
        if (state != StinkyState.WalkingLeft && state != StinkyState.WalkingRight)
        {
            return;
        }
        _play_loop(ANIM_CRAWL, _crawl_speed());
        var dy = SLEEP_POS_Y - Position.Y;
        var warped = Mathf.Clamp((Mathf.Abs(dy) - 20.0f) / (5.0f - 20.0f), 0.0f, 1.0f);
        var speed_y = (high_on_chocolate ? SPEED_Y_FAST : SPEED_Y) * Mathf.Lerp(1.0f, 0.2f, warped) * d;
        var y = Mathf.Abs(dy) <= speed_y ? SLEEP_POS_Y : Position.Y + Mathf.Sign(dy) * speed_y;
        Position = new Vector2(Position.X, y);
        if (Position.Y < SLEEP_POS_Y - 0.5f)
        {
            return;
        }
        if (state == StinkyState.WalkingRight)
        {
            _start_turn(StinkyState.TurningLeft);
            return;
        }
        _start_falling_asleep();
    }

    private void _start_falling_asleep()
    {
        state = StinkyState.FallingAsleep;
        _going_to_sleep = false;
        _play(ANIM_IN, false, SPEED_IN);
    }

    /// <summary>
    /// 睡姿：`anim_out` 停在第 0 帧（原版 `PlayReanim("anim_out", ..., 0.0f)`），Zzz 转起来
    /// </summary>
    private void _hold_sleep_pose()
    {
        state = StinkyState.Sleeping;
        asleep = true;
        _refresh_facing_asleep();
        _play(ANIM_OUT, false, SPEED_OUT);
        _animator.seek_animation(ANIM_OUT, 0.0f);
        _animator.set_frozen(true);
        if (_sleep_z != null)
        {
            // 原版 `StinkyUpdate()` 睡着分支：光标拿着巧克力时把 Zzz 那组轨道藏掉
            _sleep_z.Visible = !_cursor_chocolate;
        }
    }

    private void _on_anim_finished(StringName anim_name)
    {
        if (anim_name == ANIM_TURN)
        {
            if (state == StinkyState.TurningLeft)
            {
                state = StinkyState.WalkingLeft;
            }
            else if (state == StinkyState.TurningRight)
            {
                state = StinkyState.WalkingRight;
            }
            else
            {
                return;
            }
            _refresh_facing();
            _play_loop(ANIM_CRAWL, _crawl_speed());
            return;
        }
        if (anim_name == ANIM_IN && state == StinkyState.FallingAsleep)
        {
            _hold_sleep_pose();
            return;
        }
        if (anim_name == ANIM_OUT && state == StinkyState.WakingUp)
        {
            state = StinkyState.WalkingLeft;
            asleep = false;
            _refresh_facing();
            _play_loop(ANIM_CRAWL, _crawl_speed());
            _goal_coin = null;
            _pick_wander_goal();
        }
    }

    //endregion

    //region 速度 / 朝向

    private float _crawl_speed()
    {
        return high_on_chocolate ? SPEED_CRAWL_FAST : SPEED_CRAWL;
    }

    private float _turn_speed()
    {
        return high_on_chocolate ? SPEED_TURN_FAST : SPEED_TURN;
    }

    /// <summary>
    /// 横速（px/秒）：逐帧取 `_ground` 的 x 差 × `mAnimRate` × 15
    /// </summary>
    private float _speed_x()
    {
        var frame = 0;
        if (_animator != null)
        {
            var length = _animator.get_animation_length(ANIM_CRAWL);
            if (length > 0.0f)
            {
                var pos = _animator.get_playback_position(ANIM_CRAWL);
                frame = Mathf.Clamp((int)(pos * 12.0f), 0, GROUND_DX.Length - 1);
            }
        }
        var rate = high_on_chocolate ? 12.0f : 6.0f;
        return GROUND_DX[frame] * rate * GROUND_SPEED_FACTOR;
    }

    /// <summary>
    /// 纵速（px/秒）：原版 0.5 / 1.0 px/tick，再按 `TodAnimateCurveFloatTime(20, 5, |dy|, 1.0, 0.2)`
    /// 压一下（离目标 20px 以上全速，5px 以内只剩两成）
    /// </summary>
    private float _speed_y()
    {
        var dy = Mathf.Abs(_goal.Y - Position.Y);
        var warped = Mathf.Clamp((dy - 20.0f) / (5.0f - 20.0f), 0.0f, 1.0f);
        var factor = Mathf.Lerp(1.0f, 0.2f, warped);
        return (high_on_chocolate ? SPEED_Y_FAST : SPEED_Y) * factor;
    }

    private void _refresh_crawl_speed()
    {
        if (state == StinkyState.WalkingLeft || state == StinkyState.WalkingRight)
        {
            _play_loop(ANIM_CRAWL, _crawl_speed());
        }
    }

    private void _play(StringName anim, bool loop, float speed)
    {
        if (_animator == null)
        {
            return;
        }
        _animator.set_frozen(false);
        _animator.play(anim, loop, speed);
    }

    /// <summary>
    /// 已经在播这个动作就别重播（原版 `IsAnimPlaying()` 的判断），免得每帧回到第 0 帧
    /// </summary>
    private void _play_loop(StringName anim, float speed)
    {
        if (_animator == null)
        {
            return;
        }
        if (_animator.get_current_animation() == anim && !_animator.is_frozen())
        {
            return;
        }
        _play(anim, true, speed);
    }

    //endregion

    //region 状态

    public void set_asleep(bool value)
    {
        if (_animator == null)
        {
            asleep = value;
            return;
        }
        if (value)
        {
            if (state == StinkyState.Sleeping)
            {
                return;
            }
            _idle_time = 0.0f;
            _hold_sleep_pose();
            return;
        }
        asleep = false;
        _idle_time = 0.0f;
        _animator.set_frozen(false);
        state = StinkyState.WalkingLeft;
        _refresh_facing();
        _play_loop(ANIM_CRAWL, _crawl_speed());
        _goal_coin = null;
        _pick_wander_goal();
    }

    /// <summary>
    /// 界面拿着巧克力（原版 `CURSOR_TYPE_CHOCOLATE`）：醒着会停步播 `anim_idle`，
    /// 睡着则把壳上的 Zzz 收起来；松手恢复。
    /// </summary>
    public void set_cursor_chocolate(bool value)
    {
        if (_cursor_chocolate == value)
        {
            return;
        }
        _cursor_chocolate = value;
        if (asleep && _sleep_z != null && IsInstanceValid(_sleep_z))
        {
            _sleep_z.Visible = !value;
        }
    }

    public void wake_up()
    {        if (!asleep)
        {
            return;
        }
        asleep = false;
        _idle_time = 0.0f;
        state = StinkyState.WakingUp;
        _refresh_facing();
        if (_sleep_z != null)
        {
            _sleep_z.Visible = false;
        }
        _play(ANIM_OUT, false, SPEED_OUT);
        EmitSignal(SignalName.woke);
    }

    public void feed_chocolate()
    {
        high_on_chocolate = true;
        _chocolate_left = GardenDefs.STINKY_CHOCOLATE_LASTS;
        if (asleep)
        {
            wake_up();
        }
        _refresh_crawl_speed();
    }

    /// <summary>
    /// 蜗牛当前的世界坐标（界面落盘 `stinky_pos` 用）
    /// </summary>
    public Vector2 save_position()
    {
        return GlobalPosition;
    }

    //endregion

    /// <summary>
    /// 睡觉 / 醒来这一路都按朝左摆（原版只在这两个状态下改位置，镜像不参与）
    /// </summary>
    private void _refresh_facing_asleep()
    {
        if (_animator == null)
        {
            return;
        }
        _animator.set_facing_left(false);
    }
}
