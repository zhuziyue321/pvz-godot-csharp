using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 梯子僵尸（原版 `ZOMBIE_LADDER`）的扛梯 / 架梯行为。
///
/// 原版 `Zombie::UpdateLadder()`：扛着梯子（`PHASE_LADDER_CARRYING`）时只找
/// **坚果 / 高坚果 / 南瓜头**，且该格还没有梯子；走到攻击框重叠就停下播
/// `anim_placeladder`（24fps、播一次停住），播完在格子上 `AddALadder()`、
/// 播 `SOUND_LADDER_ZOMBIE`、`DetachShield()`（摘掉 500 梯盾），然后自己先爬过去。
///
/// 扛梯期间不啃任何植物（原版 `CanTargetPlant()` 只认上面三种目标）；
/// 梯盾被打破（`mShieldHealth == 0`）后梯子没了，恢复普通僵尸的走 / 啃。
/// 架出去的梯子对所有僵尸生效，爬梯本身归 `ZombieClimbComponent`。
///
/// 移植自 `src/core/zombie/components/zombie_ladder_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieLadderComponent : Node
{
	/// <summary>
	/// 梯子只架在这三种植物上（原版 `ATTACKTYPE_LADDER` 的目标）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> LADDER_TARGET_IDS = new Godot.Collections.Array<StringName> { "pvz:wall_nut", "pvz:tall_nut", "pvz:pumpkin" };

	/// <summary>
	/// 原版 `GetRectOverlap(...) &gt;= 20` 才算够到
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// `placeladder` 缺失时的兜底时长（模组品种）
	/// </summary>
	public const float PLACE_FALLBACK_SECONDS = 0.9f;

	/// <summary>
	/// 原版架梯音效 `SOUND_LADDER_ZOMBIE`
	/// </summary>
	public const string SOUND_PLACE = "res://pak/sounds/ladder_zombie.ogg";

	private Zombie _zombie = null;

	/// <summary>
	/// 还扛着梯子、行为生效
	/// </summary>
	private bool _active = false;

	/// <summary>
	/// 正在播 `placeladder`，播完才真正落梯
	/// </summary>
	private bool _placing = false;

	private float _timer = 0.0f;

	private Plant _target = null;

	public void setup(Zombie host)
	{
		_zombie = host;
		if (_zombie == null || _zombie.definition == null || !_zombie.definition.is_ladder())
		{
			return;
		}
		_active = _zombie.shield_health > 0;
		if (_active)
		{
			// 扛梯期间不啃：原版只对坚果 / 高坚果 / 南瓜头有目标，其他植物直接走过
			_zombie.set_eat_blocked(true);
		}
	}

	public override void _Process(double delta)
	{
		if (!_active || _zombie == null || !_zombie.is_alive())
		{
			return;
		}
		if (_zombie.is_frozen())
		{
			return;
		}
		// 梯盾先被打碎：梯子没了，恢复普通僵尸
		if (_zombie.shield_health <= 0)
		{
			_stop();
			return;
		}
		if (_placing)
		{
			_timer -= (float)delta;
			if (_timer <= 0.0f)
			{
				_finish_place();
			}
			return;
		}
		if (!_zombie.can_walk())
		{
			return;
		}
		Plant plant = _find_target();
		if (plant != null)
		{
			_begin_place(plant);
		}
	}

	/// <summary>
	/// 找同行、攻击框重叠 ≥ 20、且该格还没有梯子的坚果 / 高坚果 / 南瓜头（叠种取最上层）
	/// </summary>
	public Plant _find_target()
	{
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 zombie_rect = _zombie.get_attack_rect();
		var attack = new Rect2(_zombie.Position + zombie_rect.Position, zombie_rect.Size);
		Plant best = null;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive())
			{
				continue;
			}
			if (!LADDER_TARGET_IDS.Contains(plant.id))
			{
				continue;
			}
			if (plant.lane != _zombie.lane)
			{
				continue;
			}
			if (_zombie.has_ladder_at(plant))
			{
				continue;
			}
			if (_rect_overlap(attack, plant.get_collision_rect()) < MIN_OVERLAP)
			{
				continue;
			}
			if (best == null || plant.stack_level > best.stack_level)
			{
				best = plant;
			}
		}
		return best;
	}

	public void _begin_place(Plant plant)
	{
		_target = plant;
		_placing = true;
		_zombie.stop_eating();
		_zombie.set_eat_blocked(true);
		float seconds = _zombie.play_ladder_place();
		_timer = seconds > 0.0f ? seconds : PLACE_FALLBACK_SECONDS;
	}

	/// <summary>
	/// 架梯动画播完：落梯 → 摘梯盾 → 自己先爬过去
	/// </summary>
	public void _finish_place()
	{
		_placing = false;
		Plant plant = _target;
		_target = null;
		if (plant == null || !GodotObject.IsInstanceValid(plant) || !plant.is_alive())
		{
			// 目标在架梯途中没了：继续扛梯找下一个
			_zombie.set_motion_hold(false);
			_zombie.play_walk(0.0f);
			return;
		}
		if (_zombie.shield_health <= 0)
		{
			_stop();
			return;
		}
		if (!(_zombie.ladder_add_service.Target != null || _zombie.ladder_add_service.Delegate != null))
		{
			_stop();
			return;
		}
		_zombie.ladder_add_service.Call(plant.lane, plant.col);
		_zombie.detach_carried_ladder();
		_play_place_sound();
		_active = false;
		_zombie.set_motion_hold(false);
		if (!_zombie.try_climb_ladder(plant))
		{
			_zombie.set_eat_blocked(false);
		}
	}

	/// <summary>
	/// 梯子没了（梯盾碎 / 没有落梯服务）：解除扛梯限制，按普通僵尸继续
	/// </summary>
	public void _stop()
	{
		_active = false;
		_placing = false;
		_target = null;
		if (_zombie == null)
		{
			return;
		}
		_zombie.set_motion_hold(false);
		_zombie.set_eat_blocked(false);
		_zombie.play_walk(0.0f);
	}

	public void _play_place_sound()
	{
		if (!_zombie.IsInsideTree())
		{
			return;
		}
		AudioStream stream = AssetRegistry.get_audio(SOUND_PLACE);
		if (stream == null)
		{
			Log.Warn($"梯子僵尸：缺少音效 {SOUND_PLACE}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴交集
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
			- Mathf.Max(a.Position.X, b.Position.X);
	}
}
