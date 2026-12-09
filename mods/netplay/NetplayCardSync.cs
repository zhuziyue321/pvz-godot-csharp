using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Netplay;

/// <summary>
/// 联机的**选卡协商 + 卡槽分块 + 准备流**（联机时才挂到战斗场景下）
///
/// 四件事：
///   1. **各人挑什么**：本机卡槽一变就广播（全量，丢包也不拆歪）；
///      对面挑走的卡留在候选区**压暗 + 点不动**（一眼看得出他抽走了哪张）；
///   2. **撞车**：同一张两边都挑了 → **peer id 大的一方让**，两端按同一条规则算，
///      结论必然一致，不用再问一句谁让；
///   3. **卡槽分块**：房主把卡槽按人数切成每人一块（`NetplaySlotLayout`），
///      收工时把各人的卡按块拼成**一份**换进卡槽 —— 卡与冷却只在房主那一局里，
///      客户端照着换同一份，两端「卡槽第几格」才指同一张卡；
///   4. **准备流**：客户端的「一起摇滚」变成「准备」，屋里所有人都准备好了房主才收工；
///      房主先按过开始（还有人没准备）的，等最后一个人准备好会自动补按。
///
/// 为什么不是「房主发牌」：卡自带各自的存档（解锁的植物不一样），房主手里不一定有我想要的，
/// 也不一定有我已经解锁的那张。所以是「各自主张 + 事后置灰 + 撞车让路」。
///
/// 关联：NetplaySession.cs ｜ NetplaySlotLayout.cs ｜ BattleScreen（选卡钩子）｜ docs/模块/联机.md
/// </summary>
public partial class NetplayCardSync : Node
{
    /// <summary>本节点在战斗场景下的名字（排障时好找）</summary>
    public const string NODE_NAME = "NetplayCardSync";

    /// <summary>提示条的位置 / 尺寸（选卡界面坐标系：面板左上角）</summary>
    private static readonly Vector2 HINT_POSITION = new Vector2(220.0f, 8.0f);
    private static readonly Vector2 HINT_SIZE = new Vector2(420.0f, 26.0f);

    private NetplaySession _session;
    private BattleScreen _screen;
    private System.Action<string> _announce;
    private bool _is_host;

    /// <summary>本场卡槽的**总**格数（`slot_limit` 钩子里记下的原值；分块按它切）</summary>
    private int _capacity;
    /// <summary>本机在这一局里拿到的格数（= 分块方案里自己那块宽）</summary>
    private int _my_width;
    /// <summary>分块方案 `{peer_id = 格数}`</summary>
    private GodotDictionary _plan = new();
    /// <summary>合并卡表里每块的范围 `{peer_id = {start, count}}`</summary>
    private GodotDictionary _ranges = new();
    /// <summary>合并卡表（`StringName`，按块顺序）</summary>
    private GodotArray _table = new();

    /// <summary>本机上一次报出去的卡（没变就不重发）</summary>
    private GodotArray _last_local = new();
    /// <summary>别人报上来的卡：`peer_id → Array[StringName]`</summary>
    private readonly GodotDictionary _remote = new();
    /// <summary>当前被「别人挑走」的卡（压暗用；自己挑的不算）</summary>
    private readonly System.Collections.Generic.HashSet<StringName> _taken = new();

    /// <summary>上一帧是不是在选卡阶段（离开那一帧要做收尾）</summary>
    private bool _in_choose;
    /// <summary>房主按过开始、但还有人没准备（等他们准备好补按）</summary>
    private bool _pending_start;
    /// <summary>本场分块方案发过没有</summary>
    private bool _plan_sent;
    /// <summary>合并卡表已收到 / 已拼好，等下一帧写进卡槽（避开「本机刚写回自己那份」这一下）</summary>
    private bool _table_pending;
    /// <summary>选卡界面上的那一行提示</summary>
    private Label _hint;

    #region 装配

    /// <summary>接线（由 `NetplayBattle.attach()` 调；节点随后被挂到战斗场景下）</summary>
    public void setup(NetplaySession session, BattleScreen screen, bool is_host, System.Action<string> announce)
    {
        _session = session;
        _screen = screen;
        _is_host = is_host;
        _announce = announce;
    }

