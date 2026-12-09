using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz.Mods.Netplay;

/// <summary>
/// 联机房间：一台房主 + 若干客户端，走 Godot 自带的高层多人（`ENetMultiplayerPeer`）
///
/// 移植自 `../Dream/mods_builtin/netplay/netplay_session.gd`（房间层那一半；状态 / 战斗同步
/// 是别的脚本，见 `docs/模块/联机.md` 的「还没接上的」）。
///
/// 职责（只有三件）：
///   1. **连接**：开房 / 加入 / 退出 / 掉线收尾，暴露 <see cref="E_State"/> 与延迟；
///   2. **跟随进关**：房主把「这一局的进关参数包」原样广播，客户端收到就进同一关；
///      房主离开 / 关房，客户端跟着退出去；
///   3. **指令通道**：`send_command()` / `command_received` —— 卡槽、阳光、掉落这些
///      操作以后按 <see cref="NetplayCommand"/> 的格式走这条通道（当前还没有发送方）。
///
/// 约定：
///   · 本节点挂在 `/root/NetplaySession`（两端路径必须一致，RPC 才认得），由模组
///     `on_load()` 造、`on_unload()` 回收 —— 不放进 `ModLoader` 下面，是为了让路径短且稳定；
///   · 房主是 peer id 1（ENet server）；客户端一律 `RpcId(1, ...)` 找房主；
///   · 所有进来的人只有**房主**有权威：客户端不自己进关（进关闸门在 `BattleLauncher`），
///     也不能执行指令（`/room` 之外的东西由指令模组自己挡）。
///
/// 关联：Main.cs ｜ NetplayCommand.cs ｜ `docs/模块/联机.md`
/// </summary>
public partial class NetplaySession : Node
{
    /// <summary>对一个房间里的两种身份（房主 / 客户端）</summary>
    public enum E_Role
    {
        /// <summary>没联机</summary>
        NONE = 0,
        /// <summary>房主（世界在这台机器上）</summary>
        HOST = 1,
        /// <summary>客户端（跟着房主的房间走）</summary>
        CLIENT = 2,
    }

    /// <summary>连接状态（与 Dream 同口径，顺序别改）</summary>
    public enum E_State
    {
        /// <summary>单机</summary>
        IDLE = 0,
        /// <summary>房主已开房（还没人来也能玩）</summary>
        HOSTING = 1,
        /// <summary>正在连房主</summary>
        JOINING = 2,
        /// <summary>已经在房间里</summary>
        JOINED = 3,
    }

    /// <summary>默认端口（模组设置页的输入框留空时用它）</summary>
    public const int DEFAULT_PORT = 8912;
    /// <summary>节点名 / 路径：挂在 `/root/NetplaySession`（两端一致，RPC 才认得）</summary>
    public const string NODE_NAME = "NetplaySession";
    /// <summary>一个房间最多几个人（房主以外）</summary>
    public const int MAX_CLIENTS = 7;
    /// <summary>心跳间隔：顺带量延迟，也是「对面还活着」的唯一判据</summary>
    public const int HEARTBEAT_INTERVAL_MSEC = 1000;
    /// <summary>连不上多久算超时（秒表在 `_Process` 里走）</summary>
    public const int CONNECTION_TIMEOUT_MSEC = 8000;
    /// <summary>一次选卡最多报几张（挡住脏数据把卡槽撑爆；本体卡槽上限 10）</summary>
    public const int MAX_SELECTION = 10;

    /// <summary>状态变了（`int`，取 <see cref="E_State"/>）</summary>
    [Signal]
    public delegate void state_changedEventHandler(int state);
    /// <summary>有人进房（`int` = peer id；房主自己不算）</summary>
    [Signal]
    public delegate void peer_joinedEventHandler(int peer_id);
    /// <summary>有人离房</summary>
    [Signal]
    public delegate void peer_leftEventHandler(int peer_id);
    /// <summary>收到一条指令（`int` = 发送者，`Dictionary` = <see cref="NetplayCommand"/> 的形状）</summary>
    [Signal]
    public delegate void command_receivedEventHandler(int peer_id, GodotDictionary command);
    /// <summary>房主下发的实体动画状态（客户端据此覆盖本端画面）</summary>
    [Signal]
    public delegate void anim_state_receivedEventHandler(GodotDictionary payload);
    /// <summary>房主下发的整份战场快照（客户端据此把僵尸 / 阳光 / 卡槽对齐）</summary>
    [Signal]
    public delegate void snapshot_receivedEventHandler(GodotDictionary payload);
    /// <summary>房主说「进这一关」（payload = 进关参数包，`BattleLauncher.enter` 直接能吃）</summary>
    [Signal]
    public delegate void level_enter_requestedEventHandler(GodotDictionary entry);
    /// <summary>房主说「离开本关」</summary>
    [Signal]
    public delegate void level_leave_requestedEventHandler();
    /// <summary>某个客户端自己退了本关（房主据此把他在准备名单里划掉，阶段二才用）</summary>
    [Signal]
    public delegate void peer_level_leftEventHandler(int peer_id);
    /// <summary>房间没了（房主关房 / 连接断了）：客户端据此退回主菜单</summary>
    [Signal]
    public delegate void room_closedEventHandler();
    /// <summary>结算结果（`string` = 赢家名，`bool` = 是不是赢了）</summary>
    [Signal]
    public delegate void level_result_receivedEventHandler(string winner, bool success);
    /// <summary>延迟变了（毫秒；0 = 还没量到）</summary>
    [Signal]
    public delegate void latency_changedEventHandler(int msec);
    /// <summary>一行给人看的消息（设置页那行状态 + 日志都收）</summary>
    [Signal]
    public delegate void log_lineEventHandler(string text);
    /// <summary>选卡阶段某人点了 / 取消了「准备」</summary>
    [Signal]
    public delegate void ready_state_changedEventHandler(int peer_id, bool is_ready);
    /// <summary>房主喊了开始（客户端：替本机按一下「一起摇滚」）</summary>
    [Signal]
    public delegate void choose_card_start_requestedEventHandler();
    /// <summary>某人的选卡报上来了（房主转发给全房，客户端只在有变化时收）</summary>
    [Signal]
    public delegate void selection_receivedEventHandler(int peer_id, GodotArray selections);
    /// <summary>房主下发了卡槽分块方案 / 合并卡表</summary>
    [Signal]
    public delegate void slot_layout_receivedEventHandler(GodotDictionary layout);

