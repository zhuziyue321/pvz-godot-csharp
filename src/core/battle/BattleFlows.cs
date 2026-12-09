using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 流程注册表：**两条表各管一层**，别再把「战斗段」和「整场标准流程」混在一张表里。
///
///   · `battle_flow` —— **战斗段执行器**（`BattleFlow` 的子类）：
///     只管开打之后的波次 / 倒计时 / 胜负。`pvz:adventure`（默认段）与
///     `pvz:survival`（多阶生存段）；入场 / 选卡 / 演出写在脚本关的 `run_flow()` 里。
///   · `level_flow` —— **整场标准流程**（`StandardBattleFlow` 的子类）：
///     在战斗段之上多一个 `run_level()`，把整场按固定顺序跑完。`pvz:normal` /
///     `pvz:pot` / `pvz:izombie`；JSON 关卡的 `flow` 只认这张表。
///
/// 取用：
///   · `create()` —— 只从 `battle_flow` 造战斗段（脚本关 / 默认段）；
///   · `create_standard()` —— 只从 `level_flow` 造整场流程（JSON 关卡）；
///   · `create_any()` —— 先查 `battle_flow`，再查 `level_flow`；宿主进关时用这条
///     （`entry["flow_id"]` 可能是任意一种）；
///   · `normalize_flow_id()` —— JSON 里可以写 `normal` / `pot` / `izombie` 这类短名。
///
/// 每次进关 `new()` 一份，互不污染状态；模组要换节奏注册 `battle_flow`，
/// 要换整场编排注册 `level_flow`。
///
/// 登记时机同场景表：`CoreBattleContent.register_all()`，在模组 `on_load()` 之前。
/// </summary>
public partial class BattleFlows : RefCounted
{
	/// <summary>
	/// 战斗段表：`{script, display_name}`，脚本必须是 `BattleFlow` 子类
	/// </summary>
	public static readonly StringName TABLE = "battle_flow";

	/// <summary>
	/// 整场流程表：`{script, display_name}`，脚本必须是 `StandardBattleFlow` 子类
	/// </summary>
	public static readonly StringName LEVEL_TABLE = "level_flow";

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
	/// 普通战斗的整场流程（JSON 关卡缺省用这一条）
	/// </summary>
	public static readonly StringName NORMAL = "pvz:normal";

	/// <summary>
	/// 砸罐子 / 花瓶终结者的整场流程
	/// </summary>
	public static readonly StringName POT = "pvz:pot";

	/// <summary>
	/// 我是僵尸的整场流程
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
	/// 把核心流程登记进两张表；返回成功条数（两张表加在一起）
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
		registries.define_schema(LEVEL_TABLE, EntrySchema.ForDictionary("level_flow",
			("script", Variant.Type.String), ("display_name", Variant.Type.String)));
		var registered = 0;
		registered += _register(registries, TABLE, ADVENTURE, ADVENTURE_SCRIPT, ADVENTURE_DISPLAY_NAME);
		registered += _register(registries, TABLE, SURVIVAL, SURVIVAL_SCRIPT, SURVIVAL_DISPLAY_NAME);
		registered += _register(registries, LEVEL_TABLE, NORMAL, NORMAL_SCRIPT, NORMAL_DISPLAY_NAME);
		registered += _register(registries, LEVEL_TABLE, POT, POT_SCRIPT, POT_DISPLAY_NAME);
		registered += _register(registries, LEVEL_TABLE, IZOMBIE, IZOMBIE_SCRIPT, IZOMBIE_DISPLAY_NAME);
		return registered;
	}

	private static int _register(ModRegistries registries, StringName table, StringName flow_id,
		string script_path, string display_name)
	{
		var entry = new GodotDictionary
		{
			{ "script", script_path },
			{ "display_name", display_name },
		};
		return registries.register(table, flow_id, entry) ? 1 : 0;
	}

	#endregion

	#region 取用

	/// <summary>
	/// `battle_flow` 里的登记内容（`{script, display_name}`）；没登记返回空字典
	/// </summary>
	public static GodotDictionary find_definition(ModRegistries registries, Variant flow_id = default)
	{
		// 默认值补回源版的 `ADVENTURE`（契约冻结把默认改成了 nil）
		if (flow_id.VariantType == Variant.Type.Nil)
			flow_id = ADVENTURE;
		return RegistryAccess.find_dictionary(registries, TABLE, flow_id, "BattleFlows");
	}

	/// <summary>
	/// `level_flow` 里的登记内容；没登记返回空字典
	/// </summary>
	public static GodotDictionary find_level_definition(ModRegistries registries, Variant flow_id)
	{
		return RegistryAccess.find_dictionary(registries, LEVEL_TABLE, flow_id, "BattleFlows");
	}

	/// <summary>
	/// 从 `battle_flow` 造一份战斗段；没登记 / 脚本坏 / 类型不对返回 null（已打日志）
	/// </summary>
	public static BattleFlow create(ModRegistries registries, Variant flow_id = default)
	{
		if (flow_id.VariantType == Variant.Type.Nil)
			flow_id = ADVENTURE;
		return _create_from_table(registries, TABLE, flow_id);
	}

	/// <summary>
	/// 宿主进关用：先查 `battle_flow`，没有再查 `level_flow`
	/// （`entry["flow_id"]` 可能是脚本关的段，也可能是 JSON 关的整场流程）
	/// </summary>
	public static BattleFlow create_any(ModRegistries registries, Variant flow_id = default)
	{
		if (flow_id.VariantType == Variant.Type.Nil)
			flow_id = ADVENTURE;
		if (find_definition(registries, flow_id).Count > 0)
			return _create_from_table(registries, TABLE, flow_id);
		if (find_level_definition(registries, flow_id).Count > 0)
			return _create_from_table(registries, LEVEL_TABLE, flow_id);
		Log.Error(string.Format("BattleFlows：两张流程表都没有登记 {0}", flow_id.ToString()));
		return null;
	}

	/// <summary>
	/// 从 `level_flow` 造一份**整场流程**（能跑整场）；不是标准流程返回 null（已打日志）
	/// </summary>
	public static StandardBattleFlow create_standard(ModRegistries registries, Variant flow_id = default)
	{
		var normalized = normalize_flow_id(flow_id);
		var flow = _create_from_table(registries, LEVEL_TABLE, normalized);
		if (flow is StandardBattleFlow standard)
			return standard;
		if (flow != null)
			Log.Error(string.Format("BattleFlows：流程 {0} 不是标准流程（没有 run_level）", normalized.ToString()));
		return null;
	}

	/// <summary>
	/// 这一条是不是整场流程（登记在 `level_flow`，能跑整场而不只是战斗段）
	/// </summary>
	public static bool is_standard(ModRegistries registries, Variant flow_id)
	{
		return find_level_definition(registries, normalize_flow_id(flow_id)).Count > 0;
	}

	private static BattleFlow _create_from_table(ModRegistries registries, StringName table, Variant flow_id)
	{
		var definition = RegistryAccess.find_dictionary(registries, table, flow_id, "BattleFlows");
		if (definition.Count == 0)
		{
			Log.Error(string.Format("BattleFlows：{0} 表里没有登记流程 {1}", table.ToString(), flow_id.ToString()));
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
