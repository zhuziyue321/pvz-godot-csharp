using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 僵尸水族馆冒烟探针：关卡 / 场景 / 两张卡 / 宠物动画 / 脑子都建得起来才 PASS。
///
/// 用法（headless）：
///   godot --headless --path . test/zombiquarium_probe.tscn
/// </summary>
public partial class ZombiquariumProbe : Node2D
{
	private bool _ok = true;

	/// <summary>
	/// true = 只验失败路径（两只宠物都饿死 → 立刻弹 GameOverDialog，正文是宠物死亡消息）
	/// </summary>
	[Export]
	public bool loss_only = false;

	public override async void _Ready()
	{
		var registries = ModLoader.Instance.registries;

		var level = BattleLevels.create(registries, "pvz:minigame_zombiquarium") as BattleLevel;
		if (level == null)
		{
			_fail("level did not load");
		}
		else
		{
			Log.Info($"probe: level id={level.level_id} name={level.display_name} zombiquarium={level.is_zombiquarium}");
			if (!level.is_zombiquarium)
			{
				_fail("level is_zombiquarium false");
			}
			// 非滚动过场：镜头一进关就停在草坪（缺了它镜头会停在 ENTRY，把整口缸推出画面）
			Log.Info($"probe: camera_init_x={level.camera_init_x} has={level.has_camera_init_x()}");
			if (!level.has_camera_init_x() || level.camera_init_x != BattleCamera.CAM_POS_ORI)
			{
				_fail("zombiquarium camera_init_x wrong");
			}
			var cards = level.get_starting_cards(registries);
			string ids = "";
			foreach (var card in cards)
			{
				ids += card.id + ":" + card.sun_cost + " ";
			}
			Log.Info($"probe: cards={cards.Count} [{ids.Trim()}]");
			if (cards.Count != 2 || cards[0].sun_cost != 100 || cards[1].sun_cost != 1000)
			{
				_fail("starting cards wrong");
			}
			if (cards[0].get_packet_style() != 7 || cards[1].get_packet_style() != 8
				|| !cards[0].hide_thumbnail || !cards[1].hide_thumbnail)
			{
				_fail($"packet style wrong: {cards[0].get_packet_style()}/{cards[1].get_packet_style()}");
			}
		}

		var scene = BattleScenes.find(registries, BattleScenes.ZOMBIQUARIUM);
		if (scene == null || !ResourceLoader.Exists(scene.map_scene))
		{
			_fail("zombiquarium scene missing");
		}
		else
		{
			Log.Info($"probe: scene id={scene.id} map={scene.map_scene}");
		}

		// 16:9 底图按棋盘中心对齐：1066x600 视口里底图左上角 (0,0)、整屏铺满
		var map_packed = GD.Load<PackedScene>(BattleScenes.find(registries, BattleScenes.ZOMBIQUARIUM).map_scene);
		var probe_map = map_packed.Instantiate<BattleMap>();
		AddChild(probe_map);
		probe_map.Size = new Vector2(1066.0f, 600.0f);
		probe_map.relayout();
		var probe_bg = probe_map.FindChild("Background", true, false) as TextureRect;
		Log.Info($"probe: bg rect={(probe_bg != null ? probe_bg.Position + " " + probe_bg.Size : "?")}");
		if (probe_bg == null || probe_bg.Position != Vector2.Zero
			|| probe_bg.Size != new Vector2(1066.0f, 600.0f))
		{
			_fail("zombiquarium 16:9 background layout wrong");
		}
		probe_map.QueueFree();

		var pet = new ZombiquariumPet { Name = "ProbePet" };
		AddChild(pet);
		pet.init_pet(() => new List<ZombiquariumBrain>());
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		var animator = pet.GetNodeOrNull<ZombieAnimator>("SnorkleVisual");
		if (animator == null)
		{
			_fail("pet animator missing");
		}
		else
		{
			var names = animator.get_animation_names();
			bool swim = names.Contains(ZombiquariumConst.ANIM_SWIM);
			bool bite = names.Contains(ZombiquariumConst.ANIM_BITE);
			bool death = names.Contains(ZombiquariumConst.ANIM_DEATH);
			Log.Info($"probe: pet anims swim={swim} bite={bite} death={death} mouth={pet.get_mouth_pos()}");
			if (!swim || !bite || !death)
			{
				_fail("pet aquarium anims missing");
			}
		}

		var brain = new ZombiquariumBrain { Name = "ProbeBrain", Position = new Vector2(120.0f, 200.0f) };
		AddChild(brain);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (brain.get_center().X != 135.0f || brain.get_center().Y < 215.0f || brain.get_center().Y > 230.0f)
		{
			_fail($"brain center wrong: {brain.get_center()}");
		}
		Log.Info($"probe: brain center={brain.get_center()}");

		await _check_battle();

		Log.Info(_ok ? "probe: zombiquarium ok" : "probe: zombiquarium broken");
		GetTree().Quit(_ok ? 0 : 1);
	}

