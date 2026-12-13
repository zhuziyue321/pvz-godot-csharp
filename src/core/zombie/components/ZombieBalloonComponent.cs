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
///   · 竖直位置由三段叠出来（见 `_apply_altitude_offset()`）：`GetPosYBasedOnRow()` 对气球多减的
///     30 px（落位基准，常驻）、构造时的 `mPosY -= 25`（出生抬升，落地后 0.25 秒收回）、
///     以及 `mBodyY = -mAltitude`（飞行 25 / 落地 0 / 沉水负值）。受击框 / 啃食框跟着同一份偏移走；
///   · 飞行时只吃 `DAMAGES_FLYING`；爆气球（`POPPING`）到落地这段时间只吃 `DAMAGES_OFF_GROUND`，
///     落地后恢复正常地面判定；
///   · 飞行血打空 → 播 `anim_pop`（24 fps，27 帧 = 1.125 秒）+ `balloon_pop`，**当场**开始下落
///     （`HEIGHT_FALLING`，每 tick 1 px = 100 px/s，25 px 高 0.25 秒落地）；
///   · `anim_pop` 的 `_ground` 轨道是 0，所以原版这一整段 `mPosX` 不推进、也不播走路：
///     落地后仍停在爆气姿势，等 `anim_pop` 播完才 `StartWalkAnim(0)`。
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
	/// 原版 `Zombie::GetPosYBasedOnRow()` 对气球单独多减的 30（`if (ZOMBIE_BALLOON) aPosY -= 30`）：
	/// 气球的落位基准本来就比普通僵尸**低** 30 px（气球 reanim 的脚在画布里更高，靠这 30 px 贴回地面）
	/// </summary>
	public const float BASE_DROP = 30.0f;

	/// <summary>
	/// 原版 `Zombie::Zombie()` 气球分支的 `mPosY -= 25`：出生时再抬 25 px 挂上气球。
	/// 落地瞬间 `mAltitude` 归零、这 25 px 还在，之后由 `UpdateZombiePosition()` 每 tick 收 1 px
	/// （见 `LIFT_RECOVER_SPEED`）拉回落位基准
	/// </summary>
	public const float SPAWN_LIFT = 25.0f;

	/// <summary>
	/// 原版 `UpdateZombiePosition()` 的 y 回收速度：`HEIGHT_ZOMBIE_NORMAL` 时每 tick 往
	/// `GetPosYBasedOnRow()` 拉 1 px（100 px/s），25 px 正好 0.25 秒收完
	/// </summary>
	public const float LIFT_RECOVER_SPEED = 100.0f;

	/// <summary>
	/// 原版 `Zombie.h` 的 `FLYER_ALTITUDE = 25`：低于这个高度算「低空」，地面伤害碰得到
	/// </summary>
	public const float FLYER_ALTITUDE = 25.0f;

	/// <summary>
	/// 对战「越植物」档的爬升上限（原版 `UpdateZombieFlyer()` 的 `aMaxAltitude = 50`）
	/// </summary>
	public const float VS_HOVER_HEIGHT = 50.0f;

	/// <summary>
	/// 爬到顶以后先悬停这么久再往前走（原版 `mPhaseCounter = 50` tick）
	/// </summary>
	public const float VS_HOVER_HOLD_SECONDS = 0.5f;

	/// <summary>
	/// 爬升 / 下降速度：原版每 tick 抬 1 px，即 100 px/s
	/// </summary>
	public const float VS_CLIMB_SPEED = 100.0f;

	/// <summary>
	/// 对战里气球重新起步的速度（原版 `PickRandomSpeed()` 的 VS 分支固定 0.3）
	/// </summary>
	public const float VS_SPEED = 0.3f;

	/// <summary>高坚果会直接把气球扎爆（原版 `UpdateZombieFlyer()` 的 `SEED_TALLNUT` 分支）</summary>
	public static readonly StringName TALL_NUT_ID = new StringName("pvz:tall_nut");

	public const string SOUND_INFLATE = "res://pak/sounds/ballooninflate.ogg";

	/// <summary>
	/// 原版 `anim_pop` 播完的兜底时长：24 fps 播 27 帧 = 1.125 秒
	/// （正常走动画状态机的时钟，只有拿不到 `anim_state` 时才用它）
	/// </summary>
	public const float POP_FALLBACK_SECONDS = 1.125f;

	/// <summary>爆气动画键（原版 `anim_pop`；与 `Zombie.ANIM_POP` 同值）</summary>
	private static readonly StringName ANIM_POP = "pop";

	/// <summary>
	/// 爆气后的下落速度：原版 `UpdateZombieFalling()` 每 tick `mAltitude--`，即 100 px/s
	/// </summary>
	public const float FALL_SPEED = 100.0f;

	/// <summary>
	/// 落水先往下沉 20 px（原版 `LandFlyer()` 池子分支的 `mAltitude = -20`）
	/// </summary>
	public const float POOL_SINK_DEPTH = 20.0f;

	public const float POOL_SINK_SECONDS = 0.25f;

	/// <summary>
	/// 原版 `LandFlyer()` 的落水判定的右边界：`mX &lt; 680` 才算泳池格，再往右按地面处理
	/// </summary>
	public const float POOL_LAND_MAX_X = 680.0f;

	public const string SOUND_POP = "res://pak/sounds/balloon_pop.ogg";

	public enum Phase
	{
		AIR,
		POPPING,
		GROUND,
		SINKING,
	}

	private IZombieBalloonHost _zombie = null;

	/// <summary>
	/// 气球的飞行血（原版 `mFlyingHealth`）
	/// </summary>
	private int _flying_health = FLYING_HEALTH;

	/// <summary>
	/// 贴地飞行（原版对战 `mAltitude = 0`）：飞过植物、不吃不啃，但高度 0 —— 谁都能打
	/// </summary>
	private bool _low_flight = false;

	private Phase _phase = Phase.AIR;

	/// <summary>没有动画时钟时的爆气兜底计时（秒）</summary>
	private float _timer = 0.0f;

	/// <summary>
	/// 已经落到地面（`_height == 0` 且落地处理做过）：之后只剩等 `anim_pop` 播完再切走
	/// </summary>
	private bool _landed = false;

	/// <summary>
	/// 落水下沉：剩余秒数（原版 `mAltitude` 从 0 沉到 -20）
	/// </summary>
	private float _sink_left = 0.0f;

	/// <summary>
	/// 已经落地的高度（0 = 到地面）
	/// </summary>
	private float _height = FLY_HEIGHT;

	/// <summary>
	/// 还挂在 `mPosY -= 25` 上的那截抬升（落地后按 `LIFT_RECOVER_SPEED` 收到 0）
	/// </summary>
	private float _lift_left = SPAWN_LIFT;

	/// <summary>
	/// 对战「越植物」档（原版 `UpdateZombieFlyer()` 的 `IsVSMode()` 分支）：贴地飞撞上植物就爬升
	/// </summary>
	private bool _vs_hover = false;

	/// <summary>爬满之后的悬停倒计时（秒）</summary>
	private float _hover_hold = 0.0f;

	/// <summary>对战里本档的速度（爬升时置 0、落地段恢复它）</summary>
	private float _vs_speed = VS_SPEED;

	private bool _started = false;

	/// <summary>
	/// 小小大僵尸（`SetScaleZombie`）：原版 `mFlyingHealth /= 4`，与本体血吃同一个 `s²`
	/// </summary>
	public void scale_flying_health(float factor)
	{
		_flying_health = Mathf.Max((int)Mathf.Floor((float)_flying_health * factor), 1);
	}

	/// <summary>直接指定飞行血（原版对战模式把 `mFlyingHealth` 从 20 抬到 370）</summary>
	public void set_flying_health(int value)
	{
		_flying_health = Mathf.Max(value, 1);
	}

	/// <summary>当前飞行血（探针 / 调试用，读 `_flying_health`）</summary>
	public int get_flying_health()
	{
		return _flying_health;
	}

	/// <summary>现在是贴地飞行吗（原版对战 `mAltitude = 0` 那一档）</summary>
	public bool is_low_flight()
	{
		return _low_flight;
	}

	/// <summary>
	/// 贴地飞行（原版对战模式 `mAltitude = 0` 那一档）：照样飞过植物不吃不啃，
	/// 但高度是 0 —— 所以**任何伤害都能命中**（原版 `Zombie::CanBeHit()` 的
	/// `IsVSMode() &amp;&amp; mAltitude &lt; FLYER_ALTITUDE` 分支），画面也不抬。
	///
	/// 由模式方在 `start()` 之前或之后调都行：已经在飞就当场把姿态换过来。
	/// </summary>
	public void set_low_flight(bool value)
	{
		if (_low_flight == value)
		{
			return;
		}
		_low_flight = value;
		if (_started)
		{
			_apply_flight_pose();
		}
	}

	/// <summary>这一发能不能打中它（原版 `Zombie::CanBeHit()`）
	///
	/// 顺序照原版：先认 `DAMAGES_FLYING`（对空弹道**任何高度**都打得到，投手在 VS 里带这一位），
	/// 再看对战贴地档 `mAltitude &lt; FLYER_ALTITUDE`（低空时地面伤害也吃）。
	/// 正常模式高度恒为 25，第二条恒假，行为与旧版一致。
	/// </summary>
	public bool accepts_hit(int damage_flags)
	{
		if ((damage_flags & DamageRangeFlags.FLYING) != 0)
		{
			return true;
		}
		return _low_flight && _height < FLYER_ALTITUDE;
	}

	/// <summary>当前离地高度（0 = 贴地，25 = 正常飞行，对战爬升最高 50）</summary>
	public float get_altitude()
	{
		return _height;
	}

	/// <summary>
	/// 对战「越植物」档（原版 `UpdateZombieFlyer()`）：贴地飞撞上植物就爬升到 50、停一下再走；
	/// 撞上高坚果直接扎爆。一般跟 `set_low_flight(true)` 一起由模式方调。
	/// </summary>
	public void set_vs_hover(bool value, float speed = VS_SPEED)
	{
		_vs_hover = value;
		_vs_speed = speed;
	}

	public bool is_vs_hover()
	{
		return _vs_hover;
	}

	/// <summary>
	/// 我是僵尸：飞到这条 x 线自动爆（原版 `UpdateZombieFlyer()` 的 `IsIZombieLevel() &amp;&amp; mPosX &lt; 50`
	/// 分支）；NAN = 不启用
	/// </summary>
	public float izombie_pop_x = float.NaN;

	public void setup(IZombieBalloonHost host)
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
		_apply_flight_pose();
		_zombie.set_eat_blocked(true);
		_zombie.clear_eat_target();
		_zombie.play_balloon_fly();
	}

	/// <summary>
	/// 按「正常飞行 / 贴地飞行」两档摆姿态：画面高度、影子、受击框都跟着 `_height` 走。
	/// 贴地那档不抬画面（`set_airborne(false)`），受击 / 攻击框回到地面那一套。
	/// </summary>
	private void _apply_flight_pose()
	{
		_height = _low_flight ? 0.0f : FLY_HEIGHT;
		_hover_hold = 0.0f;
		_landed = false;
		_zombie.set_airborne(!_low_flight);
		_apply_altitude_offset();
		// 影子不藏：原版 `DrawShadow()` 的 `+= mAltitude` 正好抵消 `mBodyY = -mAltitude`，
		// 影子始终贴在脚下；这里影子不在动画器里、本来就不跟 body 抬，所以不需要再动它。
	}

	/// <summary>
	/// 把竖直位置折成画面偏移（受击框 / 攻击框跟着同一份 `_body_offset_y` 走）：
	///   · `BASE_DROP`：`GetPosYBasedOnRow()` 对气球多减的 30（落位基准，常驻）；
	///   · `_height`：`GetDrawPos()` 的 `mBodyY = -mAltitude`（飞行 25 / 落地 0 / 沉水负值）；
	///   · `_lift_left`：构造时 `mPosY -= 25` 那一下，落地后由 `_recover_lift()` 收回。
	///
	/// 三段合起来才对得上原版：飞行 `mPosY = rowY-85` 再 -25（altitude），落地瞬间 -25 还在，
	/// 0.25 秒后收回成 `rowY-60`。少任何一段都会让气球整只站低/飞低 25~55 px。
	/// </summary>
	private void _apply_altitude_offset()
	{
		_zombie.set_visual_offset(-(BASE_DROP + _height + _lift_left));
	}

	/// <summary>
	/// 落地后把 `mPosY -= 25` 那截收回去（原版 `UpdateZombiePosition()`：
	/// `HEIGHT_ZOMBIE_NORMAL` 时每 tick 往 `GetPosYBasedOnRow()` 拉 1 px）
	/// </summary>
	private void _recover_lift(float dt)
	{
		if (_lift_left <= 0.0f)
		{
			return;
		}
		_lift_left = Mathf.Max(_lift_left - LIFT_RECOVER_SPEED * dt, 0.0f);
		_apply_altitude_offset();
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
		// 原版 `UpdateZombiePosition()`：`HEIGHT_ZOMBIE_NORMAL`（已落地 / 贴地）时把
		// 出生那次 `mPosY -= 25` 每 tick 收 1 px；飞行、下落、沉水那几段不动
		if (_height <= 0.0f && _phase != Phase.SINKING)
		{
			_recover_lift(dt);
		}
		switch (_phase)
		{
			case Phase.AIR:
				// 我是僵尸：气球飞到左沿固定高度就爆，落地后走进房子吃脑子
				if (!float.IsNaN(izombie_pop_x) && _zombie.get_host_node().Position.X <= izombie_pop_x)
				{
					_begin_pop();
					break;
				}
				if (_vs_hover)
				{
					_update_vs_hover(dt);
				}
				break;
			case Phase.POPPING:
				_tick_pop(dt);
				break;
			case Phase.GROUND:
				break;
			case Phase.SINKING:
			{
				// 原版 `LandFlyer()` 的落水分支：先沉到 `mAltitude = -20`，再水花 + `DieWithLoot()`
				// 这段 `mPosY` 停在 -85 不动（`HEIGHT_IN_TO_POOL` 不跑 y 回收），所以画面偏移从
				// `-(BASE_DROP + SPAWN_LIFT)` 沉到再加 20 px
				_sink_left = Mathf.Max(_sink_left - dt, 0.0f);
				float sink_from = -(BASE_DROP + SPAWN_LIFT);
				float sink_to = -(BASE_DROP + SPAWN_LIFT - POOL_SINK_DEPTH);
				_zombie.set_visual_offset(Mathf.Lerp(sink_from, sink_to,
					Mathf.Clamp(1.0f - _sink_left / POOL_SINK_SECONDS, 0.0f, 1.0f)));
				if (_sink_left <= 0.0f)
				{
					// `drown()` 会把偏移整个换成传入的下沉量，所以这里得带着落位基准一起给
					_zombie.drown(sink_to);
				}
				break;
			}
			default:
				break;
		}
	}

	/// <summary>
	/// 对战「越植物」档每帧（原版 `Zombie::UpdateZombieFlyer()` 的 `IsVSMode()` 分支）：
	///
	///   · 靠到要在那一格啃的植物（`FindPlantTarget(ATTACKTYPE_CHEW)`）：
	///     高坚果 → `LandFlyer()` 扎爆；别的 → 爬升到 50 px（每 tick 1 px）、爬的过程中速度 0，
	///     爬满以后悬停 50 tick 再按 0.3 继续走；
	///   · 前面没植物：悬停计时走完就往下落 1 px/tick，落到 0 恢复 0.3。
	///
	/// 爬升期间 `mAltitude` 跨过 25 之前地面伤害还打得中（见 `accepts_hit()`）。
	/// </summary>
	private void _update_vs_hover(float dt)
	{
		Plant prey = _zombie.find_eat_prey();
		if (prey != null)
		{
			if (prey.definition != null && prey.definition.id == TALL_NUT_ID)
			{
				_begin_pop();
				return;
			}
			if (_height < VS_HOVER_HEIGHT)
			{
				if (_height <= 0.0f)
				{
					_play(SOUND_INFLATE);
				}
				_height = Mathf.Min(_height + VS_CLIMB_SPEED * dt, VS_HOVER_HEIGHT);
				_apply_altitude_offset();
				_zombie.set_airborne(_height > 0.0f);
				_zombie.set_walk_speed(0.0f);
			}
			_hover_hold = VS_HOVER_HOLD_SECONDS;
			if (_height >= VS_HOVER_HEIGHT)
			{
				_zombie.set_walk_speed(_vs_speed);
			}
			return;
		}
		if (_hover_hold > 0.0f)
		{
			_hover_hold = Mathf.Max(_hover_hold - dt, 0.0f);
			return;
		}
		if (_height > 0.0f)
		{
			_height = Mathf.Max(_height - VS_CLIMB_SPEED * dt, 0.0f);
			_apply_altitude_offset();
			if (_height <= 0.0f)
			{
				_zombie.set_airborne(false);
				_zombie.set_walk_speed(_vs_speed);
			}
		}
	}

	/// <summary>
	/// 气球被打爆（原版 `LandFlyer()`）：播 `anim_pop`，**当场**转入 `HEIGHT_FALLING`（100 px/s），
	/// 且这一整段不推进 `mPosX`（原版 `anim_pop` 的 `_ground` 速度为 0）
	/// </summary>
	public void _begin_pop()
	{
		if (_phase != Phase.AIR)
		{
			return;
		}
		_phase = Phase.POPPING;
		_timer = POP_FALLBACK_SECONDS;
		_landed = false;
		_zombie.set_motion_hold(true);
		_zombie.play_balloon_pop();
		_play(SOUND_POP);
	}

	/// <summary>
	/// 爆气段每帧（原版 `HEIGHT_FALLING` + `PHASE_BALLOON_POPPING` 两条并行）：
	///   · 高度每 tick 减 1 px（100 px/s），到 0 就落地（落水转 `SINKING`）；
	///   · `anim_pop` 播完（状态机时钟走完）才 `StartWalkAnim(0)`，落地早于动画结束时原地等。
	/// </summary>
	private void _tick_pop(float dt)
	{
		if (_zombie.get_anim_state() == null)
		{
			_timer = Mathf.Max(_timer - dt, 0.0f);
		}
		if (!_landed)
		{
			_height = Mathf.Max(_height - FALL_SPEED * dt, 0.0f);
			_apply_altitude_offset();
			if (_height <= 0.0f)
			{
				_finish_landing();
				if (_phase == Phase.SINKING)
				{
					return;
				}
			}
		}
		if (!_pop_animation_finished())
		{
			return;
		}
		// 动画比落地点长时（正常 1.125 秒 / 0.25 秒落地）落地后原地爆气；
		// 极端情况下动画先完，就继续按 100 px/s 掉到地面再走。
		if (!_landed)
		{
			return;
		}
		_phase = Phase.GROUND;
		if (_zombie.is_eating())
		{
			// 落地时正好压在植物上：啃食会接管动画（原版 `StartEating()` 同样会切走 `anim_pop`），
			// 这里交棒给它，只把爆气段的「不推进」放开
			_zombie.set_motion_hold(false);
			return;
		}
		_zombie.play_walk(0.0f);
		// 原版 `anim_walk` 的 `_ground` 恢复推进：爆气段被压住的速度在这里放开
		_zombie.set_motion_hold(false);
	}

	/// <summary>
	/// `anim_pop` 播完了吗：原版判 `mLoopCount > 0`，这里看状态机的一次性动画是不是已经收尾
	/// （`_finish_one_shot()` 会把 `_playing_name` 清空、状态停在 `pop` 的末帧）。
	/// 拿不到状态机时才退回 `_timer` 兜底。
	/// </summary>
	private bool _pop_animation_finished()
	{
		if (_zombie.get_anim_state() == null)
		{
			return _timer <= 0.0f;
		}
		if (!_zombie.get_anim_state().is_in_state(ANIM_POP))
		{
			return true;
		}
		return GlobalUtils.is_empty_name(_zombie.get_anim_state().get_current_animation());
	}

	/// <summary>
	/// 落点在水道上就直接淹死（原版 `LandFlyer()` 的 `IsOnPool()` 分支）：
	/// 气球是唯一会飞过泳池的种，砸下来那一格是水面就不该继续走。
	/// 原版这里先 `mAltitude = -20` 沉一格、`PoolSplash(true)`、再 `DieWithLoot()`，所以多一段 `SINKING`。
	/// </summary>
	public void _finish_landing()
	{
		_landed = true;
		_height = 0.0f;
		// 落地只把 `mAltitude` 归零；出生那 25 px 还在，交给 `_recover_lift()` 按 100 px/s 收回
		_apply_altitude_offset();
		if (_is_over_pool())
		{
			_phase = Phase.SINKING;
			_sink_left = POOL_SINK_SECONDS;
			_zombie.set_eat_blocked(true);
			return;
		}
		_zombie.set_airborne(false);
		_zombie.set_eat_blocked(false);
	}

	/// <summary>
	/// 落点是不是水道（原版 `LandFlyer()`：
	/// `IsPoolSquare(PixelToGridX(mX + 75)) &amp;&amp; IsPoolSquare(PixelToGridX(mX + 45)) &amp;&amp; mX &lt; 680`）
	///
	/// 三个条件都要满足：气球够长，前 +75 和后 +45 两个点都压在水上才算掉进泳池，
	/// 且 `x &lt; 680` —— 靠近房子那段按地面算（不然会死在最后几格）。
	/// </summary>
	public bool _is_over_pool()
	{
		BattleMap map = _find_map();
		if (map == null || map.cell_width <= 0.0f)
		{
			return false;
		}
		if (_zombie.get_host_node().Position.X >= POOL_LAND_MAX_X)
		{
			return false;
		}
		return _is_pool_at(map, _zombie.get_host_node().Position.X + 75.0f)
			&& _is_pool_at(map, _zombie.get_host_node().Position.X + 45.0f);
	}

	/// <summary>某个 x 落在不在水道格里（列号反推：`BattleMap.LAWN_XMIN = 40`）</summary>
	private bool _is_pool_at(BattleMap map, float x)
	{
		int col = (int)Mathf.Floor((x - BattleMap.LAWN_XMIN) / map.cell_width);
		if (col < 0 || col >= BattleMap.COLUMNS)
		{
			return false;
		}
		return map.is_pool_cell(col, _zombie.get_lane());
	}

	/// <summary>从父链上找战斗地图；不在战场里返回 null</summary>
	public BattleMap _find_map()
	{
		Node node = _zombie.get_host_node().GetParent();
		while (node != null)
		{
			if (node is BattleMap map)
			{
				return map;
			}
			node = node.GetParent();
		}
		return null;
	}

	public void _play(string path)
	{
		if (!_zombie.get_host_node().IsInsideTree())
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
