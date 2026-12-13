using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 墓碑（原版 `Board::AddGraveStones()` / `SpawnZombiesFromGraves()` / `PickGraveRisingZombieType()`）。
///
/// 从 `BattleManager` 的「墓碑（夜晚关）」区整段外移（`docs/架构/重构路线.md` P1-1）：
/// 管理器只留 `spawn_graves()` / `get_graves()` 等转发与波次计时（`_grave_rise_left`），
/// 墓碑记账（`_graves`）、特殊碑、上浮入口（墓碑 / 水池 / 天降 / 蹦极空投）都在这里。
///
/// 边界：`spawn_zombie()` / `_admit_zombie()` 是波次通用出怪机，仍留在 Manager；
/// 这里只负责「想办法把僵尸放到某个格子上」。
/// </summary>
public partial class GraveService : BattleMode
{
	/// <summary>
	/// 格子 → 墓碑（`BattleManager.cell_key(lane, col)` 为键；一格最多一座）
	/// </summary>
	private GodotDictionary _graves = new GodotDictionary {  };

	/// <summary>
	/// 本场被咬咬碑啃掉的墓碑数（原版 `Board::mGravesCleared`，成就用；本作只留计数）
	/// </summary>
	public int graves_cleared = 0;

	/// <summary>
	/// 换关 / 重开：清空记账（节点跟着战场一起释放）
	/// </summary>
	public override bool setup_mode(BattleManager battle_manager, BattleLevel level_def, Node host_node = null)
	{
		if (!base.setup_mode(battle_manager, level_def, host_node))
		{
			return false;
		}
		_graves = new GodotDictionary {  };
		graves_cleared = 0;
		return true;
	}

	/// <summary>
	/// 某一格的墓碑（没有返回 null）
	/// </summary>
	public GraveStone get_grave_at(int lane, int col)
	{
		var key = BattleManager.cell_key(lane, col);
		var grave = _graves.ContainsKey(key) ? _graves[key].As<GraveStone>() : null;
		return IsInstanceValid(grave) ? grave : null;
	}

	/// <summary>
	/// 场上还立着的墓碑（调试 / 关卡脚本 / 打僵尸关读）
	/// </summary>
	public Godot.Collections.Array<GraveStone> get_graves()
	{
		var output = new Godot.Collections.Array<GraveStone>();
		foreach (var raw_key in _graves.Keys)
		{
			if (_graves[raw_key].As<GraveStone>() is GraveStone grave && IsInstanceValid(grave) && !grave.is_dying())
			{
				output.Add(grave);
			}
		}
		return output;
	}

	/// <summary>
	/// 立刻清掉一座墓碑（关卡脚本 / 清场用；咬咬碑走 `GraveStone.die()` 自己淡出）
	/// </summary>
	public void remove_grave(GraveStone grave)
	{
		if (grave == null || !IsInstanceValid(grave))
		{
			return;
		}
		grave.remove_now();
	}

	public void _on_grave_removed(GraveStone grave)
	{
		if (grave != null && grave.was_eaten())
		{
			graves_cleared += 1;
		}
		var key = BattleManager.cell_key(grave.lane, grave.col);
		if (_graves.ContainsKey(key) && _graves[key].As<GraveStone>() == grave)
		{
			_graves.Remove(key);
		}
	}

