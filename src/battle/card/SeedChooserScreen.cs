using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 选卡界面（原版 `SeedChooserScreen`，实现见
/// `../stabledecompile-master/Lawn/Widget/SeedChooserScreen.cpp`）。
///
/// 战斗流程走到 `choose_card()` 时由 `battle_screen` 叠在 `Overlay` 上：
/// 面板里的候选格（全部已解锁植物，按 `PlantData` 登记顺序）→ 点中的卡飞进顶部卡槽
/// （原版 `SeedBank` 的位置）→ 卡槽填满后「一起摇滚！」亮起 → 确认后本界面滑出。
///
/// 坐标口径：800x600 棋盘坐标（宿主把本控件摆到 `map.get_battle_origin()`），内部照原版常量：
///   · 面板底图 `SeedChooser_Background.png` 465x513 画在 (0,87)（上面 87 是卡槽栏）；
///   · 候选卡 8 列、`x = col * 53 + 22`；行距 70、首行 y = 123；
///   · 卡槽卡位 = `SeedBankWidget.get_packet_x()`、y = 8；
///   · 「一起摇滚！」(154,545) 156x42；菜单木牌 (681,-10) 117x46；图鉴 (560,572) 111x26。
///
/// 与原版的差异见 `docs/模块/选卡界面.md`：没有滚动条（滚轮直接滚候选格）、
/// 没有商店 / 看草坪 / 工具提示；模仿者用「点卡再点目标」代替原版的 `ImitaterDialog` 弹窗。
///
/// **分页**（原版没有）：关卡把候选拆成多页时（`BattleLevel.get_chooser_pages()`），
/// 面板左下角会多出页签，点页签换页；每页各自记滚动位置，已选进卡槽的卡跨页不丢。
/// 调试模组的「测试沙盒」用它把第二页留给僵尸卡（见 `mods/debug_mode/test_sandbox.gd`）。
///
/// 本类只管「从候选里挑出填满卡槽的那几张」，不碰阳光 / 冷却：确认后宿主把结果交给 `SeedBank`。
///
/// 移植自 `src/battle/card/seed_chooser_screen.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SeedChooserScreen : Control
{
	/// <summary>
	/// 确认开打（参数 = 按卡槽顺序排好的 `CardDef`）
	/// </summary>
	[Signal]
	public delegate void confirmedEventHandler(GodotArray cards);

	/// <summary>
	/// 点右上角菜单木牌（暂停菜单由宿主弹）
	/// </summary>
	[Signal]
	public delegate void menu_requestedEventHandler();

	/// <summary>
	/// 点图鉴按钮（图鉴覆盖层由宿主开）
	/// </summary>
	[Signal]
	public delegate void almanac_requestedEventHandler();

	/// <summary>
	/// 单卡场景（`SeedPacketWidget`）
	/// </summary>
	public const string CARD_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	/// <summary>
	/// 空卡位剪影（原版 `IMAGE_SEEDPACKETSILHOUETTE`）
	/// </summary>
	public const string SILHOUETTE_TEXTURE = "res://pak/images/SeedPacketSilhouette.png";

	public const string SFX_TAP = "res://pak/sounds/tap.ogg";

	public const string SFX_BUTTONCLICK = "res://pak/sounds/buttonclick.ogg";

	/// <summary>
	/// 二周目戴夫锁住的卡被点：原版 `SOUND_BUZZER` + 工具提示闪一下
	/// </summary>
	public const string SFX_BUZZER = "res://pak/sounds/buzzer.ogg";

	/// <summary>
	/// 原版候选格：8 列，`x = col * 53 + 22`；行距 70、首行 123
	/// </summary>
	public const int GRID_COLUMNS = 8;

	public const float GRID_COLUMN_STEP = 53.0f;

	public const float GRID_ROW_STEP = 70.0f;

	public static readonly Vector2 GRID_ORIGIN = new Vector2(0.0f, 0.0f);

	/// <summary>
	/// 候选区（`CardView`）在根坐标里的位置与大小（原版裁剪区 443 宽、到 543 止）
	/// </summary>
	public static readonly Vector2 VIEW_POSITION = new Vector2(22.0f, 123.0f);

	public static readonly Vector2 VIEW_SIZE = new Vector2(443.0f, 420.0f);

	/// <summary>
	/// 卡片尺寸（`SEED_PACKET_WIDTH` / `SEED_PACKET_HEIGHT`）
	/// </summary>
	public static readonly Vector2 CARD_SIZE = new Vector2(50.0f, 70.0f);

	/// <summary>
	/// 卡片飞行 / 卡槽内挪位时长（原版 25 tick / 15 tick）
	/// </summary>
	public const float FLY_TIME = 0.25f;

	public const float SHIFT_TIME = 0.15f;

	/// <summary>
	/// 面板滑动时长与屏幕外距离：入场从下方滑上来（原版 `TimeSeedChoserSlideOnStart/End`
	/// 4000 → 4250 tick，`SEED_CHOOSER_OFFSET_Y` = 516 → 0），关闭再滑回去
	/// （`TimeSeedChoserSlideOffStart/End` 4500 → 4750 tick，0 → 516）；
	/// 两条都走 `CURVE_EASE_IN_OUT`。620 比原版 576 多留一点，保证整块面板完全出屏。
	/// </summary>
	public const float SLIDE_TIME = 0.25f;

	public const float SLIDE_OFFSET = 620.0f;

	/// <summary>
	/// 入场时菜单木牌从屏幕上方落到原位（原版 `-50 + WIDESCREEN_OFFSETY` = -110 → -10）
	/// </summary>
	public const float MENU_DROP = 100.0f;

	/// <summary>
	/// 滚轮一格滚多少像素
	/// </summary>
	public const float SCROLL_STEP = 70.0f;

	/// <summary>
	/// 页签（多页时才建）：面板左下角 `(8, 550)` 起横排，每格 56x26 —— 正好塞在
	/// 「一起摇滚！」(x 154 起) 左边的空位里；最多放两页，再多会与开打按钮重叠（只告警）
	/// </summary>
	public static readonly Vector2 PAGE_BAR_POSITION = new Vector2(8.0f, 550.0f);

	public static readonly Vector2 PAGE_TAB_SIZE = new Vector2(56.0f, 26.0f);

	/// <summary>
	/// 「一起摇滚！」字色（可用 = 原版黄字；不可用 = 原版 64,64,64）
	/// </summary>
	public static readonly Color READY_TEXT_COLOR = new Color(1.0f, 0.92f, 0.35f, 1.0f);

	public static readonly Color DISABLED_TEXT_COLOR = new Color(0.25f, 0.25f, 0.25f, 1.0f);

	public enum State
	{
		IN_CHOOSER,
		IN_BANK,
	}

	/// <summary>
	/// 候选卡（顺序 = 卡片登记顺序，`_pages` 按页拼起来）
	/// </summary>
	private Godot.Collections.Array<CardDef> _candidates = new Godot.Collections.Array<CardDef> {  };

	/// <summary>
	/// 本次打开的候选分页（每页 `{title: String, cards: Array[CardDef]}`）；只有一页时不建页签
	/// </summary>
	private Godot.Collections.Array<GodotDictionary> _pages = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 每页第一张卡在 `_candidates` 里的下标（与 `_pages` 对齐）
	/// </summary>
	private Godot.Collections.Array<int> _page_starts = new Godot.Collections.Array<int> {  };

	/// <summary>
	/// 当前页（0 起）
	/// </summary>
	private int _page = 0;

	/// <summary>
	/// 每页自己的滚动偏移（翻页回来还停在原处）
	/// </summary>
	private Godot.Collections.Array<float> _page_scroll = new Godot.Collections.Array<float> {  };

	/// <summary>
	/// 页签条的父容器（只有多页时才建）
	/// </summary>
	private HBoxContainer _page_bar = null;

	/// <summary>
	/// 每张候选的控件（下标与 `_candidates` 一致）
	/// </summary>
	private Godot.Collections.Array<SeedPacketWidget> _candidate_widgets = new Godot.Collections.Array<SeedPacketWidget> {  };

	/// <summary>
	/// 候选格上「已经被选走」留下的暗版卡（原版 `DrawSeedPacket(..., theGrayness = 55, ...)`）；
	/// 惰性创建：只给真正被选走的那几张建，下标与 `_candidates` 一致（没建 = null）
	/// </summary>
	private Godot.Collections.Array<SeedPacketWidget> _grid_ghosts = new Godot.Collections.Array<SeedPacketWidget> {  };

	/// <summary>
	/// 卡槽每格底下的剪影（槽空着时露出来）
	/// </summary>
	private Godot.Collections.Array<TextureRect> _bank_shadows = new Godot.Collections.Array<TextureRect> {  };

	/// <summary>
	/// 卡槽每格放着哪张候选（-1 = 空）
	/// </summary>
	private Godot.Collections.Array<int> _bank_indices = new Godot.Collections.Array<int> {  };

	/// <summary>
	/// 被锁住的卡槽格（二周目戴夫代挑的卡；原版 `ChosenSeed.mCrazyDavePicked`）
	/// </summary>
	private Godot.Collections.Array<int> _locked_slots = new Godot.Collections.Array<int> {  };

	/// <summary>
	/// 每张候选当前在哪（`State`）
	/// </summary>
	private Godot.Collections.Array<int> _states = new Godot.Collections.Array<int> {  };

	/// <summary>
	/// 正在飞的卡数量（&gt;0 时「一起摇滚」保持禁用；单张卡飞行中不响应点击）
	/// </summary>
	private int _animating = 0;

	/// <summary>
	/// 本次打开是否已经确认
	/// </summary>
	private bool _confirmed = false;

	/// <summary>
	/// 入场滑动中（原版滑入段 `mMouseVisible = false`，到位才 `StartSeedChooser()`）
	/// </summary>
	private bool _opening = false;

	/// <summary>
	/// 模仿者候选卡的下标（-1 = 本关候选里没有它）
	/// </summary>
	private int _imitater_index = -1;

	/// <summary>
	/// 模仿者还没被选走时的原始卡（退回候选时要还原成这张）
	/// </summary>
	private CardDef _imitater_original = null;

	/// <summary>
	/// 模仿者已经定下的模仿对象（候选下标；-1 = 还没定）
	/// </summary>
	private int _imitater_source = -1;

	/// <summary>
	/// 正在等玩家点「要被模仿的那张卡」（原版 `ImitaterDialog` 的选种子态）
	/// </summary>
	private bool _imitater_picking = false;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:132");
	}

	/// <summary>
	/// 装配：候选卡 + 卡槽格数 + 预选卡（固定卡组关卡）+ 前几格锁住（二周目戴夫代挑）；
	/// 返回 false = 这张表没法选
	///
	/// [param locked_count] 把 `preselected` 的前 N 张锁进卡槽 0..N-1：点不回去（原版
	/// `CrazyDavePicked`，点一下只播 `SOUND_BUZZER`）。固定卡组 / 生存旗间重选传 0。
	/// </summary>
	public bool setup(Godot.Collections.Array<CardDef> candidates, int slot_count, Godot.Collections.Array<CardDef> preselected, int locked_count = 0)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:149");
	}

	/// <summary>
	/// 装配（分页版）：[param pages] 每页 `{title: String, cards: Array[CardDef]}`，空页会被跳过
	///
	/// 单页的调用走 [method setup] 即可（不画页签）；多页时左下角出现页签，点一下就换页。
	/// 卡槽下标 / 已选状态都按**全局候选顺序**记，翻页不影响已选进卡槽的卡。
	/// </summary>
	public bool setup_pages(GodotArray pages, int slot_count, Godot.Collections.Array<CardDef> preselected, int locked_count = 0)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:158");
	}

	/// <summary>
	/// 打开时面板从屏幕下方滑上来（宿主 `setup()` 之后、等 `confirmed` 之前 await）
	///
	/// 照原版 `CutScene::AnimateBoard()` 的滑入段（4000 → 4250 tick，`SEED_CHOOSER_OFFSET_Y` = 516 → 0）：
	/// 面板本体往上走，菜单木牌同时从屏幕上方（-110）落到 -10。卡槽里的种子包在原版按棋盘坐标画
	/// （`SeedChooserScreen::Draw()` 只把面板位移减掉），所以卡槽层也做反向补间钉在原位。
	/// 滑到位前不接点卡 / 确认（原版 `mMouseVisible = false`，到 `StartSeedChooser()` 才放开）。
	/// </summary>
	public void play_open()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:211");
	}

	/// <summary>
	/// 确认后滑出屏幕（宿主 await 完再销毁本节点）
	///
	/// 照原版 `CutScene::AnimateBoard()` 的滑落段（4500 → 4750 tick）：**只有面板本体**往下走。
	/// 菜单木牌与卡槽里的种子包在原版是换算成棋盘坐标再画的（`SeedChooserScreen::Draw()`：
	/// `mMenuButton-&gt;Draw(&amp;aBoardFrameG)`、`SEED_IN_BANK` 的卡 `aPosX -= mX - mWideScreenOffsetX`），
	/// 所以它们停在原位、不跟着面板下滑 —— 跟着滑会与 HUD 上同样的木牌 / 卡槽位重叠成两份。
	/// 这里用同一条曲线反向补间这两个子层，等于把它们钉在棋盘坐标上。
	///
	/// 返回补间本体而不是它的 `finished` 信号：原版这一段与镜头左移同拍（4500 tick）起、并行播，
	/// 宿主需要「起滑出」但不必立刻等它。而 `Tween` 一跑完就被场景树回收，只存信号的话晚一步
	/// await 会报 `Parameter "obj" is null` —— 留着本体，调用点才能先 `is_valid() / is_running()`
	/// 判断再决定等不等（见 `battle_screen.gd` 的 `_await_tween()`）。
	/// </summary>
	public Tween play_close()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:243");
	}

	#region 建界面

	/// <summary>
	/// 候选格：每张卡一个控件；被选走后原位留一张暗版卡（见 `_show_grid_ghost()`）
	/// </summary>
	public void _build_grid()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:264");
	}

	/// <summary>
	/// 卡槽空位的剪影（原版 `DrawImage(IMAGE_SEEDPACKETSILHOUETTE, ...)`）
	/// </summary>
	public void _build_bank_slots(int slots)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:280");
	}

	/// <summary>
	/// 页签（只有多页时才建）：面板左下角横排一格一页，按下的那格就是当前页
	///
	/// 位置固定 `(8, 550)`：左边空位在「一起摇滚！」(x = 154) 之前，两页正好放得下；
	/// 三页以上会压到开打按钮上（原始设计只考虑两页），这里只记一条 warn。
	/// </summary>
	public void _build_page_bar()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:296");
	}

	/// <summary>
	/// 页签的按下态 = 当前页（`set_pressed_no_signal` 不触发 `pressed`）
	/// </summary>
	public void _refresh_page_bar()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:326");
	}

	/// <summary>
	/// 换页：重新摆候选（别的页的卡藏起来）、补卡面、刷页签
	/// </summary>
	public void _set_page(int page)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:336");
	}

	public void _on_page_tab_pressed(int page)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:345");
	}

	/// <summary>
	/// 固定卡组 / 二周目戴夫代挑：把预设卡直接摆进卡槽（不播飞入动画）
	///
	/// 前 `locked_count` 张落进的槽记成锁定槽：点不回去（原版 `CrazyDavePicked`）。
	/// </summary>
	public void _apply_preselected(Godot.Collections.Array<CardDef> preselected, int locked_count = 0)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:359");
	}

	public int _find_candidate_index(StringName card_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:386");
	}

	/// <summary>
	/// 候选格原位留一张暗版卡（原版 `DrawSeedPacket(grayness = 55)`）：
	/// 整卡压暗、不挡点击；同一张卡反复选中 / 退回只建一次
	/// </summary>
	public void _show_grid_ghost(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:395");
	}

	public void _hide_grid_ghost(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:408");
	}

	/// <summary>
	/// 暗版卡惰性创建（一屏几十张候选卡，只有被选走的才建）
	/// </summary>
	public SeedPacketWidget _get_grid_ghost(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:417");
	}

	#endregion

	#region 布局

	/// <summary>
	/// 某一页第一张卡在 `_candidates` 里的下标
	/// </summary>
	public int _page_start(int page)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:440");
	}

	/// <summary>
	/// 某一页有多少张卡
	/// </summary>
	public int _page_size(int page)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:447");
	}

	/// <summary>
	/// 某个候选下标落在哪一页（`_page_starts` 是递增的）
	/// </summary>
	public int _page_of(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:455");
	}

	/// <summary>
	/// 某一页的滚动偏移（没建过 / 越界 = 0）
	/// </summary>
	public float _page_scroll_value(int page)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:463");
	}

	/// <summary>
	/// 候选卡在 `CardView` 里的位置：`x = col * 53`、`y = row * 70 - 本页滚动偏移`
	///
	/// 列 / 行按**本页第一张卡**算（`local`），否则第二页会接着第一页的行继续往下排。
	/// </summary>
	public Vector2 _grid_position(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:472");
	}

	/// <summary>
	/// 卡槽卡位（根坐标）：与 HUD 的 `SeedBankWidget` 同一套 x，y 固定 8
	/// </summary>
	public Vector2 _bank_position(int slot)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:482");
	}

	/// <summary>
	/// 把候选卡 / 暗版卡摆回当前位置：**只摆当前页**，别的页整张藏起来
	///
	/// 已进卡槽的卡在 `_bank_layer` 上，任何页都看得见（不归这里管）。
	/// </summary>
	public void _apply_grid_layout()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:489");
	}

	/// <summary>
	/// 滚动上限：本页内容高度 - 可视高度（本页候选不足一屏就是 0）
	/// </summary>
	public float _max_scroll()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:512");
	}

	public void _scroll_by(float amount)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:517");
	}

	/// <summary>
	/// 只给落在可视区里的候选建卡面植物（延迟装配，见 `SeedPacketWidget.setup()`）
	/// </summary>
	public void _update_thumbnails()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:530");
	}

	/// <summary>
	/// 两个父层相对本控件的位移（候选区在 `CardView` 里，卡槽层就贴在根上）
	/// </summary>
	public Vector2 _layer_origin(Node layer)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:541");
	}

	#endregion

	#region 选卡交互

	public void _on_card_clicked(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:550");
	}

	/// <summary>
	/// 模仿者挑模仿对象：点谁就复制谁（原版 `ImitaterDialog` 里点种子）
	///
	/// 规则照原版：不能模仿模仿者自己；被模仿的那张**已经进卡槽也照样能选**
	/// （模仿者的意义就是带两张同样的卡）；原版 `ImitaterDialog` 的循环只到
	/// `SEED_GATLINGPEA`（**紫卡不能模仿**），这里按 `CardDef.is_upgrade()` 拦；
	/// 卡槽满了点谁都不动（原版 `ClickedSeedInChooser()` 的 `mSeedsInBank` 检查）。
	/// </summary>
	public void _on_imitater_target_clicked(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:585");
	}

	/// <summary>
	/// 候选 → 卡槽：补到第一个空位（原版 `mSeedsInBank` 顺序）
	/// </summary>
	public void _place_in_bank(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:612");
	}

	/// <summary>
	/// 卡槽 → 候选：抽走这一格，后面的卡往前补（原版 `ClickedSeedInBank`）
	/// </summary>
	public void _return_to_chooser(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:629");
	}

	/// <summary>
	/// 抽走一张后，后面的卡往前挪一格
	/// </summary>
	public void _shift_bank_cards()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:660");
	}

	/// <summary>
	/// 空卡槽上的剪影：槽空着才显示
	/// </summary>
	public void _update_bank_shadows()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:675");
	}

	/// <summary>
	/// 卡从当前父层飞到目标父层（先换成根坐标，再补间到目标根坐标）
	/// </summary>
	public void _fly(Control widget, Control target_layer, Vector2 target_local, float duration)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:681");
	}

	public int _count_in_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:702");
	}

	/// <summary>
	/// 卡槽填满（没有空格）才让开打；原版还要等所有飞行动画落地
	///
	/// 按钮字色照原版 `EnableStartButton()`：可用 = 黄字亮色；不可用 = `Color(64, 64, 64)`。
	/// </summary>
	public void _refresh_start_button()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:713");
	}

	public void _on_start_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:723");
	}

	public void _on_menu_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:733");
	}

	public void _on_almanac_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:738");
	}

	public void _on_start_hover(bool hover)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:743");
	}

	public void _on_menu_hover(bool hover)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:747");
	}

	/// <summary>
	/// 滚轮在候选区里滚动（`_input` 里判位置：按钮不吃滚轮，`_gui_input` 会被子控件截住）
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:753");
	}

	public void _play_sfx(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_chooser_screen.gd:766");
	}

	#endregion
}
