using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 生存模式的战斗段：**一关多阶（多面旗），旗间不结算**。
///
/// 原版 `Board::PickZombieWaves()` 的生存分支：
///   · `mNumWaves = GetNumWavesPerSurvivalStage()`（普通 10 / 困难、无限 20），
///     旗号每阶从 1 重新数，所以进度条每阶只画 1 / 2 面旗；
///   · 每阶最后一波清完**不判胜**：先走 5 秒「更多僵尸即将到来」，
///     再重选卡、换下一阶的出怪表，草坪 / 阳光 / 小推车原样留着；
///   · 守满普通 5 面 / 困难 10 面旗才判胜；无限不封顶（`IsFinalSurvivalStage()` 永假）。
///
/// 本类只负责「什么时候进下一阶」与「这一阶清完了」两条；5 秒过场 + 重选卡由宿主
/// `BattleScreen.run_survival_stage_interlude()` 演，`BattleEventStartBattle` 在本类
/// `is_waiting_next_stage()` 时 await 它，演完再 `start_next_stage()`。
///
/// 移植自 `src/core/battle/battle_flow_survival.gd`（`extends BattleFlow`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleFlowSurvival : BattleFlow
{
	/// <summary>
	/// 一阶清完（非最终阶）：宿主据此播「更多僵尸即将到来」+ 重选卡
	/// </summary>
	[Signal]
	public delegate void stage_clearedEventHandler(int stage, int flags_completed, bool is_final);

	/// <summary>
	/// 下一阶已经开表：出怪系统据此重生成计划、HUD 把进度条归零
	/// </summary>
	[Signal]
	public delegate void next_stage_startedEventHandler(int stage, int flags_completed);

	/// <summary>
	/// 普通 / 困难要守住的旗数（与 `SurvivalProgress` 同口径，避免跨层引用）
	/// </summary>
	public const int NORMAL_FLAGS = 5;

	public const int HARD_FLAGS = 10;

	/// <summary>
	/// 当前阶（0 起；普通 5 阶、困难 5 阶、无限不封顶）
	/// </summary>
	public int survival_stage = 0;

	/// <summary>
	/// 每阶波数（普通 10 / 困难、无限 20）
	/// </summary>
	public int waves_per_stage = 10;

	/// <summary>
	/// 每阶几面旗（10 波 1 面、20 波 2 面）
	/// </summary>
	public int flags_per_stage = 1;

	/// <summary>
	/// 要守住的旗数（0 = 无限）
	/// </summary>
	public int flags_required = 0;

	/// <summary>
	/// 是否无限关
	/// </summary>
	public bool endless = false;

	/// <summary>
	/// 是否正卡在「这一阶清完、等宿主演过场」的窗口里
	/// </summary>
	private bool _waiting_next_stage = false;

	/// <summary>
	/// 关卡参数灌进来（`BattleLevel.configure_flow()` 在 `setup()` 之后调）
	/// </summary>
	public void configure_survival(BattleLevel level_def)
	{
		waves_per_stage = Mathf.Max(level_def.survival_waves_per_stage, 1);
		wave_count = waves_per_stage;
		flags_per_stage = Mathf.Max(Mathf.FloorToInt((float)waves_per_stage / (float)FLAG_WAVE_EVERY), 1);
		flags_required = Mathf.Max(level_def.survival_flags, 0);
		endless = flags_required <= 0;
		survival_stage = 0;
		_waiting_next_stage = false;
		// 原版生存每面旗都只是「大波」，不出 `REANIM_FINAL_WAVE` 大字
		use_final_wave_banner = false;
		Log.Info(string.Format("生存流程：{0} 阶 × {1} 波（每阶 {2} 面旗，共需 {3} 面）",
			endless ? "无限" : "有限", waves_per_stage, flags_per_stage, flags_required));
	}

	/// <summary>
	/// 这一阶清完后是否整关结束（原版 `IsFinalSurvivalStage()`）
	/// </summary>
	public bool is_final_stage()
	{
		if (endless)
			return false;
		return (survival_stage + 1) * flags_per_stage >= flags_required;
	}

	/// <summary>
	/// 当前「已守住」的旗数（原版 `Board::GetSurvivalFlagsCompleted()`）
	///
	/// 原版 = `阶数 × 每阶波数 ÷ 10 + 本阶已发波数 ÷ 10`，并且在本阶刚刷出旗帜波、
	/// 还没打完时先扣掉那一面（`IsFlagWave(mCurrentWave - 1)` 的边界）——
	/// 所以打输在半阶里只记到「整面」的旗，不会把正在打的那阶整段算进去。
	/// </summary>
	public int get_flags_completed()
	{
		var base_flags = (int)((float)(survival_stage * waves_per_stage) / (float)FLAG_WAVE_EVERY);
		var current = wave;
		if (!_waiting_next_stage && phase != Phase.WIN && is_flag_wave(current))
			current = Mathf.Max(current - 1, 0);
		return base_flags + (int)((float)current / (float)FLAG_WAVE_EVERY);
	}

	/// <summary>
	/// 是否卡在阶间过场里（宿主演完 → `start_next_stage()`）
	/// </summary>
	public bool is_waiting_next_stage()
	{
		return _waiting_next_stage;
	}

	/// <summary>
	/// 清场判定：非最终阶只发 `stage_cleared`，最终阶才真正 WIN
	/// </summary>
	public override void notify_battle_cleared()
	{
		if (phase != Phase.BATTLE || !all_waves_are_spawned || _waiting_next_stage)
			return;
		if (is_final_stage())
		{
			base.notify_battle_cleared();
			return;
		}
		_waiting_next_stage = true;
		Log.Info(string.Format("生存流程：第 {0} 阶守住（共 {1} 面旗）", survival_stage + 1, get_flags_completed()));
		EmitSignal(SignalName.stage_cleared, survival_stage, get_flags_completed(), false);
	}

	/// <summary>
	/// 阶间过场结束：进下一阶，重置波号与倒计时（首波仍 18 秒，与原版一致）
	///
	/// 出怪计划在 `next_stage_started` 里重生成（宿主接），所以这里先发信号再继续计时。
	/// </summary>
	public void start_next_stage()
	{
		if (!_waiting_next_stage)
			return;
		_waiting_next_stage = false;
		survival_stage += 1;
		wave = 0;
		all_waves_are_spawned = false;
		_huge_wave_left = 0.0f;
		_final_wave_sound_left = 0.0f;
		_health_to_next_wave = -1;
		_wave_health_start = 0;
		_countdown = FIRST_WAVE_DELAY_SECONDS;
		_countdown_start = _countdown;
		Log.Info(string.Format("生存流程：进入第 {0} 阶（已守 {1} 面旗）", survival_stage + 1, get_flags_completed()));
		EmitSignal(SignalName.next_stage_started, survival_stage, get_flags_completed());
	}

	/// <summary>
	/// 阶间过场期间不数波（场上没有僵尸，等宿主演完再继续）
	/// </summary>
	public override void advance(float delta)
	{
		if (_waiting_next_stage)
			return;
		base.advance(delta);
	}
}
