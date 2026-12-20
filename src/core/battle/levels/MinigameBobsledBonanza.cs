using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「全面冻结」（原版 `GAMEMODE_CHALLENGE_BOBSLED_BONANZA` = "Bobsled Bonanza"，
/// 挑战表下标 27 / 迷你游戏第 3 页第 3 张）：后院泳池，四条陆地行开局就铺满冰，只有冰车与雪橇车。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` / `Board.cpp`：
///   · 场景泳池（`Board::PickZombieWaves()` 给它在 `BACKGROUND_3_POOL`）；
///   · **预铺冰**：`Challenge::StartLevel()` 对每个非泳池行写 `mIceMinX = 400`、
///     `mIceTimer = INT_MAX` —— 从 x = 400 起往右全是冰，且永远不化（冰车开进来也不会把它改成 30 秒）；
///   · **只出冰车 / 雪橇车**（`InitZombieWaves()` 的 BOBSLED_BONANZA 分支）：
///     随机抽怪既不看出怪波数、也不看剩余点数（同「蹦蹦舞会 / 蹦极闪电战」的例外），
///     所以价值 7 的冰车第 1 波就会来；
///   · 40 波（`PickZombieWaves()` 的其余分支兜底值）、首波 45 秒（`mZombieCountDown = 4500`）；
///   · 不摆钉耙（`Board::PlaceRake()` 对这一关直接 return）；
///   · 选卡照常（不是传送带关）：玩家自己挑卡，阳光 / 铲子都走通用。
///
/// 雪橇车只出在有冰的行（`ZombieSpawner._row_allows()` → `RowCanHaveZombieType()`），
/// 本关除两条水道外全部有冰，所以雪橇车会从任意陆地行滑下来，滑到 `x ≈ 400` 化冰尽头后散架。
///
/// 差异（本作没有拆队系统，一辆雪橇 = 一只僵尸）见 `docs/模块/迷你游戏-全面冻结.md`。
/// </summary>
public partial class MinigameBobsledBonanza : BattleLevel
{
	/// <summary>
	/// 原版 `Board::PickZombieWaves()`：这一关不在 20 / 30 波的名单里，落到兜底的 40 波
	/// </summary>
	public const int TOTAL_WAVES = 40;

	/// <summary>
	/// 原版 `Challenge::StartLevel()`：`mZombieCountDown = 4500`（100 tick/s = 45 秒）
	/// </summary>
	public const float FIRST_WAVE_SECONDS = 45.0f;

	/// <summary>
	/// 原版 `Challenge::StartLevel()`：非泳池行 `mIceMinX = 400`
	/// </summary>
	public const float PRESET_ICE_MIN_X = 400.0f;

	public MinigameBobsledBonanza()
	{
		adventure_level = 0;
		display_name = "全面冻结";
		scene_id = BattleScenes.BACKYARD;
		wave_count = TOTAL_WAVES;
		first_wave_delay = FIRST_WAVE_SECONDS;
		// 四条陆地行开局就铺满永久冰（水道跳过，宿主按 `is_pool_row()` 判）
		preset_ice_min_x = PRESET_ICE_MIN_X;
		// 档位标记：预览里雪橇车不跳过、按原版摆成一辆整车
		is_bobsled_bonanza = true;
		// 一车 = 1 名看路的 + 3 名队员（原版 `NUM_BOBSLED_FOLLOWERS`）：下车 / 散架时一起下来
		bobsled_rider_count = 3;
		// 原版 `Board::PlaceRake()`：这一关不摆钉耙
		allow_rake = false;
		// 原版允许列表只有这两种（冰车在本仓库的 id 是 `pvz:zomboni`）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:bobsled", "pvz:zomboni",
		};
		// 原版 `PickZombieType()` 把这一关排除在「出怪波数 / 剩余点数」两道限制之外
		respect_zombie_first_wave = false;
		ignore_zombie_value = true;
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加，全面冻结不在排除表里）
		yeti_in_random_pool = true;
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放 → 开战 → 结算
	///
	/// 原版这一关不是非滚动过场（`CutScene::IsNonScrollingCutscene()` 不含 BOBSLED_BONANZA），
	/// 所以预览与镜头归位照常走；卡槽是普通选卡（没有传送带）。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
