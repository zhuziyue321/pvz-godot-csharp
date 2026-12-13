using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 钉耙（原版 `Board::PlaceRake()`）：随机一条普通行（第 7 列）摆一把，泳池行 / 第 5 行不摆。
///
/// 从 `BattleManager` 的「钉耙」区整段外移（`docs/架构/重构路线.md` P1-1）：管理器只留
/// `place_rake()` / `get_rake()` 两行转发，文件里不再出现钉耙逻辑。
///
/// 库存扣减与落盘由宿主（`BattleScreen`）在 `place_rake()` 返回 true 之后做，
/// 这样「本关没地方摆」时不会白扣一把。
/// </summary>
public partial class RakeService : BattleMode
{
	private Rake _rake = null;

	private bool _rake_placed = false;

	/// <summary>
	/// 装配：清掉上一场的钉耙记录（换关 / 重开都走这里）
	/// </summary>
	public override bool setup_mode(BattleManager battle_manager, BattleLevel level_def, Node host_node = null)
	{
		if (!base.setup_mode(battle_manager, level_def, host_node))
		{
			return false;
		}
		_rake = null;
		_rake_placed = false;
		return true;
	}

	/// <summary>
	/// 摆一把钉耙（原版 `Board::PlaceRake()`）：返回是否真的摆出来
	/// </summary>
	public bool place_rake()
	{
		if (manager == null || manager.is_closing() || manager.map == null || _rake_placed)
		{
			return false;
		}
		// 原版 `StageHasZombieWalkInFromRight()` 为假的关不摆：打僵尸是墓碑放怪，不是从右边走进来
		if (level != null && level.is_whack_a_zombie)
		{
			return false;
		}
		var candidates = new List<int>();
		for (var lane = 0; lane < rows(); lane++)
		{
			if (lane == 5 || manager.map.is_pool_row(lane) || !manager.map.can_use_row(lane))
			{
				continue;
			}
			candidates.Add(lane);
		}
		if (candidates.Count == 0)
		{
			return false;
		}
		var chosen_lane = candidates[manager.get_spawn_rng().RandiRange(0, candidates.Count - 1)];
		var rake = new Rake
		{
			Name = "Rake",
		};
		rake.setup(manager, chosen_lane);
		Node lawn = battlefield();
		if (lawn == null)
		{
			Log.Warn("钉耙：战场节点没建好，摆不出去");
			return false;
		}
		lawn.AddChild(rake);
		rake.removed += () => _on_rake_removed(rake);
		_rake = rake;
		_rake_placed = true;
		Log.Info($"战斗管理器：钉耙就位（行 {chosen_lane} / 列 {Rake.COL}）");
		return true;
	}

	/// <summary>
	/// 本场还摆着的钉耙（没摆 / 已消失返回 null）
	/// </summary>
	public Rake get_rake()
	{
		return IsInstanceValid(_rake) ? _rake : null;
	}

	public void _on_rake_removed(Rake rake)
	{
		if (_rake == rake)
		{
			_rake = null;
		}
	}
}
