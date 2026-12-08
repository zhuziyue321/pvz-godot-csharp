using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;
using System.Linq;

namespace Pvz;

/// <summary>
/// 模组加载器（autoload: ModLoader）
///
/// 类 Minecraft Forge 的模组入口，目前落地了五块：**模组发现 + 依赖解析 + 安装队列 + 事件总线 + 注册表**。
///
/// 业务代码只认这里：取事件总线用 `ModLoader.Instance.events`，取内容用 `ModLoader.Instance.registries`，
/// 查模组用 `get_mod()` / `is_loaded()`；**不允许**业务代码自己扫 `res://mods/` 或实例化模组脚本。
///
/// 注册表时序：`prepare_install()` → 各模组 `on_load()` / `on_all_loaded()` 登记 →
/// 全部装完 `registries.freeze_all()` → 发 `core.mods_loaded`（此后登记一律被拒）。
///
/// 模组结构（一个目录一个模组）：
///   res://mods/&lt;目录&gt;/mod.json   ## id / name / version / entry / enabled / dependencies
///   res://mods/&lt;目录&gt;/main.cs    ## extends ModBase（文件名可用 entry 改）
///
/// 依赖：`dependencies` 的写法见 `ModDependency`，解析与排序见 `ModDependencySolver`。
/// 必需依赖缺席 / 版本不符 / 成环 → 该模组跳过（依赖它的连带跳过），名单原因走 `get_skipped_mods()`；
/// 可选依赖只约束顺序，缺席不连坐。
///
/// 安装顺序：依赖优先，同层按目录名升序（确定性优先）。
/// 加载条：`prepare_install()` 扫一次并排好序，标题画面每帧 `install_step()` 装一个。
///
/// 启用状态：`mod.json` 的 `enabled` 是默认值；设置面板的开关写 `user://mods.cfg`，
/// 重启后 `prepare_install()` 时生效（`set_enabled()` / `get_pending_changes()`）。
/// 想不重启就换一套模组走 `reload_mods()`（实验性：会清注册表与事件监听）。
/// </summary>
public partial class ModLoader : Node
{
    /// <summary>模组根目录</summary>
    public const string MODS_ROOT = "res://mods";
    /// <summary>模组清单文件名</summary>
    public const string MANIFEST_FILE = "mod.json";
    /// <summary>
    /// 清单未写 entry 时的入口脚本
    ///
    /// 差异：源版是 `main.gd`；本仓库的模组脚本是 C#，同名入口为 `Main.cs`
    /// （`res://` 区分大小写，写 `main.cs` 会「资源不存在」）。
    /// </summary>
    public const string DEFAULT_ENTRY = "Main.cs";
    /// <summary>启用状态覆盖表（设置面板写这里；与 KeyBindings 的 `user://settings.cfg` 分开存，避免互相覆盖段）</summary>
    public const string OVERRIDE_PATH = "user://mods.cfg";
    /// <summary>覆盖表的段名：一条 `id = true/false`</summary>
    public const string OVERRIDE_SECTION = "enabled";
    /// <summary>
    /// 本体内容登记脚本（走 AssetRegistry 按路径取，避免与 autoload 互引成环）
    ///
    /// 差异：源版路径是 `core_battle_content.gd`，本仓库为 `CoreBattleContent.cs`
    /// （`res://` 文件名区分大小写，写小写会「资源不存在」，整张核心内容表都不会登记）。
    /// </summary>
    public const string CORE_CONTENT_SCRIPT = "res://src/core/battle/CoreBattleContent.cs";

    /// <summary>autoload 单例（未挂上时为 null）</summary>
    public static ModLoader Instance { get; private set; }

    /// <summary>已安装模组：id → bool（运行期关掉 / 清单里禁用 / 依赖不满足 / 安装失败的留 false，不能按 size 算个数）</summary>
    public GodotDictionary installed_mods = new();
    /// <summary>事件总线（面向模组；核心事件也走这里发）</summary>
    public ModEventBus events = new();
    /// <summary>注册表集合（卡片 / 植物 / 僵尸 / 关卡等内容表；标识符带命名空间，见 `ModId`）</summary>
    public ModRegistries registries = new();

