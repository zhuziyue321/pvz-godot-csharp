using Godot;
using System;

namespace Pvz;

/// <summary>
/// 成就墙（原版 `AchievementsWidget`，实现见 `Lawn/Widget/AchievementsScreen.cpp`）
///
/// 版面口径是 **1066x600 的扩图版**（`assets/image/ui/ui_achievements/`）：
///   · 顶部底图 1066x432（AI 扩图切出的墙头 + 第一段泥土，自带「返回」「成就」字样）；
///   · 往下 70 块 1066x225 的 `hole_tile`，从 y = 432 铺到 16182；
///   · 六张联动游戏画（800 宽）在 1066 画布里居中（x = 133）：
///     bookworm 1125 / bejeweled 2250 / chuzzle 4500 / peggle 6750 / pipe 9000 / zuma 11250；
///   · 收尾图 `acheesements_china` 同样 y = 墙高 - 225 - 650，横向拉满 1066；
///   · 21 条成就仍按原版 800 坐标（x = 120 / 410、y = 178 + 57 * (i / 2)）整体右移 133
///     → 253 / 543；图标取 pak 里未扩图的 512x256 图集（70x70 一格），缩到 56x56 画，
///     未达成 alpha = 32/255（原版 `SetColor(255,255,255,32)`）；
///   · 左上「返回」热区原版 (120,35,130,80)、高亮 (128,55)，同样 +133；
///     它属于墙头，跟着墙一起滚走 —— 滚下去之后回主菜单用 ESC 或右下角「顶部」按钮；
///   · 右下角石头 / 按钮贴**屏幕**右沿（8px 边距、y = 450）。
///
/// 墙固定 1066 宽、按视口宽度水平居中：16:9（1066）正好铺满，4:3（800）左右各裁 133 ——
/// 条目 / 联动画 / 返回都摆了 +133，裁完与 800 版原版画面逐项重合。
///
/// 滚动是原版那套「每帧衰减的脉冲」：动一下给 30 的初速、每帧 -1，方向 ±1
/// （按 60fps 折成 1800 px/秒、3600 px/秒²，一次脉冲约 450 px / 0.5 秒）。
/// 输入与原版一致：滚轮、键盘 ↑ / ↓、右下角按钮；ESC = 回主菜单。
/// 墙位置钳在 `[2*600+50-16182, 0]`，重开场景自然从第一屏开始。
/// 右下角石头的「更多 / 顶部」按**墙的位置**换图（离开墙顶就是「顶部」），口径同旧 GDScript；
/// 原版是「按滚动方向翻转 `mDidPressMoreButton`」，差别见 `docs/模块/二级界面框架.md` §3。
///
/// 进场 / 退场：正常由主菜单挂着一起滑（原版主菜单上滑 600、成就墙贴着下沿补位，两屏同屏）；
/// 本页单独跑（没有宿主）时才自己滑 600 再切回主菜单 —— 见 [field hosted]。
///
/// **达成判定未移植**：一律按未达成画；`PlayerProfile.earned_achievements` 里有位的会亮。
///
/// 移植自 `src/menus/achievements/achievements_screen.gd`（`extends Control`）。
/// </summary>
public partial class AchievementsScreen : Control
{
    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";

    public const string FONT_PATH = "res://assets/fonts/方正少儿_GBK.ttf";

    /// <summary>顶部底图 / 瓷砖用扩图版；图标 / 收尾图 / 按钮这一版没扩，仍取 pak 原图</summary>
    public const string WALL_BG_PATH = "res://assets/image/ui/ui_achievements/selectorscreen_achievements_bg.png";

    public const string WALL_TILE_PATH = "res://assets/image/ui/ui_achievements/acheesements_hole_tile.png";
    public const string ICONS_PATH = "res://pak/images/acheesements_icons.png";
    public const string WALL_CHINA_PATH = "res://pak/images/acheesements_china.png";
    public const string MORE_BUTTON_PATH = "res://pak/images/acheesements_more_button.png";
    public const string MORE_HIGHLIGHT_PATH = "res://pak/images/acheesements_more_button_highlight.png";
    public const string TOP_BUTTON_PATH = "res://pak/images/acheesements_top_button.png";
    public const string TOP_HIGHLIGHT_PATH = "res://pak/images/acheesements_top_button_highlight.png";

