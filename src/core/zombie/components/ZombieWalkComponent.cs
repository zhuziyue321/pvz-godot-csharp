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
	/// 原版 `GameConstants.h` 的 `BOARD_EDGE`：默认进屋线；特殊类型由 `ZombieDef.get_board_edge()` 覆盖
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

	private Zombie _zombie = null;

	/// <summary>
	/// 上一帧 `_ground` 轨道的 x（`NAN` = 还没取基准：刚切动作 / 站住 / 没有这条轨道）
	/// </summary>
	private float _last_ground_x = float.NaN;

	/// <summary>
	/// 绑定宿主并抽速度；`def` 为空时用原版兜底区间
	/// </summary>
	public void setup(Zombie host, ZombieDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:43");
	}

	/// <summary>
	/// 按原版 `PickRandomSpeed()` 的**默认分支**重抽速度（0.23~0.37）
	///
	/// 只给「出场之后要换速度段」的类型用：撑杆跳落地时 `StartWalkAnim()` 会再抽一次，
	/// 那之后它就是普通僵尸的走速，不再是起跳前的 0.66~0.68。
	/// </summary>
	public void roll_default_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:55");
	}

	/// <summary>
	/// 直接写速度（原版 `UpdateZombieSnorkel()` 进水后固定 `mVelX = 0.2`）
	/// </summary>
	public void set_speed(float value)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:60");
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
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:69");
	}

	/// <summary>
	/// 当前平均速度（px/s；冰冻减半 —— 原版 `mChilledCounter &gt; 0 ? 0.5 : 1.0`）
	/// </summary>
	public float get_speed_per_second()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:78");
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
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:87");
	}

	/// <summary>
	/// 冰冻倍率（宿主还在才读，避免已释放对象）
	/// </summary>
	public float get_chill_factor()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:97");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:101");
	}

	/// <summary>
	/// 本帧位移（px，正数 = 朝僵尸正前方）
	///
	/// 有 `_ground` 轨道：直接取这条轨迹这一帧的 x 变化（动画倍率、冰冻、起步顿挫都已经在里面）；
	/// 没有：退回原版 `aSpeed = mVelX`（冰冻 ×0.5）的匀速口径。
	/// </summary>
	public float _take_step(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:143");
	}

	/// <summary>
	/// 宿主当前缩放倍率（没有宿主按 1.0）
	/// </summary>
	public float _body_scale()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:161");
	}

	/// <summary>
	/// 正前方在世界上是 +x 还是 -x：僵尸原画朝左（不镜像时前进方向是 -x），掉头后 Body 翻过来变 +x
	/// </summary>
	public float _forward_sign()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:166");
	}

	/// <summary>
	/// 当前走路动作的 `_ground` 数据（宿主按角色缓存，角色切换 —— 撑杆跳落地 —— 自动换一份）
	/// </summary>
	public GodotDictionary _ground_metrics()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:171");
	}

	/// <summary>
	/// 屋顶斜坡上 y 要随 x 变（原版 `mPosY = GetPosYBasedOnRow(mRow)` 每帧追随）。
	/// 地图从僵尸的父层（Lawn）往上取，没有地图时保持出生点的 y。
	/// </summary>
	public void _follow_row_y(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_walk_component.gd:179");
	}
}
