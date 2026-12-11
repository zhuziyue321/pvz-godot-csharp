using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 僵尸水族馆里养着的潜水僵尸（原版「宠物」）。
///
/// 行为逐条照 `../stabledecompile-master/Lawn/Zombie.cpp` 的
/// `Zombie::UpdateZombiquarium` / `Zombie::ZombiquariumFindClosestBrain`：
///   · 四态：DRIFT / ACCEL / BACK_AND_FORTH / BITE；
///   · 速度每 tick +0.01，上限随状态 0.5 / 0.3 / 0.05，出界按 0.3 倍减速并把阶段计时压到 ≤100；
///   · 血量 200 起、上限 300、每 100 tick 掉 10；>150 不找脑子，≤150 找最近一颗，50 像素内吃掉回 200；
///   · 吐阳光：开局 200~400 tick 一次，之后 1000~1500 tick 一次，25 阳光，从 mPos + (50,40) 冒出；
///   · 血量 <100 发绿（原版 color override + 同色 additive）；血量归零播死亡动画，动画放完离场。
///
/// 本节点 `Position` 就是原版 `mPos`，动画根节点也摆在同一原点（导出的 R2GA 场景
/// 已经把 `BodyCorrect` 的偏移烘进轨道；原版嘴部锚点 mPos + (50,40) 正好落在头/躯干上）。
/// 原版「往后游」的朝向判断是 `mVelZ < π/2 || mVelZ > 3π/2` 且 `mVelZ != 0`
/// （`Zombie::IsWalkingBackwards()`），本类照抄，包括 mVelZ 正好为 0 时不翻面这一拍。
/// </summary>
public partial class ZombiquariumPet : Node2D
{
    /// <summary>僵尸死透了（死亡动画放完）</summary>
    [Signal]
    public delegate void pet_deathEventHandler(ZombiquariumPet pet);

    /// <summary>该吐一颗阳光了（阳光由管理器统一生成）</summary>
    [Signal]
    public delegate void produce_sunEventHandler(ZombiquariumPet pet, Vector2 global_pos);

    /// <summary>宠物状态（原版 ZombiePhase 的四个水族馆阶段）</summary>
    public enum Phase
    {
        Drift,
        Accel,
        BackAndForth,
        Bite,
    }

    /// <summary>当前状态</summary>
    public Phase phase = Phase.Drift;

    /// <summary>当前血量（原版 mBodyHealth）</summary>
    public int health = ZombiquariumConst.PET_HEALTH_INIT;

    /// <summary>奖杯已经掉下来：宠物不再找脑子、不吐阳光、不掉血</summary>
    public bool is_award_dropped = false;

    private ZombieAnimator _animator = null;
    private Func<List<ZombiquariumBrain>> _brains_getter = null;
    private int _age = 0;
    private int _phase_counter = 0;
    private float _vel_z = 0.0f;
    private float _speed = 0.0f;
    private int _summon_counter = 0;
    private int _flash_ticks = 0;
    private float _last_flash = -1.0f;
    private Color _last_tint = Colors.White;
    private double _tick_accumulator = 0.0;
    private bool _is_dead = false;
    private bool _death_finished = false;
    private double _death_timeout = 0.0;
    private RandomNumberGenerator _rng = new RandomNumberGenerator();

    /// <summary>
    /// 初始化宠物：造出展示态的潜水僵尸（入树后再调；入树前拿不到资源）
    /// </summary>
    public void init_pet(Func<List<ZombiquariumBrain>> brains_getter)
    {
        _brains_getter = brains_getter;
        _rng.Randomize();
        _create_zombie();
        phase = Phase.Drift;
        _phase_counter = ZombiquariumConst.PHASE_TICKS_DRIFT_INIT;
        health = ZombiquariumConst.PET_HEALTH_INIT;
        _summon_counter = _rng.RandiRange(ZombiquariumConst.PET_SUMMON_INIT_RANGE.X,
            ZombiquariumConst.PET_SUMMON_INIT_RANGE.Y);
        _refresh_visual();
    }

    private void _create_zombie()
    {
        _animator = ZombieRegistry.create_animator(ModLoader.Instance.registries, ZombiquariumConst.PET_ZOMBIE_ID);
        if (_animator == null)
        {
            Log.Error("僵尸水族馆：潜水僵尸的动画建不起来");
            return;
        }
        _animator.Name = "SnorkleVisual";
        AddChild(_animator);
        _animator.animation_finished += _on_animation_finished;
        _play_swim_anim();
    }

