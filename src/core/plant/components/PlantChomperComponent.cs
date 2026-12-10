using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 大嘴花：照原版 `Plant::UpdateChomper()` 的四个状态（READY / BITING / DIGESTING / SWALLOWING）。
///
/// 节拍（全部是原版 tick 口径，100 tick/s）：
///   · 待机：同行前方 `Rect(mX + 80, mY, 40, mHeight)` 里出现目标（还要过
///     `EffectedByDamage(GROUND | DOG)`、且目标必须还有头）→ 播 `anim_bite`（24 fps）并等 **70 tick**；
///   · 咬下那一帧（原版 `mStateCountdown == 0`）**重新找一次目标**：咬之前那 0.7 秒里目标可能已走开 /
///     被别的植物打死，原版此刻找不到就走 `BITING_MISSED`（咬空），找到就吞掉；
///   · 吞掉之后**等咬合动画播完**（原版 `mLoopCount &gt; 0`）才切 `anim_chew`（15 fps）；
///   · 消化 **4000 tick**（40 秒）→ `anim_swallow`（12 fps，一次性）→ 回待机；
///   · 咬空则播完咬合动画直接回待机，**不进消化**（原版 `BITING_MISSED` 分支）。
///
/// 咬下时的目标是「咬下这一刻」重新找的那一只，不再用 0.7 秒前锁定的那只。
/// 巨人 / 冰车这类原版只咬 40 点、走 `BITING_MISSED` 的特殊种等它们接进来再补分支。
///
/// 移植自 `src/core/plant/components/plant_chomper_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantChomperComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `mStateCountdown = 70`：起手到咬下
	/// </summary>
	public const int BITE_TICKS = 70;

	/// <summary>
	/// 原版消化 `mStateCountdown = 4000`
	/// </summary>
	public const int DIGEST_TICKS = 4000;

	/// <summary>
	/// 原版 `GetPlantAttackRect(WEAPON_PRIMARY)` 的大嘴花分支：`Rect(mX + 80, mY, 40, mHeight)`
	/// </summary>
	public static readonly Rect2 BITE_RECT = new Rect2(new Vector2(80.0f, 0.0f), new Vector2(40.0f, 80.0f));

	/// <summary>
	/// 原版 `FindTargetZombie()`：目标正在啃东西 / 大嘴花自己在咬时，攻击框左扩 60
	/// </summary>
	public const float BITE_EXTRA_RANGE = 60.0f;

	/// <summary>
	/// 原版 `GetDamageRangeFlags()`：`DAMAGES_GROUND | DAMAGES_DOG`
	/// </summary>
	public const int BITE_DAMAGE_FLAGS = (DamageRangeFlags.GROUND | DamageRangeFlags.DOG);

	/// <summary>
	/// 原版 `PlayBodyReanim("anim_bite", ..., 24.0f)` / `anim_chew` 15 / `anim_swallow` 12
	/// </summary>
	public const float BITE_ANIM_FPS = 24.0f;

	public const float CHEW_ANIM_FPS = 15.0f;

	public const float SWALLOW_ANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `PlayBodyReanim()` 的 `theBlendTime`：咬合 / 吞咽 / 回待机都是 20 tick，咀嚼是 0。
	///
	/// 待机是 36 px 量级的整颗头呼吸摆动，硬切到 `bite` 第 0 帧会在一帧里把脑袋拽回起始姿势
	/// （实测 14~36 px，正值「遇到僵尸」那一拍，看着就是动画断了一下）。
	/// </summary>
	public const float TRANSITION_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FOLEY_BIGCHOMP`：咬下那一下（咬中 / 咬空都响）
	/// </summary>
	public const string BIG_CHOMP_SOUND = "res://pak/sounds/bigchomp.ogg";

	/// <summary>
	/// 原版 `FOLEY_SPLAT`：只咬得动 40 点的硬目标（巨人 / 冰车…）
	/// </summary>
	public const string SPLAT_SOUND = "res://pak/sounds/splat.ogg";

	/// <summary>
	/// 原版对巨人 / 冰车 / 投石车 / 雪橇队只咬 40 点（否则一口吞）
	/// </summary>
	public const int HARD_TARGET_DAMAGE = 40;

	public enum State
	{
		READY,
		BITING,
		BITE_SETTLED,
		DIGESTING,
		SWALLOWING,
	}

	private State _state = State.READY;

	/// <summary>
	/// 当前阶段的剩余秒数（BITING 是咬下倒计时；BITE_SETTLED 是「咬合动画剩余」；
	/// DIGESTING 是消化剩余；SWALLOWING 是吞咽动画剩余）
	/// </summary>
	private float _countdown = 0.0f;

	/// <summary>
	/// 这一咬有没有咬中（决定咬合动画播完是进消化还是回待机）
	/// </summary>
	private bool _bite_hit = false;

	public override void _Ready()
	{
		_state = State.READY;
	}

	/// <summary>
	/// 阶间把消化倒计时压到 [param seconds] 以内（原版 `Challenge::LastStandCompletedStage()`：
	/// `STATE_CHOMPER_DIGESTING` 的 `mStateCountdown` 压到 200 tick）
	/// </summary>
	public override void cap_state_countdown(float seconds)
	{
		if (_state == State.DIGESTING && _countdown > seconds)
		{
			_countdown = seconds;
		}
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		float dt = (float)delta;
		if (_state == State.READY)
		{
			if (find_target() != null)
			{
				_start_bite();
			}
		}
		else if (_state == State.BITING)
		{
			_countdown -= dt;
			if (_countdown <= 0.0f)
			{
				_resolve_bite();
			}
		}
		else if (_state == State.BITE_SETTLED)
		{
			_countdown -= dt;
			if (_countdown <= 0.0f)
			{
				if (_bite_hit)
				{
					_start_digest();
				}
				else
				{
					_finish_ready();
				}
			}
		}
		else if (_state == State.DIGESTING)
		{
			_countdown -= dt;
			if (_countdown <= 0.0f)
			{
				_start_swallow();
			}
		}
		else if (_state == State.SWALLOWING)
		{
			_countdown -= dt;
			if (_countdown <= 0.0f)
			{
				_finish_ready();
			}
		}
	}

	#region 状态机

	/// <summary>
	/// 起手：播 `anim_bite`（24 fps），70 tick 后咬下
	/// </summary>
	public void _start_bite()
	{
		_state = State.BITING;
		_countdown = ticks_to_seconds(BITE_TICKS);
		_bite_hit = false;
		play_action("bite", BITE_ANIM_FPS, false, TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 咬下那一帧：重新找目标 → 吞 / 只咬 40 / 咬空；咬合动画播完再决定下一步
	/// </summary>
	public void _resolve_bite()
	{
		_play_big_chomp();
		// 原版这里再调一次 `FindTargetZombie()`：用**此刻**在攻击框里的那一只，
		// 不沿用起手时锁定的目标（0.7 秒够僵尸走出去，也够别的植物把它打死）
		var target = find_target(BITE_EXTRA_RANGE);
		if (target != null && !_is_hard_target(target))
		{
			target.die(DeathMethods.DEVOUR);
			_bite_hit = true;
		}
		else if (target != null)
		{
			// 原版对巨人 / 冰车 / 投石车 / 雪橇队只咬 40 点（`FOLEY_SPLAT`），然后同样走「咬空」的收场
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(SPLAT_SOUND));
			target.take_damage(DamageKeys.create(HARD_TARGET_DAMAGE, plant, 0, DamageKeys.TYPE_EAT));
			_bite_hit = false;
		}
		else
		{
			_bite_hit = false;
		}
		_state = State.BITE_SETTLED;
		_countdown = Mathf.Max(_action_seconds("bite") - ticks_to_seconds(BITE_TICKS), 0.0f);
	}

	/// <summary>
	/// 吞下：消化 40 秒，循环 `anim_chew`（15 fps）
	/// </summary>
	public void _start_digest()
	{
		_state = State.DIGESTING;
		_countdown = ticks_to_seconds(DIGEST_TICKS);
		play_action("chew", CHEW_ANIM_FPS, true);
	}

	/// <summary>
	/// 消化完：吞下去（`anim_swallow` 一次性，12 fps），播完回待机
	/// </summary>
	public void _start_swallow()
	{
		_state = State.SWALLOWING;
		_countdown = _action_seconds("swallow");
		play_action("swallow", SWALLOW_ANIM_FPS, false, TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 咬空 / 吞完：回待机（原版 `PlayIdleAnim()`，同样带 20 tick 混合）
	/// </summary>
	public void _finish_ready()
	{
		_state = State.READY;
		plant.play_idle(TRANSITION_BLEND_SECONDS);
	}

	#endregion

	#region 查询

	/// <summary>
	/// 攻击框里的目标：同行、还有头、过伤害范围位，取最靠前（x 最小）的一只
	///
	/// 原版 `FindTargetZombie()` 对土豆雷 / 大嘴花 / 缠绕草会跳过 `!mHasHead` 的僵尸 —— 没头的吞不下去；
	/// 同样跳过 `IsFlying()` 的（气球），对战里气球贴地飞也不吃。
	/// </summary>
	public Zombie find_target(float extra_range = 0.0f)
	{
		// 攻击框是**板坐标**：`BITE_RECT` 记的是相对植物原点的偏移
		var rect = new Rect2(plant.Position + BITE_RECT.Position, BITE_RECT.Size);
		if (extra_range > 0.0f)
		{
			rect.Position = new Vector2(rect.Position.X - extra_range, rect.Position.Y);
			rect.Size = new Vector2(rect.Size.X + extra_range, rect.Size.Y);
		}
		Zombie best = null;
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != plant.lane && !zombie.is_boss())
			{
				continue;
			}
			if (!zombie.has_head())
			{
				continue;
			}
			if (zombie.is_flying())
			{
				continue;
			}
			if (!zombie.effected_by_damage(BITE_DAMAGE_FLAGS))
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
	/// 一口吞不掉的（原版 `ZOMBIE_GARGANTUAR` / `REDEYE_GARGANTUAR` / `IsVehicle()`：冰车 / 投石车 / 雪橇队）
	/// </summary>
	public bool _is_hard_target(Zombie zombie)
	{
		if (zombie.is_boss())
		{
			return true;
		}
		if (zombie.definition == null)
		{
			return false;
		}
		return zombie.definition.is_gargantuar() || zombie.definition.is_zamboni()
				|| zombie.definition.is_catapult() || zombie.definition.is_bobsled();
	}

	#endregion

	#region 演出

	/// <summary>
	/// 播一段动作动画：速度按「原版 fps × 源帧长」，30 fps 的源也不会播快
	///
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, float fps, bool loop = false, float blend_seconds = 0.0f)
	{
		if (definition == null || plant == null || plant.animator == null)
		{
			return false;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == new StringName(""))
		{
			return false;
		}
		// 起手动作前收掉眨眼（原版 `EndBlink()`），否则眨眼会被待机兜底拉回去
		plant.end_blink();
		return plant.play_animation(anim_name, loop, fps * _animation_step(anim_name), blend_seconds);
	}

	/// <summary>
	/// 这段动作播完要多久（取不到就按 0 处理，免得卡在中间态）
	/// </summary>
	public float _action_seconds(StringName role)
	{
		if (definition == null || plant == null || plant.animator == null)
		{
			return 0.0f;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == new StringName(""))
		{
			return 0.0f;
		}
		float length = plant.animator.get_animation_length(anim_name);
		if (length <= 0.0f)
		{
			return 0.0f;
		}
		float speed = _animation_step(anim_name) * _fps_for(role);
		if (speed <= 0.0f)
		{
			return 0.0f;
		}
		return length / speed;
	}

	public float _fps_for(StringName role)
	{
		if (role == new StringName("bite"))
		{
			return BITE_ANIM_FPS;
		}
		if (role == new StringName("chew"))
		{
			return CHEW_ANIM_FPS;
		}
		if (role == new StringName("swallow"))
		{
			return SWALLOW_ANIM_FPS;
		}
		return REANIM_FPS;
	}

	/// <summary>
	/// 动画的源帧长（秒）；取不到按 12 fps 兜底
	/// </summary>
	public float _animation_step(StringName anim_name)
	{
		var animation = plant.animator != null ? plant.animator.get_animation(anim_name) : null;
		if (animation == null || animation.Step <= 0.0)
		{
			return 1.0f / REANIM_FPS;
		}
		return (float)animation.Step;
	}

	/// <summary>
	/// 原版 `mApp-&gt;PlayFoley(FoleyType::FOLEY_BIGCHOMP)`
	/// </summary>
	public void _play_big_chomp()
	{
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(BIG_CHOMP_SOUND));
	}

	#endregion
}
