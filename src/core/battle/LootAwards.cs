using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 关卡号 → 战利品 id 的换算表（原版 `Zombie::TrySpawnLevelAward()` + `LawnApp::GetAwardSeedForLevel()`）。
///
/// 原版不是「每关手写一个奖励」，而是三张表叠出来：
///   1. 冒险 1..50：低等级重玩 → 钱袋；9/19/29/39/49 → 纸条；50 → 银向日葵；
///      4/14/24/34/44 → 铲子 / 年鉴 / 车钥匙 / 玉米卷 / 洒水壶；其余 → 第 N 株植物的种子包；
///   2. 种子包具体是哪株由 `GetAwardSeedForLevel(level)` 公式算（`LawnApp.cpp:3560`）：
///      每大关 8 株，第 5 / 10 小关不是新植物，所以按小关号减 1 / 减 2，再封顶 40；
///   3. 关卡脚本的 `complete_loot` 只当**显式覆盖**（模组 / 特殊关），空串 = 按本表算。
///
/// 本类只做「关卡号（+ 重打 / 周目两个布尔）→ 奖励」；挑战模式那三支
/// （已通关给钱袋 / 金向日葵 / 奖杯）在 `battle_screen._pick_level_loot()`，
/// 因为它要读挑战通关记录。
///
/// 移植自 `src/core/battle/loot_awards.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class LootAwards : RefCounted
{
	/// <summary>
	/// 一大关几小关（原版 `LEVELS_PER_AREA`；口径在 `BattleLevels`，这里只是常量别名）
	/// </summary>
	public const int LEVELS_PER_AREA = BattleLevels.LEVELS_PER_AREA;

	/// <summary>
	/// 公式封顶（原版 `if (aSeedsHasGot &gt; 40) aSeedsHasGot = 40;`）
	/// </summary>
	public const int SEED_CAP = 40;

	#region 换算

	/// <summary>
	/// 冒险本关的奖励 id（原版 `TrySpawnLevelAward()` 冒险那一段，判定顺序照抄）
	///
	/// 顺序就是原版 `if / else if` 的次序，**不能调换**：
	///   1. 重打（关卡号低于当前进度）→ 钱袋；
	///   2. 9/19/29/39/49 → 纸条（二周目照样给，它排在「已通关」之前）；
	///   3. 第 50 关 → 已通关过给钱袋，首通给银向日葵；
	///   4. 已通关过一轮（二周目普通关）→ 钱袋；
	///   5. 4/14/24/34/44 → 铲子 / 年鉴 / 车钥匙 / 玉米卷 / 洒水壶；
	///   6. 其余 → `GetAwardSeedForLevel()` 算出来的种子包。
	///
	/// [param is_replay] / [param finished_adventure] 都取**结算前**的值（原版掉奖励时进度还没写）。
	/// </summary>
	public static StringName adventure_reward(int level, bool is_replay, bool finished_adventure)
	{
		if (level > BattleLevels.LEVEL_COUNT)
			return LootRegistry.MONEY_BAG;
		if (is_replay)
			return LootRegistry.MONEY_BAG;
		var note = note_index(level);
		if (note > 0)
			return LootRegistry.note_id(note);
		if (level == BattleLevels.LEVEL_COUNT)
			return finished_adventure ? LootRegistry.MONEY_BAG : LootRegistry.SILVER_SUNFLOWER;
		if (finished_adventure)
			return LootRegistry.MONEY_BAG;
		return adventure_loot(level);
	}

	/// <summary>
	/// 冒险关打完要不要弹颁奖屏（原版 `LawnApp::ShowAwardScreen()` 的判定）：
	/// 首周目普通关都弹；第 50 关只在首次通关弹；其余只有纸条关弹。
	/// </summary>
	public static bool adventure_award_visible(int level, int finished_adventure)
	{
		if (finished_adventure == 0 && level < BattleLevels.LEVEL_COUNT)
			return true;
		if (level == BattleLevels.LEVEL_COUNT)
			return finished_adventure == 1;
		return note_index(level) > 0;
	}

	/// <summary>
	/// 点开这件奖励时飞散出来的币（原版 `Coin::Collect()` 末尾的 `FanOutCoins()`）
	///
	/// 返回 `[{"kind": "gold"|"diamond", "count": n}, …]`；空数组 = 这件奖励不散币。
	/// 原版那几支：钱袋 5 金币（25）、奖杯 1 钻石（100）、第 50 关首通的银向日葵 3 钻石（300）、
	/// 金向日葵 5 钻石（500）—— 与 `LootDef.coins` 的面值一一对上（散币只做表现，入账仍走 `coins`）。
	/// </summary>
	public static Godot.Collections.Array<GodotDictionary> fan_out(LootDef.Award award)
	{
		switch (award)
		{
			case LootDef.Award.MONEY_BAG:
				return new Godot.Collections.Array<GodotDictionary>
				{
					new GodotDictionary { { "kind", "gold" }, { "count", 5 } },
				};
			case LootDef.Award.TROPHY:
				return new Godot.Collections.Array<GodotDictionary>
				{
					new GodotDictionary { { "kind", "diamond" }, { "count", 1 } },
				};
			case LootDef.Award.SILVER_SUNFLOWER:
				return new Godot.Collections.Array<GodotDictionary>
				{
					new GodotDictionary { { "kind", "diamond" }, { "count", 3 } },
				};
			case LootDef.Award.GOLD_SUNFLOWER:
				return new Godot.Collections.Array<GodotDictionary>
				{
					new GodotDictionary { { "kind", "diamond" }, { "count", 5 } },
				};
			default:
				return new Godot.Collections.Array<GodotDictionary>();
		}
	}

	/// <summary>
	/// 冒险的里程碑奖励：关卡 id → 奖励 id（原版第 5~6 步的固定几关）
	///
	/// 纸条关（每大关第 9 小关）不写进表，按 `BattleLevels.NOTE_LEVEL_IDS` 的顺序现取。
	/// </summary>
	public static readonly GodotDictionary MILESTONE_LOOT_BY_LEVEL_ID = new GodotDictionary
	{
		{ "pvz:adventure_01_04", LootRegistry.SHOVEL },
		{ "pvz:adventure_02_04", LootRegistry.ALMANAC },
		{ "pvz:adventure_03_04", LootRegistry.CAR_KEYS },
		{ "pvz:adventure_04_04", LootRegistry.TACO },
		{ "pvz:adventure_05_04", LootRegistry.WATERING_CAN },
		{ "pvz:adventure_05_10", LootRegistry.SILVER_SUNFLOWER },
	};

	/// <summary>
	/// 冒险第 [param level] 关的表内奖励 id（第 5~6 步：里程碑道具 + 种子包）
	///
	/// 关卡号非法（&lt;=0 或超出表）时退回奖杯，不抛错。
	/// </summary>
	public static StringName adventure_loot(int level)
	{
		var note = note_index(level);
		if (note > 0)
			return LootRegistry.note_id(note);
		if (MILESTONE_LOOT_BY_LEVEL_ID.TryGetValue(BattleLevels.resolve_id(level).ToString(), out var loot))
			return loot.AsStringName();
		var plant_id = award_plant_id(level);
		if (plant_id == "")
			return LootRegistry.DEFAULT_LOOT;
		return LootRegistry.seed_packet_id(plant_id);
	}

	/// <summary>
	/// 冒险第 [param level] 关奖励的植物 id（原版 `GetAwardSeedForLevel()`）
	///
	/// 索引 = `(大关-1)*8 + 小关`，第 5 小关 -1、第 10 小关 -2，封顶 40；
	/// 植物表顺序与 `SeedType` 枚举一致，所以直接按索引取 `PlantData.PLANTS`。
	/// </summary>
	public static StringName award_plant_id(int level)
	{
		var index = award_seed_index(level);
		if (index < 0 || index >= PlantData.PLANTS.Count)
			return "";
		var entry = PlantData.PLANTS[index];
		return entry.TryGetValue("id", out var id_value) ? new StringName(id_value.AsString()) : new StringName("");
	}

	/// <summary>
	/// 奖励植物的序号（0 起，对应原版 `SeedType`）
	/// </summary>
	public static int award_seed_index(int level)
	{
		if (level <= 0)
			return -1;
		var area = BattleLevels.area_of(level);
		var sub = BattleLevels.sub_of(level);
		var index = (area - 1) * 8 + sub;
		if (sub >= 10)
			index -= 2;
		else if (sub >= 5)
			index -= 1;
		return Mathf.Min(index, SEED_CAP);
	}

	/// <summary>
	/// 这一关的纸条是第几张（1..5；不是纸条关返回 0）
	///
	/// 顺序即纸条号，来自 `BattleLevels.NOTE_LEVEL_IDS`（9/19/29/39/49），不再逐个写死。
	/// </summary>
	public static int note_index(int level)
	{
		var level_id = BattleLevels.resolve_id(level);
		for (var index = 0; index < BattleLevels.NOTE_LEVEL_IDS.Count; index++)
		{
			if (BattleLevels.NOTE_LEVEL_IDS[index] == level_id)
				return index + 1;
		}
		return 0;
	}

	#endregion
}
