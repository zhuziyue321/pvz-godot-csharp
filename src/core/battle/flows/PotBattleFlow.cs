using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 砸罐子（花瓶终结者 / 冒险 4-5 那套罐子玩法）的标准流程（`pvz:pot`）。
///
/// 顺序照 `ScaryPotterLevel.run_flow()`：
///   摆第一批罐子 →（可选戴夫台词）→ 设卡槽 → 砸完整关 → 结算。
/// 罐子配置（`pot.batches` / `pot.dialogs` / `pot.endless`）由 `JsonBattleLevel` 读进
/// `pot_batches` / `pot_batch_dialogs` / `is_pot_endless`，流程只按关卡字段走，不重复解析。
/// </summary>
public partial class PotBattleFlow : StandardBattleFlow
{
	protected override async Task run_steps(BattleLevel level, Node host)
	{
		await level.spawn_pots(0);
		await play_dave_intro(level);
		await level.set_seed_bank();
		await level.pot_battle();
		await level.gain();
	}
}
