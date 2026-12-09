using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 一张注册表：一种游戏对象（卡片 / 植物 / 僵尸 / 关卡 …）的「标识符 → 内容」
///
/// 不要自己 `new`，从 `ModLoader.registries` 取：
///   ModLoader.Instance.registries.register(&amp;"card", &amp;"pvz:sunflower", {...})
///   var card = ModLoader.Instance.registries.get_registry(&amp;"card").get_entry(&amp;"pvz:sunflower")
///
/// 约定：
///   · key 一律 `命名空间:路径`（见 `ModId`）；省略命名空间时按核心命名空间补全。
///   · 同一 key 只能登记一次：重复登记是**错误**，先来的留下、后来的被拒（不静默覆盖）；
///     冻结前可用 `register_override()` 显式替换（模组改核心数值走这条；只能改 `pvz` 登记的条目）。
///   · 表可以带一份 `schema`（见 `EntrySchema`）：登记时校验条目类型与必填键，坏条目当场被拒。
///   · 全部模组装完后由 `ModLoader` 统一 `freeze()`；冻结后登记 / 覆盖一律拒绝 ——
///     读的一方因此可以假设「内容集合在游戏进行中不变」。
///   · 遍历顺序 = 登记顺序：加载条、图鉴、选关列表要的是稳定顺序，不是哈希顺序。
/// </summary>
public partial class ModRegistry : RefCounted
{
    /// <summary>表名（同样带命名空间，如 `pvz:card`）</summary>
    public ModId name;

    /// <summary>条目校验规则（可空；由登记方在首次登记前定义，定义后不允许被别的模组换掉）</summary>
    public EntrySchema schema;

    /// <summary>key(StringName) → 内容</summary>
    private readonly GodotDictionary _entries = new();
    /// <summary>key → 登记方命名空间（诊断 / 按模组切分用）</summary>
    private readonly GodotDictionary _origins = new();
    /// <summary>登记顺序（`get_ids()` 按它返回）</summary>
    private readonly List<StringName> _order = new();
    private bool _frozen;

    /// <summary>Godot 需要无参构造（脚本类）；正常流程走 `new ModRegistry(name)`</summary>
    public ModRegistry() { }

    public ModRegistry(ModId registry_name)
    {
        name = registry_name;
    }

    //region 登记

    /// <summary>
    /// 登记一条内容；`id` 可给 ModId 或字符串
    ///
    /// 返回 false 的三种情况都记 error：标识符非法 / 表已冻结 / 重复登记。
    /// </summary>
    public bool register(object id, Variant value)
    {
        var entry_id = ModId.resolve(id);
        if (entry_id == null)
        {
            _reject(id, "标识符非法");
            Log.Error($"ModRegistry({get_name_key()})：标识符非法，登记失败：{ModId.text_of(id)}");
            return false;
        }
        var key = entry_id.key();
        if (_frozen)
        {
            _reject(key, "表已冻结");
            Log.Error($"ModRegistry({get_name_key()})：已冻结，拒绝登记 {key}（冻结在 core.mods_loaded 之前完成）");
            return false;
        }
        if (_entries.ContainsKey(key))
        {
            _reject(key, "重复登记");
            var origin = _origins.ContainsKey(key) ? _origins[key].AsString() : "";
            Log.Error($"ModRegistry({get_name_key()})：{key} 已由「{origin}」登记，重复登记被拒");
            return false;
        }
        if (value.VariantType == Variant.Type.Nil)
        {
            _reject(key, "内容为 null");
            Log.Error($"ModRegistry({get_name_key()})：{key} 的内容为 null，登记被拒");
            return false;
        }
        if (!_check_schema(key, value))
        {
            return false;
        }
        _entries[key] = value;
        _origins[key] = entry_id.namespace_name;
        _order.Add(key);
        CoreEvents.emit(CoreEvents.REGISTRY_REGISTERED, new GodotDictionary
        {
            { "table", get_name_key() },
            { "id", key },
            { "namespace", entry_id.namespace_name },
        });
        return true;
    }

