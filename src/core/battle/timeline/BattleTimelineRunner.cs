using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 关卡流程驱动器（Dream `LevelTimelineManager` 的同构物，见 `../Dream/src/managers/level_timeline_manager.gd`）。
///
/// **流程写在关卡脚本里**：本类只做三件事 ——
///   1. 注入宿主后 `await level.run_flow(host)`；
///   2. 流程跑完兜底收尾（正常流程已在 `gain` 里结算，这里只保证「跑完一定有结果」）；
///   3. 重入保护：新一轮 `run()` 会让旧的那次在下一个 await 点自己退出。
///
/// 关卡脚本不需要知道自己被谁驱动：`run_flow()` 只靠宿主提供的原子能力
/// （造流程 / 面板 / 结算），事件脚本负责每一步的等待条件。
///
/// 移植自 `src/core/battle/timeline/battle_timeline_runner.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleTimelineRunner : RefCounted
{
	/// <summary>
	/// 本次执行的代号：每跑一次自增，旧的那次醒来发现代号变了就直接退出
	/// （玩家连续重进 / 多轮切关时，上一轮流程可能还挂在某个 await 上）
	/// </summary>
	private int _run_id = 0;

	/// <summary>
	/// 跑一遍关卡流程；调用方不必 await（与 Dream 的 `run_timeline()` 一样是后台协程）
	/// </summary>
	public void run(BattleLevel level, Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/battle_timeline_runner.gd:19");
	}

	/// <summary>
	/// 终止当前这一轮流程（场景切换 / 放弃关卡时调用；旧协程醒来会自己退出）
	/// </summary>
	public void stop()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/battle_timeline_runner.gd:45");
	}
}
