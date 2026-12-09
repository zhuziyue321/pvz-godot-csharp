using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz.Mods.CustomLevel;

/// <summary>
/// 自制关卡模组：把玩家目录（`user://custom_level`）与**各已装载模组目录下的 `levels/`**
/// 里的 `BattleLevel` 关卡脚本（或一份 `level.json`）登记成可玩的关卡，并在主菜单加一个入口
///
/// 移植自 `../pvz-dream-refactor/mods/custom_level/main.gd`（源：`../Dream/mods_builtin/custom_level`，同构）。
/// 原版没有「玩家自制关卡」这个功能，所以整条链路都在模组里：
///   · 扫描 / 识别 / 登记：`CustomLevelCatalog.cs` + 本文件 `on_all_loaded()`
///   · 选关页：`custom_choose_level.tscn`（分页网格，按钮上直接显示关卡名）
///   · 主菜单入口：本文件在主菜单场景进树时现场挂一个礼物盒按钮（本体场景里没有这一席）
///
/// 本体只被用到两个现成的口子（都不为模组改分支）：
///   · `level` 注册表：关卡登记成 `custom_level:&lt;id&gt;`，`BattleLevels.create()` 照常取；
///   · 进关参数里的 `custom_level` / `return_scene` 两个键：见 `BattleLauncher` 与
///     `battle_screen.finish_level()` / `_return_to_menu()`（自制关卡不写冒险 / 挑战进度、
///     不掉战利品、打完回选关页）。
///
/// 开关：`mod.json` 的 `enabled` 只当默认值，设置面板的开关写 `user://mods.cfg`，重启生效。
/// 关掉它，主菜单入口、选关页与全部 `custom_level:*` 关卡一起消失。
///
/// 关联：CustomLevelCatalog.cs ｜ CustomChooseLevel.cs ｜ levels/fog_50_waves/Level.cs ｜ `docs/模块/自制关卡.md`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>注册表名（与 `BattleLevels.TABLE` 同一个）</summary>
    public static readonly StringName LEVEL_TABLE = "level";
    /// <summary>选关页场景（模组自己的场景，本体不引用）</summary>
    public const string CHOOSE_SCENE = "res://mods/custom_level/custom_choose_level.tscn";
    /// <summary>主菜单场景与挂载点</summary>
    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";
    public const string START_MENU_ANCHOR = "BG_Right";
    public const string ENTRY_BUTTON_NAME = "CustomLevelEntry";
    /// <summary>入口按钮贴图（原版礼物盒；`pak/` 只读，这里只引用不改）</summary>
    public const string PRESENT_PATH = "res://pak/images/Present.png";
    public const string PRESENT_OPEN_PATH = "res://pak/images/PresentOpen.png";
    /// <summary>入口按钮在 `BG_Right` 内的位置（贴图 80x80，水平居中，避开下方商店按钮）</summary>
    public static readonly Rect2 ENTRY_OFFSET = new(-40.0f, 352.0f, 80.0f, 80.0f);

    /// <summary>最近一次挂上去的入口按钮（场景切走随之销毁；卸载时主动收）</summary>
    private TextureButton _entry_button;
    /// <summary>本次装上的自制关卡：`[{id, source, name, level}]`（详情页与统计用）</summary>
    private Godot.Collections.Array<GodotDictionary> _entries = new();
    /// <summary>已登记进 `level` 表的条数</summary>
    private int _registered_count;

    public override void on_load()
    {
        set_settings_builder(Callable.From<SettingsPage>(_build_settings));
        // 主菜单每次都是重新加载的场景：靠「场景切换完成」补入口按钮
        listen(CoreEvents.CORE_SCENE_CHANGED, _on_scene_changed);
        // 自制关卡打完不写冒险 / 挑战进度，通关记录落本模组自己的文件。
        // 听「分出胜负」那一刻（payload 自带 `level_id`），不听 `battle.level_finished`：
        // 后者的回调链里战斗场景会先发「退出关卡」再发「结算完成」，顺序不保证。
        listen(CoreEvents.BATTLE_FINISHED, _on_battle_finished);
        // 模组可能是在主菜单已经开着的时候装上的（比如设置面板里刚开、`reload_mods()`）
        _inject_entry_button();
    }

    public override void on_all_loaded()
    {
        // 全部模组都装完了才扫：这时每个已装载模组的 `levels/` 才算数。
        // 这也是最后一个能登记注册表的窗口（随后 `ModLoader` 统一冻结）。
        _register_levels();
    }

    public override void on_unload()
    {
        _remove_entry_button();
        _entries.Clear();
        _registered_count = 0;
    }

    //region 登记

    /// <summary>扫描两类目录 → 逐关登记进 `level` 表；坏脚本 / 不合规的关卡跳过并留日志</summary>
    private void _register_levels()
    {
        _entries = CustomLevelCatalog.scan();
        _registered_count = 0;
        foreach (var entry in _entries)
        {
            var level = entry.ContainsKey("level") ? entry["level"].AsGodotObject() as BattleLevel : null;
            if (level == null)
            {
                continue;
            }
            var raw_id = entry.ContainsKey("id") ? entry["id"].AsString() : "";
            if (!level.is_valid())
            {
                Log.Error($"自制关卡：「{raw_id}」的数据不完整（display_name={level.display_name} "
                    + $"scene_id={level.scene_id} wave={level.wave_count} flow={level.flow_id}），已跳过");
                continue;
            }
            // 自制关卡不参与冒险 / 挑战进度：`adventure_level` 必须是 0，
            // 否则结算会去写冒险存档（那不是一关自制关卡该占的位置）
            if (level.adventure_level != 0)
            {
                Log.Warn($"自制关卡：「{raw_id}」写了 adventure_level={level.adventure_level}，自制关卡按 0 处理");
            }
            var definition = new GodotDictionary
            {
                { "script", entry.ContainsKey("source") ? entry["source"].AsString() : "" },
                { "adventure_level", 0 },
                { "display_name", entry.ContainsKey("name") ? entry["name"].AsString() : "" },
                { "custom", true },
            };
            // JSON 关卡：`BattleLevels.create()` 看到 json 键就造 `JsonBattleLevel`，不再加载脚本
            if (entry.ContainsKey("json"))
            {
                definition["json"] = entry["json"].AsString();
            }
            if (register(LEVEL_TABLE, raw_id, definition))
            {
                _registered_count += 1;
            }
        }
        Log.Info($"自制关卡：扫到 {_entries.Count} 个关卡，登记 {_registered_count} 个"
            + $"（玩家目录 {CustomLevelCatalog.PLAYER_DIR}；"
            + $"模组关卡目录 {CustomLevelCatalog.get_mod_level_dirs().Count} 个）");
    }

    //endregion

    //region 设置面板详情

    /// <summary>「模组」页右侧详情：目录在哪、现在扫到多少关、入口从哪进</summary>
    private void _build_settings(SettingsPage page)
    {
        page.add_hint($"玩家目录：{CustomLevelCatalog.get_player_dir_display()}");
        page.add_hint($"模组关卡目录：各已装载模组目录下的 {CustomLevelCatalog.MOD_LEVEL_DIR}/"
            + $"（现在 {CustomLevelCatalog.get_mod_level_dirs().Count} 个）");
        page.add_hint($"本次登记了 {_registered_count} 关（扫到 {_entries.Count} 个）。"
            + "新放进来的关卡要重启游戏才会进 `level` 表。");
        page.add_hint("主菜单右下角（礼物盒）→「自制关卡」选关；打完回选关页，通关次数记在本模组自己的文件里。");
    }

    //endregion

    //region 主菜单入口

    /// <summary>场景切换完成：进的是主菜单就补入口按钮</summary>
    private void _on_scene_changed(GodotDictionary payload)
    {
        if ((payload.ContainsKey("path") ? payload["path"].AsString() : "") != START_MENU_SCENE)
        {
            return;
        }
        _inject_entry_button();
    }

    /// <summary>现场挂按钮：主菜单场景里没有它的一席之地，全靠这里加</summary>
    private void _inject_entry_button()
    {
        var scene = _current_scene();
        if (scene == null || scene.SceneFilePath != START_MENU_SCENE)
        {
            return;
        }
        var parent = scene.GetNodeOrNull<Control>(START_MENU_ANCHOR);
        if (parent == null)
        {
            Log.Error($"自制关卡：主菜单缺少挂载点 {START_MENU_ANCHOR}，入口按钮不装");
            return;
        }
        if (parent.GetNodeOrNull(ENTRY_BUTTON_NAME) != null)
        {
            return;
        }
        var button = _make_entry_button();
        parent.AddChild(button);
        _entry_button = button;
    }

    private TextureButton _make_entry_button()
    {
        var button = new TextureButton
        {
            Name = ENTRY_BUTTON_NAME,
            TextureNormal = AssetRegistry.get_texture(PRESENT_PATH),
            TextureHover = AssetRegistry.get_texture(PRESENT_OPEN_PATH),
            TexturePressed = AssetRegistry.get_texture(PRESENT_OPEN_PATH),
            StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            TooltipText = "自制关卡（user://custom_level 与模组 levels/）",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            OffsetLeft = ENTRY_OFFSET.Position.X,
            OffsetTop = ENTRY_OFFSET.Position.Y,
            OffsetRight = ENTRY_OFFSET.End.X,
            OffsetBottom = ENTRY_OFFSET.End.Y,
        };
        button.Pressed += _on_entry_pressed;

        var label = UiStyle.label("自制关卡", UiStyle.FONT_SIZE_SMALL);
        label.Name = "Label";
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.8f));
        label.AddThemeConstantOverride("outline_size", 4);
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        label.Position = new Vector2(0.0f, 74.0f);
        label.Size = new Vector2(ENTRY_OFFSET.Size.X, 20.0f);
        button.AddChild(label);
        return button;
    }

    private void _remove_entry_button()
    {
        if (_entry_button != null && GodotObject.IsInstanceValid(_entry_button))
        {
            _entry_button.QueueFree();
        }
        _entry_button = null;
    }

    private void _on_entry_pressed()
    {
        GlobalUtils.Instance.change_scene(CHOOSE_SCENE);
    }

    /// <summary>当前主场景（模组是 `RefCounted`，没有 `GetTree()`，走主循环取）</summary>
    private static Node _current_scene()
    {
        if (Engine.GetMainLoop() is not SceneTree loop)
        {
            return null;
        }
        var scene = loop.CurrentScene;
        if (scene == null || !GodotObject.IsInstanceValid(scene))
        {
            return null;
        }
        return scene;
    }

    //endregion

    //region 通关记录

    /// <summary>
    /// 分出胜负那一刻：赢了且是本模组的关卡 → 通关次数 +1（输了 / 重开 / 中途退出都不记）
    ///
    /// payload 就带 `level_id`（`battle.finished` 的形状），所以不用自己记「当前在打哪一关」。
    /// </summary>
    private void _on_battle_finished(GodotDictionary payload)
    {
        if (!(payload.ContainsKey("won") && payload["won"].AsBool()))
        {
            return;
        }
        var level_id = payload.ContainsKey("level_id") ? payload["level_id"].AsString() : "";
        var own_prefix = namespace_name.ToString() + ModId.SEPARATOR;
        if (!level_id.StartsWith(own_prefix, StringComparison.Ordinal))
        {
            return;
        }
        var count = CustomLevelCatalog.add_clear(level_id);
        Log.Info($"自制关卡：「{level_id}」通关（第 {count} 次）");
    }

    //endregion
}