    public override void _Ready()
    {
        if (_session == null)
        {
            return;
        }
        // 客户端：房主在进关那一下就把分块方案发出来了，接上时先取一份现成的
        if (!_is_host)
        {
            var cached = _session.get_slot_layout();
            if (cached != null && cached.Count > 0)
            {
                _on_layout_received(cached);
            }
        }
        _session.ready_state_changed += _on_ready_changed;
        _session.choose_card_start_requested += _on_start_requested;
        _session.selection_received += _on_selection_received;
        _session.slot_layout_received += _on_layout_received;
    }

    public override void _ExitTree()
    {
        if (_session != null && GodotObject.IsInstanceValid(_session))
        {
            _session.ready_state_changed -= _on_ready_changed;
            _session.choose_card_start_requested -= _on_start_requested;
            _session.selection_received -= _on_selection_received;
            _session.slot_layout_received -= _on_layout_received;
        }
        _remove_hint();
        _session = null;
        _screen = null;
    }

    #endregion

    #region 本体钩子（`SeedChooserScreen.slot_limit` / `start_gate`）

    /// <summary>
    /// 本机卡槽该给几格：总格数按人数切块，自己那一块（单机钩子没挂，用不到）
    /// </summary>
    public int slot_limit(int level_slots)
    {
        _capacity = Mathf.Max(level_slots, 0);
        if (_plan.Count == 0)
        {
            _rebuild_plan();
        }
        var local_peer = _session != null && GodotObject.IsInstanceValid(_session) ? _session.get_local_peer_id() : 0;
        if (local_peer == 0 || !_plan.ContainsKey(local_peer))
        {
            if (!_is_host && local_peer != 0)
            {
                // 极端情况：客户端的选卡界面先于分块方案冒出来 —— 先给半条卡槽，
                // 房主那边拼表时会按块宽截断，多挑的不会把卡表撑大（日志留一条好排查）
                var guess = Mathf.Max(1, Mathf.Max(level_slots, 1) / 2);
                Log.Warn($"[netplay] 还没收到分块方案，先按 {guess} 格挑");
                _my_width = guess;
                return guess;
            }
            return level_slots;
        }
        var width = _plan[local_peer].AsInt32();
        if (width <= 0)
        {
            // 人比卡槽格还多（观战）：给 1 格，别把界面切成 0 格
            width = 1;
        }
        _my_width = Mathf.Clamp(width, 1, Mathf.Max(level_slots, 1));
        return _my_width;
    }

    /// <summary>
    /// 房主：进关就把分块方案发下去 —— 客户端选卡界面按「自己那块」限张数，
    /// 必须有这份方案才不会给自己挑满一整条卡槽（见 `docs/模块/联机.md`）
    /// </summary>
    public void send_initial_plan()
    {
        if (!_is_host || _session == null || !GodotObject.IsInstanceValid(_session) || _screen == null)
        {
            return;
        }
        var level = _screen.get_battle_level();
        _capacity = level != null ? level.get_card_slot_count() : 0;
        _rebuild_plan();
        _session.send_slot_layout(new GodotDictionary
        {
            { "plan", _plan },
            { "ranges", new GodotDictionary() },
            { "cards", new GodotArray() },
        });
        _plan_sent = true;
    }

