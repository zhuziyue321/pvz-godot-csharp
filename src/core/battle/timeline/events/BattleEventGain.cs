using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 结算：本关通关战利品 + 收尾（Dream `LevelScriptBase.gain()` 的同构物）。
///
/// 顺序照原版 `Board::FadeOutLevel()` → `LawnApp::CheckForGameEnd()`：
///   1. 胜利后先把**本关战利品**掉在草坪上（`battle_screen.gain_level_loot()`）；
///   2. 等玩家点开、战利品飞向棋盘中心、棋盘淡出（含推车换钱）；
///   3. 再交给宿主 `finish_level()` 结算（推进存档 / 弹结算面板）。
///
/// 战利品名字是关卡脚本 `complete_loot` 给的那个（`sunflower_seed_packet` / `shovel` / …，
/// 见 `LootRegistry`）；它只是**显式覆盖**，空串 = 按 `LootAwards` 的关卡表算。
/// 重打 / 挑战 / 里程碑那几支由宿主 `_pick_level_loot()` 判（规则见 `模块/战利品.md` §3）。
/// 失败时整步空转：失败面板由宿主在战斗段结束后弹，流程不往「胜利收尾」走。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_gain.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventGain : BattleTimelineEvent
{
	public string loot = "";

	public override async Task run(Node host)
	{
		if (host is not BattleScreen screen)
			return;
		// 失败时整步空转：失败面板由宿主在战斗段结束后弹，流程不往「胜利收尾」走
		if (screen.is_level_failed())
			return;
		screen.gain_level_loot(loot);
		if (!GodotObject.IsInstanceValid(host) || !host.IsInsideTree())
			return;
		if (screen.is_flow_cancelled())
			return;
		screen.finish_level();	}
}
