using Godot;

namespace Pvz.Mods.Chat;

/// <summary>
/// 聊天框（聊天模组）：屏幕最下方一条半透明输入框 + 上方最近几条消息
///
/// 移植自 `../pvz-dream-refactor/mods/chat/chat_box.gd`（源：`../Dream/mods_builtin/chat/chat_box.gd`）。
/// 交互照 MC 的手感：
///   · 平时只显示最近几条消息，输入框收起来
///   · 按「聊天键」（默认 T，设置面板里可改）展开输入框并聚焦
///   · 输入内容回车发送、Esc 取消（都不发送）
///   · **别的模组可以登记「带前缀快捷打开」**（`register_quick_open()`）：指令模组把 `/` 键登记进来，
///     按下就直接展开输入框并**预填 `/`**，光标停在斜杠后面
///   · **一段时间没有新消息，现有消息自动隐藏**；再来新消息就重新出现。
///     **聊天框开着时不隐藏**（正在看 / 正在打字，别把字收走）
///
/// ★ 字体统一取 `UiStyle.font()`（`assets/fonts/方正少儿_GBK.ttf`），字号 / 颜色仍沿用原版常量。
///   输入框三态样式全换成 `StyleBoxEmpty` —— 主题里那套绿框一点都别露出来。
///
/// ★ **不留缝**：底部这一列（`Column`）左右 / 下沿全部 `offset = 0` **贴死窗口**，
///   `Column` 与 `Log` 两个 `VBoxContainer` 的 `separation` 都是 0。
///   要改留白，改 `_flat_style()` 的 `content_margin`（块**内**的留白），不要给 offset 加回来。
///
/// ★ **消息再多也别把输入条顶下去**：消息列（`Log`）不直接挂在 `Column` 下 ——
///   中间夹一层 `LogClip`：高度钉死 `LOG_HEIGHT`、开 `clip_contents`，
///   消息超出就往上溢出被裁掉（最早那条被顶出去），输入条永远贴着窗口底边。
///
/// ★ 为什么不能挡住键盘：输入框有焦点时 `LineEdit` 会把可打印字符当成文本吃掉
///   （事件被 accept，轮不到 `_unhandled_key_input`），所以打字时卡槽的 1-9 不会被触发；
///   Esc 不是可打印字符，得由本文件自己接（走 `_input`，早于 GUI）。
///
/// ★ 消息从哪来：一律来自 `ChatService.message_added`（本文件不直接摸网络）。
///   清屏也一样：`ChatService.history_cleared` 一响就照着空历史重画。
///   关闭本模组时整颗节点被释放，屏幕上不会留下任何东西。
///
/// 关联：ChatService.cs ｜ Main.cs ｜ `docs/模块/聊天与指令.md`
/// </summary>
public partial class ChatBox : CanvasLayer
{
    /// <summary>渲染层级：压在所有游戏 UI 之上（设置面板 128）</summary>
    public const int LAYER = 210;
    /// <summary>打字键的动作名（键由 `KeyBindings` 注册，本文件只认动作名）</summary>
    public static readonly StringName OPEN_ACTION = "chat.open";
    /// <summary>输入框空着时那句灰字提示</summary>
    public const string PLACEHOLDER = "回车发送 ｜ Esc 取消";
    /// <summary>消息最多留几行（超出就把最上面那行删掉）</summary>
    public const int MAX_VISIBLE_LINES = 10;
    /// <summary>消息 / 输入框的字号</summary>
    public const int FONT_SIZE = 18;
    /// <summary>底部那一列的高度：消息往上长，长到这个高度就到顶（更早的自动滚掉）</summary>
    public const float COLUMN_HEIGHT = 240.0f;
    /// <summary>输入条高度</summary>
    public const float BAR_HEIGHT = 32.0f;
    /// <summary>消息区高度（= 底部这一列减输入条）：这个值**钉死**，见 `_build()` 里的 `LogClip`</summary>
    public const float LOG_HEIGHT = COLUMN_HEIGHT - BAR_HEIGHT;
    /// <summary>多久没有新消息就把现有消息藏起来（秒）；聊天框开着时不计这个延时</summary>
    public const float HIDE_AFTER_SECONDS = 8.0f;
    /// <summary>消息行左右各留多少内边距（与 `_flat_style()` 的 content_margin 一致；算宽度时要加回去）</summary>
    public const float ROW_PADDING = 12.0f;
    /// <summary>量字宽时多给的余量：正好等于字宽时，最后一个字会被「差一点点」挤到下一行</summary>
    public const float WIDTH_SLACK = 4.0f;

