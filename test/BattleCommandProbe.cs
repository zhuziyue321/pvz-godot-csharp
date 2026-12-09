using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 联机第二阶段的**契约探针**（不联网、不开战斗，只验本体留的钩子）：
///   · 实体编号查找 / 套号：`Entity.find_by_id` / `adopt_entity_id`（镜像实体按房主编号对齐）；
///   · 指令口：`BattleCommands.execute` 空战斗 / 未知指令要给拒因，`upstream` 能整条拦下；
///   · 动画广播：`broadcast_enabled` 时状态变化发 `entity.anim_state`；
///   · 动画镜像：`mirror_enabled` 时 `mirror_state()` 能切状态且**不再广播**（不会回环）。
///
/// 用法（由 `test/battle_command_probe.ps1` 起）：
///   godot --headless --path . test/battle_command_probe.tscn
/// </summary>
public partial class BattleCommandProbe : Node
{
	/// <summary>探针里假装是房主分配的编号</summary>
	private const int HOST_ENTITY_ID = 4242;

	private Entity _host;
	private AnimationStateMachine _sm;
	private bool _ok = true;
	private int _anim_events;
	private string _anim_state_seen = "";
	private int _anim_entity_seen;

	public override void _Ready()
	{
		_host = new Entity { Name = "ProbeHost" };
		AddChild(_host);
		_sm = new AnimationStateMachine { Name = "ProbeAnimState" };
		_host.AddChild(_sm);
		_sm.setup(_host);
		_sm.register("idle", "idle", true);
		_sm.register("shoot", "shoot", false, 1.0f, "idle", false, null, 0.2f);

		_check_entity_ids();
		_check_command_funnel();
		_check_anim_broadcast();
		_check_anim_mirror();
		_check_generation_gates();
		_check_bullet_mirror();
		_check_coin_mirror();
		_check_slot_layout();

		AnimationStateMachine.broadcast_enabled = false;
		AnimationStateMachine.mirror_enabled = false;
		BattleCommands.upstream = null;
		Log.Info(_ok ? "probe: battle command ok" : "probe: battle command broken");
		GetTree().Quit(_ok ? 0 : 1);
	}

	/// <summary>套号之后按新号能查到，旧号查不到</summary>
	private void _check_entity_ids()
	{
		int auto_id = _host.entity_id;
		_host.adopt_entity_id(HOST_ENTITY_ID);
		var found = Entity.find_by_id(HOST_ENTITY_ID);
		Log.Info($"probe: entity auto={auto_id} adopted={_host.entity_id} found={found != null}");
		if (_host.entity_id != HOST_ENTITY_ID)
		{
			_fail($"adopt failed: {_host.entity_id}");
		}
		if (found != _host)
		{
			_fail("find_by_id missed adopted entity");
		}
		if (auto_id > 0 && Entity.find_by_id(auto_id) != null)
		{
			_fail("old id still resolvable");
		}
	}

	/// <summary>指令口：没有战斗 / 未知指令必须拒；上游能整条拦下</summary>
	private void _check_command_funnel()
	{
		bool ok_null = BattleCommands.execute(null, BattleCommands.OP_PLANT, BattleCommands.plant_args(0, "pvz:peashooter", 0, 0), out string reject_null);
		Log.Info($"probe: execute_null={ok_null} reject={reject_null}");
		if (ok_null || reject_null.Length == 0)
		{
			_fail("execute without battle should reject with a reason");
		}
		bool ok_unknown = BattleCommands.execute(null, "no_such_op", null, out string reject_unknown);
		if (ok_unknown || reject_unknown.Length == 0)
		{
			_fail("unknown op should reject with a reason");
		}

		bool saw_plant = false;
		GodotDictionary seen_args = null;
		BattleCommands.upstream = (screen, op, args) =>
		{
			if (op.ToString() == BattleCommands.OP_PLANT)
			{
				saw_plant = true;
				seen_args = args;
			}
			return true;
		};
		bool uploaded = BattleCommands.request(null, BattleCommands.OP_PLANT,
			BattleCommands.plant_args(3, "pvz:sunflower", 2, 5), out string reject_upload);
		BattleCommands.upstream = null;
		Log.Info($"probe: upstream_upload={uploaded} saw_plant={saw_plant} reject={reject_upload}");
		if (!uploaded || !saw_plant || seen_args == null)
		{
			_fail("upstream did not intercept the request");
		}
		else if (seen_args["index"].AsInt32() != 3 || seen_args["lane"].AsInt32() != 2 || seen_args["col"].AsInt32() != 5)
		{
			_fail($"args mismatch: {seen_args}");
		}
	}

