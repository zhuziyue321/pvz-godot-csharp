using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 4-4：后院·浓雾，20 波（原版第 34 关）。
///
/// 雾仍从第 5 列起。两种空中 / 水面特化僵尸一起上：
///   · **海豚骑士**（`pvz:dolphin_rider`，原版第 34 关起允许）：骑海豚越过第一株植物后落水；
///   · **气球僵尸**（`pvz:balloon`）：飞行段只吃飞行伤害，打爆后落地。
/// 上一关奖励的三叶草从本关开始进卡池，能把气球和雾一起吹走。
///
/// 首通奖励是戴夫的玉米卷（`LootAwards` 按第 34 关算，结算后进商店扩充，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_04.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0404 : BattleLevel
{
	public Adventure0404()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_04.gd:11");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_04.gd:21");
	}
}
