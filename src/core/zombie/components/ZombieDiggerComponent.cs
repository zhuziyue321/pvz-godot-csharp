using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 矿工僵尸：从右侧**地下**一路挖到草坪左边，钻出来愣一下，再掉头朝右、从背后啃植物。
///
/// 照原版 `Zombie::UpdateZombieDigger()`：
///   · `TUNNELING`：`x &lt; 10` 之前一直在地下（画面藏起来，只留 `DiggerTunnel` 泥土粒子），
///     走速 0.66~0.68，只吃 `DAMAGES_UNDERGROUND`；
///   · 到左边切 `RISING`（130 tick）：整体从地下 120 px 抬到地面，前 40 tick 露头、
///     `mPhaseCounter == 30` 播 `anim_landing`；出土段只吃 `DAMAGES_OFF_GROUND`；
///   · 落地后 `STUNNED`：播 `anim_dizzy` 转两圈；
///   · 再 `WALKING`：掉头朝右、速度固定 0.12（原版 `PickRandomSpeed()` 的矿工分支），
///     从背后啃植物。
///
/// 原版还有「磁力菇吸走镐子后原地发呆再空手爬出来」一段；本作磁力菇未移植，
/// 挖到一半被吸镐的分支先不做（记在 `docs/模块/迷雾僵尸.md`）。
///
/// 移植自 `src/core/zombie/components/zombie_digger_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieDiggerComponent : Node
{
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `mPhaseCounter = 130`
	/// </summary>
	public const float RISE_TICKS = 130.0f;

	/// <summary>
	/// 原版 `mAltitude` 从 -120 起（负 = 地下）
	/// </summary>
	public const float TUNNEL_DEPTH = 120.0f;

	/// <summary>
	/// 原版 `PHASE_DIGGER_WALKING` 的 `mVelX = 0.12`
	/// </summary>
	public const float WALK_SPEED = 0.12f;

	/// <summary>
	/// 出土前 40 tick 只露头（`min(mPhaseCounter, 40)`）
	/// </summary>
	public const float RISE_CLIP_EXTRA = 40.0f;

	/// <summary>
	/// 每隔多久撒一把泥土（纯表现）
	/// </summary>
	public const float DIRT_INTERVAL = 0.1f;

	public const string SOUND_DIG = "res://pak/sounds/digger_zombie.ogg";

	public const string SOUND_RISE = "res://pak/sounds/dirt_rise.ogg";

	public enum Phase
	{
		TUNNELING,
		RISING,
		STUNNED,
		WALKING,
	}

	private Zombie _zombie = null;

	private Phase _phase = Phase.TUNNELING;

	private float _rise_left = RISE_TICKS;

	private float _dirt_left = 0.0f;

	private float _stun_left = 0.0f;

	private bool _landing_played = false;

	private bool _started = false;

	public void setup(Zombie host)
	{
		_zombie = host;
	}

	/// <summary>
	/// 进树：藏起本体、切挖掘动画、开始放挖土音乐
	/// </summary>
	public void start()
	{
		if (_started)
		{
			return;
		}
		_started = true;
		_zombie.set_animator_hidden(true);
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = false;
		}
		_zombie.set_eat_blocked(true);
		if (_zombie.eat != null)
		{
			_zombie.eat.target = null;
		}
		if (_zombie.walk != null)
		{
			_zombie.walk.passive = true;
		}
		_zombie.play_digger_dig();
		_play(SOUND_DIG);
	}

	public bool is_underground()
	{
		return _phase == Phase.TUNNELING;
	}

	public bool is_rising_phase()
	{
		return _phase == Phase.RISING;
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
			case Phase.TUNNELING:
				_advance_tunnel(dt);
				break;
			case Phase.RISING:
				_advance_rise(dt);
				break;
			case Phase.STUNNED:
				_stun_left -= dt;
				if (_stun_left <= 0.0f)
				{
					_begin_walking();
				}
				break;
			default:
				break;
		}
	}

	/// <summary>
	/// 地下推进：手动按走速挪（挖掘动画没有可用的 `_ground` 位移）
	/// </summary>
	public void _advance_tunnel(float delta)
	{
		float speed = _zombie.walk != null ? _zombie.walk.speed : 0.66f;
		_zombie.Position = new Vector2(
			_zombie.Position.X - speed * TICKS_PER_SECOND * _zombie.get_chill_speed_factor() * delta,
			_zombie.Position.Y);
		_dirt_left -= delta;
		if (_dirt_left <= 0.0f)
		{
			_dirt_left = DIRT_INTERVAL;
			ZombieParticles.digger_tunnel(_zombie);
		}
		if (_zombie.Position.X < 10.0f)
		{
			_begin_rise();
		}
	}

	/// <summary>
	/// 到左边：露头，播 `anim_drill` + `DiggerRise` 泥土
	/// </summary>
	public void _begin_rise()
	{
		_phase = Phase.RISING;
		_rise_left = RISE_TICKS;
		_landing_played = false;
		_zombie.set_animator_hidden(false);
		_zombie.set_visual_offset(TUNNEL_DEPTH);
		_zombie.play_digger_drill();
		ZombieParticles.digger_rise(_zombie);
		_play(SOUND_RISE);
	}

	/// <summary>
	/// 出土：-120 → 20（缓出）→ 0（缓入）；前 40 tick 裁掉地下那截
	/// </summary>
	public void _advance_rise(float delta)
	{
		_rise_left = Mathf.Max(_rise_left - delta * TICKS_PER_SECOND, 0.0f);
		float altitude = _rise_altitude();
		_zombie.set_visual_offset(-altitude);
		_zombie.set_ground_clip(Mathf.Min(_rise_left, RISE_CLIP_EXTRA));
		if (!_landing_played && _rise_left <= 30.0f)
		{
			_landing_played = true;
			_zombie.play_digger_landing();
		}
		if (_rise_left <= 0.0f)
		{
			_begin_stun();
		}
	}

	public float _rise_altitude()
	{
		if (_rise_left > 40.0f)
		{
			float t = Mathf.Clamp((RISE_TICKS - _rise_left) / (RISE_TICKS - 40.0f), 0.0f, 1.0f);
			float eased = 1.0f - (1.0f - t) * (1.0f - t);
			return Mathf.Lerp(-TUNNEL_DEPTH, 20.0f, eased);
		}
		float drop = Mathf.Clamp((30.0f - _rise_left) / 30.0f, 0.0f, 1.0f);
		return Mathf.Lerp(20.0f, 0.0f, drop * drop);
	}

	/// <summary>
	/// 落地发呆：播 `anim_dizzy`，两圈后起身
	/// </summary>
	public void _begin_stun()
	{
		_phase = Phase.STUNNED;
		_zombie.set_visual_offset(0.0f);
		_zombie.clear_ground_clip();
		_zombie.set_motion_hold(true);
		_stun_left = _zombie.play_digger_dizzy() * 2.0f;
		if (_stun_left <= 0.0f)
		{
			_stun_left = 2.0f;
		}
	}

	/// <summary>
	/// 起身：掉头朝右、慢速走、可以啃植物
	/// </summary>
	public void _begin_walking()
	{
		_phase = Phase.WALKING;
		_zombie.clear_ground_clip();
		_zombie.set_visual_offset(0.0f);
		_zombie.set_motion_hold(false);
		_zombie.set_eat_blocked(false);
		_zombie.set_walking_backwards(true);
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(WALK_SPEED);
			_zombie.walk.passive = false;
		}
		if (_zombie.shadow != null)
		{
			_zombie.shadow.Visible = true;
		}
		_zombie.play_walk(0.0f);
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
			Log.Warn($"矿工僵尸：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}
}
