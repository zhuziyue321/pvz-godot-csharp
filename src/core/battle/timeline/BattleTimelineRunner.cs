using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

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
		if (level == null)
		{
			Log.Error("战斗流程：关卡定义为空，流程没有启动");
			return;
		}
		if (host == null || !GodotObject.IsInstanceValid(host))
		{
			Log.Error("战斗流程：宿主不可用，流程没有启动");
			return;
		}
		_run_id += 1;
		var my_run = _run_id;
		// 先注入宿主：关卡脚本自排流程时直接调单步方法（`preview_zombie()` 等），
		// 不用每关自己写 `_host = host`
		level.bind_host(host);
		// 后台跑：调用方（宿主 `_run_level_flow()`）不等流程结束
		_ = _run_flow_async(level, host, my_run);
	}

	/// <summary>
	/// `run()` 的后台部分：await 完整条流程再兜底收尾
	/// </summary>
	private async Task _run_flow_async(BattleLevel level, Node host, int my_run)
	{
		try
		{
			await level.run_flow(host);
		}
		catch (Exception error)
		{
			// 关卡脚本内部异常不能静默吞掉：打出来，流程按「跑完」处理（兜底收尾照走）
			Log.Error("战斗流程：关卡流程抛异常 —— " + error.Message);
		}
		if (my_run != _run_id)
			return;
		if (host == null || !GodotObject.IsInstanceValid(host))
			return;
		// 玩家中途退出（切场景）：流程被取消，不结算、不弹面板
		if (host.HasMethod("is_flow_cancelled") && host.Call("is_flow_cancelled").AsBool())
			return;
		// 流程跑完 = 本关收尾（`gain` 事件已经结算过时，宿主内部幂等，不会弹两次）
		if (host.HasMethod("finish_level"))
			host.Call("finish_level");
	}

	/// <summary>
	/// 终止当前这一轮流程（场景切换 / 放弃关卡时调用；旧协程醒来会自己退出）
	/// </summary>
	public void stop()
	{
		_run_id += 1;
	}
}
