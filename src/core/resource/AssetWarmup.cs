using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 后台角色预热队列：把「进关后才会用到的角色动画场景」提前丢给线程加载
///
/// 为什么单独一个类：`assets/reanim` 下的僵尸 / 植物场景是 R2GA 从 reanim 转出来的单文件场景，
/// 一份就带两千多条动画轨道（`Zombie.tscn` 3.8 MB 文本 / 解析 ~2 s，`Zombie_boss.tscn` 10 MB / ~5 s），
/// 而贴图只占几十毫秒 —— 真正的卡顿全在**首次解析场景**上。同步读 = 生成那一帧硬卡几秒，
/// 这正是「第一只僵尸出来很卡」的原因。
///
/// 所以拆成两段：
///   1. **调用方**（`BattleScreen`）在进关时按本关实际内容点名要预热哪些场景（出怪表 / 选卡）；
///   2. 本类把清单挂在**挂在根节点**的后台队列上，用 `ResourceLoader.load_threaded_request()`
///      在 worker 线程解析，主线程每帧只轮询状态、收结果塞进 `AssetRegistry`。
/// 走到第一只僵尸该出场时（首波通常进关后十几秒），场景已经在缓存里，
/// 生成那一下只剩 `PackedScene.instantiate()`（实测 4 ms）。
///
/// 要点：
///   · **在途 4 条**：再多会和主线程抢 CPU / 磁盘，反而把战斗帧率拖下去；4 条足够在首波前读完几种僵尸。
///   · 挂在 `SceneTree.root` 下、`ProcessMode = Always`：过场 / 暂停时也要继续读，切场景也不会被一起释放。
///   · [method warm] 排队、[method prioritize] 插队（进关时把本关候选卡提到最前，选卡界面就等着这批）。
///   · 队列空了就 `QueueFree()` 自己收场，不常驻。
///   · 加载失败（资源被裁掉 / 类型不支持线程加载）当场退回同步读并继续下一条，不阻塞也不抛。
/// </summary>
public partial class AssetWarmup : Node
{
    /// <summary>同时在途的线程加载请求数（刻意小于标题画面的 8：后台预热不能抢战斗帧）</summary>
    private const int MAX_IN_FLIGHT = 4;

    /// <summary>当前活着的队列节点（队列空了会自己 queue_free 掉，这里跟着清空）</summary>
    private static AssetWarmup _instance;

    /// <summary>待派发的路径</summary>
    private readonly List<string> _queue = new();
    /// <summary>已经入过队的路径（同一个场景被多张卡点到时只读一次）</summary>
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    /// <summary>已派发、还没取回结果的路径</summary>
    private readonly List<string> _in_flight = new();
    /// <summary>本次要读的总条数 / 已读完条数（只用于收尾日志）</summary>
    private int _total;
    private int _done;
    private ulong _started_msec;

    /// <summary>
    /// 把一批场景 / 资源路径排进后台预热队列（空清单 / 已缓存的条目会被跳过，重复调用安全）
    /// </summary>
    public static void warm(IEnumerable<string> paths)
    {
        if (paths == null)
        {
            return;
        }
        AssetWarmup instance = null;
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("res://", StringComparison.Ordinal))
            {
                continue;
            }
            if (AssetRegistry.is_cached(path))
            {
                continue;
            }
            instance ??= _ensure_instance();
            if (instance == null)
            {
                return;
            }
            if (!instance._queued.Add(path))
            {
                continue;
            }
            instance._queue.Add(path);
            instance._total += 1;
        }
    }

    /// <summary>
    /// 把这批路径**插到队首**（还没入队的直接排最前，已排队的从原位置提上来）
    ///
    /// 用途：进关时才知道本关候选卡是哪几十株植物，而选卡界面两秒后就要画它们的卡面 ——
    /// 让这批先读，别排在「标题画面那 50 株植物」的队尾。已在途的请求拉不回来，直接跳过。
    /// </summary>
    public static void prioritize(IEnumerable<string> paths)
    {
        if (paths == null)
        {
            return;
        }
        var ordered = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("res://", StringComparison.Ordinal))
            {
                continue;
            }
            if (AssetRegistry.is_cached(path) || ordered.Contains(path))
            {
                continue;
            }
            ordered.Add(path);
        }
        if (ordered.Count == 0)
        {
            return;
        }
        var instance = _ensure_instance();
        if (instance == null)
        {
            return;
        }
        foreach (var path in ordered)
        {
            if (instance._in_flight.Contains(path))
            {
                continue;
            }
            if (instance._queued.Add(path))
            {
                instance._total += 1;
            }
            else
            {
                instance._queue.Remove(path);
            }
        }
        instance._queue.InsertRange(0, ordered);
    }

    /// <summary>取（必要时建）队列节点：挂在根节点下，跨场景存活</summary>
    private static AssetWarmup _ensure_instance()
    {
        if (_instance != null && GodotObject.IsInstanceValid(_instance))
        {
            return _instance;
        }
        if (Engine.GetMainLoop() is not SceneTree tree || tree.Root == null)
        {
            return null;
        }
        _instance = new AssetWarmup
        {
            Name = "AssetWarmup",
            // 暂停菜单 / 过场把树停掉时也要继续读，否则预热会半途冻住
            ProcessMode = ProcessModeEnum.Always,
        };
        tree.Root.CallDeferred(Node.MethodName.AddChild, _instance);
        return _instance;
    }

    public override void _EnterTree()
    {
        _started_msec = Time.GetTicksMsec();
    }

    public override void _ExitTree()
    {
        if (_instance == this)
        {
            _instance = null;
        }
    }

    public override void _Process(double delta)
    {
        // 1. 收已完成的
        for (var index = _in_flight.Count - 1; index >= 0; index -= 1)
        {
            var path = _in_flight[index];
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                continue;
            }
            _in_flight.RemoveAt(index);
            if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                var loaded = ResourceLoader.LoadThreadedGet(path);
                AssetRegistry.cache_resource(path, loaded);
            }
            else
            {
                // 失败 / 资源无效：退回同步读（取不到时 AssetRegistry 自己会 Log.error）
                AssetRegistry.get_resource(path);
                Log.Warn($"后台预热：{path} 线程读失败（{status}），已退回同步读");
            }
            _done += 1;
        }

        // 2. 补派发
        while (_in_flight.Count < MAX_IN_FLIGHT && _queue.Count > 0)
        {
            var path = _queue[0];
            _queue.RemoveAt(0);
            if (ResourceLoader.LoadThreadedRequest(path) == Error.Ok)
            {
                _in_flight.Add(path);
                continue;
            }
            AssetRegistry.get_resource(path);
            _done += 1;
        }

        // 3. 收场：队列清空就自己走，不常驻
        if (_in_flight.Count > 0 || _queue.Count > 0)
        {
            return;
        }
        Log.Info($"后台预热：{_done}/{_total} 条角色资源就绪（{(Time.GetTicksMsec() - _started_msec) / 1000.0:F1} s，缓存 {AssetRegistry.get_cached_count()} 条）");
        QueueFree();
    }
}
