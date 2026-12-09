using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz.Mods.CustomLevel;

/// <summary>
/// 自制关卡选关页：5 列 × 4 行分页网格，卡片上直接写关卡名
///
/// 移植自 `../pvz-dream-refactor/mods/custom_level/custom_choose_level.gd`
/// （场景 `custom_choose_level.tscn` 是同一份布局：`Challenge_Blank` 卡片 +
/// `Challenge_Window` 悬停框 + `MiniGame_trophy` 通关标记）。
/// 区别只有一处：本工程的关卡来源多一条「模组目录下的 levels/」，所以提示文案里两个目录都写。
///
/// 数据全走 `CustomLevelCatalog`；**能不能进关**以 `level` 表为准 ——
/// 关卡在启动时登记（见 `Main.cs`），所以运行中才丢进来的关卡会显示成半透明「重启后可用」。
///
/// 进关参数（`BattleLauncher.enter()` 的形状）在 `_build_entry()` 里拼：
/// 比冒险 / 挑战多两个键 —— `custom_level: true`（不写进度）与 `return_scene`（打完回本页）。
///
/// 关联：CustomLevelCatalog.cs ｜ Main.cs ｜ `docs/模块/自制关卡.md`
/// </summary>
public partial class CustomChooseLevel : Control
{
    /// <summary>回主菜单</summary>
    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";
    /// <summary>选关贴图（原版 pak 素材，只读引用）</summary>
    public const string BLANK_TEXTURE = "res://pak/images/Challenge_Blank.png";
    public const string WINDOW_TEXTURE = "res://pak/images/Challenge_Window.png";
    public const string WINDOW_HIGHLIGHT_TEXTURE = "res://pak/images/Challenge_Window_Highlight.png";
    public const string TROPHY_TEXTURE = "res://pak/images/MiniGame_trophy.png";
    public const string BUTTON_TEXTURE = "res://pak/images/SeedChooser_Button2.png";
    public const string BUTTON_GLOW_TEXTURE = "res://pak/images/SeedChooser_Button2_Glow.png";
    /// <summary>卡片尺寸（原版 `Challenge_Blank` 的 104x115）</summary>
    public static readonly Vector2 CARD_SIZE = new(104.0f, 115.0f);
    /// <summary>网格列数 / 每页条数（5 × 4 = 20，与 Dream 一致）</summary>
    public const int GRID_COLUMNS = 5;
    public const int ROWS_PER_PAGE = 4;
    public const int PER_PAGE = GRID_COLUMNS * ROWS_PER_PAGE;
    /// <summary>卡片名字色（原版选关按钮的深蓝黑）</summary>
    public static readonly Color NAME_COLOR = new(0.152941f, 0.133333f, 0.337255f, 1.0f);
    /// <summary>未登记卡片的压暗</summary>
    public static readonly Color UNREGISTERED_MODULATE = new(1.0f, 1.0f, 1.0f, 0.45f);

    private GridContainer _grid;
    private Label _empty;
    private Label _hint;
    private Label _page_label;
    private TextureButton _last_button;
    private TextureButton _next_button;
    private TextureButton _help_button;
    private TextureButton _menu_button;

    /// <summary>本次扫到的关卡（`CustomLevelCatalog.scan()` 的形状）</summary>
    private Godot.Collections.Array<GodotDictionary> _entries = new();
    /// <summary>通关次数 `{关卡 id: 次数}`</summary>
    private GodotDictionary _records = new();
    /// <summary>当前页（0 起）</summary>
    private int _page;
    /// <summary>帮助覆盖层（点「帮助」现搭，关掉即隐藏）</summary>
    private Control _help_layer;

    public override void _Ready()
    {
        _grid = GetNode<GridContainer>("Stage/View/Grid");
        _empty = GetNode<Label>("Stage/View/Empty");
        _hint = GetNode<Label>("Stage/Hint");
        _page_label = GetNode<Label>("Stage/LabelPage");
        _last_button = GetNode<TextureButton>("Stage/Last");
        _next_button = GetNode<TextureButton>("Stage/Next");
        _help_button = GetNode<TextureButton>("Stage/Help");
        _menu_button = GetNode<TextureButton>("Stage/MainMenu");

        _grid.Columns = GRID_COLUMNS;
        _last_button.Pressed += () => _step_page(-1);
        _next_button.Pressed += () => _step_page(1);
        _help_button.Pressed += _show_help;
        _menu_button.Pressed += _back_to_menu;
        _refresh();
    }

