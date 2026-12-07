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

	public const string RARRGH_FOLEY = "res://pak/sounds/newspaper_rarrgh.ogg";

	/// <summary>
	/// 原版 `PHASE_NEWSPAPER_MAD` 的 `PickRandomSpeed()`：0.89~0.91（普通僵尸的 3 倍）
	/// </summary>
	public const float MAD_SPEED_MIN = 0.89f;

	public const float MAD_SPEED_MAX = 0.91f;

	/// <summary>
	/// 原版只有场上僵尸不超过这个数才播 rarrgh，免得一群读报同时吼
	/// </summary>
	public const int RARRGH_MAX_ZOMBIES = 10;

	private Zombie _zombie = null;

	/// <summary>
	/// 正在等 `gasp` 播完（防止别的 `state_finished` 误触发）
	/// </summary>
	private bool _waiting_gasp = false;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_newspaper_component.gd:32");
	}

	public void _on_shield_depleted(StringName kind, int _damage_index)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_newspaper_component.gd:39");
	}

	public void _on_state_finished(StringName finished_state)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_newspaper_component.gd:56");
	}

	/// <summary>
	/// 原版 `PHASE_NEWSPAPER_MAD`：换动作、疯脸、0.89~0.91，场上人不多时吼一声
	/// </summary>
	public void _become_mad()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_newspaper_component.gd:66");
	}

	public int _count_zombies_on_screen()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_newspaper_component.gd:76");
	}
}
