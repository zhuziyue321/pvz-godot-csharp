using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 5-10：屋顶·夜，**最终 boss 关**（原版僵王博士战）。
///
/// 本关不选卡、不花阳光、不掉天降阳光，走传送带：
/// 花盆 55 / 西瓜投手 10 / 火爆辣椒 12 / 卷心菜投手 10 / 玉米投手 5 / 寒冰菇 8
/// （原版 `Challenge::GetChallengeDefinition()` 的 `IsFinalBossLevel()` 分支）。
/// 开局皮带上就有 4 张（卷心菜 / 辣椒 / 卷心菜 / 寒冰菇，原版 `Challenge::StartLevel()` 塞的），
/// 之后每 3.5 秒（400 tick × 0.875）来一张；出卡间隔倍率 0.875（原版
/// `Challenge::UpdateConveyorBelt()` 的 `aConveyorSpeedMultiplier = 0.875`）。
///
/// 僵尸全部由僵王投放，没有自然波次 / 旗帜波：`is_final_boss` 会把流程那几支关掉，
/// 开战那一刻 `battle_event_start_battle` 调宿主 `spawn_final_boss()`。
/// 胜负只看僵王：头收回 + 死亡动画播完 → `BattleManager` 转发 `notify_defeated()` → 判胜。
///
/// 首通奖励是银向日葵（`LootAwards` 按第 50 关算，不写 `complete_loot`）。
/// 机制与差异见 `docs/模块/关卡5-10.md`。
///
/// 移植自 `src/core/battle/levels/adventure_05_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0510 : BattleLevel
{
	/// <summary>
	/// 第 9 列（下标 8）禁种：原版 `Challenge::GetPlantingRestriction()` 对
	/// `IsFinalBossLevel() &amp;&amp; theGridX &gt;= 8` 返回 `PLANTING_NOT_HERE`，给僵王脚下留空
	/// </summary>
	public const int LAST_PLANTABLE_COLUMN = 7;

	/// <summary>
	/// 第 9 列禁种时弹的字幕（原版那一支原样是 `[PLANTING_NOT_HERE]`，不另给建议）
	/// </summary>
	public const string BOSS_FEET_ADVICE = "僵王脚下种不了";

	/// <summary>
	/// 空盆少于这个数时三种投手掉价（原版 1955-2058：≤2 → ÷5、≤5 → ÷3）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> PULT_IDS = new Godot.Collections.Array<StringName> { "pvz:melon_pult", "pvz:cabbage_pult", "pvz:kernel_pult" };

	public Adventure0510()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_10.gd:28");
	}

	/// <summary>
	/// 流程：铺 4 列花盆 → 镜头归位 → 卡槽落下 → 小推车 → 准备安放植物 →
	/// 传送带开转 → 开战（僵王登场）→ 结算
	///
	/// 没有预览僵尸 / 选卡：本关一只都不自然出，僵王开战即出场。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_10.gd:74");
	}

	/// <summary>
	/// 僵王脚下（第 9 列）禁种（原版 `Challenge::GetPlantingRestriction()`）
	/// </summary>
	public override string get_cell_plant_reject_reason(PlantDef _def, int _lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_10.gd:87");
	}

	/// <summary>
	/// 传送带权重：照原版 `Challenge::UpdateConveyorBelt()` 的 `IsFinalBossLevel()` 分支
	///
	///   1. 花盆随「场上 + 带上」的总数线性衰减：`TodAnimateCurve(0, 35, total, 55, 1)`；
	///   2. 花盆按 `TodAnimateCurve` 算完后，砸车相位（`PHASE_BOSS_DROP_RV`）直接顶到 500；
	///   3. 三种投手：空盆 ≤ 2 → ÷5、≤ 5 → ÷3（没盆可种，投手再刷也没用）；
	///   4. 通用传送带规则：带上同款 ≥ 4 → 1、≥ 3 → 5、与上一张相同 → ÷2。
	/// </summary>
	public override int conveyor_weight_for(StringName card_id, int weight, SeedBank bank, Node battlefield)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_10.gd:99");
	}

	/// <summary>
	/// 场上某种植物的存活数（原版 `CountPlantByType()`）
	/// </summary>
	public int _count_plants(BattleManager manager, StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_10.gd:131");
	}
}
