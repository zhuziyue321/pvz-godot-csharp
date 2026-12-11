using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 蹦极僵尸「实关」探针：进 `debug_mode:test_sandbox`（平草坪、不出怪），种一株豌豆，
/// 手放一只蹦极，然后在「下降 / 落地 / 抓取 / 升空」四个点各截一张图，并核对原版时序：
///   · 出生高度 3000~3150，落地耗时 3.75~3.95 秒；
///   · 落地到开抓 3.0 秒（`mPhaseCounter = 300`）；
///   · 升空到 600 退场 0.75 秒；
///   · 抓完那格植物没了。
/// 截图落在 `test/out/`（已 gitignore）。
///
/// 用法（要窗口，headless 画不出）：
///   godot --path . test/bungee_battle_probe.tscn
/// </summary>
public partial class BungeeBattleProbe : Node2D
{
	private const int PICK_PER_PAGE = 5;
	private const int LANE = 2;
	private const int COL = 5;

	private bool _ok = true;

	private ulong _t0 = 0;
	private ulong _t_land = 0;
	private ulong _t_bottom = 0;
	private ulong _t_grab = 0;

	/// <summary>目标植物的原格位置（判断「被拎起来抬了多少」）</summary>
	private Vector2 _plant_origin = Vector2.Zero;

