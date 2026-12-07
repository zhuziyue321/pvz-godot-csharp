using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 地刺（`Caltrop`）：照原版 `Plant::UpdateSpikeweed()`。
///
/// 僵尸踩着走过去（**不啃它**，见 `Plant.can_be_eaten()`）时：
///   · 每 100 tick 一轮：先播 `attack`（18 fps，一次性），第 75 tick 结算一次；
///   · 结算 = 同行、与攻击框 `Rect(mX + 20, mY, 30, 100)` 横轴相交的全部僵尸各吃 20；
///   · 一轮走完回 `idle`，下一轮从 0 重新计时。
/// 伤害范围位照原版 `GetDamageRangeFlags()` 的默认值 `GROUND`（只扎地上的；气球 / 钻地不扎），
/// 但结算标志用的是 `DoRowAreaDamage(20, 33U)`——33 含「已倒地也扎」，本作倒地尸体不再吃伤害，
/// 等价于只结算活着的。
///
/// 待机眨眼由本组件自己管（攻击段是 `plant.play_animation()` 直通，宿主的状态机停在旧状态，
/// 交给宿主会在扎人的一半插一次眨眼），这里干脆不眨。
///
/// 移植自 `src/core/plant/components/plant_spike_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantSpikeComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `SpikeweedAttack()`：`PlayBodyReanim("anim_attack", ..., 18.0)`
	/// </summary>
	public const float ATTACK_ANIM_FPS = 18.0f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `mStateCountdown = 100`，第 75 tick 结算（从起手算 0.25 秒）
	/// </summary>
	public const int ATTACK_TICKS = 100;

	public const int HIT_TICKS = 75;

	/// <summary>
	/// 原版 `GetPlantAttackRect(WEAPON_PRIMARY)` 的 SEED_CALTROP 分支
	/// </summary>
	public const float ATTACK_LEFT = 20.0f;

	public const float ATTACK_WIDTH = 30.0f;

	private int _damage = 20;

	private int _damage_flags = DamageRangeFlags.GROUND;

	private float _attack_seconds = (ATTACK_TICKS / TICKS_PER_SECOND);

	private float _attack_left = ATTACK_LEFT;

	private float _attack_width = ATTACK_WIDTH;

	private string _foley = "";

	/// <summary>
	/// 一轮里的多个结算时刻（秒，从起手算）；地刺一个，钢地刺两个
	/// </summary>
	private Godot.Collections.Array<float> _hit_times = new Godot.Collections.Array<float> {  };

	/// <summary>
	/// 本轮已经结算到第几个时刻
	/// </summary>
	private int _next_hit = 0;

	/// <summary>
	/// 扎到载具：载具吃多少 / 自己掉多少（0 = 不认载具，普通地刺）
	/// </summary>
	private int _vehicle_damage = 0;

	private int _vehicle_self_damage = 0;

	/// <summary>
	/// 一轮攻击已经走了多久（秒）；不在攻击段时 &lt; 0
	/// </summary>
	private float _elapsed = -1.0f;

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:44");
	}

	/// <summary>
	/// 把「第几 tick 结算」折算成秒并排好序（支持一个数或一串数：钢地刺 33 / 69 两下）
	/// </summary>
	public void _build_hit_times(int attack_ticks, Variant raw)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:59");
	}

	/// <summary>
	/// 攻击段直接换动画，宿主别再插眨眼
	/// </summary>
	public override bool handles_own_blink()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:73");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:77");
	}

	/// <summary>
	/// 攻击框：从植物原点往右 20、宽 30（原版 `Rect(mX + 20, mY, 30, 100)`）
	/// </summary>
	public Rect2 get_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:101");
	}

	/// <summary>
	/// 同行攻击框里有没有可扎的僵尸（原版 `FindTargetZombie(mRow, WEAPON_PRIMARY)`）
	/// </summary>
	public Zombie _find_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:107");
	}

	/// <summary>
	/// 原版 `DoRowAreaDamage(20, 33U)`：攻击框里的每只僵尸都吃一口
	///
	/// 钢地刺另有 `SpikeweedAttack()` 的载具分支：扎到冰车 / 投石车时，载具吃 1800、
	/// 自己按 `SpikeRockTakeDamage()` 掉 50 血（三根钢刺 = 450 血），这一次结算到此为止。
	/// </summary>
	public void _damage_row()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:124");
	}

	/// <summary>
	/// 载具判定（原版 `Zombie::IsVehicle()`：冰车 / 投石车）
	/// </summary>
	public static bool _is_vehicle(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:145");
	}

	/// <summary>
	/// 原版 `SpikeRockTakeDamage()`：钢刺每被载具碾一次掉 50 血，掉光就整株没
	/// </summary>
	public void _hurt_self_by_vehicle(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:152");
	}

	/// <summary>
	/// 播一个动作（没有该动作时静默返回 false）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_spike_component.gd:160");
	}
}
