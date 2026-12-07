using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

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
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:52");
	}

	public BattleLevel _level_from_host(Node host_node)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:70");
	}

	public override void _ExitTree()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:76");
	}

	/// <summary>
	/// 换一份罐子配置（无尽关每轮按 `BattleLevel.get_pot_stage()` 重设）
	/// </summary>
	public void set_batches(GodotArray batches)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:84");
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
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:93");
	}

	/// <summary>
	/// 把其中 [param hint_count] 只**植物罐**刷成绿叶（原版只对 `SCARYPOT_SEED` 换 `POT_LEAF`）
	/// </summary>
	public void _apply_hint_look(int _total, int hint_count)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:150");
	}

	/// <summary>
	/// 把其中 [param hint_count] 只**巨人罐**刷成僵尸脸（原版 `ScaryPotterChangePotType(POT_ZOMBIE)`）
	///
	/// 只有无尽关第 3 轮起刷；原版也是只挑 `ZOMBIE_GARGANTUAR` 的罐子换外观。
	/// </summary>
	public void _apply_zombie_hint(int hint_count)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:168");
	}

	public bool _is_cell_free(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:184");
	}

	public bool _create_pot(GodotDictionary content, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:190");
	}

	#endregion

	#region 砸罐

	/// <summary>
	/// 棋盘坐标上一只没开的罐子（没有返回 null）
	/// </summary>
	public ScaryPot pot_at(Vector2 board_position)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:216");
	}

	/// <summary>
	/// 某一格上的罐子（铲子 / 提示框用）
	/// </summary>
	public ScaryPot pot_at_cell(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:227");
	}

	/// <summary>
	/// 点一下棋盘：点到罐子就抡锤（返回 true 表示这一下被罐子吃掉）
	/// </summary>
	public bool try_break_at(Vector2 board_position)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:237");
	}

	/// <summary>
	/// 砸某一格上的罐子（铲子走这条）
	/// </summary>
	public bool break_at_cell(int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:247");
	}

	/// <summary>
	/// 抡锤砸一只罐子（同一时刻只允许一把锤子）
	///
	/// 不 await：罐子自己用 Tween 排开罐时序，砸开后 `_on_pot_opened()` 里复位锤子状态。
	/// </summary>
	public bool break_pot(ScaryPot pot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:259");
	}

	public void _on_pot_opened(ScaryPot pot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:269");
	}

	/// <summary>
	/// 阳光罐：冒出 1~3 颗阳光（原版 `ScaryPotterOpenPot()` 的 `SCARYPOT_SUN` 分支）
	///
	/// 原版落点是格子左上角，第 i 颗往右偏 15；宿主给太阳根节点（60x60 的中心）再补偏移。
	/// </summary>
	public void _spawn_pot_suns(ScaryPot pot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:289");
	}

	/// <summary>
	/// 罐子里开出僵尸：放在罐子那一格（原版 `ScaryPotterOpenZombiePot()` 用格子左边当 x）
	/// </summary>
	public void _spawn_pot_zombie(ScaryPot pot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:298");
	}

	#endregion

	#region 清场 / 批次

	/// <summary>
	/// 本批是否已清（罐子空 + 无活僵尸）
	/// </summary>
	public bool is_batch_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:313");
	}

	/// <summary>
	/// 清场（原版 `Challenge::PuzzleNextStageClear()`）：罐子、植物、残余僵尸一起收掉
	///
	/// 下一批的戴夫台词排在清场之后、摆新罐之前（原版也是先清再让戴夫开口）。
	/// </summary>
	public void clear_field()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:322");
	}

	/// <summary>
	/// 场上还立着几只罐子（HUD / 探针用）
	/// </summary>
	public int get_pot_count()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:335");
	}

	public void _on_zombie_gone(Zombie _zombie = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:343");
	}

	/// <summary>
	/// 小丑僵尸炸开：炸点 3×3 内的罐子一起砸开（原版 `Challenge::ScaryPotterJackExplode()`）
	///
	/// 连锁也走这一条：炸开的罐子里再冒出小丑 → 再炸 → 再把周围的罐子掀开。
	/// 这里不走锤子（`break_pot()` 有「同一时刻只允许一把锤子」），直接 `open()`。
	/// </summary>
	public void _on_jackbox_exploded(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:351");
	}

	public void _check_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:368");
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
	public void run_battle(GodotArray _batches = null, GodotArray dialogs = null, bool endless = false)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:392");
	}

	/// <summary>
	/// 无尽：一轮一轮打（原版 `FadeOutLevel()` → `mNextSurvivalStageCounter` 那段）
	///
	/// 每轮清完：记轮数（`BattleLevel.on_pot_round_cleared()`）→ 清场（植物 / 僵尸 / 地上种子包）
	/// → 喊「挑战更多花瓶！N」→ 按 `BattleLevel.get_pot_stage()` 摆下一轮。
	/// </summary>
	public void _run_endless()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:417");
	}

	/// <summary>
	/// 等这一批清完；失败 / 退出时也立刻返回，别把流程挂死
	/// </summary>
	public void _wait_batch_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:440");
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
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:449");
	}

	/// <summary>
	/// 罐子里开出一株植物：在罐口上方崩一张**可用种子包**（原版 `COIN_USABLE_SEED_PACKET`）
	/// </summary>
	public void _on_seed_packet_dropped(StringName plant_id, Vector2 board_position)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:456");
	}

	/// <summary>
	/// 阳光罐砸开：按原版 `AddCoin(aXPos + 15*i, aYPos, COIN_SUN, COIN_MOTION_FROM_PLANT)` 冒阳光
	/// </summary>
	public void _on_sun_pot_dropped(Vector2 top_left, int count)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:489");
	}

	/// <summary>
	/// 点草坪上的可用种子包：拿在手上
	/// </summary>
	public void _on_packet_clicked(int _index, SeedPacketWidget packet)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:499");
	}

	/// <summary>
	/// 手持「可用种子包」点草坪：空格就能种，不扣阳光、不进冷却
	/// </summary>
	public bool _on_hand_place(HeldItem item, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:526");
	}

	/// <summary>
	/// 操作提示：手里这张可用种子包能种在哪（空格、没罐子、行已铺草皮）
	/// </summary>
	public bool _can_plant_hint(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:547");
	}

	/// <summary>
	/// 换批 / 退出时清掉草坪上还没捡的种子包，手里拿的那张也一起收回
	/// </summary>
	public void clear_packets()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:559");
	}

	#endregion

	#region 宿主引用

	public HandSystem _hand()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:574");
	}

	public SkySunSpawner _sun_spawner()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:578");
	}

	public bool _operation_allowed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:582");
	}

	public Node2D _make_preview(CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot_director.gd:586");
	}

	#endregion
}
