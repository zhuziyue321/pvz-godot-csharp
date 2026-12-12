using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>末日菇「实关」诊断探针（临时）：进 debug 沙盒、种一株末日菇，
/// 按帧打印动画名 / 弹坑 / 粒子节点，并在起手 / 爆炸 / 收尾各截一张图。</summary>
public partial class DoomProbe : Node2D
{
	private const int PICK_PER_PAGE = 5;
	private const int LANE = 2;
	private const int COL = 4;

	private bool _ok = true;
	private ulong _t0 = 0;

	public override async void _Ready()
	{
		var loader = ModLoader.Instance;
		if (loader == null)
		{
			_fail("ModLoader 没挂上");
			Finish();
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
			Finish();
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
			Finish();
			return;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed?.Instantiate<BattleScreen>();
		if (screen == null)
		{
			_fail("战斗场景实例化失败");
			Finish();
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
			Finish();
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
			Finish();
			return;
		}
		var map = manager.get_map();
		Log.Info($"probe: map={(map != null)} map.manager={(map != null && map.manager != null)} "
			+ $"field={(manager.get_battlefield() != null)}");

		// 三个僵尸放在同列附近，观察烧死
		foreach (var lane in new[] { 1, 2, 3, 5 })
		{
			var zombie = manager.spawn_zombie(new StringName("pvz:normal"), lane);
			if (zombie != null && map != null)
			{
				zombie.Position = new Vector2(map.get_plant_anchor(6, lane).X + 20.0f, zombie.Position.Y);
			}
		}

		var plant = manager.place_free_plant(new StringName("pvz:doom_shroom"), LANE, COL);
		Log.Info($"probe: doom={(plant != null)} anchor={(plant != null ? plant.Position : Vector2.Zero)} "
			+ $"asleep={(plant != null && plant.is_asleep())} scene={level.scene_id}");
		if (plant == null)
		{
			_fail("末日菇种不下去");
			Finish();
			return;
		}
		// 沙盒是白天：探针直接按「夜晚关」口径重设一次，免得末日菇一直睡（原版行为）
		plant.set_stage_night(true);
		Log.Info($"probe: force night asleep={plant.is_asleep()}");
		_t0 = Time.GetTicksMsec();
		/* 一次运行只拍一张：截图 API 会卡主线程约 1.2 秒，连拍会让后面的时间点整体后移，
		   所以用环境变量指定「第几毫秒拍、存什么名」，多跑几轮拿帧 */
		var shot_ms = 1200;
		var shot_text = OS.GetEnvironment("DOOM_SHOT_MS");
		if (!string.IsNullOrEmpty(shot_text) && int.TryParse(shot_text, out var parsed))
		{
			shot_ms = parsed;
		}
		var shot_name = OS.GetEnvironment("DOOM_SHOT_NAME");
		if (string.IsNullOrEmpty(shot_name))
		{
			shot_name = $"doom_{shot_ms}.png";
		}
		var shot = false;
		for (var i = 0; i < 900; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var ms = Time.GetTicksMsec() - _t0;
			if (i % 10 == 0)
			{
				var alive = GodotObject.IsInstanceValid(plant) && plant.is_alive();
				string anim = GodotObject.IsInstanceValid(plant) && plant.animator != null
						? plant.animator.get_current_animation().ToString() : "<gone>";
				var asleep = GodotObject.IsInstanceValid(plant) && plant.is_asleep();
				Log.Info($"probe: t={ms}ms frame={i} alive={alive} asleep={asleep} anim={anim} "
					+ $"crater={manager.is_crater_at(LANE, COL)} children={_count_craters(manager)} "
					+ $"particles={_count_particles(manager)}");
			}
			if (!shot && ms >= (ulong)shot_ms)
			{
				shot = true;
				await _shot(shot_name);
				Log.Info($"probe: shot {shot_name} at {ms}ms");
				break;
			}
		}
		Log.Info($"probe: final crater={manager.is_crater_at(LANE, COL)} children={_count_craters(manager)}");
		Finish();
	}

	private static int _count_craters(BattleManager manager)
	{
		var node = manager.get_battlefield();
		if (node == null)
		{
			return -1;
		}
		var n = 0;
		foreach (var child in node.GetChildren())
		{
			if (child is Sprite2D sprite && sprite.Name.ToString().StartsWith("Crater"))
			{
				Log.Info($"probe:   crater node={sprite.Name} pos={sprite.Position} "
					+ $"z={sprite.ZIndex} size={(sprite.Texture != null ? sprite.Texture.GetSize() : Vector2.Zero)} "
					+ $"a={sprite.Modulate.A:0.00}");
				n += 1;
			}
		}
		return n;
	}

	private static int _count_particles(BattleManager manager)
	{
		var node = manager.get_battlefield();
		if (node == null)
		{
			return -1;
		}
		var n = 0;
		foreach (var child in node.GetChildren())
		{
			if (child is DoomExplosion)
			{
				n += 1;
			}
		}
		return n;
	}

	private async Task _shot(string name)
	{
		await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
		var image = GetViewport().GetTexture().GetImage();
		var path = ProjectSettings.GlobalizePath("res://test/out/" + name);
		var err = image.SavePng(path);
		Log.Info($"probe: shot {path} err={err}");
	}

	private void _fail(string why)
	{
		_ok = false;
		Log.Error($"probe: FAIL {why}");
	}

	private void Finish()
	{
		Log.Info(_ok ? "probe: doom ok" : "probe: doom broken");
		GetTree().Quit(_ok ? 0 : 1);
	}
}
