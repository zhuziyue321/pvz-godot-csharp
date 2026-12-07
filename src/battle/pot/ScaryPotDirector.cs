using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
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

	public static readonly Vector2 PACKET_START_OFFSET = new Vector2(-25.0f, -215.0f);

	public static readonly Vector2 PACKET_REST_OFFSET = new Vector2(-25.0f, -178.0f);

	public const int PACKET_Z_INDEX = 3000;

	/// <summary>
	/// 无尽一轮清完到下一轮罐子落下之间停多久（留 1 秒让「挑战更多花瓶」看得清）
	/// </summary>
	public const float ENDLESS_GAP_SECONDS = 1.0f;

	/// <summary>
	/// 手持种子包的跟手偏移（原版 `(-35, -60)`）
	/// </summary>
	public static readonly Vector2 HAND_PREVIEW_OFFSET = new Vector2(-35.0f, -60.0f);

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
		// 小丑僵尸炸开要带着 3×3 的罐子一起开（原版 `Challenge::ScaryPotterJackExplode()`）；
		// 事件是全局总线，出场时记得退订（`_exit_tree`）
		if (ModLoader.Instance.events != null)
		{
			ModLoader.Instance.events.subscribe(CoreEvents.BATTLE_JACKBOX_EXPLODED, _on_jackbox_exploded, 0, this);
		}
		// 罐子里的东西由导演自己放（种子包 / 阳光），宿主只提供手 / 阳光层
		seed_packet_dropped += _on_seed_packet_dropped;
		sun_pot_dropped += _on_sun_pot_dropped;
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
		for (var index = _pots.Count - 1; index >= 0; index--)
		{
			var pot = _pots[index];
			if (pot == null || !IsInstanceValid(pot) || pot.is_open)
			{
				continue;
			}
			if (pot.get_board_rect().HasPoint(board_position))
			{
				return pot;
			}
		}
		return null;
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
	/// 砸某一格上的罐子（铲子走这条）
	/// </summary>
	public bool break_at_cell(int lane, int col)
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
		if (manager != null)
		{
			manager.clear_pot_field();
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
	/// 这里不走锤子（`break_pot()` 有「同一时刻只允许一把锤子」），直接 `open()`。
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
		var cell = map.get_cell_at(payload.ContainsKey("position") ? payload["position"].AsVector2() : Vector2.Zero);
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
				pot.open();
			}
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
		if (manager.get_living_zombie_count() > 0)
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
	public async void run_battle(GodotArray _batches = null, GodotArray dialogs = null, bool endless = false)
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
					await dave(dialogs[dialog_index].AsGodotArray());
					if (is_battle_over())
					{
						return;
					}
				}
				spawn_batch(index);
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
			clear_field();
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
		var battlefield = manager.get_battlefield();
		var card = CardRegistry.find(ModLoader.Instance.registries, plant_id);
		if (battlefield == null)
		{
			return;
		}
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
		packet.ZIndex = PACKET_Z_INDEX;
		packet.Position = board_position + PACKET_START_OFFSET;
		battlefield.AddChild(packet);
		if (!packet.setup(0, card))
		{
			packet.QueueFree();
			return;
		}
		// 传送带卡面口径：不画价格（这是免费卡），也没有「刚能点」的白闪
		packet.set_conveyor_mode();
		packet.clicked += (int index) => _on_packet_clicked(index, packet);
		_packets.Add(packet);
		// 从罐口弹上来一点：原版钱币先往上抛 30~50 px 再停住
		var tween = CreateTween();
		tween.TweenProperty(packet, "position", board_position + PACKET_REST_OFFSET, 0.32f)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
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
	/// 点草坪上的可用种子包：拿在手上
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
		var card = packet.card;
		if (card == null || hand.has_item())
		{
			return;
		}
		var item = new HeldItem();
		item.setup(card.id, card.display_name, Callable.From((HeldItem held, Vector2 at) => _on_hand_place(held, at)));
		// 字典标记「这是罐子里崩出来的」：换批清场时要把它收回
		item.payload = new GodotDictionary
		{
			{ "plant_id", card.plant_id },
			{ "pot_packet", true },
		};
		item.preview_node = _make_preview(card);
		item.cursor_offset = HAND_PREVIEW_OFFSET;
		item.hint_filter = Callable.From((Vector2I cell) => _can_plant_hint(cell));
		if (!hand.take(item))
		{
			if (item.preview_node != null && IsInstanceValid(item.preview_node))
			{
				item.preview_node.Free();
			}
			return;
		}
		if (item.preview_node is PlantAnimator animator)
		{
			animator.play_static(card.thumbnail_animation);
		}
		_packets.Remove(packet);
		packet.QueueFree();
	}

	/// <summary>
	/// 手持「可用种子包」点草坪：空格就能种，不扣阳光、不进冷却
	/// </summary>
	public bool _on_hand_place(HeldItem item, Vector2 at)
	{
		if (manager == null || item == null || !_operation_allowed())
		{
			return false;
		}
		if (item.payload.VariantType != Variant.Type.Dictionary)
		{
			return false;
		}
		var payload = item.payload.AsGodotDictionary();
		var plant_id = payload.ContainsKey("plant_id") ? new StringName(payload["plant_id"].AsString()) : new StringName("");
		var map = manager.get_map();
		if (map == null)
		{
			return false;
		}
		var cell = map.get_cell_at(at);
		if (cell.X < 0 || pot_at_cell(cell.Y, cell.X) != null)
		{
			return false;
		}
		var plant = manager.spawn_plant_at(plant_id, cell.Y, cell.X);
		if (plant == null)
		{
			return false;
		}
		PlantingEffect.spawn(manager.get_battlefield(), plant.Position, plant_id,
			map.is_pool_cell(cell.X, cell.Y), map.needs_flower_pot());
		return true;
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

	public Node2D _make_preview(CardDef card)
	{
		return host != null && host.HasMethod("make_plant_preview")
			? host.Call("make_plant_preview", card).As<Node2D>()
			: null;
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
