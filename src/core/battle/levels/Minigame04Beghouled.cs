using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
///
/// 移植自 `src/core/battle/levels/minigame_04_beghouled.gd`（`extends `）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame04Beghouled : BeghouledLevel
{
	public Minigame04Beghouled()
	{
				_configure_beghouled(false);
	}
}
