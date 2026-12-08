using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz.Mods.Chat;

/// <summary>
/// 聊天模组的服务层：消息历史 + 单机 / 联机收发 + 对端名字登记
///
/// 移植自 `../pvz-dream-refactor/mods/chat/chat_service.gd`（源：`../Dream/mods_builtin/chat/chat_service.gd`）。
/// 单独一颗节点挂在 `ModLoader` 下，而不是塞进聊天框里：
///   · 消息要能在**任何场景**里收（主菜单 / 关卡 / 选卡界面）；
///   · 别的模组要用 `send_system()` 播系统消息 —— 界面可以随场景变，这一颗不行。
/// 节点名固定（`ChatService`）、挂在 autoload `ModLoader` 下，两端路径都是
/// `/root/ModLoader/ChatService`，RPC 才认得对方。
///
/// 消息格式（`history` 里每一条都是一个字典）：
///   `{name, text, system, peer_id}`
///   · 玩家消息：`name` 是发信人的名字，界面上渲染成 `&lt;名字&gt; 内容`
///   · 系统消息：`system = true`、`name` 为空，界面上是**黄色**的一整行
///
/// 联机只看引擎的 `MultiplayerApi`（`Multiplayer.MultiplayerPeer`）：设上了就自动联机，
/// 没设 = 消息只落在自己屏幕上。本文件不认识任何联机模组。
///
/// 对外接口：
///   `send_system(text)`  —— 黄色系统消息，**没有名字**
///   `peer_name(peer_id)` —— 某个 peer 报上来的名字（没报过就是空串）
///   `clear_history()`    —— 清掉本机消息历史，界面跟着一起清（指令模组的 `/cls`）
///   `register_interceptor(handler)` —— 回车要发出去的消息先过拦截器，
///                          返回 true = 被吃掉（不进聊天、不上行、不广播），指令模组用它执行 `/sun`
///
/// 报名时机：客户端连上主机那一刻自动上行一次（`_on_connected_to_server`），
/// 主机收到后 `peer_name_known` 一响；掉线 / 换房时把对应名字擦掉。
///
/// 关联：Main.cs ｜ ChatBox.cs ｜ `docs/模块/聊天与指令.md`
/// </summary>
public partial class ChatService : Node
{
    /// <summary>主机在 Godot 高层多人 API 里的 peer id 恒为 1</summary>
    public const int SERVER_PEER_ID = 1;
    /// <summary>没有用户名时的兜底显示名</summary>
    public const string DEFAULT_NAME = "玩家";
    /// <summary>单条消息的长度上限（防御手滑与超长刷屏）</summary>
    public const int MAX_TEXT_LENGTH = 200;
    /// <summary>历史最多留多少条（界面只显示最近几条，这里只是别无限长）</summary>
    public const int MAX_HISTORY = 100;

    /// <summary>多了一条消息（界面据此追加一行）</summary>
    [Signal]
    public delegate void message_addedEventHandler(Godot.Collections.Dictionary entry);
    /// <summary>本机消息历史被清空（界面据此按空历史重画，把已显示的行一起抹掉）</summary>
    [Signal]
    public delegate void history_clearedEventHandler();
    /// <summary>主机收到了某个客户端的名字（**只在主机侧发**）</summary>
    [Signal]
    public delegate void peer_name_knownEventHandler(int peer_id, string peer_name);

    /// <summary>消息历史（最近的在后）</summary>
    public Godot.Collections.Array<GodotDictionary> history = new();
    /// <summary>主机记下的对端名字：{peer_id = 名字}</summary>
    public GodotDictionary peer_names = new();

    /// <summary>消息拦截器（指令类模组登记；签名 `bool handler(string text)`，true = 这条已被吃掉）</summary>
    private readonly List<Callable> _interceptors = new();
    /// <summary>MultiplayerApi 的四个信号只接一次（节点重进树时别叠加监听）</summary>
    private bool _multiplayer_connected;

    public override void _Ready()
    {
        var mp = Multiplayer;
        if (mp == null || _multiplayer_connected)
        {
            return;
        }
        _multiplayer_connected = true;
        mp.ConnectedToServer += _on_connected_to_server;
        mp.PeerConnected += _on_peer_connected;
        mp.PeerDisconnected += _on_peer_disconnected;
        mp.ServerDisconnected += _on_server_disconnected;
    }

    //region 查询

    /// <summary>本机显示名：就是当前登录用户的名字（没有账号时用兜底名）</summary>
    public string local_name()
    {
        var manager = UserManager.Instance;
        if (manager == null)
        {
            return DEFAULT_NAME;
        }
        var player_name = manager.get_current_user_name().StripEdges();
        if (player_name.Length == 0)
        {
            return DEFAULT_NAME;
        }
        return player_name;
    }