	/// <summary>房主广播：状态变化发 `entity.anim_state`，载荷带编号与状态名</summary>
	private void _check_anim_broadcast()
	{
		_anim_events = 0;
		_anim_state_seen = "";
		_anim_entity_seen = 0;
		var loader = ModLoader.Instance;
		if (loader == null)
		{
			_fail("ModLoader.Instance missing");
			return;
		}
		loader.events.subscribe(CoreEvents.ENTITY_ANIM_STATE, _on_anim_event, 0, this);

		AnimationStateMachine.broadcast_enabled = true;
		AnimationStateMachine.mirror_enabled = false;
		_sm.play("shoot");
		loader.events.unsubscribe(CoreEvents.ENTITY_ANIM_STATE, _on_anim_event);
		Log.Info($"probe: broadcast count={_anim_events} state={_anim_state_seen} entity={_anim_entity_seen}");
		if (_anim_events != 1)
		{
			_fail($"broadcast count={_anim_events} (want 1)");
		}
		else if (_anim_state_seen != "shoot" || _anim_entity_seen != HOST_ENTITY_ID)
		{
			_fail($"broadcast payload state={_anim_state_seen} entity={_anim_entity_seen}");
		}
	}

	/// <summary>客户端镜像：`mirror_state()` 切状态但不再广播</summary>
	private void _check_anim_mirror()
	{
		var loader = ModLoader.Instance;
		if (loader == null)
		{
			return;
		}
		_anim_events = 0;
		loader.events.subscribe(CoreEvents.ENTITY_ANIM_STATE, _on_anim_event, 0, this);
		AnimationStateMachine.broadcast_enabled = false;
		AnimationStateMachine.mirror_enabled = true;
		bool mirrored = _sm.mirror_state("idle");
		loader.events.unsubscribe(CoreEvents.ENTITY_ANIM_STATE, _on_anim_event);
		Log.Info($"probe: mirror ok={mirrored} state={_sm.get_current_state()} echo={_anim_events}");
		if (!mirrored || _sm.get_current_state() != "idle")
		{
			_fail($"mirror_state did not switch: {_sm.get_current_state()}");
		}
		if (_anim_events != 0)
		{
			_fail($"mirror echoed {_anim_events} broadcast(s)");
		}
	}

	/// <summary>
	/// 联机第三阶段的通用旋钮：六个生成闸门默认全空（单机不能被拦），掉落编号能从指定值续上，
	/// 卡槽快照在空卡槽上不炸
	/// </summary>
	private void _check_generation_gates()
	{
		bool gates_null = BattleManager.zombie_spawn_gate == null
			&& BulletRegistry.spawn_gate == null
			&& SkySunSpawner.spawn_gate == null
			&& SeedBank.conveyor_spawn_gate == null
			&& BattleScreen.coin_spawn_gate == null
			&& BattleFlow.next_wave_gate == null
			&& DropItem.collect_gate == null;
		Log.Info($"probe: gates_null={gates_null}");
		if (!gates_null)
		{
			_fail("a generation gate is set by default (single player would be blocked)");
		}

		DropItem.reset_drop_id_allocator(100);
		int drop_id = DropItem.take_next_drop_id();
		DropItem.reset_drop_id_allocator(1);
		Log.Info($"probe: drop_id_next={drop_id}");
		if (drop_id != 100)
		{
			_fail($"drop id allocator did not continue from 100: {drop_id}");
		}

		var bank = new SeedBank();
		int packets = bank.snapshot_packets().Count;
		bank.apply_snapshot_packets(new Godot.Collections.Array<GodotDictionary>(), _ => null);
		Log.Info($"probe: bank_snapshot_ok packets={packets}");
		if (packets != 0)
		{
			_fail($"empty bank snapshot has {packets} packets");
		}
	}

	/// <summary>
	/// 联机镜像子弹：`from_host` 是唯一能过发射闸门的后门，且 `puppet` 置位后不自己飞
	/// （位置由快照给，命中 / 过期全听房主）
	/// </summary>
	private void _check_bullet_mirror()
	{
		var loader = ModLoader.Instance;
		if (loader == null)
		{
			_fail("ModLoader.Instance missing");
			return;
		}
		BulletRegistry.spawn_gate = (id, source) => true;
		Bullet gated = BulletRegistry.create(loader.registries, "pvz:pea", Entity.Faction.PLANT, null);
		Bullet mirror = BulletRegistry.create(loader.registries, "pvz:pea", Entity.Faction.PLANT, null, true);
		BulletRegistry.spawn_gate = null;
		Log.Info($"probe: bullet_gate blocked={gated == null} mirror_created={mirror != null}");
		if (gated != null)
		{
			_fail("bullet gate did not block a local shot");
			gated.Free();
		}
		if (mirror == null)
		{
			_fail("from_host bullet was blocked by the gate");
			return;
		}
		mirror.launch(new Vector2(100.0f, 200.0f));
		mirror.puppet = true;
		mirror.advance(0.5f);
		bool stayed = mirror.Position.IsEqualApprox(new Vector2(100.0f, 200.0f));
		Log.Info($"probe: bullet_puppet stayed={stayed} pos={mirror.Position}");
		if (!stayed)
		{
			_fail($"puppet bullet moved on its own: {mirror.Position}");
		}
		mirror.Free();
	}

