using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-4：前院·白天，10 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 首周目地图：1-2 / 1-3 已经铺好上三行，本关把**剩下两行**铺满 ——
/// 原版先画固定的 `IMAGE_SOD3ROW`，再用正常底图 `IMAGE_BACKGROUND1`
/// 从草坪左沿（源 x=232）往右揭开，2 秒铺完（`DrawImageF` 的 level == 4 分支）。
///
/// 移植自 `src/core/battle/levels/adventure_01_04.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0104 : BattleLevel
{
	public Adventure0104()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_04.gd:12");
	}

	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_04.gd:23");
	}
}
