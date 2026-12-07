using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 5-1：屋顶·白天，10 波（原版第 41 关，**屋顶第一关**）。
///
/// 屋顶是裸斜面：没有花盆什么都种不下。本关开局先沿第 1~4 列整列铺 20 个花盆
/// （原版 `CutScene` 的 `plant_flower_pot_columns(4)`），通关奖励是花盆种子包，
/// 之后玩家才能自己带盆上屋顶。斜坡的 y 由 `BattleMap.grid_to_pixel()` /
/// `get_zombie_y()` 给，规则见 `docs/模块/战斗.md`。
///
/// 新僵尸是**蹦极僵尸**（`pvz:bungee`，原版 `mStartingLevel = 41` /
/// `mFirstAllowedWave = 10`）：只在最后一波进随机池，空降偷走一格最上面的植物，
/// 行为见 `docs/模块/僵尸.md` §蹦极。
///
/// 首周目开场戴夫讲 4 句（原版 `CRAZY_DAVE_901`~`904`，文本照 `../Dream` 的
/// `data/dave/dialog/adventure_05_01_opening.tres`）。重打不再播。
/// 首通奖励是花盆种子包（`LootAwards` 按第 41 关算，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_05_01.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0501 : BattleLevel
{
	/// <summary>
	/// 首周目开场 4 句（原版 `CRAZY_DAVE_901`~`904`）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"哇——！他们甚至在你的屋顶上找到条路！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"真是些有恒心的僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"考虑到你屋顶的角度，你会需要用到卷心菜投手的。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"记住这点，你会平安无事的！" } },
	};

	public Adventure0501()
	{
		
		adventure_level = 41;
		display_name = "5-1";
		scene_id = BattleScenes.ROOF;
		wave_count = 10;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 41 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bungee",
		};
	}

	/// <summary>
	/// 流程：铺花盆 → 戴夫开场（仅首周目）→ 预览僵尸 → 选卡 → 小推车 →
	/// 准备安放植物 → 开战 → 结算
	///
	/// 花盆必须排在戴夫开口之前：屋顶没有盆就无处可种，玩家在台词期间就该看见种植位。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 花盆排在最前：屋顶没有盆就无处可种
		await plant_flower_pot_columns(4);
		if (!is_cleared())
			await dave_dialog(DAVE_OPENING);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
