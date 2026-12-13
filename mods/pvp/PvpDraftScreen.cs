using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pvz.Mods.Pvp;

/// <summary>BP 选卡的结果：两边最终的卡组（植物方含固定的那张向日葵）</summary>
public sealed class PvpDraftResult
{
    public Godot.Collections.Array<StringName> plant_deck = new();

    public Godot.Collections.Array<StringName> zombie_deck = new();

    /// <summary>这回开了几个槽（植物方 = 1 + slots、僵尸方 = 1 碑 + slots）</summary>
    public int slots = PvpDraftRules.BASE_SLOTS;
}

/// <summary>
/// 对战 BP 选卡界面 —— HUD 口径照电视版（`PlantsVsZombies-AndroidTV`）。
///
/// 电视版的 BP 不是另画一块面板，而是把**两套 `SeedChooserScreen`** 并排摆出来：
/// 左边植物方、右边僵尸方，各自顶上一条 `SeedBank`（固定卡 + 选到的卡）、下面一块
/// `SeedChooser_Background` 木板，木板里 8 列卡；禁用阶段再叠三样东西
/// （`SeedChooserScreen::DrawBanIcon()` / `VSSetupAddonWidget::Draw()`）：
///
///   · 大号红字「禁用阶段」—— 原版 `[VS_UI_BAN_PHASE_BIG]`，色值 `(205, 0, 0)`；
///   · 禁掉的卡上盖一个红叉（原版 `IMAGE_MP_TARGETS_X` = `vs_targets_x.png`，原尺寸 40x59 盖在卡角）；
///   · 光标 / 名牌换色 —— 原版禁人时把自己的光标切到对方那一柜（`DrawBanIcon` 里
///     `aSelectorImage` 对调），本作单屏一块鼠标，改成「光标画在对方板上、用己方颜色」。
///
/// 版式常量直接抄原版：木板 465x513 摆在 y=87（上面 87 就是卡槽条 `SeedBank.png` 的高度）、
/// 候选 8 列 `x = col * 53 + 22`、行距 70、首行 y = 123、可视区高 420。
///
/// 输入：鼠标点哪张落哪张（点到不该动的一边只弹提示）；僵尸方也能用方向键 + 回车，
/// 所以一个人测两边都能操作。分屏 / 手柄 / 限时选卡（原版 `msTimedDraftMode` 只在联机开）不在本作范围内。
/// </summary>
public partial class PvpDraftScreen : Control
{
    // ── 版式（照原版 SeedChooserScreen / SeedBank） ─────────────────────────

    private const int VIEW_W = 1066;

    private const int VIEW_H = 600;

    private const float BOARD_W = 465.0f;

    private const float BOARD_H = 513.0f;

    // ── 僵尸那一柜（照电视版 `mIsZombieChooser` 那一套） ─────────────────────

    /// <summary>僵尸选卡板的底色图 `IMAGE_SEEDCHOOSER_BACKGROUND2`（315x521，比植物那块窄）</summary>
    private const string ZOMBIE_BOARD_TEXTURE = "res://mods/pvp/assets/image/pvp/zombie_chooser_board.png";

    private const float ZOMBIE_BOARD_W = 315.0f;

    /// <summary>僵尸卡槽条 `IMAGE_ZOMBIE_SEEDBANK`（446x87，右端自带脑子徽章）</summary>
    private const string ZOMBIE_BANK_TEXTURE = "res://mods/pvp/assets/image/pvp/zombie_seedbank.png";

    private const float ZOMBIE_BANK_W = 446.0f;

    /// <summary>僵尸候选 5 列（`SeedChooserScreen::NumColumns()`）、行距 73、首行 128</summary>
    private const int ZOMBIE_COLUMNS = 5;

    private const float ZOMBIE_ROW_STEP = 73.0f;

    private const float ZOMBIE_GRID_TOP = 128.0f;

    /// <summary>僵尸卡槽里卡片的起点：`GetSeedPacketPositionX()` 僵尸那支是 `59*i + 85 - 70`</summary>
    private const float ZOMBIE_BANK_SLOT_X = 15.0f;

    /// <summary>僵尸板标题色（原版 `[CHOOSE_YOUR_ZOMBIES]` 是纯绿 0,255,0）</summary>
    private static readonly Color ZOMBIE_TITLE_COLOR = new(0.0f, 1.0f, 0.0f, 1.0f);

    /// <summary>卡槽条高度 = 木板的上沿（原版 `SeedChooser_Background` 画在 (0,87)）</summary>
    private const float BOARD_TOP = 87.0f;

    private const float SIDE_MARGIN = 8.0f;

    /// <summary>候选列数 / 行距 / 首列 x（原版 `GetSeedPositionInChooser()`，植物 8 列）</summary>
    private const int GRID_COLUMNS = 8;

    private const float COL_STEP = 53.0f;

    private const float ROW_STEP = 70.0f;

    private const float GRID_X = 22.0f;

    private const float GRID_TOP = 123.0f;

    private const float GRID_H = 420.0f;

    private const float CARD_W = 50.0f;

    private const float CARD_H = 70.0f;

    // ── 素材 ────────────────────────────────────────────────────────────────

    private const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

    private const string BOARD_TEXTURE = "res://pak/images/SeedChooser_Background.png";

    private const string BANK_TEXTURE = "res://pak/images/SeedBank.png";

    private const string SILHOUETTE_TEXTURE = "res://pak/images/SeedPacketSilhouette.png";

    /// <summary>禁用红叉（原版 `IMAGE_MP_TARGETS_X`，40x59；电视版解包图，PC 的 `pak/` 里没有）</summary>
    private const string BAN_CROSS_TEXTURE = "res://mods/pvp/assets/image/pvp/vs_targets_x.png";

    /// <summary>红叉尺寸与偏移：抄 `SeedChooserScreen::DrawBanIcon()` 的 `DrawImage(x + 5, y + 5)` 原尺寸</summary>
    private const float BAN_CROSS_OFFSET = 5.0f;

    private const float BAN_CROSS_W = 40.0f;

    private const float BAN_CROSS_H = 59.0f;

    /// <summary>
    /// 光标名牌：原版 `IMAGE_CURSOR_P1_TEXT` / `P2_TEXT`（34x25 / 37x25）和两只小金箭头
    /// （`IMAGE_CURSOR_ARROW_P1` / `P2`，21x14）；电视版解包图，PC 的 `pak/` 里没有。
    /// 摆法照 `SeedChooserScreen::Draw()`：字在光标上方 32 px、箭头在 8 px，箭头上下弹 2 px。
    /// </summary>
    private const string TAG_P1_TEXT = "res://mods/pvp/assets/image/pvp/p1_text.png";

    private const string TAG_P2_TEXT = "res://mods/pvp/assets/image/pvp/p2_text.png";

    private const string TAG_P1_ARROW = "res://mods/pvp/assets/image/pvp/p1_arrow.png";

    private const string TAG_P2_ARROW = "res://mods/pvp/assets/image/pvp/p2_arrow.png";

    private const float TAG_TEXT_TOP = 32.0f;

    private const float TAG_ARROW_TOP = 8.0f;

    private const float TAG_BOB = 2.0f;

    private const string SFX_TAP = "res://pak/sounds/tap.ogg";

    private const string SFX_FLOOP = "res://pak/sounds/floop.ogg";

    /// <summary>「这场地不能选这张」的驳回声（与选边撞同一手时同一个音）</summary>
    private const string SFX_BUZZER = "res://pak/sounds/buzzer.ogg";

    // ── 动画 / 特效（照电视版 `SeedChooserScreen` 的 `Draw()` / `Update()`）────────

