using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 2-1：前院·夜晚，10 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 夜晚关的三件事都在本文件里看得见：
///   · 天不掉阳光（`BattleScenes.FRONT_NIGHT` 的 `is_day_sun = false`，关卡不用再写）；
///   · 开场墓碑（`grave_stones`，原版 `Board::AddGraveStones()` 第 11 关：6 列 1、7 列 1、8 列 2）；
///   · 新僵尸：报纸僵尸（原版 `ZOMBIE_NEWSPAPER`，第 11 关起允许，中段固定放一只）。
///
/// 首周目开场戴夫讲 7 句（原版第 11 关 `mCrazyDaveDialogStart = 201`）：夜里不再天降阳光、
/// 向日葵仍是阳光来源、这一关给了小喷菇。重打不再播。
///
/// 移植自 `src/core/battle/levels/adventure_02_01.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0201 : BattleLevel
{
	/// <summary>
	/// 首周目开场 7 句（原版 `CRAZY_DAVE_201`~`207`，文本照 `../Dream` 的
	/// `data/dave/dialog/adventure_02_01_opening.tres`；`{PLAYER_NAME}` 由戴夫气泡换成当前用户名）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"晚上好，{PLAYER_NAME}。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"那些僵尸不会那么容易就放弃吧？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你会注意到夜间和僵尸作战不同于白天。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"首先，不能从天上得到阳光。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"但你仍可以通过向日葵来获得阳光。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"而且你很幸运，你得到了小喷菇。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"尽可能多地种植这些蘑菇吧，你会挺过去的。" } },
	};

	public Adventure0201()
	{
				adventure_level = 11;
		display_name = "2-1";
		scene_id = BattleScenes.FRONT_NIGHT;
		wave_count = 10;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 11 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag", "pvz:newspaper" };
		// 开场墓碑：第 6 列 1 座、第 7 列 1 座、第 8 列 2 座
		grave_stones = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "col", 6 }, { "count", 1 } },
			new GodotDictionary { { "col", 7 }, { "count", 1 } },
			new GodotDictionary { { "col", 8 }, { "count", 2 } },
		};
		// 第一枚钱教学：第 5 波之后的僵尸必掉一枚带箭头的金币（原版第 11 关 `DropLoot()` 那一支）
		first_coin_after_wave = 5;
	}

	/// <summary>
	/// 流程：戴夫开场（仅首周目）→ 预览僵尸 → 立墓碑 → 选卡 → 小推车 → 准备安放植物 → 开战 → 结算
	/// （墓碑在选卡时就从土里升起来，原版 `TimeGraveStoneStart` 与卡槽是同一拍）
	/// </summary>
	public override async Task run_flow(Node host)
	{
				bind_host(host);
		// 戴夫在镜头还对着房子时讲完（原版开场演出排在镜头右移看僵尸之前）
		if (!is_cleared())
			await dave_dialog(DAVE_OPENING);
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
