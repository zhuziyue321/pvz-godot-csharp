using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 蹦极狂欢（原版 `LawnApp::IsBungeeBlitzLevel()`）的共用部分 ——
/// 冒险 5-5 与迷你游戏「蹦蹦舞会」（挑战表下标 33）用的是同一套玩法，只差波数与开场台词。
///
/// 规则照 `../stabledecompile-master/Lawn/Board.cpp`：
///   · 僵尸不从场地右沿走进来，全部由**蹦极僵尸吊到场上**（`Board::SpawnZombieWave()` 的
///     BungeeBlitz 分支 → `BungeeDropZombie()`）；空投格照 `Board::SetupBungeeDrop()`：
///     第 5~9 列 × 全部可用行，每波每格只落一次；
///   · 旗帜波先固定来 5 只**偷植物**的蹦极（`PickZombieWaves()` 的
///     `PutZombieInWave(ZOMBIE_BUNGEE) × 5`，`Board.cpp:773`），非最终旗帜波整波只有这 5 只；
///   · 出怪点数 ×2（`Board.cpp:847`）；首波 2 秒、传送带 2 秒来第一张
///     （`Challenge::StartLevel()` 的 `mZombieCountDown = 200` / `mConveyorBeltCounter = 200`）。
///
/// 两个关卡的差异（波数 / 场景布置 / 开场台词）留在各自脚本：
/// 冒险 5-5 见 `Adventure0505`，迷你游戏见 `MinigameBungeeBlitz`。
/// </summary>
public partial class BungeeBlitzLevel : BattleLevel
{
	/// <summary>
	/// 蹦极僵尸（空投者 / 旗帜波偷植物者）
	/// </summary>
	public static readonly StringName BUNGEE_ID = "pvz:bungee";

	/// <summary>
	/// 每个旗帜波固定来几只偷植物的蹦极（原版 `Board.cpp` 的 `for (int _i = 0; _i &lt; 5; _i++)`）
	/// </summary>
	public const int FLAG_BUNGEE_COUNT = 5;

	/// <summary>
	/// 空投格：第 5~9 列（原版 `SetupBungeeDrop()` 的 `aGridX = 4 .. MAX_GRID_SIZE_X - 1`）
	/// </summary>
	public const int DROP_FIRST_COL = 4;

	public const int DROP_LAST_COL = 8;

	/// <summary>
	/// 本波还能空投的格（`Vector2i(x = 列, y = 行)`）；每波取完就重铺
	/// </summary>
	private Godot.Collections.Array<Vector2I> _drop_cells = new Godot.Collections.Array<Vector2I> {  };

	/// <summary>
	/// 本波进场：常规僵尸全部由蹦极吊下来；旗帜波另加 5 只偷植物的蹦极
	///
	/// 「出哪些僵尸」仍由 `ZombieWaves` / 预生成表决定，这里只换进场方式；
	/// 空投的僵尸与蹦极同帧生成，落地才放开（见 `ZombieBungeeComponent.setup_drop()`）。
	/// </summary>
	public override Godot.Collections.Array<Zombie> spawn_wave_zombies(ZombieSpawner spawner, Godot.Collections.Array<StringName> zombie_ids, int wave, bool is_flag)
	{
		var manager = spawner.manager;
		if (manager == null || !GodotObject.IsInstanceValid(manager))
			return spawner.spawn_wave(zombie_ids, wave, is_flag);
		int total = get_wave_count(manager.round_index);
		var spawned = new Godot.Collections.Array<Zombie>();
		if (is_flag)
		{
			var thieves = new Godot.Collections.Array<StringName>();
			for (int index = 0; index < FLAG_BUNGEE_COUNT; index++)
				thieves.Add(BUNGEE_ID);
			spawned.AddRange(spawner.spawn_wave(thieves, wave, true));
			if (wave < total)
			{
				// 非最终旗帜波：原版塞完 5 只就 `continue`，整波没有常规僵尸
				Log.Info($"{display_name}：第 {wave} 波旗帜波只来 {FLAG_BUNGEE_COUNT} 只偷植物的蹦极");
				return spawned;
			}
		}
		_drop_cells.Clear();
		foreach (StringName zombie_id in zombie_ids)
		{
			var carried = _drop_zombie(manager, zombie_id, wave);
			if (carried != null)
				spawned.Add(carried);
			else
				// 格子耗尽 / 蹦极建不出来：宁可普通进场，也不要本波少一只
				spawned.AddRange(spawner.spawn_wave(new Godot.Collections.Array<StringName> { zombie_id }, wave, false));
		}
		return spawned;
	}