    /// <summary>待装队列：Dictionary{dir: String, manifest: Dictionary}（已按依赖排好序）</summary>
    private readonly List<GodotDictionary> _queue = new();
    /// <summary>已装模组实例：id → ModBase</summary>
    private readonly Dictionary<string, ModBase> _mods = new();
    /// <summary>本次解析出的安装顺序（模组 id；被跳过的不在内）</summary>
    private readonly List<string> _load_order = new();
    /// <summary>被跳过的模组：id → 原因（禁用 / 缺依赖 / 版本不符 / 循环依赖 / 安装失败）</summary>
    private readonly Dictionary<string, string> _skipped_mods = new();
    /// <summary>依赖关系：被依赖者 id → 直接依赖它的模组 id（安装期级联跳过用）</summary>
    private GodotDictionary _dependents = new();
    /// <summary>候选模组清单：id → mod.json（`get_dependencies()` 等查询用）</summary>
    private readonly Dictionary<string, GodotDictionary> _manifests = new();
    /// <summary>用户覆盖的启用状态：id → bool（`user://mods.cfg`；`prepare_install()` 时优先于清单里的 enabled）</summary>
    private readonly Dictionary<string, bool> _overrides = new();
    /// <summary>本次因「被禁用」而没装的模组：id → true（判断「重启后会不会有变化」用，跳过原因里区分）</summary>
    private readonly HashSet<string> _disabled_mods = new();
    /// <summary>本轮是否已经发过 `core.mods_loaded`（空载时也要发一次）</summary>
    private bool _all_loaded_fired;
    /// <summary>本体内容（战斗场景 / 战斗流程 …）是否已经登记：注册表被 `unload_all()` 清空后要重新登记</summary>
    private bool _core_content_registered;

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    /// <summary>
    /// 等价于源版的 `_init()`：总线与注册表在字段初始化时就建好，这里把总线交给 `CoreEvents`、
    /// 读启用覆盖、登记本体内容。
    ///
    /// 时序要求与源版一致：先 `bind_bus()` 再登记本体内容 —— 本体那批 `registry.registered`
    /// 必须在模组 `on_load()` 之前就发完。
    /// </summary>
    public override void _Ready()
    {
        events ??= new ModEventBus();
        CoreEvents.bind_bus(events);
        registries ??= new ModRegistries();
        _read_overrides();
        _register_core_content();
    }

    /// <summary>
    /// 每帧把 `CoreEvents.emit_deferred()` / `events.emit_deferred()` 攒下的事件发出去
    /// （源版是 `_process`，C# 侧落在 `_Process`）
    /// </summary>
    public override void _Process(double delta)
    {
        events?.flush_deferred();
    }

    /// <summary>
    /// 扫描 `res://mods/`、解析依赖、排好待装队列，返回本次待装个数
    ///
    /// 每次调用都会重置队列与 `installed_mods`；当前只在启动时调一次。
    /// **不清注册表**：热重载请先 `unload_all()`（那里会清表），否则表还是冻结的，登记会被拒。
    /// </summary>
    public int prepare_install()
    {
        _queue.Clear();
        _mods.Clear();
        installed_mods.Clear();
        _load_order.Clear();
        _skipped_mods.Clear();
        _dependents = new GodotDictionary();
        _manifests.Clear();
        _disabled_mods.Clear();
        _all_loaded_fired = false;
        // 本体内容必须先于模组登记：模组 on_load() 里会引用 `pvz:front_day` / `pvz:adventure`
        _register_core_content();

        // 候选：清单里启用的模组；目录名升序进来，同层排序的确定性靠它
        var candidates = new List<ModDependencySolver.Candidate>();
        var entries = new Dictionary<string, GodotDictionary>();
        foreach (var entry in _scan_mod_dirs())
        {
            var manifest = entry["manifest"].AsGodotDictionary();
            var mod_id = manifest.ContainsKey("id") ? manifest["id"].AsString() : "";
            if (_manifests.ContainsKey(mod_id))
            {
                Log.Error($"ModLoader：模组 id 重复「{mod_id}」，跳过 {entry["dir"].AsString()}");
                continue;
            }
            _manifests[mod_id] = manifest;
            if (!_effective_enabled(mod_id, manifest))
            {
                _disabled_mods.Add(mod_id);
                _mark_skipped(mod_id, "已被禁用（mod.json 的 enabled 或设置面板的开关）", false);
                continue;
            }
            candidates.Add(new ModDependencySolver.Candidate
            {
                id = mod_id,
                dir = entry["dir"].AsString(),
                version = manifest.ContainsKey("version") ? manifest["version"].AsString() : "",
                deps = ModDependency.parse_list(manifest),
            });
            entries[mod_id] = entry;
        }

        var resolved = ModDependencySolver.resolve(candidates);
        foreach (var cid in resolved["order"].AsGodotArray())
        {
            _load_order.Add(cid.AsString());
        }
        _dependents = resolved["dependents"].AsGodotDictionary();
        var skipped_table = resolved["skipped"].AsGodotDictionary();
        foreach (var key in skipped_table.Keys)
        {
            _mark_skipped(key.AsString(), skipped_table[key].AsString());
        }
        foreach (var mod_id in _load_order)
        {
            _queue.Add(entries[mod_id]);
        }
        Log.Info($"ModLoader：扫描 {MODS_ROOT}，候选 {candidates.Count} 个，待装 {_queue.Count} 个，跳过 {_skipped_mods.Count} 个");
        return _queue.Count;
    }

