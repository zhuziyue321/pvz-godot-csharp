using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 3-5：后院·泳池，20 波；**小僵尸关**（原版 `LawnApp::IsLittleTroubleLevel()`
/// 的冒险分支 = `mLevel == 25`，和迷你游戏「小小大僵尸」同一套玩法）。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `IsLittleTroubleLevel()` 分支
/// + `Board.cpp`（迷你游戏那份写在 `minigame_10_little_trouble.gd`，两关差异只有三处：
/// 波数 20 / 二周目 +10、有戴夫开场、通关掉火爆辣椒）：
///   · 出怪点数 ×4（`PickZombieWaves()` 的 `aZombiePoints *= 4`）；
///   · 首波 2 秒（`Challenge::StartLevel()` 的 `mZombieCountDown = 200`）、
///     非旗帜波间隔写死 750 tick = 7.5 秒（`Board::UpdateZombieSpawning()`，无随机）；
///   · 传送带（`HasConveyorBeltSeedBank()` 含本关）：睡莲 25 / 坚果 15 / 豌豆 25 / 樱桃 35，
///     开转 2 秒来第一张（`mConveyorBeltCounter = 200`），之后按张数 4 / 4.25 / 5 / 10 秒补；
///   · 不选卡、不花阳光、不掉天降阳光、不播「准备-安放-植物」；
///   · 全关僵尸缩到 0.5：本体 / 头盔 / 护盾血量 ÷4、走路动画帧率翻倍、掉钱只有 1/4。
///
/// 首周目开场戴夫讲 3 句（原版 `CutScene.cpp:897` 的 `mCrazyDaveDialogStart = 701`，
/// 文本照 `../Dream/data/strings/lawn_strings.txt` 的 `[CRAZY_DAVE_701~703]`）。重打不再播。
/// 允许出怪照原版 `Challenge.cpp` 的 `mZombieAllowed`：普通 / 路障 / 橄榄球 / 潜水；
/// 旗帜只由旗帜波固定放，潜水只落水面行（`ZombiePoolComponent` 的泳姿）。
///
/// 一关一个脚本：改这一关的节奏只动本文件；二周目的波数换算在
/// `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 3-1~3-4 共用的泳池规则见 `docs/模块/关卡3-1~3-4.md`，小僵尸规则见
/// `docs/模块/迷你游戏-小小大僵尸.md` §冒险 3-5。
///
/// 移植自 `src/core/battle/levels/adventure_03_05.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0305 : BattleLevel
{
	/// <summary>
	/// 首周目开场 3 句（原版 3-5 开场：僵尸这回数量少但更难缠）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"僵尸的进攻计划其实是件有趣的事情。有时他们的数量会很少。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"很少但很卑鄙！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"防守好你的小腿吧！{SCREAM}" } },
	};

	public Adventure0305()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_05.gd:35");
	}

	/// <summary>
	/// 小僵尸关的波次口径：非旗帜波固定 7.5 秒（原版 `mZombieCountDown = 750`，无随机浮动）
	/// </summary>
	public override void configure_flow(BattleFlow flow, BattleSceneSetting scene, int round_index = 1, int base_wave_override = -1)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_05.gd:82");
	}

	/// <summary>
	/// 流程：戴夫开场（仅首周目）→ 预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 → 准备安放
	/// → 皮带开转 → 开战 → 结算
	///
	/// 不选卡，所以没有 `choose_card()`：卡槽按 `!ChooseSeedsOnCurrentLevel()` 落在镜头归位之后
	/// （与 1-10 / 迷你游戏「小小大僵尸」同口径）。皮带与第一波同一拍启动。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_05.gd:96");
	}
}
