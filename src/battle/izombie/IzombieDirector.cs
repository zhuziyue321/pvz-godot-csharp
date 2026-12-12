using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 我是僵尸（I, Zombie）解谜关：植物纸板盘 / 5 颗脑子 / 放僵尸吃脑 / 一轮吃完判胜 / 无尽换轮。
///
/// 这一整套（含原版 `Challenge::IZombieInitLevel()` / `CanPlantAt()` / `IZombiePlantDropRemainingSun()`）
/// 只有益智关会走到，所以按项目规范整体搬成一个模式节点：`battle_screen` 只留
/// `run_izombie_battle()` 一行转发，`battle_manager` 不再认识「我是僵尸」的摆放规则，
/// `plant` 也不再带纸板剪影字段。
///
/// 植物盘条目（`BattleLevel.izombie_layout` / `get_izombie_layout()`）：
///   · 定点：`{"plant": &amp;"pvz:sunflower", "col": 3, "row": 2}`；
///   · 随机：`{"plant": &amp;"pvz:peashooter", "count": 6, "row": 3}`（`row` 省略 = 任意行）；
///   · `"right_only": true`：坚果 / 火炬树桩之类只落最右 3 列（原版 `IZombiePlacePlants()`）。
///
/// 原版每关植物总数刚好铺满 `植物列 × 5` 格；这里多退少补：少了用豌豆补，多了丢弃并告警。
///
/// 移植自 `src/battle/izombie/izombie_director.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class IzombieDirector : BattleMode
{
	public static readonly StringName DEFAULT_FILLER = "pvz:peashooter";

	/// <summary>
	/// 坚果 / 火炬树桩的活动范围（原版 `IZombiePlacePlants()` 的 `aColumns - 3` 起）
	/// </summary>
	public const int RIGHT_ONLY_COLUMNS = 3;

	/// <summary>
	/// 种植红线贴图：与保龄球 / 对战同一张 `IMAGE_WALLNUT_BOWLINGSTRIPE`
	/// </summary>
	public const string LINE_TEXTURE = "res://pak/images/Wallnut_bowlingstripe.png";

	/// <summary>
	/// 红线的竖直位置（原版 `Challenge::Draw()` 的 I 僵尸分支写死 73）
	/// </summary>
	public const float LINE_Y = 73.0f;

	/// <summary>
	/// 红线左沿比「植物列边界」再往左 8px（原版 4 列 352 / 5 列 432 / 6 列 512，
	/// 正好是 `GridToPixelX(columns) - 8`）
	/// </summary>
	public const float LINE_X_INSET = 8.0f;

	/// <summary>
	/// 向日葵每掉 40 血掉一颗阳光（原版 `IZombiePlantDropRemainingSun()`）
	/// </summary>
	public const int SUN_PER_HEALTH = 40;

	/// <summary>
	/// 死局判定：没僵尸 + 买不起最便宜的卡，持续这么久就按「僵尸进屋」判负
	/// </summary>
	public const float STUCK_SECONDS = 4.0f;

	/// <summary>
	/// 无尽换轮的停顿（原版 `mNextSurvivalStageCounter = 500` 的一半，留 1 秒看得清）
	/// </summary>
	public const float ROUND_GAP_SECONDS = 1.0f;

	private RandomNumberGenerator _rng = new RandomNumberGenerator();

	/// <summary>
	/// 纸板植物：实例 id → true（伤害 / 死亡回调只认这些）
	/// </summary>
	private GodotDictionary _paper = new GodotDictionary {  };

	/// <summary>
	/// 种植红线（挂草坪层最底下，随地图一起平移；换轮清场不清它）
	/// </summary>
	private TextureRect _red_line = null;

	/// <summary>
	/// 场上还立着的脑子
	/// </summary>
	private Godot.Collections.Array<IzombieBrain> _brains = new Godot.Collections.Array<IzombieBrain> {  };

	/// <summary>
	/// 已吃掉的脑子数（原版 `mChallengeScore`；进度条与「N/5」都读它）
	/// </summary>
	private int _brains_eaten = 0;

	public bool setup(BattleManager battle_manager, Node host_node, BattleLevel level_def)
	{
		if (level_def == null)
		{
			Log.Error("我是僵尸导演：关卡为空，导演不可用");
			return false;
		}
		if (!setup_mode(battle_manager, level_def, host_node))
		{
			return false;
		}
		_rng.Randomize();
		// 僵尸走出左沿 = 从场上消失，不判负（原版 `CheckForBoardEdge()` 的 IZombie 分支）
		manager.zombie_board_edge_hook = _on_board_edge;
		if (ModLoader.Instance.events != null)
		{
			ModLoader.Instance.events.subscribe(CoreEvents.ENTITY_DAMAGED, _on_plant_damaged, 0, this);
		}
		return true;
	}

	public override void _ExitTree()
	{
		if (manager != null && IsInstanceValid(manager))
		{
			manager.zombie_board_edge_hook = null;
		}
		if (ModLoader.Instance.events != null)
		{
			ModLoader.Instance.events.unsubscribe_owner(this);
		}
	}

	#region 整关流程

	/// <summary>
	/// 摆盘 → 放 5 颗脑子 → 玩家放僵尸吃脑 → 普通关吃完判胜 / 无尽关换轮
	///
	/// 原版解谜没有波次、没有小推车：僵尸走进房子不判负，只从场上消失（见
	/// `BattleManager._on_zombie_reached_house()`），输只有一种可能——阳光花光且一只僵尸都放不出。
	/// </summary>
	public async Task run_battle(bool endless = false)
	{
		start_flow_if_idle();
		_build_red_line();
		var stage = 0;
		while (true)
		{
			if (is_battle_over())
			{
				return;
			}
			if (!start_round(stage))
			{
				return;
			}
			if (endless && stage > 0)
			{
				hint($"第 {stage + 1} 轮");
			}
			else
			{
				hint("我是僵尸：吃掉所有脑子！");
			}
			await _wait_round();
			if (is_battle_over() || flow_is_lost())
			{
				return;
			}
			if (!endless)
			{
				finish_flow();
				return;
			}
			stage += 1;
			if (level != null)
			{
				level.on_izombie_round_cleared(stage);
			}
			hint($"第 {stage} 轮完成！");
			await wait(ROUND_GAP_SECONDS);
		}
	}

	/// <summary>
	/// 等这一轮 5 颗脑子吃完；输 / 退出也立刻返回，别把流程挂死
	///
	/// 死局兜底：场上没有僵尸、阳光又买不起最便宜的一张卡，且持续 [constant STUCK_SECONDS]
	/// （留时间捡场上已经掉的太阳），按「僵尸进屋」判负。原版解谜也是这样收场。
	/// </summary>
	public async Task _wait_round()
	{
		var stuck_since = ulong.MaxValue;
		var tree = GetTree();
		while (true)
		{
			if (is_battle_over())
			{
				return;
			}
			if (is_round_cleared() || flow_is_lost())
			{
				return;
			}
			if (flow_is_running() && _is_stuck())
			{
				if (stuck_since == ulong.MaxValue)
				{
					stuck_since = Time.GetTicksMsec();
				}
				else if (Time.GetTicksMsec() - stuck_since >= (ulong)(STUCK_SECONDS * 1000.0f))
				{
					hint("没有阳光了……");
					get_flow().notify_house_reached();
					return;
				}
			}
			else
			{
				stuck_since = ulong.MaxValue;
			}
			if (tree == null)
			{
				return;
			}
			await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
		}
	}

	/// <summary>
	/// 死局：没有活僵尸，阳光又买不起卡槽里最便宜的一张
	/// </summary>
	public bool _is_stuck()
	{
		if (manager == null)
		{
			return false;
		}
		var seed_bank = manager.seed_bank;
		if (seed_bank == null)
		{
			return false;
		}
		if (manager.get_zombies().Count != 0)
		{
			return false;
		}
		var cheapest = 1 << 30;
		for (var index = 0; index < seed_bank.get_count(); index++)
		{
			var card = seed_bank.get_card(index);
			if (card != null)
			{
				cheapest = Mathf.Min(cheapest, card.sun_cost);
			}
		}
		if (cheapest == 1 << 30)
		{
			return true;
		}
		return seed_bank.sun < cheapest;
	}

	#endregion

	#region 轮次

	/// <summary>
	/// 开一轮：清场 → 摆植物盘 → 五行各放一颗脑子
	/// </summary>
	public bool start_round(int stage = 0)
	{
		if (manager == null || level == null)
		{
			return false;
		}
		clear_field();
		// 原版 `IZombieInitLevel()` 每轮 `mChallengeScore = 0`：进度条和「N/5」跟着回零
		reset_brains_eaten();
		_place_layout(level.get_izombie_layout(stage));
		for (var lane = 0; lane < manager.get_row_count(); lane++)
		{
			spawn_brain(lane);
		}
		var plants = manager.get_plants().Count;
		var brains = get_brain_count();
		Log.Info($"我是僵尸：第 {stage + 1} 轮开局（植物 {plants} 株 / 脑子 {brains} 颗）");
		return brains > 0;
	}

	/// <summary>
	/// 画种植红线（植物区 / 放僵尸区的分界）
	///
	/// 原版画在 `Challenge::Draw()` 里：4 列 352 / 5 列 432 / 6 列 512、y = 73，
	/// 贴图是 `IMAGE_WALLNUT_BOWLINGSTRIPE`。摆法和保龄球 / 对战同一条：挂在草坪层、
	/// `ZIndex = -1`、移到第 0 个孩子，随地图一起平移，也不会盖住植物。
	/// </summary>
	public void _build_red_line()
	{
		if (_red_line != null && IsInstanceValid(_red_line))
		{
			return;
		}
		var map = manager != null ? manager.get_map() : null;
		var lawn = map != null ? map.get_lawn() : null;
		if (lawn == null)
		{
			Log.Warn("我是僵尸：拿不到草坪层，种植红线不画");
			return;
		}
		var texture = AssetRegistry.get_texture(LINE_TEXTURE);
		if (texture == null)
		{
			Log.Error($"我是僵尸：种植红线贴图缺失（{LINE_TEXTURE}）");
			return;
		}
		var columns = manager.get_izombie_plant_columns();
		_red_line = new TextureRect
		{
			Name = "IzombieRedLine",
			Texture = texture,
			Position = new Vector2(map.grid_to_pixel(columns, 0).X - LINE_X_INSET, LINE_Y),
			Size = texture.GetSize(),
			MouseFilter = Control.MouseFilterEnum.Ignore,
			ZIndex = -1,
		};
		lawn.AddChild(_red_line);
		lawn.MoveChild(_red_line, 0);
	}

	/// <summary>
	/// 这一轮是否吃完（脑子全没了）
	/// </summary>
	public bool is_round_cleared()
	{
		return manager == null || get_brain_count() <= 0;
	}

	/// <summary>
	/// 换轮清场（原版 `PuzzleNextStageClear()`）：不算击杀、不掉战利品
	/// </summary>
	public void clear_field()
	{
		// 换轮清场不算「被吃死」，纸板植物不掉阳光
		foreach (var plant in manager.get_plants())
		{
			if (plant != null && IsInstanceValid(plant))
			{
				plant.set_death_cause("izombie_clear");
				plant.die();
			}
		}
		foreach (var zombie in manager.get_zombies())
		{
			if (zombie != null && IsInstanceValid(zombie) && zombie.is_alive())
			{
				zombie.set_death_cause("izombie_clear");
				zombie.die(DeathMethods.VANISH);
			}
		}
		_paper.Clear();
		clear_brains();
		Log.Info("我是僵尸：换轮清场");
	}

	#endregion

	#region 脑子

	/// <summary>
	/// 摆一颗脑子到某一行（原版 `Challenge::IZombieInitLevel()` 的 `AddGridItem`）
	/// </summary>
	public IzombieBrain spawn_brain(int lane)
	{
		var map = manager != null ? manager.get_map() : null;
		if (map == null || lane < 0 || lane >= manager.get_row_count())
		{
			return null;
		}
		var brain = new IzombieBrain
		{
			Name = $"IzombieBrain_{lane}",
		};
		var anchor = map.get_plant_anchor(0, lane);
		brain.setup(lane, anchor + new Vector2(-40.0f, 40.0f));
		brain.eaten += _on_brain_eaten;
		manager.get_battlefield().AddChild(brain);
		_brains.Add(brain);
		return brain;
	}

	/// <summary>
	/// 某一行还活着的脑子（僵尸啃食 / 胜负判定用）
	/// </summary>
	public IzombieBrain get_brain_at(int lane)
	{
		foreach (var brain in _brains)
		{
			if (brain != null && IsInstanceValid(brain) && brain.is_alive() && brain.lane == lane)
			{
				return brain;
			}
		}
		return null;
	}

	/// <summary>
	/// 场上活着的脑子数 / 已经吃掉的脑子数（HUD 进度）
	/// </summary>
	public int get_brain_count()
	{
		var count = 0;
		foreach (var brain in _brains)
		{
			if (brain != null && IsInstanceValid(brain) && brain.is_alive())
			{
				count += 1;
			}
		}
		return count;
	}

	public int get_brains_eaten()
	{
		return _brains_eaten;
	}

	/// <summary>
	/// 把「已吃掉的脑子数」清零（换轮用；原版每轮把 `mChallengeScore` 归零）
	/// </summary>
	public void reset_brains_eaten()
	{
		_brains_eaten = 0;
	}

	private void _on_brain_eaten(int lane)
	{
		_brains_eaten += 1;
		Log.Info($"我是僵尸：第 {lane} 行的脑子被吃掉（{_brains_eaten}/{manager.get_row_count()}）");
	}

	/// <summary>
	/// 探针用：手动记一次「脑子被吃掉」（只动计数器，不碰场上的脑子节点）
	/// </summary>
	public void debug_eat_brain(int lane)
	{
		_on_brain_eaten(lane);
	}

	/// <summary>
	/// 清掉所有脑子（换轮 / 退出）
	/// </summary>
	public void clear_brains()
	{
		foreach (var brain in _brains)
		{
			if (brain != null && IsInstanceValid(brain))
			{
				brain.QueueFree();
			}
		}
		_brains.Clear();
	}

	/// <summary>
	/// 僵尸走到棋盘边缘：从场上消失，不判负（原版 `Zombie::CheckForBoardEdge()` 的 IZombie 分支
	/// 走 `DieNoLoot()`）
	/// </summary>
	private bool _on_board_edge(Zombie zombie)
	{
		if (zombie != null && IsInstanceValid(zombie) && zombie.is_alive())
		{
			zombie.set_death_cause("izombie_exit");
			zombie.die();
		}
		return true;
	}

	#endregion

	#region 放僵尸

	/// <summary>
	/// 这一点能不能放这张僵尸卡（空串 = 能）
	///
	/// 原版 `Challenge::CanPlantAt()` 的我是僵尸分支：
	///   · 蹦极只能投到植物区（`col &lt; aColumns`），用来偷植物；
	///   · 其余僵尸只能放在红线右侧（`col &gt;= aColumns`），可以叠在别的僵尸身上。
	/// </summary>
	public string reject_reason(int card_index, int lane, int col)
	{
		if (manager == null)
		{
			return "战斗已经结束";
		}
		var seed_bank = manager.seed_bank;
		if (seed_bank == null)
		{
			return "卡槽不可用";
		}
		var reason = seed_bank.get_reject_reason(card_index);
		if (reason.Length != 0)
		{
			return reason;
		}
		if (lane < 0 || lane >= manager.get_row_count())
		{
			return "这里不能放（行号越界）";
		}
		var map = manager.get_map();
		if (map != null && !map.can_use_row(lane))
		{
			return "这一行还没铺草皮";
		}
		if (col < 0 || col >= BattleManager.PLANT_COLUMNS)
		{
			return "这里不能放（列号越界）";
		}
		var card = seed_bank.get_card(card_index);
		if (card == null || !card.is_zombie())
		{
			return "这张卡不是僵尸";
		}
		var def = ZombieRegistry.find(ModLoader.Instance.registries, card.zombie_id);
		if (def == null)
		{
			return "这张卡没有对应的僵尸";
		}
		var limit = manager.get_izombie_plant_columns();
		if (def.is_bungee())
		{
			if (col >= limit)
			{
				return "蹦极僵尸只能投到植物那边";
			}
		}
		else if (col < limit)
		{
			return "僵尸只能放在红线右边";
		}
		return "";
	}

	/// <summary>
	/// 放一只僵尸（成功返回实体，已扣阳光 / 进冷却）
	/// </summary>
	public Zombie place_card(int card_index, int lane, int col)
	{
		var reason = reject_reason(card_index, lane, col);
		if (reason.Length != 0)
		{
			Log.Warn($"我是僵尸：放僵尸被拒（{lane}, {col}）：{reason}");
			return null;
		}
		var seed_bank = manager.seed_bank;
		var map = manager.get_map();
		if (seed_bank == null || map == null)
		{
			return null;
		}
		var card = seed_bank.get_card(card_index);
		if (card == null)
		{
			return null;
		}
		var def = ZombieRegistry.find(ModLoader.Instance.registries, card.zombie_id);
		if (def == null)
		{
			return null;
		}
		var anchor = map.get_plant_anchor(col, lane);
		// 原版 `mPosX = GridToPixelX(theGridX) - 30`（蹦极不挪，直接落在目标列）
		var x = !def.is_bungee() ? anchor.X - 30.0f : anchor.X;
		var zombie = manager.spawn_summoned_zombie(card.zombie_id, lane, new Vector2(x, 0.0f), 0);
		if (zombie == null)
		{
			return null;
		}
		if (def.is_bungee())
		{
			zombie.set_izombie_bungee_target(new Vector2I(col, lane));
		}
		if (!seed_bank.try_use_or_undo(card_index, zombie))
		{
			return null;
		}
		_apply_zombie_rules(zombie);
		CoreEvents.emit_card_used(card_index, card.id, card.sun_cost);
		manager.EmitSignal(BattleManager.SignalName.izombie_zombie_placed, zombie);
		return zombie;
	}

	/// <summary>
	/// 我是僵尸的僵尸口径（原版 `ZombieInitialize()` 的几个分叉 + 接脑子）
	/// </summary>
	public void _apply_zombie_rules(Zombie zombie)
	{
		zombie.brain_target = get_brain_at(zombie.lane);
		zombie.plant_sun_drop_service = Callable.From((Plant plant, int count) => drop_plant_sun(plant, count));
		// 只有 I, Zombie 关的小鬼是 70 血（普通关 270）
		if (zombie.definition != null && zombie.definition.id == "pvz:imp")
		{
			zombie.override_body_health(70);
			// 原版 `PickRandomSpeed()`：`IsIZombieLevel()` 时小鬼固定 0.9
			if (zombie.walk != null)
			{
				zombie.walk.set_speed(0.9f);
			}
		}
		if (zombie.definition != null && zombie.definition.is_digger())
		{
			// 原版 `PHASE_DIGGER_TUNNELING` 在 IZ 是 0.23，破土后走路也是 0.23（普通关 0.12）
			if (zombie.digger != null)
			{
				zombie.digger.set_izombie_mode(true);
			}
			if (zombie.walk != null)
			{
				zombie.walk.set_speed(0.23f);
			}
		}
		if (zombie.definition != null && zombie.definition.is_pogo())
		{
			// 原版初始化：`if (IsIZombieLevel()) mPhaseCounter = 0;`（落地即蹦，不用先等半圈）
			if (zombie.pogo != null)
			{
				zombie.pogo.reset_bounce_phase();
			}
		}
		if (zombie.definition != null && zombie.definition.is_balloon())
		{
			zombie.configure_izombie_balloon(50.0f);
		}
	}

	#endregion

	#region 植物盘

	public void _place_layout(Godot.Collections.Array<GodotDictionary> layout)
	{
		var columns = manager.get_izombie_plant_columns();
		var rows = manager.get_row_count();
		var occupied = new GodotDictionary();
		// 先落定点，保证关卡作者写死的关键格一定在
		foreach (var entry in layout)
		{
			if (!entry.ContainsKey("col") || !entry.ContainsKey("row"))
			{
				continue;
			}
			var plant_id = new StringName(entry.ContainsKey("plant") ? entry["plant"].AsString() : "");
			var col = entry.ContainsKey("col") ? entry["col"].AsInt32() : -1;
			var row = entry.ContainsKey("row") ? entry["row"].AsInt32() : -1;
			if (!_is_valid_cell(plant_id, col, row, columns, rows))
			{
				continue;
			}
			_spawn_paper_plant(plant_id, row, col);
			occupied[new Vector2I(col, row)] = true;
		}
		// 再落随机条目；`count` 个空格，尽量铺满
		foreach (var entry in layout)
		{
			if (entry.ContainsKey("col") && entry.ContainsKey("row"))
			{
				continue;
			}
			var plant_id = new StringName(entry.ContainsKey("plant") ? entry["plant"].AsString() : "");
			var count = entry.ContainsKey("count") ? entry["count"].AsInt32() : 1;
			var row = entry.ContainsKey("row") ? entry["row"].AsInt32() : -1;
			var right_only = entry.ContainsKey("right_only") && entry["right_only"].AsBool();
			for (var index = 0; index < count; index++)
			{
				var cell = _pick_free_cell(occupied, columns, rows, row, right_only);
				if (cell.X < 0)
				{
					Log.Warn($"我是僵尸：植物盘放不下 {plant_id.ToString()}（第 {index + 1} 株），条目被丢弃");
					break;
				}
				_spawn_paper_plant(plant_id, cell.Y, cell.X);
				occupied[cell] = true;
			}
		}
		// 多退少补：原版每关刚好铺满植物列 × 5 格
		var total = columns * rows;
		if (occupied.Count < total)
		{
			Log.Warn($"我是僵尸：植物盘只有 {occupied.Count}/{total} 格，空位用 {DEFAULT_FILLER.ToString()} 补齐");
			for (var row = 0; row < rows; row++)
			{
				for (var col = 0; col < columns; col++)
				{
					var cell = new Vector2I(col, row);
					if (occupied.ContainsKey(cell))
					{
						continue;
					}
					_spawn_paper_plant(DEFAULT_FILLER, row, col);
					occupied[cell] = true;
				}
			}
		}
	}

	public bool _is_valid_cell(StringName plant_id, int col, int row, int columns, int rows)
	{
		if (string.IsNullOrEmpty(plant_id.ToString()) || col < 0 || col >= columns || row < 0 || row >= rows)
		{
			return false;
		}
		return manager.get_plant_at(row, col) == null;
	}

	public Vector2I _pick_free_cell(GodotDictionary occupied, int columns, int rows,
		int row, bool right_only)
	{
		var candidates = new Godot.Collections.Array<Vector2I>();
		var start_col = right_only ? Mathf.Max(columns - RIGHT_ONLY_COLUMNS, 0) : 0;
		var row_start = row >= 0 ? row : 0;
		var row_end = row >= 0 ? row + 1 : rows;
		for (var lane = row_start; lane < Mathf.Min(row_end, rows); lane++)
		{
			for (var col = start_col; col < columns; col++)
			{
				var cell = new Vector2I(col, lane);
				if (occupied.ContainsKey(cell))
				{
					continue;
				}
				if (manager.get_plant_at(lane, col) != null)
				{
					continue;
				}
				candidates.Add(cell);
			}
		}
		if (candidates.Count == 0)
		{
			return new Vector2I(-1, -1);
		}
		return candidates[_rng.RandiRange(0, candidates.Count - 1)];
	}

	/// <summary>
	/// 摆一株「纸板植物」：原版 `IZombieDrawPlant()` 的四遍棕褐剪影（走 `ReanimAnimator`
	/// 的纸板 shader，不是 `Modulate` 染暗），不产阳光
	/// </summary>
	public Plant _spawn_paper_plant(StringName plant_id, int lane, int col)
	{
		var plant = manager.spawn_plant_at(plant_id, lane, col);
		if (plant == null)
		{
			return null;
		}
		if (plant.animator != null)
		{
			plant.animator.set_paper_filter(true);
		}
		plant.paper_plant = true;
		_paper[plant.GetInstanceId()] = true;
		plant.died += () => _on_paper_plant_died(plant);
		return plant;
	}

	#endregion

	#region 纸板植物掉阳光

	/// <summary>
	/// 向日葵每掉 40 血掉一颗阳光（原版 `Zombie::EatPlant()` 的 `IZombiePlantDropRemainingSun()`）
	/// </summary>
	public void _on_plant_damaged(GodotDictionary damage)
	{
		var plant = damage.ContainsKey(DamageKeys.ENTITY) ? damage[DamageKeys.ENTITY].As<Plant>() : null;
		if (plant == null || !_paper.ContainsKey(plant.GetInstanceId()))
		{
			return;
		}
		if (plant.id != "pvz:sunflower")
		{
			return;
		}
		var applied = damage.ContainsKey(DamageKeys.APPLIED) ? damage[DamageKeys.APPLIED].AsInt32() : 0;
		if (applied <= 0)
		{
			return;
		}
		var after = damage.ContainsKey(DamageKeys.HEALTH)
			? damage[DamageKeys.HEALTH].AsInt32()
			: plant.get_health();
		var before = after + applied;
		var drops = Mathf.Max(before / SUN_PER_HEALTH - Mathf.Max(after, 0) / SUN_PER_HEALTH, 0);
		if (drops > 0)
		{
			drop_plant_sun(plant, drops);
		}
	}

	/// <summary>
	/// 向日葵被吃死时掉剩余阳光（原版 `Die()` 里啃到死那一档 = 1 颗）
	/// </summary>
	public void _on_paper_plant_died(Plant plant)
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		_paper.Remove(plant.GetInstanceId());
		if (plant.id != "pvz:sunflower" || plant.death_cause == "izombie_clear")
		{
			return;
		}
		drop_plant_sun(plant, 1);
	}

	/// <summary>
	/// 由 `ZombieEatComponent` 调；位置 / 面值口径同植物产阳光（60x60 框左上角 → 根节点中心）
	/// </summary>
	public void drop_plant_sun(Plant plant, int count = 1)
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		for (var index = 0; index < Mathf.Max(count, 1); index++)
		{
			CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
			{
				{ "position", plant.Position + new Vector2(5.0f * index, 0.0f) + Sun.CENTER_OFFSET },
				{ "value", Sun.DEFAULT_VALUE },
				{ "scale", 1.0f },
				{ "plant", plant },
			});
		}
	}

	#endregion
}