    /// <summary>半透明底色：**输入条与每一条消息共用这一块**</summary>
    public static readonly Color BAR_BG = new(0.0f, 0.0f, 0.0f, 0.42f);
    /// <summary>玩家消息的字色</summary>
    public static readonly Color TEXT_COLOR = new(1.0f, 1.0f, 1.0f, 0.96f);
    /// <summary>系统消息的字色（黄色）</summary>
    public static readonly Color SYSTEM_COLOR = new(1.0f, 0.84f, 0.25f, 1.0f);
    /// <summary>描边色</summary>
    public static readonly Color OUTLINE_COLOR = new(0.0f, 0.0f, 0.0f, 0.85f);

    /// <summary>消息服务（由 `Main.cs` 注入）</summary>
    private ChatService _service;
    /// <summary>底部这一列</summary>
    private VBoxContainer _column;
    /// <summary>消息区外壳：高度钉死 `LOG_HEIGHT`、内容超出就裁掉（见 `_build()`）</summary>
    private Control _log_clip;
    /// <summary>消息行容器</summary>
    private VBoxContainer _log_box;
    /// <summary>输入条（含输入框）</summary>
    private PanelContainer _bar;
    /// <summary>输入框</summary>
    private LineEdit _edit;
    /// <summary>输入框现在是展开的吗</summary>
    private bool _open;
    /// <summary>「一段没有新消息就把消息藏起来」的计时器（一次性；来新消息就重头计）</summary>
    private Timer _hide_timer;
    /// <summary>「带前缀快捷打开」的动作：action → 前缀（别的模组登记，见 `register_quick_open()`）</summary>
    private readonly Godot.Collections.Dictionary _quick_open = new();

    /// <summary>注入消息服务（必须在 `AddChild()` 之前调，见 `Main.cs`）</summary>
    public void setup(ChatService chat_service)
    {
        _service = chat_service;
        if (_service == null)
        {
            return;
        }
        _service.message_added += _on_message_added;
        // 清屏（`/cls`）：服务把历史清掉后，这里照着空历史重画一遍 = 已显示的行一起消失
        _service.history_cleared += _render_history;
    }

    public override void _Ready()
    {
        Layer = LAYER;
        _build();
        _render_history();
    }

    //region 界面

    private void _build()
    {
        var root = new Control { Name = "Root" };
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        root.MouseFilter = Control.MouseFilterEnum.Ignore;
        AddChild(root);

        // 底部这一列：**贴死窗口**（左右到下沿都不留白），内容从下往上长
        _column = new VBoxContainer { Name = "Column" };
        _column.AnchorLeft = 0.0f;
        _column.AnchorTop = 1.0f;
        _column.AnchorRight = 1.0f;
        _column.AnchorBottom = 1.0f;
        _column.OffsetLeft = 0.0f;
        _column.OffsetTop = -COLUMN_HEIGHT;
        _column.OffsetRight = 0.0f;
        _column.OffsetBottom = 0.0f;
        _column.Alignment = BoxContainer.AlignmentMode.End;
        // 0：消息块与输入条之间也不留缝（否则中间会露出一条草坪）
        _column.AddThemeConstantOverride("separation", 0);
        _column.MouseFilter = Control.MouseFilterEnum.Ignore;
        root.AddChild(_column);

        // 消息区外壳：**高度钉死 `LOG_HEIGHT`**
        _log_clip = new Control { Name = "LogClip" };
        _log_clip.CustomMinimumSize = new Vector2(0.0f, LOG_HEIGHT);
        _log_clip.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        _log_clip.ClipContents = true;
        _log_clip.MouseFilter = Control.MouseFilterEnum.Ignore;
        _column.AddChild(_log_clip);

        // 消息列：**高度自己按内容长**（`_update_log_height()`），底边贴外壳下沿，
        // 长过外壳的部分在外壳上沿被裁掉 —— 最早的那条被「顶出去」，不是盖住输入框。
        _log_box = new VBoxContainer { Name = "Log" };
        _log_box.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _log_box.Alignment = BoxContainer.AlignmentMode.End;
        // 0：行与行之间不留缝 —— 每条消息的底块上下相接，看起来是一整块
        _log_box.AddThemeConstantOverride("separation", 0);
        _log_box.MouseFilter = Control.MouseFilterEnum.Ignore;
        _log_clip.AddChild(_log_box);
        // 内容一变（加行 / 折行 / 换字体）高度就得跟着变：引擎自己发这个信号最准
        _log_box.MinimumSizeChanged += _update_log_height;
        // 窗口尺寸变了：宽度上限跟着变，重新夹一次
        _column.Resized += _refresh_log_width;

        _column.AddChild(_build_input_bar());

        _hide_timer = new Timer { Name = "HideTimer" };
        _hide_timer.OneShot = true;
        _hide_timer.WaitTime = HIDE_AFTER_SECONDS;
        _hide_timer.Timeout += _on_hide_timeout;
        AddChild(_hide_timer);
    }

