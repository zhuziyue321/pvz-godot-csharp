using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 植物行为组件基类：宿主 `Plant` + `PlantDef`，一株植物最多挂一个具体行为（射击 / 产阳光 / 爆炸 / 吞食）。
///
/// 为什么是组件而不是子类（红线 6）：植物 = 本体（血量 / 位置 / 动画）+ 行为组件，
/// 状态只存一份 —— 组件只推进「什么时候做什么」，动画与收场仍然走 `Plant` 的方法。
///
/// 场上查询的口径与 `ZombieEatComponent` 一致：植物与僵尸都挂在战场层（`BattleMap.get_lawn()`）
/// 下，组件只在自己宿主的**父节点**里找兄弟，不扫全场景、也不认识 `BattleManager`。
///
/// 子类要做的事：`_process()` 里推进自己的节拍，用 `param()` 读数据表里的行为参数；
/// 想打 / 产 / 炸时调用 `Plant` / `BulletRegistry` / `CoreEvents`，别自己改血量或队列释放。
///
/// 移植自 `src/core/plant/components/plant_behavior_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantBehaviorComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率（100 tick/s）：数据表里的 `launch_rate` / `mStateCountdown` 都是这个口径
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版一格的宽度（`BOARD_WIDTH` 前的格子口径；攻击框高度用格高 100）
	/// </summary>
	public const float CELL_WIDTH = 80.0f;

	public const float CELL_HEIGHT = 100.0f;

	/// <summary>
	/// 棋盘宽（原版 `BOARD_WIDTH` = 800）：默认攻击框一直延伸到棋盘右沿
	/// </summary>
	public const float BOARD_WIDTH = 800.0f;

	/// <summary>
	/// 宿主植物（`setup()` 成功后才有）
	/// </summary>
	public Plant plant = null;

	/// <summary>
	/// 植物定义（行为参数都从这里读）
	/// </summary>
	public PlantDef definition = null;

	/// <summary>
	/// 绑定宿主；在 `add_child()` **之前**调（组件的 `_ready()` 要用参数）
	/// </summary>
	public virtual void setup(Plant host, PlantDef def)
	{
		plant = host;
		definition = def;
	}

	/// <summary>
	/// 行为参数（没写用 [param fallback]）
	/// </summary>
	public Variant param(StringName key, Variant fallback = default)
	{
		if (definition == null)
		{
			return fallback;
		}
		return definition.get_param(key, fallback);
	}

	/// <summary>
	/// tick → 秒
	/// </summary>
	public static float ticks_to_seconds(float ticks)
	{
		return ticks / TICKS_PER_SECOND;
	}

	/// <summary>
	/// 本株还能不能干活（还活着、还没被释放、没在白天睡觉）
	/// </summary>
	public bool is_active()
	{
		return plant != null && IsInstanceValid(plant) && plant.is_alive()
				&& !plant.is_asleep();
	}

	#region 场上查询

	/// <summary>
	/// 同层里还活着的、仍然属于僵尸阵营的僵尸（父节点里的兄弟）
	///
	/// 被迷糊菇策反的僵尸已经换成植物阵营，植物这边不再把它当目标（原版 `mMindControlled` 排除）。
	/// </summary>
	public Godot.Collections.Array<Zombie> get_zombies()
	{
		var zombies = new Godot.Collections.Array<Zombie> {  };
		if (plant == null || !IsInstanceValid(plant))
		{
			return zombies;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return zombies;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is Zombie zombie && zombie.is_alive() && zombie.is_zombie_side())
			{
				zombies.Add(zombie);
			}
		}
		return zombies;
	}

	/// <summary>
	/// 同一格里压在本株下面的那株（叠种：咖啡豆下面睡着的蘑菇）
	/// </summary>
	public Plant get_plant_under()
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return null;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return null;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is Plant other && other != plant && other.is_alive()
					&& other.lane == plant.lane && other.col == plant.col
					&& other.stack_level == plant.stack_level - 1)
			{
				return other;
			}
		}
		return null;
	}

	/// <summary>
	/// 在 [param rect]（板坐标）里找同行、最靠前（x 最小）的僵尸；没有返回 null
	///
	/// 原版 `Plant::FindTargetZombie()`：取攻击框里 `mZombieRect.mX` 最小的那只（先打到最前面），
	/// 僵王不受行限制，重叠量 `&gt;= 0` 即可选中，并且要过 `EffectedByDamage(damage_flags)`。
	/// </summary>
	public Zombie find_zombie_in_rect(Rect2 rect, int damage_flags = DamageRangeFlags.ALL)
	{
		Zombie best = null;
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != plant.lane && !zombie.is_boss())
			{
				continue;
			}
			if (!zombie.effected_by_damage(damage_flags))
			{
				continue;
			}
			if (rect_overlap(rect, zombie.get_zombie_rect()) < 0.0f)
			{
				continue;
			}
			if (best == null || zombie.get_zombie_rect().Position.X < best.get_zombie_rect().Position.X)
			{
				best = zombie;
			}
		}
		return best;
	}

	/// <summary>
	/// 本关的传送门模式；不是斗转星移返回 null
	/// </summary>
	public PortalCombat get_portal_combat()
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return null;
		}
		var tree = plant.GetTree();
		return tree != null ? tree.GetFirstNodeInGroup(PortalCombat.GROUP) as PortalCombat : null;
	}

	/// <summary>
	/// 这一拍有没有该打的目标（原版 `Plant::FindTargetZombie()` 的取目标口径）
	///
	/// 传送门关里的豌豆 / 双发 / 仙人掌**完全**走 `CanTargetZombieWithPortals()`：
	/// 隔着门看不到就真的没目标，**不**再退回本行攻击框（原版 `needPortalCheck` 是替代，不是兜底）——
	/// 否则会朝「本行、但在最近一扇右门右侧」被门挡住的僵尸开火，子弹过门飞到别的行去。
	/// 其余情况照 [param attack_rect] 找同行僵尸（攻击框由各组件自己给，仙人掌两个姿态同一框）。
	/// </summary>
	public bool has_attack_target(Rect2 attack_rect, int damage_flags = DamageRangeFlags.ALL)
	{
		var mode = get_portal_combat();
		if (mode != null && PortalCombat.needs_portal_check(plant))
		{
			return mode.find_target_across_portals(plant, damage_flags) != null;
		}
		return find_zombie_in_rect(attack_rect, damage_flags) != null;
	}

	/// <summary>
	/// 圆形范围内的僵尸（原版 `Board::KillAllZombiesInRadius()`）
	///
	/// [param row_range] = 0 只打同行，1 = 上下各扩一行；判定用「圆心到僵尸矩形的距离 ≤ 半径」。
	/// 行过滤照原版 `abs(aRow - row) &lt; aRowRange` 前的僵王口径：僵王的行距恒按 0 算（任何 row_range 都跨行）。
	/// </summary>
	public Godot.Collections.Array<Zombie> get_zombies_in_radius(Vector2 center, float radius, int row_range, int damage_flags = DamageRangeFlags.ALL)
	{
		var out_zombies = new Godot.Collections.Array<Zombie> {  };
		foreach (Zombie zombie in get_zombies())
		{
			if (!zombie.effected_by_damage(damage_flags))
			{
				continue;
			}
			int row_dist = zombie.is_boss() ? 0 : Mathf.Abs(zombie.lane - plant.lane);
			if (row_dist > row_range)
			{
				continue;
			}
			if (distance_to_rect(center, zombie.get_zombie_rect()) > radius)
			{
				continue;
			}
			out_zombies.Add(zombie);
		}
		return out_zombies;
	}

	/// <summary>
	/// 这个组件自己管眨眼（地雷待发有独立节拍）：宿主 `Plant` 的通用眨眼计时就跳过
	/// </summary>
	public virtual bool handles_own_blink()
	{
		return false;
	}

	/// <summary>
	/// 状态机不在 `idle` 时还允不允许宿主起眨眼
	///
	/// 原版 `DoBlink()` 只排除少数姿态（仙人掌高姿态 / 磁力菇吸铁 / 胆小菇趴下 …），
	/// 地刺这种「攻击段就是待机姿态抖一下」的照常眨。默认 false：动作段一律不叠眨眼。
	/// </summary>
	public virtual bool allows_idle_blink()
	{
		return false;
	}

	/// <summary>
	/// 把自己还在走的「状态倒计时」压到 [param seconds] 秒以内
	///
	/// 只有坚不可摧的阶间会用（原版 `Challenge::LastStandCompletedStage()`：把大嘴花消化 /
	/// 玉米炮装填 / 磁力菇吸铁与充能的 `mStateCountdown` 压到 200 tick，让它们赶在下一阶前就绪）。
	/// 默认什么都不做。
	/// </summary>
	public virtual void cap_state_countdown(float seconds)
	{
	}

	/// <summary>
	/// 矩形重叠量（原版 `Board::GetRectOverlap()`）
	///
	/// **只算横轴**：`min(右沿) - max(左沿)`，可为负，Y 完全不参与。
	/// 原版所有索敌 / 命中都只看 X —— 抛射类（瓜 / 卷心菜）的 `mY` 含飞行高度，
	/// 靠「不看 Y」才打得中同一行的僵尸；改成二维会在接投手后永远不命中。
	/// </summary>
	public static float rect_overlap(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
				- Mathf.Max(a.Position.X, b.Position.X);
	}

	/// <summary>
	/// 点到矩形的最短距离（点落在矩形里是 0）
	/// </summary>
	public static float distance_to_rect(Vector2 point, Rect2 rect)
	{
		var nearest = point.Clamp(rect.Position, rect.Position + rect.Size);
		return point.DistanceTo(nearest);
	}

	#endregion
}
