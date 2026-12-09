using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 我是僵尸（僵尸卡 / 吃脑子）的标准流程（`pvz:izombie`）。
///
/// 顺序照 `IzombieLevel.run_flow()`：
///   设卡槽（僵尸卡）→（可选戴夫台词）→ 我是僵尸整段 → 非无尽关结算。
/// 无尽关一轮吃完不结算（`izombie_battle()` 的宿主协程自己续下一轮），
/// 与 `IzombieLevel.run_flow()` 同一个口径。
/// </summary>
public partial class IzombieBattleFlow : StandardBattleFlow
{
	protected override async Task run_steps(BattleLevel level, Node host)
	{
		await level.set_seed_bank();
		await play_dave_intro(level);
		await level.izombie_battle();
		if (!level.is_izombie_endless)
			await level.gain();
	}
}
