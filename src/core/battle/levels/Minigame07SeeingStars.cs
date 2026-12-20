using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏「观星」（原版 `GAMEMODE_CHALLENGE_SEEING_STARS` = "Seeing Stars"，挑战表下标 21 /
/// 迷你游戏第 7 张）：白天前院的草坪上画着一个星星轮廓，**每个轮廓点都种上星星果就通关**。
///
/// 规则照 `../stabledecompile-master/Lawn/Challenge.cpp` 的观星那一支 + `Board.cpp`：
///   · 场景 = 白天前院（`Board::InitLevel()` 的 `GAMEMODE_CHALLENGE_SEEING_STARS` 分支
///     给 `BACKGROUND_1_DAY`），5 行 9 列；
///   · 轮廓点图 `gArtChallengeStarFruit`（`Challenge.cpp:2646` 那张 6×9 表）：
///     本关草坪 5 行，表里第 6 行全空，落在草坪上的共 **14 个点**：
///     ```
///     ...#.....
///     ...##....
///     .######..
///     ...###...
///     ...#..#..
///     ```
///   · **轮廓点上只收星星果**（另放南瓜头 / 莲叶当载体，原版同款例外），放别的会弹
///     `[ADVICE_WRONG_ART_TYPE]`「你只能把星星果种子种在这里」；轮廓点之外**不挡**
///     （原版 `Board::CanPlantAt()` 只在「这一格本身有预留植物」时才挡，别处随便种）；
///   · 没种上的轮廓点上画一棵半透明星星果虚影（原版 `Challenge::DrawArtChallenge()`，
///     白 alpha 100/255）；种上（或站了别的植物）就收起来，见 `SeeingStarsOutline`；
///   · 波次：非冒险模式落到 `PickZombieWaves()` 的最后一支 `mNumWaves = 40`；
///     白名单 = 普通 / 旗帜 / 路障 / 铁桶，点数倍率 1（`Board.cpp:666-686` 不含这一支）；
///   · 选卡：原版 `SeedChooserScreen` 把星星果**预选进卡槽**（玩家摘掉会弹
///     `[SEED_CHOOSER_SEEING_STARS_WARNING]`），本作照预选做，摘不摘不拦。
///
/// 与原版的差异（一处，写在这里别再翻原版猜）：
///   · 原版 PC 是**无限波次**（`IsContinuousChallenge()`：最后一波发完就重复最后一波），
///     永远不会因为波次打完而结束。本作没有无限波循环，改按手机版口径：**4 面旗帜 = 40 波**
///     （第 40 波清完还没种满就算输），与 Dream `minigame_07_seeing_stars.gd` 一致。
///   · 原版「摘掉星星果」有确认弹窗，本作只预选、不拦（选卡界面没有警告框这一档）。
///   · 进度条整条不画（照 PC）：原版 `HasProgressMeter()` 对连续挑战返回 false，右下角只剩关卡名。
///     波次虽然按手机版收成 40 波，表现仍按 PC 走，见 `has_progress_meter()`。
///
/// 胜负不走「最后一波清完就赢」：判胜条件挂在 [method has_custom_victory] 上，
/// 流程每帧问一次 [method is_custom_victory_met]，种满那一刻就结算（见 `BattleFlow.victory_provider`）。
///
/// 移植自 `src/core/battle/levels/minigame_07_seeing_stars.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame07SeeingStars : BattleLevel
{
	/// <summary>
	/// 星星轮廓点（`Vector2i(x = 列, y = 行)`，行 / 列都 0 起，与 `BattleMap.get_cell_at()` 同序）
	/// 原版表 `gArtChallengeStarFruit` 去掉全空的第 6 行 = 这 14 个点（顺序按原版逐行扫）
	/// </summary>
	public static readonly Godot.Collections.Array<Vector2I> STAR_CELLS = new Godot.Collections.Array<Vector2I>
	{
		new Vector2I(3, 0),
		new Vector2I(3, 1),
		new Vector2I(4, 1),
		new Vector2I(1, 2),
		new Vector2I(2, 2),
		new Vector2I(3, 2),
		new Vector2I(4, 2),
		new Vector2I(5, 2),
		new Vector2I(6, 2),
		new Vector2I(3, 3),
		new Vector2I(4, 3),
		new Vector2I(5, 3),
		new Vector2I(3, 4),
		new Vector2I(6, 4),
	};

	/// <summary>
	/// 轮廓点上要种的植物（原版 `gArtChallengeStarFruit` 里填的就是它）
	/// </summary>
	public static readonly StringName STAR_FRUIT_ID = "pvz:starfruit";

	/// <summary>
	/// 轮廓点上除了星星果还能放的东西（原版 `CanPlantAt()` 的 `SEED_LILYPAD` / `SEED_PUMPKINSHELL` 例外）：
	/// 它们只是载体，挡不住「这一格要种星星果」，所以不算违规；南瓜头罩着的星星果照样算达标
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> STAR_CELL_CARRIERS = new Godot.Collections.Array<StringName> { "pvz:pumpkin", "pvz:lily_pad" };

	/// <summary>
	/// 轮廓点上种别的东西时弹的那句（原版 `[ADVICE_WRONG_ART_TYPE]`：你只能把{SEED} 种子种在这里）
	/// </summary>
	public const string WRONG_ART_ADVICE = "你只能把星星果种子种在这里";

	/// <summary>
	/// 开打时那句提示（原版 `[ADVICE_FILL_IN_STARFRUIT]`）
	/// </summary>
	public const string FILL_IN_ADVICE = "用星星果塞满这个被围出的空间吧！";

	/// <summary>
	/// 本关几面旗（原版手机版「4 面旗帜内种满」，见文件头的差异说明）
	/// </summary>
	public const int FLAG_COUNT = 4;

	/// <summary>
	/// 每面旗几波
	/// </summary>
	public const int WAVES_PER_FLAG = 10;

	/// <summary>
	/// 轮廓虚影层（挂上战场，跟着场景释放；只存一份用来重进关时替换）
	/// </summary>
	private SeeingStarsOutline _outline = null;

	/// <summary>
	/// 本局战斗管理器（_spawn_outline() 拿到后留一份：判胜与计数要按它在场上找星星果）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 本局战斗界面（种满那一拍要播原版 `SpawnLevelAward()` 的全屏闪白）
	/// </summary>
	private BattleScreen _screen = null;

	/// <summary>
	/// 闪白只播一次（判胜条件每帧被问一次，不能每帧都闪）
	/// </summary>
	private bool _victory_flash_played = false;

	public Minigame07SeeingStars()
	{
				adventure_level = 0;
		display_name = "观星";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = FLAG_COUNT * WAVES_PER_FLAG;
		zombie_points_multiplier = 1.0f;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 的观星一行）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket",
		};
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
	}

	/// <summary>
	/// 选卡界面：星星果预选进卡槽（原版卡槽 0 就是它，玩家摘掉会警告）
	/// </summary>
	public override Godot.Collections.Array<CardDef> get_preselected_cards(ModRegistries registries)
	{
				var cards = new Godot.Collections.Array<CardDef>();
		var card = CardRegistry.find(registries, STAR_FRUIT_ID);
		if (card != null)
			cards.Add(card);
		return cards;
	}

	/// <summary>
	/// 流程：挂星星虚影 → 预览僵尸 → 选卡 → 小推车 → 准备安放 → 开战（种满即胜）
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 虚影跟着进关第一帧就挂上：原版 `Challenge::DrawArtChallenge()` 在 `Board::DrawBackdrop()` 里画，
		// 草坪一出来就在，镜头拉右看僵尸 / 选卡期间也一直看得见（不是选完卡才出现）
		_spawn_outline(host);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		fast_hint(FILL_IN_ADVICE);
		await start_battle();
		await gain();
	}

	#region 一关专属：轮廓点 / 限种 / 判胜

	/// <summary>
	/// 这一格是不是星星轮廓点（[param lane] 行、[param col] 列，都 0 起）
	/// </summary>
	public bool is_star_cell(int lane, int col)
	{
				return STAR_CELLS.Contains(new Vector2I(col, lane));
	}

	/// <summary>
	/// 轮廓点限种（原版 `Board::CanPlantAt()` 的 `IsArtChallenge()` 分支）：
	/// 轮廓点上只收星星果 + 南瓜头 / 莲叶，别的一律挡下并弹 `WRONG_ART_ADVICE`
	/// </summary>
	public override string get_cell_plant_reject_reason(PlantDef def, int lane, int col)
	{
				if (def == null || !is_star_cell(lane, col))
			return "";
		if (def.id == STAR_FRUIT_ID || STAR_CELL_CARRIERS.Contains(def.id))
			return "";
		return WRONG_ART_ADVICE;
	}

	/// <summary>
	/// 本关用「种满轮廓点」替代「最后一波清完就赢」
	/// </summary>
	public override bool has_custom_victory()
	{
				return true;
	}

	/// <summary>
	/// 不画波次进度条：原版 `Board::HasProgressMeter()` 对连续挑战（`IsContinuousChallenge()`，
	/// 观星在列）直接 false —— 右下角只剩关卡名，没有旗 / 僵尸头 / 「关卡进度」小牌子。
	/// 本作虽然按手机版改成了 40 波有限波，但表现照 PC 走。
	/// </summary>
	public override bool has_progress_meter()
	{
				return false;
	}

	/// <summary>
	/// 14 个轮廓点是不是都种上了星星果（南瓜头罩着的也算 —— 原版取的是普通位那一株）
	///
	/// 达标那一拍顺手补上原版 `Challenge::SpawnLevelAward()` 的开奖表现：全屏闪白
	/// （`PARTICLE_SCREEN_FLASH`，见 `BattleScreen.play_pot_screen_flash()`）。
	/// 本关不走「最后一波清完」那条掉奖杯的路，少了这一下就只剩流程直接结算。
	/// </summary>
	public override bool is_custom_victory_met()
	{
				if (_manager == null || !GodotObject.IsInstanceValid(_manager))
			return false;
		foreach (Vector2I cell in STAR_CELLS)
		{
			if (!is_star_cell_planted(_manager, cell))
				return false;
		}
		if (!_victory_flash_played)
		{
			_victory_flash_played = true;
			if (_screen != null && GodotObject.IsInstanceValid(_screen))
				_screen.play_screen_flash();
		}
		return true;
	}

	/// <summary>
	/// 波次打完还没种满 = 判负（手机版「4 面旗帜内种满」的时限）
	/// </summary>
	public override bool loses_when_waves_cleared()
	{
				return true;
	}

	/// <summary>
	/// 这一格（[param cell] = `Vector2i(x = 列, y = 行)`）上有没有星星果（任意一层，南瓜头不算）
	/// </summary>
	public bool is_star_cell_planted(BattleManager manager, Vector2I cell)
	{
				if (manager == null)
			return false;
		foreach (Plant plant in manager.get_plants_at(cell.Y, cell.X))
		{
			if (plant != null && GodotObject.IsInstanceValid(plant) && plant.id == STAR_FRUIT_ID)
				return true;
		}
		return false;
	}

	/// <summary>
	/// 还差几个轮廓点（调试 / 日志用）
	/// </summary>
	public int get_unplanted_count()
	{
				if (_manager == null || !GodotObject.IsInstanceValid(_manager))
			return STAR_CELLS.Count;
		int unplanted = 0;
		foreach (Vector2I cell in STAR_CELLS)
		{
			if (!is_star_cell_planted(_manager, cell))
				unplanted += 1;
		}
		return unplanted;
	}

	#endregion

	#region 内部：把虚影层挂上战场

	/// <summary>
	/// 建 / 重建轮廓虚影层（进场一次；重进关时旧的那层会被换掉，不留两叠）
	/// </summary>
	public void _spawn_outline(Node host)
	{
				var screen = host as BattleScreen;
		var manager = screen != null ? screen.get_battle_manager() : null;
		if (manager == null)
			return;
		// 记一份给 `is_custom_victory_met()` / `get_unplanted_count()` 用（基类句柄是私有的）
		_manager = manager;
		_screen = screen;
		_victory_flash_played = false;
		var battlefield = manager.get_battlefield();
		if (battlefield == null)
		{
			Log.Error("观星：取不到战场层，星星轮廓没有挂上");
			return;
		}
		if (_outline != null && GodotObject.IsInstanceValid(_outline))
			_outline.QueueFree();
		_outline = new SeeingStarsOutline();
		_outline.Name = "SeeingStarsOutline";
		_outline.setup(manager, STAR_CELLS, STAR_FRUIT_ID,
			Callable.From<Vector2I, bool>(cell => is_star_cell_planted(manager, cell)));
		battlefield.AddChild(_outline);
	}

	#endregion
}