    /// <summary>装一个模组（加载条一帧调一次）；返回是否已全部装完</summary>
    public bool install_step()
    {
        if (_queue.Count > 0)
        {
            var entry = _queue[0];
            _queue.RemoveAt(0);
            _install_one(entry);
        }
        if (_queue.Count == 0 && !_all_loaded_fired)
        {
            _fire_all_loaded();
        }
        return _queue.Count == 0;
    }

    /// <summary>一次性装完全部（无头 / 探针跳过加载条动画时用；正常启动走 prepare_install + install_step）</summary>
    public void install_all()
    {
        while (_queue.Count > 0)
        {
            var entry = _queue[0];
            _queue.RemoveAt(0);
            _install_one(entry);
        }
        if (!_all_loaded_fired)
        {
            _fire_all_loaded();
        }
    }

    /// <summary>取已安装的模组实例（没装 / 被跳过 / 装失败返回 null）</summary>
    public ModBase get_mod(string mod_id)
    {
        return _mods.TryGetValue(mod_id, out var mod) ? mod : null;
    }

    /// <summary>
    /// 是否装上了：清单启用、依赖满足、入口脚本有效、`on_load()` 已跑完
    ///
    /// 和 `get_mod() != null` 等价，语义更直白：模组互相判断「我需要的那家在不在」用这个。
    /// </summary>
    public bool is_loaded(string mod_id)
    {
        return _mods.ContainsKey(mod_id);
    }

    /// <summary>本次解析出的安装顺序（模组 id；被跳过的不在内）</summary>
    public Godot.Collections.Array<string> get_load_order()
    {
        var out_order = new Godot.Collections.Array<string>();
        foreach (var mod_id in _load_order)
        {
            out_order.Add(mod_id);
        }
        return out_order;
    }

    /// <summary>被跳过的模组：id → 原因（禁用 / 缺依赖 / 版本不符 / 循环依赖 / 安装失败）</summary>
    public GodotDictionary get_skipped_mods()
    {
        var out_table = new GodotDictionary();
        foreach (var pair in _skipped_mods)
        {
            out_table[pair.Key] = pair.Value;
        }
        return out_table;
    }

    /// <summary>某个模组被跳过的原因；装上了或根本不认识这个 id 返回空串</summary>
    public string get_skip_reason(string mod_id)
    {
        return _skipped_mods.TryGetValue(mod_id, out var reason) ? reason : "";
    }

    /// <summary>清单里声明的必需依赖 id（不保证装上了，要看结果用 `is_loaded()`）</summary>
    public Godot.Collections.Array<string> get_dependencies(string mod_id)
    {
        var out_deps = new Godot.Collections.Array<string>();
        if (!_manifests.TryGetValue(mod_id, out var manifest))
        {
            return out_deps;
        }
        foreach (var dep in ModDependency.parse_list(manifest))
        {
            if (!dep.optional)
            {
                out_deps.Add(dep.mod_id);
            }
        }
        return out_deps;
    }

