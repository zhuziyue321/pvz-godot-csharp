using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 装配 / 重配传送带卡槽（原版 `mSeedBank` 的传送带分支：卡池 + 权重 + 开局已有的卡）。
///
/// 三个参数留空 = 用关卡 `_init()` 里配的 `conveyor_cards` / `conveyor_weights` /
/// `conveyor_initial_cards`；想在同一关的不同周目 / 不同波段换卡池，就在流程里显式传。
/// 装配完传送带仍是**停着**的（`SeedBank.conveyor_paused = true`），要走得再 `start_conveyor()`。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_setup_conveyor.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSetupConveyor : BattleTimelineEvent
{
	public static readonly StringName HOST_METHOD = "setup_conveyor";

	/// <summary>
	/// 卡池（`card` 表 id）；空 = 关卡字段
	/// </summary>
	public Godot.Collections.Array<StringName> cards = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 抽卡权重（每项 `{card: StringName, weight: int}`）；空 = 关卡字段
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> weights = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 开局已有的卡；空 = 关卡字段
	/// </summary>
	public Godot.Collections.Array<StringName> initial_cards = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 开转后第一张卡的间隔（秒）；-1 = 关卡字段（`conveyor_initial_delay`）
	/// </summary>
	public float initial_delay = -1.0f;

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_setup_conveyor.gd:21");
	}
}
