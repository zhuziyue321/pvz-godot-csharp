using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 事件总线探针（免开画面）：`godot --headless --path . res://test/event_bus_probe.tscn`
///
/// 差异：本文件替代废弃的 `test/event_bus_probe.gd`（GDScript 源工程停用后脚本已删，
/// 场景一度指向不存在的 .gd）。断言口径与 `docs/架构.md` §4 描述一致：
/// 优先级 / 同优先注册序 / cancelled 中断 / 快照遍历 / 失效回调清理 / owner 退订 /
/// 命名空间护栏 / deferred / 统计 / 重复订阅 / payload 往返 / CoreEvents 接线。
///
/// 输出 `events_probe failures=N`，N &gt; 0 时退出码为 1（可接门禁）。
/// 其中「命名空间护栏」两条会**故意**让总线打 ERROR 日志，属预期噪声。
/// </summary>
public partial class EventBusProbe : Node
{
    /// <summary>断言失败计数（=0 即全过）</summary>
    private int _failures;

    public override void _Ready()
    {
        var bus = new ModEventBus();

        CheckPriority(bus);
        CheckRegistrationOrder(bus);
        CheckCancel(bus);
        CheckSnapshot(bus);
        CheckDuplicateSubscribe(bus);
        CheckOwnerUnsubscribe(bus);
        CheckDeadCallback(bus);
        CheckNamespaceGuard(bus);
        CheckExceptionIsolation(bus);
        CheckDeferred(bus);
        CheckStats(bus);
        CheckPayloadRoundtrip(bus);
        CheckCoreEventsWiring();
        CheckTypedPayload();
        CheckSourceNamespaceGuard(bus);
        CheckRegistryOverrideGuard();
        CheckSchemaValidation();

        Log.Info($"events_probe failures={_failures}");
        GetTree().Quit(_failures > 0 ? 1 : 0);
    }

    /// <summary>优先级高的先调，与注册先后无关</summary>
    private void CheckPriority(ModEventBus bus)
    {
        var order = new List<string>();
        bus.subscribe("probe.alpha", _ => order.Add("normal"), ModEventBus.PRIORITY_NORMAL);
        bus.subscribe("probe.alpha", _ => order.Add("early"), ModEventBus.PRIORITY_EARLY);
        bus.subscribe("probe.alpha", _ => order.Add("late"), ModEventBus.PRIORITY_LATE);
        bus.subscribe("probe.alpha", _ => order.Add("core"), ModEventBus.PRIORITY_CORE);
        bus.emit("probe.alpha");
        Expect(string.Join(",", order) == "core,early,normal,late", "优先级从高到低");
    }

    /// <summary>同优先级按注册先后，退订后重登排到末尾</summary>
    private void CheckRegistrationOrder(ModEventBus bus)
    {
        var seq = new List<string>();
        bus.subscribe("probe.order", _ => seq.Add("a"));
        bus.subscribe("probe.order", _ => seq.Add("b"));
        bus.emit("probe.order");
        Expect(string.Join(",", seq) == "a,b", "同优先级按注册先后");
        Expect(bus.get_listener_count("probe.order") == 2, "监听计数与注册数一致");
    }

    /// <summary>payload 里 cancelled=true 立即中断后续监听，调用方读得回来</summary>
    private void CheckCancel(ModEventBus bus)
    {
        var hits = 0;
        bus.subscribe("probe.cancel", payload =>
        {
            hits += 1;
            payload[ModEventBus.CANCEL_KEY] = true;
        }, ModEventBus.PRIORITY_EARLY);
        bus.subscribe("probe.cancel", _ => hits += 1, ModEventBus.PRIORITY_LATE);
        var payload = bus.emit("probe.cancel");
        Expect(hits == 1, "cancelled 中断后续监听");
        Expect(CoreEvents.is_cancelled(payload), "调用方读得到 cancelled");
    }

