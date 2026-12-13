using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 南瓜壳叠放探针：进 `debug_mode:test_sandbox`（平草坪、不出怪），验原版四条口径：
///   1. 先种植物、后扣南瓜壳 → 壳压在普通位上面（`stack_level` 0 / 1，栈顶是壳）；
///   2. **先扣空壳、后往壳里种植物** → 新株插到壳下面，栈顶仍是壳（原版 `CanPlantAt()` 只认普通位）；
///   3. 受击框 `Rect(mX, mY, 100, 80)`（南瓜 `mWidth = 120`），僵尸在壳沿就开口；
///   4. 罩着普通位植物时 `Pumpkin_back` 降到本体下 3 级（内层植物身后）。
///
/// 用法（headless 即可）：
///   godot --headless --path . test/pumpkin_probe.tscn
/// </summary>
public partial class PumpkinProbe : Node2D
{
	private const int PICK_PER_PAGE = 5;
	private const int LANE = 2;
	private const int COL_A = 4;
	private const int COL_B = 5;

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
		_check_shell_over_plant(manager);
		_check_plant_inside_shell(manager);
		// 背壳层在植物 `_Process` 里刷新，等两帧再读
		for (var i = 0; i < 3; i += 1)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		_check_hitbox(manager);
		_finish();
	}

	/// <summary>先植物、后南瓜壳：壳在普通位上面，僵尸先啃壳</summary>
	private void _check_shell_over_plant(BattleManager manager)
	{
		Plant pea = manager.place_free_plant("pvz:peashooter", LANE, COL_A);
		Plant shell = manager.place_free_plant("pvz:pumpkin", LANE, COL_A);
		_check(pea != null && shell != null, "先种豌豆、再扣南瓜壳两步都能落地");
		var stack = manager.get_plants_at(LANE, COL_A);
		_check(stack.Count == 2 && stack[0] == pea && stack[1] == shell, "南瓜壳压在普通位上面");
		_check(shell != null && shell.stack_level == 1 && pea != null && pea.stack_level == 0,
			"叠层 0 / 1 正确");
		_check(manager.get_plant_at(LANE, COL_A) == shell, "栈顶是南瓜壳");
		_check(manager.place_free_plant("pvz:peashooter", LANE, COL_A) == null,
			"壳里已有植物时不能再种第三株");
	}

	/// <summary>先南瓜壳、后植物：原版允许往空壳里种，新株要插到壳下面</summary>
	private void _check_plant_inside_shell(BattleManager manager)
	{
		Plant shell = manager.place_free_plant("pvz:pumpkin", LANE, COL_B);
		_check(shell != null, "空南瓜壳能直接种在草坪上");
		Plant pea = manager.place_free_plant("pvz:peashooter", LANE, COL_B);
		_check(pea != null, "空壳里还能再种一株豌豆");
		var stack = manager.get_plants_at(LANE, COL_B);
		_check(stack.Count == 2 && stack[0] == pea && stack[1] == shell, "后种的豌豆插到壳下面");
		_check(shell != null && shell.stack_level == 1 && pea != null && pea.stack_level == 0,
			"先壳后植物也按 PLANT_ORDER 重排成 0 / 1");
		_check(manager.get_plant_at(LANE, COL_B) == shell, "栈顶仍是南瓜壳");
	}

	/// <summary>受击框与原版 `Plant::GetPlantRect()`：南瓜 mWidth = 120 → 从 mX 起 100 宽</summary>
	private void _check_hitbox(BattleManager manager)
	{
		var shell = manager.get_plant_at(LANE, COL_B);
		if (shell == null)
		{
			_fail("受击框检查拿不到南瓜壳");
			return;
		}
		var rect = shell.get_collision_rect();
		_check(Mathf.IsEqualApprox(rect.Size.X, 100.0f), $"南瓜受击框宽 100（实际 {rect.Size.X}）");
		_check(Mathf.IsEqualApprox(rect.Position.X, shell.Position.X), "南瓜受击框从 mX 起算");

		var back = shell.FindChild("Pumpkin_back", true, false) as Sprite2D;
		_check(back != null && back.ZIndex == Plant.PUMPKIN_BACK_Z_DELTA,
			$"罩着普通位时背壳降到内层植物身后（back={(back != null)} z={(back != null ? back.ZIndex : 0)}）");
	}

	private void _check(bool condition, string what)
	{
		if (condition)
		{
			Log.Info("probe: ok " + what);
			return;
		}
		_fail(what);
	}

	private void _fail(string why)
	{
		_ok = false;
		Log.Error("probe: " + why);
	}

	private void _finish()
	{
		Log.Info(_ok ? "probe: pumpkin ok" : "probe: pumpkin broken");
		GetTree().Quit(_ok ? 0 : 1);
	}
}