    /// <summary>
    /// 重新扫描目录并重建当前页
    ///
    /// 扫到的东西和 `level` 表不一定一致：本页只按「表里有没有」决定能不能点，
    /// 表里没有的照样显示（半透明），玩家能看出「文件放对了，但还没重启」。
    /// </summary>
    private void _refresh()
    {
        _entries = CustomLevelCatalog.scan();
        _records = CustomLevelCatalog.load_records();
        _page = 0;
        _rebuild_page();
        Log.Info($"自制关卡选关页：扫到 {_entries.Count} 个关卡（玩家目录 {CustomLevelCatalog.PLAYER_DIR}）");
    }

    private void _rebuild_page()
    {
        foreach (var child in _grid.GetChildren())
        {
            _grid.RemoveChild(child);
            child.QueueFree();
        }
        _empty.Visible = _entries.Count == 0;
        if (_entries.Count == 0)
        {
            _empty.Text = "还没有自制关卡\n把一个 `extends BattleLevel` 的关卡脚本放进\n"
                + CustomLevelCatalog.get_player_dir_display()
                + "\n（一关一个子目录，目录名 = 关卡 id）";
        }
        var total_pages = _page_count();
        _page = Mathf.Clamp(_page, 0, total_pages - 1);
        var begin = _page * PER_PAGE;
        var end_index = Mathf.Min(begin + PER_PAGE, _entries.Count);
        for (var i = begin; i < end_index; i++)
        {
            _grid.AddChild(_make_card(_entries[i]));
        }
        _hint.Text = $"共 {_entries.Count} 关 · 这里只读 user://custom_level 与各模组 levels/（新放进来的重启后出现）";
        _update_pager(total_pages);
    }

    private int _page_count()
    {
        return Mathf.Max(1, Mathf.CeilToInt((float)_entries.Count / PER_PAGE));
    }

    private void _step_page(int delta)
    {
        _page += delta;
        _rebuild_page();
    }

    private void _update_pager(int total_pages)
    {
        _page_label.Text = $"第 {_page + 1} / {total_pages} 页";
        _last_button.Disabled = _page <= 0;
        _next_button.Disabled = _page >= total_pages - 1;
        _last_button.Modulate = _last_button.Disabled ? new Color(1, 1, 1, 0.45f) : Colors.White;
        _next_button.Modulate = _next_button.Disabled ? new Color(1, 1, 1, 0.45f) : Colors.White;
    }

    //region 卡片

    /// <summary>一张关卡卡片：底卡 + 悬停框按钮 + 关卡名 + 通关奖杯</summary>
    private Control _make_card(GodotDictionary entry)
    {
        var level_id = _level_id_of(entry);
        var registered = BattleLevels.find_definition(ModLoader.Instance.registries, level_id).Count > 0;

        var card = new TextureRect
        {
            CustomMinimumSize = CARD_SIZE,
            Texture = AssetRegistry.get_texture(BLANK_TEXTURE),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        var button = new TextureButton
        {
            Name = "Button",
            Position = new Vector2(-7.0f, -2.0f),
            Size = new Vector2(118.0f, 120.0f),
            TextureNormal = AssetRegistry.get_texture(WINDOW_TEXTURE),
            TextureHover = AssetRegistry.get_texture(WINDOW_HIGHLIGHT_TEXTURE),
            TexturePressed = AssetRegistry.get_texture(WINDOW_HIGHLIGHT_TEXTURE),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
            TooltipText = $"关卡 id：{level_id}\n关卡文件：{(entry.ContainsKey("source") ? entry["source"].AsString() : "")}",
        };
        card.AddChild(button);

        var name_label = new Label
        {
            Name = "Name",
            Text = entry.ContainsKey("name") ? entry["name"].AsString() : "",
            Position = new Vector2(2.0f, 78.0f),
            Size = new Vector2(CARD_SIZE.X - 4.0f, 34.0f),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        name_label.AddThemeFontSizeOverride("font_size", 12);
        name_label.AddThemeColorOverride("font_color", NAME_COLOR);
        card.AddChild(name_label);

        var clears = _records.ContainsKey(level_id) ? _records[level_id].AsInt32() : 0;
        if (clears > 0)
        {
            var trophy = new TextureRect
            {
                Texture = AssetRegistry.get_texture(TROPHY_TEXTURE),
                Position = new Vector2(-9.0f, -6.0f),
                Size = new Vector2(48.0f, 47.0f),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            card.AddChild(trophy);
            if (clears > 1)
            {
                var count = new Label
                {
                    Text = $"×{clears}",
                    Position = new Vector2(-9.0f, 30.0f),
                    Size = new Vector2(48.0f, 16.0f),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                };
                count.AddThemeFontSizeOverride("font_size", 11);
                count.AddThemeColorOverride("font_color", new Color(1.0f, 0.93f, 0.45f, 1.0f));
                count.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 1));
                count.AddThemeConstantOverride("outline_size", 3);
                card.AddChild(count);
            }
        }

        if (registered)
        {
            button.Pressed += () => _on_level_pressed(entry);
        }
        else
        {
            // 文件在、`level` 表里没有：启动后才登记，只能等重启
            card.Modulate = UNREGISTERED_MODULATE;
            button.Disabled = true;
            button.TooltipText += "\n（本次运行没登记，重启游戏后可用）";
            var hint = new Label
            {
                Text = "重启后可用",
                Position = new Vector2(0.0f, 40.0f),
                Size = new Vector2(CARD_SIZE.X, 18.0f),
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            hint.AddThemeFontSizeOverride("font_size", 11);
            hint.AddThemeColorOverride("font_color", new Color(1.0f, 0.35f, 0.25f, 1.0f));
            hint.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 1));
            hint.AddThemeConstantOverride("outline_size", 3);
            card.AddChild(hint);
        }
        return card;
    }