    public override void _Process(double delta)
    {
        if (_is_dead)
        {
            // 兜底：死亡动画的信号万一没回来（场景播速 / 暂停），3 秒后也必须走完死亡
            if (!_death_finished)
            {
                _death_timeout -= delta;
                if (_death_timeout <= 0.0)
                {
                    _finish_death();
                }
            }
            return;
        }
        _tick_accumulator += delta;
        _tick_accumulator = Mathf.Min(_tick_accumulator, ZombiquariumConst.TICK_SECONDS * 15.0f);
        while (_tick_accumulator >= ZombiquariumConst.TICK_SECONDS)
        {
            _tick_accumulator -= ZombiquariumConst.TICK_SECONDS;
            _tick();
        }
    }

    /// <summary>一 tick（原版 `Zombie::UpdateZombiquarium` 一次；`mZombieAge` 先加再判）</summary>
    private void _tick()
    {
        _age += 1;
        if (_phase_counter > 0)
        {
            _phase_counter -= 1;
        }

        if (phase == Phase.Bite)
        {
            // 咬的动画放完由 animation_finished 切回漂游
        }
        else if (!_find_closest_brain() && _phase_counter == 0)
        {
            _pick_random_phase();
        }

        _move();
        _summon_sun();
        _update_flash();
        _take_age_damage();
    }

    #region 原版行为

    /// <summary>找最近的脑子；够近就吃掉，否则对准方向进入加速阶段</summary>
    private bool _find_closest_brain()
    {
        if (is_award_dropped || health > ZombiquariumConst.PET_SEEK_HEALTH)
        {
            return false;
        }
        var brains = _brains_getter != null ? _brains_getter() : null;
        if (brains == null)
        {
            return false;
        }
        ZombiquariumBrain closest = null;
        float closest_distance = 0.0f;
        foreach (var brain in brains)
        {
            if (brain == null || !GodotObject.IsInstanceValid(brain) || brain.is_eaten)
            {
                continue;
            }
            // 原版 `mGridItemCounter >= 15` 才参选
            if (brain.get_alive_tick() < ZombiquariumConst.BRAIN_EAT_DELAY_TICK)
            {
                continue;
            }
            float distance = brain.get_center().DistanceTo(get_mouth_pos());
            if (closest == null || distance < closest_distance)
            {
                closest_distance = distance;
                closest = brain;
            }
        }
        if (closest == null)
        {
            return false;
        }
        if (closest_distance < ZombiquariumConst.BRAIN_EAT_DISTANCE)
        {
            _eat_brain(closest);
            return false;
        }
        var to_brain = closest.get_center() - get_mouth_pos();
        _vel_z = Mathf.Atan2(to_brain.Y, to_brain.X);
        if (_vel_z < 0.0f)
        {
            _vel_z += Mathf.Tau;
        }
        phase = Phase.Accel;
        return true;
    }

    private void _eat_brain(ZombiquariumBrain brain)
    {
        if (brain != null && GodotObject.IsInstanceValid(brain))
        {
            brain.be_eaten();
        }
        health = Mathf.Min(health + ZombiquariumConst.PET_EAT_HEAL, ZombiquariumConst.PET_HEALTH_MAX);
        _refresh_visual();
        _play_sfx(ZombiquariumConst.SOUND_SLURP);
        _play_anim(ZombiquariumConst.ANIM_BITE, false, ZombiquariumConst.ANIM_RATE_BITE);
        phase = Phase.Bite;
        _phase_counter = ZombiquariumConst.PHASE_TICKS_BITE;
    }

    private void _pick_random_phase()
    {
        // 原版 `Rand(7)`：0~4 加速乱窜，5 向右来回，6 向左来回
        int hit = _rng.RandiRange(0, 6);
        _phase_counter = _rng.RandiRange(ZombiquariumConst.PHASE_TICKS_RANDOM.X,
            ZombiquariumConst.PHASE_TICKS_RANDOM.Y);
        if (hit <= 4)
        {
            phase = Phase.Accel;
            _vel_z = _rng.Randf() * Mathf.Tau;
        }
        else
        {
            phase = Phase.BackAndForth;
            _vel_z = hit == 5 ? 0.0f : Mathf.Pi;
        }
        _set_swim_rate(ZombiquariumConst.ANIM_RATE_FAST);
    }

