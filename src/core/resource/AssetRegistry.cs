using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 资源注册表：**图片 / 音频 / 字体 / 场景 / 任意 Resource 的统一取用口**
///
/// 移植自 `src/core/resource/asset_registry.gd`：
///   · 按路径缓存 + 可给路径起逻辑 id + 运行期可注册；
///   · 缓存 key 是解析后的路径；缓存是进程级的，不随场景切换清空；
///   · 取不到 / 类型不符一律返回 null 并 Log.Error，调用方照旧判空。
/// </summary>
public static class AssetRegistry
{
    /// <summary>已登记的逻辑 id → 资源路径（res:// 绝对路径）</summary>
    private static readonly System.Collections.Generic.Dictionary<StringName, string> IdPaths = new();
    /// <summary>已登记的逻辑 id → 内存里的资源（模组直接给对象，没有磁盘路径）</summary>
    private static readonly System.Collections.Generic.Dictionary<StringName, Resource> IdResources = new();
    /// <summary>已加载资源缓存：资源路径 → Resource</summary>
    private static readonly System.Collections.Generic.Dictionary<string, Resource> Cache = new();

    //region 运行时注册

    /// <summary>登记一个逻辑 id → 资源路径（同一 id 重复登记 = 覆盖）</summary>
    public static void register(StringName id, string path)
    {
        if (string.IsNullOrEmpty(id.ToString()))
        {
            LogError("AssetRegistry.register: id 不能为空");
            return;
        }
        if (string.IsNullOrEmpty(path))
        {
            LogError($"AssetRegistry.register: 路径不能为空（id={id}）");
            return;
        }
        if (!path.StartsWith("res://") && !path.StartsWith("user://"))
        {
            LogError($"AssetRegistry.register: 路径必须是 res:// 或 user:// 绝对路径（id={id}, path={path}）");
            return;
        }
        IdPaths[id] = path;
        IdResources.Remove(id);
    }

    /// <summary>批量登记：{id: 路径}，等价于对每一项调 register()</summary>
    public static void register_many(GodotDictionary table)
    {
        foreach (var id in table.Keys)
        {
            register(new StringName(id.ToString()), table[id].AsString());
        }
    }

    /// <summary>登记一个**已在内存里**的资源（没有磁盘路径的场合）</summary>
    public static void register_asset(StringName id, Resource resource)
    {
        if (string.IsNullOrEmpty(id.ToString()))
        {
            LogError("AssetRegistry.register_asset: id 不能为空");
            return;
        }
        if (resource == null)
        {
            LogError($"AssetRegistry.register_asset: 资源为 null（id={id}）");
            return;
        }
        IdResources[id] = resource;
        IdPaths.Remove(id);
    }

    /// <summary>撤销一个逻辑 id（不影响已经进入缓存、被别处持有着的资源）</summary>
    public static void unregister(StringName id)
    {
        IdPaths.Remove(id);
        IdResources.Remove(id);
    }

    /// <summary>这个 id 有没有登记（路径 key 不算）</summary>
    public static bool has(StringName id)
    {
        return IdPaths.ContainsKey(id) || IdResources.ContainsKey(id);
    }

    /// <summary>逻辑 id 登记的资源路径；没登记 / 登记的是内存资源时返回空串</summary>
    public static string get_path(StringName id)
    {
        return IdPaths.TryGetValue(id, out var path) ? path : "";
    }

    /// <summary>全部「逻辑 id → 路径」（副本；调试 / 探针 / 模组体检用，不含内存资源）</summary>
    public static GodotDictionary get_id_path_table()
    {
        var result = new GodotDictionary();
        foreach (var pair in IdPaths)
        {
            result[pair.Key] = pair.Value;
        }
        return result;
    }

    /// <summary>全部「逻辑 id → 内存资源」（副本；调试 / 探针用）</summary>
    public static GodotDictionary get_id_resource_table()
    {
        var result = new GodotDictionary();
        foreach (var pair in IdResources)
        {
            result[pair.Key] = pair.Value;
        }
        return result;
    }

    //endregion

    //region 取资源（带缓存）

    /// <summary>把 key 解析成资源路径：res:// / user:// 原样返回，逻辑 id 查表，查不到返回空串</summary>
    public static string resolve_path(object key)
    {
        switch (key)
        {
            case null:
                return "";
            case Variant variant:
            {
                var text = variant.AsString();
                if (string.IsNullOrEmpty(text))
                {
                    return "";
                }
                if (text.StartsWith("res://") || text.StartsWith("user://"))
                {
                    return text;
                }
                return IdPaths.TryGetValue(new StringName(text), out var path) ? path : "";
            }
            default:
            {
                var text = key.ToString();
                if (string.IsNullOrEmpty(text))
                {
                    return "";
                }
                if (text.StartsWith("res://") || text.StartsWith("user://"))
                {
                    return text;
                }
                return IdPaths.TryGetValue(new StringName(text), out var path) ? path : "";
            }
        }
    }

    /// <summary>取一张贴图（png / jpg / webp，含 atlas 里的整图）</summary>
    public static Texture2D get_texture(object key)
    {
        var res = GetResourceInternal(key);
        if (res == null)
        {
            return null;
        }
        if (res is Texture2D texture)
        {
            return texture;
        }
        LogTypeError(key, "Texture2D", res);
        return null;
    }

    /// <summary>取一段音频（ogg / mp3 / wav）</summary>
    public static AudioStream get_audio(object key)
    {
        var res = GetResourceInternal(key);
        if (res == null)
        {
            return null;
        }
        if (res is AudioStream audio)
        {
            return audio;
        }
        LogTypeError(key, "AudioStream", res);
        return null;
    }

