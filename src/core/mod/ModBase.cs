using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 所有模组的基类：入口脚本写 `extends ModBase`，由 `ModLoader` 按 `mod.json` 的 entry 实例化
///
/// 生命周期（都由 `ModLoader` 调用，模组不要自己调）：
///   setup()          → 填 id / 名称 / 版本 / 目录 / 事件总线 / 注册表 / 依赖清单
///   on_load()        → 加载条推进到本模组那一步时（装在这里：注册监听、注册资源、登记内容）
///   on_all_loaded()  → 本次待装模组全部装完（可选依赖要观望时用这里，必需依赖用 on_load 就够）
///   on_unload()      → `ModLoader.unload_all()`；随后总线会自动退掉 `listen()` 注册的监听
///
/// 依赖写在 `mod.json` 的 `dependencies`（写法见 `ModDependency`）：必需依赖由 `ModLoader`
/// 保证**在本模组之前装好**，所以 `on_load()` 里就能 `ModLoader.get_mod()` 取到；
/// 可选依赖只保证「在就排前面」，缺席别当错误。
///
/// 取资源仍走 `AssetRegistry`，日志仍走 `Log.*`（项目红线），不要写裸 `load()`。
///
/// 内容一律进注册表，标识符带命名空间（见 `ModId`）。模组里用 `register()`：
///   register(&amp;"card", "demo_pea", {...})   ## → example_mod:demo_pea
/// 命名空间自动取 `namespace_name`（= 模组 id），不要手写前缀，也不要往核心命名空间里塞东西。
/// </summary>
public partial class ModBase : RefCounted
{
    /// <summary>模组 id（取自 `mod.json`，缺省用目录名）</summary>
    public string id = "";
    /// <summary>显示名（缺省同 id）</summary>
    public string display_name = "";
    /// <summary>版本号（字符串，不做语义化比较）</summary>
    public string version = "";
    /// <summary>模组目录（`res://mods/&lt;目录&gt;`，拼自己的素材路径用）</summary>
    public string mod_dir = "";

    /// <summary>
    /// 注册表命名空间（由 id 派生；`register()` 用它前缀，跨模组数据互通就靠它）
    ///
    /// 字段名不叫 `namespace`：`namespace` 是 GDScript 保留字。
    /// </summary>
    public StringName namespace_name = new("");

    /// <summary>事件总线（= `ModLoader.events`，模组之间共用同一条）</summary>
    public ModEventBus events;
    /// <summary>注册表集合（= `ModLoader.registries`，只读核心表可以，别往别人的命名空间里登记）</summary>
    public ModRegistries registries;

    /// <summary>必需依赖 id（装载时已保证它们排在本模组之前；满足不了的话本模组根本不会被装）</summary>
    public Godot.Collections.Array<string> dependencies = new();
    /// <summary>可选依赖 id（有就排在前面，没有也不影响安装）</summary>
    public Godot.Collections.Array<string> optional_dependencies = new();

    /// <summary>模组私有数据区：同模组内跨回调共享状态，别的模组不应读写</summary>
    public GodotDictionary data = new();

    /// <summary>
    /// 设置项构建器（可空）：设置面板「模组」页选中本模组时，在右侧详情里调它拼设置项
    ///
    /// 不要自己建界面：构建器收到 `SettingsPage`，用它的 `add_toggle/add_slider/add_option/add_text`
    /// 拼行即可——面板负责摆位、滚动与重建，模组只负责「有哪些设置项、改了写哪」。
    /// </summary>
    public Callable settings_builder;

    /// <summary>本模组通过 `listen()` 注册的监听（卸载时按这张表退订）</summary>
    private readonly List<(StringName Event, ModListener Callback)> _subscriptions = new();

