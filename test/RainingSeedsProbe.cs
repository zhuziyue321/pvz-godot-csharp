using Godot;

namespace Pvz;

/// <summary>
/// 种子雨冒烟探针：关卡定义 → 进关装配（无卡槽 / 有雨）→ 掉一张种子包 → 落地 → 点起来 → 免费种下。
///
/// 用法（headless）：
///   godot --headless --path . test/raining_seeds_probe.tscn
/// </summary>
public partial class RainingSeedsProbe : Node2D
{
	private bool _ok = true;

	public override async void _Ready()
	{
		var registries = ModLoader.Instance.registries;

		// 1. 关卡定义
		var level = BattleLevels.create(registries, "pvz:minigame_raining_seeds") as BattleLevel;
		if (level == null)
		{
			_fail("level did not load");
		}
		else
		{
			Log.Info($"probe: level id={level.level_id} name={level.display_name}");
			if (!level.is_raining_seeds || level.has_seed_bank || level.can_choose_cards
				|| level.drop_sky_sun || level.starting_sun != 0 || level.show_shovel
				|| level.scene_id != BattleScenes.FOG || level.wave_count != 40
				|| level.allowed_zombies.Count != 9)
			{
				_fail($"level flags wrong: seeds={level.is_raining_seeds} bank={level.has_seed_bank} "
					+ $"sun={level.starting_sun} sky={level.drop_sky_sun} scene={level.scene_id} "
					+ $"waves={level.wave_count} zombies={level.allowed_zombies.Count}");
			}
			var scene = BattleScenes.find(registries, BattleScenes.FOG);
			if (scene == null || !ResourceLoader.Exists(scene.map_scene))
			{
				_fail("fog scene missing");
			}
		}

		// 2. 进关装配
		var entry = new Godot.Collections.Dictionary
		{
			{ "level", 0 },
			{ "challenge_index", 18 },
			{ "challenge_name", "种子雨" },
			{ "level_id", "pvz:minigame_raining_seeds" },
			{ "scene_id", BattleScenes.FOG.ToString() },
			{ "flow_id", BattleLevel.DEFAULT_FLOW_ID.ToString() },
			{ "wave_count", 40 },
		};
		if (!BattleLauncher.prepare(entry, true))
		{
			_fail("battle entry rejected");
			return;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed.Instantiate<BattleScreen>();
		AddChild(screen);
		// 流程里「展示出怪 → 镜头归位 → 小推车 → 装种子雨」要走几秒，轮询等它装上
		RainingSeedsMode mode = null;
		for (int i = 0; i < 600 && mode == null; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			mode = screen.get_raining_seeds();
		}
		var map = screen.get_battle_map();
		if (screen.get_seed_bank() != null)
		{
			_fail("seed bank should not exist");
		}
		if (mode == null || map == null || !map.is_stormy())
		{
			_fail($"battle not wired: mode={mode != null} map={map != null} rain={map != null && map.is_stormy()}");
			_finish();
			return;
		}
		var rain = screen.FindChild("RainWeather", true, false);
		Log.Info($"probe: rain node={(rain != null)} packets={mode.get_packets().Count}");
		if (rain == null)
		{
			_fail("rain weather node missing");
		}

		// 卡池：有莲叶，没有原版排除表里的那几张
		var pool = mode._candidate_cards();
		bool has_lilypad = false;
		bool has_banned = false;
		foreach (CardDef card in pool)
		{
			if (card.plant_id == "pvz:lily_pad")
			{
				has_lilypad = true;
			}
			if (card.plant_id == "pvz:sunflower" || card.plant_id == "pvz:coffee_bean"
				|| card.plant_id == "pvz:flower_pot" || card.plant_id == "pvz:grave_buster"
				|| card.plant_id == "pvz:imitater" || card.plant_id == "pvz:sun_shroom")
			{
				has_banned = true;
				Log.Error($"probe: pool has banned card {card.plant_id}");
			}
		}
		Log.Info($"probe: pool={pool.Count} lilypad={has_lilypad} banned={has_banned}");
		if (pool.Count == 0 || !has_lilypad || has_banned)
		{
			_fail("card pool wrong");
		}

		// 3. 等第一张自己掉下来（开战 1 秒后；连过场一起等，最多 30 秒）
		screen.set_operation_allowed(true, false);
		Godot.Collections.Array<SeedPacketWidget> packets = mode.get_packets();
		for (int i = 0; i < 1800 && packets.Count == 0; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			packets = mode.get_packets();
		}
		Log.Info($"probe: first packet count={packets.Count} next={mode.get_next_spawn_ticks():0}");
		if (packets.Count == 0)
		{
			_fail("no packet rained down");
			_finish();
			return;
		}
		var packet = packets[0];
		Log.Info($"probe: packet at {packet.Position} card={packet.card.plant_id}");
		if (packet.Position.Y > 80.0f || packet.Position.X < 100.0f || packet.Position.X > 649.0f)
		{
			_fail($"packet spawn wrong: {packet.Position}");
		}
		mode._move_packets(0.1f, 2000.0f);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Log.Info($"probe: packet landed at {packet.Position}");
		if (packet.Position.Y < 300.0f || packet.Position.Y > 549.0f)
		{
			_fail($"packet ground wrong: {packet.Position}");
		}

		// 4. 点起来：进手持物；种子包本体留在场上（原版 `Coin::Collect()` 不删硬币，
		//    种下才 `Die()`），而且不能再点。这里走真实鼠标事件，顺带验一下按钮真的接得到点击
		_click_packet(packet, true);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		_click_packet(packet, false);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		var hand = screen.get_hand_system();
		if (mode.get_packets().Count != 1 || hand == null || !hand.has_item())
		{
			_fail($"take failed: packets={mode.get_packets().Count} hand={hand != null && hand.has_item()}");
			_finish();
			return;
		}
		Log.Info($"probe: hand item={hand.get_item().display_name}");

		// 4.1 放下（原版 `DroppedUsableSeed()`）：种子包退回场上，还能再点起来
		hand.clear();
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (hand.has_item() || mode.get_packets().Count != 1)
		{
			_fail($"drop failed: packets={mode.get_packets().Count} hand={hand.has_item()}");
			_finish();
			return;
		}
		packet.EmitSignal(SeedPacketWidget.SignalName.clicked, 0);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (!hand.has_item() || mode.get_packets().Count != 1)
		{
			_fail($"re-take failed: packets={mode.get_packets().Count} hand={hand.has_item()}");
			_finish();
			return;
		}
		Log.Info("probe: dropped packet restored and re-taken");

		// 4.2 端着的时候要有落格虚影（原版 `CursorPreview`）：能种的格子画、不能种的格子不画。
		//     格子用 `set_target_cell()` 钉住，免得 headless 下鼠标位置飘
		var manager = screen.get_battle_manager();
		var held = hand.get_item();
		var plant_id = new StringName(held.payload.AsGodotDictionary()["plant_id"].AsString());
		var preview = _find_preview(screen);
		if (preview == null)
		{
			_fail("no placement preview node");
			_finish();
			return;
		}
		Vector2 at = Vector2.Zero;
		Vector2I good_cell = new(-1, -1);
		Vector2I bad_cell = new(-1, -1);
		for (int row = 0; row < map.rows && (good_cell.X < 0 || bad_cell.X < 0); row++)
		{
			for (int col = 0; col < 9; col++)
			{
				bool ok = manager.get_plant_place_reject_reason(plant_id, row, col) == "";
				if (ok && good_cell.X < 0)
				{
					good_cell = new Vector2I(col, row);
					at = map.get_battle_origin() + map.get_cell_center(col, row);
				}
				if (!ok && bad_cell.X < 0)
				{
					bad_cell = new Vector2I(col, row);
				}
				if (good_cell.X >= 0 && bad_cell.X >= 0)
				{
					break;
				}
			}
		}
		preview.set_target_cell(good_cell);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Log.Info($"probe: ghost good={good_cell} bad={bad_cell} showing={preview.is_showing()}");
		if (!preview.is_showing())
		{
			_fail("held free packet shows no placement ghost");
		}
		if (bad_cell.X >= 0)
		{
			preview.set_target_cell(bad_cell);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			if (preview.is_showing())
			{
				_fail($"ghost shows on blocked cell {bad_cell}");
			}
		}
		preview.set_target_cell(null);

		// 5. 免费种下：找一个这张卡能种的格子（水面卡 → 池水行）
		Vector2 planted_at = at;
		bool found = good_cell.X >= 0;
		if (!found)
		{
			_fail($"no cell accepts {plant_id}");
			_finish();
			return;
		}
		int before = manager.get_plants().Count;
		hand._trigger(planted_at);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		int after = manager.get_plants().Count;
		Log.Info($"probe: plant {before}->{after} held={hand.has_item()} packets={mode.get_packets().Count}");
		if (after != before + 1 || hand.has_item() || mode.get_packets().Count != 0)
		{
			_fail("free plant was not placed");
		}
		if (preview.is_showing())
		{
			_fail("ghost stayed after planting");
		}

		// 6. 落地 7.5 秒没人点 → 淡出消失（直接推 tick，不等真实时间）
		mode._spawn_packet();
		mode._move_packets(0.1f, 3000.0f);
		mode._move_packets(0.1f, 800.0f);
		mode._move_packets(1.0f, 0.0f);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Log.Info($"probe: expired packets={mode.get_packets().Count}");
		if (mode.get_packets().Count != 0)
		{
			_fail("landed packet did not expire");
		}

		await _hold_then_finish();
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

	private void _finish()
	{
		Log.Info(_ok ? "probe: raining seeds ok" : "probe: raining seeds broken");
		GetTree().Quit(_ok ? 0 : 1);
	}

	/// <summary>
	/// 截图用：`PVZ_PROBE_HOLD=秒数` 让场景在判完后再停一会儿（方便人工看雨 / 卡片），然后退出
	/// </summary>
	private async System.Threading.Tasks.Task _hold_then_finish()
	{
		string hold = OS.GetEnvironment("PVZ_PROBE_HOLD");
		if (!string.IsNullOrEmpty(hold) && float.TryParse(hold, out float seconds) && seconds > 0.0f)
		{
			await ToSignal(GetTree().CreateTimer(seconds, false), SceneTreeTimer.SignalName.Timeout);
		}
		_finish();
	}

	private void _fail(string why)
	{
		_ok = false;
		Log.Error("probe: " + why);
	}

	/// <summary>
	/// 模拟真实鼠标：先移动再按下 / 抬起（控件要收到 `InputEventMouseButton` 才会发 `pressed`）
	/// </summary>
	private void _click_packet(Control packet, bool pressed)
	{
		// `get_screen_position()` 是视口坐标；`push_input()` 吃的是窗口坐标，
		// 带 `canvas_items` 拉伸时要再过一道 `get_final_transform()`
		Vector2 at = GetViewport().GetFinalTransform() * (packet.GetScreenPosition() + packet.Size * 0.5f);
		GetViewport().PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at });
		GetViewport().PushInput(new InputEventMouseButton
		{
			ButtonIndex = MouseButton.Left,
			Pressed = pressed,
			Position = at,
			GlobalPosition = at,
		});
	}
}