    /// <summary>直接依赖 `mod_id` 的模组 id（含因依赖缺失被跳过的）</summary>
    public Godot.Collections.Array<string> get_dependents(string mod_id)
    {
        var out_deps = new Godot.Collections.Array<string>();
        if (!_dependents.ContainsKey(mod_id))
        {
            return out_deps;
        }
        foreach (var dependent in _dependents[mod_id].AsGodotArray())
        {
            out_deps.Add(dependent.AsString());
        }
        return out_deps;
    }

    //region 启用状态（设置面板用；改动默认重启后生效）

    /// <summary>全部候选模组的 id，按 id 升序（含被禁用的与装失败的；没扫到模组时为空）</summary>
    public Godot.Collections.Array<string> get_mod_ids()
    {
        var ids = _manifests.Keys.ToList();
        ids.Sort(string.CompareOrdinal);
        var out_ids = new Godot.Collections.Array<string>();
        foreach (var mod_id in ids)
        {
            out_ids.Add(mod_id);
        }
        return out_ids;
    }

    /// <summary>某个模组的清单副本（没这个 id 返回空字典）；`name` / `version` / `author` / `description` 都在这</summary>
    public GodotDictionary get_manifest(string mod_id)
    {
        if (_manifests.TryGetValue(mod_id, out var manifest))
        {
            return (GodotDictionary)manifest.Duplicate(true);
        }
        return new GodotDictionary();
    }

    /// <summary>下次启动会不会装这个模组：清单的 `enabled` 与用户覆盖合并后的结果，**不代表当前已装**</summary>
    public bool is_enabled(string mod_id)
    {
        if (!_manifests.TryGetValue(mod_id, out var manifest))
        {
            return false;
        }
        return _effective_enabled(mod_id, manifest);
    }

    /// <summary>
    /// 改启用状态：只写 `user://mods.cfg`，**重启后生效**（不碰运行中的实例）
    ///
    /// 返回是否真的改了；不认识的 id 返回 false。想立刻生效走 `reload_mods()`（实验性，会清注册表）。
    /// </summary>
    public bool set_enabled(string mod_id, bool enabled)
    {
        if (!_manifests.TryGetValue(mod_id, out var manifest))
        {
            Log.Warn($"ModLoader：未知模组「{mod_id}」，无法切换启用状态");
            return false;
        }
        if (_effective_enabled(mod_id, manifest) == enabled)
        {
            return false;
        }
        // 覆盖表只存「与清单不一致」的项：改回清单默认值就把覆盖删掉，免得配置越攒越脏
        var manifest_default = !manifest.ContainsKey("enabled") || manifest["enabled"].AsBool();
        if (enabled == manifest_default)
        {
            _overrides.Remove(mod_id);
        }
        else
        {
            _overrides[mod_id] = enabled;
        }
        _save_overrides();
        Log.Info($"ModLoader：模组「{mod_id}」将于下次启动{(enabled ? "启用" : "禁用")}");
        CoreEvents.emit(CoreEvents.MOD_ENABLED_CHANGED, new GodotDictionary
        {
            { "id", mod_id },
            { "enabled", enabled },
            { "reset", false },
        });
        return true;
    }

    /// <summary>本次运行与配置不一致的模组：id → 重启后是否启用（空字典 = 开关都已生效）</summary>
    public GodotDictionary get_pending_changes()
    {
        var out_table = new GodotDictionary();
        foreach (var pair in _manifests)
        {
            var want = _effective_enabled(pair.Key, pair.Value);
            if (want && _disabled_mods.Contains(pair.Key))
            {
                out_table[pair.Key] = true;
            }
            else if (!want && _mods.ContainsKey(pair.Key))
            {
                out_table[pair.Key] = false;
            }
        }
        return out_table;
    }

    /// <summary>清掉全部启用覆盖（恢复成各模组清单里的 enabled），同样重启后生效</summary>
    public void reset_enabled_overrides()
    {
        if (_overrides.Count == 0)
        {
            return;
        }
        _overrides.Clear();
        _save_overrides();
        Log.Info("ModLoader：启用状态覆盖已清空，恢复按各模组清单执行");
        CoreEvents.emit(CoreEvents.MOD_ENABLED_CHANGED, new GodotDictionary
        {
            { "id", "" },
            { "enabled", true },
            { "reset", true },
        });
    }

