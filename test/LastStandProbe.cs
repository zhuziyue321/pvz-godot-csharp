using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 坚不可摧冒烟探针：关卡参数 / 禁选卡 / 摆阵闸门 / 无限续卡 / 按钮开波都成立才 PASS。
///
/// 用法（headless）：
///   godot --headless --path . test/last_stand_probe.tscn
/// </summary>
public partial class LastStandProbe : Node2D
{
	private bool _ok = true;

	public override async void _Ready()
	{
		var registries = ModLoader.Instance.registries;
		var level = BattleLevels.create(registries, "pvz:minigame_30_last_stand") as BattleLevel;
		if (level == null)
		{
			_fail("level did not load");
			_finish();
			return;
		}
		Log.Info($"probe: level id={level.level_id} name={level.display_name} last_stand={level.is_last_stand} scene={level.scene_id}");
		if (!level.is_last_stand || level.starting_sun != 5000 || level.drop_sky_sun
			|| level.survival_waves_per_stage != 10 || level.survival_flags != 5
			|| level.wave_point_offset != 10 || level.allowed_zombies.Count != 10
			|| level.scene_id != BattleScenes.BACKYARD || level.has_lawn_mowers
			|| level.can_play_ready_set_plant() || level.uses_zombies_won_cutscene())
		{
			_fail("level params wrong");
		}

		// 选卡：产阳光的五种植物必须整张搬走
		var pages = level.get_chooser_pages(registries);
		var card_count = 0;
		var banned_hit = "";
		foreach (var page in pages)
		{
			foreach (var item in page["cards"].AsGodotArray())
			{
				var card = item.AsGodotObject() as CardDef;
				if (card == null)
				{
					continue;
				}
				card_count += 1;
				var plant_id = card.plant_def != null ? card.plant_def.id : card.id;
				if (Minigame30LastStand.BANNED_PLANTS.Contains(plant_id))
				{
					banned_hit = plant_id.ToString();
				}
			}
		}
		Log.Info($"probe: chooser cards={card_count} banned_hit={banned_hit}");
		if (card_count == 0 || banned_hit != "")
		{
			_fail("banned plant still pickable");
		}

		await _check_flow_gate(level);
		await _check_battle(level);

		_finish();
	}

	/// <summary>
	/// 纯流程：摆阵时 advance 不数波、按下按钮后 0.1 秒开波
	/// </summary>
	private async Task _check_flow_gate(BattleLevel level)
	{
		var flow = new BattleFlowSurvival();
		flow.setup(null, 0, 1, 10, 2.0f);
		flow.configure_survival(level);
		flow.set_onslaught_gate(true);
		flow.start_battle();
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		var waiting = flow.is_waiting_onslaught();
		flow.advance(5.0f);
		var wave_while_waiting = flow.wave;
		var started = flow.begin_onslaught();
		var after_start_waiting = flow.is_waiting_onslaught();
		Log.Info($"probe: gate waiting={waiting} wave_pre={wave_while_waiting} begin={started} waiting_after={after_start_waiting} countdown={flow.get_countdown():F2}");
		if (!waiting || wave_while_waiting != 0 || !started || after_start_waiting || flow.get_countdown() > 0.11f)
		{
			_fail("onslaught gate broken");
		}

		// 一阶清完：先卡在阶间过场，再进下一阶重新摆阵（继续进攻）
		flow.wave = 10;
		flow.all_waves_are_spawned = true;
		flow.notify_battle_cleared();
		var stage_cleared_waiting = flow.is_waiting_next_stage();
		var still_gated = flow.is_waiting_onslaught();
		flow.start_next_stage();
		var next_stage = flow.survival_stage;
		var gated_again = flow.is_waiting_onslaught();
		var final_stage_ok = false;
		flow.survival_stage = 4;
		final_stage_ok = flow.is_final_stage();
		Log.Info($"probe: stage cleared={stage_cleared_waiting} still_gated={still_gated} next={next_stage} gated_again={gated_again} final5={final_stage_ok}");
		if (!stage_cleared_waiting || still_gated || next_stage != 1 || !gated_again || !final_stage_ok)
		{
			_fail("stage advance / regate broken");
		}
	}

