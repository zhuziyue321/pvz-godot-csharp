using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Netplay;

/// <summary>
/// 战斗期联机接线：**客户端操作上传房主** + **房主把动画状态下发客户端**
///
/// 两条通道都只是「挂到本体留的钩子上」，本体一行联机代码也没有：
///   · 操作：客户端把 `BattleCommands.upstream` / `DropItem.collect_gate` 占住，本地这一下不再执行，
///     改成一条 <see cref="NetplayCommand"/> 发给房主；房主收到后走 `BattleCommands.execute()`
///     （**所有校验在房主侧重做一遍**，含「拿卡时验过的阳光在这里不算数」），执行成功回 `applied`、
///     失败回 `reject`。
///   · 动画：房主打开 `AnimationStateMachine.broadcast_enabled`，状态一变就发
///     `entity.anim_state`；本类转发给客户端。客户端打开 `mirror_enabled`，收到后按编号找到实体、
///     `mirror_state()` 原样重放 —— 画面口径从此以房主为准。
///
/// 编号对齐（重要）：客户端进关时把编号器抬到 <see cref="MIRROR_ID_BASE"/>，房主分配的编号（小号）
/// 落不到客户端自己的实体上；房主种下的植物会把 `entity_id` 一起下发，客户端给镜像实体
/// `adopt_entity_id()` 套上同一个号，两端的动画消息才对得起来。
///
/// 本阶段仍然**不是完整状态同步**：僵尸 / 波次 / 子弹两端各算各的，所以僵尸的动画消息在客户端
/// 通常找不到对应编号（找不到就丢掉，不报错）。见 `docs/模块/联机.md` 的「阶段能力」。
///
/// 关联：Main.cs ｜ NetplaySession.cs ｜ NetplayCommand.cs ｜ src/core/battle/BattleCommands.cs
/// </summary>
public sealed class NetplayBattle
{
    /// <summary>客户端镜像实体用的编号下界：房主的小号 id 与客户端本地实体不会撞</summary>
    public const int MIRROR_ID_BASE = 1_000_000;

    private readonly System.Action<string> _announce;

    /// <summary>当前挂着的房间节点 / 战斗场景（没挂时都是 null）</summary>
    private NetplaySession _session;
    private BattleScreen _screen;

    /// <summary>战场快照节点（房主采样下发 / 客户端闸门 + 对齐），随本类挂摘</summary>
    private NetplaySnapshot _snapshot;

    /// <summary>选卡协商 / 卡槽分块 / 准备流节点，随本类挂摘</summary>
    private NetplayCardSync _cards;

    /// <summary>
    /// 房主：把本场的卡槽分块方案发下去（**必须在进关广播之后**调 ——
    /// 客户端收到进关时会把上一场的方案清掉）
    /// </summary>
    public void send_initial_plan()
    {
        if (_cards != null && GodotObject.IsInstanceValid(_cards))
        {
            _cards.send_initial_plan();
        }
    }

    /// <summary>是不是正挂着（进关挂了、退关摘了）</summary>
    public bool is_attached => _session != null && _screen != null;

    public NetplayBattle(System.Action<string> announce)
    {
        _announce = announce;
    }

    #region 挂 / 摘

