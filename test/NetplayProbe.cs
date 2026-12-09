using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Pvz.Mods.Netplay;

namespace Pvz;

/// <summary>
/// 联机房间探针：起一个 `NetplaySession`，按命令行参数当房主或客户端，跑几秒就退
///
/// 用法（由 `test/netplay_probe.ps1` 起两个进程）：
///   godot --headless --path . test/netplay_probe.tscn -- --host
///   godot --headless --path . test/netplay_probe.tscn -- --join
///
/// 验证链：ENet 连接 → `_on_hello` 报名字 → `_on_sync_room` → 房主广播 `_on_enter_level`
/// → 心跳延迟。任何一环断了，日志里就有对应的缺行（见 `docs/模块/联机.md` §5）。
/// 只造房间节点，不装模组、不进战斗 —— 不依赖 `ModLoader` 的安装流程。
/// </summary>
public partial class NetplayProbe : Node
{
    private const int PROBE_PORT = 18912;
    private const double CLIENT_READY_AT = 2.0;
    private const double HOST_ENTER_LEVEL_AT = 3.0;
    private const double HOST_PLAN_AT = 3.5;
    private const double HOST_SNAPSHOT_AT = 4.0;
    private const double QUIT_AT = 7.0;

    private NetplaySession _session;
    private string _mode = "";
    private double _elapsed;
    private bool _sent_ready;
    private bool _sent_level;
    private bool _sent_plan;
    private bool _sent_snapshot;

