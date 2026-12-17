using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸行走组件：照原版 `Zombie::UpdateZombieWalking()` 推进 x，走到棋盘边缘报「进屋」。
///
/// 位移**跟着动画走**，不是另算一个常数速度：
///
///   · 走路动画带 `_ground` 轨道时（普通 / 旗帜 / 撑杆跳…全都有），原版每 tick 推进
///     `GetTrackVelocity("_ground") * mScaleZombie` —— 就是这条地面轨迹的逐帧位移。
///     这里直接读 `_ground` 节点这一帧的 x 变化（R2GA 把轨道转成了同名 `Sprite2D`，
///     位置轨道的位移量 = 僵尸在世界里该走的距离），所以脚步、顿挫、冰冻减速天然与动画一致。
///   · 没有 `_ground` 轨道时，原版走 `aSpeed = mVelX`（含冰冻 ×0.5）那一支，
///     这里按 `mVelX × 100 × 冰冻` 匀速推。
///
/// `mVelX` 只决定走路动画播多快（见 `Zombie._walk_anim_speed()`），
/// 「一循环走多远」由 reanim 自己定 —— 与原版同一套因果关系。
///
/// P0-2：宿主按能力接口持有（位姿 / 动画 / 僵尸战斗态），`setup()` 之外不再出现 `Zombie` 类型。
///
/// 移植自 `src/core/zombie/components/zombie_walk_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieWalkComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率：`mVelX` 与 `BOARD_EDGE` 都是这套口径
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `Reanimation` 的 `SECONDS_PER_UPDATE`：一个逻辑 tick 多少秒
	/// </summary>
	public const float SECONDS_PER_TICK = 0.01f;

	/// <summary>
	/// 原版 `Zombie::UpdateAnimSpeed()` 把 `mVelX` 折成动画帧率的常数（`47.0f`）
	/// </summary>
	public const float GROUND_RATE_CONSTANT = 47.0f;

	/// <summary>
	/// 原版 `Zombie::UpdateZombie()` 每逻辑帧把 y 往目标靠，最多 ±1px
	/// </summary>
	public const float MAX_Y_STEP_PER_TICK = 1.0f;

	/// <summary>
	/// 原版 `GameConstants.h` 的 `BOARD_EDGE`：兜底进屋线；特殊类型由 `ZombieDef.board_edge` 覆盖
	/// </summary>
	public const float BOARD_EDGE = -100.0f;

	/// <summary>
	/// 原版 `Zombie::CheckForBoardEdge()`：无头僵尸 `mX &lt;= aEdgeX + 70` 时吃一发 1800
	/// （flags 9：不经护盾 / 不闪白），不会触发 `ZombiesWon()`
	/// </summary>
	public const float HEADLESS_EDGE_MARGIN = 70.0f;

	public const int HEADLESS_EDGE_DAMAGE = 1800;

	/// <summary>
	/// 本只僵尸的速度（px/tick，出场时抽定；只用来定动画帧率）
	/// </summary>
	public float speed = 0.0f;

	/// <summary>
	/// 停止推进（进屋 / 关卡冻住时置 true；吃 / 死由宿主状态自己判）
	/// </summary>
	public bool passive = false;

	private IEntityPose _pose = null;

	private IEntityAnim _anim = null;

	private IZombieBattle _battle = null;

	/// <summary>
	/// 上一帧 `_ground` 轨道的 x（`NAN` = 还没取基准：刚切动作 / 站住 / 没有这条轨道）
	/// </summary>
	private float _last_ground_x = float.NaN;

	/// <summary>
	/// 橄榄球扬尘：本圈已走时长 / 本圈两次是否已经撒过
	/// </summary>
	private float _dust_cycle = 0.0f;

	private bool _dust_first = false;

	private bool _dust_second = false;

	/// <summary>宿主定义在 setup 时缓存（definition 出场后不变）</summary>
	private float _board_edge = BOARD_EDGE;

	private bool _is_football = false;

	private bool _is_zamboni = false;

	/// <summary>当前走路角色的 _ground 度量（纯字段缓存，避免每帧经 GodotDictionary 读写）</summary>
	private bool _metric_ready = false;

	private StringName _metric_role = "";

	private bool _has_ground = false;

	private float _metric_frames = 0.0f;

	private float _metric_distance = 0.0f;

	/// <summary>
	/// 绑定宿主并抽速度；`def` 为空时用原版兜底区间
	/// </summary>
	public void setup(Zombie host, ZombieDef def)
	{
		_pose = host;
		_anim = host;
		_battle = host;
		_board_edge = def != null ? def.board_edge : BOARD_EDGE;
		_is_football = def != null && def.is_football();
		_is_zamboni = def != null && def.is_zamboni();
		_metric_ready = false;
		_metric_role = "";
		if (def == null)
		{
			speed = ZombieDef.DEFAULT_WALK_SPEED_MIN;
			return;
		}
		speed = (float)GD.RandRange(def.walk_speed_min, def.walk_speed_max);
	}

	/// <summary>
	/// 按原版 `PickRandomSpeed()` 的**默认分支**重抽速度（0.23~0.37）
	///
	/// 只给「出场之后要换速度段」的类型用：撑杆跳落地时 `StartWalkAnim()` 会再抽一次，
	/// 那之后它就是普通僵尸的走速，不再是起跳前的 0.66~0.68。
	/// </summary>
	public void roll_default_speed()
	{
		speed = (float)GD.RandRange(ZombieDef.DEFAULT_WALK_SPEED_MIN, ZombieDef.DEFAULT_WALK_SPEED_MAX);
	}

	/// <summary>
	/// 直接写速度（原版 `UpdateZombieSnorkel()` 进水后固定 `mVelX = 0.2`）
	/// </summary>
	public void set_speed(float value)
	{
		speed = Mathf.Max(value, 0.01f);
	}

	/// <summary>
	/// 停死（原版 `mVelX = 0` 那种「就该停住」的场合，目前只有冰车被地刺扎破轮胎）：
	/// 不走 [method set_speed] 的 0.01 夹取 —— 那档是给「极慢但还在走」用的，
	/// 0.01 会让车带着 1px/s 往前蹭。
	/// 摆回 `_last_ground_x` = NaN，免得下次起步把这一整段静止读成 `_ground` 位移。
	/// </summary>
	public void halt()
	{
		speed = 0.0f;
		_last_ground_x = float.NaN;
	}

	/// <summary>
	/// 平均每 tick 位移（px/tick；实际推进逐帧读动画，这里只给量级 / 回归用）
	///
	/// 有 `_ground` 轨道：一个循环走完整段位移的距离除以循环时长（= `0.47 × mVelX × 帧数/(帧数-1)`），
	/// 再乘 `mScaleZombie`（原版 `aSpeed = GetTrackVelocity("_ground") * mScaleZombie`）；
	/// 没有：原版就是每 tick 走满 `mVelX`（这一支不乘缩放）。
	/// </summary>
	public float get_speed_per_tick()
	{
		GodotDictionary metrics = _ground_metrics();
		float frames = metrics.ContainsKey("frames") ? (float)metrics["frames"].AsInt32() : 0.0f;
		if (frames > 1.0f)
		{
			return speed * GROUND_RATE_CONSTANT * SECONDS_PER_TICK * frames / (frames - 1.0f)
				* _body_scale();
		}
		return speed;
	}

	/// <summary>
	/// 当前平均速度（px/s；冰冻减半 —— 原版 `mChilledCounter &gt; 0 ? 0.5 : 1.0`）
	/// </summary>
	public float get_speed_per_second()
	{
		return get_speed_per_tick() * TICKS_PER_SECOND * get_chill_factor();
	}

	/// <summary>
	/// 原版 `Zombie::UpdateAnimSpeed()` 给这只僵尸算出的动画帧率（fps，12 = reanim 原帧率）
	///
	/// `rate = mVelX * 帧数 / 整段位移 * 47 / mScaleZombie`，正常走路时约等于 `mVelX * 0.94 * 47`。
	/// 缩到 0.5 的僵尸帧率翻倍（小腿倒得快），位移那一端再乘回 0.5，世界速度不变。
	/// 返回 0 = 走路动画里没有 `_ground` 轨道，调用方按 `mAnimTicksPerFrame` 自行折算。
	/// </summary>
	public float get_anim_rate()
	{
		GodotDictionary metrics = _ground_metrics();
		float frames = metrics.ContainsKey("frames") ? (float)metrics["frames"].AsInt32() : 0.0f;
		float distance = metrics.ContainsKey("distance") ? Mathf.Abs(metrics["distance"].AsSingle()) : 0.0f;
		if (frames <= 0.0f || distance < 0.001f)
		{
			return 0.0f;
		}
		return speed * frames / distance * GROUND_RATE_CONSTANT / _body_scale();
	}

	/// <summary>
	/// 冰冻倍率（宿主还在才读，避免已释放对象）
	/// </summary>
	public float get_chill_factor()
	{
		return _battle != null ? _battle.get_walk_chill_factor() : 1.0f;
	}

	/// <summary>
	/// 「每 tick 走满 `mVelX`」这一支要不要吃寒冷减速
	///
	/// 原版 `UpdateZombieWalking()` 分两支写死：冰车 / 矿工钻地 / 海豚跃水 / 雪橇 / 撑杆跳腾空 /
	/// 潜水入水是 `aSpeed = mVelX`，**不乘 `CHILLED_SPEED_FACTOR`**（`Zombie.cpp:4697`）；只有
	/// 最后的默认支才乘（`4706`）。这里先只对冰车落实 —— 它是最容易被冰菇冻到的那只载具，
	/// 而且动画倍率同样不吃寒冷（`UpdateAnimSpeed()` 对没有 `_ground` 轨道的它什么都不做），
	/// 吃减速就会出现「车慢了、轮子照旧摆」的错位。
	/// </summary>
	public float _step_chill_factor()
	{
		if (_is_zamboni)
		{
			return 1.0f;
		}
		return get_chill_factor();
	}

	private void _ensure_metric_cache(StringName role)
	{
		if (_metric_ready && _metric_role == role)
		{
			return;
		}
		_metric_ready = true;
		_metric_role = role;
		GodotDictionary metrics = _battle != null ? _battle.get_ground_metrics(role) : new GodotDictionary();
		_has_ground = metrics.Count > 0;
		_metric_frames = metrics.ContainsKey("frames") ? (float)metrics["frames"].AsInt32() : 0.0f;
		_metric_distance = metrics.ContainsKey("distance") ? Mathf.Abs(metrics["distance"].AsSingle()) : 0.0f;
	}

	private float _take_step_cached(float delta, StringName role)
	{
		if (!_has_ground)
		{
			_last_ground_x = float.NaN;
			return speed * _step_chill_factor() * TICKS_PER_SECOND * delta;
		}
		float current = _anim.get_animator().get_ground_offset_x();
		float previous = _last_ground_x;
		_last_ground_x = current;
		if (float.IsNaN(current) || float.IsNaN(previous))
		{
			return 0.0f;
		}
		float step = current - previous;
		if (role == ZombieDef.ROLE_MOONWALK)
		{
			return step < 0.0f ? -step * _body_scale() : 0.0f;
		}
		return step > 0.0f ? step * _body_scale() : 0.0f;
	}

	public override void _Process(double delta)
	{
		if (passive || _battle == null || !_battle.can_walk())
		{
			// 站住 / 换动作：丢基准，下次起步不把这一段的位移算进来
			_last_ground_x = float.NaN;
			return;
		}
		float dt = (float)delta;
		StringName role = _battle.get_walk_role();
		_ensure_metric_cache(role);
		Vector2 position = _pose.Position;
		float new_x = position.X + _take_step_cached(dt, role) * _forward_sign();
		float new_y = position.Y;
		BattleMap map = _battle.get_battle_map();
		if (map != null)
		{
			float desired = map.get_zombie_y(new_x, _pose.get_lane());
			float max_step = MAX_Y_STEP_PER_TICK * TICKS_PER_SECOND * dt;
			new_y = Mathf.MoveToward(position.Y, desired, max_step);
		}
		if (new_x != position.X || new_y != position.Y)
		{
			_pose.Position = new Vector2(new_x, new_y);
		}
		_foot_dust(dt);
		// 倒着走（矿工出土 / 雪人逃跑）：朝右走出棋盘就消失（原版 `CheckForBoardEdge()`
		// 的 `if (IsWalkingBackwards() && mPosX > 850) DieNoLoot()`）
		if (_battle.is_walking_backwards())
		{
			if (new_x >= IZombieBattle.MIND_CONTROL_EXIT_X)
			{
				passive = true;
				_battle.disappear("walk_backwards_exit");
			}
			return;
		}
		// 被迷糊菇策反：朝右走出棋盘就消失（原版 `mMindControlled` 的右沿处理）
		if (_battle.is_mind_controlled())
		{
			if (new_x >= IZombieBattle.MIND_CONTROL_EXIT_X)
			{
				passive = true;
				_battle.leave_field();
			}
			return;
		}
		// 原版 `CheckForBoardEdge()` 的 `aEdgeX` 按类型取（普通 -100 / 撑杆 -150 / 冰车 -175 …），
		// 数值在 `ZombieDef.board_edge`
		float edge = _board_edge;
		if (new_x <= edge + HEADLESS_EDGE_MARGIN && !_battle.has_head())
		{
			_battle.take_body_damage(HEADLESS_EDGE_DAMAGE);
			if (!_battle.is_alive())
			{
				passive = true;
				return;
			}
		}
		if (new_x <= edge)
		{
			// 无头僵尸继续往左（上面每帧补 1800，正常一发就死），不会触发 `ZombiesWon()`
			if (!_battle.has_head())
			{
				return;
			}
			passive = true;
			_battle.on_reached_house();
		}
	}

	/// <summary>
	/// 本帧位移（px，正数 = 朝僵尸正前方）
	///
	/// 有 `_ground` 轨道：直接取这条轨迹这一帧的 x 变化（动画倍率、冰冻、起步顿挫都已经在里面）；
	/// 没有：退回原版 `aSpeed = mVelX`（冰冻 ×0.5）的匀速口径。
	/// </summary>
	public float _take_step(float delta)
	{
		StringName role = _battle != null ? _battle.get_walk_role() : "";
		_ensure_metric_cache(role);
		return _take_step_cached(delta, role);
	}

	/// <summary>
	/// 橄榄球僵尸的脚下扬尘（原版 `UpdateZombieWalking()` 里 `ShouldTriggerTimedEvent(0.03f)` /
	/// `(0.61f)` 两次）：走完一圈在 3% 和 61% 各撒一把 `PARTICLE_DUST_FOOT`
	/// </summary>
	public void _foot_dust(float delta)
	{
		if (!_is_football)
		{
			return;
		}
		if (_anim.get_animator() is not ZombieAnimator animator)
		{
			return;
		}
		float length = animator.get_current_animation_length();
		if (length <= 0.0f)
		{
			return;
		}
		float previous = _dust_cycle;
		_dust_cycle = Mathf.PosMod(_dust_cycle + delta, length);
		float t = _dust_cycle / length;
		if (_dust_cycle < previous)
		{
			_dust_first = false;
			_dust_second = false;
		}
		if (!_dust_first && t >= 0.03f)
		{
			_dust_first = true;
			_battle.spawn_foot_dust();
		}
		if (!_dust_second && t >= 0.61f)
		{
			_dust_second = true;
			_battle.spawn_foot_dust();
		}
	}

	/// <summary>
	/// 宿主当前缩放倍率（没有宿主按 1.0）
	/// </summary>
	public float _body_scale()
	{
		return _battle != null ? _battle.get_body_scale() : 1.0f;
	}

	/// <summary>
	/// 正前方在世界上是 +x 还是 -x：僵尸原画朝左（不镜像时前进方向是 -x），掉头后 Body 翻过来变 +x
	/// </summary>
	public float _forward_sign()
	{
		return _pose.get_facing() < 0 ? -1.0f : 1.0f;
	}

	/// <summary>
	/// 当前走路动作的 `_ground` 数据（宿主按角色缓存，角色切换 —— 撑杆跳落地 —— 自动换一份）
	/// </summary>
	public GodotDictionary _ground_metrics()
	{
		if (_battle == null)
		{
			return new GodotDictionary();
		}
		return _battle.get_ground_metrics(_battle.get_walk_role());
	}

	/// <summary>
	/// 屋顶斜坡上 y 要随 x 变（原版 `mPosY = GetPosYBasedOnRow(mRow)` 每帧追随）。
	/// 地图从僵尸的父层（Lawn）往上取，没有地图时保持出生点的 y。
	/// </summary>
	public void _follow_row_y(float delta)
	{
		BattleMap map = _battle != null ? _battle.get_battle_map() : null;
		if (map == null)
		{
			return;
		}
		Vector2 position = _pose.Position;
		float desired = map.get_zombie_y(position.X, _pose.get_lane());
		float step = MAX_Y_STEP_PER_TICK * TICKS_PER_SECOND * delta;
		float new_y = Mathf.MoveToward(position.Y, desired, step);
		if (new_y != position.Y)
		{
			_pose.Position = new Vector2(position.X, new_y);
		}
	}
}
