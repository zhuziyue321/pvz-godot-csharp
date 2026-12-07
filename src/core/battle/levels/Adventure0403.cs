using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 4-3：后院·浓雾，10 波（原版第 33 关）。
///
/// 雾仍从第 5 列起。本关开始出**气球僵尸**（`pvz:balloon`，原版第 33 关起允许）：
/// 飞行段只吃 `DAMAGES_FLYING`（仙人掌高姿态的尖刺 / 三叶草 / 爆炸），豌豆直接穿过去；
/// 打爆 20 点飞行血后落地变普通僵尸。上一关奖励的仙人掌从本关开始进卡池。
///
/// 首通奖励是三叶草种子包（`LootAwards` 按第 33 关算，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_03.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0403 : BattleLevel
{
	public Adventure0403()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_03.gd:10");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_03.gd:20");
	}
}
