using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 咬咬碑：照原版 `Plant::UpdateGraveBuster()`。
///
///   · `STATE_GRAVEBUSTER_LANDING`：播 `anim_land`，播完（`mLoopCount &gt; 0`）→ 换 `anim_idle`
///     （12 fps 循环）+ `PARTICLE_GRAVE_BUSTER`（每 tick 撒碎石），`mStateCountdown = 400`；
///   · 400 tick（4 秒）后：咬掉本格墓碑（原版 `GetGraveStoneAt()`；本作走 `pvz:gravestone` 组 +
///     本格矩形，节点需暴露 `remove_grave()`），撒 `PARTICLE_GRAVE_BUSTER_DIE`，`Die()`。
///
/// 墓碑的生成 / 占位 / 校验在 `grave_stone.gd` + `BattleManager`（见 `docs/模块/墓碑.md`）。
///
/// 移植自 `src/core/plant/components/plant_grave_buster_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantGraveBusterComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `mStateCountdown = 400`
	/// </summary>
	public const float EAT_SECONDS = 4.0f;

	/// <summary>
	/// 原版 `PlayBodyReanim("anim_idle", LOOP, 10, 12.0f)`
	/// </summary>
	public const float IDLE_FPS = 12.0f;

	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// `GraveBuster.xml`：每 tick 20 颗、方块发射器（±25 / -10~-18）、向上 140°~220°
	/// </summary>
	public static readonly GodotDictionary GRAVE_BUSTER_PARTICLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/RockSmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_rate", (Variant)20.0f },
		{ (Variant)"spawn_rate_end", (Variant)20.0f },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)400 },
		{ (Variant)"scale_min", (Variant)0.3f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)25.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-18.0f), (Variant)(-10.0f) } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)140.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
	};

	/// <summary>
	/// 原版 `PARTICLE_GRAVE_BUSTER_DIE`：一撮碎石（不再持续，短促一把）
	/// </summary>
	public static readonly GodotDictionary GRAVE_BUSTER_DIE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/RockSmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"count_min", (Variant)10 },
		{ (Variant)"count_max", (Variant)14 },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)60 },
		{ (Variant)"scale_min", (Variant)0.3f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)25.0f },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)140.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
	};

	/// <summary>
	/// 墓碑节点组（本作墓碑模块未接；将来按这个组登记就能被咬掉）
	/// </summary>
	public static readonly StringName GRAVESTONE_GROUP = "pvz:gravestone";

	/// <summary>
	/// 落地那一下的音效（原版 `Plant::Plant()` 的 `FOLEY_GRAVEBUSTERCHOMP`）
	/// </summary>
	public const string CHOMP_FOLEY = "res://pak/sounds/gravebusterchomp.ogg";

	/// <summary>
	/// 啃食期间本体最多往下沉多少（原版 `Plant::Draw()`：`aOffsetY += TodAnimateCurve(400, 0, countdown, 0, 30)`）
	/// </summary>
	public const float EAT_SINK = 30.0f;

	public enum GraveState
	{
		LANDING,
		EATING,
	}

	private GraveState _state = GraveState.LANDING;

	private float _countdown = EAT_SECONDS;

	private bool _chomping = false;

	/// <summary>
	/// 本格的墓碑（啃食时每帧把进度写回去，让碑顶越啃越矮）
	/// </summary>
	private GraveStone _grave = null;

	public override void _Ready()
	{
		if (plant != null && plant.animator != null)
		{
			plant.animator.Connect("animation_finished", Callable.From<StringName>(_on_animation_finished));
		}
		Callable.From(_start_landing).CallDeferred();
	}

	public override void _Process(double delta)
	{
		if (!is_active() || _state != GraveState.EATING)
		{
			return;
		}
		_countdown -= (float)delta;
		var progress = Mathf.Clamp(1.0f - _countdown / EAT_SECONDS, 0.0f, 1.0f);
		_update_eat_visual(progress);
		if (_countdown <= 0.0f)
		{
			_finish();
		}
	}

	#region 内部

	/// <summary>
	/// 落地：`anim_land` 播完再开始啃（缺动画就直接啃）；原版在种下这一拍就播咬的音效
	/// </summary>
	public void _start_landing()
	{
		if (!is_active())
		{
			return;
		}
		_state = GraveState.LANDING;
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(CHOMP_FOLEY));
		if (!play_action("land", false, 1.0f))
		{
			_start_eating();
		}
	}

	public void _on_animation_finished(StringName anim_name)
	{
		if (!is_active() || definition == null || _state != GraveState.LANDING)
		{
			return;
		}
		if (anim_name == definition.get_animation_name("land"))
		{
			_start_eating();
		}
	}

	/// <summary>
	/// 开始啃：`anim_idle` 循环 + 碎石粒子，4 秒后收工
	/// </summary>
	public void _start_eating()
	{
		if (_state == GraveState.EATING || !is_active())
		{
			return;
		}
		_state = GraveState.EATING;
		_countdown = EAT_SECONDS;
		_chomping = true;
		// 原版 `PlayBodyReanim("anim_idle", LOOP, 10, 12.0f)`：落地姿势 → 低头啃，混 10 tick
		play_action("idle", true, IDLE_FPS / REANIM_FPS, Plant.SHORT_BLEND_SECONDS);
		_grave = _find_gravestone();
		_update_eat_visual(0.0f);
		_spawn_particle(GRAVE_BUSTER_PARTICLE);
	}

	/// <summary>
	/// 4 秒到：咬掉本格墓碑（有的话），撒一把碎石，消失
	/// </summary>
	public void _finish()
	{
		if (!is_active() || !_chomping)
		{
			return;
		}
		_chomping = false;
		_eat_gravestone();
		_reset_eat_visual();
		_spawn_particle(GRAVE_BUSTER_DIE);
		// 原版 `mBoard->DropLootPiece(mX + 40, mY, 12)`：咬完在顶上掉一颗 12 阳光
		CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
		{
			{ (Variant)"position", (Variant)(plant.Position + new Vector2(40.0f, 0.0f)) },
			{ (Variant)"value", (Variant)12 },
			{ (Variant)"scale", (Variant)0.5f },
			{ (Variant)"plant", (Variant)plant },
		});
		plant.die();
	}

	/// <summary>
	/// 啃食进度写回：本体往下沉最多 30 px（原版 `Plant::Draw()` 的 `aOffsetY`），
	/// 同时把进度交给墓碑（碑顶 10→40 px 被啃掉）
	/// </summary>
	public void _update_eat_visual(float progress)
	{
		if (plant == null)
		{
			return;
		}
		var clamped = Mathf.Clamp(progress, 0.0f, 1.0f);
		if (plant.animator != null)
		{
			plant.animator.Position = new Vector2(plant.animator.Position.X, EAT_SINK * clamped);
		}
		if (_grave != null && IsInstanceValid(_grave) && !_grave.is_dying())
		{
			_grave.set_eat_progress(clamped);
		}
	}

	public void _reset_eat_visual()
	{
		if (plant != null && plant.animator != null)
		{
			plant.animator.Position = new Vector2(plant.animator.Position.X, 0.0f);
		}
	}

	/// <summary>
	/// 找本格的墓碑（节点组 + 同一格）；没有就是咬空
	/// </summary>
	public GraveStone _find_gravestone()
	{
		var parent = plant != null ? plant.GetParent() : null;
		if (parent == null)
		{
			return null;
		}
		foreach (Node node in GetTree().GetNodesInGroup(GRAVESTONE_GROUP))
		{
			var grave = node as GraveStone;
			if (grave == null || grave.GetParent() != parent || grave.is_dying())
			{
				continue;
			}
			if (_same_cell(grave))
			{
				return grave;
			}
		}
		return null;
	}

	/// <summary>
	/// 找本格的墓碑节点并移除（节点组 + 同一格；没有就是咬空）
	/// </summary>
	public void _eat_gravestone()
	{
		var known = _grave != null && IsInstanceValid(_grave) ? _grave : null;
		if (known != null)
		{
			known.remove_grave();
			return;
		}
		var parent = plant.GetParent();
		if (parent == null)
		{
			return;
		}
		foreach (Node node in GetTree().GetNodesInGroup(GRAVESTONE_GROUP))
		{
			var item = node as Node2D;
			if (item == null || item.GetParent() != parent)
			{
				continue;
			}
			if (!_same_cell(item))
			{
				continue;
			}
			if (item.HasMethod("remove_grave"))
			{
				item.Call("remove_grave");
			}
			else
			{
				item.QueueFree();
			}
		}
	}

	/// <summary>
	/// 墓碑节点落在本格（80x100 的格子框与植物原点对齐）
	/// </summary>
	public bool _same_cell(Node2D item)
	{
		var cell = new Rect2(plant.Position, new Vector2(Plant.COLLISION_SIZE.X, 100.0f));
		return cell.HasPoint(item.Position) || cell.Grow(20.0f).HasPoint(item.Position);
	}

	public void _spawn_particle(GodotDictionary definition)
	{
		var parent = plant.GetParent();
		if (parent != null)
		{
			TodParticle.spawn(parent, plant.Position + new Vector2(40.0f, 40.0f), definition);
		}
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
		if (anim_name == new StringName(""))
		{
			return false;
		}
		return plant.play_animation(anim_name, loop, speed, blend_seconds);
	}

	#endregion
}
