using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 3-7：后院·泳池，30 波。冰车 + 雪橇车 + 潜水僵尸混编。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 出怪表照原版 `gZombieAllowedLevels` 第 27 关：铁桶 / 潜水回归，冰车与雪橇车继续承压；
/// 铁桶与潜水都能进泳池，冰车只走陆地行（`ZombieWaves.can_enter_pool` 不含它）。
/// 机制细节与已知差异见 `docs/模块/关卡3-6~3-9.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_07.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0307 : BattleLevel
{
	public Adventure0307()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_07.gd:11");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// （本关没有专属演出；要加教程 / 演出 / 改节奏，就在这几步中间插）
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_07.gd:22");
	}
}
