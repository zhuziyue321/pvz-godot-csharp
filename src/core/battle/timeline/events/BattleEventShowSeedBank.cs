using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 卡槽 / 传送带整条从屏幕上方落下（原版 `CutScene::AnimateBoard()` 的
/// `TimeSeedBankOnStart ~ TimeSeedBankOnEnd`：250 tick、`CURVE_EASE_IN_OUT`）。
///
/// 选卡关不用写这一步：`choose_card()` 里卡槽与选卡面板同一拍进场（`begin_choose_card()`）。
/// **传送带 / 预选卡关要自己排**：1-5 是铲子教学结束、小推车之前那一拍，
/// 迷你保龄球是进关第一拍。
///
/// 幂等：已经落过就不再动（`BattleHud.is_seed_bank_revealed()`）。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_show_seed_bank.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventShowSeedBank : BattleTimelineEvent
{
	public static readonly StringName HOST_METHOD = "show_seed_bank";

	public override async Task run(Node host)
	{
		if (host is not BattleScreen screen)
		{
			Log.Warn("卡槽落下：宿主没有 show_seed_bank()，卡槽不会出现");
			return;
		}
		// 宿主返回「滑到位还要多久」，流程在这里停一下再走下一步（原版小推车排在落位之后）
		var hold = screen.show_seed_bank();
		await wait_seconds(host, hold);	}
}
