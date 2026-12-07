using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 生存 · 泳池（普通）：5 面旗，每阶 10 波。
///
/// 移植自 `src/core/battle/levels/survival_03_normal.gd`（`extends SurvivalLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Survival03Normal : SurvivalLevel
{
	public Survival03Normal()
	{
				setup_survival((int)SurvivalProgress.Area.POOL, (int)SurvivalProgress.Difficulty.NORMAL);
	}
}
