using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Netplay;

/// <summary>
/// `/room` 指令：把设置页那三下（开房 / 加入 / 退出）搬到聊天框里，游戏中也能用
///
/// 移植自 `../Dream/mods_builtin/netplay/netplay_room_commands.gd`。
///
/// 为什么要它：联机模组的设置页在**设置面板**里，战斗中没有面板入口；`/room leave`
/// 是客户端唯一能在战斗里主动退房的办法（房主关房则由服务端广播，见 `NetplaySession`）。
///
/// 与指令模组的关系：走它的**联动接口**（`CommandApi`，见 `mods/command/CommandApi.cs`）——
/// 不是硬依赖：指令模组没装就静默跳过（`link()` 返回 false），设置页照样能用。
/// 这条指令标了 `local(true)`：它只改本机连接，联机客户端也必须能敲。
///
/// 关联：Main.cs ｜ NetplaySession.cs ｜ `docs/模块/联机.md`
/// </summary>
public sealed class NetplayRoomCommands
{
    /// <summary>登记用的 owner（= 模组 id，撤销时整批撤）</summary>
    public const string OWNER = "netplay";
    /// <summary>指令主名（不带斜杠）</summary>
    public const string NAME = "room";
    /// <summary>用法行（`/help` 与模组详情里显示的就是它）</summary>
    public const string USAGE = "/room [host|join|leave|status] [地址] [端口]";
    /// <summary>一句话说明</summary>
    public const string DESC = "联机房间：开房 / 加入 / 退出 / 看状态";

    /// <summary>模组本体（拿它的开房 / 加入 / 退出 / 状态）</summary>
    private readonly Main _mod;
    /// <summary>
    /// 指令模组交的句柄（`CommandApi` 的实例）
    ///
    /// 故意用 `GodotObject` + `Call` 而不是 `CommandApi` 类型：指令模组是**可选依赖**，
    /// 本模组不跟它建立编译期引用（没装时连类型都不该出现）。句柄失效后重建的规矩见 `CommandApi` 顶部。
    /// </summary>
    private GodotObject _api;
    /// <summary>登记进表里的处理函数（撤的时候不用同一个：按 owner 整批撤）</summary>
    private Callable _handler;

    public NetplayRoomCommands(Main mod)
    {
        _mod = mod;
    }

    /// <summary>登记 `/room`；指令模组没装返回 false（不算错）</summary>
    public bool link()
    {
        var command_mod = ModLoader.Instance != null ? ModLoader.Instance.get_mod("command") : null;
        if (command_mod == null)
        {
            return false;
        }
        var api = command_mod.get_mod_api().AsGodotObject();
        if (api == null || !api.HasMethod("for_owner"))
        {
            return false;
        }
        // 幂等：先撤掉上一次登记的（模组重装 / 指令模组重开都会走到这里）
        unlink();
        var handle = api.Call("for_owner", OWNER).AsGodotObject();
        if (handle == null)
        {
            return false;
        }
        _api = handle;
        if (_handler.Delegate == null && _handler.Target == null)
        {
            _handler = Callable.From<Godot.Collections.Array, Node, Callable>(_on_command);
        }
        var row = new GodotDictionary
        {
            { "name", NAME },
            { "aliases", new Godot.Collections.Array { "房" } },
            { "usage", USAGE },
            { "desc", DESC },
            // 只动本机连接：联机客户端也放行（`CommandTable._is_local_command()` 读这个键）
            { "local", true },
        };
        var ok = handle.Call("register", row, _handler).AsBool();
        if (!ok)
        {
            Log.Warn($"[{OWNER}] /{NAME} 登记失败（名字被占？）");
        }
        return ok;
    }

    /// <summary>撤掉本模组登记的指令（模组卸载时调）</summary>
    public void unlink()
    {
        if (_api != null && GodotObject.IsInstanceValid(_api) && _api.HasMethod("unregister_owner"))
        {
            _api.Call("unregister_owner");
        }
        _api = null;
    }

    /// <summary>`/room …` 的处理：解析子命令 → 交给模组本体 → 用黄色系统消息回一句</summary>
    private void _on_command(Godot.Collections.Array args, Node _chat, Callable reply)
    {
        var sub = args.Count > 0 ? args[0].AsString().StripEdges().ToLowerInvariant() : "status";
        switch (sub)
        {
            case "":
            case "status":
            case "状态":
                _reply(reply, _mod.room_status_text(), false);
                return;
            case "host":
            case "开":
            case "开房":
            {
                var port = _parse_port(args, 1, out var port_text);
                if (port <= 0)
                {
                    _reply(reply, $"端口不合法「{port_text}」；{USAGE}", true);
                    return;
                }
                var ok = _mod.host_room(port);
                _reply(reply, ok ? $"已开房（端口 {port}）；把 IP 和端口告诉朋友，他敲 /room join <IP> {port}"
                    : "开房失败（端口被占用？详细原因见日志）", !ok);
                return;
            }
            case "join":
            case "加":
            case "加入":
            {
                var address = args.Count > 1 ? args[1].AsString().StripEdges() : "";
                if (address.Length == 0)
                {
                    _reply(reply, $"还要给房主地址，例：{USAGE}", true);
                    return;
                }
                var port = _parse_port(args, 2, out var port_text);
                if (port <= 0)
                {
                    _reply(reply, $"端口不合法「{port_text}」；{USAGE}", true);
                    return;
                }
                var ok = _mod.join_room(address, port);
                _reply(reply, ok ? $"正在连接 {address}:{port}…（连上会在聊天框播报）"
                    : "连接发起失败（详细原因见日志）", !ok);
                return;
            }
            case "leave":
            case "退":
            case "退出":
            {
                var was_in_room = _mod.is_in_room();
                var ok = _mod.leave_room();
                _reply(reply, ok ? (was_in_room ? "已退出房间" : "本来就没在房间里")
                    : "退出房间失败（详细原因见日志）", !ok);
                return;
            }
            default:
                _reply(reply, $"不认识的子命令「{sub}」；{USAGE}", true);
                return;
        }
    }

    /// <summary>从第 <paramref name="index"/> 个参数取端口；缺省用默认端口（非数字 / 越界返回 -1）</summary>
    private static int _parse_port(Godot.Collections.Array args, int index, out string text)
    {
        text = args.Count > index ? args[index].AsString().StripEdges() : "";
        if (text.Length == 0)
        {
            return NetplaySession.DEFAULT_PORT;
        }
        if (!int.TryParse(text, out var port) || port < 1 || port > 65535)
        {
            return -1;
        }
        return port;
    }

    /// <summary>回一句（`CommandTable` 的 reply 是 `(text, is_error)`）</summary>
    private static void _reply(Callable reply, string text, bool is_error)
    {
        if (reply.Delegate == null && reply.Target == null)
        {
            Log.Info($"[{OWNER}] {text}");
            return;
        }
        reply.Call(text, is_error);
    }
}