    public const string SFX_GRAVEBUTTON = "res://pak/sounds/gravebutton.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

    /// <summary>扩图画布宽（视口 16:9 基准）；原版画面宽 800，扩图把左右各撑 133</summary>
    public const float VIEW_WIDTH = 1066.0f;

    public const float ORIGINAL_VIEW_WIDTH = 800.0f;
    public const float CANVAS_OFFSET_X = (VIEW_WIDTH - ORIGINAL_VIEW_WIDTH) * 0.5f;

    /// <summary>视口基准高（全项目口径 600）</summary>
    public const float VIEW_HEIGHT = 600.0f;

    /// <summary>墙头（扩图版）高 432：原版 225 的墙头 + 第一块瓷砖上半段泥土</summary>
    public const float HEADER_HEIGHT = 432.0f;

    /// <summary>单块瓷砖高（扩图版仍 225）</summary>
    public const float TILE_HEIGHT = 225.0f;

    /// <summary>原版 `for (int i = 1; i &lt;= 70; i++)`</summary>
    public const int TILE_COUNT = 70;

    /// <summary>墙高 = 432 + 225 * 70</summary>
    public const float WALL_HEIGHT = HEADER_HEIGHT + TILE_HEIGHT * (float)TILE_COUNT;

    /// <summary>收尾图距墙底的距离（原版 `mHeight - 图高 - 650`）</summary>
    public const float CHINA_BOTTOM_MARGIN = 650.0f;

    /// <summary>联动画 / 收尾图是 800 宽原图，在 1066 画布里居中</summary>
    public const float BANNER_WIDTH = 800.0f;

    public const float BANNER_X = (VIEW_WIDTH - BANNER_WIDTH) * 0.5f;

    /// <summary>六张联动游戏画在墙上的固定高度（原版 Draw 的 y）</summary>
    public static readonly (string path, float y)[] BANNERS =
    {
        ("res://pak/images/acheesements_bookworm.png", 1125.0f),
        ("res://pak/images/acheesements_bejeweled.png", 2250.0f),
        ("res://pak/images/acheesements_chuzzle.png", 4500.0f),
        ("res://pak/images/acheesements_peggle.png", 6750.0f),
        ("res://pak/images/acheesements_pipe.png", 9000.0f),
        ("res://pak/images/acheesements_zuma.png", 11250.0f),
    };

    /// <summary>
    /// 滚动脉冲：原版 `mScrollValue = 30`、每帧 `mScrollValue -= mScrollDecay(1)`，按 60fps 折算成 px/秒。
    ///
    /// 单位要换两次：速度 30 px/帧 × 60 帧/秒 = 1800 px/秒；
    /// 衰减 1 (px/帧)/帧 × 60 × 60 = **3600 px/秒²**（只乘一次 60 会变成 60 倍冲程，一按到底）。
    /// 一次脉冲 = 1800² / (2 × 3600) ≈ 450 px / 0.5 秒（原版离散步进 29+28+…+1 = 435 px）。
    /// </summary>
    public const float SCROLL_SPEED = 30.0f * 60.0f;

    public const float SCROLL_DECAY_SPEED = 1.0f * 60.0f * 60.0f;

    /// <summary>
    /// 滚起来之后墙顶最多回到屏幕原点（原版 `if (aNewY &gt;= mWideScreenOffsetY) aNewY = mWideScreenOffsetY`，
    /// 竖向宽屏偏移恒 0；早先抄成 -1 多留了 1 px）
    /// </summary>
    public const float SCROLL_TOP_LIMIT = 0.0f;

    /// <summary>墙底不能滚出屏幕上沿（原版 `2 * mApp-&gt;mHeight + 50 - mHeight`）</summary>
    public const float SCROLL_MAX_Y = 2.0f * VIEW_HEIGHT + 50.0f - WALL_HEIGHT;