    /// <summary>底部那条半透明输入框（收起状态）</summary>
    private PanelContainer _build_input_bar()
    {
        _bar = new PanelContainer { Name = "Bar" };
        _bar.CustomMinimumSize = new Vector2(0.0f, BAR_HEIGHT);
        // 点输入条 = 点聊天框：别让这一下穿透到草坪上
        _bar.MouseFilter = Control.MouseFilterEnum.Stop;
        _bar.Visible = false;
        _bar.AddThemeStyleboxOverride("panel", _flat_style());

        _edit = new LineEdit { Name = "Input" };
        _edit.PlaceholderText = PLACEHOLDER;
        _edit.MaxLength = ChatService.MAX_TEXT_LENGTH;
        _edit.AddThemeFontSizeOverride("font_size", FONT_SIZE);
        var face = UiStyle.font();
        if (face != null)
        {
            _edit.AddThemeFontOverride("font", face);
        }
        _edit.AddThemeColorOverride("font_color", TEXT_COLOR);
        _edit.AddThemeColorOverride("font_placeholder_color", new Color(1.0f, 1.0f, 1.0f, 0.40f));
        _edit.AddThemeColorOverride("caret_color", new Color(1.0f, 1.0f, 1.0f, 0.90f));
        // 主题里 LineEdit 那套绿框 / 绿字全换成空样式 + 白字
        var empty = new StyleBoxEmpty();
        empty.ContentMarginLeft = 8.0f;
        empty.ContentMarginRight = 8.0f;
        foreach (var state in new[] { "normal", "focus", "read_only" })
        {
            _edit.AddThemeStyleboxOverride(state, empty);
        }
        _edit.TextSubmitted += _on_text_submitted;
        _bar.AddChild(_edit);
        return _bar;
    }

    /// <summary>
    /// 半透明、**无边框**：四边描边宽度全为 0，也不做圆角 / 阴影
    ///
    /// ★ **输入条与每一条消息共用这一块**：两处都走这个函数，改底色只改一处。
    /// </summary>
    private static StyleBoxFlat _flat_style()
    {
        var style = new StyleBoxFlat();
        style.BgColor = BAR_BG;
        style.SetBorderWidthAll(0);
        style.SetCornerRadiusAll(0);
        style.ContentMarginLeft = 6.0f;
        style.ContentMarginRight = 6.0f;
        style.ContentMarginTop = 2.0f;
        style.ContentMarginBottom = 2.0f;
        return style;
    }

    //endregion

    //region 消息

    private void _on_message_added(Godot.Collections.Dictionary entry)
    {
        _add_line(entry);
        while (_log_box.GetChildCount() > MAX_VISIBLE_LINES)
        {
            var oldest = _log_box.GetChild(0);
            _log_box.RemoveChild(oldest);
            oldest.QueueFree();
        }
        // 新消息一到就重新露出来，并重新开始计「多久没新消息」
        _show_log();
        _restart_hide_timer();
        // 可能这一条就是最长的那条：宽度跟着变（宽度一变，高度也跟着重算）
        _refresh_log_width();
        _update_log_height();
    }

