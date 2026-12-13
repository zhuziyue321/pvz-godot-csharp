using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 窝瓜：照原版 `Plant::UpdateSquash()` + `DoSquashDamage()`。
///
/// 节奏（原版 tick，100 tick/s）：
///   · `NOTREADY`：`FindSquashTarget()` 找到身边（攻击框 ±70，啃食中的 ±110）的僵尸 →
///     朝它 `anim_lookleft/right`（24 fps）+ `FOLEY_SQUASH_HMM`，`mStateCountdown = 80`；
///   · `LOOK` 80 tick → `anim_jumpup`（24 fps），`PRE_LAUNCH` 30 tick；
///   · `PRE_LAUNCH` 到点重算目标朝前 30 tick 的落点 → `RISING` 50 tick：
///     x 从原格 ease-in-out 挪到目标、y 抬到落点上方 120；
///   · `FALLING` 10 tick：y 砸到落点，倒计时 5 时 `DoSquashDamage()`（1800，
///     `HITS_SHIELD_AND_BODY`），落水格直接消失（水花）；
///   · 落地：`ShakeBoard(1, 4)` + `FOLEY_THUMP` + `PARTICLE_DUST_SQUASH`，撑 100 tick 再 `Die()`。
///
/// 攻击框：原版 `GetPlantAttackRect` 的窝瓜分支 = `Rect(mX + 20, mY, 45, 80)`；
/// 找目标时以自身中心重建（`midX ± 22.5`），落点按 `ZombieTargetLeadX()` 取僵尸受击框中心。
///
/// `ZombieTargetLeadX(theTime)` 的 `theTime` 是 **tick**（内部 `aSpeed = mVelX`，每 tick 位移；
/// 啃食 / 定身归零、倒走取反）—— 别拿 `get_walk_speed_per_second()` 直接乘 tick 数。
///
/// 原版另一处没搬全、这里补齐的：`mTargetZombieID` 锁目标（还有效就不换最近的）、
/// `IsZombieLeaping` / `IsTangleKelpTarget()` 排除、`DoSquashDamage()` 对僵王放行行限制、
/// 落点 y 取落点那一格的 `GridToPixelY()`（屋顶每列高度不同）。
///
/// 与原文的差异：起跳时把 `z_index` 临时提到粒子层（`RENDER_LAYER_PARTICLE`，压僵尸），
/// 落地后**还原**本行层级 —— 原版落地后一直留在粒子层，摆平那 1 秒会盖住路过的僵尸。
///
/// 移植自 `src/core/plant/components/plant_squash_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantSquashComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `STATE_SQUASH_LOOK` 的 `mStateCountdown`
	/// </summary>
	public const int LOOK_TICKS = 80;

	/// <summary>
	/// `STATE_SQUASH_PRE_LAUNCH`
	/// </summary>
	public const int PRE_LAUNCH_TICKS = 30;

	/// <summary>
	/// `STATE_SQUASH_RISING`
	/// </summary>
	public const int RISING_TICKS = 50;

	/// <summary>
	/// `STATE_SQUASH_FALLING`
	/// </summary>
	public const int FALLING_TICKS = 10;

	/// <summary>
	/// `STATE_SQUASH_DONE_FALLING`
	/// </summary>
	public const int DONE_TICKS = 100;

	/// <summary>
	/// 起跳高度（原版 `aDestY - 120`）
	/// </summary>
	public const float JUMP_HEIGHT = 120.0f;

	/// <summary>
	/// 落点相对格子上沿的偏移（原版 `GridToPixelY(...) + 8`）
	/// </summary>
	public const float LAND_Y_OFFSET = 8.0f;

	/// <summary>
	/// 伤害（原版 `TakeDamage(1800, ...)`）
	/// </summary>
	public const int DAMAGE = 1800;

	/// <summary>
	/// 伤害范围位（原版 `GetDamageRangeFlags()` 的窝瓜分支 = GROUND | SUBMERGED | DOG = 13）；
	/// 数据表 `params.damage_flags` 优先
	/// </summary>
	public const int DAMAGE_FLAGS = 13;

	/// <summary>
	/// 攻击框（原版 `Rect(mX + 20, mY, mWidth - 35, mHeight)`）
	/// </summary>
	public const float ATTACK_LEFT = 20.0f;

	public const float ATTACK_WIDTH = 45.0f;

	/// <summary>
	/// 找目标时允许的负重叠（原版：啃食中 110，其余 70）
	/// </summary>
	public const float TARGET_SLACK_EATING = 110.0f;

	public const float TARGET_SLACK = 70.0f;

	/// <summary>
	/// 原版 `anim_lookleft/right` / `anim_jumpup` 24 fps、`anim_jumpdown` 60 fps
	/// </summary>
	public const float LOOK_FPS = 24.0f;

	public const float JUMP_UP_FPS = 24.0f;

	public const float JUMP_DOWN_FPS = 60.0f;

	public const float REANIM_FPS = 12.0f;

	/// 原版 `FOLEY_SQUASH_HMM` 的样本表是 `squash_hmm, squash_hmm, squash_hmm2`（重复项即权重）
	public static readonly Godot.Collections.Array<string> HMM_SOUNDS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/squash_hmm.ogg",
		"res://pak/sounds/squash_hmm.ogg",
		"res://pak/sounds/squash_hmm2.ogg",
	};

	/// <summary>
	/// 原版 `FOLEY_THUMP`（pak 里没有 thump.ogg，用巨人的落地声）
	/// </summary>
	public const string THUMP_SOUND = "res://pak/sounds/gargantuar_thump.ogg";

	/// <summary>
	/// 原版 `FOLEY_SPLAT`（落水）
	/// </summary>
	public const string SPLAT_SOUND = "res://pak/sounds/splat.ogg";

	/// <summary>
	/// `Dust_Squash.xml`：一撮横向铺开的土尘（贴图 `IMAGE_DUST_PUFFS` = `Dust_puffs.png`，3 帧）
	///
	/// 原版两台发射器一右一左（`EmitterBoxX [-5 35]` / `[-35 5]`），除了 X 方向其余完全一样；
	/// 这里只留一张表，靠 [method _squash_dust] 复制出左右两份。
	/// </summary>
	public static readonly GodotDictionary DUST_SQUASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Dust_puffs.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count", (Variant)12 },
		{ (Variant)"duration", (Variant)30.0f },
		{ (Variant)"system_duration", (Variant)35 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-5.0f), (Variant)35.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)0.0f, (Variant)4.0f } },
		/* `ParticleScale [.2 .3] [.6 .8],70`：起步 .2~.3，到 70% 寿命长成 .6~.8 */
		{ (Variant)"scale_start_min", (Variant)0.2f },
		{ (Variant)"scale_start_max", (Variant)0.3f },
		{ (Variant)"scale_min", (Variant)0.6f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"scale_ramp_from", (Variant)0.7f },
		/* `ParticleAlpha [.3 .8],20 0`：0.55 保持到 20%，余下淡到 0 */
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.55f, (Variant)0.2f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		/* `Field Position Y 0,20 EaseOut [-10 0] / X 0 EaseOut [10 40]` */
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)10.0f, (Variant)40.0f, (Variant)1.0f } } },
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.2f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)(-10.0f), (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
	};

	public enum SquashState
	{
		READY,
		LOOK,
		PRE_LAUNCH,
		RISING,
		FALLING,
		DONE,
	}

	private SquashState _state = SquashState.READY;

	private float _countdown = 0.0f;

	private Zombie _target = null;

	private float _target_x = 0.0f;

	/// <summary>
	/// 落点所在列（原版 `aTargetCol = PixelToGridXKeepOnBoard(mTargetX, mY)`），落水判定用
	/// </summary>
	private int _target_col = -1;

	private Vector2 _start = Vector2.Zero;

	private Vector2 _dest = Vector2.Zero;

	private bool _squashed = false;

	private RandomNumberGenerator _rng;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
	}

	/// <summary>
	/// 还站在地上等目标（原版 `mState == STATE_NOTREADY`）；起来之后碾压免疫
	/// </summary>
	public bool is_ready()
	{
		return _state == SquashState.READY;
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		float dt = (float)delta;
		if (_state == SquashState.READY)
		{
			_acquire_target();
		}
		else if (_state == SquashState.LOOK)
		{
			_countdown -= dt * TICKS_PER_SECOND;
			if (_countdown <= 0.0f)
			{
				_start_pre_launch();
			}
		}
		else if (_state == SquashState.PRE_LAUNCH)
		{
			_countdown -= dt * TICKS_PER_SECOND;
			if (_countdown <= 0.0f)
			{
				_start_rising();
			}
		}
		else if (_state == SquashState.RISING)
		{
			_countdown -= dt * TICKS_PER_SECOND;
			_update_rising();
			if (_countdown <= 0.0f)
			{
				_start_falling();
			}
		}
		else if (_state == SquashState.FALLING)
		{
			_countdown -= dt * TICKS_PER_SECOND;
			_update_falling();
			if (_countdown <= FALLING_TICKS - 5)
			{
				_squash_damage();
			}
			if (_countdown <= 0.0f)
			{
				_land();
			}
		}
		else if (_state == SquashState.DONE)
		{
			_countdown -= dt * TICKS_PER_SECOND;
			if (_countdown <= 0.0f)
			{
				plant.die();
			}
		}
	}

	#region 内部

	/// <summary>
	/// 找身边最近的僵尸（原版 `FindSquashTarget()`）
	/// </summary>
	public void _acquire_target()
	{
		var zombie = _find_target();
		if (zombie == null)
		{
			return;
		}
		_target = zombie;
		// 原版 `mTargetX = aZombie->ZombieTargetLeadX(0.0f) - mWidth / 2`：植物中心对准僵尸
		_target_x = _lead_x(zombie, 0.0f) - Plant.COLLISION_SIZE.X * 0.5f;
		_state = SquashState.LOOK;
		_countdown = LOOK_TICKS;
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(
				HMM_SOUNDS[_rng.RandiRange(0, HMM_SOUNDS.Count - 1)]));
		play_action(_target_x < plant.Position.X ? "lookleft" : "lookright",
				false, LOOK_FPS / REANIM_FPS, Plant.SHORT_BLEND_SECONDS);
	}

	public Zombie _find_target()
	{
		float mid_x = plant.Position.X + Plant.COLLISION_SIZE.X * 0.5f;
		var rect = new Rect2(new Vector2(mid_x - ATTACK_WIDTH * 0.5f, plant.Position.Y),
				new Vector2(ATTACK_WIDTH, Plant.COLLISION_SIZE.Y));
		Zombie best = null;
		float best_distance = Mathf.Inf;
		foreach (Zombie zombie in get_zombies())
		{
			if ((zombie.lane != plant.lane && !zombie.is_boss()) || !zombie.has_head())
			{
				continue;
			}
			// 原版 `IsTangleKelpTarget()`：已经被缠绕水草抓住的不算目标
			if (zombie.is_being_dragged())
			{
				continue;
			}
			// 腾空段（撑杆跳 `VAULT`、潜水 / 海豚上浮）由范围位挡掉：窝瓜只有 GROUND | SUBMERGED | DOG
			if (!zombie.effected_by_damage(_damage_flags()))
			{
				continue;
			}
			// 原版 `IsZombieLeaping`：还没离地但已经不该被砸的那几档
			if (_is_leaping(zombie))
			{
				continue;
			}
			float slack = zombie.is_eating() ? TARGET_SLACK_EATING : TARGET_SLACK;
			float distance = -rect_overlap(rect, zombie.get_zombie_rect());
			if (distance > slack)
			{
				continue;
			}
			// 原版 `mTargetZombieID`：上一拍锁定的目标还在候选里就继续用它，哪怕它不是最近的
			if (_target != null && GodotObject.IsInstanceValid(_target) && zombie == _target)
			{
				return zombie;
			}
			if (distance < best_distance)
			{
				best_distance = distance;
				best = zombie;
			}
		}
		return best;
	}

	/// <summary>
	/// 原版 `FindSquashTarget()` 里 `IsZombieLeaping` 那几档（已经在空中的由 `effected_by_damage()` 挡）
	///
	/// 撑杆跳还没起跳但已走到起跳点、雪橇车还坐在车上、海豚骑士的水面三段 —— 都不该被窝瓜当目标。
	/// </summary>
	public bool _is_leaping(Zombie zombie)
	{
		if (zombie.definition != null && zombie.definition.is_pole_vaulter() && !zombie.has_vaulted()
				&& zombie.get_zombie_rect().Position.X >= plant.Position.X + 20.0f)
		{
			return true;
		}
		if (zombie.bobsled != null && zombie.bobsled.has_sled())
		{
			return true;
		}
		if (zombie.dolphin != null && zombie.dolphin.is_airborne())
		{
			return true;
		}
		return false;
	}

	/// <summary>
	/// 本次伤害的范围位：数据表 `params.damage_flags` 优先，没写用窝瓜原版 13
	/// </summary>
	public int _damage_flags()
	{
		return param("damage_flags", DAMAGE_FLAGS).AsInt32();
	}

	/// <summary>
	/// 抬手：`anim_jumpup`，再等 30 tick 重新算落点
	/// </summary>
	public void _start_pre_launch()
	{
		_state = SquashState.PRE_LAUNCH;
		_countdown = PRE_LAUNCH_TICKS;
		play_action("jumpup", false, JUMP_UP_FPS / REANIM_FPS,
				Plant.TRANSITION_BLEND_SECONDS);
	}

	/// <summary>
	/// 起跳：目标朝前 30 tick 的落点（原版在 PRE_LAUNCH 末**重算一次** `ZombieTargetLeadX(30) - mWidth/2`）
	/// </summary>
	public void _start_rising()
	{
		var zombie = _find_target();
		if (zombie != null)
		{
			_target = zombie;
			_target_x = _lead_x(zombie, 30.0f) - Plant.COLLISION_SIZE.X * 0.5f;
		}
		_state = SquashState.RISING;
		_countdown = RISING_TICKS;
		_start = plant.Position;
		// 原版 `aDestY = GridToPixelY(aTargetCol, mRow) + 8`：屋顶每列高度不同，不能沿用自己那格的 y
		BattleMap map = _battle_map();
		float land_y = plant.Position.Y;
		if (map != null)
		{
			_target_col = Mathf.Clamp(
					Mathf.FloorToInt((_target_x - BattleMap.LAWN_XMIN) / map.cell_width),
					0, BattleMap.COLUMNS - 1);
			land_y = map.grid_to_pixel(_target_col, plant.lane).Y;
		}
		_dest = new Vector2(_target_x, land_y + LAND_Y_OFFSET);
		// 原版 `mRenderOrder = MakeRenderOrder(RENDER_LAYER_PARTICLE, mRow, 0)`：腾空时压到僵尸之上
		plant.ZIndex = RenderLayers.WORLD_TOP;
	}

	/// <summary>
	/// 僵尸受击框中心 + 行走速度 × 提前量（原版 `Zombie::ZombieTargetLeadX()`）
	///
	/// [param ticks] 是 **tick**（原版 `aSpeed = mVelX`，每 tick 的位移）：啃食 / 定身时速度归零，倒走取反。
	/// 别把 `get_walk_speed_per_second()`（px/s）直接乘 tick 数 —— 那会多算 100 倍，落点甩到棋盘外。
	/// </summary>
	public float _lead_x(Zombie zombie, float ticks)
	{
		var rect = zombie.get_zombie_rect();
		float center_x = rect.Position.X + rect.Size.X * 0.5f;
		float per_tick = zombie.get_walk_speed_per_second() / TICKS_PER_SECOND;
		if (zombie.is_walking_backwards())
		{
			per_tick = -per_tick;
		}
		return center_x - per_tick * ticks;
	}

	/// <summary>
	/// 原版 `TodCurves::CURVE_EASE_IN_OUT` = `TodCurveS(TodCurveS(t))`（`3t²-2t³` 套两层）
	/// </summary>
	public static float _ease_in_out(float t)
	{
		return _curve_s(_curve_s(Mathf.Clamp(t, 0.0f, 1.0f)));
	}

	public static float _curve_s(float t)
	{
		return 3.0f * t * t - 2.0f * t * t * t;
	}

	/// <summary>
	/// 原版 `TodAnimateCurve(50, 20, ...)`：前 30 tick 走完，后 20 tick 悬停
	/// </summary>
	public float _rising_t()
	{
		float elapsed = RISING_TICKS - _countdown;
		return Mathf.Clamp(elapsed / (RISING_TICKS - 20), 0.0f, 1.0f);
	}

	public void _update_rising()
	{
		float eased = _ease_in_out(_rising_t());
		plant.Position = new Vector2(Mathf.Lerp(_start.X, _dest.X, eased),
				Mathf.Lerp(_start.Y, _dest.Y - JUMP_HEIGHT, eased));
	}

	public void _start_falling()
	{
		_state = SquashState.FALLING;
		_countdown = FALLING_TICKS;
		play_action("jumpdown", false, JUMP_DOWN_FPS / REANIM_FPS);
	}

	public void _update_falling()
	{
		float t = 1.0f - Mathf.Clamp(_countdown / FALLING_TICKS, 0.0f, 1.0f);
		float eased = _ease_in_out(t);
		plant.Position = new Vector2(plant.Position.X,
				Mathf.Lerp(_dest.Y - JUMP_HEIGHT, _dest.Y, eased));
	}

	/// <summary>
	/// 压：攻击框里的僵尸各吃 1800（原版 `DoSquashDamage()`）
	/// </summary>
	public void _squash_damage()
	{
		if (_squashed)
		{
			return;
		}
		_squashed = true;
		var rect = new Rect2(plant.Position + new Vector2(ATTACK_LEFT, 0.0f),
				new Vector2(ATTACK_WIDTH, Plant.COLLISION_SIZE.Y));
		foreach (Zombie zombie in get_zombies())
		{
			// 原版 `(mRow == aZombie->mRow || ZOMBIE_BOSS)`
			if (zombie.lane != plant.lane && !zombie.is_boss())
			{
				continue;
			}
			if (!zombie.effected_by_damage(_damage_flags()))
			{
				continue;
			}
			// 原版 `DoSquashDamage()`：橄榄球僵尸允许 -20 的负重叠（擦边也算砸中）
			float min_overlap = zombie.definition != null && zombie.definition.is_football()
					? -20.0f : 0.0f;
			if (rect_overlap(rect, zombie.get_zombie_rect()) <= min_overlap)
			{
				continue;
			}
			zombie.take_damage(DamageKeys.create(DAMAGE, plant,
					(int)Entity.DamageFlag.HITS_SHIELD_AND_BODY, DamageKeys.TYPE_NORMAL));
		}
	}

	/// <summary>
	/// 落地：水格直接消失，陆地扬尘 + 震屏 + 撑 1 秒
	/// </summary>
	public void _land()
	{
		_countdown = 0.0f;
		// 落地回到本行层级（腾空时临时压到粒子层，见 `_start_rising()`）
		plant.update_z_index();
		if (_in_pool())
		{
			var splash_parent = plant.get_effect_layer();
			if (splash_parent != null)
			{
				// 原版 `AddReanimation(mX - 11, mY + 20, mRenderOrder + 1, REANIM_SPLASH)`
				OneShotEffect.spawn_splash(splash_parent, plant.Position + new Vector2(-11.0f, 20.0f),
						RenderLayers.WORLD_TOP + 1);
			}
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(SPLAT_SOUND));
			plant.die();
			return;
		}
		_state = SquashState.DONE;
		_countdown = DONE_TICKS;
		_shake_board();
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(THUMP_SOUND));
		var parent = plant.get_effect_layer();
		if (parent != null)
		{
			// 原版 `aOffsetY = mBoard->StageHasRoof() ? 69 : 80`
			BattleMap map = _battle_map();
			float dust_y = 80.0f;
			if (map != null)
			{
				dust_y = map.roof_slope ? 69.0f : 80.0f;
			}
			// 原版两台发射器一右一左（`SquashRight` / `SquashLeft`），X 方向对称
			Vector2 dust_at = plant.Position + new Vector2(40.0f, dust_y);
			foreach (bool right in new[] { true, false })
			{
				GodotDictionary dust = (GodotDictionary)DUST_SQUASH.Duplicate();
				dust["box_x"] = right
					? new GodotArray { (Variant)(-5.0f), (Variant)35.0f }
					: new GodotArray { (Variant)(-35.0f), (Variant)5.0f };
				dust["pos_x_track"] = right
					? new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)10.0f, (Variant)40.0f, (Variant)1.0f } }
					: new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)(-40.0f), (Variant)(-10.0f), (Variant)1.0f } };
				TodParticle.spawn(parent, dust_at, dust);
			}
		}
	}

	/// <summary>所在棋盘（不在战场里返回 null）</summary>
	public BattleMap _battle_map()
	{
		return plant.find_battle_map();
	}

	public bool _in_pool()
	{
		BattleMap map = _battle_map();
		if (map == null || !map.is_pool_stage())
		{
			return false;
		}
		// 原版 `IsPoolSquare(aTargetCol, mRow)`：看落点那一格，不是自己脚下那格
		if (_target_col >= 0)
		{
			return map.is_pool_cell(_target_col, plant.lane);
		}
		return map.is_pool_row(plant.lane);
	}

	/// <summary>
	/// 原版 `mBoard-&gt;ShakeBoard(1, 4)`
	/// </summary>
	public void _shake_board()
	{
		if (GetViewport()?.GetCamera2D() is BattleCamera camera)
		{
			camera.shake(new Vector2(1.0f, 4.0f));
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