    private static StringName _level_id_of(GodotDictionary entry)
    {
        return new StringName("custom_level:" + (entry.ContainsKey("id") ? entry["id"].AsString() : ""));
    }

    //endregion

    //region 进关

    /// <summary>点卡片：按登记表拼一份进关参数 → 交给 `BattleLauncher`</summary>
    private void _on_level_pressed(GodotDictionary entry)
    {
        var parameters = _build_entry(entry);
        if (parameters.Count == 0)
        {
            return;
        }
        if (!BattleLauncher.enter(parameters))
        {
            return;
        }
        Log.Info($"自制关卡选关页：进入 {parameters["display_name"].AsString()}（{parameters["level_id"].AsString()}）");
    }

    /// <summary>
    /// 拼进关参数（`BattleLauncher` / `battle_screen` 认的形状）
    ///
    /// 比冒险 / 挑战多两个键：`custom_level: true`（不写进度）与 `return_scene`（打完回本页）。
    /// 关卡定义从这里现建一份：`level` 表里存的只是脚本路径，实例上的波数 / 场景才是准的。
    /// </summary>
    private GodotDictionary _build_entry(GodotDictionary entry)
    {
        var level_id = _level_id_of(entry);
        var level = BattleLevels.create(ModLoader.Instance.registries, level_id);
        if (level == null)
        {
            Log.Error($"自制关卡选关页：关卡 {level_id} 建不起来（见上方 BattleLevels 日志）");
            return new GodotDictionary();
        }
        return new GodotDictionary
        {
            // 自制关卡不占冒险序号：level 固定 0，进度相关逻辑全靠 `custom_level`
            { "level", 0 },
            { "level_id", level.level_id },
            { "display_name", level.display_name },
            { "custom_level", true },
            { "round", 1 },
            { "scene_id", level.scene_id },
            { "flow_id", level.flow_id },
            { "wave_count", level.get_wave_count(1) },
            { "first_wave_delay", level.get_first_wave_delay(1) },
            { "is_replay", (_records.ContainsKey(level.level_id.ToString()) ? _records[level.level_id.ToString()].AsInt32() : 0) > 0 },
            // 打完 / 中途退出都回本页（`battle_screen._return_to_menu()`）
            { "return_scene", SceneFilePath },
        };
    }

    private void _back_to_menu()
    {
        GlobalUtils.Instance.change_scene(START_MENU_SCENE);
    }

    //endregion

    //region 帮助