    /// <summary>
    /// 进关时挂上：房主开广播、客户端开镜像 + 占住两个输入钩子
    ///
    /// 房间没连 / 场景不是战斗就不挂（单机照常）。
    /// </summary>
    public void attach(NetplaySession session, BattleScreen screen)
    {
        detach();
        if (session == null || !GodotObject.IsInstanceValid(session) || !session.is_linked())
        {
            return;
        }
        if (screen == null || !GodotObject.IsInstanceValid(screen))
        {
            return;
        }
        _session = session;
        _screen = screen;
        if (session.is_host())
        {
            AnimationStateMachine.broadcast_enabled = true;
            AnimationStateMachine.mirror_enabled = false;
            BattleCommands.upstream = null;
            DropItem.collect_gate = null;
        }
        else
        {
            // 客户端：画面听房主的；本端逻辑仍跑（状态机会被镜像消息盖回去）
            AnimationStateMachine.broadcast_enabled = false;
            AnimationStateMachine.mirror_enabled = true;
            Entity.reset_entity_id_allocator(MIRROR_ID_BASE);
            // 掉落编号同理：阳光 / 钱的镜像是房主的小号，本端自己造的战利品从高位起，别撞
            DropItem.reset_drop_id_allocator(MIRROR_ID_BASE);
            BattleCommands.upstream = _upload_command;
            DropItem.collect_gate = _upload_pick;
        }
        session.command_received += _on_command_received;
        session.anim_state_received += _on_anim_state_received;
        session.snapshot_received += _on_snapshot_received;
        _snapshot = new NetplaySnapshot();
        _snapshot.setup(session, screen, session.is_host());
        // 挂在战斗场景下：换场时跟着释放，`_ExitTree()` 负责摘闸门
        // 必须延迟一帧：进关事件是在 `BattleScreen._Ready()` 里发的，那时候它还在装子节点
        screen.CallDeferred(Node.MethodName.AddChild, _snapshot);
        // 选卡协商 / 卡槽分块 / 准备流
        _cards = new NetplayCardSync { Name = NetplayCardSync.NODE_NAME };
        _cards.setup(session, screen, session.is_host(), _announce);
        SeedChooserScreen.slot_limit = _cards.slot_limit;
        SeedChooserScreen.start_gate = _cards.start_gate;
        screen.CallDeferred(Node.MethodName.AddChild, _cards);
    }

    /// <summary>退关 / 关房时摘掉：两个静态钩子必须清空，否则单机会一直把操作往外发</summary>
    public void detach()
    {
        if (_session != null && GodotObject.IsInstanceValid(_session))
        {
            _session.command_received -= _on_command_received;
            _session.anim_state_received -= _on_anim_state_received;
            _session.snapshot_received -= _on_snapshot_received;
        }
        if (_snapshot != null && GodotObject.IsInstanceValid(_snapshot))
        {
            _snapshot.QueueFree();
        }
        _snapshot = null;
        if (_cards != null && GodotObject.IsInstanceValid(_cards))
        {
            _cards.QueueFree();
        }
        _cards = null;
        // 选卡钩子是静态的：摘的时候必须清空（否则单机进选卡被联机那一套拦住）
        SeedChooserScreen.slot_limit = null;
        SeedChooserScreen.start_gate = null;
        _session = null;
        _screen = null;
        AnimationStateMachine.broadcast_enabled = false;
        AnimationStateMachine.mirror_enabled = false;
        BattleCommands.upstream = null;
        DropItem.collect_gate = null;
        DropItem.reset_drop_id_allocator(1);
        NetplaySnapshot.uninstall_gates();
    }

    /// <summary>房主下发的战场快照（客户端照着重画）</summary>
    private void _on_snapshot_received(GodotDictionary payload)
    {
        _snapshot?.on_snapshot(payload);
    }

    #endregion

    #region 动画（房主 → 客户端）

