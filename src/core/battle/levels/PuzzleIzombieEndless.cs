using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
///
/// 移植自 `src/core/battle/levels/puzzle_izombie_endless.gd`（`extends `）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PuzzleIzombieEndless : IzombieLevel
{
	public override void configure()
	{
				challenge_index = 54;
		display_name = "僵尸公敌(无限)";
		is_izombie_endless = true;
	}
}
