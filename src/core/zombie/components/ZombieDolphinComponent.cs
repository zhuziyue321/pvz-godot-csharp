using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 海豚骑士：照原版 `Zombie::UpdateZombieDolphinRider()` 的五段相位。
///
///   · WALKING：带着海豚在草地上走（`walkdolphin`），攻击框 `(30,0,30,115)`；
///     `700 &lt; x &lt;= 720` 且在水道行 → 跳水（`jumpinpool`，16fps），攻击框换 `(50,0,20,115)`，
///     0.56 处撒水花；
///   · ENTERING：跳完 `x -= 70`、进水、骑上海豚（`ride` 循环），攻击框 `(-29,0,70,115)`；
///     这一段原版**不重抽 `mVelX`**，沿用草地的 0.89~0.91；
///   · RIDING：一路忽略植物；`x &lt;= 10` 就从左沿出水（原版回 `PHASE_DOLPHIN_WALKING`，播 `walkdolphin`）；
///     否则碰到第一株植物 → 海豚跃起（`dolphinjump`，10fps），玉米加农炮用 1.0 的速度；
///   · JUMPING：腾空 1.2 秒（`DOLPHIN_JUMP_TIME = 120` tick），0.3 处撞高坚果 / 高位仙人掌就停下，
///     0.49 处落水撒花、速度归零；播完落回水里（`swim`）；
///   · IN_POOL：水里走到左沿 → 出水（`walk`，不带海豚）；被策反时反过来在 `x > 680` 出水。
///
/// 绘制补偿（原版 `GetDrawPos()` 的海豚分支，全部只有 `mImageOffset`，不进碰撞框）：
///   · RIDING `imageOffsetX += 70`（抵掉 `mPosX -= 70`）；
///   · IN_JUMP `imageOffsetX += 70 + mAltitude`；
///   · WALKING_IN_POOL `imageOffsetY += 50`（水里是「沉下去」的坐姿）。
///
/// 不在这里做：出水时 `mAltitude = -40` 的躯体下沉（本作只切走路，不补这段插值）、
/// 被缠绕水草抓住时的 `IsTangleKelpTarget()` 冻结（由水草组件直接拖走）、
/// 按相位选死亡动作（`dolphindeath` / `landdeath*` 这几支本套 pak 的 reanim 里就没有），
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
	/// 被策反 / 倒走时的右沿出水线（原版 `mX &gt; 680 &amp;&amp; aBackwards`）
	/// </summary>
	public const float EXIT_BACKWARDS_X = 680.0f;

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
	/// 撞高坚果后回弹的高度（原版 `mAltitude = 30`，之后 `HEIGHT_FALLING` 每 tick 落 1px）
	/// </summary>
	public const float BLOCK_ALTITUDE = 30.0f;

	/// <summary>
	/// 原版 `UpdateZombieFalling()` 的 `mAltitude--`：1px / tick
	/// </summary>
	public const float FALL_PIXELS_PER_SECOND = 100.0f;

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
	/// 起跳时 `mVelX = 0.5`；跃玉米加农炮时是 1.0（原版 `aPlant->mSeedType == SEED_COBCANNON ? 1 : 0.5f`）
	/// </summary>
	public const float JUMP_SPEED = 0.5f;

	public const float COB_JUMP_SPEED = 1.0f;

	/// <summary>
	/// 跃玉米加农炮的落点：原版 `mPosX -= mX - aPlant->mX + 56`，即落到炮左侧 56
	/// </summary>
	public const float COB_LAND_MARGIN = 56.0f;

	/// <summary>
	/// 原版 `PickRandomSpeed()` 的 `PHASE_DOLPHIN_WALKING_IN_POOL` 分支：水里固定 0.3
	/// </summary>
	public const float IN_POOL_SPEED = 0.3f;

	/// <summary>
	/// 水花落点与缩放（原版三处 `AddReanimation` 的坐标 / `OverrideScale(1.2f, 0.8f)`）
	/// </summary>
	public static readonly Vector2 ENTER_SPLASH_OFFSET = new Vector2(-83.0f, 73.0f);

	public static readonly Vector2 JUMP_SPLASH_OFFSET = new Vector2(-63.0f, 73.0f);

	public static readonly Vector2 POOL_SPLASH_SCALE = new Vector2(1.2f, 0.8f);

	/// <summary>
	/// 原版 `GetDrawPos()` 的海豚补偿：骑乘 +70X、水里 +50Y
	/// </summary>
	public const float RIDE_DRAW_OFFSET_X = 70.0f;

	public const float POOL_DRAW_OFFSET_Y = 50.0f;

	/// <summary>
	/// 跃不过去的植物：高坚果（原版 `SEED_TALLNUT`）；高位仙人掌走 `Plant.is_cactus_high()`
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> BLOCKER_IDS = new Godot.Collections.Array<StringName> { "pvz:tall_nut" };

	/// <summary>
	/// 玉米加农炮（原版 `SEED_COBCANNON`）
	/// </summary>
	public const string COB_CANNON_ID = "pvz:cob_cannon";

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
	///
	/// `ATTACK_JUMP` 同时也是入水相位的框：原版 `PHASE_DOLPHIN_INTO_POOL` 把它设成 `(50,0,20,115)`；
	/// 腾空那一瞬宿主会统一换成 `AIRBORNE_ATTACK_RECT`，这个值只是组件内的备用口径。
	/// </summary>
	public static readonly Rect2 ATTACK_WALK = new Rect2(30.0f, 0.0f, 30.0f, 115.0f);

	public static readonly Rect2 ATTACK_RIDE = new Rect2(-29.0f, 0.0f, 70.0f, 115.0f);

	public static readonly Rect2 ATTACK_JUMP = new Rect2(50.0f, 0.0f, 20.0f, 115.0f);

	private Zombie _zombie = null;

	private BattleMap _map = null;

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

	/// <summary>
	/// 撞坚果后还剩多少高度要落下来（原版 `mAltitude` 从 30 每 tick 减 1）
	/// </summary>
	private float _fall_left = 0.0f;

	/// <summary>
	/// 这次跃的是不是玉米加农炮，以及它的 x（原版落地时重新 `FindPlantTarget` 判 `SEED_COBCANNON`）
	/// </summary>
	private bool _jump_over_cob = false;

	private float _jump_cob_x = 0.0f;

	public void setup(Zombie host)
	{
		_zombie = host;
		if (host.definition == null || !host.definition.is_dolphin_rider())
		{
			SetProcess(false);
		}
	}

	/// <summary>
	/// 当前该播哪支走路动画（草地带海豚 / 骑海豚 / 水里游 / 落水后普通走）
	///
	/// 水里是 `swim`：原版 `StartWalkAnim()` 先命中 `mInPool &amp;&amp; TrackExists("anim_swim")`
	/// （7970-7993 行），排在海豚分支之前。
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
				return ZombieDef.ROLE_SWIM;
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
			case Phase.ENTERING:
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

	/// <summary>
	/// 在水面上（入水 / 骑海豚 / 腾空）：原版 `FindSquashTarget()` 把这三种相位当「跃起」，
	/// 窝瓜一类只看地面的索敌不把它算目标（`PHASE_DOLPHIN_INTO_POOL` / `_RIDING` / `_IN_JUMP`）。
	///
	/// 落在水里正常游的（`IN_POOL`）和跃完下水的（`WALKING_WITHOUT_DOLPHIN`）不算。
	/// </summary>
	public bool is_airborne()
	{
		return _phase == Phase.ENTERING || _phase == Phase.RIDING || _phase == Phase.JUMPING;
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
		BattleMap map = _resolve_map();
		if (map == null)
		{
			return;
		}
		if (!map.is_pool_stage() || !map.is_pool_row(_zombie.lane))
		{
			return;
		}
		switch (_phase)
		{
			case Phase.WALKING:
				_process_walking();
				break;
			case Phase.ENTERING:
				_advance_enter((float)delta);
				break;
			case Phase.RIDING:
				_process_riding();
				break;
			case Phase.JUMPING:
				_advance_jump((float)delta);
				break;
			case Phase.IN_POOL:
				_process_in_pool((float)delta);
				break;
			case Phase.WALKING_WITHOUT_DOLPHIN:
				break;
		}
	}

	/// <summary>
	/// 草地：走到入水窗口就跳（原版只排除 `aBackwards`，啃着也照跳）
	/// </summary>
	public void _process_walking()
	{
		if (_zombie.is_walking_backwards())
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
		// 原版 `PHASE_DOLPHIN_INTO_POOL` 也在 `CheckIfPreyCaught()` 的排除表里
		_zombie.set_eat_blocked(true);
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
			// 原版回 `PHASE_DOLPHIN_WALKING` 并播 `walkdolphin`（海豚又出现了）
			_exit_pool(true);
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
		_jump_over_cob = plant.id == COB_CANNON_ID;
		_jump_cob_x = plant.Position.X;
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(_jump_over_cob ? COB_JUMP_SPEED : JUMP_SPEED);
		}
		_phase = Phase.JUMPING;
		_block_checked = false;
		_splashed = false;
		_anim_length = _zombie.play_dolphin_jump();
		// 原版落地判据是 `aBodyReanim->mLoopCount > 0`（动画播完），不是 `mPhaseCounter`：
		// `DOLPHIN_JUMP_TIME = 120` tick 只管 `mAltitude` 的 0→10 那条曲线
		_anim_left = _anim_length;
		if (_anim_length <= 0.0f)
		{
			_finish_jump();
		}
	}

	/// <summary>
	/// 水里：先把撞坚果那 30px 落下来，再判出水
	///
	/// 原版 `HEIGHT_FALLING` 每 tick 落 1px，落到 0 才回 `HEIGHT_ZOMBIE_NORMAL`。
	/// 出水两侧：`x &lt;= 10` 朝左走、`x &gt; 680` 倒走（被策反）。
	/// </summary>
	public void _process_in_pool(float delta)
	{
		if (_fall_left > 0.0f)
		{
			_fall_left = Mathf.Max(_fall_left - FALL_PIXELS_PER_SECOND * delta, 0.0f);
			_zombie.set_visual_offset(-_fall_left);
		}
		float x = _zombie.Position.X;
		bool backwards = _zombie.is_walking_backwards();
		if ((x <= EXIT_X && !backwards) || (x > EXIT_BACKWARDS_X && backwards))
		{
			_exit_pool(false);
		}
	}

	/// <summary>
	/// 出水：摘波纹 / 换回走路 / 重抽走速（原版 `PHASE_DOLPHIN_WALKING[_WITHOUT_DOLPHIN]`）
	///
	/// 原版 `mAltitude = -40` 的躯体下沉本作不补，直接换回草地姿态；
	/// `PoolSplash(false)` 的水花与 `plant_water` 音效照做。
	/// </summary>
	public void _exit_pool(bool with_dolphin)
	{
		_phase = with_dolphin ? Phase.WALKING : Phase.WALKING_WITHOUT_DOLPHIN;
		_fall_left = 0.0f;
		_zombie.set_eat_blocked(false);
		_zombie.set_visual_offset(0.0f);
		_zombie.set_image_draw_offset(Vector2.Zero);
		_zombie.exit_pool();
		ZombiePoolSplash.spawn(_zombie, ZombiePoolComponent.SPLASH_OFFSET,
			ZombiePoolComponent.POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.FULL);
		_zombie.play_walk(0.0f);
		if (_zombie.walk != null)
		{
			_zombie.walk.roll_default_speed();
		}
	}

	/// <summary>
	/// 入水跳水的推进：0.56 撒水花，播完接骑海豚
	///
	/// 原版 `PHASE_DOLPHIN_INTO_POOL` **不写 `mAltitude`**（只有潜水那一支写），
	/// 所以这里也不给画面抬升。
	/// </summary>
	public void _advance_enter(float delta)
	{
		_anim_left = Mathf.Max(_anim_left - delta, 0.0f);
		float progress = 1.0f - _anim_left / Mathf.Max(_anim_length, 0.001f);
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
	}

	/// <summary>
	/// 跃起的推进：`mAltitude` 照 `DOLPHIN_JUMP_TIME`（1.2 秒）升到 10，定时点按动画进度算
	///
	/// 原版两个 `ShouldTriggerTimedEvent(0.3 / 0.49)` 是**动画时间归一化**的（`mAnimTime` 0~1），
	/// 所以 0.3 / 0.49 要落在整支 `anim_dolphinjump` 上，而不是 1.2 秒的相位计数上。
	/// </summary>
	public void _advance_jump(float delta)
	{
		_anim_left = Mathf.Max(_anim_left - delta, 0.0f);
		float progress = Mathf.Clamp(1.0f - _anim_left / Mathf.Max(_anim_length, 0.001f), 0.0f, 1.0f);
		float elapsed = Mathf.Max(_anim_length - _anim_left, 0.0f);
		float altitude = JUMP_ALTITUDE * Mathf.Clamp(elapsed / JUMP_SECONDS, 0.0f, 1.0f);
		_zombie.set_visual_offset(-altitude);
		// 原版 `theDrawPos.mImageOffsetX += 70 + mAltitude`
		_zombie.set_image_draw_offset(new Vector2(RIDE_DRAW_OFFSET_X + altitude, 0.0f));
		if (!_block_checked && progress >= BLOCK_PROGRESS)
		{
			_block_checked = true;
			Plant blocker = _find_target();
			if (_blocks_dolphin(blocker))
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
	///
	/// 画面上补 `imageOffsetX += 70`，否则挂上海豚这一帧整只会往左瞬移 70px。
	/// 速度**不重抽**：原版 `PHASE_DOLPHIN_RIDING` 不调 `PickRandomSpeed()`，沿用草地 0.89~0.91。
	/// </summary>
	public void _finish_enter()
	{
		_phase = Phase.RIDING;
		_zombie.Position = new Vector2(_zombie.Position.X - ENTER_SHIFT, _zombie.Position.Y);
		_zombie.set_visual_offset(0.0f);
		_zombie.set_image_draw_offset(new Vector2(RIDE_DRAW_OFFSET_X, 0.0f));
		_zombie.enter_pool(false);
		// 骑海豚这一段不吃植物：撞到第一株就跃过去（原版这一相位不跑 `CheckIfPreyCaught()`）
		_zombie.set_eat_blocked(true);
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 跃起完成：落水、换回水里游（原版 `PHASE_DOLPHIN_WALKING_IN_POOL`）
	///
	/// 落点：普通 `mPosX -= 94`；跃的是玉米加农炮时 `mPosX -= mX - aPlant->mX + 56`，
	/// 也就是落到炮左侧 56（`mPosX = aPlant->mX - 56`）。
	/// </summary>
	public void _finish_jump()
	{
		_phase = Phase.IN_POOL;
		float land_x = _jump_over_cob
			? _jump_cob_x - COB_LAND_MARGIN
			: _zombie.Position.X - JUMP_SHIFT;
		_zombie.Position = new Vector2(land_x, _zombie.Position.Y);
		_zombie.set_visual_offset(0.0f);
		_zombie.set_image_draw_offset(new Vector2(0.0f, POOL_DRAW_OFFSET_Y));
		_zombie.set_eat_blocked(false);
		// 原版撞坚果 / 落水都会走 StartWalkAnim → PickRandomSpeed() 的 ..._IN_POOL 分支
		_jump_over_cob = false;
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(IN_POOL_SPEED);
		}
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 撞高坚果 / 高位仙人掌：原地落到植物前，不再往前跃
	///
	/// 原版 `mPosX = aPlant->mX + 25`、`mAltitude = 30`、`HEIGHT_FALLING`、
	/// `mZombieRect = (20,0,42,115)`；这里给 30 的高度，之后每帧落 1px（`_process_in_pool`）。
	/// </summary>
	public void _land_on_blocker(Plant plant)
	{
		_phase = Phase.IN_POOL;
		_jump_over_cob = false;
		_zombie.Position = new Vector2(plant.Position.X + 25.0f, _zombie.Position.Y);
		_play_foley(BONK_FOLEY);
		ZombieParticles.tall_nut_block(_zombie, plant.Position + new Vector2(60.0f, -20.0f));
		_zombie.set_image_draw_offset(new Vector2(0.0f, POOL_DRAW_OFFSET_Y));
		_zombie.set_zombie_rect_override(new Rect2(20.0f, 0.0f, 42.0f, 115.0f));
		_zombie.set_eat_blocked(false);
		if (_zombie.walk != null)
		{
			_zombie.walk.set_speed(IN_POOL_SPEED);
		}
		_fall_left = BLOCK_ALTITUDE;
		_zombie.set_visual_offset(-_fall_left);
		_zombie.play_walk(0.0f);
	}

	/// <summary>
	/// 这株植物挡不挡海豚：高坚果（`SEED_TALLNUT`）或抬高的仙人掌（`STATE_CACTUS_HIGH`）
	/// </summary>
	public bool _blocks_dolphin(Plant plant)
	{
		if (plant == null)
		{
			return false;
		}
		return BLOCKER_IDS.Contains(plant.id) || plant.is_cactus_high();
	}

	/// <summary>
	/// 水花：原版这两处只有「水环 + 水滴」，没有 `PARTICLE_POOL_SPLASH`，所以用 `Burst.JUMP`
	/// </summary>
	public void _play_splash(Vector2 offset)
	{
		ZombiePoolSplash.spawn(_zombie, offset, POOL_SPLASH_SCALE, ZombiePoolSplash.Burst.JUMP);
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
	///
	/// 原版 `FindPlantTarget()` 开头 `if (mMindControlled) return nullptr`：被策反的海豚不跃植物。
	/// 攻击框一律问宿主（腾空段宿主给 `AIRBORNE_ATTACK_RECT`，与原版一致）。
	/// </summary>
	public Plant _find_target()
	{
		if (_zombie.is_mind_controlled())
		{
			return null;
		}
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 attack = _zombie.get_attack_rect();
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

	/// <summary>
	/// 从僵尸的父层（`Lawn`）往上取地图；取不到就每帧重试（入树顺序不保证）
	/// </summary>
	public BattleMap _resolve_map()
	{
		if (_map != null && GodotObject.IsInstanceValid(_map))
		{
			return _map;
		}
		Node lawn = _zombie.GetParent();
		Node candidate = lawn?.GetParent();
		_map = candidate as BattleMap;
		return _map;
	}
}
