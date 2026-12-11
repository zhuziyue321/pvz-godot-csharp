using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Command;

/// <summary>
/// 指令模组的**联动接口**：别的模组往指令表里加 / 撤自己的指令（唯一入口）
///
/// 移植自 `../pvz-dream-refactor/mods/command/command_api.gd`（源：`../Dream/mods_builtin/command/command_api.gd`）。
/// 指令表全是静态方法（`CommandTable.cs`），别的模组要按「装了指令模组才有这块功能」的条件登记 ——
/// 于是把「登记 / 幂等 / 撤销」收成一个小对象：调用方只写几行，不用认识表结构，
/// 也不会漏掉撤销（漏了这条指令会一直留在表里）。
///
/// ★ 拿它的方式（本工程没有 Dream 的 `ModManager.get_mod_api()`）：
///   `var mod = ModLoader.Instance.get_mod("command");`
///   `var api = mod?.get_mod_api().AsGodotObject() as CommandApi;`
///   没装 / 没启用 = `null`（这块机制不启用，不算错）。
///
/// ★ 加载顺序：模组清单的 `dependencies` 写 `"command"` 就能保证它先装好；
///   不想写依赖的话，在 `on_load()` 里接 `CoreEvents.MOD_LOADED`（payload 的 `id == "command"`）
///   再登记一次 —— 谁先装好都能接上。
///
/// ```csharp
/// // 在别的模组的 on_load() 里
/// _link_commands();
/// listen(CoreEvents.MOD_LOADED, _on_mod_loaded);
///
/// private void _on_mod_loaded(GodotDictionary payload)
/// {
///     if (payload["id"].AsString() == "command") _link_commands();  // 指令模组刚装好
/// }
///
/// private void _link_commands()
/// {
///     var mod = ModLoader.Instance.get_mod("command");
///     if (mod == null) return;                                  // 指令模组没装 ⇒ 这块机制不启用
///     var api = mod.get_mod_api().AsGodotObject() as CommandApi;
///     if (api == null) return;
///     _handle = api.for_owner("my_mod");
///     _handle.command("room")
///         .aliases(new Godot.Collections.Array { "房间" })
///         .usage("/room [host|join|leave]")
///         .desc("管理联机房间")
///         .handle(Callable.From<Godot.Collections.Array, Node, Callable>(_on_room_command))
///         .register();
/// }
///
/// // 处理函数：void (Array args, Node chat, Callable reply)
/// // reply 两个参数：reply.Call(text, is_error)（黄色系统消息，前缀「指令：」自动加）
/// private void _on_room_command(Godot.Collections.Array args, Node _chat, Callable reply)
/// {
///     reply.Call($"收到：{args}", false);
/// }
/// ```
///
/// ★ 撤销的三种时机（都不用手动管命令表）：
///   · 登记它的模组自己被卸载 ⇒ 它 `on_unload()` 里 `unregister_owner()`；
///   · 指令模组自己被卸载 ⇒ 它 `on_unload()` 里整表清空（重新打开时各模组重登记）；
///   · 只想撤一条 ⇒ `unregister("名字")`。
///
/// ⚠️ 处理函数里**别再回存 `api` / `handle` 当永久引用**：指令模组被关掉再打开会交出**新对象**，
///   `reply` 是调用那一刻现造的，只有它保证有效。
///
/// 关联：CommandTable.cs ｜ Main.cs ｜ `docs/模块/聊天与指令.md`
/// </summary>
public partial class CommandApi : RefCounted
{
    /// <summary>本句柄替谁登记（`for_owner()` 绑定的那个模组 id）：登记 / 撤销都带上它，关模组时才能整批撤</summary>
    private StringName _owner = "";

    /// <summary>
    /// 绑一个 owner，返回**新句柄**（登记 / 撤销都自动带上它）：句柄自己存着，别丢
    /// </summary>
    public CommandApi for_owner(StringName owner_id)
    {
        return new CommandApi { _owner = owner_id };
    }

