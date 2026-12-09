using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-5：前院·白天，**坚果保龄球**（原版 `IsWallnutBowlingLevel()` 的冒险分支 = 第 5 关）。
///
/// 8 波、首波 2 秒、出怪点数 ×4、不选卡、不掉天降阳光；
/// 传送带只出普通坚果 / 爆炸坚果（85 / 15），点草坪前三列沿该行发射一颗。
///
/// 首周目还有一段完整开场演出（原版 `CutScene`）：
///   进关草坪上已经有 3 株豌豆 → 戴夫 7 句开场 → 铲子教学 → 戴夫 6 句「保龄球惊喜」
///   → 预览僵尸 → 开战。
/// 关键时序：
///   · 教学期间传送带整条藏在屏幕上方，只单独画铲子（`allow_operation(false)`）；
///   · 戴夫说到「我们去玩保龄球！」时红线才出现（台词 `event`）；
///   · 开战那一拍卡槽落下、传送带与第一波同时启动。
/// 重打（已通关）不播开场 / 教学，戴夫只从「我们去玩保龄球！」说起，红线一进关就有。
///
/// 一关一个脚本：改这一关的节奏只动本文件；二周目的波数换算在
/// `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 移植自 `src/core/battle/levels/adventure_01_05.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0105 : BattleLevel
{
	/// <summary>
	/// 铲子教学摆在草坪上的 3 株豌豆射手（原版预置，**进关就在**）。
	///
	/// 原版 / Dream 的口径是 `plant_cell_pos = (行, 列)` 且**从 1 起算**：
	/// (2,6) / (3,8) / (4,7)（Dream `PlantCellManager.system_plant_one()` 用 `[x-1][y-1]` 取格）。
	/// 这里换成地图的 `Vector2i(x = 列, y = 行)`（0 起算），两项都要换位并各减 1：
	/// (行 2, 列 6) → `Vector2i(5, 1)`；(行 3, 列 8) → `Vector2i(7, 2)`；(行 4, 列 7) → `Vector2i(6, 3)`。
	/// 照抄数字会整组右下偏一格（2026-12-06 验收问题）。
	/// </summary>
	public static readonly StringName PEASHOOTER = "pvz:peashooter";

	public static readonly Godot.Collections.Array<Vector2I> PEASHOOTER_CELLS = new Godot.Collections.Array<Vector2I> { new Vector2I(5, 1), new Vector2I(7, 2), new Vector2I(6, 3) };

	/// <summary>
	/// 首周目开场 7 句（原版 `[CRAZY_DAVE_2400]`~`2406`，控制词照抄原文）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你好，我的邻居！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我的名字叫疯狂的戴夫。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"但你叫我疯狂的戴夫就行了。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"听好，我有个惊喜要给你。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"但是首先，你必须清理下你的草坪。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"用你的铲子挖出那些植物！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"开始挖吧！{MOUTH_SMALL_OH} {SCREAM}" } },
	};

	/// <summary>
	/// 铲光之后 6 句惊喜；第 2 句原版 `on_talk_event = show_bowling_stripe`
	///
	/// **「因为我疯了」这句补了 `{SHAKE}`**（`[CRAZY_DAVE_2414]`）：中文包的 LawnStrings
	/// 把这句的控制词丢成了只剩 `{MOUTH_BIG_SMILE}`，照抄原文的话 `CrazyDaveTalkMessage()`
	/// 会走到「按字数挑动作」那条，锅不会飞。原版这一句是「锅飞起来、空中翻一圈、落回头上」
	/// （`anim_crazy` + `crazydavecrazy` 音效），表现按原版补回控制词。
	/// </summary>
	public static readonly GodotArray DAVE_SURPRISE = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"好的，干得不错，现在给你个惊喜……" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我们去玩保龄球！{MOUTH_SMALL_SMILE}" }, { (Variant)"event", (Variant)"show_bowling_stripe" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"{SHOW_WALLNUT}嘿，拿好这个坚果！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么我要给你坚果？{MOUTH_SMALL_OH}" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"{SHAKE}因为我疯了！！！！！{MOUTH_BIG_SMILE}" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"现在出发！快给我赢个冠军回来！！！{MOUTH_BIG_SMILE} {SCREAM}" } },
	};

	/// <summary>
	/// 重打：原版从「我们去玩保龄球！」说起（不重复「干得不错，给你个惊喜」）
	/// </summary>
	public static readonly GodotArray DAVE_SURPRISE_REPLAY = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我们去玩保龄球！{MOUTH_SMALL_SMILE}" }, { (Variant)"event", (Variant)"show_bowling_stripe" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"{SHOW_WALLNUT}嘿，拿好这个坚果！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么我要给你坚果？{MOUTH_SMALL_OH}" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"{SHAKE}因为我疯了！！！！！{MOUTH_BIG_SMILE}" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"现在出发！快给我赢个冠军回来！！！{MOUTH_BIG_SMILE} {SCREAM}" } },
	};

	/// <summary>
	/// 教学台词（原版 `ADVICE_CLICK_SHOVEL` / `ADVICE_CLICK_PLANT` / `ADVICE_KEEP_DIGGING`）
	/// </summary>
	public const string HINT_PICK_SHOVEL = "点击拾取铲子！";

	public const string HINT_DIG_PLANT = "点击移除一颗植物！";

	public const string HINT_KEEP_DIGGING = "一直挖吧，直到你的草坪上没有植物！";

	public Adventure0105()
	{
				adventure_level = 5;
		display_name = "1-5";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 8;
		// 原版坚果保龄球 `mZombieCountDown = 200` tick
		first_wave_delay = 2.0f;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 5 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone" };
		// 保龄球：不选卡、没有阳光账户、点草坪发射而不是种植
		can_choose_cards = false;
		starting_sun = 0;
		is_bowling = true;
		// 原版 `aZombiePoints *= 4`（`Board.cpp` 的 `IsWallnutBowlingLevel` 分支）
		zombie_points_multiplier = 4.0f;
		// 旗帜波之后 45 秒才来下一波（`ZOMBIE_COUNTDOWN_BEFORE_FLAG`）
		flag_wave_gap = true;
		// 传送带：开局一张坚果，之后坚果 85% / 爆炸坚果 15%
		conveyor_mode = true;
		conveyor_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling", "pvz:explode_o_nut" };
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:wall_nut_bowling" }, { "weight", 85 } },
			new GodotDictionary { { "card", "pvz:explode_o_nut" }, { "weight", 15 } },
		};
		conveyor_initial_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling" };
		starting_cards = new Godot.Collections.Array<StringName> { "pvz:wall_nut_bowling" };
		// 不掉天降阳光；铲子要画（首周目铲子教学就靠它）
		drop_sky_sun = false;
		show_shovel = true;
		// 保龄球关是非滚动过场：进关镜头直接停在草坪（原版 `camera_init_x = CAM_POS_ORI`）
		camera_init_x = BattleCamera.CAM_POS_ORI;
		// 首周目开场草坪上就站着 3 株豌豆射手；`first_time = true`：重打草坪要空着
		initial_plants = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary
			{
				{ "plant", PEASHOOTER },
				{ "cells", PEASHOOTER_CELLS },
				{ "first_time", true },
			},
		};
	}

	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 镜头已由 `camera_init_x` 停在草坪；进关就画铲子（卡槽仍藏着、板子仍锁着）
		await reveal_shovel();
		if (!is_cleared())
		{
			// 3 株豌豆射手已由 `initial_plants` 在流程起播前摆好
			await dave_dialog(DAVE_OPENING);
			// 只开手、不放卡槽：教学期间传送带整条藏在上方，铲子单独画
			await allow_operation(false);
			await _shovel_tutorial();
			await dave_dialog(DAVE_SURPRISE);
			// 兜底：戴夫那句被跳过时也保证红线在（幂等）
			await bowling_stripe(true);
		}
		else
		{
			// 重打：红线一进关就有，戴夫只从「我们去玩保龄球！」说起
			await bowling_stripe(true);
			await dave_dialog(DAVE_SURPRISE_REPLAY);
		}
		// 本关没有预览僵尸：原版坚果保龄球走「非滚动过场」
		// 传送带三步自己排：装配 → 整条落下 → 小推车 → 皮带开转
		await setup_conveyor();
		await show_seed_bank();
		await init_lawn_mover();
		await start_conveyor();
		await start_battle(wave_count, allowed_zombies, complete_loot);
		await gain();
	}

	/// <summary>
	/// 铲子教学：拿铲子 → 铲一株 → 一直铲到草坪上没有植物（原版 `TUTORIAL_SHOVEL_*` 三步）
	///
	/// 传送带在开战之前是停住的（`SeedBank.conveyor_paused`）且整条藏着，教学期间不会掉卡；
	/// 这一步只教「拿 / 铲」，不碰卡槽。
	/// </summary>
	public async Task _shovel_tutorial()
	{
				await arrow_shovel();
		await hint(HINT_PICK_SHOVEL);
		await wait_take_shovel();
		// 拿起就收箭头（原版进 TUTORIAL_SHOVEL_DIG 时 `TutorialArrowRemove()`）
		await hide_arrow();
		await hint(HINT_DIG_PLANT);
		await wait_dig_plant(1);
		await hint(HINT_KEEP_DIGGING);
		await wait_dig_all();
		await hint("");
	}
}
