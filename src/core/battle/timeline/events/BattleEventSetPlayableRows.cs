using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 设定本关能种 / 能出怪的行（原版前四关逐关铺草皮：1-1 只中间一行）。
///
/// 排在 `run_flow()` 的最前面（原版这层是进关静态画面），空表 = 全部行。
/// 二周目起宿主整份忽略（`IsFirstTimeAdventureMode()` 只覆盖首周目前四关）。
/// 种植校验 / 出怪选行 / 小推车都读这一份（`BattleMap.can_use_row()`），别再另写一张表。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_set_playable_rows.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSetPlayableRows : BattleTimelineEvent
{
	/// <summary>
	/// 能用的行号（0 起算）
	/// </summary>
	public Godot.Collections.Array<int> rows = new Godot.Collections.Array<int> {  };

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.set_playable_rows(BattleLevel.ToVariantArray(rows));
		await wait_seconds(host, 0.0f);
	}
}
