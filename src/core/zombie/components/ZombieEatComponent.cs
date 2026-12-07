using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸啃食组件：照原版 `Zombie::CheckIfPreyCaught()` / `EatPlant()` 每 4 tick 找一次
/// 同行植物，命中就咬 `DAMAGE_PER_EAT` 点（4 点 / 4 tick = 100 点/秒，300 血植物 3 秒吃完），
/// 并让宿主切到啃食动画（此时行走组件自动停住，见 `Zombie.can_walk()`）。
///
/// 目标从哪来：僵尸与植物都挂在战场层（`BattleMap.get_lawn()`）下，这里只在**自己的父节点**
/// 里找同行 `Plant`，不扫全场景、也不认识 `BattleManager`（业务层不反向依赖战斗管理器）。
/// 将来出怪 / 种植换了挂载结构，只需改 `_find_prey()` 一处。
///
/// 原版判定：僵尸攻击矩形（普通系在数据表里是 `Rect(20, 0, 50, 115)`，见
/// `ZombieData` / 原版 `LoadPlainZombieReanim()`）与植物矩形（原版 `GetPlantRect()` =
/// `Rect(mX+10, mY, 60, 80)`，格子左上为原点）**横向**重叠 ≥ 20 即咬；
/// 重叠只看 X（原版 `GetRectOverlap()` 不看 Y），所以这里比的是横轴交集。
///
/// 冰冻已接：`Zombie.get_chill_speed_factor()` 把两口间隔拉长一倍。
/// 咬合演出（音效 / 坚果碎屑 / 被啃闪白）照原版跟着**啃食动画**走，见 `ZombieChewEffect`。
/// 魅惑僵尸啃同类已接（`_find_zombie_prey()`）。
///
/// 移植自 `src/core/zombie/components/zombie_eat_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieEatComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率（100 tick/s）
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `TICKS_BETWEEN_EATS`：每 4 tick 咬一口
	/// </summary>
	public const int TICKS_BETWEEN_EATS = 4;

	/// <summary>
	/// 原版 `DAMAGE_PER_EAT`（数值恰好等于 `TICKS_BETWEEN_EATS`）
	/// </summary>
	public const int DAMAGE_PER_EAT = TICKS_BETWEEN_EATS;

	/// <summary>
	/// 两口之间的秒数
	/// </summary>
	public const float EAT_INTERVAL = (((float)TICKS_BETWEEN_EATS) / TICKS_PER_SECOND);

	/// <summary>
	/// 原版初始化器的 `mZombieAttackRect`（相对僵尸原点）；
	/// 普通系僵尸在 `LoadPlainZombieReanim()` 里改成 `(20,0,50,115)`，走数据表 `attack_rect`
	/// </summary>
	public static readonly Rect2 ATTACK_RECT = new Rect2(50.0f, 0.0f, 20.0f, 115.0f);

	/// <summary>
	/// 原版 `GetRectOverlap(...) &gt;= 20` 才算咬到
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 一帧最多补结算几口：卡顿（delta 变大）时不至于一口气咬穿整株
	/// </summary>
	public const int MAX_BITES_PER_FRAME = 4;

	/// <summary>
	/// 原版 `Zombie::Animate()` 的咬合时间点：啃食动画（`Zombie_eat`）一圈里
	/// `ShouldTriggerTimedEvent(0.14f / 0.68f)` 各触发一次 `AnimateChewSound()` + `AnimateChewEffect()`。
	/// 伤害仍每 4 tick 结一次 —— 音效 / 碎屑跟动画相位走，别挂到 `_bite()` 上。
	///
	/// 这是**普通僵尸**的两个点；撑杆跳的手臂长、动作慢，原版给它的是 0.38 / 0.80，
	/// 走数据表 `chew_phases`（见 `Zombie.get_chew_phases()`）。
	/// </summary>
	public static readonly Godot.Collections.Array<float> CHEW_EVENT_PHASES = new Godot.Collections.Array<float> { 0.14f, 0.68f };

	/// <summary>
	/// 相位一次跨过半圈 = 重播 / 卡顿，这一圈不补音（免得连响好几声）
	/// </summary>
	public const float CHEW_PHASE_MAX_STEP = 0.5f;

	/// <summary>
	/// 当前正在啃的植物（可能已被吃掉，下一次判定会刷掉）
	/// </summary>
	public Plant target = null;

	/// <summary>
	/// 被策反后正在啃的同类
	/// </summary>
	private Zombie _mind_target = null;

	private Zombie _zombie = null;

	/// <summary>
	/// 距离下一次判定还差多少秒
	/// </summary>
	private float _countdown = 0.0f;

	/// <summary>
	/// 上一帧在啃食动画里的归一化进度（&lt; 0 = 还没接到这一圈）
	/// </summary>
	private float _last_chew_phase = -1.0f;

	/// <summary>
	/// 绑定宿主。首帧就会判定一次（原版 `mZombieAge % 4 == 0` 在 age 0 即成立）
	/// </summary>
	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:59");
	}

	/// <summary>
	/// 冰封时完全不动（`get_chill_speed_factor()` 为 0）；被策反后改啃僵尸
	/// </summary>
	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:66");
	}

	#region 内部

	/// <summary>
	/// 咬一口：找目标 → 有就切啃食动画并结算伤害，没有就恢复走路
	///
	/// 返回 true = 这一口没咬，改成了爬梯（调用方要停止本帧后续补咬）
	/// </summary>
	public bool _bite()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:112");
	}

	/// <summary>
	/// 啃脑子的那一口：切啃食动画、扣 4 点；吃完播 gulp、断开目标
	///
	/// 返回 false = 正常结算（和啃植物同一个含义：调用方可以继续补咬）。
	/// </summary>
	public bool _bite_brain()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:157");
	}

	/// <summary>
	/// 啃食动画里的两个咬合点：跨过 0.14 / 0.68 就响一声（原版 `ShouldTriggerTimedEvent`）
	///
	/// 相位取「当前啃食动画的播放位置 / 动画长度」：冰冻改的是播放倍率，行进速度变了、
	/// 时间点不变，所以这里不用再乘冰冻系数。
	/// </summary>
	public void _advance_chew_events()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:175");
	}

	/// <summary>
	/// 换动作 / 停啃：下一圈从头记相位
	/// </summary>
	public void _reset_chew_phase()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:213");
	}

	/// <summary>
	/// 找同行、与攻击框重叠 ≥ 20 的植物（原版 `FindPlantTarget(ATTACKTYPE_CHEW)`）
	///
	/// 叠种（莲叶 / 咖啡豆）时先咬最上面那株（`stack_level` 最大）。
	/// </summary>
	public Plant _find_prey()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:220");
	}

	/// <summary>
	/// 被策反后啃僵尸（原版 `Zombie::EatZombie()`）：每 4 tick 一口、每口 4 点
	/// </summary>
	public void _process_mind_control(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:244");
	}

	/// <summary>
	/// 咬一口同类：有目标就切啃食动画，没目标回走路
	/// </summary>
	public void _bite_zombie()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:256");
	}

	/// <summary>
	/// 前方（朝右）最近的敌对僵尸
	/// </summary>
	public Zombie _find_zombie_prey()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:271");
	}

	/// <summary>
	/// 忘掉当前目标（被策反时清一次）
	/// </summary>
	public void forget_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:295");
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴的交集（可为负，Y 不参与）
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_eat_component.gd:302");
	}

	#endregion
}
