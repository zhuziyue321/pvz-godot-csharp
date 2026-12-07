using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 设置面板「模组」页的内容：左侧列表（名字 + 启用开关）+ 右侧详情
///
/// 移植自 `src/ui/widgets/mods_browser.gd`。数据全来自 `ModLoader`
/// （红线：业务代码不扫 `res://mods/`）：
///   · 候选清单 `get_mod_ids()` / `get_manifest()`
///   · 启用状态 `is_enabled()`（清单 enabled 与用户覆盖合并后的结果）
///   · 切换       `set_enabled()` —— **只写 `user://mods.cfg`，重启后生效**，不碰运行中的实例
///
/// 热重载另有 `ModLoader.reload_mods()`，本界面不调：它会清注册表与事件监听，
/// 已构建的场景抓着旧内容引用会失效，属于「留给无界面流程 / 以后原地重建」的口子。
///
/// 布局：左右两块都是半透明圆角面板，各自带 ScrollContainer；整块由设置页 `set_body()` 撑满。
/// 右侧详情末尾接模组自己的设置项（`ModBase.set_settings_builder()`），所以模组不另开页签。
/// </summary>
public partial class ModsBrowser : HBoxContainer
{
    /// <summary>某个模组的启用状态被改动（参数是模组 id；面板可据此提示「重启后生效」）</summary>
    [Signal]
    public delegate void enabled_changedEventHandler(string mod_id);

    /// <summary>左侧列表宽（面板内容区约 724 宽，右边详情占剩下的）</summary>
    public const float LIST_WIDTH = 250.0f;
    /// <summary>列表行高</summary>
    public const float ROW_HEIGHT = 34.0f;
    /// <summary>「已启用 / 已禁用」按钮宽度（三个字 + 左右内边距）</summary>
    public const float TOGGLE_WIDTH = 72.0f;
    /// <summary>内嵌小面板：比主面板淡一点，避免和面板边框打架</summary>
    public static readonly Color BOX_BG = new(0.0f, 0.0f, 0.0f, 0.35f);
    public static readonly Color BOX_BORDER = new(1.0f, 1.0f, 1.0f, 0.35f);
    /// <summary>列表选中行的底色</summary>
    public static readonly Color ROW_SELECTED = new(1.0f, 1.0f, 1.0f, 0.18f);

    private VBoxContainer _list;
    private VBoxContainer _detail;
    /// <summary>列表顶部的计数（「共 N 个 · 运行中 M 个」）</summary>
    private Label _summary;
    /// <summary>待重启提示：跟计数**同一行**靠右，出现 / 消失都不改变行高，下方列表不会跳位</summary>
    private Label _pending;
    /// <summary>当前选中的模组 id（空串 = 还没选 / 一个都没有）</summary>
    private string _selectedId = "";

    /// <summary>构建界面（由 `SettingsPage.set_body()` 挂上去后调用）</summary>
    public void setup()
    {
        AddThemeConstantOverride("separation", 12);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        _build_list_panel();
        _build_detail_panel();
        refresh();
    }

    /// <summary>重新读一遍 `ModLoader` 并重建两侧（面板打开时也调一次，对齐运行期变化）</summary>
    public void refresh()
    {
        _rebuild_list();
        var ids = ModLoader.Instance.get_mod_ids();
        if (_selectedId.Length == 0 || !ids.Contains(_selectedId))
        {
            _selectedId = ids.Count > 0 ? ids[0] : "";
        }
        _render_detail();
        _update_summary();
    }

    //region 搭建

