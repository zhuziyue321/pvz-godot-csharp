using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pvz;

/// <summary>模组事件监听回调：参数就是 payload 本身（可读写）</summary>
public delegate void ModListener(GodotDictionary payload);

/// <summary>
/// 面向模组的进程级事件总线（由 ModLoader.events 暴露）
///
/// 移植自 `src/core/mod/mod_event_bus.gd`，约定不变：
///   · 监听按优先级从高到低依次调用，同优先级按注册先后；
///   · emit() 返回同一个 payload 字典，监听把 payload["cancelled"] 置 true 后中断后续监听；
///   · 发射过程中订阅 / 退订安全（遍历快照）；
///   · 单个监听抛异常只记 error，后面的监听照跑（差异：源版会连带中断整条分发）；
///   · 总线不持有节点、不发信号、不排队（除非显式 emit_deferred）；
///   · 核心命名空间只读：模组只能发 &lt;自己的命名空间&gt;.&lt;动作&gt;。
///
/// C# 侧新增（源版没有）：
///   · `emit_as(source_namespace, ...)`：带来源命名空间发事件，冒充别人的命名空间会被拒；
///     `ModBase.emit()` 走的就是这条，直接调 `emit()` 则不校验来源（核心内部用）；
///   · `emit_typed&lt;T&gt;()`：强类型 payload（见 `EventPayloads.cs`）转字典后分发，
///     分发完把结果键回写到对象上，发射点不用再手写键名；
///   · 分发用缓存的快照数组：没人增删监听时不分发期分配，语义仍是「发射中增删不影响本轮」。
/// </summary>
public sealed class ModEventBus
{
    /// <summary>payload 里的取消标记键</summary>
    public const string CANCEL_KEY = "cancelled";

    public const int PRIORITY_CORE = 1000;
    public const int PRIORITY_EARLY = 100;
    public const int PRIORITY_NORMAL = 0;
    public const int PRIORITY_LATE = -100;

    /// <summary>核心保留命名空间：这些前缀的事件只能由 CoreEvents.Emit() / emit_core() 发</summary>
    public static readonly StringName[] RESERVED_PREFIXES =
    {
        "core", "mod", "registry",
        "battle", "entity", "bullet",
        "card", "hand",
        "user", "settings", "key", "adventure",
        "sound", "save",
    };

    private sealed class Entry
    {
        public ModListener Callback;
        public int Priority;
        public object Owner;
        public ulong Serial;
    }

    /// <summary>一个事件的全部监听 + 分发用快照（增删时置空，下次分发重建）</summary>
    private sealed class Bucket
    {
        public readonly List<Entry> Entries = new();
        public Entry[] Snapshot;

        public void Invalidate()
        {
            Snapshot = null;
        }
    }

    private readonly System.Collections.Generic.Dictionary<StringName, Bucket> _listeners = new();
    private readonly System.Collections.Generic.Dictionary<StringName, int> _emitCounts = new();
    private readonly List<(StringName Event, GodotDictionary Payload)> _deferred = new();
    private bool _traceEnabled;
    private ulong _serial;

    //region 订阅

    /// <summary>
    /// 注册监听；同一事件 + 同一回调重复注册只更新优先级 / 归属，不会重复调用。
    /// owner 可空：传了归属对象后，unsubscribe_owner(owner) 能一次退掉它注册的全部监听。
    /// </summary>
    public void subscribe(StringName @event, ModListener callback, int priority = 0, object owner = null)
    {
        if (callback == null)
        {
            Log.Error($"ModEventBus.subscribe：回调无效（event={@event}）");
            return;
        }
        var key = new StringName(@event);
        if (!_listeners.TryGetValue(key, out var bucket))
        {
            bucket = new Bucket();
            _listeners[key] = bucket;
        }
        var existing = bucket.Entries.FirstOrDefault(e => e.Callback == callback);
        if (existing != null)
        {
            existing.Priority = priority;
            if (owner != null)
            {
                existing.Owner = owner;
            }
            SortBucket(bucket);
            return;
        }
        bucket.Entries.Add(new Entry { Callback = callback, Priority = priority, Owner = owner, Serial = _serial++ });
        SortBucket(bucket);
    }

    /// <summary>撤销一个监听（事件名 + 回调精确匹配；没注册过是安全空操作）</summary>
    public void unsubscribe(StringName @event, ModListener callback)
    {
        var key = new StringName(@event);
        if (!_listeners.TryGetValue(key, out var bucket))
        {
            return;
        }
        for (var i = bucket.Entries.Count - 1; i >= 0; i--)
        {
            if (bucket.Entries[i].Callback == callback)
            {
                bucket.Entries.RemoveAt(i);
            }
        }
        if (bucket.Entries.Count == 0)
        {
            _listeners.Remove(key);
            return;
        }
        bucket.Invalidate();
    }

