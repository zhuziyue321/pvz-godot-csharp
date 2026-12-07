using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `battle_flow` 注册表：**战斗段执行器**的「id → 流程脚本」。
///
/// 流程编排写在关卡脚本的 `run_flow()` 里（`BattleLevel` + `timeline/`），本表登记的是
/// 「开打之后怎么数波次」那一段（`BattleFlow`：波次 / 倒计时 / 胜负），所以：
///   · 业务代码按 id 取（`create()`），每次进关 `new()` 一份新流程，互不污染状态；
///   · 模组要换掉整类关卡的节奏 → 注册自己的 `BattleFlow` 子类，关卡引用那个 id 即可。
///
/// 登记时机同场景表：`CoreBattleContent.register_all()`，在模组 `on_load()` 之前。
/// 取用：`BattleFlows.create(ModLoader.registries, BattleFlows.ADVENTURE)`。
///
/// 移植自 `src/core/battle/battle_flows.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleFlows : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "battle_flow";

	#region 核心流程 id

	/// <summary>
	/// 冒险模式（本作唯一实现；其它模式以后要么复用、要么注册自己的流程）
	/// </summary>
	public static readonly StringName ADVENTURE = "pvz:adventure";

	/// <summary>
	/// 生存模式（多阶 / 旗间不结算，见 `BattleFlowSurvival`）
	/// </summary>
	public static readonly StringName SURVIVAL = "pvz:survival";

	#endregion

	/// <summary>
	/// 核心流程的脚本路径（登记值里存它；取用走 AssetRegistry，不写裸 load）
	/// </summary>
	public const string ADVENTURE_SCRIPT = "res://src/core/battle/BattleFlow.cs";

	public const string ADVENTURE_DISPLAY_NAME = "冒险模式";

	public const string SURVIVAL_SCRIPT = "res://src/core/battle/BattleFlowSurvival.cs";

	public const string SURVIVAL_DISPLAY_NAME = "生存模式";

	#region 登记

	/// <summary>
	/// 把核心流程登记进 `battle_flow` 表；返回成功条数
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("BattleFlows：注册表集合不可用，流程登记被跳过");
			return 0;
		}
		var registered = 0;
		if (registries.register(TABLE, ADVENTURE, new GodotDictionary
		{
			{ "script", ADVENTURE_SCRIPT },
			{ "display_name", ADVENTURE_DISPLAY_NAME },
		}))
			registered += 1;
		if (registries.register(TABLE, SURVIVAL, new GodotDictionary
		{
			{ "script", SURVIVAL_SCRIPT },
			{ "display_name", SURVIVAL_DISPLAY_NAME },
		}))
			registered += 1;
		return registered;
	}

	#endregion

	#region 取用

	/// <summary>
	/// 某条流程的登记内容（`{script, display_name}`）；没登记返回空字典
	/// </summary>
	public static GodotDictionary find_definition(ModRegistries registries, Variant flow_id = default)
	{
		// 待核对：契约冻结把默认值从 `ADVENTURE` 变成了 `default`（nil），这里补回源版默认
		if (flow_id.VariantType == Variant.Type.Nil)
			flow_id = ADVENTURE;
		if (registries == null)
			return new GodotDictionary();
		var table = registries.get_registry(TABLE);
		if (table == null)
		{
			Log.Warn(string.Format("BattleFlows：`{0}` 表还不存在（核心内容没登记？）", TABLE.ToString()));
			return new GodotDictionary();
		}
		var entry = table.get_entry(flow_id);
		if (entry.VariantType == Variant.Type.Dictionary)
			return (entry.AsGodotDictionary()).Duplicate();
		return new GodotDictionary();
	}

	/// <summary>
	/// 按 id 造一份流程实例；没登记 / 脚本坏 / 类型不对返回 null（已打日志）
	/// </summary>
	public static BattleFlow create(ModRegistries registries, Variant flow_id = default)
	{
		// 待核对：契约冻结把默认值从 `ADVENTURE` 变成了 `default`（nil），这里补回源版默认
		if (flow_id.VariantType == Variant.Type.Nil)
			flow_id = ADVENTURE;
		var definition = find_definition(registries, flow_id);
		if (definition.Count == 0)
		{
			Log.Error(string.Format("BattleFlows：没有登记流程 {0}", flow_id.ToString()));
			return null;
		}
		var script_path = definition.TryGetValue("script", out var script_value) ? script_value.AsString() : "";
		if (string.IsNullOrEmpty(script_path))
		{
			Log.Error(string.Format("BattleFlows：流程 {0} 没写 script 路径", flow_id.ToString()));
			return null;
		}
		var script = AssetRegistry.get_resource(script_path) as Script;
		if (script == null)
		{
			Log.Error(string.Format("BattleFlows：流程脚本取不到（{0} → {1}）", flow_id.ToString(), script_path));
			return null;
		}
		// 待核对：`Script` 的 C# 绑定没有 `New()`，走 `call("new")`（与源版 `script.new()` 同义）
		var instance = script.Call("new");
		var flow = instance.VariantType == Variant.Type.Nil ? null : instance.AsGodotObject() as BattleFlow;
		if (flow == null)
		{
			Log.Error(string.Format("BattleFlows：流程脚本不是 BattleFlow 子类（{0}）", script_path));
			return null;
		}
		return flow;
	}

	#endregion
}