    /// <summary>入场 / 退场滑动时长（原版 `GameSelector::SlideTo()` 的 75 tick @100Hz）</summary>
    public const float SLIDE_SECONDS = 0.75f;

    /// <summary>滑动距离：原版把主菜单整块抬 600，成就墙从屏幕下沿补上来（收尾也是 600）</summary>
    public const float SLIDE_DISTANCE = 600.0f;

    private Control _wall;
    private TextureRect _back_highlight;
    private BaseButton _back_button;
    private TextureButton _more_button;

    /// <summary>整屏内容（墙体 + 右下角石头）的滑动容器；`Backdrop` 黑底不跟着走</summary>
    private Control _slide = null;

    /// <summary>本轮滑动剩余秒数 / 起点 / 终点</summary>
    private float _slide_left = 0.0f;
    private float _slide_from = 0.0f;
    private float _slide_to = 0.0f;

    /// <summary>正在退场（滑完就切回主菜单）</summary>
    private bool _leaving = false;
    private bool _scene_switched = false;

    private Font _font = null;

    /// <summary>Label 行距 = 字体行高 + line_spacing；补差值把行距拉回原版的 12</summary>
    private int _desc_line_spacing = 0;

    /// <summary>墙体的滚动脉冲（px/秒；原版 mScrollValue）</summary>
    private float _scroll_value = 0.0f;

    /// <summary>1 = 往回看（墙体下移），-1 = 继续往下看（墙体上移）</summary>
    private float _scroll_direction = -1.0f;

    /// <summary>
    /// 右下角按钮当前是不是「顶部」形态：墙离开墙顶（`y &lt; 0`）就是「顶部」，正好停在顶就是「更多」。
    /// 由墙位推出来，不是独立状态（旧 GDScript `show_top = _wall.position.y &lt; SCROLL_TOP_LIMIT`）。
    /// </summary>
    private bool _showing_top_button = false;

    private Texture2D _tex_more_button = null;
    private Texture2D _tex_more_highlight = null;
    private Texture2D _tex_top_button = null;
    private Texture2D _tex_top_highlight = null;

    /// <summary>
    /// 由主菜单挂进来（原版成就墙本来就长在 `GameSelector` 里，`mSlideCounter` 一起驱动两屏）：
    /// 打开 = 主菜单整页滑上去、本页从 +600 顶上来，退场发 [event ExitRequested] 让宿主反向滑。
    /// 独立场景直接跑（宿主没人）时才走本页自己的滑动 + 切回主菜单。
    /// </summary>
    public bool hosted = false;

    /// <summary>宿主模式下点「返回」/ ESC：请宿主播退场滑动（本页不再自己切场景）</summary>
    public event Action ExitRequested;

    public override void _Ready()
    {
        _wall = GetNode<Control>("View/Wall");
        _back_highlight = GetNode<TextureRect>("View/Wall/BackHighlight");
        _back_button = GetNode<BaseButton>("View/Wall/BackButton");
        _more_button = GetNode<TextureButton>("MoreButton");

        _font = AssetRegistry.get_font(FONT_PATH);
        if (_font != null)
        {
            _desc_line_spacing = AchievementsDefs.DESC_LINE_HEIGHT
                - (int)_font.GetHeight(AchievementsDefs.DESC_FONT_SIZE);
        }
        _tex_more_button = AssetRegistry.get_texture(MORE_BUTTON_PATH);
        _tex_more_highlight = AssetRegistry.get_texture(MORE_HIGHLIGHT_PATH);
        _tex_top_button = AssetRegistry.get_texture(TOP_BUTTON_PATH);
        _tex_top_highlight = AssetRegistry.get_texture(TOP_HIGHLIGHT_PATH);
        _build_slide_container();
        _build_wall();
        _layout_wall();
        Resized += _layout_wall;
        _wire_controls();
        _refresh_more_button();
        Log.Info($"成就墙：{AchievementsDefs.ENTRIES.Length} 条成就（达成判定未移植）");
    }