    private void _build_list_panel()
    {
        var panel = _make_panel();
        panel.CustomMinimumSize = new Vector2(LIST_WIDTH, 0.0f);
        panel.SizeFlagsVertical = SizeFlags.ExpandFill;
        AddChild(panel);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 8);
        panel.AddChild(column);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 6);
        column.AddChild(header);

        _summary = UiStyle.label("", UiStyle.FONT_SIZE_SMALL, UiStyle.TEXT_MUTED);
        _summary.ClipText = true;
        _summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_summary);

        // 只占一行：`visible` 切换不占位，行高由左侧计数撑着，列表位置不动
        _pending = UiStyle.label("", UiStyle.FONT_SIZE_SMALL, UiStyle.TEXT_CAPTURING);
        _pending.HorizontalAlignment = HorizontalAlignment.Right;
        _pending.MouseFilter = MouseFilterEnum.Stop;
        _pending.TooltipText = "改动已保存，重启游戏后生效";
        _pending.Visible = false;
        header.AddChild(_pending);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        column.AddChild(scroll);

        _list = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _list.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(_list);
    }

    private void _build_detail_panel()
    {
        var panel = _make_panel();
        panel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        panel.SizeFlagsVertical = SizeFlags.ExpandFill;
        AddChild(panel);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        panel.AddChild(scroll);

        _detail = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _detail.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(_detail);
    }

    private static PanelContainer _make_panel()
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel",
            UiStyle.box(BOX_BG, UiStyle.BUTTON_RADIUS, BOX_BORDER, 1, 10.0f));
        return panel;
    }

    //endregion

    //region 左侧列表

    private void _rebuild_list()
    {
        _clear(_list);
        var ids = ModLoader.Instance.get_mod_ids();
        if (ids.Count == 0)
        {
            _list.AddChild(UiStyle.label("尚未扫描到模组", UiStyle.FONT_SIZE_SMALL, UiStyle.TEXT_MUTED));
            return;
        }
        foreach (var mod_id in ids)
        {
            _list.AddChild(_make_row(mod_id));
        }
    }

    /// <summary>一行 = 名字按钮（点击看详情）+ 启用/禁用键；选中行底色更亮</summary>
    private Control _make_row(string mod_id)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 4);

        var enabled = ModLoader.Instance.is_enabled(mod_id);
        var nameButton = UiStyle.make_button("");
        nameButton.Text = ModLoader.Instance.get_manifest(mod_id).GetValueOrDefault("name", mod_id).AsString();
        nameButton.TooltipText = mod_id;
        nameButton.Alignment = HorizontalAlignment.Left;
        nameButton.ClipText = true;
        nameButton.CustomMinimumSize = new Vector2(0.0f, ROW_HEIGHT);
        nameButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (mod_id == _selectedId)
        {
            nameButton.AddThemeStyleboxOverride("normal", UiStyle.button_box(ROW_SELECTED));
        }
        if (!enabled)
        {
            // 名字一起压暗，禁用状态不用看右边也知道
            foreach (var colorKey in new[] { "font_color", "font_hover_color", "font_pressed_color" })
            {
                nameButton.AddThemeColorOverride(colorKey, UiStyle.TEXT_MUTED);
            }
        }
        nameButton.Pressed += () => _on_row_pressed(mod_id);
        row.AddChild(nameButton);

        var toggle = _make_toggle_button(enabled);
        toggle.Pressed += () => _toggle(mod_id);
        row.AddChild(toggle);
        return row;
    }

    /// <summary>
    /// 「已启用 / 已禁用」文字按钮：状态自己说清楚
    ///
    /// 不用 `CheckBox`：未勾选的方框在暗底上几乎看不见，玩家会以为那一格没有控件。
    /// </summary>
    private static Button _make_toggle_button(bool enabled)
    {
        var toggle = UiStyle.make_button(enabled ? "已启用" : "已禁用", TOGGLE_WIDTH);
        toggle.TooltipText = $"点击{(enabled ? "禁用" : "启用")}（重启后生效）";
        if (!enabled)
        {
            foreach (var colorKey in new[]
                     {
                         "font_color", "font_hover_color", "font_pressed_color", "font_focus_color",
                     })
            {
                toggle.AddThemeColorOverride(colorKey, UiStyle.TEXT_MUTED);
            }
        }
        return toggle;
    }

    private void _on_row_pressed(string mod_id)
    {
        if (mod_id == _selectedId)
        {
            return;
        }
        _selectedId = mod_id;
        // 重建是为了换选中底色（按钮的 normal 样式是构建期定死的）
        _rebuild_list();
        _render_detail();
    }

    /// <summary>切换启用状态：只落盘、重启后生效，运行中的实例不动</summary>
    private void _toggle(string mod_id)
    {
        if (!ModLoader.Instance.set_enabled(mod_id, !ModLoader.Instance.is_enabled(mod_id)))
        {
            return;
        }
        // 名字明暗 / 按钮文案都跟着状态走，整行重建成最简单的做法（行数就几个）
        _rebuild_list();
        _update_summary();
        EmitSignal(SignalName.enabled_changed, mod_id);
        if (mod_id == _selectedId)
        {
            // 详情里的开关也要跟上；信号回调里直接 free 掉自己不安全，延到帧末重建
            Callable.From(_render_detail).CallDeferred();
        }
    }

    private void _update_summary()
    {
        var ids = ModLoader.Instance.get_mod_ids();
        var running = 0;
        foreach (var mod_id in ids)
        {
            if (ModLoader.Instance.is_loaded(mod_id))
            {
                running += 1;
            }
        }
        _summary.Text = $"共 {ids.Count} 个 · 运行中 {running} 个";
        // 提示固定在同一行右侧：文案要短，出现 / 消失都只换文字不换行
        var pending = ModLoader.Instance.get_pending_changes().Count;
        _pending.Text = $"待重启 {pending} 处";
        _pending.Visible = pending > 0;
    }

    //endregion

    //region 右侧详情

    private void _render_detail()
    {
        _clear(_detail);
        if (_selectedId.Length == 0)
        {
            _detail.AddChild(UiStyle.label("左侧没有可选的模组", UiStyle.FONT_SIZE, UiStyle.TEXT_MUTED));
            return;
        }

        var mod_id = _selectedId;
        var manifest = ModLoader.Instance.get_manifest(mod_id);
        var nameText = manifest.GetValueOrDefault("name", mod_id).AsString();
        var version = manifest.GetValueOrDefault("version", "0.0.0").AsString();

        // 顶部一行：名字在左，状态与启停键贴右边（状态属于「这个模组怎么样」，跟名字同一视线）
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 8);
        _detail.AddChild(header);

        var title = UiStyle.label(nameText, UiStyle.FONT_SIZE_SECTION);
        title.ClipText = true;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);

        var status = UiStyle.label(_status_text(mod_id), UiStyle.FONT_SIZE_SMALL, _status_color(mod_id));
        status.VerticalAlignment = VerticalAlignment.Center;
        status.MouseFilter = MouseFilterEnum.Stop;
        status.TooltipText = _status_hint(mod_id);
        header.AddChild(status);

        var toggle = _make_toggle_button(ModLoader.Instance.is_enabled(mod_id));
        toggle.Pressed += () => _toggle(mod_id);
        header.AddChild(toggle);

        _detail.AddChild(UiStyle.label($"v{version} · {mod_id}", UiStyle.FONT_SIZE_SMALL, UiStyle.TEXT_MUTED));
        _detail.AddChild(UiStyle.divider());

        var author = manifest.GetValueOrDefault("author", "").AsString();
        if (author.Length > 0)
        {
            _detail.AddChild(UiStyle.label($"作者：{author}", UiStyle.FONT_SIZE_SMALL, UiStyle.TEXT_MUTED));
        }

        var description = manifest.GetValueOrDefault("description", "").AsString();
        _detail.AddChild(_wrapped(description.Length > 0 ? description : "（这个模组没有写简介）",
            description.Length == 0));

        // 依赖接在简介后面：都是「这个模组是什么」的一部分，不再单独起一段
        var deps = ModLoader.Instance.get_dependencies(mod_id);
        var dependents = ModLoader.Instance.get_dependents(mod_id);
        if (deps.Count > 0)
        {
            _detail.AddChild(_wrapped($"依赖：{string.Join("、", deps)}", true));
        }
        if (dependents.Count > 0)
        {
            _detail.AddChild(_wrapped($"被依赖：{string.Join("、", dependents)}", true));
        }

        // 被跳过的原因放在最后：顶部那行只放一个词，长原因塞不下
        var reason = ModLoader.Instance.get_skip_reason(mod_id);
        if (reason.Length > 0)
        {
            _detail.AddChild(_wrapped($"跳过原因：{reason}", true));
        }

        // 模组自己的设置项接在最底下：先看清「这是什么」，再动手改
        _add_settings(mod_id);
    }

    /// <summary>
    /// 详情的「设置」一段：模组在 `on_load()` 里交出的构建器往 `SettingsPage` 里拼行
    ///
    /// 走 `ModLoader.get_mod()` 拿实例（不扫模组目录）；没加载 / 被禁用的模组没有实例，
    /// 也就不画这一段 —— 免得给「重启后才会出现」的控件做一份假界面。
    /// </summary>
    private void _add_settings(string mod_id)
    {
        var mod = ModLoader.Instance.get_mod(mod_id);
        if (mod == null || !mod.has_settings())
        {
            return;
        }
        _detail.AddChild(UiStyle.divider());
        _detail.AddChild(UiStyle.label("设置", UiStyle.FONT_SIZE_SECTION));
        // 详情本身在 ScrollContainer 里，这里用内嵌模式，不再套一层滚动
        var page = new SettingsPage();
        page.setup_inline();
        _detail.AddChild(page);
        mod.build_settings(page);
    }

    /// <summary>顶部状态文案：只放一个短词，细节进 tooltip / 下方的跳过原因</summary>
    private static string _status_text(string mod_id)
    {
        if (ModLoader.Instance.is_loaded(mod_id))
        {
            return ModLoader.Instance.is_enabled(mod_id) ? "运行中" : "重启后卸载";
        }
        if (!ModLoader.Instance.is_enabled(mod_id))
        {
            return "已禁用";
        }
        return ModLoader.Instance.get_skip_reason(mod_id).Length > 0 ? "加载失败" : "未加载";
    }

    /// <summary>状态颜色：正常态次要色，需要玩家注意的（待重启 / 失败）用提示色</summary>
    private static Color _status_color(string mod_id)
    {
        var loaded = ModLoader.Instance.is_loaded(mod_id);
        var enabled = ModLoader.Instance.is_enabled(mod_id);
        if (loaded && enabled)
        {
            return UiStyle.TEXT_MUTED;
        }
        if (!loaded && !enabled)
        {
            return UiStyle.TEXT_MUTED;
        }
        return UiStyle.TEXT_CAPTURING;
    }

    /// <summary>状态的长说明（tooltip 用）</summary>
    private static string _status_hint(string mod_id)
    {
        var loaded = ModLoader.Instance.is_loaded(mod_id);
        var enabled = ModLoader.Instance.is_enabled(mod_id);
        if (loaded && enabled)
        {
            return "已在本次运行中加载";
        }
        if (loaded)
        {
            return "本次仍在运行，重启游戏后卸载";
        }
        if (!enabled)
        {
            return "已禁用，重启后也不会加载";
        }
        var reason = ModLoader.Instance.get_skip_reason(mod_id);
        if (reason.Length == 0)
        {
            return "尚未加载";
        }
        return $"加载失败：{reason}";
    }

    private static Label _wrapped(string text, bool muted = false)
    {
        var label = UiStyle.label(text,
            muted ? UiStyle.FONT_SIZE_SMALL : UiStyle.FONT_SIZE,
            muted ? UiStyle.TEXT_MUTED : UiStyle.TEXT);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }

    //endregion

    /// <summary>清空容器：先摘出树再排队释放，免得同一帧里新旧节点叠在一起</summary>
    private static void _clear(VBoxContainer container)
    {
        foreach (var child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }
}
