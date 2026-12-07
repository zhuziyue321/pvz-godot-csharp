using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 5-5：屋顶·白天，20 波（二周目 30）。**蹦极闪电战**（原版 `LawnApp::IsBungeeBlitzLevel()`）。
///
/// 本关不选卡、不花阳光、不掉天降阳光，走传送带：花盆 50 / 大嘴花 25 / 南瓜头 15 /
/// 樱桃炸弹 10（原版 `Challenge::UpdateConveyorBelt()` 的 `IsBungeeBlitzLevel()` 分支）。
/// 出怪点数 ×2（原版 `Board::PickZombieWaves()` 的同一支），首波 2 秒
/// （原版 `Challenge::StartLevel()` 的 `mZombieCountDown = 200`）。
///
/// 核心玩法：**僵尸不从场地右沿走进来，全部由蹦极僵尸吊到场上**（原版
/// `Board::SpawnZombieWave()` 的 BungeeBlitz 分支 → `BungeeDropZombie()`）。
///   · 空投格照 `Board::SetupBungeeDrop()`：第 5~9 列 × 5 行，每波每格只落一次；
///   · 旗帜波先固定来 5 只**偷植物**的蹦极（原版 `PickZombieWaves()` 的
///     `PutZombieInWave(ZOMBIE_BUNGEE) × 5`），**非最终旗帜波整波只有这 5 只**；
///   · 最终旗帜波在 5 只偷植物蹦极之外，照常空投常规僵尸。
///
/// 首通奖励是大蒜种子包（`LootAwards` 按第 45 关算，不写 `complete_loot`）。
/// 蹦极的空投模式见 `docs/模块/僵尸.md` §蹦极，本关机制见 `docs/模块/关卡5-5.md`。
///
/// 移植自 `src/core/battle/levels/adventure_05_05.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0505 : BattleLevel
{
	/// <summary>
	/// 蹦极僵尸（空投者 / 旗帜波偷植物者）
	/// </summary>
	public static readonly StringName BUNGEE_ID = "pvz:bungee";

	/// <summary>
	/// 每个旗帜波固定来几只偷植物的蹦极（原版 `Board.cpp` 的 `for (int _i = 0; _i &lt; 5; _i++)`）
	/// </summary>
	public const int FLAG_BUNGEE_COUNT = 5;

	/// <summary>
	/// 空投格：第 5~9 列（原版 `SetupBungeeDrop()` 的 `aGridX = 4 .. MAX_GRID_SIZE_X - 1`）
	/// </summary>
	public const int DROP_FIRST_COL = 4;

	public const int DROP_LAST_COL = 8;

	/// <summary>
	/// 首周目开场 11 句（原版 `CRAZY_DAVE_1301`~`1311`）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"花园很漂亮，对吧？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你随时都可以从主菜单那里来到这个花园。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"现在是时间保卫你的房子了！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我不得不警告你…" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你会讨厌下一关的。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么？ 因为接下来是一个接一个的飞贼僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我讨厌这些糊涂的飞贼僵尸!!!" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我恨他们！！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"恨它们的那种执着劲！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"还有那种报复心！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"啊—啊—啊—那个白痴来啦！" } },
	};

	/// <summary>
	/// 重打 / 二周目只念警告那 8 句（原版 `CutScene` 的 `1304` 起）
	/// </summary>
	public static readonly GodotArray DAVE_REPLAY = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我不得不警告你…" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你会讨厌下一关的。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么？ 因为接下来是一个接一个的飞贼僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我讨厌这些糊涂的飞贼僵尸!!!" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我恨他们！！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"恨它们的那种执着劲！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"还有那种报复心！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"啊—啊—啊—那个白痴来啦！" } },
	};

	/// <summary>
	/// 本波还能空投的格（`Vector2i(x = 列, y = 行)`）；每波取完就重铺
	/// </summary>
	private Godot.Collections.Array<Vector2I> _drop_cells = new Godot.Collections.Array<Vector2I> {  };

	public Adventure0505()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_05.gd:58");
	}

	/// <summary>
	/// 流程：铺花盆 → 戴夫开场 → 预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 →
	/// 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 花盆排在最前：屋顶没有盆就无处可种。传送带关没有 `choose_card()`，
	/// 镜头归位要自己写（`camera_back()`），卡槽用 `show_seed_bank()` 落下。
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_05.gd:100");
	}

	/// <summary>
	/// 本波进场：常规僵尸全部由蹦极吊下来；旗帜波另加 5 只偷植物的蹦极
	///
	/// 「出哪些僵尸」仍由 `ZombieWaves` / 预生成表决定，这里只换进场方式；
	/// 空投的僵尸与蹦极同帧生成，落地才放开（见 `ZombieBungeeComponent.setup_drop()`）。
	/// </summary>
	public override Godot.Collections.Array<Zombie> spawn_wave_zombies(ZombieSpawner spawner, Godot.Collections.Array<StringName> zombie_ids, int wave, bool is_flag)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_05.gd:121");
	}

	#region 空投

	/// <summary>
	/// 把一只僵尸连同一只空投蹦极放到同一格（原版 `Zombie::BungeeDropZombie()`）
	/// </summary>
	public Zombie _drop_zombie(BattleManager manager, StringName zombie_id, int wave)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_05.gd:150");
	}

	/// <summary>
	/// 取一个本波还没用过的空投格（原版 `SetupBungeeDrop()` + 权重取后置 1 的口径）
	/// </summary>
	public Vector2I _take_drop_cell(BattleManager manager)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_05.gd:172");
	}

	/// <summary>
	/// 铺满本波的候选空投格：第 5~9 列 × 全部可用行
	/// </summary>
	public void _fill_drop_cells(BattleManager manager)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_05.gd:181");
	}

	/// <summary>
	/// 蹦极没建出来（模组删了类型 / 场次关闭）时的兜底：僵尸直接落在目标格并开走
	/// </summary>
	public void _release_without_bungee(BattleManager manager, Zombie carried, Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_05_05.gd:192");
	}

	#endregion
}
