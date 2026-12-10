using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `card` 注册表：卡片 id → `CardDef`。
///
/// 登记时机与植物 / 僵尸相同：`CoreBattleContent.register_all()`，早于任何模组 `on_load()`。
/// 核心卡片由 `register_into()` 从已登记的植物批量派生（一株植物一张卡，id 同源），
/// 所以卡片的登记顺序 = `PlantData.PLANTS` 的顺序 = 原版选卡列表顺序。
///
/// 模组加自己的卡：`ModBase.register(&amp;"card", "my_card", card_def)`（id 自动带模组命名空间）。
/// 卡片不必有植物，`CardDef.source_scene` 留空时卡面只画底板与价格。
///
/// 取用示例：
///   var cards := CardRegistry.get_available(ModLoader.registries, 18, 6)
///   var def := CardRegistry.find(ModLoader.registries, &amp;"pvz:sunflower")
///
/// 移植自 `src/core/card/card_registry.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class CardRegistry : RefCounted
{
	/// <summary>
	/// 注册表名（`ModId` 省略命名空间时补 `pvz:`）
	/// </summary>
	public static readonly StringName TABLE = "card";

	#region 登记

	/// <summary>
	/// 从 `plant` 表批量派生核心卡片；返回成功条数
	///
	/// 必须在 `PlantRegistry.register_into()` 之后调用（依赖植物已登记）。
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("CardRegistry：注册表集合不可用，卡片登记被跳过");
			return 0;
		}
		registries.define_schema(TABLE, EntrySchema.ForObject<CardDef>("card"));
		int registered = 0;
		// 按植物表的登记顺序派生：核心与模组同一口径（模组后登记的植物由 `refresh()` 补卡）
		foreach (StringName plant_id in PlantRegistry.get_registered_ids(registries))
		{
			PlantDef plant = PlantRegistry.find(registries, plant_id);
			if (plant == null)
			{
				Log.Error($"CardRegistry：植物 {plant_id} 没登记，对应卡片被跳过");
				continue;
			}
			CardDef card = CardDef.from_plant_def(plant);
			if (!card.is_valid())
			{
				Log.Error($"CardRegistry：卡片数据不完整（{plant_id}），登记被跳过");
				continue;
			}
			if (registries.register(TABLE, card.id, card))
			{
				registered += 1;
			}
		}
		return registered;
	}

	/// <summary>
	/// 补登记「漏掉的卡片」：模组在 `on_load()` 里加的植物，核心登记那一刻还不在表里，
	/// 由 `ModLoader` 在全部模组装完、冻结之前调一次（已有的卡一律不动，模组可自己定制卡）
	/// </summary>
	public static int refresh(ModRegistries registries)
	{
		if (registries == null)
		{
			return 0;
		}
		ModRegistry table = registries.get_registry(TABLE);
		if (table == null)
		{
			Log.Error("CardRegistry：`card` 表不存在，派生补算被跳过（核心内容没登记？）");
			return 0;
		}
		int added = 0;
		foreach (StringName plant_id in PlantRegistry.get_registered_ids(registries))
		{
			if (table.has(plant_id))
			{
				continue;
			}
			PlantDef plant = PlantRegistry.find(registries, plant_id);
			if (plant == null)
			{
				continue;
			}
			CardDef card = CardDef.from_plant_def(plant);
			if (!card.is_valid())
			{
				Log.Error($"CardRegistry：植物 {plant_id} 派生不出卡片（数据不完整），补算被跳过");
				continue;
			}
			if (registries.register(TABLE, card.id, card))
			{
				added += 1;
			}
		}
		return added;
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取卡片；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static CardDef find(ModRegistries registries, Variant card_id)
	{
		return RegistryAccess.find<CardDef>(registries, TABLE, card_id);
	}

	/// <summary>
	/// 已登记的卡片 id（登记顺序 = 植物表顺序；表不存在返回空数组）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_ids(ModRegistries registries)
	{
		return RegistryAccess.ids(registries, TABLE);
	}

	/// <summary>
	/// 本关可用的卡片：取登记顺序前 [param unlocked_count] 张**普通卡**，最多 [param max_slots] 张
	///
	/// 原版 `LawnApp::GetSeedsAvailable()` = `min(49, GetAwardSeedForLevel(level))`，
	/// 这里由 `BattleLevel.get_unlocked_plant_count()` 算好传进来；没有选卡界面，
	/// 所以直接取前 N 张填满卡槽（原版是玩家从 N 张里挑 6 张）。
	/// 紫卡不按关卡进度解锁（原版 `HasSeedType()` 看 `mPurchases`），这里一律跳过；
	/// 已买过的紫卡由 `BattleLevel.get_chooser_cards()` 追加进选卡候选池。
	/// </summary>
	public static Godot.Collections.Array<CardDef> get_available(ModRegistries registries, int unlocked_count, int max_slots)
	{
		var cards = new Godot.Collections.Array<CardDef>();
		if (registries == null)
		{
			return cards;
		}
		ModRegistry table = registries.get_registry(TABLE);
		if (table == null)
		{
			Log.Warn($"CardRegistry：`{TABLE}` 表还不存在，可用卡片为空");
			return cards;
		}
		Godot.Collections.Array<StringName> ids = table.get_ids();
		int limit = Mathf.Min(Mathf.Min(unlocked_count, max_slots), ids.Count);
		foreach (StringName id in ids)
		{
			if (cards.Count >= limit)
			{
				break;
			}
			CardDef card = table.get_entry(id).AsGodotObject() as CardDef;
			/* 保龄球专用卡（坚果 / 爆炸坚果 / 巨型坚果）只走关卡传送带，不进选卡池 / 卡槽；
			   花园幼苗（`pvz:sprout`）原版在 `NUM_SEEDS_IN_CHOOSER` 之外，同样不进 */
			if (card != null && !card.is_upgrade() && !card.is_zombie() && !card.bowling_only && !card.garden_only)
			{
				cards.Add(card);
			}
		}
		return cards;
	}

	/// <summary>
	/// 数据表里的植物总数（不依赖注册表，用于日志 / 自检）
	/// </summary>
	public static int get_data_count()
	{
		return PlantData.PLANTS.Count;
	}

	#endregion
}
