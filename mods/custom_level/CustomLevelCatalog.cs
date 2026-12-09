using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz.Mods.CustomLevel;

/// <summary>
/// 自制关卡的「目录扫描 + 关卡识别 + 通关记录」—— 只做数据，不碰界面
///
/// 移植自 `../pvz-dream-refactor/mods/custom_level/custom_level_catalog.gd`
/// （源：`../Dream/mods_builtin/custom_level/custom_choose_level.gd` 的扫描口径）。
/// 本工程的关卡有两种形态：
///
///   1）关卡包（推荐）：`custom_level/&lt;关卡名&gt;/` —— 一个子目录 = 一个关卡，目录名就是关卡 id；
///      目录里的关卡脚本（`level.cs`）或 `level.json` 当关卡，其余文件全是它的依赖；
///   2）散装文件：`custom_level/xxx.cs` 或 `custom_level/xxx.json` —— 文件名 basename 就是关卡 id。
///
/// 脚本形态：`extends BattleLevel`，参数写在构造函数、流程写 `run_flow()`；
/// JSON 形态：`{flow, scene, waves, ...}`，流程选 `pvz:normal` / `pvz:pot` / `pvz:izombie`
/// 之一，见 `JsonBattleLevel` 与 `docs/模块/JSON关卡.md`。同一目录里脚本优先于 JSON。
///
/// 扫两类目录：
///   · 玩家目录 `user://custom_level`（编辑器里跑与导出后跑同址，玩家往这里丢关卡）；
///   · **每个已装载模组**自己目录下的 `levels/`（本模组自带的示例关卡也在这里）。
/// 同 id 时玩家目录优先（先扫先得），模组目录之间按 `ModLoader.get_load_order()` 的顺序。
///
/// 关卡 id 会进 `level` 注册表（`custom_level:&lt;id&gt;`），所以必须满足 `ModId` 的路径规则
/// （小写、只允许 `a-z0-9_./-`）：目录名里的中文 / 大写 / 空格统一净化成 `_`。
///
/// ★ 与源版的差异：源版关卡脚本是 `.gd`，本仓库是 C#，所以脚本后缀优先收 `.cs`；
///   旧的 `.gd` 也照样认（Godot mono 运行时仍能加载 GDScript，玩家从 Dream 那边搬来的关卡不至于直接失效）。
///
/// 本文件不挂 `class_name` 的替代物：它由 `Main.cs` / `CustomChooseLevel.cs` 直接按类名引用。
/// </summary>
public static class CustomLevelCatalog
{
    /// <summary>玩家自制关卡目录（`user://` 下；第一次扫不到会顺手建一个）</summary>
    public const string PLAYER_DIR = "user://custom_level";
    /// <summary>模组自带关卡目录名（`&lt;模组目录&gt;/levels/`）</summary>
    public const string MOD_LEVEL_DIR = "levels";
    /// <summary>关卡脚本后缀（关卡只有这一种形态；`.cs` 是本仓库口径，`.gd` 兼容旧关卡包）</summary>
    public static readonly string[] SCRIPT_EXT = { "cs", "gd" };
    /// <summary>数据化关卡后缀：`level.json`（不需要编译，改完重启即可）</summary>
    public static readonly string[] JSON_EXT = { "json" };
    /// <summary>依赖文件后缀：只加载、不进选关列表</summary>
    public static readonly string[] DEP_EXT = { "cs", "gd", "tres", "res", "scn" };
    /// <summary>关卡包里的入口脚本名约定：优先取它，其次取目录里唯一的关卡脚本</summary>
    public static readonly string[] ENTRY_SCRIPT_NAMES = { "level", "main" };
    /// <summary>关卡包里的入口 JSON 名约定：优先取它，其次取目录里唯一的 JSON</summary>
    public static readonly string[] ENTRY_JSON_NAMES = { "level", "main" };
    /// <summary>关卡 id 允许的字符（`ModId` 的路径规则）</summary>
    public const string ID_CHARS = "abcdefghijklmnopqrstuvwxyz0123456789_.-/";
    /// <summary>通关记录（本模组私有；不进个人档，删掉即回到「全部未通关」）</summary>
    public const string RECORD_PATH = "user://custom_level_state.json";

    //region 目录

    /// <summary>玩家目录的**磁盘路径**（帮助文案里给人看；扫描仍用 `user://` 路径）</summary>
    public static string get_player_dir_display()
    {
        return ProjectSettings.GlobalizePath("user://").TrimSuffix("/") + "/custom_level";
    }

