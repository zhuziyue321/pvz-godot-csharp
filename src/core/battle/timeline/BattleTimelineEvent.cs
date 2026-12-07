using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 关卡流程里的**一个步骤**（Dream `ResourceLevelTimelineEvent` 的同构物，见 `../Dream/src/levels/core/level_timeline_event.gd`）。
///
/// 一种步骤 = 一个脚本：本类是基类，每个步骤继承它 ——
/// 脚本自己声明的字段就是本步骤的参数，脚本自己实现的 `run()` 就是本步骤的行为
/// （`await` 到完成条件才返回）。
///
/// 为什么不是「通用事件 + 事件类型枚举 + 执行器里 match 分发」：
///   那样加一种事件要同时动执行器 / 枚举 / 事件三处，而且所有事件的参数都堆在同一个对象上。
///   一种事件一个脚本后：加一种事件 = 新建一个脚本，参数只属于它自己。
///
/// 与 Dream 的差异：Dream 把事件做成 `Resource`（旧 `.tres` 关卡要序列化）；
/// 本作流程写在关卡脚本的 `run_flow()` 里，事件只在内存里活一次，用 `RefCounted` 就够。
///
/// **C# 的协程口径**：源版 `run(host) -&gt; void` 里含 `await`，是 GDScript 协程；
/// C# 只能用 `Task` 表达等待（D0 机械冻结写成 `void` 会让流程失去先后关系，已在交活 NOTES 说明）。
///
/// 移植自 `src/core/battle/timeline/battle_timeline_event.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleTimelineEvent : RefCounted
{
	/// <summary>
	/// 事件备注：只用于日志 / 调试，不参与运行
	/// </summary>
	public string note = "";

	/// <summary>
	/// 是否启用：关掉就等于把这一步从流程里摘掉
	/// </summary>
	public bool is_enabled = true;

	/// <summary>
	/// 轮询等待条件的间隔秒数（与 Dream 一致）
	/// </summary>
	public const float POLL_STEP = 0.25f;

	/// <summary>
	/// 执行本事件：子类重写；跑完（`await` 到自己的完成条件）才返回
	///
	/// 基类兜底只打一条 warn 再空转一拍，不让「忘了实现」变成整关流程卡死。
	/// </summary>
	public virtual async Task run(Node _host)
	{
		Log.Warn("战斗流程事件没有实现 run()：" + note);
		await wait_seconds(_host, 0.0f);
	}

	#region 等待工具（等一个条件的事件用）

	/// <summary>
	/// 等待秒数（走场景树计时器，游戏暂停时一起停）
	///
	/// `host` 故意**不标 `Node`**：协程醒来时宿主可能已被释放，`Variant` 里留的是「已释放实例」，
	/// 传给带类名的形参会直接抛 `previously freed is not a subclass of Node`，连判空都进不去。
	/// </summary>
	public async Task wait_seconds(Variant host, float seconds)
	{
		if (seconds <= 0.0f)
			return;
		// 流程跑到一半宿主被销毁（玩家退出关卡 / 探针结束本关）时别再往下等，
		// 否则协程醒来会访问已经释放的宿主
		if (!_is_host_alive(host))
			return;
		var node = host.AsGodotObject() as Node;
		if (node == null)
			return;
		var tree = node.GetTree();
		if (tree == null)
			return;
		await node.ToSignal(tree.CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
	}

	/// <summary>
	/// 轮询等待条件成立；timeout 大于 0 时最多等这么多秒（0 = 一直等）
	///
	/// `host` 同 `wait_seconds`：**不标 `Node`**，宿主被释放后协程醒来还要能把它传进来判空。
	/// </summary>
	public async Task wait_until(Variant host, Callable condition, float timeout = 0.0f)
	{
		var waited = 0.0f;
		while (true)
		{
			// 先判宿主再动它：宿主已被释放时不能再传给 `wait_seconds(node, ...)` 那类带类型形参
			if (!_is_host_alive(host))
				return;
			if (condition.Call().AsBool())
				return;
			if (timeout > 0.0f && waited >= timeout)
			{
				Log.Warn("战斗流程事件等待超时，继续下一个事件：" + note);
				return;
			}
			await wait_seconds(host, POLL_STEP);
			waited += POLL_STEP;
		}
	}

	#endregion

	/// <summary>
	/// 宿主是否还能用（流程协程醒来的第一件事一律先问这个）
	///
	/// 同上，形参不能标 `Node`：已释放的实例进不了类型检查，只会在主循环里抛错。
	/// </summary>
	public bool _is_host_alive(Variant host)
	{
		if (host.VariantType != Variant.Type.Object)
			return false;
		GodotObject obj;
		try
		{
			obj = host.AsGodotObject();
		}
		catch (Exception)
		{
			// 已释放的实例连取对象都会抛：当作宿主没了
			return false;
		}
		if (obj == null || !GodotObject.IsInstanceValid(obj))
			return false;
		return obj is Node node && node.IsInsideTree();
	}

	/// <summary>
	/// 宿主方法名 → 能不能调（C# 公开方法同样能被 `HasMethod` 看到，与源版 `has_method` 同义）
	/// </summary>
	public bool _host_has(Node host, StringName method)
	{
		return host != null && GodotObject.IsInstanceValid(host) && host.HasMethod(method);
	}
}
