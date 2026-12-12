using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 本体战斗内容的登记入口：把核心场景表、核心流程表、关卡表、植物 / 僵尸 / 子弹表、
/// 卡片表、战利品表与死亡方法表登记进 `ModLoader.registries`。
///
/// 为什么单独一个文件：`ModLoader` 是 autoload，若它直接 `class_name` 引用这里的类，
/// 而这里又（直接或间接）引用 `ModLoader`，会形成脚本环（Godot 报 Cyclic reference）。
/// 因此：
///   · 本类只接收 `ModRegistries`，**不引用 `ModLoader`**；
///   · `ModLoader` 通过 `AssetRegistry` 按路径取本脚本、`call("register_all", registries)`。
///
/// 时序：`ModLoader.prepare_install()` 一开头调（早于任何模组 `on_load()`），
/// 于是模组在登记自己的内容时就能引用 `pvz:front_day` / `pvz:adventure` / `pvz:peashooter`。
/// 注册表冻结在 `core.mods_loaded` 之前，所以本类登记的时机必须早于冻结。
///
/// 移植自 `src/core/battle/core_battle_content.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class CoreBattleContent : RefCounted
{
	/// <summary>
	/// 本脚本自身的路径（`ModLoader` 用它取本类，避免编译期互相引用）
	/// </summary>
	public const string SCRIPT_PATH = "res://src/core/battle/CoreBattleContent.cs";

	/// <summary>
	/// 登记全部核心战斗内容；返回各张表各登记了多少条
	/// </summary>
	public static GodotDictionary register_all(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("CoreBattleContent：注册表集合不可用，核心战斗内容没有登记");
			return new GodotDictionary
			{
				{ "death_method", 0 }, { "battle_scene", 0 }, { "battle_flow", 0 }, { "level", 0 },
				{ "plant", 0 }, { "zombie", 0 }, { "bullet", 0 }, { "card", 0 }, { "loot", 0 },
				{ "item", 0 },
			};
		}
		// 死亡方法最先登记：实体 `die()` 的派发不依赖别的表
		var deaths = DeathMethods.register_into(registries);
		var scenes = BattleScenes.register_into(registries);
		BattleFlows.register_into(registries);
		var flow_count = registries.get_registry(BattleFlows.TABLE)?.size() ?? 0;
		var level_flow_count = registries.get_registry(BattleFlows.LEVEL_TABLE)?.size() ?? 0;
		var levels = BattleLevels.register_into(registries);
		var plants = PlantRegistry.register_into(registries);
		var zombies = ZombieRegistry.register_into(registries);
		var bullets = BulletRegistry.register_into(registries);
		var cards = CardRegistry.register_into(registries);
		// 我是僵尸的僵尸卡：排在植物卡之后（与僵尸表同源，id 不冲突）
		cards += ZombieCardData.register_into(registries);
		// 战利品要排在植物之后：种子包类是一株植物派生一条（见 `LootRegistry`）
		var loots = LootRegistry.register_into(registries);
		// 道具（手套 / 锤子 / 手推车）只登记数据，行为在战斗侧 `BattleItems`
		var items = ItemRegistry.register_into(registries);
		Log.Info(string.Format("CoreBattleContent：核心战斗内容已登记（死亡方法 {0} 条 / 场景 {1} 条 / 战斗段 {2} 条 / 整场流程 {3} 条 / 关卡 {4} 条 / 植物 {5} 条 / 僵尸 {6} 条 / 子弹 {7} 条 / 卡片 {8} 条 / 战利品 {9} 条 / 道具 {10} 条）",
			deaths, scenes, flow_count, level_flow_count, levels, plants, zombies, bullets, cards, loots, items));
		return new GodotDictionary
		{
			{ "death_method", deaths }, { "battle_scene", scenes },
			{ "battle_flow", flow_count }, { "level_flow", level_flow_count },
			{ "level", levels }, { "plant", plants }, { "zombie", zombies }, { "bullet", bullets },
			{ "card", cards }, { "loot", loots }, { "item", items },
		};
	}

	/// <summary>
	/// 模组登记完之后的派生补算（`ModLoader` 在冻结前调一次）
	///
	/// 核心登记那一刻模组还没跑，`card` / `loot` 只覆盖了本体植物；
	/// 这里按「注册表现状」补齐模组植物的卡片与种子包，已有的一律不覆盖。
	/// </summary>
	public static GodotDictionary refresh_derived(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("CoreBattleContent：注册表集合不可用，模组内容派生补算被跳过");
			return new GodotDictionary();
		}
		var cards = CardRegistry.refresh(registries);
		var loots = LootRegistry.refresh(registries);
		if (cards > 0 || loots > 0)
		{
			Log.Info($"CoreBattleContent：模组内容派生补算完成（补卡 {cards} 张 / 补种子包 {loots} 条）");
		}
		return new GodotDictionary { { "card", cards }, { "loot", loots } };
	}

	/// <summary>
	/// 启动期核心内容自检：关卡 50 关 + 生存全在、场景 / 流程齐全、每株植物都有卡和种子包
	///
	/// 任何一条缺失都记 error（不再「少一关也照常启动」），返回值供探针 / 调试面板取用。
	/// 必须在派生补算之后调（读的是补齐后的最终内容）。
	/// </summary>
	public static GodotDictionary validate_content(ModRegistries registries)
	{
		var problems = new GodotArray();
		if (registries == null)
		{
			Log.Error("CoreBattleContent：注册表集合不可用，核心内容校验被跳过");
			return new GodotDictionary { { "problems", 1 }, { "items", problems } };
		}

		var levels = registries.get_registry(BattleLevels.TABLE);
		for (var adventure_level = 1; adventure_level <= BattleLevels.LEVEL_COUNT; adventure_level++)
		{
			var level_id = BattleLevels.make_id(adventure_level);
			if (levels == null || !levels.has(level_id))
			{
				problems.Add($"关卡 {level_id} 没登记（脚本缺失？）");
			}
		}
		foreach (var level_id in SurvivalProgress.get_all_level_ids())
		{
			if (levels == null || !levels.has(level_id))
			{
				problems.Add($"生存关卡 {level_id} 没登记");
			}
		}
		// 手写 id 的规则表也核一遍：里程碑奖励是唯一直接写字符串的一处，写错就是静默少奖励
		foreach (var level_id in LootAwards.MILESTONE_LOOT_BY_LEVEL_ID.Keys)
		{
			var key = level_id.AsString();
			if (levels == null || !levels.has(new StringName(key)))
			{
				problems.Add($"里程碑奖励表里的 {key} 不是已登记的冒险关");
			}
		}

		var flows = registries.get_registry(BattleFlows.TABLE);
		foreach (var flow_id in new[] { BattleFlows.ADVENTURE, BattleFlows.SURVIVAL })
		{
			if (flows == null || !flows.has(flow_id))
			{
				problems.Add($"战斗段 {flow_id} 没登记（battle_flow）");
			}
		}
		var level_flows = registries.get_registry(BattleFlows.LEVEL_TABLE);
		foreach (var flow_id in new[] { BattleFlows.NORMAL, BattleFlows.POT, BattleFlows.IZOMBIE })
		{
			if (level_flows == null || !level_flows.has(flow_id))
			{
				problems.Add($"整场流程 {flow_id} 没登记（level_flow）");
			}
		}

		var scenes = registries.get_registry(BattleScenes.TABLE);
		foreach (var setting in BattleScenes.build_all())
		{
			if (scenes == null || !scenes.has(setting.id))
			{
				problems.Add($"场景 {setting.id} 没登记");
			}
		}

		var plants = registries.get_registry(PlantRegistry.TABLE);
		var cards = registries.get_registry(CardRegistry.TABLE);
		var loots = registries.get_registry(LootRegistry.TABLE);
		// 道具表：三件本体道具在设置页各有开关，缺一条只是那一件用不了，这里一并报出来
		var items = registries.get_registry(ItemRegistry.TABLE);
		foreach (var item_id in new[] { ItemRegistry.GLOVE, ItemRegistry.HAMMER, ItemRegistry.WHEELBARROW })
		{
			if (items == null || !items.has(item_id))
			{
				problems.Add($"道具 {item_id} 没登记");
			}
		}
		foreach (GodotDictionary data in PlantData.PLANTS)
		{
			var plant_id = new StringName(data.TryGetValue("id", out var id_value) ? id_value.AsString() : "");
			if (plant_id.ToString().Length == 0)
			{
				continue;
			}
			if (plants == null || !plants.has(plant_id))
			{
				problems.Add($"植物 {plant_id} 没登记");
				continue;
			}
			if (cards == null || !cards.has(plant_id))
			{
				problems.Add($"植物 {plant_id} 没有卡片");
			}
			var seed_packet = LootRegistry.seed_packet_id(plant_id);
			if (loots == null || !loots.has(seed_packet))
			{
				problems.Add($"植物 {plant_id} 没有种子包（{seed_packet}）");
			}
		}

		if (problems.Count == 0)
		{
			Log.Info("CoreBattleContent：核心内容校验通过（关卡 / 场景 / 流程 / 植物 / 卡片 / 战利品齐全）");
		}
		else
		{
			var preview = new System.Text.StringBuilder();
			for (var index = 0; index < problems.Count && index < 8; index++)
			{
				if (index > 0)
				{
					preview.Append("；");
				}
				preview.Append(problems[index].AsString());
			}
			if (problems.Count > 8)
			{
				preview.Append("；…");
			}
			Log.Error($"CoreBattleContent：核心内容不完整（{problems.Count} 处）：{preview}");
		}
		return new GodotDictionary { { "problems", problems.Count }, { "items", problems } };
	}
}
