using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 砸罐子（4-5 + 益智 10 关 + 无尽）的罐子层与整关流程（原版 `Challenge` 的 ScaryPotter 那一支）
///
/// 一关分几批罐子，每批配置写在关卡脚本里（[member BattleLevel.pot_batches]）：
///
///   {"columns": [6, 7, 8],              ## 这一批罐子摆在哪几列（每列 5 行，空格才摆）
///    "hint_pots": 0,                    ## 其中几只植物罐刷成绿叶提示罐（原版 POT_LEAF）
///    "zombie_hint_pots": 0,             ## 其中几只巨人罐刷成僵尸脸（原版换 `POT_ZOMBIE`）
///    "sun_pots": 0,                     ## 几只阳光罐（每只 1~3 颗阳光）
///    "plants": {"pvz:peashooter": 5, "pvz:squash": 5},
///    "zombies": {"pvz:normal": 4, "pvz:bucket": 1}}
///
/// 一批什么时候算清：**罐子全砸开 + 场上没有活僵尸**（原版 `ScaryPotterIsCompleted()`）。
/// 清完之后由关卡脚本清场、放戴夫台词、再摆下一批（原版 `PuzzleNextStageClear()` 的时序）。
///
/// 罐子里开出植物时**不直接种**：发 `seed_packet_dropped`，由宿主崩一张可用种子包到草坪上
/// （原版 `COIN_USABLE_SEED_PACKET`，玩家自己捡、自己找格子种）。开出僵尸则原地放出来。
///
/// 移植自 `src/battle/pot/scary_pot_director.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ScaryPotDirector : BattleMode
{
	/// <summary>
	/// 一批清完（罐子空 + 无活僵尸）
	/// </summary>
	[Signal]
	public delegate void batch_clearedEventHandler();

	/// <summary>
	/// 开出一张可用种子包：植物 id + 棋盘坐标（罐子底边中点，宿主自己往上摆卡）
	/// </summary>
	[Signal]
	public delegate void seed_packet_droppedEventHandler(StringName plant_id, Vector2 board_position);

	/// <summary>
	/// 阳光罐砸开：格子左上角 + 要几颗阳光（原版 `SCARYPOT_SUN` 的 `AddCoin(..., COIN_SUN)`）
	/// </summary>
	[Signal]
	public delegate void sun_pot_droppedEventHandler(Vector2 board_position, int count);

	/// <summary>
	/// 罐子里崩出的可用种子包：卡面场景 / 落点（相对罐子底边中点）/ 层级
	/// </summary>
	public const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	public static readonly Vector2 PACKET_START_OFFSET = new Vector2(-20.0f, -100.0f);

	/// <summary>
	/// 原版可用种子包是 `COIN_MOTION_FROM_PLANT`：从格子左上 (20,0) 抛起，落点比起点低 15~35 px
	/// </summary>
	public static readonly Vector2 PACKET_REST_OFFSET = new Vector2(-20.0f, -72.0f);

	/// <summary>
	/// 种子包在空中抛起的最高点（原版初速 -1.7~-3.4 px/tick，约 20~40 px）
	/// </summary>
	public static readonly Vector2 PACKET_PEAK_OFFSET = new Vector2(-20.0f, -138.0f);

	/// <summary>
	/// 原版 `Coin::GetDisappearTime()` 对砸罐子 / 拉霸的可用种子包返回 1500 tick = 15 秒
	/// </summary>
	public const float PACKET_LIFETIME_SECONDS = 15.0f;

	/// <summary>
	/// 最后 3 秒闪烁（原版 `mDisappearCounter > aDisappearTime - 300 && % 60 < 30`）
	/// </summary>
	public const float PACKET_BLINK_SECONDS = 3.0f;

	/// <summary>
	/// 无尽一轮清完到下一轮罐子落下之间停多久（原版 `mNextSurvivalStageCounter = 500`）
	/// </summary>
	public const float ENDLESS_GAP_SECONDS = 5.0f;

	/// <summary>
	/// 罐子行号从 0 到 `get_row_count()-1`
	/// 批次配置（深拷贝，关卡脚本之后改字段不影响本关）
	/// </summary>
	private GodotArray _batches = new GodotArray {  };

	/// <summary>
	/// 场上还立着的罐子
	/// </summary>
	private Godot.Collections.Array<ScaryPot> _pots = new Godot.Collections.Array<ScaryPot> {  };

	/// <summary>
	/// 草坪上还没捡的可用种子包（换批 / 退出时一起清）
	/// </summary>
	private Godot.Collections.Array<SeedPacketWidget> _packets = new Godot.Collections.Array<SeedPacketWidget> {  };

	/// <summary>
	/// 每张种子包活了多久（原版 `mDisappearCounter`，1500 tick = 15 秒）
	/// </summary>
	private readonly Dictionary<SeedPacketWidget, float> _packet_ages = new Dictionary<SeedPacketWidget, float>();

	/// <summary>
	/// 已经被端在手里的那张（值 = 端着它的手持物；原版 `Coin::mIsBeingCollected`）
	/// </summary>
	private readonly Dictionary<SeedPacketWidget, HeldItem> _held_packets = new Dictionary<SeedPacketWidget, HeldItem>();

	/// <summary>
	/// 卡片从罐口抛出的补间（点起来要停在原地，别让补间继续把它挪到落点）
	/// </summary>
	private readonly Dictionary<SeedPacketWidget, Tween> _packet_tweens = new Dictionary<SeedPacketWidget, Tween>();

	/// <summary>
	/// 手持物系统（订阅「放下」：端着的那张要退回场上）
	/// </summary>
	private HandSystem _hand_system = null;

	/// <summary>
	/// 最后开掉的罐子格（无尽奖励币从这一格中心 +40 掉）
	/// </summary>
	private Vector2I _last_open_cell = new Vector2I(-1, -1);

	/// <summary>
	/// 这一批现在能不能砸（开场前 / 换批对话期间关掉）
	/// </summary>
	private bool _active = false;

	/// <summary>
	/// 这一批已经清完（`wait_batch_cleared()` 之前就清完时靠它直接返回）
	/// </summary>
	private bool _cleared = false;

	/// <summary>
	/// 同一时刻只抡一把锤子（原版 `mChallengeState == CHALLENGE_STATE_MALLET`）
	/// </summary>
	private bool _hammer_busy = false;

	public bool setup(BattleManager battle_manager, Node host_node, GodotArray batches)
	{
		if (!setup_mode(battle_manager, _level_from_host(host_node), host_node))
		{
			Log.Error("砸罐子：管理器或宿主为空，罐子层没有装上");
			return false;
		}
		_batches = batches.Duplicate(true);
		// 僵尸死 / 离场都要重判「这一批清完没有」；管理器没有 `zombie_removed`，
		// 死亡那一拍 + 宿主每帧的 `is_batch_cleared()` 轮询足够（推车把僵尸推走也走 `died`）
		manager.zombie_died += _on_zombie_gone;
		// 新出生的僵尸（罐子里放出来的 / 舞王召唤的）都要接上「有没有罐子 / 开罐」两个口子
		manager.zombie_spawned += _on_zombie_spawned;
		// 小丑僵尸炸开要带着 3×3 的罐子一起开（原版 `Challenge::ScaryPotterJackExplode()`）；
		// 事件是全局总线，出场时记得退订（`_exit_tree`）
		if (ModLoader.Instance.events != null)
		{
			ModLoader.Instance.events.subscribe(CoreEvents.BATTLE_JACKBOX_EXPLODED, _on_jackbox_exploded, 0, this);
		}
		// 罐子里的东西由导演自己放（种子包 / 阳光），宿主只提供手 / 阳光层
		seed_packet_dropped += _on_seed_packet_dropped;
		sun_pot_dropped += _on_sun_pot_dropped;
		_hand_system = host != null && IsInstanceValid(host) && host.HasMethod("get_hand_system")
			? host.Call("get_hand_system").As<HandSystem>()
			: null;
		if (_hand_system != null)
		{
			_hand_system.item_cleared += _on_hand_item_cleared;
		}
		return true;
	}

	public BattleLevel _level_from_host(Node host_node)
	{
		if (host_node != null && host_node.HasMethod("get_battle_level"))
		{
			return host_node.Call("get_battle_level").As<BattleLevel>();
		}
		return null;
	}

	public override void _ExitTree()
	{
		if (ModLoader.Instance.events != null)
		{
			ModLoader.Instance.events.unsubscribe_owner(this);
		}
		if (manager != null && IsInstanceValid(manager))
		{
			manager.zombie_died -= _on_zombie_gone;
			manager.zombie_spawned -= _on_zombie_spawned;
		}
		if (_hand_system != null && IsInstanceValid(_hand_system))
		{
			_hand_system.item_cleared -= _on_hand_item_cleared;
		}
		_hand_system = null;
	}

	/// <summary>
	/// 给新僵尸接上罐子探针 / 开罐口子（巨人砸罐用）
	/// </summary>
	public void _on_zombie_spawned(Zombie zombie)
	{
		if (zombie == null || !IsInstanceValid(zombie))
		{
			return;
		}
		zombie.scary_pot_probe = Callable.From((int lane, int col) =>
		{
			if (!IsInstanceValid(this) || !_active)
			{
				return false;
			}
			var pot = pot_at_cell(lane, col);
			return pot != null && !pot.is_open;
		});
		zombie.scary_pot_open = Callable.From((int lane, int col) =>
		{
			if (!IsInstanceValid(this))
			{
				return;
			}
			break_at_cell(lane, col, true);
		});
	}

	public override void _Process(double delta)
	{
		if (manager == null || !IsInstanceValid(manager))
		{
			return;
		}
		_update_lantern_reveal((float)delta);
		_update_mouse_highlight();
		_update_packet_lifetimes((float)delta);
	}

	/// <summary>
	/// 路灯花透视：3×3 内任一株路灯花（原版 `GridItem::UpdateScaryPot()`）
	/// </summary>
	public void _update_lantern_reveal(float delta)
	{
		if (_pots.Count == 0)
		{
			return;
		}
		var lanterns = new Godot.Collections.Array<Plant>();
		foreach (var plant in manager.get_plants())
		{
			if (plant != null && IsInstanceValid(plant) && plant.is_alive() && plant.id == "pvz:plantern")
			{
				lanterns.Add(plant);
			}
		}
		foreach (var pot in _pots)
		{
			if (pot == null || !IsInstanceValid(pot))
			{
				continue;
			}
			var lit = false;
			foreach (var plant in lanterns)
			{
				if (Mathf.Abs(plant.col - pot.col) <= 1 && Mathf.Abs(plant.lane - pot.lane) <= 1)
				{
					lit = true;
					break;
				}
			}
			pot.update_lantern(lit, delta);
		}
	}

	/// <summary>
	/// 鼠标悬停的罐子：前半罐 additive 白描边（原版 `Board.cpp` 每帧置 `mHighlighted`）
	/// </summary>
	public void _update_mouse_highlight()
	{
		if (_pots.Count == 0)
		{
			return;
		}
		ScaryPot hovered = null;
		var map = manager.get_map();
		if (_active && map != null)
		{
			// 鼠标点走 `BattleMap` 的坐标出口（相机不在归位点时视口 ≠ 画布，自己减原点会偏右）
			if (map.get_board_rect().HasPoint(map.mouse_canvas_point()))
			{
				hovered = pot_at(map.mouse_board_point());
			}
		}
		foreach (var pot in _pots)
		{
			if (pot != null && IsInstanceValid(pot))
			{
				pot.set_mouse_highlight(pot == hovered);
			}
		}
	}

	/// <summary>
	/// 可用种子包 15 秒寿命：最后 3 秒闪烁（原版 `Coin::GetDisappearTime()` / 绘制那一段）
	/// </summary>
	public void _update_packet_lifetimes(float delta)
	{
		for (var i = _packets.Count - 1; i >= 0; i--)
		{
			var packet = _packets[i];
			if (packet == null || !IsInstanceValid(packet))
			{
				_packets.RemoveAt(i);
				continue;
			}
			var age = _packet_ages.TryGetValue(packet, out var value) ? value + delta : delta;
			_packet_ages[packet] = age;
			// 端在手里（原版 `Coin::UpdateCollected()`）：照旧数 `mDisappearCounter`，
			// 但不淡出、不闪 —— 硬币这时还没 `Die()`，等放下 / 种下再说
			if (_held_packets.ContainsKey(packet))
			{
				continue;
			}
			var left = PACKET_LIFETIME_SECONDS - age;
			if (left <= 0.0f)
			{
				_packet_ages.Remove(packet);
				_packets.RemoveAt(i);
				packet.QueueFree();
				continue;
			}
			var blink = left <= PACKET_BLINK_SECONDS && (int)(age * 10.0f) % 2 == 0;
			packet.Modulate = new Color(1.0f, 1.0f, 1.0f, blink ? 0.5f : 1.0f);
		}
	}

	/// <summary>
	/// 换一份罐子配置（无尽关每轮按 `BattleLevel.get_pot_stage()` 重设）
	/// </summary>
	public void set_batches(GodotArray batches)
	{
		_batches = batches.Duplicate(true);
	}

	#region 摆罐

	/// <summary>
	/// 摆第 [param index] 批罐子：挑空格 → 抽内容 → 建罐子（原版 `ScaryPotterPopulate()`）
	///
	/// 同一格不会叠两只；已经有植物的格子跳过（上一批留下的植物在清场后才会消失）。
	/// 返回真实摆出来的数量。
	/// </summary>
	public int spawn_batch(int index)
	{
		if (manager == null || index < 0 || index >= _batches.Count)
		{
			Log.Warn($"砸罐子：批次 {index} 不存在，摆罐被跳过");
			return 0;
		}
		var config = _batches[index].AsGodotDictionary();
		var columns = config.ContainsKey("columns") ? config["columns"].AsGodotArray() : new GodotArray();
		if (columns.Count == 0)
		{
			Log.Warn($"砸罐子：批次 {index} 没写 columns，摆罐被跳过");
			return 0;
		}
		// 可摆的格子：列 × 全部行，跳过已有植物 / 已有罐子的格
		var cells = new Godot.Collections.Array<Vector2I>();
		foreach (var column in columns)
		{
			var col = column.AsInt32();
			for (var lane = 0; lane < manager.get_row_count(); lane++)
			{
				if (!_is_cell_free(lane, col))
				{
					continue;
				}
				cells.Add(new Vector2I(col, lane));
			}
		}
		// 内容池：植物 + 僵尸，按数量展开
		var contents = new Godot.Collections.Array<GodotDictionary>();
		var plants = config.ContainsKey("plants") ? config["plants"].AsGodotDictionary() : new GodotDictionary();
		foreach (var plant_id in plants.Keys)
		{
			for (var i = 0; i < plants[plant_id].AsInt32(); i++)
			{
				contents.Add(new GodotDictionary
				{
					{ "kind", "plant" },
					{ "id", plant_id.AsString() },
				});
			}
		}
		var zombies = config.ContainsKey("zombies") ? config["zombies"].AsGodotDictionary() : new GodotDictionary();
		foreach (var zombie_id in zombies.Keys)
		{
			for (var i = 0; i < zombies[zombie_id].AsInt32(); i++)
			{
				contents.Add(new GodotDictionary
				{
					{ "kind", "zombie" },
					{ "id", zombie_id.AsString() },
				});
			}
		}
		var sun_pots = config.ContainsKey("sun_pots") ? config["sun_pots"].AsInt32() : 0;
		for (var i = 0; i < sun_pots; i++)
		{
			contents.Add(new GodotDictionary { { "kind", "sun" } });
		}
		if (contents.Count == 0)
		{
			Log.Warn($"砸罐子：批次 {index} 没写内容，摆罐被跳过");
			return 0;
		}
		if (contents.Count > cells.Count)
		{
			Log.Warn($"砸罐子：批次 {index} 内容 {contents.Count} 个 > 空格 {cells.Count} 个，多余的罐子没地方摆");
		}
		_shuffle(cells);
		_shuffle(contents);
		var count = Mathf.Min(cells.Count, contents.Count);
		var created = 0;
		for (var i = 0; i < count; i++)
		{
			var cell = cells[i];
			var content = contents[i];
			if (_create_pot(content, cell.Y, cell.X))
			{
				created += 1;
			}
		}
		_apply_hint_look(created, config.ContainsKey("hint_pots") ? config["hint_pots"].AsInt32() : 0);
		_apply_zombie_hint(config.ContainsKey("zombie_hint_pots") ? config["zombie_hint_pots"].AsInt32() : 0);
		_active = true;
		_cleared = false;
		_hammer_busy = false;
		Log.Info($"砸罐子：第 {index + 1} 批摆出 {created} 只罐子（列 {columns} / 提示罐 "
			+ $"{(config.ContainsKey("hint_pots") ? config["hint_pots"].AsInt32() : 0)} / 僵尸脸 "
			+ $"{(config.ContainsKey("zombie_hint_pots") ? config["zombie_hint_pots"].AsInt32() : 0)} / 阳光罐 {sun_pots}）");
		return created;
	}

	/// <summary>
	/// 把其中 [param hint_count] 只**植物罐**刷成绿叶（原版只对 `SCARYPOT_SEED` 换 `POT_LEAF`）
	/// </summary>
	public void _apply_hint_look(int _total, int hint_count)
	{
		if (hint_count <= 0)
		{
			return;
		}
		var candidates = new Godot.Collections.Array<ScaryPot>();
		foreach (var pot in _pots)
		{
			if (pot.kind == "plant" && pot.look == ScaryPot.LOOK_BROWN)
			{
				candidates.Add(pot);
			}
		}
		_shuffle(candidates);
		var hinted = Mathf.Min(hint_count, candidates.Count);
		for (var i = 0; i < hinted; i++)
		{
			candidates[i].set_look(ScaryPot.LOOK_LEAF);
		}
		if (hinted < hint_count)
		{
			Log.Warn($"砸罐子：提示罐要 {hint_count} 只，植物罐只够 {hinted} 只");
		}
	}

	/// <summary>
	/// 把其中 [param hint_count] 只**巨人罐**刷成僵尸脸（原版 `ScaryPotterChangePotType(POT_ZOMBIE)`）
	///
	/// 只有无尽关第 3 轮起刷；原版也是只挑 `ZOMBIE_GARGANTUAR` 的罐子换外观。
	/// </summary>
	public void _apply_zombie_hint(int hint_count)
	{
		if (hint_count <= 0)
		{
			return;
		}
		var candidates = new Godot.Collections.Array<ScaryPot>();
		foreach (var pot in _pots)
		{
			if (pot.kind == "zombie" && pot.zombie_id == "pvz:gargantuar"
				&& pot.look == ScaryPot.LOOK_BROWN)
			{
				candidates.Add(pot);
			}
		}
		_shuffle(candidates);
		var hinted = Mathf.Min(hint_count, candidates.Count);
		for (var i = 0; i < hinted; i++)
		{
			candidates[i].set_look(ScaryPot.LOOK_ZOMBIE);
		}
		if (hinted < hint_count)
		{
			Log.Warn($"砸罐子：僵尸脸罐要 {hint_count} 只，巨人罐只够 {hinted} 只");
		}
	}

	public bool _is_cell_free(int lane, int col)
	{
		if (manager.get_plant_at(lane, col) != null)
		{
			return false;
		}
		return pot_at_cell(lane, col) == null;
	}

	public bool _create_pot(GodotDictionary content, int lane, int col)
	{
		var kind = content.ContainsKey("kind") ? new StringName(content["kind"].AsString()) : new StringName("plant");
		var id = content.ContainsKey("id") ? new StringName(content["id"].AsString()) : new StringName("");
		var pot = new ScaryPot();
		pot.setup(kind,
			kind == "plant" ? id : new StringName(""),
			kind == "zombie" ? id : new StringName(""),
			ScaryPot.LOOK_BROWN, lane, col);
		if (kind == "sun")
		{
			// 原版 `ScaryPotterPlacePot()`：`mSunCount = Rand(3) + 1`
			pot.sun_count = GD.RandRange(1, 3);
		}
		var map = manager.get_map();
		if (map == null)
		{
			pot.Free();
			return false;
		}
		// 罐子底边中点 = 格子底边中点（原版 `PlantCell` 里 `(size.x/2, size.y)`）
		pot.Position = map.get_plant_anchor(col, lane)
			+ new Vector2(map.cell_width * 0.5f, map.cell_height);
		manager.get_battlefield().AddChild(pot);
		pot.opened += _on_pot_opened;
		_pots.Add(pot);
		return true;
	}

	#endregion

	#region 砸罐

	/// <summary>
	/// 棋盘坐标上一只没开的罐子（没有返回 null）
	/// </summary>
	public ScaryPot pot_at(Vector2 board_position)
	{
		var map = manager?.get_map();
		if (map == null)
		{
			return null;
		}
		// 原版 `Board::MouseHitTest()` 用 `PixelToGridX/Y` 判罐子，不按贴图包围盒
		// [param board_position] 是棋盘点（罐子 `Position` 那套）：`get_cell_at()` 吃画布点，
		// 直接喂会再减一次原点、整体偏左，所以走 `cell_at_board()`
		var cell = map.cell_at_board(board_position);
		if (cell.X < 0)
		{
			return null;
		}
		return pot_at_cell(cell.Y, cell.X);
	}

	/// <summary>
	/// 某一格上的罐子（铲子 / 提示框用）
	/// </summary>
	public ScaryPot pot_at_cell(int lane, int col)
	{
		foreach (var pot in _pots)
		{
			if (pot == null || !IsInstanceValid(pot))
			{
				continue;
			}
			if (pot.lane == lane && pot.col == col)
			{
				return pot;
			}
		}
		return null;
	}

	/// <summary>
	/// 点一下棋盘：点到罐子就抡锤（返回 true 表示这一下被罐子吃掉）
	/// </summary>
	public bool try_break_at(Vector2 board_position)
	{
		if (!_active)
		{
			return false;
		}
		var pot = pot_at(board_position);
		if (pot == null)
		{
			return false;
		}
		return break_pot(pot);
	}

	/// <summary>
	/// 砸某一格上的罐子（巨人砸罐走这条，[param instant] = 不摆锤）
	/// </summary>
	public bool break_at_cell(int lane, int col, bool instant = false)
	{
		if (!_active)
		{
			return false;
		}
		var pot = pot_at_cell(lane, col);
		if (pot == null)
		{
			return false;
		}
		if (instant)
		{
			if (pot.is_open)
			{
				return false;
			}
			pot.open_instant();
			return true;
		}
		return break_pot(pot);
	}

	/// <summary>
	/// 抡锤砸一只罐子（同一时刻只允许一把锤子）
	///
	/// 不 await：罐子自己用 Tween 排开罐时序，砸开后 `_on_pot_opened()` 里复位锤子状态。
	/// </summary>
	public bool break_pot(ScaryPot pot)
	{
		if (pot == null || !IsInstanceValid(pot) || pot.is_open)
		{
			return false;
		}
		if (_hammer_busy)
		{
			return true;
		}
		_hammer_busy = true;
		pot.open();
		return true;
	}

	public void _on_pot_opened(ScaryPot pot)
	{
		_hammer_busy = false;
		_pots.Remove(pot);
		_last_open_cell = pot.get_cell();
		if (!_active)
		{
			return;
		}
		if (pot.kind == "plant")
		{
			EmitSignal(SignalName.seed_packet_dropped, pot.plant_id, pot.Position);
		}
		else if (pot.kind == "zombie")
		{
			_spawn_pot_zombie(pot);
		}
		else if (pot.kind == "sun")
		{
			_spawn_pot_suns(pot);
		}
		else
		{
			Log.Warn($"砸罐子：罐子内容是 {pot.kind.ToString()}，既不是植物也不是僵尸");
		}
		_check_cleared();
	}

	/// <summary>
	/// 阳光罐：冒出 1~3 颗阳光（原版 `ScaryPotterOpenPot()` 的 `SCARYPOT_SUN` 分支）
	///
	/// 原版落点是格子左上角，第 i 颗往右偏 15；宿主给太阳根节点（60x60 的中心）再补偏移。
	/// </summary>
	public void _spawn_pot_suns(ScaryPot pot)
	{
		var map = manager.get_map();
		var at = pot.Position;
		if (map != null)
		{
			at = pot.Position + new Vector2(-map.cell_width * 0.5f, -map.cell_height);
		}
		EmitSignal(SignalName.sun_pot_dropped, at, Mathf.Max(pot.sun_count, 1));
	}

	/// <summary>
	/// 罐子里开出僵尸：放在罐子那一格（原版 `ScaryPotterOpenZombiePot()` 用格子左边当 x）
	/// </summary>
	public void _spawn_pot_zombie(ScaryPot pot)
	{
		if (manager == null)
		{
			return;
		}
		var map = manager.get_map();
		var at = pot.Position;
		if (map != null)
		{
			at = new Vector2(pot.Position.X - map.cell_width * 0.5f, pot.Position.Y);
		}
		var zombie = manager.spawn_summoned_zombie(pot.zombie_id, pot.lane, at);
		if (zombie == null)
		{
			Log.Warn($"砸罐子：僵尸 {pot.zombie_id.ToString()} 放不出来");
		}
	}

	#endregion

	#region 清场 / 批次

	/// <summary>
	/// 本批是否已清（罐子空 + 无活僵尸）
	/// </summary>
	public bool is_batch_cleared()
	{
		if (!_cleared)
		{
			_check_cleared();
		}
		return _cleared;
	}

	/// <summary>
	/// 清场（原版 `Challenge::PuzzleNextStageClear()`）：罐子、植物、残余僵尸一起收掉
	///
	/// 下一批的戴夫台词排在清场之后、摆新罐之前（原版也是先清再让戴夫开口）。
	/// </summary>
	public void clear_field()
	{
		_active = false;
		_cleared = false;
		_hammer_busy = false;
		foreach (var pot in _pots.Duplicate())
		{
			if (pot != null && IsInstanceValid(pot))
			{
				pot.QueueFree();
			}
		}
		_pots.Clear();
		// 原版 `PuzzleNextStageClear()`：清掉没捡的可用种子包（含手里拿的那张）
		clear_packets();
		if (manager != null)
		{
			manager.clear_pot_field();
		}
		// 其它钱币 `TryAutoCollectAfterLevelAward()`：自动收走（战利品 LootDrop 除外，要玩家亲手点）
		var tree = GetTree();
		if (tree != null)
		{
			foreach (Node node in tree.GetNodesInGroup(DropItem.GROUP))
			{
				if (node is DropItem item && IsInstanceValid(item) && item is not LootDrop
					&& (item is not CoinBase { from_present: true }) && item.can_be_picked())
				{
					item.request_collect();
				}
			}
		}
		// 原版 `PlaySample(SOUND_HUGE_WAVE)` + 屏幕闪白 `PARTICLE_SCREEN_FLASH`
		var wave = AssetRegistry.get_audio("res://pak/sounds/hugewave.ogg");
		if (wave != null)
		{
			SoundManager.Instance.play_sfx_with_pool(wave);
		}
		_screen?.play_screen_flash();
	}

	/// <summary>
	/// 宿主（`BattleScreen`）：闪屏 / 掉币这些表现件都在它身上，这里只借通用口
	/// </summary>
	private BattleScreen _screen
	{
		get
		{
			var screen = host as BattleScreen;
			return screen != null && IsInstanceValid(screen) ? screen : null;
		}
	}

	/// <summary>
	/// 场上还立着几只罐子（HUD / 探针用）
	/// </summary>
	public int get_pot_count()
	{
		var count = 0;
		foreach (var pot in _pots)
		{
			if (pot != null && IsInstanceValid(pot) && !pot.is_open)
			{
				count += 1;
			}
		}
		return count;
	}

	public void _on_zombie_gone(Zombie _zombie = null)
	{
		_check_cleared();
	}

	/// <summary>
	/// 小丑僵尸炸开：炸点 3×3 内的罐子一起砸开（原版 `Challenge::ScaryPotterJackExplode()`）
	///
	/// 连锁也走这一条：炸开的罐子里再冒出小丑 → 再炸 → 再把周围的罐子掀开。
	/// 这里不走锤子（`break_pot()` 有「同一时刻只允许一把锤子」），直接 `open_instant()`。
	/// </summary>
	public void _on_jackbox_exploded(GodotDictionary payload)
	{
		if (!_active || manager == null)
		{
			return;
		}
		var map = manager.get_map();
		if (map == null)
		{
			return;
		}
		// `position` 是僵尸矩形的中心（棋盘点），同 `pot_at()` 的口径
		var cell = map.cell_at_board(
			payload.ContainsKey("position") ? payload["position"].AsVector2() : Vector2.Zero
		);
		if (cell.X < 0)
		{
			return;
		}
		foreach (var pot in _pots.Duplicate())
		{
			if (pot == null || !IsInstanceValid(pot) || pot.is_open)
			{
				continue;
			}
			if (Mathf.Abs(pot.col - cell.X) <= 1 && Mathf.Abs(pot.lane - cell.Y) <= 1)
			{
				// 原版 `ScaryPotterJackExplode()` 直接 `ScaryPotterOpenPot()`：不摆锤、当帧开
				pot.open_instant();
			}
		}
		// 原版 `Board::ShakeBoard(4, -6)`
		if (host != null && host.HasMethod("shake_board"))
		{
			host.Call("shake_board", new Vector2(4.0f, -6.0f));
		}
		Log.Info($"砸罐子：小丑炸开 ({cell.Y},{cell.X}) 周围的罐子");
	}

	public void _check_cleared()
	{
		if (_cleared || !_active || manager == null)
		{
			return;
		}
		if (get_pot_count() > 0)
		{
			return;
		}
		// 原版 `ScaryPotterIsCompleted()` = 罐子空 + `!AreEnemyZombiesOnScreen()`：
		// 被魅惑的僵尸不算敌人，不能因为它还在场上就干等
		if (manager.has_enemy_zombie_on_screen())
		{
			return;
		}
		_cleared = true;
		_active = false;
		EmitSignal(SignalName.batch_cleared);
	}

	#endregion

	#region 整关流程

	/// <summary>
	/// 砸罐子整关：开打 → 一批批清 → 批间清场 / 戴夫台词 / 摆下一批 → 判胜
	///
	/// 原版时序（`Challenge::Update()` 2700 / 2800 那两段）：
	///   第 1 批清完 → 戴夫进场念「更多花瓶」→ 念到某句时摆第 2 批；
	///   第 2 批清完 → 戴夫念「最后一批」→ 摆第 3 批；
	///   第 3 批清完 → `SpawnLevelAward()`。
	/// 本作把「摆下一批」放在台词念完之后（延时差一次对话，其余一致）。
	///
	/// [param endless] = true 走无尽（花瓶终结者(无限)）：一轮清完不判胜，清场、记轮数、
	/// 喊一句「挑战更多花瓶」再摆下一轮，只有被僵尸进屋才结束。
	/// </summary>
	public async Task run_battle(GodotArray _batches = null, GodotArray dialogs = null, bool endless = false)
	{
		start_flow_if_idle();
		if (endless)
		{
			await _run_endless();
			return;
		}
		var configs = _batches;
		for (var index = 0; index < configs.Count; index++)
		{
			if (index > 0)
			{
				clear_field();
				var dialog_index = index - 1;
				if (dialogs != null && dialog_index < dialogs.Count)
				{
					var lines = dialogs[dialog_index].AsGodotArray();
					// 原版戴夫念到 2702 / 2801 就摆下一批（`AdvanceCrazyDaveDialog()`），不是等整段念完
					var hold_line = index == 1 ? 2 : 1;
					var spawned = await _dave_with_spawn(lines, hold_line, index);
					if (is_battle_over())
					{
						return;
					}
					if (!spawned)
					{
						spawn_batch(index);
					}
				}
				else
				{
					spawn_batch(index);
				}
			}
			await _wait_batch_cleared();
			if (is_battle_over())
			{
				return;
			}
		}
		finish_flow();
	}

	/// <summary>
	/// 戴夫台词念到第 [param hold_line] 句时摆下一批罐子（原版 `AdvanceCrazyDaveDialog()` 的 2702 / 2801）
	///
	/// 这一句标 `hold` 先停住，摆完 0.9 秒再 `resume_after_hold()` 接着念；戴夫没挂上 / 台词不够长时兜底。
	/// </summary>
	public async Task<bool> _dave_with_spawn(GodotArray lines, int hold_line, int batch_index)
	{
		if (host == null || !IsInstanceValid(host) || !host.HasMethod("play_dave_dialog"))
		{
			spawn_batch(batch_index);
			return true;
		}
		var tree = GetTree();
		if (tree == null)
		{
			spawn_batch(batch_index);
			return true;
		}
		var staged = lines.Duplicate(true);
		if (hold_line < 0 || hold_line >= staged.Count)
		{
			await dave(lines);
			spawn_batch(batch_index);
			return true;
		}
		var line = staged[hold_line].AsGodotDictionary().Duplicate(true);
		line["hold"] = true;
		staged[hold_line] = line;
		host.Call("play_dave_dialog", staged);
		Node dave_node = null;
		var waited = 0.0f;
		while (waited < 2.0f)
		{
			dave_node = host.FindChild("CrazyDave", true, false);
			if (dave_node != null)
			{
				break;
			}
			await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
			if (!IsInstanceValid(host))
			{
				spawn_batch(batch_index);
				return true;
			}
			waited += (float)GetProcessDeltaTime();
		}
		if (dave_node == null)
		{
			spawn_batch(batch_index);
			return true;
		}
		var spawned = false;
		void SpawnAtHold(int _index)
		{
			if (spawned)
			{
				return;
			}
			spawned = true;
			spawn_batch(batch_index);
			var timer = GetTree().CreateTimer(0.9f, false);
			timer.Timeout += () =>
			{
				if (IsInstanceValid(dave_node) && dave_node.HasMethod("resume_after_hold"))
				{
					dave_node.Call("resume_after_hold");
				}
			};
		}
		var callback = Callable.From<int>(SpawnAtHold);
		dave_node.Connect(BattleCrazyDave.SignalName.hold_reached, callback);
		await ToSignal(dave_node, BattleCrazyDave.SignalName.finished);
		if (dave_node.IsConnected(BattleCrazyDave.SignalName.hold_reached, callback))
		{
			dave_node.Disconnect(BattleCrazyDave.SignalName.hold_reached, callback);
		}
		if (!spawned)
		{
			spawn_batch(batch_index);
		}
		return true;
	}

	/// <summary>
	/// 无尽奖励轮的那只钱袋 / 盆栽（原版 `PuzzlePhaseComplete()`：
	/// 15% 盆栽 / 15% 巧克力 / 70% 钱袋；钱袋点开扇 5 金币或 1 钻石）
	///
	/// [param board_at] 棋盘坐标（调用方已按 `GridToPixelX/Y + 40` 算好）。
	/// </summary>
	public CoinBase spawn_award_coin(Vector2 board_at)
	{
		var screen = _screen;
		if (screen == null)
		{
			return null;
		}
		var garden = screen.garden_save();
		var hit = (int)(screen.battle_random() % 100);
		var present = "";
		if (hit < 15 && garden != null && garden.has_empty_greenhouse())
		{
			present = "plant";
		}
		else if (hit < 30 && garden != null
			&& garden.get_tool_num(GardenDefs.Tool.CHOCOLATE) < 10)
		{
			present = "chocolate";
		}
		// 原版：15% 盆栽 / 15% 巧克力都没掉出来时，前 30% 是金币袋，后面 70% 是钻石袋
		var diamond = present == "" && hit >= 30;
		var coin = screen.drop_coin_at(present == "" ? BattleScreen.KIND_AWARD_BAG : new StringName(""),
			board_at, board_at.Y + 55.0f, true, present, diamond);
		if (coin == null)
		{
			return null;
		}
		// 点开那一拍先扇币（原版 `FanOutCoins()`：5 金币 / 1 钻石），本体再飞钱库
		if (coin is AwardBagCoin bag)
		{
			bag.opened_bag += (Vector2 at) =>
				_fan_out_award(at + new Vector2(20.0f, 0.0f),
					diamond ? "diamond" : "gold", diamond ? 1 : 5);
		}
		Log.Info($"砸罐子：无尽奖励掉落（{coin.get_label()}）");
		return coin;
	}

	/// <summary>
	/// 钱袋点开时扇币（原版 `Coin::FanOutCoins()`）：角度 `PI/2 + PI*(i+1)/(n+1)`，
	/// 初速 5 px/tick；每枚都是独立可点的钱，入账走各自的 `scored`。
	/// </summary>
	private void _fan_out_award(Vector2 at, StringName kind, int count)
	{
		var screen = _screen;
		if (screen == null || count <= 0)
		{
			return;
		}
		for (var index = 0; index < count; index++)
		{
			var coin = screen.spawn_fanout_coin(kind, at);
			if (coin == null)
			{
				return;
			}
			var angle = Mathf.Pi * 0.5f + Mathf.Pi * (index + 1) / (count + 1);
			coin.launch(new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * BattleScreen.COIN_FAN_SPEED);
		}
	}

	/// <summary>
	/// 无尽奖励轮（原版 `PuzzleIsAwardStage()`：stage ≥ 2 且 3 / 10 / 20…）
	/// </summary>
	public bool _is_endless_award(int round)
	{
		var stage = round - 1;
		if (stage < 2)
		{
			return false;
		}
		return stage % 10 == 0 || stage == 3;
	}

	/// <summary>
	/// 无尽：一轮一轮打（原版 `FadeOutLevel()` → `mNextSurvivalStageCounter` 那段）
	///
	/// 每轮清完：记轮数（`BattleLevel.on_pot_round_cleared()`）→ 清场（植物 / 僵尸 / 地上种子包）
	/// → 喊「挑战更多花瓶！N」→ 按 `BattleLevel.get_pot_stage()` 摆下一轮。
	/// </summary>
	public async Task _run_endless()
	{
		var round = 0;
		while (true)
		{
			await _wait_batch_cleared();
			if (is_battle_over() || flow_is_lost())
			{
				return;
			}
			round += 1;
			if (level != null)
			{
				level.on_pot_round_cleared(round);
			}
			var award = _is_endless_award(round) && _last_open_cell.X >= 0;
			var award_at = new Vector2();
			if (award && manager.get_map() != null)
			{
				var map = manager.get_map();
				// 原版 `GridToPixelX/Y(theGridX, theGridY) + 40`
				award_at = map.get_plant_anchor(_last_open_cell.X, _last_open_cell.Y)
					+ new Vector2(40.0f, 40.0f);
			}
			clear_field();
			if (award)
			{
				// 原版 `PuzzlePhaseComplete()` 在奖励轮掉一只奖杯币，捡到后才进下一轮
				var coin = _screen != null ? spawn_award_coin(award_at) : null;
				if (coin != null)
				{
					await wait_until(Callable.From(() => !IsInstanceValid(coin)), 17.0f);
				}
			}
			var config = level != null ? level.get_pot_stage(round) : new GodotDictionary();
			if (config.Count == 0)
			{
				Log.Error($"砸罐子无尽：第 {round + 1} 轮没有罐子配置，流程停住");
				return;
			}
			set_batches(new GodotArray { config });
			hint($"挑战更多花瓶！{round + 1}");
			await wait(ENDLESS_GAP_SECONDS);
			if (is_battle_over() || flow_is_lost())
			{
				return;
			}
			spawn_batch(0);
		}
	}

	/// <summary>
	/// 等这一批清完；失败 / 退出时也立刻返回，别把流程挂死
	/// </summary>
	public async Task _wait_batch_cleared()
	{
		await wait_frames_until(Callable.From(() => is_batch_cleared()));
	}

	#endregion

	#region 罐子里的东西（种子包 / 阳光）

	/// <summary>
	/// 摆第 [param index] 批罐子（流程 `spawn_pots()` 调；第一批在戴夫开场前就摆）
	///
	/// [param batches] 非空时先换一份配置（无尽关每轮按 `BattleLevel.get_pot_stage()` 递新盘）。
	/// </summary>
	public void spawn_batch_with(int index, GodotArray batches = null)
	{
		if (batches != null && batches.Count > 0)
		{
			set_batches(batches);
		}
		spawn_batch(index);
	}

	/// <summary>
	/// 罐子里开出一株植物：在罐口上方崩一张**可用种子包**（原版 `COIN_USABLE_SEED_PACKET`）
	/// </summary>
	public void _on_seed_packet_dropped(StringName plant_id, Vector2 board_position)
	{
		if (manager == null || is_battle_over())
		{
			return;
		}
		var card = CardRegistry.find(ModLoader.Instance.registries, plant_id);
		if (card == null)
		{
			Log.Error($"砸罐子：植物 {plant_id.ToString()} 没有登记卡片，种子包没有崩出来");
			return;
		}
		var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
		if (packet == null)
		{
			Log.Error("砸罐子：卡面场景取不到，种子包没有崩出来");
			return;
		}
		packet.Name = $"PotSeedPacket_{plant_id.ToString()}";
		packet.Position = board_position + PACKET_START_OFFSET;
		// 挂 UI 侧（原版 `RENDER_LAYER_FOG, 0, 2`）：罐子在外面，卡却要压过植物 / 僵尸
		if (!add_lawn_packet(packet))
		{
			Log.Error("砸罐子：种子包挂不上 UI 层，本张丢弃");
			packet.QueueFree();
			return;
		}
		if (!packet.setup(0, card))
		{
			packet.QueueFree();
			return;
		}
		// 传送带卡面口径：不画价格（这是免费卡），也没有「刚能点」的白闪
		packet.set_conveyor_mode();
		packet.clicked += (int index) => _on_packet_clicked(index, packet);
		_packets.Add(packet);
		_packet_ages[packet] = 0.0f;
		// 原版钱币 `COIN_MOTION_FROM_PLANT`：从罐口抛起再落到格子上沿附近
		var tween = CreateTween();
		tween.TweenProperty(packet, "position", board_position + PACKET_PEAK_OFFSET, 0.18f)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
		tween.TweenProperty(packet, "position", board_position + PACKET_REST_OFFSET, 0.36f)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
		_packet_tweens[packet] = tween;
	}

	/// <summary>
	/// 阳光罐砸开：按原版 `AddCoin(aXPos + 15*i, aYPos, COIN_SUN, COIN_MOTION_FROM_PLANT)` 冒阳光
	/// </summary>
	public void _on_sun_pot_dropped(Vector2 top_left, int count)
	{
		var spawner = _sun_spawner();
		if (spawner == null || is_battle_over())
		{
			return;
		}
		for (var i = 0; i < count; i++)
		{
			spawner.spawn_from_plant(
				top_left + new Vector2(15.0f * i, 0.0f) + Sun.CENTER_OFFSET, Sun.DEFAULT_VALUE);
		}
	}

	/// <summary>
	/// 点草坪上的可用种子包：端到手上（原版 `Coin::Collect()` 只切光标、不删硬币）
	///
	/// 点起来这一拍：光标变成「端着这株植物」（`CURSOR_TYPE_PLANT_FROM_USABLE_COIN`），
	/// 种子包留在原地按 `mIsBeingCollected` 压到 grayness 128、不可再点；
	/// 种下成功才把它收掉（`aCoin->Die()`），放下（ESC）则退回场上（`DroppedUsableSeed()`）。
	/// </summary>
	public void _on_packet_clicked(int _index, SeedPacketWidget packet)
	{
		var hand = _hand();
		if (!_operation_allowed() || is_battle_over())
		{
			return;
		}
		if (packet == null || !IsInstanceValid(packet) || hand == null)
		{
			return;
		}
		if (_held_packets.ContainsKey(packet))
		{
			return;
		}
		var card = packet.card;
		if (card == null || hand.has_item())
		{
			return;
		}
		// 走「免费种子包」的通用入口（拉霸 / 种子雨同一份）：`on_planted` = 种下才删这张卡
		// （原版 `Board::MouseDown` 先 `AddPlant()` 再 `aCoin->Die()`）；
		// `pot_packet` 标记让换批清场时把手里的那张也收回；
		// `cell_filter` = 本关多一条「罐子挡种植」，与绿色角框提示同一个 `_can_plant_hint()`
		var marker = new GodotDictionary { { "pot_packet", true } };
		Callable cell_filter = Callable.From((Vector2I cell) => _can_plant_hint(cell));
		if (!FreePlantHand.take(host, manager, card, FreePlantHand.DEFAULT_CURSOR_OFFSET,
			Callable.From(() => _consume_packet(packet)), marker, cell_filter))
		{
			return;
		}
		_held_packets[packet] = hand.get_item();
		if (_packet_tweens.TryGetValue(packet, out var tween) && tween != null && tween.IsValid())
		{
			tween.Kill();
		}
		packet.Modulate = SeedPacketWidget.DISABLED_TINT;
		packet.set_clickable(false);
		// 端着的时候同样要画「将要种在这一格」的虚影（原版 `CursorPreview`）
		_show_ghost(card);
	}

	/// <summary>
	/// 落格虚影：与卡槽卡同一份 `PlantPlacementPreview`，判定用 `_can_plant_hint()`
	/// （和绿色角框提示同一个口径：空格、没罐子、行已铺草皮）
	/// </summary>
	private void _show_ghost(CardDef card)
	{
		if (host == null || !IsInstanceValid(host) || !host.HasMethod("show_free_plant_preview"))
		{
			return;
		}
		host.Call("show_free_plant_preview", card,
			Callable.From((int lane, int col) => _can_plant_hint(new Vector2I(col, lane)) ? "" : "blocked"));
	}

	/// <summary>
	/// 收掉落格虚影（种下 / 放下 / 清场）
	/// </summary>
	private void _clear_ghost()
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("clear_plant_preview"))
		{
			host.Call("clear_plant_preview");
		}
	}

	/// <summary>
	/// 种下成功：这张种子包用掉了（原版 `aCoin->Die()`）
	/// </summary>
	public void _consume_packet(SeedPacketWidget packet)
	{
		if (packet == null)
		{
			return;
		}
		_packets.Remove(packet);
		_packet_ages.Remove(packet);
		_packet_tweens.Remove(packet);
		_held_packets.Remove(packet);
		_clear_ghost();
		if (IsInstanceValid(packet))
		{
			packet.QueueFree();
		}
	}

	/// <summary>
	/// 手持物被放下（ESC / 换手 / 换批收回）：端着的那张退回场上（原版 `DroppedUsableSeed()`）
	/// </summary>
	private void _on_hand_item_cleared(HeldItem previous)
	{
		if (previous == null || _held_packets.Count == 0)
		{
			return;
		}
		var released = new List<SeedPacketWidget>();
		foreach (var pair in _held_packets)
		{
			if (pair.Value == previous)
			{
				released.Add(pair.Key);
			}
		}
		foreach (var packet in released)
		{
			_held_packets.Remove(packet);
			if (!IsInstanceValid(packet))
			{
				_packets.Remove(packet);
				_packet_ages.Remove(packet);
				_packet_tweens.Remove(packet);
				continue;
			}
			// 原色先还回去，剩下的闪烁 / 淡出交给 `_update_packet_lifetimes()`
			packet.Modulate = Colors.White;
			packet.set_clickable(true);
		}
		_clear_ghost();
	}

	/// <summary>
	/// 操作提示：手里这张可用种子包能种在哪（空格、没罐子、行已铺草皮）
	/// </summary>
	public bool _can_plant_hint(Vector2I cell)
	{
		if (manager == null || !_operation_allowed() || cell.X < 0)
		{
			return false;
		}
		if (pot_at_cell(cell.Y, cell.X) != null)
		{
			return false;
		}
		var map = manager.get_map();
		if (map == null || !map.can_use_row(cell.Y))
		{
			return false;
		}
		return manager.get_plant_at(cell.Y, cell.X) == null;
	}

	/// <summary>
	/// 换批 / 退出时清掉草坪上还没捡的种子包，手里拿的那张也一起收回
	/// </summary>
	public void clear_packets()
	{
		foreach (var packet in _packets)
		{
			if (packet != null && IsInstanceValid(packet))
			{
				packet.QueueFree();
			}
		}
		_packets.Clear();
		_packet_ages.Clear();
		_held_packets.Clear();
		_packet_tweens.Clear();
		_clear_ghost();
		var hand = _hand();
		if (hand != null && hand.has_item())
		{
			var item = hand.get_item();
			if (item != null && item.payload.VariantType == Variant.Type.Dictionary
				&& item.payload.AsGodotDictionary().ContainsKey("pot_packet")
				&& item.payload.AsGodotDictionary()["pot_packet"].AsBool())
			{
				hand.clear();
			}
		}
	}

	#endregion

	#region 宿主引用

	public HandSystem _hand()
	{
		return host != null && host.HasMethod("get_hand_system")
			? host.Call("get_hand_system").As<HandSystem>()
			: null;
	}

	public SkySunSpawner _sun_spawner()
	{
		return host != null && host.HasMethod("get_sun_spawner")
			? host.Call("get_sun_spawner").As<SkySunSpawner>()
			: null;
	}

	public bool _operation_allowed()
	{
		return host != null && host.HasMethod("is_operation_allowed") && (bool)host.Call("is_operation_allowed");
	}

	#endregion

	/// <summary>
	/// 原地洗牌（源版 `Array.shuffle()` 的等价物；随机源走引擎全局 `GD`）
	/// </summary>
	private static void _shuffle(Godot.Collections.Array<Vector2I> list)
	{
		for (var i = list.Count - 1; i > 0; i--)
		{
			var j = GD.RandRange(0, i);
			(list[i], list[j]) = (list[j], list[i]);
		}
	}

	private static void _shuffle(Godot.Collections.Array<GodotDictionary> list)
	{
		for (var i = list.Count - 1; i > 0; i--)
		{
			var j = GD.RandRange(0, i);
			(list[i], list[j]) = (list[j], list[i]);
		}
	}

	private static void _shuffle(Godot.Collections.Array<ScaryPot> list)
	{
		for (var i = list.Count - 1; i > 0; i--)
		{
			var j = GD.RandRange(0, i);
			(list[i], list[j]) = (list[j], list[i]);
		}
	}
}
