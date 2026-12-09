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
		_zombie = host;
		_walk_left = (float)GD.RandRange(WALK_TICKS_MIN, WALK_TICKS_MAX);
	}

	public bool is_running()
	{
		return _running;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive() || _zombie.is_frozen())
		{
			return;
		}
		// 原版 `UpdateYeti()` 开头：被魅惑 / 没头 / 正在死，整段不推进（魅惑雪人不会掉头逃跑）
		if (_zombie.is_mind_controlled())
		{
			return;
		}
		if (!_running)
		{
			_walk_left -= (float)delta * TICKS_PER_SECOND;
			if (_walk_left <= 0.0f && _zombie.has_head())
			{
				_begin_run();
			}
			return;
		}
		if (_zombie.Position.X >= ESCAPE_X)
		{
			_zombie.disappear("yeti_escape");
		}
	}

	/// <summary>
	/// 掉头逃跑：镜像身体、提速、不再啃植物
	/// </summary>
	public void _begin_run()
	{
		_running = true;
		_zombie.set_eat_blocked(true);
		_zombie.set_walking_backwards(true);
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(RUN_SPEED);
			_zombie.walk.passive = false;
		}
		_zombie.play_walk(0.0f);
	}
}
