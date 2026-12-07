using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
///
/// 移植自 `src/core/battle/levels/puzzle_izombie_01.gd`（`extends `）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PuzzleIzombie01 : IzombieLevel
{
	public override void configure()
	{
				challenge_index = 45;
		stage_index = 0;
		display_name = "僵尸公敌";
	}
}
