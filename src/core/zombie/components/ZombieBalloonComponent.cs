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

	private Zombie _zombie = null;

	/// <summary>
	/// 气球的飞行血（原版 `mFlyingHealth`）
	/// </summary>
	private int _flying_health = FLYING_HEALTH;

	/// <summary>
	/// 贴地飞行（原版对战 `mAltitude = 0`）：飞过植物、不吃不啃，但高度 0 —— 谁都能打
	/// </summary>
	private bool _low_flight = false;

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

	/// <summary>
	/// 对战「越植物」档（原版 `UpdateZombieFlyer()` 的 `IsVSMode()` 分支）：贴地飞撞上植物就爬升
	/// </summary>
	private bool _vs_hover = false;

	/// <summary>爬满之后的悬停倒计时（秒）</summary>
	private float _hover_hold = 0.0f;

	/// <summary>对战里本档的速度（爬升时置 0、落地段恢复它）</summary>
	private float _vs_speed = VS_SPEED;

	/// <summary>这次爆气球是从多高开始掉的（悬停在 50 被打爆时比正常 25 高）</summary>
	private float _fall_from = FLY_HEIGHT;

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
		_apply_flight_pose();
		_zombie.set_eat_blocked(true);
		if (_zombie.eat != null)
		{
			_zombie.eat.target = null;
		}
		_zombie.play_balloon_fly();
	}

	/// <summary>
	/// 按「正常飞行 / 贴地飞行」两档摆姿态：画面高度、影子、受击框都跟着 `_height` 走。
	/// 贴地那档不抬画面（`set_airborne(false)`），受击 / 攻击框回到地面那一套。
	/// </summary>
	private void _apply_flight_pose()
	{
		_height = _low_flight ? 0.0f : FLY_HEIGHT;
		_fall_from = _height;
		_hover_hold = 0.0f;
		_zombie.set_airborne(!_low_flight);
		_zombie.set_visual_offset(-_height);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = _low_flight;
		}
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
					break;
				}
				if (_vs_hover)
				{
					_update_vs_hover(dt);
				}
				break;
			case Phase.POPPING:
				_timer -= dt;
				if (_timer <= 0.0f)
				{
					_phase = Phase.GROUND;
					_timer = FALL_SECONDS;
					_fall_from = Mathf.Max(_height, 0.0f);
					_zombie.set_airborne(false);
					_zombie.play_walk(0.0f);
				}
				break;
			case Phase.GROUND:
				if (_timer > 0.0f)
				{
					_timer = Mathf.Max(_timer - dt, 0.0f);
					_height = _fall_from * (_timer / FALL_SECONDS);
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
		Plant prey = _zombie.eat != null ? _zombie.eat._find_prey() : null;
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
				_zombie.set_visual_offset(-_height);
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
			_zombie.set_visual_offset(-_height);
			if (_height <= 0.0f)
			{
				_zombie.set_airborne(false);
				_zombie.set_walk_speed(_vs_speed);
			}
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
		if (_zombie.Position.X >= POOL_LAND_MAX_X)
		{
			return false;
		}
		return _is_pool_at(map, _zombie.Position.X + 75.0f)
			&& _is_pool_at(map, _zombie.Position.X + 45.0f);
	}

	/// <summary>某个 x 落在不在水道格里（列号反推：`BattleMap.LAWN_XMIN = 40`）</summary>
	private bool _is_pool_at(BattleMap map, float x)
	{
		int col = (int)Mathf.Floor((x - BattleMap.LAWN_XMIN) / map.cell_width);
		if (col < 0 || col >= BattleMap.COLUMNS)
		{
			return false;
		}
		return map.is_pool_cell(col, _zombie.lane);
	}

	/// <summary>从父链上找战斗地图；不在战场里返回 null</summary>
	public BattleMap _find_map()
	{
		Node node = _zombie.GetParent();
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
