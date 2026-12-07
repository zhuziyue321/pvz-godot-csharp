using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
///
/// 移植自 `src/core/battle/levels/puzzle_vasebreaker_endless.gd`（`extends `）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PuzzleVasebreakerEndless : ScaryPotterLevel
{
	public override void configure()
	{
				challenge_index = 44;
		display_name = "花瓶终结者(无限)";
		is_pot_endless = true;
	}
}
