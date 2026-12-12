using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 关卡奖励颁奖屏（原版 `Lawn/Widget/AwardScreen.cpp`）。
///
/// 点开战利品、棋盘淡出之后盖上来的一整屏：新植物卡 / 奖杯 / 铁铲 / 年鉴 / 车钥匙 /
/// 玉米卷 / 洒水壶 / 僵尸纸条 / 银·金向日葵，各有各的版面（原版 `AwardScreen::Draw()` 的分支）。
///
/// 版面按原版 800x600 板坐标摆，内容层在视口里居中（宽屏时把多出来的宽度均分到颁奖板左右两块空白纸面，
/// 见 `_layout_wide()`；4:3 铺满、逐像素同原版）。
/// 文案一律照原版中文 LawnStrings 的键（`[NEW_PLANT]` / `[GOT_TROPHY]` / `[FOUND_NOTE]` …；
/// 字符串表在原版 `properties/LawnStrings.txt`），改字先查那张表，别自己写。
/// 例外只有两处：`MONEY_BAG` 这一屏原版没有、奖杯第三行的模式判定没接，注释里都标了。
///
/// 用法（`AwardLauncher.enter()` 切进来的整屏场景）：
///   AwardLauncher.enter({loot_id, level, adventure, award_override, next_level})
///   ## 本场景 _ready() 里 AwardLauncher.take()，填版面、接按钮
///   ## 「下一关 / 继续 / 查看图鉴」→ 下一关战斗场景（`BattleLauncher`）/ 终关第二屏（制作名单纸条 → 制作名单屏）
///   ## 右上角「主菜单」→ 主菜单
///
/// 也可以直接 `AwardScreen.new()` 叠在某个宿主上（旧用法）：不取参数、只发两个信号，
/// 由宿主自己 await `start_pressed` / `menu_pressed`。
///
/// 移植自 `src/battle/loot/award_screen.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class AwardScreen : Control
{
	/// <summary>
	/// 主按钮（原版 `AwardScreen::StartButtonPressed()`：下一关 / 继续 / 主菜单）
	/// </summary>
	[Signal]
	public delegate void start_pressedEventHandler();

	/// <summary>
	/// 右上角「主菜单」（原版 `mMenuButton`；首通前 3 关不画）
	/// </summary>
	[Signal]
	public delegate void menu_pressedEventHandler();

	#region 版面常量（原版 `AwardScreen` 的像素坐标）

	public static readonly Vector2 BOARD_SIZE = new Vector2(800.0f, 600.0f);

	/// <summary>宽屏（16:9）时 800 面板两侧的底色（面板外框的深棕，4:3 看不见）</summary>
	public static readonly Color BACKDROP_COLOR = new Color(0.149f, 0.086f, 0.047f);

	public const string BACK_TEXTURE = "res://pak/images/AwardScreen_Back.jpg";

	/// <summary>
	/// 宽屏抽条的 x：左右各一条，落在颁奖板两侧的空白纸面上（避开 228~568 的奖品框和 120~680 的标题横幅）
	/// </summary>
	public const int BACK_CUT_LEFT = 60;

	public const int BACK_CUT_RIGHT = 740;

	/// <summary>
	/// 纸条底纸：`pak/images/ZombieNote.jpg`（颜色）+ `ZombieNote_.png`（alphagrid）烘成的 RGBA，
	/// 撕边全在 alpha 里；直接铺 jpg 会是一个矩形纸块（pak 里那张 `_` 结尾的只是蒙版，见 docs/备忘）
	/// </summary>
	public const string NOTE_PAPER_TEXTURE = "res://assets/image/ui/ui_common/zombie_note.png";

	public const string BUTTON_TEXTURE = "res://pak/images/SeedChooser_Button.png";

	public const string BUTTON_GLOW_TEXTURE = "res://pak/images/SeedChooser_Button_Glow.png";

	public const string BUTTON2_TEXTURE = "res://pak/images/SeedChooser_Button2.png";

	public const string BUTTON2_GLOW_TEXTURE = "res://pak/images/SeedChooser_Button2_Glow.png";

	public const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	/// <summary>
	/// 图鉴场景（第 15 关颁奖屏的「查看图鉴」按原版叠成模态层，关掉后接着进第 15 关）
	/// </summary>
	public const string ALMANAC_SCENE = "res://src/menus/almanac_screen/almanac_screen.tscn";

	/// <summary>
	/// 制作名单屏（原版 `ShowCreditScreen()`；终点制作名单纸条按「继续」进）
	/// </summary>
	public const string CREDITS_SCENE = "res://src/menus/credits_screen/credits_screen.tscn";

	/// <summary>
	/// 商店（原版 `ShowStoreScreen()`；25 / 35 / 42 关按「继续」先进店，关掉再续打下一关）
	/// </summary>
	public const string STORE_SCENE = "res://src/menus/store_screen/store_screen.tscn";

	/// <summary>
	/// 禅境花园（原版 45 关 `PreNewGame(GAMEMODE_CHALLENGE_ZEN_GARDEN)` + `SetupForZenTutorial()`）
	/// </summary>
	public const string ZEN_GARDEN_SCENE = "res://src/menus/zen_garden/zen_garden_screen.tscn";

	/// <summary>刚通关 2-4：颁奖屏先叠图鉴，关掉后同一按压继续</summary>
	public static readonly HashSet<StringName> ALMANAC_AFTER_CLEAR_IDS = BattleLevels.make_id_set(14);

	/// <summary>刚通关 3-4 / 4-4 / 5-1：颁奖屏按「继续」先进商店，关掉再续打下一关</summary>
	public static readonly HashSet<StringName> STORE_AFTER_CLEAR_IDS = BattleLevels.make_id_set(24, 34, 41);

	/// <summary>刚通关 5-4：颁奖屏按「继续」进禅境花园（首访教程）</summary>
	public static readonly HashSet<StringName> GARDEN_AFTER_CLEAR_IDS = BattleLevels.make_id_set(44);

	/// <summary>按钮文案是「继续」的那几关（3-4 / 4-4 / 5-4；5-1 的商店仍显示「下一关！」）</summary>
	public static readonly HashSet<StringName> CONTINUE_LABEL_CLEAR_IDS = BattleLevels.make_id_set(24, 34, 44);

	/// <summary>
	/// 标题 / 奖励名的**基线**（原版 `DrawBottom()` 的 `TodDrawString(..., 400, 58)` / `(..., 400, 326)`；
	/// `ImageFont::DrawStringEx` 的 y 是基线 —— 文字从 `基线 - ascent` 起画，不是顶着 y 画）
	/// </summary>
	public const float TITLE_BASELINE = 58.0f;

	public const float AWARD_BASELINE = 326.0f;

	/// <summary>
	/// 纸条版标题基线（原版 `TodDrawString(..., 70, FONT_DWARVENTODCRAFT24, ...)`）
	/// </summary>
	public const float NOTE_TITLE_BASELINE = 70.0f;

	/// <summary>
	/// 说明文字框（原版 `TodDrawStringWrapped` 的 `Rect(285, 360, 230, 90)`，框内水平 + 垂直居中）
	/// </summary>
	public static readonly Rect2 MESSAGE_RECT = new Rect2(285.0f, 360.0f, 230.0f, 90.0f);

	/// <summary>
	/// 字号照原版字体点号（`FONT_DWARVENTODCRAFT24` / `FONT_DWARVENTODCRAFT18YELLOW` / `FONT_BRIANNETOD16`）
	/// </summary>
	public const int TITLE_FONT_SIZE = 24;

	public const int AWARD_FONT_SIZE = 18;

	public const int MESSAGE_FONT_SIZE = 16;

	/// <summary>
	/// 道具类贴图画在棋盘中间的上方（原版 y=137 / 160）
	/// </summary>
	public const float ITEM_TOP = 137.0f;

	public const float SMALL_ITEM_TOP = 160.0f;

	/// <summary>
	/// 颁奖屏上向日葵奖杯按 0.5 画（原版 0.7 会顶到标题、压住奖励名，这里按版面收进画框里）
	/// </summary>
	public const float AWARD_SUNFLOWER_SCALE = 0.5f;

	/// <summary>
	/// 主按钮 / 右上角按钮（原版 324,500,156,42 / 677,16,111,26）
	/// </summary>
	public static readonly Rect2 START_RECT = new Rect2(324.0f, 500.0f, 156.0f, 42.0f);

	public static readonly Rect2 MENU_RECT = new Rect2(677.0f, 16.0f, 111.0f, 26.0f);

	/// <summary>
	/// 白场淡入时长（原版 `mFadeInCounter = 180`，60fps ≈ 3 秒）
	/// </summary>
	public const float FADE_SECONDS = 3.0f;

	/// <summary>
	/// 金色（原版 `Color(213,159,43)`）：标题与奖励名**同一个色** —— 奖励名用的
	/// `FONT_DWARVENTODCRAFT18YELLOW` 贴图本身就是这个金色，`DrawString` 传的 `Color::White` 只是「不染色」
	/// </summary>
	public static readonly Color GOLD_COLOR = new Color(0.835f, 0.624f, 0.169f);

	/// <summary>
	/// 纸条标题色（原版 `Color(255,200,0)`）
	/// </summary>
	public static readonly Color NOTE_TITLE_COLOR = new Color(1.0f, 0.784f, 0.0f);

	/// <summary>
	/// 说明文字色（原版 `Color(40, 50, 90)`）
	/// </summary>
	public static readonly Color MESSAGE_COLOR = new Color(0.157f, 0.196f, 0.353f);

	/// <summary>
	/// 两行金字外面的那圈黑边：原版位图字自带半透明黑边，不是实心黑 ——
	/// `pak/data/DwarvenTodcraft24.png` 黑 alpha 107（≈42%）、`DwarvenTodcraft18Yellow.png` 黑 alpha 64（≈25%）
	/// </summary>
	public static readonly Color TITLE_OUTLINE = new Color(0.0f, 0.0f, 0.0f, 0.42f);

	public const int TITLE_OUTLINE_SIZE = 2;

	public static readonly Color AWARD_OUTLINE = new Color(0.0f, 0.0f, 0.0f, 0.25f);

	public const int AWARD_OUTLINE_SIZE = 2;

	#endregion

	/// <summary>
	/// 战利品定义（`present()` 给）
	/// </summary>
	private LootDef _loot = null;

	/// <summary>
	/// 这一屏画哪一版（原版 `AwardScreen::Draw()` 的 `mAwardType` + `aLevel` 分支合起来）
	///
	/// 平时 = 战利品的 [member LootDef.award]；主线最后一关例外：掉的是银向日葵，
	/// 颁奖屏放的却是 `AWARD_CREDITS_ZOMBIENOTE`（终点那张制作名单纸条）。
	/// </summary>
	private int _kind = (int)LootDef.Award.TROPHY;

	/// <summary>
	/// 纸条编号（1..5；`CREDITS_NOTE` 固定 5）
	/// </summary>
	private int _note_index = 0;

	/// <summary>
	/// 通关的是第几关（纸条 / 里程碑用；迷你游戏为 0）
	/// </summary>
	private int _level = 0;

	/// <summary>
	/// 是不是冒险模式（决定按钮文案）
	/// </summary>
	private bool _adventure = true;

	/// <summary>
	/// 按下主按钮后要去哪一关（`AwardLauncher` 参数给；0 = 回主菜单）
	/// </summary>
	private int _next_level = 0;

	/// <summary>
	/// 是否已经发起离屏（防连点重复切场景）
	/// </summary>
	private bool _closing = false;

	/// <summary>
	/// 淡入用的 Tween（终关第二屏同屏重画时要先停掉上一段，免得两条 tween 抢 alpha）
	/// </summary>
	private Tween _fade_tween = null;

	/// <summary>
	/// 800x600 版面
	/// </summary>
	private Control _panel = null;

	/// <summary>
	/// 800x600 的内容层：宽屏时整体右移（视口宽 − 800）/ 2，里面的坐标仍是原版 800 板坐标
	/// </summary>
	private Control _content = null;

	/// <summary>
	/// 颁奖板底图的五截：左截 / 左抽条 / 中段 / 右抽条 / 右截
	///
	/// 原版底图 800 宽，中间的奖品框正好在正中，不能像图鉴那样从中间抽条（会把绿窗拉宽）。
	/// 宽屏时把多出来的宽度均分到左右两块空白纸面上：两条抽条落在 60 / 740（都避开奖品框与标题横幅），
	/// 奖品框、标题横幅 1:1 保持不动、跟着内容层整体居中。
	/// </summary>
	private TextureRect _back_left = null;

	private TextureRect _back_strip_left = null;

	private TextureRect _back_mid = null;

	private TextureRect _back_strip_right = null;

	private TextureRect _back_right = null;

	/// <summary>视口比 800 宽出来的像素（16:9 = 266）</summary>
	private float _extra = 0.0f;

	private TextureRect _note_back = null;

	private TextureRect _note_paper = null;

	private TextureRect _note_art = null;

	private Label _title = null;

	private Label _award = null;

	private Label _message = null;

	private TextureRect _art = null;

	private Control _packet = null;

	private TextureButton _start = null;

	private Label _start_label = null;

	private TextureButton _menu = null;

	private ColorRect _fade = null;

	public override void _Ready()
	{
		_build();
		Visible = false;
		// 按钮在这里自己接（独立场景时由本屏收尾；宿主叠层用法仍只发信号）
		start_pressed += _on_start_pressed;
		menu_pressed += _on_menu_pressed;
		if (AwardLauncher.has_pending())
		{
			_apply_launch_payload(AwardLauncher.take());
		}
		// 原版 `AwardScreen` 收尾（`IsPaperNote()`）：发纸条（含第 5 张制作名单）整段停乐，
		// 其余颁奖屏切禅境花园曲 —— 这首在原版里就是「拿到新植物」的曲子
		if (_kind == (int)LootDef.Award.NOTE || _kind == (int)LootDef.Award.CREDITS_NOTE)
		{
			SoundManager.Instance.stop_music();
		}
		else
		{
			SoundManager.Instance.make_sure_music(MusicTracks.MUSIC_TUNE_ZEN_GARDEN);
		}
	}

	#region 装配

	/// <summary>
	/// 静态骨架：黑边 / 底板 / 三行文字 / 放画的槽 / 两个按钮 / 白场
	/// </summary>
	public void _build()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Stop;

		var letterbox = new ColorRect
		{
			Name = "Backdrop",
			// 兜底色：现在宽屏由底板左右抽条铺满，这层只在加载瞬间 / 比例异常时露出来
			Color = BACKDROP_COLOR,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		letterbox.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(letterbox);

		_panel = new Control
		{
			Name = "Board",
			MouseFilter = MouseFilterEnum.Ignore,
		};
		AddChild(_panel);
		_panel.Size = BOARD_SIZE;

		_back_left = _back_slice(0, BACK_CUT_LEFT);
		_back_strip_left = _back_slice(BACK_CUT_LEFT, 1);
		_back_mid = _back_slice(BACK_CUT_LEFT + 1, BACK_CUT_RIGHT - BACK_CUT_LEFT - 1);
		_back_strip_right = _back_slice(BACK_CUT_RIGHT, 1);
		_back_right = _back_slice(BACK_CUT_RIGHT + 1, (int)BOARD_SIZE.X - BACK_CUT_RIGHT - 1);

		_note_back = _texture_rect("");
		_note_back.Name = "NoteBack";
		_note_back.Size = BOARD_SIZE;
		_note_back.Visible = false;
		_panel.AddChild(_note_back);

		// 内容层保持原版 800x600 坐标，宽屏时整层右移，里面的落点一个都不用改
		_content = new Control
		{
			Name = "Content",
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_panel.AddChild(_content);
		_content.Size = BOARD_SIZE;

		_note_paper = _texture_rect(NOTE_PAPER_TEXTURE);
		_note_paper.Name = "NotePaper";
		_note_paper.Position = new Vector2(75.0f, 60.0f);
		_note_paper.Visible = false;
		_content.AddChild(_note_paper);

		_note_art = _texture_rect("");
		_note_art.Name = "NoteArt";
		_note_art.Visible = false;
		_content.AddChild(_note_art);

		_title = UiStyle.label("", TITLE_FONT_SIZE, GOLD_COLOR);
		_title.Name = "Title";
		_title.HorizontalAlignment = HorizontalAlignment.Center;
		_place_on_baseline(_title, TITLE_FONT_SIZE, TITLE_BASELINE);
		_add_outline(_title, TITLE_OUTLINE, TITLE_OUTLINE_SIZE);
		_content.AddChild(_title);

		_award = UiStyle.label("", AWARD_FONT_SIZE, GOLD_COLOR);
		_award.Name = "Award";
		_award.HorizontalAlignment = HorizontalAlignment.Center;
		_place_on_baseline(_award, AWARD_FONT_SIZE, AWARD_BASELINE);
		_add_outline(_award, AWARD_OUTLINE, AWARD_OUTLINE_SIZE);
		_content.AddChild(_award);

		_message = UiStyle.label("", MESSAGE_FONT_SIZE, MESSAGE_COLOR);
		_message.Name = "Message";
		_message.Position = MESSAGE_RECT.Position;
		_message.Size = MESSAGE_RECT.Size;
		_message.HorizontalAlignment = HorizontalAlignment.Center;
		_message.VerticalAlignment = VerticalAlignment.Center;
		_message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_content.AddChild(_message);

		_art = _texture_rect("");
		_art.Name = "Art";
		_art.Visible = false;
		_content.AddChild(_art);

		_start = _make_button(START_RECT, BUTTON_TEXTURE, BUTTON_GLOW_TEXTURE);
		_start.Name = "StartButton";
		_start.Pressed += () => EmitSignal(SignalName.start_pressed);
		_start_label = _start.GetNode<Label>("Label");
		_content.AddChild(_start);

		_menu = _make_button(MENU_RECT, BUTTON2_TEXTURE, BUTTON2_GLOW_TEXTURE);
		_menu.Name = "MenuButton";
		_menu.Pressed += () => EmitSignal(SignalName.menu_pressed);
		var menu_label = _menu.GetNode<Label>("Label");
		menu_label.Text = "主菜单";
		menu_label.AddThemeFontSizeOverride("font_size", 14);
		menu_label.AddThemeColorOverride("font_color", new Color(0.165f, 0.165f, 0.353f));
		_menu.Visible = false;
		_panel.AddChild(_menu);

		_fade = new ColorRect
		{
			Name = "Fade",
			Color = Colors.White,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_fade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		AddChild(_fade);

		_layout_wide();
		Resized += _layout_wide;
	}

	/// <summary>
	/// 填入这一件战利品，然后开始淡入
	///
	/// [param loot] 战利品定义；[param level] 通关的关卡号（冒险；迷你游戏传 0）；
	/// [param adventure] 是否冒险模式（决定按钮文案与版面分支）；
	/// [param award_override] 指定画哪一版（-1 = 跟战利品走；主线终关用 `CREDITS_NOTE`）。
	/// </summary>
	public void present(LootDef loot, int level, bool adventure = true, int award_override = -1)
	{
		_loot = loot;
		_level = level;
		_adventure = adventure;
		_kind = award_override >= 0
			? award_override
			: (loot != null ? (int)loot.award : (int)LootDef.Award.TROPHY);
		_note_index = loot != null ? loot.note_index : 0;
		if (_kind == (int)LootDef.Award.CREDITS_NOTE)
		{
			_note_index = 5;
		}
		_fill();
		Visible = true;
		_fade_in();
	}

	/// <summary>
	/// 按奖励类型填版面（原版 `AwardScreen::Draw()` 的分支）
	/// </summary>
	public void _fill()
	{
		if (_loot == null)
		{
			return;
		}
		_show_board_back(_kind != (int)LootDef.Award.NOTE && _kind != (int)LootDef.Award.CREDITS_NOTE);
		_note_back.Visible = false;
		_note_paper.Visible = false;
		_note_art.Visible = false;
		_art.Visible = false;
		_fade.Color = Colors.White;
		// 换版面时把纸条那套改过的文字位置 / 颜色复位
		_place_on_baseline(_title, TITLE_FONT_SIZE, TITLE_BASELINE);
		_title.AddThemeColorOverride("font_color", GOLD_COLOR);
		_clear_packet();
		switch ((LootDef.Award)_kind)
		{
			case LootDef.Award.SEED_PACKET:
				_fill_seed();
				break;
			case LootDef.Award.TROPHY:
				// [GOT_TROPHY] / [TROPHY]；原版第三行按模式与奖杯数在 [CHALLENGE_UNLOCKED] /
				// [GET_MORE_TROPHIES] 之间选，本项目只有一条挑战关、通关后没有新迷你游戏解锁，固定用后者
				_fill_item("你得到了一座奖杯！", "奖杯", "继续收集奖杯吧！",
					LootRegistry.TROPHY_TEXTURE, 1.0f, ITEM_TOP);
				break;
			case LootDef.Award.SHOVEL:
				_fill_item("你得到一把铁铲！", "铁铲", "让你挖出一株植物",
					LootRegistry.SHOVEL_TEXTURE, 1.0f, ITEM_TOP);
				break;
			case LootDef.Award.ALMANAC:
				_fill_item("你发现了大图鉴！", "大图鉴", "记载所有你遇到的植物和僵尸",
					LootRegistry.ALMANAC_TEXTURE, 1.0f, SMALL_ITEM_TOP);
				break;
			case LootDef.Award.CAR_KEYS:
				_fill_item("你发现了疯子戴夫的车钥匙！", "疯子戴夫的车钥匙",
					"你现在可以访问\n疯子戴夫的商店了！",
					LootRegistry.CAR_KEYS_TEXTURE, 1.0f, SMALL_ITEM_TOP);
				break;
			case LootDef.Award.TACO:
				_fill_item("你发现了一个玉米卷！", "玉米卷", "这个玉米卷到底能做什么呢？",
					LootRegistry.TACO_TEXTURE, 1.0f, SMALL_ITEM_TOP);
				break;
			case LootDef.Award.WATERING_CAN:
				_fill_item("你发现了个洒水壶！", "洒水壶", "现在你可以玩\n花园模式了！",
					LootRegistry.WATERING_CAN_TEXTURE, 1.0f, SMALL_ITEM_TOP);
				break;
			case LootDef.Award.NOTE:
				_fill_note();
				break;
			case LootDef.Award.CREDITS_NOTE:
				_fill_credits_note();
				break;
			case LootDef.Award.SILVER_SUNFLOWER:
				_fill_item("你击败了僵尸之王！", "白银向日葵奖杯",
					"祝贺！你成功地挡住了僵尸的进攻！现在，你的草坪安全了……不过这只是暂时的！",
					LootRegistry.SUNFLOWER_TROPHY_TEXTURE, AWARD_SUNFLOWER_SCALE, 130.0f,
					new Rect2(0.0f, 0.0f, LootRegistry.SUNFLOWER_TROPHY_CEL.Size.X,
						LootRegistry.SUNFLOWER_TROPHY_CEL.Size.Y));
				break;
			case LootDef.Award.GOLD_SUNFLOWER:
				_fill_item("你得到了黄金向日葵奖杯", "黄金向日葵奖杯",
					"哇！你赢得了全部的奖杯！现在是时候挑战更多的无限模式了！还有，别忘了照顾你的花园！",
					LootRegistry.SUNFLOWER_TROPHY_TEXTURE, AWARD_SUNFLOWER_SCALE, 130.0f,
					new Rect2(LootRegistry.SUNFLOWER_TROPHY_CEL.Size.X, 0.0f,
						LootRegistry.SUNFLOWER_TROPHY_CEL.Size.X,
						LootRegistry.SUNFLOWER_TROPHY_CEL.Size.Y));
				break;
			case LootDef.Award.MONEY_BAG:
				// 原版没有这一屏（重复通关只掉金币），文案是本项目自己补的
				_fill_item("获得钱袋", "钱袋", "重打过的关卡只给一袋金币。",
					LootRegistry.MONEY_BAG_TEXTURE, 1.0f, ITEM_TOP);
				break;
		}
		_style_buttons();
	}

	/// <summary>
	/// 新植物：整张种子包按 2 倍画在 (350,129)（原版 `DrawAwardSeed()` 的 `SetScale(2,2,350,129)`）
	///
	/// 第三行是植物的一句话说明（原版 `Plant::GetToolTip()` → `[&lt;植物名&gt;_TOOLTIP]`）；
	/// 模组植物没写 `desc` 时退回「阳光 / 冷却」这行统计，别留个空框。
	/// </summary>
	public void _fill_seed()
	{
		_title.Text = "你得到一株新植物！";
		var plant = PlantRegistry.find(ModLoader.Instance.registries, _loot.plant_id);
		_award.Text = _loot.display_name;
		if (plant == null)
		{
			_message.Text = "";
		}
		else if (!string.IsNullOrEmpty(plant.desc))
		{
			_message.Text = plant.desc;
		}
		else
		{
			_message.Text = $"阳光 {plant.sun_cost}　冷却 {_format_seconds(plant.refresh_seconds)} 秒";
		}
		_packet = AssetRegistry.instantiate(PACKET_SCENE) as Control;
		if (_packet == null)
		{
			Log.Error($"颁奖屏：种子包卡面场景实例化失败（{PACKET_SCENE}）");
			return;
		}
		_packet.Name = "Packet";
		_packet.Position = new Vector2(350.0f, 129.0f);
		_packet.Scale = new Vector2(2.0f, 2.0f);
		_content.AddChild(_packet);
		var widget = _packet as SeedPacketWidget;
		if (widget != null && plant != null)
		{
			widget.setup(0, CardDef.from_plant_def(plant));
			widget.set_chooser_mode();
		}
		// 卡面在颁奖屏上只当画看，别抢按钮的点击
		var button = _packet.GetNodeOrNull<Button>("Button");
		if (button != null)
		{
			button.MouseFilter = MouseFilterEnum.Ignore;
		}
	}

	/// <summary>
	/// 纸条：背景 + 信纸 + 这一张的正文图（原版 `aLevel == 10/20/30/40/50` 那几支）
	/// </summary>
	public void _fill_note()
	{
		_note_back.Visible = true;
		_note_paper.Visible = true;
		_note_art.Visible = true;
		_note_index = Mathf.Clamp(_note_index, 1, 5);
		_note_back.Texture = AssetRegistry.get_texture(
			_note_index % 2 == 0 ? "res://pak/images/background2.jpg" : "res://pak/images/background1.jpg");
		_note_back.Size = new Vector2(_panel.Size.X, BOARD_SIZE.Y);
		_note_paper.Position = new Vector2(80.0f, 80.0f);
		// 正文图同样是烘过的 RGBA（颜色 = `ZombieNote*Black`，alpha = 同名的白字幕版）；
		// pak 里 `ZombieNoteN.png` 只是**蒙版**（白字黑底），直接当贴图会铺一块黑底
		var art_path = _note_index == 5
			? "res://assets/image/ui/ui_common/zombie_note_final.png"
			: $"res://assets/image/ui/ui_common/zombie_note_{_note_index}.png";
		_note_art.Texture = AssetRegistry.get_texture(art_path);
		_note_art.Position = _note_art_position(_note_index);
		_note_art.Size = _note_art.Texture != null ? _note_art.Texture.GetSize() : Vector2.Zero;
		_show_note_title();
		_fade.Color = Colors.Black;
	}

	/// <summary>
	/// 主线终点那张「制作名单」纸条（原版 `AWARD_CREDITS_ZOMBIENOTE`：BOSS 背景 + 大写纸条）
	/// </summary>
	public void _fill_credits_note()
	{
		_note_back.Visible = true;
		_note_paper.Visible = true;
		_note_art.Visible = true;
		_note_back.Texture = AssetRegistry.get_texture("res://pak/images/background6boss.jpg");
		_note_back.Size = new Vector2(_panel.Size.X, BOARD_SIZE.Y);
		_note_paper.Position = new Vector2(75.0f, 60.0f);
		// 制作名单也是颜色 + alphagrid 两张（`Credits_ZombieNoteBlack` / `Credits_ZombieNote`），已烘成 RGBA
		_note_art.Texture = AssetRegistry.get_texture(
			"res://assets/image/ui/ui_common/credits_zombie_note.png");
		_note_art.Position = new Vector2(149.0f, 103.0f);
		_note_art.Size = new Vector2(475.0f, 325.0f);
		_show_note_title();
		_fade.Color = Colors.White;
	}

	/// <summary>
	/// 纸条版面的标题（原版 `FONT_DWARVENTODCRAFT24` / `Color(255,200,0)` / 基线 y=70）
	/// </summary>
	public void _show_note_title()
	{
		_title.Text = "你发现了张纸条";
		_title.AddThemeColorOverride("font_color", NOTE_TITLE_COLOR);
		_place_on_baseline(_title, TITLE_FONT_SIZE, NOTE_TITLE_BASELINE);
		_award.Text = "";
		_message.Text = "";
	}

	/// <summary>
	/// 每张纸条的正文图落点（原版 `AwardScreen::Draw()` 里的坐标）
	/// </summary>
	public Vector2 _note_art_position(int index)
	{
		switch (index)
		{
			case 1:
				return new Vector2(131.0f, 132.0f);
			case 2:
				return new Vector2(133.0f, 127.0f);
			case 3:
				return new Vector2(120.0f, 117.0f);
			case 4:
				return new Vector2(102.0f, 117.0f);
			default:
				return new Vector2(114.0f, 138.0f);
		}
	}

	/// <summary>
	/// 一件道具类的版面：标题 / 名字 / 说明 / 居中的贴图
	///
	/// [param top] &gt;= 0 时按原版「贴图顶边落在 top」摆；传 -1 表示按棋盘居中摆（向日葵奖杯）。
	/// </summary>
	public void _fill_item(string title, string award, string message, string texture_path, float scale_value, float top, Rect2 region = default)
	{
		_title.Text = title;
		_award.Text = award;
		_message.Text = message;
		_art.Visible = true;
		var texture = AssetRegistry.get_texture(texture_path);
		if (texture == null)
		{
			Log.Error($"颁奖屏：贴图取不到（{texture_path}）");
			_art.Visible = false;
			return;
		}
		if (region.Size.X > 0.0f)
		{
			var atlas = new AtlasTexture
			{
				Atlas = texture,
				Region = region,
			};
			_art.Texture = atlas;
		}
		else
		{
			_art.Texture = texture;
		}
		// `TextureRect` 只看 size，`scale` 不再叠乘
		_art.Size = _art.Texture.GetSize() * scale_value;
		var y = top >= 0.0f ? top : (BOARD_SIZE.Y - _art.Size.Y) * 0.5f;
		_art.Position = new Vector2((BOARD_SIZE.X - _art.Size.X) * 0.5f, y);
	}

	#endregion

	#region 按钮 / 淡入

	/// <summary>
	/// 按钮文案与右上角按钮的显隐（原版 `AwardScreen::AwardScreen()` 的分支）
	///
	/// 原版按 `GetLevel()`（= 通关关号 + 1）判：15（首通）是「查看图鉴」、25 / 35 / 45 是「继续」，
	/// 其余「下一关」；已经通关过一轮（`HasFinishedAdventure()`）或非冒险模式一律「继续」且不给右上角。
	/// </summary>
	public void _style_buttons()
	{
		if (!_adventure)
		{
			_start_label.Text = "主菜单";
			_menu.Visible = false;
			return;
		}
		var profile = UserManager.Instance.get_current_profile();
		var finished = profile != null && profile.finished_adventure > 0;
		var next_level = _level + 1;
		if (_kind == (int)LootDef.Award.CREDITS_NOTE || finished)
		{
			_start_label.Text = "继续";
			_menu.Visible = false;
			return;
		}
		if (BattleLevels.is_one_of(_level, ALMANAC_AFTER_CLEAR_IDS))
		{
			_start_label.Text = "查看图鉴";
		}
		else if (BattleLevels.is_one_of(_level, CONTINUE_LABEL_CLEAR_IDS))
		{
			_start_label.Text = "继续";
		}
		else
		{
			_start_label.Text = "下一关！";
		}
		// 原版：`!HasFinishedAdventure() && aLevel <= 3` 时不给「主菜单」（前两关一路打下去）
		_menu.Visible = next_level > 3;
	}

	/// <summary>
	/// 淡入：整屏白（纸条是黑）从 1 淡到 0（原版 `mFadeInCounter` 180 帧）
	/// </summary>
	public void _fade_in()
	{
		_fade.Visible = true;
		_fade.Modulate = Colors.White;
		if (_fade_tween != null && _fade_tween.IsValid())
		{
			_fade_tween.Kill();
		}
		_fade_tween = CreateTween();
		_fade_tween.TweenProperty(_fade, "modulate:a", 0.0f, FADE_SECONDS);
		_fade_tween.Finished += () => _fade.Visible = false;
	}

	#endregion

	#region 场景入口（独立场景）

	/// <summary>
	/// 取 `AwardLauncher` 的参数填版面；战利品没登记就回主菜单，不留在空屏
	/// </summary>
	public void _apply_launch_payload(GodotDictionary payload)
	{
		_next_level = payload.ContainsKey("next_level") ? payload["next_level"].AsInt32() : 0;
		var loot_id = payload.ContainsKey("loot_id") ? payload["loot_id"].AsStringName() : new StringName("");
		var loot = LootRegistry.find(ModLoader.Instance.registries, loot_id);
		if (loot == null)
		{
			Log.Error($"颁奖屏：战利品「{loot_id}」取不到，回主菜单");
			BattleLauncher.leave_to_start_menu();
			return;
		}
		present(loot,
			payload.ContainsKey("level") ? payload["level"].AsInt32() : 0,
			!payload.ContainsKey("adventure") || payload["adventure"].AsBool(),
			payload.ContainsKey("award_override") ? payload["award_override"].AsInt32() : -1);
		Log.Info($"颁奖屏：展示 {loot.display_name}（第 {_level} 关 / 下一关 {_next_level}）");
	}

	/// <summary>
	/// 主按钮（原版 `AwardScreen::StartButtonPressed()`）：下一关 / 继续 / 主菜单
	///
	/// 首通第 50 关要**连看两张**：先银向日葵，按「继续」再盖制作名单纸条（原版那一支），
	/// 纸条看完按「继续」进制作名单屏（`CreditsScreen`；原版是整段 reanim 演出，这里是简化版）。
	/// 首通第 15 关例外：按钮是「查看图鉴」，先弹图鉴、关掉再进第 15 关（原版 `DoAlmanacDialog()->WaitForResult()`）。
	/// </summary>
	public void _on_start_pressed()
	{
		if (_closing)
		{
			return;
		}
		if (_kind == (int)LootDef.Award.CREDITS_NOTE)
		{
			// 原版 `AwardScreen::ShowCreditScreen()`：纸条看完进滚名单屏
			_closing = true;
			GlobalUtils.Instance.change_scene(CREDITS_SCENE);
			return;
		}
		if (_adventure && BattleLevels.is_final_boss_level(_level))
		{
			present(_loot, _level, _adventure, (int)LootDef.Award.CREDITS_NOTE);
			return;
		}
		// 原版第 15 关：先弹图鉴（`DoAlmanacDialog()->WaitForResult()`），关掉后同一次按压继续进下一关
		if (_adventure && BattleLevels.is_one_of(_level, ALMANAC_AFTER_CLEAR_IDS) && !_has_finished_adventure())
		{
			_open_almanac_then_next();
			return;
		}
		// 原版 25 / 35 / 42：先进商店（`ShowStoreScreen()->SetupForIntro()`），关掉商店再续打这一关
		if (_adventure && BattleLevels.is_one_of(_level, STORE_AFTER_CLEAR_IDS))
		{
			StoreScreen.award_next_level = _next_level;
			GardenDefs.store_return_scene = "";
			_closing = true;
			GlobalUtils.Instance.change_scene(STORE_SCENE);
			return;
		}
		// 原版 45：`PreNewGame(GAMEMODE_CHALLENGE_ZEN_GARDEN)` + `SetupForZenTutorial()`，
		// 首访教程在花园里走完；离开花园回主菜单，再从冒险续打 5-5
		if (_adventure && BattleLevels.is_one_of(_level, GARDEN_AFTER_CLEAR_IDS))
		{
			_closing = true;
			GlobalUtils.Instance.change_scene(ZEN_GARDEN_SCENE);
			return;
		}
		if (_adventure && _next_level > 0)
		{
			_closing = true;
			var entry = AdventureProgress.build_entry(_next_level);
			if (entry.Count == 0 || !BattleLauncher.enter(entry))
			{
				Log.Error($"颁奖屏：下一关（第 {_next_level} 关）进不去，回主菜单");
				BattleLauncher.leave_to_start_menu();
			}
			return;
		}
		_leave_to_menu();
	}

	/// <summary>
	/// 已经通关过一轮冒险（`finished_adventure &gt; 0`）：图鉴只给首通那次，重打不再弹
	/// </summary>
	private bool _has_finished_adventure()
	{
		var profile = UserManager.Instance.get_current_profile();
		return profile != null && profile.finished_adventure > 0;
	}

	/// <summary>
	/// 第 15 关的「查看图鉴」：图鉴按 overlay 叠上来，关掉（`TreeExited`）后接着进第 15 关
	///
	/// 原版 `AwardScreen::StartButtonPressed()` 在 `aLevel == 15` 时调
	/// `DoAlmanacDialog()->WaitForResult()`，等图鉴关掉才继续 `KillAwardScreen + PreNewGame`。
	/// 图鉴 overlay 关闭时是 `QueueFree()`、不发信号，所以只能挂 `TreeExited`。
	/// </summary>
	private void _open_almanac_then_next()
	{
		var instance = AssetRegistry.instantiate(ALMANAC_SCENE);
		var almanac = instance as Control;
		if (almanac == null)
		{
			Log.Error($"颁奖屏：图鉴场景实例化失败（{ALMANAC_SCENE}），直接进下一关");
			instance?.Free();
			_continue_next_level();
			return;
		}
		almanac.Name = "AlmanacOverlay";
		almanac.Set("overlay_mode", true);
		almanac.TreeExited += _continue_next_level;
		AddChild(almanac);
	}

	/// <summary>
	/// 图鉴关掉后的收尾：进下一关（没下一关就回主菜单）
	/// </summary>
	private void _continue_next_level()
	{
		if (_closing)
		{
			return;
		}
		if (_next_level > 0)
		{
			_closing = true;
			var entry = AdventureProgress.build_entry(_next_level);
			if (entry.Count == 0 || !BattleLauncher.enter(entry))
			{
				Log.Error($"颁奖屏：图鉴关掉后第 {_next_level} 关进不去，回主菜单");
				BattleLauncher.leave_to_start_menu();
			}
			return;
		}
		_leave_to_menu();
	}

	/// <summary>
	/// 右上角「主菜单」
	/// </summary>
	public void _on_menu_pressed()	{
		if (_closing)
		{
			return;
		}
		_leave_to_menu();
	}

	public void _leave_to_menu()
	{
		if (_closing)
		{
			return;
		}
		_closing = true;
		BattleLauncher.leave_to_start_menu();
	}

	#endregion

	#region 内部

	/// <summary>
	/// 颁奖板在视口里铺满：底图左右两截 1:1 贴两沿，中间两段纸面各抽 1px 竖条横向拉开；
	/// 800x600 内容层（奖品框 / 标题 / 按钮）整体右移 `extra / 2` 保持居中，右上角「主菜单」贴右沿。
	/// 4:3（800）时位移为 0、抽条宽 1，逐像素回到原版。
	/// </summary>
	public void _layout_wide()
	{
		if (_panel == null || _content == null)
		{
			return;
		}
		var width = GetViewportRect().Size.X;
		if (width <= 0.0f)
		{
			width = Size.X;
		}
		width = Mathf.Max(width, BOARD_SIZE.X);
		_extra = width - BOARD_SIZE.X;
		var add = _extra * 0.5f;
		_panel.Position = Vector2.Zero;
		_panel.Size = new Vector2(width, BOARD_SIZE.Y);
		_content.Position = new Vector2(add, 0.0f);
		_menu.Position = new Vector2(MENU_RECT.Position.X + _extra, MENU_RECT.Position.Y);
		_note_back.Size = new Vector2(width, BOARD_SIZE.Y);
		_layout_board_back(add);
	}

	/// <summary>底图五截的落点（左截 / 左抽条 / 中段 / 右抽条 / 右截）</summary>
	private void _layout_board_back(float add)
	{
		var c1 = (float)BACK_CUT_LEFT;
		var c2 = (float)BACK_CUT_RIGHT;
		_back_left.Position = Vector2.Zero;
		_back_left.Size = new Vector2(c1, BOARD_SIZE.Y);
		_back_strip_left.Position = new Vector2(c1, 0.0f);
		_back_strip_left.Size = new Vector2(1.0f + add, BOARD_SIZE.Y);
		_back_mid.Position = new Vector2(c1 + 1.0f + add, 0.0f);
		_back_mid.Size = new Vector2(c2 - c1 - 1.0f, BOARD_SIZE.Y);
		_back_strip_right.Position = new Vector2(c2 + add, 0.0f);
		_back_strip_right.Size = new Vector2(1.0f + add, BOARD_SIZE.Y);
		_back_right.Position = new Vector2(c2 + 1.0f + add * 2.0f, 0.0f);
		_back_right.Size = new Vector2(BOARD_SIZE.X - c2 - 1.0f, BOARD_SIZE.Y);
	}

	/// <summary>颁奖板底图的一块（AtlasTexture 切原图，不产新素材）</summary>
	private TextureRect _back_slice(int x, int width)
	{
		var rect = _texture_rect(BACK_TEXTURE);
		rect.Name = $"Back{x}";
		rect.Texture = new AtlasTexture
		{
			Atlas = AssetRegistry.get_texture(BACK_TEXTURE),
			Region = new Rect2(x, 0.0f, width, BOARD_SIZE.Y),
		};
		rect.Size = new Vector2(width, BOARD_SIZE.Y);
		_panel.AddChild(rect);
		return rect;
	}

	/// <summary>整块纸底板（道具 / 奖杯屏）的显隐；纸条屏用 `NoteBack`</summary>
	private void _show_board_back(bool visible)
	{
		_back_left.Visible = visible;
		_back_strip_left.Visible = visible;
		_back_mid.Visible = visible;
		_back_strip_right.Visible = visible;
		_back_right.Visible = visible;
	}

	/// <summary>
	/// 一个 `TextureRect`（默认按贴图原尺寸；路径为空时建个空壳等后面填）
	///
	/// `STRETCH_SCALE`：尺寸只认 `size`（原版 `DrawImage` 的口径，贴图 2 倍图要我们自己去缩）。
	/// </summary>
	public TextureRect _texture_rect(string path)
	{
		var rect = new TextureRect
		{
			MouseFilter = MouseFilterEnum.Ignore,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
		};
		if (!string.IsNullOrEmpty(path))
		{
			rect.Texture = AssetRegistry.get_texture(path);
			if (rect.Texture != null)
			{
				rect.Size = rect.Texture.GetSize();
			}
		}
		return rect;
	}

	/// <summary>
	/// 一块贴图按钮（原版 `IMAGE_SEEDCHOOSER_BUTTON` 那套：底图 + 悬停高光 + 文字）
	/// </summary>
	public TextureButton _make_button(Rect2 rect, string texture_path, string glow_path)
	{
		var button = new TextureButton
		{
			Position = rect.Position,
			Size = rect.Size,
			FocusMode = FocusModeEnum.None,
			MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		var texture = AssetRegistry.get_texture(texture_path);
		button.TextureNormal = texture;
		button.TextureHover = texture;
		button.TexturePressed = texture;
		var glow = _texture_rect(glow_path);
		glow.Name = "Glow";
		glow.Visible = false;
		glow.Size = rect.Size;
		button.AddChild(glow);
		var label = UiStyle.label("", 20, new Color(0.835f, 0.624f, 0.169f));
		label.Name = "Label";
		label.Size = rect.Size;
		label.HorizontalAlignment = HorizontalAlignment.Center;
		label.VerticalAlignment = VerticalAlignment.Center;
		label.MouseFilter = MouseFilterEnum.Ignore;
		button.AddChild(label);
		button.MouseEntered += () => glow.Visible = true;
		button.MouseExited += () => glow.Visible = false;
		return button;
	}

	/// <summary>
	/// 文字描边（原版两行金字各带一圈半透明黑边，见 `*_OUTLINE` 常量）
	/// </summary>
	public void _add_outline(Label label, Color color, int size)
	{
		label.AddThemeColorOverride("font_outline_color", color);
		label.AddThemeConstantOverride("outline_size", size);
	}

	/// <summary>
	/// 把一行字摆到原版基线上
	///
	/// 原版 `TodDrawString` / `ImageFont::DrawStringEx` 的 y 是**基线**（字从 `y - ascent` 起画），
	/// Godot `Label` 没有基线对齐，只能反推绘制矩形：框顶 = 基线 - ascent、框高 = ascent + descent，
	/// 竖直 TOP 对齐后基线正好落在 `baseline`。别改成「居中 + 拍一个框高」去凑，字号一变就又偏。
	/// </summary>
	public void _place_on_baseline(Label label, int font_size, float baseline)
	{
		var face = UiStyle.font();
		var ascent = (float)font_size;
		var descent = 0.0f;
		if (face != null)
		{
			ascent = face.GetAscent(font_size);
			descent = face.GetDescent(font_size);
		}
		label.VerticalAlignment = VerticalAlignment.Top;
		label.Position = new Vector2(0.0f, baseline - ascent);
		label.Size = new Vector2(BOARD_SIZE.X, ascent + descent);
	}

	/// <summary>
	/// 冷却秒数：整数就不带小数点（60 秒 → "60"，7.5 秒 → "7.5"）
	/// </summary>
	public string _format_seconds(float seconds)
	{
		if (Mathf.IsEqualApprox(seconds, Mathf.Round(seconds)))
		{
			return $"{(int)Mathf.Round(seconds)}";
		}
		return seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// 换一件战利品前把上一张卡面拆掉
	/// </summary>
	public void _clear_packet()
	{
		if (_packet != null && IsInstanceValid(_packet))
		{
			_packet.QueueFree();
		}
		_packet = null;
	}

	#endregion
}
