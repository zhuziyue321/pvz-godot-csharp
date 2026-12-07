using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 3-1：后院·泳池，10 波（原版第 21 关，**泳池第一关**）。
///
/// 场地换成后院（`BattleScenes.BACKYARD`）：6 行，第 3 / 4 行是水道 —— 非水生植物只能种在
/// 莲叶上（`BattleManager.can_plant_at()`），走进水道的僵尸由 `ZombiePoolComponent`
/// 按原版 `CheckForPool()` 挂上鸭子救生圈 + 水面波纹。莲叶是 2-10 的通关奖励，
/// 本关开始就能用；本关首通奖励是窝瓜种子包（`LootAwards` 按第 21 关算，不写 `complete_loot`）。
///
/// 首周目开场戴夫讲 5 句（原版 3-1 开场）：僵尸改打后院、白天不能再用蘑菇。重打不再播。
/// 允许出怪照原版 `gZombieAllowedLevels` 第 21 关一行：普通 / 旗帜 / 路障；
/// `pvz:ducky_tube` 权重是 0，只由「进水换部件」出现，不进权重池。
///
/// 一关一个脚本：改这一关的节奏只动本文件；二周目的波数换算在
/// `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 3-1~3-4 共用的泳池规则（水道 / 莲叶 / 鸭子圈 / 潜水）记在 `docs/模块/关卡3-1~3-4.md`。
///
/// 移植自 `src/core/battle/levels/adventure_03_01.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0301 : BattleLevel
{
	/// <summary>
	/// 首周目开场 5 句（原版 3-1 开场，文本照 `../Dream` 的同名对话）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"看来僵尸们要放弃进攻你的前院了。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"现在他们想试试你的后院。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"但最重要的是，你不能使用你的蘑菇了！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"因为他们白天要睡觉！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"这难道不是公子哥的作风吗？" } },
	};

	public Adventure0301()
	{
		
		adventure_level = 21;
		display_name = "3-1";
		scene_id = BattleScenes.BACKYARD;
		wave_count = 10;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 21 关一行；旗帜只由旗帜波固定放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:cone" };
	}

	/// <summary>
	/// 流程：戴夫开场（仅首周目）→ 预览僵尸 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 戴夫在镜头还对着房子时讲完（原版开场演出排在镜头右移看僵尸之前）
		if (!is_cleared())
			await dave_dialog(DAVE_OPENING);
		await preview_zombie();
		await choose_card();
		await init_lawn_mover();
		await ready_set_plant();
		await start_battle();
		await gain();
	}
}
