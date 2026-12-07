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
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:80");
	}

	/// <summary>
	/// 当前该播哪支走路动画（草地带海豚 / 骑海豚 / 落水后普通走）
	/// </summary>
	public StringName get_walk_role()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:87");
	}

	/// <summary>
	/// 当前攻击框（相对僵尸原点，宿主 `get_attack_rect()` 来取）
	///
	/// 跃起段宿主统一给 `(-40,0,100,115)`（原版 `GetZombieAttackRect()` 的腾空口径），
	/// 这里的 `ATTACK_JUMP` 只作为组件内部备用值。
	/// </summary>
	public Rect2 get_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:105");
	}

	/// <summary>
	/// 是否正在跃起（原版 `PHASE_DOLPHIN_JUMPING`）：宿主的攻击框在这一段换成腾空宽框
	/// </summary>
	public bool is_jumping()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:116");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:120");
	}

	/// <summary>
	/// 草地：走到入水窗口就跳（被策反 / 正在啃时不跳，原版 `!aBackwards` 的朝左口径）
	/// </summary>
	public void _process_walking()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:144");
	}

	/// <summary>
	/// 骑海豚：左沿出水，或者撞上第一株植物就跃过去
	/// </summary>
	public void _process_riding()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:160");
	}

	/// <summary>
	/// 水里走到左沿 → 出水：摘波纹、换 `walk`、重抽走速（原版 `PHASE_DOLPHIN_WALKING_WITHOUT_DOLPHIN`）
	/// </summary>
	public void _process_in_pool()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:183");
	}

	/// <summary>
	/// 出水：原版 `mAltitude = -40` 的躯体下沉本作不补，直接换回草地姿态
	/// </summary>
	public void _exit_pool()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:189");
	}

	/// <summary>
	/// 跳水 / 跃起的推进：按动画进度抬降画面，并在定时点撒水花 / 判高坚果
	/// </summary>
	public void _advance_anim(float delta, bool entering)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:200");
	}

	/// <summary>
	/// 跳水完成：前挪 70、进水、骑上海豚（原版 `mPosX -= 70` + `PHASE_DOLPHIN_RIDING`）
	/// </summary>
	public void _finish_enter()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:230");
	}

	/// <summary>
	/// 跃起完成：前挪 94、落水、换回水里走（原版 `mPosX -= 94` + `PHASE_DOLPHIN_WALKING_IN_POOL`）
	/// </summary>
	public void _finish_jump()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:244");
	}

	/// <summary>
	/// 撞高坚果：原地落到坚果前，不再往前跃（原版 `mPosX = aPlant-&gt;mX + 25`、`mAltitude = 30`）
	/// </summary>
	public void _land_on_blocker(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:255");
	}

	public void _play_splash(Vector2 offset)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:266");
	}

	public void _play_foley(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:270");
	}

	/// <summary>
	/// 找同行、与当前攻击框横向重叠 ≥ 20 的植物（与啃食 / 撑杆跳同一口径）
	/// </summary>
	public Plant _find_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:277");
	}

	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:293");
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _resolve_map()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_dolphin_component.gd:298");
	}
}