    /// <summary>本机身份</summary>
    private E_Role _role = E_Role.NONE;
    /// <summary>连接状态</summary>
    private E_State _state = E_State.IDLE;
    /// <summary>本机 peer id（房主 = 1）</summary>
    private int _local_peer_id;
    /// <summary>房主的地址（客户端填的）/ 端口</summary>
    private string _address = "";
    private int _port = DEFAULT_PORT;
    /// <summary>本机玩家名（进房时报给房主；用用户名，没有就「玩家」）</summary>
    private string _local_name = "玩家";
    /// <summary>peer id → 名字（房主记客户端报的，客户端靠聊天模组广播知道别人叫什么）</summary>
    private readonly Dictionary<int, string> _peer_names = new();
    /// <summary>peer id → 延迟（毫秒）：房主量所有客户端，客户端只知道自己到房主那条</summary>
    private readonly Dictionary<int, int> _peer_latency = new();
    /// <summary>自己退过本关的客户端（准备名单用，阶段二）</summary>
    private readonly HashSet<int> _level_left_peers = new();
    /// <summary>房主当前那一关的进关参数包（新人进来要补一份；空 = 房主不在关里）</summary>
    private GodotDictionary _room_level_key = new();
    /// <summary>本机最近一次量到的延迟（UI 用）</summary>
    private int _latency_msec;
    /// <summary>连接超时的秒表（只在 <see cref="E_State.JOINING"/> 里走）</summary>
    private double _timeout_accum;
    /// <summary>心跳节拍</summary>
    private double _heartbeat_accum;
    /// <summary>多人信令是否已接（接 / 摘要成对，重复接会一条消息进两次）</summary>
    private bool _peer_signals_attached;
    /// <summary>`close()` 重入保护（关的过程中还会收到信号）</summary>
    private bool _closing;
    /// <summary>房主关房：通知已排进 RPC 队列，等一拍再真断（见 <see cref="shutdown"/>）</summary>
    private bool _shutdown_pending;
    /// <summary>等断的秒表</summary>
    private double _shutdown_accum;

    /// <summary>房主定的本房随机种子（空 = 每关现摇一颗；写进进关参数 `battle_seed`）</summary>
    private string _room_seed = "";
    /// <summary>选卡阶段：谁已经点了「准备」（peer_id → 准备好了没有）</summary>
    private readonly Dictionary<int, bool> _ready_peers = new();
    /// <summary>选卡阶段：各人报上来的选卡（peer_id → Array[StringName]）</summary>
    private readonly Dictionary<int, GodotArray> _selections = new();
    /// <summary>房主下发 / 客户端存着的卡槽分块方案（`{plan, ranges, cards}`）</summary>
    private GodotDictionary _slot_layout = new();

    /// <summary>自己是不是房主</summary>
    public bool is_host()
    {
        return _role == E_Role.HOST;
    }

    /// <summary>自己是不是客户端</summary>
    public bool is_client()
    {
        return _role == E_Role.CLIENT;
    }

    /// <summary>当前状态</summary>
    public E_State get_state()
    {
        return _state;
    }

    /// <summary>当前身份</summary>
    public E_Role get_role()
    {
        return _role;
    }

    /// <summary>是不是「在房间里」（房主开好房也算：他自己先玩）</summary>
    public bool is_linked()
    {
        return _state == E_State.HOSTING || _state == E_State.JOINED;
    }

    /// <summary>本机到房主的延迟（毫秒；0 = 还没量到）</summary>
    public int get_latency()
    {
        return _latency_msec;
    }

    /// <summary>本机用的端口（房主：开房端口；客户端：房主端口）</summary>
    public int get_port()
    {
        return _port;
    }

    /// <summary>房主地址（房主自己为空）</summary>
    public string get_address()
    {
        return _address;
    }

