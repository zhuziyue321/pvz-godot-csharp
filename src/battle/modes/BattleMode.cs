using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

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
	/// 戴夫没被挂上来的最长等待（宿主 `play_dave_dialog` 提前返回时别把流程挂死）
	/// </summary>
	private const float _DAVE_SPAWN_TIMEOUT = 0.5f;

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
		if (battle_manager == null)
		{
			Log.Error($"{Name}：管理器为空，模式不可用");
			return false;
		}
		manager = battle_manager;
		level = level_def;
		host = host_node;
		return true;
	}

	#region 共用查询

	/// <summary>
	/// 本场流程：有宿主问宿主，没有就用管理器自己那份
	/// </summary>
	public BattleFlow get_flow()
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("get_battle_flow"))
		{
			return host.Call("get_battle_flow").As<BattleFlow>();
		}
		return manager != null ? manager.flow : null;
	}

	/// <summary>
	/// 流程是不是还停在 IDLE（进关动画演完、还没开打）
	/// </summary>
	public bool flow_is_idle()
	{
		var flow = get_flow();
		return flow != null && flow.phase == BattleFlow.Phase.IDLE;
	}

	/// <summary>
	/// 流程是不是正在打
	/// </summary>
	public bool flow_is_running()
	{
		var flow = get_flow();
		return flow != null && flow.is_running();
	}

	/// <summary>
	/// 流程是不是已经判负
	/// </summary>
	public bool flow_is_lost()
	{
		var flow = get_flow();
		return flow != null && flow.phase == BattleFlow.Phase.LOSE;
	}

	/// <summary>
	/// 本场是否该收手（离场 / 已判胜负 / 节点被释放）
	/// </summary>
	public bool is_battle_over()
	{
		if (!IsInstanceValid(this))
		{
			return true;
		}
		if (host != null && IsInstanceValid(host) && host.HasMethod("is_battle_over"))
		{
			return (bool)host.Call("is_battle_over");
		}
		return manager == null || !IsInstanceValid(manager)
			|| (manager.flow != null && manager.flow.phase == BattleFlow.Phase.LOSE);
	}

	public Node battlefield()
	{
		return manager != null ? manager.get_battlefield() : null;
	}

	public int rows()
	{
		return manager != null ? manager.get_row_count() : 0;
	}

	/// <summary>
	/// 本场地图（`BattleManager.map` 的只读捷径；管理器没装好时返回 null）
	/// </summary>
	public BattleMap map
	{
		get
		{
			return manager != null ? manager.map : null;
		}
	}

	#endregion

	#region 共用动作

	/// <summary>
	/// 等一会儿；`process_always = false`：暂停菜单打开时这段流程跟着停
	///
	/// 源版是协程（`await get_tree().create_timer(...).timeout`）；C# 侧改成 `Task`，
	/// 调用方写成 `await wait(1.0f)` 就与原版同语义。
	/// </summary>
	public async Task wait(float seconds)
	{
		if (seconds <= 0.0f)
		{
			return;
		}
		var tree = GetTree();
		if (tree == null)
		{
			return;
		}
		await ToSignal(tree.CreateTimer(seconds, false), SceneTreeTimer.SignalName.Timeout);
	}

	/// <summary>
	/// 逐帧轮询条件，超时返回 false（条件本身用 Callable，别在每种模式里各写一遍循环）
	/// </summary>
	public async Task<bool> wait_until(Callable condition, float timeout_seconds = 0.0f)
	{
		var tree = GetTree();
		if (tree == null)
		{
			return false;
		}
		var left = timeout_seconds;
		while (!(bool)condition.Call())
		{
			if (is_battle_over())
			{
				return false;
			}
			await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
			if (timeout_seconds > 0.0f)
			{
				left -= (float)GetProcessDeltaTime();
				if (left <= 0.0f)
				{
					return (bool)condition.Call();
				}
			}
		}
		return true;
	}

	/// <summary>
	/// 轮询到条件成立（没有超时，靠 `is_battle_over()` 兜底退出）
	/// </summary>
	public async Task<bool> wait_frames_until(Callable condition)
	{
		return await wait_until(condition, 0.0f);
	}

	/// <summary>
	/// 教程提示条（原版 `MESSAGE_STYLE_HINT_FAST` 那一条）
	/// </summary>
	public void hint(string text)
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("show_tutorial_hint_fast"))
		{
			host.Call("show_tutorial_hint_fast", text);
		}
	}

	/// <summary>
	/// 把一张「掉在草坪上的免费种子包」交给宿主挂到 UI 侧（种子雨 / 拉霸奖励 / 砸罐子共用）
	///
	/// 原版这类卡是 `COIN_USABLE_SEED_PACKET`，画在 `RENDER_LAYER_FOG, 0, 2`：压雾 / 暴雨 /
	/// 全部行实体，让给钱库与光标。本作雾（`WORLD_FOG`）与雨（`WORLD_STORM`）都在世界层，
	/// 所以统一走 `BattleScreen.add_lawn_packet()`（`UILayer/PacketLayer`，`RenderLayers.UI_PACKET`），
	/// **别各模式自己 `battlefield.AddChild()`**，否则浓雾 / 种子雨里会被天气盖住。
	///
	/// 位置仍写草坪坐标（层节点钉在棋盘原点）；返回 `false` 时调用方自己 `QueueFree()`。
	/// </summary>
	public bool add_lawn_packet(Control packet)
	{
		if (packet == null)
		{
			return false;
		}
		if (host == null || !IsInstanceValid(host) || !host.HasMethod("add_lawn_packet"))
		{
			Log.Error($"{Name}：宿主没有 add_lawn_packet，草坪种子包挂不上去");
			return false;
		}
		return (bool)host.Call("add_lawn_packet", packet);
	}

	/// <summary>
	/// 戴夫台词（`process_always = false`，暂停时跟着停）
	///
	/// 源版 `await host.play_dave_dialog(lines)` 是等戴夫离场；C# 侧宿主的
	/// `play_dave_dialog` 冻结成 `void`（协程实现），拿不到完成点，
	/// 这里按「宿主把 `CrazyDave` 挂上来 → 等它自己的 `finished`」接上同一段时序。
	/// </summary>
	public async Task dave(GodotArray lines)
	{
		if (host == null || !IsInstanceValid(host) || !host.HasMethod("play_dave_dialog"))
		{
			return;
		}
		var tree = GetTree();
		if (tree == null)
		{
			return;
		}
		host.Call("play_dave_dialog", lines);
		Node dave_node = null;
		var waited = 0.0f;
		while (waited < _DAVE_SPAWN_TIMEOUT)
		{
			dave_node = host.FindChild("CrazyDave", true, false);
			if (dave_node != null)
			{
				break;
			}
			await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
			if (!IsInstanceValid(host))
			{
				return;
			}
			waited += (float)GetProcessDeltaTime();
		}
		if (dave_node == null)
		{
			return;
		}
		await ToSignal(dave_node, BattleCrazyDave.SignalName.finished);
	}

	/// <summary>
	/// 还没开打就先开打（解谜 / 无尽模式自己起流程）
	/// </summary>
	public void start_flow_if_idle()
	{
		if (flow_is_idle())
		{
			get_flow().start_battle();
		}
	}

	public void finish_flow()
	{
		var flow = get_flow();
		if (flow != null)
		{
			flow.finish_battle();
		}
	}

	#endregion
}
