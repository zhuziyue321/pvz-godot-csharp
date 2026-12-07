using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 等玩家做一个动作：捡卡 / 种植物 / 收阳光 / 攒够阳光 / 拿铲子 / 铲植物 / 铲光草坪 /
/// 等第一只僵尸出现。
///
/// 教程的「等玩家做什么」全写在这里，宿主只需要答得上当前的计数与阳光余额
/// （`battle_screen.get_tutorial_progress()`），事件不认识卡槽 / 草坪 / 阳光层，
/// 换关卡换宿主也能用。判定走轮询（0.25 秒一拍，与原版 100 tick 的粒度同量级），
/// 比逐个节点连信号稳：玩家手快「拿卡 → 种下」连着点完时也不会漏掉。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_wait_action.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventWaitAction : BattleTimelineEvent
{
	public enum Kind
	{
		TAKE_CARD,
		PLANT,
		COLLECT_SUN,
		SUN_ENOUGH,
		TAKE_SHOVEL,
		DIG_PLANT,
		DIG_ALL,
		ZOMBIE_APPEAR,
	}

	/// <summary>
	/// 等哪一种动作
	/// </summary>
	public Kind kind = Kind.PLANT;

	/// <summary>
	/// TAKE_CARD / PLANT / COLLECT_SUN / TAKE_SHOVEL / DIG_PLANT：要几个
	/// </summary>
	public int count = 1;

	/// <summary>
	/// TAKE_CARD / PLANT 限定植物 id；空 = 任意
	/// </summary>
	public StringName plant_id = "";

	/// <summary>
	/// SUN_ENOUGH：阳光要攒到多少
	/// </summary>
	public int sun_value = 100;

	/// <summary>
	/// 大于 0 时最多等这么久（超时放行，见 `wait_plant_timeout()`）
	/// </summary>
	public float timeout = 0.0f;

	/// <summary>
	/// 限时等待的结果：时限内做到 = true（`wait_plant_timeout()` 读它）
	/// </summary>
	public bool is_done = false;

	private int _baseline = 0;

	public override void run(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_wait_action.gd:30");
	}

	/// <summary>
	/// 读宿主的计数 / 余额；宿主已释放时当空表（协程醒来时它可能已经没了）
	///
	/// [param host] 故意**不标 `Node`**：已释放的实例进不了类型检查，只会在主循环里抛错（同基类 `_is_host_alive`）。
	/// </summary>
	public GodotDictionary _read(Variant host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_wait_action.gd:45");
	}

	public bool _satisfied(Variant host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/timeline/events/battle_event_wait_action.gd:52");
	}
}
