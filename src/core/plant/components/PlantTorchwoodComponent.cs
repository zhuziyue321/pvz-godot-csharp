using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 火炬树桩：照原版 `Plant::UpdateTorchwood()`。
///
/// 每帧看场上（与植物同层）的子弹：同一行、穿过火炬树桩右侧 `Rect(mX + 50, mY, 30, 100)`
/// 且横轴重叠 ≥ 10 的
///   · 普通豌豆（`pvz:pea`）→ 火豌豆（`pvz:fireball`，伤害 40 + 同行 1/3 溅射）；
///   · 寒冰豌豆（`pvz:snowpea`）→ 普通豌豆（伤害 20，冰冻效果一起消失）；
/// 换弹时把位置 / 行 / 存活时间 / 弹道（`mMotionType` + `mVelY`）原样接过去（原版 `ConvertToFireball()` / `ConvertToPea()`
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

	/// <summary>
	/// 本帧要换的弹（每帧复用；`_Process` 里先收集再换，避免边遍历边改子节点）
	/// </summary>
	private readonly List<Bullet> _pending = new();

	public static readonly StringName FIREBALL = "pvz:fireball";

	private float _attack_left = ATTACK_LEFT;

	private float _attack_width = ATTACK_WIDTH;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_attack_left = param("attack_left", ATTACK_LEFT).AsSingle();
		_attack_width = param("attack_width", ATTACK_WIDTH).AsSingle();
	}

	public override void _Process(double _delta)
	{
		if (!is_active())
		{
			return;
		}
		// 原版 `UpdateTorchwood()` 同一处调 `ClearFogAroundPlant(this, 1)`：只清自己这一格
		BattleMap map = plant.find_battle_map();
		if (map != null)
		{
			map.clear_fog_area(plant.col, plant.lane, 0, 0);
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var zone = new Rect2(plant.Position + new Vector2(_attack_left, 0.0f),
				new Vector2(_attack_width, CELL_HEIGHT));
		// 先收集再换：换弹会往同一层加新子弹、删旧子弹，边遍历边改子节点会漏弹
		_pending.Clear();
		int child_count = parent.GetChildCount();
		for (int index = 0; index < child_count; index++)
		{
			Node child = parent.GetChild(index);
			if (child is not Bullet bullet || !bullet.is_alive() || bullet.definition == null)
			{
				continue;
			}
			if (bullet.lane != plant.lane)
			{
				continue;
			}
			if (bullet.definition.id != PEA && bullet.definition.id != SNOW_PEA)
			{
				continue;
			}
			if (rect_overlap(zone, bullet.get_collision_rect()) < MIN_OVERLAP)
			{
				continue;
			}
			_pending.Add(bullet);
		}
		foreach (Bullet bullet in _pending)
		{
			_convert(bullet);
		}
	}

	/// <summary>
	/// 换弹：旧弹静默消失，新弹接着旧弹的位置 / 行 / 年龄 / **弹道**飞
	///
	/// 原版 `ConvertToFireball()` / `ConvertToPea()` 改的是同一颗 `Projectile` 的 `mProjectileType`，
	/// `mMotionType` / `mVelX` / `mVelY` 一概不动；这里换了实例，就得把这几项显式接过去，
	/// 否则三重射手的斜飞弹（`MOTION_THREEPEATER`）会退回定义的直线弹道，当场变成向右平飞。
	/// </summary>
	public void _convert(Bullet bullet)
	{
		if (bullet == null || !IsInstanceValid(bullet) || !bullet.is_alive())
		{
			return;
		}
		// 原版 `if (mHitTorchwoodGridX == theGridX) return;`：同一根火炬不重复换
		if (bullet.hit_torchwood_col == plant.col)
		{
			return;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var target_id = bullet.definition.id == PEA ? FIREBALL : PEA;
		var converted = BulletRegistry.create(ModLoader.Instance.registries, target_id,
				Entity.Faction.PLANT, plant);
		if (converted == null)
		{
			Log.Warn($"火炬树桩：{bullet.definition.id} 换不成 {target_id}");
			return;
		}
		converted.set_cell(bullet.lane);
		parent.AddChild(converted);
		StringName motion = bullet.get_motion();
		if (motion != BulletDef.MOTION_STRAIGHT)
		{
			converted.set_motion_override(motion);
		}
		/* 三重射手的上下两颗靠 direction_index 定 velY 的正负（0 = 向上、1 = 向下），
		   换弹时按旧弹此刻的 velY 选，别一律给 0 */
		int direction = bullet.velocity.Y < 0.0f ? 0 : 1;
		converted.launch(bullet.Position, direction, null, bullet.shadow_y);
		/* 原版保留 `mVelX` / `mVelY`：斜飞弹已经衰减过一段的 velY 也照抄，弧线不断档 */
		converted.velocity = new Vector2(converted.velocity.X, bullet.velocity.Y);
		converted.age = bullet.age;
		converted.hit_torchwood_col = plant.col;
		bullet.die();
	}
}