    /// <summary>
    /// 选卡光标：原版 `IMAGE_SEED_SELECTOR` / `IMAGE_SEED_SELECTOR_BLUE`（60x80，
    /// `DrawImage(..., cursorX - 8, cursorY - 4, 64, 85)` 画成 64x85；电视版解包图）
    /// </summary>
    private const string SELECTOR_PLANT = "res://mods/pvp/assets/image/pvp/seed_selector.png";

    private const string SELECTOR_ZOMBIE = "res://mods/pvp/assets/image/pvp/seed_selector_blue.png";

    private const float SELECTOR_DX = -8.0f;

    private const float SELECTOR_DY = -4.0f;

    private const float SELECTOR_W = 64.0f;

    private const float SELECTOR_H = 85.0f;

    /// <summary>卡片飞进卡槽：原版 `mTimeEndMotion = mSeedChooserAge + 25`，100 tick/秒 → 0.25 秒</summary>
    private const float FLY_SECONDS = 0.25f;

    /// <summary>
    /// 没轮到自己那一柜的压暗：原版 `TodAnimateCurveFloat(0, 25, mDimCounter, 1.0f, 0.45f, EASE_IN_OUT)`，
    /// 即 0.25 秒从原色压到 45%。
    /// </summary>
    private const float DIM_SCALE = 0.45f;

    private const float DIM_SECONDS = 0.25f;

    /// <summary>原版 `DrawSeedPacket` 的 grayness：已选 / 被禁 55，场地不认 115</summary>
    private const float GRAY_SELECTED = 55.0f;

    private const float GRAY_NOT_ALLOWED = 115.0f;

    // ── 配色（原版：host 名牌黄 / guest 蓝；禁用大字 205,0,0） ───────────────

    private static readonly Color PLANT_COLOR = new(1.0f, 0.95f, 0.06f, 1.0f);

    private static readonly Color ZOMBIE_COLOR = new(0.27f, 0.81f, 1.0f, 1.0f);

    private static readonly Color BAN_COLOR = new(0.80f, 0.0f, 0.0f, 1.0f);

    private static readonly Color PICK_COLOR = new(0.45f, 0.85f, 0.55f, 1.0f);

    /// <summary>一格卡：卡面 + 禁用红叉 + 这一帧该用的灰度（55 / 115 / 255）</summary>
    private sealed class Cell
    {
        public DraftSide side;

        public StringName id;

        public Control root = null;

        public SeedPacketWidget widget = null;

        public TextureRect cross = null;

        /// <summary>开局固定卡（向日葵 / 墓碑）：已经在卡槽里，点它只响 buzzer</summary>
        public bool locked = false;

        /// <summary>原版 `DrawSeedPacket(theGrayness)`：55 已选 / 115 场地不认 / 255 正常</summary>
        public float gray = 255.0f;
    }

    /// <summary>一边的整块 HUD（卡槽条 + 木板 + 候选区 + 光标）</summary>
    private sealed class SideView
    {
        public DraftSide side;

        public Control root = null;

        public Control grid_content = null;

        /// <summary>这一柜的版式（植物 465x513 / 8 列，僵尸 315x521 / 5 列）</summary>
        public float board_w = BOARD_W;

        public float board_x = 0.0f;

        public float grid_x = GRID_X;

        public float grid_top = GRID_TOP;

        public float row_step = ROW_STEP;

        public int columns = GRID_COLUMNS;

        public float grid_h = GRID_H;

        /// <summary>选卡光标（原版 `IMAGE_SEED_SELECTOR` 那圈方框贴图）</summary>
        public TextureRect cursor = null;

        /// <summary>光标顶上的玩家名牌（原版 `IMAGE_CURSOR_P1_TEXT` / `P2_TEXT`）</summary>
        public TextureRect tag_text = null;

        /// <summary>名牌下面的小金箭头（原版 `IMAGE_CURSOR_ARROW_P1` / `P2`，上下弹 2 px）</summary>
        public TextureRect tag_arrow = null;

        public Label title = null;

        public Label counter = null;

        public Label deck = null;

        public Control bank = null;

        /// <summary>木板底图（不是自己回合时压到 45%，见 `DIM_SCALE`）</summary>
        public TextureRect board = null;

        /// <summary>卡槽条底图 / 空槽装饰（一起压暗；卡片不跟它们一层，免得灰度叠两次）</summary>
        public TextureRect bank_back = null;

        public readonly List<Control> bank_decor = new();

        /// <summary>开局固定卡（卡槽第 0 格，原版 `mCrazyDavePicked`）</summary>
        public SeedPacketWidget locked_packet = null;

        public readonly List<Vector2> bank_slots = new();

        public readonly List<SeedPacketWidget> bank_packets = new();

        /// <summary>卡槽里已经落位了几张选出来的卡（飞行中的那张还不算，落位后才补）</summary>
        public int bank_visible = 0;

        public readonly List<Cell> cells = new();

        /// <summary>这一柜的压暗系数（1 = 轮到自己，0.45 = 对方回合）</summary>
        public float dim = 1.0f;

        public float dim_target = 1.0f;
    }

    private readonly Dictionary<StringName, string> _names = new();

    private readonly Dictionary<StringName, CardDef> _zombie_cards = new();

    private PvpDraft _draft = null;

    private SideView _plant = null;

    private SideView _zombie = null;

    private Label _phase = null;

    private Label _turn = null;

    private Label _remaining = null;

    private Label _hint = null;

    private Label _flash_label = null;

    private Label _rule = null;

    private int _cursor_index = 0;

    private string _flash = "";

    private float _flash_left = 0.0f;

    /// <summary>名牌小箭头的上下弹相位（原版 `mCursorBobPhase`）</summary>
    private float _bob = 0.0f;

    /// <summary>当前挂着名牌的那一边（只有出手方的光标才挂）</summary>
    private SideView _tag_view = null;

    /// <summary>箭头不弹时该在的位置（`_Process` 每帧按 sin 偏移）</summary>
    private Vector2 _tag_arrow_base = Vector2.Zero;

    private TaskCompletionSource<PvpDraftResult> _tcs = null;

    private bool _closed = false;

    /// <summary>还在飞的卡（选卡进卡槽的插值动画）；落位才往卡槽补卡</summary>
    private int _flights = 0;

    /// <summary>已经走完、等最后一张飞进卡槽再关界面</summary>
    private bool _finishing = false;

    private float _finish_left = 0.0f;

    private PvpDraftResult _result = null;

    /// <summary>开一场 BP：挂到 [param overlay] 上，等玩家走完流程（中途退出返回 null）</summary>
    public static async Task<PvpDraftResult> run(Node overlay, ModRegistries registries, int slot_count, DraftSide first,
        PvpDraftRules.StageFlags stage = default)
    {
        if (overlay == null)
        {
            Log.Error("[pvp] 没有覆盖层，BP 选卡开不起来");
            return null;
        }
        var screen = new PvpDraftScreen { Name = "PvpDraftScreen" };
        overlay.AddChild(screen);
        var result = await screen.begin(registries, slot_count, first, stage).ConfigureAwait(true);
        if (GodotObject.IsInstanceValid(screen))
        {
            screen.QueueFree();
        }
        return result;
    }

    /// <summary>建界面并等结果</summary>
    public Task<PvpDraftResult> begin(ModRegistries registries, int slot_count, DraftSide first,
        PvpDraftRules.StageFlags stage = default)
    {
        _draft = PvpDraft.create(registries, slot_count, first, stage);
        _tcs = new TaskCompletionSource<PvpDraftResult>();
        // 卡面要等父节点真的进了树再建（`SeedPacketWidget._Ready` 里才取子节点），
        // 所以界面延到本帧的 idle 阶段拼，别在 `_Ready` 里同步拼
        CallDeferred(nameof(_build_ui));
        return _tcs.Task;
    }

