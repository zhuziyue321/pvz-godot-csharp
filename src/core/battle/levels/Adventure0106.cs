using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-6：前院·白天，10 波；撑杆跳僵尸第一次登场（`first_wave = 5` 起可抽，
/// 出怪表按「中间波」在第 6 波固定放一只）。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
/// 流程写在本文件（首周目没有选卡，改走「设置卡槽」；重打 / 二周目才弹选卡界面）。
///
/// 移植自 `src/core/battle/levels/adventure_01_06.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0106 : BattleLevel
{
	public Adventure0106()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_06.gd:9");
	}

	/// <summary>
	/// 流程：预览僵尸 → 设置卡槽（首周目没有选卡）→ 小推车 → 准备安放植物 → 开战 → 结算
	/// （本关没有专属演出；要加教程 / 演出 / 改节奏，就在这几步中间插）
	/// 这份脚本就是首周目那套 —— 一周目 / 二周目不共用关卡脚本，二周目另有一份。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_06.gd:24");
	}
}
