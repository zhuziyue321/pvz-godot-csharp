using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「坚不可摧」（原版 `GAMEMODE_CHALLENGE_LAST_STAND`，挑战表下标 30 /
/// 迷你游戏第 3 页第 1 张）：**后院泳池**，开局给 5000 阳光，没有天降阳光、不能种产阳光的植物，
/// 守 5 面旗（每阶 10 波），**每阶都要玩家按「开始进攻 / 继续进攻」才开波**。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的 `LastStandUpdate()` /
/// `LastStandCompletedStage()` 与 `Board.cpp` 的 `GAMEMODE_CHALLENGE_LAST_STAND` 分支：
///   · 场地：`Board::InitLevel()` 落 `BACKGROUND_3_POOL`（泳池），`InitLawnMowers()` 直接 return（没有小推车）；
///   · 阳光：`Board::InitLevel()` 给 5000，关内不再掉阳光（`drop_sky_sun = false`）；
///     选卡时禁掉向日葵 / 阳光菇 / 双子向日葵 / 海蘑菇 / 小喷菇（`SeedChooserScreen::SeedNotAllowedToPick`）；
///   · 卡片不进冷却（`SeedPacket::MouseDown()` 这一关种完立刻恢复可用），只扣阳光；
///   · 出怪 10 型（普僵 / 路障 / 铁桶 / 铁门 / 橄榄球 / 读报 / 小丑 / 撑杆 / 海豚 / 梯子），
///     点数按 `mSurvivalStage * 10 + aWave + 10` 算（多顺延 10 波，见 `wave_point_offset`）；
///   · 波间隔固定 7.5 秒、旗后 45 秒（`use_flag_wave_gap`），旗帜波照常出「一大群僵尸」，
///     没有 `FINAL WAVE` 大字（`Board::NextWaveComing()` 对 `IsLastStand()` 直接跳过）；
///   · 每阶清完不判胜、**也不重选卡**：`BattleFlowSurvival` 发 `stage_cleared`，宿主播
///     「成功防守 N 面旗帜」+ 5 秒过场 + 刷新全部卡，再回到摆阵等「继续进攻」。
///
/// 「开始进攻」按钮、摆阵闸门、摆阵铲回阳光、阶间过场在
/// `src/battle/laststand/LastStandMode.cs`（按钮 / 铲回 / 过场）+
/// `BattleFlowSurvival.begin_onslaught()`（闸门）；本关只给补贴表 `shovel_refund_bonus()`。
/// </summary>
public partial class Minigame30LastStand : BattleLevel
{
	/// <summary>要守住的旗数（原版 `LAST_STAND_FLAGS` = 5）</summary>
	public const int STAGE_COUNT = 5;

	/// <summary>每阶波数（原版 `GetNumWavesPerSurvivalStage()` 普通档 10）</summary>
	public const int WAVES_PER_STAGE = 10;

	/// <summary>开局阳光（原版 `Board::InitLevel()` 的 5000）</summary>
	public const int START_SUN = 5000;

	/// <summary>出怪点数顺延的波数（原版点数公式里的 `+ 10`）</summary>
	public const int POINT_OFFSET = 10;

	/// <summary>
	/// 选卡时整张搬走的产阳光植物（原版 `SeedChooserScreen::SeedNotAllowedToPick()`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> BANNED_PLANTS = new Godot.Collections.Array<StringName>
	{
		"pvz:sunflower", "pvz:sun_shroom", "pvz:twin_sunflower", "pvz:sea_shroom", "pvz:puff_shroom",
	};

	/// <summary>
	/// 本关允许出怪（原版 `Challenge::InitZombieWaves()` 的 `GAMEMODE_CHALLENGE_LAST_STAND` 分支）：
	/// 普僵 / 路障 / 铁桶 / 铁门 / 橄榄球 / 读报 / 小丑 / 撑杆 / 海豚 / 梯子，共 10 型。
	/// 旗帜僵尸不在这里（旗帜波由 `ZombieWaves.build_wave()` 直接补）。
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> LAST_STAND_ZOMBIES = new Godot.Collections.Array<StringName>
	{
		"pvz:normal", "pvz:cone", "pvz:pole_vaulter", "pvz:bucket", "pvz:newspaper",
		"pvz:screen_door", "pvz:football", "pvz:dolphin_rider", "pvz:jack_in_the_box", "pvz:ladder",
	};

