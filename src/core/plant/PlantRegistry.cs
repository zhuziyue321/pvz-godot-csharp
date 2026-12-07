using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `plant` 注册表：植物 id → `PlantDef`（静态数据 + R2GA 动画场景）。
///
/// 登记时机：`CoreBattleContent.register_all()`，由 `ModLoader.prepare_install()` 在任何模组
/// `on_load()` 之前调用 —— 模组在自己的关卡 / 卡片里能直接引用 `pvz:peashooter` 之类的 id。
/// 本类刻意不引用 `ModLoader`（避免与 autoload 形成脚本环），取用方自己把 `ModLoader.registries`
/// 传进来：
///   PlantRegistry.find(ModLoader.registries, &amp;"pvz:sunflower")
///   PlantRegistry.create_animator(ModLoader.registries, &amp;"pvz:sunflower")
///
/// 动画走 `PlantAnimator`；贴图取自 `pak/reanim/`（`pak/` 只读，转换产物在 `assets/reanim/plants/`）。
///
/// 移植自 `src/core/plant/plant_registry.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantRegistry : RefCounted
{
	/// <summary>
	/// 注册表名（`ModId` 省略命名空间时补 `pvz:`）
	/// </summary>
	public static readonly StringName TABLE = "plant";

	#region 登记

	/// <summary>
	/// 把 `PlantData.PLANTS` 全部登记进 `plant` 表；返回成功条数
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_registry.gd:20");
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取植物定义；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static PlantDef find(ModRegistries registries, Variant plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_registry.gd:41");
	}

	/// <summary>
	/// 已登记的植物 id（登记顺序 = `PlantData.PLANTS` 的顺序；表不存在返回空数组）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_registry.gd:52");
	}

	/// <summary>
	/// 建一个能直接玩的动画实例（**只创建、不入场景树**，调用方负责 `add_child` / `free`）
	///
	/// 失败返回 null（未登记 / 场景坏 / 场景里没有 AnimationPlayer，已打日志）。
	/// </summary>
	public static PlantAnimator create_animator(ModRegistries registries, Variant plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_registry.gd:66");
	}

	/// <summary>
	/// 建一株**能上场的植物实体**（`Plant`：血量 + 动画 + 落位），仍不入树
	///
	/// 与 `create_animator()` 的分工：只是看外观 / 动画预览用前者；要参与战斗（有血量、
	/// 会死亡、能落格子）用本方法。失败返回 null（未登记 / 定义坏 / 动画建不起来，已打日志）。
	/// </summary>
	public static Plant create_plant(ModRegistries registries, Variant plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_registry.gd:83");
	}

	/// <summary>
	/// 数据表里的植物总数（不依赖注册表，用于日志 / 自检）
	/// </summary>
	public static int get_data_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/plant_registry.gd:97");
	}

	#endregion
}
