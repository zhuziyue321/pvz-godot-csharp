using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 砸罐子：摆罐 / 打完整关（原版 `Challenge::ScaryPotterPopulate()` + `PuzzlePhaseComplete()`）
///
/// 两种用法：
///   · [member spawn_index] &gt;= 0：只摆第 N 批罐子（进关就摆第一批，戴夫开场时看得见）；
///   · 否则：开打 → 一批批等到「罐空 + 无活僵尸」→ 批间清场 / 戴夫台词 / 摆下一批
///     → 最后一批清完判胜（原版 `PuzzleNextStageClear()` 与 2700 / 2800 两段台词的时序）。
///
/// 罐子内容 / 列数 / 提示罐都在 [member batches] 里，台词在 [member dialogs] 里
/// （第 i 项 = 第 i 批清完后、第 i+1 批摆出前的那段）。
///
/// 本关不走波次：`BattleLevel.configure_flow()` 已经把 `flow.spawn_waves` 关掉，
/// 这里只负责 `start_battle()` / `finish_battle()` 两个拍子。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_pot_battle.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventPotBattle : BattleTimelineEvent
{
	/// <summary>
	/// &gt;= 0：只摆这一批（不开始战斗）
	/// </summary>
	public int spawn_index = -1;

	/// <summary>
	/// 每批配置（见 `ScaryPotDirector`）
	/// </summary>
	public GodotArray batches = new GodotArray {  };

	/// <summary>
	/// 批间戴夫台词（每项 = `dave_dialog()` 的台词数组）
	/// </summary>
	public GodotArray dialogs = new GodotArray {  };

	/// <summary>
	/// 无尽砸罐子：一轮清完不判胜，清场后按 `BattleLevel.get_pot_stage()` 再摆下一轮
	/// </summary>
	public bool endless = false;

	public override async Task run(Node host)
	{
		if (host is not BattleScreen screen)
			return;
		// 只摆第 N 批（进关就摆第一批，戴夫开场时看得见）
		if (spawn_index >= 0)
		{
			screen.spawn_pot_batch(spawn_index, batches);
			return;
		}
		// 必须等整关打完（源版 `await host.run_pot_battle(...)`）：不等就往下走，
		// 结算会立刻在进关那一拍开出（表现为「一进关就通关」）
		await screen.run_pot_battle(batches, dialogs, endless);
	}
}
