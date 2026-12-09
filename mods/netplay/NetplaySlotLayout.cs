using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Netplay;

/// <summary>
/// 联机的**卡槽分块**：出战卡槽按人数切成若干块，每人一块（纯数据、无节点依赖）
///
/// 为什么要有「块」：卡与冷却只存在**房主**那一局里（全局一份），两个人各有各的卡 ⇒
/// 必须说清「这一格是谁的」，否则谁都能种别人的卡。分块就是这句话的答案：每人一段，
/// 客户端种植时报「卡槽第几格」，房主验「这一格落在谁的块里」再照本体那套判合法。
///
/// 三层口径（别混）：
///   1. **宽度** <see cref="block_widths"/>：卡槽格数按人数尽量均分 —— 每人最多能选几张；
///   2. **合并卡表** <see cref="compose"/>：各人选的卡按块顺序拼成一份，房主的卡槽里就是这一份；
///   3. **归属** <see cref="owns_index"/>：某个下标是不是落在某个人的块里（房主验种植用）。
///
/// 切法照 Dream 的 `NetplaySlotLayout`：第 i 块的宽度 = `floor((i+1)*S/P) - floor(i*S/P)`，
/// 零头落在**靠后**的块上（房主占第 0 块，所以房主那一块永远是最小的那个）。
///
/// 关联：`NetplayCardSync.cs` ｜ `docs/模块/联机.md`
/// </summary>
public static class NetplaySlotLayout
{
    /// <summary>
    /// 卡槽容量按人数切成若干块（尽量均分）：返回每块的宽度
    ///
    /// `S=6, P=2` ⇒ 3+3；`S=7, P=2` ⇒ 3+4；`S=5, P=3` ⇒ 1+2+2。
    /// 容量或人数非正返回空表。
    /// </summary>
    public static int[] block_widths(int capacity, int players)
    {
        if (capacity <= 0 || players <= 0)
        {
            return System.Array.Empty<int>();
        }
        var widths = new int[players];
        for (var i = 0; i < players; i++)
        {
            widths[i] = _boundary(capacity, i + 1, players) - _boundary(capacity, i, players);
        }
        // 容量比人数还少时上面会切出 0 宽的块：把空块并给最后一块宽的，别留「0 张」的人
        var nonEmpty = 0;
        foreach (var width in widths)
        {
            if (width > 0)
            {
                nonEmpty += 1;
            }
        }
        if (nonEmpty < players)
        {
            var fixedWidths = new int[nonEmpty];
            var cursor = 0;
            foreach (var width in widths)
            {
                if (width > 0)
                {
                    fixedWidths[cursor++] = width;
                }
            }
            return fixedWidths;
        }
        return widths;
    }

    /// <summary>第 [param index] 条分界线在卡槽里的位置（整数除法 = 向下取整）</summary>
    private static int _boundary(int capacity, int index, int players)
    {
        return (int)System.Math.Floor((float)index * capacity / players);
    }

    /// <summary>
    /// 分块方案：`{peer_id = 该人那块能放几张}`（房主排第一个，其余按 peer id 升序）
    ///
    /// 人数多于容量时只给前「容量」个人各 1 张（后面的人 0 张 = 观战），不切 0 宽的块。
    /// </summary>
    public static GodotDictionary plan_of(GodotArray peer_ids, int capacity)
    {
        var plan = new GodotDictionary();
        var widths = block_widths(capacity, peer_ids.Count);
        for (var i = 0; i < peer_ids.Count; i++)
        {
            var peer_id = peer_ids[i].AsInt32();
            plan[peer_id] = i < widths.Length ? widths[i] : 0;
        }
        return plan;
    }

    /// <summary>
    /// 把各人选的卡按块顺序拼成一份，并算出每块在合并卡表里的范围
    ///
    /// [param blocks] 每项 `{peer = int, cards = Array[StringName]}`（房主排第一个）
    /// [return] `{cards: Array[StringName], ranges: {peer = {start, count}}}`
    ///
    /// 范围按**实际选到的张数**切：合并卡表是紧凑的（不留空格），每个人的卡连成一段，
    /// 否则「第几格属于谁」就没法判了。「尽量均分」落在宽度那一层。
    /// </summary>
    public static GodotDictionary compose(GodotArray blocks)
    {
        var cards = new GodotArray();
        var ranges = new GodotDictionary();
        foreach (var raw in blocks)
        {
            if (raw.VariantType != Variant.Type.Dictionary)
            {
                continue;
            }
            var block = raw.AsGodotDictionary();
            var peer_id = block.ContainsKey("peer") ? block["peer"].AsInt32() : 0;
            var start = cards.Count;
            if (block.ContainsKey("cards") && block["cards"].VariantType == Variant.Type.Array)
            {
                foreach (var item in block["cards"].AsGodotArray())
                {
                    var id = new StringName(item.AsString());
                    if (GlobalUtils.is_empty_name(id))
                    {
                        continue;
                    }
                    cards.Add(id);
                }
            }
            ranges[peer_id] = new GodotDictionary
            {
                { "start", start },
                { "count", cards.Count - start },
            };
        }
        return new GodotDictionary
        {
            { "cards", cards },
            { "ranges", ranges },
        };
    }

    /// <summary>
    /// 卡槽第 [param index] 格是不是落在 [param peer_id] 那一块里
    ///
    /// 房主验种植就靠这一句：**不属于这个人的块 ⇒ 这一笔不认**（别人的卡不许种）。
    /// </summary>
    public static bool owns_index(GodotDictionary ranges, int peer_id, int index)
    {
        if (ranges == null || index < 0 || !ranges.ContainsKey(peer_id))
        {
            return false;
        }
        if (ranges[peer_id].VariantType != Variant.Type.Dictionary)
        {
            return false;
        }
        var block = ranges[peer_id].AsGodotDictionary();
        var start = block.ContainsKey("start") ? block["start"].AsInt32() : -1;
        var count = block.ContainsKey("count") ? block["count"].AsInt32() : 0;
        return start >= 0 && count > 0 && index >= start && index < start + count;
    }

    /// <summary>某人那块在合并卡表里的范围（没有就返回空字典）</summary>
    public static GodotDictionary range_of(GodotDictionary ranges, int peer_id)
    {
        if (ranges == null || !ranges.ContainsKey(peer_id) || ranges[peer_id].VariantType != Variant.Type.Dictionary)
        {
            return new GodotDictionary();
        }
        return ranges[peer_id].AsGodotDictionary();
    }
}