    /// <summary>房间里现在几个人（含自己）</summary>
    public int get_peer_count()
    {
        var api = multiplayer_api();
        if (!is_linked() || api == null)
        {
            return 0;
        }
        return api.GetPeers().Length + 1;
    }

    /// <summary>本机 peer id（房主 = 1；没联机 = 0）</summary>
    public int get_local_peer_id()
    {
        return is_linked() ? _local_peer_id : 0;
    }

    /// <summary>某个 peer 的名字（没报过 = `玩家 {id}`）</summary>
    public string get_peer_name(int peer_id)
    {
        return _peer_names.TryGetValue(peer_id, out var name) ? name : $"玩家 {peer_id}";
    }

    /// <summary>房里所有人（含自己，按 peer id 升序）；没联机 = 空（UI 玩家列表用）</summary>
    public GodotArray peer_ids()
    {
        var ids = new GodotArray();
        var api = multiplayer_api();
        if (!is_linked() || api == null)
        {
            return ids;
        }
        ids.Add(_local_peer_id);
        foreach (var raw in api.GetPeers())
        {
            ids.Add((int)raw);
        }
        ids.Sort();
        return ids;
    }

    /// <summary>
    /// 某个 peer 的延迟（毫秒；0 = 还没量到 / 不知道）
    ///
    /// 房主量得到所有客户端；客户端只知道自己那条（房主那条 = 自己的往返），别人的没有。
    /// </summary>
    public int get_peer_latency(int peer_id)
    {
        if (peer_id == _local_peer_id)
        {
            return _latency_msec;
        }
        return _peer_latency.TryGetValue(peer_id, out var msec) ? msec : 0;
    }

    /// <summary>房间这一局在打哪一关（房主不在关里 = 空字典）</summary>
    public GodotDictionary get_room_level_key()
    {
        return _room_level_key;
    }

    /// <summary>
    /// 房主：给本房定一颗随机种子（空 = 每关现摇）
    ///
    /// 种子写进进关参数 `battle_seed`：出怪 / 天上的阳光 / 掉落都从这一颗起算，
    /// 两端同一颗 ⇒ 同一个种子能复现同一条时间线（见 `docs/模块/联机.md`「可设种子」）。
    /// </summary>
    public void set_room_seed(string seed)
    {
        if (!is_host())
        {
            return;
        }
        _room_seed = (seed ?? "").Trim();
        _log(_room_seed.Length == 0 ? "种子已清空（每关现摇）" : $"种子已设为 {_room_seed}");
    }

    /// <summary>房主给本房定的种子（空 = 每关现摇）</summary>
    public string get_room_seed()
    {
        return _room_seed;
    }

    /// <summary>
    /// 本局的种子：房主定过就用它，没定就现摇一颗 —— 写进进关参数包，客户端照收
    /// </summary>
    public string resolve_battle_seed()
    {
        if (_room_seed.Length > 0 && ulong.TryParse(_room_seed, out var configured) && configured != 0)
        {
            return _room_seed;
        }
        return ((ulong)GD.Randi()).ToString();
    }

    /// <summary>选卡阶段：本机点「准备」/ 取消（房主自己也记一份，客户端报给房主）</summary>
    public void declare_ready(bool is_ready)
    {
        if (!is_linked())
        {
            return;
        }
        _ready_peers[_local_peer_id] = is_ready;
        if (is_client())
        {
            RpcId(1, nameof(_on_ready), is_ready);
        }
        else
        {
            Rpc(nameof(_on_ready_state), _local_peer_id, is_ready);
        }
    }

    /// <summary>进关 / 换关时清空准备名单（「准备」只对本场选卡有效）</summary>
    public void clear_ready()
    {
        _ready_peers.Clear();
        _selections.Clear();
        _slot_layout = new GodotDictionary();
    }

    /// <summary>某个人准备好了没有</summary>
    public bool is_ready(int peer_id)
    {
        return _ready_peers.TryGetValue(peer_id, out var ready) && ready;
    }

    /// <summary>本机准备好了没有</summary>
    public bool is_local_ready()
    {
        return is_ready(_local_peer_id);
    }

    /// <summary>准备名单（`{peer_id = bool}`，房主 / 客户端各存一份同口径）</summary>
    public GodotDictionary get_ready_peers()
    {
        var out_map = new GodotDictionary();
        foreach (var pair in _ready_peers)
        {
            out_map[pair.Key] = pair.Value;
        }
        return out_map;
    }

    /// <summary>
    /// 还在这一局里的**别人**（按 peer id 升序）：自己退过本关的人不算
    ///
    /// 房主用它等「所有人都准备好」；把已经退关的人算进去，那一颗「开始」就永远按不动。
    /// </summary>
    public GodotArray waiting_peer_ids()
    {
        var ids = new GodotArray();
        var api = multiplayer_api();
        if (!is_linked() || api == null)
        {
            return ids;
        }
        foreach (var raw in api.GetPeers())
        {
            var peer_id = (int)raw;
            if (peer_id == _local_peer_id || _level_left_peers.Contains(peer_id))
            {
                continue;
            }
            ids.Add(peer_id);
        }
        return ids;
    }

