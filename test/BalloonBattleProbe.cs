using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 气球僵尸「实关」探针：进 `debug_mode:test_sandbox`（平草坪、不出怪），同一行里手放一只气球、
/// 隔壁行放一只普通僵尸当参照，然后在「飞行 / 爆气下落 / 落地走」三个点截图 + 打印画面偏移
/// 与脚部贴图的世界坐标，用来核对原版的高度口径：
///   · 飞行：`mPosY -= 25` + `mBodyY = -mAltitude(25)` → 画面偏移 -50；
///   · 落地瞬间：`mAltitude = 0`，但那 25 px 落位抬升还在 → -25，再由
///     `UpdateZombiePosition()` 每 tick 收 1 px 拉回正常基准（0.25 秒）；
///   · 走起来以后和普通僵尸同一套基准。
/// 截图落在 `test/out/`（已 gitignore）。
///
/// 用法（要窗口，headless 画不出）：
///   godot --path . test/balloon_battle_probe.tscn
/// </summary>
public partial class BalloonBattleProbe : Node2D
{
	private const int PICK_PER_PAGE = 5;
	private const int LANE = 2;
	private const int REF_LANE = 3;
	private const int COL = 5;

	private bool _ok = true;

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
		// 参照物：同一 x 上的普通僵尸（走起来以后两边脚底该在同一水平）
		Zombie reference = manager.spawn_zombie("pvz:normal", REF_LANE);
		Zombie balloon = manager.spawn_zombie("pvz:balloon", LANE);
		if (balloon == null || balloon.balloon == null)
		{
			_fail("气球没放出来");
			_finish();
			return;
		}
		// 两只都停在同一个 x，便于对比（普通僵尸直接钉住不动）
		balloon.Position = new Vector2(620.0f, balloon.Position.Y);
		if (reference != null)
		{
			reference.Position = new Vector2(620.0f, reference.Position.Y);
			reference.set_motion_hold(true);
		}
		for (var i = 0; i < 30; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}

		Log.Info($"probe: fly offset={balloon.get_visual_offset():F1} pos={balloon.Position} " +
			$"altitude={balloon.balloon.get_altitude():F1}");
		Log.Info($"probe: ref  offset={reference?.get_visual_offset():F1} pos={reference?.Position} " +
			$"foot={_foot_bottom(reference)}");
		Log.Info($"probe: balloon foot={_foot_bottom(balloon)}");
		_shot("__probe_balloon_fly.png");

		// 打爆气球
		int leftover = balloon.balloon.take_flying_damage(ZombieBalloonComponent.FLYING_HEALTH);
		Log.Info($"probe: pop leftover_hp={leftover} offset={balloon.get_visual_offset():F1}");
		for (var i = 0; i < 24; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		Log.Info($"probe: popping offset={balloon.get_visual_offset():F1} " +
			$"altitude={balloon.balloon.get_altitude():F1}");
		_shot("__probe_balloon_pop.png");

		// 等落地（`anim_pop` 播完才回走路）
		for (var i = 0; i < 240; i += 1)
		{
			if (!balloon.balloon.is_popping())
			{
				break;
			}
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		for (var i = 0; i < 90; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		Log.Info($"probe: landed offset={balloon.get_visual_offset():F1} state={balloon.state} " +
			$"pos={balloon.Position} foot={_foot_bottom(balloon)}");
		Log.Info($"probe: ref    foot={_foot_bottom(reference)}");
		_shot("__probe_balloon_walk.png");
		_finish();
	}

	/// <summary>脚部贴图（`Zombie_balloon_innerleg_foot` / `Zombie_innerleg_foot`）的世界下沿</summary>
	private string _foot_bottom(Zombie zombie)
	{
		if (zombie == null || !GodotObject.IsInstanceValid(zombie) || zombie.animator == null)
		{
			return "n/a";
		}
		Node node = zombie.animator.GetNodeOrNull("Body/Zombie_balloon_innerleg_foot");
		if (node == null)
		{
			node = zombie.animator.GetNodeOrNull("Body/Zombie_innerleg_foot");
		}
		if (node is not Sprite2D sprite || !sprite.Visible || sprite.Texture == null)
		{
			return "n/a";
		}
		Rect2 rect = sprite.GetRect();
		float bottom = sprite.GlobalPosition.Y + rect.Position.Y + rect.Size.Y;
		return $"{bottom:F1} (top {sprite.GlobalPosition.Y + rect.Position.Y:F1})";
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
		Log.Info(_ok ? "probe: balloon battle ok" : "probe: balloon battle broken");
		GetTree().Quit(_ok ? 0 : 1);
	}
}
