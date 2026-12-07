using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 海豚骑士：照原版 `Zombie::UpdateZombieDolphinRider()` 的五段相位。
///
///   · WALKING：带着海豚在草地上走（`walkdolphin`），攻击框 `(30,0,30,115)`；
///     `700 &lt; x &lt;= 720` 且在水道行 → 跳水（`jumpinpool`，16fps），0.56 处撒水花；
///   · ENTERING：跳完 `x -= 70`、进水、骑上海豚（`ride` 循环），攻击框 `(-29,0,70,115)`；
///   · RIDING：一路忽略植物；`x &lt;= 10` 就从左沿出水（回到带海豚走路）；
///     否则碰到第一株植物 → 海豚跃起（`dolphinjump`，10fps）；
///   · JUMPING：腾空 1.2 秒（`DOLPHIN_JUMP_TIME = 120` tick），0.3 处撞高坚果就停下，
///     0.49 处落水撒花、速度归零；播完 `x -= 94` 落回水里（`walk`），攻击框收回草地值；
///   · IN_POOL：在水里走到左沿 → 出水（`walk`，不带海豚）。
///
/// 不在这里做：出水时 `mAltitude = -40` 的躯体下沉（本作只切走路，不补这段插值）、
/// 被缠绕水草抓住时的 `IsTangleKelpTarget()` 冻结（由水草组件直接拖走），
/// 差异见 `docs/模块/关卡3-6~3-9.md` §4。
///
/// 移植自 `src/core/zombie/components/zombie_dolphin_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieDolphinComponent : Node
{
	/// <summary>
	/// 原版 `mX &gt; 700 &amp;&amp; mX &lt;= 720` 的入水窗口
	/// </summary>
	public const float ENTER_MIN_X = 700.0f;

	public const float ENTER_X = 720.0f;

	/// <summary>
	/// 原版出水线（`mX &lt;= 10`）
	/// </summary>
	public const float EXIT_X = 10.0f;

	/// <summary>
	/// 入水后整体往前挪 70（原版 `mPosX -= 70`）
	/// </summary>
	public const float ENTER_SHIFT = 70.0f;

	/// <summary>
	/// 海豚跃完整体往前挪 94（原版 `mPosX -= 94`）
	/// </summary>
	public const float JUMP_SHIFT = 94.0f;

	/// <summary>
	/// 原版 `DOLPHIN_JUMP_TIME = 120` tick = 1.2 秒
	/// </summary>
	public const float JUMP_SECONDS = 1.2f;

	/// <summary>
	/// 腾空高度 10px（原版 `TodAnimateCurveFloat(..., 0, 10, LINEAR)`）
	/// </summary>
	public const float JUMP_ALTITUDE = 10.0f;

	/// <summary>
	/// 撞高坚果后回弹的高度（原版 `mAltitude = 30`）
	/// </summary>
	public const float BLOCK_ALTITUDE = 30.0f;

	/// <summary>
	/// 跳跃动画里的两个定时点：0.3 判高坚果、0.49 落水
	/// </summary>
	public const float BLOCK_PROGRESS = 0.3f;

	public const float SPLASH_PROGRESS = 0.49f;

	/// <summary>
	/// 入水动画的定时点：0.56 撒水花（原版 `ShouldTriggerTimedEvent(0.56f)`）
	/// </summary>
	public const float ENTER_SPLASH_PROGRESS = 0.56f;

	/// <summary>
	/// 起跳 / 落水时 `mVelX` 归零（原版 `mVelX = 0.0f`）；跃起瞬间是 0.5
	/// </summary>
	public const float JUMP_SPEED = 0.5f;

	/// <summary>
	/// 原版 `PickRandomSpeed()` 的 `PHASE_DOLPHIN_*_IN_POOL` 分支：水里固定 0.3
	/// </summary>
	public const float IN_POOL_SPEED = 0.3f;

	/// <summary>
	/// 水花落点与缩放（原版三处 `AddReanimation` 的坐标 / `OverrideScale(1.2f, 0.8f)`）
	/// </summary>
	public static readonly Vector2 ENTER_SPLASH_OFFSET = new Vector2(-83.0f, 73.0f);

	public static readonly Vector2 JUMP_SPLASH_OFFSET = new Vector2(-63.0f, 73.0f);

	public static readonly Vector2 POOL_SPLASH_SCALE = new Vector2(1.2f, 0.8f);

	/// <summary>
	/// 高坚果 / 巨型坚果：海豚跃不过去（原版 `SEED_TALLNUT` / `SEED_CACTUS_HIGH`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> BLOCKER_IDS = new Godot.Collections.Array<StringName> { "pvz:tall_nut", "pvz:giant_wall_nut" };

	/// <summary>
	/// 同行植物判定：与啃食同一个「横向重叠 ≥ 20」口径
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 音效
	/// </summary>
	public const string DOLPHIN_JUMP_FOLEY = "res://pak/sounds/dolphin_before_jumping.ogg";

	public const string BONK_FOLEY = "res://pak/sounds/bonk.ogg";

	/// <summary>
	/// 原版 `ZombiePhase` 的海豚段
	/// </summary>
	public enum Phase
	{
		WALKING,
		ENTERING,
		RIDING,
		JUMPING,
		IN_POOL,
		WALKING_WITHOUT_DOLPHIN,
	}

	/// <summary>
	/// 四个攻击框（原版按相位改 `mZombieAttackRect`）
	/// </summary>
	public static readonly Rect2 ATTACK_WALK = new Rect2(30.0f, 0.0f, 30.0f, 115.0f);

	public static readonly Rect2 ATTACK_RIDE = new Rect2(-29.0f, 0.0f, 70.0f, 115.0f);

	public static readonly Rect2 ATTACK_JUMP = new Rect2(50.0f, 0.0f, 20.0f, 115.0f);

	private Zombie _zombie = null;

	// 待核对：_map 的类型拿不准，暂用 Variant
	private Variant _map;

	private Phase _phase = Phase.WALKING;

	/// <summary>
	/// 跳水 / 跃起动画剩余秒数与总时长
	/// </summary>
	private float _anim_left = 0.0f;

	private float _anim_length = 0.0f;

	/// <summary>
	/// 这一段的定时点是否已经播过
	/// </summary>
	private bool _splashed = false;

	private bool _block_checked = false;

	public void setup(Zombie host)
	{
		_zombie = host;
		if (host.definition == null || !host.definition.is_dolphin_rider())
		{
			SetProcess(false);
		}
	}

	/// <summary>
	/// 当前该播哪支走路动画（草地带海豚 / 骑海豚 / 落水后普通走）
	/// </summary>
	public StringName get_walk_role()
	{
		switch (_phase)
		{
			case Phase.WALKING:
				return ZombieDef.ROLE_WALK_DOLPHIN;
			case Phase.RIDING:
				return ZombieDef.ROLE_RIDE;
			case Phase.IN_POOL:
				return ZombieDef.ROLE_WALK;
			case Phase.WALKING_WITHOUT_DOLPHIN:
				return ZombieDef.ROLE_WALK;
			default:
				return "";
		}
	}

	/// <summary>
	/// 当前攻击框（相对僵尸原点，宿主 `get_attack_rect()` 来取）
	///
	/// 跃起段宿主统一给 `(-40,0,100,115)`（原版 `GetZombieAttackRect()` 的腾空口径），
	/// 这里的 `ATTACK_JUMP` 只作为组件内部备用值。
	/// </summary>
	public Rect2 get_attack_rect()
	{
		switch (_phase)
		{
			case Phase.RIDING:
				return ATTACK_RIDE;
			case Phase.JUMPING:
				return ATTACK_JUMP;
			default:
				return ATTACK_WALK;
		}
	}

	/// <summary>
	/// 是否正在跃起（原版 `PHASE_DOLPHIN_JUMPING`）：宿主的攻击框在这一段换成腾空宽框
	/// </summary>
	public bool is_jumping()
	{
		return _phase == Phase.JUMPING;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		if (_zombie.state == Zombie.State.DIE || _zombie.state == Zombie.State.MOWERED)
		{
			return;
		}
		Variant map = _resolve_map();
		if (map.VariantType == Variant.Type.Nil)
		{
			return;
		}
		GodotObject map_obj = map.AsGodotObject();
		if (!map_obj.Call("is_pool_stage").AsBool()
			|| !map_obj.Call("is_pool_row", _zombie.lane).AsBool())
		{
			return;
		}
		switch (_phase)
		{
			case Phase.WALKING:
				_process_walking();
				break;
			case Phase.ENTERING:
				_advance_anim((float)delta, true);
				break;
			case Phase.RIDING:
				_process_riding();
				break;
			case Phase.JUMPING:
				_advance_anim((float)delta, false);
				break;
			case Phase.IN_POOL:
				_process_in_pool();
				break;
			case Phase.WALKING_WITHOUT_DOLPHIN:
				break;
		}
	}

	/// <summary>
	/// 草地：走到入水窗口就跳（被策反 / 正在啃时不跳，原版 `!aBackwards` 的朝左口径）
	/// </summary>
	public void _process_walking()
	{
		if (_zombie.is_mind_controlled() || _zombie.is_eating())
		{
			return;
		}
		float x = _zombie.Position.X;
		if (x <= ENTER_MIN_X || x > ENTER_X)
		{
			return;
		}
		_phase = Phase.ENTERING;
		_splashed = false;
		_anim_length = _zombie.play_pool_jump();
		_anim_left = _anim_length;
		// 原版入水这一段不改 `mVelX`（跳完在水里用 AnimSpeed 自己的值）
		if (_anim_length <= 0.0f)
		{
			_finish_enter();
		}
	}

	/// <summary>
	/// 骑海豚：左沿出水，或者撞上第一株植物就跃过去
	/// </summary>
	public void _process_riding()
	{
		if (_zombie.Position.X <= EXIT_X)
		{
			_exit_pool();
			return;
		}
		if (!_zombie.has_head())
		{
			return;
		}
		Plant plant = _find_target();
		if (plant == null)
		{
			return;
		}
		_play_foley(DOLPHIN_JUMP_FOLEY);
		_play_foley(Zombie.WATER_EXIT_SOUND);
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(JUMP_SPEED);
		}
		_phase = Phase.JUMPING;
		_block_checked = false;
		_splashed = false;
		_anim_length = _zombie.play_dolphin_jump();
		_anim_left = JUMP_SECONDS;
		if (_anim_length <= 0.0f)
		{
			_finish_jump();
		}
	}

	/// <summary>
	/// 水里走到左沿 → 出水：摘波纹、换 `walk`、重抽走速（原版 `PHASE_DOLPHIN_WALKING_WITHOUT_DOLPHIN`）
	/// </summary>
	public void _process_in_pool()
	{
		if (_zombie.facing < 0 && _zombie.Position.X <= EXIT_X)
		{
			_exit_pool();
		}
	}

	/// <summary>
	/// 出水：原版 `mAltitude = -40` 的躯体下沉本作不补，直接换回草地姿态
	/// </summary>
	public void _exit_pool()
	{
		_phase = Phase.WALKING_WITHOUT_DOLPHIN;
		_zombie.set_eat_blocked(false);
		_zombie.set_visual_offset(0.0f);
		_zombie.exit_pool(false);
		_zombie.play_walk(0.0f);
		if (_zombie.walk != null)
		{
			_zombie.walk.roll_default_speed();
		}
	}

	/// <summary>
	/// 跳水 / 跃起的推进：按动画进度抬降画面，并在定时点撒水花 / 判高坚果
	/// </summary>
	public void _advance_anim(float delta, bool entering)
	{
		_anim_left = Mathf.Max(_anim_left - delta, 0.0f);
		float progress = 1.0f - _anim_left / Mathf.Max(_anim_length, 0.001f);
		if (entering)
		{
			_zombie.set_visual_offset(Mathf.Lerp(0.0f, JUMP_ALTITUDE,
				Mathf.Clamp(progress, 0.0f, 1.0f)));
			if (!_splashed && progress >= ENTER_SPLASH_PROGRESS)
			{
				_splashed = true;
				_play_splash(ENTER_SPLASH_OFFSET);
				_play_foley(Zombie.WATER_ENTER_SOUND);
			}
			if (_anim_left <= 0.0f)
			{
				_finish_enter();
			}
			return;
		}
		_zombie.set_visual_offset(-JUMP_ALTITUDE * Mathf.Clamp(progress, 0.0f, 1.0f));
		if (!_block_checked && progress >= BLOCK_PROGRESS)
		{
			_block_checked = true;
			Plant blocker = _find_target();
			if (blocker != null && BLOCKER_IDS.Contains(blocker.id))
			{
				_land_on_blocker(blocker);
				return;
			}
		}
		if (!_splashed && progress >= SPLASH_PROGRESS)
		{
			_splashed = true;
			_play_splash(JUMP_SPLASH_OFFSET);
			_play_foley(Zombie.WATER_ENTER_SOUND);
			if (_zombie.walk != null)
			{
				_zombie.walk.set_speed(0.01f);
			}
		}
		if (_anim_left <= 0.0f)
		{
			_finish_jump();
		}
	}

	/// <summary>
	/// 跳水完成：前挪 70、进水、骑上海豚（原版 `mPosX -= 70` + `PHASE_DOLPHIN_RIDING`）
	/// </summary>
	public void _finish_enter()
	{
		_phase = Phase.RIDING;
		_zombie.Position = new Vector2(_zombie.Position.X - ENTER_SHIFT, _zombie.Position.Y);
		_zombie.set_visual_offset(0.0f);
		_zombie.enter_pool(false);
		// 原版水里这一段 `mVelX = 0.3`（`PickRandomSpeed()` 的 `..._IN_POOL` 分支）
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(IN_POOL_SPEED);
		}
		// 骑海豚这一段不吃植物：撞到第一株就跃过去（原版这一相位不跑 `CheckIfPreyCaught()`）
		_zombie.set_eat_blocked(true);
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 跃起完成：前挪 94、落水、换回水里走（原版 `mPosX -= 94` + `PHASE_DOLPHIN_WALKING_IN_POOL`）
	/// </summary>
	public void _finish_jump()
	{
		_phase = Phase.IN_POOL;
		_zombie.Position = new Vector2(_zombie.Position.X - JUMP_SHIFT, _zombie.Position.Y);
		_zombie.set_visual_offset(0.0f);
		_zombie.set_eat_blocked(false);
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(IN_POOL_SPEED);
		}
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 撞高坚果：原地落到坚果前，不再往前跃（原版 `mPosX = aPlant-&gt;mX + 25`、`mAltitude = 30`）
	/// </summary>
	public void _land_on_blocker(Plant plant)
	{
		_phase = Phase.IN_POOL;
		_zombie.Position = new Vector2(plant.Position.X + 25.0f, _zombie.Position.Y);
		_play_foley(BONK_FOLEY);
		ZombieParticles.tall_nut_block(_zombie, plant.Position + new Vector2(60.0f, -20.0f));
		_zombie.set_visual_offset(-BLOCK_ALTITUDE);
		_zombie.set_eat_blocked(false);
		_zombie.play_walk(0.0f);
	}

	public void _play_splash(Vector2 offset)
	{
		ZombiePoolSplash.spawn(_zombie, offset, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
	}

	public void _play_foley(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 找同行、与当前攻击框横向重叠 ≥ 20 的植物（与啃食 / 撑杆跳同一口径）
	/// </summary>
	public Plant _find_target()
	{
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 attack = get_attack_rect();
		var rect = new Rect2(_zombie.Position + attack.Position, attack.Size);
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive() || plant.lane != _zombie.lane)
			{
				continue;
			}
			if (!plant.can_be_eaten())
			{
				continue;
			}
			if (_rect_overlap(rect, plant.get_collision_rect()) >= MIN_OVERLAP)
			{
				return plant;
			}
		}
		return null;
	}

	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
			- Mathf.Max(a.Position.X, b.Position.X);
	}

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
}