    /// <summary>开始登记一条指令（链式）：`.usage()` / `.desc()` / `.aliases()` / `.handle()` → `.register()`</summary>
    public CommandSpec command(string name)
    {
        return new CommandSpec(this, _owner, name);
    }

    /// <summary>直接按字典登记（不想用链式时）：`row` 的字段同 `CommandTable.commands()` 的元数据</summary>
    public bool register(GodotDictionary row, Callable handler)
    {
        return CommandTable.register_external(row, handler, _owner);
    }

    /// <summary>撤销一条指令（按主名）：撤掉了返回 true</summary>
    public bool unregister(string name)
    {
        return CommandTable.unregister_external(name);
    }

    /// <summary>撤销**本 owner** 登记的全部指令（登记它的模组卸载时调）：返回撤掉了几条</summary>
    public int unregister_owner()
    {
        return CommandTable.unregister_external_owner(_owner);
    }

    /// <summary>这条指令现在在不在表里（登记成没成 / 有没有被别人撤掉）</summary>
    public bool has_command(string name)
    {
        return CommandTable.has_external(name);
    }

    /// <summary>
    /// 一条指令的登记单（链式用；**`register()` 之前什么都没发生**）
    ///
    /// 必填：`handle()`（处理函数）。`usage()` 不给就按 `/主名` 生成，`desc()` 不给就是空。
    ///
    /// 差异：源版是 `RefCounted` 内部类，这里做成**普通 C# 类** —— 它从不交给引擎，
    /// 不必让 Godot 生成脚本路径（一个 `.cs` 只对应一个脚本类）。
    /// </summary>
    public sealed class CommandSpec
    {
        /// <summary>交出去的 `CommandApi`（`register()` 时把这条交给它）</summary>
        private readonly CommandApi _api;
        private readonly StringName _owner;
        /// <summary>还没 register 的元数据（`handler` 也暂放在这里，登记时取出来单独交）</summary>
        private readonly GodotDictionary _row;

        public CommandSpec(CommandApi api, StringName owner, string name)
        {
            _api = api;
            _owner = owner;
            _row = new GodotDictionary
            {
                { "name", name },
                { "aliases", new Godot.Collections.Array() },
                { "usage", "" },
                { "desc", "" },
            };
        }

        /// <summary>用法示例（`/help` 与模组详情列表里显示的就是它）</summary>
        public CommandSpec usage(string text)
        {
            _row["usage"] = text;
            return this;
        }

        /// <summary>一句话说明</summary>
        public CommandSpec desc(string text)
        {
            _row["desc"] = text;
            return this;
        }

        /// <summary>别名（**不带斜杠**）：`{"room", "房"}` ⇒ `/room`、`/房` 都认</summary>
        public CommandSpec aliases(Godot.Collections.Array names)
        {
            _row["aliases"] = names;
            return this;
        }

        /// <summary>
        /// 标成「只动本机」的指令：联机客户端也放行（世界仍归房主，别拿它改战斗）
        ///
        /// 例：联机模组的 `/room` 改的是本机连接，客户端必须能敲；不标的话会被
        /// 「联机时指令只在房主那台机器上生效」挡掉。
        /// </summary>
        public CommandSpec local(bool is_local = true)
        {
            _row["local"] = is_local;
            return this;
        }

        /// <summary>处理函数：`void (Array args, Node chat, Callable reply)`</summary>
        public CommandSpec handle(Callable handler)
        {
            _row["handler"] = handler;
            return this;
        }

        /// <summary>真正交给指令表：重名 / 占内置名字会被拒绝（返回 false，原因已进日志）</summary>
        public bool register()
        {
            var handler = _row.ContainsKey("handler") ? _row["handler"].AsCallable() : default;
            var row = (GodotDictionary)_row.Duplicate();
            row.Remove("handler");
            return _api.register(row, handler);
        }
    }
}