	public Minigame30LastStand()
	{
		adventure_level = 0;
		display_name = "坚不可摧";
		// 原版 `Board::InitLevel()` 的 `GAMEMODE_CHALLENGE_LAST_STAND` 落到 `BACKGROUND_3_POOL`：后院泳池
		scene_id = BattleScenes.BACKYARD;
		is_last_stand = true;
		// 原版 `Challenge::InitZombieWaves()` 末尾对挑战模式统一追加雪人（坚不可摧不在排除表里）
		yeti_in_random_pool = true;
		flow_id = BattleFlows.SURVIVAL;
		survival_waves_per_stage = WAVES_PER_STAGE;
		survival_flags = STAGE_COUNT;
		wave_count = WAVES_PER_STAGE;
		// 首波延迟只在按钮按下后使用（流程那边会改成 0.1 秒）
		first_wave_delay = 2.0f;
		can_choose_cards = true;
		starting_sun = START_SUN;
		drop_sky_sun = false;
		flag_wave_gap = true;
		wave_point_offset = POINT_OFFSET;
		// 原版 `Board::InitLawnMowers()` 对 `IsLastStand()` 直接 return：没有小推车
		has_lawn_mowers = false;
		// 允许列表已按原版写死 10 型，但「最早出现的波数」照原版仍然生效（`Board.cpp:2984`）
		respect_zombie_first_wave = true;
		allowed_zombies = LAST_STAND_ZOMBIES;
	}

	/// <summary>
	/// 原版 `CutScene::StartLevelIntro()`：坚不可摧的 `mReadySetPlantTime = 0`，
	/// 选完卡直接开打（不播「准备…安放…植物」）
	/// </summary>
	public override bool can_play_ready_set_plant()
	{
		return false;
	}

	/// <summary>
	/// 原版 `Board::ZombiesWon()`：坚不可摧走 `[LAST_STAND_DEATH_MESSAGE]` 的结算框分支，
	/// 不播「僵尸吃掉了你的脑子」过场
	/// </summary>
	public override bool uses_zombies_won_cutscene()
	{
		return false;
	}

	/// <summary>
	/// 选卡候选：把产阳光的五种植物整张搬走（原版 `set_plant_card_banned()`）
	/// </summary>
	public override Godot.Collections.Array<GodotDictionary> get_chooser_pages(ModRegistries registries)
	{
		var pages = base.get_chooser_pages(registries);
		var filtered = new Godot.Collections.Array<GodotDictionary>();
		foreach (GodotDictionary page in pages)
		{
			var kept = new Godot.Collections.Array<CardDef>();
			if (page.TryGetValue("cards", out Variant cards_value))
			{
				foreach (Variant item in cards_value.AsGodotArray())
				{
					var card = item.AsGodotObject() as CardDef;
					if (card != null && !_is_banned_card(card))
					{
						kept.Add(card);
					}
				}
			}
			if (kept.Count == 0)
			{
				continue;
			}
			var title = page.TryGetValue("title", out Variant title_value) ? title_value : Variant.From("植物");
			filtered.Add(new GodotDictionary { { "title", title }, { "cards", kept } });
		}
		return filtered;
	}

	/// <summary>
	/// 这张卡是不是本关禁选（产阳光的植物）
	/// </summary>
	private static bool _is_banned_card(CardDef card)
	{
		var plant_id = card.plant_def != null ? card.plant_def.id : card.id;
		return BANNED_PLANTS.Contains(plant_id);
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车（本关没有）→ 开战（摆阵等按钮）→ 结算
	///
	/// 原版这一关 `mReadySetPlantTime = 0`，选完卡直接开打，所以「准备…安放…植物」被
	/// `can_play_ready_set_plant()` 关掉；开打后补一句 `[ADVICE_SURVIVE_FLAGS]`「要守住 N 面旗帜」。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		if (can_play_ready_set_plant())
			await ready_set_plant();
		await start_battle();
		fast_hint($"你要守住 {STAGE_COUNT} 面旗帜！");
		await gain();
	}

	/// <summary>
	/// 坚不可摧：生存那套流程（每阶一波、旗后不结算）+ 波间隔固定 7.5 秒、
	/// 旗后 45 秒，而且要等玩家按「开始进攻」才开波（原版 `Board::UpdateZombieSpawning()`）
	/// </summary>
	protected override void configure_mode_flow(BattleFlow flow)
	{
		base.configure_mode_flow(flow);
		configure_survival_flow(flow);
		flow.wave_interval_seconds = 7.5f;
		flow.wave_interval_range_seconds = 0.0f;
		flow.use_flag_wave_gap = true;
		if (flow is BattleFlowSurvival survival_flow)
			survival_flow.set_onslaught_gate(true);
	}

	/// <summary>
	/// 摆阵铲回阳光时原版给特定植物加的那截补贴（`Board.cpp:4815`）
	/// </summary>
	public override int shovel_refund_bonus(StringName plant_id)
	{
		switch (plant_id.ToString())
		{
			case "pvz:cob_cannon":
				return 200;
			case "pvz:cattail":
				return 25;
			case "pvz:twin_sunflower":
				return 50;
			case "pvz:gatling_pea":
				return 200;
			case "pvz:spikerock":
				return 100;
			case "pvz:gold_magnet":
				return 100;
			case "pvz:gloom_shroom":
				return 75;
			case "pvz:winter_melon":
				return 300;
			default:
				return 0;
		}
	}
}
