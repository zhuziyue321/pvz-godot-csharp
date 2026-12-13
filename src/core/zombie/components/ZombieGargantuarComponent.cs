using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 巨人僵尸 / 红眼巨人（原版 `ZOMBIE_GARGANTUAR` / `ZOMBIE_REDEYE_GARGANTUAR`，
/// `Zombie::UpdateZombieGargantuar()`）。
///
/// 两件事，按原版顺序判：
///   1. **砸击**：前方攻击框够到植物 → `anim_smash`（16fps、播一次停住）；
///      0.64 相位把**那一格全部植物**压扁（原版 `SquishAllInSquare()`），播完回走路；
///   2. **投小鬼**：还抱着小鬼、本体 &lt; 半血、离房子还有 400 px（`x - 360 &gt; 40`）→
///      `anim_throw`（24fps、播一次停住）；0.74 相位在 `x - 133` 生成小鬼（抛物线由
///      `ZombieImpComponent` 接），播完回走路。
///
/// 巨人不会啃：`_setup_behavior()` 里直接把 `eat_blocked` 固定为 true（原版 `CanTargetPlant()`
/// 不吃任何植物，只砸）。
///
/// 与原版的对照：砸击那一拍的 `FOLEY_THUMP` + `ShakeBoard(0, 3)` 都接上了
/// （`_play_smash_feedback()`），砸空也响、也晃，跟原版一致。
///
/// 移植自 `src/core/zombie/components/zombie_gargantuar_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieGargantuarComponent : Node
{
	/// <summary>
	/// 原版 `ShouldTriggerTimedEvent(0.64f)`：砸击判定落在 smash 动画 64%
	/// </summary>
	public const float SMASH_PHASE = 0.64f;

	/// <summary>
	/// 原版 `ShouldTriggerTimedEvent(0.74f)`：投掷判定落在 throw 动画 74%
	/// </summary>
	public const float THROW_PHASE = 0.74f;

	/// <summary>
	/// 原版 `anim_smash` 的帧率（16fps、混 20 tick）
	/// </summary>
	public const float SMASH_FPS = 16.0f;

	/// <summary>
	/// 原版 `anim_throw` 的帧率（24fps、混 20 tick）
	/// </summary>
	public const float THROW_FPS = 24.0f;

	/// <summary>
	/// 原版 `GetRectOverlap(...) &gt;= 20` 才算够到植物
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 原版 `mPosX - 360` 的投掷距离门槛
	/// </summary>
	public const float THROW_DISTANCE_BASE = 360.0f;

	public const float THROW_MIN_DISTANCE = 40.0f;

	/// <summary>
	/// 小鬼出生点相对巨人的横向偏移（原版 `mPosX - 133`）
	/// </summary>
	public const float IMP_OFFSET_X = -133.0f;

	/// <summary>
	/// 魅惑巨人扔小鬼：原版 `aZombieImp-&gt;mPosX = mPosX + mWidth`（往身后扔，朝右飞）
	/// </summary>
	public const float MIND_CONTROL_SPAWN_OFFSET = 80.0f;

	/// <summary>
	/// 小鬼被扔出时的初始海拔（原版 `mAltitude = 88`）
	/// </summary>
	public const float IMP_START_ALTITUDE = 88.0f;

	/// <summary>
	/// 被扔出的小鬼横向速度（原版 `mVelX = 3`，px/tick → 300 px/s）
	/// </summary>
	public const float IMP_THROW_SPEED = 300.0f;

	/// <summary>
	/// 扔出去后巨人身上要藏掉的部件（原版 `ReanimShowPrefix("Zombie_imp", HIDDEN)` 等）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> THROWN_HIDDEN_PREFIXES = new Godot.Collections.Array<StringName> { "Zombie_imp", "Zombie_gargantuar_whiterope" };

	public const string SOUND_SMASH = "res://pak/sounds/gargantuar_thump.ogg";

	public const string SOUND_THROW = "res://pak/sounds/imp.ogg";

	/// <summary>
	/// 原版进 SMASHING 相位时播 `FOLEY_LOW_GROAN`
	/// </summary>
	public const string SOUND_SMASH_START = "res://pak/sounds/lowgroan.ogg";

	/// <summary>
	/// 原版 0.74 相位松手时播 `FOLEY_SWING`，小鬼落地 / 出手后才是 `FOLEY_IMP`
	/// </summary>
	public const string SOUND_SWING = "res://pak/sounds/swing.ogg";

	/// <summary>
	/// 原版砸钢地刺：巨人自己吃 20、钢地刺按 `SpikeRockTakeDamage()` 掉 50（450 血 = 9 下）
	/// </summary>
	public const int SPIKEROCK_SELF_DAMAGE = 20;

	public const int SPIKEROCK_DAMAGE = 50;

	/// <summary>
	/// 被魅惑的巨人砸僵尸：红眼 1000、普通 500（原版 `TakeDamage(1000, 0U)` / `500`）
	/// </summary>
	public const int RED_EYE_DAMAGE = 1000;

	public const int NORMAL_TARGET_DAMAGE = 500;

	public enum Phase
	{
		NORMAL,
		SMASHING,
		THROWING,
	}

	private IZombieGargantuarHost _zombie = null;

	/// <summary>
	/// 宿主还活着（`IZombieGargantuarHost` 不是 `GodotObject`，要拿节点本体判）
	/// </summary>
	private bool _host_valid()
	{
		return _zombie is GodotObject node && GodotObject.IsInstanceValid(node);
	}

	private Phase _phase = Phase.NORMAL;

	/// <summary>
	/// 还抱着小鬼（原版 `mHasObject`）
	/// </summary>
	private bool _has_object = true;

	private float _elapsed = 0.0f;

	private float _length = 0.0f;

	private bool _fired = false;

	private Plant _target = null;

	public void setup(IZombieGargantuarHost host)
	{
		_zombie = host;
	}

	public override void _Process(double delta)
	{
		if (!_host_valid() || !_zombie.is_alive() || _zombie.is_frozen())
		{
			return;
		}
		switch (_phase)
		{
			case Phase.SMASHING:
				_advance_smash((float)delta);
				break;
			case Phase.THROWING:
				_advance_throw((float)delta);
				break;
			case Phase.NORMAL:
				_check_actions();
				break;
		}
	}

	/// <summary>
	/// 走路中：先判投掷（原版在找植物之前），再判砸击
	///
	/// 被魅惑的巨人只砸僵尸、不砸植物（原版 `mMindControlled` 分支直接走 `FindZombieTarget()`）。
	/// </summary>
	public void _check_actions()
	{
		if (!_zombie.can_walk())
		{
			return;
		}
		// 原版投掷判断在魅惑分支**之前**：魅惑巨人半血、离房子 400 px 时也会把手里的小鬼朝身后扔出去
		if (_can_throw())
		{
			_begin_throw();
			return;
		}
		if (_zombie.is_mind_controlled())
		{
			if (_find_zombie_target() != null)
			{
				_begin_smash(null);
			}
			return;
		}
		Plant plant = _find_plant();
		if (plant != null)
		{
			_begin_smash(plant);
			return;
		}
		// 砸罐子关：走到罐子格上也会停步砸（原版 `mApp->IsScaryPotterLevel()` 的 `GetScaryPotAt()`）
		var cell = _zombie_cell();
		if (cell.X >= 0 && _zombie.has_scary_pot_at(cell.Y, cell.X))
		{
			_begin_smash(null);
		}
	}

	/// <summary>
	/// 巨人当前站在哪一格（原版 `PixelToGridX(mPosX, mPosY)` / `mRow`）
	/// </summary>
	public Vector2I _zombie_cell()
	{
		BattleMap map = _zombie.get_battle_map();
		if (map == null)
		{
			return new Vector2I(-1, -1);
		}
		// `_zombie.Position` 是棋盘点（僵尸挂在草坪层下）：`get_cell_at()` 吃画布点，走 `cell_at_board()`
		return map.cell_at_board(_zombie.Position);
	}

	public bool _can_throw()
	{
		if (!_has_object)
		{
			return false;
		}
		if (_zombie.get_health() >= _zombie.get_max_health() / 2)
		{
			return false;
		}
		return _zombie.Position.X - THROW_DISTANCE_BASE > THROW_MIN_DISTANCE;
	}

	#region 砸击

	public void _begin_smash(Plant plant)
	{
		_target = plant;
		_phase = Phase.SMASHING;
		_fired = false;
		_elapsed = 0.0f;
		_length = _zombie.play_gargantuar_smash();
		if (_length <= 0.0f)
		{
			_length = 1.0f;
		}
		_zombie.set_motion_hold(true);
		_play_sound(SOUND_SMASH_START);
	}

	public void _advance_smash(float delta)
	{
		_elapsed += delta;
		if (!_fired && _elapsed >= _length * SMASH_PHASE)
		{
			_fired = true;
			_smash_current_cell();
		}
		if (_elapsed >= _length)
		{
			_finish_action();
		}
	}

	/// <summary>
	/// 砸击那一帧：原版是现场重找目标（前摇期间被铲掉 / 换种都按新目标算）
	///
	/// 两个原版特例：
	///   · 被魅惑的巨人砸同行的僵尸（`mMindControlled` → `FindZombieTarget()`，红眼 1000 / 普通 500）；
	///   · 砸到钢地刺：巨人自己吃 20，钢地刺按 `SpikeRockTakeDamage()` 掉 50、不整株消失（450 血 = 9 下）。
	/// </summary>
	public void _smash_current_cell()
	{
		if (_zombie.is_mind_controlled())
		{
			_smash_zombie_target();
			return;
		}
		var cell = _zombie_cell();
		if (cell.X >= 0 && _zombie.has_scary_pot_at(cell.Y, cell.X))
		{
			// 原版 0.64 相位：先按罐子所在格开罐（和砸植物互不排斥）
			_zombie.open_scary_pot_at(cell.Y, cell.X);
		}
		if (_zombie.is_izombie_mode)
		{
			// 原版 0.64 相位：`IZombieGetBrainTarget(this)` 命中就压扁脑子
			IzombieBrain brain = _zombie.get_brain_target();
			if (brain != null && brain.is_alive())
			{
				brain.squish();
			}
		}
		Plant plant = _find_plant();
		if (plant == null)
		{
			_play_smash_feedback();
			return;
		}
		int lane = plant.lane;
		int col = plant.col;
		Node parent = _zombie.get_host_node().GetParent();
		if (parent == null)
		{
			return;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant other || !other.is_alive())
			{
				continue;
			}
			if (other.lane != lane || other.col != col)
			{
				continue;
			}
			if (other.id == "pvz:spike_rock")
			{
				_zombie.take_body_damage(SPIKEROCK_SELF_DAMAGE);
				other.take_damage(DamageKeys.create(SPIKEROCK_DAMAGE, _zombie.get_host_node(), 0,
					DamageKeys.TYPE_NORMAL));
				continue;
			}
			other.set_death_cause("gargantuar");
			other.die(DeathMethods.SMASH);
		}
		_play_smash_feedback();
	}

	/// <summary>
	/// 被魅惑的巨人：砸同行僵尸（原版 `Zombie::UpdateGargantuar()` 的 `mMindControlled` 分支）
	///
	/// 原版这一拍**不管砸没砸到**都先 `PlayFoley(FOLEY_THUMP)` + `ShakeBoard(0, 3)`，
	/// 再把 `FindZombieTarget()` 的结果按红眼 1000 / 普通 500 打下去。
	/// </summary>
	public void _smash_zombie_target()
	{
		_play_smash_feedback();
		Zombie target = _find_zombie_target();
		if (target == null)
		{
			return;
		}
		int damage = _zombie.get_def() != null
			&& _zombie.get_def().id == "pvz:redeye_gargantuar"
			? RED_EYE_DAMAGE
			: NORMAL_TARGET_DAMAGE;
		target.take_damage(DamageKeys.create(damage, _zombie.get_host_node(), 0, DamageKeys.TYPE_NORMAL));
	}

	/// <summary>
	/// 原版 `FindZombieTarget()`：同行、离得最近、横向重叠 ≥ 20 的僵尸（跳过自己和同类魅惑僵尸）
	/// </summary>
	public Zombie _find_zombie_target()
	{
		Node parent = _zombie.get_host_node().GetParent();
		if (parent == null)
		{
			return null;
		}
		Zombie self = _zombie as Zombie;
		Rect2 zombie_rect = _zombie.get_attack_rect();
		var attack = new Rect2(_zombie.Position + zombie_rect.Position, zombie_rect.Size);
		Zombie best = null;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Zombie other || other == self || !other.is_alive())
			{
				continue;
			}
			if (other.lane != _zombie.get_lane() || other.is_mind_controlled())
			{
				continue;
			}
			if (other.is_flying())
			{
				continue;
			}
			if (other.digger != null && other.digger.is_underground())
			{
				continue;
			}
			if (other.bungee != null && other.bungee.is_airborne_phase())
			{
				continue;
			}
			if (other.is_boss() && other.boss != null && !other.boss.is_vulnerable())
			{
				continue;
			}
			float overlap = _rect_overlap(attack, other.get_zombie_rect());
			if (overlap < MIN_OVERLAP && !(overlap > 0.0f && other.is_eating()))
			{
				continue;
			}
			if (best == null || other.Position.X < best.Position.X)
			{
				best = other;
			}
		}
		return best;
	}

	/// <summary>
	/// 攻击框够得到的最上层植物（同行 + 横向重叠 ≥ 20）
	/// </summary>
	public Plant _find_plant()
	{
		Node parent = _zombie.get_host_node().GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 zombie_rect = _zombie.get_attack_rect();
		var attack = new Rect2(_zombie.Position + zombie_rect.Position, zombie_rect.Size);
		Plant best = null;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane != _zombie.get_lane())
			{
				continue;
			}
			if (_rect_overlap(attack, plant.get_collision_rect()) < MIN_OVERLAP)
			{
				continue;
			}
			if (best == null || plant.stack_level > best.stack_level)
			{
				best = plant;
			}
		}
		return best;
	}

	#endregion

	#region 投掷

	public void _begin_throw()
	{
		_phase = Phase.THROWING;
		_fired = false;
		_elapsed = 0.0f;
		_length = _zombie.play_gargantuar_throw();
		if (_length <= 0.0f)
		{
			_length = 1.0f;
		}
		_zombie.set_motion_hold(true);
	}

	public void _advance_throw(float delta)
	{
		_elapsed += delta;
		if (!_fired && _elapsed >= _length * THROW_PHASE)
		{
			_fired = true;
			_throw_imp();
		}
		if (_elapsed >= _length)
		{
			_finish_action();
		}
	}

	/// <summary>
	/// 0.74 相位：松开小鬼 → 隐掉抱着的部件 → 在 `x - 133` 生成一只抛物线小鬼
	/// </summary>
	public void _throw_imp()
	{
		_has_object = false;
		var zombie_animator = _zombie.get_animator() as ZombieAnimator;
		if (zombie_animator != null)
		{
			zombie_animator.add_hidden_prefixes(THROWN_HIDDEN_PREFIXES);
		}
		// 原版松手这一拍先 `FOLEY_SWING`，出手后再 `FOLEY_IMP`
		_play_sound(SOUND_SWING);
		float distance = _throw_distance();
		float vel_z = 0.5f * (distance / 3.0f) * 0.05f * Zombie.LOGIC_TICKS_PER_SECOND;
		bool mind_controlled = _zombie.is_mind_controlled();
		float scale = _zombie.get_body_scale();
		bool chilled = _zombie.is_chilled();
		float spawn_x = mind_controlled
			? _zombie.Position.X + MIND_CONTROL_SPAWN_OFFSET
			: _zombie.Position.X + IMP_OFFSET_X;
		float vel_x = mind_controlled ? -IMP_THROW_SPEED : IMP_THROW_SPEED;
		Callable summon = _zombie.get_summon_service();
		if (summon.Target != null || summon.Delegate != null)
		{
			Variant summoned = summon.Call("pvz:imp", _zombie.get_lane(),
				new Vector2(spawn_x, 0.0f), _zombie.get_wave_number());
			Zombie imp = summoned.AsGodotObject() as Zombie;
			if (imp != null && imp.imp != null)
			{
				imp.imp.start_thrown(vel_x, vel_z, IMP_START_ALTITUDE, scale, mind_controlled, chilled);
			}
		}
		_play_sound(SOUND_THROW);
	}

	/// <summary>
	/// 原版投掷距离：`mPosX - 360`，夹在 40~140；屋顶再减 180、下限 -140
	/// </summary>
	public float _throw_distance()
	{
		float distance = _zombie.Position.X - THROW_DISTANCE_BASE;
		float min_distance = THROW_MIN_DISTANCE;
		if (_zombie.stage_has_roof)
		{
			distance -= 180.0f;
			min_distance = -140.0f;
		}
		if (distance < min_distance)
		{
			distance = min_distance;
		}
		else if (distance > 140.0f)
		{
			distance -= (float)GD.RandRange(0.0, 100.0);
		}
		return distance;
	}

	#endregion

	public void _finish_action()
	{
		_phase = Phase.NORMAL;
		_zombie.set_motion_hold(false);
		_zombie.play_walk(0.2f);
	}

	public void _play_sound(string path)
	{
		if (!_host_valid() || !_zombie.get_host_node().IsInsideTree())
		{
			return;
		}
		var stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			Log.Warn($"巨人僵尸：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}

	/// <summary>
	/// 砸击那一拍的固定演出（原版 `PlayFoley(FOLEY_THUMP)` + `ShakeBoard(0, 3)`）：
	/// 砸到植物 / 砸到僵尸 / 砸空都有
	/// </summary>
	public void _play_smash_feedback()
	{
		_play_sound(SOUND_SMASH);
		Node2D host = _zombie.get_host_node();
		if (_host_valid() && host.IsInsideTree()
			&& host.GetViewport().GetCamera2D() is BattleCamera camera)
		{
			camera.shake(new Vector2(0.0f, 3.0f));
		}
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