    /// <summary>
    /// 所有已装载模组的自带关卡目录（`&lt;模组目录&gt;/levels/`；目录不存在的跳过）
    ///
    /// 只扫**已装载**的模组：`Main.cs` 在 `on_all_loaded()` 里调用时全部模组都装完了，
    /// 选关页在 `_Ready()` 里调用时也一样（注册表已冻结，没装载的模组本来也进不来）。
    /// </summary>
    public static Godot.Collections.Array<string> get_mod_level_dirs()
    {
        var dirs = new Godot.Collections.Array<string>();
        var seen = new HashSet<string>();
        foreach (var mod_id in ModLoader.Instance.get_load_order())
        {
            var mod = ModLoader.Instance.get_mod(mod_id.ToString());
            if (mod == null || string.IsNullOrEmpty(mod.mod_dir))
            {
                continue;
            }
            var dir = mod.mod_dir + "/" + MOD_LEVEL_DIR;
            if (seen.Contains(dir) || !_dir_exists(dir))
            {
                continue;
            }
            seen.Add(dir);
            dirs.Add(dir);
        }
        return dirs;
    }

    private static bool _dir_exists(string path)
    {
        return DirAccess.Open(path) != null;
    }

    //endregion

    //region 扫描

    /// <summary>
    /// 扫全部关卡目录，返回 `[{id, source, name, level}]`（同 id 先出现的赢）
    ///
    /// `id` 是净化后的关卡 id（注册表里拼成 `custom_level:&lt;id&gt;`）；
    /// `source` 是关卡脚本路径；`name` 是脚本自己写的 `display_name`（空则退回 id）；
    /// `level` 是这个脚本 `new()` 出来的 `BattleLevel` 实例（只给列表显示用，别拿去进关）。
    /// </summary>
    public static Godot.Collections.Array<GodotDictionary> scan()
    {
        var levels = new Godot.Collections.Array<GodotDictionary>();
        var seen_ids = new HashSet<string>();
        foreach (var entry in _scan_root(PLAYER_DIR, true))
        {
            _add_level(levels, seen_ids, entry);
        }
        foreach (var dir in get_mod_level_dirs())
        {
            foreach (var entry in _scan_root(dir))
            {
                _add_level(levels, seen_ids, entry);
            }
        }
        return levels;
    }

    /// <summary>同 id 先出现的赢（玩家目录 → 各模组目录的顺序就是优先级）</summary>
    private static void _add_level(Godot.Collections.Array<GodotDictionary> levels, HashSet<string> seen_ids,
        GodotDictionary entry)
    {
        var level_id = entry.ContainsKey("id") ? entry["id"].AsString() : "";
        if (level_id.Length == 0 || seen_ids.Contains(level_id))
        {
            return;
        }
        seen_ids.Add(level_id);
        levels.Add(entry);
    }

    /// <summary>
    /// 扫一个关卡目录：先散装文件、后关卡包（各自按名字排序，顺序确定）
    ///
    /// [param auto_create] 目录不存在时是否顺手建一个（只对玩家目录开，让玩家知道往哪放）
    /// </summary>
    private static List<GodotDictionary> _scan_root(string root, bool auto_create = false)
    {
        var levels = new List<GodotDictionary>();
        var dir = DirAccess.Open(root);
        if (dir == null && auto_create)
        {
            if (DirAccess.MakeDirRecursiveAbsolute(root) == Error.Ok)
            {
                dir = DirAccess.Open(root);
            }
        }
        if (dir == null)
        {
            return levels;
        }

        var loose_files = new List<string>();
        var package_dirs = new List<string>();
        foreach (var entry_name in dir.GetDirectories())
        {
            if (!entry_name.StartsWith(".", StringComparison.Ordinal))
            {
                package_dirs.Add(entry_name);
            }
        }
        foreach (var entry_name in dir.GetFiles())
        {
            if (!entry_name.StartsWith(".", StringComparison.Ordinal))
            {
                loose_files.Add(entry_name);
            }
        }
        loose_files.Sort(string.CompareOrdinal);
        package_dirs.Sort(string.CompareOrdinal);

        // 散装文件：是关卡就收，其余当依赖先加载
        var loose_deps = new List<string>();
        foreach (var file_name in loose_files)
        {
            var file_path = root + "/" + file_name;
            if (_has_ext(file_name, SCRIPT_EXT))
            {
                var one = load_level_file(file_path, _base_name(file_name));
                if (one.Count > 0)
                {
                    levels.Add(one);
                    continue;
                }
            }
            if (_has_ext(file_name, JSON_EXT))
            {
                var one = load_level_json(file_path, _base_name(file_name));
                if (one.Count > 0)
                {
                    levels.Add(one);
                    continue;
                }
            }
            loose_deps.Add(file_path);
        }
        load_dependencies(loose_deps);

        // 关卡包：一个子目录 = 一个关卡
        foreach (var dir_name in package_dirs)
        {
            var one = load_level_package(root + "/" + dir_name, dir_name);
            if (one.Count > 0)
            {
                levels.Add(one);
            }
        }
        return levels;
    }

