using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 2-2：前院·夜晚，20 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 原版第 12 关允许表：普通 / 旗帜 / 路障 / 铁桶 / 报纸（路障从 2-2 起解禁，铁桶 2-2 还在列）。
/// 墓碑数量同 2-1：6 列 1、7 列 1、8 列 2。
///
/// 移植自 `src/core/battle/levels/adventure_02_02.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0202 : BattleLevel
{
	public Adventure0202()
	{
				adventure_level = 12;
		display_name = "2-2";
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 12 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:newspaper" };
		// 开场墓碑：第 6 列 1 座、第 7 列 1 座、第 8 列 2 座
		grave_stones = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "col", 6 }, { "count", 1 } },
			new GodotDictionary { { "col", 7 }, { "count", 1 } },
			new GodotDictionary { { "col", 8 }, { "count", 2 } },
		};
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 立墓碑 → 小推车 → 准备安放植物 → 开战 → 结算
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
