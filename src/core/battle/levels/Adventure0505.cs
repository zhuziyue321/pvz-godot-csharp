using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 5-5：屋顶·白天，20 波（二周目 30）。**蹦极闪电战**（原版 `LawnApp::IsBungeeBlitzLevel()`）。
///
/// 本关不选卡、不花阳光、不掉天降阳光，走传送带：花盆 50 / 大嘴花 25 / 南瓜头 15 /
/// 樱桃炸弹 10（原版 `Challenge::UpdateConveyorBelt()` 的 `IsBungeeBlitzLevel()` 分支）。
/// 出怪点数 ×2（原版 `Board::PickZombieWaves()` 的同一支），首波 2 秒
/// （原版 `Challenge::StartLevel()` 的 `mZombieCountDown = 200`）。
///
/// 核心玩法（僵尸全部由蹦极空投、旗帜波 5 只偷植物蹦极）写在共用基类
/// `BungeeBlitzLevel`，本关只差「屋顶 20 波 + 开场 11 句」；
/// 迷你游戏「蹦蹦舞会」是同一套玩法的 30 波版本（见 `MinigameBungeeBlitz`）。
///
/// 首通奖励是大蒜种子包（`LootAwards` 按第 45 关算，不写 `complete_loot`）。
/// 蹦极的空投模式见 `docs/模块/僵尸.md` §蹦极，本关机制见 `docs/模块/关卡5-5.md`。
///
/// 移植自 `src/core/battle/levels/adventure_05_05.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0505 : BungeeBlitzLevel
{
	/// <summary>
	/// 首周目开场 11 句（原版 `CRAZY_DAVE_1301`~`1311`）
	/// </summary>
	public static readonly GodotArray DAVE_OPENING = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"花园很漂亮，对吧？" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你随时都可以从主菜单那里来到这个花园。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"现在是时间保卫你的房子了！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我不得不警告你…" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你会讨厌下一关的。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么？ 因为接下来是一个接一个的飞贼僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我讨厌这些糊涂的飞贼僵尸!!!" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我恨他们！！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"恨它们的那种执着劲！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"还有那种报复心！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"啊—啊—啊—那个白痴来啦！" } },
	};

	/// <summary>
	/// 重打 / 二周目只念警告那 8 句（原版 `CutScene` 的 `1304` 起）
	/// </summary>
	public static readonly GodotArray DAVE_REPLAY = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我不得不警告你…" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"你会讨厌下一关的。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"为什么？ 因为接下来是一个接一个的飞贼僵尸。" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我讨厌这些糊涂的飞贼僵尸!!!" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"我恨他们！！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"恨它们的那种执着劲！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"还有那种报复心！" } },
		(Variant)new GodotDictionary { { (Variant)"text", (Variant)"啊—啊—啊—那个白痴来啦！" } },
	};

	public Adventure0505()
	{
		adventure_level = 45;
		display_name = "5-5";
		scene_id = BattleScenes.ROOF;
		wave_count = 20;
		// 原版 `Challenge::StartLevel()` 的 `mZombieCountDown = 200`：开战 2 秒就来第一波
		first_wave_delay = 2.0f;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 45 关一行）
		allowed_zombies = new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:ladder",
		};
		// 蹦极闪电战出怪点数 ×2（原版 `Board::PickZombieWaves()` 的同一支）
		zombie_points_multiplier = 2.0f;
		// 蹦极狂欢：出怪预览给每只蹦极在同一行补两只（原版 `IsBungeeBlitzLevel()`）
		is_bungee_blitz = true;
		// 传送带关：不选卡、没有阳光账户、不掉天降阳光
		can_choose_cards = false;
		starting_sun = 0;
		drop_sky_sun = false;
		conveyor_mode = true;
		// 原版同一支写 `mConveyorBeltCounter = 200`：开转 2 秒后滑进第一张卡
		conveyor_initial_delay = 2.0f;
		// 卡池与权重照原版 `Challenge.cpp` 的 `IsBungeeBlitzLevel()` 分支
		conveyor_cards = new Godot.Collections.Array<StringName>
		{
			"pvz:flower_pot", "pvz:chomper", "pvz:pumpkin", "pvz:cherry_bomb",
		};
		conveyor_weights = new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary { { "card", "pvz:flower_pot" }, { "weight", 50 } },
			new GodotDictionary { { "card", "pvz:chomper" }, { "weight", 25 } },
			new GodotDictionary { { "card", "pvz:pumpkin" }, { "weight", 15 } },
			new GodotDictionary { { "card", "pvz:cherry_bomb" }, { "weight", 10 } },
		};
		// 不写 `complete_loot`：第 45 关按 `LootAwards.award_seed_index(45) = 36`
		// （`SEED_GARLIC`）算成大蒜种子包；重打 / 二周目由宿主改判钱袋
	}

	/// <summary>
	/// 流程：铺花盆 → 戴夫开场 → 预览僵尸 → 镜头归位 → 卡槽落下 → 小推车 →
	/// 准备安放植物 → 传送带开转 → 开战 → 结算
	///
	/// 花盆排在最前：屋顶没有盆就无处可种。传送带关没有 `choose_card()`，
	/// 镜头归位要自己写（`camera_back()`），卡槽用 `show_seed_bank()` 落下。
	/// </summary>
	public override async Task run_flow(Node host)
	{
		bind_host(host);
		// 花盆排在最前：屋顶没有盆就无处可种
		await plant_flower_pot_columns(4);
		if (is_cleared())
			await dave_dialog(DAVE_REPLAY);
		else
			await dave_dialog(DAVE_OPENING);
		await preview_zombie(new Godot.Collections.Array<StringName>
		{
			"pvz:normal", "pvz:cone", "pvz:bucket", "pvz:ladder",
		});
		// 传送带关没有 `choose_card()`：镜头归位与卡槽落下都要自己写
		await camera_back();
		await show_seed_bank();
		await init_lawn_mover();
		await ready_set_plant();
		await start_conveyor();
		await start_battle();
		await gain();
	}
}