    /// <summary>房主：喊开始（客户端收到就是「替本机按下一起摇滚」）</summary>
    public void request_choose_card_start()
    {
        if (!is_host() || !is_linked())
        {
            return;
        }
        Rpc(nameof(_on_choose_card_start));
    }

    /// <summary>客户端：把本机选卡报给房主（房主转发给全房；全量，丢包也不拆歪）</summary>
    public bool send_selection(GodotArray selections)
    {
        if (!is_linked() || !is_client() || selections == null)
        {
            return false;
        }
        RpcId(1, nameof(_on_selection), _sanitize_selection(selections));
        return true;
    }

    /// <summary>房主：把自己的选卡广播给客户端（选卡界面里「他挑走了哪几张」）</summary>
    public bool send_own_selection(GodotArray selections)
    {
        if (!is_host() || !is_linked() || selections == null)
        {
            return false;
        }
        Rpc(nameof(_on_selection_of), _local_peer_id, _sanitize_selection(selections));
        return true;
    }

    /// <summary>房主：把卡槽分块方案 + 合并卡表下发给全房</summary>
    public bool send_slot_layout(GodotDictionary layout)
    {
        if (!is_host() || !is_linked() || layout == null || layout.Count == 0)
        {
            return false;
        }
        Rpc(nameof(_on_slot_layout), layout);
        return true;
    }

    /// <summary>房主下发的分块方案（客户端存着；没收过是空字典）</summary>
    public GodotDictionary get_slot_layout()
    {
        return _slot_layout;
    }

    /// <summary>选卡表只收「植物 id 字符串」，顺带掐掉超长 / 脏项</summary>
    private static GodotArray _sanitize_selection(GodotArray selections)
    {
        var clean = new GodotArray();
        if (selections == null)
        {
            return clean;
        }
        foreach (var raw in selections)
        {
            if (clean.Count >= MAX_SELECTION)
            {
                break;
            }
            var id = new StringName(raw.AsString());
            if (GlobalUtils.is_empty_name(id))
            {
                continue;
            }
            clean.Add(id);
        }
        return clean;
    }

    //region 开 / 连 / 关

    /// <summary>开房：成功返回 true（端口被占 / 权限不足返回 false，原因已进日志）</summary>
    public bool host(int port = DEFAULT_PORT)
    {
        close();
        var api = multiplayer_api();
        if (api == null)
        {
            _log("开房失败：房间节点还没进树（拿不到 Multiplayer）");
            return false;
        }
        var peer = new ENetMultiplayerPeer();
        var err = peer.CreateServer(port, MAX_CLIENTS);
        if (err != Error.Ok)
        {
            _log($"开房失败：端口 {port}（{err}）");
            return false;
        }
        api.MultiplayerPeer = peer;
        _role = E_Role.HOST;
        _address = "";
        _port = port;
        _local_peer_id = api.GetUniqueId();
        _peer_names.Clear();
        _peer_latency.Clear();
        _level_left_peers.Clear();
        _peer_names[_local_peer_id] = _local_name;
        _attach_peer_signals();
        _timeout_accum = 0.0;
        _heartbeat_accum = 0.0;
        _set_state(E_State.HOSTING);
        _log($"房间已开启（端口 {port}，最多 {MAX_CLIENTS + 1} 人）");
        return true;
    }

    /// <summary>加入房间：成功只是「开始连」，连上才算数（<see cref="E_State.JOINED"/>）</summary>
    public bool join(string address, int port = DEFAULT_PORT)
    {
        var target = string.IsNullOrEmpty(address) ? "127.0.0.1" : address.Trim();
        close();
        var api = multiplayer_api();
        if (api == null)
        {
            _log("连接失败：房间节点还没进树（拿不到 Multiplayer）");
            return false;
        }
        var peer = new ENetMultiplayerPeer();
        var err = peer.CreateClient(target, port);
        if (err != Error.Ok)
        {
            _log($"连接失败：{target}:{port}（{err}）");
            return false;
        }
        api.MultiplayerPeer = peer;
        _role = E_Role.CLIENT;
        _address = target;
        _port = port;
        _peer_names.Clear();
        _peer_latency.Clear();
        _level_left_peers.Clear();
        _attach_peer_signals();
        _timeout_accum = 0.0;
        _heartbeat_accum = 0.0;
        _set_state(E_State.JOINING);
        _log($"正在连接 {target}:{port}…");
        return true;
    }

    /// <summary>退出房间 / 关房（幂等：没联机时是空操作）</summary>
    public void close()
    {
        if (_closing)
        {
            return;
        }
        _closing = true;
        _detach_peer_signals();
        // 节点已经出树（`_ExitTree` / 还没进树）时 `Multiplayer` 是空的，别再摸它
        var api = multiplayer_api();
        var peer = api != null ? api.MultiplayerPeer : null;
        if (peer != null)
        {
            peer.Close();
            api.MultiplayerPeer = null;
        }
        var was_linked = is_linked() || _state == E_State.JOINING;
        _role = E_Role.NONE;
        _peer_names.Clear();
        _peer_latency.Clear();
        _level_left_peers.Clear();
        _room_level_key = new GodotDictionary();
        _latency_msec = 0;
        _timeout_accum = 0.0;
        _ready_peers.Clear();
        _selections.Clear();
        _slot_layout = new GodotDictionary();
        _heartbeat_accum = 0.0;
        _closing = false;
        if (was_linked)
        {
            _set_state(E_State.IDLE);
        }
    }