	/// <summary>
	/// 把真正的 BattleScreen 装起来（当子场景，不切主场景），验卡槽 / 宠物 / 喂食闭环
	/// </summary>
	private async System.Threading.Tasks.Task _check_battle()
	{
		var entry = new Godot.Collections.Dictionary
		{
			{ "level", 0 },
			{ "challenge_index", 22 },
			{ "challenge_name", "僵尸水族馆" },
			{ "level_id", "pvz:minigame_zombiquarium" },
			{ "scene_id", "pvz:zombiquarium" },
			{ "flow_id", BattleLevel.DEFAULT_FLOW_ID.ToString() },
			{ "wave_count", 1 },
		};
		if (!BattleLauncher.prepare(entry, true))
		{
			_fail("battle entry rejected");
			return;
		}
		var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
		var screen = packed.Instantiate<BattleScreen>();
		AddChild(screen);
		for (int i = 0; i < 30; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		var bank = screen.get_seed_bank();
		var mode = screen.get_zombiquarium();
		if (bank == null || mode == null)
		{
			_fail($"battle not wired: bank={bank != null} mode={mode != null}");
			return;
		}
		Log.Info($"probe: battle bank={bank.get_count()} pets={mode.get_pets().Count} sun={mode.get_sun_value()}");
		if (bank.get_count() != 2 || mode.get_pets().Count != 2 || mode.get_sun_value() != 50)
		{
			_fail("battle initial state wrong");
		}
		// 玩法节点钉在棋盘原点（底图 / 点击 / 游动都用同一套 800x600 坐标）
		var map = screen.get_battle_map();
		var origin = map != null ? map.get_battle_origin() : Vector2.Zero;
		Log.Info($"probe: origin={origin} mode_pos={mode.Position} map_size={(map != null ? map.Size : Vector2.Zero)} screen_size={screen.Size} viewport={GetViewport().GetVisibleRect().Size}");
		if (map == null || origin.X <= 0.0f || mode.Position != origin)
		{
			_fail("zombiquarium mode not on board origin");
		}
		var hud = screen.get_battle_hud();
		for (int i = 0; i < 60 && (hud == null || hud.get_meter_text().Length == 0); i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		Log.Info($"probe: meter visible={hud != null && hud.is_progress_visible()} text={(hud != null ? hud.get_meter_text() : "?")}");
		if (hud == null || !hud.is_progress_visible() || !hud.get_meter_text().Contains("/1000"))
		{
			_fail("zombiquarium progress meter wrong");
		}
		if (loss_only)
		{
			await _check_lose(screen, mode);
			return;
		}
		if (!mode.create_brain(new Vector2(300.0f, 200.0f)))
		{
			_fail("create brain failed");
		}
		if (mode.get_brains().Count != 1 || mode.get_sun_value() != 45)
		{
			_fail($"brain economy wrong: brains={mode.get_brains().Count} sun={mode.get_sun_value()}");
		}
		// 让第一只宠物饿到 140，嘴对准脑子，等它吃掉回血
		var pet = mode.get_pets()[0];
		pet.health = 140;
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		var brain_node = mode.get_brains()[0];
		pet.Position = brain_node.get_center() - ZombiquariumConst.PET_MOUTH_OFFSET;
		for (int i = 0; i < 40 && mode.get_brains().Count > 0; i++)
		{
			pet.Position = brain_node.get_center() - ZombiquariumConst.PET_MOUTH_OFFSET;
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		Log.Info($"probe: feed brains={mode.get_brains().Count} health={pet.get_health()}");
		if (mode.get_brains().Count != 0 || pet.get_health() <= 140)
		{
			_fail("pet did not eat brain");
		}
		// 死亡动画放完才离场：等 pet_death 把列表从 2 减到 1
		int pets_before = mode.get_pets().Count;
		pet.die();
		ulong death_start = Time.GetTicksMsec();
		while (mode.get_pets().Count == pets_before && Time.GetTicksMsec() - death_start < 5000)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		Log.Info($"probe: pet death left={mode.get_pets().Count}");
		if (mode.get_pets().Count != pets_before - 1)
		{
			_fail("pet death did not fire");
		}
		bank.set_sun(1000);
		bool bought = mode.try_buy_packet(1);
		Log.Info($"probe: trophy bought={bought} sun={bank.sun}");
		if (!bought || bank.sun != 0)
		{
			_fail("trophy purchase failed");
		}
	}

	/// <summary>
	/// 失败路径：两只宠物都 death() → 原版 `Board::ZombiesWon()` 的水族馆分支 →
	/// 立即弹 `GameOverDialog`，正文换成宠物死亡消息，且不播啃脑过场
	/// </summary>
	private async System.Threading.Tasks.Task _check_lose(BattleScreen screen, ZombiquariumMode mode)
	{
		foreach (var pet in new List<ZombiquariumPet>(mode.get_pets()))
		{
			pet.die();
		}
		var dialog = screen.GetNodeOrNull<Control>("UILayer/Overlay/GameOverDialog");
		ulong start = Time.GetTicksMsec();
		while ((dialog == null || !dialog.Visible) && Time.GetTicksMsec() - start < 8000)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			dialog = screen.GetNodeOrNull<Control>("UILayer/Overlay/GameOverDialog");
		}
		bool visible = dialog != null && dialog.Visible;
		var title = dialog != null ? dialog.GetNodeOrNull<Label>("Title") : null;
		Log.Info($"probe: lose dialog={visible} paused={GetTree().Paused} title={(title != null ? title.Text : "?")}");
		if (!visible || !GetTree().Paused || title == null || title.Text != ZombiquariumConst.ADVICE_DEATH)
		{
			_fail("zombiquarium lose flow wrong");
		}
	}

	private void _fail(string why)
	{
		_ok = false;
		Log.Error("probe: " + why);
	}
}
