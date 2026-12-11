using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 选关界面（原版 `ChallengeScreen`，实现见 `Lawn/Widget/ChallengeScreen.cpp`）
///
/// 三页共用本场景，进页时写静态变量 `requested_page`：
///   · 迷你游戏 → `ChallengeDefs.PAGE_CHALLENGE`（原版 `CHALLENGE_PAGE_CHALLENGE`）
///   · 解谜     → `ChallengeDefs.PAGE_PUZZLE`
///   · 生存     → `ChallengeDefs.PAGE_SURVIVAL`
///
/// 画面基准：800x600 的居中 `Stage`（原版 `BOARD_WIDTH/BOARD_HEIGHT`），窗口比 800 宽时
/// 底图 `BG`（根级 `NinePatchRect`）只把正中那 1x1 像素横向拉开补满视口 —— 四边补边
/// 左 400 / 右 399 / 上 299 / 下 300，其余部分与原图 1:1，卡片与标题的 800 坐标一个都不动；
/// 纵向恒 600，center 只拉 1 倍等于不拉。
/// （原版宽屏是 `mWideScreenOffsetX` 左右露底，本仓库不留黑边。）
///
/// 卡片的坐标 / 尺寸全部照 C++：`38 + col*155`，迷你游戏与解谜页 `93 + row*119`、
/// 生存页 `125 + row*145`，卡 104x115、窗框 118x120 画在 -6,-2。
///
/// 卡片三种状态（原版 `DrawButton` 的 `AccomplishmentsNeeded &lt;= 1` 分支）：
///   · 还差 2 个以上奖杯 → 只画一张空卡（`Challenge_Blank`），没有窗框 / 缩略图 / 名字；
///   · 还差 1 个（下一关）→ 缩略图压成灰 92,92,92 + 窗框 + 名字「?」+ 锁头；
///   · 已解锁 → 缩略图 + 窗框 + 真名；已通关挂奖杯、无尽关挂最高记录。
///
/// 裁剪（记在 `docs/备忘.md`）：
///   · 原版的 Limbo（极限）页与作弊键没搬，三页内容都放得下 `SetView(14,91,771,476)`，
///     所以连滚动条一起省了；
///   · 关卡本体没移植，点已解锁卡片只给一次提示，不进关。
///
/// 移植自 `src/menus/challenge_screen/challenge_screen.gd`
/// （`extends Control` / `class_name ChallengeScreen`）；关卡表复用 `core/battle/ChallengeDefs.cs`。
/// </summary>
public partial class ChallengeScreen : Control
{
    /// <summary>进页前要写的静态页号（`GlobalUtils.change_scene()` 传不了参数）</summary>
    public static int requested_page = ChallengeDefs.PAGE_CHALLENGE;

    /// <summary>回主菜单的场景路径</summary>
    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";

    public const string CARD_BASE_PATH = "res://pak/images/Challenge_Blank.png";
    public const string CARD_FRAME_PATH = "res://pak/images/Challenge_Window.png";
    public const string CARD_FRAME_HOVER_PATH = "res://pak/images/Challenge_Window_Highlight.png";
    public const string LOCK_PATH = "res://pak/images/lock.png";
    public const string LOCK_OPEN_PATH = "res://pak/images/lock_open.png";
    public const string TROPHY_PATH = "res://pak/images/MiniGame_trophy.png";
    public const string THUMBNAIL_CHALLENGE_PATH = "res://pak/images/Challenge_Thumbnails.jpg";
    public const string THUMBNAIL_SURVIVAL_PATH = "res://pak/images/Survival_Thumbnails.jpg";
    public const string FONT_PATH = "res://assets/fonts/方正少儿_GBK.ttf";

    public const string SFX_BUTTONCLICK = "res://pak/sounds/buttonclick.ogg";

    /// <summary>原版开锁瞬间的 `FOLEY_PAPER`</summary>
    public const string SFX_PAPER = "res://pak/sounds/paper.ogg";

    /// <summary>卡片排布（原版 `ChallengeScreen` 构造里的三组常量）</summary>
    public static readonly Vector2 CARD_SIZE = new(104.0f, 115.0f);

    public static readonly Vector2 FRAME_OFFSET = new(-6.0f, -2.0f);
    public static readonly Vector2 FRAME_SIZE = new(118.0f, 120.0f);
    public const float COLUMN_STEP = 155.0f;
    public const float COLUMN_ORIGIN = 38.0f;

    /// <summary>迷你游戏 / 解谜页行距 119、首行 93；生存页行距 145、首行 125</summary>
    public const float ROW_STEP_COMPACT = 119.0f;