    /// <summary>
    /// 覆盖一条已登记内容（冻结前；模组改核心数值用，如把向日葵阳光调低）
    ///
    /// 与 `register()` 的区别：
    ///   · id 已存在 → 替换值、保留原登记顺序，发 `registry.overridden`（带原登记方）；
    ///   · id 不存在 → 等同普通登记（模组可以「有则改、无则加」一次写完）；
    ///   · **只能覆盖核心（`pvz`）登记的条目**：覆盖别的模组的条目会被拒，防模组互斗；
    ///   · 仍受 schema 校验与冻结限制，仍记来源命名空间。
    /// </summary>
    public bool register_override(object id, Variant value)
    {
        var entry_id = ModId.resolve(id);
        if (entry_id == null)
        {
            _reject(id, "标识符非法");
            Log.Error($"ModRegistry({get_name_key()})：标识符非法，覆盖失败：{ModId.text_of(id)}");
            return false;
        }
        var key = entry_id.key();
        if (_frozen)
        {
            _reject(key, "表已冻结");
            Log.Error($"ModRegistry({get_name_key()})：已冻结，拒绝覆盖 {key}（覆盖窗口在 core.mods_loaded 之前）");
            return false;
        }
        if (value.VariantType == Variant.Type.Nil)
        {
            _reject(key, "内容为 null");
            Log.Error($"ModRegistry({get_name_key()})：{key} 的内容为 null，覆盖被拒");
            return false;
        }
        if (!_check_schema(key, value))
        {
            return false;
        }

        var replaced = _entries.ContainsKey(key);
        var previous_origin = replaced && _origins.ContainsKey(key) ? _origins[key].AsString() : "";
        // 只允许覆盖**核心登记**的条目：模组之间互相覆盖一律拒，避免两个模组争同一个 id
        if (replaced && previous_origin != ModId.CORE_NAMESPACE)
        {
            _reject(key, $"只允许覆盖核心条目（原登记方「{previous_origin}」）");
            Log.Error($"ModRegistry({get_name_key()})：{key} 由模组「{previous_origin}」登记，"
                + $"「{entry_id.namespace_name}」不能覆盖别的模组的条目");
            return false;
        }
        if (!replaced)
        {
            _order.Add(key);
        }
        _entries[key] = value;
        _origins[key] = entry_id.namespace_name;

        if (replaced)
        {
            CoreEvents.emit(CoreEvents.REGISTRY_OVERRIDDEN, new GodotDictionary
            {
                { "table", get_name_key() },
                { "id", key },
                { "namespace", entry_id.namespace_name },
                { "previous_namespace", previous_origin },
            });
            Log.Info($"ModRegistry({get_name_key()})：{key} 被「{entry_id.namespace_name}」覆盖（原登记方「{previous_origin}」）");
        }
        else
        {
            CoreEvents.emit(CoreEvents.REGISTRY_REGISTERED, new GodotDictionary
            {
                { "table", get_name_key() },
                { "id", key },
                { "namespace", entry_id.namespace_name },
            });
        }
        return true;
    }

    /// <summary>按表规则校验一条内容；不合格记 error 并广播拒绝原因，返回 false</summary>
    private bool _check_schema(StringName key, Variant value)
    {
        if (schema == null)
        {
            return true;
        }
        var reason = schema.validate(value);
        if (reason == null)
        {
            return true;
        }
        _reject(key, "条目校验不符：" + reason);
        Log.Error($"ModRegistry({get_name_key()})：{key} 的条目校验不符（期望 {schema.describe()}）：{reason}，登记被拒");
        return false;
    }

    /// <summary>广播「登记被拒」（模组靠它知道自己写错了哪条 id / 是不是晚了）</summary>
    private void _reject(object id, string reason)
    {
        CoreEvents.emit(CoreEvents.REGISTRY_REJECTED, new GodotDictionary
        {
            { "table", get_name_key() },
            { "id", ModId.text_of(id) },
            { "reason", reason },
        });
    }

