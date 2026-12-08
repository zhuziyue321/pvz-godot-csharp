using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 注册表集合（`ModLoader.registries`）：按名字取表、统一冻结 / 清空
///
/// 表名同样是 `命名空间:路径`：`&amp;"card"` 会补成 `pvz:card`。
/// 核心与模组共用这一份集合：
///   扩核心表   → `get_or_create(&amp;"card")`（已经存在就复用）
///   开自己的表 → `get_or_create(StringName(id) + ":quest")`
///
/// 生命周期由 `ModLoader` 管，业务代码只管取用：
///   模组 on_load / on_all_loaded   → 登记内容
///   全部模组装完                   → `freeze_all()`（登记窗口关闭）
///   `ModLoader.unload_all()`       → `clear()`（表与内容一起丢，热重载从头来）
/// </summary>
public partial class ModRegistries : RefCounted
{
    /// <summary>表名 key(StringName) → ModRegistry</summary>
    private readonly Dictionary<StringName, ModRegistry> _tables = new();
    /// <summary>创建顺序（`get_keys()` 按它返回）</summary>
    private readonly List<StringName> _order = new();

    //region 取表

    /// <summary>取一张表，没有就建；表名非法返回 null</summary>
    public ModRegistry get_or_create(object registry_name)
    {
        var reg_id = ModId.parse(registry_name);
        if (reg_id == null)
        {
            Log.Error($"ModRegistries：表名非法，取表失败：{ModId.text_of(registry_name)}");
            return null;
        }
        var key = reg_id.key();
        if (_tables.TryGetValue(key, out var table) && table != null)
        {
            return table;
        }
        table = new ModRegistry(reg_id);
        _tables[key] = table;
        _order.Add(key);
        return table;
    }

    /// <summary>只取不建；这张表还没人创建过时返回 null</summary>
    public ModRegistry get_registry(object registry_name)
    {
        var reg_id = ModId.parse(registry_name);
        if (reg_id == null)
        {
            return null;
        }
        return _tables.TryGetValue(reg_id.key(), out var table) ? table : null;
    }

    /// <summary>只取不建；没建过当错误记日志（核心读路径用，能早点发现「忘了注册」）</summary>
    public ModRegistry require_registry(object registry_name)
    {
        var table = get_registry(registry_name);
        if (table == null)
        {
            Log.Error($"ModRegistries：注册表「{ModId.text_of(registry_name)}」不存在（没有任何一方 get_or_create 过）");
        }
        return table;
    }

    public bool has_registry(object registry_name)
    {
        return get_registry(registry_name) != null;
    }

    /// <summary>已创建的表名（创建顺序，副本）</summary>
    public Godot.Collections.Array<StringName> get_keys()
    {
        var keys = new Godot.Collections.Array<StringName>();
        foreach (var key in _order)
        {
            keys.Add(key);
        }
        return keys;
    }

    public int size()
    {
        return _tables.Count;
    }

    //endregion

    //region 登记

    /// <summary>
    /// 一步登记：取表（没有就建）→ 登记一条内容
    ///
    /// `id` 省略命名空间时按核心命名空间补全；模组里更推荐 `ModBase.register()`，
    /// 那个会自动挂上模组自己的命名空间。
    /// </summary>
    public bool register(object registry_name, object id, Variant value)
    {
        var table = get_or_create(registry_name);
        if (table == null)
        {
            return false;
        }
        return table.register(id, value);
    }

    /// <summary>
    /// 覆盖登记：取表（没有就建）→ 替换（id 不存在时等同登记）
    ///
    /// 给「模组改核心数值」用；冻结后一律被拒。
    /// </summary>
    public bool register_override(object registry_name, object id, Variant value)
    {
        var table = get_or_create(registry_name);
        if (table == null)
        {
            return false;
        }
        return table.register_override(id, value);
    }

    /// <summary>
    /// 给一张表定义条目校验规则（在首次登记前调；同一条规则重复定义静默放过）
    ///
    /// 规则已存在且不一样时以先定义者为准并记 error —— 模组不能换掉核心表的校验。
    /// </summary>
    public bool define_schema(object registry_name, EntrySchema schema)
    {
        if (schema == null)
        {
            return false;
        }
        var table = get_or_create(registry_name);
        if (table == null)
        {
            return false;
        }
        if (table.is_frozen())
        {
            Log.Error($"ModRegistries：表「{table.get_name_key()}」已冻结，校验规则定义被拒");
            return false;
        }
        if (table.schema != null)
        {
            if (table.schema.same_as(schema))
            {
                return true;
            }
            Log.Error($"ModRegistries：表「{table.get_name_key()}」已有校验规则（{table.schema.describe()}），"
                + $"后来的定义（{schema.describe()}）被忽略");
            return false;
        }
        table.schema = schema;
        return true;
    }

    //endregion

    //region 冻结 / 清空

    /// <summary>关闭全部表的登记窗口（`ModLoader` 在 `core.mods_loaded` 之前调用一次）</summary>
    public void freeze_all()
    {
        foreach (var key in _order)
        {
            if (_tables.TryGetValue(key, out var table) && table != null)
            {
                table.freeze();
            }
        }
    }

    /// <summary>重新打开登记窗口（只给模组热重载用）</summary>
    public void unfreeze_all()
    {
        foreach (var key in _order)
        {
            if (_tables.TryGetValue(key, out var table) && table != null)
            {
                table.unfreeze();
            }
        }
    }

    /// <summary>丢掉全部表（`ModLoader.unload_all()` 调；表的下次取用要重新 `get_or_create`）</summary>
    public void clear()
    {
        _tables.Clear();
        _order.Clear();
    }

    /// <summary>全部表的内容总条数（日志 / 调试面板用）</summary>
    public int get_total_entries()
    {
        var total = 0;
        foreach (var key in _order)
        {
            if (_tables.TryGetValue(key, out var table) && table != null)
            {
                total += table.size();
            }
        }
        return total;
    }

    public GodotDictionary get_stats()
    {
        return new GodotDictionary
        {
            { "tables", _tables.Count },
            { "entries", get_total_entries() },
            { "keys", get_keys() },
        };
    }

    //endregion
}
