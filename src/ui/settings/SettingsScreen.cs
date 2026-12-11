using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 设置面板的界面壳（由 autoload `SettingsPanel` 实例化并常驻）
///
/// 移植自 `src/ui/settings/settings_screen.gd`。样式：半透明黑底 + 白色边框 + 白字 + 圆角矩形（`UiStyle`）；
/// 页签贴在面板**右侧**、由上到下竖排：核心页「设置」「快捷键」「模组」，模组注册的页接在后面
/// （`SettingsPanel.register_page()` → `add_page()`，运行期追加，key 去重）。
/// 面板左上角的标题就是**当前页页签的文字**（换页跟着换），不再固定写「设置」。
///
/// 只做「壳 + 页路由」，内容全在 `SettingsPage` 里拼，组件见 `src/ui/widgets/`：
///   SettingsPage / SettingsSection / SettingsRow / SettingsTabButton / KeyBindingRow / ModsBrowser
///
/// 尺寸按 1066x600 基准算：面板 760x470 居中偏左，右边留 132 给页签。
/// 「屏幕比例」可以选到 4:3（视口 800x600），760 + 132 就顶出屏幕了，所以 `_update_layout()`
/// 里的面板尺寸是**按视口收窄**的（16:9 下算出来仍是 760x470，画面不变）。
/// </summary>
public partial class SettingsScreen : Control
{
    [Signal]
    public delegate void closedEventHandler();

    [Signal]
    public delegate void capture_state_changedEventHandler(bool capturing);

    /// <summary>面板主体尺寸（视口够大时用这个；4:3 视口偏窄，按 `_update_layout()` 缩）</summary>
    public static readonly Vector2 PANEL_SIZE = new(760.0f, 470.0f);
    /// <summary>页签列宽 / 页签之间的竖直间距</summary>
    public const float TAB_WIDTH = 132.0f;
    public const float TAB_GAP = 8.0f;
    /// <summary>页签左边缘压进面板边框的像素（视觉上连成一体，不出现双线）</summary>
    public const float TAB_OVERLAP = 2.0f;
    /// <summary>面板贴边留的余量 / 收窄后的最小尺寸（再小控件就挤不下了）</summary>
    public const float EDGE_MARGIN = 12.0f;
    public static readonly Vector2 MIN_PANEL_SIZE = new(520.0f, 320.0f);
    /// <summary>模态登记 id（`GlobalUtils.set_modal_overlay()`；战斗 / 主菜单只问「有没有模态」）</summary>
    public static readonly StringName MODAL_ID = "settings_panel";