    /// <summary>取一个字体（ttf / ttc / otf）</summary>
    public static Font get_font(object key)
    {
        var res = GetResourceInternal(key);
        if (res == null)
        {
            return null;
        }
        if (res is Font font)
        {
            return font;
        }
        LogTypeError(key, "Font", res);
        return null;
    }

    /// <summary>取一个场景（PackedScene，取到的是**模板**，要实例化请用 instantiate()）</summary>
    public static PackedScene get_scene(object key)
    {
        var res = GetResourceInternal(key);
        if (res == null)
        {
            return null;
        }
        if (res is PackedScene scene)
        {
            return scene;
        }
        LogTypeError(key, "PackedScene", res);
        return null;
    }

    /// <summary>取任意资源（.tres / 自定义 Resource 等）</summary>
    public static Resource get_resource(object key)
    {
        return GetResourceInternal(key);
    }

    /// <summary>取场景并实例化（**只创建，不入场景树**，调用方负责 add_child / queue_free）</summary>
    public static Node instantiate(object key)
    {
        var scene = get_scene(key);
        return scene?.Instantiate();
    }

    /// <summary>预热：把一批 key 提前加载进缓存（传空数组是安全的空操作）</summary>
    public static void prefetch(Godot.Collections.Array keys)
    {
        foreach (var key in keys)
        {
            GetResourceInternal(key);
        }
    }

    /// <summary>把一个**已经加载好**的资源登记进缓存（不读盘）</summary>
    public static void cache_resource(object key, Resource res)
    {
        if (res == null)
        {
            return;
        }
        var path = resolve_path(key);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }
        Cache[path] = res;
    }

    //endregion

    //region 缓存维护

    /// <summary>这个 key 当前在不在缓存里</summary>
    public static bool is_cached(object key)
    {
        var path = resolve_path(key);
        if (string.IsNullOrEmpty(path))
        {
            return IdResources.ContainsKey(new StringName(key?.ToString() ?? ""));
        }
        return Cache.ContainsKey(path);
    }

    /// <summary>已缓存的资源数量</summary>
    public static int get_cached_count()
    {
        return Cache.Count;
    }

    /// <summary>已缓存的资源路径（调试 / 自检用，返回的是副本）</summary>
    public static Godot.Collections.Array<string> get_cached_paths()
    {
        var paths = new Godot.Collections.Array<string>();
        foreach (var path in Cache.Keys)
        {
            paths.Add(path);
        }
        return paths;
    }

    /// <summary>丢掉一个 key 的缓存（资源仍被别处持有时不会释放）</summary>
    public static void uncache(object key)
    {
        var path = resolve_path(key);
        if (!string.IsNullOrEmpty(path))
        {
            Cache.Remove(path);
        }
    }

    /// <summary>丢掉**全部**资源缓存（id 表与内存资源保留）</summary>
    public static void clear_cache()
    {
        Cache.Clear();
    }

    /// <summary>清空一切：缓存 + 逻辑 id + 内存资源（等同刚启动的状态）</summary>
    public static void clear_all()
    {
        Cache.Clear();
        IdPaths.Clear();
        IdResources.Clear();
    }

    /// <summary>强制重新从磁盘加载一个 key（改过素材后热重载用）</summary>
    public static Resource reload(object key)
    {
        var path = resolve_path(key);
        if (string.IsNullOrEmpty(path))
        {
            return GetResourceInternal(key);
        }
        Cache.Remove(path);
        return GetResourceInternal(path);
    }

    /// <summary>当前状态快照（调试窗口 / 控制台展示用）</summary>
    public static GodotDictionary get_stats()
    {
        return new GodotDictionary
        {
            { "cached", Cache.Count },
            { "ids", IdPaths.Count },
            { "runtime_assets", IdResources.Count },
        };
    }

    //endregion

    //region 内部

    /// <summary>统一取资源：内存资源 → 缓存 → 磁盘加载</summary>
    private static Resource GetResourceInternal(object key)
    {
        var path = resolve_path(key);
        if (string.IsNullOrEmpty(path))
        {
            var memId = new StringName(key?.ToString() ?? "");
            if (IdResources.TryGetValue(memId, out var memRes))
            {
                return memRes;
            }
            LogError($"资源 key 未登记（既不是 res:// 路径，也不是已注册 id）: {key}");
            return null;
        }

        if (Cache.TryGetValue(path, out var cached))
        {
            return cached;
        }

        if (!ResourceLoader.Exists(path))
        {
            LogError($"资源不存在: {path}（key={key}）");
            return null;
        }

        var res = ResourceLoader.Load<Resource>(path);
        if (res == null)
        {
            LogError($"资源加载失败（不是有效资源？）: {path}（key={key}）");
            return null;
        }

        Cache[path] = res;
        return res;
    }

    private static void LogTypeError(object key, string expected, Resource res)
    {
        LogError($"资源类型不符：期望 {expected}，实际 {res.GetClass()}（key={key}）");
    }

    /// <summary>
    /// 本类会在 autoload（如 SceneRegistry）的成员初始化阶段被调用，
    /// 那时 Log 可能还没挂上，所以取不到就走 GD.PushError 兜底而不是直接崩。
    /// </summary>
    private static void LogError(string msg)
    {
        if (Log.Instance != null)
        {
            Log.Error(msg);
        }
        else
        {
            GD.PushError(msg);
        }
    }

    //endregion
}