    /// <summary>直接退出（房主关房会先把「房间没了」通知发出去，再关本地）</summary>
    public void shutdown()
    {
        var api = multiplayer_api();
        if (is_host() && api != null && api.GetPeers().Length > 0)
        {
            // RPC 下一帧才真正发出去：先挂一个「等一拍再断」，别让通知死在队列里
            Rpc(nameof(_on_room_closed));
            _shutdown_pending = true;
            _shutdown_accum = 0.0;
            return;
        }
        close();
    }

    //endregion

    //region 进关 / 退关

    /// <summary>房主：把这一关的参数包广播给所有人（客户端收到就进同一关）</summary>
    public void request_enter_level(GodotDictionary entry)
    {
        if (!is_host() || !is_linked() || entry == null || entry.Count == 0)
        {
            return;
        }
        _room_level_key = (GodotDictionary)entry.Duplicate(true);
        // 本局种子跟参数包一起走：房主定过就用它，没定现摇一颗（客户端照收，两端同一条时间线）
        if (!_room_level_key.ContainsKey("battle_seed") || _room_level_key["battle_seed"].AsString().Length == 0)
        {
            _room_level_key["battle_seed"] = resolve_battle_seed();
        }
        clear_ready();
        Rpc(nameof(_on_enter_level), _room_level_key);
    }

    /// <summary>房主：离开本关（客户端跟着回主菜单；房主自己另走退场流程）</summary>
    public void request_leave_level()
    {
        if (!is_host() || !is_linked())
        {
            return;
        }
        _room_level_key = new GodotDictionary();
        Rpc(nameof(_on_leave_level));
    }

    /// <summary>客户端：自己退了本关（房主把他从「这一局」里划掉）</summary>
    public void declare_level_left()
    {
        if (!is_client() || !is_linked())
        {
            return;
        }
        RpcId(1, nameof(_on_report_leave_level), _local_peer_id);
    }

    /// <summary>本局结果（房主广播：谁的进度算数、赢没赢）</summary>
    public void request_result(string winner, bool success)
    {
        if (!is_host() || !is_linked())
        {
            return;
        }
        Rpc(nameof(_on_level_result), winner ?? "", success);
    }

    //endregion

    //region 指令通道

    /// <summary>发一条指令给所有人（客户端 → 房主，房主 → 所有人），返回是否发出去了</summary>
    public bool send_command(GodotDictionary command)
    {
        if (!is_linked() || !NetplayCommand.is_valid(command))
        {
            return false;
        }
        if (is_client())
        {
            RpcId(1, nameof(_on_command), command);
        }
        else
        {
            Rpc(nameof(_on_command), command);
        }
        return true;
    }

    /// <summary>发一条指令给指定 peer（房主回执用；客户端调了无效），返回是否发出去了</summary>
    public bool send_command_to(int peer_id, GodotDictionary command)
    {
        if (!is_linked() || is_client() || !NetplayCommand.is_valid(command))
        {
            return false;
        }
        RpcId(peer_id, nameof(_on_command), command);
        return true;
    }

    /// <summary>房主把实体动画状态下发给所有客户端（客户端调了无效）</summary>
    public bool send_anim_state(GodotDictionary payload)
    {
        if (!is_linked() || is_client() || payload == null)
        {
            return false;
        }
        Rpc(nameof(_on_anim_state), payload);
        return true;
    }

    /// <summary>
    /// 房主把整份战场快照下发给所有客户端（客户端调了无效）
    ///
    /// 与 Dream 不同，这里走 **Reliable**：载荷是字典、规模只在局域网量级，
    /// 丢一份快照的代价（僵尸位置跳/卡槽回跳）比那点带宽更贵。见 `docs/模块/联机.md`。
    /// </summary>
    public bool send_snapshot(GodotDictionary payload)
    {
        if (!is_linked() || is_client() || payload == null || payload.Count == 0)
        {
            return false;
        }
        Rpc(nameof(_on_snapshot), payload);
        return true;
    }

    //endregion

    //region 每帧

    public override void _Process(double delta)
    {
        if (_shutdown_pending)
        {
            _shutdown_accum += delta;
            if (_shutdown_accum >= 0.2)
            {
                _shutdown_pending = false;
                close();
            }
            return;
        }
        if (_state == E_State.JOINING)
        {
            _timeout_accum += delta;
            if (_timeout_accum * 1000.0 >= CONNECTION_TIMEOUT_MSEC)
            {
                _log($"连接超时（{_address}:{_port}）");
                close();
            }
            return;
        }
        if (_state != E_State.HOSTING && _state != E_State.JOINED)
        {
            return;
        }
        _heartbeat_accum += delta;
        if (_heartbeat_accum * 1000.0 < HEARTBEAT_INTERVAL_MSEC)
        {
            return;
        }
        _heartbeat_accum = 0.0;
        _tick_heartbeat();
    }

    //endregion

    //region RPC（两端方法名 / 签名必须一致）

