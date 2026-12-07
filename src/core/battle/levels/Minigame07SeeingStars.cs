using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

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

	public Minigame07SeeingStars()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:63");
	}

	/// <summary>
	/// 选卡界面：星星果预选进卡槽（原版卡槽 0 就是它，玩家摘掉会警告）
	/// </summary>
	public override Godot.Collections.Array<CardDef> get_preselected_cards(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:82");
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 挂星星虚影 → 小推车 → 准备安放 → 开战（种满即胜）
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:91");
	}

	#region 一关专属：轮廓点 / 限种 / 判胜

	/// <summary>
	/// 这一格是不是星星轮廓点（[param lane] 行、[param col] 列，都 0 起）
	/// </summary>
	public bool is_star_cell(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:106");
	}

	/// <summary>
	/// 轮廓点限种（原版 `Board::CanPlantAt()` 的 `IsArtChallenge()` 分支）：
	/// 轮廓点上只收星星果 + 南瓜头 / 莲叶，别的一律挡下并弹 `WRONG_ART_ADVICE`
	/// </summary>
	public override string get_cell_plant_reject_reason(PlantDef def, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:112");
	}

	/// <summary>
	/// 本关用「种满轮廓点」替代「最后一波清完就赢」
	/// </summary>
	public override bool has_custom_victory()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:123");
	}

	/// <summary>
	/// 14 个轮廓点是不是都种上了星星果（南瓜头罩着的也算 —— 原版取的是普通位那一株）
	/// </summary>
	public override bool is_custom_victory_met()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:128");
	}

	/// <summary>
	/// 波次打完还没种满 = 判负（手机版「4 面旗帜内种满」的时限）
	/// </summary>
	public override bool loses_when_waves_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:143");
	}

	/// <summary>
	/// 这一格（[param cell] = `Vector2i(x = 列, y = 行)`）上有没有星星果（任意一层，南瓜头不算）
	/// </summary>
	public bool is_star_cell_planted(BattleManager manager, Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:148");
	}

	/// <summary>
	/// 还差几个轮廓点（调试 / 日志用）
	/// </summary>
	public int get_unplanted_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:158");
	}

	#endregion

	#region 内部：把虚影层挂上战场

	/// <summary>
	/// 建 / 重建轮廓虚影层（进场一次；重进关时旧的那层会被换掉，不留两叠）
	/// </summary>
	public void _spawn_outline(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/minigame_07_seeing_stars.gd:174");
	}

	#endregion
}
