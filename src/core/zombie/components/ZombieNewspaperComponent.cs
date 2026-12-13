using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 读报僵尸的报纸：照原版 `Zombie::TakeDamage()` 的 `SHIELDTYPE_NEWSPAPER` 分支
/// 与 `UpdateZombieNewspaper()`。
///
/// 报纸 150 点（数据表 `shield` / `shield_health`）在 `Zombie._take_shield_damage()` 里扣，
/// 破了以后这里只负责演出与换挡：
///
///   1. 停啃、播 `anim_gasp`（`REANIM_PLAY_ONCE_AND_HOLD`, 8 fps）并停住 —— 原版
///      `PHASE_NEWSPAPER_MADDENING`；同时播 `newspaper_rip.ogg`；
///   2. `gasp` 播完（原版 `mLoopCount &gt; 0`）→ `PHASE_NEWSPAPER_MAD`：换 `walk_nopaper` /
///      `eat_nopaper`、头部覆盖成疯脸、速度重抽 0.89~0.91；
///   3. 场上僵尸 ≤ 10 且有头才播 `newspaper_rarrgh`（原版 `CountZombiesOnScreen() &lt;= 10`）。
///
/// 破纸那一下 `Zombie._drop_shield()` 会把 `Zombie_paper_hands` / `Zombie_paper_hands2` 一起藏掉，
/// 本组件在看傻开始前把两条手放回来（原版 `DetachShield()` 只把 `Zombie_paper_hands` 从
/// OVER_SHIELD 放回 NORMAL），否则暴走期整只手都不见了。
///
/// 掉报纸的粒子在 `Zombie._drop_shield()` 里喷（按破盾前的破损档取 paper1/2/3），
/// 这里不重复。
///
/// 移植自 `src/core/zombie/components/zombie_newspaper_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieNewspaperComponent : Node
{
	/// <summary>
	/// 原版 `FOLEY_NEWSPAPER_RIP`（破纸）与 `FOLEY_NEWSPAPER_RARRGH`（暴走吼）
	/// </summary>
	public const string RIP_FOLEY = "res://pak/sounds/newspaper_rip.ogg";

	public static readonly Godot.Collections.Array<string> RARRGH_FOLEY = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/newspaper_rarrgh.ogg",
		"res://pak/sounds/newspaper_rarrgh2.ogg",
		"res://pak/sounds/newspaper_rarrgh2.ogg",
	};

	/// <summary>
	/// 原版 `PHASE_NEWSPAPER_MAD` 的 `PickRandomSpeed()`：0.89~0.91（普通僵尸的 3 倍）
	/// </summary>
	public const float MAD_SPEED_MIN = 0.89f;

	public const float MAD_SPEED_MAX = 0.91f;

	/// <summary>
	/// 原版只有场上僵尸不超过这个数才播 rarrgh，免得一群读报同时吼
	/// </summary>
	public const int RARRGH_MAX_ZOMBIES = 10;

	private IZombieNewspaperHost _zombie = null;

	/// <summary>
	/// 正在等 `gasp` 播完（防止别的 `state_finished` 误触发）
	/// </summary>
	private bool _waiting_gasp = false;

	public void setup(IZombieNewspaperHost host)
	{
		_zombie = host;
		_zombie.connect_shield_depleted(Callable.From<StringName, int>(_on_shield_depleted));
		if (_zombie.get_anim_state() != null)
		{
			_zombie.get_anim_state().state_finished += _on_state_finished;
		}
	}

	public void _on_shield_depleted(StringName kind, int _damage_index)
	{
		if (kind != "newspaper" || _zombie == null)
		{
			return;
		}
		if (!_zombie.is_alive() || _zombie.is_mowered())
		{
			return;
		}
		if (!_zombie.has_head())
		{
			// 原版没头就不进 MADDENING：报纸照掉，人还是慢悠悠地走
			return;
		}
		// `Zombie._drop_shield()` 按 `NEWSPAPER_HIDDEN` 把报纸连同两条「拿报纸的手」一起摁进隐藏遮罩。
		// 原版 `DetachShield()` 只把 `Zombie_paper_hands` 从 OVER_SHIELD 放回 NORMAL —— 两条手后面全靠
		// `gasp` / `walk_nopaper` / `eat_nopaper` 的 `visible` 轨自己亮（`hands` 换成空手贴图 hands3，
		// `hands2` 是空手那只拳头）。一直摁着就是「报纸破了，手也没了」，见 `docs/模块/僵尸.md` §4。
		// 没头的分支不走这里：它还留在带报纸的 walk / eat 上（原版也没换动作），放开只会多出两只握空的手。
		if (_zombie.get_animator() is ZombieAnimator zombie_animator)
		{
			zombie_animator.remove_hidden_prefix("Zombie_paper_hands");
			zombie_animator.remove_hidden_prefix("Zombie_paper_hands2");
		}
		_zombie.stop_eating();
		// 原版 `TakeDamage()` 的 `SHIELDTYPE_NEWSPAPER` 分支：破纸时连 `mYuckyFace` 一起清掉
		// （`ShowYuckyFace(false)` + 计数器归零），否则大蒜那三拍会把后面的 `gasp` 顶掉
		_zombie.clear_yuck();
		_waiting_gasp = true;
		if (_zombie.play_gasp())
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(RIP_FOLEY));
		}
		else
		{
			// 动画缺失时别卡在 STUN
			_become_mad();
		}
	}

	public void _on_state_finished(StringName finished_state)
	{
		if (!_waiting_gasp || finished_state != Zombie.ANIM_GASP)
		{
			return;
		}
		_waiting_gasp = false;
		if (_zombie == null || !_zombie.is_alive())
		{
			return;
		}
		_become_mad();
	}

	/// <summary>
	/// 原版 `PHASE_NEWSPAPER_MAD`：换动作、疯脸、0.89~0.91，场上人不多时吼一声
	/// </summary>
	public void _become_mad()
	{
		_zombie.set_walk_speed((float)GD.RandRange(MAD_SPEED_MIN, MAD_SPEED_MAX));
		_zombie.set_motion_hold(false);
		_zombie.set_newspaper_mad();
		_zombie.play_walk(IZombieBattle.WALK_BLEND_SECONDS);
		if (_zombie.has_head() && _count_zombies_on_screen() <= RARRGH_MAX_ZOMBIES)
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(RARRGH_FOLEY[(int)(GD.Randi() % (uint)RARRGH_FOLEY.Count)]));
		}
	}

	public int _count_zombies_on_screen()
	{
		Node parent = _zombie.get_host_node().GetParent();
		if (parent == null)
		{
			return 0;
		}
		int count = 0;
		foreach (Node child in parent.GetChildren())
		{
			if (child is Zombie zombie && zombie.is_alive())
			{
				count += 1;
			}
		}
		return count;
	}
}