    /// <summary>一个关卡包目录 = 一个关卡：目录里挑出关卡脚本（优先）或 level.json，其余文件当依赖</summary>
    public static GodotDictionary load_level_package(string dir_path, string dir_name)
    {
        var files = list_files(dir_path);
        var level_path = pick_level_script(files);
        if (level_path.Length == 0)
        {
            var json_path = pick_level_json(files);
            if (json_path.Length == 0)
            {
                return new GodotDictionary();
            }
            load_dependencies(files, json_path);
            return load_level_json(json_path, dir_name);
        }
        load_dependencies(files, level_path);
        return load_level_file(level_path, dir_name);
    }

    /// <summary>从一堆文件里挑出关卡脚本：先按约定名（level / main），再取第一个关卡脚本</summary>
    public static string pick_level_script(Godot.Collections.Array<string> files)
    {
        var candidates = new List<string>();
        foreach (var file in files)
        {
            if (!_has_ext(file, SCRIPT_EXT))
            {
                continue;
            }
            if (is_level_script(file))
            {
                candidates.Add(file);
            }
        }
        if (candidates.Count == 0)
        {
            return "";
        }
        foreach (var file in candidates)
        {
            if (Array.IndexOf(ENTRY_SCRIPT_NAMES, _base_name(file).ToLowerInvariant()) >= 0)
            {
                return file;
            }
        }
        return candidates[0];
    }

    /// <summary>从一堆文件里挑出关卡 JSON：先按约定名（level / main），再取第一个 JSON</summary>
    public static string pick_level_json(Godot.Collections.Array<string> files)
    {
        var candidates = new List<string>();
        foreach (var file in files)
        {
            if (_has_ext(file, JSON_EXT))
            {
                candidates.Add(file);
            }
        }
        if (candidates.Count == 0)
        {
            return "";
        }
        foreach (var file in candidates)
        {
            if (Array.IndexOf(ENTRY_JSON_NAMES, _base_name(file).ToLowerInvariant()) >= 0)
            {
                return file;
            }
        }
        return candidates[0];
    }

    /// <summary>加载单个 JSON 关卡；读不出来 / 不是关卡返回空字典</summary>
    public static GodotDictionary load_level_json(string full_path, string level_id)
    {
        if (!ResourceLoader.Exists(full_path) && !FileAccess.FileExists(full_path))
        {
            return new GodotDictionary();
        }
        var level = JsonBattleLevel.load(full_path);
        if (level == null || !level.is_valid())
        {
            return new GodotDictionary();
        }
        var name_text = level.display_name.StripEdges();
        if (name_text.Length == 0 || name_text == _base_name(full_path))
        {
            // JSON 里没写名字时用关卡 id（目录名），不要显示成 "level"
            name_text = level_id;
            level.display_name = name_text;
        }
        return new GodotDictionary
        {
            { "id", sanitize_id(level_id) },
            { "source", full_path },
            { "json", full_path },
            { "name", name_text },
            { "level", level },
        };
    }

    /// <summary>加载单个关卡文件；不是关卡 / 加载失败返回空字典</summary>
    public static GodotDictionary load_level_file(string full_path, string level_id)
    {
        var level = _instantiate_level(full_path);
        if (level == null)
        {
            return new GodotDictionary();
        }
        var name_text = level.display_name.StripEdges();
        if (name_text.Length == 0)
        {
            name_text = level_id;
        }
        return new GodotDictionary
        {
            { "id", sanitize_id(level_id) },
            { "source", full_path },
            { "name", name_text },
            { "level", level },
        };
    }

    /// <summary>这个脚本是不是一个关卡（继承链上是 `BattleLevel`）</summary>
    public static bool is_level_script(string full_path)
    {
        return _instantiate_level(full_path) != null;
    }

    /// <summary>加载脚本并造一份实例；不是 `BattleLevel` 子类返回 null</summary>
    private static BattleLevel _instantiate_level(string full_path)
    {
        if (!ResourceLoader.Exists(full_path))
        {
            return null;
        }
        var loaded = ResourceLoader.Load(full_path);
        GodotObject instance = loaded;
        if (loaded is Script script)
        {
            // `BattleLevel` 是 RefCounted（不是 Resource），所以这里按 GodotObject 转，别声明成 Resource
            instance = script.Call("new").AsGodotObject();
        }
        return instance as BattleLevel;
    }

