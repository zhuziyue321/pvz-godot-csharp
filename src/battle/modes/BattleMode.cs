using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 「只有某些关 / 某个模式才成立」的机制的公共底座。
///
/// 判断标准（与 `docs/规范.md`「一关专属机制留在关卡脚本」同一条）：
/// 一段代码只有某一关或某个模式会走到、改它要先把那关读懂 —— 它就该住在自己的目录里，
/// 而不是躺在 `battle_screen` / `battle_manager` / `plant` / `zombie` 这些通用文件里长分支。
///
/// 分工：
///   · 宿主（`BattleScreen` 或 `BattleManager`）只负责**建节点** + 把管理器 / 关卡交给它；
///   · 模式自己跑自己的流程（开打、等条件、清场、判胜），自己建自己的表现件；
///   · 关卡脚本要调的东西，宿主留一行转发（那是「宿主 API」，不是模式实现）。
///
/// 共用件集中在这里：中止判定、等帧 / 等秒、提示条、戴夫台词、流程起停。
/// 各模式不要各写一份 `while ... await process_frame` 的样板。
///
/// 移植自 `src/battle/modes/battle_mode.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleMode : Node
{
	/// <summary>
	/// 战斗管理器（实体 / 地图 / 卡槽 / 出怪都从这里拿）
	/// </summary>
	public BattleManager manager = null;

	/// <summary>
	/// 本关定义（模式开关与配置都在它身上，模式自己读 `level.xxx`）
	/// </summary>
	public BattleLevel level = null;

	/// <summary>
	/// 宿主节点：`BattleScreen`（少数由管理器自建的模式没有宿主，见 `get_flow()`）
	/// </summary>
	public Node host = null;

	/// <summary>
	/// 装配：子类在 `setup()` 里调一次（宿主 / 管理器为空时打日志并返回 false）
	/// </summary>
	public virtual bool setup_mode(BattleManager battle_manager, BattleLevel level_def, Node host_node = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:26");
	}

	#region 共用查询

	/// <summary>
	/// 本场流程：有宿主问宿主，没有就用管理器自己那份
	/// </summary>
	public BattleFlow get_flow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:38");
	}

	/// <summary>
	/// 流程是不是还停在 IDLE（进关动画演完、还没开打）
	/// </summary>
	public bool flow_is_idle()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:45");
	}

	/// <summary>
	/// 流程是不是正在打
	/// </summary>
	public bool flow_is_running()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:51");
	}

	/// <summary>
	/// 流程是不是已经判负
	/// </summary>
	public bool flow_is_lost()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:57");
	}

	/// <summary>
	/// 本场是否该收手（离场 / 已判胜负 / 节点被释放）
	/// </summary>
	public bool is_battle_over()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:63");
	}

	public Node battlefield()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:72");
	}

	public int rows()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:76");
	}

	#endregion

	#region 共用动作

	/// <summary>
	/// 等一会儿；`process_always = false`：暂停菜单打开时这段流程跟着停
	/// </summary>
	public void wait(float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:83");
	}

	/// <summary>
	/// 逐帧轮询条件，超时返回 false（条件本身用 Callable，别在每种模式里各写一遍循环）
	/// </summary>
	public bool wait_until(Callable condition, float timeout_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:90");
	}

	/// <summary>
	/// 轮询到条件成立（没有超时，靠 `is_battle_over()` 兜底退出）
	/// </summary>
	public bool wait_frames_until(Callable condition)
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:104");
	}

	/// <summary>
	/// 教程提示条（原版 `MESSAGE_STYLE_HINT_FAST` 那一条）
	/// </summary>
	public void hint(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:109");
	}

	/// <summary>
	/// 戴夫台词（`process_always = false`，暂停时跟着停）
	/// </summary>
	public void dave(GodotArray lines)
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:115");
	}

	/// <summary>
	/// 还没开打就先开打（解谜 / 无尽模式自己起流程）
	/// </summary>
	public void start_flow_if_idle()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:121");
	}

	public void finish_flow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/modes/battle_mode.gd:126");
	}

	#endregion
}
