using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 火炬树桩：照原版 `Plant::UpdateTorchwood()`。
///
/// 每帧看场上（与植物同层）的子弹：同一行、穿过火炬树桩右侧 `Rect(mX + 50, mY, 30, 100)`
/// 且横轴重叠 ≥ 10 的
///   · 普通豌豆（`pvz:pea`）→ 火豌豆（`pvz:fireball`，伤害 40 + 同行 1/3 溅射）；
///   · 寒冰豌豆（`pvz:snowpea`）→ 普通豌豆（伤害 20，冰冻效果一起消失）；
/// 换弹时把位置 / 行 / 存活时间原样接过去（原版 `ConvertToFireball()` / `ConvertToPea()`
/// 改的是同一颗 `Projectile` 的 `mProjectileType`），旧的这颗静默收场、不播命中特效。
///
/// 移植自 `src/core/plant/components/plant_torchwood_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantTorchwoodComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `GetPlantAttackRect(WEAPON_PRIMARY)` 的 SEED_TORCHWOOD 分支
	/// </summary>
	public const float ATTACK_LEFT = 50.0f;

	public const float ATTACK_WIDTH = 30.0f;

	/// <summary>
	/// 原版 `GetRectOverlap(aAttackRect, aProjectile-&gt;GetProjectileRect()) &gt;= 10`
	/// </summary>
	public const float MIN_OVERLAP = 10.0f;

	/// <summary>
	/// 被转化的两种弹
	/// </summary>
	public static readonly StringName PEA = "pvz:pea";

	public static readonly StringName SNOW_PEA = "pvz:snowpea";

	public static readonly StringName FIREBALL = "pvz:fireball";

	private float _attack_left = ATTACK_LEFT;

	private float _attack_width = ATTACK_WIDTH;

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_torchwood_component.gd:26");
	}

	public override void _Process(double _delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_torchwood_component.gd:32");
	}

	/// <summary>
	/// 换弹：旧弹静默消失，新弹接着旧弹的位置 / 行 / 年龄飞
	/// </summary>
	public void _convert(Bullet bullet)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_torchwood_component.gd:62");
	}
}