	/// <summary>
	/// 按关卡配置摆墓碑（原版 `Board::AddGraveStones()`）
	///
	/// [param entries] 每项 = `{col, count}`：这一列随机挑 [param count] 个空格立墓碑
	/// （行随机，同一列不会重叠；行不可用 / 已有墓碑的格子跳过）。
	/// [param kill_plants] 立碑前先清掉该格植物（打僵尸关 / Grave Danger 那类）。
	/// [param silent_rise] 立起来时**不自动撒土**。
	/// [param dust_now] 立起来就**立刻**给每座碑撒一把土（CutScene 统一升碑那一拍）。
	/// </summary>
	public int spawn_graves(Godot.Collections.Array<GodotDictionary> entries, bool kill_plants = false,
		bool silent_rise = false, bool dust_now = false)
	{
		if (manager == null || manager.is_closing() || map == null)
		{
			return 0;
		}
		var created = 0;
		foreach (var entry in entries)
		{
			var col = entry.ContainsKey("col") ? entry["col"].AsInt32() : -1;
			var count = entry.ContainsKey("count") ? entry["count"].AsInt32() : 0;
			if (col < 0 || col >= BattleManager.PLANT_COLUMNS || count <= 0)
			{
				continue;
			}
			var capacity = 0;
			for (var lane = 0; lane < rows(); lane++)
			{
				if (_can_add_grave(lane, col))
				{
					capacity += 1;
				}
			}
			var placed = 0;
			var want = Mathf.Min(count, capacity);
			while (placed < want)
			{
				var lane = manager.get_spawn_rng().RandiRange(0, rows() - 1);
				if (!_can_add_grave(lane, col))
				{
					continue;
				}
				if (kill_plants)
				{
					_kill_plants_at(lane, col);
				}
				var grave = _create_grave(lane, col, !silent_rise && !dust_now);
				// 打僵尸关：同一拍给全场碑各撒一把土（补碑则没有）
				if (dust_now && grave != null)
				{
					grave.play_rise_dust();
				}
				placed += 1;
				created += 1;
			}
		}
		Log.Info($"墓碑：本关立起 {created} 座（{entries}）");
		if (created > 0)
		{
			_pick_special_grave();
		}
		return created;
	}

	/// <summary>
	/// 在**指定格**立一座墓碑（模组 / 关卡脚本用；返回 null = 这一格不能立）
	/// </summary>
	public GraveStone spawn_grave_at(int lane, int col, bool auto_rise_particle = true)
	{
		if (manager == null || manager.is_closing() || map == null || !_can_add_grave(lane, col))
		{
			return null;
		}
		return _create_grave(lane, col, auto_rise_particle);
	}

