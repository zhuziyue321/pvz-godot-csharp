using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 雪人僵尸：4-10 的稀有客串。先在草坪上正常走 15~20 秒，然后掉头就往屏幕右边跑，
/// 跑出右沿直接消失（原版 `CheckForBoardEdge()` 的 `IsWalkingBackwards() &amp;&amp; mPosX &gt; 850`）。
///
/// 照原版 `Zombie::UpdateYeti()` / 构造函数：
///   · `mPhaseCounter = RandRangeInt(1500, 2000)`（tick），走着走着到 0 就 `mHasObject = false`；
///   · 掉头后 `PickRandomSpeed()` 走进 `PHASE_YETI_RUNNING` 分支，`mVelX = 0.8`（走路时 0.4）；
///   · 掉头期间不再啃植物。
///
/// 被打死掉 4 颗钻石不在这里：走 `BattleScreen._drop_zombie_coin()` 的雪人分支。
///
/// 移植自 `src/core/zombie/components/zombie_yeti_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieYetiComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `mPhaseCounter = RandRangeInt(1500, 2000)`
	/// </summary>
	public const int WALK_TICKS_MIN = 1500;

	public const int WALK_TICKS_MAX = 2000;

	/// <summary>
	/// 原版 `PHASE_YETI_RUNNING` 的 `mVelX = 0.8`
	/// </summary>
	public const float RUN_SPEED = 0.8f;

	/// <summary>
	/// 原版 `CheckForBoardEdge()`：倒着走（朝右）到 850 就消失
	/// </summary>
	public const float ESCAPE_X = 850.0f;

	private Zombie _zombie = null;

	private float _walk_left = 0.0f;

	private bool _running = false;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_yeti_component.gd:28");
	}

	public bool is_running()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_yeti_component.gd:33");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_yeti_component.gd:37");
	}

	/// <summary>
	/// 掉头逃跑：镜像身体、提速、不再啃植物
	/// </summary>
	public void _begin_run()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_yeti_component.gd:50");
	}
}
