using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `zombie` 注册表：僵尸 id → `ZombieDef`（静态数据 + R2GA 动画场景）。
///
/// 登记时机与植物一致：`CoreBattleContent.register_all()`（`ModLoader.prepare_install()`），
/// 早于任何模组 `on_load()`，所以模组可以直接写 `pvz:cone`。
/// 与 `PlantRegistry` 一样不引用 `ModLoader`（避免脚本环），取用方自己传
/// `ModLoader.registries` 进来。
///
/// 动画走 `ZombieAnimator`（部件遮罩 + 手动推进）；贴图取自 `pak/reanim/`。
///
/// 移植自 `src/core/zombie/zombie_registry.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieRegistry : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "zombie";

	#region 登记

	/// <summary>
	/// 把 `ZombieData.ZOMBIES` 全部登记进 `zombie` 表；返回成功条数
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("ZombieRegistry：注册表集合不可用，僵尸登记被跳过");
			return 0;
		}
		int registered = 0;
		foreach (GodotDictionary data in ZombieData.ZOMBIES)
		{
			ZombieDef def = ZombieDef.from_dict(data);
			if (def.id == "")
			{
				Log.Error($"ZombieRegistry：僵尸数据缺 id，登记被跳过（{def.display_name}）");
				continue;
			}
			if (def.scene_path == "")
			{
				Log.Error($"ZombieRegistry：僵尸 {def.id} 没有动画场景，登记被跳过");
				continue;
			}
			if (registries.register(TABLE, def.id, def))
			{
				registered += 1;
			}
		}
		return registered;
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取僵尸定义；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static ZombieDef find(ModRegistries registries, Variant zombie_id)
	{
		if (registries == null)
		{
			return null;
		}
		ModRegistry table = registries.get_registry(TABLE);
		if (table == null)
		{
			Log.Warn($"ZombieRegistry：`{TABLE}` 表还不存在（核心内容没登记？）");
			return null;
		}
		return table.get_entry(zombie_id).AsGodotObject() as ZombieDef;
	}

	/// <summary>
	/// 已登记的僵尸 id（登记顺序 = `ZombieData.ZOMBIES`；表不存在返回空数组）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		var ids = new Godot.Collections.Array<StringName>();
		if (registries == null)
		{
			return ids;
		}
		ModRegistry table = registries.get_registry(TABLE);
		if (table == null)
		{
			return ids;
		}
		foreach (StringName zombie_id in table.get_ids())
		{
			ids.Add(zombie_id);
		}
		return ids;
	}

	/// <summary>
	/// 建一个能直接玩的动画实例（**只创建、不入场景树**，调用方负责 `add_child` / `free`）
	///
	/// 失败返回 null（未登记 / 场景坏 / 场景里没有 AnimationPlayer，已打日志）。
	/// </summary>
	public static ZombieAnimator create_animator(ModRegistries registries, Variant zombie_id)
	{
		ZombieDef def = find(registries, zombie_id);
		if (def == null)
		{
			Log.Error($"ZombieRegistry：没有登记僵尸 {zombie_id}");
			return null;
		}
		var animator = new ZombieAnimator();
		animator.Name = "ZombieAnimator";
		if (!animator.setup(def))
		{
			animator.Free();
			return null;
		}
		return animator;
	}

	/// <summary>
	/// 建一只**能上场的僵尸实体**（`Zombie`：血量 + 走路 / 啃食 / 倒地 + 落位），仍不入树
	///
	/// 与 `create_animator()` 的分工：只是看外观 / 部件遮罩用前者；要参与战斗（有血量、
	/// 会死亡、能切状态）用本方法。失败返回 null（未登记 / 定义坏 / 动画建不起来，已打日志）。
	/// </summary>
	public static Zombie create_zombie(ModRegistries registries, Variant zombie_id)
	{
		ZombieDef def = find(registries, zombie_id);
		if (def == null)
		{
			Log.Error($"ZombieRegistry：没有登记僵尸 {zombie_id}");
			return null;
		}
		var zombie = new Zombie();
		zombie.Name = "Zombie";
		if (!zombie.setup(def))
		{
			zombie.Free();
			return null;
		}
		return zombie;
	}

	/// <summary>
	/// 数据表里的僵尸总数（不依赖注册表，用于日志 / 自检）
	/// </summary>
	public static int get_data_count()
	{
		return ZombieData.ZOMBIES.Count;
	}

	#endregion
}
