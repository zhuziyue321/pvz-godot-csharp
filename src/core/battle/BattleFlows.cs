using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `battle_flow` 注册表：**一条流程 = 一个可以开一场战斗的执行器**。
///
/// 表里有两种条目，形状都是 `{script, display_name}`（标准流程另带 `standard: true`）：
///   · **标准流程**（`pvz:normal` / `pvz:pot` / `pvz:izombie`）：`StandardBattleFlow` 的子类，
///     既是战斗段（波次 / 倒计时 / 胜负），又能 `run_level()` 把整场按固定顺序跑完。
///     JSON 关卡在 `level.json` 的 `flow` 里选一条，`JsonBattleLevel.run_flow()` 委托给它；
///   · **纯战斗段**（`pvz:adventure` / `pvz:survival`）：只有 `BattleFlow` 的波次逻辑，
///     入场 / 选卡 / 演出写在 50 关脚本自己的 `run_flow()` 里（历史口径，继续保留）。
///
/// 取用：
///   · `create()`  —— 按 id 造一份实例（宿主进关时造，给 `BattleLevel.configure_flow()`）；
///   · `create_standard()` —— 只取标准流程（拿不到 / 不是标准流程返回 null）；
///   · `normalize_flow_id()` —— JSON 里可以写 `normal` / `pot` / `izombie` 这类短名。
///
/// 每次进关 `new()` 一份，互不污染状态；模组要换节奏就注册自己的 `BattleFlow` 子类，
/// 要换整场编排就注册自己的 `StandardBattleFlow` 子类。
///
/// 登记时机同场景表：`CoreBattleContent.register_all()`，在模组 `on_load()` 之前。
/// </summary>
public partial class BattleFlows : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "battle_flow";

	#region 流程 id

	/// <summary>
	/// 冒险模式（纯战斗段；50 关脚本自己写 `run_flow()`，这是 `BattleLevel.DEFAULT_FLOW_ID`）
	/// </summary>
	public static readonly StringName ADVENTURE = "pvz:adventure";

	/// <summary>
	/// 生存模式（纯战斗段，多阶 / 旗间不结算，见 `BattleFlowSurvival`）
	/// </summary>
	public static readonly StringName SURVIVAL = "pvz:survival";

	/// <summary>
	/// 普通战斗的标准流程（JSON 关卡缺省用这一条）
	/// </summary>
	public static readonly StringName NORMAL = "pvz:normal";

	/// <summary>
	/// 砸罐子 / 花瓶终结者的标准流程
	/// </summary>
	public static readonly StringName POT = "pvz:pot";

	/// <summary>
	/// 我是僵尸的标准流程
	/// </summary>
	public static readonly StringName IZOMBIE = "pvz:izombie";

	#endregion

	#region 脚本路径 / 显示名

	public const string ADVENTURE_SCRIPT = "res://src/core/battle/BattleFlow.cs";

	public const string ADVENTURE_DISPLAY_NAME = "冒险模式";

	public const string SURVIVAL_SCRIPT = "res://src/core/battle/BattleFlowSurvival.cs";

	public const string SURVIVAL_DISPLAY_NAME = "生存模式";

	public const string NORMAL_SCRIPT = "res://src/core/battle/flows/NormalBattleFlow.cs";

	public const string NORMAL_DISPLAY_NAME = "普通战斗";

	public const string POT_SCRIPT = "res://src/core/battle/flows/PotBattleFlow.cs";

	public const string POT_DISPLAY_NAME = "砸罐子";

	public const string IZOMBIE_SCRIPT = "res://src/core/battle/flows/IzombieBattleFlow.cs";

	public const string IZOMBIE_DISPLAY_NAME = "我是僵尸";

	#endregion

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
		registries.define_schema(TABLE, EntrySchema.ForDictionary("battle_flow",
			("script", Variant.Type.String), ("display_name", Variant.Type.String)));
		var registered = 0;
		registered += _register(registries, ADVENTURE, ADVENTURE_SCRIPT, ADVENTURE_DISPLAY_NAME, false);
		registered += _register(registries, SURVIVAL, SURVIVAL_SCRIPT, SURVIVAL_DISPLAY_NAME, false);
		registered += _register(registries, NORMAL, NORMAL_SCRIPT, NORMAL_DISPLAY_NAME, true);
		registered += _register(registries, POT, POT_SCRIPT, POT_DISPLAY_NAME, true);
		registered += _register(registries, IZOMBIE, IZOMBIE_SCRIPT, IZOMBIE_DISPLAY_NAME, true);
		return registered;
	}

	private static int _register(ModRegistries registries, StringName flow_id, string script_path,
		string display_name, bool standard)
	{
		var entry = new GodotDictionary
		{
			{ "script", script_path },
			{ "display_name", display_name },
			{ "standard", standard },
		};
		return registries.register(TABLE, flow_id, entry) ? 1 : 0;
	}

	#endregion

	#region 取用

	/// <summary>
	/// 某条流程的登记内容（`{script, display_name, standard}`）；没登记返回空字典
	/// </summary>
	public static GodotDictionary find_definition(ModRegistries registries, Variant flow_id = default)
	{
		// 默认值补回源版的 `ADVENTURE`（契约冻结把默认改成了 nil）
		if (flow_id.VariantType == Variant.Type.Nil)
			flow_id = ADVENTURE;
		return RegistryAccess.find_dictionary(registries, TABLE, flow_id, "BattleFlows");
	}

	/// <summary>
	/// 按 id 造一份流程实例；没登记 / 脚本坏 / 类型不对返回 null（已打日志）
	/// </summary>
	public static BattleFlow create(ModRegistries registries, Variant flow_id = default)
	{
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
		// `Script` 的 C# 绑定没有 `New()`，走 `call("new")`（与源版 `script.new()` 同义）
		var instance = script.Call("new");
		var flow = instance.VariantType == Variant.Type.Nil ? null : instance.AsGodotObject() as BattleFlow;
		if (flow == null)
		{
			Log.Error(string.Format("BattleFlows：流程脚本不是 BattleFlow 子类（{0}）", script_path));
			return null;
		}
		return flow;
	}

	/// <summary>
	/// 按 id 造一份**标准流程**（能跑整场）；不是标准流程返回 null（已打日志）
	/// </summary>
	public static StandardBattleFlow create_standard(ModRegistries registries, Variant flow_id = default)
	{
		var normalized = normalize_flow_id(flow_id);
		var flow = create(registries, normalized);
		if (flow is StandardBattleFlow standard)
			return standard;
		if (flow != null)
			Log.Error(string.Format("BattleFlows：流程 {0} 不是标准流程（没有 run_level）", normalized.ToString()));
		return null;
	}

	/// <summary>
	/// 这一条是不是标准流程（能跑整场，不只是战斗段）
	/// </summary>
	public static bool is_standard(ModRegistries registries, Variant flow_id)
	{
		var definition = find_definition(registries, normalize_flow_id(flow_id));
		if (definition.Count == 0)
			return false;
		return definition.TryGetValue("standard", out var value) && value.AsBool();
	}

	/// <summary>
	/// JSON / 配置里的流程名归一成表 id：
	/// `normal` / `standard` / `battle` → `pvz:normal`；
	/// `pot` / `vasebreaker` / `scary_potter` → `pvz:pot`；
	/// `izombie` / `i_zombie` → `pvz:izombie`；带命名空间的 id 原样返回。
	/// 空值按 `pvz:normal`（JSON 关卡缺省是普通战斗）。
	/// </summary>
	public static StringName normalize_flow_id(Variant flow_id)
	{
		var text = flow_id.VariantType == Variant.Type.Nil ? "" : flow_id.AsString().StripEdges();
		if (text.Length == 0)
			return NORMAL;
		if (text.Contains(":"))
			return new StringName(text);
		switch (text.ToLowerInvariant())
		{
			case "normal":
			case "standard":
			case "battle":
				return NORMAL;
			case "pot":
			case "vasebreaker":
			case "vase_breaker":
			case "scary_potter":
				return POT;
			case "izombie":
			case "i_zombie":
				return IZOMBIE;
			case "adventure":
				return ADVENTURE;
			case "survival":
				return SURVIVAL;
			default:
				return new StringName(text);
		}
	}

	#endregion
}
