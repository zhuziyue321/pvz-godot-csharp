using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 2-7：前院·夜晚，20 波（第 10 / 20 波旗帜）。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 17 关允许表：普通 / 旗帜 / 路障 / 铁网门 / 橄榄球（铁桶 / 报纸在 17 关是 0）。
/// 没有新登场僵尸；铁网门与橄榄球沿用前面的登场关。
/// 墓碑变多：4 列 1、5 列 2、6 列 2、7 列 3、8 列 3（共 11 座，原版 `mLevel == 17/18/19` 那一支）。
///
/// 移植自 `src/core/battle/levels/adventure_02_07.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0207 : BattleLevel
{
	public Adventure0207()
	{
				adventure_level = 17;
		display_name = "2-7";
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 17 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:screen_door", "pvz:football",
		};
		// 开场墓碑：第 4 列 1 座、第 5 列 2 座、第 6 列 2 座、第 7 列 3 座、第 8 列 3 座
		grave_stones = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "col", 4 }, { "count", 1 } },
			new GodotDictionary { { "col", 5 }, { "count", 2 } },
			new GodotDictionary { { "col", 6 }, { "count", 2 } },
			new GodotDictionary { { "col", 7 }, { "count", 3 } },
			new GodotDictionary { { "col", 8 }, { "count", 3 } },
		};
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 立墓碑 → 小推车 → 准备安放植物 → 开战 → 结算
	/// 首通奖励走 `LootAwards`：第 17 关是寒冰菇种子包。
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 戴夫的卡槽推销排在开场预览之前（原版 `CutScene` 的开场段）
		await dave_sell_card_slot();
		await preview_zombie();
		// 原版 `CutScene` 选卡期间过场时钟是停的（`mSeedChoosing`），`TimeGraveStoneStart`
		// 要等面板关掉、镜头归位那一拍才到 —— 所以碑在选卡之后才升
		await choose_card();
		await spawn_graves();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