    /// <summary>
    /// 现在能不能把消息发给**别人**
    ///
    /// · 没设 peer（单机）= 不能
    /// · 主机：房里得真的有人（自己一个人开房 = 消息只给自己看）
    /// · 客户端：得已经连上主机（还在「连接中」时发的那些只落在本地）
    /// </summary>
    public bool is_online()
    {
        var mp = Multiplayer;
        if (mp == null || mp.MultiplayerPeer == null)
        {
            return false;
        }
        if (mp.IsServer())
        {
            return mp.GetPeers().Length > 0;
        }
        return mp.MultiplayerPeer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected;
    }

    /// <summary>某个 peer 报上来的名字（主机问自己 = 本地名，没报过 = 空串）</summary>
    public string peer_name(int peer_id)
    {
        if (peer_id == SERVER_PEER_ID && Multiplayer != null && Multiplayer.IsServer())
        {
            return local_name();
        }
        return peer_names.ContainsKey(peer_id) ? peer_names[peer_id].AsString() : "";
    }

    /// <summary>一条消息渲染成界面上的那行字：玩家消息带 `&lt;名字&gt;`，系统消息只有正文</summary>
    public static string format_entry(GodotDictionary entry)
    {
        var text = entry.ContainsKey("text") ? entry["text"].AsString() : "";
        if (entry.ContainsKey("system") && entry["system"].AsBool())
        {
            return text;
        }
        var sender = entry.ContainsKey("name") ? entry["name"].AsString() : "";
        if (sender.Length == 0)
        {
            return text;
        }
        return $"<{sender}> {text}";
    }

    //endregion

    //region 消息拦截（指令类模组用）

    /// <summary>
    /// 登记一个拦截器（签名 `bool handler(string text)`）：玩家回车要发出去的那条消息先过它，
    /// 返回 true = 这条**不再是聊天**（不进历史、不上行、不广播），由拦截器自己处理。
    ///
    /// 指令模组（`mods/command/`）就挂在它上面：`/sun 500` 这类以斜杠开头的消息被吃掉执行。
    /// 普通聊天不会被影响（拦截器自己判前缀）。
    /// </summary>
    public void register_interceptor(Callable handler)
    {
        if (!_is_valid_callable(handler) || _interceptors.Contains(handler))
        {
            return;
        }
        _interceptors.Add(handler);
    }

    /// <summary>撤掉一个拦截器（模组卸载时调）</summary>
    public void unregister_interceptor(Callable handler)
    {
        _interceptors.Remove(handler);
    }

    /// <summary>把一条消息交给拦截器：任意一个返回 true 就算吃掉（后面的不再看）</summary>
    private bool _try_interceptors(string clean)
    {
        if (_interceptors.Count == 0)
        {
            return false;
        }
        foreach (var handler in _interceptors)
        {
            if (!_is_valid_callable(handler))
            {
                continue;
            }
            if (handler.Call(clean).AsBool())
            {
                return true;
            }
        }
        return false;
    }

    //endregion

    //region 发送

    /// <summary>
    /// 发一条**玩家消息**（界面回车走这里）：单机就地显示；联机上行给主机再广播回来
    ///
    /// 先过一遍拦截器：那条被吃掉时不进聊天（指令模组的 `/xxx` 走这里）。
    /// </summary>
    public void submit(string text)
    {
        var clean = _sanitize(text);
        if (clean.Length == 0)
        {
            return;
        }
        if (_try_interceptors(clean))
        {
            return;
        }
        var sender = _sanitize_name(local_name());
        if (!is_online())
        {
            _append_named(sender, clean, _local_peer_id());
            return;
        }
        if (Multiplayer.IsServer())
        {
            _append_named(sender, clean, SERVER_PEER_ID);
            Rpc("_rpc_chat", sender, clean);
            return;
        }
        // 客户端**不本地回显**：等主机转发回来那一条（顺序与全屋一致，也不会重复）
        RpcId(SERVER_PEER_ID, "_rpc_chat", sender, clean);
    }

    /// <summary>
    /// 发一条**系统消息**（黄色、没有名字）
    ///
    /// 主机：本地显示 + 广播给全屋；客户端：上行给主机，由主机显示并广播回来
    /// （系统消息以主机为准，客户端不自己抢着播）。
    /// </summary>
    public void send_system(string text)
    {
        var clean = _sanitize(text);
        if (clean.Length == 0)
        {
            return;
        }
        if (!is_online())
        {
            _append_system(clean);
            return;
        }
        if (Multiplayer.IsServer())
        {
            _append_system(clean);
            Rpc("_rpc_system", clean);
            return;
        }
        RpcId(SERVER_PEER_ID, "_rpc_system", clean);
    }

    //endregion

    //region 清空

    /// <summary>
    /// 清掉**本机**消息历史，返回清掉几条；聊天框接 `history_cleared` 把已画的行也抹掉
    ///
    /// ★ 为什么只清本机、不走 RPC：清屏是纯界面动作，各端的聊天框是各自的窗口，
    ///   不该由一台机器替别人清掉记录（指令模组的 `/cls` 因此也允许客户端清自己那块屏）。
    ///   只动历史与界面，不动 `peer_names` / 连接状态。
    /// </summary>
    public int clear_history()
    {
        var count = history.Count;
        history.Clear();
        EmitSignal(SignalName.history_cleared);
        return count;
    }

