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
		/// <summary>水里吃完、按 `anim_uptoeat` 倒放沉回去（原版 `PHASE_SNORKEL_DOWN_FROM_EAT`）</summary>
		DOWN_FROM_EAT,
	}

	private Zombie _zombie = null;

	/// <summary>
	/// 地图缓存（僵尸挂在 `Lawn` 下，`Lawn` 的父节点就是 `BattleMap`）
	/// </summary>
	// 待核对：_map 的类型拿不准，暂用 Variant
	private Variant _map;

	/// <summary>
	/// 缓存的管理器（只为问冰川菇冰冻剩多久）
	/// </summary>
	private Node _manager = null;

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
	/// 水里吃完正在沉回去（原版 `PHASE_SNORKEL_DOWN_FROM_EAT`）：这段只播倒放的上浮动画，
	/// 不再开新的一口（原版 `StartEating()` 对 snorkel 只置 `mIsEating`、不换动作，
	/// 新目标要等沉回去转回 `WALKING_IN_POOL` 之后才上浮）
	/// </summary>
	public bool is_down_from_eat()
	{
		return _snorkel && _phase == SnorkelPhase.DOWN_FROM_EAT;
	}

	/// <summary>
	/// 潜在水里（原版 `EffectedByDamage()` 的 `submerged`）：只要还在池子里、没在啃就算
	///
	/// 原版写的是 `mInPool &amp;&amp; !mIsEating`，不看相位：跳水（`INTO_POOL`）与上浮出水
	/// （`OUT_OF_POOL`，`mInPool` 要等爬升播完才清）期间同样是潜在水里
	/// </summary>
	public bool is_submerged()
	{
		if (!_snorkel || _zombie == null || !GodotObject.IsInstanceValid(_zombie))
		{
			return false;
		}
		return _zombie.is_in_pool() && _zombie.is_alive() && !_zombie.is_eating();
	}

	/// <summary>
	/// 已经沉到水面、正在水里走（原版 `mInPool &amp;&amp; mZombieHeight == HEIGHT_ZOMBIE_NORMAL`）
	///
	/// 沉浮过程中（`IN_TO_POOL` / `OUT_OF_POOL`）不算：原版那两段保持进水前的动作，
	/// `StartWalkAnim()` 里也特意排除了，只有沉完才轮到水里的 `anim_swim`。
	/// </summary>
	public bool is_settled_in_pool()
	{
		return _zombie != null && GodotObject.IsInstanceValid(_zombie)
			&& _zombie.is_in_pool() && _height == Height.NORMAL;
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
		// 鸭子圈类型自己（图鉴 / 选卡预览那只）：原版 `LoadPlainZombieReanim()` 的
		// `|| mZombieType == ZOMBIE_DUCKY_TUBE` 无条件挂圈，跟场地、行都没关系；
		// 它又不在 `ZombieTypeCanGoInPool()` 里，所以到此为止，不参与沉浮。
		if (_zombie.definition != null && _zombie.definition.is_ducky_tube())
		{
			if (!_tube_shown)
			{
				_tube_shown = true;
				_zombie.show_pool_tube(true);
			}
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
		// 原版 `CheckForPool()` 只在 `mZombieHeight == HEIGHT_ZOMBIE_NORMAL` 时判：
		// 气球爆气 / 下落 / 落水自沉这几段的竖直位置归 `ZombieBalloonComponent`，这里不能抢，
		// 否则会在半空给一只正在往下掉的气球套圈、撒水花，还把它的 `mBodyY` 每帧改回去
		if (_zombie.balloon != null && _zombie.balloon.is_airborne_phase())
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
			// 潜水僵尸的相位也得收回来，否则会卡在 JUMPING / CLIMBING 里再也推进不了
			if (_snorkel && _phase != SnorkelPhase.WALKING)
			{
				_phase = SnorkelPhase.WALKING;
				_height = Height.NORMAL;
				_zombie.set_motion_hold(false);
				if (_zombie.shadow != null && _zombie.is_alive())
				{
					_zombie.shadow.Visible = true;
				}
				_roll_walk_speed();
				if (_zombie.state == Zombie.State.WALK)
				{
					_zombie.play_walk(0.0f);
				}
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
		// 原版 `aDepth = -40.0f * mScaleZombie`：小鬼那种缩到 0.5 的只沉 20
		float depth = SINK_DEPTH * _body_scale();
		switch (_height)
		{
			case Height.IN_TO_POOL:
				_set_altitude(Mathf.MoveToward(_altitude, -depth, SINK_SPEED * delta));
				// 原版 `UpdateZombiePool()` 的 `ZOMBIE_BALLOON` 分支：沉到一半就撒水花 + `DieWithLoot()`
				if (_is_balloon() && _altitude <= -depth * 0.5f)
				{
					_balloon_drown();
					return;
				}
				if (Mathf.IsEqualApprox(_altitude, -depth))
				{
					_height = Height.NORMAL;
					// 原版沉到水面后 `StartWalkAnim(0)`：平系在这里从 `walk` 切到 `anim_swim`
					_zombie.play_walk(0.0f);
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
	///
	/// 池面被冰川菇冻住时走另一支：不进水，把板上剩余时间抄给这只僵尸冻在冰面上
	/// （原版 `if (mBoard->mIceTrapCounter > 0) { mIceTrapCounter = mBoard->mIceTrapCounter; ApplyChill(true); }`）。
	/// 气球进水不撒水花（原版 `if (mZombieType != ZOMBIE_BALLOON) PoolSplash(true)`），
	/// 它要等沉到一半才炸水花并淹死。
	/// </summary>
	public void _enter_pool()
	{
		if (_pool_frozen())
		{
			_zombie.freeze_on_ice(_pool_ice_left());
			return;
		}
		_height = Height.IN_TO_POOL;
		bool balloon = _is_balloon();
		_zombie.enter_pool(!balloon);
		if (!balloon)
		{
			ZombiePoolSplash.spawn(_zombie, SPLASH_OFFSET, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
		}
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
					// 爬升播完才算真正上岸：原版 `UpdateZombiePool()` 这一刻才 `mInPool = false`
					// （影子恢复、`IsSubmerged()` 转假），走路动画不重启，接着爬升那一拍继续放
					_phase = SnorkelPhase.WALKING;
					_height = Height.NORMAL;
					_zombie.finish_pool_climb();
				}
				break;
			case SnorkelPhase.DOWN_FROM_EAT:
				// 沉回过程原地不动，等 `ANIM_SINK` 播完由 `finish_down_from_eat()` 收尾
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
		// 原版 `HasShadow()`：`PHASE_SNORKEL_INTO_POOL` 期间不画影子（这时还没 `mInPool`）
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = false;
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
	///
	/// 原版这一段只属于 `PHASE_SNORKEL_WALKING_IN_POOL`：啃食期间相位已经换到 `*_EAT`，
	/// 不会在这里判无头，也不会判上岸
	/// </summary>
	public void _process_swimming()
	{
		if (_zombie.is_eating())
		{
			return;
		}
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
	///
	/// 原版这时只把相位改回 `WALKING`、高度设 `OUT_OF_POOL`，`mInPool` 还是 true：
	/// 0.45 秒上浮期间仍算潜在水里。`StartWalkAnim(0)` 顺带 `PickRandomSpeed()` —— 相位已是
	/// `WALKING` 且类型是 snorkel，抽的是陆地档 0.66~0.68，不是泳姿的 0.2。
	/// </summary>
	public void _start_climb(float shift)
	{
		_phase = SnorkelPhase.CLIMBING;
		_height = Height.OUT_OF_POOL;
		_zombie.Position = new Vector2(_zombie.Position.X + shift, _zombie.Position.Y);
		_roll_walk_speed();
		_zombie.begin_pool_climb();
		_altitude = -SNORKEL_OUT_DEPTH;
		_set_altitude(_altitude);
		ZombiePoolSplash.spawn(_zombie, SPLASH_OFFSET, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
	}

	/// <summary>
	/// 按本品种的 `walk_speed_min/max` 重抽走速（原版 `PickRandomSpeed()` 的 snorkel 分支 0.66~0.68）
	///
	/// 不能用 `ZombieWalkComponent.roll_default_speed()`：那是普通僵尸的 0.23~0.37 兜底档
	/// </summary>
	private void _roll_walk_speed()
	{
		if (_zombie == null || _zombie.walk == null)
		{
			return;
		}
		ZombieDef def = _zombie.definition;
		float min = def != null ? def.walk_speed_min : ZombieDef.DEFAULT_WALK_SPEED_MIN;
		float max = def != null ? def.walk_speed_max : ZombieDef.DEFAULT_WALK_SPEED_MAX;
		_zombie.walk.set_speed((float)GD.RandRange(min, max));
	}

	/// <summary>
	/// 水里吃完开始沉回去（原版 `PHASE_SNORKEL_UP_TO_EAT` 里 `!mIsEating` → `DOWN_FROM_EAT`）：
	/// `anim_uptoeat` 倒放（rate -24）。成功返回 true，宿主别再直接切泳姿。
	/// </summary>
	public bool begin_down_from_eat()
	{
		if (!_snorkel || _phase != SnorkelPhase.SWIMMING || _zombie == null
			|| !GodotObject.IsInstanceValid(_zombie))
		{
			return false;
		}
		if (!_zombie.is_alive() || !_zombie.is_in_pool())
		{
			return false;
		}
		if (!_zombie.play_sink())
		{
			return false;
		}
		_phase = SnorkelPhase.DOWN_FROM_EAT;
		// 原版这一段 `_ground` 轨迹静止 → aSpeed 0：沉回去的 0.24 秒原地不动
		_zombie.set_motion_hold(true);
		return true;
	}

	/// <summary>
	/// 沉回播完（原版 `mLoopCount > 0`）：回 `WALKING_IN_POOL`，`anim_swim` + `PickRandomSpeed()`（0.2）
	/// </summary>
	public void finish_down_from_eat()
	{
		if (_phase != SnorkelPhase.DOWN_FROM_EAT)
		{
			return;
		}
		_phase = SnorkelPhase.SWIMMING;
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie))
		{
			return;
		}
		_zombie.set_motion_hold(false);
		if (!_zombie.is_alive())
		{
			return;
		}
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(SNORKEL_SWIM_SPEED);
		}
		_zombie.play_walk(0.0f);
	}

	#endregion

	#region 内部

	/// <summary>
	/// 只记账、不写画面：宿主自己摆位的段落（出土抬升 `Zombie.rise_from_pool()`）用，
	/// 让进出水判定接着这个水位算（原版 `RiseFromGrave()` 直接赋 `mAltitude`，池子逻辑不参与那一拍）
	/// </summary>
	public void adopt_altitude(float value)
	{
		_altitude = value;
	}

	/// <summary>
	/// 气球沉到一半（原版 `UpdateZombiePool()` 的 `ZOMBIE_BALLOON` 分支）：
	/// `PoolSplash(true)` + `DieWithLoot()` —— 不套鸭子圈，也不会变成水面行走的普僵
	/// </summary>
	public void _balloon_drown()
	{
		ZombiePoolSplash.spawn(_zombie, SPLASH_OFFSET, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
		_zombie._play_pool_splash(Zombie.POOL_SPLASH_SOUND);
		_zombie.die_with_loot("pool_drown");
	}

	public bool _is_balloon()
	{
		return _zombie.definition != null && _zombie.definition.is_balloon();
	}

	/// <summary>
	/// 池面是不是被冰川菇冻着（原版 `Board::mIceTrapCounter &gt; 0`，计时器在 `BattleManager`，
	/// 僵尸这层通过 `BattleMap.is_pool_frozen()` 问）
	/// </summary>
	public bool _pool_frozen()
	{
		Node owner = _resolve_manager();
		if (owner == null)
		{
			return false;
		}
		return owner.Call("is_pool_frozen").AsBool();
	}

	/// <summary>
	/// 池面还剩多少秒化开（原版抄给僵尸的 `mIceTrapCounter`，单位已折成秒）
	/// </summary>
	public float _pool_ice_left()
	{
		Node owner = _resolve_manager();
		if (owner == null)
		{
			return 0.0f;
		}
		return owner.Call("get_pool_ice_left").AsSingle();
	}

	/// <summary>
	/// 往上找地图（认 `is_pool_frozen`，不写死类型与层数）；找到一次就记住
	///
	/// 僵尸挂 `Lawn` 下、`Lawn` 的父就是 `BattleMap`，所以这一层能直接问到；
	/// `BattleManager` 是地图的兄弟节点，父链搜不到，冰封计时由地图转一手。
	/// </summary>
	public Node _resolve_manager()
	{
		if (_manager != null && GodotObject.IsInstanceValid(_manager))
		{
			return _manager;
		}
		Node node = _zombie != null ? _zombie.GetParent() : null;
		while (node != null && !node.HasMethod("is_pool_frozen"))
		{
			node = node.GetParent();
		}
		_manager = node;
		return _manager;
	}

	/// <summary>
	/// 整只缩放（原版 `mScaleZombie`）
	/// </summary>
	public float _body_scale()
	{
		return _zombie != null ? _zombie.get_body_scale() : 1.0f;
	}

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