    /// <summary>
    /// 一条消息 = 一块**和输入条同款半透明底**的面板 + 里面一行字
    ///
    /// 面板宽度跟着 `_log_box` 走（= 最长那条消息的宽度，见 `_refresh_log_width()`），
    /// 所以每条消息的底色一样长、一样宽；长消息在面板里换行（宽度顶到屏幕上限时）。
    /// </summary>
    private void _add_line(Godot.Collections.Dictionary entry)
    {
        var is_system = entry.ContainsKey("system") && entry["system"].AsBool();
        var row = new PanelContainer { Name = "Line" };
        row.MouseFilter = Control.MouseFilterEnum.Ignore;
        row.AddThemeStyleboxOverride("panel", _flat_style());

        var label = new Label
        {
            Text = ChatService.format_entry(entry),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", FONT_SIZE);
        var face = UiStyle.font();
        if (face != null)
        {
            label.AddThemeFontOverride("font", face);
        }
        label.AddThemeColorOverride("font_color", is_system ? SYSTEM_COLOR : TEXT_COLOR);
        label.AddThemeColorOverride("font_outline_color", OUTLINE_COLOR);
        label.AddThemeConstantOverride("outline_size", 4);
        row.AddChild(label);
        _log_box.AddChild(row);
    }

    /// <summary>服务里已经攒下的消息照着补一遍（界面比消息晚造 / 重建时用）</summary>
    private void _render_history()
    {
        foreach (var child in _log_box.GetChildren())
        {
            _log_box.RemoveChild(child);
            child.QueueFree();
        }
        if (_service != null)
        {
            var entries = _service.history;
            var start = Mathf.Max(0, entries.Count - MAX_VISIBLE_LINES);
            for (var i = start; i < entries.Count; i++)
            {
                _add_line(entries[i]);
            }
        }
        // 有旧消息就按「刚收到的」算一次：先露出来，再起隐藏延时
        if (_log_box.GetChildCount() > 0)
        {
            _show_log();
        }
        _restart_hide_timer();
        _refresh_log_width();
        _update_log_height();
    }

    /// <summary>
    /// 消息区的宽度 = **当前显示的最长那条消息**（不是整屏宽）
    ///
    /// 为什么要自己量：`Label` 开了 autowrap，它的最小宽度只是「最长的一个不可断块」，
    /// 拿它当宽度会让每行各宽各的。这里按字体实测每一行的字宽取最大值，
    /// 加上内边距与一点余量，再夹到屏幕可用宽度之内（超长消息就按屏宽折行，宽度顶到上限）。
    /// </summary>
    private void _refresh_log_width()
    {
        if (_log_box == null || _column == null)
        {
            return;
        }
        var widest = 0.0f;
        foreach (var child in _log_box.GetChildren())
        {
            if (child is not PanelContainer row || row.GetChildCount() == 0)
            {
                continue;
            }
            if (row.GetChild(0) is Label label)
            {
                widest = Mathf.Max(widest, _measure_label_width(label));
            }
        }
        var target = 0.0f;
        if (widest > 0.0f)
        {
            // 上限 = 底部这一列的可用宽度（它贴死窗口两侧，所以就是整屏宽；
            // 还没布局出来时按视口算）
            var cap = _column.Size.X;
            if (cap <= 0.0f)
            {
                var viewport = GetViewport();
                if (viewport == null)
                {
                    return;
                }
                cap = viewport.GetVisibleRect().Size.X;
            }
            if (cap <= 0.0f)
            {
                return;
            }
            target = Mathf.Min(widest + ROW_PADDING + WIDTH_SLACK, cap);
        }
        // 宽度写在 offset 上：消息列的父是普通 `Control`，尺寸由 anchor / offset 给（不吃最小尺寸）
        if (Mathf.Abs(_log_box.OffsetRight - target) < 0.5f)
        {
            return;
        }
        _log_box.OffsetRight = target;
        // 宽度一变，折行数就可能变：高度跟着重算一次
        _update_log_height();
    }

    /// <summary>
    /// 消息列的高度 = **内容的高度**（底边钉在外壳下沿）
    ///
    /// 内容比外壳高时多出来的部分**往上溢出**、被外壳裁掉 ——
    /// 所以消息再多，下面的输入条也还是贴着窗口底边。
    /// </summary>
    private void _update_log_height()
    {
        if (_log_box == null)
        {
            return;
        }
        var top = -_log_box.GetCombinedMinimumSize().Y;
        // 值没变就别写：写 offset 会再触发一次 `minimum_size_changed`，省掉这一圈
        if (Mathf.Abs(_log_box.OffsetTop - top) < 0.5f)
        {
            return;
        }
        _log_box.OffsetTop = top;
    }

    /// <summary>一行消息的实际字宽（用它自己的主题字体 / 字号量，换字体不用改这里）</summary>
    private static float _measure_label_width(Label label)
    {
        var font = label.GetThemeFont("font");
        if (font == null)
        {
            return 0.0f;
        }
        return font.GetStringSize(label.Text, HorizontalAlignment.Left, -1,
            label.GetThemeFontSize("font_size")).X;
    }

    /// <summary>消息露出来（新消息到 / 打开聊天框时）</summary>
    private void _show_log()
    {
        _log_box.Visible = true;
        // 藏起来的那会儿最小尺寸是按 0 算的，露出来之后补一次高度
        _update_log_height();
    }

    /// <summary>
    /// 重头开始计「多久没有新消息」
    ///
    /// 聊天框开着、或者一条消息都没有时不计 —— 那两种情况下「藏起来」都没有意义。
    /// </summary>
    private void _restart_hide_timer()
    {
        if (_hide_timer == null)
        {
            return;
        }
        _hide_timer.Stop();
        if (_open || _log_box.GetChildCount() == 0)
        {
            return;
        }
        _hide_timer.Start();
    }

    /// <summary>一段时间没新消息：把现有消息藏起来（不是删，来新消息立刻再露出来）</summary>
    private void _on_hide_timeout()
    {
        if (_open)
        {
            return;
        }
        _log_box.Visible = false;
    }

    //endregion

    //region 快捷打开（别的模组登记）

    /// <summary>
    /// 登记一个「带前缀快捷打开」的动作：**聊天框收起时**按这个键 = 展开输入框并预填 [param prefix]
    ///
    /// 唯一的现役调用方是指令模组（`/` 键 → 预填 `/`）—— 键本身由 `KeyBindings` 注册，
    /// 所以玩家能在设置面板里改键；本文件只认动作名，不认识任何具体模组。
    /// 模组关掉时调 `unregister_quick_open()` 撤掉。
    /// </summary>
    public void register_quick_open(StringName action, string prefix)
    {
        if (action.ToString().Length == 0 || prefix.Length == 0)
        {
            return;
        }
        _quick_open[action] = prefix;
    }

    public void unregister_quick_open(StringName action)
    {
        _quick_open.Remove(action);
    }

    /// <summary>这一下按键是不是某个「快捷打开」动作：是就返回要预填的前缀，否则空串</summary>
    private string _match_quick_open()
    {
        foreach (var action in _quick_open.Keys)
        {
            if (!InputMap.HasAction(action.AsStringName()))
            {
                continue;
            }
            if (Input.IsActionJustPressed(action.AsStringName()))
            {
                return _quick_open[action].AsString();
            }
        }
        return "";
    }

    //endregion

    //region 交互

    /// <summary>打字键：展开 / 收起输入框（输入框有焦点时这行收不到 —— LineEdit 把字符吃掉了）</summary>
    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey key || key.Echo || !key.Pressed)
        {
            return;
        }
        // 收起时才认「快捷打开」（开着的时候那个字符归 LineEdit，别再抢一次）
        if (!_open)
        {
            var prefix = _match_quick_open();
            if (prefix.Length > 0)
            {
                GetViewport().SetInputAsHandled();
                open_box(prefix);
                return;
            }
        }
        if (!InputMap.HasAction(OPEN_ACTION))
        {
            return;
        }
        if (!Input.IsActionJustPressed(OPEN_ACTION))
        {
            return;
        }
        GetViewport().SetInputAsHandled();
        if (_open)
        {
            close_box();
        }
        else
        {
            open_box();
        }
    }

    /// <summary>Esc 取消（`LineEdit` 不接这个键，必须在这里吃掉，免得漏给别的界面）</summary>
    public override void _Input(InputEvent @event)
    {
        if (!_open)
        {
            return;
        }
        if (@event is not InputEventKey key || key.Echo || !key.Pressed)
        {
            return;
        }
        if (key.Keycode != Key.Escape)
        {
            return;
        }
        GetViewport().SetInputAsHandled();
        close_box();
    }

    /// <summary>
    /// 展开输入框并聚焦；[param prefix] 是要**预填**进输入框的开头（默认空 = 清空，
    /// 指令模组的 `/` 键传 `"/"`，等于玩家自己敲了一个斜杠），光标停在它后面继续打字
    /// </summary>
    public void open_box(string prefix = "")
    {
        if (_open)
        {
            return;
        }
        _open = true;
        _bar.Visible = true;
        // 打开着的时候消息不藏：正在看 / 正在打字，别把字收走
        _show_log();
        _hide_timer?.Stop();
        _edit.Text = prefix;
        _edit.GrabFocus();
        _edit.CaretColumn = _edit.Text.Length;
    }

    public void close_box()
    {
        if (!_open)
        {
            return;
        }
        _open = false;
        _bar.Visible = false;
        _edit.Text = "";
        _edit.ReleaseFocus();
        // 收起来之后再按「多久没新消息」计一次，到点才藏
        _restart_hide_timer();
    }

    private void _on_text_submitted(string text)
    {
        close_box();
        _service?.submit(text);
    }

    //endregion
}