	/// <summary>
	/// 联机镜像钱币：`setup_puppet()` 之后不落、不淡、不自己进账；点它只走 `collect_gate`
	/// （位置与存亡全听房主快照，进账在房主那边）
	/// </summary>
	private void _check_coin_mirror()
	{
		var coin = new GoldCoin();
		coin.setup_puppet();
		AddChild(coin);
		coin.Position = new Vector2(120.0f, 260.0f);
		coin._Process(0.5);
		bool stayed = coin.Position.IsEqualApprox(new Vector2(120.0f, 260.0f));
		bool idle = coin.get_state() == CoinBase.State.IDLE;
		bool untouched = !coin.is_picked();
		coin.request_collect();
		bool no_score = coin.get_state() == CoinBase.State.IDLE && !coin.is_picked();

		bool gated = false;
		DropItem.collect_gate = _ =>
		{
			gated = true;
			return true;
		};
		coin.try_request_collect();
		DropItem.collect_gate = null;
		Log.Info($"probe: coin_puppet stayed={stayed} idle={idle} no_score={no_score} gate={gated}");
		if (!coin.puppet || !stayed || !idle || !untouched || !no_score || !gated)
		{
			_fail($"coin puppet misbehaved: puppet={coin.puppet} stayed={stayed} idle={idle}"
				+ $" picked={coin.is_picked()} state={coin.get_state()} gate={gated}");
		}
		coin.QueueFree();
	}

	private void _on_anim_event(GodotDictionary payload)
	{
		_anim_events += 1;
		_anim_state_seen = payload.ContainsKey("state") ? payload["state"].AsString() : "";
		_anim_entity_seen = payload.ContainsKey("entity_id") ? payload["entity_id"].AsInt32() : 0;
	}

	/// <summary>
	/// 卡槽分块（纯数据）：按人数均分、「零头给靠后的块」、合并卡表紧凑、归属判定、
	/// 撞车按 peer id 大的一方让 —— 房主与客户端都按同一套算，结论必须一致
	/// </summary>
	private void _check_slot_layout()
	{
		var w62 = Pvz.Mods.Netplay.NetplaySlotLayout.block_widths(6, 2);
		var w72 = Pvz.Mods.Netplay.NetplaySlotLayout.block_widths(7, 2);
		var w53 = Pvz.Mods.Netplay.NetplaySlotLayout.block_widths(5, 3);
		bool widths_ok = w62.Length == 2 && w62[0] == 3 && w62[1] == 3
			&& w72.Length == 2 && w72[0] == 3 && w72[1] == 4
			&& w53.Length == 3 && w53[0] == 1 && w53[1] == 2 && w53[2] == 2;
		Log.Info($"probe: slot_widths 6/2={string.Join(",", w62)} 7/2={string.Join(",", w72)} 5/3={string.Join(",", w53)}");
		if (!widths_ok)
		{
			_fail("slot block widths are wrong");
		}

		var blocks = new Godot.Collections.Array
		{
			new GodotDictionary
			{
				{ "peer", 1 },
				{ "cards", new Godot.Collections.Array { "pvz:peashooter", "pvz:sunflower", "pvz:wallnut" } },
			},
			new GodotDictionary
			{
				{ "peer", 3 },
				{ "cards", new Godot.Collections.Array { "pvz:cherrybomb" } },
			},
		};
		var composed = Pvz.Mods.Netplay.NetplaySlotLayout.compose(blocks);
		int card_count = composed["cards"].AsGodotArray().Count;
		var ranges = composed["ranges"].AsGodotDictionary();
		var host_range = Pvz.Mods.Netplay.NetplaySlotLayout.range_of(ranges, 1);
		var peer_range = Pvz.Mods.Netplay.NetplaySlotLayout.range_of(ranges, 3);
		bool owns_ok = Pvz.Mods.Netplay.NetplaySlotLayout.owns_index(ranges, 1, 2)
			&& !Pvz.Mods.Netplay.NetplaySlotLayout.owns_index(ranges, 1, 3)
			&& Pvz.Mods.Netplay.NetplaySlotLayout.owns_index(ranges, 3, 3)
			&& !Pvz.Mods.Netplay.NetplaySlotLayout.owns_index(ranges, 3, 0);
		Log.Info($"probe: slot_compose cards={card_count} host={host_range["start"]}:{host_range["count"]}"
			+ $" peer={peer_range["start"]}:{peer_range["count"]} owns={owns_ok}");
		if (card_count != 4 || host_range["start"].AsInt32() != 0 || host_range["count"].AsInt32() != 3
			|| peer_range["start"].AsInt32() != 3 || peer_range["count"].AsInt32() != 1 || !owns_ok)
		{
			_fail("slot compose / ownership is wrong");
		}

		bool yield_ok = Pvz.Mods.Netplay.NetplayCardSync._must_yield(3, 1)
			&& !Pvz.Mods.Netplay.NetplayCardSync._must_yield(1, 3)
			&& !Pvz.Mods.Netplay.NetplayCardSync._must_yield(2, 2);
		Log.Info($"probe: slot_yield big_loses={yield_ok}");
		if (!yield_ok)
		{
			_fail("conflict yield rule is wrong");
		}
	}

	private void _fail(string reason)
	{
		_ok = false;
		Log.Error($"probe: {reason}");
	}
}
