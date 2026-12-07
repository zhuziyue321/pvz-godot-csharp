using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 3-3：后院·泳池，20 波（原版第 23 关，**潜水僵尸首登场**）。
///
/// 潜水僵尸（`pvz:snorkel`）是纯水生：只落水道两行，在岸边走到 `x &lt;= 720` 起跳入水，
/// 之后只露呼吸管（`ZombiePoolComponent` → `Zombie.enter_pool()` 播 `swim`），
/// 潜在水里只吃带 `SUBMERGED` 位的伤害（投掷 / 地雷 / 爆炸），
/// 咬到莲叶上的植物时先上浮（`uptoeat`）再啃（`eat`）。开局前 5 波水面只有它，
/// 第 6 波起普通 / 路障也能下水（原版 `RowCanHaveZombieType()`）。
///
/// 首通奖励是缠绕水草种子包（`LootAwards` 按第 23 关算）；缠绕水草走
/// `PlantTangleKelpComponent`（抓一只、拖下水、沉底），口径见 `docs/模块/植物.md` §5.1。
///
/// 一关一个脚本：改这一关的节奏只动本文件；二周目的波数换算在
/// `BattleLevel.get_wave_count()`，不要在这里展开。泳池规则见 `docs/模块/关卡3-1~3-4.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_03.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0303 : BattleLevel
{
	public Adventure0303()
	{
		
		adventure_level = 23;
		display_name = "3-3";
		scene_id = BattleScenes.BACKYARD;
		wave_count = 20;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 23 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone", "pvz:snorkel" };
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
