using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 3-10：后院·泳池，30 波；**迷你 boss 关**（原版 `LawnApp::IsMiniBossLevel()`：
/// 冒险 10 / 20 / 30 / 40，二周目不按「不足 10 补 20、其余 +10」加波）。
///
/// 本关是泳池篇的传送带关（原版 `Board::HasConveyorBeltSeedBank()` 含迷你 boss）：
/// 不选卡、不花阳光、不掉天降阳光，皮带按权重抽 8 种植物；出怪点数照迷你 boss 乘 3
/// （`ZombieWaves.MINI_BOSS_MULTIPLIER`），首波 1 秒就来。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 30 关允许表：普通 / 旗帜 / 路障 / 铁桶 / 潜水 / 冰车 / 雪橇车 / 海豚骑士
/// （撑杆跳在 30 关是 0）；冰车铺冰、雪橇脱轨、海豚跃植物的机制见
/// `docs/模块/关卡3-6~3-9.md`，本关自己的传送带与奖励见 `docs/模块/关卡3-10.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0310 : BattleLevel
{
	public Adventure0310()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_10.gd:16");
	}

	/// <summary>
	/// 流程：预览僵尸 → 卡槽落下 → 小推车 → 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 不选卡，所以没有 `choose_card()`；泳池白天关不挪镜头，卡槽直接落到 6000 tick 那一段
	/// （与 1-10 同口径），落下走 `show_seed_bank()`（传送带不能用 `set_seed_bank()`）。
	/// 皮带与第一波同一拍启动。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_10.gd:64");
	}
}
