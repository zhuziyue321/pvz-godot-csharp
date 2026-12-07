using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 3-9：后院·泳池，30 波。冰车 / 雪橇车 / 海豚骑士 / 撑杆跳一起来。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 出怪表照原版 `gZombieAllowedLevels` 第 29 关：铁桶 + 撑杆跳 + 冰车 + 雪橇车 + 海豚骑士；
/// 3-10 的迷你 boss 就在下一关，本关是泳池篇的压力测试（30 波）。
/// 机制细节与已知差异见 `docs/模块/关卡3-6~3-9.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_09.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0309 : BattleLevel
{
	public Adventure0309()
	{
		
		adventure_level = 29;
		display_name = "3-9";
		scene_id = BattleScenes.BACKYARD;
		wave_count = 30;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 29 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:pole_vaulter",
			"pvz:zomboni", "pvz:bobsled", "pvz:dolphin_rider",
		};
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// （本关没有专属演出；要加教程 / 演出 / 改节奏，就在这几步中间插）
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
