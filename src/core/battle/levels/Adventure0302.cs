using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 3-2：后院·泳池，20 波（原版第 22 关）。
///
/// 铁桶 / 读报 / 橄榄球下水：水里只能出普通 / 路障 / 铁桶 / 旗帜与纯水生（原版
/// `ZombieTypeCanGoInPool()`），读报 / 橄榄球只走草地两行（见 `ZombieWaves.can_enter_pool()`）。
///
/// 首通奖励是三线射手种子包（`LootAwards` 按第 22 关算）；通关后解锁迷你游戏
/// （`AdventureProgress.MINIGAMES_UNLOCK_LEVEL` —— 原版是第 5 波后掉礼物，本作在结算那一刻给，
/// 差异见 `docs/模块/关卡3-1~3-4.md` §1）。
///
/// 开场戴夫按原版卖卡槽（12~24 关，见 `BattleLevel.can_sell_card_slot()`）。
///
/// 一关一个脚本：改这一关的节奏只动本文件；二周目的波数换算在
/// `BattleLevel.get_wave_count()`，不要在这里展开。泳池规则见 `docs/模块/关卡3-1~3-4.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_02.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0302 : BattleLevel
{
	public Adventure0302()
	{
		
		adventure_level = 22;
		display_name = "3-2";
		scene_id = BattleScenes.BACKYARD;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 22 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:newspaper", "pvz:football",
		};
	}

	/// <summary>
	/// 流程：戴夫推销卡槽 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 戴夫的卡槽推销排在开场预览之前（原版 `CutScene` 的开场段）
		await dave_sell_card_slot();
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