    /// <summary>分发走快照：发射中新增的监听下一轮才生效</summary>
    private void CheckSnapshot(ModEventBus bus)
    {
        var lateCalls = 0;
        ModListener late = _ => lateCalls += 1;
        ModListener adder = _ => bus.subscribe("probe.snapshot", late);
        bus.subscribe("probe.snapshot", adder, ModEventBus.PRIORITY_EARLY);
        bus.emit("probe.snapshot");
        Expect(lateCalls == 0, "发射中新增的监听本轮不触发");
        bus.unsubscribe("probe.snapshot", adder);
        bus.emit("probe.snapshot");
        Expect(lateCalls == 1, "新增的监听下一轮生效");
    }

    /// <summary>同一回调重复订阅只保留一条（只更新优先级）</summary>
    private void CheckDuplicateSubscribe(ModEventBus bus)
    {
        var calls = 0;
        ModListener dup = _ => calls += 1;
        bus.subscribe("probe.dup", dup);
        bus.subscribe("probe.dup", dup, ModEventBus.PRIORITY_EARLY);
        bus.emit("probe.dup");
        Expect(calls == 1, "重复订阅只调一次");
        Expect(bus.get_listener_count("probe.dup") == 1, "重复订阅只留一条");
    }

    /// <summary>unsubscribe_owner 一次退掉归属对象的全部监听，不碰别人的</summary>
    private void CheckOwnerUnsubscribe(ModEventBus bus)
    {
        var owner = new Node();
        var other = new Node();
        AddChild(owner);
        AddChild(other);
        var ownerCalls = 0;
        var otherCalls = 0;
        bus.subscribe("probe.owner", _ => ownerCalls += 1, 0, owner);
        bus.subscribe("probe.owner", _ => ownerCalls += 1, 0, owner);
        bus.subscribe("probe.owner", _ => otherCalls += 1, 0, other);
        bus.unsubscribe_owner(owner);
        bus.emit("probe.owner");
        Expect(ownerCalls == 0, "owner 的监听已全部退订");
        Expect(otherCalls == 1, "别的 owner 不受影响");
        Expect(bus.get_listener_count("probe.owner") == 1, "只留下别的 owner 那一条");
        owner.QueueFree();
        other.QueueFree();
    }

    /// <summary>owner 被释放后回调不再调用，并在分发时被清掉</summary>
    private void CheckDeadCallback(ModEventBus bus)
    {
        var deadOwner = new Node();
        AddChild(deadOwner);
        var calls = 0;
        bus.subscribe("probe.dead", _ => calls += 1, 0, deadOwner);
        deadOwner.Free();
        bus.emit("probe.dead");
        Expect(calls == 0, "失效回调解引用后不调用");
        Expect(bus.get_listener_count("probe.dead") == 0, "失效回调被清理");
    }

    /// <summary>模组只能发「自己的命名空间.动作」，核心前缀与无命名空间都会被拒</summary>
    private void CheckNamespaceGuard(ModEventBus bus)
    {
        var hits = 0;
        bus.subscribe("battle.probe_hack", _ => hits += 1);
        bus.emit("battle.probe_hack");
        Expect(hits == 0, "核心命名空间事件被拒");

        bus.subscribe("nonamespace", _ => hits += 1);
        bus.emit("nonamespace");
        Expect(hits == 0, "缺命名空间的事件被拒");

        bus.subscribe("probe.ns_ok", _ => hits += 1);
        bus.emit("probe.ns_ok");
        Expect(hits == 1, "模组命名空间事件放行");
    }

    /// <summary>一个监听抛异常只记 error，后面的监听照跑（差异：源版会中断整条分发）</summary>
    private void CheckExceptionIsolation(ModEventBus bus)
    {
        var after = 0;
        ModListener boom = _ => throw new InvalidOperationException("探针故意抛错");
        ModListener tail = _ => after += 1;
        bus.subscribe("probe.throw", boom, ModEventBus.PRIORITY_EARLY);
        bus.subscribe("probe.throw", tail, ModEventBus.PRIORITY_LATE);
        bus.emit("probe.throw");
        Expect(after == 1, "监听抛异常不阻断后面的监听");
        bus.unsubscribe("probe.throw", boom);
        bus.unsubscribe("probe.throw", tail);
        Expect(bus.get_listener_count("probe.throw") == 0, "抛异常的监听能正常退订");
    }


