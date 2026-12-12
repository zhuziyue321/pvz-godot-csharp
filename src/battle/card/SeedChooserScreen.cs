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
	/// 点图鉴按钮 / 右键卡面（参数为要直接翻到的植物 id，空串 = 索引页；图鉴覆盖层由宿主开）
	/// </summary>
	[Signal]
	public delegate void almanac_requestedEventHandler(StringName plant_id);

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

	private Control _card_view = null;
	private Control _shadow_layer = null;
	private Control _candidate_layer = null;
	private Control _bank_layer = null;
	private Control _bank_slot_layer = null;
	private Control _flying_layer = null;
	private TextureButton _start_button = null;
	private Label _start_label = null;
	private TextureRect _start_glow = null;
	private Control _menu_button = null;
	private Button _menu_click = null;
	private Label _menu_label = null;
	private TextureButton _almanac_button = null;

	/// <summary>「用上次的卡」按钮（`_build_reuse_button()` 建，设置关着 / 没记录时藏着）</summary>
	private Button _reuse_button = null;

	/// <summary>上一场开战的卡组（每项 `{id, imitater_target}`，宿主从当前用户档取来）</summary>
	private GodotArray _last_cards = new();

	/// <summary>
	/// 选卡界面在 `MenuButton` 之外还要贴棋盘右沿的按钮：图鉴（原版 560..671，棋盘宽 800 → 右沿间隔 129）
	/// </summary>
	public const float ALMANAC_RIGHT_INSET = 129.0f;

	/// <summary>
	/// 图鉴按钮宽（原版 111）
	/// </summary>
	public const float ALMANAC_WIDTH = 111.0f;

	/// <summary>
	/// 「用上次的卡」按钮（设置 `reuse_last_cards` 打开且本用户有上一场记录时才画）：
	/// 贴在「一起摇滚！」(154..310) 右侧同高，右沿留 7 px 不越出面板底图（465）
	/// </summary>
	public static readonly Vector2 REUSE_BUTTON_POSITION = new Vector2(318.0f, 545.0f);

	public static readonly Vector2 REUSE_BUTTON_SIZE = new Vector2(140.0f, 42.0f);

	public override void _Ready()
	{
		_card_view = GetNode<Control>("CardView");
		_shadow_layer = GetNode<Control>("CardView/Shadows");
		_candidate_layer = GetNode<Control>("CardView/Candidates");
		_bank_layer = GetNode<Control>("BankLayer");
		_bank_slot_layer = GetNode<Control>("BankLayer/Slots");
		_flying_layer = GetNode<Control>("FlyingLayer");
		_start_button = GetNode<TextureButton>("StartButton");
		_start_label = GetNode<Label>("StartButton/Label");
		_start_glow = GetNode<TextureRect>("StartButton/Glow");
		_menu_button = GetNode<Control>("MenuButton");
		_menu_click = GetNode<Button>("MenuButton/Click");
		_menu_label = GetNode<Label>("MenuButton/Label");
		_almanac_button = GetNode<TextureButton>("AlmanacButton");

		_start_button.Pressed += _on_start_pressed;
		_start_button.MouseEntered += () => _on_start_hover(true);
		_start_button.MouseExited += () => _on_start_hover(false);
		_menu_click.Pressed += _on_menu_pressed;
		_menu_click.MouseEntered += () => _on_menu_hover(true);
		_menu_click.MouseExited += () => _on_menu_hover(false);
		_almanac_button.Pressed += _on_almanac_pressed;
		_start_glow.Hide();
		_build_reuse_button();
		// 设置面板能从暂停菜单盖进来，开关跟着走（切页 / 改值都重刷一次可见性）
		if (GameplaySettings.Instance != null)
		{
			GameplaySettings.Instance.Changed += _on_gameplay_setting_changed;
		}
		_refresh_start_button();
	}

	/// <summary>
	/// 装配：候选卡 + 卡槽格数 + 预选卡（固定卡组关卡）+ 前几格锁住（二周目戴夫代挑）；
	/// 返回 false = 这张表没法选
	///
	/// [param locked_count] 把 `preselected` 的前 N 张锁进卡槽 0..N-1：点不回去（原版
	/// `CrazyDavePicked`，点一下只播 `SOUND_BUZZER`）。固定卡组 / 生存旗间重选传 0。
	/// </summary>
	public bool setup(Godot.Collections.Array<CardDef> candidates, int slot_count,
		Godot.Collections.Array<CardDef> preselected, int locked_count = 0)
	{
		var page = new GodotDictionary { { "title", "" }, { "cards", candidates } };
		var pages = new GodotArray { page };
		return setup_pages(pages, slot_count, preselected, locked_count);
	}

	/// <summary>
	/// 装配（分页版）：[param pages] 每页 `{title: String, cards: Array[CardDef]}`，空页会被跳过
	///
	/// 单页的调用走 [method setup] 即可（不画页签）；多页时左下角出现页签，点一下就换页。
	/// 卡槽下标 / 已选状态都按**全局候选顺序**记，翻页不影响已选进卡槽的卡。
	/// </summary>
	public bool setup_pages(GodotArray pages, int slot_count,
		Godot.Collections.Array<CardDef> preselected, int locked_count = 0)
	{
		_pages.Clear();
		_page_starts.Clear();
		_candidates.Clear();
		_page = 0;
		foreach (var page_variant in pages)
		{
			if (!page_variant.VariantType.Equals(Variant.Type.Dictionary))
			{
				continue;
			}
			var entry = page_variant.AsGodotDictionary();
			var cards = new Godot.Collections.Array<CardDef>();
			if (entry.ContainsKey("cards"))
			{
				foreach (var card_variant in entry["cards"].AsGodotArray())
				{
					if (card_variant.Obj is CardDef card)
					{
						cards.Add(card);
					}
				}
			}
			if (cards.Count == 0)
			{
				continue;
			}
			_page_starts.Add(_candidates.Count);
			_pages.Add(new GodotDictionary
			{
				{ "title", entry.ContainsKey("title") ? entry["title"].AsString() : "" },
				{ "cards", cards },
			});
			foreach (var card in cards)
			{
				_candidates.Add(card);
			}
		}
		_page_scroll.Clear();
		_page_scroll.Resize(_pages.Count);
		_page_scroll.Fill(0.0f);
		if (_candidates.Count == 0)
		{
			Log.Warn("选卡界面：候选卡为空，界面没有内容");
			return false;
		}
		_imitater_index = _find_candidate_index("pvz:imitater");
		_imitater_original = _imitater_index >= 0 ? _candidates[_imitater_index] : null;
		_imitater_source = -1;
		_imitater_picking = false;
		_locked_slots.Clear();
		var slots = Mathf.Clamp(slot_count, 1, 10);
		_bank_indices.Resize(slots);
		_bank_indices.Fill(-1);
		_states.Resize(_candidates.Count);
		_states.Fill((int)State.IN_CHOOSER);
		_build_grid();
		_build_bank_slots(slots);
		_build_page_bar();
		_apply_preselected(preselected, Mathf.Clamp(locked_count, 0, slots));
		_apply_grid_layout();
		_update_thumbnails();
		_refresh_start_button();
		Log.Info($"选卡界面：就绪（候选 {_candidates.Count} 张 / {_pages.Count} 页 / 卡槽 {slots} 格 / " +
			$"预选 {_count_in_bank()} 张 / 锁 {_locked_slots.Count} 格）");
		return true;
	}

	/// <summary>
	/// 摆位：整块面板与菜单 / 图鉴都按**棋盘坐标**摆（面板左上角 = 棋盘左上角）
	///
	/// 卡槽格与 `SeedBankWidget` 用同一套 x，菜单 / 图鉴贴棋盘右沿（800 宽往回缩），
	/// 棋盘本身在视口里居中，所以宽屏下整块面板跟着草坪走、不再贴屏幕边缘。
	/// </summary>
	/// <param name="origin">棋盘左上角在视口里的位置</param>
	public void place_at(Vector2 origin)
	{
		Position = origin;
		var right = BattleHud.BOARD_SIZE.X;
		if (_menu_button != null)
		{
			_menu_button.Position = new Vector2(
				right - BattleHud.MENU_RIGHT_INSET - BattleHud.MENU_WIDTH, _menu_button.Position.Y);
		}
		if (_almanac_button != null)
		{
			_almanac_button.Position = new Vector2(
				right - ALMANAC_RIGHT_INSET - ALMANAC_WIDTH, _almanac_button.Position.Y);
		}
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
		_opening = true;
		var target_y = Position.Y;
		Position = new Vector2(Position.X, target_y + SLIDE_OFFSET);
		_menu_button.Position = new Vector2(_menu_button.Position.X,
			_menu_button.Position.Y - SLIDE_OFFSET - MENU_DROP);
		_bank_layer.Position = new Vector2(_bank_layer.Position.X, _bank_layer.Position.Y - SLIDE_OFFSET);
		var tween = CreateTween().SetParallel(true);
		// 三条补间同一条曲线：面板 -620，木牌 +720（多 100 从上方落下），卡槽层 +620（钉住）
		tween.TweenProperty(this, "position:y", target_y, SLIDE_TIME)
			.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.TweenProperty(_menu_button, "position:y",
			_menu_button.Position.Y + SLIDE_OFFSET + MENU_DROP, SLIDE_TIME)
			.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.TweenProperty(_bank_layer, "position:y",
			_bank_layer.Position.Y + SLIDE_OFFSET, SLIDE_TIME)
			.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.Finished += () => _opening = false;
	}

	/// <summary>
	/// 确认后滑出屏幕（宿主 await 完再销毁本节点）
	///
	/// 照原版 `CutScene::AnimateBoard()` 的滑落段（4500 → 4750 tick）：**只有面板本体**往下走。
	/// 菜单木牌与卡槽里的种子包在原版是换算成棋盘坐标再画的（`SeedChooserScreen::Draw()`：
	/// `mMenuButton->Draw(&aBoardFrameG)`、`SEED_IN_BANK` 的卡 `aPosX -= mX - mWideScreenOffsetX`），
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
		_confirmed = true;
		_start_button.Disabled = true;
		_start_glow.Hide();
		_menu_click.Disabled = true;
		_almanac_button.Disabled = true;
		if (_reuse_button != null)
		{
			_reuse_button.Disabled = true;
			_reuse_button.Hide();
		}
		var tween = CreateTween().SetParallel(true);
		// 三条补间同一条曲线：面板往下 +620，木牌与卡槽层各自 -620，抵消成「留在棋盘坐标上」
		tween.TweenProperty(this, "position:y", Position.Y + SLIDE_OFFSET, SLIDE_TIME)
			.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.TweenProperty(_menu_button, "position:y",
			_menu_button.Position.Y - SLIDE_OFFSET, SLIDE_TIME)
			.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.TweenProperty(_bank_layer, "position:y",
			_bank_layer.Position.Y - SLIDE_OFFSET, SLIDE_TIME)
			.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		return tween;
	}

	#region 建界面

	/// <summary>
	/// 候选格：每张卡一个控件；被选走后原位留一张暗版卡（见 `_show_grid_ghost()`）
	/// </summary>
	public void _build_grid()
	{
		_grid_ghosts.Resize(_candidates.Count);
		for (var i = 0; i < _candidates.Count; i++)
		{
			var widget = AssetRegistry.instantiate(CARD_SCENE) as SeedPacketWidget;
			if (widget == null)
			{
				Log.Error($"选卡界面：第 {i} 张卡的卡面场景建不起来");
				continue;
			}
			_candidate_layer.AddChild(widget);
			// 卡面植物延迟到进可视区再建：一次开几十张卡，全建会卡一下
			widget.setup(i, _candidates[i], true);
			widget.set_chooser_mode();
			widget.clicked += _on_card_clicked;
			// 右键卡面：原版直接翻到这株植物的图鉴页
			widget.alt_clicked += _on_card_alt_clicked;
			_candidate_widgets.Add(widget);
		}
	}

	/// <summary>
	/// 卡槽空位的剪影（原版 `DrawImage(IMAGE_SEEDPACKETSILHOUETTE, ...)`）
	/// </summary>
	public void _build_bank_slots(int slots)
	{
		for (var i = 0; i < slots; i++)
		{
			var shadow = new TextureRect
			{
				Name = $"Slot{i}",
				Texture = AssetRegistry.get_texture(SILHOUETTE_TEXTURE),
				Size = CARD_SIZE,
				Position = _bank_position(i),
				MouseFilter = Control.MouseFilterEnum.Ignore,
			};
			_bank_slot_layer.AddChild(shadow);
			_bank_shadows.Add(shadow);
		}
	}

	/// <summary>
	/// 页签（只有多页时才建）：面板左下角横排一格一页，按下的那格就是当前页
	///
	/// 位置固定 `(8, 550)`：左边空位在「一起摇滚！」(x = 154) 之前，两页正好放得下；
	/// 三页以上会压到开打按钮上（原始设计只考虑两页），这里只记一条 warn。
	/// </summary>
	public void _build_page_bar()
	{
		if (_pages.Count <= 1)
		{
			return;
		}
		if (_pages.Count > 2)
		{
			Log.Warn($"选卡界面：候选有 {_pages.Count} 页，页签会与开打按钮重叠（面板左下角只留了两格）");
		}
		_page_bar = new HBoxContainer
		{
			Name = "PageTabs",
			Position = PAGE_BAR_POSITION,
		};
		_page_bar.AddThemeConstantOverride("separation", 6);
		AddChild(_page_bar);
		for (var i = 0; i < _pages.Count; i++)
		{
			var title = _pages[i].ContainsKey("title") ? _pages[i]["title"].AsString() : "";
			if (string.IsNullOrEmpty(title))
			{
				title = $"第 {i + 1} 页";
			}
			var button = UiStyle.make_button(title);
			button.ToggleMode = true;
			button.FocusMode = Control.FocusModeEnum.None;
			button.CustomMinimumSize = PAGE_TAB_SIZE;
			button.Size = PAGE_TAB_SIZE;
			button.AddThemeFontSizeOverride("font_size", 14);
			// 开关型按钮还吃 `hover_pressed`：不补的话鼠标停在当前页会掉回引擎默认灰底
			button.AddThemeStyleboxOverride("hover_pressed",
				UiStyle.button_box(UiStyle.BUTTON_BG_PRESSED));
			var page_index = i;
			button.Pressed += () => _on_page_tab_pressed(page_index);
			_page_bar.AddChild(button);
		}
		_refresh_page_bar();
	}

	/// <summary>
	/// 页签的按下态 = 当前页（`set_pressed_no_signal` 不触发 `pressed`）
	/// </summary>
	public void _refresh_page_bar()
	{
		if (_page_bar == null)
		{
			return;
		}
		for (var i = 0; i < _page_bar.GetChildCount(); i++)
		{
			if (_page_bar.GetChild(i) is Button button)
			{
				button.SetPressedNoSignal(i == _page);
			}
		}
	}

	/// <summary>
	/// 「用上次的卡」按钮（本作扩展，原版没有）：位置贴在「一起摇滚！」右侧，
	/// 面板滑入 / 滑出时跟着面板本体走；默认藏着，由 `_refresh_reuse_button()` 决定露不露
	/// </summary>
	public void _build_reuse_button()
	{
		_reuse_button = UiStyle.make_button("用上次的卡");
		_reuse_button.Name = "ReuseButton";
		_reuse_button.CustomMinimumSize = REUSE_BUTTON_SIZE;
		_reuse_button.Size = REUSE_BUTTON_SIZE;
		_reuse_button.Position = REUSE_BUTTON_POSITION;
		_reuse_button.TooltipText = "把上一场开战时选的卡组填进卡槽";
		_reuse_button.Pressed += _on_reuse_last_pressed;
		AddChild(_reuse_button);
		_refresh_reuse_button();
	}

	/// <summary>
	/// 交来「上一场开战的卡组」（宿主在 `setup_pages()` 之后从当前用户档取；空表 = 没有记录）
	/// </summary>
	public void set_last_cards(GodotArray cards)
	{
		_last_cards = cards != null ? cards.Duplicate() : new GodotArray();
		_refresh_reuse_button();
	}

	/// <summary>
	/// 设置打开就露出按钮；还没有上一场记录时置灰（点不动），打过一场可选卡的关之后才有得套
	/// </summary>
	private void _refresh_reuse_button()
	{
		if (_reuse_button == null)
		{
			return;
		}
		var shown = GameplaySettings.Instance != null && GameplaySettings.Instance.is_reuse_last_cards();
		_reuse_button.Visible = shown && !_confirmed;
		_reuse_button.Disabled = _last_cards.Count == 0;
	}

	private void _on_gameplay_setting_changed(StringName key, bool value)
	{
		if (key == GameplaySettings.KEY_REUSE_LAST_CARDS)
		{
			_refresh_reuse_button();
		}
	}

	/// <summary>
	/// 换页：重新摆候选（别的页的卡藏起来）、补卡面、刷页签
	/// </summary>
	public void _set_page(int page)
	{
		if (page < 0 || page >= _pages.Count || page == _page)
		{
			return;
		}
		_page = page;
		_apply_grid_layout();
		_update_thumbnails();
		_refresh_page_bar();
	}

	public void _on_page_tab_pressed(int page)
	{
		if (_confirmed || _opening)
		{
			return;
		}
		if (page == _page)
		{
			// 点了当前页：开关态被按下动作切掉了，摆回来
			_refresh_page_bar();
			return;
		}
		_play_sfx(SFX_TAP);
		_set_page(page);
	}

	/// <summary>
	/// 固定卡组 / 二周目戴夫代挑：把预设卡直接摆进卡槽（不播飞入动画）
	///
	/// 前 `locked_count` 张落进的槽记成锁定槽：点不回去（原版 `CrazyDavePicked`）。
	/// </summary>
	public void _apply_preselected(Godot.Collections.Array<CardDef> preselected, int locked_count = 0)
	{
		var placed = 0;
		foreach (var card in preselected)
		{
			if (card == null)
			{
				continue;
			}
			var index = _find_candidate_index(card.id);
			if (index < 0 || _states[index] == (int)State.IN_BANK)
			{
				continue;
			}
			var slot = _bank_indices.IndexOf(-1);
			if (slot < 0)
			{
				break;
			}
			_bank_indices[slot] = index;
			_states[index] = (int)State.IN_BANK;
			if (placed < locked_count)
			{
				_locked_slots.Add(slot);
			}
			placed += 1;
			var widget = index < _candidate_widgets.Count ? _candidate_widgets[index] : null;
			if (widget != null)
			{
				widget.Reparent(_bank_layer, false);
				widget.Position = _bank_position(slot);
				widget.ensure_thumbnail();
			}
		}
		_update_bank_shadows();
		for (var i = 0; i < _states.Count; i++)
		{
			if (_states[i] == (int)State.IN_BANK)
			{
				_show_grid_ghost(i);
			}
		}
	}

	public int _find_candidate_index(StringName card_id)
	{
		for (var i = 0; i < _candidates.Count; i++)
		{
			if (_candidates[i].id == card_id)
			{
				return i;
			}
		}
		return -1;
	}

	/// <summary>
	/// 候选格原位留一张暗版卡（原版 `DrawSeedPacket(grayness = 55)`）：
	/// 整卡压暗、不挡点击；同一张卡反复选中 / 退回只建一次
	/// </summary>
	public void _show_grid_ghost(int index)
	{
		var ghost = _get_grid_ghost(index);
		if (ghost == null)
		{
			return;
		}
		// 模仿者换过模仿对象后，原地那张暗版卡也要跟着换（卡面 + 价格）
		if (ghost.card != _candidates[index])
		{
			ghost.apply_card(_candidates[index]);
		}
		ghost.Position = _grid_position(index);
		ghost.ensure_thumbnail();
		// 这张卡在别的页上：暗版卡先藏着，翻过去由 `_apply_grid_layout()` 放出来
		ghost.Visible = _page_of(index) == _page;
	}

	public void _hide_grid_ghost(int index)
	{
		if (index < 0 || index >= _grid_ghosts.Count)
		{
			return;
		}
		var ghost = _grid_ghosts[index];
		if (ghost != null)
		{
			ghost.Visible = false;
		}
	}

	/// <summary>
	/// 暗版卡惰性创建（一屏几十张候选卡，只有被选走的才建）
	/// </summary>
	public SeedPacketWidget _get_grid_ghost(int index)
	{
		if (index < 0 || index >= _candidates.Count)
		{
			return null;
		}
		if (_grid_ghosts.Count < _candidates.Count)
		{
			_grid_ghosts.Resize(_candidates.Count);
		}
		if (_grid_ghosts[index] != null)
		{
			return _grid_ghosts[index];
		}
		var ghost = AssetRegistry.instantiate(CARD_SCENE) as SeedPacketWidget;
		if (ghost == null)
		{
			Log.Error($"选卡界面：第 {index} 张卡的暗版卡建不起来");
			return null;
		}
		_shadow_layer.AddChild(ghost);
		ghost.Name = $"Ghost{index}";
		ghost.setup(index, _candidates[index], true);
		ghost.set_ghost_mode();
		ghost.Position = _grid_position(index);
		_grid_ghosts[index] = ghost;
		return ghost;
	}

	#endregion

	#region 布局

	/// <summary>
	/// 某一页第一张卡在 `_candidates` 里的下标
	/// </summary>
	public int _page_start(int page)
	{
		if (page < 0 || page >= _page_starts.Count)
		{
			return 0;
		}
		return _page_starts[page];
	}

	/// <summary>
	/// 某一页有多少张卡
	/// </summary>
	public int _page_size(int page)
	{
		if (page < 0 || page >= _pages.Count)
		{
			return 0;
		}
		var next = page + 1 < _pages.Count ? _page_start(page + 1) : _candidates.Count;
		return Mathf.Max(next - _page_start(page), 0);
	}

	/// <summary>
	/// 某个候选下标落在哪一页（`_page_starts` 是递增的）
	/// </summary>
	public int _page_of(int index)
	{
		for (var page = _page_starts.Count - 1; page >= 0; page--)
		{
			if (index >= _page_starts[page])
			{
				return page;
			}
		}
		return 0;
	}

	/// <summary>
	/// 某一页的滚动偏移（没建过 / 越界 = 0）
	/// </summary>
	public float _page_scroll_value(int page)
	{
		if (page < 0 || page >= _page_scroll.Count)
		{
			return 0.0f;
		}
		return _page_scroll[page];
	}

	/// <summary>
	/// 候选卡在 `CardView` 里的位置：`x = col * 53`、`y = row * 70 - 本页滚动偏移`
	///
	/// 列 / 行按**本页第一张卡**算（`local`），否则第二页会接着第一页的行继续往下排。
	/// </summary>
	public Vector2 _grid_position(int index)
	{
		var page = _page_of(index);
		var local = index - _page_start(page);
		var col = local % GRID_COLUMNS;
		var row = Mathf.FloorToInt((float)local / GRID_COLUMNS);
		return GRID_ORIGIN + new Vector2(col * GRID_COLUMN_STEP,
			row * GRID_ROW_STEP - _page_scroll_value(page));
	}

	/// <summary>
	/// 卡槽卡位（根坐标）：与 HUD 的 `SeedBankWidget` 同一套 x，y 固定 8
	/// </summary>
	public Vector2 _bank_position(int slot)
	{
		return new Vector2(SeedBankWidget.get_packet_x(_bank_indices.Count, slot), 8.0f);
	}

	/// <summary>
	/// 把候选卡 / 暗版卡摆回当前位置：**只摆当前页**，别的页整张藏起来
	///
	/// 已进卡槽的卡在 `_bank_layer` 上，任何页都看得见（不归这里管）。
	/// </summary>
	public void _apply_grid_layout()
	{
		for (var i = 0; i < _candidate_widgets.Count; i++)
		{
			if (_states[i] != (int)State.IN_CHOOSER)
			{
				continue;
			}
			var widget = _candidate_widgets[i];
			// 正在飞（`_flying_layer`）/ 刚退回还没落地（还在 `_bank_layer`）的不动，交给补间收尾
			if (widget.GetParent() != _candidate_layer)
			{
				continue;
			}
			var on_page = _page_of(i) == _page;
			widget.Visible = on_page;
			if (on_page)
			{
				widget.Position = _grid_position(i);
			}
		}
		for (var i = 0; i < _grid_ghosts.Count; i++)
		{
			var ghost = _grid_ghosts[i];
			if (ghost == null)
			{
				continue;
			}
			var ghost_on_page = _states[i] == (int)State.IN_BANK && _page_of(i) == _page;
			ghost.Visible = ghost_on_page;
			if (ghost_on_page)
			{
				ghost.Position = _grid_position(i);
			}
		}
	}

	/// <summary>
	/// 滚动上限：本页内容高度 - 可视高度（本页候选不足一屏就是 0）
	/// </summary>
	public float _max_scroll()
	{
		var rows = Mathf.CeilToInt((float)_page_size(_page) / GRID_COLUMNS);
		return Mathf.Max(rows * GRID_ROW_STEP - VIEW_SIZE.Y, 0.0f);
	}

	public void _scroll_by(float amount)
	{
		if (_page < 0 || _page >= _page_scroll.Count)
		{
			return;
		}
		var current = _page_scroll[_page];
		var next = Mathf.Clamp(current + amount, 0.0f, _max_scroll());
		if (Mathf.IsEqualApprox(next, current))
		{
			return;
		}
		_page_scroll[_page] = next;
		_apply_grid_layout();
		_update_thumbnails();
	}

	/// <summary>
	/// 只给落在可视区里的候选建卡面植物（延迟装配，见 `SeedPacketWidget.setup()`）
	/// </summary>
	public void _update_thumbnails()
	{
		var view = new Rect2(Vector2.Zero, VIEW_SIZE);
		for (var i = 0; i < _candidate_widgets.Count; i++)
		{
			if (_states[i] != (int)State.IN_CHOOSER || _page_of(i) != _page)
			{
				continue;
			}
			var rect = new Rect2(_grid_position(i), CARD_SIZE);
			if (view.Intersects(rect))
			{
				_candidate_widgets[i].ensure_thumbnail();
			}
		}
	}

	/// <summary>
	/// 两个父层相对本控件的位移（候选区在 `CardView` 里，卡槽层就贴在根上）
	/// </summary>
	public Vector2 _layer_origin(Node layer)
	{
		if (layer == _candidate_layer)
		{
			return _card_view.Position + _candidate_layer.Position;
		}
		return layer is Control control ? control.Position : Vector2.Zero;
	}

	#endregion

	#region 选卡交互

	public void _on_card_clicked(int index)
	{
		if (_confirmed || _opening)
		{
			return;
		}
		if (index < 0 || index >= _states.Count)
		{
			return;
		}
		// 联机：这一张被别人挑走了 —— 压暗是给人看的，这里再拦一次「点不动」
		if (_is_taken(index))
		{
			_play_sfx(SFX_BUZZER);
			return;
		}
		// 正在飞的卡不响应（原版 `SeedHitTest` 只看 `SEED_IN_CHOOSER` / `SEED_IN_BANK`），
		// 其余卡可以继续点：飞行不阻塞下一次选择。
		if (index < _candidate_widgets.Count
			&& _candidate_widgets[index].GetParent() == _flying_layer)
		{
			return;
		}
		if (_imitater_picking)
		{
			_on_imitater_target_clicked(index);
			return;
		}
		// 模仿者：第一次点只是「去挑要模仿谁」，挑完才真正落进卡槽
		if (index == _imitater_index && _states[index] == (int)State.IN_CHOOSER
			&& _imitater_source < 0)
		{
			_imitater_picking = true;
			_play_sfx(SFX_TAP);
			return;
		}
		if (_states[index] == (int)State.IN_BANK)
		{
			// 二周目戴夫锁住的卡：原版 `ClickedSeedInBank()` 直接弹回（`SOUND_BUZZER`）
			if (_locked_slots.Contains(_bank_indices.IndexOf(index)))
			{
				_play_sfx(SFX_BUZZER);
				return;
			}
			_return_to_chooser(index);
		}
		else
		{
			_place_in_bank(index);
		}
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
		if (index == _imitater_index)
		{
			_imitater_picking = false;
			_play_sfx(SFX_TAP);
			return;
		}
		if (index < 0 || index >= _candidates.Count)
		{
			return;
		}
		if (_bank_indices.IndexOf(-1) < 0)
		{
			return;
		}
		var target = _candidates[index];
		if (target.is_upgrade())
		{
			_play_sfx(SFX_TAP);
			return;
		}
		_imitater_source = index;
		_imitater_picking = false;
		var copy = CardDef.make_imitater_copy(target);
		if (copy == null)
		{
			return;
		}
		_candidates[_imitater_index] = copy;
		var widget = _imitater_index < _candidate_widgets.Count
			? _candidate_widgets[_imitater_index]
			: null;
		if (widget != null)
		{
			widget.apply_card(copy);
		}
		_place_in_bank(_imitater_index);
	}

	/// <summary>
	/// 候选 → 卡槽：补到第一个空位（原版 `mSeedsInBank` 顺序）
	/// </summary>
	public void _place_in_bank(int index)
	{
		var slot = _bank_indices.IndexOf(-1);
		if (slot < 0)
		{
			return;
		}
		_bank_indices[slot] = index;
		_states[index] = (int)State.IN_BANK;
		_play_sfx(SFX_TAP);
		_update_bank_shadows();
		_show_grid_ghost(index);
		var widget = index < _candidate_widgets.Count ? _candidate_widgets[index] : null;
		if (widget != null)
		{
			widget.ensure_thumbnail();
			_fly(widget, _bank_layer, _bank_position(slot), FLY_TIME);
		}
		_refresh_start_button();
	}

	/// <summary>
	/// 卡槽 → 候选：抽走这一格，后面的卡往前补（原版 `ClickedSeedInBank`）
	/// </summary>
	public void _return_to_chooser(int index)
	{
		var slot = _bank_indices.IndexOf(index);
		if (slot < 0)
		{
			return;
		}
		// 后面的卡整体前移一格（原版 `ClickedSeedInBank`：`mSeedIndexInBank = anIndex - 1`）
		for (var i = slot + 1; i < _bank_indices.Count; i++)
		{
			_bank_indices[i - 1] = _bank_indices[i];
		}
		_bank_indices[_bank_indices.Count - 1] = -1;
		_states[index] = (int)State.IN_CHOOSER;
		_play_sfx(SFX_TAP);
		// 这张卡在别的页上：先翻到那一页，否则它会飞回一个藏起来的格子
		var card_page = _page_of(index);
		if (card_page != _page)
		{
			_set_page(card_page);
		}
		_update_bank_shadows();
		_hide_grid_ghost(index);
		var widget = index < _candidate_widgets.Count ? _candidate_widgets[index] : null;
		// 模仿者退回候选：清掉模仿对象，卡面换回自己那张（下次要重新挑）
		if (index == _imitater_index && _imitater_original != null)
		{
			_candidates[index] = _imitater_original;
			_imitater_source = -1;
			_imitater_picking = false;
			if (widget != null)
			{
				widget.apply_card(_imitater_original);
			}
		}
		if (widget != null)
		{
			_fly(widget, _candidate_layer, _grid_position(index), FLY_TIME);
		}
		_shift_bank_cards();
		_refresh_start_button();
	}

	/// <summary>
	/// 抽走一张后，后面的卡往前挪一格
	/// </summary>
	public void _shift_bank_cards()
	{
		for (var slot = 0; slot < _bank_indices.Count; slot++)
		{
			var index = _bank_indices[slot];
			if (index < 0 || index >= _candidate_widgets.Count)
			{
				continue;
			}
			var widget = _candidate_widgets[index];
			if (widget.GetParent() != _bank_layer)
			{
				continue;
			}
			var target = _bank_position(slot);
			if (widget.Position.DistanceTo(target) < 0.5f)
			{
				continue;
			}
			_fly(widget, _bank_layer, target, SHIFT_TIME);
		}
	}

	/// <summary>
	/// 空卡槽上的剪影：槽空着才显示
	/// </summary>
	public void _update_bank_shadows()
	{
		for (var i = 0; i < _bank_shadows.Count; i++)
		{
			_bank_shadows[i].Visible = _bank_indices[i] < 0;
		}
	}

	/// <summary>
	/// 卡从当前父层飞到目标父层（先换成根坐标，再补间到目标根坐标）
	/// </summary>
	public void _fly(Control widget, Control target_layer, Vector2 target_local, float duration)
	{
		_animating += 1;
		var start_root = widget.Position + _layer_origin(widget.GetParent());
		var target_root = target_local + _layer_origin(target_layer);
		widget.Reparent(_flying_layer, false);
		widget.Position = start_root;
		var tween = CreateTween();
		tween.TweenProperty(widget, "position", target_root, duration)
			.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
		tween.Finished += () =>
		{
			if (IsInstanceValid(widget))
			{
				widget.Reparent(target_layer, false);
				widget.Position = target_local;
				// 飞回候选区的那张：落地的页不是当前页就藏起来（飞行途中可能被翻了页）
				if (target_layer == _candidate_layer)
				{
					widget.Visible = _page_of((widget as SeedPacketWidget)?.index ?? -1) == _page;
				}
			}
			_animating = Mathf.Max(_animating - 1, 0);
			_refresh_start_button();
		};
	}

	public int _count_in_bank()
	{
		var count = 0;
		for (var slot = 0; slot < _bank_indices.Count; slot++)
		{
			if (_bank_indices[slot] >= 0)
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 卡槽是否已经能开打：原版要求**填满**（没有空格）；设置里打开「开战不需要选满卡」后
	/// 只要求至少挑了一张，空位留着也能确认（`GameplaySettings.start_without_full_bank`）
	/// </summary>
	private bool _is_bank_ready()
	{
		if (_bank_indices.Count == 0 || _count_in_bank() == 0)
		{
			return false;
		}
		if (GameplaySettings.Instance != null && GameplaySettings.Instance.is_start_without_full_bank())
		{
			return true;
		}
		return !_bank_indices.Contains(-1);
	}

	/// <summary>
	/// 卡槽填满（没有空格）才让开打；原版还要等所有飞行动画落地
	///
	/// 按钮字色照原版 `EnableStartButton()`：可用 = 黄字亮色；不可用 = `Color(64, 64, 64)`。
	/// </summary>
	public void _refresh_start_button()
	{
		var ready = !_confirmed && _animating == 0 && _is_bank_ready();
		_start_button.Disabled = !ready;
		_start_label.AddThemeColorOverride("font_color",
			ready ? READY_TEXT_COLOR : DISABLED_TEXT_COLOR);
		if (!ready)
		{
			_start_glow.Hide();
		}
	}

	/// <summary>
	/// 联机：被别人挑走的卡在候选区里的观感（压暗，与原版「不可用」同色系）
	/// </summary>
	public static readonly Color TAKEN_TINT = new Color(0.45f, 0.45f, 0.45f, 1.0f);

	#region 联机钩子

	/// <summary>
	/// 联机：本场卡槽最多给几格（`null` = 不拦）。`BattleScreen` 装配选卡前问一次，
	/// 用来把卡槽按人数切成「每人一块」（卡槽分块，见 `docs/模块/联机.md`）。
	/// </summary>
	public static System.Func<int, int> slot_limit = null;

	/// <summary>
	/// 联机：「一起摇滚」的闸门（`null` = 不拦），返回 true 才收工。
	///
	/// 客户端在这里把选卡报上去、把这一下换成「准备」；房主在这里等所有人都准备好。
	/// </summary>
	public static System.Func<SeedChooserScreen, GodotArray, bool> start_gate = null;

	/// <summary>被别人挑走的卡（植物 id）：候选区压暗、点不动，也不许再进卡槽</summary>
	private readonly System.Collections.Generic.HashSet<StringName> _taken_ids = new();

	#endregion

	/// <summary>
	/// 当前卡槽里的卡（按格序，空槽跳过）—— 联机广播自己的选卡时用
	/// </summary>
	public GodotArray get_bank_card_ids()
	{
		var ids = new GodotArray();
		for (var slot = 0; slot < _bank_indices.Count; slot++)
		{
			var index = _bank_indices[slot];
			if (index < 0 || index >= _candidates.Count || _candidates[index] == null)
			{
				continue;
			}
			ids.Add(_candidates[index].id);
		}
		return ids;
	}

	/// <summary>卡槽格数（联机按块限张数 / 算分块方案时用）</summary>
	public int get_slot_count()
	{
		return _bank_indices.Count;
	}

	/// <summary>
	/// 联机：别人挑走的卡压暗 / 还原
	///
	/// 不撤走（原版 `set_plant_card_banned` 那种整张搬走是关卡禁选用的）：留在原处压暗，
	/// 一眼看得出「他抽走了哪一张」，也知道自己还能挑什么。
	/// </summary>
	public void set_card_taken(StringName plant_id, bool taken)
	{
		if (GlobalUtils.is_empty_name(plant_id))
		{
			return;
		}
		if (taken)
		{
			_taken_ids.Add(plant_id);
		}
		else
		{
			_taken_ids.Remove(plant_id);
		}
		var tint = taken ? TAKEN_TINT : Colors.White;
		for (var i = 0; i < _candidates.Count && i < _candidate_widgets.Count; i++)
		{
			var card = _candidates[i];
			if (card == null || card.id != plant_id)
			{
				continue;
			}
			var widget = _candidate_widgets[i];
			if (widget != null && GodotObject.IsInstanceValid(widget))
			{
				widget.Modulate = tint;
			}
		}
	}

	/// <summary>
	/// 联机：把一张卡从卡槽退回候选（撞车让路用）；它不在卡槽里返回 false
	/// </summary>
	public bool release_card(StringName plant_id)
	{
		for (var i = 0; i < _candidates.Count; i++)
		{
			if (_candidates[i] == null || _candidates[i].id != plant_id)
			{
				continue;
			}
			if (_states[i] == (int)State.IN_BANK)
			{
				_return_to_chooser(i);
				return true;
			}
			return false;
		}
		return false;
	}

	/// <summary>
	/// 联机：房主喊了开始 —— 替本机按一下「一起摇滚」（不问闸门，直接收工）
	/// </summary>
	public void confirm_now()
	{
		if (_confirmed || _opening || _animating > 0 || !_is_bank_ready())
		{
			return;
		}
		_emit_confirmed(null);
	}

	private bool _is_taken(int index)
	{
		if (index < 0 || index >= _candidates.Count || _candidates[index] == null)
		{
			return false;
		}
		return _taken_ids.Contains(_candidates[index].id);
	}

	/// <summary>确认收工：`cards` 为空时按当前卡槽现取一份</summary>
	private void _emit_confirmed(GodotArray cards)
	{
		if (cards == null)
		{
			cards = new GodotArray();
			for (var slot = 0; slot < _bank_indices.Count; slot++)
			{
				var index = _bank_indices[slot];
				if (index >= 0 && index < _candidates.Count)
				{
					cards.Add(_candidates[index]);
				}
			}
		}
		EmitSignal(SignalName.confirmed, cards);
	}

	public void _on_start_pressed()
	{
		if (_confirmed || _opening || _animating > 0 || !_is_bank_ready())
		{
			return;
		}
		_play_sfx(SFX_BUTTONCLICK);
		var cards = new GodotArray();
		for (var slot = 0; slot < _bank_indices.Count; slot++)
		{
			// 允许空位开打时，空格（-1）跳过；卡槽末尾的空位不影响卡组顺序
			var index = _bank_indices[slot];
			if (index < 0 || index >= _candidates.Count || _candidates[index] == null)
			{
				continue;
			}
			cards.Add(_candidates[index]);
		}
		// 联机：客户端这一下只是「报准备」，房主这一下要等所有人都准备好
		if (start_gate != null && !start_gate(this, cards))
		{
			return;
		}
		_emit_confirmed(cards);
	}

	public void _on_menu_pressed()
	{
		_play_sfx(SFX_BUTTONCLICK);
		EmitSignal(SignalName.menu_requested);
	}

	public void _on_almanac_pressed()
	{
		_play_sfx(SFX_BUTTONCLICK);
		EmitSignal(SignalName.almanac_requested, new StringName(""));
	}

	/// <summary>右键卡面：原版 `DoAlmanacDialog(aSeedType)`，模仿者卡翻到模仿者那格</summary>
	public void _on_card_alt_clicked(int index)
	{
		if (_confirmed || _opening || index < 0 || index >= _candidates.Count)
		{
			return;
		}
		var card = _candidates[index];
		if (card == null)
		{
			return;
		}
		_play_sfx(SFX_TAP);
		EmitSignal(SignalName.almanac_requested,
			card.is_imitater_copy ? new StringName("pvz:imitater") : card.plant_id);
	}

	/// <summary>
	/// 点「用上次的卡」：把上一场开战的卡组套进卡槽（先退回当前没锁的卡，再按记录顺序落槽）
	///
	/// 一张都落不下（换关卡后候选里没有 / 全被挑走）就响 `buzzer`，卡槽保持原样。
	/// </summary>
	public void _on_reuse_last_pressed()
	{
		if (_confirmed || _opening || _animating > 0)
		{
			return;
		}
		if (!_apply_last_cards())
		{
			_play_sfx(SFX_BUZZER);
			return;
		}
		_play_sfx(SFX_TAP);
		_refresh_start_button();
	}

	/// <summary>
	/// 把上一场开战的卡组填进卡槽；返回是否至少落下了一张
	///
	/// 记录里的卡不在本关候选 / 已经被别人挑走 / 模仿对象是紫卡，就跳过这一张；
	/// 二周目戴夫锁住的槽不动。落槽走 `_place_in_bank()`，多张一起飞是允许的（`_animating` 计数）。
	/// </summary>
	private bool _apply_last_cards()
	{
		if (_last_cards.Count == 0)
		{
			return false;
		}
		_reset_bank_to_chooser();
		var placed = 0;
		foreach (var entry_variant in _last_cards)
		{
			if (entry_variant.VariantType != Variant.Type.Dictionary)
			{
				continue;
			}
			if (_bank_indices.IndexOf(-1) < 0)
			{
				break;
			}
			var index = _resolve_last_card(entry_variant.AsGodotDictionary());
			if (index < 0)
			{
				continue;
			}
			_place_in_bank(index);
			placed += 1;
		}
		return placed > 0;
	}

	/// <summary>
	/// 把卡槽退回候选（不播飞回动画，直接摆回原位）：二周目锁住的槽留着；
	/// 模仿者被退回时恢复成原始卡、清掉模仿对象（与 `_return_to_chooser()` 同口径）
	/// </summary>
	private void _reset_bank_to_chooser()
	{
		for (var slot = 0; slot < _bank_indices.Count; slot++)
		{
			var index = _bank_indices[slot];
			if (index < 0 || _locked_slots.Contains(slot))
			{
				continue;
			}
			_bank_indices[slot] = -1;
			_states[index] = (int)State.IN_CHOOSER;
			_hide_grid_ghost(index);
			var widget = index < _candidate_widgets.Count ? _candidate_widgets[index] : null;
			if (index == _imitater_index && _imitater_original != null)
			{
				_candidates[index] = _imitater_original;
				_imitater_source = -1;
				_imitater_picking = false;
				if (widget != null)
				{
					widget.apply_card(_imitater_original);
				}
			}
			if (widget != null)
			{
				widget.Reparent(_candidate_layer, false);
				widget.Position = _grid_position(index);
				widget.ensure_thumbnail();
			}
		}
		_update_bank_shadows();
		_apply_grid_layout();
	}

	/// <summary>
	/// 记录里的一条 → 候选下标（-1 = 本关没有这张卡 / 已经进卡槽 / 被挑走）
	///
	/// 带 `imitater_target` 的是模仿者复制卡：它的 id 也是 `pvz:imitater`，要按被模仿的那张
	/// 重建复制卡（紫卡不能模仿，与 `_on_imitater_target_clicked()` 同规则）。
	/// </summary>
	private int _resolve_last_card(GodotDictionary entry)
	{
		var id = entry.ContainsKey("id") ? entry["id"].AsString() : "";
		if (id.Length == 0)
		{
			return -1;
		}
		var imitater_target = entry.ContainsKey("imitater_target") ? entry["imitater_target"].AsString() : "";
		if (id == "pvz:imitater")
		{
			// 模仿者进卡槽的永远是复制卡；没有模仿对象的记录（手改 / 坏档）不还原
			return imitater_target.Length > 0 ? _prepare_imitater_copy(imitater_target) : -1;
		}
		for (var i = 0; i < _candidates.Count; i++)
		{
			var card = _candidates[i];
			if (card == null || card.is_imitater_copy || card.id.ToString() != id)
			{
				continue;
			}
			if (_states[i] == (int)State.IN_BANK || _is_taken(i))
			{
				return -1;
			}
			return i;
		}
		return -1;
	}

	/// <summary>按「被模仿的植物 id」重建模仿者复制卡，返回模仿者在候选里的下标（-1 = 造不出来）</summary>
	private int _prepare_imitater_copy(string target_plant_id)
	{
		if (_imitater_index < 0 || _imitater_original == null
			|| _states[_imitater_index] == (int)State.IN_BANK || _is_taken(_imitater_index))
		{
			return -1;
		}
		var target_index = -1;
		for (var i = 0; i < _candidates.Count; i++)
		{
			var card = _candidates[i];
			if (card != null && !card.is_imitater_copy && card.plant_id.ToString() == target_plant_id)
			{
				target_index = i;
				break;
			}
		}
		if (target_index < 0 || _candidates[target_index].is_upgrade())
		{
			return -1;
		}
		var copy = CardDef.make_imitater_copy(_candidates[target_index]);
		if (copy == null)
		{
			return -1;
		}
		_candidates[_imitater_index] = copy;
		_imitater_source = target_index;
		_imitater_picking = false;
		var widget = _imitater_index < _candidate_widgets.Count ? _candidate_widgets[_imitater_index] : null;
		if (widget != null)
		{
			widget.apply_card(copy);
		}
		return _imitater_index;
	}

	public void _on_start_hover(bool hover)
	{
		_start_glow.Visible = hover && !_start_button.Disabled;
	}

	public void _on_menu_hover(bool hover)
	{
		_menu_label.AddThemeColorOverride("font_color",
			hover ? BattleHud.MENU_TEXT_HOVER : BattleHud.MENU_TEXT_COLOR);
	}

	/// <summary>
	/// 滚轮在候选区里滚动（`_input` 里判位置：按钮不吃滚轮，`_gui_input` 会被子控件截住）
	/// </summary>
	public override void _Input(InputEvent @event)
	{
		if (_confirmed || _opening)
		{
			return;
		}
		if (@event is InputEventMouseButton mouse_button && mouse_button.Pressed)
		{
			var button = mouse_button.ButtonIndex;
			if (button != MouseButton.WheelUp && button != MouseButton.WheelDown)
			{
				return;
			}
			if (!new Rect2(VIEW_POSITION, VIEW_SIZE).HasPoint(GetLocalMousePosition()))
			{
				return;
			}
			_scroll_by(button == MouseButton.WheelUp ? -SCROLL_STEP : SCROLL_STEP);
			GetViewport().SetInputAsHandled();
		}
	}

	public void _play_sfx(string path)
	{
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
	}

	#endregion
}
