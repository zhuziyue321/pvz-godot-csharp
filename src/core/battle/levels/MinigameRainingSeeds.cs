using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「种子雨」（原版 `GAMEMODE_CHALLENGE_RAINING_SEEDS`，挑战表下标 3 / 迷你游戏第 1 页第 4 张）。
///
/// 规则照 `../stabledecompile-master`：
///   · 场景 = 后院·浓雾（`Board.cpp` 的 `GAMEMODE_CHALLENGE_RAINING_SEEDS` 分支给 `BACKGROUND_4_FOG`）：
///     6 行、两行池水、起雾、算夜晚（掉下来的蘑菇不打折、咖啡豆不推荐）；
///   · **没有卡槽、没有阳光**（`LawnApp::IsChallengeWithoutSeedBank()` 含这一关）：
///     种子包从天慢慢飘下来（`Challenge::UpdateRainingSeeds()`），点一张就端着种一株，
///     不扣阳光、不进冷却，落地后 7.5 秒没点就淡出；
///   · 40 波（`PickZombieWaves()` 的挑战默认值），首波 18 秒，4 面旗；
///   · 允许出怪 = 普通 / 路障 / 铁桶 / 铁门 / 橄榄球 / 报纸 / 小丑 / 蹦极
///     （`Challenge::InitZombieWaves()` 的 RAINING_SEEDS 分支）；
///   · 雨一直下（`Challenge::StartLevel()` 的 `FOLEY_RAIN` + 每 10~20 tick 溅三朵水花）。
///
/// 玩法实现都在 `RainingSeedsMode`（挂在 `BattleScreen` 下）；本脚本只搭台：
/// 起雨 → 展示出怪 → 小推车 → 开雨（掉种子包）→ 开战。
///
/// 移植自 `src/core/battle/levels/minigame_raining_seeds.gd`（`extends BattleLevel`）。
/// </summary>
public partial class MinigameRainingSeeds : BattleLevel
{
	/// <summary>
	/// 本关几面旗（原版默认 40 波 = 4 面旗）
	/// </summary>
	public const int FLAG_COUNT = 4;

	/// <summary>
	/// 每面旗几波
	/// </summary>
	public const int WAVES_PER_FLAG = 10;

	/// <summary>
	/// 本局宿主（流程里留一份：起雨与种子雨模式都要走宿主 API）
	/// </summary>
	private BattleScreen _screen = null;

	public MinigameRainingSeeds()
	{
		adventure_level = 0;
		display_name = "种子雨";
		scene_id = BattleScenes.FOG;
		wave_count = FLAG_COUNT * WAVES_PER_FLAG;
		can_choose_cards = false;
		// 原版这一关没有卡槽：不存在按关卡卡组填卡槽这一步
		has_seed_bank = false;
		starting_cards = new Godot.Collections.Array<StringName>();
		starting_sun = 0;
		drop_sky_sun = false;
		show_shovel = false;
		respect_zombie_first_wave = true;
		is_raining_seeds = true;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 的种子雨一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:newspaper",
			"pvz:screen_door", "pvz:football", "pvz:jack_in_the_box", "pvz:bungee",
		};
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
	}

	/// <summary>
	/// 流程：起雨 → 预览僵尸 → 镜头归位 → 小推车 → 准备安放植物 → 种子雨 → 开战 → 结算
	///
	/// 没有选卡 / 卡槽落下：本关 `has_seed_bank = false`，宿主不会建卡槽，
	/// 玩家能种的只有天上掉下来的那几张卡。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		_screen = host as BattleScreen;
		// 原版 `Challenge::StartLevel()`：`PlayFoley(FOLEY_RAIN)` —— 雨在过场里就开始下
		if (_screen != null && GodotObject.IsInstanceValid(_screen))
		{
			_screen.start_rain_weather();
		}
		await preview_zombie();
		await camera_back();
		await init_lawn_mover();
		// 原版 `StartLevelIntro()` 没有把本关列进 `mReadySetPlantTime = 0` 的名单（不选卡也照播红字）
		await ready_set_plant();
		// 掉种子包的节拍从开战起算（原版 `UpdateRainingSeeds()` 不在过场里跑）
		if (_screen != null && GodotObject.IsInstanceValid(_screen))
		{
			_screen.setup_raining_seeds();
		}
		else
		{
			Log.Error("种子雨：宿主不是 BattleScreen，种子雨模式没有装上");
		}
		await start_battle();
		await gain();
	}
}
