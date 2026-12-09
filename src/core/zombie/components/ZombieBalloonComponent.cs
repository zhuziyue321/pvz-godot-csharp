using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 气球僵尸：抓着气球飘过草坪，只有能打空中的伤害（仙人掌尖刺 / 三叶草 / 爆炸）能碰到它；
/// 气球本身只有 20 点「飞行血」，打爆以后落地变普通僵尸继续走。
///
/// 照原版 `Zombie::UpdateZombieFlyer()` / `LandFlyer()`：
///   · 飞行段 `mAltitude = 25`、整体画面抬 25 px，受击框 / 啃食框也一起抬（`air_rect`）；
///   · 飞行时只吃 `DAMAGES_FLYING`；炸开（`POPPING`）那 0.5 秒只吃 `DAMAGES_OFF_GROUND`；
///     落地后恢复正常地面判定；
///   · 飞行血打空 → 播 `anim_pop` + `balloon_pop`，0.68 秒里掉回地面，之后 `StartWalkAnim(0)`。
///
/// 原版飞行段不吃 / 不啃（攻击框抬到植物头上），落地后才会啃植物。
///
/// 移植自 `src/core/zombie/components/zombie_balloon_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBalloonComponent : Node
{
	/// <summary>
	/// 原版 `Zombie.cpp` 构造函数里的 `mFlyingHealth = 20`
	/// </summary>
	public const int FLYING_HEALTH = 20;

	/// <summary>
	/// 原版 `mAltitude = 25`（正数 = 离地高度，画面往上抬）
	/// </summary>
	public const float FLY_HEIGHT = 25.0f;

	/// <summary>
	/// 原版 `playAnim pop` 的时长（24 fps 的 12 帧）
	/// </summary>
	public const float POP_SECONDS = 0.5f;

	/// <summary>
	/// 原版气球掉到地面的 `aFallTime = 0.68`
	/// </summary>
	public const float FALL_SECONDS = 0.68f;

	/// <summary>
	/// 落水先往下沉 20 px（原版 `LandFlyer()` 池子分支的 `mAltitude = -20`）
	/// </summary>
	public const float POOL_SINK_DEPTH = 20.0f;

	public const float POOL_SINK_SECONDS = 0.25f;

	public const string SOUND_POP = "res://pak/sounds/balloon_pop.ogg";

	public enum Phase
	{
		AIR,
		POPPING,
		GROUND,
		SINKING,
	}

	private Zombie _zombie = null;

	/// <summary>
	/// 气球的飞行血（原版 `mFlyingHealth`）
	/// </summary>
	private int _flying_health = FLYING_HEALTH;

	/// <summary>
	/// 小小大僵尸（`SetScaleZombie`）：原版 `mFlyingHealth /= 4`，与本体血吃同一个 `s²`
	/// </summary>
	public void scale_flying_health(float factor)
	{
		_flying_health = Mathf.Max((int)Mathf.Floor((float)_flying_health * factor), 1);
	}

	private Phase _phase = Phase.AIR;

	private float _timer = 0.0f;

	/// <summary>
	/// 落水下沉：剩余秒数（原版 `mAltitude` 从 0 沉到 -20）
	/// </summary>
	private float _sink_left = 0.0f;

	/// <summary>
	/// 已经落地的高度（0 = 到地面）
	/// </summary>
	private float _height = FLY_HEIGHT;

	private bool _started = false;

	/// <summary>
	/// 我是僵尸：飞到这条 x 线自动爆（原版 `UpdateZombieFlyer()` 的 `IsIZombieLevel() &amp;&amp; mPosX &lt; 50`
	/// 分支）；NAN = 不启用
	/// </summary>
	public float izombie_pop_x = float.NaN;

	public void setup(Zombie host)
	{
		_zombie = host;
	}

	/// <summary>
	/// 进树后切飞行姿态：画面抬高、影子藏起来、播 `idle`、不许啃
	/// </summary>
	public void start()
	{
		if (_started)
		{
			return;
		}
		_started = true;
		_zombie.set_airborne(true);
		_zombie.set_visual_offset(-FLY_HEIGHT);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = false;
		}
		_zombie.set_eat_blocked(true);
		if (_zombie.eat != null)
		{
			_zombie.eat.target = null;
		}
		_zombie.play_balloon_fly();
	}

	public bool is_flying_phase()
	{
		return _phase == Phase.AIR;
	}

	public bool is_popping()
	{
		return _phase == Phase.POPPING;
	}

	/// <summary>
	/// 还没真正落到地上（爆气 / 下落中 / 落水自沉）：这一段竖直位置由本组件独占
	///
	/// 对应原版 `mZombieHeight` 的 `HEIGHT_FLYING` / `HEIGHT_LANDING`：那两段
	/// `CheckForPool()` 整段跳过，否则会在半空给一只正在下落的气球套鸭子圈、撒水花。
	/// </summary>
	public bool is_airborne_phase()
	{
		if (_phase == Phase.POPPING || _phase == Phase.SINKING)
		{
			return true;
		}
		if (_phase == Phase.GROUND)
		{
			return _timer > 0.0f;
		}
		return _phase == Phase.AIR;
	}

	/// <summary>
	/// 这一发伤害先吃气球血，返回还要落到本体上的量（原版 `TakeFlyingDamage()`）
	/// </summary>
	public int take_flying_damage(int amount)
	{
		if (_phase != Phase.AIR)
		{
			return amount;
		}
		int actual = Mathf.Min(_flying_health, amount);
		_flying_health -= actual;
		if (_flying_health <= 0)
		{
			_begin_pop();
		}
		return amount - actual;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive())
		{
			return;
		}
		float dt = (float)delta;
		switch (_phase)
		{
			case Phase.AIR:
				// 我是僵尸：气球飞到左沿固定高度就爆，落地后走进房子吃脑子
				if (!float.IsNaN(izombie_pop_x) && _zombie.Position.X <= izombie_pop_x)
				{
					_begin_pop();
				}
				break;
			case Phase.POPPING:
				_timer -= dt;
				if (_timer <= 0.0f)
				{
					_phase = Phase.GROUND;
					_timer = FALL_SECONDS;
					_zombie.set_airborne(false);
					_zombie.play_walk(0.0f);
				}
				break;
			case Phase.GROUND:
				if (_timer > 0.0f)
				{
					_timer = Mathf.Max(_timer - dt, 0.0f);
					_height = FLY_HEIGHT * (_timer / FALL_SECONDS);
					_zombie.set_visual_offset(-_height);
					if (_timer <= 0.0f)
					{
						_finish_landing();
					}
				}
				break;
			case Phase.SINKING:
				// 原版 `LandFlyer()` 的落水分支：先沉到 `mAltitude = -20`，再水花 + `DieWithLoot()`
				_sink_left = Mathf.Max(_sink_left - dt, 0.0f);
				_zombie.set_visual_offset(Mathf.Lerp(0.0f, POOL_SINK_DEPTH,
					Mathf.Clamp(1.0f - _sink_left / POOL_SINK_SECONDS, 0.0f, 1.0f)));
				if (_sink_left <= 0.0f)
				{
					_zombie.drown(POOL_SINK_DEPTH);
				}
				break;
			default:
				break;
		}
	}

	/// <summary>
	/// 气球被打爆（原版 `LandFlyer()`）：播 `anim_pop`，停住啃食
	/// </summary>
	public void _begin_pop()
	{
		if (_phase != Phase.AIR)
		{
			return;
		}
		_phase = Phase.POPPING;
		_timer = POP_SECONDS;
		_zombie.play_balloon_pop();
		_play(SOUND_POP);
	}

	/// <summary>
	/// 落点在水道上就直接淹死（原版 `LandFlyer()` 的 `IsOnPool()` 分支）：
	/// 气球是唯一会飞过泳池的种，砸下来那一格是水面就不该继续走。
	/// 原版这里先 `mAltitude = -20` 沉一格、`PoolSplash(true)`、再 `DieWithLoot()`，所以多一段 `SINKING`。
	/// </summary>
	public void _finish_landing()
	{
		_height = 0.0f;
		_zombie.set_visual_offset(0.0f);
		if (_is_over_pool())
		{
			_phase = Phase.SINKING;
			_sink_left = POOL_SINK_SECONDS;
			_zombie.set_eat_blocked(true);
			return;
		}
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = true;
		}
		_zombie.set_eat_blocked(false);
	}

	/// <summary>
	/// 落点所在格是不是水道（原版 `Board::IsPoolSquare(mX + 45, mY)`）
	/// </summary>
	public bool _is_over_pool()
	{
		Variant map = _find_map();
		if (map.VariantType == Variant.Type.Nil)
		{
			return false;
		}
		GodotObject map_obj = map.AsGodotObject();
		float cell_width = map_obj.Get("cell_width").AsSingle();
		if (cell_width <= 0.0f)
		{
			return false;
		}
		// 列号反推：`BattleMap.LAWN_XMIN = 40`、`BattleMap.COLUMNS = 9`（BattleMap 尚未移植，走动态取值）
		int col = (int)Mathf.Floor((_zombie.Position.X + 45.0f - 40.0f) / cell_width);
		if (col < 0 || col >= 9)
		{
			return false;
		}
		return map_obj.Call("is_pool_cell", col, _zombie.lane).AsBool();
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _find_map()
	{
		Node node = _zombie.GetParent();
		while (node != null)
		{
			if (node.GetType().Name == "BattleMap")
			{
				return node;
			}
			node = node.GetParent();
		}
		return default;
	}

	public void _play(string path)
	{
		if (!_zombie.IsInsideTree())
		{
			return;
		}
		var stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			Log.Warn($"气球僵尸：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}
}