    /// <summary>由 `ModLoader` 在实例化后立即调用</summary>
    public void setup(GodotDictionary manifest, string dir, ModEventBus bus, ModRegistries regs)
    {
        id = manifest.ContainsKey("id") ? manifest["id"].AsString() : _file_name(dir);
        display_name = manifest.ContainsKey("name") ? manifest["name"].AsString() : id;
        version = manifest.ContainsKey("version") ? manifest["version"].AsString() : "0.0.0";
        mod_dir = dir;
        events = bus;
        registries = regs;
        namespace_name = _derive_namespace(id);

        dependencies.Clear();
        optional_dependencies.Clear();
        foreach (var dep in ModDependency.parse_list(manifest))
        {
            if (dep.optional)
            {
                optional_dependencies.Add(dep.mod_id);
            }
            else
            {
                dependencies.Add(dep.mod_id);
            }
        }
    }

    /// <summary>安装：总线与注册表已就绪，可订阅事件 / 向 AssetRegistry 注册资源 / 登记内容</summary>
    public virtual void on_load()
    {
    }

    /// <summary>
    /// 对外联动接口（可选）：子类覆盖它，把「别的模组要用的句柄」交出去
    ///
    /// 取用方：`ModLoader.get_mod("command").get_mod_api()`（没装 / 没启用 = null）。
    /// 默认不提供任何接口；返回的对象归模组自己管，卸载时由模组自行失效。
    /// </summary>
    public virtual Variant get_mod_api()
    {
        return default;
    }

    /// <summary>
    /// 交出设置项构建器（在 `on_load()` 里调，参数形如 `_build_settings`）；不交就是没有设置
    ///
    /// 设置项显示在设置面板「模组」页的右侧详情里（选中本模组时），不另开页签。
    /// </summary>
    public void set_settings_builder(Callable builder)
    {
        settings_builder = builder;
    }

    /// <summary>有没有可展示的设置项（面板据此决定要不要画「设置」一段）</summary>
    public bool has_settings()
    {
        return _is_valid_callable(settings_builder);
    }

    /// <summary>
    /// 由设置面板调用：把设置项拼进给定页面
    ///
    /// 参数实际类型是 `SettingsPage`，这里故意不收窄：`core/` 不反向依赖 `ui/` 的控件类型。
    /// </summary>
    public void build_settings(Node page)
    {
        if (_is_valid_callable(settings_builder))
        {
            settings_builder.Call(page);
        }
    }

    /// <summary>
    /// 对应 GDScript 的 `callable.is_valid()`。
    ///
    /// 4.7 的 C# `Callable` 没有 `IsValid()`，只有 `Target` / `Method` / `Delegate` 三个部件：
    /// 绑在对象方法上的有 Target，由 `Callable.From(...)` 建的有 Delegate，两者都空就是无效。
    /// </summary>
    private static bool _is_valid_callable(Callable callable)
    {
        return callable.Delegate != null || callable.Target != null;
    }

    /// <summary>
    /// 往注册表登记一条内容，`path` 自动挂在本模组命名空间下（`demo_pea` → `example_mod:demo_pea`）
    ///
    /// 失败（表已冻结 / 重复登记 / 名字非法）只记日志并返回 false，调用方不必硬判。
    /// </summary>
    public bool register(StringName registry_name, string path, Variant value)
    {
        if (registries == null)
        {
            Log.Error($"ModBase.register：注册表未注入（模组 {id}）");
            return false;
        }
        if (namespace_name.ToString().Length == 0)
        {
            Log.Error($"ModBase.register：模组「{id}」没有可用命名空间，先修 mod.json 的 id");
            return false;
        }
        return registries.register(registry_name, $"{namespace_name}{ModId.SEPARATOR}{path}", value);
    }

    /// <summary>
    /// 覆盖式登记：同一个 id 已存在就替换（冻结前有效），不存在则等同普通登记
    ///
    /// 用来改核心数值（阳光 / 冷却 / 血量）；不要用它抢别人的 id 做「同义异名」，
    /// 真想加内容请用自己的 path。失败原因与 `register()` 相同，另加「表已冻结」。
    /// </summary>
    public bool register_override(StringName registry_name, string path, Variant value)
    {
        if (registries == null)
        {
            Log.Error($"ModBase.register_override：注册表未注入（模组 {id}）");
            return false;
        }
        if (namespace_name.ToString().Length == 0)
        {
            Log.Error($"ModBase.register_override：模组「{id}」没有可用命名空间，先修 mod.json 的 id");
            return false;
        }
        return registries.register_override(registry_name, $"{namespace_name}{ModId.SEPARATOR}{path}", value);
    }

