using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 仙人掌：照原版 `Plant::UpdateCactus()` + `Fire()` 的 `SEED_CACTUS` 分支。
///
/// 两个姿态、两套索敌：
///   · `CACTUS_LOW`（`anim_idle`）：只打**地面**僵尸（`GetDamageRangeFlags(WEAPON_SECONDARY)` = GROUND），
///     出膛点 `(mX + 70, mY + 23)`；
///   · 同行出现**飞行**僵尸（气球）→ 播 `anim_rise` 升到 `CACTUS_HIGH`（`anim_idlehigh`），
///     只打飞行僵尸（`WEAPON_PRIMARY` = FLYING），出膛点 `(mX + 93, mY - 50)`；
///   · 高姿态下同行没有飞行僵尸 → 播 `anim_lower` 落回 `CACTUS_LOW`。
///
/// 升 / 落后 `mLaunchCounter = 1`：站起来的下一拍就开火。低姿态的节拍与豌豆系一致
/// （`mLaunchRate = 150`，每次重置再 ±15）。
///
/// 气球僵尸的「飞行」见 `Zombie.is_flying()`：飞行段抬 25 px、只吃 `FLYING` 位伤害，
/// 20 点飞行血打空后落地变普通僵尸（`docs/模块/迷雾僵尸.md`）。
///
/// 移植自 `src/core/plant/components/plant_cactus_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantCactusComponent : PlantBehaviorComponent
{
	public enum State
	{
		LOW,
		RISING,
		HIGH,
		LOWERING,
	}

	/// <summary>
	/// 原版 `UpdateCactus()` 只在 `mShootingCounter == 0` 时判姿态
	/// </summary>
	public const float STATE_CHECK_INTERVAL = 0.2f;

	/// <summary>
	/// 原版 `mShootingCounter = 35` 的仙人掌：起手后约 32 tick 出膛
	/// </summary>
	public const float SHOT_DELAY = 0.32f;

	/// <summary>
	/// 高姿态 `mShootingCounter` 初值 23 → 22 tick 出膛
	/// </summary>
	public const float SHOT_DELAY_HIGH = 0.22f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FOLEY_PLANTGROW` / `FOLEY_THROW`
	/// </summary>
	public const string PLANT_GROW_SOUND = "res://pak/sounds/plantgrow.ogg";

	public const string THROW_SOUND = "res://pak/sounds/throw.ogg";

	private State _state = State.LOW;

	private float _reload = 0.0f;

	private float _state_check = 0.0f;

	/// <summary>
	/// 起身 / 趴下动作还剩多少秒（逻辑计时，不依赖动画信号）
	/// </summary>
	private float _pose_left = 0.0f;

	private float _shoot_fps = 35.0f;

	/// <summary>
	/// 射击动作还剩多少秒：原版 `UpdateShooting()` 要等 `mShootingCounter` 归零、
	/// 且这条一次性动作播完（`mLoopCount &gt; 0`）才把画面切回 `anim_idle` / `anim_idlehigh`
	/// </summary>
	private float _shoot_left = 0.0f;

	private StringName _bullet_id = "pvz:spike";

	private Vector2 _muzzle_low = new Vector2(70.0f, 23.0f);

	private Vector2 _muzzle_high = new Vector2(93.0f, -50.0f);

	/// <summary>
	/// 待出膛的尖刺（到点后按当时的姿态选出膛点）
	/// </summary>
	private Godot.Collections.Array<float> _pending = new Godot.Collections.Array<float> {  };

	private Godot.Collections.Array<bool> _pending_high = new Godot.Collections.Array<bool> {  };

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 抬到高位（原版 `STATE_CACTUS_HIGH`）：海豚骑士跃不过去，见 `ZombieDolphinComponent`
	/// </summary>
	public bool is_high()
	{
		return _state == State.HIGH;
	}

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_bullet_id = new StringName(param("bullet", new StringName("pvz:spike")).AsString());
		var raw_low = param("muzzle_low", default);
		if (raw_low.VariantType == Variant.Type.Vector2)
		{
			_muzzle_low = raw_low.AsVector2();
		}
		var raw_high = param("muzzle_high", default);
		if (raw_high.VariantType == Variant.Type.Vector2)
		{
			_muzzle_high = raw_high.AsVector2();
		}
		_shoot_fps = param("shoot_fps", 35.0f).AsSingle();
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
	}

	public override void _Ready()
	{
		int rate = definition != null ? definition.launch_rate : 150;
		_reload = ticks_to_seconds(_rng.RandiRange(0, Mathf.Max(rate - 1, 0)));
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		float dt = (float)delta;
		_advance_pending(dt);
		_advance_shot(dt);
		_advance_pose(dt);
		_advance_pose_anim(dt);
		_reload -= dt;
		if (_reload <= 0.0f)
		{
			_fire_beat();
		}
	}

	#region 姿态

	/// <summary>
	/// 低姿态看到飞行目标就起立；高姿态看不到就趴下（原版每 tick 判，这里 0.2 秒一次）
	/// </summary>
	public void _advance_pose(float delta)
	{
		if (_state != State.LOW && _state != State.HIGH)
		{
			return;
		}
		// 原版 `UpdateCactus()` 在 `mShootingCounter > 0` 时整段跳过：开火动作没播完不换姿态
		if (_shoot_left > 0.0f)
		{
			return;
		}
		_state_check -= delta;
		if (_state_check > 0.0f)
		{
			return;
		}
		_state_check = STATE_CHECK_INTERVAL;
		bool has_flying = has_attack_target(get_attack_rect(), DamageRangeFlags.FLYING);
		if (_state == State.LOW && has_flying)
		{
			_state = State.RISING;
			_pose_left = _role_seconds("rise", _anim_speed(), 0.3f);
			plant.play_animation(_anim("rise"), false, _anim_speed());
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(PLANT_GROW_SOUND));
		}
		else if (_state == State.HIGH && !has_flying)
		{
			_state = State.LOWERING;
			_pose_left = _role_seconds("lower", _anim_speed(), 0.3f);
			plant.play_animation(_anim("lower"), false, _anim_speed());
		}
	}

	/// <summary>
	/// 起身 / 趴下按逻辑计时收尾（不监听动画结束）
	/// </summary>
	public void _advance_pose_anim(float delta)
	{
		if (_state != State.RISING && _state != State.LOWERING)
		{
			return;
		}
		_pose_left -= delta;
		if (_pose_left > 0.0f)
		{
			return;
		}
		_pose_left = 0.0f;
		if (_state == State.RISING)
		{
			_state = State.HIGH;
			plant.play_animation(_anim("idlehigh"), true, 1.0f);
			// 原版 `mLaunchCounter = 1`：站起来立刻打一发
			_reload = ticks_to_seconds(1.0f);
		}
		else
		{
			_state = State.LOW;
			plant.play_idle(Plant.TRANSITION_BLEND_SECONDS);
			_reload = ticks_to_seconds(1.0f);
		}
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
		float clip = plant.clip_seconds(_anim(role));
		if (clip <= 0.0f)
		{
			return fallback;
		}
		return clip / Mathf.Max(Mathf.Abs(speed), 0.01f);
	}

	#endregion

	#region 开火

	public void _fire_beat()
	{
		int rate = definition != null ? definition.launch_rate : 150;
		_reload = ticks_to_seconds(rate - _rng.RandiRange(0, 15));
		if (_state == State.HIGH)
		{
			if (!has_attack_target(get_attack_rect(), DamageRangeFlags.FLYING))
			{
				return;
			}
			_play_shoot(true);
		}
		else if (_state == State.LOW)
		{
			if (!has_attack_target(get_attack_rect(), DamageRangeFlags.GROUND))
			{
				return;
			}
			_play_shoot(false);
		}
	}

	public void _play_shoot(bool high)
	{
		StringName role = high ? "shootinghigh" : "shooting";
		float speed = _shoot_fps / REANIM_FPS;
		// 原版 `FindTargetAndFire()` 起手先 `EndBlink()`：闭眼层不能叠在开火上
		plant.end_blink();
		plant.play_animation(_anim(role), false, speed);
		float clip = plant.clip_seconds(_anim(role));
		// 一次性动作播多久：能读到资源时长就按倍率折算，读不到按原版 `mShootingCounter` 兜底
		_shoot_left = clip > 0.0f ? clip / Mathf.Max(speed, 0.01f)
				: ticks_to_seconds(high ? 23.0f : 35.0f);
		_pending.Add(high ? SHOT_DELAY_HIGH : SHOT_DELAY);
		_pending_high.Add(high);
	}

	/// <summary>
	/// 射击动作播完回待机（原版 `UpdateShooting()` 末尾：`mShootingCounter == 0` 且
	/// `mLoopCount &gt; 0` 才切画面 —— 高姿态回 `anim_idlehigh`，低姿态回 `anim_idle`）
	///
	/// 不走状态机的 `play_shoot()` 是因为仙人掌有 low / high 两套待机，回退目标得看姿态。
	/// 之前只在开火时直连播 `shooting`、从不切回，开完一枪整株就冻在末帧（也不再眨眼，
	/// 因为眨眼只在 `idle` 状态下起）。
	/// </summary>
	public void _advance_shot(float delta)
	{
		if (_shoot_left <= 0.0f)
		{
			return;
		}
		_shoot_left -= delta;
		if (_shoot_left > 0.0f)
		{
			return;
		}
		_shoot_left = 0.0f;
		if (_state == State.HIGH)
		{
			// 原版 `PlayBodyReanim("anim_idlehigh", REANIM_LOOP, 20, 0)` 后再把倍率写回 fps
			plant.play_animation(_anim("idlehigh"), true, 1.0f, Plant.TRANSITION_BLEND_SECONDS);
		}
		else if (_state == State.LOW)
		{
			// 原版 `PlayIdleAnim()`：`anim_idle` 循环 + `StartBlend(20)`
			plant.play_idle(Plant.TRANSITION_BLEND_SECONDS);
		}
	}

	public void _advance_pending(float delta)
	{
		for (int index = _pending.Count - 1; index >= 0; index--)
		{
			_pending[index] -= delta;
			if (_pending[index] > 0.0f)
			{
				continue;
			}
			bool high = _pending_high[index];
			_pending.RemoveAt(index);
			_pending_high.RemoveAt(index);
			_spawn_spike(high);
		}
	}

	public void _spawn_spike(bool high)
	{
		if (!is_active())
		{
			return;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var muzzle = plant.Position + (high ? _muzzle_high : _muzzle_low);
		var bullet = BulletRegistry.spawn(ModLoader.Instance.registries, _bullet_id,
				muzzle, Entity.Faction.PLANT, plant, 0, null, plant.get_bullet_shadow_y());
		if (bullet == null)
		{
			Log.Warn($"仙人掌：子弹 {_bullet_id} 建不出来");
			return;
		}
		bullet.set_cell(plant.lane);
		// 原版同一份 WEAPON_SECONDARY 数据，靠两个 `GetDamageRangeFlags()` 分叉：
		// 低姿态只打地面（不误伤气球），高姿态只打空中
		bullet.damage_flags_override = high ? DamageRangeFlags.FLYING : DamageRangeFlags.GROUND;
		parent.AddChild(bullet);
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(THROW_SOUND));
	}

	#endregion

	#region 内部

	/// <summary>
	/// 攻击框：原版默认分支 `Rect(mX + 60, mY, 棋盘余下宽度, 格高)`
	/// </summary>
	public Rect2 get_attack_rect()
	{
		return new Rect2(plant.Position + new Vector2(60.0f, 0.0f), new Vector2(BOARD_WIDTH, CELL_HEIGHT));
	}

	public StringName _anim(StringName role)
	{
		return definition != null ? definition.get_animation_name(role) : new StringName("");
	}

	public float _anim_speed()
	{
		return 18.0f / REANIM_FPS;
	}

	#endregion
}
