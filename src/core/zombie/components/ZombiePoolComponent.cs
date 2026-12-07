using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸的泳池进出 / 沉浮：照原版 `Zombie::CheckForPool()` / `UpdateZombiePool()` /
/// `UpdateZombieSnorkel()` 的完整口径。
///
/// 只做「什么时候算在水里、水里多深」，画面挂件与动画切换归宿主：
///   · `Zombie.enter_pool()` / `exit_pool()` 挂鸭子圈 + 水面波纹、藏／放影子、切泳姿；
///   · 水花声在宿主（`Zombie._play_pool_splash()`），水环 / 粒子在 `ZombiePoolSplash`；
///   · 潜水的泳姿 / 跳水 / 上浮动画仍由 `Zombie` 的动画状态机播，这里只报相位。
///
/// 判定口径（原版逐字）：
///   · 普通系：`x + 75` 与 `x + 45` 两个采样点都落在水格、且 `x &lt; 680` 才算进水；
///     出水反过来（走出水格）→ 原版 `HEIGHT_OUT_OF_POOL` 每 tick +1 抬回 0。
///   · 潜水僵尸不参与 `CheckForPool()`：从 `x &gt; 700` 走到 `x &lt;= 720` 跳进水里，
///     之后一直在水里；`x &lt;= 25` 从水里爬出来（`mAltitude = -90`、`mPosX -= 15`）。
///
/// 沉浮（原版 `mAltitude`，本作 `Zombie.set_visual_offset()` 取反写 `mBodyY`）：
///   普通进水 0 → -40（每 tick 1px）；出水 -40 → 0；潜水泳姿 +10、出水 -90 → 0（每 tick 2px）。
///
/// 只有数据表里「能进泳池」的类型（`ZombieWaves.can_enter_pool()`）参与；
/// 前院 / 屋顶关整段不做（地图不是泳池场就退场）。
///
/// 移植自 `src/core/zombie/components/zombie_pool_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombiePoolComponent : Node
{
	/// <summary>
	/// 原版 `CheckForPool()` 的右边界：`mX &lt; 680`
	/// </summary>
	public const float POOL_ENTER_X = 680.0f;

	/// <summary>
	/// 原版两个采样点：`mX + 75` / `mX + 45`
	/// </summary>
	public const float SAMPLE_AHEAD_X = 75.0f;

	public const float SAMPLE_NEAR_X = 45.0f;

	/// <summary>
	/// 潜水僵尸的入水窗口（原版 `mX &gt; 700 &amp;&amp; mX &lt;= 720`）
	/// </summary>
	public const float SNORKEL_ENTER_MIN_X = 700.0f;

	public const float SNORKEL_ENTER_X = 720.0f;

	/// <summary>
	/// 潜水僵尸出水（原版 `mX &lt;= 25` 往左；被策反回头是 `mX &gt; 640` 往右）
	/// </summary>
	public const float SNORKEL_EXIT_X = 25.0f;

	public const float SNORKEL_BACKWARD_EXIT_X = 640.0f;

	public const float SNORKEL_OUT_SHIFT = 15.0f;

	/// <summary>
	/// 潜水僵尸进水后固定走速（原版 `mVelX = 0.2`）
	/// </summary>
	public const float SNORKEL_SWIM_SPEED = 0.2f;

	/// <summary>
	/// 沉浮速度：原版每 tick 1px / 2px（100 tick/s）
	/// </summary>
	public const float SINK_DEPTH = 40.0f;

	public const float SINK_SPEED = 100.0f;

	public const float SNORKEL_JUMP_DEPTH = 10.0f;

	public const float SNORKEL_OUT_DEPTH = 90.0f;

	public const float SNORKEL_OUT_SPEED = 200.0f;

	/// <summary>
	/// 跳水动画第 83% 触发水花（原版 `ShouldTriggerTimedEvent(0.83f)`）
	/// </summary>
	public const float SNORKEL_SPLASH_PROGRESS = 0.83f;

	/// <summary>
	/// 普通僵尸进水 / 出水的水花落点与缩放（原版 `PoolSplash()`：`mX + 23, mY + 78`、`(0.8, 0.8)`）
	/// </summary>
	public static readonly Vector2 SPLASH_OFFSET = new Vector2(23.0f, 78.0f);

	public static readonly Vector2 POOL_SPLASH_SCALE = new Vector2(0.8f, 0.8f);

	/// <summary>
	/// 潜水僵尸跳水的落点与缩放（原版 `mX - 47, mY + 73`、`OverrideScale(1.2f, 0.8f)`）
	/// </summary>
	public static readonly Vector2 SNORKEL_SPLASH_OFFSET = new Vector2(-47.0f, 73.0f);

	public static readonly Vector2 SNORKEL_SPLASH_SCALE = new Vector2(1.2f, 0.8f);

	/// <summary>
	/// 普通僵尸的竖直状态（原版 `mZombieHeight` 里与本组件有关的三个）
	/// </summary>
	public enum Height
	{
		NORMAL,
		IN_TO_POOL,
		OUT_OF_POOL,
	}

	/// <summary>
	/// 潜水僵尸的相位（原版 `ZombiePhase` 的 SNORKEL_*）
	/// </summary>
	public enum SnorkelPhase
	{
		WALKING,
		JUMPING,
		SWIMMING,
		CLIMBING,
	}

	private Zombie _zombie = null;

	/// <summary>
	/// 地图缓存（僵尸挂在 `Lawn` 下，`Lawn` 的父节点就是 `BattleMap`）
	/// </summary>
	// 待核对：_map 的类型拿不准，暂用 Variant
	private Variant _map;

	/// <summary>
	/// 本只按潜水僵尸口径跑（跳水 / 泳姿 / 出水）
	/// </summary>
	private bool _snorkel = false;

	private Height _height = Height.NORMAL;

	private SnorkelPhase _phase = SnorkelPhase.WALKING;

	/// <summary>
	/// 当前 `mAltitude`：普通 0 / -40；潜水 +10 / -90（负 = 潜在水下）
	/// </summary>
	private float _altitude = 0.0f;

	/// <summary>
	/// 跳水动画还剩多少秒（`play_pool_jump()` 返回的总时长）
	/// </summary>
	private float _jump_left = 0.0f;

	private float _jump_length = 0.0f;

	private bool _jump_splashed = false;

	/// <summary>
	/// 出生在水道行的非水生僵尸已经套上鸭子圈（原版 `LoadPlainZombieReanim()`）
	/// </summary>
	private bool _tube_shown = false;

	public void setup(Zombie host)
	{
		_zombie = host;
		_snorkel = host.definition != null && host.definition.is_snorkel();
	}

	/// <summary>
	/// 潜水的泳姿（原版 `PHASE_SNORKEL_WALKING_IN_POOL`）：受击框 / 伤害判定都读它
	/// </summary>
	public bool is_swimming_phase()
	{
		return _snorkel && _phase == SnorkelPhase.SWIMMING;
	}

	/// <summary>
	/// 正在跳水（原版 `PHASE_SNORKEL_INTO_POOL`）：这一段只吃 `DAMAGES_OFF_GROUND`
	/// </summary>
	public bool is_jump_phase()
	{
		return _snorkel && _phase == SnorkelPhase.JUMPING;
	}

	/// <summary>
	/// 潜在水里（原版 `EffectedByDamage()` 的 `submerged`）：泳姿且没在啃（啃食要上浮）
	/// </summary>
	public bool is_submerged()
	{
		if (!is_swimming_phase() || _zombie == null || !GodotObject.IsInstanceValid(_zombie))
		{
			return false;
		}
		return _zombie.is_alive() && !_zombie.is_eating();
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		// 出土 / 被碾 / 倒地时位置不受控，别在这几段改水里状态
		if (_zombie.state == Zombie.State.RISE || _zombie.state == Zombie.State.MOWERED
			|| _zombie.state == Zombie.State.DIE)
		{
			return;
		}
		Variant map = _resolve_map();
		if (map.VariantType == Variant.Type.Nil)
		{
			return;
		}
		GodotObject map_obj = map.AsGodotObject();
		if (!map_obj.Call("is_pool_stage").AsBool())
		{
			return;
		}
		if (!ZombieWaves.can_enter_pool(_zombie.id))
		{
			return;
		}
		// 海豚骑士的进出水归 `ZombieDolphinComponent`（700~720 跳水 / 左沿出水），
		// 不能同时走普通系的 680 线，否则两套判定抢同一只
		if (_zombie.definition != null && _zombie.definition.is_dolphin_rider())
		{
			return;
		}
		// 原版 `CheckForPool()`：气球这类飞行的即便在水道行也不进水
		if (_zombie.is_flying())
		{
			return;
		}
		if (!map_obj.Call("is_pool_row", _zombie.lane).AsBool())
		{
			// 不在水道行就不可能在水里（换行 / 模组挪行时兜底）
			if (_zombie.is_in_pool())
			{
				_zombie.exit_pool();
				_set_altitude(0.0f);
			}
			return;
		}
		if (_snorkel)
		{
			_process_snorkel((float)delta);
		}
		else
		{
			// 原版在水道行出生时就套鸭子圈，不等走到入水线
			if (!_tube_shown && !_zombie.is_in_pool())
			{
				_tube_shown = true;
				_zombie.show_pool_tube();
			}
			_process_generic((float)delta);
		}
	}

	#region 普通系：进水 / 出水

	public void _process_generic(float delta)
	{
		switch (_height)
		{
			case Height.IN_TO_POOL:
				_set_altitude(Mathf.MoveToward(_altitude, -SINK_DEPTH, SINK_SPEED * delta));
				if (Mathf.IsEqualApprox(_altitude, -SINK_DEPTH))
				{
					_height = Height.NORMAL;
				}
				break;
			case Height.OUT_OF_POOL:
				_set_altitude(Mathf.MoveToward(_altitude, 0.0f, SINK_SPEED * delta));
				if (Mathf.IsZeroApprox(_altitude))
				{
					_height = Height.NORMAL;
				}
				break;
			default:
			{
				float x = _zombie.Position.X;
				bool inside = x < POOL_ENTER_X
					&& _is_pool_square(x + SAMPLE_AHEAD_X)
					&& _is_pool_square(x + SAMPLE_NEAR_X);
				if (inside && !_zombie.is_in_pool())
				{
					_enter_pool();
				}
				else if (!inside && _zombie.is_in_pool())
				{
					_exit_pool();
				}
				break;
			}
		}
	}

	/// <summary>
	/// 普通僵尸进水（原版 `CheckForPool()` 的 `mInPool = true` + `HEIGHT_IN_TO_POOL`）
	/// </summary>
	public void _enter_pool()
	{
		_height = Height.IN_TO_POOL;
		_zombie.enter_pool();
		ZombiePoolSplash.spawn(_zombie, SPLASH_OFFSET, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
	}

	/// <summary>
	/// 普通僵尸出水（原版 `HEIGHT_OUT_OF_POOL`）：先演水花 / 换回走路，再每帧抬回水面
	/// </summary>
	public void _exit_pool()
	{
		_height = Height.OUT_OF_POOL;
		_zombie.exit_pool();
		ZombiePoolSplash.spawn(_zombie, SPLASH_OFFSET, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
	}

	#endregion

	#region 潜水僵尸

	public void _process_snorkel(float delta)
	{
		switch (_phase)
		{
			case SnorkelPhase.WALKING:
			{
				// 原版只在「朝左走、没在啃」时跳（被策反回头不跳，直接走回右沿）
				if (_zombie.is_mind_controlled() || _zombie.is_eating())
				{
					return;
				}
				float x = _zombie.Position.X;
				if (x > SNORKEL_ENTER_MIN_X && x <= SNORKEL_ENTER_X)
				{
					_start_jump();
				}
				break;
			}
			case SnorkelPhase.JUMPING:
				_advance_jump(delta);
				break;
			case SnorkelPhase.SWIMMING:
				_process_swimming();
				break;
			case SnorkelPhase.CLIMBING:
				_set_altitude(Mathf.MoveToward(_altitude, 0.0f, SNORKEL_OUT_SPEED * delta));
				if (Mathf.IsZeroApprox(_altitude))
				{
					_phase = SnorkelPhase.WALKING;
					// 原版 `PickRandomSpeed()` 在切回陆地相位时重抽 0.66~0.68（水里固定 0.2，上岸要还原）
					if (_zombie.walk != null)
					{
						_zombie.walk.roll_default_speed();
					}
				}
				break;
		}
	}

	/// <summary>
	/// 起跳（原版 `PHASE_SNORKEL_INTO_POOL`）：播 `jumpinpool`，速度当场固定 0.2
	/// </summary>
	public void _start_jump()
	{
		_phase = SnorkelPhase.JUMPING;
		_jump_splashed = false;
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(SNORKEL_SWIM_SPEED);
		}
		_jump_length = _zombie.play_pool_jump();
		_jump_left = _jump_length;
		if (_jump_length <= 0.0f)
		{
			_enter_swim();
		}
	}

	/// <summary>
	/// 跳水过程：按动画进度线性抬高；83% 那一拍撒水花和音效
	/// </summary>
	public void _advance_jump(float delta)
	{
		_jump_left = Mathf.Max(_jump_left - delta, 0.0f);
		float progress = 1.0f - _jump_left / Mathf.Max(_jump_length, 0.001f);
		_set_altitude(Mathf.Lerp(0.0f, SNORKEL_JUMP_DEPTH, progress));
		if (!_jump_splashed && progress >= SNORKEL_SPLASH_PROGRESS)
		{
			_jump_splashed = true;
			_play_jump_splash();
		}
		if (_jump_left <= 0.0f)
		{
			_enter_swim();
		}
	}

	/// <summary>
	/// 跳水水花：原版 `mX - 47, mY + 73` + `PARTICLE_PLANTING_POOL` + 入水声（没有水面碎花）
	/// </summary>
	public void _play_jump_splash()
	{
		ZombiePoolSplash.spawn(_zombie, SNORKEL_SPLASH_OFFSET, SNORKEL_SPLASH_SCALE,
			ZombiePoolSplash.Burst.JUMP);
		var stream = AssetRegistry.get_audio(Zombie.WATER_ENTER_SOUND);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 入水完成（原版 `PHASE_SNORKEL_WALKING_IN_POOL`）：`mInPool = true`、切泳姿、速度固定 0.2
	/// </summary>
	public void _enter_swim()
	{
		_phase = SnorkelPhase.SWIMMING;
		_height = Height.NORMAL;
		_altitude = SNORKEL_JUMP_DEPTH;
		_set_altitude(_altitude);
		_zombie.enter_pool(false);
		_zombie.set_swimming(true);
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(SNORKEL_SWIM_SPEED);
		}
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 泳姿：没头立刻淹死（原版 1800）；走到左沿 / 被策反走回右沿就爬上岸
	/// </summary>
	public void _process_swimming()
	{
		if (!_zombie.has_head())
		{
			_zombie.take_body_damage(1800);
			return;
		}
		float x = _zombie.Position.X;
		if (_zombie.facing < 0 && x <= SNORKEL_EXIT_X)
		{
			_start_climb(-SNORKEL_OUT_SHIFT);
		}
		else if (_zombie.facing > 0 && x > SNORKEL_BACKWARD_EXIT_X)
		{
			_start_climb(SNORKEL_OUT_SHIFT);
		}
	}

	/// <summary>
	/// 出水（原版 `PHASE_SNORKEL_WALKING` + `HEIGHT_OUT_OF_POOL`）：先沉到 -90、往岸边挪 15px
	/// </summary>
	public void _start_climb(float shift)
	{
		_phase = SnorkelPhase.CLIMBING;
		_zombie.Position = new Vector2(_zombie.Position.X + shift, _zombie.Position.Y);
		_zombie.set_swimming(false);
		_zombie.play_walk(0.0f);
		_zombie.exit_pool();
		_altitude = -SNORKEL_OUT_DEPTH;
		_set_altitude(_altitude);
		ZombiePoolSplash.spawn(_zombie, SPLASH_OFFSET, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
	}

	#endregion

	#region 内部

	/// <summary>
	/// 写 `mAltitude`（正 = 潜在水下，画面上移；负 = 沉下去），并把画面 / 碰撞框一起挪
	/// </summary>
	public void _set_altitude(float value)
	{
		_altitude = value;
		if (_zombie != null && GodotObject.IsInstanceValid(_zombie))
		{
			_zombie.set_visual_offset(-value);
		}
	}

	/// <summary>
	/// 从僵尸的父层（`Lawn`）往上取地图；取不到就每帧重试（入树顺序不保证）
	/// </summary>
	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _resolve_map()
	{
		if (_map.VariantType != Variant.Type.Nil)
		{
			var cached = _map.AsGodotObject();
			if (GodotObject.IsInstanceValid(cached))
			{
				return _map;
			}
		}
		Node lawn = _zombie.GetParent();
		Node candidate = lawn?.GetParent();
		_map = candidate != null && candidate.GetType().Name == "BattleMap" ? candidate : default;
		return _map;
	}

	/// <summary>
	/// 某个 x 是不是落在本行的水格里（原版 `IsPoolSquare(PixelToGridX(x))`）
	///
	/// 直接按列宽反推列号，不走 `BattleMap.get_cell_at()`：那个要逐格判矩形，
	/// 每只僵尸每帧两个点会把 54 格全扫一遍。
	/// </summary>
	public bool _is_pool_square(float x)
	{
		if (_map.VariantType == Variant.Type.Nil)
		{
			return false;
		}
		GodotObject map = _map.AsGodotObject();
		if (!GodotObject.IsInstanceValid(map))
		{
			return false;
		}
		float cell_width = map.Get("cell_width").AsSingle();
		if (cell_width <= 0.0f)
		{
			return false;
		}
		// 列号反推：`BattleMap.LAWN_XMIN = 40`、`BattleMap.COLUMNS = 9`（BattleMap 尚未移植，走动态取值）
		int col = (int)Mathf.Floor((x - 40.0f) / cell_width);
		if (col < 0 || col >= 9)
		{
			return false;
		}
		return map.Call("is_pool_cell", col, _zombie.lane).AsBool();
	}

	#endregion
}
