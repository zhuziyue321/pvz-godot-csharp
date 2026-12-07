using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-1（二周目）：前院·白天，4 波（二周目按原版换算成 20 波）。
///
/// 和首周目那份的区别（`BattleLevels.create_adventure(registries, 1, 2)` 取这一份）：
///   · 地图满 5 行草皮、5 辆小推车 —— 不调 `set_playable_rows` / `set_background` / `set_sod_layers`；
///   · 不播教程，改弹选卡界面（原版 `ChooseSeedsOnCurrentLevel()`：非首周目为 true）；
///   · 开局阳光回到原版二周目的 50（150 只给首周目第 1 关且进度 &lt;= 4）；
///   · 奖励不写 `complete_loot`：二周目由宿主按 `LootAwards` 改判钱袋（见 `docs/模块/二周目.md`）。
///
/// 一关一个脚本：二周目要改本关节奏只动本文件，不在首周目那份里写 `if 周目`。
///
/// 移植自 `src/core/battle/levels/adventure_01_01_round2.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0101Round2 : BattleLevel
{
	public Adventure0101Round2()
	{
				adventure_level = 1;
		display_name = "1-1";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 4;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 1 关一行；旗帜不参与随机）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag" };
		// 原版 `Board::InitLevel()`：150 只给 `IsFirstTimeAdventureMode() && mLevel == 1`，二周目是 50
		starting_sun = 50;
	}

	/// <summary>
	/// 流程：预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		var zombie_list = new Godot.Collections.Array<StringName> { "pvz:normal" };
		await preview_zombie(zombie_list);
		// 二周目弹选卡；戴夫代挑 3 张锁前 3 槽由宿主统一处理（`get_locked_card_count()`）
		await choose_card();
		await init_lawn_mover();
		// 原版 `mReadySetPlantTime` 在二周目不再置 0，红字照常播
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
