using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 「标准流程」的公共底座：一整场战斗 = 入场 → 选卡 / 设卡槽 → 演出 → 开战 → 结算。
///
/// 与 `BattleFlow` 的分工：
///   · `BattleFlow`（父类）只管**战斗段**（波次 / 倒计时 / 胜负），进关时宿主按 `flow_id` 造一份；
///   · 本类在同一个实例上多给一个 `run_level()`：把 `BattleLevel` 的步骤按固定顺序串起来，
///     波数 / 出怪 / 卡组这些参数**全从关卡自己读**（JSON 关卡就是读那份 `level.json`）。
///
/// 为什么标准流程不写进关卡脚本：JSON 关卡没有脚本，`JsonBattleLevel.run_flow()` 只能委托给
/// `battle_flow` 表里登记的标准流程。三个子类各管一类关：
///   · `NormalBattleFlow`（`pvz:normal`）—— 普通战斗（原版常规关 / 自制关）；
///   · `PotBattleFlow`（`pvz:pot`）—— 砸罐子（花瓶终结者 / 冒险 4-5 那套罐子玩法）；
///   · `IzombieBattleFlow`（`pvz:izombie`）—— 我是僵尸（僵尸卡 / 脑子）。
///
/// 兼容：`pvz:adventure` 仍是纯战斗段（50 关脚本自己写 `run_flow()`），
/// `create_standard()` 只认这三个标准流程。
/// </summary>
public partial class StandardBattleFlow : BattleFlow
{
	/// <summary>
	/// 跑完整场：先注入宿主，再按本流程的固定顺序走 `run_steps()`
	///
	/// 取消（退出关卡 / 切场景）由 `BattleLevel._run_event()` 统一挡住，步骤里不用逐句判。
	/// </summary>
	public virtual async Task run_level(BattleLevel level, Node host)
	{
		if (level == null)
		{
			Log.Error("标准流程：收到空关卡，整场跳过");
			return;
		}
		level.bind_host(host);
		await run_steps(level, host);
	}

	/// <summary>
	/// 子类实现的一整场步骤（每一步都 await `BattleLevel` 的步骤方法）
	/// </summary>
	protected virtual Task run_steps(BattleLevel _level, Node _host)
	{
		return Task.CompletedTask;
	}

	/// <summary>
	/// 可选：开打前播一段戴夫台词（JSON 的 `dave_lines`；没有就跳过）
	/// </summary>
	protected static async Task play_dave_intro(BattleLevel level)
	{
		var lines = option_array(level.get_flow_options(), "dave_lines");
		if (lines.Count > 0)
			await level.dave_dialog(lines);
	}

	#region 读 JSON 可选参数

	/// <summary>读布尔（缺省 / 类型不对 → [param fallback]）</summary>
	protected static bool option_bool(GodotDictionary options, string key, bool fallback)
	{
		if (options == null || !options.TryGetValue(key, out var value))
			return fallback;
		return value.VariantType == Variant.Type.Bool ? value.AsBool() : fallback;
	}

	/// <summary>读秒数（Int / Float 都收）</summary>
	protected static float option_float(GodotDictionary options, string key, float fallback)
	{
		if (options == null || !options.TryGetValue(key, out var value))
			return fallback;
		if (value.VariantType == Variant.Type.Float || value.VariantType == Variant.Type.Int)
			return value.AsSingle();
		return fallback;
	}

	/// <summary>读数组（缺省 / 类型不对 → 空数组）</summary>
	protected static GodotArray option_array(GodotDictionary options, string key)
	{
		if (options == null || !options.TryGetValue(key, out var value))
			return new GodotArray();
		return value.VariantType == Variant.Type.Array ? value.AsGodotArray() : new GodotArray();
	}

	#endregion
}
