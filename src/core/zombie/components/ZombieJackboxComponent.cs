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
public partial class ZombieJackboxComponent : Node, IZombieChillGate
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

	private IZombieJackboxHost _zombie = null;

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

	/// <summary>
	/// 对战模式（导演出场时按 `PvpRules.apply_vs_zombie_balance()` 打开）；核心不认识「对战」
	/// </summary>
	private bool _vs_mode = false;

	/// <summary>
	/// 对战里走的是「Legacy 旧版平衡」那张表（原版 `Challenge::msVSLegacyMode`）
	/// </summary>
	private bool _vs_legacy = false;

	public void setup(IZombieJackboxHost host)
	{
		_zombie = host;
		float distance = (float)GD.RandRange(DISTANCE_MIN, DISTANCE_MAX);
		if (GD.Randi() % EARLY_ROLL == 0)
		{
			distance /= 3.0f;
		}
		float speed = host.get_walk_speed();
		if (speed < 0.0f)
		{
			speed = ZombieDef.DEFAULT_WALK_SPEED_MIN;
		}
		_run_left = (distance / Mathf.Max(speed, 0.01f)) * (float)LIMP_SPEED_FACTOR;
	}

	/// <summary>
	/// 打开对战口径（原作 `Zombie::UpdateZombieJackInTheBox()` 的 `if (mApp->IsVSMode())` 两支）：
	///
	///   · **新平衡**（`!msVSLegacyMode`）：啃**非防守**植物时每 tick 把倒计时往回顶 1
	///     （`++mPhaseCounter`，等于「啃着就不会自爆」）；倒计时到 0 还不炸，要等**身边 90 px 内
	///     有植物**才炸（魅惑的小丑不看植物，直接炸）；
	///   · **Legacy 旧表**：只在「正在啃植物」时炸（`doPop = mIsEating`），空跑到底也不炸。
	///
	/// 非对战（冒险 / 我是僵尸）不开这个开关，走原来的纯倒计时。
	/// </summary>
	public void set_vs_mode(bool legacy)
	{
		_vs_mode = true;
		_vs_legacy = legacy;
	}

	/// <summary>是不是已经切到对战口径（探针用；没切成就说 `apply_vs_zombie_balance()` 漏了这一只）</summary>
	public bool is_vs_mode()
	{
		return _vs_mode;
	}

	public bool is_vs_legacy()
	{
		return _vs_legacy;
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

	/// <summary>
	/// 冻 / 减速门槛（`IZombieChillGate`）：炸盒读秒 / 爆炸这整段不吃
	/// （原版 `CanBeChilled()` 的 JACK_IN_THE_BOX 分支）
	/// </summary>
	public bool can_be_chilled()
	{
		return !_popping;
	}

	public bool can_be_frozen()
	{
		return !_popping;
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
			if (_vs_mode)
			{
				_tick_vs();
				return;
			}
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
	/// 对战口径的「到点判定」（原作 `Zombie.cpp` 2880-2924）：
	/// 旧表 = 只在啃食时炸；新平衡 = 啃非防守植物顶回倒计时、到点后要身边真有植物才炸。
	/// </summary>
	private void _tick_vs()
	{
		if (!_zombie.has_head())
		{
			return;
		}
		if (_vs_legacy)
		{
			if (_is_eating())
			{
				_begin_pop();
			}
			return;
		}
		// `if (mIsEating) { aPlant = FindPlantTarget(ATTACKTYPE_CHEW); if (aPlant && !IsDefender) ++mPhaseCounter; }`
		if (_is_eating() && !_is_eating_defender())
		{
			_run_left += 1.0f;
		}
		if (_run_left > 0.0f)
		{
			return;
		}
		// `if (mPhaseCounter <= 0) { 魅惑 → 直接炸；否则圆内有植物才炸 }`
		if (_zombie.is_mind_controlled() || _has_plant_in_radius())
		{
			_begin_pop();
		}
	}

	private bool _is_eating()
	{
		return _zombie.get_eat_target() != null;
	}

	private bool _is_eating_defender()
	{
		Plant prey = _zombie.get_eat_target();
		return prey != null && prey.is_defender();
	}

	/// <summary>原版 `GetCircleRectOverlap(aPosX, aPosY, JackInTheBoxPlantRadius, aPlant->GetPlantRect())`</summary>
	private bool _has_plant_in_radius()
	{
		Node parent = _zombie.get_host_node().GetParent();
		if (parent == null)
		{
			return false;
		}
		Vector2 center = _zombie.get_zombie_rect().GetCenter();
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive())
			{
				continue;
			}
			if (center.DistanceTo(plant.get_collision_rect().GetCenter()) <= PLANT_RADIUS)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 停步 → 播 `anim_pop`（原版 `PlayZombieReanim("anim_pop", PLAY_ONCE_AND_HOLD, 20, 28.0f)`）
	/// </summary>
	public void _begin_pop()
	{
		_popping = true;
		_pop_left = POP_TICKS;
		_zombie.set_walk_passive(true);
		_zombie.set_eat_blocked(true);
		_zombie.clear_eat_target();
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
		Node parent = _zombie.get_host_node().GetParent();
		Vector2 center = _zombie.get_zombie_rect().GetCenter();
		/* 原版魅惑小丑只炸僵尸（`KillAllZombiesInRadius(..., 127)`），不炸植物 */
		bool mind_controlled = _zombie.is_mind_controlled();
		if (parent != null)
		{
			foreach (Node child in parent.GetChildren())
			{
				if (child is Zombie other && !ReferenceEquals(other.get_host_node(), _zombie.get_host_node())
					&& other.is_zombie_side() && other.lane == _zombie.get_lane() && other.is_alive())
				{
					// 原版走 `KillAllZombiesInRadius()`：圆心到**僵尸矩形**的最近距离 ≤ 115（不是点位差）
					if (Bullet._distance_to_rect(center, other.get_zombie_rect()) <= ZOMBIE_RADIUS)
					{
						other.take_damage(DamageKeys.create(EXPLODE_DAMAGE, _zombie.get_host_node(), 0,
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
						plant.take_damage(DamageKeys.create(EXPLODE_DAMAGE, _zombie.get_host_node(), 0,
							DamageKeys.TYPE_EXPLOSION));
					}
				}
			}
			ZombieParticles.jackbox_explode(parent, center, _zombie.get_host_node().ZIndex);
		}
		// 砸罐子关：3×3 内的罐子跟着炸开（原版 `Challenge::ScaryPotterJackExplode()`）
		CoreEvents.emit(CoreEvents.BATTLE_JACKBOX_EXPLODED, new GodotDictionary
		{
			{ "zombie", (Variant)_zombie.get_host_node() },
			{ "lane", (Variant)_zombie.get_lane() },
			{ "position", (Variant)center },
		});
		_zombie.disappear("jackbox_explode");
	}

	/// <summary>
	/// 播一口音效（没有资源时只打一条日志，不阻断行为）
	/// </summary>
	public void _play(string path)
	{
		if (!_zombie.get_host_node().IsInsideTree())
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
