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

	private IZombieClimbHost _zombie = null;

	private bool _active = false;

	private float _elapsed = 0.0f;

	private float _duration = 1.0f;

	private float _start_x = 0.0f;

	private float _end_x = 0.0f;

	public void setup(IZombieClimbHost host)
	{
		_zombie = host;
	}

	/// <summary>
	/// 这一格有梯子就开始翻（成功返回 true，调用方别再咬这株）
	/// </summary>
	public bool try_start(Plant plant)
	{
		if (_active || _zombie == null || plant == null)
		{
			return false;
		}
		if (!_zombie.is_alive() || _zombie.is_dying())
		{
			return false;
		}
		if (!_zombie.has_ladder_at(plant))
		{
			return false;
		}
		Rect2 plant_rect = plant.get_collision_rect();
		_start_x = _zombie.Position.X;
		_end_x = plant_rect.Position.X - LAND_MARGIN;
		if (_end_x >= _start_x - 10.0f)
		{
			return false;
		}
		_duration = Mathf.Clamp((_start_x - _end_x) / CLIMB_SPEED, MIN_SECONDS, MAX_SECONDS);
		_elapsed = 0.0f;
		_active = true;
		_zombie.stop_eating();
		_zombie.set_eat_blocked(true);
		_zombie.set_motion_hold(true);
		_zombie.play_walk(0.0f);
		return true;
	}

	/// <summary>
	/// 正在翻越（`ZombieEatComponent` 同帧连咬时用它提前收手）
	/// </summary>
	public bool is_active()
	{
		return _active;
	}

	public override void _Process(double delta)
	{
		if (!_active)
		{
			return;
		}
		if (_zombie == null || !_zombie.is_alive())
		{
			_abort();
			return;
		}
		if (_zombie.is_frozen())
		{
			return;
		}
		_elapsed += (float)delta;
		float t = Mathf.Clamp(_elapsed / _duration, 0.0f, 1.0f);
		_zombie.Position = new Vector2(Mathf.Lerp(_start_x, _end_x, t), _zombie.Position.Y);
		// 0 → 90 → 0：上梯、翻顶、落地
		_zombie.set_visual_offset(-CLIMB_ALTITUDE * Mathf.Sin(Mathf.Pi * t));
		if (t >= 1.0f)
		{
			_finish();
		}
	}

	public void _finish()
	{
		_zombie.Position = new Vector2(_end_x, _zombie.Position.Y);
		_zombie.set_visual_offset(0.0f);
		_zombie.set_motion_hold(false);
		_zombie.set_eat_blocked(false);
		_zombie.play_walk(0.0f);
		_active = false;
	}

	/// <summary>
	/// 翻越途中死了 / 被推车收走：把视觉高度和行走锁还原，别留个悬空的尸体
	/// </summary>
	public void _abort()
	{
		if (_zombie != null)
		{
			_zombie.set_visual_offset(0.0f);
			_zombie.set_motion_hold(false);
			_zombie.set_eat_blocked(false);
		}
		_active = false;
	}
}