    public const float ROW_ORIGIN_COMPACT = 93.0f;
    public const float ROW_STEP_SURVIVAL = 145.0f;
    public const float ROW_ORIGIN_SURVIVAL = 125.0f;

    /// <summary>锁图标：原版 `TodDrawImageScaledF(IMAGE_LOCK, x+24, y+9, 0.7, 0.7)`</summary>
    public static readonly Vector2 LOCK_OFFSET = new(24.0f, 9.0f);

    public const float LOCK_SCALE = 0.7f;
    public static readonly Vector2 LOCK_SIZE = new(80.0f, 80.0f);
    public static readonly Vector2 TROPHY_SIZE = new(72.0f, 71.0f);

    /// <summary>原版 `mLockShakeX/Y = RandRangeFloat(-2, 2)`</summary>
    public const float LOCK_SHAKE_RANGE = 2.0f;

    /// <summary>原版 `mColors[COLOR_LABEL]`：普通 42,42,90；高亮 250,40,40</summary>
    public static readonly Color NAME_COLOR = Color.Color8(42, 42, 90);

    public static readonly Color NAME_HOVER_COLOR = Color.Color8(250, 40, 40);

    /// <summary>原版 `g-&gt;SetColor(Color(92, 92, 92))`：锁住 / 抖动时缩略图被压成这个灰</summary>
    public static readonly Color LOCKED_TINT = Color.Color8(92, 92, 92);

    /// <summary>无尽关最高记录：原版先画白描边字体再画 `Color(255,0,0)`</summary>
    public static readonly Color RECORD_COLOR = Color.Color8(255, 0, 0);

    public const int NAME_FONT_SIZE = 12;
    public const int RECORD_FONT_SIZE = 12;
    public const int TOOLTIP_FONT_SIZE = 12;

    /// <summary>解锁动画（原版 `Update()` 每 10ms 一 tick：100 tick 抖动 + 50 tick 开锁淡出）</summary>
    public const float UNLOCK_SHAKE_TIME = 1.0f;

    public const float UNLOCK_FADE_TIME = 0.5f;

    public static readonly Vector2 STAGE_SIZE = new(800.0f, 600.0f);

    /// <summary>悬停锁住的「下一关」时原版 ToolTipWidget 的文案（`LawnStrings.txt`）</summary>
    public const string TOOLTIP_FINISH_ADVENTURE = "完成冒险模式后解锁";

    public const string TOOLTIP_MORE_CHALLENGE = "再完成1个迷你游戏来解锁";
    public const string TOOLTIP_MORE_SCARY_POTTER = "再获得一个花瓶终结者奖杯来解锁";
    public const string TOOLTIP_MORE_IZOMBIE = "再获得一个僵尸公敌奖杯来解锁";
    public const string TOOLTIP_MORE_SURVIVAL = "再获得一个生存模式奖杯来解锁";
    public const string TOOLTIP_SURVIVAL_10 = "获得10个生存模式奖杯后解锁";

    /// <summary>提示条停留时间（原版没有，见 `docs/备忘.md` 的裁剪）</summary>
    public const float HINT_DURATION = 2.0f;

    private enum UnlockPhase
    {
        Off,
        Shake,
        Fade,
    }

    /// <summary>一张卡的节点集合（源版用 `set_meta` 挂在卡片上，这里收成一个类）</summary>
    private sealed class CardNodes
    {
        public Control root;
        public TextureRect blank;
        public Control content;
        public Control overlay;
        public TextureButton frame;
        public TextureRect thumb;
        public Label name_label;
        public TextureRect lock_icon;
        public TextureRect trophy;
        public Label record;
    }

    private Control _stage;
    private Label _title;
    private Label _trophy_label;
    private Control _cards;
    private Label _hint;
    private TextureButton _back_button;

    /// <summary>当前页号</summary>
    private int _page = ChallengeDefs.PAGE_CHALLENGE;

    /// <summary>关卡下标 → 卡片节点集合（刷新锁定态时用）</summary>
    private readonly Dictionary<int, CardNodes> _cards_by_index = new();

    /// <summary>提示的残留计时</summary>
    private float _hint_timer = 0.0f;

    /// <summary>正在抖动 / 开锁的关卡下标（-1 = 没有）</summary>
    private int _unlock_index = -1;
    private UnlockPhase _unlock_phase = UnlockPhase.Off;

    /// <summary>从抖动开始算的累计时长（秒）</summary>
    private float _unlock_time = 0.0f;

    /// <summary>鼠标当前悬停的关卡下标</summary>
    private int _hovered_index = -1;

    /// <summary>锁图标 / 开锁图标 / 窗框两张态（每帧取太啰嗦，进页时取一次）</summary>
    private Texture2D _lock_texture;
    private Texture2D _lock_open_texture;
    private Texture2D _frame_normal_texture;
    private Texture2D _frame_hover_texture;