    /// <summary>依赖文件先于关卡脚本进缓存（相对 preload 由脚本自己解析，这里只保证资源已就绪）</summary>
    public static void load_dependencies(IEnumerable<string> files, string except_path = "")
    {
        foreach (var file in files)
        {
            if (file == except_path)
            {
                continue;
            }
            if (!_has_ext(file, DEP_EXT))
            {
                continue;
            }
            if (ResourceLoader.Exists(file))
            {
                ResourceLoader.Load(file);
            }
        }
    }

    /// <summary>目录里的直接子文件（不含子目录、不含点开头的隐藏文件）</summary>
    public static Godot.Collections.Array<string> list_files(string dir_path)
    {
        var files = new Godot.Collections.Array<string>();
        var dir = DirAccess.Open(dir_path);
        if (dir == null)
        {
            return files;
        }
        foreach (var entry_name in dir.GetFiles())
        {
            if (!entry_name.StartsWith(".", StringComparison.Ordinal))
            {
                files.Add(dir_path + "/" + entry_name);
            }
        }
        // 排序交给 List：Godot 的 Array 没有 Sort
        var sorted = new List<string>(files);
        sorted.Sort(string.CompareOrdinal);
        files.Clear();
        foreach (var file in sorted)
        {
            files.Add(file);
        }
        return files;
    }

    /// <summary>目录名 / 文件名 → 合法关卡 id（小写；非法字符换 `_`；超长截断）</summary>
    public static string sanitize_id(string raw)
    {
        var out_text = "";
        foreach (var ch in raw)
        {
            var lower = char.ToLowerInvariant(ch);
            out_text += ID_CHARS.IndexOf(lower) >= 0 ? lower.ToString() : "_";
        }
        if (out_text.Length == 0)
        {
            out_text = "level";
        }
        return out_text.Substring(0, Math.Min(out_text.Length, ModId.MAX_PATH_LENGTH));
    }

    /// <summary>扩展名是否在白名单里（小写比较）</summary>
    private static bool _has_ext(string path, string[] allowed)
    {
        var ext = _extension(path).ToLowerInvariant();
        return Array.IndexOf(allowed, ext) >= 0;
    }

    /// <summary>GDScript 的 `path.get_extension()`</summary>
    private static string _extension(string path)
    {
        var slash = path.LastIndexOf('/');
        var name = slash >= 0 ? path.Substring(slash + 1) : path;
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name.Substring(dot + 1) : "";
    }

    /// <summary>GDScript 的 `path.get_basename()`（去掉最后一个后缀）</summary>
    private static string _base_name(string path)
    {
        var slash = path.LastIndexOf('/');
        var name = slash >= 0 ? path.Substring(slash + 1) : path;
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name.Substring(0, dot) : name;
    }

    //endregion

    //region 通关记录

    /// <summary>全部通关次数：`{关卡 id: 次数}`（文件缺失 / 坏掉都当没有记录）</summary>
    public static GodotDictionary load_records()
    {
        var records = new GodotDictionary();
        if (!FileAccess.FileExists(RECORD_PATH))
        {
            return records;
        }
        var file = FileAccess.Open(RECORD_PATH, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            return records;
        }
        var parsed = Json.ParseString(file.GetAsText());
        file.Close();
        if (parsed.VariantType != Variant.Type.Dictionary)
        {
            Log.Warn($"[custom_level] 通关记录不是合法 JSON，按空记录处理：{RECORD_PATH}");
            return records;
        }
        var root = parsed.AsGodotDictionary();
        if (!root.ContainsKey("cleared"))
        {
            return records;
        }
        var cleared = root["cleared"];
        if (cleared.VariantType != Variant.Type.Dictionary)
        {
            return records;
        }
        foreach (var key in cleared.AsGodotDictionary().Keys)
        {
            records[key.AsString()] = cleared.AsGodotDictionary()[key].AsInt32();
        }
        return records;
    }

    /// <summary>某一关通关过几次（0 = 没通关）</summary>
    public static int get_clears(Variant level_id)
    {
        var records = load_records();
        return records.ContainsKey(level_id.AsString()) ? records[level_id.AsString()].AsInt32() : 0;
    }

    /// <summary>记一次通关，返回记完后的次数</summary>
    public static int add_clear(Variant level_id)
    {
        var key = level_id.AsString();
        if (key.Length == 0)
        {
            return 0;
        }
        var records = load_records();
        var count = (records.ContainsKey(key) ? records[key].AsInt32() : 0) + 1;
        records[key] = count;
        var file = FileAccess.Open(RECORD_PATH, FileAccess.ModeFlags.Write);
        if (file == null)
        {
            Log.Warn($"[custom_level] 通关记录写入失败：{RECORD_PATH}");
            return count;
        }
        file.StoreString(Json.Stringify(new GodotDictionary { { "cleared", records } }, "\t"));
        file.Close();
        return count;
    }

    //endregion
}