    //endregion

    //region RPC

    // ★ C# 脚本里 `_rpc_*` 必须是 public：Godot 只把 public 方法登记进脚本方法表，
    //   private 方法 `Rpc()` / `RpcId()` 找不到（源版 GDScript 的私有方法照样能被 RPC 调到）。

    /// <summary>客户端 ⇒ 主机 ⇒ 全屋：一条玩家消息</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _rpc_chat(string sender_name, string text)
    {
        var clean = _sanitize(text);
        if (clean.Length == 0)
        {
            return;
        }
        var sender = _sanitize_name(sender_name);
        var peer_id = Multiplayer.GetRemoteSenderId();
        if (Multiplayer.IsServer())
        {
            _append_named(sender, clean, peer_id);
            // 主机转发给**所有人**（含发起者：它自己那条回显就靠这一下）
            Rpc("_rpc_chat", sender, clean);
            return;
        }
        _append_named(sender, clean, peer_id);
    }

    /// <summary>客户端 ⇒ 主机 ⇒ 全屋：一条系统消息</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _rpc_system(string text)
    {
        var clean = _sanitize(text);
        if (clean.Length == 0)
        {
            return;
        }
        if (Multiplayer.IsServer())
        {
            _append_system(clean);
            Rpc("_rpc_system", clean);
            return;
        }
        _append_system(clean);
    }

    /// <summary>客户端连上主机：把自己的名字报上去</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _rpc_register_name(string peer_name_text)
    {
        if (!Multiplayer.IsServer())
        {
            return;
        }
        var peer_id = Multiplayer.GetRemoteSenderId();
        if (peer_id <= 0)
        {
            return;
        }
        var clean = _sanitize_name(peer_name_text);
        // 同一个名字不重复报（重连 / 重复上行都只播一次）
        if (peer_names.ContainsKey(peer_id) && peer_names[peer_id].AsString() == clean)
        {
            return;
        }
        peer_names[peer_id] = clean;
        EmitSignal(SignalName.peer_name_known, peer_id, clean);
    }

    //endregion

    //region 内部

    private void _on_connected_to_server()
    {
        RpcId(SERVER_PEER_ID, "_rpc_register_name", local_name());
    }

    /// <summary>
    /// 有人连上来：这个 id 上**残留的旧名字**先作废（等他自己重新报一次）
    ///
    /// 为什么会有残留：主机关房 / 重开房间时 peer id 会被重新分配，不清的话
    /// 新来的人会顶着上一轮某个人的名字被播「加入了游戏」。
    /// </summary>
    private void _on_peer_connected(long peer_id)
    {
        if (Multiplayer.IsServer())
        {
            peer_names.Remove(peer_id);
        }
    }

    private void _on_peer_disconnected(long peer_id)
    {
        peer_names.Remove(peer_id);
    }

    private void _on_server_disconnected()
    {
        // 主机没了：记过的名字一律作废（下次连的是另一间房）
        peer_names.Clear();
    }

    private void _append_named(string sender_name, string text, int peer_id)
    {
        _append(new GodotDictionary
        {
            { "name", sender_name },
            { "text", text },
            { "system", false },
            { "peer_id", peer_id },
        });
    }

    private void _append_system(string text)
    {
        _append(new GodotDictionary
        {
            { "name", "" },
            { "text", text },
            { "system", true },
            { "peer_id", 0 },
        });
    }

    private void _append(GodotDictionary entry)
    {
        history.Add(entry);
        while (history.Count > MAX_HISTORY)
        {
            history.RemoveAt(0);
        }
        EmitSignal(SignalName.message_added, entry);
    }

    private int _local_peer_id()
    {
        var mp = Multiplayer;
        if (mp == null || mp.MultiplayerPeer == null)
        {
            return 0;
        }
        return mp.GetUniqueId();
    }

    /// <summary>去掉换行 / 首尾空白，并夹到长度上限（打字时贴进来一整段也不会把界面撑爆）</summary>
    private static string _sanitize(string text)
    {
        var clean = text.Replace("\n", " ").Replace("\r", " ").StripEdges();
        if (clean.Length > MAX_TEXT_LENGTH)
        {
            clean = clean.Substring(0, MAX_TEXT_LENGTH);
        }
        return clean;
    }

    /// <summary>名字同样要清洗（它会被渲染进 `&lt;...&gt;` 里）</summary>
    private static string _sanitize_name(string raw)
    {
        var clean = raw.Replace("\n", " ").Replace("\r", " ").StripEdges();
        if (clean.Length > 24)
        {
            clean = clean.Substring(0, 24);
        }
        if (clean.Length == 0)
        {
            return DEFAULT_NAME;
        }
        return clean;
    }

    /// <summary>
    /// 对应 GDScript 的 `callable.is_valid()`。4.7 的 C# `Callable` 没有 `IsValid()`：
    /// 绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`，两者都空就是无效。
    /// </summary>
    private static bool _is_valid_callable(Callable callable)
    {
        return callable.Delegate != null || callable.Target != null;
    }

    //endregion
}
