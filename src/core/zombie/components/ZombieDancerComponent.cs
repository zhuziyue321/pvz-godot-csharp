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
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:67");
	}

	/// <summary>
	/// 入场（`Zombie._ready()` 里调）：换成太空步、3 秒计时
	/// </summary>
	public void begin()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:74");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:86");
	}

	/// <summary>
	/// 舞王现在是不是在「舞蹈走步段」（伴舞据此同步动作；补人 / 定格时是 false）
	/// </summary>
	public bool get_is_walking()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:113");
	}

	/// <summary>
	/// 伴舞组件问「老大死没死」用；返回 null 表示没有老大
	/// </summary>
	public Zombie get_backup_slot(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:118");
	}

	public void _enter_point(bool with_light)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:124");
	}

	public void _on_state_finished(StringName finished_state)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:135");
	}

	/// <summary>
	/// `anim_point` 播完：召唤 → 2 秒定格 → 回舞蹈（原版 `SNAPPING_FINGERS → HOLD`）
	/// </summary>
	public void _on_point_finished()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:141");
	}

	/// <summary>
	/// 舞蹈循环：按 4.6 秒一圈切 `walk` / `armraise`，并处理补人
	/// </summary>
	public void _advance_dance(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:156");
	}

	/// <summary>
	/// 回到 `DANCING_LEFT`：从走步段开始，重播 walk
	/// </summary>
	public void _start_dance()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:180");
	}

	public int _dance_frame()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:195");
	}

	/// <summary>
	/// 画面动作跟这一拍对齐（啃完植物后动画会被 EAT / walk 覆盖，这里每帧校一次）
	/// </summary>
	public void _sync_animation(bool walking)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:201");
	}

	/// <summary>
	/// 场上任意一只伴舞在升起 / 啃植物，全组都得停（原版 `ZombieNotWalking()` 的组判定）
	/// </summary>
	public bool _group_can_move()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:214");
	}

	public void _hold_group(bool walking)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:225");
	}

	public bool _needs_backups()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:236");
	}

	/// <summary>
	/// 原版 `SummonBackupDancers()`：上 / 下 / 左 / 右各一只，缺谁补谁
	/// </summary>
	public void _summon_backups()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:244");
	}

	public int _count_zombies_on_screen()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dancer_component.gd:265");
	}
}
