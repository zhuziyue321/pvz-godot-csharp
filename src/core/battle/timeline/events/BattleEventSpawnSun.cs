using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 教程专属：单独掉一颗阳光给玩家收（不是天降阳光的节拍器）。
///
/// 原版 1-1 教学里戴夫说「收集阳光」时当场掉一颗，与 `SkySunSpawner` 的常规节拍无关。
/// 这里复用同一套阳光实体与入账链路，只是把「什么时候掉、掉在哪」交给关卡脚本。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_spawn_sun.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSpawnSun : BattleTimelineEvent
{
	/// <summary>
	/// 落点（原版 800x600 板坐标；缺省落在中间偏上，箭头好指）
	/// </summary>
	public Vector2 position = new Vector2(360.0f, 210.0f);

	/// <summary>
	/// 面值（原版 COIN_SUN = 25）
	/// </summary>
	public int value = 25;

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.spawn_tutorial_sun(position, value);
		await wait_seconds(host, 0.0f);
	}
}
