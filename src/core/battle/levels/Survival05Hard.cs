using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 生存 · 屋顶（困难）：10 面旗，每阶 20 波。
///
/// 移植自 `src/core/battle/levels/survival_05_hard.gd`（`extends SurvivalLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Survival05Hard : SurvivalLevel
{
	public Survival05Hard()
	{
				setup_survival((int)SurvivalProgress.Area.ROOF, (int)SurvivalProgress.Difficulty.HARD);
	}
}