	/// <summary>
	/// 真正装起战斗场景：卡槽 5000 阳光 / 卡不进冷却 / 按钮点亮 → 按下开波
	/// </summary>
	private async Task _check_battle(BattleLevel level)
	{
		var entry = new Godot.Collections.Dictionary
		{
			{ "level", 0 },
			{ "challenge_index", 30 },
			{ "challenge_name", "坚不可摧" },
			{ "level_id", "pvz:minigame_30_last_stand" },
			{ "scene_id", "pvz:backyard" },
			{ "flow_id", BattleFlows.SURVIVAL.ToString() },
			{ "wave_count", 10 },
			{ "round", 1 },
		};
		if (!BattleLauncher.prepare(entry, true))
		{
			_fail("battle entry rejected");
			return;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed.Instantiate<BattleScreen>();
		AddChild(screen);

		// 开场：预览 → 选卡（这里替玩家点满卡槽并确认）→ 小推车 → 准备安放
		var chooser = await _wait_for_object(() => screen.get_chooser(), 1200);
		if (chooser == null)
		{
			_fail("seed chooser never opened");
			return;
		}
		var slots = chooser.get_slot_count();
		// 等选卡界面开完（`_opening` 期间点卡不响应）
		for (var i = 0; i < 120; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		var picked = 0;
		for (var attempt = 0; attempt < 60 && picked < slots; attempt += 1)
		{
			if (picked < chooser.get_bank_card_ids().Count)
			{
				picked = chooser.get_bank_card_ids().Count;
				continue;
			}
			chooser._on_card_clicked(picked);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		picked = chooser.get_bank_card_ids().Count;
		for (var i = 0; i < 60; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		chooser._on_start_pressed();
		Log.Info($"probe: chooser slots={slots} picked={picked} confirmed");

		var flow = screen.get_battle_flow() as BattleFlowSurvival;
		if (flow == null)
		{
			_fail("flow missing");
			return;
		}
		var ready = await _wait_until(() => flow.is_waiting_onslaught(), 1200);
		// 按钮的显隐在 `LastStandMode._Process` 里对，等一帧再看
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		var bank = screen.get_seed_bank();
		if (!ready || bank == null)
		{
			_fail($"never reached onslaught gate (waiting={flow.is_waiting_onslaught()} bank={bank != null})");
			return;
		}
		// 卡槽数随玩家解锁的卡位变（6 ~ 10），阶间只要求「张数不变」，不写死 6
		var cards_before = bank.get_count();
		var button = screen.get_ui_overlay()?.GetNodeOrNull<PvzStoneButton>("LastStandButton");
		Log.Info($"probe: prep sun={bank.sun} cards={bank.get_count()} no_cd={bank.no_cooldown} button={button != null} visible={button != null && button.Visible} label={(button != null ? button.label_text : "")}");
		if (bank.sun != 5000 || !bank.no_cooldown || button == null || !button.Visible || button.label_text != LastStandMode.START_TEXT)
		{
			_fail("prep state wrong");
		}

		// 泳池场地 + 没有小推车（原版 `BACKGROUND_3_POOL` / `InitLawnMowers()` 直接 return）
		var rows = screen.get_battle_manager().get_row_count();
		var mowers = screen.get_battle_manager().count_untriggered_mowers();
		Log.Info($"probe: arena rows={rows} mowers={mowers}");
		if (rows != 6 || mowers != 0)
		{
			_fail("pool arena / mower state wrong");
		}

		// 无限续卡：种一张之后卡面立刻回到可用，只扣阳光
		var cost = bank.get_card(0)?.sun_cost ?? 0;
		var used = bank.try_use(0);
		var still_ready = bank.get_packet(0)?.is_ready() ?? false;
		Log.Info($"probe: reuse used={used} cost={cost} sun={bank.sun} still_ready={still_ready}");
		if (!used || !still_ready || bank.sun != 5000 - cost)
		{
			_fail("card cooldown not skipped");
		}

		// 摆阵铲回阳光：本阶刚种的铲掉，按买价折成 25 一颗的阳光撒回来
		// （落在陆地行 5：泳池关 2 / 3 行是水面，没有荷叶种不下去）
		var dig_card = bank.get_card(0);
		var sun_before_place = bank.sun;
		var place_reject = "没卡";
		var placed = false;
		if (dig_card != null)
		{
			placed = screen.command_place_plant(0, dig_card.id, 5, 2, out place_reject);
		}
		var planted = screen.get_battle_manager().get_plant_at(5, 2);
		var sun_after_place = bank.sun;
		var dug = screen.command_dig(5, 2, out var dig_reject);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		var refund = _count_suns(screen);
		Log.Info($"probe: shovel placed={placed}({place_reject}) plant={planted != null} sun={sun_before_place}->{sun_after_place} dug={dug}({dig_reject}) refund_suns={refund}");
		if (!placed || planted == null || !dug || refund < cost / 25)
		{
			_fail("shovel refund missing");
		}

		// 按下按钮 → 0.1 秒后第一波
		button.EmitSignal(BaseButton.SignalName.Pressed);
		var spawned = await _wait_until(() => flow.wave >= 1, 300);
		var kinds = "";
		foreach (var zombie in screen.get_battle_manager().get_zombies())
		{
			kinds += zombie.definition.id + " ";
			if (!level.allowed_zombies.Contains(zombie.definition.id))
			{
				_fail($"unexpected zombie {zombie.definition.id}");
			}
		}
		Log.Info($"probe: onslaught started={spawned} wave={flow.wave} zombies=[{kinds.Trim()}]");
		if (!spawned || flow.wave < 1)
		{
			_fail("onslaught did not start a wave");
		}

		// 阶间不重选卡（原版 `CutScene::IsSurvivalRepick()` 对坚不可摧走 `!IsLastStand()` 那一支）：
		// 清完一阶 → 5 秒台词 → 直接亮「继续进攻」，卡槽还是原来那 6 张
		flow.wave = 10;
		flow.all_waves_are_spawned = true;
		flow.notify_battle_cleared();
		var advanced = await _wait_until(() => flow.survival_stage == 1, 900);
		var bank_after = screen.get_seed_bank();
		var chooser_after = screen.get_chooser();
		Log.Info($"probe: stage advanced={advanced} stage={flow.survival_stage} chooser={chooser_after != null} cards={bank_after?.get_count()} gated={flow.is_waiting_onslaught()}");
		if (!advanced || chooser_after != null || bank_after == null || bank_after.get_count() != cards_before
			|| !flow.is_waiting_onslaught())
		{
			_fail("stage advance reopened seed chooser");
		}
	}

	/// <summary>
	/// 数场景里现存的阳光（摆阵铲回的退款按颗落地，不直接进账）
	/// </summary>
	private int _count_suns(Node node)
	{
		var total = node is Sun ? 1 : 0;
		foreach (var child in node.GetChildren())
		{
			total += _count_suns(child);
		}
		return total;
	}

	/// <summary>
	/// 每帧等一个条件成立（超时 false）
	/// </summary>
	private async Task<bool> _wait_until(System.Func<bool> probe, int frames)
	{
		for (var i = 0; i < frames; i += 1)
		{
			if (probe())
			{
				return true;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		return false;
	}

	/// <summary>
	/// 每帧等一个对象出现（超时 null）
	/// </summary>
	private async Task<T> _wait_for_object<T>(System.Func<T> probe, int frames) where T : class
	{
		for (var i = 0; i < frames; i += 1)
		{
			var value = probe();
			if (value != null)
			{
				return value;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		return null;
	}

	private void _fail(string why)
	{
		_ok = false;
		Log.Error("probe: " + why);
	}

	private void _finish()
	{
		Log.Info(_ok ? "probe: last stand ok" : "probe: last stand broken");
		GetTree().Quit(_ok ? 0 : 1);
	}
}
