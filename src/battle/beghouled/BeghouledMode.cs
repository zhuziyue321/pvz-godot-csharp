using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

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

	public const string MATCH_SOUND = "res://pak/sounds/chime.ogg";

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
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:104");
	}

	public void _build_overlays()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:116");
	}

	#region 摆场

	/// <summary>
	/// 铺满 40 格（避开开局就有三连）并让植物从上方落进来（原版 `BeghouledMakeStartBoard`）
	/// </summary>
	public bool setup_board()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:147");
	}

	/// <summary>
	/// 开局选一株不会立刻成三连的（原版 `BeghouledPickSeed`：优先避开，扭 10 次还不行就随便）
	/// </summary>
	public StringName _pick_initial_type(GodotDictionary grid, int col, int lane)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:179");
	}

	public StringName _random_type()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:190");
	}

	/// <summary>
	/// 未来的随机株：买过升级就把 from 换成 to（原版 `BeghouledPickSeed` 也会走升级后的表）
	/// </summary>
	public StringName _pick_type()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:196");
	}

	#endregion

	#region 入场提示

	public void show_intro_hint()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:206");
	}

	/// <summary>
	/// 第一次配对后才把升级 / 刷新包放出来
	/// </summary>
	public void _reveal_packets()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:211");
	}

	/// <summary>
	/// 原版 `BeghouledUpdateCraters()`：第 5 张包一旦加进来就不再撤掉，
	/// 只按「场上有没有弹坑」在可用 / 置灰之间切（`mNumPackets` 不会从 5 退回 4）。
	/// </summary>
	public void _sync_crater_packet()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:230");
	}

	#endregion

	#region 输入

	/// <summary>
	/// 宿主 `_unhandled_input` 转发：按下时记起点（拖动）或直接旋转（旋风）
	/// </summary>
	public bool handle_pointer_down(Vector2 board_point)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:253");
	}

	/// <summary>
	/// 拖动 / 松手走 `_input`：按下之后才有的整段鼠标轨迹（GUI 吃掉也照样收得到）
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:277");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:296");
	}

	public bool _can_interact()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:325");
	}

	public void _try_drag(Vector2I from_cell, Vector2 delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:339");
	}

	/// <summary>
	/// 旋风点哪一格：原版 `BeghouledTwistSquareFromMouse()` 先把鼠标减 (40, 40) 再取格，
	/// 即点 2x2 的中间；越出 0..6 / 0..3 就不算（不是往里夹）
	/// </summary>
	public Vector2I _twist_anchor_at(Vector2 board_point)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:383");
	}

	/// <summary>
	/// 旋风：顺时针转一格（原版 `BeghouledTwistMouseDown()`）
	/// </summary>
	public void _try_twist(Vector2I top_left)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:394");
	}

	public bool _in_board(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:441");
	}

	public void _nudge(Plant plant, Vector2 offset)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:445");
	}

	/// <summary>
	/// 旋风版悬浮 2x2：四株都在才亮旋转图标
	/// </summary>
	public void _update_twist_hover()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:455");
	}

	#endregion

	#region 结算

	public GodotDictionary _grid()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:484");
	}

	/// <summary>
	/// 所有横 / 竖 &gt;= 3 的连线（起点制：只在「前一格不同」的那一格起算，T / 十字各算两段）
	/// </summary>
	public GodotArray _match_groups(GodotDictionary grid)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:500");
	}

	public bool _has_match(GodotDictionary grid)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:529");
	}

	/// <summary>
	/// 结算循环：消 → 落 → 补 → 再看（级联），直到盘面没有三连
	/// </summary>
	public void _resolve_board()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:534");
	}

	/// <summary>
	/// 一段连线记 1 分 + 掉阳光；返回是不是刚好到 75
	/// </summary>
	public bool _score_group(GodotArray group, int matches_this_move)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:564");
	}

	public void _remove_group(GodotArray group)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:604");
	}

	/// <summary>
	/// 下落 + 补充：先让上面的落进空位（弹坑挡住），再从顶上掉新株
	/// </summary>
	public void _apply_gravity_and_refill()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:614");
	}

	public StringName _pick_fill_type(GodotDictionary grid, int col, int row, bool allow_matches)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:665");
	}

	#endregion

	#region 弹坑 / 死局

	public void _on_plant_removed(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:680");
	}

	public void _add_crater(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:698");
	}

	public void _remove_crater(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:720");
	}

	public void _begin_stuck()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:728");
	}

	/// <summary>
	/// 免费重排（原版死局 / 刷新包共用：所有植物 Die，弹坑保留，然后落 + 补）
	/// </summary>
	public void _free_shuffle()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:736");
	}

	#endregion

	#region 可动性

	public bool _has_possible_move()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:756");
	}

	/// <summary>
	/// 每 15 秒闪一对可动的植物（原版 `BeghouledFlashAMatch`，纯提示不加分）
	/// </summary>
	public void _flash_a_match()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:804");
	}

	public void _flash_cells(GodotArray cells)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:855");
	}

	#endregion

	#region 卡槽：升级 / 刷新 / 填坑

	/// <summary>
	/// 宿主选卡回调：属于本关的 5 张包就吃掉，返回 true（不再进手持物）
	/// </summary>
	public bool try_buy_packet(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:871");
	}

	public void _buy_upgrade(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:888");
	}

	public void _buy_shuffle()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:916");
	}

	public void _buy_crater()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:924");
	}

	/// <summary>
	/// 填坑后要落 + 补（原版只把 `mBeghouledEated` 清掉，下一拍 UpdateBeghouled 走 falling）
	/// </summary>
	public void _free_after_crater()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:941");
	}

	#endregion

	#region 收尾

	public void _on_won()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:951");
	}

	public float get_progress()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:961");
	}

	public int get_score()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:965");
	}

	public void stop()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:969");
	}

	#endregion

	#region 小工具

	public BattleHud _hud()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:982");
	}

	public SkySunSpawner _sun_spawner()
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:988");
	}

	public void _play(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/beghouled/beghouled_mode.gd:994");
	}

	#endregion
}
