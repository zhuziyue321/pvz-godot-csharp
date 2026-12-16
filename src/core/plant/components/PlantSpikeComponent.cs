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
/// 待机眨眼交给宿主 `Plant._advance_blink()`；攻击段是 `plant.play_animation()` 直通，
/// 由本组件的 `allows_idle_blink()` 放行 —— 原版 `DoBlink()` 也没排除地刺的攻击状态，
/// 眨眼是独立叠层，不会打断 `attack`。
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

	/// <summary>
	/// 穿透伤害表（原版对战「新平衡」下 `PROJECTILE_SPIKE` 的 `SPIKE_PIERCE_DAMAGE[3] = {30, 15, 10}`）：
	/// 一次扎击按僵尸从左到右的顺序依次吃这些数值，表打空就停（原版弹道最多穿 3 只）。
	/// **空 = 不穿透**，按老规矩攻击框里每只都吃 `_damage`。由模式方调，见 `PvpRules.apply_vs_plant_side()`。
	/// </summary>
	public Godot.Collections.Array<int> pierce_damages = new Godot.Collections.Array<int> {  };

	public void set_pierce_damages(params int[] damages)
	{
		pierce_damages.Clear();
		if (damages == null)
		{
			return;
		}
		foreach (int value in damages)
		{
			pierce_damages.Add(value);
		}
	}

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

	/// <summary>
	/// 掉血后要藏掉的部件（原版 `SpikeRockTakeDamage()`：`mPlantHealth &lt;= 300` 藏 `bigspike3`、
	/// `&lt;= 150` 藏 `bigspike2`，普通地刺没有这一档）
	/// </summary>
	private readonly System.Collections.Generic.List<(int health, string node)> _tier_specs = new();

	/// <summary>
	/// 解析好的部件（`_Ready` 里按 [member _tier_specs] 找节点）
	/// </summary>
	private readonly System.Collections.Generic.List<(int health, StringName track)> _tiers = new();

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_damage = param("damage", 20).AsInt32();
		_damage_flags = param("damage_flags", DamageRangeFlags.GROUND).AsInt32();
		int attack_ticks = param("attack_ticks", ATTACK_TICKS).AsInt32();
		_attack_seconds = attack_ticks / TICKS_PER_SECOND;
		_attack_left = param("attack_left", ATTACK_LEFT).AsSingle();
		_attack_width = param("attack_width", ATTACK_WIDTH).AsSingle();
		_foley = param("foley", "").AsString();
		_vehicle_damage = param("vehicle_damage", 0).AsInt32();
		_vehicle_self_damage = param("vehicle_self_damage", 0).AsInt32();
		_build_hit_times(attack_ticks, param("hit_ticks", HIT_TICKS));
		_tier_specs.Clear();
		var tiers = param("damage_tiers", default);
		if (tiers.VariantType == Variant.Type.Array)
		{
			foreach (Variant raw in tiers.AsGodotArray())
			{
				if (raw.VariantType != Variant.Type.Dictionary)
				{
					continue;
				}
				var entry = raw.AsGodotDictionary();
				if (entry.ContainsKey("health") && entry.ContainsKey("node"))
				{
					_tier_specs.Add((entry["health"].AsInt32(), entry["node"].AsString()));
				}
			}
		}
	}

	public override void _Ready()
	{
		base._Ready();
		_tiers.Clear();
		if (plant == null || plant.animator == null)
		{
			return;
		}
		foreach (var (health, node) in _tier_specs)
		{
			StringName track = plant.animator.resolve_track_name(node);
			if (track != "")
			{
				_tiers.Add((health, track));
			}
		}
	}

	/// <summary>
	/// 把「第几 tick 结算」折算成秒并排好序（支持一个数或一串数：钢地刺 33 / 69 两下）
	/// </summary>
	public void _build_hit_times(int attack_ticks, Variant raw)
	{
		var ticks = new System.Collections.Generic.List<int>();
		if (raw.VariantType == Variant.Type.Array)
		{
			foreach (Variant value in raw.AsGodotArray())
			{
				ticks.Add(value.AsInt32());
			}
		}
		else
		{
			ticks.Add(raw.AsInt32());
		}
		_hit_times.Clear();
		foreach (int tick in ticks)
		{
			_hit_times.Add((attack_ticks - tick) / TICKS_PER_SECOND);
		}
		_hit_times.Sort();
	}

	/// <summary>
	/// 攻击段照原版也允许眨眼（`DoBlink()` 没排除地刺的攻击状态）；眨眼是独立叠层，
	/// 不会打断 `attack`，只是眼在动
	/// </summary>
	public override bool allows_idle_blink()
	{
		return true;
	}

	/// <summary>
	/// 攻击段直接换动画（宿主状态机掉出 `idle`，但地刺允许在这段起眨眼）
	/// </summary>
	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		_update_damage_tiers();
		float dt = (float)delta;
		if (_elapsed >= 0.0f)
		{
			_elapsed += dt;
			while (_next_hit < _hit_times.Count && _elapsed >= _hit_times[_next_hit])
			{
				_next_hit++;
				_damage_row();
			}
			if (_elapsed >= _attack_seconds)
			{
				_elapsed = -1.0f;
				plant.play_idle(Plant.TRANSITION_BLEND_SECONDS);
			}
			return;
		}
		if (_find_target() == null)
		{
			return;
		}
		_elapsed = 0.0f;
		_next_hit = 0;
		// 原版 `SpikeweedAttack()`：`SOUND_THROW` + `anim_attack`（18 fps）
		if (_foley != "")
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(_foley));
		}
		play_action("attack", false, ATTACK_ANIM_FPS / REANIM_FPS,
				Plant.SHORT_BLEND_SECONDS);
	}

	/// <summary>
	/// 原版 `SpikeRockTakeDamage()` 的掉刺：血量掉到阈值以下就把那根大刺藏掉（每帧兜一遍，
	/// 免得动画轨道又把 `Visible` 写回来）
	/// </summary>
	public void _update_damage_tiers()
	{
		if (_tiers.Count == 0 || plant == null || plant.health == null)
		{
			return;
		}
		int current = plant.health.current;
		foreach (var (health, track) in _tiers)
		{
			if (current <= health && plant.animator != null)
			{
				plant.animator.set_track_visible(track, false);
			}
		}
	}

	/// <summary>
	/// 攻击框：从植物原点往右 20、宽 30（原版 `Rect(mX + 20, mY, 30, 100)`）
	/// </summary>
	public Rect2 get_attack_rect()
	{
		return new Rect2(plant.Position + new Vector2(_attack_left, 0.0f),
				new Vector2(_attack_width, CELL_HEIGHT));
	}

	/// <summary>
	/// 同行攻击框里有没有可扎的僵尸（原版 `FindTargetZombie(mRow, WEAPON_PRIMARY)`）
	///
	/// 飞行的（气球）不扎：原版那一条 `IsSpiky() &amp;&amp; aZombie->IsFlying() → continue`
	/// 就是为了修对战里地刺扎气球的问题；对战气球贴地飞也照样跳过。
	/// </summary>
	public Zombie _find_target()
	{
		var rect = get_attack_rect();
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != plant.lane && !zombie.is_boss())
			{
				continue;
			}
			if (zombie.is_flying())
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
			return zombie;
		}
		return null;
	}

	/// <summary>
	/// 原版 `DoRowAreaDamage(20, 33U)`：攻击框里的每只僵尸都吃一口
	///
	/// 钢地刺另有 `SpikeweedAttack()` 的载具分支：扎到冰车 / 投石车时，载具吃 1800、
	/// 自己按 `SpikeRockTakeDamage()` 掉 50 血（三根钢刺 = 450 血），这一次结算到此为止。
	///
	/// 飞行的（气球）跳过 —— 与 `_find_target()` 同一条原版排除（`IsSpiky()` 不扎 `IsFlying()`）。
	/// </summary>
	public void _damage_row()
	{
		var rect = get_attack_rect();
		var hits = new System.Collections.Generic.List<Zombie>();
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != plant.lane && !zombie.is_boss())
			{
				continue;
			}
			if (zombie.is_flying())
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
			hits.Add(zombie);
		}
		if (hits.Count == 0)
		{
			return;
		}
		// 穿透档（对战「新平衡」）：按从左到右的命中顺序吃 `pierce_damages`，表打空就不再往后传
		bool piercing = pierce_damages.Count > 0;
		if (piercing)
		{
			hits.Sort((a, b) => a.get_zombie_rect().Position.X.CompareTo(b.get_zombie_rect().Position.X));
		}
		for (int i = 0; i < hits.Count; ++i)
		{
			Zombie zombie = hits[i];
			int damage = _damage;
			if (piercing)
			{
				if (i >= pierce_damages.Count)
				{
					return;
				}
				damage = pierce_damages[i];
			}
			// 扎到载具（原版 `DoRowAreaDamage()` 的载具分支）：载具吃 1800 + `DAMAGE_SPIKE` 位，
			// 冰车 / 投石车在这一支里才进「爆胎 / 翘头 → 2.8 秒后自己爆」。类型必须是 spike：
			// `Zombie._modify_damage()` 对载具的 spike 不落本体血量（1800 会把 1350 血打穿，
			// 当场爆车会把那 2.8 秒的演出顶掉）。
			if (_vehicle_damage > 0 && _is_vehicle(zombie))
			{
				zombie.notify_spike_hit();
				zombie.take_damage(DamageKeys.create(_vehicle_damage, plant, 0,
						DamageKeys.TYPE_SPIKE));
				_hurt_self_by_vehicle(zombie);
				return;
			}
			// 普通地刺（没配 `vehicle_damage` 的模组品种）照样能扎破冰车轮胎
			if (zombie.definition != null && zombie.definition.is_zamboni())
			{
				zombie.notify_spike_hit();
			}
			zombie.take_damage(DamageKeys.create(damage, plant, 0, DamageKeys.TYPE_NORMAL));
		}
	}

	/// <summary>
	/// 载具判定（原版 `Zombie::IsVehicle()`：冰车 / 投石车）
	/// </summary>
	public static bool _is_vehicle(Zombie zombie)
	{
		if (zombie.definition == null)
		{
			return false;
		}
		return zombie.definition.is_zamboni() || zombie.definition.id == new StringName("pvz:catapult");
	}

	/// <summary>
	/// 原版 `SpikeRockTakeDamage()`：钢刺每被载具碾一次掉 50 血，掉光就整株没
	/// </summary>
	public void _hurt_self_by_vehicle(Zombie zombie)
	{
		if (_vehicle_self_damage <= 0)
		{
			return;
		}
		plant.take_damage(DamageKeys.create(_vehicle_self_damage, zombie, 0,
				DamageKeys.TYPE_NORMAL));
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
		if (anim_name == new StringName(""))
		{
			return false;
		}
		return plant.play_animation(anim_name, loop, speed, blend_seconds);
	}
}
