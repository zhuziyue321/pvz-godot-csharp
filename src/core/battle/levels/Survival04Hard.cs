using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 生存 · 浓雾（困难）：10 面旗，每阶 20 波。
///
/// 移植自 `src/core/battle/levels/survival_04_hard.gd`（`extends SurvivalLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Survival04Hard : SurvivalLevel
{
	public Survival04Hard()
	{
				setup_survival((int)SurvivalProgress.Area.FOG, (int)SurvivalProgress.Difficulty.HARD);
	}
}
