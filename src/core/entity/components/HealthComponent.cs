using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 实体血量组件：血量状态的**唯一真相源**，宿主（`Entity`）只转发不复制（红线 6）。
///
/// 为什么单独一个节点而不是宿主上的两个 `var`：植物与僵尸都要「上限 / 当前 / 扣血 / 死亡」，
/// 把这几件事收进一个组件，将来加护盾、减伤、分段外观（坚果三段）都改这一处，宿主不用动。
///
/// 边界：本组件只做**纯血量结算**（`apply_damage()` / `heal()` / `kill()`）。
/// 伤害的修饰（模组事件 `entity.damage`、宿主 `Entity._modify_damage()`）与 `entity.damaged`
/// 都在 `Entity.take_damage()` 那一条管线里，见 `docs/模块/伤害.md` §2 —— 别在这里再发一遍。
///
/// 死亡信号只发一次：血量到 0 后 `apply_damage()` / `kill()` 再调用都不再发（宿主 `die()` 也有一次守卫）。
///
/// 移植自 `src/core/entity/components/health_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class HealthComponent : Node
{
	/// <summary>
	/// 血量变化（扣血 / 回血 / 处决都会发；参数是**变化后**的当前值与上限）
	/// </summary>
	[Signal]
	public delegate void health_changedEventHandler(int current, int maximum);

	/// <summary>
	/// 血量归零（只在第一次归零时发）
	/// </summary>
	[Signal]
	public delegate void diedEventHandler();

	/// <summary>
	/// 血量上限（至少 1：0 上限的实体没有意义，装配时就夹住）
	/// </summary>
	public int maximum = 1;

	/// <summary>
	/// 当前血量（0 = 已死）
	/// </summary>
	public int current = 1;

	/// <summary>
	/// 装配上限并把当前拉满；重复调用等于重开一份血量
	/// </summary>
	public void setup(int max_health)
	{
		maximum = Math.Max(max_health, 1);
		current = maximum;
		EmitSignal(SignalName.health_changed, current, maximum);
	}

	public bool is_alive()
	{
		return current > 0;
	}

	/// <summary>
	/// 扣血（纯结算），返回扣完剩余；`amount &lt;= 0` 或已死不做事
	///
	/// 修饰与事件都不在这里：调用方只该从 `Entity.take_damage()` 进来，本函数只负责改数字。
	/// </summary>
	public int apply_damage(int amount)
	{
		if (amount <= 0 || current <= 0)
		{
			return current;
		}
		return _apply_delta(-amount);
	}

	/// <summary>
	/// 回血，返回回完剩余；已死不复活（要复活就重建实体，别把死掉的节点拉回来）
	/// </summary>
	public int heal(int amount)
	{
		if (amount <= 0 || current <= 0)
		{
			return current;
		}
		var before = current;
		var left = _apply_delta(amount);
		if (left > before)
		{
			CoreEvents.emit(CoreEvents.ENTITY_HEALED, new GodotDictionary
			{
				{ (Variant)"entity", (Variant)GetParent() },
				{ (Variant)"amount", (Variant)(left - before) },
				{ (Variant)"health", (Variant)left },
				{ (Variant)"maximum", (Variant)maximum },
			});
		}
		return left;
	}

	/// <summary>
	/// 直接归零（处决 / 铲除 / 清场）：与扣血走同一条死亡信号，但不经过任何减伤
	/// </summary>
	public void kill()
	{
		if (current <= 0)
		{
			return;
		}
		current = 0;
		EmitSignal(SignalName.health_changed, current, maximum);
		EmitSignal(SignalName.died);
	}

	/// <summary>
	/// 当前血量占比（0~1；给血条 / 分段外观用）
	/// </summary>
	public float get_ratio()
	{
		if (maximum <= 0)
		{
			return 0.0f;
		}
		return (float)current / (float)maximum;
	}

	/// <summary>
	/// 统一写入口：夹住边界、发信号、归零发死亡
	/// </summary>
	public int _apply_delta(int delta)
	{
		current = Math.Clamp(current + delta, 0, maximum);
		EmitSignal(SignalName.health_changed, current, maximum);
		if (current == 0)
		{
			EmitSignal(SignalName.died);
		}
		return current;
	}
}