    private Control _frame;
    private PanelContainer _body;
    private VBoxContainer _tabs;
    private Control _pageHolder;
    private readonly List<SettingsPage> _pages = new();
    /// <summary>与 `_pages` 一一对应的页签 key（核心页 `core.*`，模组页用自己命名空间）</summary>
    private readonly List<StringName> _pageKeys = new();
    private readonly List<SettingsTabButton> _tabButtons = new();
    private readonly List<KeyBindingRow> _bindingRows = new();
    /// <summary>
    /// 快捷键页的行容器：模组会**在面板建好之后**才注册动作（模组在标题画面安装），
    /// 所以这一页每次打开都要按最新 `KeyBindings.get_actions()` 重铺一遍（见 `_refresh_key_rows()`）
    /// </summary>
    private VBoxContainer _keyRows;
    /// <summary>模组页内容（左侧列表 + 右侧详情）；打开面板时刷新一次</summary>
    private ModsBrowser _modsBrowser;
    /// <summary>面板左上角标题：显示当前页页签的文字（`_select_page()` 里刷新）</summary>
    private Label _titleLabel;
    /// <summary>设置页的下拉框（打开面板时对齐当前比例）</summary>
    private OptionButton _displayOption;
    private int _activePage;
    private int _capturingRows;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        // 铺满全屏并吃掉鼠标：面板开着时点不到下层的按钮 / 木牌
        MouseFilter = MouseFilterEnum.Stop;
        _build_frame();
        _build_body();
        _build_tabs();
        _build_pages();
        Resized += _update_layout;
        _update_layout();
        Visible = false;
    }

    //region 开关

    public void open()
    {
        _cancel_all_captures();
        Visible = true;
        // 登记成模态：下层界面（战斗 / 主菜单）据此不响应键鼠，不认识「设置面板」这个名字
        GlobalUtils.Instance.set_modal_overlay(MODAL_ID, true);
        // 模组可能刚摘掉页签，下标要夹回合法范围
        _select_page(Mathf.Clamp(_activePage, 0, _pages.Count - 1));
        // 模组列表顺着运行期走：每次打开重读一遍候选 / 启用状态
        _modsBrowser?.refresh();
        // 快捷键页同理：模组（聊天 / 指令等）在面板建好之后才注册动作
        _refresh_key_rows();
        // 画面比例可能被别的入口改过（现在只有本页，留着不吃亏）
        _sync_display_page();
    }

    public void close()
    {
        _cancel_all_captures();
        Visible = false;
        GlobalUtils.Instance.set_modal_overlay(MODAL_ID, false);
        EmitSignal(SignalName.closed);
    }

    public bool is_capturing()
    {
        return _capturingRows > 0;
    }

    //endregion

    //region 搭建

    private void _build_frame()
    {
        _frame = new Control
        {
            Name = "Frame",
            // 只有子控件（面板 / 页签）吃鼠标，Frame 自己不吃
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_frame);
    }

    private void _build_body()
    {
        _body = new PanelContainer
        {
            Name = "Body",
        };
        _body.AddThemeStyleboxOverride("panel", UiStyle.panel_box());
        _frame.AddChild(_body);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 14);
        _body.AddChild(column);

        var header = new HBoxContainer();
        column.AddChild(header);
        // 标题 = 当前页页签的文字，进 `_select_page()` 时改
        _titleLabel = UiStyle.label("", UiStyle.FONT_SIZE_TITLE);
        _titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_titleLabel);
        var closeButton = UiStyle.make_button("关闭");
        closeButton.Pressed += _on_close_pressed;
        header.AddChild(closeButton);

        column.AddChild(UiStyle.divider());

        _pageHolder = new Control
        {
            Name = "PageHolder",
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        column.AddChild(_pageHolder);
    }

    private void _build_tabs()
    {
        _tabs = new VBoxContainer
        {
            Name = "Tabs",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _tabs.AddThemeConstantOverride("separation", (int)TAB_GAP);
        _frame.AddChild(_tabs);
    }

    private void _build_pages()
    {
        _build_display_page(_add_page("设置", "core.display"));
        _build_key_page(_add_page("快捷键", "core.key_bindings"));
        _build_mods_page(_add_page("模组", "core.mods"));
        _select_page(0);
    }

    /// <summary>
    /// 设置页：屏幕比例 + 收集开关 + 操作提示 + 战斗 / 调试显示 + 性能显示（改动立即生效并落盘）
    ///
    /// 不写说明文字、不套页面标题 —— 标题在面板左上角（= 页签文字）。
    /// 只转交 `DisplaySettings` / `GameplaySettings`，真数据 / 落盘都在那两个 autoload 里。
    /// </summary>
    private void _build_display_page(SettingsPage page)
    {
        var row = page.add_row("屏幕比例");
        _displayOption = UiStyle.make_option_button(DisplaySettings.Instance.get_options());
        _displayOption.Select(DisplaySettings.Instance.get_ratio_index());
        _displayOption.ItemSelected += _on_ratio_selected;
        row.add_control(_displayOption);

        var appearance = page.add_section("画面");
        // 原版 `Board::InitBushes()` 的 6 丛灌木：一层装饰，僵尸走进该行时摇一下
        appearance.add_content(_setting_toggle("每行右侧灌木丛", GameplaySettings.Instance.is_show_lawn_bushes(),
            GameplaySettings.Instance.set_show_lawn_bushes));

        var collect = page.add_section("收集");
        collect.add_content(_setting_toggle("滑动收集掉落物", GameplaySettings.Instance.is_slide_collect(),
            GameplaySettings.Instance.set_slide_collect));
        collect.add_content(_setting_toggle("自动收集阳光", GameplaySettings.Instance.is_auto_collect_sun(),
            GameplaySettings.Instance.set_auto_collect_sun));
        collect.add_content(_setting_toggle("自动收集钱币", GameplaySettings.Instance.is_auto_collect_coin(),
            GameplaySettings.Instance.set_auto_collect_coin));

        var operation = page.add_section("操作");
        operation.add_content(_setting_toggle("操作提示", GameplaySettings.Instance.is_operation_hint(),
            GameplaySettings.Instance.set_operation_hint));
        // 快捷键开关：关掉后对应按键不响应；键位本身仍在「快捷键」页改
        operation.add_content(_setting_toggle("允许使用卡槽快捷键", GameplaySettings.Instance.is_hotkey_card_slots(),
            GameplaySettings.Instance.set_hotkey_card_slots));
        operation.add_content(_setting_toggle("允许使用铲子快捷键", GameplaySettings.Instance.is_hotkey_shovel(),
            GameplaySettings.Instance.set_hotkey_shovel));
        operation.add_content(_setting_toggle("一键收集掉落物", GameplaySettings.Instance.is_hotkey_collect(),
            GameplaySettings.Instance.set_hotkey_collect));

        var battleShow = page.add_section("战斗显示");
        battleShow.add_content(_setting_toggle("显示僵尸受伤", GameplaySettings.Instance.is_show_damage(),
            GameplaySettings.Instance.set_show_damage));

        var debugShow = page.add_section("调试显示");
        debugShow.add_content(_setting_toggle("显示植物血量", GameplaySettings.Instance.is_show_plant_health(),
            GameplaySettings.Instance.set_show_plant_health));
        debugShow.add_content(_setting_toggle("显示僵尸血量", GameplaySettings.Instance.is_show_zombie_health(),
            GameplaySettings.Instance.set_show_zombie_health));
        debugShow.add_content(_setting_toggle("显示植物碰撞箱", GameplaySettings.Instance.is_show_plant_box(),
            GameplaySettings.Instance.set_show_plant_box));
        debugShow.add_content(_setting_toggle("显示僵尸碰撞箱", GameplaySettings.Instance.is_show_zombie_box(),
            GameplaySettings.Instance.set_show_zombie_box));

        var perf = page.add_section("性能显示");
        // 左上角常驻一行 FPS / MSPT（autoload `PerfOverlay` 画，本页只转交开关）
        perf.add_content(_setting_toggle("显示 FPS / MSPT", GameplaySettings.Instance.is_show_perf(),
            GameplaySettings.Instance.set_show_perf));
    }

    /// <summary>一行「名称 + 勾选框」，勾选结果交给 <paramref name="setter"/>（`GameplaySettings` 的 setter）</summary>
    private static SettingsRow _setting_toggle(string label_text, bool value, Action<bool> setter)
    {
        var row = new SettingsRow();
        row.setup(label_text);
        var check = UiStyle.make_check_box("");
        check.ButtonPressed = value;
        check.Toggled += pressed => setter(pressed);
        row.add_control(check);
        return row;
    }

    /// <summary>模组页：左侧列表 + 右侧详情（`ModsBrowser`），开关只写配置、重启后生效</summary>
    private void _build_mods_page(SettingsPage page)
    {
        var browser = new ModsBrowser
        {
            Name = "ModsBrowser",
        };
        browser.setup();
        page.set_body(browser);
        browser.enabled_changed += _on_mod_enabled_changed;
        _modsBrowser = browser;
    }

    private void _build_key_page(SettingsPage page)
    {
        var section = page.add_section("快捷键");
        // 行不直接挂在 section 下：打开面板时要整批重铺（模组后注册的动作也要露出来）
        _keyRows = new VBoxContainer
        {
            Name = "KeyRows",
        };
        _keyRows.AddThemeConstantOverride("separation", 6);
        section.add_content(_keyRows);
        _refresh_key_rows();

        var resetAll = UiStyle.make_button("全部恢复默认");
        resetAll.Pressed += _on_reset_all_pressed;
        page.add_footer_node(resetAll);
    }

    /// <summary>
    /// 按当前 `KeyBindings.get_actions()` 重铺快捷键行（打开面板时调；动作可能比面板晚注册）
    ///
    /// 收藏 / 全部恢复默认这类按钮不在这里重建 —— 它们挂在页脚上，和行无关。
    /// </summary>
    private void _refresh_key_rows()
    {
        if (_keyRows == null)
        {
            return;
        }
        _cancel_all_captures();
        foreach (var child in _keyRows.GetChildren())
        {
            _keyRows.RemoveChild(child);
            child.QueueFree();
        }
        _bindingRows.Clear();
        var actions = KeyBindings.Instance.get_actions();
        if (actions.Count == 0)
        {
            _keyRows.AddChild(UiStyle.label("暂无可用快捷键", UiStyle.FONT_SIZE, UiStyle.TEXT_MUTED));
            return;
        }
        foreach (var action in actions)
        {
            var row = new KeyBindingRow();
            row.setup_key(action, KeyBindings.Instance.get_label(action), KeyBindings.Instance.get_binding(action));
            row.binding_changed += _on_binding_changed;
            row.capture_state_changed += _on_capture_state_changed;
            _keyRows.AddChild(row);
            _bindingRows.Add(row);
        }
    }

    /// <summary>加一个页面 + 一个页签，返回页面本体；<paramref name="key"/> 用于去重与卸载</summary>
    private SettingsPage _add_page(string tab_title, StringName key)
    {
        var page = new SettingsPage();
        page.setup();
        _pageHolder.AddChild(page);
        page.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _pages.Add(page);
        _pageKeys.Add(key);

        var button = new SettingsTabButton();
        button.setup(tab_title);
        // 绑 key 而不是下标：摘页签时下标会挪，key 不会
        button.Pressed += () => _select_page_by_key(key);
        _tabs.AddChild(button);
        _tabButtons.Add(button);
        return page;
    }

    //region 页签注册（模组用）

    /// <summary>
    /// 追加一个页签 + 一个空页，返回是否成功；<paramref name="builder"/> 收到 `SettingsPage`，往里拼内容
    ///
    /// `key` 全局唯一（建议 `&lt;模组id&gt;:&lt;用途&gt;`）：重复注册只告警并返回 false，
    /// 卸载用同一个 key 调 `remove_page()`。`builder` 留空就是一个空页。
    /// </summary>
    public bool add_page(StringName key, string tab_title, Action<SettingsPage> builder = null)
    {
        if (key.ToString().Length == 0)
        {
            Log.Error($"设置面板：页签 key 不能为空（页签「{tab_title}」）");
            return false;
        }
        if (find_page(key) >= 0)
        {
            Log.Warn($"设置面板：页签 key「{key}」重复注册，忽略（页签「{tab_title}」）");
            return false;
        }
        var page = _add_page(tab_title, key);
        builder?.Invoke(page);
        Log.Info($"设置面板：新增页签「{tab_title}」（key={key}）");
        return true;
    }

    /// <summary>按 key 摘掉页签与页面；摘的是当前页时回落到首页</summary>
    public bool remove_page(StringName key)
    {
        var index = find_page(key);
        if (index < 0)
        {
            return false;
        }
        var tabTitle = _tabButtons[index].Text;
        var wasActive = _activePage == index;
        var page = _pages[index];
        var button = _tabButtons[index];
        _pages.RemoveAt(index);
        _pageKeys.RemoveAt(index);
        _tabButtons.RemoveAt(index);
        page.QueueFree();
        button.QueueFree();
        // 下标挪了：活动页跟着左移，被摘掉就回首页
        if (_activePage > index)
        {
            _activePage -= 1;
        }
        else if (wasActive)
        {
            _activePage = 0;
        }
        _select_page(_activePage);
        Log.Info($"设置面板：移除页签「{tabTitle}」（key={key}）");
        return true;
    }

    /// <summary>页签 key 的下标；没有返回 -1</summary>
    public int find_page(StringName key)
    {
        for (var i = 0; i < _pageKeys.Count; i++)
        {
            if (_pageKeys[i] == key)
            {
                return i;
            }
        }
        return -1;
    }

    //endregion

    private void _select_page(int index)
    {
        if (index < 0 || index >= _pages.Count)
        {
            return;
        }
        _activePage = index;
        _cancel_all_captures();
        for (var i = 0; i < _pages.Count; i++)
        {
            _pages[i].Visible = i == index;
        }
        for (var i = 0; i < _tabButtons.Count; i++)
        {
            _tabButtons[i].set_active(i == index);
        }
        // 标题跟着活动页走（文字取自页签，模组注册的页也一样）
        if (_titleLabel != null && index < _tabButtons.Count)
        {
            _titleLabel.Text = _tabButtons[index].Text;
        }
    }

    private void _select_page_by_key(StringName key)
    {
        _select_page(find_page(key));
    }

    /// <summary>
    /// 居中摆放：面板在左、页签贴它右边；面板尺寸变了只动这里
    ///
    /// 面板尺寸按视口收窄：4:3 视口只有 800 宽，760 + 132 顶不住，得压到 644。
    /// 16:9（1066x600）下算出来仍是 760x470，画面与以前一致。
    /// </summary>
    private void _update_layout()
    {
        if (_frame == null)
        {
            return;
        }
        var panel = new Vector2(
            Mathf.Min(PANEL_SIZE.X, Mathf.Max(Size.X - TAB_WIDTH - EDGE_MARGIN * 2.0f, MIN_PANEL_SIZE.X)),
            Mathf.Min(PANEL_SIZE.Y, Mathf.Max(Size.Y - EDGE_MARGIN * 2.0f, MIN_PANEL_SIZE.Y)));
        var total = new Vector2(panel.X + TAB_WIDTH, panel.Y);
        _frame.Size = total;
        _frame.Position = ((Size - total) * 0.5f).Round();
        _body.Position = Vector2.Zero;
        _body.Size = panel;
        _tabs.Position = new Vector2(panel.X - TAB_OVERLAP, 0.0f);
        _tabs.Size = new Vector2(TAB_WIDTH, panel.Y);
    }

    //endregion

    //region 设置页

    private void _on_ratio_selected(long index)
    {
        DisplaySettings.Instance.set_ratio_index((int)index);
    }

    /// <summary>下拉框对齐 `DisplaySettings` 的当前值（打开面板时调）</summary>
    private void _sync_display_page()
    {
        if (_displayOption == null)
        {
            return;
        }
        _displayOption.Select(DisplaySettings.Instance.get_ratio_index());
    }

    //endregion

    //region 快捷键页

    private void _on_binding_changed(StringName action, GodotDictionary binding)
    {
        KeyBindings.Instance.set_binding(action,
            binding.GetValueOrDefault("keycode", 0).AsInt32(),
            binding.GetValueOrDefault("ctrl", false).AsBool(),
            binding.GetValueOrDefault("shift", false).AsBool(),
            binding.GetValueOrDefault("alt", false).AsBool());
        var conflict = KeyBindings.Instance.find_conflict(action);
        if (!string.IsNullOrEmpty(conflict.ToString()))
        {
            Log.Warn("设置面板：快捷键冲突 —— "
                + $"{KeyBindings.Instance.get_label(action)} 与 {KeyBindings.Instance.get_label(conflict)}"
                + $" 都绑定到 {KeyBindings.Instance.action_text(action)}");
        }
    }

    private void _on_reset_all_pressed()
    {
        KeyBindings.Instance.reset_all();
        foreach (var row in _bindingRows)
        {
            row.set_binding(KeyBindings.Instance.get_binding(row.action));
        }
        Log.Info("设置面板：快捷键已全部恢复默认");
    }

    private void _on_capture_state_changed(bool capturing)
    {
        _capturingRows = Mathf.Max(_capturingRows + (capturing ? 1 : -1), 0);
        EmitSignal(SignalName.capture_state_changed, is_capturing());
    }

    private void _cancel_all_captures()
    {
        foreach (var row in _bindingRows)
        {
            row.cancel_capture();
        }
    }

    private void _on_close_pressed()
    {
        close();
    }

    //endregion

    //region 模组页

    /// <summary>启用开关只落盘、重启生效；这里记一条，方便和启动日志里的「被跳过」对上</summary>
    private void _on_mod_enabled_changed(string mod_id)
    {
        Log.Info($"设置面板：模组「{mod_id}」的启用状态已改（待重启 {ModLoader.Instance.get_pending_changes().Count} 处）");
    }

    //endregion
}
