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
			};
		}
		// 死亡方法最先登记：实体 `die()` 的派发不依赖别的表
		var deaths = DeathMethods.register_into(registries);
		var scenes = BattleScenes.register_into(registries);
		var flows = BattleFlows.register_into(registries);
		var levels = BattleLevels.register_into(registries);
		var plants = PlantRegistry.register_into(registries);
		var zombies = ZombieRegistry.register_into(registries);
		var bullets = BulletRegistry.register_into(registries);
		var cards = CardRegistry.register_into(registries);
		// 我是僵尸的僵尸卡：排在植物卡之后（与僵尸表同源，id 不冲突）
		cards += ZombieCardData.register_into(registries);
		// 战利品要排在植物之后：种子包类是一株植物派生一条（见 `LootRegistry`）
		var loots = LootRegistry.register_into(registries);
		Log.Info(string.Format("CoreBattleContent：核心战斗内容已登记（死亡方法 {0} 条 / 场景 {1} 条 / 流程 {2} 条 / 关卡 {3} 条 / 植物 {4} 条 / 僵尸 {5} 条 / 子弹 {6} 条 / 卡片 {7} 条 / 战利品 {8} 条）",
			deaths, scenes, flows, levels, plants, zombies, bullets, cards, loots));
		return new GodotDictionary
		{
			{ "death_method", deaths }, { "battle_scene", scenes }, { "battle_flow", flows },
			{ "level", levels }, { "plant", plants }, { "zombie", zombies }, { "bullet", bullets },
			{ "card", cards }, { "loot", loots },
		};
	}
}
