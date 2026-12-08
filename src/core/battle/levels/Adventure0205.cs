using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 2-5：前院·夜晚，**锤僵尸**（原版关号 15）。
///
/// 这一关不是普通波次关：原版 `LawnApp::IsWhackAZombieLevel()` 对「冒险模式 &amp;&amp; mLevel == 15」
/// 直接返回 true，整关换一套规则（`Challenge.cpp` 的 `WhackAZombieSpawning()`）：
///   · `PickZombieWaves()` 写死 `mNumWaves = 8`，这一支排在「二周目 +10」之前，二周目也是 8；
///   · 波 = 固定 20 秒窗口，没有旗帜波，也不按「本波打残」提前发波；
///   · 僵尸不从上场右沿走进来，而是从**墓碑里冒**出来，走路比普通关快（0.5 ~ 1+2t²）；
///   · 每波**结束前 1 秒**把墓碑补到至少 5 座（首波前不补）；最后一波进波 3 秒后齐出，上限 20；
///   · 空手点草坪 = 挥锤：普通一锤倒，路障一锤碎盔，铁桶盔 1100 要两锤才碎（每锤扣 900）；
///   · 固定 3 格卡槽：土豆地雷 / 咬咬碑 / **樱桃炸弹**（冒险模式取樱桃炸弹，挑战模式才是冰川菇），
///     不选卡；开局 0 阳光、夜晚不掉天空阳光、没有铲子；
///   · 非滚动过场：一进关镜头就停在草坪，没有「看僵尸」那一段。
///
/// 开局 9 座墓碑来自原版 `Board::InitLevel()` 里 `mLevel == 15` 那一支
/// （`WhackAZombiePlaceGraves(9)`：第 4~9 列共 30 格里均匀挑 9 格）。所以「2-5 是唯一没有墓碑的夜晚关」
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
	/// 文本照 `../Dream` 的 `data/dave/dialog/adventure_02_05_opening.tres`：戴夫拿「打地鼠」作比）。
	///
	/// 最后一句挂着 `spawn_whack_graves`：原版 `AdvanceCrazyDaveDialog()` 念到 406 时
	/// `mEnableGraveStones = true` + `AddGraveStoneParticles()`，碑是这时候才从土里升起来的。
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你玩过“打僵尸”的游戏吗？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"这就像是玩打地鼠。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你看，那些毛茸茸的小老鼠是在你的草坪里打洞吗？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"耶，就像那样，但不是鼹鼠，而是僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"而且不是铁锹，是木槌。" } },
		(Variant)new GodotDictionary
		{
			{ (Variant)"text", (Variant)"当然不是我，是你！" },
			{ (Variant)"event", (Variant)"spawn_whack_graves" },
		},
	};

	public Adventure0205()
	{
				adventure_level = 15;
		display_name = "2-5";
		scene_id = BattleScenes.FRONT_NIGHT;
		// 原版 `PickZombieWaves()` 的 `IsWhackAZombieLevel()` 分支：写死 8 组
		wave_count = 8;
		// 原版 `Challenge::StartLevel()` 对打僵尸把 `mZombieCountDown` 压到 200 tick = 2 秒
		first_wave_delay = 2.0f;
		is_whack_a_zombie = true;
		// 最后一波由导演自己排（墓碑各冒一只），关掉夜晚关「墓碑里再爬一轮」
		rise_zombies_from_graves = false;
		// 原版 `GetNumSeedsInBank()` 在这一关是 3：固定卡组，不弹选卡
		can_choose_cards = false;
		card_slot_count = 3;
		starting_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:potato_mine", "pvz:grave_buster", "pvz:cherry_bomb",
		};
		// 原版 `Board::InitLevel()`：打僵尸关 `mSunMoney = 0`
		starting_sun = 0;
		drop_sky_sun = false;
		// 原版 `CutScene::ShowShovel()` 对打僵尸关直接 return：没有铲子
		show_shovel = false;
		// 出怪表只当「允许名单」用；真正的放怪由 `WhackAZombieDirector` 从墓碑里做
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:cone", "pvz:bucket" };
		respect_zombie_first_wave = false;
		// 非滚动过场：一进关镜头就停在草坪
		camera_init_x = BattleCamera.CAM_POS_ORI;
		// 开局 9 座墓碑（原版 `WhackAZombiePlaceGraves(9)`）：
		// 第 4~9 列（0 起 3~8）共 30 格均匀挑 9 格，不是每列均摊
		grave_stones = WhackAZombieDirector.roll_initial_grave_columns(WhackAZombieDirector.INITIAL_GRAVES);
	}

	/// <summary>
	/// 原版 `CutScene.cpp` 的 `TimeEarlyDaveEnterStart = 2000`（毫秒）：进关 2 秒戴夫才进场，
	/// 前面那两秒只有草坪（墓碑要到第 6 句才露头）
	/// </summary>
	public const float DAVE_ENTER_DELAY_SECONDS = 2.0f;

	/// <summary>
	/// 戴夫那段收尾后到卡槽落下的间隔：原版非滚动过场在 `TimeEarlyDaveLeaveEnd = 4000` 把
	/// `mCutsceneTime` 直接跳到 `aTimePanLeftEnd`（`TimePanLeftEnd 6000 + mCrazyDaveTime 2500` = 8500），
	/// 卡槽在 `aTimeSeedBankOnStart = 8500` 同一拍开始落 —— 也就是**最后一句话点完之后 1.25 秒**。
	/// 离场动画（`anim_leave` 0.583 秒）已经吃掉了这段，`dave_dialog()` 返回时只剩 0.67 秒要补。
	/// </summary>
	public const float CARD_DROP_DELAY_SECONDS = 0.67f;

	/// <summary>
	/// 卡槽落完（`aTimeSeedBankOnEnd = 8750`）到开战（`aTimeStart = TimeIntroEnd + mLawnMowerTime + mCrazyDaveTime = 9050`）
	/// 之间的 0.3 秒
	/// </summary>
	public const float BATTLE_DELAY_SECONDS = 0.3f;

	/// <summary>
	/// 流程（原版这一关没有「看僵尸」和「选卡」，也没有「准备…安放…植物」）：
	/// 空场 2 秒 → 戴夫开场（原版不判周目，重打 / 二周目都讲）→ 第 6 句起墓碑
	/// → 1.25 秒后卡槽落下 → 0.3 秒 → 小推车 → 开打 → 结算
	///
	/// 卡槽在**戴夫之后**才落：原版 `aTimeSeedBankOnStart` 已经加上 `mCrazyDaveTime`，
	/// 非滚动过场又在戴夫那段结束时把时钟跳到卡槽那一拍（见 `CutScene::AnimateBoard()`）。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 原版 `AnimateBoard()`：`mCutsceneTime == TimeEarlyDaveEnterStart` 才 `CrazyDaveEnter()`
		await wait_seconds(DAVE_ENTER_DELAY_SECONDS);
		// 原版 `CutScene.cpp` 的 `IsWhackAZombieLevel() && IsAdventureMode()` 支**不查首周目**，
		// 第二周目 / 重打一样演；墓碑由第 6 句的 `spawn_whack_graves` 触发升起
		await dave_dialog(DAVE_OPENING);
		// 台词被取消 / 跳过时兜底：碑还没立就先补上（原版过场结束也会 `mEnableGraveStones = true`）
		if (!has_graves())
			await spawn_graves();
		// 戴夫那段结束 → 过场时钟跳到卡槽那一拍
		await wait_seconds(CARD_DROP_DELAY_SECONDS);
		await show_seed_bank();
		await wait_seconds(BATTLE_DELAY_SECONDS);
		await init_lawn_mover();
		await start_battle();
		await gain();
	}
}