    private void _build_ui()
    {
        if (_draft == null || _closed || !IsInsideTree())
        {
            return;
        }
        _build();
        _refresh();
    }

    public override void _ExitTree()
    {
        // 中途退关（关窗口 / 换场景）：让等待方拿到 null，别把流程吊死
        _close(null);
    }

    /// <summary>
    /// 放行等待方（BP 走完 = 结果；中途被摘掉 = null），**统一延到本帧 idle 再 `TrySetResult`**。
    ///
    /// 不能在 `_ExitTree` / 输入回调的调用栈里直接放行：等待方的 `run_flow()` 会顺着同一个栈立刻续跑，
    /// 而那一刻场景树正在删 / 建节点（`Node::data.blocked &gt; 0`），流程里的 `AddChild()` 会被引擎拒掉
    /// ——「Parent node is busy setting up children」（`PvpLevel.run_flow()` 挂对战导演那一步）。
    /// </summary>
    private void _close(PvpDraftResult result)
    {
        if (_closed || _tcs == null)
        {
            return;
        }
        _closed = true;
        var tcs = _tcs;
        Callable.From(() => { tcs.TrySetResult(result); }).CallDeferred();
    }

    #region 建界面

    private Vector2 _view_size()
    {
        var size = Size;
        if (size.X < 800.0f || size.Y < 500.0f)
        {
            return new Vector2(VIEW_W, VIEW_H);
        }
        return size;
    }

    private void _build()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;

        var dim = new ColorRect
        {
            Name = "Dim",
            Color = new Color(0.0f, 0.0f, 0.0f, 0.60f),
            MouseFilter = MouseFilterEnum.Stop,
        };
        dim.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(dim);

        var view = _view_size();
        var left_x = SIDE_MARGIN;
        // 僵尸那一柜按原版 446 宽的卡槽条定位（选卡板 315 只比它窄，居中垫在下面）
        var right_x = Mathf.Max(left_x + BOARD_W + 24.0f, view.X - SIDE_MARGIN - ZOMBIE_BANK_W);

