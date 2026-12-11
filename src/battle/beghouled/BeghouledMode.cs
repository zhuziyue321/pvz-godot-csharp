using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 僵尸迷阵（原版 `GAMEMODE_CHALLENGE_BEGHOULED`）与「僵尸迷阵 旋风」
/// （`GAMEMODE_CHALLENGE_BEGHOULED_TWIST`）共用的三消盘面。
///
/// 原版这一整块逻辑住在 `Challenge.cpp`（`BeghouledMouseDown` / `BeghouledDragUpdate` /
/// `BeghouledRotateMatch` / `BeghouledRemoveMatches` / `BeghouledMakePlantsFall` …），
/// 本作按「模式节点」落位：宿主只负责建节点、关卡脚本只排入场 / 开打 / 结算，
/// 盘面、输入、配对、掉落、弹坑、升级包全在这里。
///
/// 玩法（原版口径，见 `Challenge.cpp`）：
///   · 夜前院 5 行 × 8 列铺满植物（第 9 列留空给僵尸走进来）；
///   · 拖动一株到相邻格（位移 &gt;= 10px 就结算，不是点两下）；旋风版点 2x2 顺时针转一格；
///   · 三个及以上同类横 / 竖连线消失，每连一次记 1 分，满 75 分过关；
///   · 每连给阳光：n 连 = clamp(n-2 + 本步第几连, 1, 5) × 25（5 连额外 +2）；
///   · 僵尸吃掉一株留永久弹坑（不能种 / 不能落），200 阳光填；100 阳光重排；
///   · 三档升级（1000 双重射手 / 500 大喷菇 / 250 高坚果）买一次永久生效；
///   · 没有小推车，僵尸进屋直接判负；波次发完继续挂着，不会因为「打完最后一波」判胜。
///
/// 移植自 `src/battle/beghouled/beghouled_mode.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BeghouledMode : BattleMode
{
	/// <summary>
	/// 原版 `BEGHOULED_MAX_GRIDSIZEX` / `Y`（棋盘 8 列 × 5 行；第 9 列是僵尸入场通道）
	/// </summary>
	public const int BOARD_COLS = 8;

	public const int BOARD_ROWS = 5;

	/// <summary>
	/// 原版 `BEGHOULED_WINNING_SCORE`
	/// </summary>
	public const int WIN_SCORE = 75;

	/// <summary>
	/// 原版 100 阳光重排、200 阳光填弹坑
	/// </summary>
	public const int SHUFFLE_SUN = 100;

	public const int CRATER_SUN = 200;

	/// <summary>
	/// 原版拖动 10 像素就算一次交换（`BeghouledDragUpdate`）
	/// </summary>
	public const float SWAP_THRESHOLD = 10.0f;

	/// <summary>
	/// 原版 `BeghouledScore` 战后阳光先在格子上弹一下再给
	/// </summary>
	public const int SUN_VALUE = 25;

	/// <summary>
	/// 开局盘面的六种植物（原版 `BeghouledMakeStartBoard` 的 `aSeedList`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> START_PLANTS = new Godot.Collections.Array<StringName>
	{
		"pvz:peashooter",
		"pvz:wall_nut",
		"pvz:snow_pea",
		"pvz:puff_shroom",
		"pvz:starfruit",
		"pvz:magnet_shroom",
	};

	/// <summary>
	/// 三档升级：原版 `aUpgradeList`（from / to / 价格）
	/// </summary>
	public static readonly Godot.Collections.Array<GodotDictionary> UPGRADE_LIST = new Godot.Collections.Array<GodotDictionary>
	{
		new GodotDictionary
		{
			{ (Variant)"from", (Variant)"pvz:peashooter" },
			{ (Variant)"to", (Variant)"pvz:repeater" },
			{ (Variant)"sun", (Variant)1000 },
		},
		new GodotDictionary
		{
			{ (Variant)"from", (Variant)"pvz:puff_shroom" },
			{ (Variant)"to", (Variant)"pvz:fume_shroom" },
			{ (Variant)"sun", (Variant)500 },
		},
		new GodotDictionary
		{
			{ (Variant)"from", (Variant)"pvz:wall_nut" },
			{ (Variant)"to", (Variant)"pvz:tall_nut" },
			{ (Variant)"sun", (Variant)250 },
		},
	};

	/// <summary>
	/// 升级包在卡槽里的下标（0~2 升级，3 刷新，4 填坑）
	/// </summary>
	public const int PACKET_SHUFFLE = 3;

	public const int PACKET_CRATER = 4;

	public const string CRATER_TEXTURE = "res://pak/images/crater.png";

	public const string TWIST_OVERLAY_TEXTURE = "res://pak/images/Beghouled_Twist_overlay.png";

	/// <summary>
	/// 配对消除声：原版 `Challenge::BeghouledScore()` 播 `FOLEY_ART_CHALLENGE`，
	/// 该 foley 在 `TodFoley.cpp:25` 指向 `SOUND_DIAMOND`（`resources.xml` 的 `Sound id="DIAMOND"`）。
	/// `pak/sounds/diamond.au` 是 8bit/8kHz 的 AU，Godot 不认这个格式，按红线转成
	/// `assets/sounds/sfx/diamond.wav`，**别拿 chime.ogg 顶替**（chime 是 `FOLEY_CHIME`，捡币声）。
	/// </summary>
	public const string MATCH_SOUND = "res://assets/sounds/sfx/diamond.wav";

	public const string FLOOP_SOUND = "res://pak/sounds/floop.ogg";

	public const string BUZZER_SOUND = "res://pak/sounds/buzzer.ogg";

	/// <summary>
	/// 文本（原版 LawnStrings 的中文版）
	/// </summary>
	public const string ADVICE_DRAG = "点击并拖动来使3个相同植物配对";

	public const string ADVICE_TWIST = "点击并扭转来使3个相同植物配对";

	public const string ADVICE_NO_MOVES = "没有可以移动的植物了！";

	public const string ADVICE_CRATER_1 = "僵尸们吃掉了你的一株植物！";

	public const string ADVICE_CRATER_2 = "花点阳光来填平地上的弹坑！";

	public const string ADVICE_SAVE_SUN = "收集阳光来升级你的植物们！";

	public const string ADVICE_ALMOST = "再完成5组配对！";

	/// <summary>
	/// 旋风版（点 2x2 旋转）而不是拖动交换
	/// </summary>
	public bool twist = false;

	/// <summary>
	/// 已配对次数（= 分数；一次横 / 竖连线各记 1）
	/// </summary>
	public int score = 0;

	private bool _running = false;

	private bool _resolving = false;

	/// <summary>
	/// 拖动状态：从哪一格按下、按下时的视口坐标（位移 &gt;= 10px 才结算）
	/// </summary>
	private bool _drag_active = false;

	private Vector2I _drag_cell = new Vector2I(-1, -1);

	private Vector2 _drag_start = Vector2.Zero;

	/// <summary>
	/// 弹坑：Vector2i(列, 行) → Sprite2D（原版 `mBeghouledEated` 是**永久**的，填掉才清）
	/// </summary>
	private GodotDictionary _craters = new GodotDictionary {  };

	/// <summary>
	/// 三档升级是否已买（买过的 from 植物以后长出来直接是 to）
	/// </summary>
	private Godot.Collections.Array<bool> _upgrades = new Godot.Collections.Array<bool> { false, false, false };

	/// <summary>
	/// 卡槽第一次露出升级 / 刷新包了没有
	/// </summary>
	private bool _packets_revealed = false;

	/// <summary>
	/// 填坑包加进卡槽了没有（原版 `mNumPackets` 从 4 变 5 后不再退回 4）
	/// </summary>
	private bool _crater_packet_added = false;

	/// <summary>
	/// 填坑包现在能不能点（有弹坑才行）
	/// </summary>
	private bool _crater_packet_ready = false;

	/// <summary>
	/// 「再完成 5 组配对」提示过没有
	/// </summary>
	private bool _almost_hinted = false;

	/// <summary>
	/// 「花点阳光来填平弹坑」提示过没有（原版 `ADVICE_BEGHOULED_USE_CRATER_2` 只提示一次）
	/// </summary>
	private bool _crater_use_hinted = false;

	/// <summary>
	/// 第 5 张包刚出现时先让「僵尸吃掉了植物」那条提示播完，再提示去填坑
	/// </summary>
	private float _crater_use_delay = 0.0f;

	/// <summary>
	/// 死局：没路可走时倒计时 5 秒，到点免费重排（原版 `BeghouledCheckStuckState` 的 500 tick）
	/// </summary>
	private float _stuck_left = -1.0f;

	/// <summary>
	/// 环境提示：每 15 秒闪一次可动的一对（原版 `BeghouledFlashAMatch`）
	/// </summary>
	private float _flash_left = 15.0f;

	private ColorRect _highlight = null;

	private TextureRect _twist_hover = null;

	private Vector2I _twist_cell = new Vector2I(-1, -1);

	private RandomNumberGenerator _rng;

	public override bool setup_mode(BattleManager battle_manager, BattleLevel level_def, Node host_node = null)
	{
		if (!base.setup_mode(battle_manager, level_def, host_node))
		{
			return false;
		}
		_rng = new RandomNumberGenerator();
		_rng.Randomize();
		_build_overlays();
		// 植物被吃掉 / 被铲走 → 这一格留永久弹坑（原版 `BeghouledEated()` 由 `Board` 的移除回调触发）
		manager.plant_removed -= _on_plant_removed;
		manager.plant_removed += _on_plant_removed;
		SetProcess(true);
		return true;
	}

	public void _build_overlays()
	{
		var map = manager.get_map();
		if (map == null)
		{
			return;
		}
		var lawn = map.get_lawn();
		_highlight = new ColorRect();
		_highlight.Name = "BeghouledHighlight";
		_highlight.Size = new Vector2(80.0f, 100.0f);
		_highlight.Color = new Color(1.0f, 1.0f, 0.55f, 0.28f);
		_highlight.MouseFilter = Control.MouseFilterEnum.Ignore;
		_highlight.ZIndex = RenderLayers.ROW_CELL_HIGHLIGHT;
		_highlight.Visible = false;
		lawn.AddChild(_highlight);
		if (twist)
		{
			var texture = AssetRegistry.get_texture(TWIST_OVERLAY_TEXTURE);
			if (texture != null)
			{
				_twist_hover = new TextureRect();
				_twist_hover.Name = "BeghouledTwistOverlay";
				_twist_hover.Texture = texture;
				_twist_hover.Size = new Vector2(160.0f, 160.0f);
				_twist_hover.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
				_twist_hover.StretchMode = TextureRect.StretchModeEnum.Scale;
				_twist_hover.MouseFilter = Control.MouseFilterEnum.Ignore;
				_twist_hover.Modulate = new Color(1.0f, 1.0f, 1.0f, 0.85f);
				_twist_hover.ZIndex = RenderLayers.WORLD_SELECT;
				_twist_hover.Visible = false;
				lawn.AddChild(_twist_hover);
			}
		}
	}

	#region 摆场

	/// <summary>
	/// 铺满 40 格（避开开局就有三连）并让植物从上方落进来（原版 `BeghouledMakeStartBoard`）
	/// </summary>
	public bool setup_board()
	{
		if (manager == null)
		{
			return false;
		}
		var map = manager.get_map();
		if (map == null)
		{
			return false;
		}
		var grid = new GodotDictionary();
		for (var lane = 0; lane < BOARD_ROWS; lane++)
		{
			for (var col = 0; col < BOARD_COLS; col++)
			{
				var plant_id = _pick_initial_type(grid, col, lane);
				grid[new Vector2I(col, lane)] = plant_id;
				var plant = manager.spawn_plant_at(plant_id, lane, col);
				if (plant == null)
				{
					Log.Error($"僵尸迷阵：({lane}, {col}) 的 {plant_id.ToString()} 摆不下来");
					continue;
				}
				var target = plant.Position;
				plant.Position = target + new Vector2(0.0f, -100.0f * (lane + 1));
				var tween = CreateTween();
				tween.TweenProperty(plant, "position", target, 0.35 + 0.05 * (BOARD_ROWS - lane));
			}
		}
		// 卡槽：底板与阳光数开局就在，五张卡先全藏（原版 `mNumPackets = 0`）
		var hud = _hud();
		if (hud != null)
		{
			hud.introduce_seed_bank();
			for (var i = 0; i < 5; i++)
			{
				hud.set_packet_visible(i, false);
			}
			hud.set_packet_face(PACKET_SHUFFLE, "res://assets/images/ui/ui_card/SeedPacket_Beghouled_Refresh.png");
			hud.set_packet_face(PACKET_CRATER, "res://assets/images/ui/ui_card/SeedPacket_Beghouled_Fill.png");
		}
		_running = true;
		return true;
	}

	/// <summary>
	/// 开局选一株不会立刻成三连的（原版 `BeghouledPickSeed`：优先避开，扭 10 次还不行就随便）
	/// </summary>
	public StringName _pick_initial_type(GodotDictionary grid, int col, int lane)
	{
		for (var attempt = 0; attempt < 20; attempt++)
		{
			var candidate = _random_type();
			grid[new Vector2I(col, lane)] = candidate;
			if (_match_groups(grid).Count == 0)
			{
				grid.Remove(new Vector2I(col, lane));
				return candidate;
			}
		}
		grid.Remove(new Vector2I(col, lane));
		return _random_type();
	}

	public StringName _random_type()
	{
		var pool = START_PLANTS;
		return pool[_rng.RandiRange(0, pool.Count - 1)];
	}

	/// <summary>
	/// 未来的随机株：买过升级就把 from 换成 to（原版 `BeghouledPickSeed` 也会走升级后的表）
	/// </summary>
	public StringName _pick_type()
	{
		var plant_id = _random_type();
		for (var i = 0; i < UPGRADE_LIST.Count; i++)
		{
			if (_upgrades[i] && plant_id == new StringName(UPGRADE_LIST[i]["from"].AsString()))
			{
				return new StringName(UPGRADE_LIST[i]["to"].AsString());
			}
		}
		return plant_id;
	}

	#endregion

	#region 入场提示

	public void show_intro_hint()
	{
		hint(twist ? ADVICE_TWIST : ADVICE_DRAG);
	}

	/// <summary>
	/// 第一次配对后才把升级 / 刷新包放出来
	/// </summary>
	public void _reveal_packets()
	{
		if (_packets_revealed)
		{
			return;
		}
		_packets_revealed = true;
		var hud = _hud();
		if (hud == null)
		{
			return;
		}
		for (var i = 0; i < 4; i++)
		{
			hud.set_packet_visible(i, true);
		}
		if (_craters.Count > 0)
		{
			_crater_packet_added = true;
			hud.set_packet_visible(PACKET_CRATER, true);
			_crater_use_delay = 3.0f;
		}
		_sync_crater_packet();
		hint(ADVICE_SAVE_SUN);
	}

	/// <summary>
	/// 原版 `BeghouledUpdateCraters()`：第 5 张包一旦加进来就不再撤掉，
	/// 只按「场上有没有弹坑」在可用 / 置灰之间切（`mNumPackets` 不会从 5 退回 4）。
	/// </summary>
	public void _sync_crater_packet()
	{
		var hud = _hud();
		if (hud == null || !_packets_revealed)
		{
			return;
		}
		var has_crater = _craters.Count > 0;
		if (!_crater_packet_added)
		{
			if (!has_crater)
			{
				return;
			}
			_crater_packet_added = true;
			hud.set_packet_visible(PACKET_CRATER, true);
		}
		else if (has_crater == _crater_packet_ready)
		{
			return;
		}
		_crater_packet_ready = has_crater;
		var bank = manager != null ? manager.get_seed_bank() : null;
		if (bank != null)
		{
			var packet = bank.get_packet(PACKET_CRATER);
			if (packet != null)
			{
				packet.set_cooldown_left(has_crater ? 0.0f : 99999.0f);
			}
		}
	}

	#endregion

	#region 输入

	/// <summary>
	/// 宿主 `_unhandled_input` 转发：按下时记起点（拖动）或直接旋转（旋风）
	/// </summary>
	public bool handle_pointer_down(Vector2 board_point)
	{
		if (!_can_interact())
		{
			return false;
		}
		var map = manager.get_map();
		if (map == null)
		{
			return false;
		}
		// `board_point` 是棋盘点（宿主已经减过原点）：`get_cell_at()` 只吃画布点，走 `cell_at_board()`
		var cell = map.cell_at_board(board_point);
		if (cell.X < 0 || cell.X >= BOARD_COLS || cell.Y < 0 || cell.Y >= BOARD_ROWS)
		{
			return false;
		}
		if (twist)
		{
			var twist_cell = _twist_anchor_at(board_point);
			if (twist_cell.X < 0)
			{
				return false;
			}
			_try_twist(twist_cell);
			return true;
		}
		if (manager.get_plant_at(cell.Y, cell.X) == null)
		{
			return false;
		}
		_drag_active = true;
		_drag_cell = cell;
		// 拖动只看位移：起点与 `_Input` 里的 `motion.Position` 同为**视口**坐标，差值与相机无关
		_drag_start = GetViewport().GetMousePosition();
		return true;
	}

	/// <summary>
	/// 拖动 / 松手走 `_input`：按下之后才有的整段鼠标轨迹（GUI 吃掉也照样收得到）
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		if (!_drag_active)
		{
			return;
		}
		if (@event is InputEventMouseMotion motion)
		{
			if (!Input.IsMouseButtonPressed(MouseButton.Left))
			{
				_drag_active = false;
				return;
			}
			var delta = motion.Position - _drag_start;
			if (Mathf.Abs(delta.X) < SWAP_THRESHOLD && Mathf.Abs(delta.Y) < SWAP_THRESHOLD)
			{
				return;
			}
			_drag_active = false;
			_try_drag(_drag_cell, delta);
		}
		else if (@event is InputEventMouseButton button)
		{
			if (button.ButtonIndex == MouseButton.Left && !button.Pressed)
			{
				_drag_active = false;
			}
		}
	}

	public override void _Process(double delta)
	{
		if (!_running || manager == null)
		{
			return;
		}
		var step = (float)delta;
		if (_highlight != null)
		{
			_highlight.Visible = false;
		}
		if (twist)
		{
			_update_twist_hover();
		}
		if (!_can_interact())
		{
			return;
		}
		if (_crater_use_delay > 0.0f)
		{
			_crater_use_delay -= step;
		}
		if (!_crater_use_hinted && _crater_packet_added && _crater_use_delay <= 0.0f
			&& _craters.Count > 0)
		{
			var bank = manager.get_seed_bank();
			// 原版 `ADVICE_BEGHOULED_USE_CRATER_2`：有坑、包里第 5 格在、且已经攒够 200
			if (bank != null && bank.sun >= CRATER_SUN)
			{
				_crater_use_hinted = true;
				hint(ADVICE_CRATER_2);
			}
		}
		if (_stuck_left > 0.0f && !_resolving)
		{
			_stuck_left -= step;
			if (_stuck_left <= 0.0f)
			{
				_stuck_left = -1.0f;
				_free_shuffle();
			}
		}
		_flash_left -= step;
		if (_flash_left <= 0.0f)
		{
			_flash_left = 15.0f;
			_flash_a_match();
		}
	}

	public bool _can_interact()
	{
		if (!_running || _resolving)
		{
			return false;
		}
		if (host == null || !IsInstanceValid(host))
		{
			return false;
		}
		if (host.HasMethod("is_operation_allowed") && !(bool)host.Call("is_operation_allowed"))
		{
			return false;
		}
		if (GetTree().Paused)
		{
			return false;
		}
		if (GlobalUtils.Instance.is_modal_overlay_open())
		{
			return false;
		}
		return !is_battle_over();
	}

	public async void _try_drag(Vector2I from_cell, Vector2 delta)
	{
		var direction = Mathf.Abs(delta.X) > Mathf.Abs(delta.Y)
			? new Vector2I(delta.X >= 0.0f ? 1 : -1, 0)
			: new Vector2I(0, delta.Y >= 0.0f ? 1 : -1);
		var to_cell = from_cell + direction;
		var plant_from = manager.get_plant_at(from_cell.Y, from_cell.X);
		if (plant_from == null || !_in_board(to_cell) || _craters.ContainsKey(to_cell))
		{
			if (plant_from != null)
			{
				_nudge(plant_from, new Vector2(direction.X, direction.Y) * 30.0f);
			}
			_play_foley(FLOOP_SOUND, "FOLEY_FLOOP");
			return;
		}
		var plant_to = manager.get_plant_at(to_cell.Y, to_cell.X);
		var grid = _grid();
		var type_from = grid.ContainsKey(from_cell) ? grid[from_cell].AsStringName() : new StringName("");
		var type_to = grid.ContainsKey(to_cell) ? grid[to_cell].AsStringName() : new StringName("");
		if (type_to != "")
		{
			grid[from_cell] = type_to;
			grid[to_cell] = type_from;
		}
		else
		{
			grid.Remove(from_cell);
			grid[to_cell] = type_from;
		}
		if (_match_groups(grid).Count == 0)
		{
			_nudge(plant_from, new Vector2(direction.X, direction.Y) * 30.0f);
			_play_foley(FLOOP_SOUND, "FOLEY_FLOOP");
			return;
		}
		// 交换成立：两株（或一株 + 空格）一起挪，落地后再结算（原版 `mChallengeState = MOVING`）
		_resolving = true;
		var from_pos = plant_from.Position;
		manager.relocate_plant(plant_from, to_cell.Y, to_cell.X);
		plant_from.Position = from_pos;
		var tween = CreateTween();
		tween.TweenProperty(plant_from, "position", manager.get_map().get_plant_anchor(to_cell.X, to_cell.Y), 0.18);
		if (plant_to != null)
		{
			var to_pos = plant_to.Position;
			manager.relocate_plant(plant_to, from_cell.Y, from_cell.X);
			plant_to.Position = to_pos;
			tween.Parallel().TweenProperty(plant_to, "position",
				manager.get_map().get_plant_anchor(from_cell.X, from_cell.Y), 0.18);
		}
		await ToSignal(tween, Tween.SignalName.Finished);
		_resolving = false;
		await _resolve_board();
	}

	/// <summary>
	/// 旋风点哪一格：原版 `BeghouledTwistSquareFromMouse()` 先把鼠标减 (40, 40) 再取格，
	/// 即点 2x2 的中间；越出 0..6 / 0..3 就不算（不是往里夹）
	/// </summary>
	public Vector2I _twist_anchor_at(Vector2 board_point)
	{
		var map = manager.get_map();
		if (map == null)
		{
			return new Vector2I(-1, -1);
		}
		// `board_point` 是棋盘点：`get_cell_at()` 只吃画布点，直接喂会再减一次原点（整体偏左一格多）
		var cell = map.cell_at_board(board_point - new Vector2(40.0f, 40.0f));
		if (cell.X < 0 || cell.X > BOARD_COLS - 2 || cell.Y < 0 || cell.Y > BOARD_ROWS - 2)
		{
			return new Vector2I(-1, -1);
		}
		return cell;
	}

	/// <summary>
	/// 旋风：顺时针转一格（原版 `BeghouledTwistMouseDown()`）
	/// </summary>
	public async void _try_twist(Vector2I top_left)
	{
		var cells = new Godot.Collections.Array<Vector2I>
		{
			top_left,
			top_left + new Vector2I(1, 0),
			top_left + new Vector2I(0, 1),
			top_left + new Vector2I(1, 1),
		};
		var plants = new Godot.Collections.Array<Plant>();
		foreach (var c in cells)
		{
			var plant = manager.get_plant_at(c.Y, c.X);
			if (plant == null || _craters.ContainsKey(c))
			{
				return;
			}
			plants.Add(plant);
		}
		var grid = _grid();
		var types = new Godot.Collections.Array<StringName>();
		foreach (var c in cells)
		{
			types.Add(grid.ContainsKey(c) ? grid[c].AsStringName() : new StringName(""));
		}
		// 顺时针：左上→右上→右下→左下→左上
		grid[cells[0]] = types[2];
		grid[cells[1]] = types[0];
		grid[cells[3]] = types[1];
		grid[cells[2]] = types[3];
		if (_match_groups(grid).Count == 0)
		{
			var nudges = new Godot.Collections.Array<Vector2>
			{
				new Vector2(20.0f, 0.0f), new Vector2(0.0f, 20.0f),
				new Vector2(0.0f, -20.0f), new Vector2(-20.0f, 0.0f),
			};
			for (var i = 0; i < plants.Count; i++)
			{
				_nudge(plants[i], nudges[i]);
			}
			_play_foley(FLOOP_SOUND, "FOLEY_FLOOP");
			return;
		}
		_resolving = true;
		var starts = new Godot.Collections.Array<Vector2>();
		foreach (var plant in plants)
		{
			starts.Add(plant.Position);
		}
		var targets = new Godot.Collections.Array<int> { 1, 3, 0, 2 };
		for (var i = 0; i < plants.Count; i++)
		{
			var target = cells[targets[i]];
			manager.relocate_plant(plants[i], target.Y, target.X);
			plants[i].Position = starts[i];
		}
		var tween = CreateTween();
		for (var i = 0; i < plants.Count; i++)
		{
			var target_cell = cells[targets[i]];
			tween.Parallel().TweenProperty(plants[i], "position",
				manager.get_map().get_plant_anchor(target_cell.X, target_cell.Y), 0.20);
		}
		await ToSignal(tween, Tween.SignalName.Finished);
		_resolving = false;
		await _resolve_board();
	}

	public bool _in_board(Vector2I cell)
	{
		return cell.X >= 0 && cell.X < BOARD_COLS && cell.Y >= 0 && cell.Y < BOARD_ROWS;
	}

	public void _nudge(Plant plant, Vector2 offset)
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		var target = manager.get_map().get_plant_anchor(plant.col, plant.lane);
		var tween = CreateTween();
		tween.TweenProperty(plant, "position", target + offset, 0.06);
		tween.TweenProperty(plant, "position", target, 0.12);
	}

	/// <summary>
	/// 旋风版悬浮 2x2：四株都在才亮旋转图标
	/// </summary>
	public void _update_twist_hover()
	{
		if (_twist_hover == null)
		{
			return;
		}
		if (!_can_interact())
		{
			_twist_hover.Visible = false;
			return;
		}
		var map = manager.get_map();
		if (map == null)
		{
			_twist_hover.Visible = false;
			return;
		}
		// 视口点 → 棋盘（相机不在归位点时直接减原点会偏右，见 `BattleMap` 的坐标口径）
		var cell = _twist_anchor_at(map.mouse_board_point());
		if (cell.X < 0)
		{
			_twist_hover.Visible = false;
			_twist_cell = new Vector2I(-1, -1);
			return;
		}
		var top_left = cell;
		foreach (var c in new Godot.Collections.Array<Vector2I>
		{
			top_left,
			top_left + new Vector2I(1, 0),
			top_left + new Vector2I(0, 1),
			top_left + new Vector2I(1, 1),
		})
		{
			if (manager.get_plant_at(c.Y, c.X) == null || _craters.ContainsKey(c))
			{
				_twist_hover.Visible = false;
				return;
			}
		}
		_twist_cell = top_left;
		var anchor = map.get_plant_anchor(top_left.X, top_left.Y);
		_twist_hover.Position = anchor + new Vector2(0.0f, 20.0f);
		_twist_hover.Visible = true;
	}

	#endregion

	#region 结算

	public GodotDictionary _grid()
	{
		var grid = new GodotDictionary();
		if (manager == null)
		{
			return grid;
		}
		foreach (var plant in manager.get_plants())
		{
			if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane < 0 || plant.lane >= BOARD_ROWS)
			{
				continue;
			}
			if (plant.col < 0 || plant.col >= BOARD_COLS)
			{
				continue;
			}
			grid[new Vector2I(plant.col, plant.lane)] = plant.id;
		}
		return grid;
	}

	/// <summary>
	/// 所有横 / 竖 &gt;= 3 的连线（起点制：只在「前一格不同」的那一格起算，T / 十字各算两段）
	/// </summary>
	public GodotArray _match_groups(GodotDictionary grid)
	{
		var groups = new GodotArray();
		for (var row = 0; row < BOARD_ROWS; row++)
		{
			for (var col = 0; col < BOARD_COLS; col++)
			{
				var key = new Vector2I(col, row);
				var type = grid.ContainsKey(key) ? grid[key].AsStringName() : new StringName("");
				if (type == "")
				{
					continue;
				}
				// 横
				var left_key = new Vector2I(col - 1, row);
				var left_type = grid.ContainsKey(left_key) ? grid[left_key].AsStringName() : new StringName("");
				if (col == 0 || left_type != type)
				{
					var hcells = new GodotArray();
					var c = col;
					while (c < BOARD_COLS)
					{
						var probe_key = new Vector2I(c, row);
						var probe_type = grid.ContainsKey(probe_key)
							? grid[probe_key].AsStringName()
							: new StringName("");
						if (probe_type != type)
						{
							break;
						}
						hcells.Add(new Vector2I(c, row));
						c += 1;
					}
					if (hcells.Count >= 3)
					{
						groups.Add(hcells);
					}
				}
				// 竖
				var up_key = new Vector2I(col, row - 1);
				var up_type = grid.ContainsKey(up_key) ? grid[up_key].AsStringName() : new StringName("");
				if (row == 0 || up_type != type)
				{
					var vcells = new GodotArray();
					var r = row;
					while (r < BOARD_ROWS)
					{
						var probe_key = new Vector2I(col, r);
						var probe_type = grid.ContainsKey(probe_key)
							? grid[probe_key].AsStringName()
							: new StringName("");
						if (probe_type != type)
						{
							break;
						}
						vcells.Add(new Vector2I(col, r));
						r += 1;
					}
					if (vcells.Count >= 3)
					{
						groups.Add(vcells);
					}
				}
			}
		}
		return groups;
	}

	public bool _has_match(GodotDictionary grid)
	{
		return _match_groups(grid).Count > 0;
	}

	/// <summary>
	/// 结算循环：消 → 落 → 补 → 再看（级联），直到盘面没有三连
	/// </summary>
	public async Task _resolve_board()
	{
		if (!_running)
		{
			return;
		}
		_resolving = true;
		var guard = 0;
		// 原版 `mBeghouledMatchesThisMove` 只在「整步落完、不再级联」后清零；
		// 级联里的第 2、3 段连线继续往后数，阳光才越掉越多
		var matches_this_move = 0;
		while (guard < 50)
		{
			guard += 1;
			var groups = _match_groups(_grid());
			if (groups.Count == 0)
			{
				break;
			}
			foreach (var group_value in groups)
			{
				var group = group_value.AsGodotArray();
				var won = _score_group(group, matches_this_move);
				matches_this_move += 1;
				_remove_group(group);
				if (won)
				{
					_resolving = false;
					_on_won();
					return;
				}
			}
			await _apply_gravity_and_refill();
		}
		_resolving = false;
		if (!_has_possible_move())
		{
			_begin_stuck();
		}
		else
		{
			_stuck_left = -1.0f;
		}
	}

	/// <summary>
	/// 一段连线记 1 分 + 掉阳光；返回是不是刚好到 75
	/// </summary>
	public bool _score_group(GodotArray group, int matches_this_move)
	{
		if (score >= WIN_SCORE)
		{
			return true;
		}
		var length = group.Count;
		score = Mathf.Min(score + 1, WIN_SCORE);
		_play_foley(MATCH_SOUND, "FOLEY_ART_CHALLENGE");
		// 原版 `BeghouledScore()`：第一次得分才把 4 张包放进卡槽
		if (!_packets_revealed)
		{
			_reveal_packets();
		}
		if (score >= 70 && !_almost_hinted)
		{
			_almost_hinted = true;
			hint(ADVICE_ALMOST);
		}
		if (score >= WIN_SCORE)
		{
			return true;
		}
		var count = length - 2 + matches_this_move;
		if (length >= 5)
		{
			count += 2;
		}
		count = Mathf.Clamp(count, 1, 5);
		var first = group[0].AsVector2I();
		var map = manager.get_map();
		if (map == null)
		{
			return false;
		}
		// 原版 `BeghouledScore()`：阳光堆在连线的中段（3 连 +80 / 4 连 +120 / 5 连 +160），
		// 横线加在 x、竖线加在 y
		var along = length == 3 ? 80.0f : (length == 4 ? 120.0f : 160.0f);
		var center = map.get_plant_anchor(first.X, first.Y);
		var second = group[1].AsVector2I();
		if (second.Y == first.Y)
		{
			center.X += along;
		}
		else
		{
			center.Y += along;
		}
		var spawner = _sun_spawner();
		if (spawner == null)
		{
			return false;
		}
		for (var i = 0; i < count; i++)
		{
			var offset = new Vector2(20.0f * i - 10.0f * (count - 1), 0.0f);
			spawner.spawn_from_plant(center + offset, SUN_VALUE);
		}
		return false;
	}

	public void _remove_group(GodotArray group)
	{
		foreach (var cell_value in group)
		{
			var c = cell_value.AsVector2I();
			var plant = manager.get_plant_at(c.Y, c.X);
			if (plant == null)
			{
				continue;
			}
			plant.set_death_cause(new StringName("beghouled_match"));
			plant.die();
		}
	}

	/// <summary>
	/// 下落 + 补充：先让上面的落进空位（弹坑挡住），再从顶上掉新株
	/// </summary>
	public async Task _apply_gravity_and_refill()
	{
		var map = manager.get_map();
		if (map == null)
		{
			return;
		}
		Tween tween = null;
		for (var col = 0; col < BOARD_COLS; col++)
		{
			var write_row = BOARD_ROWS - 1;
			for (var row = BOARD_ROWS - 1; row >= 0; row--)
			{
				if (_craters.ContainsKey(new Vector2I(col, row)))
				{
					write_row = row - 1;
					continue;
				}
				var plant = manager.get_plant_at(row, col);
				if (plant == null)
				{
					continue;
				}
				if (write_row != row)
				{
					var start = plant.Position;
					manager.relocate_plant(plant, write_row, col);
					plant.Position = start;
					var distance = Mathf.Abs(write_row - row);
					if (tween == null)
					{
						tween = CreateTween();
					}
					tween.Parallel().TweenProperty(plant, "position",
						map.get_plant_anchor(col, write_row), 0.12 * distance);
				}
				write_row -= 1;
			}
		}
		if (tween != null)
		{
			await ToSignal(tween, Tween.SignalName.Finished);
		}
		// 补新株：盘面已经有三连时允许继续级联（原版 `BeghouledPopulateBoard(aAllowMatches)`）
		var allow_matches = _has_match(_grid());
		var grid = _grid();
		Tween fall_tween = null;
		for (var col = 0; col < BOARD_COLS; col++)
		{
			for (var row = 0; row < BOARD_ROWS; row++)
			{
				var key = new Vector2I(col, row);
				if (_craters.ContainsKey(key) || manager.get_plant_at(row, col) != null)
				{
					continue;
				}
				var plant_id = _pick_fill_type(grid, col, row, allow_matches);
				grid[key] = plant_id;
				var plant = manager.spawn_plant_at(plant_id, row, col);
				if (plant == null)
				{
					continue;
				}
				var target = plant.Position;
				plant.Position = target + new Vector2(0.0f, -100.0f * (row + 1));
				if (fall_tween == null)
				{
					fall_tween = CreateTween();
				}
				fall_tween.Parallel().TweenProperty(plant, "position", target, 0.25 + 0.03 * row);
			}
		}
		if (fall_tween != null)
		{
			await ToSignal(fall_tween, Tween.SignalName.Finished);
		}
	}

	public StringName _pick_fill_type(GodotDictionary grid, int col, int row, bool allow_matches)
	{
		if (allow_matches)
		{
			return _pick_type();
		}
		for (var attempt = 0; attempt < 10; attempt++)
		{
			var candidate = _pick_type();
			grid[new Vector2I(col, row)] = candidate;
			if (!_has_match(grid))
			{
				grid.Remove(new Vector2I(col, row));
				return candidate;
			}
		}
		grid.Remove(new Vector2I(col, row));
		return _pick_type();
	}

	#endregion

	#region 弹坑 / 死局

	public void _on_plant_removed(Plant plant)
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		var cause = plant.death_cause;
		if (cause == "beghouled_match" || cause == "beghouled_upgrade"
			|| cause == "beghouled_shuffle" || cause == "beghouled_replace")
		{
			return;
		}
		if (plant.lane < 0 || plant.lane >= BOARD_ROWS || plant.col < 0 || plant.col >= BOARD_COLS)
		{
			return;
		}
		var first_crater = _craters.Count == 0;
		var adds_packet = _packets_revealed && !_crater_packet_added;
		_add_crater(new Vector2I(plant.col, plant.lane));
		// 原版 `BeghouledEated()`：只有「已经露出 4 张包、这是第 1 个坑」才弹
		// 「僵尸们吃掉了你的一株植物！」；坑在第一次配对前就有的话，等配对时静默加第 5 张
		if (_running && adds_packet && first_crater)
		{
			_crater_use_delay = 3.0f;
			hint(ADVICE_CRATER_1);
		}
	}

	public void _add_crater(Vector2I cell)
	{
		if (_craters.ContainsKey(cell))
		{
			return;
		}
		var map = manager.get_map();
		if (map == null)
		{
			return;
		}
		var texture = AssetRegistry.get_texture(CRATER_TEXTURE);
		var sprite = new Sprite2D();
		sprite.Name = "BeghouledCrater";
		// 原版 `Challenge::Draw()` 这一支也是 `DrawImageCel`：坐标给的是左上角（格子左上 + (-8, 40)）
		sprite.Centered = false;
		if (texture != null)
		{
			// crater.png 是 3 帧横排（每帧 60x61），裁第一帧
			var atlas = new AtlasTexture();
			atlas.Atlas = texture;
			atlas.Region = new Rect2(0.0f, 0.0f, 60.0f, 61.0f);
			sprite.Texture = atlas;
		}
		sprite.Position = map.get_plant_anchor(cell.X, cell.Y) + BattleManager.CRATER_OFFSET;
		sprite.ZIndex = RenderLayers.row(cell.Y, RenderLayers.ROW_GROUND);
		manager.get_battlefield().AddChild(sprite);
		_craters[cell] = sprite;
		_sync_crater_packet();
	}

	public void _remove_crater(Vector2I cell)
	{
		var sprite = _craters.ContainsKey(cell) ? _craters[cell].As<Sprite2D>() : null;
		if (sprite != null && IsInstanceValid(sprite))
		{
			sprite.QueueFree();
		}
		_craters.Remove(cell);
		_sync_crater_packet();
	}

	public void _begin_stuck()
	{
		if (_stuck_left > 0.0f)
		{
			return;
		}
		hint(ADVICE_NO_MOVES);
		_stuck_left = 5.0f;
	}

	/// <summary>
	/// 免费重排（原版死局 / 刷新包共用：所有植物 Die，弹坑保留，然后落 + 补）
	/// </summary>
	public async void _free_shuffle()
	{
		if (_resolving)
		{
			return;
		}
		_resolving = true;
		_stuck_left = -1.0f;
		foreach (var plant in manager.get_plants())
		{
			if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane < 0 || plant.lane >= BOARD_ROWS || plant.col < 0 || plant.col >= BOARD_COLS)
			{
				continue;
			}
			plant.set_death_cause(new StringName("beghouled_shuffle"));
			plant.die();
		}
		await _apply_gravity_and_refill();
		_resolving = false;
		if (!_has_possible_move())
		{
			_begin_stuck();
		}
	}

	#endregion

	#region 可动性

	public bool _has_possible_move()
	{
		var grid = _grid();
		if (twist)
		{
			for (var row = 0; row < BOARD_ROWS - 1; row++)
			{
				for (var col = 0; col < BOARD_COLS - 1; col++)
				{
					var cells = new Godot.Collections.Array<Vector2I>
					{
						new Vector2I(col, row), new Vector2I(col + 1, row),
						new Vector2I(col, row + 1), new Vector2I(col + 1, row + 1),
					};
					var ok = true;
					foreach (var c in cells)
					{
						if (!grid.ContainsKey(c) || _craters.ContainsKey(c))
						{
							ok = false;
							break;
						}
					}
					if (!ok)
					{
						continue;
					}
					var probe = (GodotDictionary)grid.Duplicate();
					var types = new GodotArray
					{
						probe[cells[0]], probe[cells[1]], probe[cells[2]], probe[cells[3]],
					};
					probe[cells[0]] = types[2];
					probe[cells[1]] = types[0];
					probe[cells[3]] = types[1];
					probe[cells[2]] = types[3];
					if (_has_match(probe))
					{
						return true;
					}
				}
			}
			return false;
		}
		for (var row = 0; row < BOARD_ROWS; row++)
		{
			for (var col = 0; col < BOARD_COLS; col++)
			{
				foreach (var dir in new Godot.Collections.Array<Vector2I>
				{
					new Vector2I(1, 0), new Vector2I(0, 1),
				})
				{
					var to = new Vector2I(col, row) + dir;
					if (!_in_board(to) || _craters.ContainsKey(to))
					{
						continue;
					}
					var from_key = new Vector2I(col, row);
					if (!grid.ContainsKey(from_key))
					{
						continue;
					}
					var probe = (GodotDictionary)grid.Duplicate();
					var a = probe[from_key];
					var b = probe.ContainsKey(to) ? probe[to] : default;
					if (b.VariantType == Variant.Type.Nil)
					{
						probe.Remove(from_key);
						probe[to] = a;
					}
					else
					{
						probe[from_key] = b;
						probe[to] = a;
					}
					if (_has_match(probe))
					{
						return true;
					}
				}
			}
		}
		return false;
	}

	/// <summary>
	/// 每 15 秒闪一对可动的植物（原版 `BeghouledFlashAMatch`，纯提示不加分）
	/// </summary>
	public void _flash_a_match()
	{
		if (_resolving || !_running)
		{
			return;
		}
		var grid = _grid();
		if (twist)
		{
			for (var row = 0; row < BOARD_ROWS - 1; row++)
			{
				for (var col = 0; col < BOARD_COLS - 1; col++)
				{
					var top_left = new Vector2I(col, row);
					var cells = new Godot.Collections.Array<Vector2I>
					{
						top_left,
						top_left + new Vector2I(1, 0),
						top_left + new Vector2I(0, 1),
						top_left + new Vector2I(1, 1),
					};
					var missing = false;
					foreach (var c in cells)
					{
						if (!grid.ContainsKey(c) || _craters.ContainsKey(c))
						{
							missing = true;
							break;
						}
					}
					if (missing)
					{
						continue;
					}
					var probe = (GodotDictionary)grid.Duplicate();
					var types = new GodotArray
					{
						probe[cells[0]], probe[cells[1]], probe[cells[2]], probe[cells[3]],
					};
					probe[cells[0]] = types[2];
					probe[cells[1]] = types[0];
					probe[cells[3]] = types[1];
					probe[cells[2]] = types[3];
					if (_has_match(probe))
					{
						var cell_array = new GodotArray();
						foreach (var c in cells)
						{
							cell_array.Add(c);
						}
						_flash_cells(cell_array);
						return;
					}
				}
			}
			return;
		}
		for (var row = 0; row < BOARD_ROWS; row++)
		{
			for (var col = 0; col < BOARD_COLS; col++)
			{
				foreach (var dir in new Godot.Collections.Array<Vector2I>
				{
					new Vector2I(1, 0), new Vector2I(0, 1),
				})
				{
					var to = new Vector2I(col, row) + dir;
					if (!_in_board(to) || _craters.ContainsKey(to))
					{
						continue;
					}
					var from_key = new Vector2I(col, row);
					if (!grid.ContainsKey(from_key))
					{
						continue;
					}
					var probe = (GodotDictionary)grid.Duplicate();
					var a = probe[from_key];
					var b = probe.ContainsKey(to) ? probe[to] : default;
					if (b.VariantType == Variant.Type.Nil)
					{
						probe.Remove(from_key);
						probe[to] = a;
					}
					else
					{
						probe[from_key] = b;
						probe[to] = a;
					}
					if (_has_match(probe))
					{
						_flash_cells(new GodotArray { from_key, to });
						return;
					}
				}
			}
		}
	}

	public void _flash_cells(GodotArray cells)
	{
		foreach (var cell_value in cells)
		{
			var c = cell_value.AsVector2I();
			var plant = manager.get_plant_at(c.Y, c.X);
			if (plant != null)
			{
				plant.set_flash(1.0f);
			}
		}
		GetTree().CreateTimer(0.5, false).Timeout += () =>
		{
			foreach (var cell_value in cells)
			{
				var c = cell_value.AsVector2I();
				var plant = manager.get_plant_at(c.Y, c.X);
				if (plant != null)
				{
					plant.set_flash(0.0f);
				}
			}
		};
	}

	#endregion

	#region 卡槽：升级 / 刷新 / 填坑

	/// <summary>
	/// 宿主选卡回调：属于本关的 5 张包就吃掉，返回 true（不再进手持物）
	/// </summary>
	public bool try_buy_packet(int index)
	{
		if (index < 0 || index > PACKET_CRATER)
		{
			return false;
		}
		if (!_running)
		{
			return false;
		}
		if (_resolving)
		{
			_play(BUZZER_SOUND);
			return true;
		}
		if (index < UPGRADE_LIST.Count)
		{
			_buy_upgrade(index);
		}
		else if (index == PACKET_SHUFFLE)
		{
			_buy_shuffle();
		}
		else
		{
			_buy_crater();
		}
		return true;
	}

	public void _buy_upgrade(int index)
	{
		if (_upgrades[index])
		{
			_play(BUZZER_SOUND);
			return;
		}
		var bank = manager.get_seed_bank();
		if (bank == null || !bank.try_use(index))
		{
			_play(BUZZER_SOUND);
			return;
		}
		_upgrades[index] = true;
		var from_id = new StringName(UPGRADE_LIST[index]["from"].AsString());
		var to_id = new StringName(UPGRADE_LIST[index]["to"].AsString());
		var targets = new Godot.Collections.Array<Plant>();
		foreach (var plant in manager.get_plants())
		{
			if (plant != null && IsInstanceValid(plant) && plant.is_alive() && plant.id == from_id)
			{
				if (plant.lane >= 0 && plant.lane < BOARD_ROWS && plant.col >= 0 && plant.col < BOARD_COLS)
				{
					targets.Add(plant);
				}
			}
		}
		foreach (var plant in targets)
		{
			var lane = plant.lane;
			var col = plant.col;
			plant.set_death_cause(new StringName("beghouled_upgrade"));
			plant.die();
			manager.spawn_plant_at(to_id, lane, col);
		}
		// 买过一次永久置灰（原版 `SeedPacket::Deactivate()`）
		var packet = bank.get_packet(index);
		if (packet != null)
		{
			packet.set_cooldown_left(99999.0f);
		}
	}

	public void _buy_shuffle()
	{
		var bank = manager.get_seed_bank();
		if (bank == null || !bank.try_use(PACKET_SHUFFLE))
		{
			_play(BUZZER_SOUND);
			return;
		}
		_free_shuffle();
	}

	public void _buy_crater()
	{
		if (_craters.Count == 0)
		{
			_play(BUZZER_SOUND);
			return;
		}
		var bank = manager.get_seed_bank();
		if (bank == null || !bank.try_use(PACKET_CRATER))
		{
			_play(BUZZER_SOUND);
			return;
		}
		// 原版 `BeghouledUpdateCraters()` 填的是「最靠左上」那个坑
		var cell = new Vector2I(int.MaxValue, int.MaxValue);
		foreach (var key in _craters.Keys)
		{
			var point = key.AsVector2I();
			if (point.X < cell.X || (point.X == cell.X && point.Y < cell.Y))
			{
				cell = point;
			}
		}
		_remove_crater(cell);
		_free_after_crater();
	}

	/// <summary>
	/// 填坑后要落 + 补（原版只把 `mBeghouledEated` 清掉，下一拍 UpdateBeghouled 走 falling）
	/// </summary>
	public async void _free_after_crater()
	{
		_resolving = true;
		await _apply_gravity_and_refill();
		_resolving = false;
		if (!_has_possible_move())
		{
			_begin_stuck();
		}
	}

	#endregion

	#region 收尾

	public void _on_won()
	{
		_running = false;
		_resolving = true;
		_stuck_left = -1.0f;
		if (_highlight != null)
		{
			_highlight.Visible = false;
		}
		if (_twist_hover != null)
		{
			_twist_hover.Visible = false;
		}
	}

	public float get_progress()
	{
		return Mathf.Clamp((float)score / WIN_SCORE, 0.0f, 1.0f);
	}

	public int get_score()
	{
		return score;
	}

	public void stop()
	{
		_running = false;
		_resolving = false;
		_drag_active = false;
		_stuck_left = -1.0f;
		if (_highlight != null && IsInstanceValid(_highlight))
		{
			_highlight.Visible = false;
		}
		if (_twist_hover != null && IsInstanceValid(_twist_hover))
		{
			_twist_hover.Visible = false;
		}
	}

	#endregion

	#region 小工具

	public BattleHud _hud()
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("get_battle_hud"))
		{
			return host.Call("get_battle_hud").As<BattleHud>();
		}
		return null;
	}

	public SkySunSpawner _sun_spawner()
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("get_sun_spawner"))
		{
			return host.Call("get_sun_spawner").As<SkySunSpawner>();
		}
		return null;
	}

	public void _play(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 原版 `TodFoley::PlayFoley()`：同族音效 0.1 秒内不叠加
	/// （多条连线同一帧结算只响一声，见 `TodFoley.cpp` 的 `SoundSystemHasFoleyPlayedTooRecently`）。
	/// </summary>
	public void _play_foley(string path, string gate)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream, 0.0f, new StringName(gate));
		}
	}

	#endregion
}