    /// <summary>客户端报「我准备好了 / 我取消了」（房主收到后广播给全房）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_ready(bool is_ready)
    {
        if (!is_host() || !is_linked())
        {
            return;
        }
        var peer_id = Multiplayer.GetRemoteSenderId();
        Rpc(nameof(_on_ready_state), peer_id, is_ready);
    }

    /// <summary>房主广播某人的准备状态（房主自己也发一条，客户端才看得见房主准备好了）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_ready_state(int peer_id, bool is_ready)
    {
        if (!is_linked() || is_host())
        {
            return;
        }
        if (Multiplayer.GetRemoteSenderId() != 1)
        {
            return;
        }
        _ready_peers[peer_id] = is_ready;
        EmitSignal(SignalName.ready_state_changed, peer_id, is_ready);
    }

    /// <summary>房主喊开始：客户端替本机按一下「一起摇滚」</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_choose_card_start()
    {
        if (!is_linked() || is_host())
        {
            return;
        }
        if (Multiplayer.GetRemoteSenderId() != 1)
        {
            return;
        }
        EmitSignal(SignalName.choose_card_start_requested);
    }

    /// <summary>客户端报自己的选卡（房主存一份 + 转发给全房）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_selection(GodotArray selections)
    {
        if (!is_host() || !is_linked())
        {
            return;
        }
        var peer_id = Multiplayer.GetRemoteSenderId();
        var clean = _sanitize_selection(selections);
        _selections[peer_id] = clean;
        Rpc(nameof(_on_selection_of), peer_id, clean);
        EmitSignal(SignalName.selection_received, peer_id, clean);
    }

    /// <summary>房主转发的某人选卡（客户端收；只认 1 号房主）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_selection_of(int peer_id, GodotArray selections)
    {
        if (!is_linked() || is_host())
        {
            return;
        }
        if (Multiplayer.GetRemoteSenderId() != 1)
        {
            return;
        }
        var clean = _sanitize_selection(selections);
        _selections[peer_id] = clean;
        EmitSignal(SignalName.selection_received, peer_id, clean);
    }

    /// <summary>房主下发卡槽分块方案 + 合并卡表（客户端存着，等收工那一刻换卡槽）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_slot_layout(GodotDictionary layout)
    {
        if (!is_linked() || is_host() || layout == null)
        {
            return;
        }
        if (Multiplayer.GetRemoteSenderId() != 1)
        {
            return;
        }
        _slot_layout = (GodotDictionary)layout.Duplicate(true);
        EmitSignal(SignalName.slot_layout_received, _slot_layout);
    }

    /// <summary>客户端报名字（进房第一件事）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_hello(string name)
    {
        if (!is_host())
        {
            return;
        }
        var peer_id = Multiplayer.GetRemoteSenderId();
        var cleaned = (name ?? "").Trim();
        if (cleaned.Length == 0)
        {
            cleaned = $"玩家 {peer_id}";
        }
        _peer_names[peer_id] = cleaned;
        _log($"{cleaned} 加入了房间");
        // 让所有人都知道新人叫什么（不依赖聊天模组）
        Rpc(nameof(_on_peer_name), peer_id, cleaned);
        // 新人也得知道房主叫什么（不然房主退房时只能显示「玩家 1」）
        RpcId(peer_id, nameof(_on_peer_name), _local_peer_id, get_peer_name(_local_peer_id));
        EmitSignal(SignalName.peer_joined, peer_id);
        // 房主正在关里：新人立刻跟上这一关
        if (_room_level_key.Count > 0)
        {
            RpcId(peer_id, nameof(_on_enter_level), _room_level_key);
        }
        // 正在选卡：把分块方案与「谁已经挑了哪几张」补给他（晚进的人不会看到一片空白）
        if (_slot_layout.Count > 0)
        {
            RpcId(peer_id, nameof(_on_slot_layout), _slot_layout);
        }
        foreach (var pair in _selections)
        {
            RpcId(peer_id, nameof(_on_selection_of), pair.Key, pair.Value);
        }
    }

    /// <summary>广播某人叫什么（房主发）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_peer_name(int peer_id, string name)
    {
        if (is_host())
        {
            return;
        }
        _peer_names[peer_id] = name ?? "";
    }

    /// <summary>客户端改名（切用户 / 改档名）：房主更新后广播给全房</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_rename(string name)
    {
        if (!is_host())
        {
            return;
        }
        var peer_id = Multiplayer.GetRemoteSenderId();
        var cleaned = (name ?? "").Trim();
        if (cleaned.Length == 0)
        {
            return;
        }
        _peer_names[peer_id] = cleaned;
        Rpc(nameof(_on_peer_name), peer_id, cleaned);
    }

    /// <summary>客户端刚进来：问房主要一份房间现状（人在哪一关 / 谁已经走了）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_sync_room()
    {
        if (!is_host())
        {
            return;
        }
        var peer_id = Multiplayer.GetRemoteSenderId();
        var left = new Godot.Collections.Array<int>();
        foreach (var id in _level_left_peers)
        {
            left.Add(id);
        }
        RpcId(peer_id, nameof(_on_room_state), _room_level_key, left);
    }

