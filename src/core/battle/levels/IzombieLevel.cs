using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 益智模式「我是僵尸」的公共底座（原版 `GAMEMODE_PUZZLE_I_ZOMBIE_1..9` + `_ENDLESS`）
///
/// 和解谜页的「花瓶终结者」是对称的一套：
///   · 场上没有玩家植物，只有**纸板植物**（棕褐剪影，照常攻击 / 产阳光被禁）；
///   · 每行第 0 列外一颗脑子（280 血，僵尸攻击框压到左沿 ≤20 才开始啃）；
///   · 卡槽里是**僵尸卡**：点草坪放僵尸，普通僵尸只能放红线右侧，蹦极只能投到植物区；
///   · 吃光 5 颗脑子判胜；僵尸走出左沿只是退场，不判负（`BattleManager` 的我是僵尸分支）；
///   · 阳光 150 开局、不掉天空阳光、没有小推车、没有波次。
///
/// 植物盘逐格抄 `Challenge::IZombieInitLevel()`（`Lawn/Challenge.cpp` 4971~5197）；
/// 卡组抄 `Board::InitLevel()` 的 `GAMEMODE_PUZZLE_I_ZOMBIE_*` 分支（`Lawn/Board.cpp` 1793~1879）。
/// 无尽关按原版 `mSurvivalStage` 的思路做简化：每轮 8 株向日葵 / 小喷菇 + 17 株轮换阵型。
///
/// 移植自 `src/core/battle/levels/izombie_level.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class IzombieLevel : BattleLevel
{
	/// <summary>
	/// 九张盘（下标 = 解谜页「我是僵尸」组内的序号，见 `ChallengeDefs.puzzle_local_index()`）
	/// </summary>
	public static readonly GodotArray STAGES = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)4 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:normal", (Variant)"pvz:bucket", (Variant)"pvz:football" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)7 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:squash" }, { (Variant)"count", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)6 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)2 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)4 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:normal", (Variant)"pvz:screen_door", (Variant)"pvz:bucket" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:spikeweed" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)2 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:spikeweed" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)2 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:spikeweed" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)4 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)4 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:normal", (Variant)"pvz:bucket", (Variant)"pvz:digger" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:potato_mine" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)2 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:potato_mine" }, { (Variant)"col", (Variant)2 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)2 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:torchwood" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:torchwood" }, { (Variant)"count", (Variant)2 }, { (Variant)"right_only", (Variant)true } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)5 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)7 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:split_pea" }, { (Variant)"count", (Variant)1 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)4 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:normal", (Variant)"pvz:bucket", (Variant)"pvz:ladder" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:wall_nut" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)2 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:wall_nut" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:wall_nut" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)2 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:wall_nut" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:wall_nut" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)2 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:fume_shroom" }, { (Variant)"count", (Variant)2 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)4 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)4 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:normal", (Variant)"pvz:bucket", (Variant)"pvz:bungee", (Variant)"pvz:balloon" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)3 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:cactus" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:cactus" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:magnet_shroom" }, { (Variant)"count", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)5 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)8 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)2 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)5 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:normal", (Variant)"pvz:pole_vaulter", (Variant)"pvz:bucket", (Variant)"pvz:gargantuar" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:garlic" }, { (Variant)"col", (Variant)4 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:garlic" }, { (Variant)"col", (Variant)4 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)3 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)3 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:torchwood" }, { (Variant)"count", (Variant)2 }, { (Variant)"right_only", (Variant)true } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:spikeweed" }, { (Variant)"count", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)5 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:squash" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:kernel_pult" }, { (Variant)"count", (Variant)2 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)5 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:normal", (Variant)"pvz:pole_vaulter", (Variant)"pvz:bucket", (Variant)"pvz:dancer" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)4 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"col", (Variant)4 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)6 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:potato_mine" }, { (Variant)"count", (Variant)9 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:chomper" }, { (Variant)"count", (Variant)8 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)5 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:imp", (Variant)"pvz:cone", (Variant)"pvz:bucket", (Variant)"pvz:bungee", (Variant)"pvz:digger", (Variant)"pvz:ladder" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:wall_nut" }, { (Variant)"count", (Variant)3 }, { (Variant)"right_only", (Variant)true } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:magnet_shroom" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)8 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:squash" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:potato_mine" }, { (Variant)"count", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)8 } } } } },
		(Variant)new GodotDictionary { { (Variant)"columns", (Variant)6 }, { (Variant)"cards", (Variant)new GodotArray { (Variant)"pvz:imp", (Variant)"pvz:cone", (Variant)"pvz:pole_vaulter", (Variant)"pvz:bucket", (Variant)"pvz:bungee", (Variant)"pvz:digger", (Variant)"pvz:ladder", (Variant)"pvz:football" } }, { (Variant)"layout", (Variant)new GodotArray { (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:tall_nut" }, { (Variant)"col", (Variant)5 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:torchwood" }, { (Variant)"col", (Variant)5 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:potato_mine" }, { (Variant)"count", (Variant)4 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)2 }, { (Variant)"row", (Variant)0 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)2 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:threepeater" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:snow_pea" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:split_pea" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)1 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:chomper" }, { (Variant)"count", (Variant)3 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)2 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:squash" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)2 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:peashooter" }, { (Variant)"count", (Variant)3 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)2 }, { (Variant)"row", (Variant)3 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:sunflower" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:fume_shroom" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:scaredy_shroom" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:starfruit" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:split_pea" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } }, (Variant)new GodotDictionary { { (Variant)"plant", (Variant)"pvz:magnet_shroom" }, { (Variant)"count", (Variant)1 }, { (Variant)"row", (Variant)4 } } } } },
	};

	/// <summary>
	/// 无尽卡组（原版 9 张）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> ENDLESS_CARDS = new Godot.Collections.Array<StringName>
	{
		"pvz:imp",
		"pvz:cone",
		"pvz:pole_vaulter",
		"pvz:bucket",
		"pvz:bungee",
		"pvz:digger",
		"pvz:ladder",
		"pvz:football",
		"pvz:dancer",
	};

	/// <summary>
	/// 无尽公共前排：向日葵 + 小喷菇共 8 株（原版 `aSunflowerCount + aPuffshroomCount`）
	/// </summary>
	public const int ENDLESS_SUN_PLANTS = 8;

	/// <summary>
	/// 用九张盘里的第几张（0..8）；无尽关不看这个
	/// </summary>
	public int stage_index = 0;

	/// <summary>
	/// 本关在挑战表里的下标（`ChallengeDefs.ENTRIES` / `PlayerChallenge...` 的 key）
	/// </summary>
	public int challenge_index = -1;

	/// <summary>
	/// 一口脑子 = 进度条一格（原版 `I_ZOMBIE_WINNING_SCORE`，等于草坪行数 5）
	/// </summary>
	public const int BRAINS_TO_WIN = 5;

	/// <summary>
	/// 本局宿主（`_run_flow` 里存一份：基类的 `_host` 是私有的，进度条要自己问管理器）
	/// </summary>
	private BattleScreen _screen = null;

	public IzombieLevel()
	{
				display_name = "";
		adventure_level = 0;
		// 原版 `Board::InitLevel()` 的 `GAMEMODE_PUZZLE_I_ZOMBIE_*` 分支给 `BACKGROUND_2_NIGHT`
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = 20;
		camera_init_x = BattleCamera.CAM_POS_ORI;
		can_choose_cards = false;
		starting_sun = 150;
		drop_sky_sun = false;
		has_lawn_mowers = false;
		show_shovel = false;
		is_izombie = true;
		// 子类只写挑战表下标 / 显示名 / 用第几盘：这里用虚调用拿到它们（与 GDScript 的动态派发同义）
		configure();
		var stage = (GodotDictionary)STAGES[Mathf.Clamp(stage_index, 0, STAGES.Count - 1)];
		izombie_plant_columns = stage["columns"].AsInt32();
		starting_cards = _to_card_ids((GodotArray)stage["cards"]);
		card_slot_count = starting_cards.Count;
		foreach (Variant raw_entry in (GodotArray)stage["layout"])
			izombie_layout.Add((GodotDictionary)raw_entry);
		if (is_izombie_endless)
		{
			izombie_plant_columns = 5;
			starting_cards = new Godot.Collections.Array<StringName>();
			foreach (StringName card in ENDLESS_CARDS)
				starting_cards.Add(card);
			card_slot_count = starting_cards.Count;
		}
	}

	public Godot.Collections.Array<StringName> _to_card_ids(GodotArray raw)
	{
				var cards = new Godot.Collections.Array<StringName>();
		foreach (Variant card in raw)
			cards.Add(card.AsStringName());
		return cards;
	}

	/// <summary>
	/// 子类覆写：写挑战表下标 / 显示名 / 用第几盘（无尽关把 [member is_izombie_endless] 打开）
	/// </summary>
	public virtual void configure()
	{
		
	}

	public override async Task run_flow(Node host)
	{
				bind_host(host);
		_screen = host as BattleScreen;
		await set_seed_bank();
		if (_is_cancelled())
			return;
		await izombie_battle();
		if (_is_cancelled())
			return;
		// 无尽关不结算：一轮清完直接续下一轮（原版 `PuzzleNextStageClear()`）
		if (!is_izombie_endless)
			await gain();
	}

	/// <summary>
	/// 无尽第 [param stage] 轮的植物盘（0 起）：8 株产阳光植物 + 17 株按轮轮换的阵型，共 25 格
	///
	/// 原版按 `mSurvivalStage` 随机挑「输出 / 爆炸 / 倾斜 / 穿刺 / 恢复 / 综合 / 控制 / 即死」阵；
	/// 这里按轮次轮流取三种，数量对齐原版 25 格（5 列 × 5 行）。
	/// </summary>
	public override Godot.Collections.Array<GodotDictionary> get_izombie_layout(int stage = 0)
	{
				if (!is_izombie_endless)
			return izombie_layout;
		int puff = 0;
		if (stage == 1)
			puff = 1;
		else if (stage >= 2)
			puff = Mathf.Clamp(2 + Mathf.FloorToInt((float)stage / 3.0f), 2, 5);
		var layout = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "plant", "pvz:sunflower" }, { "count", ENDLESS_SUN_PLANTS - puff } },
		};
		if (puff > 0)
			layout.Add(new GodotDictionary { { "plant", "pvz:puff_shroom" }, { "count", puff } });
		switch (stage % 3)
		{
			case 0:
				layout.Add(new GodotDictionary { { "plant", "pvz:snow_pea" }, { "count", 9 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:split_pea" }, { "count", 4 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:repeater" }, { "count", 4 } });
				break;
			case 1:
				layout.Add(new GodotDictionary { { "plant", "pvz:potato_mine" }, { "count", 9 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:chomper" }, { "count", 8 } });
				break;
			default:
				layout.Add(new GodotDictionary { { "plant", "pvz:wall_nut" }, { "count", 1 }, { "right_only", true } });
				layout.Add(new GodotDictionary { { "plant", "pvz:torchwood" }, { "count", 1 }, { "right_only", true } });
				layout.Add(new GodotDictionary { { "plant", "pvz:potato_mine" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:chomper" }, { "count", 2 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:peashooter" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:split_pea" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:kernel_pult" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:threepeater" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:snow_pea" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:squash" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:fume_shroom" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:umbrella_leaf" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:starfruit" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:magnet_shroom" }, { "count", 1 } });
				layout.Add(new GodotDictionary { { "plant", "pvz:spikeweed" }, { "count", 2 } });
				break;
		}
		return layout;
	}

	/// <summary>
	/// 进度条：吃掉的脑子 / 5（原版 `Challenge::IZombieEatBrain()` 里
	/// `mProgressMeterWidth = TodAnimateCurve(0, I_ZOMBIE_WINNING_SCORE, mChallengeScore, ...)`）
	///
	/// 本关没有波次（`spawn_waves = false`），条只能靠这里给比例才会显示；
	/// 原版 `Board::HasProgressMeter()` 把我是僵尸列在「宽度 0 也画」的头一批里，所以返回 0 而不是 -1。
	/// </summary>
	public override float get_progress_ratio_override()
	{
				var director = _screen != null && GodotObject.IsInstanceValid(_screen) ? _screen.get_izombie_director() : null;
		if (director == null)
			return 0.0f;
		return Mathf.Clamp((float)director.get_brains_eaten() / BRAINS_TO_WIN, 0.0f, 1.0f);
	}

	/// <summary>
	/// 进度条正中写「脑子/5 吃掉的脑子」（原版 `DrawProgressMeter()` 的 I_ZOMBIE 分支：
	/// `%d/%d [BRAINS]`）
	/// </summary>
	public override string get_progress_meter_text()
	{
				var director = _screen != null && GodotObject.IsInstanceValid(_screen) ? _screen.get_izombie_director() : null;
		if (director == null)
			return "";
		int eaten = Mathf.Clamp(director.get_brains_eaten(), 0, BRAINS_TO_WIN);
		return $"{eaten}/{BRAINS_TO_WIN} {LawnStrings.get("BRAINS", "吃掉的脑子")}";
	}

	/// <summary>
	/// 本局战斗管理器（宿主还在、管理器已建好才有；没建好返回 null）
	/// </summary>
	public BattleManager _manager()
	{
				if (_screen == null || !GodotObject.IsInstanceValid(_screen))
			return null;
		var manager = _screen.get_battle_manager();
		return manager != null && GodotObject.IsInstanceValid(manager) ? manager : null;
	}

	/// <summary>
	/// 无尽：一轮吃完把轮数落盘（原版 `PuzzleSaveStreak()`；输了也不丢）
	/// </summary>
	public override void on_izombie_round_cleared(int round)
	{
				if (!is_izombie_endless)
			return;
		int record = ChallengeProgress.save_izombie_streak(challenge_index, round);
		Log.Info($"我是僵尸无尽：第 {round} 轮清完，最高记录 {record}");
	}

	/// <summary>
	/// 我是僵尸没有波次：胜负由脑子层判（5 颗吃完 / 无僵尸且没钱）
	/// </summary>
	protected override void configure_mode_flow(BattleFlow flow)
	{
		base.configure_mode_flow(flow);
		flow.spawn_waves = false;
		flow.use_flag_waves = false;
	}
}
