using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 4-9：后院·浓雾，20 波（原版第 39 关）。
///
/// 雾仍从第 4 列起。
/// 本关没有新登场僵尸：**铁桶**（37 起）、**气球**（33 起）、**跳跳**（38 起）一起上，
/// 三种反制各管一段 —— 磁力菇吸铁桶、仙人掌 / 三叶草管气球、高坚果管跳跳。
///
/// 上一关奖励的**卷心菜投手**从本关开始进卡池：抛物线越过坚果打后排，
/// 但打不到气球（地面伤害）。
/// 首通奖励不是种子包：第 39 关原版给第四张纸条（`LootRegistry.note_id(4)`），
/// 结算走 `LootAwards.adventure_loot()`，这里不写 `complete_loot`。
///
/// 移植自 `src/core/battle/levels/adventure_04_09.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0409 : BattleLevel
{
	public Adventure0409()
	{
		
		adventure_level = 39;
		display_name = "4-9";
		scene_id = BattleScenes.FOG;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 39 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:balloon", "pvz:pogo",
		};
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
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