    private void _move()
    {
        float dir_x = Mathf.Cos(_vel_z);
        float dir_y = Mathf.Sin(_vel_z);
        bool is_out_of_bounds = false;
        if (Position.X < ZombiquariumConst.PET_AREA_X.X && dir_x < 0.0f)
        {
            is_out_of_bounds = true;
        }
        else if (Position.X > ZombiquariumConst.PET_AREA_X.Y && dir_x > 0.0f)
        {
            is_out_of_bounds = true;
        }
        else if (Position.Y < ZombiquariumConst.PET_AREA_Y.X && dir_y < 0.0f)
        {
            is_out_of_bounds = true;
        }
        else if (Position.Y > ZombiquariumConst.PET_AREA_Y.Y && dir_y > 0.0f)
        {
            is_out_of_bounds = true;
        }

        float max_speed = ZombiquariumConst.SPEED_ACCEL;
        if (is_out_of_bounds)
        {
            // 原版：`aMaxSpeed = mVelX * 0.3f`（用加速前的速度），阶段计时压到 ≤100
            max_speed = _speed * ZombiquariumConst.SPEED_OUT_OF_BOUNDS_SCALE;
            _phase_counter = Mathf.Min(100, _phase_counter);
        }
        else if (phase == Phase.Accel)
        {
            max_speed = ZombiquariumConst.SPEED_ACCEL;
        }
        else if (phase == Phase.BackAndForth)
        {
            if (Position.X < ZombiquariumConst.PET_TURN_X.X && dir_x < 0.0f)
            {
                _vel_z = 0.0f;
            }
            // 照反编译字面：`if (mPosX > 550.0f || aVelX > 0.0f) mVelZ = PI;`
            // （第二个条件没有带位置，往右走的下一拍就会折回）
            if (Position.X > ZombiquariumConst.PET_TURN_X.Y || dir_x > 0.0f)
            {
                _vel_z = Mathf.Pi;
            }
            max_speed = ZombiquariumConst.SPEED_BACK_AND_FORTH;
        }
        else
        {
            max_speed = ZombiquariumConst.SPEED_DRIFT;
        }

        _speed = Mathf.Min(max_speed, _speed + ZombiquariumConst.SPEED_STEP);
        Position += new Vector2(dir_x * _speed, dir_y * _speed);
        _update_facing();
    }

    private void _summon_sun()
    {
        if (is_award_dropped || _summon_counter <= 0)
        {
            return;
        }
        _summon_counter -= 1;
        if (_summon_counter != 0)
        {
            if (_summon_counter <= 100)
            {
                // 原版最后 100 tick 的白闪预告：`TodAnimateCurve(100,0,counter,0,30)`
                int charge = (100 - _summon_counter) * 30 / 100;
                _flash_ticks = Math.Max(_flash_ticks, charge);
            }
            return;
        }
        _flash_ticks = 30;
        EmitSignal(SignalName.produce_sun, this, GlobalPosition + ZombiquariumConst.PET_MOUTH_OFFSET);
        _summon_counter = _rng.RandiRange(ZombiquariumConst.PET_SUMMON_RANGE.X,
            ZombiquariumConst.PET_SUMMON_RANGE.Y);
    }

    /// <summary>
    /// 白闪：原版 `mJustGotShotCounter`（0~30，additive 灰度 = 计数 × 10）。
    /// 低血绿光是「color override + 同色 additive」两层，这里 additive 那层用 hit_flash 近似。
    /// </summary>
    private void _update_flash()
    {
        if (_animator == null || !GodotObject.IsInstanceValid(_animator))
        {
            return;
        }
        float white = Mathf.Clamp(_flash_ticks * 10.0f / 255.0f, 0.0f, 1.0f);
        float glow = health < ZombiquariumConst.PET_GREEN_HEALTH ? 0.5f : 0.0f;
        float amount = Mathf.Max(white, glow);
        if (Mathf.Abs(amount - _last_flash) > 0.001f)
        {
            _last_flash = amount;
            _animator.set_hit_flash(amount, 0.0f, 0.0f);
        }
        if (_flash_ticks > 0)
        {
            _flash_ticks -= 1;
        }
    }

    private void _take_age_damage()
    {
        if (is_award_dropped)
        {
            return;
        }
        if (_age % ZombiquariumConst.PET_DAMAGE_INTERVAL_TICK != 0)
        {
            return;
        }
        health -= ZombiquariumConst.PET_DAMAGE_VALUE;
        _refresh_visual();
        if (health <= 0)
        {
            die();
        }
    }

    #endregion

    #region 对外接口

