using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-2：前院·白天，6 波。
///
/// 一关一个脚本：场景 / 波数 / 特殊标记都写在这里，改这一关的节奏只动本文件。
/// 二周目的波数换算在 `BattleLevel.get_wave_count()`，不要在这里展开。
///
/// 首周目流程（照 Dream `adventure_01_02.gd` + 原版 `CutScene`）：
/// 展示僵尸 → 设置卡槽（首周目 1-2 不弹选卡）→ 铺三行草皮 → 小推车入场 → 放开操作
/// → 向日葵教程 → 开战 → 结算。
/// 教程整条写在 `_tutorial_flow()`（红线 7：一关专属机制留在关卡脚本）。
///
/// 移植自 `src/core/battle/levels/adventure_01_02.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0102 : BattleLevel
{
	/// <summary>
	/// 向日葵（本关教程主角；1-2 起解锁第二张卡）
	/// </summary>
	public static readonly StringName SUNFLOWER = "pvz:sunflower";

	public Adventure0102()
	{
				adventure_level = 2;
		display_name = "1-2";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 6;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 2 关一行；权重 0 的只由固定规则放）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag" };
		// 原版本关通关奖励是樱桃炸弹种子包
		complete_loot = "cherry_bomb_seed_packet";
	}

	/// <summary>
	/// 原版 1-2 首周目首波要等 50 秒（`ZOMBIE_COUNTDOWN * 2` = 5000 tick），二周目回到 18 秒。
	/// </summary>
	public override float get_first_wave_delay(int round_index = 1)
	{
				// 原版 1-2 首周目首波要等 50 秒（`ZOMBIE_COUNTDOWN * 2` = 5000 tick），二周目回到 18 秒。
		if (round_index == 1)
			return 50.0f;
		return base.get_first_wave_delay(round_index);
	}

	public override async Task run_flow(Node host)
	{
				bind_host(host);
		var zombie_list = new Godot.Collections.Array<StringName> { "pvz:normal" };

		// 首周目地图：未铺草皮底图 + 中间三行可种。1-1 铺好的中间一行是固定满宽层，
		// 本关只把上三行从左往右铺开（原版 `IMAGE_SOD1ROW` + `IMAGE_SOD3ROW`）。
		await set_playable_rows(new Godot.Collections.Array<int> { 1, 2, 3 });
		await set_background(UNSODDED_BACKGROUND);
		await set_sod_layers(new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary
			{
				{ "texture", "res://assets/image/background/sod1row.png" },
				{ "position", new Vector2(19.0f, 265.0f) },
			},
			new GodotDictionary
			{
				{ "texture", "res://assets/image/background/sod3row.png" },
				{ "position", new Vector2(15.0f, 149.0f) },
				{ "reveal", true },
			},
		}, new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary
			{
				{ "offset", new Vector2(0.0f, -102.0f) },
				{ "particle", new Vector2(35.0f, 246.0f) },
			},
			new GodotDictionary
			{
				{ "offset", new Vector2(0.0f, 111.0f) },
				{ "particle", new Vector2(35.0f, 459.0f) },
			},
		});

		await preview_zombie(zombie_list);
		// 首周目 1-1~1-7 没有选卡：卡槽由关卡直接设定
		await camera_back();
		// 铺三行草皮：镜头归位与起卷同时刻，2 秒铺完再放推车 / 教程
		await roll_sod();
		// 铺完草皮才把卡槽放下来（固定卡组关的 TimeSeedBankOnStart 后移到 aTimePrepareEnd）
		await set_seed_bank();
		await init_lawn_mover();
		// 从这一刻起能点卡 / 种植 / 收阳光，但还没出怪
		await allow_operation();

		// 首周目没有「准备…安放…植物」：原版对 `IsFirstTimeAdventureMode && aLevel <= 2`
		// 把 mReadySetPlantTime 置 0（1-1 / 1-2 首轮都不播红字），教学直接开始
		if (!is_cleared())
			await _tutorial_flow();
		else
			await ready_set_plant();

		await start_battle();
		await gain(complete_loot);
	}

	/// <summary>
	/// 向日葵教程：顺序照搬原版 1-2（Dream `adventure_01_02.gd` 的 `_tutorial_flow`）
	///
	/// 开局 50 阳光刚好种第一棵；再掉两颗阳光种第二棵，第三棵靠向日葵自己产
	/// （教学排开战之前，天降阳光还没启动，所以这里手动补两颗）。
	/// </summary>
	public async Task _tutorial_flow()
	{
				// 箭头先指到向日葵的种子包上
		await arrow_card(SUNFLOWER);
		await hint("向日葵是非常重要的植物！");
		// 捡起种子包 / 已经种下去了，谁先到都算过（防止手快连点把教程卡死）
		await wait_take_card(SUNFLOWER);
		await hint("点击草地种下你的种子！");
		await wait_plant(1, SUNFLOWER);
		// 再种两棵，凑够三棵向日葵
		await arrow_card(SUNFLOWER);
		await hint("至少要种下三棵向日葵！");
		await spawn_sun(new Vector2(300.0f, 220.0f), 25);
		await spawn_sun(new Vector2(480.0f, 300.0f), 25);
		await wait_plant(2, SUNFLOWER);
		await hide_arrow();
		await hint("干得漂亮！");
		await wait_seconds(2.0f);
		await hint("");
	}
}