    /// <summary>返回键文字（原版 `mTextDownOffsetX/Y = 1`：按下时文字挪 1px）</summary>
    private Label _back_label;

    /// <summary>悬停提示框（原版 ToolTipWidget：米黄底 + 黑边 + 黑字）</summary>
    private Panel _tooltip;
    private Label _tooltip_label;

    public override void _Ready()
    {
        // 原版 ChallengeScreen 一进来就切选卡曲（`Music.cpp` 的 CHOOSE_YOUR_SEEDS 也供小游戏 / 解谜页用）
        SoundManager.Instance.make_sure_music(MusicTracks.MUSIC_TUNE_CHOOSE_YOUR_SEEDS);
        _stage = GetNode<Control>("Stage");
        _title = GetNode<Label>("Stage/Title");
        _trophy_label = GetNode<Label>("Stage/TrophyLabel");
        _cards = GetNode<Control>("Stage/View/Cards");
        _hint = GetNode<Label>("Stage/Hint");
        _back_button = GetNode<TextureButton>("Stage/BackButton");

        _page = requested_page;
        _title.Text = _page_title(_page);
        _lock_texture = AssetRegistry.get_texture(LOCK_PATH);
        _lock_open_texture = AssetRegistry.get_texture(LOCK_OPEN_PATH);
        _frame_normal_texture = AssetRegistry.get_texture(CARD_FRAME_PATH);
        _frame_hover_texture = AssetRegistry.get_texture(CARD_FRAME_HOVER_PATH);
        _back_label = GetNode<Label>("Stage/BackButton/Label");
        _wire_back_button();
        _build_tooltip();
        _build_cards();
        _start_unlock_animation();
        _refresh_state();
        _hint.Visible = false;
        Log.Info($"选关界面：第 {_page} 页「{_page_title(_page)}」（共 {ChallengeDefs.indices_of_page(_page).Count} 关）");
    }

    public override void _Process(double delta)
    {
        if (_hint_timer > 0.0f)
        {
            _hint_timer -= (float)delta;
            if (_hint_timer <= 0.0f)
            {
                _hint.Visible = false;
            }
        }
        _update_unlock((float)delta);
    }

    //region 页面搭建
    private void _wire_back_button()
    {
        _back_button.Pressed += _on_back_pressed;
        // 原版 `ChallengeScreen::ButtonPress` 对返回键与卡片都播 `SOUND_BUTTONCLICK`（按下时，不是松开）
        _back_button.ButtonDown += () => _play_sfx(SFX_BUTTONCLICK);
        _back_button.ButtonDown += () => _set_back_label_offset(new Vector2(1.0f, 1.0f));
        _back_button.ButtonUp += () => _set_back_label_offset(Vector2.Zero);
        _back_button.MouseExited += () => _set_back_label_offset(Vector2.Zero);
    }

    /// <summary>返回键文字的原版按下位移（`mTextDownOffsetX/Y = 1`）</summary>
    private void _set_back_label_offset(Vector2 offset)
    {
        _back_label.Position = offset;
    }

