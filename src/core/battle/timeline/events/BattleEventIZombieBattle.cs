using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 我是僵尸：整段交给宿主（`battle_screen.run_izombie_battle()`）。
///
/// 与 `BattleEventPotBattle` 同一分工：本事件只做「调宿主 + 等它结束」，
/// 脑子 / 植物盘 / 胜负判定 / 无尽轮次都在宿主与 `IzombieDirector` 里。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_izombie_battle.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventIZombieBattle : BattleTimelineEvent
{
	/// <summary>
	/// 无尽模式：吃完 5 颗脑子清场重摆，不判胜
	/// </summary>
	public bool endless = false;

	public override async Task run(Node host)
	{
		if (host is not BattleScreen screen)
		{
			Log.Error("战斗流程事件：宿主没有 run_izombie_battle()，我是僵尸步骤被跳过");
			return;
		}
		if (screen.is_flow_cancelled())
			return;
		// 必须等整关打完（源版 `await host.run_izombie_battle(...)`）：不等就往下走，
		// `BattleEventGain` 会在进关那一帧掉奖杯并把关卡结算掉——「一进去就获胜」。
		await screen.run_izombie_battle(endless);
		// 兜底：导演异常提前返回（脑子没铺出来 / 场景装配失败）时流程还在 BATTLE，
		// 继续陪到分出胜负，别让空场被当成「已通关」。
		await wait_until(host, Callable.From(() =>
		{
			if (!GodotObject.IsInstanceValid(screen) || screen.is_flow_cancelled())
			{
				return true;
			}
			var flow = screen.get_battle_flow();
			return flow == null || flow.is_finished();
		}));
	}
}