    /// <summary>
    /// 「一起摇滚」的闸门：客户端这一下只是「报准备」；房主要等所有人都准备好才放行
    ///
    /// 返回 true 才真的收工。
    /// </summary>
    public bool start_gate(SeedChooserScreen chooser, GodotArray cards)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return true;
        }
        var ids = _ids_of_cards(cards);
        if (_is_host)
        {
            _remote[_session.get_local_peer_id()] = ids;
            var others = _session.waiting_peer_ids();
            if (_all_ready(others))
            {
                _begin_host(others);
                return true;
            }
            _pending_start = true;
            _announce?.Invoke($"还有人没准备（{_ready_text(others)}）—— 等大家都点了准备才能开始");
            return false;
        }
        _last_local = ids;
        _session.declare_ready(true);
        _announce?.Invoke("这一下是「准备」：等房主统一开始");
        return false;
    }

    /// <summary>房主：这一格是不是这个人的（种植校验用；没收过分块方案时一律放行）</summary>
    public bool owns_index(int peer_id, int index)
    {
        if (!_is_host || _ranges.Count == 0)
        {
            return true;
        }
        return NetplaySlotLayout.owns_index(_ranges, peer_id, index);
    }

    #endregion

    #region 每帧

    public override void _Process(double delta)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return;
        }
        if (_screen == null || !GodotObject.IsInstanceValid(_screen))
        {
            return;
        }
        var chooser = _screen.get_chooser();
        if (chooser == null)
        {
            if (_in_choose)
            {
                _leave_choose();
            }
            if (_table_pending)
            {
                _apply_table();
            }
            return;
        }
        _in_choose = true;
        _ensure_hint(chooser);
        if (_is_host)
        {
            _send_plan_once();
            _retry_start(chooser);
        }
        _broadcast_local(chooser);
        _resolve_conflicts(chooser);
        _refresh_hint(chooser);
    }

    /// <summary>离开选卡阶段：清提示；客户端没走上选卡的（传送带关）替它报个准备</summary>
    private void _leave_choose()
    {
        _in_choose = false;
        _pending_start = false;
        _plan_sent = false;
        _remove_hint();
        if (!_is_host && _session != null && GodotObject.IsInstanceValid(_session) && !_session.is_local_ready())
        {
            // 没有选卡界面的关卡（传送带 / 预置卡）：没有「准备」可按，替本机报一个
            _session.declare_ready(true);
        }
    }

    #endregion

    #region 选卡协商

    /// <summary>本机卡槽变了就报出去（房主自己广播，客户端报给房主转发）</summary>
    private void _broadcast_local(SeedChooserScreen chooser)
    {
        var ids = chooser.get_bank_card_ids();
        if (_same_ids(ids, _last_local))
        {
            return;
        }
        _last_local = (GodotArray)ids.Duplicate();
        if (_is_host)
        {
            _remote[_session.get_local_peer_id()] = ids;
            _session.send_own_selection(ids);
        }
        else
        {
            _session.send_selection(ids);
        }
    }

    /// <summary>
    /// 别人挑走的卡：压暗 + 点不动；两边撞车时 **peer id 大的一方让**（把自己那张退回去）
    /// </summary>
    private void _resolve_conflicts(SeedChooserScreen chooser)
    {
        var local_peer = _session.get_local_peer_id();
        var want = new System.Collections.Generic.HashSet<StringName>();
        foreach (var key in _remote.Keys)
        {
            var peer_id = key.AsInt32();
            if (peer_id == local_peer)
            {
                continue;
            }
            var list = _remote[key].AsGodotArray();
            foreach (var raw in list)
            {
                var id = new StringName(raw.AsString());
                if (GlobalUtils.is_empty_name(id))
                {
                    continue;
                }
                want.Add(id);
                if (_must_yield(local_peer, peer_id))
                {
                    // 撞车：我这边让 —— 直接把卡槽里那一张退回去（下一帧会重新广播）
                    if (chooser.release_card(id))
                    {
                        _announce?.Invoke($"「{id}」撞车了，按规则让给对方");
                    }
                }
            }
        }
        // 压暗 / 还原（归并一下，别每帧无脑刷）
        foreach (var id in want)
        {
            if (_taken.Add(id))
            {
                chooser.set_card_taken(id, true);
            }
        }
        if (_taken.Count > 0)
        {
            var stale = new System.Collections.Generic.List<StringName>();
            foreach (var id in _taken)
            {
                if (!want.Contains(id))
                {
                    stale.Add(id);
                }
            }
            foreach (var id in stale)
            {
                _taken.Remove(id);
                chooser.set_card_taken(id, false);
            }
        }
    }

    /// <summary>
    /// 某人报上来的卡按他那块宽度截断（超过宽度的只留前面几张）—— 客户端误解 / 脏数据都不许把卡表撑大
    /// </summary>
    private GodotArray _trimmed(int peer_id)
    {
        var out_cards = new GodotArray();
        if (!_remote.ContainsKey(peer_id) || _remote[peer_id].VariantType != Variant.Type.Array)
        {
            return out_cards;
        }
        var width = _plan.ContainsKey(peer_id) ? _plan[peer_id].AsInt32() : 0;
        if (width <= 0)
        {
            width = NetplaySession.MAX_SELECTION;
        }
        foreach (var raw in _remote[peer_id].AsGodotArray())
        {
            if (out_cards.Count >= width)
            {
                break;
            }
            var id = new StringName(raw.AsString());
            if (GlobalUtils.is_empty_name(id))
            {
                continue;
            }
            out_cards.Add(id);
        }
        return out_cards;
    }

    /// <summary>撞车让路规则：**peer id 大的一方让**（抽成 static 方便探针直接验）</summary>
    public static bool _must_yield(int my_peer_id, int rival_peer_id)
    {
        return my_peer_id > rival_peer_id;
    }

    private void _on_selection_received(int peer_id, GodotArray selections)
    {
        _remote[peer_id] = (GodotArray)selections.Duplicate();
    }

    #endregion

    #region 分块方案 / 准备 / 开始

    /// <summary>按「房主第一个 + 其余升序」重算分块方案（只有房主算；客户端用房主发来的那份）</summary>
    private void _rebuild_plan()
    {
        if (!_is_host || _session == null || !GodotObject.IsInstanceValid(_session) || _capacity <= 0)
        {
            return;
        }
        var peers = new GodotArray { _session.get_local_peer_id() };
        foreach (var raw in _session.waiting_peer_ids())
        {
            var peer_id = raw.AsInt32();
            if (!peers.Contains(peer_id))
            {
                peers.Add(peer_id);
            }
        }
        _plan = NetplaySlotLayout.plan_of(peers, _capacity);
    }

    /// <summary>房主：本场只发一次分块方案（客户端据此知道自己能挑几张）</summary>
    private void _send_plan_once()
    {
        if (_plan_sent || _capacity <= 0)
        {
            return;
        }
        _rebuild_plan();
        _plan_sent = true;
        _session.send_slot_layout(new GodotDictionary
        {
            { "plan", _plan },
            { "ranges", _ranges },
            { "cards", _table },
        });
    }

    /// <summary>房主：大家都准备好了就补按一次开始（只有确实按过、且还在选卡阶段时才补）</summary>
    private void _retry_start(SeedChooserScreen chooser)
    {
        if (!_is_host || !_pending_start || !_in_choose)
        {
            return;
        }
        var others = _session.waiting_peer_ids();
        if (!_all_ready(others))
        {
            return;
        }
        _pending_start = false;
        _begin_host(others);
        _announce?.Invoke("大家都准备好了，补按开始");
        chooser.confirm_now();
    }

    /// <summary>
    /// 房主收工：把各人的卡按块拼成一份、下发合并卡表、喊客户端跟着收工
    /// </summary>
    private void _begin_host(GodotArray others)
    {
        _rebuild_plan();
        var blocks = new GodotArray();
        blocks.Add(new GodotDictionary
        {
            { "peer", _session.get_local_peer_id() },
            { "cards", _trimmed(_session.get_local_peer_id()) },
        });
        foreach (var raw in others)
        {
            var peer_id = raw.AsInt32();
            blocks.Add(new GodotDictionary
            {
                { "peer", peer_id },
                { "cards", _trimmed(peer_id) },
            });
        }
        var composed = NetplaySlotLayout.compose(blocks);
        _table = composed["cards"].AsGodotArray();
        _ranges = composed["ranges"].AsGodotDictionary();
        _table_pending = true;
        _session.send_slot_layout(new GodotDictionary
        {
            { "plan", _plan },
            { "ranges", _ranges },
            { "cards", _table },
        });
        _session.request_choose_card_start();
        Log.Info($"[netplay] 合并卡表：{_table.Count} 张（{others.Count + 1} 人）");
    }

    /// <summary>房主喊了开始：客户端替本机按一下「一起摇滚」</summary>
    private void _on_start_requested()
    {
        if (_is_host || _screen == null || !GodotObject.IsInstanceValid(_screen))
        {
            return;
        }
        var chooser = _screen.get_chooser();
        if (chooser == null)
        {
            return;
        }
        _announce?.Invoke("房主点了开始，收工");
        chooser.confirm_now();
    }

    /// <summary>客户端：房主下发的分块方案 / 合并卡表（先存着，收工时用）</summary>
    private void _on_layout_received(GodotDictionary layout)
    {
        if (layout == null)
        {
            return;
        }
        if (layout.ContainsKey("plan") && layout["plan"].VariantType == Variant.Type.Dictionary)
        {
            _plan = layout["plan"].AsGodotDictionary();
            if (_plan.ContainsKey(_session.get_local_peer_id()))
            {
                _my_width = _plan[_session.get_local_peer_id()].AsInt32();
            }
        }
        if (layout.ContainsKey("ranges") && layout["ranges"].VariantType == Variant.Type.Dictionary)
        {
            _ranges = layout["ranges"].AsGodotDictionary();
        }
        if (layout.ContainsKey("cards") && layout["cards"].VariantType == Variant.Type.Array
            && layout["cards"].AsGodotArray().Count > 0)
        {
            _table = layout["cards"].AsGodotArray();
            _table_pending = true;
        }
    }

    /// <summary>把合并卡表写进卡槽（等本机那份「自己的选卡」先写回，下一帧再盖）</summary>
    private void _apply_table()
    {
        _table_pending = false;
        if (_table.Count == 0 || _screen == null || !GodotObject.IsInstanceValid(_screen)
            || ModLoader.Instance == null)
        {
            return;
        }
        var cards = new GodotArray();
        foreach (var raw in _table)
        {
            var card = CardRegistry.find(ModLoader.Instance.registries, raw.AsString());
            if (card != null)
            {
                cards.Add(card);
            }
        }
        if (cards.Count == 0)
        {
            Log.Warn("[netplay] 合并卡表一张都认不出来，卡槽保持本机那份");
            return;
        }
        _screen.set_bank_cards(cards);
        Log.Info($"[netplay] 卡槽已换成合并卡表（{cards.Count} 张）");
    }

    private void _on_ready_changed(int peer_id, bool is_ready)
    {
        if (peer_id == _session.get_local_peer_id())
        {
            return;
        }
        _announce?.Invoke($"{_session.get_peer_name(peer_id)}{(is_ready ? " 准备好了" : " 取消了准备")}");
        // 房主补按：由 `_Process` 里的 `_retry_start` 兜（这里只记日志）
    }

    private bool _all_ready(GodotArray peer_ids)
    {
        foreach (var raw in peer_ids)
        {
            if (!_session.is_ready(raw.AsInt32()))
            {
                return false;
            }
        }
        return true;
    }

    private string _ready_text(GodotArray peer_ids)
    {
        var ready = 0;
        foreach (var raw in peer_ids)
        {
            if (_session.is_ready(raw.AsInt32()))
            {
                ready += 1;
            }
        }
        return $"{ready}/{peer_ids.Count}";
    }

    #endregion

    #region 提示条

    private void _ensure_hint(SeedChooserScreen chooser)
    {
        if (_hint != null && GodotObject.IsInstanceValid(_hint))
        {
            return;
        }
        _hint = new Label
        {
            Name = "NetplayReadyHint",
            Position = HINT_POSITION,
            Size = HINT_SIZE,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 50,
        };
        _hint.AddThemeColorOverride("font_color", new Color(1.0f, 0.92f, 0.35f, 1.0f));
        _hint.AddThemeFontSizeOverride("font_size", 16);
        chooser.AddChild(_hint);
    }

    private void _remove_hint()
    {
        if (_hint != null && GodotObject.IsInstanceValid(_hint))
        {
            _hint.QueueFree();
        }
        _hint = null;
    }

    private void _refresh_hint(SeedChooserScreen chooser)
    {
        if (_hint == null || !GodotObject.IsInstanceValid(_hint))
        {
            return;
        }
        if (_is_host)
        {
            var others = _session.waiting_peer_ids();
            _hint.Text = _all_ready(others)
                ? "大家都准备好了 · 点「一起摇滚」开始"
                : $"等大家准备（{_ready_text(others)}）";
            return;
        }
        _hint.Text = _session.is_local_ready()
            ? "已准备 · 等房主开始"
            : $"你这一块 {_my_width} 格 · 点「一起摇滚」= 准备";
    }

    #endregion

    #region 小工具

    /// <summary>卡面列表 → 植物 id 列表（走 `CardDef.id`；模仿者卡的 id 就是它自己那张）</summary>
    private static GodotArray _ids_of_cards(GodotArray cards)
    {
        var ids = new GodotArray();
        foreach (var raw in cards)
        {
            if (raw.Obj is CardDef card && !GlobalUtils.is_empty_name(card.id))
            {
                ids.Add(card.id);
            }
        }
        return ids;
    }

    private static bool _same_ids(GodotArray a, GodotArray b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].AsString() != b[i].AsString())
            {
                return false;
            }
        }
        return true;
    }

    #endregion
}
