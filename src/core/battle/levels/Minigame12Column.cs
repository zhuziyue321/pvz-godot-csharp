using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 迷你游戏 12「排山倒海」（原版 `GAMEMODE_CHALLENGE_COLUMN` / `Column Like You See 'Em`）。
///
/// 屋顶关，三件事叠在一起：
///   · **一列种植**：种一张卡时同一列的 5 行各补一株（`plants_whole_column`，实现在
///     `BattleManager.place_plant()` 之后的整列补种里），卡与阳光只扣一次；
///   · **传送带**：不选卡、没有阳光，皮带只抽花盆 / 西瓜投手 / 大嘴花 / 南瓜头 / 火爆辣椒 /
///     窝瓜，花盆按「场上 + 带上」的总数从 155 线性衰减到 1；补卡间隔 ×3（原版
///     `aConveyorSpeedMultiplier = 3.0`）；
///   · **开局就是第 10 波**：原版 `Challenge::StartLevel()` 把 `mCurrentWave` 直接推到 9，
///     30 波里只打后 21 波，第一波就是旗帜波；每波点数 ×6，第 20 波补 3 只巨人、第 30 波补 5 只。
///
/// 原版 `Board::PickZombieWaves()` 的 COLUMN 分支还固定往「0 起第 5 / 8 波」塞 10 只梯子 /
/// 10 只玩偶匣——这两波在本关的数据下永远轮不到（开局已经过了），照抄保留条件判断。
///
/// 移植自 `src/core/battle/levels/minigame_12_column.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Minigame12Column : BattleLevel
{
	/// <summary>
	/// 原版 `aConveyorSpeedMultiplier = 3.0`：400 / 425 / 500 / 1000 tick 各乘 3
	/// </summary>
	public const float CONVEYOR_SPEED_MULTIPLIER = 3.0f;

	/// <summary>
	/// 原版 `mZombieCountDown = 750`（7.5 秒）：本关不按 25~31 秒一波走
	/// </summary>
	public const float ZOMBIE_COUNTDOWN_SECONDS = 7.5f;

	/// <summary>
	/// 原版花盆权重衰减上限：`TodAnimateCurve(0, 45, total, 155, 1)`
	/// </summary>
	public const int POT_WEIGHT_FULL_COUNT = 45;

	public const int POT_WEIGHT_START = 155;

	public const int POT_WEIGHT_END = 1;

	public Minigame12Column()
	{
		adventure_level = 0;
		display_name = "排山倒海";
		scene_id = BattleScenes.ROOF;
		// 原版 `mNumWaves = 30`（挑战关固定 30 波）
		wave_count = 30;
		// 开局从第 10 波起发（原版 `mCurrentWave = 9`，0 起）：第一波即旗帜波
		start_wave = 10;
		// 原版 `mZombieCountDown = 2400`：开战 24 秒走到 5 tick，进旗帜波的大波倒计时，再 7.5 秒发波
		first_wave_delay = 24.0f;
		// 整列种植：种一张卡补满同一列的 5 行
		plants_whole_column = true;
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		plays_conveyor_music = true;
		// 原版开局 6 张卡（`SeedBank::AddSeed` ×6）+ 补卡计时 1000 tick
		conveyor_initial_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:potato_mine", "pvz:tall_nut", "pvz:melon_pult",
			"pvz:magnet_shroom", "pvz:coffee_bean", "pvz:melon_pult",
		};
		conveyor_initial_delay = 10.0f;
		conveyor_interval_scale = CONVEYOR_SPEED_MULTIPLIER;
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:flower_pot", "pvz:melon_pult", "pvz:chomper",
			"pvz:pumpkin", "pvz:jalapeno", "pvz:squash",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:flower_pot" }, { "weight", POT_WEIGHT_START } },
			new GodotDictionary { { "card", "pvz:melon_pult" }, { "weight", 5 } },
			new GodotDictionary { { "card", "pvz:chomper" }, { "weight", 5 } },
			new GodotDictionary { { "card", "pvz:pumpkin" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:jalapeno" }, { "weight", 10 } },
			new GodotDictionary { { "card", "pvz:squash" }, { "weight", 10 } },
		};
		// 原版每波点数 ×6（`aZombiePoints *= 6`）
		zombie_points_multiplier = 6.0f;
		// 原版允许列表只有这四种；梯子 / 玩偶匣 / 巨人由固定规则塞（见 `decorate_wave()`）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:football",
		};
		// 挑战关的出怪表整行全开：随机抽怪不按僵尸的 `first_wave` 卡
		respect_zombie_first_wave = false;
	}

	/// <summary>
	/// 本关节奏：普通波间隔固定 7.5 秒（原版 `mZombieCountDown = 750`），
	/// 本波打剩下 50~65% 血量时照常提前到 2 秒（原版 `mZombieCountDown = 200` 那一支），
	/// 下一波是旗帜波时不提前。
	/// </summary>
	public override void configure_flow(BattleFlow flow, BattleSceneSetting scene, int round_index = 1, int base_wave_override = -1)
	{
		base.configure_flow(flow, scene, round_index, base_wave_override);
		if (flow == null)
		{
			return;
		}
		flow.wave_interval_seconds = ZOMBIE_COUNTDOWN_SECONDS;
		flow.wave_interval_range_seconds = 0.0f;
	}

	/// <summary>
	/// 流程：铺 8 列花盆 → 预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 → 准备安放植物 →
	/// 传送带开转 → 开战 → 结算
	///
	/// 不选卡，卡槽按原版「不选卡关」整段后移，落到镜头归位之后（走 `show_seed_bank()`）。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		await plant_flower_pot_columns(8);
		await preview_zombie();
		await camera_back();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}

	/// <summary>
	/// 传送带权重：照原版 `Challenge::UpdateConveyorBelt()` 的 `IsColumnLevel()` 分支
	///
	///   1. 花盆随「场上 + 带上」总数线性衰减：`TodAnimateCurve(0, 45, total, 155, 1)`；
	///   2. 通用传送带规则：带上同款 ≥ 4 → 1、≥ 3 → 5、与上一张相同 → ÷2。
	/// </summary>
	public override int conveyor_weight_for(StringName card_id, int weight, SeedBank bank, Node battlefield)
	{
		if (bank == null)
		{
			return weight;
		}
		var manager = battlefield as BattleManager;
		int on_belt = bank.count_conveyor_card(card_id);
		int total = on_belt;
		if (manager != null)
		{
			total += _count_plants(manager, card_id);
		}
		int result = weight;
		if (card_id == "pvz:flower_pot")
		{
			float t = Mathf.Clamp((float)total / (float)POT_WEIGHT_FULL_COUNT, 0.0f, 1.0f);
			result = Mathf.RoundToInt(Mathf.Lerp((float)POT_WEIGHT_START, (float)POT_WEIGHT_END, t));
		}
		if (on_belt >= 4)
		{
			result = 1;
		}
		else if (on_belt >= 3)
		{
			result = 5;
		}
		else if (bank.last_conveyor_card == card_id)
		{
			result = (int)(result / 2.0f);
		}
		return Mathf.Max(result, 0);
	}

	/// <summary>
	/// 固定塞怪（原版 `Board::PickZombieWaves()` 的 COLUMN 分支，排在「最后一波补齐」之后、
	/// 随机抽点之前）：
	///   · 0 起第 5 波（5 % 10 == 5）补 10 只梯子僵尸；
	///   · 0 起第 8 波补 10 只玩偶匣僵尸；
	///   · 0 起第 19 波补 3 只巨人、第 29 波（最后一波）补 5 只巨人。
	/// </summary>
	public override Godot.Collections.Array<StringName> decorate_wave(Godot.Collections.Array<StringName> wave_ids, int wave, int _total, int _round_index)
	{
		var ids = new Godot.Collections.Array<StringName>();
		if (wave_ids != null)
		{
			foreach (StringName zombie_id in wave_ids)
			{
				ids.Add(zombie_id);
			}
		}
		int index = Math.Max(wave - 1, 0);
		if (index % 10 == 5)
		{
			_add_zombies(ids, "pvz:ladder", 10);
		}
		if (index % 10 == 8)
		{
			_add_zombies(ids, "pvz:jack_in_the_box", 10);
		}
		if (index == 19)
		{
			_add_zombies(ids, "pvz:gargantuar", 3);
		}
		if (index == 29)
		{
			_add_zombies(ids, "pvz:gargantuar", 5);
		}
		return ids;
	}

	/// <summary>
	/// 场上某种植物的存活数（原版 `CountPlantByType()`）
	/// </summary>
	public int _count_plants(BattleManager manager, StringName plant_id)
	{
		int count = 0;
		foreach (Plant plant in manager.get_plants())
		{
			if (plant != null && GodotObject.IsInstanceValid(plant) && plant.is_alive() && plant.id == plant_id)
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 往一波里补固定僵尸（原版 `PutZombieInWave()`）
	///
	/// 原版这里是把类型写进 `mZombiesInWave` 的定长数组（50 格），点数已顶到 50 只的波次再补
	/// 就是越界写；本作不照抄这个坑，超出 50 只也照发（末波 5 只巨人不能被吞掉）。
	/// </summary>
	private static void _add_zombies(Godot.Collections.Array<StringName> ids, StringName zombie_id, int count)
	{
		for (int i = 0; i < count; i += 1)
		{
			ids.Add(zombie_id);
		}
	}
}
