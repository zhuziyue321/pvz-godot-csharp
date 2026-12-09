using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 战斗操作的**统一指令口**：种植物 / 铲植物 / 捡阳光 / 捡钱币
///
/// 为什么收成一处：本地点击与联机指令必须走**同一套校验**，否则「客户端传一条指令过来」
/// 就成了绕过校验的后门。这里只做两件事：
///   1. `request()`：先问外部权威（联机模组在客户端挂 `upstream`，把请求上交房主），
///      没人接手才在本端 `execute()`；
///   2. `execute()`：把指令翻成本端动作，**全部校验都在本端重做一遍**
///      （格子合法性、卡在不在、冷却好了没、阳光够不够 —— 见 `BattleScreen.command_*`）。
///
/// 关键口径：**拿卡时验过的阳光不算数**。玩家可能拿卡之后阳光被花掉 / 被偷，
/// 所以落地的这一拍必须重新校验（`SeedBank.try_use()` 也会再扣一次，双保险）。
///
/// 关联：BattleScreen.cs 的 `command_*` ｜ mods/netplay ｜ `docs/模块/联机.md`
/// </summary>
public static class BattleCommands
{
    /// <summary>种（或放僵尸卡 / 发坚果 / 迷阵换卡）：`{index, card_id, lane, col}`</summary>
    public const string OP_PLANT = "plant";
    /// <summary>铲掉一格植物：`{lane, col}`</summary>
    public const string OP_DIG = "dig";
    /// <summary>捡阳光：`{x, y}`（画布坐标，房主按最近一个套）</summary>
    public const string OP_PICK_SUN = "pick_sun";
    /// <summary>捡钱币：`{x, y}`</summary>
    public const string OP_PICK_COIN = "pick_coin";

    /// <summary>
    /// 外部权威：返回 true = 这条请求已经由外部接手（联机客户端已上传给房主），本体不要再执行
    ///
    /// 单机 / 房主不挂（null = 本端直接执行）。
    /// </summary>
    public static System.Func<BattleScreen, StringName, GodotDictionary, bool> upstream = null;

    /// <summary>
    /// 问外部权威要不要接手；没人接手返回 false（调用方继续走本地逻辑）
    /// </summary>
    public static bool try_upstream(BattleScreen screen, string op, GodotDictionary args)
    {
        if (upstream == null || screen == null)
        {
            return false;
        }
        return upstream(screen, new StringName(op), args ?? new GodotDictionary());
    }

    /// <summary>
    /// 执行一条指令：先问外部权威，没人接就在本端校验执行
    ///
    /// [param reject] 被拒的原因（成功时为空）；调用方可以拿去给玩家看 / 回给客户端
    /// </summary>
    public static bool request(BattleScreen screen, StringName op, GodotDictionary args, out string reject)
    {
        reject = "";
        if (upstream != null && upstream(screen, op, args ?? new GodotDictionary()))
        {
            // 已上交（客户端）：本地这一下当作「用掉了」，真正生效与否等房主回话
            return true;
        }
        return execute(screen, op, args, out reject);
    }

    /// <summary>
    /// 本端校验并执行（房主 / 单机走这里；客户端的本地输入被 `upstream` 拦在前面）
    /// </summary>
    public static bool execute(BattleScreen screen, StringName op, GodotDictionary args, out string reject)
    {
        reject = "";
        if (screen == null)
        {
            reject = "不在战斗里";
            return false;
        }
        var payload = args ?? new GodotDictionary();
        var op_text = op.ToString();
        if (op_text == OP_PLANT)
        {
            int index = payload.ContainsKey("index") ? payload["index"].AsInt32() : -1;
            var card_id = payload.ContainsKey("card_id") ? new StringName(payload["card_id"].AsString()) : new StringName("");
            int lane = payload.ContainsKey("lane") ? payload["lane"].AsInt32() : -1;
            int col = payload.ContainsKey("col") ? payload["col"].AsInt32() : -1;
            return screen.command_place_plant(index, card_id, lane, col, out reject);
        }
        if (op_text == OP_DIG)
        {
            int lane = payload.ContainsKey("lane") ? payload["lane"].AsInt32() : -1;
            int col = payload.ContainsKey("col") ? payload["col"].AsInt32() : -1;
            return screen.command_dig(lane, col, out reject);
        }
        if (op_text == OP_PICK_SUN || op_text == OP_PICK_COIN)
        {
            float x = payload.ContainsKey("x") ? (float)payload["x"].AsDouble() : 0.0f;
            float y = payload.ContainsKey("y") ? (float)payload["y"].AsDouble() : 0.0f;
            return op_text == OP_PICK_SUN
                ? screen.command_pick_sun(new Vector2(x, y), out reject)
                : screen.command_pick_coin(new Vector2(x, y), out reject);
        }
        reject = $"不认识的战斗指令 {op}";
        return false;
    }

    /// <summary>拼一条种植指令的参数包</summary>
    public static GodotDictionary plant_args(int card_index, StringName card_id, int lane, int col)
    {
        return new GodotDictionary
        {
            { "index", card_index },
            { "card_id", card_id.ToString() },
            { "lane", lane },
            { "col", col },
        };
    }

    /// <summary>拼一条铲除 / 拾取（按格子）的参数包</summary>
    public static GodotDictionary cell_args(int lane, int col)
    {
        return new GodotDictionary { { "lane", lane }, { "col", col } };
    }

    /// <summary>拼一条「按坐标捡东西」的参数包</summary>
    public static GodotDictionary at_args(Vector2 at)
    {
        return new GodotDictionary { { "x", at.X }, { "y", at.Y } };
    }
}
