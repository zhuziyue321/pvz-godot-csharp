using Godot;

namespace Pvz;

/// <summary>
/// 进度条口径冒烟探针：僵尸迷阵 / 我是僵尸 两关的「文字 + 条 + 旗 + 小僵尸头」都要对。
///
/// 口径（`Board::DrawProgressMeter()`）：
///   · 僵尸迷阵 = 「配对/75 匹配」，条一开局就在（哪怕 0 长），无旗无头；
///   · 我是僵尸 = 「脑子/5 吃掉的脑子」，条一开局就在，无旗无头，吃一颗涨一格。
///
/// 用法（headless）：
///   godot --headless --path . test/meter_probe.tscn
/// </summary>
public partial class MeterProbe : Node2D
{
	private bool _ok = true;

	public override async void _Ready()
	{
		// 兜底：进关失败时战斗场景会切回主菜单，把探针一起换掉，协程就再也不会 Quit
		GetTree().CreateTimer(180.0).Timeout += () =>
		{
			Log.Error("probe: meter timed out");
			GetTree().Quit(2);
		};
		await _check_loops();
		Log.Info(_ok ? "probe: meter ok" : "probe: meter broken");
		GetTree().Quit(_ok ? 0 : 1);
	}

	private async System.Threading.Tasks.Task _check_loops()
	{
		await _check_beghouled();
		if (_ok)
		{
			await _check_izombie();
		}
	}

	/// <summary>僵尸迷阵：0 配对时条也在，文字「0/75 匹配」，无旗无头</summary>
	private async System.Threading.Tasks.Task _check_beghouled()
	{
		var screen = await _enter_battle("pvz:minigame_04_beghouled", "僵尸迷阵", 19, BattleScenes.FRONT_NIGHT, 40);
		if (screen == null)
		{
			_fail("beghouled battle did not start");
			return;
		}
		var hud = screen.get_battle_hud();
		for (int i = 0; i < 120 && (hud == null || !hud.get_meter_text().Contains("/75")); i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			hud = screen.get_battle_hud();
		}
		var level = screen.get_battle_level();
		var ratio = level != null ? level.get_progress_ratio_override() : -1.0f;
		Log.Info($"probe: beghouled meter visible={_visible(hud)} text=\"{_text(hud)}\" "
			+ $"head={_head(hud)} flags={_flags(hud)} ratio={ratio:0.000}");
		if (!_visible(hud) || !_text(hud).Contains("/75") || _head(hud) || _flags(hud) != 0 || ratio != 0.0f)
		{
			_fail($"beghouled meter wrong: visible={_visible(hud)} text=\"{_text(hud)}\" "
				+ $"head={_head(hud)} flags={_flags(hud)} ratio={ratio:0.000}");
		}
		_screen_free(screen);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}

	/// <summary>我是僵尸：吃两颗脑子 → 文字 2/5、条 0.4，无旗无头</summary>
	private async System.Threading.Tasks.Task _check_izombie()
	{
		var screen = await _enter_battle("pvz:puzzle_izombie_1", "僵尸公敌", 45, BattleScenes.FRONT_NIGHT, 20);
		if (screen == null)
		{
			_fail("izombie battle did not start");
			return;
		}
		var manager = screen.get_battle_manager();
		var hud = screen.get_battle_hud();
		Log.Info($"probe: izombie start text=\"{_text(hud)}\" flags={_flags(hud)}");
		if (!_visible(hud) || !_text(hud).Contains("/5") || _head(hud) || _flags(hud) != 0)
		{
			_fail($"izombie meter wrong at start: visible={_visible(hud)} text=\"{_text(hud)}\" "
				+ $"head={_head(hud)} flags={_flags(hud)}");
			return;
		}
		var director = screen.get_izombie_director();
		director?.debug_eat_brain(0);
		director?.debug_eat_brain(1);
		for (int i = 0; i < 90 && (hud == null || !hud.get_meter_text().StartsWith("2/5")); i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			hud = screen.get_battle_hud();
		}
		var ratio = screen.get_battle_level()?.get_progress_ratio_override() ?? -1.0f;
		Log.Info($"probe: izombie eaten meter visible={_visible(hud)} text=\"{_text(hud)}\" "
			+ $"head={_head(hud)} flags={_flags(hud)} ratio={ratio:0.000}");
		if (!_text(hud).StartsWith("2/5") || Mathf.Abs(ratio - 0.4f) > 0.01f)
		{
			_fail($"izombie meter wrong after 2 brains: text=\"{_text(hud)}\" ratio={ratio:0.000}");
		}
		_screen_free(screen);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}

	/// <summary>进一关、等流程走到 BATTLE，返回装好的 BattleScreen（失败返回 null）</summary>
	private async System.Threading.Tasks.Task<BattleScreen> _enter_battle(string level_id, string name, int challenge_index, StringName scene, int waves)
	{
		var entry = new Godot.Collections.Dictionary
		{
			{ "level", 0 },
			{ "challenge_index", challenge_index },
			{ "challenge_name", name },
			{ "level_id", level_id },
			{ "scene_id", scene.ToString() },
			{ "flow_id", BattleLevel.DEFAULT_FLOW_ID.ToString() },
			{ "wave_count", waves },
		};
		if (!BattleLauncher.prepare(entry, true))
		{
			_fail($"{level_id}: battle entry rejected");
			return null;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed.Instantiate<BattleScreen>();
		AddChild(screen);
		for (int i = 0; i < 3600; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			var manager = screen.get_battle_manager();
			var flow = manager != null ? manager.get_flow() : null;
			if (flow != null && flow.phase == BattleFlow.Phase.BATTLE)
			{
				return screen;
			}
		}
		_screen_free(screen);
		return null;
	}

	private void _screen_free(BattleScreen screen)
	{
		BattleLauncher.clear();
		if (screen != null && GodotObject.IsInstanceValid(screen))
		{
			screen.QueueFree();
		}
	}

	private static bool _visible(BattleHud hud)
	{
		return hud != null && hud.is_progress_visible();
	}

	private static string _text(BattleHud hud)
	{
		return hud != null ? hud.get_meter_text() : "";
	}

	private static bool _head(BattleHud hud)
	{
		return hud != null && hud.is_meter_head_visible();
	}

	private static int _flags(BattleHud hud)
	{
		return hud != null ? hud.get_flag_part_count() : -1;
	}

	private void _fail(string message)
	{
		_ok = false;
		Log.Error("probe: " + message);
	}
}
