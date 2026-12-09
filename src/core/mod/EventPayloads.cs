using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 强类型事件 payload：发射侧写字段、监听侧仍拿 Dictionary（模组 API 不变）
///
/// 用法（核心代码）：
///     var placing = new PlantPlacingPayload { card_index = 3, lane = 2, col = 4, plant_id = id, sun_cost = 100 };
///     CoreEvents.emit_typed(CoreEvents.BATTLE_PLANT_PLACING, placing);
///     if (placing.cancelled) { ... }
///
/// 约定：
///   · `ToDictionary()` 必须与文档 / SCHEMA 登记的同名事件键一致（键名拼错就是契约漂移）；
///   · `ApplyResults()` 把监听留下的结果键（cancelled / ignored / 被改的输入）回写到字段；
///   · 可选键（如 `free_seed`）只在为真时写进字典，保持「没有这个键」的既有语义。
/// </summary>
public interface IEventPayload
{
    /// <summary>转成总线分发的字典（键名 = 事件契约）</summary>
    GodotDictionary ToDictionary();

    /// <summary>分发结束后把结果键回写到字段</summary>
    void ApplyResults(GodotDictionary payload);
}

/// <summary>`card.use_check`：冷却 / 阳光被拦时问模组，`ignored = true` 视为放行</summary>
public sealed class CardUseCheckPayload : IEventPayload
{
    public int index;
    public CardDef card;
    public StringName card_id;
    public string reason;
    /// <summary>结果：任一监听置 true = 这张卡能用</summary>
    public bool ignored;

    public GodotDictionary ToDictionary()
    {
        return new GodotDictionary
        {
            { "index", index },
            { "card", card },
            { "card_id", card_id },
            { "reason", reason },
            { "ignored", false },
        };
    }

    public void ApplyResults(GodotDictionary payload)
    {
        ignored = payload.ContainsKey(CoreEvents.KEY_IGNORED) && payload[CoreEvents.KEY_IGNORED].AsBool();
    }
}

/// <summary>
/// `battle.plant_placing`：种植前，可取消；监听可改 `plant_id`（换植物）与 `sun_cost`（加价 / 免费）
///
/// 免费种子（拉霸 / 砸罐子）走同一个事件，`card_index = -1`、`free_seed = true`。
/// </summary>
public sealed class PlantPlacingPayload : IEventPayload
{
    public int card_index;
    public int lane;
    public int col;
    public StringName plant_id;
    public int sun_cost;
    public bool free_seed;
    /// <summary>结果：任一监听置 true = 这次种植取消</summary>
    public bool cancelled;

    public GodotDictionary ToDictionary()
    {
        var payload = new GodotDictionary
        {
            { "card_index", card_index },
            { "lane", lane },
            { "col", col },
            { "plant_id", plant_id },
            { "sun_cost", sun_cost },
        };
        if (free_seed)
        {
            payload["free_seed"] = true;
        }
        payload["cancelled"] = false;
        return payload;
    }

    public void ApplyResults(GodotDictionary payload)
    {
        cancelled = payload.ContainsKey(ModEventBus.CANCEL_KEY) && payload[ModEventBus.CANCEL_KEY].AsBool();
        if (payload.ContainsKey("plant_id"))
        {
            plant_id = payload["plant_id"].AsStringName();
        }
        if (payload.ContainsKey("sun_cost"))
        {
            sun_cost = payload["sun_cost"].AsInt32();
        }
    }
}

/// <summary>
/// `battle.zombie_spawning`：出场前，可取消；监听可改 `zombie_id`（换僵尸）与 `lane`（换行）
///
/// 召唤（舞王伴舞）走同一个事件，`summoned = true`（召唤点的行号由召唤者决定，改 `lane` 只影响落地行判定）。
/// </summary>
public sealed class ZombieSpawningPayload : IEventPayload
{
    public StringName zombie_id;
    public int lane;
    public int wave;
    public bool summoned;
    /// <summary>结果：任一监听置 true = 这一只不出场</summary>
    public bool cancelled;

    public GodotDictionary ToDictionary()
    {
        return new GodotDictionary
        {
            { "zombie_id", zombie_id },
            { "lane", lane },
            { "wave", wave },
            { "summoned", summoned },
            { "cancelled", false },
        };
    }

    public void ApplyResults(GodotDictionary payload)
    {
        cancelled = payload.ContainsKey(ModEventBus.CANCEL_KEY) && payload[ModEventBus.CANCEL_KEY].AsBool();
        if (payload.ContainsKey("zombie_id"))
        {
            zombie_id = payload["zombie_id"].AsStringName();
        }
        if (payload.ContainsKey("lane"))
        {
            lane = payload["lane"].AsInt32();
        }
    }
}

/// <summary>`battle.sun_changed`：阳光变动（高频，监听只读）</summary>
public sealed class SunChangedPayload : IEventPayload
{
    public int value;

    public GodotDictionary ToDictionary()
    {
        return new GodotDictionary { { "value", value } };
    }

    public void ApplyResults(GodotDictionary payload)
    {
    }
}
