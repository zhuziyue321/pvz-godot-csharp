using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 5-5：屋顶·白天，20 波（二周目 30）。**蹦极闪电战**（原版 `LawnApp::IsBungeeBlitzLevel()`）。
///
/// 本关不选卡、不花阳光、不掉天降阳光，走传送带：花盆 50 / 大嘴花 25 / 南瓜头 15 /
/// 樱桃炸弹 10（原版 `Challenge::UpdateConveyorBelt()` 的 `IsBungeeBlitzLevel()` 分支）。
/// 出怪点数 ×2（原版 `Board::PickZombieWaves()` 的同一支），首波 2 秒
/// （原版 `Challenge::StartLevel()` 的 `mZombieCountDown = 200`）。
///
/// 核心玩法：**僵尸不从场地右沿走进来，全部由蹦极僵尸吊到场上**（原版
/// `Board::SpawnZombieWave()` 的 BungeeBlitz 分支 → `BungeeDropZombie()`）。
///   · 空投格照 `Board::SetupBungeeDrop()`：第 5~9 列 × 5 行，每波每格只落一次；
///   · 旗帜波先固定来 5 只**偷植物**的蹦极（原版 `PickZombieWaves()` 的
///     `PutZombieInWave(ZOMBIE_BUNGEE) × 5`），**非最终旗帜波整波只有这 5 只**；
///   · 最终旗帜波在 5 只偷植物蹦极之外，照常空投常规僵尸。
///
/// 首通奖励是大蒜种子包（`LootAwards` 按第 45 关算，不写 `complete_loot`）。
/// 蹦极的空投模式见 `docs/模块/僵尸.md` §蹦极，本关机制见 `docs/模块/关卡5-5.md`。
///
/// 移植自 `src/core/battle/levels/adventure_05_05.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0505 : BattleLevel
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
	/// 首周目开场 11 句（原版 `CRAZY_DAVE_1301`~`1311`）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"花园很漂亮，对吧？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你随时都可以从主菜单那里来到这个花园。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"现在是时间保卫你的房子了！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我不得不警告你…" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你会讨厌下一关的。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么？ 因为接下来是一个接一个的飞贼僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我讨厌这些糊涂的飞贼僵尸!!!" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我恨他们！！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"恨它们的那种执着劲！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"还有那种报复心！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"啊—啊—啊—那个白痴来啦！" } },
	};

	/// <summary>
	/// 重打 / 二周目只念警告那 8 句（原版 `CutScene` 的 `1304` 起）
	/// </summary>
	public static readonly GodotArray DAVE_REPLAY = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我不得不警告你…" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你会讨厌下一关的。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么？ 因为接下来是一个接一个的飞贼僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我讨厌这些糊涂的飞贼僵尸!!!" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我恨他们！！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"恨它们的那种执着劲！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"还有那种报复心！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"啊—啊—啊—那个白痴来啦！" } },
	};

	/// <summary>
	/// 本波还能空投的格（`Vector2i(x = 列, y = 行)`）；每波取完就重铺
	/// </summary>
	private Godot.Collections.Array<Vector2I> _drop_cells = new Godot.Collections.Array<Vector2I> {  };

	public Adventure0505()
	{
		
		adventure_level = 45;
		display_name = "5-5";
		scene_id = BattleScenes.ROOF;
		wave_count = 20;
		// 原版 `Challenge::StartLevel()` 的 `mZombieCountDown = 200`：开战 2 秒就来第一波
		first_wave_delay = 2.0f;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 45 关一行）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:ladder",
		};
		// 蹦极闪电战出怪点数 ×2（原版 `Board::PickZombieWaves()` 的同一支）
		zombie_points_multiplier = 2.0f;
		// 蹦极狂欢：出怪预览给每只蹦极在同一行补两只（原版 `IsBungeeBlitzLevel()`）
		is_bungee_blitz = true;
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		// 原版同一支写 `mConveyorBeltCounter = 200`：开转 2 秒后滑进第一张卡
		conveyor_initial_delay = 2.0f;
		// 卡池与权重照原版 `Challenge.cpp` 的 `IsBungeeBlitzLevel()` 分支
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:flower_pot", "pvz:chomper", "pvz:pumpkin", "pvz:cherry_bomb",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:flower_pot" }, { "weight", 50 } },
			new GodotDictionary { { "card", "pvz:chomper" }, { "weight", 25 } },
			new GodotDictionary { { "card", "pvz:pumpkin" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:cherry_bomb" }, { "weight", 10 } },
		};
		// 不写 `complete_loot`：第 45 关按 `LootAwards.award_seed_index(45) = 36`
		// （`SEED_GARLIC`）算成大蒜种子包；重打 / 二周目由宿主改判钱袋
	}

	/// <summary>
	/// 流程：铺花盆 → 戴夫开场 → 预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 →
	/// 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 花盆排在最前：屋顶没有盆就无处可种。传送带关没有 `choose_card()`，
	/// 镜头归位要自己写（`camera_back()`），卡槽用 `show_seed_bank()` 落下。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 花盆排在最前：屋顶没有盆就无处可种
		await plant_flower_pot_columns(4);
		if (is_cleared())
			await dave_dialog(DAVE_REPLAY);
		else
			await dave_dialog(DAVE_OPENING);
		await preview_zombie(new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:cone", "pvz:bucket", "pvz:ladder",
		});
		// 传送带关没有 `choose_card()`：镜头归位与卡槽落下都要自己写
		await camera_back();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}

	/// <summary>
	/// 原版 `PickZombieWaves()`：蹦极闪电战的每个**非最终**旗帜波只塞 5 只蹦极就 `continue`，
	/// 所以波表本身就只有这 5 只（不参与常规点数计算 / 不留被抑制的普通波内容）
	/// </summary>
	public override Godot.Collections.Array<StringName> decorate_wave(Godot.Collections.Array<StringName> wave_ids, int wave, int total, int _round_index)
	{
		int per_flag = total < 10 ? total : 10;
		if (wave % per_flag != 0 || wave >= total)
			return wave_ids;
		var bungees = new Godot.Collections.Array<StringName>();
		for (int index = 0; index < FLAG_BUNGEE_COUNT; index++)
			bungees.Add(BUNGEE_ID);
		return bungees;
	}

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
		if (is_flag && wave < total)
		{
			// 非最终旗帜波：原版塞完 5 只就 `continue`，整波只有这 5 只偷植物的蹦极
			spawned.AddRange(spawner.spawn_wave(zombie_ids, wave, true));
			Log.Info($"5-5：第 {wave} 波旗帜波只来 {FLAG_BUNGEE_COUNT} 只偷植物的蹦极");
			return spawned;
		}
		if (is_flag)
		{
			var thieves = new Godot.Collections.Array<StringName>();
			for (int index = 0; index < FLAG_BUNGEE_COUNT; index++)
				thieves.Add(BUNGEE_ID);
			spawned.AddRange(spawner.spawn_wave(thieves, wave, true));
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
			Log.Warn($"5-5：这一波没有空投格了，{zombie_id} 改为普通进场");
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
			// 和蹦极落点同一套坐标：原版 `mPosX = GridToPixelX(mTargetCol)`（格子左上），
			// 被吊的那只再 `- 15`（`BungeeDropZombie()`）
			float drop_x = map.grid_to_pixel(cell.X, cell.Y).X - ZombieBungeeComponent.DROP_X_OFFSET;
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