	/// <summary>
	/// 清掉某一格上的植物（原版 `WhackAZombiePlaceGraves()` 里那一圈 `aPlant->Die()`）
	/// </summary>
	private void _kill_plants_at(int lane, int col)
	{
		if (manager == null)
		{
			return;
		}
		foreach (var plant in manager.get_plants())
		{
			if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane == lane && plant.col == col)
			{
				plant.die();
			}
		}
	}

	/// <summary>
	/// 这一格现在能不能立墓碑（原版 `Board::CanAddGraveStoneAt()`：草皮 / 高台 + 同格没有墓碑）
	/// 原版**不查植物**：Grave Danger 那类中途冒碑的关会在植物脚下立碑，这里同样不挡。
	/// </summary>
	public bool _can_add_grave(int lane, int col)
	{
		if (map == null || !map.can_use_row(lane))
		{
			return false;
		}
		return get_grave_at(lane, col) == null;
	}

	/// <summary>
	/// 原版 `Board::PickSpecialGraveStone()`：从已有墓碑里随机挑一座换成第 0 行带字的贴图。
	/// **顶行也参与抽取**（原版就是从全部墓碑里挑），不在这里修正。没有墓碑就跳过。
	/// </summary>
	public void _pick_special_grave()
	{
		var candidates = new Godot.Collections.Array<GraveStone>();
		foreach (var raw_key in _graves.Keys)
		{
			if (_graves[raw_key].As<GraveStone>() is GraveStone grave && IsInstanceValid(grave))
			{
				candidates.Add(grave);
			}
		}
		if (candidates.Count == 0)
		{
			return;
		}
		candidates[manager.get_spawn_rng().RandiRange(0, candidates.Count - 1)].make_special();
	}

	public GraveStone _create_grave(int lane, int col, bool auto_rise_particle = true)
	{
		// 原版 `mGridCelOffset` 是逐格随机的 ±5 px，碑 / 土包 / 土粒共用同一个偏移
		var cel_offset = new Vector2(
			manager.get_spawn_rng().RandiRange(-GraveStone.CEL_OFFSET_RANGE, GraveStone.CEL_OFFSET_RANGE - 1),
			manager.get_spawn_rng().RandiRange(-GraveStone.CEL_OFFSET_RANGE, GraveStone.CEL_OFFSET_RANGE - 1));
		var grave = new GraveStone
		{
			Name = "GraveStone",
			Position = map.get_plant_anchor(col, lane) + GraveStone.DRAW_OFFSET + cel_offset,
			cel_offset = cel_offset,
			// 原版 RenderLayer::RENDER_LAYER_GROUND + 5：压在地面上、垫在植物(10)下面
			ZIndex = RenderLayers.row(lane, RenderLayers.ROW_GROUND),
		};
		Node lawn = battlefield();
		if (lawn == null)
		{
			Log.Warn("墓碑：战场节点没建好，立不起来");
			return null;
		}
		lawn.AddChild(grave);
		// 原版 `mGridCelLook = Rand(20)`：列 = look % 5，行 = 顶行 1 / 特殊 0 / 其余 2 + look % 2
		var row = lane == 0 ? 1 : manager.get_spawn_rng().RandiRange(2, 3);
		grave.setup(lane, col, manager.get_spawn_rng().RandiRange(0, GraveStone.LOOK_COLUMNS - 1)
			+ GraveStone.LOOK_COLUMNS * row, -1.0f, auto_rise_particle);
		_graves[BattleManager.cell_key(lane, col)] = grave;
		grave.removed += () => _on_grave_removed(grave);
		return grave;
	}

	/// <summary>
	/// 最后一波之后的那一拍（原版 `Board::SpawnZombiesFromGraves()` 的分发），互斥三条路：
	///   · 屋顶 → `SpawnZombiesFromSky()`：蹦极空投，**不碰墓碑**；
	///   · 泳池 / 浓雾 → `SpawnZombiesFromPool()`：从水道里冒 2~3 只；
	///   · 其余（夜晚前院）→ 挨个墓碑各爬一只。
	/// [param wave_number] 出怪时记的波次号（清场 / 统计用）。
	/// </summary>
	public void spawn_after_last_wave(int wave_number)
	{
		if (manager == null || manager.is_closing())
		{
			return;
		}
		// 原版 `mRiseFromGraveCounter` 到点前若已经分胜负，整批不补
		var flow = get_flow();
		if (flow != null && !flow.is_running())
		{
			return;
		}
		if (_stage_has_roof())
		{
			_spawn_zombies_from_sky(wave_number);
		}
		else if (_stage_has_pool())
		{
			_spawn_zombies_from_pool(wave_number);
		}
		else
		{
			_spawn_zombies_from_graves_land(wave_number);
		}
		// 兜底判一次清场：这一拍没放出任何僵尸时不能卡着不判胜
		manager._check_battle_cleared();
	}

	/// <summary>
	/// 夜晚前院：每座**已经立起来**的墓碑冒一只僵尸（原版陆地分支）
	/// </summary>
	public void _spawn_zombies_from_graves_land(int wave_number)
	{
		var graves = get_graves();
		if (graves.Count == 0)
		{
			return;
		}
		var spawned = 0;
		foreach (var grave in graves)
		{
			if (!grave.is_risen())
			{
				continue;
			}
			var zombie_id = _pick_grave_zombie_type();
			if (zombie_id == "")
			{
				continue;
			}
			if (spawn_zombie_from_grave(zombie_id, grave.lane, grave.col, wave_number) != null)
			{
				spawned += 1;
			}
		}
		Log.Info($"墓碑：最后一波之后从墓碑里爬出 {spawned} 只僵尸");
	}

	/// <summary>
	/// 泳池 / 浓雾关：最后一波之后从水里冒 2~3 只（原版 `Board::SpawnZombiesFromPool()`）
	/// 候选格固定是**第 5~8 列 × 两条水道行**，每格权重 10000、抽走置 0。
	/// </summary>
	public void _spawn_zombies_from_pool(int wave_number)
	{
		if (map == null || manager == null || manager.is_closing())
		{
			return;
		}
		// 原版开头：冰川菇整屏冰冻还没解就整支跳过（这一批永远不补）
		if (manager.ice_trap_left > 0.0f)
		{
			return;
		}
		var cells = new Godot.Collections.Array<Vector2I>();
		foreach (var lane_raw in map.pool_rows)
		{
			var lane = lane_raw;
			if (!map.can_use_row(lane))
			{
				continue;
			}
			for (var col = BattleManager.POOL_RISE_FIRST_COL; col <= BattleManager.POOL_RISE_LAST_COL; col++)
			{
				cells.Add(new Vector2I(col, lane));
			}
		}
		if (cells.Count == 0)
		{
			Log.Warn("墓碑：泳池关没有可用水道格，最后一波不冒僵尸");
			return;
		}
		var count = Mathf.Min(_pool_rise_count(), cells.Count);
		var spawned = 0;
		for (var index = 0; index < count; index++)
		{
			var pick = manager.get_spawn_rng().RandiRange(0, cells.Count - 1);
			var cell = cells[pick];
			cells.RemoveAt(pick);
			var zombie_id = _pick_grave_zombie_type(true);
			if (zombie_id == "")
			{
				break;
			}
			if (spawn_zombie_from_pool(zombie_id, cell.Y, cell.X, wave_number) != null)
			{
				spawned += 1;
			}
		}
		Log.Info($"墓碑：最后一波之后从水里冒出 {spawned} 只僵尸");
	}

	/// <summary>
	/// 泳池关最后一波冒几只（原版 `SpawnZombiesFromPool()` 的关卡分档）
	/// 3-1 / 3-2 / 4-1 / 4-2 → 2 只；其余 → 3 只。
	/// </summary>
	public int _pool_rise_count()
	{
		var index = level != null ? level.adventure_level : 0;
		if (index == 21 || index == 22 || index == 31 || index == 32)
		{
			return 2;
		}
		return 3;
	}

	/// <summary>
	/// 屋顶关：最后一波之后用蹦极空投 2~3 只（原版 `Board::SpawnZombiesFromSky()`）
	/// 候选格是**第 4~8 列 × 全部可用行**，每格权重 10000；抽完置 1（允许重复）。
	/// </summary>
	public void _spawn_zombies_from_sky(int wave_number)
	{
		if (map == null || manager == null || manager.is_closing())
		{
			return;
		}
		// 原版开头同样被 `mIceTrapCounter > 0` 挡掉
		if (manager.ice_trap_left > 0.0f)
		{
			return;
		}
		var cells = new Godot.Collections.Array<Vector2I>();
		for (var col = BattleManager.SKY_DROP_FIRST_COL; col <= BattleManager.SKY_DROP_LAST_COL; col++)
		{
			for (var lane = 0; lane < map.rows; lane++)
			{
				if (map.can_use_row(lane))
				{
					cells.Add(new Vector2I(col, lane));
				}
			}
		}
		if (cells.Count == 0)
		{
			Log.Warn("墓碑：屋顶关没有可用空投格，最后一波不空投");
			return;
		}
		var count = Mathf.Min(_sky_drop_count(), cells.Count);
		var spawned = 0;
		for (var index = 0; index < count; index++)
		{
			var cell = cells[manager.get_spawn_rng().RandiRange(0, cells.Count - 1)];
			var zombie_id = _pick_grave_zombie_type(true);
			if (zombie_id == "")
			{
				break;
			}
			if (_bungee_drop_zombie(zombie_id, cell, wave_number))
			{
				spawned += 1;
			}
		}
		Log.Info($"墓碑：最后一波之后从天上空投 {spawned} 只僵尸");
	}

	/// <summary>
	/// 屋顶关最后一波空投几只（原版 `SpawnZombiesFromSky()` 的关卡分档）
	/// 5-1 / 5-2 → 2 只；其余 → 3 只。
	/// </summary>
	public int _sky_drop_count()
	{
		var index = level != null ? level.adventure_level : 0;
		if (index == 41 || index == 42)
		{
			return 2;
		}
		return 3;
	}

	/// <summary>
	/// 让一只蹦极把 [param zombie_id] 吊到 [param cell]（原版 `Board::BungeeDropZombie()`）
	/// 被吊的那只在落地前不画、不走、不啃；蹦极建不出来时这只已经普通进场了，直接返回 true 不丢怪。
	/// </summary>
	public bool _bungee_drop_zombie(StringName zombie_id, Vector2I cell, int wave_number)
	{
		var carried = manager.spawn_zombie(zombie_id, cell.Y, 0.0f, wave_number);
		if (carried == null)
		{
			return false;
		}
		// 落地前不画、不走、不啃（原版 `HEIGHT_GETTING_BUNGEE_DROPPED`）
		carried.Visible = false;
		carried.set_motion_hold(true);
		carried.set_eat_blocked(true);
		var bungee = manager.spawn_zombie(BattleManager.BUNGEE_ZOMBIE_ID, cell.Y, 0.0f, wave_number);
		if (bungee == null || bungee.bungee == null)
		{
			// 蹦极建不出来：别把这只永远藏着拖住清场，直接放它正常走进来
			Log.Warn($"墓碑：屋顶空投没有蹦极可建，{zombie_id} 改为普通进场");
			carried.Visible = true;
			carried.set_motion_hold(false);
			carried.set_eat_blocked(false);
			return true;
		}
		bungee.bungee.setup_drop(carried, cell);
		return true;
	}

	/// <summary>
	/// 放一只从水里冒出来的僵尸（原版泳池分支：`mAltitude = -150`、`mPhaseCounter = 50`）
	/// </summary>
	public Zombie spawn_zombie_from_pool(StringName zombie_id, int lane, int col, int wave_number = 0)
	{
		if (map == null || manager == null)
		{
			return null;
		}
		// 落点照原版 `mPosX = GridToPixelX(col, row) - 25`
		var at = new Vector2(map.get_plant_anchor(col, lane).X - 25.0f, 0.0f);
		var zombie = manager.spawn_summoned_zombie(zombie_id, lane, at, wave_number);
		if (zombie == null)
		{
			return null;
		}
		zombie.rise_from_pool(zombie.Position);
		return zombie;
	}

	/// <summary>
	/// 本场是屋顶（原版 `Board::StageHasRoof()`）
	/// </summary>
	public bool _stage_has_roof()
	{
		return map != null && map.is_roof_stage();
	}

	/// <summary>
	/// 本场有泳池（原版 `Board::StageHasPool()`：后院与浓雾都算）
	/// </summary>
	public bool _stage_has_pool()
	{
		return map != null && map.is_pool_stage();
	}

	/// <summary>
	/// 放一只从墓碑里爬出来的僵尸：落点压在墓碑这一格，进场即 `rise`（原版 `Zombie::RiseFromGrave()`）
	/// </summary>
	public Zombie spawn_zombie_from_grave(StringName zombie_id, int lane, int col,
		int wave_number = 0, float rise_seconds = 0.0f)
	{
		if (map == null || manager == null)
		{
			return null;
		}
		// 落点照原版 `mPosX = GridToPixelX(col, row) - 25`；y 由 `spawn_summoned_zombie()` 按行算
		var at = new Vector2(map.get_plant_anchor(col, lane).X - 25.0f, 0.0f);
		var zombie = manager.spawn_summoned_zombie(zombie_id, lane, at, wave_number);
		if (zombie == null)
		{
			return null;
		}
		zombie.rise_from_grave(zombie.Position, rise_seconds);
		// 原版 `Zombie::RiseFromGrave()`：脚下 (mPosX + 60, mPosY + 110) 撒 `ZombieRise` 土粒
		ZombieParticles.grave_rise(battlefield(), zombie.Position + new Vector2(60.0f, 110.0f),
			level != null && level.is_whack_a_zombie);
		return zombie;
	}

	/// <summary>
	/// 墓碑 / 水面 / 空投出来的僵尸类型：普通 / 路障（+ 需要时铁桶）按 `pick_weight` 抽
	/// （原版 `PickGraveRisingZombieType()`）；只受「首周目冒险 & 关号 &lt; 起始关」清零影响。
	/// [param include_pail] 原版这一支只在 `!StageHasGraveStones()`（泳池 / 屋顶）时把铁桶放进候选。
	/// </summary>
	public StringName _pick_grave_zombie_type(bool include_pail = false)
	{
		if (manager == null)
		{
			return "";
		}
		var ids = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:cone" };
		if (include_pail)
		{
			ids.Add("pvz:bucket");
		}
		var first_time_adventure = level != null && level.adventure_level > 0 && !level.is_survival
			&& AdventureProgress.get_round() <= 1;
		var candidates = new Godot.Collections.Array<StringName>();
		var weights = new Godot.Collections.Array<int>();
		var total = 0;
		foreach (var zombie_id in ids)
		{
			var def = ZombieRegistry.find(manager.registries, zombie_id);
			if (def == null || def.pick_weight <= 0)
			{
				continue;
			}
			// 原版 `IsFirstTimeAdventureMode() && mLevel < aZombieDef.mStartingLevel` → 权重 0
			if (first_time_adventure && level.adventure_level < def.starting_level)
			{
				continue;
			}
			candidates.Add(zombie_id);
			weights.Add(def.pick_weight);
			total += def.pick_weight;
		}
		if (candidates.Count == 0 || total <= 0)
		{
			return "";
		}
		var roll = manager.get_spawn_rng().RandiRange(0, total - 1);
		for (var index = 0; index < candidates.Count; index++)
		{
			roll -= weights[index];
			if (roll < 0)
			{
				return candidates[index];
			}
		}
		return candidates[candidates.Count - 1];
	}
}