    /// <summary>
    /// 热重载（实验性）：卸全部 → 重新扫描 → 一次装完，返回本次装上的个数
    ///
    /// 走的是 `unload_all()` 的语义：**事件监听与注册表都被清空**，已经构建好的场景若抓着
    /// 旧内容引用（卡片 / 植物表里的数据）会失效。界面默认只做「重启后生效」，这个口子留给
    /// 无界面流程或以后补上「原地重建」后再接按钮。
    /// </summary>
    public int reload_mods()
    {
        unload_all();
        prepare_install();
        install_all();
        var count = 0;
        foreach (var pair in installed_mods)
        {
            if (pair.Value.AsBool())
            {
                count += 1;
            }
        }
        return count;
    }

    //endregion

    /// <summary>卸掉全部模组并清空事件监听（主要给「回主菜单后热重载模组」预留）</summary>
    public void unload_all()
    {
        foreach (var mod in _mods.Values.ToList())
        {
            CoreEvents.emit(CoreEvents.MOD_UNLOADING, new GodotDictionary { { "id", mod.id } });
            mod._release();
            CoreEvents.emit(CoreEvents.MOD_UNLOADED, new GodotDictionary { { "id", mod.id } });
        }
        _mods.Clear();
        _queue.Clear();
        installed_mods.Clear();
        _load_order.Clear();
        _skipped_mods.Clear();
        _dependents = new GodotDictionary();
        _manifests.Clear();
        _disabled_mods.Clear();
        _all_loaded_fired = false;
        events.clear();
        registries.clear();
        RegistryAccess.reset_warnings();
        // 注册表被清空，本体内容也要跟着重建（否则热重载后 `battle_scene` 等核心表是空的）
        _core_content_registered = false;
        _register_core_content();
        Log.Info("ModLoader：已卸载全部模组，事件监听与注册表一并清空");
    }

    //region 本体内容

    /// <summary>
    /// 登记本体内容（战斗场景 / 战斗流程 …）；已登记过就跳过，返回是否本次真的登记了
    ///
    /// 走 `AssetRegistry` 按路径取脚本再 `call` 静态方法，而不是 `class_name` 引用：
    /// 本类是 autoload，直接引用 `CoreBattleContent` 会与它的历史依赖形成脚本环。
    /// </summary>
    private bool _register_core_content()
    {
        if (_core_content_registered)
        {
            return false;
        }
        var script = AssetRegistry.get_resource(CORE_CONTENT_SCRIPT) as Script;
        if (script == null)
        {
            Log.Error($"ModLoader：本体内容脚本取不到（{CORE_CONTENT_SCRIPT}），核心内容不会出现在注册表里");
            return false;
        }
        script.Call("register_all", registries);
        _core_content_registered = true;
        return true;
    }

    /// <summary>
    /// 全部模组装完后、冻结之前：补算模组植物的卡片 / 种子包，并自检核心内容齐全
    ///
    /// 与 `_register_core_content` 同样走脚本 `call`，避免 autoload 与核心内容类互引。
    /// </summary>
    private void _refresh_derived_content()
    {
        var script = AssetRegistry.get_resource(CORE_CONTENT_SCRIPT) as Script;
        if (script == null)
        {
            Log.Error($"ModLoader：本体内容脚本取不到（{CORE_CONTENT_SCRIPT}），派生补算与内容自检被跳过");
            return;
        }
        script.Call("refresh_derived", registries);
        script.Call("validate_content", registries);
    }

    //endregion

    //region 发现

    /// <summary>扫 `mods/` 子目录并读清单：有效的按目录名升序返回，没有 `mod.json` 的目录跳过</summary>
    private List<GodotDictionary> _scan_mod_dirs()
    {
        var found = new List<GodotDictionary>();
        var dir = DirAccess.Open(MODS_ROOT);
        if (dir == null)
        {
            return found;
        }
        foreach (var sub in dir.GetDirectories())
        {
            var mod_dir = MODS_ROOT + "/" + sub;
            var manifest = _read_manifest(mod_dir);
            if (manifest.Count == 0)
            {
                Log.Warn($"ModLoader：{mod_dir} 下没有有效的 {MANIFEST_FILE}，跳过");
                continue;
            }
            found.Add(new GodotDictionary { { "dir", mod_dir }, { "manifest", manifest } });
        }
        found.Sort((a, b) => string.CompareOrdinal(a["dir"].AsString(), b["dir"].AsString()));
        return found;
    }

