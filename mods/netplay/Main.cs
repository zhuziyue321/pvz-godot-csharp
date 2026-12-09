using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Netplay;

/// <summary>
/// 联机模组：设置面板单开一页「联机」—— 目标地址 / 开房 / 加入 / 退出 / 状态
///
/// 移植自 `../Dream/mods_builtin/netplay/netplay_mod.gd`。Dream 是把这些控件塞在
/// 「模组」页的模组详情里；本仓库按用户要求改成**单开一页**，与「调试」页同一套做法
/// （`SettingsPanel.register_page()` + `SettingsPage` 拼行，见 `mods/debug_mode/Main.cs`）。
///
/// 阶段一（本仓库当前进度，详见 `docs/模块/联机.md`）：
///   · 房间：开房 / 加入 / 退出 / 掉线收尾 / 心跳延迟 / 玩家名交换；
///   · 跟随：房主进哪一关，客户端跟着进；房主退出 / 关房，客户端跟着退；
///   · 播报：开房 / 进房 / 掉线都用聊天模组的黄色系统消息说一声（聊天模组没装就只写日志）；
///   · 指令：`/room host|join|leave|status`（走指令模组的联动接口，标了「只动本机」）。
///
/// 阶段二起要接的（**现在两端其实各打各的**，别拿它当真正的合作）：
///   选卡协商 / 房主准备流、卡槽分块、状态快照、阳光与掉落、波次、结算 —— 逐项列在
///   `docs/模块/联机.md` 的「还没接上的」里，采集点 / 重放器都还没有。
///
/// 客户端不许自己进关：本模组往 `BattleLauncher.enter_level_gate` 挂一道闸门，
/// 界面上的进关一律拦下（打哪一关由房主决定）；房主同步下来的进关走 `enter(..., true)` 绕过。
///
/// 关联：NetplaySession.cs ｜ NetplayCommand.cs ｜ NetplayRoomCommands.cs ｜ `docs/模块/联机.md`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>页签 key（带模组命名空间，面板按它去重 / 卸载）</summary>
    public static readonly StringName PAGE_KEY = "netplay:settings";

    /// <summary>设置页里那一行「目标」的默认值 / 占位</summary>
    public const string DEFAULT_TARGET = "127.0.0.1:" + "8912";
    public const string TARGET_PLACEHOLDER = "房主IP:端口（留空 = 本机默认端口）";

    /// <summary>本模组自己的小配置（记上一次填的目标，省得每次重敲）</summary>
    public const string SETTINGS_PATH = "user://netplay.cfg";
    public const string SETTINGS_SECTION = "netplay";
    public const string KEY_TARGET = "target";

    /// <summary>聊天模组的服务节点名（挂在 autoload `ModLoader` 下）</summary>
    public const string CHAT_SERVICE_NODE_NAME = "ChatService";

    /// <summary>房间节点（挂着才有联机；第一次开房 / 加入时造）</summary>
    private NetplaySession _session;
    /// <summary>`/room` 指令的登记句柄</summary>
    private NetplayRoomCommands _room_commands;
    /// <summary>战斗期联机接线（客户端上传操作 / 房主下发动画）</summary>
    private NetplayBattle _battle;
    /// <summary>上一次用过的目标（写进 `user://netplay.cfg`）</summary>
    private string _target = DEFAULT_TARGET;

    /// <summary>页签上的控件（页面只建一次，状态变化时就地刷）</summary>
    private LineEdit _target_edit;
    private Button _host_button;
    private Button _join_button;
    private Button _leave_button;
    private Label _status_label;
    private Label _latency_label;
    /// <summary>玩家列表（一人一行：名字 + 延迟）</summary>
    private Label _players_label;

    /// <summary>
    /// 客户端「跟着房主退出本关」时置位：这一次 `battle.level_exited` 是自己人退的，
    /// 不用回报房主（否则房主会以为客户端主动跑了）
    /// </summary>
    private bool _suppress_exit_report;

    public override void on_load()
    {
        _load_config();
        if (SettingsPanel.Instance != null
            && !SettingsPanel.Instance.register_page(PAGE_KEY, "联机", _build_page))
        {
            Log.Warn($"[{id}] 设置页「联机」注册失败");
        }
        listen(CoreEvents.BATTLE_LEVEL_ENTERED, _on_battle_entered);
        listen(CoreEvents.BATTLE_LEVEL_EXITED, _on_battle_exited);
        // 房主：实体状态变了就转发给客户端（客户端 / 单机在 NetplayBattle 里自己判掉）
        _battle = new NetplayBattle(_announce);
        listen(CoreEvents.ENTITY_ANIM_STATE, _on_entity_anim_state);
        // 指令模组可能比本模组晚装 / 中途被关掉再打开：装好时重新登记一次
        listen(CoreEvents.MOD_LOADED, _on_mod_loaded);
        _room_commands = new NetplayRoomCommands(this);
        if (!_room_commands.link())
        {
            Log.Info($"[{id}] 指令模组没装，/room 暂不可用（设置页照常）");
        }
        Log.Info($"[{id}] 联机就绪：设置面板「联机」页 / 指令 {NetplayRoomCommands.USAGE}");
    }

    public override void on_unload()
    {
        _battle?.detach();
        _battle = null;
        _room_commands?.unlink();
        _room_commands = null;
        if (SettingsPanel.Instance != null)
        {
            SettingsPanel.Instance.unregister_page(PAGE_KEY);
        }
        // 闸门是本模组挂的，卸载必须摘（否则进关一直被拦）
        BattleLauncher.enter_level_gate = null;
        BattleLauncher.entry_filter = null;
        if (_session != null && GodotObject.IsInstanceValid(_session))
        {
            _disconnect_session();
            _session.shutdown();
            _session.QueueFree();
        }
        _session = null;
    }

    //region 设置页

    /// <summary>面板调用它拼设置项（此时 `SettingsPanel` / `UserManager` 都已就绪）</summary>
    private void _build_page(SettingsPage page)
    {
        page.add_section("房间");

        var target_row = page.add_row("目标地址");
        _target_edit = UiStyle.make_line_edit(_target, TARGET_PLACEHOLDER);
        _target_edit.CustomMinimumSize = new Vector2(210.0f, 0.0f);
        _target_edit.TooltipText = "加入时的房主地址：IP:端口（端口留空用 8912）";
        _target_edit.TextSubmitted += _on_target_submitted;
        target_row.add_control(_target_edit);

        var room_row = page.add_row("房间");
        _host_button = UiStyle.make_button("开房");
        _host_button.TooltipText = "在本机开一个房间（端口取目标地址里的那个，留空 = 8912）";
        _host_button.Pressed += _on_host_pressed;
        room_row.add_control(_host_button);
        _join_button = UiStyle.make_button("加入");
        _join_button.TooltipText = "加入目标地址上的房间";
        _join_button.Pressed += _on_join_pressed;
        room_row.add_control(_join_button);
        _leave_button = UiStyle.make_button("退出");
        _leave_button.TooltipText = "退出房间 / 关闭自己的房间（战斗中会一并离开本关）";
        _leave_button.Pressed += _on_leave_pressed;
        room_row.add_control(_leave_button);

        // 面板只留三样信息：状态、延迟、玩家列表（种子 / 说明都撤了，见 docs/模块/联机.md §5）
        _status_label = page.add_hint("");
        _latency_label = page.add_hint("");
        _players_label = page.add_hint("");

        _refresh_status();
    }

    private void _on_target_submitted(string text)
    {
        _target = (text ?? "").Trim();
        _save_config();
        _refresh_status();
    }

    private void _on_host_pressed()
    {
        var raw = _target_edit != null && GodotObject.IsInstanceValid(_target_edit) ? _target_edit.Text : _target;
        if (!parse_target(raw, out _, out var port))
        {
            _announce($"目标「{raw}」看不懂（要 IP:端口）");
            return;
        }
        host_room(port);
    }

    private void _on_join_pressed()
    {
        var raw = _target_edit != null && GodotObject.IsInstanceValid(_target_edit) ? _target_edit.Text : _target;
        if (!parse_target(raw, out var address, out var port))
        {
            _announce($"目标「{raw}」看不懂（要 IP:端口）");
            return;
        }
        join_room(address, port);
    }

    private void _on_leave_pressed()
    {
        leave_room();
    }

    //endregion

    //region 对外（/room 指令也走这里）

    /// <summary>开房：返回是否开起来了</summary>
    public bool host_room(int port)
    {
        var session = _ensure_session();
        if (session == null)
        {
            return false;
        }
        if (!session.host(port))
        {
            _refresh_status();
            return false;
        }
        _save_config();
        _announce($"房间已开启（端口 {port}），把地址发给朋友让他敲 /room join <IP> {port}");
        _refresh_status();
        return true;
    }

    /// <summary>加入房间：<paramref name="address"/> 为空按本机算</summary>
    public bool join_room(string address, int port)
    {
        var session = _ensure_session();
        if (session == null)
        {
            return false;
        }
        var target = string.IsNullOrEmpty(address) ? "127.0.0.1" : address.Trim();
        if (!session.join(target, port))
        {
            _refresh_status();
            return false;
        }
        _target = $"{target}:{port}";
        _save_config();
        _announce($"正在连接 {target}:{port}…");
        _refresh_status();
        return true;
    }

    /// <summary>退出房间 / 关房；顺手把战斗中的人送回主菜单。没联机时返回 true（空操作）</summary>
    public bool leave_room()
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session))
        {
            _refresh_status();
            return true;
        }
        var was_linked = _session.is_linked() || _session.get_state() == NetplaySession.E_State.JOINING;
        var was_host = _session.is_host();
        // 先关房（房主会先把「房间没了」通知排出去），再决定要不要把战斗中的人送回主菜单
        _session.shutdown();
        if (was_linked)
        {
            _announce(was_host ? "房间已关闭" : "你退出了房间");
        }
        if (_in_battle())
        {
            _suppress_exit_report = true;
            _kick_out_of_battle();
        }
        _refresh_status();
        return true;
    }

    /// <summary>现在在不在房间里（房主开好房也算）</summary>
    public bool is_in_room()
    {
        return _session != null && GodotObject.IsInstanceValid(_session) && _session.is_linked();
    }

    /// <summary>房间状态一行字（设置页 / `/room` 共用，别再各写一份）</summary>
    public string room_status_text()
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session))
        {
            return "未联机（单机）";
        }
        switch (_session.get_state())
        {
            case NetplaySession.E_State.JOINING:
                return $"正在连接 {_session.get_address()}:{_session.get_port()}…";
            case NetplaySession.E_State.HOSTING:
                return $"房主 · 端口 {_session.get_port()} · {_session.get_peer_count()} 人（含自己）";
            case NetplaySession.E_State.JOINED:
                return $"客户端 · 已加入 {_session.get_address()}:{_session.get_port()}"
                    + $" · {_session.get_peer_count()} 人（含自己）";
            default:
                return "未联机（单机）";
        }
    }

    //endregion

    //region 房间节点

    /// <summary>拿房间节点（第一次用时造）；造不出来返回 null</summary>
    private NetplaySession _ensure_session()
    {
        if (_session != null && GodotObject.IsInstanceValid(_session))
        {
            return _session;
        }
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree == null)
        {
            Log.Error($"[{id}] 取不到 SceneTree，联机不可用");
            return null;
        }
        // 模组重装留下的同名节点：先清掉（同名会让新建的节点被改名，RPC 路径就对不上了）
        var stale = tree.Root.GetNodeOrNull(NetplaySession.NODE_NAME);
        if (stale != null)
        {
            stale.Free();
        }
        var session = new NetplaySession { Name = NetplaySession.NODE_NAME };
        tree.Root.AddChild(session);
        _session = session;
        _connect_session();
        // 客户端不许自己进关：闸门挂在这里（本体只留一个空钩子，见 BattleLauncher）
        BattleLauncher.enter_level_gate = _client_may_enter_level;
        // 房主：进关参数过一手，把本房种子塞进去（客户端跟着同一颗）
        BattleLauncher.entry_filter = _stamp_battle_seed;
        return session;
    }

    private void _connect_session()
    {
        if (_session == null)
        {
            return;
        }
        _session.state_changed += _on_session_state_changed;
        _session.peer_joined += _on_session_peer_joined;
        _session.peer_left += _on_session_peer_left;
        _session.room_closed += _on_session_room_closed;
        _session.latency_changed += _on_session_latency_changed;
        _session.level_enter_requested += _on_level_enter_requested;
        _session.level_leave_requested += _on_level_leave_requested;
        _session.log_line += _on_session_log;
    }

    private void _disconnect_session()
    {
        if (_session == null)
        {
            return;
        }
        _session.state_changed -= _on_session_state_changed;
        _session.peer_joined -= _on_session_peer_joined;
        _session.peer_left -= _on_session_peer_left;
        _session.room_closed -= _on_session_room_closed;
        _session.latency_changed -= _on_session_latency_changed;
        _session.level_enter_requested -= _on_level_enter_requested;
        _session.level_leave_requested -= _on_level_leave_requested;
        _session.log_line -= _on_session_log;
    }

    private void _on_session_state_changed(int state)
    {
        if ((NetplaySession.E_State)state == NetplaySession.E_State.JOINED)
        {
            _announce($"已加入房间（{_session.get_peer_count()} 人），跟着房主走");
        }
        _refresh_status();
    }

    private void _on_session_peer_joined(int peer_id)
    {
        _announce($"{_session.get_peer_name(peer_id)} 加入了房间");
        _refresh_status();
    }

    private void _on_session_peer_left(int peer_id)
    {
        _announce($"{_session.get_peer_name(peer_id)} 离开了房间");
        _refresh_status();
    }

    private void _on_session_room_closed()
    {
        _announce("房间已关闭，回到主菜单");
        if (_in_battle())
        {
            _suppress_exit_report = true;
            _kick_out_of_battle();
        }
        _refresh_status();
    }

    private void _on_session_latency_changed(int msec)
    {
        _refresh_latency();
        _refresh_players();
    }

    private void _on_session_log(string text)
    {
        if (_status_label != null && GodotObject.IsInstanceValid(_status_label))
        {
            _status_label.Text = room_status_text();
        }
    }

    //endregion

    //region 跟随进关

    /// <summary>进关事件：房主把这一关的参数包原样广播（客户端不广播）</summary>
    private void _on_battle_entered(GodotDictionary payload)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return;
        }
        // 战斗期的两条通道在这里挂上：客户端上传操作 / 房主下发动画
        _battle?.attach(_session, _current_scene() as BattleScreen);
        if (!payload.ContainsKey("entry"))
        {
            return;
        }
        var entry = payload["entry"].AsGodotDictionary();
        if (entry.Count == 0)
        {
            return;
        }
        if (_session.is_host())
        {
            _session.request_enter_level(entry);
            // 分块方案要跟着进关广播之后发（客户端收到进关会清掉上一场那份）
            _battle?.send_initial_plan();
            return;
        }
        // 客户端能自己进到这一步，说明是闸门放过的（比如房主同步下来的那一关）
        Log.Info($"[{id}] 已在房主的关卡里：{_describe_entry(entry)}");
    }

    /// <summary>退关事件：房主广播「离开」，客户端自报「我先走了」</summary>
    private void _on_battle_exited(GodotDictionary payload)
    {
        // 先摘钩子再上报：退关之后的本机操作又该是纯单机行为了
        _battle?.detach();
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return;
        }
        // 自己人退的（关房 / 跟房主走）不用回报，否则房主会以为客户端主动跑了
        if (_suppress_exit_report)
        {
            _suppress_exit_report = false;
            return;
        }
        if (_session.is_host())
        {
            _session.request_leave_level();
            return;
        }
        _session.declare_level_left();
    }

    /// <summary>房主说「进这一关」：直接按他给的参数包进关（绕过闸门 —— 这次是房里决定的）</summary>
    private void _on_level_enter_requested(GodotDictionary entry)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || _session.is_host())
        {
            return;
        }
        if (entry == null || entry.Count == 0)
        {
            return;
        }
        _announce($"跟着房主进关：{_describe_entry(entry)}");
        if (!BattleLauncher.enter(entry, true))
        {
            Log.Error($"[{id}] 跟随进关失败（参数包不完整）：{_describe_entry(entry)}");
        }
    }

    /// <summary>房主说「离开本关」：客户端跟着回主菜单（不再回报，省得日志刷两条）</summary>
    private void _on_level_leave_requested()
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || _session.is_host())
        {
            return;
        }
        _announce("房主离开了本关");
        if (_in_battle())
        {
            _suppress_exit_report = true;
            _kick_out_of_battle();
        }
    }

    /// <summary>闸门：客户端在房里就不许从界面自己进关（房主 / 单机一律放行）</summary>
    private bool _client_may_enter_level()
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return true;
        }
        if (_session.is_host())
        {
            return true;
        }
        _announce("联机中：打哪一关由房主决定（等他进关）");
        return false;
    }

    /// <summary>实体动画状态（房主侧）：交给 NetplayBattle 转发；单机 / 客户端它自己会丢</summary>
    private void _on_entity_anim_state(GodotDictionary payload)
    {
        _battle?.on_entity_anim_state(payload);
    }

    /// <summary>如果当前场景是战斗，就让它走「离开本关」的收尾（没在战斗里什么都不做）</summary>
    private void _kick_out_of_battle()
    {
        var scene = _current_scene();
        if (scene is BattleScreen battle && GodotObject.IsInstanceValid(battle))
        {
            battle.leave_level_now();
        }
    }

    /// <summary>当前场景是不是战斗（决定要不要顺手退关）</summary>
    private bool _in_battle()
    {
        return _current_scene() is BattleScreen;
    }

    private static Node _current_scene()
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        return tree != null ? tree.CurrentScene : null;
    }

    private static string _describe_entry(GodotDictionary entry)
    {
        var level_id = entry.ContainsKey("level_id") ? entry["level_id"].AsString() : "";
        var display = entry.ContainsKey("display_name") ? entry["display_name"].AsString() : "";
        if (display.Length == 0)
        {
            display = entry.ContainsKey("level") ? $"第 {entry["level"].AsInt32()} 关" : "未知关卡";
        }
        return level_id.Length > 0 ? $"{display}（{level_id}）" : display;
    }

    //endregion

    //region 状态 / 播报 / 配置

    /// <summary>刷设置页那几行（页面可能已经卸载，逐个判有效）</summary>
    private void _refresh_status()
    {
        if (_status_label != null && GodotObject.IsInstanceValid(_status_label))
        {
            _status_label.Text = room_status_text();
        }
        _refresh_latency();
        _refresh_players();
        var linked = _session != null && GodotObject.IsInstanceValid(_session) && _session.is_linked();
        var joining = _session != null && GodotObject.IsInstanceValid(_session)
            && _session.get_state() == NetplaySession.E_State.JOINING;
        if (_target_edit != null && GodotObject.IsInstanceValid(_target_edit))
        {
            _target_edit.Editable = !linked && !joining;
        }
        if (_host_button != null && GodotObject.IsInstanceValid(_host_button))
        {
            _host_button.Disabled = linked || joining;
        }
        if (_join_button != null && GodotObject.IsInstanceValid(_join_button))
        {
            _join_button.Disabled = linked || joining;
        }
        if (_leave_button != null && GodotObject.IsInstanceValid(_leave_button))
        {
            _leave_button.Disabled = !(linked || joining);
        }
    }

    private void _refresh_latency()
    {
        if (_latency_label == null || !GodotObject.IsInstanceValid(_latency_label))
        {
            return;
        }
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            _latency_label.Text = "延迟：—（未联机）";
            return;
        }
        var msec = _session.get_latency();
        // 房主这边 get_latency() 是「房里最慢的那条」，客户端就是自己到房主那条
        _latency_label.Text = msec > 0 ? $"延迟：{msec} ms" : "延迟：—（还没量到）";
    }

    /// <summary>
    /// 玩家列表：一人一行，名字 + 身份（自己 / 房主）+ 到房主那条线的延迟
    ///
    /// 房主量得到所有人；客户端只知道自己的那条，别人的显示「—」（见 `NetplaySession.get_peer_latency`）。
    /// </summary>
    private void _refresh_players()
    {
        if (_players_label == null || !GodotObject.IsInstanceValid(_players_label))
        {
            return;
        }
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            _players_label.Text = "玩家：—（未联机）";
            return;
        }
        var ids = _session.peer_ids();
        var self_id = _session.get_local_peer_id();
        var lines = new Godot.Collections.Array<string> { $"玩家（{ids.Count}）" };
        foreach (var raw in ids)
        {
            var peer_id = raw.AsInt32();
            var name = _session.get_peer_name(peer_id);
            if (peer_id == 1)
            {
                name += "（房主）";
            }
            if (peer_id == self_id)
            {
                name += "（自己）";
            }
            // 房主那条线是终点，量不出来（0 → 显示「—」）；客户端只知道自己的那条
            var msec = peer_id == self_id && _session.is_host() ? 0 : _session.get_peer_latency(peer_id);
            lines.Add($"· {name} · {(msec > 0 ? $"{msec} ms" : "—")}");
        }
        _players_label.Text = string.Join("\n", lines);
    }

    /// <summary>一条黄色系统消息（聊天模组没装就只写日志）</summary>
    private void _announce(string text)
    {
        var chat = ModLoader.Instance != null ? ModLoader.Instance.GetNodeOrNull(CHAT_SERVICE_NODE_NAME) : null;
        if (chat != null && chat.HasMethod("send_system"))
        {
            chat.Call("send_system", $"[联机] {text}");
            return;
        }
        Log.Info($"[{id}] {text}");
    }

    private void _on_mod_loaded(GodotDictionary payload)
    {
        if (payload.ContainsKey("id") && payload["id"].AsString() == "command")
        {
            _room_commands ??= new NetplayRoomCommands(this);
            _room_commands.link();
        }
    }

    /// <summary>解析「地址[:端口]」；端口越界返回 false（地址留空 = 本机默认端口）</summary>
    public static bool parse_target(string raw, out string address, out int port)
    {
        address = "127.0.0.1";
        port = NetplaySession.DEFAULT_PORT;
        var text = (raw ?? "").Trim();
        if (text.Length == 0)
        {
            return true;
        }
        // IPv6 里也有冒号：只认「恰好一个冒号」的写法，其余整体当地址
        var first = text.IndexOf(':');
        var last = text.LastIndexOf(':');
        if (first < 0)
        {
            address = text;
            return true;
        }
        if (first != last)
        {
            address = text;
            return true;
        }
        var host_part = text.Substring(0, first).Trim();
        var port_part = text.Substring(first + 1).Trim();
        if (host_part.Length > 0)
        {
            address = host_part;
        }
        if (port_part.Length == 0)
        {
            return true;
        }
        if (!int.TryParse(port_part, out port) || port < 1 || port > 65535)
        {
            return false;
        }
        return true;
    }

    private void _load_config()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SETTINGS_PATH) != Error.Ok)
        {
            return;
        }
        var saved = cfg.GetValue(SETTINGS_SECTION, KEY_TARGET, DEFAULT_TARGET).AsString();
        _target = string.IsNullOrEmpty(saved) ? DEFAULT_TARGET : saved;
    }

    private void _save_config()
    {
        var cfg = new ConfigFile();
        cfg.SetValue(SETTINGS_SECTION, KEY_TARGET, _target);
        var err = cfg.Save(SETTINGS_PATH);
        if (err != Error.Ok)
        {
            Log.Warn($"[{id}] 保存联机配置失败（{err}）");
        }
    }

    /// <summary>
    /// 进关参数过一手：房主把本房种子塞进去（客户端跟着房主那一份走）
    ///
    /// 这里塞的种子会被 `request_enter_level` 原样广播、也会被房主自己的战斗读到 ⇒
    /// 两端从同一颗起算（出怪 / 天上的阳光 / 掉落）。
    /// </summary>
    private GodotDictionary _stamp_battle_seed(GodotDictionary entry)
    {
        if (entry == null || _session == null || !GodotObject.IsInstanceValid(_session))
        {
            return entry;
        }
        if (!_session.is_linked() || !_session.is_host())
        {
            return entry;
        }
        if (!entry.ContainsKey("battle_seed") || entry["battle_seed"].AsString().Length == 0)
        {
            entry["battle_seed"] = _session.resolve_battle_seed();
        }
        return entry;
    }

    //endregion
}
