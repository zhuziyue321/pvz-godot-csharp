using Godot;

namespace Pvz.Mods.Command;

/// <summary>
/// 模组「指令」：在聊天框里敲 `/xxx` 直接做出效果（加阳光 / 刷僵尸 / 通关 / 开关模组…）
///
/// 移植自 `../pvz-dream-refactor/mods/command/main.gd`（源：`../Dream/mods_builtin/command/`）。
/// 原版没有任何聊天框，也就没有地方敲指令 —— 整条链路（指令表 / 执行 / 反馈）都在这个目录里，
/// 本体一行都不认识它。
///
/// ★ 依赖**聊天模组**（`mod.json` 的 `dependencies`）：本模组不带输入框，只用它的三个能力 ——
///   1. **拦截口** `ChatService.register_interceptor()`：玩家回车要发出去的那条消息先过这里，
///      以 `/` 开头的吃掉执行（不进聊天、不上行、不广播），其余的**原样**当聊天发出去；
///   2. **播报口** `ChatService.send_system()`：指令的结果 / 失败原因用黄色系统消息回给玩家；
///   3. **快捷打开** `ChatBox.register_quick_open()`：**`/` 键**（默认斜杠，设置面板里可改，
///      动作名 `command.prefix`）收起状态下按一下 = 展开输入框并预填 `/`。
///   所以打开本模组会自动把聊天模组一起打开（依赖由 `ModLoader` 排序保证）；聊天模组没装 = 没有地方敲指令。
///
/// ★ 指令表在哪：`CommandTable.cs`（一条指令 = 一行元数据 + 一支 `switch`），
///   加一条指令只改那个文件；`/help` 与模组详情的列表读的是同一张表。
///
/// ★ 联机：世界在房主那一台机器上，**客户端输的指令一律拒绝**（见 `CommandTable._is_remote_client()`）。
///
/// ★ **联动接口**（`get_mod_api()`）：别的模组可以往这张指令表里加自己的指令 ——
///   接口就在 `CommandApi.cs`（链式登记 + 按 owner 整批撤销），用法见那个文件的开头。
///   取用：`ModLoader.Instance.get_mod("command").get_mod_api()`（没装 = 空 Variant）。
///
/// 关联：CommandTable.cs ｜ CommandApi.cs ｜ chat/ChatService.cs ｜ `docs/模块/聊天与指令.md`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>聊天模组的服务节点名（它把 `ChatService` 挂在 autoload `ModLoader` 下）</summary>
    public const string CHAT_SERVICE_NODE_NAME = "ChatService";
    /// <summary>聊天模组的输入框节点名（`/` 快捷键要向它登记「预填斜杠再打开」）</summary>
    public const string CHAT_BOX_NODE_NAME = "ChatBox";
    /// <summary>`/` 快捷键的动作名与默认键（同聊天模组的 T：设置面板里可改）</summary>
    public static readonly StringName PREFIX_ACTION = "command.prefix";
    public const Key PREFIX_KEY = Key.Slash;
    /// <summary>设置面板「快捷键」页里那一行的显示名</summary>
    public const string PREFIX_ACTION_NAME = "指令（预填 /）";

    /// <summary>当前接上的聊天服务（`on_unload()` 时用它撤掉拦截器）</summary>
    private Node _service;
    /// <summary>当前接上的聊天框（`on_unload()` 时用它撤掉 `/` 快捷键的登记）</summary>
    private Node _box;
    /// <summary>登记进服务的拦截器（一个实例一个 Callable，撤的时候要拿同一个）</summary>
    private Callable _handler;
    /// <summary>交出去的**联动接口**（`on_load()` 里造，`on_unload()` 里丢；别的模组按 id 取到它）</summary>
    private CommandApi _api;
    /// <summary>「找不到 ChatService」这条 error 只打一次（聊天模组没装时别刷屏）</summary>
    private bool _warned_missing;

    public override void on_load()
    {
        if (!_is_valid_callable(_handler))
        {
            _handler = Callable.From<string, bool>(_handle_chat_message);
        }
        // 联动接口先造好：本模组装完后，别的模组按 id 取到的就是它
        _api ??= new CommandApi();
        _register_shortcut();
        _attach();
        set_settings_builder(Callable.From<SettingsPage>(_build_settings));
        Log.Info($"[{id}] 指令就绪（/ 键 {KeyBindings.Instance.action_text(PREFIX_ACTION)}；敲 /help 看指令）");
    }

    public override void on_unload()
    {
        _detach();
        // 整表清空外部指令：别的模组登记的指令随本模组一起消失（它们要重新登记）。
        // 不清的话，重新装上时上一轮留下的 Callable 还留在表里（模组若已卸载就是死引用）
        CommandTable.clear_external();
        _api = null;
        // 打断 self → Callable → self 的引用环
        _handler = default;
    }

    /// <summary>
    /// 对外**联动接口**：别的模组按 id 取到它，往指令表里加 / 撤自己的指令
    /// （空 = 本模组没装 / 没启用；用法见 `CommandApi.cs` 开头）
    /// </summary>
    public override Variant get_mod_api()
    {
        return _api == null ? default : _api;
    }

    /// <summary>模组详情里的「设置」一段：怎么用 + 指令清单（清单与 `/help` 同一张表，不会写歪）</summary>
    private void _build_settings(SettingsPage page)
    {
        page.add_hint("用法：按聊天键（默认 T）展开输入框，敲一条指令后回车。"
            + "以 `/` 开头的被当成指令，**不会**当聊天发出去；不带 `/` 的照旧是聊天。");
        page.add_hint("也可以直接按 `/`（默认斜杠，见「快捷键」页，可改）：聊天框收起时按一下 = "
            + "展开输入框并预填 `/`，光标停在斜杠后面。");
        page.add_hint("指令的结果与失败原因都用黄色系统消息回在聊天框里（「指令：」「指令（失败）：」开头）。");
        page.add_hint("联机时只有**房主**那台机器能执行；客户端输指令会被直接回绝。");
        page.add_hint("指令清单：");
        foreach (var line in CommandTable.help_lines())
        {
            page.add_hint("· " + line);
        }
    }

    //region 接上聊天模组

    /// <summary>
    /// 接上聊天模组的两样东西：`ChatService`（拦截器）与 `ChatBox`（`/` 快捷键）
    /// （没有那些节点 = 聊天模组没装，跳过）
    /// </summary>
    private void _attach()
    {
        _attach_service();
        _attach_box();
    }

    /// <summary>接上聊天服务（拦截器：回车那条消息先过这里）</summary>
    private void _attach_service()
    {
        if (_service != null && GodotObject.IsInstanceValid(_service))
        {
            return;
        }
        var svc = ModLoader.Instance.GetNodeOrNull(CHAT_SERVICE_NODE_NAME);
        if (svc == null || !svc.HasMethod("register_interceptor"))
        {
            if (!_warned_missing)
            {
                _warned_missing = true;
                Log.Error($"[{id}] 找不到聊天模组的 ChatService（依赖没装上？），指令暂时不可用");
            }
            return;
        }
        _service = svc;
        _service.Call("register_interceptor", _handler);
    }

    /// <summary>
    /// 接上聊天框（`/` 快捷键：收起状态下按一下 = 展开输入框并预填 `/`）
    ///
    /// 键本身由 `KeyBindings` 管（可改键），聊天框只负责「展开 + 预填」这一步 ——
    /// 所以本模组把它当成一个普通能力登记上去，没有输入框（聊天模组关着）就静默跳过。
    /// </summary>
    private void _attach_box()
    {
        if (_box != null && GodotObject.IsInstanceValid(_box))
        {
            return;
        }
        var box = ModLoader.Instance.GetNodeOrNull(CHAT_BOX_NODE_NAME);
        if (box == null || !box.HasMethod("register_quick_open"))
        {
            return;
        }
        _box = box;
        _box.Call("register_quick_open", PREFIX_ACTION, CommandTable.PREFIX);
    }

    /// <summary>撤掉拦截器与快捷打开</summary>
    private void _detach()
    {
        if (_service != null && GodotObject.IsInstanceValid(_service) && _is_valid_callable(_handler)
            && _service.HasMethod("unregister_interceptor"))
        {
            _service.Call("unregister_interceptor", _handler);
        }
        _service = null;
        if (_box != null && GodotObject.IsInstanceValid(_box) && _box.HasMethod("unregister_quick_open"))
        {
            _box.Call("unregister_quick_open", PREFIX_ACTION);
        }
        _box = null;
    }

    /// <summary>把 `/` 键登记进 `KeyBindings`（玩家在设置面板「快捷键」页改，本模组只认动作名）</summary>
    private void _register_shortcut()
    {
        var bindings = KeyBindings.Instance;
        if (!bindings.has_action(PREFIX_ACTION))
        {
            bindings.register_action(PREFIX_ACTION, PREFIX_ACTION_NAME, (int)PREFIX_KEY);
        }
    }

    /// <summary>聊天框回车要发送的一条消息：以 `/` 开头的吃掉执行，其余返回 false（照常当聊天发出去）</summary>
    private bool _handle_chat_message(string text)
    {
        if (!text.StartsWith(CommandTable.PREFIX, System.StringComparison.Ordinal))
        {
            return false;
        }
        return CommandTable.execute(text, _service);
    }

    /// <summary>
    /// 对应 GDScript 的 `callable.is_valid()`（4.7 的 C# `Callable` 没有 `IsValid()`）
    /// </summary>
    private static bool _is_valid_callable(Callable callable)
    {
        return callable.Delegate != null || callable.Target != null;
    }

    //endregion
}
