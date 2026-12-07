using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 生存 · 泳池（无限）：不限旗数，每阶 20 波，记录最高旗数。
///
/// 移植自 `src/core/battle/levels/survival_03_endless.gd`（`extends SurvivalLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Survival03Endless : SurvivalLevel
{
	public Survival03Endless()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/survival_03_endless.gd:3");
	}
}
