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
		if (registries == null)
		{
			Log.Error("BulletRegistry：注册表集合不可用，子弹登记被跳过");
			return 0;
		}
		registries.define_schema(TABLE, EntrySchema.ForObject<BulletDef>("bullet"));
		int registered = 0;
		foreach (GodotDictionary data in BulletData.BULLETS)
		{
			BulletDef def = BulletDef.from_dict(data);
			if (def.id == "")
			{
				Log.Error($"BulletRegistry：子弹数据缺 id，登记被跳过（{def.display_name}）");
				continue;
			}
			if (def.scene_path == "")
			{
				Log.Error($"BulletRegistry：子弹 {def.id} 没有场景，登记被跳过");
				continue;
			}
			if (def.texture_path == "" && def.reanim_path == "")
			{
				Log.Error($"BulletRegistry：子弹 {def.id} 没有贴图也没有动画场景，登记被跳过");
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
	/// 按 id 取子弹定义；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static BulletDef find(ModRegistries registries, Variant bullet_id)
	{
		return RegistryAccess.find<BulletDef>(registries, TABLE, bullet_id);
	}

	/// <summary>
	/// 已登记的子弹 id（登记顺序 = `BulletData.BULLETS`）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		return RegistryAccess.ids(registries, TABLE);
	}

	/// <summary>
	/// 联机客户端的子弹闸门：返回 true = 本地一颗都不造（伤害以房主为准）
	///
	/// 单机 / 房主不挂（null）。客户端的植物照样跑开火节拍与动画，只是不放弹 ——
	/// 子弹不做同步（见 `docs/模块/联机.md` 的「已知裁剪」），僵尸掉血 / 死亡由快照抹平。
	/// </summary>
	public static System.Func<StringName, Entity, bool> spawn_gate = null;

	/// <summary>
	/// 建一颗子弹实体（**只创建、不入场景树**，调用方负责 `add_child` / `free`）
	///
	/// 从 `BulletDef.scene_path` 实例化对应 `.tscn`；失败返回 null
	/// （未登记 / 场景坏 / 根节点不是 `Bullet`，已打日志）。
	/// [param faction_] 阵营；传 `NONE` 且给了 `source_` 时取发射者阵营
	/// [param from_host] 联机镜像专用后门：`true` 时不过发射闸门（只有 `NetplaySnapshot` 会传）
	/// </summary>
	public static Bullet create(ModRegistries registries, Variant bullet_id, Entity.Faction faction_ = Entity.Faction.NONE, Entity source_ = null, bool from_host = false)
	{
		if (!from_host && spawn_gate != null)
		{
			var gated_id = bullet_id.VariantType == Variant.Type.StringName
				? bullet_id.AsStringName()
				: new StringName(bullet_id.AsString());
			if (spawn_gate(gated_id, source_))
			{
				return null;
			}
		}
		BulletDef def = find(registries, bullet_id);
		if (def == null)
		{
			Log.Error($"BulletRegistry：没有登记子弹 {bullet_id}");
			return null;
		}
		Node instance = AssetRegistry.instantiate(def.scene_path);
		if (instance == null)
		{
			Log.Error($"BulletRegistry：子弹场景实例化失败（{def.scene_path}）");
			return null;
		}
		Bullet bullet = instance as Bullet;
		if (bullet == null)
		{
			Log.Error($"BulletRegistry：子弹场景根不是 Bullet（{def.scene_path}）");
			instance.Free();
			return null;
		}
		bullet.Name = "Bullet";
		if (!bullet.setup(def, faction_, source_))
		{
			bullet.Free();
			return null;
		}
		return bullet;
	}

	/// <summary>
	/// 建并发射一颗（`direction_index` 给杨桃选方向，`target` 给追踪弹用）；不入树
	/// </summary>
	public static Bullet spawn(ModRegistries registries, Variant bullet_id, Vector2 from, Entity.Faction faction_ = Entity.Faction.NONE, Entity source_ = null, int direction_index = 0, Node2D target = null, float shadow_y_arg = float.NaN, bool from_host = false)
	{
		Bullet bullet = create(registries, bullet_id, faction_, source_, from_host);
		if (bullet == null)
		{
			return null;
		}
		bullet.launch(from, direction_index, target, shadow_y_arg);
		return bullet;
	}

	/// <summary>
	/// 杨桃的 5 个发射角度（度）；非杨桃返回空
	/// </summary>
	public static float[] get_star_angles(ModRegistries registries)
	{
		BulletDef def = find(registries, "pvz:star");
		return def != null ? def.star_angles : new float[] { };
	}

	/// <summary>
	/// 数据表里的子弹总数（不依赖注册表，用于日志 / 自检）
	/// </summary>
	public static int get_data_count()
	{
		return BulletData.BULLETS.Count;
	}

	#endregion
}
