using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 迷你游戏「拉霸」（原版 `GAMEMODE_CHALLENGE_SLOT_MACHINE`，挑战表下标 17 / 迷你游戏第 3 张）：
/// 卡槽那三格变成三根老虎机卷轴，花 **25 阳光**拉一次杆；三面配上的东西照原版掉在草坪上
/// （可用种子包 / 25 阳光 / 钻石），攒到 **2000 阳光**掉奖杯过关。
///
/// 规则照 `../stabledecompile-master`：
///   · 场景 = 白天前院（`Board.cpp:1095` 的 `GAMEMODE_CHALLENGE_SLOT_MACHINE` 分支给
///     `BACKGROUND_1_DAY`），5 行 9 列；
///   · 波次：挑战模式落默认 `mNumWaves = 40`、首波 18 秒；白名单 = 普通 / 旗帜 / 路障 / 铁桶
///     （`Challenge.cpp:2960` 的默认分支给普通 / 路障 / 铁桶，旗帜由旗帜波固定放）；
///   · 原版 `IsContinuousChallenge()`：最后一波发完**继续发**（波号涨、每 10 波一面旗），
///     永远不会因为波次打完而结束 —— 本作由流程的 `repeat_last_wave` 接住；
///   · 三张固定卡：向日葵 / 豌豆射手 / 雪花豌豆（`Board::InitLevel()` 里 `SEED_SUNFLOWER`
///     + `SEED_PEASHOOTER` + `SEED_SNOWPEA`），**不能直接种**，也不画价格（`CanPickUp()` 恒 false）；
///   · 拉杆的 25 阳光 / 2000 阳光奖杯线 / 档位权重全在 `SlotMachineMode` 里。
///
/// 与原版的差异：
///   · 原版到 2000 阳光先 `SpawnLevelAward(4, 2)` 掉奖杯，僵尸继续走、捡起奖杯才结束；
///     本作把「奖杯可以掉了」这一刻接进 `has_custom_victory` 的轮询，流程当帧判胜后由
///     `gain` 统一掉战利品，省掉「奖杯躺在场上继续打」的那段。
///   · 原版拉杆点击框在卡槽右沿之外（`handleRect.x = seedBank.x + 473`），本作照画，
///     用 HUD 上的透明按钮吃掉这一下点击（否则会落到草坪上）。
///
/// 移植自 `src/core/battle/levels/minigame_03_slot_machine.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame03SlotMachine : BattleLevel
{
	/// <summary>
	/// 本关固定三张卡（原版卡槽 0~2）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> SLOT_CARDS = new Godot.Collections.Array<StringName> { "pvz:sunflower", "pvz:peashooter", "pvz:snow_pea" };

	/// <summary>
	/// 本关几面旗（原版默认 40 波 = 4 面旗；无限循环，旗只是节奏标记）
	/// </summary>
	public const int FLAG_COUNT = 4;

	/// <summary>
	/// 每面旗几波
	/// </summary>
	public const int WAVES_PER_FLAG = 10;

	public Minigame03SlotMachine()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_03_slot_machine.gd:32");
	}

	/// <summary>
	/// 流程：预览僵尸 → 挂拉霸（机身 / 卷轴 / 拉杆）→ 小推车 → 准备安放 → 开战
	///
	/// 拉霸不需要选卡（`can_choose_cards = false`，`choose_card()` 会原样跳过）。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_03_slot_machine.gd:64");
	}

	/// <summary>
	/// 把「拉霸模式」交给宿主建出来（宿主只认这一个入口，见 `battle_screen._create_slot_system()`）
	/// </summary>
	public void begin_slot_machine()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_03_slot_machine.gd:79");
	}

	/// <summary>
	/// 本关用「拉霸奖杯」替代「最后一波清完就赢」
	/// </summary>
	public override bool has_custom_victory()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_03_slot_machine.gd:87");
	}

	/// <summary>
	/// 卷轴停稳、阳光到 2000 那一刻由 `SlotMachineMode` 置真
	/// </summary>
	public override bool is_custom_victory_met()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_03_slot_machine.gd:92");
	}

	/// <summary>
	/// 进度条改画「已收集阳光 / 2000」（原版 `mProgressMeterWidth` 拉霸分支）
	/// </summary>
	public override float get_progress_ratio_override()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_03_slot_machine.gd:97");
	}

	/// <summary>
	/// 原版 `ProgressMeterHasFlags()`：连续挑战不画旗帜
	/// </summary>
	public override bool progress_meter_shows_flags()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_03_slot_machine.gd:107");
	}
}
