using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
///
/// 移植自 `src/core/battle/levels/puzzle_izombie_09.gd`（`extends `）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PuzzleIzombie09 : IzombieLevel
{
	public override void configure()
	{
				challenge_index = 53;
		stage_index = 8;
		display_name = "大混战";
	}
}
