using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「小小大僵尸」（原版 `GAMEMODE_CHALLENGE_LITTLE_TROUBLE`＝"Big Trouble Little Zombie"，
/// 挑战表下标 24 / 迷你游戏第 1 页第 5 张）：后院泳池里全是半截高的小僵尸，传送带发卡、30 波。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `IsLittleTroubleLevel()` 分支 + `Board.cpp`：
///   · 场景泳池、30 波、首波 2 秒（`mZombieCountDown = 200`）、出怪点数 ×4；
///   · 传送带（`HasConveyorBeltSeedBank()`）：睡莲 25 / 坚果 15 / 豌豆 25 / 樱桃 35，
///     开转 2 秒来第一张（`mConveyorBeltCounter = 200`），之后按张数 4 / 4.25 / 5 / 10 秒补；
///   · 不选卡、不播「准备-安放-植物」、不掉天降阳光；
///   · 允许普通 / 旗帜 / 路障 / 橄榄球 / 潜水（潜水按 `ZombiePoolComponent` 的泳姿进水上浮）；
///   · 全关僵尸缩到 0.5：本体 / 头盔 / 护盾血量 ÷4、走路动画帧率翻倍、掉钱只有 1/4。
///
/// 冒险 3-5 是同一套玩法（原版 `LawnApp::IsLittleTroubleLevel()` 的冒险分支 = 第 25 关），
/// 那份写在 `adventure_03_05.gd`（20 波 + 2 秒首波 + 7.5 秒波间隔 + 戴夫 701 开场）。
///
/// 移植自 `src/core/battle/levels/minigame_10_little_trouble.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame10LittleTrouble : BattleLevel
{
	public Minigame10LittleTrouble()
	{
				adventure_level = 0;
		display_name = "小小大僵尸";
		scene_id = BattleScenes.BACKYARD;
		wave_count = 30;
		first_wave_delay = 2.0f;
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		zombie_points_multiplier = 4.0f;
		zombie_scale = 0.5f;
		is_little_trouble = true;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 的小小大僵尸一行）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:football", "pvz:snorkel",
		};
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:lily_pad", "pvz:wall_nut", "pvz:peashooter", "pvz:cherry_bomb",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:lily_pad" }, { "weight", 25 } },
			new GodotDictionary { { "card", "pvz:wall_nut" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:peashooter" }, { "weight", 25 } },
			new GodotDictionary { { "card", "pvz:cherry_bomb" }, { "weight", 35 } },
		};
		conveyor_initial_delay = 2.0f;
	}

	/// <summary>
	/// 流程：预览僵尸 → 镜头归位 → 装配传送带 → 卡槽落下 → 小推车 → 准备安放 → 皮带开转 → 开战 → 结算
	///
	/// 原版这一关**不是**非滚动过场（`CutScene::IsNonScrollingCutscene()` 不含 LITTLE_TROUBLE），
	/// 所以预览与镜头归位照常走；传送带没有选卡，卡槽按 `!ChooseSeedsOnCurrentLevel()` 落在归位之后。
	/// 皮带与第一波同一拍启动（与 1-10 同口径）。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await preview_zombie();
		await camera_back();
		await setup_conveyor();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}
}