    /// <summary>
    /// 房主侧：实体状态变了（`entity.anim_state`）就转发给客户端；客户端 / 单机什么都不做
    /// </summary>
    public void on_entity_anim_state(GodotDictionary payload)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return;
        }
        if (!_session.is_host() || payload == null)
        {
            return;
        }
        _session.send_anim_state(payload.Duplicate());
    }

    /// <summary>客户端侧：按房主给的编号找实体，原样重放那一段（找不到实体就丢）</summary>
    private void _on_anim_state_received(GodotDictionary payload)
    {
        if (_screen == null || !GodotObject.IsInstanceValid(_screen) || payload == null)
        {
            return;
        }
        if (!payload.ContainsKey("entity_id") || !payload.ContainsKey("state"))
        {
            return;
        }
        var entity = Entity.find_by_id(payload["entity_id"].AsInt32());
        if (entity == null || entity.anim_state == null)
        {
            return;
        }
        var state = new StringName(payload["state"].AsString());
        if (GlobalUtils.is_empty_name(state) || !entity.anim_state.has_state(state))
        {
            // 两端登记表不一致（比如客户端还没这个实体 / 这个状态）：静默跳过，别刷日志
            return;
        }
        entity.anim_state.mirror_state(
            state,
            false,
            payload.ContainsKey("restart") && payload["restart"].AsBool(),
            payload.ContainsKey("speed") ? (float)payload["speed"].AsDouble() : AnimationStateMachine.NO_SPEED,
            payload.ContainsKey("blend") ? (float)payload["blend"].AsDouble() : 0.0f);
    }

    #endregion

    #region 操作（客户端 → 房主）

    /// <summary>客户端本地输入被拦下：发一条指令给房主，本地这一下算「用掉了」</summary>
    private bool _upload_command(BattleScreen screen, StringName op, GodotDictionary args)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return false;
        }
        if (_session.is_host())
        {
            return false;
        }
        var command = NetplayCommand.make(op, args ?? new GodotDictionary());
        return _session.send_command(command);
    }

    /// <summary>
    /// 客户端点阳光 / 点钱：上传坐标，本地先把这一颗作废（真正入账以房主回执的 `sun_after` 为准）
    ///
    /// 战利品（`LootDrop`）不在此列：那是结算演出，必须玩家亲手点，不走联机。
    /// </summary>
    private bool _upload_pick(DropItem item)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return false;
        }
        if (_session.is_host() || item == null || !GodotObject.IsInstanceValid(item))
        {
            return false;
        }
        string op;
        if (item is Sun)
        {
            op = BattleCommands.OP_PICK_SUN;
        }
        else if (item is CoinBase && item is not LootDrop)
        {
            op = BattleCommands.OP_PICK_COIN;
        }
        else
        {
            return false;
        }
        if (!_session.send_command(NetplayCommand.make(op, BattleCommands.at_args(item.GlobalPosition))))
        {
            return false;
        }
        // 本地作废：不入账、不放音，等房主的 applied 把阳光数拉回来
        item.mark_picked();
        item.QueueFree();
        return true;
    }

    /// <summary>收到一条指令：房主执行 / 客户端收结果</summary>
    private void _on_command_received(int peer_id, GodotDictionary command)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || command == null)
        {
            return;
        }
        if (_session.is_host())
        {
            _host_execute(peer_id, command);
            return;
        }
        _client_apply(command);
    }

    /// <summary>房主：校验并执行客户端上传的指令，成败都回执</summary>
    private void _host_execute(int peer_id, GodotDictionary command)
    {
        var op = NetplayCommand.op_of(command);
        var op_text = op.ToString();
        if (op_text != BattleCommands.OP_PLANT && op_text != BattleCommands.OP_DIG
            && op_text != BattleCommands.OP_PICK_SUN && op_text != BattleCommands.OP_PICK_COIN)
        {
            return;
        }
        if (_screen == null || !GodotObject.IsInstanceValid(_screen))
        {
            _reply_reject(peer_id, op_text, "房主不在战斗里");
            return;
        }
        var args = NetplayCommand.args_of(command);
        // 卡槽分块：这一笔报的「第几格」必须落在他自己那块里（别人的卡不许种）
        if (op_text == BattleCommands.OP_PLANT && _cards != null && GodotObject.IsInstanceValid(_cards))
        {
            int card_index = args.ContainsKey("index") ? args["index"].AsInt32() : -1;
            if (!_cards.owns_index(peer_id, card_index))
            {
                _reply_reject(peer_id, op_text, "这张卡不在你的卡槽块里");
                return;
            }
        }
        bool ok = BattleCommands.execute(_screen, op, args, out string reject);
        if (!ok)
        {
            _reply_reject(peer_id, op_text, reject);
            return;
        }
        var applied = NetplayCommand.make(NetplayCommand.OP_APPLIED, new GodotDictionary
        {
            { "op", op_text },
            { "args", args },
            { "peer", peer_id },
            { "sun_after", _sun_after() },
            { "coins_after", _coins_after() },
        });
        // 种植要把房主分配的实体编号带下去：客户端给镜像实体套上，两端动画消息才对得上
        if (op_text == BattleCommands.OP_PLANT)
        {
            int lane = args.ContainsKey("lane") ? args["lane"].AsInt32() : -1;
            int col = args.ContainsKey("col") ? args["col"].AsInt32() : -1;
            var plant = _screen.get_battle_manager() != null
                ? _screen.get_battle_manager().get_plant_at(lane, col)
                : null;
            if (plant != null)
            {
                applied["entity_id"] = plant.entity_id;
            }
        }
        // 房主广播给所有客户端（自己的画面已经在本地执行过了）
        _session.send_command(applied);
    }

    private void _reply_reject(int peer_id, string op, string reason)
    {
        var text = string.IsNullOrEmpty(reason) ? "被房主拒绝（没给原因）" : reason;
        _announce?.Invoke($"操作被拒（{op}）：{text}");
        _session?.send_command_to(peer_id, NetplayCommand.make(NetplayCommand.OP_REJECT, new GodotDictionary
        {
            { "op", op },
            { "reason", text },
        }));
    }

    /// <summary>客户端：照房主的回执把本端画面 / 阳光对上</summary>
    private void _client_apply(GodotDictionary command)
    {
        var op = NetplayCommand.op_of(command).ToString();
        var args = NetplayCommand.args_of(command);
        if (op == NetplayCommand.OP_REJECT.ToString())
        {
            var reason = args.ContainsKey("reason") ? args["reason"].AsString() : "";
            var rejected = args.ContainsKey("op") ? args["op"].AsString() : "";
            if (reason.Length > 0)
            {
                _announce?.Invoke($"操作被拒（{rejected}）：{reason}");
            }
            return;
        }
        if (op != NetplayCommand.OP_APPLIED.ToString())
        {
            return;
        }
        if (_screen == null || !GodotObject.IsInstanceValid(_screen))
        {
            return;
        }
        int sun_after = args.ContainsKey("sun_after") ? args["sun_after"].AsInt32() : -1;
        int coins_after = args.ContainsKey("coins_after") ? args["coins_after"].AsInt32() : -1;
        var inner = args.ContainsKey("op") ? args["op"].AsString() : "";
        var inner_args = args.ContainsKey("args") ? args["args"].AsGodotDictionary() : new GodotDictionary();
        // 阳光 / 本关已捡的钱都按房主的值拉齐：入账只在房主那边发生
        var bank = _screen.get_seed_bank();
        if (bank != null && sun_after >= 0)
        {
            bank.set_sun(sun_after);
        }
        if (coins_after >= 0)
        {
            _screen.set_level_coins(coins_after);
        }
        if (inner == BattleCommands.OP_PLANT)
        {
            int index = inner_args.ContainsKey("index") ? inner_args["index"].AsInt32() : -1;
            var card_id = inner_args.ContainsKey("card_id") ? new StringName(inner_args["card_id"].AsString()) : new StringName("");
            int lane = inner_args.ContainsKey("lane") ? inner_args["lane"].AsInt32() : -1;
            int col = inner_args.ContainsKey("col") ? inner_args["col"].AsInt32() : -1;
            var manager = _screen.get_battle_manager();
            var existing = manager != null ? manager.get_plant_at(lane, col) : null;
            if (existing == null)
            {
                // 客户端只在画面上补一株（校验仍走本体同一条路；太阳随后按房主的值覆盖）
                _screen.command_place_plant(index, card_id, lane, col, out string why);
                if (why.Length > 0)
                {
                    Log.Info($"[netplay] 客户端补种没成功（{why}），等下一次状态同步");
                }
                existing = manager != null ? manager.get_plant_at(lane, col) : null;
            }
            if (existing != null && args.ContainsKey("entity_id"))
            {
                existing.adopt_entity_id(args["entity_id"].AsInt32());
            }
            // 客户端补出来的这一株只当画面：行为组件立刻冻住（不等下一份快照）
            if (existing != null && existing.behavior != null && GodotObject.IsInstanceValid(existing.behavior))
            {
                existing.behavior.SetProcess(false);
            }
        }
        else if (inner == BattleCommands.OP_DIG)
        {
            int lane = inner_args.ContainsKey("lane") ? inner_args["lane"].AsInt32() : -1;
            int col = inner_args.ContainsKey("col") ? inner_args["col"].AsInt32() : -1;
            _screen.command_dig(lane, col, out _);
        }
        // 阳光以房主为准（种植物 / 捡阳光之后都拉回同一个数）
    }

    private int _sun_after()
    {
        var bank = _screen != null && GodotObject.IsInstanceValid(_screen) ? _screen.get_seed_bank() : null;
        return bank != null ? bank.get_available_sun() : 0;
    }

    private int _coins_after()
    {
        return _screen != null && GodotObject.IsInstanceValid(_screen) ? _screen.get_level_coins() : 0;
    }

    #endregion
}
