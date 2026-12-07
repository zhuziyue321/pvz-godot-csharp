using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 4-8：后院·浓雾，10 波（原版第 38 关）。
///
/// 雾仍从第 4 列起。
/// 新僵尸：**跳跳僵尸**（`pvz:pogo`，原版第 38 关起允许）。0.8 秒一次弹跳，
/// 普通植物直接跨过去；撞上高坚果崩断高跷、落地按普通僵尸继续走。
/// 磁力菇吸走高跷的分支还没接（见 `docs/模块/迷雾僵尸.md` §5），本关靠高坚果挡。
///
/// 上一关奖励的**磁力菇**从本关开始进卡池：能吸铁桶 / 橄榄球头盔 / 铁网门，
/// 吸完 15 秒复位。
/// 首通奖励是卷心菜投手种子包（`LootAwards` 按第 38 关算，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_08.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0408 : BattleLevel
{
	public Adventure0408()
	{
		
		adventure_level = 38;
		display_name = "4-8";
		scene_id = BattleScenes.FOG;
		wave_count = 10;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 38 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:pogo",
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
