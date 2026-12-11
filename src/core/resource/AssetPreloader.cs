using Godot;
using Godot.Collections;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 启动阶段的一次性资源预热清单
///
/// 移植自 `src/core/resource/asset_preloader.gd`。分两类：
///   · **点名清单**：标题画面 / 主菜单要播的音效（少而短）、主菜单能直达的二级界面场景；
///   · **整目录扫描**：战斗界面场景、角色动画场景、音效总表、图片总表。
/// 口径：凡是「第一次用到才读盘」会在画面上卡一下的东西，都挪到加载条后面读完。
/// 阶段划分按「谁先被用到」排：菜单 → 战斗界面 → 动画场景 → 音效 → 图片；
/// 标题画面按阶段实测耗时加权算进度（见 `TitleScreen._build_stages()`）。
///
/// ★ **角色动画（`assets/reanim` 下的僵尸 / 植物 / 特效 `.scn`）在清单里**（2026-12-11 改）：
///   以前它们不进加载条，靠 `AssetWarmup` 在点「点击开始」后（植物全量）和进关后（本关出怪 / 选卡）
///   后台流式预热；现在按要求全部挪进加载条，一次读完再放玩家走。
///   实测（二进制 `.scn`、线程在途 8）：实机 115 份共 **6.2 s**（无头复测热盘 8.2 s / 冷盘 17 s，
///   同步读 23.7 s）；单份耗时随体积走（`Zombie_boss` 1.6 s、`Zombie` 1.2 s、`CrazyDave` 0.9 s、植物 10~400 ms）。
///   首次启动的兜底权重见 [constant ANIM_ITEM_MS]。
/// </summary>
public static class AssetPreloader
{
    /// <summary>阶段名：标题画面音效</summary>
    public const string STAGE_TITLE_SFX = "标题音效";
    /// <summary>阶段名：主菜单音效</summary>
    public const string STAGE_START_MENU_SFX = "主菜单音效";
    /// <summary>阶段名：主菜单能直达的二级界面（整份 `.tscn`，连它的贴图 / 字体一起读）</summary>
    public const string STAGE_MENU_SCENES = "二级界面";
    /// <summary>阶段名：战斗界面（`src/battle` 下全部场景：战斗屏 / HUD / 卡槽 / 地图 / 阳光 …）</summary>
    public const string STAGE_BATTLE_SCENES = "战斗界面";
    /// <summary>阶段名：动画场景（`assets/reanim` 下全部角色 / 特效 `.scn`）</summary>
    public const string STAGE_CHARACTER_ANIMS = "动画场景";
    /// <summary>阶段名：音效总表（`pak/sounds` 下全部 `.ogg`）</summary>
    public const string STAGE_SOUND_BANK = "音效总表";
    /// <summary>阶段名：图片总表（`pak/images` + `assets/image(s)` 下全部图片）</summary>
    public const string STAGE_IMAGE_BANK = "图片总表";

    /// <summary>战斗模块根目录（战斗屏 / HUD / 卡槽 / 地图 / 阳光 / 硬币 / 战利品 …）</summary>
    private const string BATTLE_ROOT = "res://src/battle";
    /// <summary>动画场景根目录（僵尸 / 植物 / 戴夫 / 特效 / 花园 / 小推车 …，见 [method character_scene_paths]）</summary>
    private const string REANIM_ROOT = "res://assets/reanim";
    /// <summary>子弹场景（`BulletDef.scene_path` 指向这里，15 份，小但会卡首帧）</summary>
    private const string BULLET_ROOT = "res://src/core/bullet/scenes";
    /// <summary>音效根目录（原版 pak 解包）</summary>
    private const string SOUND_ROOT = "res://pak/sounds";
    /// <summary>图片根目录：pak 原版图 + 自制 UI 图（`assets/image`）与补充图（`assets/images`）</summary>
    private static readonly string[] ImageRoots =
    {
        "res://pak/images",
        "res://assets/image",
        "res://assets/images",
    };

    /// <summary>
    /// 动画场景阶段「每条大约多少毫秒」的**兜底**权重（只在 `user://load_profile.ini` 里还没有这一段的实测值时用）
    ///
    /// 实测热盘 115 份线程读 8.2 s，折合约 71 ms/条；冷盘 / 大场景更慢，取整到 70。
    /// 不兜这一手的话，首次启动按「一条算 1」（其它阶段同样），动画会占真实时间六七成但只有一成条宽，
    /// 条会在最后一段几乎不动；跑过一次之后实测值会盖掉它（`TitleScreen._save_stage_ms()`）。
    /// </summary>
    public const double ANIM_ITEM_MS = 70.0;

