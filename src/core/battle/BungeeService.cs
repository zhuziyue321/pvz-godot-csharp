using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 蹦极僵尸选目标 / 抓植物（原版 `Zombie::PickBungeeZombieTarget()` / `BungeeStealTarget()`）。
///
/// 从 `BattleManager` 的「蹦极僵尸」区整段外移（`docs/架构/重构路线.md` P1-1）：管理器只留
/// `pick_bungee_target()` / `take_plant_for_bungee()` / `return_plant_from_bungee()` 三行转发。
/// 组件侧仍走 `IZombieBungeeHost` 的三个注入服务，不认识本类。
/// </summary>
public partial class BungeeService : BattleMode
{
	/// <summary>
	/// 蹦极选目标格：有植物的格权重 10000、空格 1；墓碑 / 已解除土地 / 咬咬碑 / 玉米加农炮不选；
	/// 别的蹦极已经盯上的格不重复选。没格可选返回 `(-1, -1)`。
	///
	/// [param excluded] 调用方额外排除的格（一般不用）。
	/// [param column] 只在这一列里挑（-1 = 全盘）；僵王 `BossBungeeSpawn()` 的
	/// `PickBungeeZombieTarget(mTargetCol + i)` 就是按列挑。
	/// </summary>
	public Vector2I pick_bungee_target(GodotArray excluded = null, int column = -1)
	{
		if (manager == null)
		{
			return new Vector2I(-1, -1);
		}
		var excluded_cells = excluded ?? new GodotArray();
		var taken = new GodotDictionary();
		foreach (var zombie in manager.get_zombies())
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (zombie.bungee != null && zombie.bungee.has_target())
			{
				taken[zombie.bungee.target_cell] = true;
			}
		}
		var cells = new System.Collections.Generic.List<Vector2I>();
		var weights = new System.Collections.Generic.List<int>();
		var total = 0;
		// 原版 `CountBungeesTargetingSunFlowers() == CountSunFlowers() - 1` 时本次不许再选产阳光植物
		// （最后一只向日葵留给地面僵尸，别被蹦极全偷光）
		bool allow_sunflower = _count_bungees_on_sun_plants() != _count_sun_plants() - 1;
		for (var lane = 0; lane < rows(); lane++)
		{
			if (manager.map != null && !manager.map.can_use_row(lane))
			{
				continue;
			}
			for (var col = 0; col < BattleManager.PLANT_COLUMNS; col++)
			{
				if (column >= 0 && col != column)
				{
					continue;
				}
				var cell = new Vector2I(col, lane);
				if (taken.ContainsKey(cell) || excluded_cells.Contains(cell))
				{
					continue;
				}
				if (manager.get_grave_at(lane, col) != null)
				{
					continue;
				}
				var weight = 1;
				var plant = manager.get_bungee_plant_at(lane, col);
				if (plant != null)
				{
					if (!allow_sunflower && _makes_sun(plant))
					{
						continue;
					}
					if (plant.definition != null && (plant.definition.id == BattleManager.GRAVE_BUSTER_ID
						|| plant.definition.id == "pvz:cob_cannon"))
					{
						continue;
					}
					weight = 10000;
				}
				cells.Add(cell);
				weights.Add(weight);
				total += weight;
			}
		}
		if (cells.Count == 0 || total <= 0)
		{
			return new Vector2I(-1, -1);
		}
		var roll = (int)(GD.Randi() % (uint)total);
		for (var index = 0; index < cells.Count; index++)
		{
			roll -= weights[index];
			if (roll < 0)
			{
				return cells[index];
			}
		}
		return cells[cells.Count - 1];
	}

	/// <summary>
	/// 原版 `Plant::MakesSun()`：向日葵 / 双子向日葵 / 阳光菇
	/// </summary>
	public static bool _makes_sun(Plant plant)
	{
		if (plant == null || plant.definition == null)
		{
			return false;
		}
		string id = plant.definition.id;
		return id == "pvz:sunflower" || id == "pvz:twin_sunflower" || id == "pvz:sun_shroom";
	}

	/// <summary>
	/// 原版 `Board::CountSunFlowers()`：场上还活着的产阳光植物数
	/// </summary>
	public int _count_sun_plants()
	{
		int count = 0;
		if (manager == null)
		{
			return count;
		}
		foreach (var plant in manager.get_plants())
		{
			if (plant != null && plant.is_alive() && _makes_sun(plant))
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 原版 `CountBungeesTargetingSunFlowers()`：已经瞄着产阳光植物的蹦极数
	/// </summary>
	public int _count_bungees_on_sun_plants()
	{
		int count = 0;
		if (manager == null)
		{
			return count;
		}
		foreach (var zombie in manager.get_zombies())
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (zombie.bungee == null || !zombie.bungee.has_target())
			{
				continue;
			}
			Vector2I cell = zombie.bungee.target_cell;
			if (cell.X < 0 || cell.Y < 0)
			{
				continue;
			}
			if (_makes_sun(manager.get_plant_at(cell.Y, cell.X)))
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 蹦极把一格最上面的植物「拎起来」：从棋盘除名（`plant_removed` 照发、原因 `bungee`）、
	/// 让它整棵停摆、拆该格梯子，节点交给蹦极抱着摆位置；真正销毁在升空末尾。
	/// 花盆 / 莲叶垫底那一层留下。
	/// </summary>
	public Plant take_plant_for_bungee(int lane, int col)
	{
		if (manager == null)
		{
			return null;
		}
		var plant = manager.get_bungee_plant_at(lane, col);
		if (plant == null)
		{
			return null;
		}
		string stolen_id = plant.definition != null ? plant.definition.id : "";
		bool had_pumpkin = false;
		foreach (var other in manager.get_plants_at(lane, col))
		{
			if (other != null && other.is_alive() && other.definition != null
				&& other.definition.id == "pvz:pumpkin")
			{
				had_pumpkin = true;
				break;
			}
		}
		// 原版 `BungeeStealTarget()`：抓走这一格的植物时，先把该格的梯子拆掉
		manager.remove_ladder(lane, col);
		plant.set_death_cause("bungee");
		plant.begin_bungee_carry();
		// 只除名，不走 `die()`：节点要留着被蹦极抱着升空
		manager._on_plant_removed(plant);
		Log.Info($"战斗管理器：蹦极拎起 ({lane}, {col}) 的 {plant.id}");
		// 原版 `BungeeLiftTarget()`：香蒲被拎走、格子里还套着南瓜 → 水下补一片荷叶
		if (stolen_id == "pvz:cattail" && had_pumpkin)
		{
			manager.spawn_plant_at("pvz:lily_pad", lane, col);
		}
		return plant;
	}

	/// <summary>
	/// 蹦极没抓成（「刚抓住、还没抬起来」那段被打死）把植物放回格子：
	/// 原版 `BungeeDropPlant()` 的 `GETTING_GRABBED_BY_BUNGEE → NOT_ON_BUNGEE`
	/// </summary>
	public void return_plant_from_bungee(Plant plant)
	{
		if (manager == null || plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		plant.end_bungee_carry();
		manager.relist_plant(plant);
		Log.Info($"战斗管理器：蹦极没抓走 ({plant.lane}, {plant.col}) 的 {plant.id}，放回原位");
	}
}
