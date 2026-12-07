using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 只把铲子单独画出来：卡槽栏继续藏在屏幕上方，玩家操作仍然锁着。
///
/// 原版 1-5 一进关 HUD 上就有铲子（`Board::DrawShovel()` 跟着关卡等级走），
/// 但过场里板子是锁的、卡槽也没落下；所以这里只动「独立显示」这一个开关。
/// 关卡脚本用 `reveal_shovel()`；真正放玩家动手仍走 `allow_operation(false)`。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_reveal_shovel.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventRevealShovel : BattleTimelineEvent
{
	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.reveal_shovel();
		await wait_seconds(host, 0.0f);
	}
}
