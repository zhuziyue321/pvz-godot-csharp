using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 开战：把 `battle_flow` 表里的战斗段跑起来，直到分出胜负。
///
/// 与 Dream `LevelTimelineEventStartBattle` 的分工一致：
///   · 本事件只负责「把这一段打完」；
///   · 波数 / 首波 / 出怪节奏归 `BattleFlow`（由关卡参数灌进去）；
///   · 胜负只落状态，不结算 —— 结算由流程末尾的 `gain` 事件做。
///
/// 三个参数是关卡脚本 `start_battle()` 的**可选覆盖**（不传就用 `_init()` 的字段）：
/// 开打前一刻才应用，`BattleFlow` 会重新 `setup()`、出怪计划重生成，所以预览过场用的
/// 仍是 `_init()` 那一份、战斗段用覆盖后的这一份。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_start_battle.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventStartBattle : BattleTimelineEvent
{
	/// <summary>
	/// 首周目波数；-1 = 用 `BattleLevel.wave_count`
	/// </summary>
	public int wave_count = -1;

	/// <summary>
	/// 本关允许出怪；空 = 用 `BattleLevel.allowed_zombies`
	/// </summary>
	public Godot.Collections.Array<StringName> allowed_zombies = new Godot.Collections.Array<StringName> {  };

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_start_battle.gd:20");
	}
}
