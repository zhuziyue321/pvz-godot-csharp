using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 关卡奖励颁奖屏（原版 `Lawn/Widget/AwardScreen.cpp`）。
///
/// 点开战利品、棋盘淡出之后盖上来的一整屏：新植物卡 / 奖杯 / 铁铲 / 年鉴 / 车钥匙 /
/// 玉米卷 / 洒水壶 / 僵尸纸条 / 银·金向日葵，各有各的版面（原版 `AwardScreen::Draw()` 的分支）。
///
/// 版面按原版 800x600 板坐标摆，整块在窗口里居中（超宽屏两边留黑边）。
/// 文案一律照原版中文 LawnStrings 的键（`[NEW_PLANT]` / `[GOT_TROPHY]` / `[FOUND_NOTE]` …；
/// 字符串表在原版 `properties/LawnStrings.txt`），改字先查那张表，别自己写。
/// 例外只有两处：`MONEY_BAG` 这一屏原版没有、奖杯第三行的模式判定没接，注释里都标了。
///
/// 用法（`AwardLauncher.enter()` 切进来的整屏场景）：
///   AwardLauncher.enter({loot_id, level, adventure, award_override, next_level})
///   ## 本场景 _ready() 里 AwardLauncher.take()，填版面、接按钮
///   ## 「下一关 / 继续」→ 下一关战斗场景（`BattleLauncher`）/ 终关第二屏（制作名单纸条）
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

	public const string BACK_TEXTURE = "res://pak/images/AwardScreen_Back.jpg";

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

	private TextureRect _back = null;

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
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:113");
	}

	#region 装配

	/// <summary>
	/// 静态骨架：黑边 / 底板 / 三行文字 / 放画的槽 / 两个按钮 / 白场
	/// </summary>
	public void _build()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:125");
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
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:222");
	}

	/// <summary>
	/// 按奖励类型填版面（原版 `AwardScreen::Draw()` 的分支）
	/// </summary>
	public void _fill()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:238");
	}

	/// <summary>
	/// 新植物：整张种子包按 2 倍画在 (350,129)（原版 `DrawAwardSeed()` 的 `SetScale(2,2,350,129)`）
	///
	/// 第三行是植物的一句话说明（原版 `Plant::GetToolTip()` → `[&lt;植物名&gt;_TOOLTIP]`）；
	/// 模组植物没写 `desc` 时退回「阳光 / 冷却」这行统计，别留个空框。
	/// </summary>
	public void _fill_seed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:303");
	}

	/// <summary>
	/// 纸条：背景 + 信纸 + 这一张的正文图（原版 `aLevel == 10/20/30/40/50` 那几支）
	/// </summary>
	public void _fill_note()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:333");
	}

	/// <summary>
	/// 主线终点那张「制作名单」纸条（原版 `AWARD_CREDITS_ZOMBIENOTE`：BOSS 背景 + 大写纸条）
	/// </summary>
	public void _fill_credits_note()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:354");
	}

	/// <summary>
	/// 纸条版面的标题（原版 `FONT_DWARVENTODCRAFT24` / `Color(255,200,0)` / 基线 y=70）
	/// </summary>
	public void _show_note_title()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:371");
	}

	/// <summary>
	/// 每张纸条的正文图落点（原版 `AwardScreen::Draw()` 里的坐标）
	/// </summary>
	public Vector2 _note_art_position(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:380");
	}

	/// <summary>
	/// 一件道具类的版面：标题 / 名字 / 说明 / 居中的贴图
	///
	/// [param top] &gt;= 0 时按原版「贴图顶边落在 top」摆；传 -1 表示按棋盘居中摆（向日葵奖杯）。
	/// </summary>
	public void _fill_item(string title, string award, string message, string texture_path, float scale_value, float top, Rect2 region = default)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:397");
	}

	#endregion

	#region 按钮 / 淡入

	/// <summary>
	/// 按钮文案与右上角按钮的显隐（原版 `AwardScreen::AwardScreen()` 的分支）
	///
	/// 原版按 `GetLevel()`（= 通关关号 + 1）判：15 / 25 / 35 / 45 是「继续」（15 原本是「查看图鉴」），
	/// 其余「下一关」；已经通关过一轮（`HasFinishedAdventure()`）或非冒险模式一律「继续」且不给右上角。
	/// </summary>
	public void _style_buttons()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:427");
	}

	/// <summary>
	/// 淡入：整屏白（纸条是黑）从 1 淡到 0（原版 `mFadeInCounter` 180 帧）
	/// </summary>
	public void _fade_in()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:449");
	}

	#endregion

	#region 场景入口（独立场景）

	/// <summary>
	/// 取 `AwardLauncher` 的参数填版面；战利品没登记就回主菜单，不留在空屏
	/// </summary>
	public void _apply_launch_payload(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:462");
	}

	/// <summary>
	/// 主按钮（原版 `AwardScreen::StartButtonPressed()`）：下一关 / 继续 / 主菜单
	///
	/// 首通第 50 关要**连看两张**：先银向日葵，按「继续」再盖制作名单纸条（原版那一支），
	/// 看完纸条回主菜单（原版进滚名单屏，本项目没做）。
	/// </summary>
	public void _on_start_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:480");
	}

	/// <summary>
	/// 右上角「主菜单」
	/// </summary>
	public void _on_menu_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:500");
	}

	public void _leave_to_menu()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:506");
	}

	#endregion

	#region 内部

	/// <summary>
	/// 800x600 版面在窗口里居中（超宽屏两边留黑边；窗口尺寸变了跟着挪）
	/// </summary>
	public void _center_panel()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:516");
	}

	/// <summary>
	/// 一个 `TextureRect`（默认按贴图原尺寸；路径为空时建个空壳等后面填）
	///
	/// `STRETCH_SCALE`：尺寸只认 `size`（原版 `DrawImage` 的口径，贴图 2 倍图要我们自己去缩）。
	/// </summary>
	public TextureRect _texture_rect(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:525");
	}

	/// <summary>
	/// 一块贴图按钮（原版 `IMAGE_SEEDCHOOSER_BUTTON` 那套：底图 + 悬停高光 + 文字）
	/// </summary>
	public TextureButton _make_button(Rect2 rect, string texture_path, string glow_path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:538");
	}

	/// <summary>
	/// 文字描边（原版两行金字各带一圈半透明黑边，见 `*_OUTLINE` 常量）
	/// </summary>
	public void _add_outline(Label label, Color color, int size)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:566");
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
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:576");
	}

	/// <summary>
	/// 冷却秒数：整数就不带小数点（60 秒 → "60"，7.5 秒 → "7.5"）
	/// </summary>
	public string _format_seconds(float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:589");
	}

	/// <summary>
	/// 换一件战利品前把上一张卡面拆掉
	/// </summary>
	public void _clear_packet()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_screen.gd:596");
	}

	#endregion
}