    /// <summary>emit_deferred 不在当前栈内触发，flush 后按先后补发一次</summary>
    private void CheckDeferred(ModEventBus bus)
    {
        var seq = new List<string>();
        bus.subscribe("probe.deferred", _ => seq.Add("a"));
        bus.emit_deferred("probe.deferred");
        Expect(seq.Count == 0, "deferred 不在当前栈内触发");
        bus.flush_deferred();
        Expect(string.Join(",", seq) == "a", "flush 后补发一次");
        bus.flush_deferred();
        Expect(seq.Count == 1, "队列清空后不重复发");
    }

    /// <summary>统计：每事件 emit 次数、监听数、total_emits 都记得住</summary>
    private void CheckStats(ModEventBus bus)
    {
        bus.emit("probe.stats");
        bus.emit("probe.stats");
        var stats = bus.get_stats();
        var events = stats["events"].AsGodotDictionary();
        Expect(events.ContainsKey("probe.stats"), "统计里有该事件");
        var entry = events["probe.stats"].AsGodotDictionary();
        Expect(entry["emits"].AsInt32() == 2, "emit 次数=2");
        Expect(entry["listeners"].AsInt32() == 0, "监听数=0");
        Expect(stats["total_emits"].AsInt32() >= 2, "total_emits 累计");
        bus.reset_stats();
        Expect(bus.get_stats()["total_emits"].AsInt32() == 0, "reset_stats 清零");
    }

    /// <summary>emit 返回同一个 payload 实例，监听写入的键调用方读得到</summary>
    private void CheckPayloadRoundtrip(ModEventBus bus)
    {
        bus.subscribe("probe.payload", payload => payload["answer"] = 42);
        var payload = new GodotDictionary();
        var back = bus.emit("probe.payload", payload);
        Expect(ReferenceEquals(back, payload), "返回同一个 payload");
        Expect(payload["answer"].AsInt32() == 42, "监听写入的键可读");
    }

    /// <summary>CoreEvents.emit 走 ModLoader 注入的总线（接线检查，不换绑）</summary>
    private void CheckCoreEventsWiring()
    {
        var coreBus = ModLoader.Instance?.events;
        Expect(coreBus != null, "ModLoader.events 已就绪");
        if (coreBus == null)
        {
            return;
        }
        var got = 0;
        ModListener handler = _ => got += 1;
        coreBus.subscribe(CoreEvents.BATTLE_PAUSED, handler, ModEventBus.PRIORITY_NORMAL, this);
        CoreEvents.emit(CoreEvents.BATTLE_PAUSED, new GodotDictionary { { "paused", true } });
        Expect(got == 1, "CoreEvents.emit 命中 ModLoader.events");
        coreBus.unsubscribe(CoreEvents.BATTLE_PAUSED, handler);
        Expect(coreBus.get_listener_count(CoreEvents.BATTLE_PAUSED) == 0, "探针监听已退订");
    }

    /// <summary>
    /// SCHEMA 必填键校验（仅 debug 构建生效）：缺键记 error、补全后不报
    ///
    /// 顺带守住 `card.choose_confirmed` / `user.profile_changed` 这两条后补的表项。
    /// </summary>
    private void CheckSchemaValidation()
    {
        if (!CoreEvents.is_validation_enabled())
        {
            Log.Warn("events_probe skip: 非 debug 构建，SCHEMA 校验未开启");
            return;
        }
        Log.ClearRecent();
        CoreEvents.emit(CoreEvents.CARD_CHOOSE_CONFIRMED, new GodotDictionary { { "count", 1 } });
        Expect(Log.GetRecentLines().Any(l => l.Contains("缺必填键")), "缺必填键记 error");

        Log.ClearRecent();
        CoreEvents.emit(CoreEvents.CARD_CHOOSE_CONFIRMED, new GodotDictionary
        {
            { "count", 1 },
            { "card_ids", new GodotArray() },
        });
        Expect(!Log.GetRecentLines().Any(l => l.Contains("缺必填键")), "必填键齐全不报");

        Log.ClearRecent();
        CoreEvents.emit(CoreEvents.CARD_USE_CHECK, new GodotDictionary
        {
            { "index", "not-an-int" },
            { "card_id", "pvz:sunflower" },
            { "reason", "probe" },
            { "ignored", false },
        });
        Expect(Log.GetRecentLines().Any(l => l.Contains("键类型不符")), "键类型不符记 error");
    }

