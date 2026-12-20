using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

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

	/// <summary>
	/// 本局宿主（un_flow 拿到后留一份：机身装配与计分条都要用）
	/// </summary>
	private BattleScreen _screen = null;

	/// <summary>
	/// 本局阳光账本（计分条按「已攒阳光 / 过关阳光」画）
	/// </summary>
	private SeedBank _seed_bank = null;

	public Minigame03SlotMachine()
	{
				adventure_level = 0;
		display_name = "拉霸";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = FLAG_COUNT * WAVES_PER_FLAG;
		zombie_points_multiplier = 1.0f;
		can_choose_cards = false;
		starting_cards = new Godot.Collections.Array<StringName>(SLOT_CARDS);
		card_slot_count = SLOT_CARDS.Count;
		starting_sun = 50;
		drop_sky_sun = true;
		show_shovel = false;
		respect_zombie_first_wave = true;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 的拉霸一行）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket",
		};
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
		is_slot_machine = true;
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 卡槽（机身）落下 → 小推车 → 准备安放 → 开战
	///
	/// 拉霸**不弹选卡界面**（原版 `Board::ChooseSeedsOnCurrentLevel()` 对拉霸返回 false，
	/// `Board::InitLevel()` 直接把三张固定卡塞进卡槽）：所以这里既不调 `choose_card()`，
	/// 也不调 `set_seed_bank()` —— 进关时 `_create_seed_bank()` 已按 `starting_cards` 装好三格，
	/// `show_seed_bank()` 只负责把卡槽落下来。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 宿主与阳光账本各留一份：拉霸的机身 / 计分条要靠它们（基类句柄是私有的）
		_screen = host as BattleScreen;
		await preview_zombie();
		// 展示僵尸把镜头拉到了草坪右侧；不选卡的关没有选卡界面替我们拉回来
		await camera_back();
		await show_seed_bank();
		if (_screen != null)
			_seed_bank = _screen.get_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		// 原版这里没有额外的大字：开局那 7.5 秒的机身字幕「拉动手柄就有新的种子！」就是
		// `TUTORIAL_SLOT_MACHINE_PULL` 给的 `ADVICE_SLOT_MACHINE_PULL`，由 `SlotMachineView` 自己上屏
		begin_slot_machine();
		await start_battle();
		await gain();
	}

	/// <summary>
	/// 把「拉霸模式」交给宿主建出来（宿主只认这一个入口，见 `battle_screen._create_slot_system()`）
	/// </summary>
	public void begin_slot_machine()
	{
				if (_screen != null && GodotObject.IsInstanceValid(_screen))
			_screen.setup_slot_machine();
		else
			Log.Error("拉霸：宿主没有 setup_slot_machine()，机身不会出现");
	}

	/// <summary>
	/// 本关用「拉霸奖杯」替代「最后一波清完就赢」
	/// </summary>
	public override bool has_custom_victory()
	{
				return true;
	}

	/// <summary>
	/// 卷轴停稳、阳光到 2000 那一刻由 `SlotMachineMode` 置真
	/// </summary>
	public override bool is_custom_victory_met()
	{
				return slot_award_ready;
	}

	/// <summary>
	/// 进度条改画「已收集阳光 / 2000」（原版 `mProgressMeterWidth` 拉霸分支）
	///
	/// 口径是 `mSunMoney`（卡槽里的余额 `SeedBank.sun`），**不含飞行途中的阳光**：
	/// 原版 `TodAnimateCurve(0, SLOT_MACHINE_WINNING_SCORE, aSunMoney, ...)` 里 `aSunMoney`
	/// 就是 `mSunMoney`，进度条与卡槽数字、文字三处必须同一个数。
	/// </summary>
	public override float get_progress_ratio_override()
	{
				if (_seed_bank == null || !GodotObject.IsInstanceValid(_seed_bank))
			return 0.0f;
		return Mathf.Clamp((float)_seed_bank.sun / (float)Mathf.Max(slot_win_sun, 1), 0.0f, 1.0f);
	}

	/// <summary>
	/// 进度条正中写「已收集阳光/2000 太阳」（原版 `DrawProgressMeter()` 的 SLOT_MACHINE 分支：
	/// `%d/%d [SUN]`、`ClampInt(mSunMoney, 0, 2000)`）
	/// </summary>
	public override string get_progress_meter_text()
	{
				if (_seed_bank == null || !GodotObject.IsInstanceValid(_seed_bank))
			return "";
		int target = slot_win_sun > 0 ? slot_win_sun : 2000;
		return $"{Mathf.Clamp(_seed_bank.sun, 0, target)}/{target} {LawnStrings.get("SUN", "太阳")}";
	}

	/// <summary>
	/// 原版 `ProgressMeterHasFlags()`：连续挑战不画旗帜
	/// </summary>
	public override bool progress_meter_shows_flags()
	{
				return false;
	}

	/// <summary>
	/// 拉霸：原版 `IsContinuousChallenge()` 的关，最后一波发完继续发；没有最后一波大字
	/// </summary>
	protected override void configure_mode_flow(BattleFlow flow)
	{
		base.configure_mode_flow(flow);
		if (!is_slot_machine)
			return;
		flow.repeat_last_wave = true;
		flow.use_final_wave_banner = false;
	}
}
