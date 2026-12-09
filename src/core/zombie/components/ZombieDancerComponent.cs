using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 舞王僵尸：照原版 `Zombie::UpdateZombieDancer()` / `SummonBackupDancers()`。
///
/// 时间轴（100 tick/s）：
///
///   · 入场 `DANCING_IN`：太空步 3.0~3.12 秒，速度 0.5（原版 `mVelX = 0.5`），
///     期间一直往左走；
///   · 指天 `SNAPPING_FINGERS[_WITH_LIGHT]`：播 `anim_point`（一次停住），播完召唤 4 只伴舞，
///     再定格 2 秒（原版 `mPhaseCounter = 200`）；
///   · 舞蹈循环 `DANCING_LEFT`：4.6 秒一圈（23 帧 × 20 tick）。第 0~11、22 帧走 `anim_walk`
///     （这 2.6 秒全组前进），第 12~21 帧举 `anim_armraise`（这 2 秒全组站住）；
///   · 伴舞缺员时每 1 秒检查一次，正好走到第 12 帧、且 x &lt; 700 才再指天补人
///     （原版 `mSummonCounter = 100` + `GetDancerFrame() == 12`）。
///
/// 走路仍由 `_ground` 轨道推进：`play_dance_walk()` 播 `walk`，`can_walk()` 因 `_motion_hold`
/// 在举手段为 false；伴舞的停 / 走由本组件统一发 `set_motion_hold()`，与原版
/// 「任意一只伴舞不在走，全组都停」一致。
///
/// 移植自 `src/core/zombie/components/zombie_dancer_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieDancerComponent : Node
{
	public enum Phase
	{
		ENTERING,
		POINTING,
		HOLDING,
		DANCING,
	}

	/// <summary>
	/// 原版 `mPhaseCounter = 300 + Rand(12)` tick
	/// </summary>
	public const float ENTER_SECONDS = 3.0f;

	public const float ENTER_RANDOM_SECONDS = 0.12f;

	/// <summary>
	/// 入场时的固定速度（原版 `ZombieInitialize()` 的 `mVelX = 0.5`；指天后才 `PickRandomSpeed()` 到 0.45）
	/// </summary>
	public const float ENTER_SPEED = 0.5f;

	/// <summary>
	/// 原版召唤后的 `mPhaseCounter = 200`
	/// </summary>
	public const float HOLD_SECONDS = 2.0f;

	/// <summary>
	/// 原版 `GetDancerFrame()`：23 帧、每帧 20 tick
	/// </summary>
	public const float DANCE_FRAME_SECONDS = 0.2f;

	public const int DANCE_FRAMES = 23;

	public const float DANCE_CYCLE_SECONDS = (DANCE_FRAME_SECONDS * DANCE_FRAMES);

	/// <summary>
	/// `GetDancerPhase()`：`aFrame &lt;= 11` 或 `&gt; 21` 是走，12~21 是举手
	/// </summary>
	public const int WALK_LAST_FRAME = 11;

	public const int RAISE_LAST_FRAME = 21;

	/// <summary>
	/// 原版 `mSummonCounter = 100`：缺人后 1 秒再找第 12 帧
	/// </summary>
	public const float SUMMON_RETRY_SECONDS = 1.0f;

	/// <summary>
	/// 没踩到第 12 帧时下一 tick 再看（原版 `mSummonCounter = 1`）
	/// </summary>
	public const float SUMMON_TICK_SECONDS = 0.01f;

	/// <summary>
	/// 原版 `mPosX &lt; 700` 才补人
	/// </summary>
	public const float SUMMON_MAX_X = 700.0f;

	/// <summary>
	/// 伴舞编号 → 相对舞王的行 / x（原版 `SummonBackupDancers()`）
	/// </summary>
	public static readonly Godot.Collections.Array<int> BACKUP_ROW_OFFSETS = new Godot.Collections.Array<int> { -1, 1, 0, 0 };

	public static readonly Godot.Collections.Array<float> BACKUP_X_OFFSETS = new Godot.Collections.Array<float> { 0.0f, 0.0f, -100.0f, 100.0f };

	/// <summary>
	/// 原版 `FOLEY_DANCER`：首次指天时场上 ≤ 15 只才放歌
	/// </summary>
	public const string DANCER_FOLEY = "res://pak/sounds/dancer.ogg";

	public const int DANCER_MUSIC_MAX_ZOMBIES = 15;

	private Zombie _zombie = null;

	private Phase _phase = Phase.ENTERING;

	private float _timer = 0.0f;

	private float _dance_time = 0.0f;

	/// <summary>
	/// 出舞蹈走步段还是举手段（画面 + 全组停走）
	/// </summary>
	private bool _walking = false;

	/// <summary>
	/// 补人倒计时；&lt; 0 = 不需要补
	/// </summary>
	private float _summon_timer = -1.0f;

	private bool _point_with_light = false;

	/// <summary>
	/// 4 个伴舞槽（原版 `mFollowerZombieID[NUM_BACKUP_DANCERS]`）
	/// </summary>
	private Godot.Collections.Array<Zombie> _backups = new Godot.Collections.Array<Zombie> { null, null, null, null };

	public void setup(Zombie host)
	{
		_zombie = host;
		if (_zombie.anim_state != null)
		{
			_zombie.anim_state.state_finished += _on_state_finished;
		}
	}

	/// <summary>
	/// 入场（`Zombie._ready()` 里调）：换成太空步、3 秒计时
	/// </summary>
	public void begin()
	{
		if (_zombie == null)
		{
			return;
		}
		_phase = Phase.ENTERING;
		_timer = ENTER_SECONDS + (float)GD.Randf() * ENTER_RANDOM_SECONDS;
		if (_zombie.walk != null)
		{
			_zombie.walk.speed = ENTER_SPEED;
		}
		_zombie.set_motion_hold(false);
		_walking = true;
		_zombie.play_moonwalk();
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive())
		{
			return;
		}
		if (_zombie.state == Zombie.State.MOWERED || _zombie.state == Zombie.State.DIE)
		{
			return;
		}
		// 原版 `UpdateZombieDancer()` 开头：正在啃植物就整段暂停（吃完接着跳）
		if (_zombie.is_eating())
		{
			return;
		}
		switch (_phase)
		{
			case Phase.ENTERING:
				_timer -= (float)delta;
				if (_timer <= 0.0f)
				{
					if (_zombie.has_head())
					{
						_enter_point(false);
					}
					else
					{
						_start_dance();
					}
				}
				break;
			case Phase.HOLDING:
				_timer -= (float)delta;
				if (_timer <= 0.0f)
				{
					_start_dance();
				}
				break;
			case Phase.DANCING:
				_advance_dance((float)delta);
				break;
			case Phase.POINTING:
				break;
		}
	}

	/// <summary>
	/// 舞王现在是不是在「舞蹈走步段」（伴舞据此同步动作；补人 / 定格时是 false）
	/// </summary>
	public bool get_is_walking()
	{
		return _phase == Phase.DANCING && _walking;
	}

	/// <summary>
	/// 伴舞组件问「老大死没死」用；返回 null 表示没有老大
	/// </summary>
	public Zombie get_backup_slot(int index)
	{
		if (index < 0 || index >= _backups.Count)
		{
			return null;
		}
		return _backups[index];
	}

	public void _enter_point(bool with_light)
	{
		_phase = Phase.POINTING;
		_point_with_light = with_light;
		_walking = false;
		if (!_zombie.play_point())
		{
			_on_point_finished();
			return;
		}
		// 原版定格时整组都不走：伴舞也跟着站住等召唤
		_hold_group(false);
	}

	public void _on_state_finished(StringName finished_state)
	{
		if (finished_state == Zombie.ANIM_POINT && _phase == Phase.POINTING)
		{
			_on_point_finished();
		}
	}

	/// <summary>
	/// `anim_point` 播完：召唤 → 2 秒定格 → 回舞蹈（原版 `SNAPPING_FINGERS → HOLD`）
	/// </summary>
	public void _on_point_finished()
	{
		if (_zombie == null || !_zombie.is_alive())
		{
			return;
		}
		_summon_backups();
		if (!_point_with_light && _count_zombies_on_screen() <= DANCER_MUSIC_MAX_ZOMBIES)
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(DANCER_FOLEY));
		}
		_zombie.state = Zombie.State.WALK;
		_zombie.set_motion_hold(true);
		_walking = false;
		_hold_group(false);
		_phase = Phase.HOLDING;
		_timer = HOLD_SECONDS;
	}

	/// <summary>
	/// 舞蹈循环：按 4.6 秒一圈切 `walk` / `armraise`，并处理补人
	/// </summary>
	public void _advance_dance(float delta)
	{
		_dance_time += delta;
		int frame = _dance_frame();
		bool walking = frame <= WALK_LAST_FRAME || frame > RAISE_LAST_FRAME;

		if (_zombie.has_head() && _needs_backups())
		{
			if (_summon_timer < 0.0f)
			{
				_summon_timer = SUMMON_RETRY_SECONDS;
			}
			_summon_timer -= delta;
			if (_summon_timer <= 0.0f)
			{
				if (frame == 12 && _zombie.Position.X < SUMMON_MAX_X)
				{
					_enter_point(true);
					return;
				}
				_summon_timer = SUMMON_TICK_SECONDS;
			}
		}
		else
		{
			_summon_timer = -1.0f;
		}

		if (walking != _walking)
		{
			_walking = walking;
		}
		_sync_animation(walking);
		_hold_group(!walking);
	}

	/// <summary>
	/// 回到 `DANCING_LEFT`：从走步段开始，重播 walk
	/// </summary>
	public void _start_dance()
	{
		_phase = Phase.DANCING;
		_dance_time = 0.0f;
		_walking = true;
		_summon_timer = !_needs_backups() ? -1.0f : 0.0f;
		// 原版 `SNAPPING_FINGERS` 起手时 `PickRandomSpeed()`：从入场的 0.5 切回数据表 0.45
		if (_zombie.walk != null && _zombie.definition != null)
		{
			_zombie.walk.speed = (float)GD.RandRange(_zombie.definition.walk_speed_min,
				_zombie.definition.walk_speed_max);
		}
		_zombie.state = Zombie.State.WALK;
		_zombie.set_motion_hold(false);
		_zombie.play_dance_walk();
		_hold_group(true);
	}

	public int _dance_frame()
	{
		float t = Mathf.PosMod(_dance_time, DANCE_CYCLE_SECONDS);
		return (int)Mathf.Floor(t / DANCE_FRAME_SECONDS);
	}

	/// <summary>
	/// 被迷糊菇策反：把 4 个伴舞槽全部清空（原版 `StartMindControlled()` 清 `mFollowerZombieID[]`），
	/// 伴舞那边跟着断线，之后按各自的 4.6 秒循环跳 —— 不会再跟被策反的舞王一起往右走
	/// </summary>
	public void detach_all_backups()
	{
		for (int i = 0; i < _backups.Count; i++)
		{
			Zombie backup = _backups[i];
			_backups[i] = null;
			if (backup != null && GodotObject.IsInstanceValid(backup) && backup.backup_dancer != null)
			{
				backup.backup_dancer.detach_leader();
			}
		}
		_summon_timer = -1.0f;
	}

	/// <summary>
	/// 某只伴舞被策反：从槽里摘掉（原版把它从 `mFollowerZombieID[]` 里删掉）
	/// </summary>
	public void forget_backup(Zombie backup)
	{
		for (int i = 0; i < _backups.Count; i++)
		{
			if (_backups[i] == backup)
			{
				_backups[i] = null;
			}
		}
	}

	/// <summary>
	/// 画面动作跟这一拍对齐（啃完植物后动画会被 EAT / walk 覆盖，这里每帧校一次）
	/// </summary>
	public void _sync_animation(bool walking)
	{
		if (_zombie.anim_state == null)
		{
			return;
		}
		StringName wanted = walking ? Zombie.ANIM_WALK : Zombie.ANIM_ARMRAISE;
		if (_zombie.anim_state.get_current_state() == wanted)
		{
			return;
		}
		if (walking)
		{
			_zombie.play_dance_walk();
		}
		else
		{
			_zombie.play_dance_raise();
		}
	}

	/// <summary>
	/// 场上任意一只伴舞在升起 / 啃植物，全组都得停（原版 `ZombieNotWalking()` 的组判定）
	/// </summary>
	public bool _group_can_move()
	{
		foreach (Zombie backup in _backups)
		{
			if (backup == null || !GodotObject.IsInstanceValid(backup) || !backup.is_alive())
			{
				continue;
			}
			if (backup.backup_dancer != null && backup.backup_dancer.is_rising())
			{
				return false;
			}
			if (backup.is_eating())
			{
				return false;
			}
		}
		return true;
	}

	public void _hold_group(bool walking)
	{
		bool move = walking && _group_can_move();
		_zombie.set_motion_hold(!move);
		foreach (Zombie backup in _backups)
		{
			if (backup == null || !GodotObject.IsInstanceValid(backup) || !backup.is_alive())
			{
				continue;
			}
			if (backup.backup_dancer != null && backup.backup_dancer.is_rising())
			{
				continue;
			}
			backup.set_motion_hold(!move);
		}
	}

	public bool _needs_backups()
	{
		foreach (Zombie backup in _backups)
		{
			if (backup == null || !GodotObject.IsInstanceValid(backup) || !backup.is_alive())
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 原版 `SummonBackupDancers()`：上 / 下 / 左 / 右各一只，缺谁补谁
	/// </summary>
	public void _summon_backups()
	{
		for (int i = 0; i < _backups.Count; i++)
		{
			Zombie existing = _backups[i];
			if (existing != null && GodotObject.IsInstanceValid(existing) && existing.is_alive())
			{
				continue;
			}
			int row = _zombie.lane + BACKUP_ROW_OFFSETS[i];
			if (row < 0)
			{
				continue;
			}
			float x = _zombie.Position.X + BACKUP_X_OFFSETS[i];
			if (i == 2 && _zombie.Position.X < 100.0f)
			{
				continue;
			}
			Zombie summoned = _zombie.request_summon("pvz:backup_dancer", row,
				new Vector2(x, _zombie.Position.Y));
			if (summoned == null)
			{
				continue;
			}
			_backups[i] = summoned;
			if (summoned.backup_dancer != null)
			{
				summoned.backup_dancer.attach_leader(_zombie);
			}
		}
		_summon_timer = -1.0f;
	}

	public int _count_zombies_on_screen()
	{
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return 0;
		}
		int count = 0;
		foreach (Node child in parent.GetChildren())
		{
			if (child is Zombie zombie && zombie.is_alive())
			{
				count += 1;
			}
		}
		return count;
	}
}
