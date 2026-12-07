using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 4-6：后院·浓雾，10 波（原版第 36 关）。
///
/// 雾从**第 5 列**起（原版 `Board::LeftFogColumn()` 第 36 关仍是 5，37 关才收到 4）。
/// 浓雾场的夜晚口径、逐格雾 / 清雾 / 吹雾见 `docs/模块/迷雾.md`，关卡不再重复。
///
/// 新僵尸：**矿工僵尸**（`pvz:digger`，原版第 36 关起允许）。从右侧地下挖到草坪左边
/// （`x &lt; 10`）才钻出来，愣两圈后掉头朝右、从背后啃植物；地下只吃
/// `DAMAGES_UNDERGROUND`（土豆雷 / 地雷），出土 1.3 秒只吃 `DAMAGES_OFF_GROUND`。
///
/// 允许表：普 / 旗 / 路障 / 矿工 —— 铁桶从 4-7 起，别提前加。
/// 首通奖励是星星果种子包（`LootAwards` 按第 36 关算，不写 `complete_loot`）。
///
/// 移植自 `src/core/battle/levels/adventure_04_06.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0406 : BattleLevel
{
	public Adventure0406()
	{
		
		adventure_level = 36;
		display_name = "4-6";
		scene_id = BattleScenes.FOG;
		wave_count = 10;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 36 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:digger",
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
