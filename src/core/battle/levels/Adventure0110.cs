using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-10：前院·白天，20 波；**迷你 boss 关**（原版 `LawnApp::IsMiniBossLevel()`：
/// 冒险 10 / 20 / 30 / 40，二周目不按「不足 10 补 20、其余 +10」加波）。
///
/// 本关是冒险第一张**传送带关**（原版 `Board::HasConveyorBeltSeedBank()` 包含迷你 boss）：
/// 不选卡、不花阳光、不掉天降阳光，皮带按权重抽 7 种植物。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 移植自 `src/core/battle/levels/adventure_01_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0110 : BattleLevel
{
	public Adventure0110()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_10.gd:11");
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 → 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 不选卡，所以没有 `choose_card()`。原版对 `!ChooseSeedsOnCurrentLevel()` 的关卡把卡槽整段后移
	/// `aTimePrepareEnd`，落到 6000 tick —— 也就是**镜头归位之后**才落，不是选卡关的 4000；
	/// 归位走 `camera_back()`，落下走 `show_seed_bank()`（传送带不能用 `set_seed_bank()`）。
	/// 皮带与第一波同一拍启动（与 1-5 同口径）。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_10.gd:57");
	}
}
