using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冰车：照原版 `Zombie::UpdateZamboni()` + `CheckForZombieStep()` → `CheckSquish(ATTACKTYPE_DRIVE_OVER)`。
///
/// 三件事：
///   · **车速**：`mVelX = TodAnimateCurveFloat(700, 300, mPosX, 0.25, 0.05)`（只在 `mPosX &gt; 400` 生效），
///     越靠近屋子开得越慢。冰车 reanim 没有 `_ground` 轨道，行走组件正好退回「每 tick 走满
///     `mVelX`」那一支，改速度就是改世界速度；
///   · **碾压**：攻击框 `Rect(10, -13, 133, 140)` 与同行植物横向重叠 ≥ 20、且不是地刺，
///     就当场碾死（原版 `SquishAllInSquare()`）继续开，不减速、不停车；
///   · **冰道**：车头 `x + 118`（下限 25）写进本行的 `mIceMinX`，冰计时器顶回 3000 tick。
///
/// 不在这里做：原版还会把本体贴图换成 `DAMAGE2`（`Zombie_zamboni_1/2`），本作车身贴图走
/// `ZombieParticles.REANIM_TEXTURES` 的部件覆盖，暂时没接这一档，差异记在
/// `docs/模块/关卡3-6~3-9.md` §4。
///
/// 移植自 `src/core/zombie/components/zombie_zamboni_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieZamboniComponent : Node
{
	/// <summary>
	/// 原版 `SquishAllInSquare()` 是「直接杀死」，本作用一发超量碾压伤害走同一条伤害管线
	/// （地刺 / 南瓜这类护甲也一炮清掉，和原版「碾过去就是没了」等价）
	/// </summary>
	public const int SQUISH_DAMAGE = 99999;

	/// <summary>
	/// 原版 `CheckSquish()`：横向重叠 ≥ 20 才算压到
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 原版 `UpdateZamboni()` 的速度曲线端点与区间
	/// </summary>
	public const float SPEED_FAST_X = 700.0f;

	public const float SPEED_SLOW_X = 300.0f;

	public const float SPEED_FAST = 0.25f;

	public const float SPEED_SLOW = 0.05f;

	/// <summary>
	/// 曲线只在 `mPosX &gt; 400` 时重算，进 400 之内保持最后算出的 0.05
	/// </summary>
	public const float SPEED_CURVE_LIMIT_X = 400.0f;

	/// <summary>
	/// 冰道：车头前 118px 起铺，最左到 25（原版 `UpdateZamboni()`）
	/// </summary>
	public const float ICE_AHEAD_X = 118.0f;

	public const float ICE_MIN_X = 25.0f;

	/// <summary>
	/// 屋顶关冰道起点下限（原版 `anIceX = max(anIceX, 500)`）
	/// </summary>
	public const float ICE_MIN_X_ROOF = 500.0f;

	/// <summary>
	/// 原版 `ZamboniDeath()`：爆胎后 `mPhaseCounter = 280` tick（2.8 秒）再进 `ZOMBIE_DYING`，
	/// 到点由 `UpdateDeath()` 补 `PARTICLE_ZAMBONI_EXPLOSION` + `DieWithLoot()`
	/// </summary>
	public const float FLAT_DEATH_SECONDS = 2.8f;

	/// <summary>
	/// 原版 `Rand(4) == 0`：四分之一概率抽到 `anim_wheelie2`（车头翘翻那支）
	/// </summary>
	public const int WHEELIE2_ONE_IN = 4;

	/// <summary>
	/// 抽 `anim_wheelie2` 还要 `mPosX < 600`（离房子太近就不翘了）
	/// </summary>
	public const float WHEELIE2_MAX_X = 600.0f;

	/// <summary>
	/// 爆胎时原版 `SetImageOverride("Zombie_zamboni_1/2", …DAMAGE2)`：车身两截换成被打烂的那套图
	/// （`pak/reanim/Zombie_zamboni_1_damage2.png` / `Zombie_zamboni_2_damage2.png`）
	/// </summary>
	public const string BODY_TRACK_1 = "Zombie_zamboni_1";

	public const string BODY_TRACK_2 = "Zombie_zamboni_2";

	public const string BODY_DAMAGE2_TEXTURE_1 = "res://pak/reanim/Zombie_zamboni_1_damage2.png";

	public const string BODY_DAMAGE2_TEXTURE_2 = "res://pak/reanim/Zombie_zamboni_2_damage2.png";

	private Zombie _zombie = null;

	private BattleMap _map = null;

	/// <summary>
	/// 轮胎已被地刺扎破（原版 `mFlatTires`）：车停死、不再铺冰 / 碾压，2.8 秒后倒地
	/// </summary>
	private bool _flat = false;

	private float _flat_left = 0.0f;

	/// <summary>
	/// 爆胎时抽到了 `anim_wheelie2`（原版 `mZamboniFall`）：收场粒子换 `PARTICLE_ZAMBONI_EXPLOSION2`
	/// </summary>
	private bool _flipped = false;

	public void setup(Zombie host)
	{
		_zombie = host;
		if (host.definition == null || !host.definition.is_zamboni())
		{
			SetProcess(false);
			return;
		}
		// 冰车不啃：没有 `eat` 动画，进 EAT 状态会把车停在植物前（原版也只碾不啃）
		host.set_eat_blocked(true);
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		if (_flat)
		{
			_flat_left = Mathf.Max(_flat_left - (float)delta, 0.0f);
			if (_flat_left <= 0.0f)
			{
				_zombie.die(DeathMethods.BURST);
			}
			return;
		}
		// 翻车 / 被碾 / 倒地这几段位置不受控，别再写速度或铺冰
		if (_zombie.state == Zombie.State.DIE || _zombie.state == Zombie.State.MOWERED)
		{
			return;
		}
		_apply_speed_curve();
		_lay_ice();
		_crush_plants();
	}

	/// <summary>
	/// 地刺扎破轮胎（原版 `ZamboniDeath()` 的 spike 分支，`Zombie.cpp` 7646~7678）：
	/// `mVelX = 0`、`mFlatTires = true`、`FOLEY_TIRE_POP`、`PARTICLE_ZAMBONI_TIRE` at
	/// `(mPosX+29, mPosY+114)`、`mPhaseCounter = 280` tick 后 `DieWithLoot()`；
	/// 之后再挨地刺只重置 280 tick（原版 `PHASE_ZAMBONI_FLAT` 那支），不再出声。
	///
	/// 倒地动画**有**：`Zombie_zamboni` reanim 里 `anim_wheelie1`（12fps）/ `anim_wheelie2`（10fps）
	/// 都在，`Rand(4) == 0 && mPosX < 600` 抽 `wheelie2`（车头翘起、冒烟不挂车轨），
	/// 否则 `wheelie1`（车身挂 `zombie_zamboni_1` 轨 `(35,85)` 的烟）。2.8 秒后爆车
	/// （`wheelie2` 换 `PARTICLE_ZAMBONI_EXPLOSION2`，见 `Zombie._play_burst_death()`）。
	/// </summary>
	public void on_spike_hit()
	{
		if (_flat || _zombie == null || !_zombie.is_alive())
		{
			return;
		}
		_flat = true;
		_flat_left = FLAT_DEATH_SECONDS;
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(0.0f);
		}
		_zombie.set_eat_blocked(true);
		_apply_body_damage_texture();
		_flipped = GD.Randi() % WHEELIE2_ONE_IN == 0 && _zombie.Position.X < WHEELIE2_MAX_X;
		_zombie.play_zamboni_wheelie(_flipped);
		ZombieParticles.vehicle_tire(_zombie);
		// 原版只有 `wheelie1` 那支把烟挂到 `zombie_zamboni_1` 轨 `(35,85)`；`wheelie2` 是车头翻起来，
		// 不挂车身烟（烟由轮胎粒子那一发自己带）
		if (!_flipped)
		{
			ZombieParticles.vehicle_smoke(_zombie, ZombieParticles.ZAMBONI_SMOKE_OFFSET);
		}
	}

	/// <summary>
	/// 爆胎时把车身两截换成 `DAMAGE2` 图（原版 `TakeBodyDamage()` 的 spike 分支里那两句
	/// `SetImageOverride`，在 `ZamboniDeath()` 之前）
	/// </summary>
	public void _apply_body_damage_texture()
	{
		if (_zombie.animator is not ZombieAnimator animator)
		{
			return;
		}
		animator.set_texture_override(BODY_TRACK_1, AssetRegistry.get_texture(BODY_DAMAGE2_TEXTURE_1));
		animator.set_texture_override(BODY_TRACK_2, AssetRegistry.get_texture(BODY_DAMAGE2_TEXTURE_2));
	}

	/// <summary>
	/// 轮胎是否已被扎破（原版 `mFlatTires`）
	/// </summary>
	public bool is_flat()
	{
		return _flat;
	}

	/// <summary>
	/// 爆胎时抽到的是 `anim_wheelie2`（车头翘翻）—— 收场粒子要换 `PARTICLE_ZAMBONI_EXPLOSION2`
	/// </summary>
	public bool is_flipped()
	{
		return _flipped;
	}

	/// <summary>
	/// 原版 `UpdateZamboni()` 的车速曲线：700 → 0.25、300 → 0.05，线性
	/// </summary>
	public void _apply_speed_curve()
	{
		float x = _zombie.Position.X;
		if (x > SPEED_CURVE_LIMIT_X && _zombie.walk != null)
		{
			float t = Mathf.Clamp((SPEED_FAST_X - x) / (SPEED_FAST_X - SPEED_SLOW_X), 0.0f, 1.0f);
			_zombie.walk.set_speed(Mathf.Lerp(SPEED_FAST, SPEED_SLOW, t));
		}
	}

	/// <summary>
	/// 车头铺冰：只在陆地行生效（水道行冰车进不去，`can_enter_pool` 已经排掉）
	/// </summary>
	public void _lay_ice()
	{
		BattleMap map = _resolve_map();
		if (map == null)
		{
			return;
		}
		map.lay_ice(_zombie.lane, Mathf.Max(_zombie.Position.X + ICE_AHEAD_X,
			_zombie.stage_has_roof ? ICE_MIN_X_ROOF : ICE_MIN_X));
	}

	/// <summary>
	/// 碾过同行植物：重叠 ≥ 20 就整格碾死（原版 `SquishAllInSquare()` 会连带压掉同格叠种）
	/// </summary>
	public void _crush_plants()
	{
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return;
		}
		Rect2 attack_rect = _zombie.get_attack_rect();
		var attack = new Rect2(_zombie.Position + attack_rect.Position, attack_rect.Size);
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive() || plant.lane != _zombie.lane)
			{
				continue;
			}
			// 地刺扎不扎破轮胎是另一套（`mFlatTires`），这里先按原版 `!aPlant->IsSpiky()` 跳过
			if (plant.is_spiky())
			{
				continue;
			}
			if (_rect_overlap(attack, plant.get_collision_rect()) < MIN_OVERLAP)
			{
				continue;
			}
			plant.take_damage(DamageKeys.create(SQUISH_DAMAGE, _zombie, 0,
				DamageKeys.TYPE_SQUISH));
		}
	}

	/// <summary>
	/// 从僵尸的父层（`Lawn`）往上取地图；取不到就每帧重试
	/// </summary>
	/// <summary>
	/// 从僵尸的父层（`Lawn`）往上取地图；取不到就每帧重试（入树顺序不保证）
	/// </summary>
	public BattleMap _resolve_map()
	{
		if (_map != null && GodotObject.IsInstanceValid(_map))
		{
			return _map;
		}
		Node lawn = _zombie.GetParent();
		Node candidate = lawn?.GetParent();
		_map = candidate as BattleMap;
		return _map;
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
