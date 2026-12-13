using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸啃食组件：照原版 `Zombie::CheckIfPreyCaught()` / `EatPlant()` 每 4 tick 找一次
/// 同行植物，命中就咬 `DAMAGE_PER_EAT` 点（4 点 / 4 tick = 100 点/秒，300 血植物 3 秒吃完），
/// 并让宿主切到啃食动画（此时行走组件自动停住，见 `Zombie.can_walk()`）。
///
/// 目标从哪来：僵尸与植物都挂在战场层（`BattleMap.get_lawn()`）下，这里只在**自己的父节点**
/// 里找同行植物，不扫全场景、也不认识 `BattleManager`（业务层不反向依赖战斗管理器）。
/// 将来出怪 / 种植换了挂载结构，只需改 `_find_prey()` 一处。
///
/// 原版判定：僵尸攻击矩形（普通系在数据表里是 `Rect(20, 0, 50, 115)`，见
/// `ZombieData` / 原版 `LoadPlainZombieReanim()`）与植物矩形（原版 `GetPlantRect()` =
/// `Rect(mX+10, mY, 60, 80)`，格子左上为原点）**横向**重叠 ≥ 20 即咬；
/// 重叠只看 X（原版 `GetRectOverlap()` 不看 Y），所以这里比的是横轴交集。
///
/// 冰冻已接：`Zombie.get_chill_speed_factor()` 把两口间隔拉长一倍。
/// 咬合演出（音效 / 坚果碎屑 / 被啃闪白）照原版跟着**啃食动画**走，见 `ZombieChewEffect`。
/// 魅惑僵尸啃同类已接（`_find_zombie_prey()`）。
///
/// P0-2：宿主按能力接口持有（位姿 / 动画 / 僵尸战斗态），`setup()` 之外不再出现 `Zombie` 类型；
/// 同类目标也按 `IZombieBattle` 认，不比具体类型。
///
/// 移植自 `src/core/zombie/components/zombie_eat_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieEatComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率（100 tick/s）
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `TICKS_BETWEEN_EATS`：每 4 tick 咬一口
	/// </summary>
	public const int TICKS_BETWEEN_EATS = 4;

	/// <summary>
	/// 原版 `DAMAGE_PER_EAT`（数值恰好等于 `TICKS_BETWEEN_EATS`）
	/// </summary>
	public const int DAMAGE_PER_EAT = TICKS_BETWEEN_EATS;

	/// <summary>
	/// 两口之间的秒数
	/// </summary>
	public const float EAT_INTERVAL = (((float)TICKS_BETWEEN_EATS) / TICKS_PER_SECOND);

	/// <summary>
	/// 原版初始化器的 `mZombieAttackRect`（相对僵尸原点）；
	/// 普通系僵尸在 `LoadPlainZombieReanim()` 里改成 `(20,0,50,115)`，走数据表 `attack_rect`
	/// </summary>
	public static readonly Rect2 ATTACK_RECT = new Rect2(50.0f, 0.0f, 20.0f, 115.0f);

	/// <summary>
	/// 原版 `GetRectOverlap(...) &gt;= 20` 才算咬到
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 一帧最多补结算几口：卡顿（delta 变大）时不至于一口气咬穿整株
	/// </summary>
	public const int MAX_BITES_PER_FRAME = 4;

	/// <summary>
	/// 原版 `Zombie::Animate()` 的咬合时间点：啃食动画（`Zombie_eat`）一圈里
	/// `ShouldTriggerTimedEvent(0.14f / 0.68f)` 各触发一次 `AnimateChewSound()` + `AnimateChewEffect()`。
	/// 伤害仍每 4 tick 结一次 —— 音效 / 碎屑跟动画相位走，别挂到 `_bite()` 上。
	///
	/// 这是**普通僵尸**的两个点；撑杆跳的手臂长、动作慢，原版给它的是 0.38 / 0.80，
	/// 走数据表 `chew_phases`（见 `Zombie.get_chew_phases()`）。
	/// </summary>
	public static readonly Godot.Collections.Array<float> CHEW_EVENT_PHASES = new Godot.Collections.Array<float> { 0.14f, 0.68f };

	/// <summary>
	/// 相位一次跨过半圈 = 重播 / 卡顿，这一圈不补音（免得连响好几声）
	/// </summary>
	public const float CHEW_PHASE_MAX_STEP = 0.5f;

	/// <summary>
	/// 当前正在啃的植物（可能已被吃掉，下一次判定会刷掉）
	/// </summary>
	public Plant target = null;

	/// <summary>
	/// 被策反后正在啃的同类
	/// </summary>
	private IZombieBattle _mind_target = null;

	private IEntityPose _pose = null;

	private IEntityAnim _anim = null;

	private IZombieBattle _battle = null;

	/// <summary>
	/// 距离下一次判定还差多少秒
	/// </summary>
	private float _countdown = 0.0f;

	/// <summary>
	/// 上一帧在啃食动画里的归一化进度（&lt; 0 = 还没接到这一圈）
	/// </summary>
	private float _last_chew_phase = -1.0f;

	/// <summary>
	/// 绑定宿主。首帧就会判定一次（原版 `mZombieAge % 4 == 0` 在 age 0 即成立）
	/// </summary>
	public void setup(Zombie host)
	{
		_pose = host;
		_anim = host;
		_battle = host;
		// 预存一个间隔：第一帧就落到一次判定，对齐原版「age 0 先咬一口」
		_countdown = EAT_INTERVAL;
	}

	/// <summary>
	/// 冰封时完全不动（`get_chill_speed_factor()` 为 0）；被策反后改啃僵尸
	/// </summary>
	public override void _Process(double delta)
	{
		if (_battle == null || !_battle.is_alive())
		{
			return;
		}
		if (_battle.is_frozen())
		{
			return;
		}
		// 刚从墓碑里往上爬：这一整段不找目标、不咬（原版 `ZombieNotWalking()` 的 RISING 分支）
		if (_battle.is_rising())
		{
			_reset_chew_phase();
			return;
		}
		if (_battle.is_mind_controlled())
		{
			_process_mind_control((float)delta);
			return;
		}
		// 原版 `CheckIfPreyCaught()` 的 `!mHasHead` 分支：掉头后不再找目标 / 咬植物。
		// 原版这时 `mIsEating` 不会复位（会卡在啃食动画直到残血流失死亡），本作让它回走路，
		// 差异记在 `docs/模块/僵尸.md` §6。
		if (!_battle.has_head())
		{
			_battle.stop_eating();
			_reset_chew_phase();
			return;
		}
		// 定格（读报看傻 / 舞王指天 / 伴舞升起）：这一拍不找目标也不咬
		if (!_battle.can_eat())
		{
			_reset_chew_phase();
			return;
		}
		// 撑杆跳起跳前不啃植物：那一整段由 `ZombieVaultComponent` 接管
		if (_battle.get_def() != null && _battle.get_def().is_pole_vaulter()
			&& !_battle.has_vaulted())
		{
			_reset_chew_phase();
			return;
		}
		// 冰冻：两口之间拉长一倍（原版 `mChilledCounter` 让啃食节拍变慢）
		float interval = EAT_INTERVAL / _battle.get_chill_speed_factor();
		_countdown += (float)delta;
		int bites = 0;
		while (_countdown >= interval && bites < MAX_BITES_PER_FRAME)
		{
			_countdown -= interval;
			bites += 1;
			// 这一口改成了爬梯：同帧剩下的补结算全部作废，不能再咬
			if (_bite())
			{
				break;
			}
		}
		// 咬合演出跟动画相位走（伤害与音效是两套时钟，见 `ZombieChewEffect`）
		_advance_chew_events();
	}

	#region 内部

	/// <summary>
	/// 咬一口：找目标 → 有就切啃食动画并结算伤害，没有就恢复走路
	///
	/// 返回 true = 这一口没咬，改成了爬梯（调用方要停止本帧后续补咬）
	/// </summary>
	public bool _bite()
	{
		if (_battle.is_climbing())
		{
			return true;
		}
		// 我是僵尸：攻击框压到脑子上就改啃脑子（原版 `CheckIfPreyCaught()` 的
		// `IZombieGetBrainTarget()` 分支），没压到才继续找植物
		if (_battle.is_izombie_mode && _battle.is_brain_in_attack_range())
		{
			return _bite_brain();
		}
		// 原版 `CheckIfPreyCaught()` 先 `FindZombieTarget()`：互啃是**双向**的 ——
		// 普通僵尸迎面撞上被策反的同类也会停下来咬（`mMindControlled` 不同的才算敌人）
		IZombieBattle zombie_prey = _find_zombie_prey();
		if (zombie_prey != null)
		{
			_bite_zombie(zombie_prey);
			return false;
		}
		target = _find_prey();
		if (target == null)
		{
			_battle.stop_eating();
			return false;
		}
		// 这一格架了梯子：不啃，改从梯子上翻过去（原版 `CanTargetPlant()` 的 `HEIGHT_UP_LADDER`）
		if (_battle.try_climb_ladder(target))
		{
			target = null;
			return true;
		}
		// 原版 `EatPlant()`：醒着的冰川菇咬到就当场 `DoSpecial()` 冻全场（这一口不扣血）
		if (target.try_do_special_on_bite())
		{
			_battle.start_eating();
			return false;
		}
		// 原版 `EatPlant()` 的白名单：醒着的樱桃 / 辣椒、已起身的土豆雷、起跳中的窝瓜、
		// 醒着的迷糊菇都咬不动，这一口直接 return（不扣血），植物自己的引信 / 起跳 / 策反照走
		if (!_battle.accepts_plant_bite(target))
		{
			_battle.start_eating();
			return false;
		}
		_battle.start_eating();
		// 原版 `EatPlant()`：0.1% 过敏僵尸咬坚果第一口当场倒地（坚果这一口照常结算）
		if (_battle.allergic_to_nuts && target.is_nut_family())
		{
			_battle.die_of_nut_allergy();
		}
		// 对战平衡（模式方开 `defender_bite_bonus`）：啃防守卡（坚果 / 高坚果 / 南瓜）一口顶两口，
		// 但 5 秒内挨过射击就不算（原版 `EatPlant()` 的 `absorbedEating()`，`mJustGotShotCounter >= -500` 直接返回）
		// 每口伤害走数据表 `bite_damage`（鸽子 `ZOMBIE_PIGEON` 是 0.5 倍 = 2），没写就是 4
		int bite = _bite_damage();
		if (_battle.gets_defender_bite_bonus() && target.is_defender()
				&& _battle.get_seconds_since_damage() >= IZombieBattle.DEFENDER_BITE_BONUS_SHOT_SECONDS)
		{
			bite += _bite_damage();
		}
		target.take_damage(DamageKeys.create(bite, _battle.get_host_node(), 0, DamageKeys.TYPE_EAT));
		// 大蒜不在这里进恶心：原版是在 `AnimateChewSound()`（啃食动画的咬合拍）才判 `SEED_GARLIC`，
		// 所以第一口照常结算，见 `_advance_chew_events()`；从恶心开始到 270 tick 都不再扣血
		// （原版 `EatPlant()` 开头的 `if (mYuckyFace) return;`，由 `Zombie.can_eat()` 挡）。
		if (!target.is_alive())
		{
			// 这一口咬死了：原版 `EatPlant()` 会 `PlaySample(SOUND_GULP)`，之后再切回走路
			ZombieChewEffect.gulp();
			target = null;
			return false;
		}
		// 原版 `EatPlant()` 每口都把 `mRecentlyEatenCountdown` 顶回 50，但真正拿它压动画的只有
		// `Plant::AnimateNuts()`：**坚果一族**被啃期间全程定帧（不能只在咬合音效那两拍续，
		// 中间会漏出晃动），其余植物照常播待机。是否定帧由 `Plant.freezes_anim_when_eaten()` 判。
		// 白闪仍归 `ZombieChewEffect`。
		target.keep_eaten_freeze();
		return false;
	}

	/// <summary>
	/// 这一口咬多少：数据表 `bite_damage`，没写走普通僵尸的 4
	/// （原版 `Zombie::GetBiteDamage()`；目前只有鸽子是 0.5 倍 = 2）
	/// </summary>
	private int _bite_damage()
	{
		if (_battle != null && _battle.get_def() != null && _battle.get_def().bite_damage > 0)
		{
			return _battle.get_def().bite_damage;
		}
		return DAMAGE_PER_EAT;
	}

	/// <summary>
	/// 啃脑子的那一口：切啃食动画、扣 4 点；吃完播 gulp、断开目标
	///
	/// 返回 false = 正常结算（和啃植物同一个含义：调用方可以继续补咬）。
	/// </summary>
	public bool _bite_brain()
	{
		IzombieBrain brain = _battle.get_brain_target();
		if (brain == null)
		{
			_battle.stop_eating();
			return false;
		}
		_battle.start_eating();
		// `take_bite()` 返回 true = 这一口把脑子吃完了
		if (brain.take_bite(DAMAGE_PER_EAT))
		{
			ZombieChewEffect.gulp();
			_battle.clear_brain_target();
			_battle.stop_eating();
		}
		return false;
	}

	/// <summary>
	/// 啃食动画里的两个咬合点：跨过 0.14 / 0.68 就响一声（原版 `ShouldTriggerTimedEvent`）
	///
	/// 相位取「当前啃食动画的播放位置 / 动画长度」：冰冻改的是播放倍率，行进速度变了、
	/// 时间点不变，所以这里不用再乘冰冻系数。
	/// </summary>
	public void _advance_chew_events()
	{
		if (!_battle.is_eating())
		{
			_reset_chew_phase();
			return;
		}
		// 行为上已经在啃、画面还在过渡（潜水僵尸 `uptoeat` 上浮）：这一段不响咬合音
		AnimationStateMachine state_machine = _anim.get_anim_state();
		if (state_machine != null && !state_machine.is_in_state(IZombieBattle.ANIM_EAT))
		{
			_reset_chew_phase();
			return;
		}
		ReanimAnimator animator = _anim.get_animator();
		if (animator == null)
		{
			return;
		}
		StringName anim_name = animator.get_current_animation();
		if (anim_name == "")
		{
			return;
		}
		float length = animator.get_animation_length(anim_name);
		float playback = animator.get_playback_position(anim_name);
		if (length <= 0.0f || playback < 0.0f)
		{
			return;
		}
		float phase = Mathf.PosMod(playback, length) / length;
		float previous = _last_chew_phase;
		_last_chew_phase = phase;
		if (previous < 0.0f)
		{
			return;
		}
		float advance = phase - previous;
		if (advance < 0.0f)
		{
			advance += 1.0f;
		}
		if (advance <= 0.0f || advance > CHEW_PHASE_MAX_STEP)
		{
			return;
		}
		// 同一型僵尸两个咬合相位相等时（读报 / 铁梯 / 小丑都是 0.42 / 0.42 这种），
		// 原版 `A || B` 只响一声；不滤重会在同一帧连播两次
		float last_threshold = -1.0f;
		foreach (float threshold in _battle.get_chew_phases())
		{
			if (Mathf.IsEqualApprox(threshold, last_threshold))
			{
				continue;
			}
			last_threshold = threshold;
			float distance = threshold - previous;
			if (distance < 0.0f)
			{
				distance += 1.0f;
			}
			if (distance < advance)
			{
				// 原版 `AnimateChewSound()` 在咬合音这一拍才判迷糊菇：
				// 现场重找一次目标（前摇里被铲掉就不生效），醒着就策反、植物直接 Die()。
				// 不是「咬下去」那一个 4 tick，整口咬合音都还没响。
				if (_battle.is_mind_controlled())
				{
					_battle.play_chew_effect(null);
					continue;
				}
				Plant prey = _find_prey();
				if (prey != null && _battle.try_hypnotize_plant(prey))
				{
					target = null;
					return;
				}
				// 原版 `AnimateChewSound()` 的 `SEED_GARLIC` 分支：咬合这一拍发现嘴下是大蒜就
				// 进恶心（`mYuckyFace = true`），这一拍照常响 `FOLEY_CHOMP` + 闪白，
				// 之后由 `Zombie._advance_yuck()` 接管 70 / 170 / 270 tick 三拍
				if (prey != null && prey.is_garlic())
				{
					_battle.play_chew_effect(prey);
					target = null;
					_battle.start_garlic_yuck();
					return;
				}
				_battle.play_chew_effect(prey);
			}
		}
	}

	/// <summary>
	/// 换动作 / 停啃：下一圈从头记相位
	/// </summary>
	public void _reset_chew_phase()
	{
		_last_chew_phase = -1.0f;
	}

	/// <summary>
	/// 找同行、与攻击框重叠 ≥ 20 的植物（原版 `FindPlantTarget(ATTACKTYPE_CHEW)`）
	///
	/// 叠种（莲叶 / 咖啡豆）时先咬最上面那株（`stack_level` 最大）。
	/// </summary>
	public Plant _find_prey()
	{
		Node parent = _pose.get_host_node().GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 zombie_rect = _battle.get_attack_rect();
		var attack = new Rect2(_pose.Position + zombie_rect.Position, zombie_rect.Size);
		Plant best = null;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive())
			{
				continue;
			}
			// 地刺 / 缠绕水草不在原版 `FindPlantTarget()` 的目标里（僵尸直接踩过去 / 踩进来）
			if (!plant.can_be_eaten())
			{
				continue;
			}
			if (plant.lane != _pose.get_lane())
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

	/// <summary>
	/// 被策反后啃僵尸（原版 `Zombie::EatZombie()`）：每 4 tick 一口、每口 4 点
	/// </summary>
	public void _process_mind_control(float delta)
	{
		float interval = EAT_INTERVAL;
		_countdown += delta;
		int bites = 0;
		while (_countdown >= interval && bites < MAX_BITES_PER_FRAME)
		{
			_countdown -= interval;
			bites += 1;
			_bite_zombie();
		}
		_advance_chew_events();
	}

	/// <summary>
	/// 咬一口同类：有目标就切啃食动画，没目标回走路
	///
	/// [param prey] 不传就现场找（策反僵尸那条每 4 tick 的固定节拍）；
	/// 普通僵尸咬被策反的同类时由 `_bite()` 把刚找到的目标直接递进来。
	/// </summary>
	public void _bite_zombie(IZombieBattle prey = null)
	{
		prey ??= _find_zombie_prey();
		if (prey == null)
		{
			_battle.stop_eating();
			_mind_target = null;
			return;
		}
		_battle.start_eating();
		_mind_target = prey;
		// 原版 `EatZombie()` 的 9U：`DAMAGE_HITS_SHIELD_AND_BODY | DAMAGE_DOESNT_CAUSE_FLASH`
		// —— 一口同时啃盾和本体（铁网门 / 铁桶原版就是这么被咬穿的），且不闪白
		prey.take_damage(DamageKeys.create(DAMAGE_PER_EAT, _battle.get_host_node(),
			(int)Entity.DamageFlag.HITS_SHIELD_AND_BODY | (int)Entity.DamageFlag.NO_FLASH,
			DamageKeys.TYPE_EAT));
		if (!prey.is_alive())
		{
			ZombieChewEffect.gulp();
			_mind_target = null;
		}
	}

	/// <summary>
	/// 攻击框里最近的敌对僵尸（原版 `Zombie::FindZombieTarget()`）
	///
	/// 敌人 = `mMindControlled` 不同的那只：策反僵尸咬普通僵尸，普通僵尸也咬策反僵尸。
	/// 按原版逐条排除：不同行、飞行中的气球、钻地 / 出土中的矿工、空中的蹦极、
	/// 没低头（不可打）的僵王；重叠 ≥ 20 才算够到，但**对方正在啃食时重叠 &gt; 0 也算**。
	/// </summary>
	public IZombieBattle _find_zombie_prey()
	{
		Node parent = _pose.get_host_node().GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 zombie_rect = _battle.get_attack_rect();
		var attack = new Rect2(_pose.Position + zombie_rect.Position, zombie_rect.Size);
		bool self_mind_controlled = _battle.is_mind_controlled();
		IZombieBattle best = null;
		float best_distance = float.PositiveInfinity;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not IZombieBattle other || ReferenceEquals(other, _battle) || !other.is_alive())
			{
				continue;
			}
			if (other.is_mind_controlled() == self_mind_controlled || other.get_lane() != _pose.get_lane())
			{
				continue;
			}
			if (other.is_flying())
			{
				continue;
			}
			if (other.is_underground())
			{
				continue;
			}
			if (other.is_bungee_airborne())
			{
				continue;
			}
			if (other.is_boss() && !other.is_boss_vulnerable())
			{
				continue;
			}
			float overlap = _rect_overlap(attack, other.get_zombie_rect());
			if (overlap < MIN_OVERLAP && !(overlap > 0.0f && other.is_eating()))
			{
				continue;
			}
			float distance = Mathf.Abs(other.Position.X - _pose.Position.X);
			if (distance < best_distance)
			{
				best_distance = distance;
				best = other;
			}
		}
		return best;
	}

	/// <summary>
	/// 忘掉当前目标（被策反时清一次）
	/// </summary>
	public void forget_target()
	{
		target = null;
		_mind_target = null;
		_reset_chew_phase();
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴的交集（可为负，Y 不参与）
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
			- Mathf.Max(a.Position.X, b.Position.X);
	}

	#endregion
}
