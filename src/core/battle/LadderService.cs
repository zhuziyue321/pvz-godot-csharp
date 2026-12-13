using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 梯子（原版 `Board::AddALadder()` / `GridItemDie()`）：按格记账 + 贴图落地。
///
/// 从 `BattleManager` 的「梯子」区整段外移（`docs/架构/重构路线.md` P1-1）：管理器只留
/// `has_ladder_at()` / `add_ladder()` / `remove_ladder()` 三行转发。爬梯判定仍由
/// `ZombieClimbComponent` 读 `has_ladder_at()`，服务不认识僵尸。
/// </summary>
public partial class LadderService : BattleMode
{
	/// <summary>
	/// 格子 → 梯子（`cell_key(lane, col)` 为键；一格最多一把）
	/// </summary>
	private GodotDictionary _ladders = new GodotDictionary {  };

	/// <summary>
	/// 换关 / 重开：清空记账（节点跟着战场一起释放）
	/// </summary>
	public void clear_all()
	{
		_ladders.Clear();
	}

	/// <summary>
	/// 这一格有没有已经架好的梯子（梯子僵尸放梯前的「该格无梯」判断也走这里）
	/// </summary>
	public bool has_ladder_at(int lane, int col)
	{
		var key = BattleManager.cell_key(lane, col);
		var ladder = _ladders.ContainsKey(key) ? _ladders[key].As<Ladder>() : null;
		return ladder != null && IsInstanceValid(ladder);
	}

	/// <summary>
	/// 在格子上架一把梯子：已经有就返回原来那把。梯子挂在战场层、只做贴图。
	/// </summary>
	public Ladder add_ladder(int lane, int col)
	{
		var key = BattleManager.cell_key(lane, col);
		if (_ladders.ContainsKey(key))
		{
			if (_ladders[key].As<Ladder>() is Ladder existing && IsInstanceValid(existing))
			{
				return existing;
			}
		}
		var at = new Vector2(col * 80.0f, lane * 100.0f + BattleMap.LAWN_YMIN);
		if (manager != null && manager.map != null)
		{
			at = manager.map.grid_to_pixel(col, lane);
		}
		var ladder = new Ladder
		{
			Name = $"Ladder_{lane}_{col}",
		};
		ladder.setup(lane, col, at);
		Node lawn = battlefield();
		if (lawn == null)
		{
			Log.Warn("梯子：战场节点没建好，架不上去");
			return ladder;
		}
		lawn.AddChild(ladder);
		_ladders[key] = ladder;
		return ladder;
	}

	/// <summary>
	/// 拆掉一格上的梯子（原版 `GridItemDie()`）：蹦极抓走该格植物时顺手拆梯
	/// （`Zombie::BungeeStealTarget()` 里的 `GetLadderAt() → GridItemDie()`）
	/// </summary>
	public void remove_ladder(int lane, int col)
	{
		var key = BattleManager.cell_key(lane, col);
		if (!_ladders.ContainsKey(key))
		{
			return;
		}
		if (_ladders[key].As<Ladder>() is Ladder ladder && IsInstanceValid(ladder))
		{
			ladder.QueueFree();
		}
		_ladders.Remove(key);
	}
}
