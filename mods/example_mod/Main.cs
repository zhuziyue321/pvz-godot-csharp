using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.ExampleMod;

/// <summary>
/// 示例模组：演示事件总线 + 注册表的三种用法
///
/// 移植自 `../pvz-dream-refactor/mods/example_mod/main.gd`（源：`../Dream/mods_builtin/example_mod`）。
///   1. 订阅核心事件（`core.mods_loaded` / `core.scene_changing` / `core.title_screen_ready`）——
///      监听一律走 `listen()`，`ModLoader.unload_all()` 时会自动退订；
///   2. 发出自定义事件（`example_mod.hello`）并自己接收，验证总线的往返；
///   3. 往注册表登记内容（`register()`，id 自动挂本模组命名空间），
///      并在 `on_all_loaded()` 里确认注册表已冻结、内容读得回来。
///
/// 复制这个目录改 id / name 就是一个新模组；入口脚本必须继承 `ModBase`。
/// 日志会出现在启动日志里（资源加载完成后、模组安装阶段）。
///
/// 关联：`docs/架构.md` §模组 ｜ `docs/规范.md`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>自定义事件（命名空间 = 模组 id，避免和别的模组撞）</summary>
    public static readonly StringName EVENT_HELLO = "example_mod.hello";
    /// <summary>内容表名：不带命名空间就是核心的 `pvz:card`（模组可以往核心表里加自己的内容）</summary>
    public static readonly StringName TABLE_CARD = "card";
    /// <summary>只写路径部分；`register()` 会补成 `example_mod:demo_pea`</summary>
    public const string DEMO_CARD = "demo_pea";

    /// <summary>安装时调用：注册监听、登记内容，并把想共享的状态放 `data`</summary>
    public override void on_load()
    {
        Log.Info($"[{id}] on_load：正在安装 {display_name} v{version}");
        data["loaded_at_msec"] = (long)Time.GetTicksMsec();

        listen(CoreEvents.CORE_MODS_LOADED, _on_all_mods_loaded);
        listen(CoreEvents.CORE_TITLE_SCREEN_READY, _on_title_screen_ready);
        listen(CoreEvents.CORE_SCENE_CHANGING, _on_scene_changing);
        // 自定义事件：先订阅再发，证明总线能收回来
        listen(EVENT_HELLO, _on_hello);
        events.emit(EVENT_HELLO, new GodotDictionary
        {
            { "from", id },
            { "message", "事件总线往返正常" },
        });

        // 注册内容：路径自动前缀成 example_mod:demo_pea
        register(TABLE_CARD, DEMO_CARD, new GodotDictionary
        {
            { "name", "示例豌豆" },
            { "cost", 100 },
            { "cooldown", 7.5 },
        });
    }

    /// <summary>
    /// 全部模组装完后调用：依赖别的模组时在这里取 `ModLoader.get_mod()` / 读别人的注册表
    ///
    /// 这是**最后一个能登记的窗口**：`ModLoader` 在跑完所有 `on_all_loaded()` 之后才冻结注册表。
    /// </summary>
    public override void on_all_loaded()
    {
        var loaded_at = data.ContainsKey("loaded_at_msec") ? (long)data["loaded_at_msec"] : 0L;
        var elapsed = (float)((double)(Time.GetTicksMsec() - (ulong)loaded_at));
        Log.Info($"[{id}] on_all_loaded：全部模组就绪（本模组安装耗时 {elapsed.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} ms）");

        var table = get_registry(TABLE_CARD);
        if (table == null)
        {
            Log.Error($"[{id}] 注册表 {TABLE_CARD} 不存在");
            return;
        }
        var entry = table.get_entry(namespace_name.ToString() + ModId.SEPARATOR + DEMO_CARD);
        if (entry.VariantType != Variant.Type.Dictionary)
        {
            Log.Error($"[{id}] 注册表里取不到 {namespace_name}:{DEMO_CARD}");
            return;
        }
        var card = entry.AsGodotDictionary();
        Log.Info($"[{id}] 注册表 {table.get_name_key()} 共 {table.size()} 条"
            + $"（还在登记窗口内，冻结={table.is_frozen()}）；"
            + $"{namespace_name}:{DEMO_CARD} 代价 {(card.ContainsKey("cost") ? card["cost"].AsInt32() : 0)}");
    }

    /// <summary>卸载时调用（当前只会被 `ModLoader.unload_all()` 触发）</summary>
    public override void on_unload()
    {
        Log.Info($"[{id}] on_unload：清理完毕");
    }

    /// <summary>注册表在发这个事件之前已冻结：从这里开始只能读，登记会被拒（并记 error）</summary>
    private void _on_all_mods_loaded(GodotDictionary payload)
    {
        var table = get_registry(TABLE_CARD);
        var frozen = table != null && table.is_frozen();
        Log.Info($"[{id}] 收到 core.mods_loaded："
            + $"共 {(payload.ContainsKey("count") ? payload["count"].AsInt32() : 0)} 个模组，注册表已冻结={frozen}");
    }

    private void _on_title_screen_ready(GodotDictionary payload)
    {
        Log.Info($"[{id}] 收到 core.title_screen_ready："
            + $"预热 {(payload.ContainsKey("resource_count") ? payload["resource_count"].AsInt32() : 0)} 条资源，"
            + $"缓存 {(payload.ContainsKey("cached_count") ? payload["cached_count"].AsInt32() : 0)} 条");
    }

    private void _on_scene_changing(GodotDictionary payload)
    {
        Log.Info($"[{id}] 收到 core.scene_changing："
            + $"{(payload.ContainsKey("path") ? payload["path"].AsString() : "")}");
    }

    private void _on_hello(GodotDictionary payload)
    {
        Log.Info($"[{id}] 收到自定义事件 example_mod.hello："
            + $"{(payload.ContainsKey("message") ? payload["message"].AsString() : "")}"
            + $"（来自 {(payload.ContainsKey("from") ? payload["from"].AsString() : "")}）");
    }
}
