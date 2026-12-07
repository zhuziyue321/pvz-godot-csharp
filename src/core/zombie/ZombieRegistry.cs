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
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_registry.gd:18");
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取僵尸定义；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static ZombieDef find(ModRegistries registries, Variant zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_registry.gd:39");
	}

	/// <summary>
	/// 已登记的僵尸 id（登记顺序 = `ZombieData.ZOMBIES`；表不存在返回空数组）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_registry.gd:50");
	}

	/// <summary>
	/// 建一个能直接玩的动画实例（**只创建、不入场景树**，调用方负责 `add_child` / `free`）
	///
	/// 失败返回 null（未登记 / 场景坏 / 场景里没有 AnimationPlayer，已打日志）。
	/// </summary>
	public static ZombieAnimator create_animator(ModRegistries registries, Variant zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_registry.gd:64");
	}

	/// <summary>
	/// 建一只**能上场的僵尸实体**（`Zombie`：血量 + 走路 / 啃食 / 倒地 + 落位），仍不入树
	///
	/// 与 `create_animator()` 的分工：只是看外观 / 部件遮罩用前者；要参与战斗（有血量、
	/// 会死亡、能切状态）用本方法。失败返回 null（未登记 / 定义坏 / 动画建不起来，已打日志）。
	/// </summary>
	public static Zombie create_zombie(ModRegistries registries, Variant zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_registry.gd:81");
	}

	/// <summary>
	/// 数据表里的僵尸总数（不依赖注册表，用于日志 / 自检）
	/// </summary>
	public static int get_data_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_registry.gd:95");
	}

	#endregion
}
