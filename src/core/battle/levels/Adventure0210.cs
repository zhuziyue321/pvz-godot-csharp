using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 2-10：前院·夜晚，20 波；**迷你 boss 关**（原版 `LawnApp::IsMiniBossLevel()`：
/// 冒险 10 / 20 / 30 / 40，二周目不加波，波数一直是 20）。
///
/// 本关是夜晚的**传送带关**（原版 `Board::HasConveyorBeltSeedBank()` 含迷你 boss）：
/// 不选卡、不花阳光、不掉天降阳光，皮带按权重抽 7 种夜晚植物；
/// 出怪点数照迷你 boss 乘 3（`ZombieWaves.MINI_BOSS_MULTIPLIER`），首波 1 秒就来。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 20 关允许表：普通 / 旗帜 / 路障 / 铁网门 / 橄榄球 / 舞王（伴舞权重 0）；
/// 铁桶 / 报纸 / 撑杆跳在 20 关都是 0。
/// 墓碑 13 座：3 列 1、4 列 2、5 列 2、6 列 2、7 列 3、8 列 3（原版 `mLevel &gt;= 20` 那一支）。
///
/// 移植自 `src/core/battle/levels/adventure_02_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0210 : BattleLevel
{
	public Adventure0210()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_10.gd:16");
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 立墓碑 → 卡槽落下 → 小推车 → 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 不选卡，所以没有 `choose_card()`：卡槽落到 6000 tick（镜头归位之后），
	/// 墓碑也在同一拍开始升（原版 `TimeGraveStoneStart`），两个都不阻塞。
	/// 归位走 `camera_back()`，落下走 `show_seed_bank()`（传送带不能用 `set_seed_bank()`）。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_10.gd:71");
	}
}
