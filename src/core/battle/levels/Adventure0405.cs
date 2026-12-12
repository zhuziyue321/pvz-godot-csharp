using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 4-5 —— **砸罐子**（原版 `LawnApp::IsScaryPotterLevel()` 第 35 关）
///
/// 这一关不是「摆植物挡僵尸」，是夜前院上摆三批罐子：
///   1. 罐子分**植物罐**和**僵尸罐**，一律棕色问号外表；少数植物罐会被刷成绿叶提示罐；
///   2. 空手点罐子（或拿铲子拍）砸开：植物罐崩出一张**可用种子包**，自己找空格种；
///      僵尸罐原地放一只出来；
///   3. 一批「罐子全砸开 + 场上没有活僵尸」才算完（原版 `ScaryPotterIsCompleted()`）：
///      清场 → 戴夫念一段 → 摆下一批；三批打完判胜，奖励分裂豌豆（第 35 关的种子包）。
///
/// 场景是**夜前院**（原版 `Board::InitLevel()` 对 ScaryPotter 走 `BACKGROUND_2_NIGHT`），
/// 不是 4-1~4-4 的浓雾关：罐子关没有雾。阳光 0、天空不掉阳光、卡槽只有一张樱桃炸弹
/// （原版 `mSeedBank` 在砸罐子关只塞 1 张 `SEED_CHERRYBOMB`）。
///
/// 三批罐子的数量 / 列段 / 提示罐逐项抄 `Challenge::ScaryPotterPopulate()` 的 `mLevel == 35`
/// 分支（每列 5 行，罐子刚好摆满那几列）；罐子里的植物 / 僵尸种类与数量同源。
///
/// 与 Dream `adventure_04_05_round1.gd` 的差异：Dream 在批间**保留**上一批的植物，
/// 原版 `PuzzleNextStageClear()` 是**全清**；这里跟原版走（见 `BattleManager.clear_pot_field()`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_05.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0405 : BattleLevel
{
	/// <summary>
	/// 原版第 35 关的 20 波在这里不参与出怪（僵尸只从罐子里出来），保留字段只为
	/// 关卡数据 / HUD 与原版表一致（`gZombieWaves` 第 35 关 = 20）
	/// </summary>
	public const int WAVE_COUNT = 20;

	/// <summary>
	/// 第一批：只摆第 7~9 列（0 起算 6/7/8），10 株植物 + 5 只僵尸，没有提示罐
	/// </summary>
	public static readonly GodotDictionary BATCH_1 = new GodotDictionary
	{
		{ (Variant)"columns", (Variant)new GodotArray { (Variant)6, (Variant)7, (Variant)8 } },
		{ (Variant)"hint_pots", (Variant)0 },
		{ (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:peashooter", (Variant)5 }, { (Variant)"pvz:squash", (Variant)5 } } },
		{ (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)4 }, { (Variant)"pvz:bucket", (Variant)1 } } },
	};

	/// <summary>
	/// 第二批：第 6~9 列，13 株植物 + 7 只僵尸，2 只绿叶提示罐
	/// </summary>
	public static readonly GodotDictionary BATCH_2 = new GodotDictionary
	{
		{ (Variant)"columns", (Variant)new GodotArray { (Variant)5, (Variant)6, (Variant)7, (Variant)8 } },
		{ (Variant)"hint_pots", (Variant)2 },
		{ (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:peashooter", (Variant)4 }, { (Variant)"pvz:snow_pea", (Variant)5 }, { (Variant)"pvz:squash", (Variant)4 } } },
		{ (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)5 }, { (Variant)"pvz:bucket", (Variant)1 }, { (Variant)"pvz:football", (Variant)1 } } },
	};

	/// <summary>
	/// 第三批：第 5~9 列，15 株植物 + 10 只僵尸，3 只绿叶提示罐
	/// </summary>
	public static readonly GodotDictionary BATCH_3 = new GodotDictionary
	{
		{ (Variant)"columns", (Variant)new GodotArray { (Variant)4, (Variant)5, (Variant)6, (Variant)7, (Variant)8 } },
		{ (Variant)"hint_pots", (Variant)3 },
		{ (Variant)"plants", (Variant)new GodotDictionary { { (Variant)"pvz:peashooter", (Variant)5 }, { (Variant)"pvz:snow_pea", (Variant)5 }, { (Variant)"pvz:hypno_shroom", (Variant)5 } } },
		{ (Variant)"zombies", (Variant)new GodotDictionary { { (Variant)"pvz:normal", (Variant)6 }, { (Variant)"pvz:bucket", (Variant)2 }, { (Variant)"pvz:dancer", (Variant)1 }, { (Variant)"pvz:jack_in_the_box", (Variant)1 } } },
	};

	/// <summary>
	/// 开场（原版 `DIALOG_PUZZLE_INTRO` 的 0~2 句）
	/// </summary>
	public static readonly GodotArray DIALOG_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我和我的哥们，弗莱科斯卡斯特-哈维，以前在无聊的时候就打花瓶。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"那么哈维不在镇上，正好你来和我一起吧，哈维二号！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"就按照你的意愿去打破它吧，哈维！" } },
	};

	/// <summary>
	/// 第一批清完（原版 2700~2704；原版念到 2702 时补第二批罐子，这里改成念完再摆）
	/// </summary>
	public static readonly GodotArray DIALOG_MORE_VASES = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"哥们儿，你把这些花瓶都打破了，干得漂亮！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"就象我打碎所有垃圾桶时那样漂亮！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"来，我给你更多的花瓶。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"小心点，别砸的太快了。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你不想冒出一大堆僵尸，让你手忙脚乱吧，哈哈。" } },
	};

	/// <summary>
	/// 第二批清完（原版 2800~2802）
	/// </summary>
	public static readonly GodotArray DIALOG_LAST_VASES = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"好极了！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"这应该是最后一批了。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"打败他们，之后你的工作就完成了！" } },
	};

	public Adventure0405()
	{
				adventure_level = 35;
		display_name = "4-5";
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = WAVE_COUNT;
		// 砸罐子关一进关就停在草坪（原版镜头直接拍棋盘，没有看僵尸 / 选卡那两段）
		camera_init_x = BattleCamera.CAM_POS_ORI;
		// 不选卡：卡槽只有一张樱桃炸弹（原版 `mLevel == 35` 的 `SEED_CHERRYBOMB`）
		can_choose_cards = false;
		card_slot_count = 1;
		starting_cards = new Godot.Collections.Array<StringName> { "pvz:cherry_bomb" };
		// 原版砸罐子关 `mSunMoney = 0`，天空也不掉阳光
		starting_sun = 0;
		drop_sky_sun = false;
		// 罐子层：三批配置 + 批间台词
		is_pot_mode = true;
		pot_batches = new Godot.Collections.Array<GodotDictionary> { BATCH_1, BATCH_2, BATCH_3 };
		pot_batch_dialogs = new GodotArray { DIALOG_MORE_VASES, DIALOG_LAST_VASES };
	}

	/// <summary>
	/// 原版 `CutScene` 的砸罐子分支：戴夫念开场 → 摆第一批罐子 → 放开操作
	///
	/// 本作第一批罐子在戴夫开口前就摆好（玩家在台词期间看得见），其余时序照原版：
	/// 没有看僵尸预览、没有选卡、没有「准备…安放…植物」。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await spawn_pots(0);
		await dave_dialog(DIALOG_OPENING);
		await set_seed_bank();
		await init_lawn_mover();
		await pot_battle();
		await gain();
	}

	/// <summary>
	/// 4-5 是冒险里的砸罐子教学关：和益智砸罐子同一套流程（无波次，罐空 + 无活僵尸判胜）
	/// </summary>
	protected override void configure_mode_flow(BattleFlow flow)
	{
		base.configure_mode_flow(flow);
		flow.spawn_waves = false;
		flow.use_flag_waves = false;
	}
}
