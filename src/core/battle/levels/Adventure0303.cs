using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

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
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_03.gd:17");
	}

	/// <summary>
	/// 流程：戴夫推销卡槽 → 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_03_03.gd:27");
	}
}
