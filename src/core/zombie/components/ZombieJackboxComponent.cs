using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 小丑僵尸：抱着玩偶匣走一段路，匣子炸开，炸死周围植物 / 僵尸，自己也不留尸体。
///
/// 照原版 `Zombie::UpdateZombieJackInTheBox()`：
///   · 出场抽一个「还要走多远」`450 + Rand(300)`，5%（`Rand(20) == 0`）直接除以 3 早爆；
///   · 倒计时按 `距离 / mVelX × 2`（`ZOMBIE_LIMP_SPEED_FACTOR`）折算成 tick，走到 0 进 `POPPING`；
///   · `anim_pop` 播完（110 tick）才炸：先把附近的僵尸打死（同行 115 px，含自己以外的），
///     再把植物炸掉（90 px 圆），最后 `DieNoLoot()` 只留粒子。
///
/// 原版的炸点判定走 `KillAllZombiesInRadius` / `KillAllPlantsInRadius`：
/// 僵尸按**同一行 + 半径**，植物按**圆心距离**（跨行也算），这里照抄。
///
/// 移植自 `src/core/zombie/components/zombie_jackbox_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieJackboxComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `ZOMBIE_LIMP_SPEED_FACTOR`：小丑的倒计时按走速折半算
	/// </summary>
	public const int LIMP_SPEED_FACTOR = 2;

	/// <summary>
	/// 原版 `aDistance = 450 + Rand(300)`
	/// </summary>
	public const int DISTANCE_MIN = 450;

	public const int DISTANCE_MAX = 749;

	/// <summary>
	/// 原版 `Rand(20) == 0` 早爆：距离除以 3
	/// </summary>
	public const int EARLY_ROLL = 20;

	/// <summary>
	/// 原版 POPPING 的 `mPhaseCounter = 110`（tick）
	/// </summary>
	public const float POP_TICKS = 110.0f;

	/// <summary>
	/// 原版 `IsScaryPotterLevel()`：砸罐子关的小丑刚落地就是 `mPhaseCounter = 10`（tick）
	/// </summary>
	public const float SCARY_POTTER_TICKS = 10.0f;

	/// <summary>
	/// 原版 `mPhaseCounter == 80` 时播 `FOLEY_JACK_SURPRISE`
	/// </summary>
	public const float SURPRISE_TICK = 80.0f;

	/// <summary>
	/// 原版 `JackInTheBoxZombieRadius` / `JackInTheBoxPlantRadius`
	/// </summary>
	public const float ZOMBIE_RADIUS = 115.0f;
	public const float PLANT_RADIUS = 90.0f;

	/// <summary>
	/// 原版 `KillAllZombiesInRadius` 的伤害（一发必死）
	/// </summary>
	public const int EXPLODE_DAMAGE = 1800;

	public const string SOUND_BOX = "res://pak/sounds/jackinthebox.ogg";

	public static readonly Godot.Collections.Array<string> SURPRISE_SOUNDS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/jack_surprise.ogg",
		"res://pak/sounds/jack_surprise.ogg",
		"res://pak/sounds/jack_surprise2.ogg",
	};

	public const string SOUND_EXPLOSION = "res://pak/sounds/explosion.ogg";

	/// <summary>
	/// 原版开盖那一下的 `PlaySample(SOUND_BOING)`（`Zombie.cpp` 2310，紧接 `StopZombieSound()`
	/// 停掉匣子音乐、再切 `anim_pop`）；和惊吓声（`FOLEY_JACK_SURPRISE`，0.8 tick 后）不是一回事
	/// </summary>
	public const string SOUND_BOING = "res://pak/sounds/boing.ogg";

	private Zombie _zombie = null;

	/// <summary>
	/// 离炸还有多少 tick（原版 `mPhaseCounter`）
	/// </summary>
	private float _run_left = 0.0f;

	/// <summary>
	/// POPPING 还剩多少 tick
	/// </summary>
	private float _pop_left = 0.0f;

	private bool _popping = false;

	private bool _exploded = false;

	private bool _surprise_played = false;

	public void setup(Zombie host)
	{
		_zombie = host;
		float distance = (float)GD.RandRange(DISTANCE_MIN, DISTANCE_MAX);
		if (GD.Randi() % EARLY_ROLL == 0)
		{
			distance /= 3.0f;
		}
		float speed = host.walk != null ? host.walk.speed : ZombieDef.DEFAULT_WALK_SPEED_MIN;
		_run_left = (distance / Mathf.Max(speed, 0.01f)) * (float)LIMP_SPEED_FACTOR;
	}

	/// <summary>
	/// 进树后开始放匣子音乐（原版 `StartZombieSound()` 的 `FOLEY_JACKINTHEBOX`）
	/// </summary>
	public void start()
	{
		// 原版：`if (IsScaryPotterLevel()) mPhaseCounter = 10;`（砸罐子里落地 0.1 秒就炸）
		// 关卡口径由 `BattleManager` 在 spawn 时写，setup 阶段还拿不到，所以放这里
		if (_zombie != null && _zombie.is_potter_level)
		{
			_run_left = SCARY_POTTER_TICKS;
		}
		_play(SOUND_BOX);
	}

	public bool is_popping()
	{
		return _popping;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive() || _exploded)
		{
			return;
		}
		if (_zombie.is_frozen())
		{
			return;
		}
		if (!_popping)
		{
			_run_left -= (float)delta * TICKS_PER_SECOND;
			if (_run_left <= 0.0f && _zombie.has_head())
			{
				_begin_pop();
			}
			return;
		}
		_pop_left -= (float)delta * TICKS_PER_SECOND;
		if (!_surprise_played && _pop_left <= SURPRISE_TICK)
		{
			_surprise_played = true;
			_play(SURPRISE_SOUNDS[(int)(GD.Randi() % (uint)SURPRISE_SOUNDS.Count)]);
		}
		if (_pop_left <= 0.0f)
		{
			_explode();
		}
	}

	/// <summary>
	/// 停步 → 播 `anim_pop`（原版 `PlayZombieReanim("anim_pop", PLAY_ONCE_AND_HOLD, 20, 28.0f)`）
	/// </summary>
	public void _begin_pop()
	{
		_popping = true;
		_pop_left = POP_TICKS;
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = true;
		}
		_zombie.set_eat_blocked(true);
		if (_zombie.eat != null)
		{
			_zombie.eat.target = null;
		}
		_zombie.play_jackbox_pop();
		_play(SOUND_BOING);
	}

	/// <summary>
	/// 到点爆炸：僵尸 / 植物 / 粒子 / 棋盘震动，最后自己消失
	/// </summary>
	public void _explode()
	{
		_exploded = true;
		_play(SOUND_EXPLOSION);
		Node parent = _zombie.GetParent();
		Vector2 center = _zombie.get_zombie_rect().GetCenter();
		/* 原版魅惑小丑只炸僵尸（`KillAllZombiesInRadius(..., 127)`），不炸植物 */
		bool mind_controlled = _zombie.is_mind_controlled();
		if (parent != null)
		{
			foreach (Node child in parent.GetChildren())
			{
				if (child is Zombie other && other != _zombie && other.is_zombie_side()
					&& other.lane == _zombie.lane && other.is_alive())
				{
					// 原版走 `KillAllZombiesInRadius()`：圆心到**僵尸矩形**的最近距离 ≤ 115（不是点位差）
					if (Bullet._distance_to_rect(center, other.get_zombie_rect()) <= ZOMBIE_RADIUS)
					{
						other.take_damage(DamageKeys.create(EXPLODE_DAMAGE, _zombie, 0,
							DamageKeys.TYPE_EXPLOSION));
					}
				}
			}
			if (!mind_controlled)
			{
				foreach (Node child in parent.GetChildren())
				{
					if (child is not Plant plant || !plant.is_alive())
					{
						continue;
					}
					float distance = center.DistanceTo(plant.get_collision_rect().GetCenter());
					if (distance <= PLANT_RADIUS)
					{
						plant.take_damage(DamageKeys.create(EXPLODE_DAMAGE, _zombie, 0,
							DamageKeys.TYPE_EXPLOSION));
					}
				}
			}
			ZombieParticles.jackbox_explode(parent, center, _zombie.ZIndex);
		}
		// 砸罐子关：3×3 内的罐子跟着炸开（原版 `Challenge::ScaryPotterJackExplode()`）
		CoreEvents.emit(CoreEvents.BATTLE_JACKBOX_EXPLODED, new GodotDictionary
		{
			{ "zombie", (Variant)_zombie },
			{ "lane", (Variant)_zombie.lane },
			{ "position", (Variant)center },
		});
		_zombie.disappear("jackbox_explode");
	}

	/// <summary>
	/// 播一口音效（没有资源时只打一条日志，不阻断行为）
	/// </summary>
	public void _play(string path)
	{
		if (!_zombie.IsInsideTree())
		{
			return;
		}
		AudioStream stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			Log.Warn($"小丑僵尸：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}
}
