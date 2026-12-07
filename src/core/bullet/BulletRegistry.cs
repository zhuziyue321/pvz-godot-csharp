using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `bullet` 注册表：子弹 id → `BulletDef`（静态数据 + 贴图 / 动画场景 + 运动参数）。
///
/// 登记时机与植物 / 僵尸一致：`CoreBattleContent.register_all()`，
/// 早于任何模组 `on_load()`。本类不引用 `ModLoader`（避免脚本环），取用方自己传
/// `ModLoader.registries` 进来。
///
/// 移植自 `src/core/bullet/bullet_registry.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BulletRegistry : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "bullet";

	#region 登记

	/// <summary>
	/// 把 `BulletData.BULLETS` 全部登记进 `bullet` 表；返回成功条数
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_registry.gd:15");
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取子弹定义；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static BulletDef find(ModRegistries registries, Variant bullet_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_registry.gd:39");
	}

	/// <summary>
	/// 已登记的子弹 id（登记顺序 = `BulletData.BULLETS`）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_registry.gd:50");
	}

	/// <summary>
	/// 建一颗子弹实体（**只创建、不入场景树**，调用方负责 `add_child` / `free`）
	///
	/// 从 `BulletDef.scene_path` 实例化对应 `.tscn`；失败返回 null
	/// （未登记 / 场景坏 / 根节点不是 `Bullet`，已打日志）。
	/// [param faction_] 阵营；传 `NONE` 且给了 `source_` 时取发射者阵营
	/// </summary>
	public static Bullet create(ModRegistries registries, Variant bullet_id, Entity.Faction faction_ = Entity.Faction.NONE, Entity source_ = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_registry.gd:66");
	}

	/// <summary>
	/// 建并发射一颗（`direction_index` 给杨桃选方向，`target` 给追踪弹用）；不入树
	/// </summary>
	public static Bullet spawn(ModRegistries registries, Variant bullet_id, Vector2 from, Entity.Faction faction_ = Entity.Faction.NONE, Entity source_ = null, int direction_index = 0, Node2D target = null, float shadow_y_arg = float.NaN)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_registry.gd:90");
	}

	/// <summary>
	/// 杨桃的 5 个发射角度（度）；非杨桃返回空
	/// </summary>
	public static float[] get_star_angles(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_registry.gd:102");
	}

	/// <summary>
	/// 数据表里的子弹总数（不依赖注册表，用于日志 / 自检）
	/// </summary>
	public static int get_data_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_registry.gd:108");
	}

	#endregion
}
