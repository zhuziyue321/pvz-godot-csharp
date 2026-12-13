using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 咖啡豆：照原版 `Plant::UpdateCoffeeBean()`。
///
/// 种在睡着的蘑菇头上（叠种一层），叫醒下面那株，自己播 `anim_crumble` 后消失。
/// 原版是 `mWakeUpCounter = 100` 慢慢醒（睡姿压弹 1 秒后才真睁眼），走
/// `Plant.wake_up_from_coffee()`；昼夜切换那种直接醒走 `Plant.wake_up()`。
///
/// 种下去时咖啡豆只占 `stack_level = 1`，下面的蘑菇仍是本格的主植物（见 `BattleManager`）。
///
/// 移植自 `src/core/plant/components/plant_wake_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantWakeComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `anim_crumble` 播完即 `Die()`；缺动画时按 0.6 秒兜底
	/// </summary>
	public const float CRUMBLE_FALLBACK_SECONDS = 0.6f;

	private bool _done = false;

	private float _fallback = CRUMBLE_FALLBACK_SECONDS;

	public override void _Ready()
	{
		Callable.From(_wake).CallDeferred();
	}

	public override void _Process(double delta)
	{
		if (_done || !is_active())
		{
			return;
		}
		_fallback -= (float)delta;
		if (_fallback <= 0.0f)
		{
			_finish();
		}
	}

	#region 内部

	/// <summary>
	/// 叫醒下面那株睡着的（原版 `GetTopPlantAt(..., TOPPLANT_ONLY_NORMAL_POSITION)`：
	/// 取的是「普通槽」那一株，南瓜头罩着睡蘑菇时，被叫醒的也是里面那株蘑菇）
	/// </summary>
	public void _wake()
	{
		if (!is_active())
		{
			return;
		}
		var under = _find_sleeping_below();
		if (under != null)
		{
			under.wake_up_from_coffee();
		}
		if (!play_action("crumble", false, 1.0f, Plant.TRANSITION_BLEND_SECONDS))
		{
			_fallback = 0.0f;
			return;
		}
		// 碎掉动画按其数据时长计时收尾（不监听动画结束）
		_fallback = _role_seconds("crumble", 1.0f, CRUMBLE_FALLBACK_SECONDS);
	}

	/// <summary>
	/// 某角色按给定倍速播完要几秒（按动画资源时长折算；读不到用 [param fallback]）
	/// </summary>
	public float _role_seconds(StringName role, float speed, float fallback)
	{
		if (definition == null || plant == null)
		{
			return fallback;
		}
		float clip = plant.clip_seconds(definition.get_animation_name(role));
		if (clip <= 0.0f)
		{
			return fallback;
		}
		return clip / Mathf.Max(speed, 0.01f);
	}

	/// <summary>
	/// 本格栈里、自己下面最近的一株睡着的植物（没有返回 null）
	/// </summary>
	private Plant _find_sleeping_below()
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
		Plant best = null;
		foreach (Node child in parent.GetChildren())
		{
			if (child is Plant other && other != plant && other.is_alive()
					&& other.lane == plant.lane && other.col == plant.col
					&& other.stack_level < plant.stack_level && other.is_asleep()
					&& (best == null || other.stack_level > best.stack_level))
			{
				best = other;
			}
		}
		return best;
	}

	public void _finish()
	{
		if (_done || !is_active())
		{
			return;
		}
		_done = true;
		plant.die();
	}

	/// <summary>
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		if (definition == null || plant == null)
		{
			return false;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == "")
		{
			return false;
		}
		return plant.play_animation(anim_name, loop, speed, blend_seconds);
	}

	#endregion
}
