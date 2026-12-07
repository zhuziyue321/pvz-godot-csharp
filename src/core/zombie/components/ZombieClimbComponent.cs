using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 爬梯：任何地面僵尸走到「已架梯子」的格子前，不再啃植物，改从梯子上翻过去。
///
/// 原版 `Zombie::CanTargetPlant()`：该格 `GridItemHasLadder()` 时返回空，
/// `CanTargetPlant()` 的 `HEIGHT_ZOMBIE_NORMAL &amp;&amp; mUseLadderCol != col` 分支把
/// `mZombieHeight` 改成 `HEIGHT_UP_LADDER`，走 `UpdateClimbingLadder()`：
/// `mAltitude += 0.8/tick` 到 90，同时 `mPosX -= 0.5/tick`；到顶后转 `HEIGHT_FALLING` 落地。
///
/// 本组件用一条正弦高度曲线（0 → 90 → 0）+ 匀速横移复现这一段，**不改行为状态**：
/// 只把宿主 `set_motion_hold(true)` 钉住行走组件，直接写 `position.x` 与视觉高度，
/// 结束后放开，僵尸继续往前走。
///
/// 触发口：`ZombieEatComponent` 每次找到植物时先问 `Zombie.try_climb_ladder()`；
/// 梯子僵尸自己架完梯也会直接调它先翻过去。
///
/// 移植自 `src/core/zombie/components/zombie_climb_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieClimbComponent : Node
{
	/// <summary>
	/// 原版 `HEIGHT_UP_LADDER` 的高度
	/// </summary>
	public const float CLIMB_ALTITUDE = 90.0f;

	/// <summary>
	/// 横移速度（px/s）：原版 0.5 px/tick × 100 tick/s
	/// </summary>
	public const float CLIMB_SPEED = 50.0f;

	/// <summary>
	/// 最短 / 最长一次翻越时长（离得远也不至于爬太久）
	/// </summary>
	public const float MIN_SECONDS = 0.7f;

	public const float MAX_SECONDS = 2.4f;

	/// <summary>
	/// 落地后停在植物左侧多少像素（攻击框前缘再往前，保证不再判定到同一株）
	/// </summary>
	public const float LAND_MARGIN = 80.0f;

	private Zombie _zombie = null;

	private bool _active = false;

	private float _elapsed = 0.0f;

	private float _duration = 1.0f;

	private float _start_x = 0.0f;

	private float _end_x = 0.0f;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_climb_component.gd:35");
	}

	/// <summary>
	/// 这一格有梯子就开始翻（成功返回 true，调用方别再咬这株）
	/// </summary>
	public bool try_start(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_climb_component.gd:40");
	}

	/// <summary>
	/// 正在翻越（`ZombieEatComponent` 同帧连咬时用它提前收手）
	/// </summary>
	public bool is_active()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_climb_component.gd:64");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_climb_component.gd:68");
	}

	public void _finish()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_climb_component.gd:85");
	}

	/// <summary>
	/// 翻越途中死了 / 被推车收走：把视觉高度和行走锁还原，别留个悬空的尸体
	/// </summary>
	public void _abort()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_climb_component.gd:95");
	}
}