    /// <summary>撤销一条内容（只在未冻结时可用；模组热重载以外不要调）</summary>
    public bool unregister(object id)
    {
        var entry_id = ModId.resolve(id);
        if (entry_id == null)
        {
            return false;
        }
        if (_frozen)
        {
            Log.Error($"ModRegistry({get_name_key()})：已冻结，拒绝撤销 {entry_id.key()}");
            return false;
        }
        var key = entry_id.key();
        if (!_entries.ContainsKey(key))
        {
            return false;
        }
        _entries.Remove(key);
        _origins.Remove(key);
        _order.Remove(key);
        CoreEvents.emit(CoreEvents.REGISTRY_UNREGISTERED, new GodotDictionary
        {
            { "table", get_name_key() },
            { "id", key },
        });
        return true;
    }

    //endregion

    //region 查询

    /// <summary>取内容；没登记返回 null（**不记日志**，属于正常查询）</summary>
    public Variant get_entry(object id)
    {
        var entry_id = ModId.resolve(id);
        if (entry_id == null)
        {
            return default;
        }
        var key = entry_id.key();
        return _entries.ContainsKey(key) ? _entries[key] : default;
    }

    /// <summary>取内容；没登记当错误记日志（配置表 / 存档引用了不存在的 id 时用）</summary>
    public Variant require_entry(object id)
    {
        var entry = get_entry(id);
        if (entry.VariantType == Variant.Type.Nil)
        {
            Log.Error($"ModRegistry({get_name_key()})：没有登记 {ModId.text_of(id)}");
        }
        return entry;
    }

    public bool has(object id)
    {
        var entry_id = ModId.resolve(id);
        return entry_id != null && _entries.ContainsKey(entry_id.key());
    }

    /// <summary>某个命名空间登记的全部内容（副本；调试面板 / 模组自检用）</summary>
    public GodotDictionary get_entries_of(string namespace_value)
    {
        var out_table = new GodotDictionary();
        foreach (var key in _order)
        {
            var origin = _origins.ContainsKey(key) ? _origins[key].AsString() : "";
            if (origin == namespace_value)
            {
                out_table[key] = _entries[key];
            }
        }
        return out_table;
    }

    /// <summary>登记顺序的 key 列表（副本）</summary>
    public Godot.Collections.Array<StringName> get_ids()
    {
        var ids = new Godot.Collections.Array<StringName>();
        foreach (var key in _order)
        {
            ids.Add(key);
        }
        return ids;
    }

    /// <summary>key → 内容的副本（遍历 / 序列化用）</summary>
    public GodotDictionary get_entries()
    {
        return _entries.Duplicate();
    }

    public StringName get_name_key()
    {
        return name != null ? name.key() : new StringName("");
    }

    public int size()
    {
        return _entries.Count;
    }

    public bool is_empty()
    {
        return _entries.Count == 0;
    }

    //endregion

    //region 冻结

    /// <summary>冻结：此后拒绝一切登记 / 撤销（`ModLoader` 在全部模组装完后调用）</summary>
    public void freeze()
    {
        if (_frozen)
        {
            return;
        }
        _frozen = true;
        Log.Info($"ModRegistry({get_name_key()})：已冻结，共 {_entries.Count} 条");
        CoreEvents.emit(CoreEvents.REGISTRY_FROZEN, new GodotDictionary
        {
            { "table", get_name_key() },
            { "entries", _entries.Count },
        });
    }

    /// <summary>解冻：只给模组热重载用（正常流程走 `ModLoader.unload_all()` 清表）</summary>
    public void unfreeze()
    {
        _frozen = false;
    }

    public bool is_frozen()
    {
        return _frozen;
    }

    /// <summary>清空内容并解冻（等同于这张表刚被创建）</summary>
    public void clear()
    {
        _entries.Clear();
        _origins.Clear();
        _order.Clear();
        _frozen = false;
    }

    //endregion

    public GodotDictionary get_stats()
    {
        return new GodotDictionary
        {
            { "name", get_name_key().ToString() },
            { "entries", _entries.Count },
            { "frozen", _frozen },
        };
    }
}
