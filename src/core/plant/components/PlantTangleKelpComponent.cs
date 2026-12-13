using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 缠绕水草：照原版 `Plant::UpdateTanglekelp()`。
///
/// 待机时找**同一格**（`Rect(mX, mY, 80, 100)`）里泡在水中的僵尸：
///   · 抓到 → `FOLEY_FLOOP` + `anim_grab`（24 fps，一次性停住）+ 僵尸脚下溅水，
///     僵尸当场被钉住（原版到第 50 tick 才 `DragUnder()`，见 `Zombie.begin_pool_grab()` 的注释）；
///   · 第 50 tick → 僵尸 `DragUnder()`：往下沉一截、影子收掉、再溅一次水；
///   · 第 20 tick → 植物脚下炸开一朵 1.3 倍的水花（原版 `aBodyReanim` 的 splash 位置 `(mX - 23, mY + 7)`）；
///   · 第 0 tick → 僵尸 `DieWithLoot()`（这里走 `DeathMethods.DEVOUR` 整只消失）、植物 `Die()`。
/// 目标口径：原版 `GetDamageRangeFlags()` 的 `GROUND | SUBMERGED`（5）——站在水里 / 潜水的都能抓，
/// 气球不抓；刚被抓过的（`Zombie.is_being_dragged()`）不重复抓。
///
/// 移植自 `src/core/plant/components/plant_tangle_kelp_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantTangleKelpComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `mStateCountdown = 100`（从抓到算 1 秒）
	/// </summary>
	public const int GRAB_TICKS = 100;

	/// <summary>
	/// 原版在第 50 tick `DragUnder()`、第 20 tick 溅水花
	/// </summary>
	public const int DRAG_TICKS = 50;

	public const int SPLASH_TICKS = 20;

	/// <summary>
	/// 原版 `anim_grab` 是 24 fps
	/// </summary>
	public const float GRAB_ANIM_FPS = 24.0f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版水花落点 `(mX - 23, mY + 7)`、缩放 1.3（植物原点 = 格子左上，所以相对 +17 / +7）
	/// </summary>
	public static readonly Vector2 SPLASH_OFFSET = new Vector2(17.0f, 7.0f);

	public const float SPLASH_SCALE = 1.3f;

	/// <summary>
	/// 原版 `FoleyType::FOLEY_FLOOP`
	/// </summary>
	public const string FLOOP_SOUND = "res://pak/sounds/floop.ogg";

	private int _damage_flags = (DamageRangeFlags.GROUND | DamageRangeFlags.SUBMERGED);

	private string _foley = FLOOP_SOUND;

	private float _grab_seconds = (GRAB_TICKS / TICKS_PER_SECOND);

	private float _drag_after = ((GRAB_TICKS - DRAG_TICKS) / TICKS_PER_SECOND);

	private float _splash_after = ((GRAB_TICKS - SPLASH_TICKS) / TICKS_PER_SECOND);

	/// <summary>
	/// 抓着的僵尸
	/// </summary>
	private Zombie _target = null;

	/// <summary>
	/// 已经在抓（`mState == STATE_TANGLEKELP_GRABBING`）
	/// </summary>
	private bool _grabbing = false;

	private float _elapsed = 0.0f;

	private bool _dragged = false;

	private bool _splashed = false;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_damage_flags = param("damage_flags",
				DamageRangeFlags.GROUND | DamageRangeFlags.SUBMERGED).AsInt32();
		_foley = param("foley", FLOOP_SOUND).AsString();
		_grab_seconds = param("grab_ticks", GRAB_TICKS).AsInt32() / TICKS_PER_SECOND;
		_drag_after = (param("grab_ticks", GRAB_TICKS).AsInt32()
				- param("drag_ticks", DRAG_TICKS).AsInt32()) / TICKS_PER_SECOND;
		_splash_after = (param("grab_ticks", GRAB_TICKS).AsInt32()
				- param("splash_ticks", SPLASH_TICKS).AsInt32()) / TICKS_PER_SECOND;
	}

	public override void _Process(double delta)
	{
		if (_grabbing)
		{
			_advance_grab((float)delta);
			return;
		}
		if (!is_active())
		{
			return;
		}
		var zombie = _find_target();
		if (zombie != null)
		{
			_grab(zombie);
		}
	}

	#region 抓 / 拖

	/// <summary>
	/// 抓到：钉子僵尸 + 播藤蔓 + 溅水
	/// </summary>
	public void _grab(Zombie zombie)
	{
		_grabbing = true;
		_elapsed = 0.0f;
		_dragged = false;
		_splashed = false;
		_target = zombie;
		if (_foley != "")
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(_foley));
		}
		zombie.begin_pool_grab();
		zombie.pool_splash();
		play_action("grab", false, GRAB_ANIM_FPS / REANIM_FPS);
	}

	/// <summary>
	/// 抓着的 1 秒：拖下水 → 溅水 → 一起消失
	/// </summary>
	public void _advance_grab(float delta)
	{
		_elapsed += delta;
		if (_target != null && (!IsInstanceValid(_target) || !_target.is_alive()))
		{
			_target = null;
		}
		if (!_dragged && _elapsed >= _drag_after)
		{
			_dragged = true;
			if (_target != null)
			{
				_target.drag_under();
			}
		}
		if (!_splashed && _elapsed >= _splash_after)
		{
			_splashed = true;
			_spawn_body_splash();
		}
		if (_elapsed < _grab_seconds)
		{
			return;
		}
		_grabbing = false;
		if (_target != null)
		{
			_target.die(DeathMethods.DEVOUR);
			_target = null;
		}
		if (plant != null && IsInstanceValid(plant) && plant.is_alive())
		{
			plant.die();
		}
	}

	/// <summary>
	/// 植物脚下那朵 1.3 倍水花（原版 `AddReanimation(mX - 23, mY + 7, ..., REANIM_SPLASH)`）
	/// </summary>
	public void _spawn_body_splash()
	{
		var parent = plant != null ? plant.get_effect_layer() : null;
		if (parent == null)
		{
			return;
		}
		OneShotEffect.spawn_splash(parent, plant.Position + SPLASH_OFFSET,
				plant.ZIndex + 1, SPLASH_SCALE);
	}

	#endregion

	#region 内部

	/// <summary>
	/// 同一格里泡在水中的僵尸（原版 `FindTargetZombie(mRow, WEAPON_PRIMARY)` + `!mInPool` 过滤）
	/// </summary>
	public Zombie _find_target()
	{
		var rect = new Rect2(plant.Position, new Vector2(CELL_WIDTH, CELL_HEIGHT));
		Zombie best = null;
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != plant.lane && !zombie.is_boss())
			{
				continue;
			}
			if (zombie.is_being_dragged())
			{
				continue;
			}
			if (!zombie.is_in_pool())
			{
				continue;
			}
			if (!zombie.effected_by_damage(_damage_flags))
			{
				continue;
			}
			if (rect_overlap(rect, zombie.get_zombie_rect()) < 0.0f)
			{
				continue;
			}
			if (best == null
					|| zombie.get_zombie_rect().Position.X < best.get_zombie_rect().Position.X)
			{
				best = zombie;
			}
		}
		return best;
	}

	/// <summary>
	/// 播一个动作（没有该动作时静默返回 false）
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