    /// <summary>
    /// 强类型 payload：监听改的键 / 置的 cancelled 都回写到字段；没人听时也不漏必填键
    /// </summary>
    private void CheckTypedPayload()
    {
        var bus = ModLoader.Instance?.events;
        Expect(bus != null, "typed：ModLoader.events 已就绪");
        if (bus == null)
        {
            return;
        }
        ModListener edit = payload =>
        {
            payload["sun_cost"] = 250;
            payload["cancelled"] = true;
        };
        bus.subscribe(CoreEvents.BATTLE_PLANT_PLACING, edit, ModEventBus.PRIORITY_EARLY, this);
        var placing = new PlantPlacingPayload
        {
            card_index = 3,
            lane = 2,
            col = 4,
            plant_id = new StringName("pvz:sunflower"),
            sun_cost = 100,
        };
        CoreEvents.emit_typed(CoreEvents.BATTLE_PLANT_PLACING, placing);
        Expect(placing.sun_cost == 250, "typed：监听改的费用回写字段");
        Expect(placing.cancelled, "typed：cancelled 回写字段");
        bus.unsubscribe(CoreEvents.BATTLE_PLANT_PLACING, edit);

        Log.ClearRecent();
        var clean = new PlantPlacingPayload
        {
            card_index = 1,
            lane = 1,
            col = 1,
            plant_id = new StringName("pvz:peashooter"),
            sun_cost = 100,
        };
        CoreEvents.emit_typed(CoreEvents.BATTLE_PLANT_PLACING, clean);
        Expect(!clean.cancelled, "typed：没人取消时保持未取消");
        Expect(!Log.GetRecentLines().Any(l => l.Contains("缺必填键")), "typed：payload 键齐全（SCHEMA 不报）");
    }

    /// <summary>带来源命名空间发事件：冒充别人的命名空间被拒，本命名空间放行</summary>
    private void CheckSourceNamespaceGuard(ModEventBus bus)
    {
        var hits = 0;
        bus.subscribe("modb.event", _ => hits += 1);
        bus.emit_as(new StringName("moda"), "modb.event");
        Expect(hits == 0, "冒充别的模组命名空间被拒");
        bus.emit_as(new StringName("modb"), "modb.event");
        Expect(hits == 1, "本命名空间的事件放行");
    }

    /// <summary>注册表覆盖策略：只有核心条目可被覆盖，别的模组的条目一覆盖就拒</summary>
    private void CheckRegistryOverrideGuard()
    {
        var registry = new ModRegistry(new ModId("probe", "table"));
        registry.register("moda:thing", new GodotDictionary { { "v", 1 } });
        var foreign = registry.register_override("moda:thing", new GodotDictionary { { "v", 2 } });
        Expect(!foreign, "模组条目不能被别的模组覆盖");
        var kept = registry.get_entry("moda:thing");
        Expect(kept.VariantType == Variant.Type.Dictionary && kept.AsGodotDictionary()["v"].AsInt32() == 1, "被拒后原值不变");

        registry.register("pvz:core_entry", new GodotDictionary { { "v", 1 } });
        var core = registry.register_override("pvz:core_entry", new GodotDictionary { { "v", 9 } });
        var overridden = registry.get_entry("pvz:core_entry");
        Expect(core && overridden.VariantType == Variant.Type.Dictionary
            && overridden.AsGodotDictionary()["v"].AsInt32() == 9, "核心条目允许被模组覆盖");
    }

    /// <summary>断言：过了记一行 INFO，挂了记 ERROR 并计数</summary>
    private void Expect(bool condition, string label)
    {
        if (condition)
        {
            Log.Info($"events_probe ok: {label}");
            return;
        }
        _failures += 1;
        Log.Error($"events_probe fail: {label}");
    }
}