    /// <summary>房主回的现状</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_room_state(GodotDictionary level_key, Godot.Collections.Array<int> left_peers)
    {
        if (is_host())
        {
            return;
        }
        _room_level_key = (GodotDictionary)level_key.Duplicate(true);
        _level_left_peers.Clear();
        foreach (var peer_id in left_peers)
        {
            _level_left_peers.Add(peer_id);
        }
        if (_room_level_key.Count > 0)
        {
            EmitSignal(SignalName.level_enter_requested, _room_level_key);
        }
    }

    /// <summary>房主广播「进这一关」</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_enter_level(GodotDictionary entry)
    {
        if (is_host())
        {
            return;
        }
        if (entry == null || entry.Count == 0)
        {
            return;
        }
        _room_level_key = (GodotDictionary)entry.Duplicate(true);
        // 换关：上一场的准备名单 / 选卡 / 分块方案一律作废（分块方案由房主随后重发）
        clear_ready();
        EmitSignal(SignalName.level_enter_requested, _room_level_key);
    }

    /// <summary>房主广播「离开本关」</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_leave_level()
    {
        if (is_host())
        {
            return;
        }
        _room_level_key = new GodotDictionary();
        EmitSignal(SignalName.level_leave_requested);
    }

    /// <summary>客户端自报「我退了这一关」</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_report_leave_level(int peer_id)
    {
        if (!is_host())
        {
            return;
        }
        _level_left_peers.Add(peer_id);
        EmitSignal(SignalName.peer_level_left, peer_id);
    }

    /// <summary>房主广播本局结果</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_level_result(string winner, bool success)
    {
        if (is_host())
        {
            return;
        }
        EmitSignal(SignalName.level_result_received, winner ?? "", success);
    }

    /// <summary>房主关房：客户端收尾（本地连接随后由 `server_disconnected` / `close()` 断）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_room_closed()
    {
        if (is_host())
        {
            return;
        }
        _log("房主关闭了房间");
        EmitSignal(SignalName.room_closed);
    }

    /// <summary>一条指令（客户端 → 房主 / 房主 → 所有人）；脏数据在这里挡掉</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_command(GodotDictionary command)
    {
        if (!is_linked() || !NetplayCommand.is_valid(command))
        {
            Log.Warn($"[netplay] 丢掉一条不合法的指令（来自 {Multiplayer.GetRemoteSenderId()}）");
            return;
        }
        var sender = Multiplayer.GetRemoteSenderId();
        // 客户端只认房主下发的，别的客户端不能直接指挥它
        if (is_client() && sender != 1)
        {
            return;
        }
        EmitSignal(SignalName.command_received, sender, command);
    }

    /// <summary>房主下发的实体动画状态（客户端收；房主自己收不到）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_anim_state(GodotDictionary payload)
    {
        if (!is_linked() || !is_client() || payload == null)
        {
            return;
        }
        if (Multiplayer.GetRemoteSenderId() != 1)
        {
            return;
        }
        EmitSignal(SignalName.anim_state_received, payload);
    }

    /// <summary>房主下发的战场快照（客户端收；只认房主 1 号）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    public void _on_snapshot(GodotDictionary payload)
    {
        if (!is_linked() || !is_client() || payload == null)
        {
            return;
        }
        if (Multiplayer.GetRemoteSenderId() != 1)
        {
            return;
        }
        EmitSignal(SignalName.snapshot_received, payload);
    }

    /// <summary>
    /// 心跳：谁收到都原样回显给发包方（房主 ↔ 客户端都量自己那一趟）
    /// token = 发包方发车时的毫秒；回显时只改「谁发的」这个参数，token 不动 ——
    /// 这样双方都能用 `now - token` 算出**自己这一趟**的 RTT。
    /// </summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
    public void _on_heartbeat(long token)
    {
        if (!is_linked())
        {
            return;
        }
        var sender = Multiplayer.GetRemoteSenderId();
        if (is_client())
        {
            RpcId(1, nameof(_on_heartbeat_reply), token, _local_peer_id);
        }
        else
        {
            RpcId(sender, nameof(_on_heartbeat_reply), token, (int)sender);
        }
    }

    /// <summary>心跳回显：收到就量 RTT（房主记到 peer 表里取最慢，客户端记自己那条）</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
    public void _on_heartbeat_reply(long token, int peer_id)
    {
        if (!is_linked())
        {
            return;
        }
        var rtt = (int)System.Math.Max(0L, (long)Time.GetTicksMsec() - token);
        if (is_host())
        {
            _peer_latency[peer_id] = rtt;
            _refresh_latency();
            return;
        }
        _latency_msec = rtt;
        EmitSignal(SignalName.latency_changed, _latency_msec);
    }

    //endregion

    //region 信令

    /// <summary>接上 `Multiplayer` 的五个信令（只接一次；`close()` 里摘）</summary>
    private void _attach_peer_signals()
    {
        if (_peer_signals_attached)
        {
            return;
        }
        var api = multiplayer_api();
        if (api == null)
        {
            return;
        }
        _peer_signals_attached = true;
        api.PeerConnected += _on_peer_connected;
        api.PeerDisconnected += _on_peer_disconnected;
        api.ConnectedToServer += _on_connected_to_server;
        api.ConnectionFailed += _on_connection_failed;
        api.ServerDisconnected += _on_server_disconnected;
    }