    /// <summary>汇总本次启动要预热的**分阶段**路径清单：[{ "name": String, "paths": Array[String], "item_ms": double? }]</summary>
    public static Array<Dictionary> collect_stages()
    {
        var stages = new Array<Dictionary>();
        // 去重：同一条路径只归第一个点到它的阶段（后面的阶段少这一条，进度按实际条数算）
        var seen = new HashSet<string>(StringComparer.Ordinal);
        AddStage(stages, seen, STAGE_TITLE_SFX, TitleSfxPaths());
        AddStage(stages, seen, STAGE_START_MENU_SFX, StartMenuSfxPaths());
        AddStage(stages, seen, STAGE_MENU_SCENES, MenuScenePaths());
        AddStage(stages, seen, STAGE_BATTLE_SCENES, BattleScenePaths());
        AddStage(stages, seen, STAGE_CHARACTER_ANIMS, character_scene_paths(), ANIM_ITEM_MS);
        AddStage(stages, seen, STAGE_SOUND_BANK, ScanDirectory(SOUND_ROOT, ".ogg"));
        AddStage(stages, seen, STAGE_IMAGE_BANK, ImagePaths());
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

    private static void AddStage(Array<Dictionary> stages, HashSet<string> seen, string name, List<string> paths,
        double item_ms = 0.0)
    {
        if (paths.Count == 0)
        {
            return;
        }
        var array = new Godot.Collections.Array<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path) || !seen.Add(path))
            {
                continue;
            }
            array.Add(path);
        }
        if (array.Count == 0)
        {
            return;
        }
        var stage = new Dictionary
        {
            { "name", name },
            { "paths", array },
        };
        if (item_ms > 0.0)
        {
            // 没有实测值时拿它当「每条多少毫秒」的默认权重（见 ANIM_ITEM_MS）
            stage["item_ms"] = item_ms;
        }
        stages.Add(stage);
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

    /// <summary>
    /// 战斗界面：`src/battle` 下全部场景 + 子弹场景
    ///
    /// 这一批是「进关那一下」的大头：`battle_screen.tscn` 本身连着暂停面板 / 弹窗 / 按钮，
    /// 进关后 `_Ready` 才实例化 HUD、卡槽、地图、阳光 —— 场景没读过就要在切屏时现读，
    /// 于是从菜单点进关卡会明显顿一下。地图场景各自带底图（`background*.jpg`），
    /// 一并读进来顺带把底图贴图预热掉（`battle_map._apply_background()` 走的就是这些路径）。
    /// </summary>
    private static List<string> BattleScenePaths()
    {
        var paths = ScanDirectory(BATTLE_ROOT, ".tscn");
        paths.AddRange(ScanDirectory(BULLET_ROOT, ".tscn"));
        return paths;
    }

    /// <summary>图片总表：三个根目录下的全部 png / jpg（`.gif` 不参与导入，跳过）</summary>
    private static List<string> ImagePaths()
    {
        var paths = new List<string>();
        foreach (var root in ImageRoots)
        {
            paths.AddRange(ScanDirectory(root, ".png", ".jpg", ".jpeg", ".webp"));
        }
        return paths;
    }

    /// <summary>
    /// 递归扫一个目录，收扩展名命中的资源路径（排序后返回，保证每次启动的加载顺序一致）
    ///
    /// 只扫 `res://` 下的资源本身：`.import` / `.uid` 这类边车文件跳过。
    /// 目录打不开（导出包里被裁掉 / 路径不存在）只告警不抛——预热是尽力而为，
    /// 漏掉的资源照旧走原来的懒加载，不会因此起不来。
    /// </summary>
    private static List<string> ScanDirectory(string dir, params string[] extensions)
    {
        var result = new List<string>();
        _scan_into(dir, extensions, result);
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static void _scan_into(string dir, string[] extensions, List<string> out_paths)
    {
        var access = DirAccess.Open(dir);
        if (access == null)
        {
            Log.Warn($"AssetPreloader：目录打不开，跳过预热（{dir}，err={(int)DirAccess.GetOpenError()}）");
            return;
        }
        access.ListDirBegin();
        var base_path = dir.TrimEnd('/');
        while (true)
        {
            var name = access.GetNext();
            if (string.IsNullOrEmpty(name))
            {
                break;
            }
            if (name == "." || name == "..")
            {
                continue;
            }
            var path = base_path + "/" + name;
            if (access.CurrentIsDir())
            {
                _scan_into(path, extensions, out_paths);
                continue;
            }
            if (name.EndsWith(".import", StringComparison.Ordinal) || name.EndsWith(".uid", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (var ext in extensions)
            {
                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    out_paths.Add(path);
                    break;
                }
            }
        }
        access.ListDirEnd();
    }

    /// <summary>
    /// 全部角色 / 特效动画场景（`assets/reanim` 整目录，115 份二进制 `.scn`）
    ///
    /// 这批是启动加载最贵的一段（线程读约 8 s 热盘 / 17 s 冷盘），但读完之后
    /// 卡槽卡面、选卡、图鉴、种植、出怪、展示僵尸、花园蜗牛、戴夫手上的道具全都不用再解析场景，
    /// 进关与首波不再有「第一只见面卡几秒」。
    /// 二进制产物是 `.scn`；老文本场景 `.tscn` 还兼容（有人重跑 R2Ga 会重新吐文本版，
    /// 重跑完记得跑 `tools/bake_reanim_binary.ps1`，见 `docs/架构/资源.md` §5.2）。
    /// </summary>
    public static List<string> character_scene_paths()
    {
        var paths = ScanDirectory(REANIM_ROOT, ".scn");
        paths.AddRange(ScanDirectory(REANIM_ROOT, ".tscn"));
        return paths;
    }

    /// <summary>把一条路径灌进 AssetRegistry 缓存（取不到时 AssetRegistry 自己会 Log.Error）</summary>
    public static void warm_up(string path)
    {
        AssetRegistry.get_resource(path);
    }
}