    private void _build_tooltip()
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(1.0f, 1.0f, 200.0f / 255.0f, 1.0f),
            BorderColor = Colors.Black,
        };
        style.SetBorderWidthAll(1);

        _tooltip = new Panel
        {
            Name = "ToolTip",
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _tooltip.AddThemeStyleboxOverride("panel", style);
        _stage.AddChild(_tooltip);

        _tooltip_label = new Label
        {
            Name = "Label",
            Position = new Vector2(5.0f, 2.0f),
            // 原版 `ToolTipWidget::GetLines` 只在空格处断行，中文提示串没有空格 → 单行不折
            AutowrapMode = TextServer.AutowrapMode.Off,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _style_label(_tooltip_label, TOOLTIP_FONT_SIZE, Colors.Black);
        _tooltip.AddChild(_tooltip_label);
    }

    private void _build_cards()
    {
        foreach (int index in ChallengeDefs.indices_of_page(_page))
        {
            var card = _make_card(index, _entry(index));
            _cards.AddChild(card.root);
            _cards_by_index[index] = card;
        }
    }

    /// <summary>
    /// 一张卡片：空卡底板 + 内容层（缩略图 + 窗框）+ 覆盖层（名字 / 锁 / 奖杯 / 记录）
    ///
    /// 分层照原版绘制顺序（缩略图 → 窗框 → 名字 → 锁 / 奖杯）；按下时内容层与覆盖层
    /// 一起往右下挪 1px（原版 `DrawButton` 的 `aPosX++; aPosY++`），窗框跟着一起挪。
    /// </summary>
    private CardNodes _make_card(int index, GodotDictionary entry)
    {
        var card = new CardNodes
        {
            root = new Control
            {
                Name = $"Card{index}",
                Size = CARD_SIZE,
                Position = new Vector2(
                    COLUMN_ORIGIN + (float)entry["col"].AsInt32() * COLUMN_STEP,
                    _row_origin() + (float)entry["row"].AsInt32() * _row_step()),
            },
        };

        card.blank = new TextureRect
        {
            Name = "Blank",
            Texture = AssetRegistry.get_texture(CARD_BASE_PATH),
            Size = CARD_SIZE,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        card.root.AddChild(card.blank);

        card.content = new Control
        {
            Name = "Content",
            Size = CARD_SIZE,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        card.root.AddChild(card.content);

        card.thumb = new TextureRect
        {
            Name = "Thumb",
            Texture = _thumbnail_for(index),
            Position = new Vector2(13.0f, 4.0f),
            Size = ChallengeDefs.THUMBNAIL_SIZE,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        card.content.AddChild(card.thumb);

        card.frame = new TextureButton
        {
            Name = "Frame",
            TextureNormal = _frame_normal_texture,
            TextureHover = _frame_hover_texture,
            TexturePressed = _frame_hover_texture,
            Position = FRAME_OFFSET,
            Size = FRAME_SIZE,
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        card.frame.ButtonDown += () => _on_card_down(index);
        card.frame.ButtonUp += () => _on_card_up(index);
        card.frame.Pressed += () => _on_card_pressed(index);
        card.frame.MouseEntered += () => _on_card_hover(index, true);
        card.frame.MouseExited += () => _on_card_hover(index, false);
        card.content.AddChild(card.frame);

        card.overlay = new Control
        {
            Name = "Overlay",
            Size = CARD_SIZE,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        card.root.AddChild(card.overlay);

        // 名字：原版 `Rect(aPosX+6, aPosY+76, 94, 28)`，居中（有换行时纵向居中）
        card.name_label = new Label
        {
            Name = "Name",
            Position = new Vector2(6.0f, 76.0f),
            Size = new Vector2(94.0f, 30.0f),
            AutowrapMode = TextServer.AutowrapMode.Arbitrary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _style_label(card.name_label, NAME_FONT_SIZE, NAME_COLOR);
        card.overlay.AddChild(card.name_label);

        card.lock_icon = new TextureRect
        {
            Name = "Lock",
            Texture = _lock_texture,
            Position = LOCK_OFFSET,
            Size = LOCK_SIZE,
            Scale = new Vector2(LOCK_SCALE, LOCK_SCALE),
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        card.overlay.AddChild(card.lock_icon);

        card.trophy = new TextureRect
        {
            Name = "Trophy",
            Texture = AssetRegistry.get_texture(TROPHY_PATH),
            Position = FRAME_OFFSET,
            Size = TROPHY_SIZE,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        card.overlay.AddChild(card.trophy);

        // 无尽关的最高记录：生存记「最长波数」、解谜无尽记轮数（原版两套画法）
        card.record = new Label
        {
            Name = "Record",
            AutowrapMode = TextServer.AutowrapMode.Arbitrary,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        card.record.AddThemeColorOverride("font_outline_color", Colors.White);
        card.record.AddThemeConstantOverride("outline_size", 2);
        _style_label(card.record, RECORD_FONT_SIZE, RECORD_COLOR);
        if (_page == ChallengeDefs.PAGE_SURVIVAL)
        {
            card.record.Position = new Vector2(0.0f, 15.0f);
            card.record.Size = new Vector2(96.0f, 86.0f);
            card.record.VerticalAlignment = VerticalAlignment.Top;
        }
        else
        {
            card.record.Position = new Vector2(0.0f, 34.0f);
            card.record.Size = new Vector2(96.0f, 28.0f);
            card.record.VerticalAlignment = VerticalAlignment.Center;
        }
        card.overlay.AddChild(card.record);

        return card;
    }

    /// <summary>缩略图：图集按 80x65 切一格（生存页用另一张图集）</summary>
    private Texture2D _thumbnail_for(int index)
    {
        var path = _page == ChallengeDefs.PAGE_SURVIVAL ? THUMBNAIL_SURVIVAL_PATH : THUMBNAIL_CHALLENGE_PATH;
        var atlas = AssetRegistry.get_texture(path);
        if (atlas == null)
        {
            return null;
        }
        var region = new Rect2(
            new Vector2((float)ChallengeDefs.icon_of(index) * ChallengeDefs.THUMBNAIL_SIZE.X, 0.0f),
            ChallengeDefs.THUMBNAIL_SIZE);
        return new AtlasTexture { Atlas = atlas, Region = region };
    }

    private float _row_origin()
    {
        return _page == ChallengeDefs.PAGE_SURVIVAL ? ROW_ORIGIN_SURVIVAL : ROW_ORIGIN_COMPACT;
    }

    private float _row_step()
    {
        return _page == ChallengeDefs.PAGE_SURVIVAL ? ROW_STEP_SURVIVAL : ROW_STEP_COMPACT;
    }

    private void _style_label(Label label, int font_size, Color color)
    {
        var font = AssetRegistry.get_font(FONT_PATH);
        if (font != null)
        {
            label.AddThemeFontOverride("font", font);
        }
        label.AddThemeFontSizeOverride("font_size", font_size);
        label.AddThemeColorOverride("font_color", color);
    }
    //endregion

    //region 解锁 / 奖杯
    /// <summary>
    /// 原版 `ChallengeScreen::AccomplishmentsNeeded`：在 `MoreTrophiesNeeded` 之上给
    /// 「已通关冒险、生存奖杯 7~9 个」的无尽生存开一个「只差 1 个」的口子。
    /// 原版还连带判断 `GetNumTrophies(LAST_STAND) &lt; 5` 与 `!IsTrialStageLocked()`：
    /// 本仓库没有 Last Stand 页（恒为 0）与试玩关（恒 false），这两项省掉。
    /// </summary>
    private int _trophies_needed(int index)
    {
        var needed = _more_trophies_needed(index);
        if (_page == ChallengeDefs.PAGE_SURVIVAL && ChallengeDefs.is_endless(index)
            && needed <= 3 && _trophy_count() < 10 && _has_finished_adventure())
        {
            return 1;
        }
        return needed;
    }

    /// <summary>
    /// 原版 `ChallengeScreen::MoreTrophiesNeeded`：真正决定按钮 `mDisabled` 的门槛，
    /// 也是悬停提示的开关（`UpdateToolTip` 里同时要求它 &gt; 0）。
    /// 唯一的「全开」分支是调试页的创造模式（只放行判断，不改记录）。
    /// </summary>
    private int _more_trophies_needed(int index)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            return 1;
        }
        if (profile.creator_mode)
        {
            return 0;
        }
        var entry = _entry(index);

        if (_page == ChallengeDefs.PAGE_PUZZLE)
        {
            // 解谜两页各 10 关：前两行花瓶破坏者、后两行我是僵尸，各自按组内进度解锁
            var local = ChallengeDefs.puzzle_local_index(index);
            var first_row = entry["row"].AsInt32() - entry["row"].AsInt32() % 2;
            var completed = _count_beaten_in_rows(first_row, 2);
            if (local < 3 || _has_finished_adventure() || completed < 3)
            {
                return Mathf.Clamp(local - completed, 0, 9);
            }
            return local == 3 ? 1 : 2;
        }

        var in_page = ChallengeDefs.index_in_page(index);
        if (!_has_finished_adventure())
        {
            // 没通关冒险模式时只开前三关，第四关差 1 个、其余差 2 个
            if (in_page < 3)
            {
                return 0;
            }
            return in_page == 3 ? 1 : 2;
        }

        var trophies = _trophy_count();
        if (_page == ChallengeDefs.PAGE_SURVIVAL && ChallengeDefs.is_endless(index))
        {
            return Mathf.Max(10 - trophies, 0);
        }
        // 原版对挑战 / 生存页把已得奖杯数 +3（前三关本来不要奖杯）
        var available = trophies + 3;
        return in_page >= available ? in_page - available + 1 : 0;
    }

    /// <summary>
    /// 这一关是否算「已通关」（原版 `LawnApp::HasBeatenChallenge`）
    ///
    /// 生存普通 / 困难要打满 5 / 10 面旗；三页的无尽关永远不算通关（只记最高波数 / 轮数）。
    /// </summary>
    private bool _is_beaten(int index)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            return false;
        }
        if (ChallengeDefs.is_endless(index))
        {
            return false;
        }
        var record = profile.get_challenge_record(index);
        var entry = _entry(index);
        if (entry["page"].AsInt32() == ChallengeDefs.PAGE_SURVIVAL)
        {
            var flags = entry["row"].AsInt32() == 0
                ? ChallengeDefs.SURVIVAL_NORMAL_FLAGS
                : ChallengeDefs.SURVIVAL_HARD_FLAGS;
            return record >= flags;
        }
        return record > 0;
    }

    /// <summary>某页已拿奖杯数（= 该页 `HasBeatenChallenge` 为真的关卡数）</summary>
    private int _trophy_count()
    {
        var count = 0;
        foreach (int index in ChallengeDefs.indices_of_page(_page))
        {
            if (_is_beaten(index))
            {
                count += 1;
            }
        }
        return count;
    }

    /// <summary>指定行区间里已通关的关数（解谜页分组用）</summary>
    private int _count_beaten_in_rows(int first_row, int row_count)
    {
        var count = 0;
        foreach (int index in ChallengeDefs.indices_of_page(_page))
        {
            var row = _entry(index)["row"].AsInt32();
            if (row < first_row || row >= first_row + row_count)
            {
                continue;
            }
            if (_is_beaten(index))
            {
                count += 1;
            }
        }
        return count;
    }

    private int _record_of(int index)
    {
        var profile = UserManager.Instance.get_current_profile();
        return profile != null ? profile.get_challenge_record(index) : 0;
    }

    private bool _has_finished_adventure()
    {
        var profile = UserManager.Instance.get_current_profile();
        return profile != null && profile.finished_adventure > 0;
    }

    /// <summary>按当前用户档刷新每张卡（原版 `DrawButton` 的分支）</summary>
    private void _refresh_state()
    {
        foreach (var index in new List<int>(_cards_by_index.Keys))
        {
            _render_card(index);
        }
        _trophy_label.Text = $"{_trophy_count()}/{_page_trophy_total(_page)}";
    }

    private void _render_card(int index)
    {
        var card = _cards_by_index[index];
        var entry = _entry(index);

        var needed = _trophies_needed(index);
        var record = _record_of(index);
        // 还差 2 个以上奖杯：原版只画空卡，窗框 / 缩略图 / 名字都不画
        var shown = needed <= 1;
        card.blank.Visible = !shown;
        card.frame.Visible = shown;
        card.thumb.Visible = shown;
        card.name_label.Visible = shown;
        if (!shown)
        {
            card.lock_icon.Visible = false;
            card.trophy.Visible = false;
            card.record.Visible = false;
            card.frame.MouseFilter = MouseFilterEnum.Ignore;
            if (index == _hovered_index)
            {
                _hide_tooltip();
            }
            return;
        }

        card.frame.MouseFilter = MouseFilterEnum.Stop;
        card.frame.MouseDefaultCursorShape = needed > 0 ? CursorShape.Arrow : CursorShape.PointingHand;

        var unlocking = index == _unlock_index && _unlock_phase != UnlockPhase.Off;
        var shaking = unlocking && _unlock_phase == UnlockPhase.Shake;

        // 原版高亮条件是 `mIsOver && 下标 != mUnlockChallengeIndex`：正在解锁的卡不亮窗框
        card.frame.TextureHover = unlocking ? _frame_normal_texture : _frame_hover_texture;

        // 缩略图：锁住 / 抖动时压成原版 Color(92,92,92)，开锁动画开头的 0.25 s 里亮回原色
        card.thumb.Modulate = Colors.White;
        if (needed > 0 || shaking)
        {
            card.thumb.Modulate = LOCKED_TINT;
        }
        else if (unlocking)
        {
            var brighten = Mathf.Clamp((_unlock_time - UNLOCK_SHAKE_TIME) / (UNLOCK_FADE_TIME * 0.5f), 0.0f, 1.0f);
            card.thumb.Modulate = LOCKED_TINT.Lerp(Colors.White, brighten);
        }

        card.name_label.Text = (needed > 0 || shaking) ? "?" : entry["name"].AsString();

        card.lock_icon.Visible = false;
        card.trophy.Visible = false;
        card.record.Visible = false;
        card.lock_icon.Texture = _lock_texture;
        card.lock_icon.SelfModulate = Colors.White;
        card.lock_icon.Position = LOCK_OFFSET;

        if (unlocking)
        {
            card.lock_icon.Visible = true;
            if (shaking)
            {
                card.lock_icon.Position = LOCK_OFFSET + new Vector2(
                    (float)GD.RandRange(-(double)LOCK_SHAKE_RANGE, (double)LOCK_SHAKE_RANGE),
                    (float)GD.RandRange(-(double)LOCK_SHAKE_RANGE, (double)LOCK_SHAKE_RANGE));
            }
            else
            {
                // 原版 `TodAnimateCurve(25, 0, counter, 255, 0)`：后 0.25 s 把开锁图淡出
                var fade = Mathf.Clamp(
                    (_unlock_time - UNLOCK_SHAKE_TIME - UNLOCK_FADE_TIME * 0.5f) / (UNLOCK_FADE_TIME * 0.5f),
                    0.0f, 1.0f);
                card.lock_icon.Texture = _lock_open_texture;
                card.lock_icon.SelfModulate = new Color(1.0f, 1.0f, 1.0f, 1.0f - fade);
            }
        }
        else if (record > 0)
        {
            // 原版顺序：有记录先判奖杯 / 无尽记录；有记录但没通关又不是无尽关时什么都不画
            if (_is_beaten(index))
            {
                card.trophy.Visible = true;
            }
            else if (ChallengeDefs.is_endless(index))
            {
                card.record.Visible = true;
                if (_page == ChallengeDefs.PAGE_SURVIVAL)
                {
                    // 生存记录的单位是「守住的旗数」（原版 `Longest Streak` 也是旗），不是波
                    card.record.Text = $"最长记录\n{record} 面旗";
                }
                else
                {
                    card.record.Text = record == 1 ? "1轮" : $"{record}轮";
                }
            }
        }
        else if (needed > 0)
        {
            card.lock_icon.Visible = true;
        }

        if (index == _hovered_index && needed != 1)
        {
            _hide_tooltip();
        }
    }
    //endregion

    //region 解锁动画
    /// <summary>进页时读一次「新解锁」标记，选抖动目标并清标记（原版构造函数里的 `SetUnlockChallengeIndex`）</summary>
    private void _start_unlock_animation()
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            return;
        }
        var izombie = false;
        var pending = false;
        if (_page == ChallengeDefs.PAGE_SURVIVAL)
        {
            pending = profile.has_new_survival;
            profile.has_new_survival = false;
        }
        else if (_page == ChallengeDefs.PAGE_CHALLENGE)
        {
            pending = profile.has_new_minigame;
            profile.has_new_minigame = false;
        }
        else if (_page == ChallengeDefs.PAGE_PUZZLE)
        {
            if (profile.has_new_scary_potter)
            {
                pending = true;
                profile.has_new_scary_potter = false;
            }
            else if (profile.has_new_izombie)
            {
                pending = true;
                izombie = true;
                profile.has_new_izombie = false;
            }
        }
        if (!pending)
        {
            return;
        }
        UserManager.Instance.save_users();
        // 原版取该页最后一个已解锁的关卡（解谜页只看同一组）
        var index = -1;
        foreach (int candidate in ChallengeDefs.indices_of_page(_page))
        {
            if (_page == ChallengeDefs.PAGE_PUZZLE && ChallengeDefs.is_izombie_group(candidate) != izombie)
            {
                continue;
            }
            if (_trophies_needed(candidate) <= 0)
            {
                index = candidate;
            }
        }
        if (index < 0)
        {
            return;
        }
        // 创造模式相当于原版的作弊键：解锁判断全放行，但不播抖动 / 开锁
        if (profile.creator_mode)
        {
            return;
        }
        _unlock_index = index;
        _unlock_phase = UnlockPhase.Shake;
        _unlock_time = 0.0f;
        Log.Info($"选关界面：第 {index} 关演出解锁动画");
    }

    private void _update_unlock(float delta)
    {
        if (_unlock_phase == UnlockPhase.Off || _unlock_index < 0)
        {
            return;
        }
        _unlock_time += delta;
        if (_unlock_phase == UnlockPhase.Shake && _unlock_time >= UNLOCK_SHAKE_TIME)
        {
            _play_sfx(SFX_PAPER);
            _unlock_phase = UnlockPhase.Fade;
        }
        if (_unlock_phase == UnlockPhase.Fade && _unlock_time >= UNLOCK_SHAKE_TIME + UNLOCK_FADE_TIME)
        {
            _unlock_phase = UnlockPhase.Off;
        }
        _render_card(_unlock_index);
    }
    //endregion

    //region 交互
    private void _on_card_down(int index)
    {
        // 原版锁住的卡片是 `mDisabled`，收不到 ButtonPress（不发声、也不位移）
        if (_trophies_needed(index) > 0)
        {
            return;
        }
        _play_sfx(SFX_BUTTONCLICK);
        _set_card_offset(index, new Vector2(1.0f, 1.0f));
    }

    private void _on_card_up(int index)
    {
        _set_card_offset(index, Vector2.Zero);
    }

    private void _set_card_offset(int index, Vector2 offset)
    {
        if (!_cards_by_index.TryGetValue(index, out var card))
        {
            return;
        }
        card.content.Position = offset;
        card.overlay.Position = offset;
    }

    private void _on_card_hover(int index, bool entered)
    {
        if (_trophies_needed(index) > 1)
        {
            return;
        }
        if (!_cards_by_index.TryGetValue(index, out var card))
        {
            return;
        }
        // 原版高亮 / 变红的条件都带「不是正在解锁的那张」
        var unlocking = index == _unlock_index && _unlock_phase != UnlockPhase.Off;
        card.name_label.AddThemeColorOverride("font_color",
            entered && !unlocking ? NAME_HOVER_COLOR : NAME_COLOR);
        if (entered)
        {
            _hovered_index = index;
            // 原版 `UpdateToolTip`：按钮 disabled（MoreTrophiesNeeded > 0）且 AccomplishmentsNeeded <= 1
            _show_tooltip(index);
        }
        else
        {
            if (_hovered_index == index)
            {
                _hovered_index = -1;
            }
            _hide_tooltip();
            _set_card_offset(index, Vector2.Zero);
        }
    }

    private void _on_card_pressed(int index)
    {
        if (_trophies_needed(index) > 0)
        {
            return;
        }
        var level_id = ChallengeProgress.get_level_id(index);
        if (level_id.ToString().Length == 0)
        {
            _show_hint("关卡玩法尚未移植");
            return;
        }
        var entry = ChallengeProgress.build_entry(index, level_id);
        if (entry.Count == 0)
        {
            _show_hint("关卡暂时进不去，详见日志");
            return;
        }
        if (!BattleLauncher.enter(entry))
        {
            _show_hint("进关失败，详见日志");
        }
    }

    private void _on_back_pressed()
    {
        GlobalUtils.Instance.change_scene(START_MENU_SCENE);
    }

    /// <summary>层底提示：停留 2 秒（原版没有这段，见 `docs/备忘.md` 的裁剪）</summary>
    private void _show_hint(string text)
    {
        _hint.Text = text;
        _hint.Visible = true;
        _hint_timer = HINT_DURATION;
    }

    private void _show_tooltip(int index)
    {
        var text = _tooltip_text(index);
        if (string.IsNullOrEmpty(text))
        {
            _hide_tooltip();
            return;
        }
        var font = _tooltip_label.GetThemeFont("font");
        var font_size = _tooltip_label.GetThemeFontSize("font_size");
        var text_size = font.GetStringSize(text, HorizontalAlignment.Left, -1, font_size);
        var text_width = text_size.X;
        var text_height = font.GetHeight(font_size);
        _tooltip_label.Text = text;
        _tooltip_label.Size = new Vector2(text_width, text_height);
        _tooltip.Size = new Vector2(text_width + 10.0f, text_height + 4.0f);
        // 原版 `mX = 按钮宽度/2 + 按钮 X`、`mY = 按钮 Y`，`mCenter` 让框以这个 X 居中
        var card = _cards_by_index[index];
        var pos = new Vector2(card.root.Position.X + CARD_SIZE.X * 0.5f - _tooltip.Size.X * 0.5f,
            card.root.Position.Y);
        pos.X = Mathf.Clamp(pos.X, 0.0f, STAGE_SIZE.X - _tooltip.Size.X);
        pos.Y = Mathf.Clamp(pos.Y, 0.0f, STAGE_SIZE.Y - _tooltip.Size.Y);
        _tooltip.Position = pos;
        _tooltip_label.Position = new Vector2(5.0f, 2.0f);
        _tooltip.Visible = true;
    }

    private void _hide_tooltip()
    {
        _tooltip.Visible = false;
    }

    /// <summary>锁住的「下一关」上原版会显示的提示文案（`ChallengeScreen::UpdateToolTip`）</summary>
    private string _tooltip_text(int index)
    {
        if (_more_trophies_needed(index) <= 0 || _trophies_needed(index) > 1)
        {
            return "";
        }
        var finished = _has_finished_adventure();
        if (_page == ChallengeDefs.PAGE_PUZZLE)
        {
            if (!finished && ChallengeDefs.puzzle_local_index(index) == 3)
            {
                return TOOLTIP_FINISH_ADVENTURE;
            }
            return ChallengeDefs.is_izombie_group(index) ? TOOLTIP_MORE_IZOMBIE : TOOLTIP_MORE_SCARY_POTTER;
        }
        if (!finished)
        {
            return TOOLTIP_FINISH_ADVENTURE;
        }
        if (_page == ChallengeDefs.PAGE_SURVIVAL)
        {
            return ChallengeDefs.is_endless(index) ? TOOLTIP_SURVIVAL_10 : TOOLTIP_MORE_SURVIVAL;
        }
        return TOOLTIP_MORE_CHALLENGE;
    }

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }
    //endregion

    private static GodotDictionary _entry(int index)
    {
        return ChallengeDefs.ENTRIES[index].AsGodotDictionary();
    }

    private static string _page_title(int page)
    {
        return ChallengeDefs.PAGE_TITLE.TryGetValue(page, out var value) ? value.AsString() : "";
    }

    private static int _page_trophy_total(int page)
    {
        return ChallengeDefs.PAGE_TROPHY_TOTAL.TryGetValue(page, out var value) ? value.AsInt32() : 0;
    }
}
