using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 2-5：前院·夜晚，**锤僵尸**（原版关号 15）。
///
/// 这一关不是普通波次关：原版 `LawnApp::IsWhackAZombieLevel()` 对「冒险模式 &amp;&amp; mLevel == 15」
/// 直接返回 true，整关换一套规则（`Challenge.cpp` 的 `WhackAZombieSpawning()`）：
///   · `PickZombieWaves()` 写死 `mNumWaves = 8`，这一支排在「二周目 +10」之前，二周目也是 8；
///   · 波 = 固定 20 秒窗口，没有旗帜波，也不按「本波打残」提前发波；
///   · 僵尸不从上场右沿走进来，而是从**墓碑里冒**出来，走路比普通关快（0.5 ~ 1+2t²）；
///   · 每波开头把墓碑补到至少 5 座；最后一波剩下的墓碑各冒一只路障 / 铁桶，上限 20；
///   · 空手点草坪 = 挥锤：普通一锤倒，路障 / 铁桶第一锤只碎头盔（原版扣 900）；
///   · 固定 3 格卡槽：土豆地雷 / 咬咬碑 / **樱桃炸弹**（冒险模式取樱桃炸弹，挑战模式才是冰川菇），
///     不选卡；开局 0 阳光、夜晚不掉天空阳光、没有铲子；
///   · 非滚动过场：一进关镜头就停在草坪，没有「看僵尸」那一段。
///
/// 开局 9 座墓碑来自原版 `Board::InitLevel()` 里 `mLevel == 15` 那一支
/// （`WhackAZombiePlaceGraves(9)`：第 4~9 列随机）。所以「2-5 是唯一没有墓碑的夜晚关」
/// 是旧口径，翻原版时看到的是 `AddGraveStones()` 的 `TOD_ASSERT()` 兜底，不是这一关的真相。
///
/// 放怪 / 补碑 / 锤击判定的实现与迷你游戏 15 共用一套（`WhackAZombieDirector` +
/// `HammerCursor`），细则记在 `docs/模块/打僵尸.md`；本文件只写这一关的参数与流程。
/// 首通奖励是魅惑菇（`LootAwards.award_seed_index(15)` = 12，不在本文件写死）。
///
/// 移植自 `src/core/battle/levels/adventure_02_05.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0205 : BattleLevel
{
	/// <summary>
	/// 首周目开场 6 句（原版 `CRAZY_DAVE_401` 起，`CutScene` 的 `mCrazyDaveDialogStart = 401`；
	/// 文本照 `../Dream` 的 `data/dave/dialog/adventure_02_05_opening.tres`：戴夫拿「打地鼠」作比）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你玩过“打僵尸”的游戏吗？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"这就像是玩打地鼠。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你看，那些毛茸茸的小老鼠是在你的草坪里打洞吗？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"耶，就像那样，但不是鼹鼠，而是僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"而且不是铁锹，是木槌。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"当然不是我，是你！" } },
	};

	public Adventure0205()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_05.gd:35");
	}

	/// <summary>
	/// 流程（原版这一关没有「看僵尸」和「选卡」，也没有「准备…安放…植物」）：
	/// 墓碑升起 → 卡槽落下 → 戴夫开场（仅首周目）→ 小推车 → 开打 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_02_05.gd:80");
	}
}