    /// <summary>读一个模组目录的清单；失败返回空字典（调用方据此跳过该目录）</summary>
    private GodotDictionary _read_manifest(string mod_dir)
    {
        var path = mod_dir + "/" + MANIFEST_FILE;
        if (!FileAccess.FileExists(path))
        {
            return new GodotDictionary();
        }
        var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            Log.Error($"ModLoader：模组清单打不开（{path}，err={(int)FileAccess.GetOpenError()}）");
            return new GodotDictionary();
        }
        var text = file.GetAsText();
        file.Close();
        var parsed = Json.ParseString(text);
        if (parsed.VariantType != Variant.Type.Dictionary)
        {
            Log.Error($"ModLoader：模组清单不是合法 JSON 对象（{path}）");
            return new GodotDictionary();
        }
        var manifest = parsed.AsGodotDictionary();
        var manifest_id = manifest.ContainsKey("id") ? manifest["id"].AsString() : "";
        if (manifest_id.Length == 0)
        {
            manifest["id"] = _file_name(mod_dir);
        }
        return manifest;
    }

    //endregion

    //region 安装

    /// <summary>实例化并跑一个模组的 on_load；失败只记日志，不让加载条卡死</summary>
    private void _install_one(GodotDictionary entry)
    {
        var mod_dir = entry["dir"].AsString();
        var manifest = entry["manifest"].AsGodotDictionary();
        var mod_id = manifest.ContainsKey("id") ? manifest["id"].AsString() : "";
        var entry_name = manifest.ContainsKey("entry") ? manifest["entry"].AsString() : DEFAULT_ENTRY;
        var script_path = mod_dir + "/" + entry_name;
        var script = AssetRegistry.get_resource(script_path) as Script;
        if (script == null)
        {
            _fail_install(mod_id, $"入口脚本取不到：{script_path}");
            return;
        }
        // 4.7 的 C# 绑定没有 `Script.New()`（`new` 是关键字），走引擎里那个名为 `new` 的 vararg 方法
        var instance = script.Call("new").AsGodotObject() as ModBase;
        if (instance == null)
        {
            _fail_install(mod_id, $"入口脚本不是 ModBase 子类：{script_path}");
            return;
        }
        instance.setup(manifest, mod_dir, events, registries);
        _mods[mod_id] = instance;
        installed_mods[mod_id] = true;
        instance.on_load();
        Log.Info($"ModLoader：模组「{mod_id}」（{instance.display_name} v{instance.version}）安装完成");
        CoreEvents.emit(CoreEvents.MOD_LOADED, new GodotDictionary
        {
            { "id", mod_id },
            { "name", instance.display_name },
            { "mod", instance },
        });
    }

    /// <summary>
    /// 通知所有模组「全部装完」、冻结注册表、再广播核心事件（空载也广播一次，监听方不用判空）
    ///
    /// 冻结必须在 `on_all_loaded()` 之后、`core.mods_loaded` 之前：
    /// 前者是最后一个合法登记窗口，后者的监听方要能安全地只读内容表。
    /// </summary>
    private void _fire_all_loaded()
    {
        _all_loaded_fired = true;
        foreach (var mod in _mods.Values.ToList())
        {
            mod.on_all_loaded();
        }
        // 模组可能刚登记了植物：补算派生卡片 / 种子包，再自检核心内容；两步都得在冻结前
        _refresh_derived_content();
        registries.freeze_all();
        CoreEvents.emit(CoreEvents.CORE_MODS_LOADED, new GodotDictionary
        {
            { "count", _mods.Count },
            { "order", get_load_order() },
            { "skipped", get_skipped_mods() },
        });
        Log.Info($"ModLoader：全部模组加载完成（{_mods.Count} 个，跳过 {_skipped_mods.Count} 个，"
            + $"{registries.size()} 张注册表 / {registries.get_total_entries()} 条内容已冻结）");
    }

    /// <summary>安装期失败：留档原因，并把还在队列里的下游一起摘掉（依赖装不上，装它也没有意义）</summary>
    private void _fail_install(string mod_id, string reason)
    {
        _mark_skipped(mod_id, reason);
        _drop_pending_dependents(mod_id);
    }

    /// <summary>
    /// 记一个跳过：不装、原因留档、广播 `mod.skipped`
    ///
    /// severe 传 true 是硬失败（缺依赖 / 脚本坏）走 error，清单里主动禁用传 false 走 info。
    /// </summary>
    private void _mark_skipped(string mod_id, string reason, bool severe = true)
    {
        if (_skipped_mods.ContainsKey(mod_id))
        {
            return;
        }
        _skipped_mods[mod_id] = reason;
        installed_mods[mod_id] = false;
        if (severe)
        {
            Log.Error($"ModLoader：模组「{mod_id}」被跳过：{reason}");
        }
        else
        {
            Log.Info($"ModLoader：模组「{mod_id}」被跳过：{reason}");
        }
        CoreEvents.emit(CoreEvents.MOD_SKIPPED, new GodotDictionary
        {
            { "id", mod_id },
            { "reason", reason },
        });
    }

    /// <summary>从待装队列里摘掉「直接或间接依赖 failed_id」的模组，并记下跳过原因</summary>
    private void _drop_pending_dependents(string failed_id)
    {
        // 值 = 直接拖累它的上游 id（写进原因，方便顺链排查）
        var dead = new Dictionary<string, string> { [failed_id] = "" };
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var provider in dead.Keys.ToList())
            {
                if (!_dependents.ContainsKey(provider))
                {
                    continue;
                }
                foreach (var dependent in _dependents[provider].AsGodotArray())
                {
                    var dependent_id = dependent.AsString();
                    if (dead.ContainsKey(dependent_id))
                    {
                        continue;
                    }
                    dead[dependent_id] = provider;
                    changed = true;
                }
            }
        }
        dead.Remove(failed_id);
        if (dead.Count == 0)
        {
            return;
        }
        for (var i = _queue.Count - 1; i >= 0; i--)
        {
            var manifest = _queue[i]["manifest"].AsGodotDictionary();
            var pending_id = manifest.ContainsKey("id") ? manifest["id"].AsString() : "";
            if (!dead.ContainsKey(pending_id))
            {
                continue;
            }
            _queue.RemoveAt(i);
            _mark_skipped(pending_id, $"依赖「{dead[pending_id]}」未能安装");
        }
    }

    //endregion

    //region 启用覆盖存档

    /// <summary>清单 enabled 与用户覆盖合并后的结果（覆盖优先；覆盖表只存与清单不一致的项）</summary>
    private bool _effective_enabled(string mod_id, GodotDictionary manifest)
    {
        if (_overrides.TryGetValue(mod_id, out var value))
        {
            return value;
        }
        return !manifest.ContainsKey("enabled") || manifest["enabled"].AsBool();
    }

    private void _save_overrides()
    {
        var cfg = new ConfigFile();
        foreach (var pair in _overrides)
        {
            cfg.SetValue(OVERRIDE_SECTION, pair.Key, pair.Value);
        }
        var err = cfg.Save(OVERRIDE_PATH);
        if (err != Error.Ok)
        {
            Log.Warn($"ModLoader：写入 {OVERRIDE_PATH} 失败（err={(int)err}）");
        }
    }

    private void _read_overrides()
    {
        _overrides.Clear();
        var cfg = new ConfigFile();
        if (cfg.Load(OVERRIDE_PATH) != Error.Ok)
        {
            return;
        }
        // 文件在但没有这一段（第一次写别的段 / 手改过）也算没配置，别让 get_section_keys 报错
        if (!cfg.HasSection(OVERRIDE_SECTION))
        {
            return;
        }
        foreach (var key in cfg.GetSectionKeys(OVERRIDE_SECTION))
        {
            _overrides[key] = cfg.GetValue(OVERRIDE_SECTION, key).AsBool();
        }
    }

    //endregion

    /// <summary>GDScript 的 `path.get_file()`（取最后一段），不依赖引擎的字符串扩展</summary>
    private static string _file_name(string path)
    {
        var text = path ?? "";
        var slash = text.LastIndexOf('/');
        return slash >= 0 ? text.Substring(slash + 1) : text;
    }
}
