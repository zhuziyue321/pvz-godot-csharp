using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 普通战斗的标准流程（`pvz:normal`）：常规关卡 / 自制 JSON 关都走这一条。
///
/// 顺序照冒险正本的标准七步：
///   展示僵尸 → 选卡（或设卡槽）→ 小推车 → 「准备…安放…植物」→ 开战 → 结算。
/// 每一步都由 `BattleLevel` 的字段决定（JSON 关卡从 `level.json` 读），流程本身不写死：
///   · `preview_zombie`：缺省「没配 `camera_x` 才播」（原版滚动过场才看僵尸）；
///   · `choose_cards`：缺省按 `level.uses_seed_chooser()`；false 时走 `set_seed_bank()`；
///   · `dave_lines` / `intro_wait` / `ready_set_plant` / `pre_battle_wait`：可选演出参数。
/// </summary>
public partial class NormalBattleFlow : StandardBattleFlow
{
	protected override async Task run_steps(BattleLevel level, Node host)
	{
		var options = level.get_flow_options();

		// 传送带关（迷你游戏 / 自制关）：卡不是选的，是皮带一张张送的，
		// 三步走「装配 → 整条落下 → 小推车 → 皮带开转」，选卡 / 准备安放都跳过
		if (level.conveyor_mode && !level.can_choose_cards)
		{
			await level.setup_conveyor();
			await level.show_seed_bank();
			if (level.has_lawn_mowers)
				await level.init_lawn_mover();
			await level.start_conveyor();
			await level.start_battle();
			await level.gain();
			return;
		}

		// 原版：配了 `camera_init_x` 的关是「非滚动过场」（保龄球 / 迷你游戏 / 砸罐子），
		// 镜头一直停在草坪，不播看僵尸那一段
		var preview = option_bool(options, "preview_zombie", !level.has_camera_init_x());
		if (preview)
			await level.preview_zombie();
		else if (!level.has_camera_init_x())
			await level.camera_back();

		await play_dave_intro(level);

		var intro_wait = option_float(options, "intro_wait", 0.0f);
		if (intro_wait > 0.0f)
			await level.wait_seconds(intro_wait);

		var chooser = option_bool(options, "choose_cards", level.uses_seed_chooser());
		if (chooser && level.can_choose_cards)
			await level.choose_card();
		else
			await level.set_seed_bank();

		if (level.has_lawn_mowers)
			await level.init_lawn_mover();

		var ready = option_bool(options, "ready_set_plant", level.can_play_ready_set_plant());
		if (ready)
			await level.ready_set_plant();

		var pre_battle_wait = option_float(options, "pre_battle_wait", 0.0f);
		if (pre_battle_wait > 0.0f)
			await level.wait_seconds(pre_battle_wait);

		await level.start_battle();
		await level.gain();
	}
}
