using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-3：前院·白天，8 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 首周目地图：1-2 已经把中间三行铺完，本关**没有铺草动画**（原版
/// `CutScene::StartLevelIntro()` 只给 1 / 2 / 4 关设 `mSodTime`），进关就是
/// 未铺草皮底图 + 三行草皮（`mSodPosition = 1000` 的静态画面）。
///
/// 本关没有任何特殊演出（无教程 / 无铺草 / 无戴夫）：流程就是「三步地图设置 + 标准七步」，
/// 不再拆到基类的公共串里 —— 每关的流程都在自己脚本里看得到。
///
/// 移植自 `src/core/battle/levels/adventure_01_03.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0103 : BattleLevel
{
	public Adventure0103()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_03.gd:15");
	}

	/// <summary>
	/// 首周目地图（原版 `mLevel == 3`）：未铺草皮底图 + 中间三行可种，
	/// 三层草皮进关就是满宽（`mSodTime = 0`）—— 没有 `reveal` 层，所以流程里不用 `roll_sod()`。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_03.gd:28");
	}
}
