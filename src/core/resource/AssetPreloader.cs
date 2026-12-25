using Godot;
using Godot.Collections;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 启动阶段的一次性资源预热清单
///
/// 移植自 `src/core/resource/asset_preloader.gd`。分三类：
///   · 标题画面 / 主菜单要播的音效（少而短）；
///   · 主菜单能直达的二级界面场景（整份 `.tscn`，贴图 / 字体跟着走）；
///   · 已由 `.tscn` 的 `ext_resource` 绑定的图片 / 字体不单列，场景加载本身负责。
/// 阶段划分口径：耗时量级相近的一批，标题画面按阶段加权算进度。
/// </summary>
public static class AssetPreloader
{
    /// <summary>阶段名：标题画面音效</summary>
    public const string STAGE_TITLE_SFX = "标题音效";
    /// <summary>阶段名：主菜单音效</summary>
    public const string STAGE_START_MENU_SFX = "主菜单音效";
    /// <summary>阶段名：主菜单能直达的二级界面（整份 `.tscn`，连它的贴图 / 字体一起读）</summary>
    public const string STAGE_MENU_SCENES = "二级界面";

    /// <summary>汇总本次启动要预热的**分阶段**路径清单：[{ "name": String, "paths": Array[String] }]</summary>
    public static Array<Dictionary> collect_stages()
    {
        var stages = new Array<Dictionary>();
        AddStage(stages, STAGE_TITLE_SFX, TitleSfxPaths());
        AddStage(stages, STAGE_START_MENU_SFX, StartMenuSfxPaths());
        AddStage(stages, STAGE_MENU_SCENES, MenuScenePaths());
        return stages;
    }

    /// <summary>汇总本次启动要预热的全部资源路径（已去重，顺序即加载顺序）</summary>
    public static List<string> collect_paths()
    {
        var paths = new List<string>();
        foreach (var stage in collect_stages())
        {
            foreach (var path in stage["paths"].AsGodotArray<string>())
            {
                paths.Add(path);
            }
        }
        return paths;
    }

    private static void AddStage(Array<Dictionary> stages, string name, List<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }
        var array = new Godot.Collections.Array<string>();
        array.AddRange(paths);
        stages.Add(new Dictionary
        {
            { "name", name },
            { "paths", array },
        });
    }

    /// <summary>标题画面的三张音效（图片 / 字体由场景 ext_resource 加载）</summary>
    private static List<string> TitleSfxPaths()
    {
        return new List<string>
        {
            "res://pak/sounds/loadingbar_flower.ogg",
            "res://pak/sounds/loadingbar_zombie.ogg",
            "res://pak/sounds/buttonclick.ogg",
        };
    }

    /// <summary>主菜单要用的音效：悬停 / 普通按钮 / 模式木牌 / 开场滚动 / 点花</summary>
    private static List<string> StartMenuSfxPaths()
    {
        return new List<string>
        {
            "res://pak/sounds/bleep.ogg",
            "res://pak/sounds/tap.ogg",
            "res://pak/sounds/gravebutton.ogg",
            "res://pak/sounds/roll_in.ogg",
            "res://pak/sounds/limbs_pop.ogg",
        };
    }

    /// <summary>
    /// 主菜单能直达的二级界面：整份场景交给线程加载，贴图 / 字体由 `ext_resource` 一起带上
    ///
    /// 这几屏原本是「点进去才第一次读」，第一次切换会明显卡一下；放到启动阶段预热既消掉那一下，
    /// 也让加载条不再是 8 条音效读完就贴满（见 `docs/模块/加载界面.md` §3）。
    /// </summary>
    private static List<string> MenuScenePaths()
    {
        return new List<string>
        {
            "res://src/menus/start_menu/start_menu.tscn",
            "res://src/menus/challenge_screen/challenge_screen.tscn",
            "res://src/menus/almanac_screen/almanac_screen.tscn",
            "res://src/menus/store_screen/store_screen.tscn",
            "res://src/menus/achievements/achievements_screen.tscn",
            "res://src/menus/zen_garden/zen_garden_screen.tscn",
            "res://src/menus/help_screen/help_screen.tscn",
            "res://src/menus/credits_screen/credits_screen.tscn",
        };
    }

    /// <summary>把一条路径灌进 AssetRegistry 缓存（取不到时 AssetRegistry 自己会 Log.Error）</summary>
    public static void warm_up(string path)
    {
        AssetRegistry.get_resource(path);
    }
}
