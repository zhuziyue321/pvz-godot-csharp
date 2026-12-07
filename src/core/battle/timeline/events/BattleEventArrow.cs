using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 教程箭头：指向卡槽里的某张卡 / 场上一颗阳光 / 卡槽右边的铲子 / 一块能种的草地 /
/// 草坪上第一株植物 / 收起。
///
/// 只发指令，不自己找节点 —— 目标解析与每帧跟随都在 `battle_screen.point_tutorial_arrow()`，
/// 关卡脚本只写「指哪」。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_arrow.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventArrow : BattleTimelineEvent
{
	public enum Target
	{
		NONE,
		CARD,
		SUN,
		SHOVEL,
		LAWN,
		PLANT,
	}

	/// <summary>
	/// 指向目标
	/// </summary>
	public Target target = Target.NONE;

	/// <summary>
	/// CARD 目标要指的植物 id（如 `pvz:peashooter`）
	/// </summary>
	public StringName plant_id = "";

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.point_tutorial_arrow((int)target, plant_id);
		await wait_seconds(host, 0.0f);
	}
}
