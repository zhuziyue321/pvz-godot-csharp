using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-2：前院·白天，6 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 首周目流程（照 Dream `adventure_01_02.gd` + 原版 `CutScene`）：
/// 展示僵尸 → 设置卡槽（首周目 1-2 不弹选卡）→ 铺三行草皮 → 小推车入场 → 放开操作
/// → 向日葵教程 → 开战 → 结算。
/// 教程整条写在 `_tutorial_flow()`（红线 7：一关专属机制留在关卡脚本）。
///
/// 移植自 `src/core/battle/levels/adventure_01_02.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0102 : BattleLevel
{
	/// <summary>
	/// 向日葵（本关教程主角；1-2 起解锁第二张卡）
	/// </summary>
	public static readonly StringName SUNFLOWER = "pvz:sunflower";

	public Adventure0102()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_02.gd:16");
	}

	/// <summary>
	/// 原版 1-2 首周目首波要等 50 秒（`ZOMBIE_COUNTDOWN * 2` = 5000 tick），二周目回到 18 秒。
	/// </summary>
	public override float get_first_wave_delay(int round_index = 1)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_02.gd:28");
	}

	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_02.gd:34");
	}

	/// <summary>
	/// 向日葵教程：顺序照搬原版 1-2（Dream `adventure_01_02.gd` 的 `_tutorial_flow`）
	///
	/// 开局 50 阳光刚好种第一棵；再掉两颗阳光种第二棵，第三棵靠向日葵自己产
	/// （教学排开战之前，天降阳光还没启动，所以这里手动补两颗）。
	/// </summary>
	public void _tutorial_flow()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_02.gd:85");
	}
}
