using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 4-1：后院·浓雾，10 波（原版第 31 关，**浓雾第一关**）。
///
/// 场地仍是后院（6 行 / 第 3、4 行是水），叠一层逐格浓雾：本关雾从**第 6 列**起
/// （原版 `Board::LeftFogColumn()` 第 31 关 = 6），右侧 3 列全被雾团盖住。浓雾场
/// 按原版 `StageIsNight()` 算夜晚（`BattleScenes.FOG` 的 `is_day = false`）：天不掉阳光、
/// 蘑菇不睡觉。雾的逐格推进 / 路灯花清洞 / 三叶草吹散见 `docs/模块/迷雾.md`。
///
/// 本关没有新植物可用（路灯花是通关奖励），雾里只能靠眼力和火力硬顶；
/// 新僵尸是**小丑僵尸**（`pvz:jack_in_the_box`，原版第 31 关起允许）。
///
/// 首周目开场戴夫讲 3 句（原版 `CRAZY_DAVE_801`~`803`，文本照 `../Dream` 的
/// `data/dave/dialog/adventure_04_01_opening.tres`）。重打不再播。
/// 首通奖励是路灯花种子包（`LootAwards` 按第 31 关算，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_01.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0401 : BattleLevel
{
	/// <summary>
	/// 首周目开场 3 句（原版 `CRAZY_DAVE_801`~`803`）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你知道，他们曾叫我“迷雾男”。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"因为我曾停留在雾中并突然跳出来，吓呆了一大群人！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"噢，那都是过去的事了。" } },
	};

	public Adventure0401()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_01.gd:24");
	}

	/// <summary>
	/// 流程：戴夫开场（仅首周目）→ 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_01.gd:34");
	}
}
