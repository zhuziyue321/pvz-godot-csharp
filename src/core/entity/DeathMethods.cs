using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `death_method` 注册表：实体死亡时「怎么死」的 id → [DeathMethod]。
///
/// 登记时机与植物 / 僵尸 / 子弹一致：`CoreBattleContent.register_all()`，早于任何模组 `on_load()`。
/// 取用：
///   zombie.die(DeathMethods.ASH)                       ## 烧成炭黑
///   zombie.die(DeathMethods.DEVOUR)                    ## 被大嘴花吞掉，整只立刻不见
///   var method := DeathMethods.find(ModLoader.registries, &amp;"pvz:default")
///
/// 七个核心方法：默认 / 灰烬 / 吞噬 / 爆胎 / 砸击 / 碾压 / 消失。前四个与碾压有完整演出，
/// 爆胎 / 砸击先把 id 与词汇定下来（`Entity` 的钩子退回默认收场），等载具 / 巨人接上再补；
/// 消失对应原版 `DieNoLoot()` / `DieWithLoot()` 的当场摘除（锤子 / 换批清场 / 僵尸自爆）。
///
/// 实体侧只认钩子名（见 `DeathMethod`）：`die()` 只负责挑方法，具体动画由各实体的
/// `_play_*_death()` 决定，植物 / 僵尸 / 子弹互不复制。
///
/// 移植自 `src/core/entity/death_methods.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DeathMethods : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "death_method";

	#region 核心死亡方法 id

	/// <summary>
	/// 默认：各实体自己的收场（僵尸倒地 → 淡出；植物 / 子弹立即消失）
	/// </summary>
	public static readonly StringName DEFAULT = "pvz:default";

	/// <summary>
	/// 灰烬：烧成炭黑（原版 `ApplyBurn()` / `Charred`）
	/// </summary>
	public static readonly StringName ASH = "pvz:ash";

	/// <summary>
	/// 吞噬：被大嘴花一口吞掉（原版 `DieWithLoot()` 的整只消失）
	/// </summary>
	public static readonly StringName DEVOUR = "pvz:devour";

	/// <summary>
	/// 爆胎：载具（冰车）轮胎爆掉（原版 `Zamboni` 的轮胎分支，演出未接）
	/// </summary>
	public static readonly StringName BURST = "pvz:burst";

	/// <summary>
	/// 砸击：被重物砸扁（原版 `DoSquashDamage()` / 巨人锤子，演出未接）
	/// </summary>
	public static readonly StringName SMASH = "pvz:smash";

	/// <summary>
	/// 消失：原版 `DieNoLoot()` / `DieWithLoot()` —— 当场摘掉本体、不留尸体（锤子敲死 / 换批清场 /
	/// 僵尸自爆类）。要掉战利品的那一支（`DieWithLoot`）由调用方先 `request_loot()` 再 `die(VANISH)`
	/// </summary>
	public static readonly StringName VANISH = "pvz:vanish";

	/// <summary>
	/// 碾压：被小推车碾过（原版 `MowDown()` / `LawnMoweredZombie` 的翻滚）
	/// </summary>
	public static readonly StringName CRUSH = "pvz:crush";

	#endregion

	#region 登记

	/// <summary>
	/// 把内置死亡方法登记进 `death_method` 表；返回成功条数
	///
	/// 表里存的是 [DeathMethod] 句柄，不是字典：`hook` 指向实体上的收场方法。
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("DeathMethods：注册表集合不可用，死亡方法登记被跳过");
			return 0;
		}
		var registered = 0;
		foreach (var method in build_methods())
		{
			if (!method.is_valid())
			{
				Log.Error($"DeathMethods：死亡方法数据不完整，登记被跳过（{method.id}）");
				continue;
			}
			if (registries.register(TABLE, method.id, method))
			{
				registered += 1;
			}
		}
		return registered;
	}

	/// <summary>
	/// 内置七种死亡方法（登记顺序 = 这里列的顺序）
	/// </summary>
	public static Godot.Collections.Array<DeathMethod> build_methods()
	{
		return new Godot.Collections.Array<DeathMethod>
		{
			new DeathMethod(DEFAULT, "默认", "_play_default_death"),
			new DeathMethod(ASH, "灰烬", "_play_ash_death"),
			new DeathMethod(DEVOUR, "吞噬", "_play_devour_death"),
			new DeathMethod(BURST, "爆胎", "_play_burst_death"),
			new DeathMethod(SMASH, "砸击", "_play_smash_death"),
			new DeathMethod(CRUSH, "碾压", "_play_crush_death"),
			new DeathMethod(VANISH, "消失", "_play_vanish_death"),
		};
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取死亡方法；表没建 / 没这条 / id 非法都返回 null（查询是正常路径，不记 error）
	/// </summary>
	public static DeathMethod find(ModRegistries registries, Variant method_id)
	{
		if (registries == null)
		{
			return null;
		}
		var table = registries.get_registry(TABLE);
		if (table == null)
		{
			return null;
		}
		var entry = table.get_entry(method_id);
		if (entry.VariantType != Variant.Type.Object)
		{
			return null;
		}
		return entry.AsGodotObject() as DeathMethod;
	}

	/// <summary>
	/// 已登记的死亡方法 id（登记顺序；表不存在返回空数组）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_ids(ModRegistries registries)
	{
		var ids = new Godot.Collections.Array<StringName>();
		if (registries == null)
		{
			return ids;
		}
		var table = registries.get_registry(TABLE);
		if (table == null)
		{
			Log.Warn($"DeathMethods：`{TABLE}` 表还不存在（核心内容没登记？）");
			return ids;
		}
		foreach (var id in table.get_ids())
		{
			ids.Add(id);
		}
		return ids;
	}

	#endregion
}