    /// <summary>嘴部锚点（原版 mPos + (50,40)）</summary>
    public Vector2 get_mouth_pos()
    {
        return Position + ZombiquariumConst.PET_MOUTH_OFFSET;
    }

    /// <summary>当前血量</summary>
    public int get_health()
    {
        return health;
    }

    /// <summary>已经活了多少 tick</summary>
    public int get_alive_tick()
    {
        return _age;
    }

    /// <summary>死亡：播死亡动画，动画放完才离场</summary>
    public void die()
    {
        if (_is_dead)
        {
            return;
        }
        _is_dead = true;
        health = 0;
        _phase_counter = 0;
        _death_timeout = 3.0;
        _refresh_visual();
        _play_anim(ZombiquariumConst.ANIM_DEATH, false, ZombiquariumConst.ANIM_RATE_DEATH);
        _play_sfx(ZombiquariumConst.SOUND_DIE);
    }

    private void _finish_death()
    {
        if (_death_finished)
        {
            return;
        }
        _death_finished = true;
        EmitSignal(SignalName.pet_death, this);
        QueueFree();
    }

    #endregion

    #region 内部

    private void _on_animation_finished(StringName anim_name)
    {
        if (anim_name == ZombiquariumConst.ANIM_DEATH)
        {
            _finish_death();
            return;
        }
        if (anim_name == ZombiquariumConst.ANIM_BITE && !_is_dead)
        {
            // 原版 BITE 态看到 `mLoopCount > 0`：换回游泳（随机 8~10），phase=DRIFT，counter=100
            _play_swim_anim();
            phase = Phase.Drift;
            _phase_counter = ZombiquariumConst.PHASE_TICKS_DRIFT_AFTER_BITE;
        }
    }

    private void _refresh_visual()
    {
        float glow = health < ZombiquariumConst.PET_GREEN_HEALTH ? 0.5f : 0.0f;
        _last_flash = glow;
        if (_animator != null && GodotObject.IsInstanceValid(_animator))
        {
            // 原版 `mBodyReanim->mColorOverride`（`Zombie.cpp:6572`）：只染身体，不算进整体 modulate
            Color tint = health < ZombiquariumConst.PET_GREEN_HEALTH
                ? ZombiquariumConst.PET_GREEN_COLOR
                : Colors.White;
            if (tint != _last_tint)
            {
                _last_tint = tint;
                _animator.set_body_tint(tint);
            }
            _animator.set_hit_flash(glow, 0.0f, 0.0f);
        }
    }

    private void _update_facing()
    {
        if (_animator == null || !GodotObject.IsInstanceValid(_animator))
        {
            return;
        }
        // 原版 `IsWalkingBackwards()`：原画朝左，往右游（速度角不在 [π/2, 3π/2]）时整只镜像；
        // mVelZ 正好 0 的那一拍原版不翻面，这里也保留
        bool walking_backwards = (_vel_z < Mathf.Pi / 2.0f || _vel_z > Mathf.Pi * 1.5f) && _vel_z != 0.0f;
        _animator.set_facing_left(walking_backwards);
    }

    private void _play_swim_anim()
    {
        _play_anim(ZombiquariumConst.ANIM_SWIM, true,
            _rng.RandfRange(ZombiquariumConst.ANIM_RATE_SWIM.X, ZombiquariumConst.ANIM_RATE_SWIM.Y));
    }

    /// <summary>只改播放速率、不重播（原版 `aBodyReanim-&gt;mAnimRate = RandRangeFloat(15,20)`）</summary>
    private void _set_swim_rate(Vector2 rate)
    {
        if (_animator == null || !GodotObject.IsInstanceValid(_animator))
        {
            return;
        }
        float speed = _rng.RandfRange(rate.X, rate.Y) / ZombiquariumConst.REANIM_BASE_FPS;
        foreach (Node child in _animator.GetChildren())
        {
            if (child is AnimationPlayer player)
            {
                player.SpeedScale = speed;
            }
        }
    }

    private void _play_anim(StringName anim_name, bool loop, float rate)
    {
        if (_animator == null || !GodotObject.IsInstanceValid(_animator))
        {
            return;
        }
        if (!_animator.get_animation_names().Contains(anim_name))
        {
            Log.Error("僵尸水族馆：动画不存在 " + anim_name.ToString());
            return;
        }
        _animator.play(anim_name, loop, rate / ZombiquariumConst.REANIM_BASE_FPS);
    }

    private void _play_sfx(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream != null)
        {
            SoundManager.Instance.play_sfx_with_pool(stream);
        }
    }

    #endregion
}
