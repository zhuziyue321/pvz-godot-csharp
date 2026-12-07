using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 4-10：后院·浓雾，20 波；**迷你 boss 关**（原版 `LawnApp::IsMiniBossLevel()`：
/// 冒险 10 / 20 / 30 / 40，二周目不按「不足 10 补 20、其余 +10」加波）。
///
/// 本关是浓雾篇的传送带关（原版 `Board::HasConveyorBeltSeedBank()` 含迷你 boss）：
/// 不选卡、不花阳光、不掉天降阳光，皮带按权重抽 8 种植物；出怪点数照迷你 boss 乘 3
/// （`ZombieWaves.MINI_BOSS_MULTIPLIER`），首波 1 秒就来。
///
/// 4-10 在原版同时是「暴雨夜」（`LawnApp::IsStormyNightLevel()` = 冒险 40 关）：
/// 平时整块草坪纯黑、打闪电的那一瞬才亮起来（`StormWeather`，见 `docs/模块/关卡4-10.md`）；
/// 二周目起中段还会夹带一只**雪人**客串（`decorate_wave()`，见 `docs/模块/迷雾僵尸.md` §6）。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 雾左沿 37~40 关都是第 4 列（`Board::LeftFogColumn()`），本关不写列号；
/// 小丑 / 气球 / 矿工 / 跳跳的机制见 `docs/模块/迷雾僵尸.md`。
///
/// 移植自 `src/core/battle/levels/adventure_04_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0410 : BattleLevel
{
	/// <summary>
	/// 雪人（原版只在 4-10 中段来一次）
	/// </summary>
	public static readonly StringName YETI_ID = "pvz:yeti";

	/// <summary>
	/// 本进程内雪人是否已经**真的进场**（原版 `LawnApp::mSawYeti`：会话级，重开游戏才复位；
	/// 同一局里重打 4-10 不会再见到第二只）
	/// </summary>
	private static bool _yeti_seen = false;

	/// <summary>
	/// 本局雪人安排在哪一波（1 起；0 = 本局不来）
	/// </summary>
	private static int _yeti_wave = 0;

	public Adventure0410()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_10.gd:28");
	}

	/// <summary>
	/// 流程：起暴雨夜 → 预览僵尸 → 卡槽落下 → 小推车 → 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 不选卡，所以没有 `choose_card()`；后院浓雾关不挪镜头，卡槽直接落到 6000 tick 那一段
	/// （与 1-10 / 3-10 同口径），落下走 `show_seed_bank()`（传送带不能用 `set_seed_bank()`）。
	/// 皮带与第一波同一拍启动。暴雨夜排在第一拍：原版 `Challenge::StartLevel()` 进关就把
	/// 黑幕拉上，过场也是黑着过的。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_10.gd:85");
	}

	/// <summary>
	/// 暴雨夜的固定客串：中段那一波多带一只雪人（原版 `PickZombieWaves()` 的 `aWave == mNumWaves / 2`）
	///
	/// 原版还要 `CanSpawnYetis()`：通关过一次冒险、且二周目或当前进度已到 40 关；
	/// 雪人来了就记进 `mSawYeti`，一个进程只来一次。这里照抄这个口径。
	/// </summary>
	public override Godot.Collections.Array<StringName> decorate_wave(Godot.Collections.Array<StringName> wave_ids, int wave, int total, int _round_index)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_10.gd:101");
	}

	/// <summary>
	/// 雪人**真的进场**那一拍才记 `mSawYeti`（原版在 `ZombieInitialize()` 里写）：
	/// 没打到中段就重开，这次客串机会还在，不会被出怪表预生成白吃掉
	/// </summary>
	public override void on_wave_started(BattleFlow _flow, int wave, bool _is_flag)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_10.gd:116");
	}

	/// <summary>
	/// 原版 `LawnApp::CanSpawnYetis()`：没通关过冒险就不来；
	/// 二周目（`finished_adventure &gt;= 2`）或进度已到 40 关（`level &gt;= adventure_level`）才来
	/// </summary>
	public bool can_spawn_yeti()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_04_10.gd:123");
	}
}
