using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
///
/// 移植自 `src/core/battle/levels/puzzle_izombie_07.gd`（`extends `）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PuzzleIzombie07 : IzombieLevel
{
	public override void configure()
	{
				challenge_index = 51;
		stage_index = 6;
		display_name = "太空舞步";
	}
}