	#region 空投

	/// <summary>
	/// 把一只僵尸连同一只空投蹦极放到同一格（原版 `Zombie::BungeeDropZombie()`）
	/// </summary>
	public Zombie _drop_zombie(BattleManager manager, StringName zombie_id, int wave)
	{
		var cell = _take_drop_cell(manager);
		if (cell.X < 0)
		{
			Log.Warn($"{display_name}：这一波没有空投格了，{zombie_id} 改为普通进场");
			return null;
		}
		int lane = cell.Y;
		var carried = manager.spawn_zombie(zombie_id, lane, 0.0f, wave);
		if (carried == null)
			return null;
		// 落地前不画、不走、不啃（原版 `HEIGHT_GETTING_BUNGEE_DROPPED`）
		carried.Visible = false;
		carried.set_motion_hold(true);
		carried.set_eat_blocked(true);
		var bungee = manager.spawn_zombie(BUNGEE_ID, lane, 0.0f, wave);
		if (bungee == null || bungee.bungee == null)
		{
			_release_without_bungee(manager, carried, cell);
			return carried;
		}
		bungee.bungee.setup_drop(carried, cell);
		return carried;
	}

	/// <summary>
	/// 取一个本波还没用过的空投格（原版 `SetupBungeeDrop()` + 权重取后置 1 的口径）
	/// </summary>
	public Vector2I _take_drop_cell(BattleManager manager)
	{
		if (_drop_cells.Count == 0)
			_fill_drop_cells(manager);
		if (_drop_cells.Count == 0)
			return new Vector2I(-1, -1);
		int index = (int)(GD.Randi() % (uint)_drop_cells.Count);
		Vector2I cell = _drop_cells[index];
		_drop_cells.RemoveAt(index);
		return cell;
	}

	/// <summary>
	/// 铺满本波的候选空投格：第 5~9 列 × 全部可用行
	/// </summary>
	public void _fill_drop_cells(BattleManager manager)
	{
		_drop_cells.Clear();
		var map = manager.get_map();
		for (int col = DROP_FIRST_COL; col <= DROP_LAST_COL; col++)
		{
			for (int lane = 0; lane < manager.get_row_count(); lane++)
			{
				if (map != null && !map.can_use_row(lane))
					continue;
				_drop_cells.Add(new Vector2I(col, lane));
			}
		}
	}

	/// <summary>
	/// 蹦极没建出来（模组删了类型 / 场次关闭）时的兜底：僵尸直接落在目标格并开走
	/// </summary>
	public void _release_without_bungee(BattleManager manager, Zombie carried, Vector2I cell)
	{
		var map = manager.get_map();
		if (map != null)
		{
			float drop_x = map.get_cell_center(cell.X, cell.Y).X - ZombieBungeeComponent.DROP_X_OFFSET;
			carried.Position = new Vector2(drop_x, map.get_zombie_y(drop_x, cell.Y));
		}
		carried.set_cell(cell.Y);
		carried.Visible = true;
		carried.set_motion_hold(false);
		carried.set_eat_blocked(false);
		if (carried.shadow != null)
			carried.shadow.Visible = true;
		carried.play_walk(0.0f);
	}

	#endregion
}