    /// <summary>
    /// 把「墙体 + 右下角石头」收进一个整屏容器（宿主模式下滑动由主菜单驱动，容器停在 0）
    ///
    /// 原版是主菜单（`GameSelector`）自己 `SlideTo(0, -600)`、成就墙贴着下面一起进（两屏同屏）；
    /// 现在由 [StartMenu] 把本页挂成子节点、两层一起滑（见 [field hosted]）。
    /// 只有本页单独跑（没有宿主）时才自己滑：黑底 `Backdrop` 不动，内容从 +600 滑到 0，
    /// 退场反向滑完再切回主菜单。
    /// </summary>
    private void _build_slide_container()
    {
        _slide = new Control { Name = "Slide", MouseFilter = MouseFilterEnum.Ignore };
        _slide.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_slide);
        foreach (var node in new Control[] { GetNode<Control>("View"), GetNode<Control>("MoreRock"), _more_button })
        {
            node.Reparent(_slide, false);
        }
        if (hosted)
        {
            // 宿主（主菜单）把整页从 +600 推上来，本页的内容就停在 0，只借 `_slide_left` 当输入锁
            _slide.Position = Vector2.Zero;
            _slide_from = 0.0f;
            _slide_to = 0.0f;
            _slide_left = SLIDE_SECONDS;
            return;
        }
        _slide.Position = new Vector2(0.0f, SLIDE_DISTANCE);
        _slide_from = SLIDE_DISTANCE;
        _slide_to = 0.0f;
        _slide_left = SLIDE_SECONDS;
    }

    //region 铺墙
    /// <summary>底图 + 70 块瓷砖 + 六张联动画 + 收尾图 + 全部成就条目</summary>
    private void _build_wall()
    {
        _wall.Size = new Vector2(VIEW_WIDTH, WALL_HEIGHT);
        _add_wall_texture(WALL_BG_PATH, Vector2.Zero);
        for (int i = 0; i < TILE_COUNT; i++)
        {
            _add_wall_texture(WALL_TILE_PATH, new Vector2(0.0f, HEADER_HEIGHT + TILE_HEIGHT * (float)i));
        }
        foreach (var banner in BANNERS)
        {
            _add_wall_texture(banner.path, new Vector2(BANNER_X, banner.y));
        }
        // 收尾图是 800 宽满幅场景（不是透明装饰），居中会露出两条泥土肩，横向拉满 1066
        // （高度仍 225，只拉宽；这批扩图还没做 china，等有 1066 版再换回 1:1）
        var china = _add_wall_texture(WALL_CHINA_PATH,
            new Vector2(0.0f, WALL_HEIGHT - TILE_HEIGHT - CHINA_BOTTOM_MARGIN));
        if (china != null)
        {
            china.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
            china.StretchMode = TextureRect.StretchModeEnum.Scale;
            china.Size = new Vector2(VIEW_WIDTH, TILE_HEIGHT);
        }

        var icons = AssetRegistry.get_texture(ICONS_PATH);
        for (int index = 0; index < AchievementsDefs.ENTRIES.Length; index++)
        {
            _add_entry(index, icons);
        }

        // 返回按钮 / 高亮在 .tscn 里先建好，补完内容后再送回最上层，别被底图盖住
        _wall.MoveChild(_back_highlight, -1);
        _wall.MoveChild(_back_button, -1);
    }

    /// <summary>
    /// 墙固定 1066 宽、按视口宽度水平居中：1066 下 x = 0，800 下 x = -133（左右各裁 133）
    ///
    /// 拿不到自身宽度时按扩图基准 [constant VIEW_WIDTH] 算 —— 不反向读设置系统（`DisplaySettings`）。
    /// </summary>
    private void _layout_wall()
    {
        var view_width = Size.X;
        if (view_width <= 0.0f)
        {
            view_width = VIEW_WIDTH;
        }
        _wall.Position = new Vector2(Mathf.Floor((view_width - VIEW_WIDTH) * 0.5f), _wall.Position.Y);
    }

    private TextureRect _add_wall_texture(string path, Vector2 position)
    {
        var texture = AssetRegistry.get_texture(path);
        if (texture == null)
        {
            return null;
        }
        var rect = new TextureRect
        {
            Texture = texture,
            Position = position,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _wall.AddChild(rect);
        return rect;
    }

    /// <summary>一条成就：图标（70 取图缩到 56）+ 名字（绿，基线 y+16）+ 描述（白，212 宽自动换行）</summary>
    private void _add_entry(int index, Texture2D icons)
    {
        var entry = AchievementsDefs.ENTRIES[index];
        var origin = AchievementsDefs.entry_position(index) + new Vector2(CANVAS_OFFSET_X, 0.0f);

        var icon = new TextureRect { Name = $"Icon{index}" };
        if (icons != null)
        {
            var atlas = new AtlasTexture
            {
                Atlas = icons,
                Region = AchievementsDefs.icon_region(index),
            };
            icon.Texture = atlas;
        }
        // 顺序不能换：TextureRect 会把贴图尺寸当最小尺寸，先写 size 会被 70 顶回去
        icon.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
        icon.StretchMode = TextureRect.StretchModeEnum.Scale;
        icon.Size = AchievementsDefs.ICON_DRAW_SIZE;
        icon.Position = origin;
        icon.Modulate = _is_earned(index)
            ? Colors.White
            : new Color(1.0f, 1.0f, 1.0f, AchievementsDefs.ICON_LOCKED_ALPHA);
        icon.MouseFilter = MouseFilterEnum.Ignore;
        _wall.AddChild(icon);

        var name_label = _make_label(entry.name, AchievementsDefs.NAME_COLOR,
            AchievementsDefs.NAME_FONT_SIZE);
        name_label.Name = $"Name{index}";
        name_label.Position = origin + new Vector2(
            AchievementsDefs.TEXT_OFFSET_X,
            AchievementsDefs.NAME_BASELINE_OFFSET - _font_ascent(AchievementsDefs.NAME_FONT_SIZE));
        _wall.AddChild(name_label);

        var desc_label = _make_label(entry.desc, AchievementsDefs.DESC_COLOR,
            AchievementsDefs.DESC_FONT_SIZE, true);
        desc_label.Name = $"Desc{index}";
        desc_label.Position = origin + new Vector2(AchievementsDefs.TEXT_OFFSET_X, AchievementsDefs.DESC_OFFSET_Y);
        desc_label.Size = new Vector2(AchievementsDefs.DESC_WIDTH, AchievementsDefs.DESC_HEIGHT);
        desc_label.AddThemeConstantOverride("line_spacing", _desc_line_spacing);
        _wall.AddChild(desc_label);
    }

    /// <summary>
    /// `autowrap` 必须在写 text / size **之前**开：Label 的 size 会被当时的最小尺寸
    /// （不换行时的整行宽度）顶住，之后再开自动换行不会把 size 缩回来（2026-12-05 实测）。
    /// </summary>
    private Label _make_label(string text, Color color, int font_size, bool autowrap = false)
    {
        var label = new Label();
        if (autowrap)
        {
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
        label.Text = text;
        label.MouseFilter = MouseFilterEnum.Ignore;
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeFontSizeOverride("font_size", font_size);
        // 原版是 DrawString 纯色字：不要主题带的描边 / 阴影
        label.AddThemeConstantOverride("outline_size", 0);
        label.AddThemeConstantOverride("shadow_outline_size", 0);
        label.AddThemeConstantOverride("shadow_offset_x", 0);
        label.AddThemeConstantOverride("shadow_offset_y", 0);
        if (_font != null)
        {
            label.AddThemeFontOverride("font", _font);
            label.Size = new Vector2(AchievementsDefs.DESC_WIDTH, _font.GetHeight(font_size));
        }
        else
        {
            label.Size = new Vector2(AchievementsDefs.DESC_WIDTH, (float)font_size);
        }
        return label;
    }

    private float _font_ascent(int font_size)
    {
        return _font != null ? _font.GetAscent(font_size) : (float)font_size;
    }

    /// <summary>达成位：`PlayerProfile.earned_achievements` 里对应下标为 true</summary>
    private bool _is_earned(int index)
    {
        var profile = UserManager.Instance.get_current_profile();
        return profile != null && profile.has_achievement(index);
    }
    //endregion

    //region 交互
    private void _wire_controls()
    {
        _back_button.Pressed += _on_back_pressed;
        _back_button.MouseEntered += _on_back_hover;
        _back_button.MouseExited += _on_back_unhover;
        _more_button.Pressed += _on_more_pressed;
        _more_button.MouseEntered += () => _play_sfx(SFX_BLEEP);
    }

    private void _on_back_hover()
    {
        _back_highlight.Visible = true;
        _play_sfx(SFX_BLEEP);
    }

    private void _on_back_unhover()
    {
        _back_highlight.Visible = false;
    }

    private void _on_back_pressed()
    {
        // 原版 `mSlideCounter > 0` 时按钮收不到输入：滑动中不响应
        if (_slide_left > 0.0f || _leaving)
        {
            return;
        }
        _play_sfx(SFX_GRAVEBUTTON);
        if (hosted)
        {
            // 宿主模式：交给主菜单把两屏一起滑回去（原版 `SlideTo(0, 0)`）
            _leaving = true;
            ExitRequested?.Invoke();
            return;
        }
        _begin_leave();
    }

    /// <summary>退场：整屏往下滑 600，滑完切回主菜单（原版 `SlideTo(0, 0)` 的反向）</summary>
    private void _begin_leave()
    {
        _leaving = true;
        _slide_from = _slide.Position.Y;
        _slide_to = SLIDE_DISTANCE;
        _slide_left = SLIDE_SECONDS;
    }

    /// <summary>
    /// 右下角石头：停在墙顶就往下翻一屏，翻下去了就回顶
    /// （旧 GDScript `_scroll_direction = -1 if _wall.position.y &gt;= SCROLL_TOP_LIMIT else 1`）。
    ///
    /// 原版是点一下翻转 `mDidPressMoreButton`、方向跟着翻转；这里按墙的实际位置决策，
    /// 字和方向都由位置推出来，所以按钮不会出现「写着顶部却在往下翻」的中间态。
    /// </summary>
    private void _on_more_pressed()
    {
        if (_slide_left > 0.0f || _leaving)
        {
            return;
        }
        _play_sfx(SFX_GRAVEBUTTON);
        _scroll_direction = _wall.Position.Y >= SCROLL_TOP_LIMIT ? -1.0f : 1.0f;
        _scroll_value = SCROLL_SPEED;
    }

    /// <summary>
    /// 贴图跟着墙的位置换：停在墙顶画「更多」，滚下去一点就换「顶部」
    /// （旧 GDScript `show_top = _wall.position.y &lt; SCROLL_TOP_LIMIT`，每帧滚完刷一次）。
    /// </summary>
    private void _refresh_more_button()
    {
        bool show_top = _wall.Position.Y < SCROLL_TOP_LIMIT;
        if (show_top == _showing_top_button && _more_button.TextureNormal != null)
        {
            return;
        }
        _showing_top_button = show_top;
        _more_button.TextureNormal = show_top ? _tex_top_button : _tex_more_button;
        _more_button.TextureHover = show_top ? _tex_top_highlight : _tex_more_highlight;
        _more_button.TexturePressed = _more_button.TextureHover;
    }
    //endregion

    //region 滚动
    /// <summary>原版按帧推进（初速 30 px/帧、每帧 -1）；这里统一成 px/秒 × delta，任何帧率下手感一致</summary>
    public override void _Process(double delta)
    {
        if (_advance_slide((float)delta))
        {
            return;
        }
        // 宿主模式下退场滑动不走本页计时，这里单独停滚（原版 `mSlideCounter > 0` 时 Update 提前 return）
        if (_leaving || _scroll_value <= 0.0f)
        {
            return;
        }
        _scroll_value = Mathf.Min(_scroll_value, SCROLL_SPEED);
        var new_y = _wall.Position.Y + _scroll_value * _scroll_direction * (float)delta;
        _scroll_value = Mathf.Max(_scroll_value - SCROLL_DECAY_SPEED * (float)delta, 0.0f);
        _apply_scroll(new_y);
    }

    private void _apply_scroll(float new_y)
    {
        // 原版是 `int aNewY`：整像素落位。16k 高的墙慢速滚动时，亚像素会让整幅贴图每帧重采样发糊
        _wall.Position = new Vector2(_wall.Position.X,
            Mathf.Round(Mathf.Clamp(new_y, SCROLL_MAX_Y, SCROLL_TOP_LIMIT)));
        _refresh_more_button();
    }

    /// <summary>
    /// 推进入场 / 退场滑动；返回 true = 这一帧正在滑（滚动与输入让位）
    ///
    /// 原版 `TodAnimateCurve(75 → 0, CURVE_EASE_IN_OUT)`，而 `CURVE_EASE_IN_OUT`
    /// 在 `TodCurveEvaluate` 里是 `TodCurveS(TodCurveS(t))` —— 两层 smoothstep，比单层更缓。
    /// </summary>
    private bool _advance_slide(float delta)
    {
        if (_slide_left <= 0.0f)
        {
            return false;
        }
        _slide_left = Mathf.Max(_slide_left - delta, 0.0f);
        if (hosted)
        {
            // 内容不动：整页那块位移由主菜单逐帧写 Position，这里只把计时当输入锁用
            return true;
        }
        float t = SLIDE_SECONDS > 0.0f ? 1.0f - _slide_left / SLIDE_SECONDS : 1.0f;
        _slide.Position = new Vector2(0.0f,
            Mathf.Round(Mathf.Lerp(_slide_from, _slide_to, TodEaseInOut(t))));
        if (_slide_left <= 0.0f && _leaving && !_scene_switched)
        {
            _scene_switched = true;
            GlobalUtils.Instance.change_scene(START_MENU_SCENE);
        }
        return true;
    }

    /// <summary>
    /// 原版 `TodCurves::CURVE_EASE_IN_OUT`：`TodCurveS(TodCurveS(t))`，smoothstep 套两层
    /// （主菜单驱动两屏滑动时用同一条曲线，所以是 public）
    /// </summary>
    public static float TodEaseInOut(float t)
    {
        t = Mathf.Clamp(t, 0.0f, 1.0f);
        float s = t * t * (3.0f - 2.0f * t);
        return s * s * (3.0f - 2.0f * s);
    }

    /// <summary>发起一次滚动脉冲（滚轮 / ↑↓）。按钮形态不在这里定，等墙真的动了由 `_apply_scroll` 按位置刷</summary>
    private void _start_scroll(float direction)
    {
        if (_slide_left > 0.0f || _leaving)
        {
            return;
        }
        _scroll_direction = direction;
        _scroll_value = SCROLL_SPEED;
    }

    /// <summary>滚轮（原版 MouseWheel）</summary>
    public override void _GuiInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton wheel || !wheel.Pressed)
        {
            return;
        }
        if (wheel.ButtonIndex == MouseButton.WheelUp)
        {
            _start_scroll(1.0f);
        }
        else if (wheel.ButtonIndex == MouseButton.WheelDown)
        {
            _start_scroll(-1.0f);
        }
    }

    /// <summary>键盘 ↑ / ↓ 滚动、ESC 回主菜单（原版 `AchievementsWidget::KeyDown`）</summary>
    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!Visible)
        {
            return;
        }
        if (@event is not InputEventKey key || !key.Pressed || key.Echo)
        {
            return;
        }
        switch (key.Keycode)
        {
            case Key.Up:
                _start_scroll(1.0f);
                break;
            case Key.Down:
                _start_scroll(-1.0f);
                break;
            case Key.Escape:
                _on_back_pressed();
                break;
        }
    }
    //endregion

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }
}
