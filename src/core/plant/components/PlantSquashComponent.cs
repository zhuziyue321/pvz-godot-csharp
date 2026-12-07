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
/// 找目标时以自身中心重建（`midX ± 22.5`），落点再按 `ZombieTargetLeadX()` 取僵尸原点。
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

	public static readonly Godot.Collections.Array<string> HMM_SOUNDS = new Godot.Collections.Array<string>
	{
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
	/// `Dust_Squash.xml`：一撮横向铺开的土尘
	/// </summary>
	public static readonly GodotDictionary DUST_SQUASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Dust_Squash.png" },
		{ (Variant)"count_min", (Variant)8 },
		{ (Variant)"count_max", (Variant)12 },
		{ (Variant)"duration", (Variant)30.0f },
		{ (Variant)"system_duration", (Variant)35 },
		{ (Variant)"radius_min", (Variant)20.0f },
		{ (Variant)"radius_max", (Variant)45.0f },
		{ (Variant)"scale_start_min", (Variant)0.4f },
		{ (Variant)"scale_start_max", (Variant)0.7f },
		{ (Variant)"scale_min", (Variant)0.9f },
		{ (Variant)"scale_max", (Variant)1.2f },
		{ (Variant)"speed_min", (Variant)60.0f },
		{ (Variant)"speed_max", (Variant)140.0f },
		{ (Variant)"angle_min", (Variant)0.0f },
		{ (Variant)"angle_max", (Variant)360.0f },
		{ (Variant)"friction_x", (Variant)0.08f },
		{ (Variant)"friction_y", (Variant)0.08f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.7f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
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

	private Vector2 _start = Vector2.Zero;

	private Vector2 _dest = Vector2.Zero;

	private bool _squashed = false;

	private RandomNumberGenerator _rng;

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:90");
	}

	/// <summary>
	/// 还站在地上等目标（原版 `mState == STATE_NOTREADY`）；起来之后碾压免疫
	/// </summary>
	public bool is_ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:96");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:100");
	}

	#region 内部

	/// <summary>
	/// 找身边最近的僵尸（原版 `FindSquashTarget()`）
	/// </summary>
	public void _acquire_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:134");
	}

	public Zombie _find_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:149");
	}

	/// <summary>
	/// 本次伤害的范围位：数据表 `params.damage_flags` 优先，没写用窝瓜原版 13
	/// </summary>
	public int _damage_flags()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:171");
	}

	/// <summary>
	/// 抬手：`anim_jumpup`，再等 30 tick 重新算落点
	/// </summary>
	public void _start_pre_launch()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:176");
	}

	/// <summary>
	/// 起跳：目标朝前 30 tick 的落点（原版在 PRE_LAUNCH 末**重算一次** `ZombieTargetLeadX(30) - mWidth/2`）
	/// </summary>
	public void _start_rising()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:184");
	}

	/// <summary>
	/// 僵尸原点 + 行走速度 × 提前秒数（原版 `Zombie::ZombieTargetLeadX()`）
	/// </summary>
	public float _lead_x(Zombie zombie, float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:196");
	}

	/// <summary>
	/// 原版 `TodAnimateCurve(50, 20, ...)`：前 30 tick 走完，后 20 tick 悬停
	/// </summary>
	public float _rising_t()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:202");
	}

	public void _update_rising()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:207");
	}

	public void _start_falling()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:214");
	}

	public void _update_falling()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:220");
	}

	/// <summary>
	/// 压：攻击框里的僵尸各吃 1800（原版 `DoSquashDamage()`）
	/// </summary>
	public void _squash_damage()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:227");
	}

	/// <summary>
	/// 落地：水格直接消失，陆地扬尘 + 震屏 + 撑 1 秒
	/// </summary>
	public void _land()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:247");
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _battle_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:265");
	}

	public bool _in_pool()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:270");
	}

	/// <summary>
	/// 原版 `mBoard-&gt;ShakeBoard(1, 4)`
	/// </summary>
	public void _shake_board()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:278");
	}

	/// <summary>
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_squash_component.gd:285");
	}

	#endregion
}