        _plant = _build_side(DraftSide.Plant, left_x, "植物方", PLANT_COLOR);
        _zombie = _build_side(DraftSide.Zombie, right_x, "僵尸方", ZOMBIE_TITLE_COLOR);
        _build_middle(left_x + BOARD_W, right_x);
    }

    private SideView _build_side(DraftSide side, float x, string who, Color color)
    {
        var zombie_side = side == DraftSide.Zombie;
        var view = new SideView
        {
            side = side,
            board_w = zombie_side ? ZOMBIE_BANK_W : BOARD_W,
            board_x = zombie_side ? (ZOMBIE_BANK_W - ZOMBIE_BOARD_W) * 0.5f : 0.0f,
            grid_x = GRID_X,
            grid_top = zombie_side ? ZOMBIE_GRID_TOP : GRID_TOP,
            row_step = zombie_side ? ZOMBIE_ROW_STEP : ROW_STEP,
            columns = zombie_side ? ZOMBIE_COLUMNS : GRID_COLUMNS,
            grid_h = zombie_side ? BOARD_H - (ZOMBIE_GRID_TOP - BOARD_TOP) : GRID_H,
        };
        var root = new Control
        {
            Name = zombie_side ? "ZombieSide" : "PlantSide",
            Position = new Vector2(x, 0.0f),
            Size = new Vector2(view.board_w, VIEW_H),
            MouseFilter = MouseFilterEnum.Pass,
        };
        AddChild(root);
        view.root = root;

        _build_bank(view, side);

        // 木板：植物 `SeedChooser_Background` 465x513 @ y=87；僵尸 `SeedChooser_Background2` 315x521
        var board = new TextureRect
        {
            Name = "Board",
            Texture = AssetRegistry.get_texture(zombie_side ? ZOMBIE_BOARD_TEXTURE : BOARD_TEXTURE),
            Position = new Vector2(view.board_x, BOARD_TOP),
            // 僵尸板原图 521 高，87 起的话底边会掉出屏幕 8 px；纵向压到 513 正好落到 600
            Size = zombie_side ? new Vector2(ZOMBIE_BOARD_W, BOARD_H) : new Vector2(BOARD_W, BOARD_H),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        root.AddChild(board);
        view.board = board;

        // 板头（原版把「选择你的植物 / 僵尸」直接写在木纹上，位置在木板内 y≈110 那条）。
        // 木板上下都带深色描边，给字加一圈黑描边压住木纹，别垫色块（会像贴了块黑胶布）
        view.title = UiStyle.label(who, 13, color);
        view.title.Position = new Vector2(zombie_side ? view.board_x : 20.0f, BOARD_TOP + 14.0f);
        view.title.Size = new Vector2(zombie_side ? ZOMBIE_BOARD_W : 200.0f, 20.0f);
        view.title.HorizontalAlignment = zombie_side ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        view.title.VerticalAlignment = VerticalAlignment.Center;
        view.title.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.85f));
        view.title.AddThemeConstantOverride("outline_size", 4);
        root.AddChild(view.title);

        view.counter = UiStyle.label("", 10, UiStyle.TEXT_MUTED);
        view.counter.Position = new Vector2(zombie_side ? view.board_x + 6.0f : view.board_w - 216.0f, BOARD_TOP + 16.0f);
        view.counter.Size = new Vector2(zombie_side ? ZOMBIE_BOARD_W - 12.0f : 198.0f, 16.0f);
        view.counter.HorizontalAlignment = HorizontalAlignment.Right;
        view.counter.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.85f));
        view.counter.AddThemeConstantOverride("outline_size", 3);
        root.AddChild(view.counter);

        // 候选区（原版裁剪区：植物 443x420 @123、僵尸 315x393 @128）：格子坐标 = 屏幕坐标减这一层的原点
        var clip = new Control
        {
            Name = "GridClip",
            Position = new Vector2(view.board_x, view.grid_top),
            Size = new Vector2(view.board_w - view.board_x * 2.0f, view.grid_h),
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        root.AddChild(clip);

        var content = new Control
        {
            Name = "Grid",
            Position = Vector2.Zero,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        clip.AddChild(content);
        view.grid_content = content;

        _build_grid(view, side);

        view.deck = UiStyle.label("", 11, UiStyle.TEXT_MUTED);
        view.deck.Position = new Vector2(16.0f, 548.0f);
        view.deck.Size = new Vector2(view.board_w - 32.0f, 44.0f);
        if (zombie_side)
        {
            // 僵尸板比植物板高 8 px、又窄 150 px：卡组那行挪进板子下沿的暗底里，
            // 别落到描边上（原版这块板底下没有留写字的地方，这行是本作的说明）
            view.deck.Position = new Vector2(view.board_x + 10.0f, 438.0f);
            view.deck.Size = new Vector2(ZOMBIE_BOARD_W - 20.0f, 64.0f);
            view.deck.AddThemeColorOverride("font_color", new Color(0.82f, 0.84f, 0.95f, 1.0f));
        }
        view.deck.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        root.AddChild(view.deck);

        // 光标框：原版 `IMAGE_SEED_SELECTOR` / `_BLUE`（60x80 画成 64x85，压在卡片外沿）
        view.cursor = new TextureRect
        {
            Name = "Cursor",
            Texture = AssetRegistry.get_texture(SELECTOR_PLANT),
            Position = new Vector2(SELECTOR_DX, SELECTOR_DY),
            Size = new Vector2(SELECTOR_W, SELECTOR_H),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        content.AddChild(view.cursor);

        // 光标名牌（P1 / P2 字 + 小金箭头）：挂在 root 上而不是候选区里，
        // 免得第一行卡的名牌被 `GridClip` 裁掉
        view.tag_text = new TextureRect
        {
            Name = "TagText",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        root.AddChild(view.tag_text);
        view.tag_arrow = new TextureRect
        {
            Name = "TagArrow",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        root.AddChild(view.tag_arrow);
        return view;
    }

    /// <summary>
    /// 顶上一条卡槽：植物 `SeedBank.png` 446x87 横向拉到木板同宽；僵尸 `IMAGE_ZOMBIE_SEEDBANK`
    /// 446x87 原尺寸（右端自带脑子徽章，所以不再另画圆盘）。
    /// 卡位起点也照原版 `GetSeedPacketPositionX()` 分两边：植物 `59*i + 85`、僵尸 `59*i + 15`。
    /// </summary>
    private void _build_bank(SideView view, DraftSide side)
    {
        var zombie_side = side == DraftSide.Zombie;
        var bank_w = zombie_side ? ZOMBIE_BANK_W : BOARD_W;
        var bank = new Control
        {
            Name = "Bank",
            Position = Vector2.Zero,
            Size = new Vector2(bank_w, BOARD_TOP),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        view.root.AddChild(bank);
        view.bank = bank;

        var back = new TextureRect
        {
            Texture = AssetRegistry.get_texture(zombie_side ? ZOMBIE_BANK_TEXTURE : BANK_TEXTURE),
            Position = Vector2.Zero,
            Size = new Vector2(bank_w, BOARD_TOP),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        bank.AddChild(back);
        view.bank_back = back;

        // 卡位：6 张走原版 59 步长；开了额外卡槽（7 张）原版收紧到 51（`51*i + 79 - 68`）
        var slot_count = _draft.slots;
        var step = slot_count > 6 ? 51.0f : 59.0f;
        var start = zombie_side
            ? (slot_count > 6 ? 11.0f : ZOMBIE_BANK_SLOT_X)
            : 85.0f;
        for (var index = 0; index < slot_count; index++)
        {
            var pos = new Vector2(start + index * step, 8.0f);
            view.bank_slots.Add(pos);

            // 空槽：先压一块暗底，再盖上原版卡影（`SeedPacketSilhouette` 本身只有 10% 不透明度）
            var well = new Panel
            {
                Name = $"Well{index}",
                Position = pos,
                Size = new Vector2(CARD_W, CARD_H),
                MouseFilter = MouseFilterEnum.Ignore,
            };
            well.AddThemeStyleboxOverride("panel", UiStyle.box(new Color(0.0f, 0.0f, 0.0f, 0.22f), 5, new Color(1.0f, 1.0f, 1.0f, 0.05f), 1));
            bank.AddChild(well);
            view.bank_decor.Add(well);

            var shadow = new TextureRect
            {
                Name = $"Slot{index}",
                Texture = AssetRegistry.get_texture(SILHOUETTE_TEXTURE),
                Position = pos,
                Size = new Vector2(CARD_W, CARD_H),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            bank.AddChild(shadow);
            view.bank_decor.Add(shadow);
        }

        _build_locked_packet(view, side);
    }

    /// <summary>
    /// 卡槽第 0 格那张固定卡：原版 `VSAutoPickResourceGen()` 在选卡界面一开出来就把
    /// 向日葵 / 墓碑写进 `mSeedsInBank = 1`、记成 `mCrazyDavePicked`（拿不掉），
    /// 所以在候选池里那一格一直是「已选」的灰卡，卡槽里则是一张正常亮度的卡。
    /// </summary>
    private void _build_locked_packet(SideView view, DraftSide side)
    {
        if (_draft == null || !_draft.locked || view.bank_slots.Count == 0)
        {
            return;
        }
        var id = side == DraftSide.Plant ? _draft.locked_plant : _draft.locked_zombie;
        var card = side == DraftSide.Plant ? _plant_card_by_id(id) : _zombie_card(id);
        if (card == null)
        {
            Log.Warn($"[pvp] BP 固定卡 {id} 建不出卡面，第 0 格留空");
            return;
        }
        var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
        if (packet == null)
        {
            Log.Error("[pvp] BP 界面：固定卡卡面取不到");
            return;
        }
        packet.Name = "LockedPacket";
        packet.Position = view.bank_slots[0];
        packet.PivotOffset = new Vector2(CARD_W * 0.5f, CARD_H * 0.5f);
        packet.MouseFilter = MouseFilterEnum.Ignore;
        view.bank.AddChild(packet);
        packet.setup(0, card);
        packet.set_chooser_mode();
        packet.MouseFilter = MouseFilterEnum.Ignore;
        view.locked_packet = packet;
    }

    private void _build_grid(SideView view, DraftSide side)
    {
        var count = side == DraftSide.Plant ? _draft.plant_pool.Count : _draft.zombie_pool.Count;
        var rows = Mathf.Max(1, Mathf.CeilToInt((float)count / view.columns));
        var content = view.grid_content;
        content.Size = new Vector2(view.board_w, rows * view.row_step);
        // 候选多到一屏放不下（模组塞卡）时整片等比缩小，别让行数顶出木板
        var scale = rows * view.row_step > view.grid_h ? view.grid_h / (rows * view.row_step) : 1.0f;
        content.Scale = new Vector2(scale, scale);

        for (var index = 0; index < count; index++)
        {
            CardDef card;
            StringName id;
            if (side == DraftSide.Plant)
            {
                card = _display_plant_card(_draft.plant_pool[index]);
                id = card != null ? card.id : new StringName("");
            }
            else
            {
                id = _draft.zombie_pool[index];
                card = _zombie_card(id);
            }
            if (card == null)
            {
                continue;
            }
            _names[id] = card.display_name;

            var cell = new Cell
            {
                side = side,
                id = id,
                locked = _draft.is_locked(side, id),
                root = new Control
                {
                    Name = $"{side}{index}",
                    Position = new Vector2(
                        view.grid_x + index % view.columns * COL_STEP,
                        index / view.columns * view.row_step),
                    Size = new Vector2(CARD_W, CARD_H),
                    MouseFilter = MouseFilterEnum.Ignore,
                },
            };
            content.AddChild(cell.root);

            var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
            if (packet == null)
            {
                Log.Error("[pvp] BP 界面：种子包场景取不到");
                continue;
            }
            // 先进树再 setup：卡面的子节点是 `_Ready` 里取的
            cell.root.AddChild(packet);
            packet.setup(index, card);
            packet.set_chooser_mode();
            packet.MouseFilter = MouseFilterEnum.Stop;
            packet.clicked += _ => _on_card_clicked(side, id);
            if (cell.locked)
            {
                // 原版悬停这张时 `ShowToolTip()` 会带一行 `[CRAZY_DAVE_WANTS]` 的警告
                packet.tooltip_warning = "固定卡 · 已经替你放进卡槽，拿不掉";
            }
            cell.widget = packet;

            cell.cross = new TextureRect
            {
                Name = "BanCross",
                Texture = AssetRegistry.get_texture(BAN_CROSS_TEXTURE),
                Position = new Vector2(BAN_CROSS_OFFSET, BAN_CROSS_OFFSET),
                Size = new Vector2(BAN_CROSS_W, BAN_CROSS_H),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale,
                MouseFilter = MouseFilterEnum.Ignore,
                Visible = false,
            };
            cell.root.AddChild(cell.cross);

            view.cells.Add(cell);
        }
    }

    /// <summary>中间那条竖栏：阶段大字 / 轮到谁 / 还剩几手 / 操作提示</summary>
    private void _build_middle(float left, float right)
    {
        var width = Mathf.Max(96.0f, right - left);

        var cap = UiStyle.label("对战 · BP 选卡", 11, UiStyle.TEXT_MUTED);
        cap.Position = new Vector2(left, 10.0f);
        cap.Size = new Vector2(width, 18.0f);
        cap.HorizontalAlignment = HorizontalAlignment.Center;
        AddChild(cap);

        _phase = UiStyle.label("", 24, Colors.White);
        _phase.Position = new Vector2(left, 34.0f);
        _phase.Size = new Vector2(width, 58.0f);
        _phase.HorizontalAlignment = HorizontalAlignment.Center;
        _phase.VerticalAlignment = VerticalAlignment.Center;
        _phase.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _phase.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.9f));
        _phase.AddThemeConstantOverride("outline_size", 4);
        AddChild(_phase);

        _turn = UiStyle.label("", 12, Colors.White);
        _turn.Position = new Vector2(left, 96.0f);
        _turn.Size = new Vector2(width, 46.0f);
        _turn.HorizontalAlignment = HorizontalAlignment.Center;
        _turn.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        AddChild(_turn);

        _remaining = UiStyle.label("", 12, UiStyle.TEXT_MUTED);
        _remaining.Position = new Vector2(left, 146.0f);
        _remaining.Size = new Vector2(width, 20.0f);
        _remaining.HorizontalAlignment = HorizontalAlignment.Center;
        AddChild(_remaining);

        _hint = UiStyle.label("点该动的卡\n方向键移框\n回车落子", 10, UiStyle.TEXT_MUTED);
        _hint.Position = new Vector2(left + 4.0f, 180.0f);
        _hint.Size = new Vector2(width - 8.0f, 70.0f);
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        _hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        AddChild(_hint);

        _flash_label = UiStyle.label("", 11, UiStyle.TEXT_CAPTURING);
        _flash_label.Position = new Vector2(left + 2.0f, 300.0f);
        _flash_label.Size = new Vector2(width - 4.0f, 80.0f);
        _flash_label.HorizontalAlignment = HorizontalAlignment.Center;
        _flash_label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        AddChild(_flash_label);

        _rule = UiStyle.label("", 10, UiStyle.TEXT_MUTED);
        _rule.Position = new Vector2(left, VIEW_H - 70.0f);
        _rule.Size = new Vector2(width, 58.0f);
        _rule.HorizontalAlignment = HorizontalAlignment.Center;
        _rule.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        AddChild(_rule);
    }

    /// <summary>植物卡套上当前配平口径的对战价（卡面上写的价要和进场后的卡槽一致）</summary>
    private static CardDef _display_plant_card(CardDef source)
    {
        if (source == null)
        {
            return null;
        }
        var copy = source.plant_def != null ? CardDef.from_plant_def(source.plant_def) : source;
        return PvpRules.apply_vs_plant_balance(copy, (PvpRules.BalanceMode)PvpSettings.balance_mode,
            PvpSettings.is_night());
    }

    /// <summary>僵尸方卡 id → 当前配平口径的卡（墓碑卡也走这一条入口；缓存一份，卡槽和候选区共用）</summary>
    private CardDef _zombie_card(StringName id)
    {
        if (_zombie_cards.TryGetValue(id, out var cached))
        {
            return cached;
        }
        var card = PvpRules.make_card_spec(ModLoader.Instance.registries, id,
            (PvpRules.BalanceMode)PvpSettings.balance_mode)?.card;
        if (card != null)
        {
            _zombie_cards[id] = card;
        }
        return card;
    }

    #endregion

    #region 交互

    private void _on_card_clicked(DraftSide side, StringName id)
    {
        if (_draft == null || _draft.finished)
        {
            return;
        }
        if (_draft.target_side != side)
        {
            _show_flash(_draft.current_action == DraftAction.Ban
                ? "这一手要禁对方的卡"
                : "这一手要选自己的卡");
            return;
        }
        // 固定卡：原版点它只响示范音 + 闪提示（`mCrazyDavePicked` 那张拿不掉）
        if (_draft.is_locked(side, id))
        {
            _show_flash("这张是固定的，已经替你放进卡槽");
            _play(SFX_BUZZER);
            return;
        }
        if (!_draft.is_legal(id))
        {
            if (_draft.is_blocked_by_stage(id))
            {
                _show_flash("这张在这个场地不能选");
                _play(SFX_BUZZER);
                return;
            }
            _show_flash("这张已经选掉 / 禁掉了");
            return;
        }
        var was_ban = _draft.current_action == DraftAction.Ban;
        _draft.commit(id);
        _after_commit(side, id, was_ban);
    }

    public override void _Input(InputEvent @event)
    {
        if (_draft == null || _draft.finished || @event is not InputEventKey key || !key.Pressed || key.Echo)
        {
            return;
        }
        var handled = false;
        switch (key.Keycode)
        {
            case Key.Left:
                _move_cursor(-1, 0);
                handled = true;
                break;
            case Key.Right:
                _move_cursor(1, 0);
                handled = true;
                break;
            case Key.Up:
                _move_cursor(0, -1);
                handled = true;
                break;
            case Key.Down:
                _move_cursor(0, 1);
                handled = true;
                break;
            case Key.Enter:
            case Key.KpEnter:
                _commit_cursor();
                handled = true;
                break;
        }
        if (handled)
        {
            GetViewport().SetInputAsHandled();
        }
    }

    private SideView _view_of(DraftSide side)
    {
        return side == DraftSide.Plant ? _plant : _zombie;
    }

    private List<Cell> _cells_of(DraftSide side)
    {
        return _view_of(side)?.cells ?? new List<Cell>();
    }

    private void _move_cursor(int dx, int dy)
    {
        var cells = _cells_of(_draft.target_side);
        if (cells.Count == 0)
        {
            return;
        }
        var view = _view_of(_draft.target_side);
        var columns = view != null ? view.columns : GRID_COLUMNS;
        var rows = Mathf.CeilToInt((float)cells.Count / columns);
        var col = Mathf.Clamp(_cursor_index % columns + dx, 0, columns - 1);
        var row = Mathf.Clamp(_cursor_index / columns + dy, 0, rows - 1);
        _cursor_index = Mathf.Min(row * columns + col, cells.Count - 1);
        _refresh_cursor();
    }

    private void _commit_cursor()
    {
        var was_ban = _draft.current_action == DraftAction.Ban;
        var cells = _cells_of(_draft.target_side);
        if (cells.Count == 0)
        {
            // 界面还没拼好（探针直接跑规则）：按池子顺序取第一张合法的
            var fallback = _first_legal(_draft.target_side);
            if (fallback == new StringName(""))
            {
                return;
            }
            var fallback_side = _draft.target_side;
            _draft.commit(fallback);
            _after_commit(fallback_side, fallback, was_ban);
            return;
        }
        var cell = cells[Mathf.Clamp(_cursor_index, 0, cells.Count - 1)];
        if (_draft.is_locked(cell.side, cell.id))
        {
            _show_flash("这张是固定的，不能选也不能禁");
            _play(SFX_BUZZER);
            _snap_cursor_to_legal();
            return;
        }
        if (!_draft.is_legal(cell.id))
        {
            if (_draft.is_blocked_by_stage(cell.id))
            {
                _show_flash("这张在这个场地不能选，换个格子");
                _play(SFX_BUZZER);
                _snap_cursor_to_legal();
                return;
            }
            _show_flash("这张已经选掉 / 禁掉了，换个格子");
            _snap_cursor_to_legal();
            return;
        }
        var side = cell.side;
        var id = cell.id;
        _draft.commit(id);
        _after_commit(side, id, was_ban);
    }

    private StringName _first_legal(DraftSide side)
    {
        if (side == DraftSide.Plant)
        {
            foreach (var card in _draft.plant_pool)
            {
                if (card != null && _draft.is_legal(card.id))
                {
                    return card.id;
                }
            }
        }
        else
        {
            foreach (var id in _draft.zombie_pool)
            {
                if (_draft.is_legal(id))
                {
                    return id;
                }
            }
        }
        return new StringName("");
    }

    private void _after_commit(DraftSide side, StringName id, bool was_ban)
    {
        // 原版：禁用 `FOLEY_FLOOP`、选卡 `SOUND_TAP`
        _play(was_ban ? SFX_FLOOP : SFX_TAP);
        if (!_draft.finished && _cursor_index >= _cells_of(_draft.target_side).Count)
        {
            _cursor_index = 0;
        }
        if (!_draft.finished)
        {
            _snap_cursor_to_legal();
        }
        // 选卡：先让那张卡从候选格飞进卡槽（原版 `SEED_FLYING_TO_BANK`，25 tick），落位后再补卡
        if (!was_ban)
        {
            _start_flight(side, id);
        }
        _refresh();
        if (_draft.finished)
        {
            _finish();
        }
    }

    /// <summary>
    /// 选走的卡从候选格飞进卡槽（原版 `ClickedSeedInChooser` 把 `mSeedState` 置成
    /// `SEED_FLYING_TO_BANK`，`Update()` 每 tick 按 `TodAnimateCurve(EASE_IN_OUT)` 从
    /// `mStartX/mStartY` 插到 `mEndX/mEndY`，25 tick 落位后 `LandFlyingSeed()` 换成 `SEED_IN_BANK`）。
    ///
    /// 本作在落位那一拍才真正往卡槽里补卡（`bank_visible`），所以飞行中的这张不会和卡槽里的
    /// 那张同时出现；连点两张也不会错位（先飞先落，落一张补一张）。
    /// </summary>
    private void _start_flight(DraftSide side, StringName id)
    {
        var view = _view_of(side);
        var picks = side == DraftSide.Plant ? _draft.plant_picks : _draft.zombie_picks;
        if (view == null)
        {
            return;
        }
        var cell = _find_cell(side, id);
        var slot = picks.Count - 1 + (_draft.locked ? 1 : 0);
        if (cell == null || cell.root == null || !IsInstanceValid(cell.root)
            || slot < 0 || slot >= view.bank_slots.Count || !IsInsideTree())
        {
            view.bank_visible = picks.Count;
            return;
        }
        var card = side == DraftSide.Plant ? _plant_card_by_id(id) : _zombie_card(id);
        var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
        if (card == null || packet == null)
        {
            view.bank_visible = picks.Count;
            return;
        }
        packet.Name = "FlyingPacket";
        packet.MouseFilter = MouseFilterEnum.Ignore;
        // 先进树再 setup：卡面的子节点是 `_Ready` 里取的
        view.root.AddChild(packet);
        packet.setup(slot, card);
        packet.set_chooser_mode();
        packet.MouseFilter = MouseFilterEnum.Ignore;
        packet.Size = new Vector2(CARD_W, CARD_H);
        packet.Position = view.root.GetGlobalTransform().AffineInverse() * cell.root.GetGlobalRect().Position;

        _flights++;
        var tween = CreateTween();
        tween.TweenProperty(packet, "position", view.bank_slots[slot], FLY_SECONDS)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.InOut);
        tween.TweenCallback(Callable.From(() =>
        {
            _flights = Mathf.Max(0, _flights - 1);
            if (GodotObject.IsInstanceValid(packet))
            {
                packet.QueueFree();
            }
            if (view.root != null && GodotObject.IsInstanceValid(view.root))
            {
                view.bank_visible = Mathf.Min(picks.Count, view.bank_visible + 1);
                _refresh_bank(view);
            }
            _try_close();
        }));
    }

    private Cell _find_cell(DraftSide side, StringName id)
    {
        foreach (var cell in _cells_of(side))
        {
            if (cell.id == id)
            {
                return cell;
            }
        }
        return null;
    }

    /// <summary>把光标挪到这个池子里第一张还能动的卡</summary>
    private void _snap_cursor_to_legal()
    {
        var cells = _cells_of(_draft.target_side);
        for (var i = 0; i < cells.Count; i++)
        {
            if (_draft.is_legal(cells[i].id))
            {
                _cursor_index = i;
                return;
            }
        }
        _cursor_index = 0;
    }

    private void _refresh_cursor()
    {
        if (_plant == null || _zombie == null)
        {
            return;
        }
        var target = _draft.target_side;
        var active = _view_of(target);
        var other = _view_of(target == DraftSide.Plant ? DraftSide.Zombie : DraftSide.Plant);
        if (_draft.finished || active.cells.Count == 0)
        {
            _plant.cursor.Visible = false;
            _zombie.cursor.Visible = false;
            _hide_tag(_plant);
            _hide_tag(_zombie);
            return;
        }
        other.cursor.Visible = false;
        _hide_tag(other);

        var index = Mathf.Clamp(_cursor_index, 0, active.cells.Count - 1);
        var cell = active.cells[index];
        if (cell.root == null || !IsInstanceValid(cell.root))
        {
            active.cursor.Visible = false;
            _hide_tag(active);
            return;
        }

        // 原版 `mSelectorImage = (player == mSecondPlayerGamepadIndex) ? _BLUE : _PLANT`，
        // 禁用阶段再对调一次（`if (mBanningPhase) swap`）：这里按「出手方」选图，
        // 植物 → 黄框、僵尸 → 蓝框，禁对方时图跟着换成出手方那张
        var selector = _draft.current_side == DraftSide.Plant ? SELECTOR_PLANT : SELECTOR_ZOMBIE;
        var texture = AssetRegistry.get_texture(selector);
        if (texture != null)
        {
            active.cursor.Texture = texture;
        }
        active.cursor.Position = cell.root.Position + new Vector2(SELECTOR_DX, SELECTOR_DY);
        active.cursor.Visible = true;
        _place_tag(active, cell);
    }

    /// <summary>
    /// 名牌挂到光标上方（原版 `SeedChooserScreen::Draw()` 里那段：字在 `cursorY - 32`、
    /// 箭头在 `cursorY - 8` 上下弹 2 px）。名字取**出手方**（`_draft.current_side`），
    /// 所以禁人阶段光标停在对面那柜时，名牌仍是正在操作的那位玩家。
    /// </summary>
    private void _place_tag(SideView view, Cell cell)
    {
        var plant_turn = _draft.current_side == DraftSide.Plant;
        var text = AssetRegistry.get_texture(plant_turn ? TAG_P1_TEXT : TAG_P2_TEXT);
        var arrow = AssetRegistry.get_texture(plant_turn ? TAG_P1_ARROW : TAG_P2_ARROW);
        if (view.tag_text == null || view.tag_arrow == null || text == null || arrow == null)
        {
            return;
        }
        var center_x = view.board_x + view.grid_x + cell.root.Position.X + CARD_W * 0.5f;
        var card_top = view.grid_top + cell.root.Position.Y;

        view.tag_text.Texture = text;
        view.tag_text.Size = text.GetSize();
        view.tag_text.Position = new Vector2(center_x - text.GetWidth() * 0.5f, card_top - TAG_TEXT_TOP);
        view.tag_text.Visible = true;

        view.tag_arrow.Texture = arrow;
        view.tag_arrow.Size = arrow.GetSize();
        _tag_arrow_base = new Vector2(center_x - arrow.GetWidth() * 0.5f, card_top - TAG_ARROW_TOP);
        view.tag_arrow.Position = _tag_arrow_base;
        view.tag_arrow.Visible = true;
        _tag_view = view;
    }

    private void _hide_tag(SideView view)
    {
        if (view == null)
        {
            return;
        }
        if (view.tag_text != null && IsInstanceValid(view.tag_text))
        {
            view.tag_text.Visible = false;
        }
        if (view.tag_arrow != null && IsInstanceValid(view.tag_arrow))
        {
            view.tag_arrow.Visible = false;
        }
        if (_tag_view == view)
        {
            _tag_view = null;
        }
    }

    private void _show_flash(string text)
    {
        _flash = text ?? "";
        _flash_left = 1.6f;
        _refresh_texts();
    }

    public override void _Process(double delta)
    {
        var step = (float)delta;
        // 名牌小箭头：原版 `aBounce = sinf(mCursorBobPhase * 5) * 2`
        _bob += step;
        if (_tag_view != null && _tag_view.tag_arrow != null && IsInstanceValid(_tag_view.tag_arrow))
        {
            _tag_view.tag_arrow.Position = _tag_arrow_base + new Vector2(0.0f, Mathf.Sin(_bob * 5.0f) * TAG_BOB);
        }

        // 压暗 + 每格灰度（原版 `mDimCounter` / `DrawSeedPacket(grayness)`）
        _tick_dim(step);

        if (_finishing && (_flights == 0 || (_finish_left -= step) <= 0.0f))
        {
            _close(_result);
        }

        if (_flash_left <= 0.0f)
        {
            return;
        }
        _flash_left -= step;
        if (_flash_left <= 0.0f)
        {
            _flash = "";
            _refresh_texts();
        }
    }

    /// <summary>
    /// 逐帧逼近两侧的压暗系数，并把「底子灰度 + 这一格自己的灰度」按原版公式折成
    /// `Modulate`：原版 `aConvertedGrayness = ((aBaseColor.r + aBaseColor.g + aBaseColor.b) / 3
    /// + theGrayness) / 2`（只在 VS 模式下走这条，免得 0.45 的底再乘 55/255 叠成死黑）。
    /// </summary>
    private void _tick_dim(float step)
    {
        var speed = (1.0f - DIM_SCALE) / DIM_SECONDS;
        if (_plant != null)
        {
            _apply_side_dim(_plant, Mathf.MoveToward(_plant.dim, _plant.dim_target, speed * step));
        }
        if (_zombie != null)
        {
            _apply_side_dim(_zombie, Mathf.MoveToward(_zombie.dim, _zombie.dim_target, speed * step));
        }
    }

    private void _apply_side_dim(SideView view, float dim)
    {
        view.dim = dim;
        var base255 = dim * 255.0f;
        // 底图 / 卡槽条 / 空槽 / 光标：原版直接拿 `aBaseColor` 画（不折灰度）
        var base_color = new Color(dim, dim, dim, 1.0f);
        if (view.board != null && IsInstanceValid(view.board))
        {
            view.board.Modulate = base_color;
        }
        if (view.bank_back != null && IsInstanceValid(view.bank_back))
        {
            view.bank_back.Modulate = base_color;
        }
        foreach (var decor in view.bank_decor)
        {
            if (decor != null && IsInstanceValid(decor))
            {
                decor.Modulate = base_color;
            }
        }
        if (view.cursor != null && IsInstanceValid(view.cursor))
        {
            view.cursor.Modulate = base_color;
        }
        // 卡面：底子 + 卡自己的灰度折一半（原版 `DrawPacket` 的 `aConvertedGrayness`）
        if (_draft == null)
        {
            return;
        }
        var banning = _draft.current_action == DraftAction.Ban;
        var active = view.dim_target >= 1.0f;
        foreach (var cell in view.cells)
        {
            if (cell.widget != null && IsInstanceValid(cell.widget))
            {
                // 「场地不认这张」原版是**盖掉**折半后的值：轮到你这柜 115、不是你 55
                cell.widget.Modulate = cell.gray == GRAY_NOT_ALLOWED
                    ? _flat_gray(active ? GRAY_NOT_ALLOWED : GRAY_SELECTED)
                    : _card_gray(base255, cell.gray);
            }
        }
        if (view.locked_packet != null && IsInstanceValid(view.locked_packet))
        {
            view.locked_packet.Modulate = banning ? _flat_gray(GRAY_NOT_ALLOWED) : _card_gray(base255, 255.0f);
        }
        foreach (var packet in view.bank_packets)
        {
            if (packet != null && IsInstanceValid(packet))
            {
                // 禁用阶段卡槽里的卡直接盖成 115（原版 `if (mBanningPhase) aConvertedGrayness = 115`）
                packet.Modulate = banning ? _flat_gray(GRAY_NOT_ALLOWED) : _card_gray(base255, 255.0f);
            }
        }
    }

    /// <summary>不折底色的灰度（原版那两处「盖掉」用的 115 / 55）</summary>
    private static Color _flat_gray(float gray255)
    {
        var v = gray255 / 255.0f;
        return new Color(v, v, v, 1.0f);
    }

    private static Color _card_gray(float base255, float gray255)
    {
        var v = (base255 + gray255) * 0.5f / 255.0f;
        return new Color(v, v, v, 1.0f);
    }

    #endregion

    /// <summary>探针 / 调试用：把剩下每一手都按规则自动落掉（每次取第一张合法的）</summary>
    public void auto_play()
    {
        if (_draft == null)
        {
            return;
        }
        var guard = 0;
        while (!_draft.finished && guard++ < 400)
        {
            var side = _draft.target_side;
            var action = _draft.current_action;
            var id = _first_legal(side);
            if (id == new StringName("") || !_draft.commit(id))
            {
                _draft.skip();
                continue;
            }
            // 走正常那一套：选卡也放「飞进卡槽」的动画（探针在窗口模式下连带把 tween 跑一遍）
            _after_commit(side, id, action == DraftAction.Ban);
        }
        if (_draft.finished && !_closed)
        {
            _finish();
        }
    }

    #region 刷新

    private void _refresh()
    {
        if (_draft == null)
        {
            return;
        }
        if (_plant != null)
        {
            _refresh_cells(_plant);
            _refresh_bank(_plant);
        }
        if (_zombie != null)
        {
            _refresh_cells(_zombie);
            _refresh_bank(_zombie);
        }
        _refresh_texts();
        _refresh_cursor();
    }

    private void _refresh_cells(SideView view)
    {
        foreach (var cell in view.cells)
        {
            if (cell.widget == null || !IsInstanceValid(cell.widget))
            {
                continue;
            }
            var gone = cell.side == DraftSide.Plant
                ? _draft.plant_gone.Contains(cell.id)
                : _draft.zombie_gone.Contains(cell.id);
            var picked = cell.side == DraftSide.Plant
                ? _draft.plant_picks.Contains(cell.id)
                : _draft.zombie_picks.Contains(cell.id);
            if (cell.locked || picked)
            {
                // 已经在卡槽里（选走的 / 开局固定的那张）：候选格留一张压暗的整卡，
                // 原版 `DrawSeedPacket(grayness = 55)`；被禁的再叠红叉
                cell.gray = GRAY_SELECTED;
                cell.cross.Visible = gone && !picked;
                continue;
            }
            if (gone)
            {
                // 被禁的卡：候选格同样压到 55（`SEED_BANNED` 走 `mSeedState != SEED_IN_CHOOSER` 那支）+ 红叉
                cell.gray = GRAY_SELECTED;
                cell.cross.Visible = true;
                continue;
            }
            // 场上不认的卡：留在柜里但压暗（原版僵尸柜 115/255），点它只 buzzer
            if (_draft.is_blocked_by_stage(cell.id))
            {
                cell.gray = GRAY_NOT_ALLOWED;
                cell.cross.Visible = false;
                continue;
            }
            cell.gray = 255.0f;
            cell.cross.Visible = false;
        }
    }

    /// <summary>卡槽条：按选卡顺序补，槽位数 = 这一边最终要的卡数（电视版对战 6 / 额外卡槽 7）。
    /// 只**增量**补新落槽的那张 —— 整条重建会让前面的卡每选一张就闪一下。</summary>
    private void _refresh_bank(SideView view)
    {
        if (view == null || view.bank == null || !IsInstanceValid(view.bank))
        {
            return;
        }
        var picks = view.side == DraftSide.Plant ? _draft.plant_picks : _draft.zombie_picks;
        // 第 0 格让给固定卡；只补已经落位的（飞行中的那张由 `bank_visible` 挡着）
        var offset = _draft.locked ? 1 : 0;
        var visible = Mathf.Clamp(view.bank_visible, 0, picks.Count);
        while (view.bank_packets.Count < visible)
        {
            var index = view.bank_packets.Count;
            var slot = offset + index;
            if (slot >= view.bank_slots.Count)
            {
                break;
            }
            var card = view.side == DraftSide.Plant ? _plant_card_by_id(picks[index]) : _zombie_card(picks[index]);
            if (card == null)
            {
                break;
            }
            var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
            if (packet == null)
            {
                Log.Error("[pvp] BP 界面：卡槽卡面取不到");
                return;
            }
            packet.Name = $"Bank{slot}";
            packet.Position = view.bank_slots[slot];
            packet.MouseFilter = MouseFilterEnum.Ignore;
            view.bank.AddChild(packet);
            packet.setup(slot, card);
            packet.set_chooser_mode();
            packet.MouseFilter = MouseFilterEnum.Ignore;
            view.bank_packets.Add(packet);
        }
    }

    private CardDef _plant_card_by_id(StringName id)
    {
        foreach (var card in _draft.plant_pool)
        {
            if (card != null && card.id == id)
            {
                return _display_plant_card(card);
            }
        }
        return null;
    }

    private void _refresh_texts()
    {
        if (_draft == null || _plant == null)
        {
            return;
        }

        if (_draft.finished)
        {
            _phase.Text = "选卡完成";
            _phase.AddThemeColorOverride("font_color", PICK_COLOR);
            _turn.Text = "";
            _remaining.Text = "";
            _hint.Text = "";
            _flash_label.Text = "";
            _rule.Text = "";
            _refresh_side_labels(_plant, false);
            _refresh_side_labels(_zombie, false);
            return;
        }

        var side = _draft.current_side;
        var action = _draft.current_action;
        var target = _draft.target_side;
        var left = _draft.remaining(side, action);

        // 原版大号红字「禁用阶段」只在这一段出现（`[VS_UI_BAN_PHASE_BIG]`，色 205,0,0）
        if (action == DraftAction.Ban)
        {
            _phase.Text = "禁用阶段";
            _phase.AddThemeColorOverride("font_color", BAN_COLOR);
            _turn.Text = $"{_who(side)}\n禁 {_who(target)}";
            _turn.AddThemeColorOverride("font_color", side == DraftSide.Plant ? PLANT_COLOR : ZOMBIE_COLOR);
        }
        else
        {
            _phase.Text = "选卡阶段";
            _phase.AddThemeColorOverride("font_color", Colors.White);
            _turn.Text = $"{_who(side)}\n选自己的卡";
            _turn.AddThemeColorOverride("font_color", side == DraftSide.Plant ? PLANT_COLOR : ZOMBIE_COLOR);
        }
        _remaining.Text = $"还剩 {left} 手";
        _hint.Text = "点该动的卡\n方向键移框\n回车落子";
        _flash_label.Text = _flash;
        _rule.Text = $"每边禁 {PvpDraftRules.BANS_PER_SIDE} 张\n每边选 {_draft.pick_slots} 张\n第 0 格开局固定";

        _refresh_side_labels(_plant, !_draft.finished && side == DraftSide.Plant);
        _refresh_side_labels(_zombie, !_draft.finished && side == DraftSide.Zombie);
    }

    private void _refresh_side_labels(SideView view, bool active)
    {
        var picks = view.side == DraftSide.Plant ? _draft.plant_picks.Count : _draft.zombie_picks.Count;
        var gone = view.side == DraftSide.Plant ? _draft.plant_gone.Count : _draft.zombie_gone.Count;
        var bans = Mathf.Max(0, gone - picks);
        view.counter.Text = $"禁 {bans}/{PvpDraftRules.BANS_PER_SIDE} · 选 {picks}/{_draft.pick_slots}";
        view.counter.AddThemeColorOverride("font_color", active ? Colors.White : new Color(1.0f, 1.0f, 1.0f, 0.62f));

        var color = view.side == DraftSide.Plant ? PLANT_COLOR : ZOMBIE_COLOR;
        view.title.Text = active ? $"{_who(view.side)}  ◀ 轮到你" : _who(view.side);
        view.title.AddThemeColorOverride("font_color", active ? color : new Color(color, 0.72f));

        // 压暗跟「这一手在动哪一柜」走（`_draft.target_side`，和光标同一个口径）：禁对方时**自己那柜变暗**、
        // 对面那柜亮着；选卡时才是自己亮、对面暗。原版 `mDimCounter` 0→25 tick、1.0→0.45，
        // 这里在 `_Process` 里逐帧逼近。`active` 只管板头的「轮到你」与计数颜色，不参与压暗。
        var lit = !_draft.finished && _draft.target_side == view.side;
        view.dim_target = lit ? 1.0f : DIM_SCALE;

        view.deck.Text = _deck_text(view.side);
    }

    private string _deck_text(DraftSide side)
    {
        var picks = side == DraftSide.Plant ? _draft.plant_picks : _draft.zombie_picks;
        if (picks.Count == 0 && !_draft.locked)
        {
            return "卡组：还没选";
        }
        var names = new List<string>();
        if (_draft.locked)
        {
            // 第 0 格那张不占手数，但确实在卡组里 —— 明确标出来，别让人以为是漏选
            var locked_id = side == DraftSide.Plant ? _draft.locked_plant : _draft.locked_zombie;
            var locked_name = _names.TryGetValue(locked_id, out var n) && !string.IsNullOrEmpty(n)
                ? n
                : locked_id.ToString();
            names.Add(locked_name + "（固定）");
        }
        foreach (var id in picks)
        {
            names.Add(_names.TryGetValue(id, out var name) && !string.IsNullOrEmpty(name) ? name : id.ToString());
        }
        return "卡组：" + string.Join(" / ", names);
    }

    private static string _who(DraftSide side)
    {
        return side == DraftSide.Plant ? "植物方" : "僵尸方";
    }

    private static void _play(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream == null || SoundManager.Instance == null)
        {
            return;
        }
        SoundManager.Instance.play_sfx_with_pool(stream);
    }

    #endregion

    private void _finish()
    {
        if (_closed || _finishing)
        {
            return;
        }
        _result = new PvpDraftResult
        {
            plant_deck = _draft.plant_deck(),
            zombie_deck = _draft.zombie_deck(),
            slots = _draft.slots,
        };
        Log.Info($"[pvp] BP 结束：植物 {_result.plant_deck.Count} 张、僵尸 {_result.zombie_deck.Count} 张");
        // 最后一张还在飞就等它落位（原版也是 `LandFlyingSeed()` 落位后才允许开始），
        // 但最多等 0.6 秒，别因为一段 tween 卡住整局
        _finishing = true;
        _finish_left = 0.6f;
        _try_close();
    }

    private void _try_close()
    {
        if (!_finishing || _closed)
        {
            return;
        }
        if (_flights == 0)
        {
            _close(_result);
        }
    }
}
