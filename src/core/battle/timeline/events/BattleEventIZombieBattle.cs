using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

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

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_izombie_battle.gd:12");
	}
}