    /// <summary>取一张注册表（只读；核心表可以直接读，别往里写别人的命名空间）</summary>
    public ModRegistry get_registry(StringName registry_name)
    {
        if (registries == null)
        {
            Log.Error($"ModBase.get_registry：注册表未注入（模组 {id}）");
            return null;
        }
        return registries.get_registry(registry_name);
    }

    /// <summary>命名空间由模组 id 派生：合法就原样，不合法净化后告警（一个模组只该有一个命名空间）</summary>
    private StringName _derive_namespace(string mod_id)
    {
        if (ModId.is_valid_namespace(mod_id))
        {
            return new StringName(mod_id);
        }
        var sanitized = ModId.sanitize_namespace(mod_id);
        if (sanitized.Length == 0)
        {
            Log.Error($"ModBase：模组 id「{mod_id}」无法派生命名空间，注册表登记会失败");
            return new StringName("");
        }
        Log.Warn($"ModBase：模组 id「{mod_id}」不是合法命名空间，注册表命名空间改为「{sanitized}」");
        return new StringName(sanitized);
    }

    /// <summary>本次待装的模组全部装完（此时所有模组的 on_load 都已执行过）</summary>
    public virtual void on_all_loaded()
    {
    }

    /// <summary>卸载：只写业务清理；监听退订由 `_release()` 统一处理</summary>
    public virtual void on_unload()
    {
    }

    /// <summary>
    /// 订阅事件并记住归属，`on_unload` 后自动退订（推荐模组用这个而不是直连总线）
    ///
    /// C# 侧回调就是 <see cref="ModListener"/>（`payload =&gt; {...}`），不需要再包一层 Callable。
    /// </summary>
    public void listen(StringName @event, ModListener callback, int priority = 0)
    {
        if (events == null)
        {
            Log.Error($"ModBase.listen：事件总线未注入（模组 {id}）");
            return;
        }
        events.subscribe(@event, callback, priority, this);
        _subscriptions.Add((new StringName(@event), callback));
    }

    /// <summary>
    /// 发一个**本模组命名空间**的事件（推荐写法，别直接 `events.emit()`）
    ///
    /// 总线会校验 `&lt;namespace&gt;` 前缀必须等于本模组 id，防 A 冒用 B 的命名空间。
    /// </summary>
    public GodotDictionary emit(StringName @event, GodotDictionary payload = null)
    {
        if (events == null)
        {
            Log.Error($"ModBase.emit：事件总线未注入（模组 {id}）");
            return payload ?? new GodotDictionary();
        }
        return events.emit_as(namespace_name, @event, payload);
    }

    /// <summary>退订一个由 `listen()` 注册的监听</summary>
    public void unlisten(StringName @event, ModListener callback)
    {
        if (events == null)
        {
            return;
        }
        events.unsubscribe(@event, callback);
        for (var i = _subscriptions.Count - 1; i >= 0; i--)
        {
            var entry = _subscriptions[i];
            if (entry.Event == @event && entry.Callback == callback)
            {
                _subscriptions.RemoveAt(i);
            }
        }
    }

    /// <summary>由 `ModLoader` 调用：先跑模组自己的 on_unload，再按归属一次性退掉全部监听</summary>
    public void _release()
    {
        on_unload();
        events?.unsubscribe_owner(this);
        _subscriptions.Clear();
    }

    /// <summary>GDScript 的 `path.get_file()`（取最后一段），不依赖引擎的字符串扩展</summary>
    private static string _file_name(string path)
    {
        var text = path ?? "";
        var slash = text.LastIndexOf('/');
        return slash >= 0 ? text.Substring(slash + 1) : text;
    }
}
