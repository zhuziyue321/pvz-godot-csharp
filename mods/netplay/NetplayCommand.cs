using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Netplay;

/// <summary>
/// 联机指令的**线格式**：一条 `{op, args}` 字典，op 取本类常量，args 按 op 的东西填
///
/// 移植自 `../Dream/mods_builtin/netplay/netplay_command.gd`。房间层（`NetplaySession`）只认
/// 「这是一条合法指令」，不认具体玩法；采集点（卡槽 / 铲子 / 阳光 / 掉落 / 波次）与重放器
/// 按 `op` 分支处理 —— 两边都只依赖这张表，加一条新操作先在这里加常量。
///
/// 阶段一（本仓库当前移植进度）：通道与格式已经通了，但**采集点 / 重放器还没接**
/// （见 `docs/模块/联机.md` 的「还没接上的」）：现在没有任何地方发指令，收到也只记日志。
///
/// 关联：NetplaySession.cs ｜ `docs/模块/联机.md`
/// </summary>
public static class NetplayCommand
{
    /// <summary>点卡（拿在手上）：`{index}`</summary>
    public static readonly StringName OP_CLICK_CARD = "click_card";
    /// <summary>种 / 放卡（客户端上传，房主校验执行）：`{index, card_id, lane, col}`</summary>
    public static readonly StringName OP_PLANT = "plant";
    /// <summary>铲掉一格（客户端上传）：`{lane, col}`</summary>
    public static readonly StringName OP_DIG = "dig";
    /// <summary>点铲子（拿起 / 放下）：`{}`</summary>
    public static readonly StringName OP_CLICK_SHOVEL = "click_shovel";
    /// <summary>点草坪：`{cell, item}`，item = 手持卡下标 / 铲子 / 空</summary>
    public static readonly StringName OP_CLICK_CELL = "click_cell";
    /// <summary>捡阳光：`{x, y}`（阳光节点的全局位置，房主侧按最近一个套）</summary>
    public static readonly StringName OP_PICK_SUN = "pick_sun";
    /// <summary>捡钱：`{x, y}`（按坐标找最近一枚；房主侧真实入账）</summary>
    public static readonly StringName OP_PICK_COIN = "pick_coin";
    /// <summary>房主回执：这条指令执行成功了：`{op, args, peer, entity_id?, sun_after}`</summary>
    public static readonly StringName OP_APPLIED = "applied";
    /// <summary>房主回执：被校验拒了：`{op, reason}`</summary>
    public static readonly StringName OP_REJECT = "reject";
    /// <summary>实体动画状态（房主 → 客户端，画面口径）：`{entity_id, entity, lane, col, state, ...}`</summary>
    public static readonly StringName OP_ANIM = "anim_state";
    /// <summary>天降阳光：`{amount, x, y}`（房主生成后下行，客户端补一朵）</summary>
    public static readonly StringName OP_SUN_SPAWN = "sun_spawn";
    /// <summary>掉钱：`{id, x, y, value}`</summary>
    public static readonly StringName OP_DROP_ITEM = "drop_item";
    /// <summary>捡钱：`{x, y}`</summary>
    public static readonly StringName OP_PICK_DROP = "pick_drop";
    /// <summary>本波放完 / 下一波：`{}`</summary>
    public static readonly StringName OP_WAVE_NEXT = "wave_next";
    /// <summary>传送带补卡：`{index}`</summary>
    public static readonly StringName OP_CARD_SPAWN = "card_spawn";
    /// <summary>本局结束：`{winner, success}`</summary>
    public static readonly StringName OP_BATTLE_FINISHED = "battle_finished";
    /// <summary>僵尸迷阵换位：`{from, to}`</summary>
    public static readonly StringName OP_SWAP_CELL = "swap_cell";
    /// <summary>心跳 / 延迟探测：`{}`</summary>
    public static readonly StringName OP_PING = "ping";

    /// <summary>认得的 op（房间层拿来挡脏数据；新加 op 别忘了加进这张表）</summary>
    private static readonly StringName[] OPS =
    {
        OP_CLICK_CARD, OP_PLANT, OP_DIG, OP_CLICK_SHOVEL, OP_CLICK_CELL, OP_PICK_SUN, OP_PICK_COIN,
        OP_SUN_SPAWN, OP_DROP_ITEM, OP_PICK_DROP, OP_WAVE_NEXT, OP_CARD_SPAWN, OP_BATTLE_FINISHED,
        OP_SWAP_CELL, OP_PING, OP_APPLIED, OP_REJECT, OP_ANIM,
    };

    /// <summary>拼一条指令（args 为空就是空字典）</summary>
    public static GodotDictionary make(StringName op, GodotDictionary args = null)
    {
        return new GodotDictionary
        {
            { "op", op },
            { "args", args ?? new GodotDictionary() },
        };
    }

    /// <summary>这条指令的 op（不合法返回空名）</summary>
    public static StringName op_of(GodotDictionary command)
    {
        if (command == null || !command.ContainsKey("op"))
        {
            return new StringName("");
        }
        return new StringName(command["op"].AsString());
    }

    /// <summary>这条指令的参数（没有就是空字典）</summary>
    public static GodotDictionary args_of(GodotDictionary command)
    {
        if (command == null || !command.ContainsKey("args"))
        {
            return new GodotDictionary();
        }
        return command["args"].AsGodotDictionary();
    }

    /// <summary>
    /// 是不是一条合法指令：有 `op` 且在 <see cref="OPS"/> 里、`args`（给了的话）是字典
    ///
    /// 房间层在 `receive_command` 入口挡一道：来自对端的字典一律当不可信数据。
    /// </summary>
    public static bool is_valid(GodotDictionary command)
    {
        if (command == null || !command.ContainsKey("op"))
        {
            return false;
        }
        var op = new StringName(command["op"].AsString());
        var known = false;
        foreach (var candidate in OPS)
        {
            if (candidate == op)
            {
                known = true;
                break;
            }
        }
        if (!known)
        {
            return false;
        }
        if (command.ContainsKey("args") && command["args"].VariantType != Variant.Type.Dictionary)
        {
            return false;
        }
        return true;
    }

    /// <summary>给日志用的一行写法（`op {k: v, ...}`）</summary>
    public static string describe(GodotDictionary command)
    {
        var op = op_of(command).ToString();
        var args = args_of(command);
        if (args.Count == 0)
        {
            return op;
        }
        var parts = new System.Collections.Generic.List<string>();
        foreach (var key in args.Keys)
        {
            parts.Add($"{key}: {args[key]}");
        }
        return $"{op} {{{string.Join(", ", parts)}}}";
    }
}