    /// <summary>「帮助」覆盖层：目录 / 写法 / 重启生效 / 进度口径，一页说完</summary>
    private void _show_help()
    {
        if (_help_layer != null && GodotObject.IsInstanceValid(_help_layer))
        {
            _help_layer.Visible = true;
            return;
        }
        var layer = new Control
        {
            Name = "HelpLayer",
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(layer);

        var dim = new ColorRect
        {
            Color = new Color(0.0f, 0.0f, 0.0f, 0.62f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(dim);

        var panel = new PanelContainer
        {
            AnchorLeft = 0.5f,
            AnchorTop = 0.5f,
            AnchorRight = 0.5f,
            AnchorBottom = 0.5f,
            OffsetLeft = -340.0f,
            OffsetTop = -230.0f,
            OffsetRight = 340.0f,
            OffsetBottom = 230.0f,
        };
        panel.AddThemeStyleboxOverride("panel", UiStyle.box(
            new Color(0.0862745f, 0.0941176f, 0.0705882f, 0.97f), 12,
            new Color(0.85098f, 0.780392f, 0.4f, 1.0f), 2, 20.0f));
        layer.AddChild(panel);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        panel.AddChild(column);

        var title = UiStyle.label("帮助 · 自制关卡", UiStyle.FONT_SIZE_SECTION);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        column.AddChild(title);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        column.AddChild(scroll);

        var body = new Label
        {
            Text = _help_text(),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        body.AddThemeFontSizeOverride("font_size", UiStyle.FONT_SIZE_SMALL);
        body.AddThemeColorOverride("font_color", UiStyle.TEXT_MUTED);
        scroll.AddChild(body);

        var close_row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        column.AddChild(close_row);
        var close = _make_text_button("关闭");
        close.Pressed += _hide_help;
        close_row.AddChild(close);
        _help_layer = layer;
    }

    private void _hide_help()
    {
        if (_help_layer != null && GodotObject.IsInstanceValid(_help_layer))
        {
            _help_layer.Visible = false;
        }
    }

    private static string _help_text()
    {
        var lines = new string[]
        {
            "【放在哪】",
            $"· 玩家目录：{CustomLevelCatalog.get_player_dir_display()}",
            "· 一关一个子目录（目录名 = 关卡 id，只能小写 a-z 0-9 _ . -）；也可以直接把 xxx.cs 丢进目录（文件名 = 关卡 id）。",
            "· 模组可以在自己目录下的 levels/ 里带关卡，本模组自带的「浓雾 · 50 波」就是一例。",
            "",
            "【怎么写】",
            "· 关卡脚本 `partial class Xxx : BattleLevel`：参数写构造函数，流程写 `run_flow()`（参考 mods/custom_level/levels/fog_50_waves/Level.cs）。",
            "· 自制关卡 `adventure_level` 保持 0，不要占用冒险序号。",
            "· 资源一律 res:// 绝对路径；日志用 Log.Info()。",
            "",
            "【什么时候生效】",
            "· 关卡在游戏启动时登记进 level 表：新放进来的关卡要重启游戏才出现在本页。",
            "· 只改了脚本内容（目录没动）重启后同样生效。",
            "",
            "【结算口径】",
            "· 自制关卡不写冒险 / 挑战存档、不掉战利品；赢了直接回本页。",
            "· 通关次数记在本模组自己的 user://custom_level_state.json 里。",
        };
        return string.Join("\n", lines);
    }

    /// <summary>小号文字按钮（与页面底部那排同贴图）</summary>
    private static TextureButton _make_text_button(string text)
    {
        var button = new TextureButton
        {
            TextureNormal = AssetRegistry.get_texture(BUTTON_TEXTURE),
            TextureHover = AssetRegistry.get_texture(BUTTON_GLOW_TEXTURE),
            TexturePressed = AssetRegistry.get_texture(BUTTON_GLOW_TEXTURE),
            CustomMinimumSize = new Vector2(111.0f, 26.0f),
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.None,
        };
        var label = new Label
        {
            Text = text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        label.AddThemeFontSizeOverride("font_size", 14);
        button.AddChild(label);
        return button;
    }

    //endregion

    /// <summary>ESC / 菜单键：帮助开着先关帮助，否则回主菜单</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (!@event.IsActionPressed(KeyBindings.ACTION_MENU))
        {
            return;
        }
        GetViewport().SetInputAsHandled();
        if (_help_layer != null && GodotObject.IsInstanceValid(_help_layer) && _help_layer.Visible)
        {
            _hide_help();
            return;
        }
        _back_to_menu();
    }
}
