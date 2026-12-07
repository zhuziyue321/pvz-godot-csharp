using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 迷你游戏「坚果保龄球」（原版 `GAMEMODE_CHALLENGE_WALLNUT_BOWLING`，挑战表第 1 关）
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `IsWallnutBowlingLevel` 分支：
///   · 白天前院、20 波、首波 2 秒、出怪点数 ×4；
///   · 不选卡、不播「准备…安放…植物」、镜头直接归位；
///   · 传送带卡槽：开局一张坚果，之后每 4 秒左右补一张（坚果 85% / 爆炸坚果 15%，上限 10 张）；
///   · 没有阳光掉落，也没有铲子；
///   · 允许的僵尸：普通 / 路障 / 铁桶 / 撑杆跳 / 读报（旗帜僵尸由旗帜波固定放）；
///   · 旗帜波之后 45 秒才来下一波（原版 `ZOMBIE_COUNTDOWN_BEFORE_FLAG`）。
///
/// 点击草坪不是种植：`BowlingMode.launch()` 会在点击的那一行放出一颗
/// `BowlingNut`，沿行向右滚，撞到僵尸后向相邻行弹开（规则见 `docs/模块/坚果保龄球.md`）。
///
/// 移植自 `src/core/battle/levels/minigame_01_bowling.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame01Bowling : BattleLevel
{
	public Minigame01Bowling()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_01_bowling.gd:16");
	}

	/// <summary>
	/// 入场：原版把这一关算作「非滚动过场」，镜头不右移看僵尸，直接开打。
	/// 传送带三步自己排：装配 → 整条落下 → 小推车 → 皮带开转 → 开战 → 奖杯。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_01_bowling.gd:55");
	}

	public bool _is_flow_cancelled()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_01_bowling.gd:75");
	}
}
