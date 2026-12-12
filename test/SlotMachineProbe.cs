using Godot;

namespace Pvz;

/// <summary>
/// 拉霸冒烟探针：关卡参数 → 进关装配（不弹选卡 / 卡槽变机身）→ 拉杆扣钱与 3 秒停 →
/// 三种奖励掉落（阳光 / 钻石 / 免费种子包）→ 2000 阳光判胜 → 连续挑战接线。
///
/// 用法（headless）：
///   godot --headless --path . res://test/slot_machine_probe.tscn
/// 退出码 0 = 全过；1 = 有一项断言失败（失败项以 `probe: ` 开头打在日志里）。
/// </summary>
public partial class SlotMachineProbe : Node2D
{
	private bool _ok = true;

	public override async void _Ready()
	{
		var registries = ModLoader.Instance.registries;

		// 1. 关卡参数
		var level = BattleLevels.create(registries, "pvz:minigame_03_slot_machine") as Minigame03SlotMachine;
		if (level == null)
		{
			_fail("level did not load");
			_finish();
			return;
		}
		Log.Info($"probe: level id={level.level_id} name={level.display_name}");
		if (!level.is_slot_machine || level.can_choose_cards || level.has_seed_bank == false
			|| level.starting_cards.Count != 3 || level.starting_sun != 50 || !level.drop_sky_sun
			|| level.show_shovel || level.scene_id != BattleScenes.FRONT_DAY
			|| level.wave_count != 40 || level.allowed_zombies.Count != 4
			|| level.slot_win_sun != 2000)
		{
			_fail($"level flags wrong: slot={level.is_slot_machine} choose={level.can_choose_cards} "
				+ $"cards={level.starting_cards.Count} sun={level.starting_sun} sky={level.drop_sky_sun} "
				+ $"shovel={level.show_shovel} scene={level.scene_id} waves={level.wave_count} "
				+ $"zombies={level.allowed_zombies.Count} win={level.slot_win_sun}");
		}

		// 2. 进关装配
		var entry = new Godot.Collections.Dictionary
		{
			{ "level", 0 },
			{ "challenge_index", 17 },
			{ "challenge_name", "拉霸" },
			{ "level_id", "pvz:minigame_03_slot_machine" },
			{ "scene_id", BattleScenes.FRONT_DAY.ToString() },
			{ "flow_id", BattleLevel.DEFAULT_FLOW_ID.ToString() },
			{ "wave_count", 40 },
		};
		if (!BattleLauncher.prepare(entry, true))
		{
			_fail("battle entry rejected");
			_finish();
			return;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed.Instantiate<BattleScreen>();
		AddChild(screen);

		// 流程里「展示出怪 → 镜头归位 → 卡槽落下 → 小推车 → 准备安放」要走几秒，轮询等机身装上
		SlotMachineMode mode = null;
		for (int i = 0; i < 1800 && mode == null; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			mode = screen.GetNodeOrNull<SlotMachineMode>("SlotMachineMode");
		}
		var bank = screen.get_seed_bank();
		var manager = screen.get_battle_manager();
		if (mode == null || bank == null || manager == null)
		{
			_fail($"battle not wired: mode={mode != null} bank={bank != null} manager={manager != null}");
			_finish();
			return;
		}
		Log.Info($"probe: machine wired packets={bank.packets.Count} slot={bank.is_slot_machine}");
		if (bank.packets.Count != 3 || !bank.is_slot_machine)
		{
			_fail($"slot bank wrong: packets={bank.packets.Count} slot={bank.is_slot_machine}");
		}
		// 原版拉霸不弹选卡界面：Overlay 里不该出现 SeedChooserScreen
		var overlay = screen.get_ui_overlay();
		if (overlay != null)
		{
			foreach (Node child in overlay.GetChildren())
			{
				if (child is SeedChooserScreen)
				{
					_fail("seed chooser should not open on slot machine");
					break;
				}
			}
		}

		// 等开战（准备安放播完）。卡住不动说明流程又被选卡 / 别的 await 挡了
		var flow = manager.get_flow();
		for (int i = 0; i < 3600 && (flow == null || flow.phase != BattleFlow.Phase.BATTLE); i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			flow = manager.get_flow();
		}
		if (flow == null || flow.phase != BattleFlow.Phase.BATTLE)
		{
			_fail($"flow did not reach BATTLE: {flow?.phase}");
			_finish();
			return;
		}
		Log.Info($"probe: battle phase={flow.phase} repeat={flow.repeat_last_wave}");
		if (!flow.repeat_last_wave)
		{
			_fail("slot machine flow should repeat the last wave");
		}

		// 2.5 进度条：条要一直在（第一波之前也画），文字「阳光 / 2000 太阳」，不画小僵尸头
		// （原版 `Board::DrawProgressMeter()` 的 SLOT_MACHINE 分支：画完 `%d/%d [SUN]` 就 return）
		var hud = screen.get_battle_hud();
		bank.set_sun(750);
		for (int i = 0; i < 90 && (hud == null || !hud.get_meter_text().Contains("750/2000")); i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		var meter_ratio = screen.get_battle_level()?.get_progress_ratio_override() ?? -1.0f;
		var flag_parts = hud != null ? hud.get_flag_part_count() : -1;
		Log.Info($"probe: meter visible={hud != null && hud.is_progress_visible()} "
			+ $"text=\"{hud?.get_meter_text()}\" head={hud != null && hud.is_meter_head_visible()} "
			+ $"flag_parts={flag_parts} ratio={meter_ratio:0.000}");
		if (hud == null || !hud.is_progress_visible() || !hud.get_meter_text().Contains("/2000")
			|| hud.is_meter_head_visible() || flag_parts != 0 || Mathf.Abs(meter_ratio - 0.375f) > 0.01f)
		{
			_fail($"slot meter wrong: visible={hud != null && hud.is_progress_visible()} "
				+ $"text=\"{hud?.get_meter_text()}\" head={hud != null && hud.is_meter_head_visible()} "
				+ $"flag_parts={flag_parts} ratio={meter_ratio:0.000}");
		}

		// 3. 拉杆：扣 25、卷轴转起来，约 3 秒后停稳
		bank.set_sun(100);
		mode._on_lever_pressed();
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Log.Info($"probe: lever sun={bank.get_available_sun()} spinning={mode._any_reel_spinning()}");
		if (bank.get_available_sun() != 100 - SlotMachineMode.PULL_COST || !mode._any_reel_spinning())
		{
			_fail($"lever did not start: sun={bank.get_available_sun()} spinning={mode._any_reel_spinning()}");
		}
		int spin_frames = 0;
		while (mode._any_reel_spinning() && spin_frames < 1800)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			spin_frames += 1;
		}
		Log.Info($"probe: spin stopped after {spin_frames} frames");
		if (mode._any_reel_spinning())
		{
			_fail("reels never stopped");
		}

		// 4. 奖励掉落：三个阳光 = 20 枚、两个阳光 = 4 枚（这条卡的就是「C# 默认参数 + Call」的坑）
		var spawner = screen.get_sun_spawner();
		int suns_before = spawner != null ? spawner.get_suns().Count : -1;
		mode._award_all_same((int)SlotMachineMode.Face.SUN);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		int suns_after = spawner != null ? spawner.get_suns().Count : -1;
		Log.Info($"probe: triple sun {suns_before}->{suns_after}");
		if (suns_after != suns_before + 20)
		{
			_fail($"triple sun dropped {suns_after - suns_before} suns, want 20");
		}
		mode._award_pair((int)SlotMachineMode.Face.SUN);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		int suns_pair = spawner != null ? spawner.get_suns().Count : -1;
		Log.Info($"probe: pair sun {suns_after}->{suns_pair}");
		if (suns_pair != suns_after + 4)
		{
			_fail($"pair sun dropped {suns_pair - suns_after} suns, want 4");
		}

		// 5. 三个钻石 = 5 个钻石币；三个植物 = 3 张免费种子包
		int coins_before = screen.get_coins().Count;
		mode._award_all_same((int)SlotMachineMode.Face.DIAMOND);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		int coins_after = screen.get_coins().Count;
		Log.Info($"probe: triple diamond coins {coins_before}->{coins_after}");
		if (coins_after != coins_before + 5)
		{
			_fail($"triple diamond dropped {coins_after - coins_before} coins, want 5");
		}

		var packet_layer = screen.get_packet_layer();
		int packets_before = _count_packets(packet_layer);
		mode._award_all_same((int)SlotMachineMode.Face.SUNFLOWER);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		int packets_after = _count_packets(packet_layer);
		Log.Info($"probe: triple plant packets {packets_before}->{packets_after}");
		if (packets_after != packets_before + 3)
		{
			_fail($"triple plant dropped {packets_after - packets_before} packets, want 3");
		}

		// 5.1 点一张免费种子包：进手持物、卡本体留在场上（原版 `Coin::Collect()` 不删硬币）；
		//     放下要退回、种下才收（`aCoin->Die()`）
		var hand = screen.get_hand_system();
		var map = screen.get_battle_map();
		mode._drop_seed_packet("pvz:peashooter", 300.0f);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		int packets_live = _count_packets(packet_layer);
		SeedPacketWidget reward = null;
		foreach (Node child in packet_layer.GetChildren())
		{
			if (child is SeedPacketWidget candidate && candidate.card != null)
			{
				reward = candidate;
				break;
			}
		}
		if (hand == null || map == null || reward == null || packets_live < 1)
		{
			_fail($"reward packet missing: hand={hand != null} map={map != null} packet={reward != null} packets={packets_live}");
			_finish();
			return;
		}
		reward.EmitSignal(SeedPacketWidget.SignalName.clicked, 0);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (!hand.has_item() || _count_packets(packet_layer) != packets_live)
		{
			_fail($"slot take wrong: hand={hand.has_item()} packets={_count_packets(packet_layer)}");
		}
		hand.clear();
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (hand.has_item() || _count_packets(packet_layer) != packets_live)
		{
			_fail($"slot drop wrong: hand={hand.has_item()} packets={_count_packets(packet_layer)}");
		}
		reward.EmitSignal(SeedPacketWidget.SignalName.clicked, 0);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		var held = hand.get_item();
		if (held == null)
		{
			_fail("slot re-take failed");
			_finish();
			return;
		}
		var plant_id = new StringName(held.payload.AsGodotDictionary()["plant_id"].AsString());
		Vector2 at = Vector2.Zero;
		Vector2I good_cell = new(-1, -1);
		for (int row = 0; row < map.rows && good_cell.X < 0; row++)
		{
			for (int col = 0; col < 9 && good_cell.X < 0; col++)
			{
				if (manager.get_plant_place_reject_reason(plant_id, row, col) == "")
				{
					good_cell = new Vector2I(col, row);
					at = map.get_battle_origin() + map.get_cell_center(col, row);
				}
			}
		}
		bool cell_found = good_cell.X >= 0;

		// 5.2 端着的时候要有落格虚影（原版 `CursorPreview`）；种下后收掉
		var preview = _find_preview(screen);
		if (preview == null)
		{
			_fail("no placement preview node");
		}
		else if (cell_found)
		{
			preview.set_target_cell(good_cell);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			Log.Info($"probe: slot ghost cell={good_cell} showing={preview.is_showing()}");
			if (!preview.is_showing())
			{
				_fail("held slot packet shows no placement ghost");
			}
			preview.set_target_cell(null);
		}

		hand._trigger(at);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Log.Info($"probe: slot reward planted={cell_found} held={hand.has_item()} packets={_count_packets(packet_layer)}");
		if (!cell_found || hand.has_item() || _count_packets(packet_layer) != packets_live - 1)
		{
			_fail("slot free packet was not consumed on planting");
		}
		if (preview != null && preview.is_showing())
		{
			_fail("slot ghost stayed after planting");
		}

		// 6. 1900 阳光提示、2000 阳光判胜（最后做：判胜会结束这一局）
		// 判胜标记在**这一局自己的关卡实例**上，不是第 1 步那个新建的定义对象
		var live_level = screen.get_battle_level();
		if (live_level == null)
		{
			_fail("battle screen has no level");
			_finish();
			return;
		}
		mode.get_view().set_message("");
		bank.set_sun(live_level.slot_win_sun - 100);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Log.Info($"probe: almost message=\"{mode.get_view().get_message()}\" hint={mode.is_almost_hint_active()}");
		if (!mode.is_almost_hint_active() || mode.get_view().get_message() != "")
		{
			_fail($"almost-there advice wrong: marquee=\"{mode.get_view().get_message()}\" hint={mode.is_almost_hint_active()}");
		}
		bank.set_sun(live_level.slot_win_sun);
		for (int i = 0; i < 120 && flow.phase != BattleFlow.Phase.WIN; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		Log.Info($"probe: award ready={live_level.slot_award_ready} phase={flow.phase}");
		if (!live_level.slot_award_ready || flow.phase != BattleFlow.Phase.WIN)
		{
			_fail($"2000 sun did not win: ready={live_level.slot_award_ready} phase={flow.phase}");
		}

		_finish();
	}

	/// <summary>
	/// 找战斗里的落格虚影节点（`PlantPlacementPreview` 是 `BattleScreen` 的私有字段，
	/// 探针只能按类型从树上捞）
	/// </summary>
	private static PlantPlacementPreview _find_preview(Node root)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child is PlantPlacementPreview preview)
			{
				return preview;
			}
			PlantPlacementPreview nested = _find_preview(child);
			if (nested != null)
			{
				return nested;
			}
		}
		return null;
	}

	private static int _count_packets(Node packet_layer)
	{
		if (packet_layer == null)
		{
			return -1;
		}
		int count = 0;
		foreach (Node child in packet_layer.GetChildren())
		{
			if (child is SeedPacketWidget)
			{
				count += 1;
			}
		}
		return count;
	}

	private void _finish()
	{
		Log.Info(_ok ? "probe: slot machine ok" : "probe: slot machine broken");
		GetTree().Quit(_ok ? 0 : 1);
	}

	private void _fail(string why)
	{
		_ok = false;
		Log.Error("probe: " + why);
	}
}
