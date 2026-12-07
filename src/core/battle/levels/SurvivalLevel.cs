using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 生存模式关卡基类：**5 场地 × 3 难度 = 15 关共用这一套流程**。
///
/// 每个关卡脚本只有一行参数（见 `levels/survival_01_normal.gd` 这类），
/// 差异全部落在「场地 / 难度」两个字上，由本类展开：
///
///   · 场地 → 战斗场景（白天 / 黑夜 / 泳池 / 浓雾 / 屋顶）；
///   · 难度 → 每阶波数与要守住的旗数（普通 10 波 / 5 旗，困难 20 波 / 10 旗，无限 20 波 / 不封顶）。
///
/// 流程照原版 `Challenge::StartLevel()` 的生存分支：
///   预览 → 选卡 → 小推车 → 「准备安放」→ 开战 → 结算。
/// 旗与旗之间的「更多僵尸即将到来 → 重选卡 → 下一阶」不在关卡里写：
/// 由 `BattleFlowSurvival`（阶段推进）+ `BattleScreen.run_survival_stage_interlude()`
/// （过场与重选卡）一起完成，见 `模块/生存模式.md`。
///
/// 开局 50 阳光、天降阳光照场景：黑夜生存没有天空阳光（与冒险夜晚一致），
/// 屋顶生存没有预铺花盆、要自己带花盆（原版屋顶生存的口径）。
///
/// 移植自 `src/core/battle/levels/survival_level.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SurvivalLevel : BattleLevel
{
	/// <summary>
	/// 抽「本阶允许出怪」用的骰子：同一关从第 1 阶一路抽到最后一阶
	/// </summary>
	private RandomNumberGenerator _stage_rng;

	/// <summary>
	/// 关卡脚本 `_init()` 里的唯一一句话
	/// </summary>
	public void setup_survival(int area, int difficulty)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/survival_level.gd:25");
	}

	/// <summary>
	/// 生存关的允许出怪按阶算：build 第一阶的计划时也走这一支
	/// </summary>
	public override Godot.Collections.Array<StringName> get_allowed_zombies(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/survival_level.gd:46");
	}

	/// <summary>
	/// 第 [param stage] 阶（0 起）的允许出怪表
	/// </summary>
	public override Godot.Collections.Array<StringName> get_survival_allowed_zombies(ModRegistries registries, int stage)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/survival_level.gd:53");
	}

	/// <summary>
	/// 7 步流程（与冒险关同一套；生存的「多阶段」在开战事件里）
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/survival_level.gd:59");
	}
}
