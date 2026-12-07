using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 迷你游戏「坚果保龄球2」（原版 `GAMEMODE_CHALLENGE_WALLNUT_BOWLING_2`，挑战表下标 32）
///
/// 与迷你游戏 01 的差别全在 `Challenge.cpp` 的 `IsWallnutBowlingLevel()` 分支里：
///   · 30 波（原版 `mNumWaves = 30`，01 是 20）；
///   · 出怪表多两种：铁网门（`ZOMBIE_DOOR`）、舞王（`ZOMBIE_DANCER`）；
///   · 传送带卡池多一张**巨型坚果**（原版权重 坚果 85 / 爆炸 15 / 巨型 15）——
///     巨型坚果 2 倍体型 2 倍速，撞谁都是 1800 一次碾过去，而且不换行（见 `BowlingNut`）；
///   · 其余照旧：白天前院、首波 2 秒、点数 ×4、不掉天降阳光、没有铲子、旗帜波后 45 秒。
///
/// 点击草坪不是种植：`BowlingMode.launch()` 会在点击的那一行放出一颗
/// `BowlingNut`，沿行向右滚，撞到僵尸后向相邻行弹开（规则见 `docs/模块/坚果保龄球.md`）。
///
/// 移植自 `src/core/battle/levels/minigame_02_bowling2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame02Bowling2 : BattleLevel
{
	public Minigame02Bowling2()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_02_bowling2.gd:15");
	}

	/// <summary>
	/// 入场：与迷你游戏 01 同一条非滚动过场，只是出怪与卡池不同。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_02_bowling2.gd:56");
	}

	public bool _is_flow_cancelled()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_02_bowling2.gd:76");
	}
}