    /// <summary>按归属对象批量退订：节点 _exit_tree / 模组卸载时一条就够</summary>
    public void unsubscribe_owner(object owner)
    {
        if (owner == null)
        {
            return;
        }
        foreach (var key in _listeners.Keys.ToList())
        {
            var bucket = _listeners[key];
            var removed = false;
            for (var i = bucket.Entries.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(bucket.Entries[i].Owner, owner))
                {
                    bucket.Entries.RemoveAt(i);
                    removed = true;
                }
            }
            if (bucket.Entries.Count == 0)
            {
                _listeners.Remove(key);
            }
            else if (removed)
            {
                bucket.Invalidate();
            }
        }
    }

    //endregion

    //region 分发

    /// <summary>发出一个模组事件（对外口）：事件名必须是 &lt;自己的命名空间&gt;.&lt;动作&gt;</summary>
    public GodotDictionary emit(StringName @event, GodotDictionary payload = null)
    {
        return emit_as(default, @event, payload);
    }

    /// <summary>
    /// 带来源命名空间发事件：`&lt;source_namespace&gt;.xxx` 之外的命名空间一律拒绝（防冒用）
    ///
    /// 模组走 `ModBase.emit()`（自带自己的命名空间）；核心 / 内部调用用 `emit()`（空来源，不校验）。
    /// </summary>
    public GodotDictionary emit_as(StringName source_namespace, StringName @event, GodotDictionary payload = null)
    {
        payload ??= new GodotDictionary();
        if (!AcceptsModEvent(@event))
        {
            return payload;
        }
        if (!GlobalUtils.is_empty_name(source_namespace))
        {
            var text = @event.ToString();
            var prefix = new StringName(text[..text.IndexOf('.')]);
            if (prefix != source_namespace)
            {
                Log.Error($"ModEventBus：模组「{source_namespace}」不能发命名空间「{prefix}」的事件「{text}」");
                return payload;
            }
        }
        return Dispatch(@event, payload);
    }

    /// <summary>
    /// 强类型 payload 分发（核心事件用）：先转字典再走同一条分发，结束后把结果键回写到对象
    ///
    /// 监听侧拿到的仍是 Dictionary（模组 API 不变）；发射侧拿到强类型字段。
    /// </summary>
    public GodotDictionary emit_typed<T>(StringName @event, T payload, GodotDictionary dict = null) where T : class, IEventPayload
    {
        var built = dict ?? payload.ToDictionary();
        var result = Dispatch(@event, built);
        payload.ApplyResults(result);
        return result;
    }

    /// <summary>发一个核心事件（只给 CoreEvents.Emit() 用；不做命名空间检查）</summary>
    public GodotDictionary emit_core(StringName @event, GodotDictionary payload = null)
    {
        return Dispatch(@event, payload ?? new GodotDictionary());
    }

    /// <summary>下一帧再发（表现类事件用；核心玩法事件必须用同步的 emit()）</summary>
    public void emit_deferred(StringName @event, GodotDictionary payload = null)
    {
        if (!AcceptsModEvent(@event))
        {
            return;
        }
        _deferred.Add((new StringName(@event), payload ?? new GodotDictionary()));
    }

    /// <summary>下一帧再发一个核心事件（只给 CoreEvents.EmitDeferred() 用）</summary>
    public void emit_deferred_core(StringName @event, GodotDictionary payload = null)
    {
        _deferred.Add((new StringName(@event), payload ?? new GodotDictionary()));
    }

    /// <summary>把 emit_deferred() 攒下的事件按先后发出去（ModLoader._process() 每帧调）</summary>
    public void flush_deferred()
    {
        if (_deferred.Count == 0)
        {
            return;
        }
        var queue = _deferred.ToList();
        _deferred.Clear();
        foreach (var (evt, payload) in queue)
        {
            Dispatch(evt, payload);
        }
    }

    private GodotDictionary Dispatch(StringName @event, GodotDictionary payload)
    {
        var key = new StringName(@event);
        _emitCounts[key] = (_emitCounts.TryGetValue(key, out var count) ? count : 0) + 1;
        if (!_listeners.TryGetValue(key, out var bucket))
        {
            if (_traceEnabled)
            {
                Log.Info($"[事件] {key}（监听 0）");
            }
            return payload;
        }
        // 快照只在「有监听增删」后重建：稳态分发不分配；本轮增删不影响正在跑的循环
        var snapshot = bucket.Snapshot ??= bucket.Entries.ToArray();
        if (_traceEnabled)
        {
            var keys = string.Join(", ", payload.Keys.Select(k => k.ToString()));
            Log.Info($"[事件] {key}（监听 {snapshot.Length}，键 {keys}）");
        }
        var hasDead = false;
        foreach (var entry in snapshot)
        {
            if (!IsAlive(entry))
            {
                hasDead = true;
                continue;
            }
            // 一个模组炸了不该带走核心玩法：记 error 后继续发给下一个监听。
            // 差异：源版（GDScript）里 Callable 报错会中断整条分发。
            try
            {
                entry.Callback(payload);
            }
            catch (Exception ex)
            {
                Log.Error($"ModEventBus：监听执行出错（event={key}）：{ex.GetType().Name}: {ex.Message}");
            }
            if (payload.ContainsKey(CANCEL_KEY) && payload[CANCEL_KEY].AsBool())
            {
                break;
            }
        }
        if (hasDead)
        {
            Prune(key);
        }
        return payload;
    }

    /// <summary>这个事件有没有监听者（用于「没人听就别构造昂贵 payload」）</summary>
    public bool has_listeners(StringName @event)
    {
        var key = new StringName(@event);
        if (!_listeners.TryGetValue(key, out var bucket))
        {
            return false;
        }
        foreach (var entry in bucket.Entries)
        {
            if (IsAlive(entry))
            {
                return true;
            }
        }
        Prune(key);
        return false;
    }

    /// <summary>某事件当前有效的监听个数</summary>
    public int get_listener_count(StringName @event)
    {
        var key = new StringName(@event);
        return _listeners.TryGetValue(key, out var bucket) ? bucket.Entries.Count(IsAlive) : 0;
    }

    /// <summary>清空全部监听（只给 ModLoader.unload_all() 用）</summary>
    public void clear()
    {
        _listeners.Clear();
        _emitCounts.Clear();
        _deferred.Clear();
    }

    //endregion

    //region 诊断

    public void set_trace(bool enabled)
    {
        _traceEnabled = enabled;
    }

    public bool is_tracing()
    {
        return _traceEnabled;
    }

    /// <summary>每事件监听数 + emit 次数（调试页 / 探针用）</summary>
    public GodotDictionary get_stats()
    {
        var events = new GodotDictionary();
        var totalEmits = 0;
        foreach (var key in _listeners.Keys)
        {
            _emitCounts.TryGetValue(key, out var emits);
            events[key] = new GodotDictionary
            {
                { "listeners", get_listener_count(key) },
                { "emits", emits },
            };
            totalEmits += emits;
        }
        foreach (var key in _emitCounts.Keys)
        {
            if (events.ContainsKey(key))
            {
                continue;
            }
            events[key] = new GodotDictionary
            {
                { "listeners", 0 },
                { "emits", _emitCounts[key] },
            };
            totalEmits += _emitCounts[key];
        }
        return new GodotDictionary
        {
            { "events", events },
            { "event_count", events.Count },
            { "total_emits", totalEmits },
            { "deferred", _deferred.Count },
            { "tracing", _traceEnabled },
        };
    }

    /// <summary>清空 emit 计数</summary>
    public void reset_stats()
    {
        _emitCounts.Clear();
    }

    //endregion

    /// <summary>模组事件名校验：必须有 &lt;namespace&gt;.&lt;action&gt;，且 namespace 不能是核心保留前缀</summary>
    private bool AcceptsModEvent(StringName @event)
    {
        var text = @event.ToString();
        var dot = text.IndexOf('.');
        if (dot <= 0 || dot >= text.Length - 1)
        {
            Log.Error($"ModEventBus：模组事件名必须是 <命名空间>.<动作>（收到「{text}」）");
            return false;
        }
        var prefix = new StringName(text[..dot]);
        if (RESERVED_PREFIXES.Contains(prefix))
        {
            Log.Error($"ModEventBus：模组不能发核心命名空间的事件「{text}」（核心事件走 CoreEvents.Emit()）");
            return false;
        }
        return true;
    }

    private static bool IsAlive(Entry entry)
    {
        if (entry.Callback == null)
        {
            return false;
        }
        if (entry.Owner is GodotObject godotObject)
        {
            return GodotObject.IsInstanceValid(godotObject);
        }
        return true;
    }

    /// <summary>清掉某事件里已经失效的回调</summary>
    private void Prune(StringName key)
    {
        if (!_listeners.TryGetValue(key, out var bucket))
        {
            return;
        }
        var removed = false;
        for (var i = bucket.Entries.Count - 1; i >= 0; i--)
        {
            if (!IsAlive(bucket.Entries[i]))
            {
                bucket.Entries.RemoveAt(i);
                removed = true;
            }
        }
        if (bucket.Entries.Count == 0)
        {
            _listeners.Remove(key);
        }
        else if (removed)
        {
            bucket.Invalidate();
        }
    }

    /// <summary>按优先级降序排序（同优先级保持注册顺序）</summary>
    private static void SortBucket(Bucket bucket)
    {
        var sorted = bucket.Entries.OrderByDescending(e => e.Priority).ThenBy(e => e.Serial).ToList();
        bucket.Entries.Clear();
        bucket.Entries.AddRange(sorted);
        bucket.Invalidate();
    }
}
