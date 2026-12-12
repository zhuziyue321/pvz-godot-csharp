using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 5-10：屋顶·夜，**最终 boss 关**（原版僵王博士战）。
///
/// 本关不选卡、不花阳光、不掉天降阳光，走传送带：
/// 花盆 55 / 西瓜投手 10 / 火爆辣椒 12 / 卷心菜投手 10 / 玉米投手 5 / 寒冰菇 8
/// （原版 `Challenge::GetChallengeDefinition()` 的 `IsFinalBossLevel()` 分支）。
/// 开局皮带上就有 4 张（卷心菜 / 辣椒 / 卷心菜 / 寒冰菇，原版 `Challenge::StartLevel()` 塞的），
/// 之后每 3.5 秒（400 tick × 0.875）来一张；出卡间隔倍率 0.875（原版
/// `Challenge::UpdateConveyorBelt()` 的 `aConveyorSpeedMultiplier = 0.875`）。
///
/// 僵尸全部由僵王投放，没有自然波次 / 旗帜波：`is_final_boss` 会把流程那几支关掉，
/// 开战那一刻 `battle_event_start_battle` 调宿主 `spawn_final_boss()`。
/// 胜负只看僵王：头收回 + 死亡动画播完 → `BattleManager` 转发 `notify_defeated()` → 判胜。
///
/// 首通奖励是银向日葵（`LootAwards` 按第 50 关算，不写 `complete_loot`）。
/// 机制与差异见 `docs/模块/关卡5-10.md`。
///
/// 移植自 `src/core/battle/levels/adventure_05_10.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0510 : BattleLevel
{
	/// <summary>
	/// 第 9 列（下标 8）禁种：原版 `Challenge::GetPlantingRestriction()` 对
	/// `IsFinalBossLevel() &amp;&amp; theGridX &gt;= 8` 返回 `PLANTING_NOT_HERE`，给僵王脚下留空
	/// </summary>
	public const int LAST_PLANTABLE_COLUMN = 7;

	/// <summary>
	/// 第 9 列禁种时弹的字幕（原版那一支原样是 `[PLANTING_NOT_HERE]`，不另给建议）
	/// </summary>
	public const string BOSS_FEET_ADVICE = "僵王脚下种不了";

	/// <summary>
	/// 空盆少于这个数时三种投手掉价（原版 1955-2058：≤2 → ÷5、≤5 → ÷3）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> PULT_IDS = new Godot.Collections.Array<StringName> { "pvz:melon_pult", "pvz:cabbage_pult", "pvz:kernel_pult" };

	/// <summary>
	/// 首通开场 11 句（原版 `[CRAZY_DAVE_2300]`~`2310`、`CutScene` 的 `mCrazyDaveDialogStart = 2300`）：
	/// 戴夫把「僵王的弱点」说到一半，最后一句只剩 `{MOUTH_SMALL_OH}`，然后被蹦极僵尸拎走
	/// （原版 `AdvanceCrazyDaveDialog()` 走完台词 → `anim_grab` + `SOUND_BUNGEE_SCREAM`）。
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"哦哦，他在这里。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你最好做好准备。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"这将会是一场大战役！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"听好，那么，我知道他的弱点是：" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你必须攻击他的胰腺！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"噢，不，那是不同的一只……" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你必须……呃……踢他的……" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"唔……" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你必须按 上上下下左右……" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"呃……" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"等等，我想起来了！它是……{MOUTH_SMALL_OH}" } },
	};

	public Adventure0510()
	{
		
		adventure_level = 50;
		display_name = "5-10";
		scene_id = BattleScenes.BOSS;
		wave_count = 30;
		// 开战 2 秒后摄像机归位（本关没有自然波次，这个值只影响流程里的等待）
		first_wave_delay = 2.0f;
		// 进关直接停草坪，不走「先拍房子」的入场镜头（原版僵王关 CAM_POS_ORI）
		camera_init_x = BattleCamera.CAM_POS_ORI;
		// 原版 `gZombieAllowedLevels` 第 50 关一行：只作兜底，实际出怪走 `boss_zombie_pool`
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:jack_in_the_box",
			"pvz:bungee", "pvz:ladder", "pvz:catapult", "pvz:gargantuar", "pvz:imp",
		};
		// 僵王投放表（原版 `gBossZombieList`）：35 秒后从这里随机，第 1 行去掉巨人
		boss_zombie_pool = new Godot.Collections.Array<StringName>
		{
			"pvz:cone", "pvz:bucket", "pvz:football", "pvz:pole_vaulter",
			"pvz:jack_in_the_box", "pvz:ladder", "pvz:zomboni", "pvz:catapult",
			"pvz:pogo", "pvz:newspaper", "pvz:screen_door", "pvz:gargantuar",
		};
		is_final_boss = true;
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		// 开局塞 4 张（原版 `Challenge::StartLevel()`），并把补卡计时推到 10 秒
		conveyor_initial_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:cabbage_pult", "pvz:jalapeno", "pvz:cabbage_pult", "pvz:ice_shroom",
		};
		conveyor_initial_delay = 10.0f;
		// 原版 `aConveyorSpeedMultiplier = 0.875`（间隔 400 / 425 / 500 / 1000 tick 各乘一遍）
		conveyor_interval_scale = 0.875f;
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:flower_pot", "pvz:melon_pult", "pvz:jalapeno",
			"pvz:cabbage_pult", "pvz:kernel_pult", "pvz:ice_shroom",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:flower_pot" }, { "weight", 55 } },
			new GodotDictionary { { "card", "pvz:melon_pult" }, { "weight", 10 } },
			new GodotDictionary { { "card", "pvz:jalapeno" }, { "weight", 12 } },
			new GodotDictionary { { "card", "pvz:cabbage_pult" }, { "weight", 10 } },
			new GodotDictionary { { "card", "pvz:kernel_pult" }, { "weight", 5 } },
			new GodotDictionary { { "card", "pvz:ice_shroom" }, { "weight", 8 } },
		};
	}

	/// <summary>
	/// 流程：铺 4 列花盆 → 镜头归位 → 首通戴夫开场（被蹦极僵尸拎走）→ 卡槽落下 →
	/// 小推车 → 准备安放植物 → 传送带开转 → 开战（僵王登场）→ 结算
	///
	/// 没有预览僵尸 / 选卡：本关一只都不自然出，僵王开战即出场。
	/// 戴夫排在卡槽落下之前：原版 `CutScene` 的 `aTimeSeedBankOnStart` 本来就加上
	/// `mCrazyDaveTime`（首通还额外 +4000 给拎走那一段），入场演出在卡槽之前。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await plant_flower_pot_columns(4);
		await camera_back();
		// 原版只在「首通 + 冒险模式 + 不是重开」时走这段（`IsFirstTimeAdventureMode()`）
		if (!is_cleared())
			await dave_dialog(DAVE_OPENING, true);
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}

	/// <summary>
	/// 僵王脚下（第 9 列）禁种（原版 `Challenge::GetPlantingRestriction()`）
	/// </summary>
	public override string get_cell_plant_reject_reason(PlantDef _def, int _lane, int col)
	{
				if (col > LAST_PLANTABLE_COLUMN)
			return BOSS_FEET_ADVICE;
		return "";
	}

	/// <summary>
	/// 传送带权重：照原版 `Challenge::UpdateConveyorBelt()` 的 `IsFinalBossLevel()` 分支
	///
	///   1. 花盆随「场上 + 带上」的总数线性衰减：`TodAnimateCurve(0, 35, total, 55, 1)`；
	///   2. 花盆按 `TodAnimateCurve` 算完后，砸车相位（`PHASE_BOSS_DROP_RV`）直接顶到 500；
	///   3. 三种投手：空盆 ≤ 2 → ÷5、≤ 5 → ÷3（没盆可种，投手再刷也没用）；
	///   4. 通用传送带规则：带上同款 ≥ 4 → 1、≥ 3 → 5、与上一张相同 → ÷2。
	/// </summary>
	public override int conveyor_weight_for(StringName card_id, int weight, SeedBank bank, Node battlefield)
	{
				if (bank == null)
			return weight;
		var manager = battlefield as BattleManager;
		int on_belt = bank.count_conveyor_card(card_id);
		int total = on_belt;
		if (manager != null)
			total += _count_plants(manager, card_id);
		int result = weight;
		if (card_id == "pvz:flower_pot")
		{
			// 35 个（场上 + 带上）时衰减到 1：`TodAnimateCurve` 的线性插值
			float t = Mathf.Clamp((float)total / 35.0f, 0.0f, 1.0f);
			result = Mathf.RoundToInt(Mathf.Lerp((float)weight, 1.0f, t));
			if (manager != null && manager.is_boss_dropping_rv())
				result = 500;
		}
		else if (PULT_IDS.Contains(card_id) && manager != null)
		{
			int empty = manager.count_empty_flower_pots();
			if (empty <= 2)
				result = (int)(result / 5.0f);
			else if (empty <= 5)
				result = (int)(result / 3.0f);
		}
		if (on_belt >= 4)
			result = 1;
		else if (on_belt >= 3)
			result = Mathf.Min(result, 5);
		if (bank.last_conveyor_card == card_id)
			result = (int)(result / 2.0f);
		return Mathf.Max(result, 0);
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
				count += 1;
		}
		return count;
	}

	/// <summary>
	/// 僵王战：僵尸全部由僵王投放，没有自然波次 / 旗帜波 / 最后一波大字
	/// （迷你游戏「僵尸博士的复仇」继承本关，同一套）
	/// </summary>
	protected override void configure_mode_flow(BattleFlow flow)
	{
		base.configure_mode_flow(flow);
		if (!is_final_boss)
			return;
		flow.spawn_waves = false;
		flow.use_flag_waves = false;
		flow.use_final_wave_banner = false;
	}
}
