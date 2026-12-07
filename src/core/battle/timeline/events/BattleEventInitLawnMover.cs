using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 初始化小推车（原版 1-1 开局从左侧把推车开进来）。
///
/// 不阻塞流程：推车自己滚进来，流程接着走「准备…安放…植物」/ 教程（Dream 同口径）。
///
/// 宿主方法名是 `play_lawn_mower_intro`（`mower`，与 `LawnMower` / `BattleManager._create_mowers()`
/// 同名）；这里曾误写成 `play_lawn_mover_intro` 静默跳过，导致车一直停在屏幕外、只在僵尸
/// 进屋兜底时才冲出来。`has_method` 失配不再静默，打一条 warn 方便以后查。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_init_lawn_mover.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventInitLawnMover : BattleTimelineEvent
{
	/// <summary>
	/// 宿主（`battle_screen.gd`）上的方法名
	/// </summary>
	public static readonly StringName HOST_METHOD = "play_lawn_mower_intro";

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.play_lawn_mower_intro();
		else
			Log.Warn("初始化小推车：宿主没有 play_lawn_mower_intro()，车不会入场");
		await wait_seconds(host, 0.0f);
	}
}
