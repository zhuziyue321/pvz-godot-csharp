using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
///
/// 移植自 `src/core/battle/levels/puzzle_vasebreaker_03.gd`（`extends `）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PuzzleVasebreaker03 : ScaryPotterLevel
{
	public override void configure()
	{
				challenge_index = 37;
		stage_index = 2;
		display_name = "第3个花瓶";
	}
}