	public override async void _Ready()
	{
		var loader = ModLoader.Instance;
		if (loader == null)
		{
			_fail("ModLoader 没挂上");
			_finish();
			return;
		}
		if (!loader.is_loaded("debug_mode"))
		{
			loader.prepare_install();
			loader.install_all();
		}
		var level = BattleLevels.create(loader.registries, "debug_mode:test_sandbox");
		if (level == null)
		{
			_fail("沙盒关卡建不起来");
			_finish();
			return;
		}
		var entry = new Godot.Collections.Dictionary
		{
			{ "level", 0 },
			{ "level_id", level.level_id.ToString() },
			{ "display_name", level.display_name },
			{ "custom_level", true },
			{ "round", 1 },
			{ "scene_id", level.scene_id.ToString() },
			{ "flow_id", level.flow_id.ToString() },
			{ "wave_count", level.get_wave_count(1) },
			{ "first_wave_delay", level.get_first_wave_delay(1) },
			{ "is_replay", false },
		};
		if (!BattleLauncher.prepare(entry, true))
		{
			_fail("进关参数被拒");
			_finish();
			return;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed?.Instantiate<BattleScreen>();
		if (screen == null)
		{
			_fail("战斗场景实例化失败");
			_finish();
			return;
		}
		AddChild(screen);

		SeedChooserScreen chooser = null;
		for (var i = 0; i < 1800; i += 1)
		{
			chooser = screen.get_chooser();
			if (chooser != null)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		if (chooser == null)
		{
			_fail("选卡界面没弹出来");
			_finish();
			return;
		}
		for (var i = 0; i < 120; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		for (var i = 0; i < PICK_PER_PAGE; i += 1)
		{
			chooser._on_card_clicked(chooser._page_start(0) + i);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		chooser._set_page(1);
		for (var i = 0; i < PICK_PER_PAGE; i += 1)
		{
			chooser._on_card_clicked(chooser._page_start(1) + i);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		for (var i = 0; i < 90; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		chooser._on_start_pressed();
		for (var i = 0; i < 2400; i += 1)
		{
			if (screen.get_chooser() == null)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		for (var i = 0; i < 2400; i += 1)
		{
			if (screen.is_operation_allowed())
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}

		var manager = screen.get_battle_manager();
		if (manager == null)
		{
			_fail("战斗管理器没建出来");
			_finish();
			return;
		}
		Plant plant = manager.place_free_plant("pvz:peashooter", LANE, COL);
		_plant_origin = plant != null && GodotObject.IsInstanceValid(plant) ? plant.Position : Vector2.Zero;
		Log.Info($"probe: plant={(plant != null)} at ({LANE},{COL}) origin={_plant_origin}");

		Zombie bungee = manager.spawn_zombie(BattleManager.BUNGEE_ZOMBIE_ID, LANE);
		if (bungee == null || bungee.bungee == null)
		{
			_fail("蹦极没放出来");
			_finish();
			return;
		}
		// `_begin()` 是 deferred 的：等它进下降段再记起点
		for (var i = 0; i < 600; i += 1)
		{
			if (bungee.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.DIVING)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		if (bungee.bungee.get_phase() != (int)ZombieBungeeComponent.Phase.DIVING)
		{
			_fail($"蹦极没进下降段（phase={bungee.bungee.get_phase()}）");
			_finish();
			return;
		}
		_t0 = Time.GetTicksMsec();
		float entry_altitude = bungee.bungee.get_altitude();
		Log.Info($"probe: spawn altitude={entry_altitude:F1} cell={bungee.bungee.target_cell} " +
			$"pos={bungee.Position}");

		// 下降段：掉进屏幕后截一张（绳索 / 靶心 / 影子都该在）
		while (bungee.bungee.get_altitude() > 280.0f)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		_shot("__probe_bungee_battle_dive.png");
		Log.Info($"probe: dive altitude={bungee.bungee.get_altitude():F1} phase={bungee.bungee.get_phase()} " +
			$"pos={bungee.Position}");

		// 落地
		while (bungee.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.DIVING)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		_t_land = Time.GetTicksMsec();
		Log.Info($"probe: landed in {(_t_land - _t0) / 1000.0:F2}s altitude={bungee.bungee.get_altitude():F1} " +
			$"phase={bungee.bungee.get_phase()}");
		_shot("__probe_bungee_battle_bottom.png");
		_t_bottom = Time.GetTicksMsec();
		var shadow = bungee.shadow;
		Log.Info($"probe: shadow visible={shadow?.Visible} pos={shadow?.GlobalPosition} " +
			$"scale={shadow?.Scale} modulate={shadow?.Modulate}");

		// 抓取：同一拍植物就被拎在身上（棋盘里已经没它、节点还在、位置抬 30 px）
		while (bungee.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.AT_BOTTOM)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		_t_grab = Time.GetTicksMsec();
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		bool still_on_board = manager.get_plants_at(LANE, COL).Count > 0;
		float grab_lift = plant != null && GodotObject.IsInstanceValid(plant) ? plant.Position.Y - _plant_origin.Y : 0.0f;
		Log.Info($"probe: grab after {(_t_grab - _t_bottom) / 1000.0:F2}s standing, " +
			$"plant_on_board={still_on_board} plant_valid={GodotObject.IsInstanceValid(plant)} " +
			$"lift={grab_lift:F1} carried={(plant != null && GodotObject.IsInstanceValid(plant) && plant.is_bungee_carried())}");
		_shot("__probe_bungee_battle_grab.png");
		if (still_on_board || plant == null || !GodotObject.IsInstanceValid(plant) || !plant.is_bungee_carried())
		{
			_fail("抓取时植物没被拎在身上");
		}
		if (grab_lift < 20.0f || grab_lift > 40.0f)
		{
			_fail($"被拎的植物没抬到 +30（{grab_lift:F1}）");
		}

		// 升空：植物跟着一起往上（+30 - mAltitude）
		while (bungee.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.GRABBING)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		ulong t_rise = Time.GetTicksMsec();
		Log.Info($"probe: grab took {(t_rise - _t_grab) / 1000.0:F2}s");
		while (bungee.bungee.get_altitude() < 150.0f)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		float rise_lift = plant != null && GodotObject.IsInstanceValid(plant) ? plant.Position.Y - _plant_origin.Y : 0.0f;
		float expect_lift = 30.0f - bungee.bungee.get_altitude();
		Log.Info($"probe: raise altitude={bungee.bungee.get_altitude():F1} plant_lift={rise_lift:F1} " +
			$"expect={expect_lift:F1}");
		_shot("__probe_bungee_battle_raise.png");
		if (Mathf.Abs(rise_lift - expect_lift) > 6.0f)
		{
			_fail($"被抱的植物没跟着升空（lift={rise_lift:F1} 期望 {expect_lift:F1}）");
		}
		while (GodotObject.IsInstanceValid(bungee) && bungee.bungee.get_phase() != (int)ZombieBungeeComponent.Phase.DONE)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		float rise = (Time.GetTicksMsec() - t_rise) / 1000.0f;
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Log.Info($"probe: rise 0->600 in {rise:F2}s, plant gone={!GodotObject.IsInstanceValid(plant) || !plant.is_alive()}");

		// 采样点已经晚了几帧（每 tick 8 px），下界留 100 px 余量
		if (entry_altitude < ZombieBungeeComponent.ENTRY_ALTITUDE - 100.0f
			|| entry_altitude > ZombieBungeeComponent.ENTRY_ALTITUDE + ZombieBungeeComponent.ENTRY_ALTITUDE_RANDOM)
		{
			_fail($"出生高度不对：{entry_altitude}");
		}
		float dive = (_t_land - _t0) / 1000.0f;
		if (dive < 3.6f || dive > 4.1f)
		{
			_fail($"下降耗时不对：{dive:F2}s");
		}
		float stand = (_t_grab - _t_bottom) / 1000.0f;
		// 截图（`GetImage + SavePng`）本身要 0.1 秒上下，窗口放宽一点
		if (stand < 2.7f || stand > 3.2f)
		{
			_fail($"落地停留时间不对：{stand:F2}s");
		}
		if (plant != null && GodotObject.IsInstanceValid(plant) && plant.is_alive())
		{
			_fail("升空走完植物还在");
		}

		await _check_grab_death(manager);
		await _check_drop(manager);
		_finish();
	}

	/// <summary>
	/// 刚抓住就被打死：原版 `BungeeDropPlant()` 的 `GETTING_GRABBED_BY_BUNGEE → NOT_ON_BUNGEE`，
	/// 植物回原位继续正常（不是跟着消失）
	/// </summary>
	private async Task _check_grab_death(BattleManager manager)
	{
		const int lane = 1;
		const int col = 6;
		Plant plant = manager.place_free_plant("pvz:sunflower", lane, col);
		Zombie bungee = manager.spawn_zombie(BattleManager.BUNGEE_ZOMBIE_ID, lane);
		if (plant == null || bungee == null || bungee.bungee == null)
		{
			_fail("放回场景没摆起来");
			return;
		}
		bungee.bungee.target_cell = new Vector2I(col, lane);
		for (var i = 0; i < 600; i += 1)
		{
			if (bungee.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.DIVING)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		for (var i = 0; i < 1200; i += 1)
		{
			if (bungee.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.GRABBING)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		if (bungee.bungee.get_phase() != (int)ZombieBungeeComponent.Phase.GRABBING)
		{
			_fail($"第二次蹦极没进抓取段（phase={bungee.bungee.get_phase()}）");
			return;
		}
		bungee.set_death_cause("probe");
		bungee.die(DeathMethods.VANISH);
		for (var i = 0; i < 10; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		bool back = plant != null && GodotObject.IsInstanceValid(plant) && plant.is_alive()
			&& !plant.is_bungee_carried() && manager.get_plants_at(lane, col).Count > 0;
		Log.Info($"probe: killed while grabbing → plant back={back} pos={plant?.Position} " +
			$"carried={(plant != null && GodotObject.IsInstanceValid(plant) && plant.is_bungee_carried())}");
		if (!back)
		{
			_fail("抓取段被打死，植物没放回格子");
		}
	}

	/// <summary>空投（5-5 蹦极闪电战）：被吊的僵尸从高空一路可见、落地就开走</summary>
	private async Task _check_drop(BattleManager manager)
	{
		const int drop_lane = 3;
		const int drop_col = 3;
		Zombie carried = manager.spawn_zombie("pvz:normal", drop_lane);
		Zombie bungee = manager.spawn_zombie(BattleManager.BUNGEE_ZOMBIE_ID, drop_lane);
		if (carried == null || bungee == null || bungee.bungee == null)
		{
			_fail("空投的僵尸没放出来");
			return;
		}
		bungee.bungee.setup_drop(carried, new Vector2I(drop_col, drop_lane));
		for (var i = 0; i < 600; i += 1)
		{
			if (bungee.bungee.get_phase() == (int)ZombieBungeeComponent.Phase.DIVING)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		// 掉到行高附近：被吊的那只该和蹦极一起挂在半空（而不是藏起来等落地才出现）
		while (bungee.bungee.get_altitude() > 300.0f)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		float carry_offset = carried.get_visual_offset();
		Log.Info($"probe: drop altitude={bungee.bungee.get_altitude():F1} carry_visible={carried.Visible} " +
			$"carry_offset={carry_offset:F1} carry_pos={carried.Position} carry_shadow={carried.shadow?.Visible}");
		_shot("__probe_bungee_battle_drop.png");
		if (!carried.Visible || carry_offset > -100.0f)
		{
			_fail($"被吊的僵尸没跟着吊在半空（visible={carried.Visible} offset={carry_offset}）");
		}
		for (var i = 0; i < 1200; i += 1)
		{
			if (bungee.bungee.get_phase() != (int)ZombieBungeeComponent.Phase.DIVING)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		for (var i = 0; i < 30; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		Log.Info($"probe: drop landed carry_offset={carried.get_visual_offset():F1} " +
			$"carry_visible={carried.Visible} carry_pos={carried.Position}");
		_shot("__probe_bungee_battle_drop_landed.png");
		if (Mathf.Abs(carried.get_visual_offset()) > 1.0f)
		{
			_fail($"落地后被吊的僵尸还挂在半空（offset={carried.get_visual_offset()}）");
		}

		// 空投途中把蹦极打死：原版 `BungeeDie()` 让被吊的那只 `DieNoLoot()`（一起消失）
		Zombie carried2 = manager.spawn_zombie("pvz:normal", 4);
		Zombie bungee2 = manager.spawn_zombie(BattleManager.BUNGEE_ZOMBIE_ID, 4);
		if (carried2 == null || bungee2 == null || bungee2.bungee == null)
		{
			_fail("第二个空投没摆起来");
			return;
		}
		bungee2.bungee.setup_drop(carried2, new Vector2I(4, 4));
		for (var i = 0; i < 600; i += 1)
		{
			if (bungee2.bungee.get_altitude() < 1000.0f)
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		bungee2.set_death_cause("probe");
		bungee2.die(DeathMethods.VANISH);
		for (var i = 0; i < 10; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		bool carry_gone = !GodotObject.IsInstanceValid(carried2) || !carried2.is_alive();
		Log.Info($"probe: killed mid-drop → carried gone={carry_gone}");
		if (!carry_gone)
		{
			_fail("空投途中打死蹦极，被吊的僵尸没跟着消失");
		}
	}

	private void _shot(string name)
	{
		var image = GetViewport().GetTexture().GetImage();
		string path = ProjectSettings.GlobalizePath("res://test/out/" + name);
		Error err = image.SavePng(path);
		Log.Info($"probe: shot {path} err={err}");
	}

	private void _fail(string why)
	{
		_ok = false;
		Log.Error("probe: " + why);
	}

	private void _finish()
	{
		Log.Info(_ok ? "probe: bungee battle ok" : "probe: bungee battle broken");
		GetTree().Quit(_ok ? 0 : 1);
	}
}