    public override void _Ready()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (arg == "--host")
            {
                _mode = "host";
            }
            else if (arg == "--join")
            {
                _mode = "join";
            }
        }
        if (_mode.Length == 0)
        {
            Log.Error("netplay_probe：需要 -- --host 或 -- --join");
            GetTree().Quit(2);
            return;
        }
        // 场景 _Ready 期间父节点还在装子节点，直接 AddChild 会被拒：推迟到本帧空闲再加
        CallDeferred(nameof(_start_session));
    }

    private void _start_session()
    {
        _session = new NetplaySession { Name = NetplaySession.NODE_NAME };
        GetTree().Root.AddChild(_session);
        _session.state_changed += _on_state_changed;
        _session.peer_joined += _on_peer_joined;
        _session.peer_left += _on_peer_left;
        _session.latency_changed += _on_latency;
        _session.level_enter_requested += _on_level_enter;
        _session.snapshot_received += _on_snapshot;
        _session.room_closed += _on_room_closed;
        _session.log_line += _on_log_line;
        _session.ready_state_changed += _on_ready_state;
        _session.selection_received += _on_selection;
        _session.slot_layout_received += _on_layout;
        _session.choose_card_start_requested += _on_start_requested;
        if (_mode == "host")
        {
            _session.host(PROBE_PORT);
        }
        else
        {
            _session.join("127.0.0.1", PROBE_PORT);
        }
    }

    public override void _Process(double delta)
    {
        if (_session == null)
        {
            return;
        }
        _elapsed += delta;
        // 客户端：报准备 + 报一次选卡（验「准备 / 选卡」两条 RPC 能到房主再转回来）
        if (_mode == "join" && !_sent_ready && _elapsed >= CLIENT_READY_AT)
        {
            _sent_ready = true;
            _session.declare_ready(true);
            _session.send_selection(new Godot.Collections.Array { "pvz:peashooter" });
            Log.Info("probe: 客户端已报准备与选卡");
        }
        if (_mode == "host" && !_sent_level && _elapsed >= HOST_ENTER_LEVEL_AT)
        {
            _sent_level = true;
            var entry = new GodotDictionary
            {
                { "level", 1 },
                { "level_id", "pvz:adventure_01_01" },
                { "display_name", "探针关" },
                { "scene_id", "day" },
                { "flow_id", "pvz:normal" },
                { "wave_count", 10 },
            };
            _session.request_enter_level(entry);
            Log.Info("probe: 房主已广播进关");
        }
        if (_mode == "host" && !_sent_plan && _elapsed >= HOST_PLAN_AT)
        {
            _sent_plan = true;
            // 形状照 `NetplayCardSync.send_initial_plan()`：只验分块方案能过 RPC
            bool plan = _session.send_slot_layout(new GodotDictionary
            {
                { "plan", new GodotDictionary { { 1, 3 }, { 2, 3 } } },
                { "ranges", new GodotDictionary() },
                { "cards", new Godot.Collections.Array() },
            });
            _session.send_own_selection(new Godot.Collections.Array { "pvz:sunflower" });
            _session.request_choose_card_start();
            Log.Info($"probe: plan_sent={plan}");
        }
        if (_mode == "host" && !_sent_snapshot && _elapsed >= HOST_SNAPSHOT_AT)
        {
            _sent_snapshot = true;
            // 形状照 `NetplaySnapshot._sample()`：只验「字典 + 数组 + 基本类型」这层能过 RPC
            var zombies = new Godot.Collections.Array<GodotDictionary>
            {
                new GodotDictionary
                {
                    { "i", 7001 }, { "d", "pvz:zombie" }, { "l", 2 }, { "x", 812.5f }, { "h", 270 }, { "m", 270 },
                },
            };
            var cards = new Godot.Collections.Array<GodotDictionary>
            {
                new GodotDictionary { { "id", "pvz:peashooter" }, { "cd", 0.0f }, { "total", 7.5f } },
            };
            var plants = new Godot.Collections.Array<GodotDictionary>
            {
                new GodotDictionary
                {
                    { "i", 7002 }, { "d", "pvz:peashooter" }, { "l", 1 }, { "c", 3 }, { "h", 300 }, { "m", 300 },
                },
            };
            var bullets = new Godot.Collections.Array<GodotDictionary>
            {
                new GodotDictionary
                {
                    { "i", 7003 }, { "d", "pvz:pea" }, { "l", 1 }, { "x", 500.0f }, { "y", 120.0f },
                },
            };
            var coins = new Godot.Collections.Array<GodotDictionary>
            {
                new GodotDictionary
                {
                    { "i", 7004 }, { "k", "silver" }, { "x", 640.0f }, { "y", 470.0f },
                },
            };
            var payload = new GodotDictionary
            {
                { "z", zombies },
                { "p", plants },
                { "b", bullets },
                { "sn", new Godot.Collections.Array<GodotDictionary>() },
                { "co", coins },
                { "c", cards },
                { "s", 50 },
                { "w", 2 },
                { "aw", false },
                { "fin", false },
                { "won", false },
            };
            bool sent = _session.send_snapshot(payload);
            Log.Info($"probe: snapshot_sent={sent}");
        }
        if (_elapsed >= QUIT_AT)
        {
            Log.Info($"probe: 收工 mode={_mode} state={_session.get_state()}"
                + $" peers={_session.get_peer_count()} latency={_session.get_latency()}");
            _session.shutdown();
            GetTree().Quit(0);
        }
    }

    private void _on_state_changed(int state)
    {
        Log.Info($"probe: state={state}");
    }

    private void _on_peer_joined(int peer_id)
    {
        Log.Info($"probe: peer_joined={peer_id} name={_session.get_peer_name(peer_id)}");
    }

    private void _on_peer_left(int peer_id)
    {
        Log.Info($"probe: peer_left={peer_id}");
    }

    private void _on_latency(int msec)
    {
        Log.Info($"probe: latency={msec}");
    }

    private void _on_level_enter(GodotDictionary entry)
    {
        var level_id = entry.ContainsKey("level_id") ? entry["level_id"].AsString() : "";
        Log.Info($"probe: level_enter={level_id}");
    }

    private void _on_snapshot(GodotDictionary payload)
    {
        int zombies = payload.ContainsKey("z") ? payload["z"].AsGodotArray().Count : -1;
        int plants = payload.ContainsKey("p") ? payload["p"].AsGodotArray().Count : -1;
        int bullets = payload.ContainsKey("b") ? payload["b"].AsGodotArray().Count : -1;
        int coins = payload.ContainsKey("co") ? payload["co"].AsGodotArray().Count : -1;
        int sun = payload.ContainsKey("s") ? payload["s"].AsInt32() : -1;
        int wave = payload.ContainsKey("w") ? payload["w"].AsInt32() : -1;
        int cards = payload.ContainsKey("c") ? payload["c"].AsGodotArray().Count : -1;
        Log.Info($"probe: snapshot z={zombies} p={plants} b={bullets} co={coins} s={sun} w={wave} c={cards}");
    }

    private void _on_room_closed()
    {
        Log.Info("probe: room_closed");
    }

    private void _on_ready_state(int peer_id, bool is_ready)
    {
        Log.Info($"probe: ready peer={peer_id} ready={is_ready}");
    }

    private void _on_selection(int peer_id, Godot.Collections.Array selections)
    {
        Log.Info($"probe: selection peer={peer_id} cards={selections.Count}");
    }

    private void _on_layout(GodotDictionary layout)
    {
        int plan = layout.ContainsKey("plan") ? layout["plan"].AsGodotDictionary().Count : -1;
        int cards = layout.ContainsKey("cards") ? layout["cards"].AsGodotArray().Count : -1;
        Log.Info($"probe: layout plan={plan} cards={cards}");
    }

    private void _on_start_requested()
    {
        Log.Info("probe: start_requested");
    }

    private void _on_log_line(string text)
    {
        Log.Info($"probe: log={text}");
    }
}
