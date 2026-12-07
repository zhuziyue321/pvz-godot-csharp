using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 流程中途直接摆植物（原版 `Board::NewPlant()`）：不花阳光、不经过卡槽。
///
/// 目前没有关卡用它：1-5 那 3 株豌豆射手是「进关就在」的，写在 `BattleLevel.initial_plants` 里、
/// 由宿主装配完就摆（见 `battle_screen._apply_initial_plants()`）。本条只留给「流程走到某一步
/// 才补种」的关（砸罐子摆障碍 / 屋顶铺花盆）。事件只带「摆哪几格」，建植物 / 占格 / 入树都归
/// `BattleManager.spawn_plant_at()`。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_spawn_plant.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSpawnPlant : BattleTimelineEvent
{
	/// <summary>
	/// 植物 id（`plant` 表，如 `pvz:peashooter`）
	/// </summary>
	public StringName plant_id = "";

	/// <summary>
	/// 格子列表（`Vector2i(x = 列, y = 行)`，与 `BattleMap.get_cell_at()` 同序）
	/// </summary>
	public Godot.Collections.Array<Vector2I> cells = new Godot.Collections.Array<Vector2I> {  };

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.spawn_system_plants(plant_id, cells);
		await wait_seconds(host, 0.0f);
	}
}
