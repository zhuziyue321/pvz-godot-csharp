using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 冒险 1-1：前院·白天，4 波，全程只出普通僵尸。
///
/// 原版这一关是教程关，整条流程都写在本文件里（一关专属机制留在关卡脚本，红线 7）：
/// 展示僵尸 → 设置卡槽（首周目 1-1 不弹选卡，卡槽由关卡直接给）→ 相机归位 → 铺草皮
/// → 小推车入场 → 放开操作 → 新手教程（首次通关）→ 开战 → 结算。
/// 已通关过则跳过教程，改播「准备…安放…植物」红字（Dream 同口径）。
///
/// 首周目地图只有中间一行铺草皮（`background1unsodded.jpg` + `sod1row.jpg` 从左往右铺开，
/// 原版 `Board::Draw()` 的 `mLevel == 1 &amp;&amp; IsFirstTimeAdventureMode()` 分支），二周目给满 5 行。
///
/// 移植自 `src/core/battle/levels/adventure_01_01.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0101 : BattleLevel
{
	public static readonly StringName PEASHOOTER = "pvz:peashooter";

	public Adventure0101()
	{
				adventure_level = 1;
		display_name = "1-1";
		scene_id = BattleScenes.FRONT_DAY;
		wave_count = 4;
		// 本关允许出怪（原版 `gZombieAllowedLevels` 第 1 关一行；旗帜不参与随机）
		allowed_zombies = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:flag" };
		// 原版 1-1 开局阳光 150（Dream `adventure_01_01.gd` 的 start_sun）
		starting_sun = 150;
		// 原版本关通关奖励是向日葵种子包（掉落系统未接，见 `docs/模块/战斗.md` 的裁剪）
		complete_loot = "sunflower_seed_packet";
	}

	public override async Task run_flow(Node host)
	{
				bind_host(host);
		var zombie_list = new Godot.Collections.Array<StringName> { "pvz:normal" };
		var cleared = is_cleared();

		// 首周目地图：未铺草皮底图 + 只开中间一行 + 这一行从左往右铺开
		// （原版 `mLevel == 1 && IsFirstTimeAdventureMode()` 分支）
		await set_playable_rows(new Godot.Collections.Array<int> { 2 });
		await set_background(UNSODDED_BACKGROUND);
		await set_sod_layers(new Godot.Collections.Array<GodotDictionary>
		{
			new GodotDictionary
			{
				{ "texture", "res://assets/image/background/sod1row.png" },
				{ "position", new Vector2(19.0f, 265.0f) },
				{ "reveal", true },
			},
		});

		// 镜头拉到草坪右侧，先看一眼本关要面对的僵尸
		await preview_zombie(zombie_list);
		// 首周目 1-1~1-7 没有选卡：卡槽由关卡直接设定，等铺完草皮再落下
		await camera_back();
		// 铺草皮：原版 `TimeRollSodStart`(6000) 正好是镜头左移落地（`TimePanLeftEnd`）的时刻，
		// 2 秒铺完再让推车 / 教程继续
		await roll_sod();
		// 铺完草皮才把卡槽放下来（固定卡组关的 TimeSeedBankOnStart 后移到 aTimePrepareEnd）
		await set_seed_bank();
		// 小推车从屏幕外滚进来（不等到位，接着走教程）
		await init_lawn_mover();
		// 从这一刻起能点卡 / 种植 / 收阳光，但还没出怪
		await allow_operation();

		if (!cleared)
			await _tutorial_flow();
		else
			await ready_set_plant();

		await start_battle();
		// 掉本关奖励（`complete_loot` 只是显式覆盖；重打 / 二周目由宿主按原版规则改判）
		await gain(complete_loot);
	}

	/// <summary>
	/// 新手教程：一句话一个 await，顺序照搬原版 1-1 的教学节奏
	/// （台词取自原版 `ADVICE_*` 条目，Dream `adventure_01_01.gd` 同款）
	///
	/// 两处「闪烁」照 `Board::DrawBackdrop()` / `SeedPacket::Draw()`：
	///   · 箭头指着种子包时那张卡按 `GetFlashingColor(mMainCounter, 75)` 刷灰度（箭头事件带起 / 带停）；
	///   · 草皮闪 = 原版 `TUTORIAL_LEVEL_1_PLANT_PEASHOOTER` 状态：**拿起卡那一刻进、种下 / 放回出**。
	///     所以这里只把这段状态「开 / 关」一次（`sod_flash(true/false)`），
	///     真正判「手里是不是拿着教程这张卡」由宿主每帧判 —— 第一株、第二株、4 秒窗口里提前拿卡
	///     都是同一个判据，不用在流程里一处一处补。
	/// </summary>
	public async Task _tutorial_flow()
	{
				// 种草闪烁期从教程开头就开着（手里没卡时草皮不闪）
		await sod_flash(true);
		await arrow_card(PEASHOOTER);
		await hint("点击种子包，把它捡起来！");
		// 捡起种子包 / 已经种下去了，谁先到都算过（防止手快连点把教程卡死）
		await wait_take_card(PEASHOOTER);
		// 收箭头 = 停卡面闪烁；手上拿着卡，草皮这一段就开始闪
		await hide_arrow();
		await hint("点击草地种下你的种子！");
		await wait_plant(1, PEASHOOTER);
		await hint("干得漂亮！");
		await wait_seconds(4.0f);
		// 掉一颗阳光，教玩家收（原版这颗太阳只弹提示条、没有箭头；这里自加一枚指过去）
		await spawn_sun(new Vector2(360.0f, 210.0f), 25);
		await arrow_sun();
		await hint("点击收集掉落的阳光！");
		await wait_collect_sun();
		await hide_arrow();
		// 再掉一颗，让玩家攒够种第二株豌豆射手
		await spawn_sun(new Vector2(420.0f, 210.0f), 25);
		await hint("继续收集阳光！\n你需要他们来种下更多植物！");
		await wait_sun_enough(100);
		await hint("太好了！你已经收集到了足够\n进行下一次种植的阳光！");
		// 先让玩家自己动手 4 秒；没动手才补一句「点击豌豆射手」
		if (!await wait_plant_timeout(1, PEASHOOTER, 4.0f))
		{
			await arrow_card(PEASHOOTER);
			await hint("点击豌豆射手，再种一棵！");
			await wait_plant(1, PEASHOOTER);
		}
		// 两株都种下 = 原版 `TUTORIAL_LEVEL_1_COMPLETED`：离开种草状态，草皮不再闪
		await sod_flash(false);
		await hint("别让僵尸靠近你的房子！");
		await wait_seconds(4.0f);
		await hint("");
		await hide_arrow();
	}
}