    private void _detach_peer_signals()
    {
        if (!_peer_signals_attached)
        {
            return;
        }
        _peer_signals_attached = false;
        var api = multiplayer_api();
        if (api == null)
        {
            // 已经出树了：api 跟着树一起走，里面的委托不用手工摘
            return;
        }
        api.PeerConnected -= _on_peer_connected;
        api.PeerDisconnected -= _on_peer_disconnected;
        api.ConnectedToServer -= _on_connected_to_server;
        api.ConnectionFailed -= _on_connection_failed;
        api.ServerDisconnected -= _on_server_disconnected;
    }

    private void _on_peer_connected(long id)
    {
        if (!is_host() || _closing)
        {
            return;
        }
        // 名字等客户端 `_on_hello` 报过来再算「进房」，这里只记一条
        Log.Info($"[netplay] 连接建立：peer {id}");
    }

    private void _on_peer_disconnected(long id)
    {
        if (_closing)
        {
            return;
        }
        var peer_id = (int)id;
        // 先报再删：`peer_left` 的接收方还要按 id 取名字（删完就只能显示「玩家 N」了）
        _log($"{get_peer_name(peer_id)} 离开了房间");
        EmitSignal(SignalName.peer_left, peer_id);
        _peer_names.Remove(peer_id);
        _peer_latency.Remove(peer_id);
        _level_left_peers.Remove(peer_id);
    }

    private void _on_connected_to_server()
    {
        if (!is_client() || _closing)
        {
            return;
        }
        _local_peer_id = Multiplayer.GetUniqueId();
        _timeout_accum = 0.0;
        _set_state(E_State.JOINED);
        _log($"已加入 {_address}:{_port}（我是 peer {_local_peer_id}）");
        RpcId(1, nameof(_on_hello), _local_name);
        RpcId(1, nameof(_on_sync_room));
    }

    private void _on_connection_failed()
    {
        if (!is_client() || _closing)
        {
            return;
        }
        _log($"连不上 {_address}:{_port}（房主没开房 / 端口不通）");
        close();
    }

    private void _on_server_disconnected()
    {
        if (!is_client() || _closing)
        {
            return;
        }
        // 房主没走 `_on_room_closed` 就断了（崩了 / 拔网线）：也要把客户端退出去
        _log("与房主的连接断开了");
        close();
        EmitSignal(SignalName.room_closed);
    }

    //endregion

    //region 内部

    /// <summary>
    /// 本节点用的 `MultiplayerApi`；**不在树里返回 null**
    ///
    /// `Node.Multiplayer` 在节点出树（`_ExitTree` / 还没进树）时是空引用，直接摸会 NRE ——
    /// `close()` 是这几条路径的公共收尾，所以统一从这里取。
    /// </summary>
    private MultiplayerApi multiplayer_api()
    {
        return IsInsideTree() ? Multiplayer : null;
    }

    private void _tick_heartbeat()
    {
        var now = (long)Time.GetTicksMsec();
        if (is_host())
        {
            var api = multiplayer_api();
            if (api == null || api.GetPeers().Length == 0)
            {
                return;
            }
            Rpc(nameof(_on_heartbeat), now);
        }
        else if (is_client())
        {
            RpcId(1, nameof(_on_heartbeat), now);
        }
    }

    private void _refresh_latency()
    {
        var worst = 0;
        foreach (var value in _peer_latency.Values)
        {
            worst = System.Math.Max(worst, value);
        }
        if (worst == _latency_msec)
        {
            return;
        }
        _latency_msec = worst;
        EmitSignal(SignalName.latency_changed, _latency_msec);
    }

    private void _set_state(E_State state)
    {
        if (_state == state)
        {
            return;
        }
        _state = state;
        EmitSignal(SignalName.state_changed, (int)_state);
    }

    private void _log(string text)
    {
        Log.Info($"[netplay] {text}");
        EmitSignal(SignalName.log_line, text);
    }

    private string _local_name_value()
    {
        var name = UserManager.Instance != null ? UserManager.Instance.get_current_user_name() : "";
        return string.IsNullOrEmpty(name) ? "玩家" : name;
    }

    //endregion

    public override void _EnterTree()
    {
        _local_name = _local_name_value();
        // 切用户后进房要报新名字：这里只取一次，够用（换人会重新装卸模组）
        if (UserManager.Instance != null)
        {
            UserManager.Instance.CurrentUserChanged += _on_current_user_changed;
        }
    }

    public override void _ExitTree()
    {
        if (UserManager.Instance != null)
        {
            UserManager.Instance.CurrentUserChanged -= _on_current_user_changed;
        }
        close();
    }

    private void _on_current_user_changed(string _user_name)
    {
        _local_name = _local_name_value();
        if (!is_linked())
        {
            return;
        }
        if (is_client())
        {
            RpcId(1, nameof(_on_rename), _local_name);
        }
        else
        {
            _peer_names[_local_peer_id] = _local_name;
            Rpc(nameof(_on_peer_name), _local_peer_id, _local_name);
        }
    }
}
