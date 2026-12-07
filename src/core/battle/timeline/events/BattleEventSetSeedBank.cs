using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 设置卡槽：**不弹选卡界面**的关（原版首周目 1-1~1-7）按关卡卡组直接把卡槽填好，
/// 并让卡槽条从屏幕上方落下。
///
/// 原版这两件事分在两头：`Board::InitLevel()` 的「卡槽错误的关卡」分支按
/// `GetNumSeedsInBank()`（= min(卡槽上限, 已解锁植物数)）依次填前 N 种植物；
/// `CutScene::AnimateBoard()` 再把 `TimeSeedBankOnStart ~ End`（0.25 秒）整体后移到
/// `aTimePrepareEnd` 那一拍（铺草皮 / 镜头归位之后）才落下。本作合成一步，
/// 关卡脚本一行 `await set_seed_bank()` 就演完。
///
/// 与 `BattleEventShowSeedBank` 的区别：那一步只让**已经填好的**卡槽落下
/// （传送带 / 1-5 用），本步还会按 [member cards] / 关卡卡组重填卡槽内容。
///
/// 能不能选卡不在这里判：首周目 1-1~1-7 的关卡脚本直接写 `await set_seed_bank()`，
/// 1-8 及以后写 `await choose_card()` —— 一周目 / 二周目各有一份脚本，脚本里不写周目分支
/// （见 `BattleLevel.uses_seed_chooser()`）。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_set_seed_bank.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSetSeedBank : BattleTimelineEvent
{
	public static readonly StringName HOST_METHOD = "set_seed_bank";

	/// <summary>
	/// 要放进卡槽的卡（`card` 表 id）；空 = 关卡 `starting_cards` / 解锁进度（`get_starting_cards()`）
	/// </summary>
	public Godot.Collections.Array<StringName> cards = new Godot.Collections.Array<StringName> {  };

	public override async Task run(Node host)
	{
		if (host is not BattleScreen screen)
		{
			Log.Warn("设置卡槽：宿主没有 set_seed_bank()，卡槽不会出现");
			return;
		}
		// 宿主返回「卡槽滑到位还要多久」，流程在这里停一下再走下一步（原版小推车排在落位之后）
		var hold = screen.set_seed_bank(cards);
		await wait_seconds(host, hold);	}
}
