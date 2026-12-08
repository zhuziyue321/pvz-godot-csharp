using Godot;
using System.Collections.Generic;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 注册表读路径的唯一入口：各内容注册表（植物 / 僵尸 / 子弹 / 卡片 / 战利品 …）
/// 不再自己写「判空 → 取表 → 取条目 → cast」那套样板，统一走这里
///
/// 语义（两条，读的一方不用猜）：
///   · `find&lt;T&gt;`：查不到就是正常路径，返回 null，不记 error（配表 / 玩法查询用）；
///   · `require&lt;T&gt;`：查不到当错误记日志，仍返回 null（存档 / 关卡引用了必须存在的 id 时用）；
///   · **类型不符永远记 error**：表里存了别的类型是登记方的 bug，`find` 也不静默吞掉。
///
/// 表不存在只在第一次 `find` 时提醒（warn），避免一局里每帧刷同一条。
/// </summary>
public static class RegistryAccess
{
    /// <summary>已经提醒过「表不存在」的表（每张表只提醒一次）</summary>
    private static readonly HashSet<StringName> _missing_table_warned = new();

    /// <summary>按 id 取对象条目；表没建 / 没这条 / 类型不符都返回 null（类型不符会记 error）</summary>
    public static T find<T>(ModRegistries registries, StringName table_name, Variant id) where T : GodotObject
    {
        return _lookup<T>(registries, table_name, id, null, false);
    }

    /// <summary>按 id 取对象条目；没这条当错误记日志（调用方仍要判空）</summary>
    public static T require<T>(ModRegistries registries, StringName table_name, Variant id, string caller) where T : GodotObject
    {
        return _lookup<T>(registries, table_name, id, caller, true);
    }

    /// <summary>表的登记顺序 id 副本；表不存在返回空数组（不记日志）</summary>
    public static Godot.Collections.Array<StringName> ids(ModRegistries registries, StringName table_name)
    {
        var out_ids = new Godot.Collections.Array<StringName>();
        if (registries == null)
        {
            return out_ids;
        }
        var table = registries.get_registry(table_name);
        if (table == null)
        {
            return out_ids;
        }
        foreach (var id in table.get_ids())
        {
            out_ids.Add(id);
        }
        return out_ids;
    }

    /// <summary>
    /// 按 id 取字典条目（关卡 / 流程）；没这条返回空字典
    ///
    /// 返回值是副本：调用方随手改字段不会写回注册表。
    /// </summary>
    public static GodotDictionary find_dictionary(ModRegistries registries, StringName table_name, Variant id,
        string caller = null, bool required = false)
    {
        if (registries == null)
        {
            if (required)
            {
                Log.Error($"{_caller_text(caller)}：注册表集合不可用");
            }
            return new GodotDictionary();
        }
        var table = registries.get_registry(table_name);
        if (table == null)
        {
            if (required)
            {
                Log.Error($"{_caller_text(caller)}：注册表「{ModId.text_of(table_name)}」不存在（核心内容没登记？）");
            }
            else if (_missing_table_warned.Add(table_name))
            {
                Log.Warn($"RegistryAccess：注册表「{ModId.text_of(table_name)}」不存在，读取返回空（本表只提醒一次）");
            }
            return new GodotDictionary();
        }
        var entry = table.get_entry(id);
        if (entry.VariantType == Variant.Type.Nil)
        {
            if (required)
            {
                Log.Error($"{_caller_text(caller)}：注册表「{table.get_name_key()}」没有 {ModId.text_of(id)}");
            }
            return new GodotDictionary();
        }
        if (entry.VariantType != Variant.Type.Dictionary)
        {
            Log.Error($"{_caller_text(caller)}：注册表「{table.get_name_key()}」的 {ModId.text_of(id)} 是 "
                + $"{entry.VariantType}，期望 Dictionary");
            return new GodotDictionary();
        }
        return entry.AsGodotDictionary().Duplicate();
    }

    /// <summary>清掉「表不存在」的提醒记录（模组热重载后重新提醒）</summary>
    public static void reset_warnings()
    {
        _missing_table_warned.Clear();
    }

    private static T _lookup<T>(ModRegistries registries, StringName table_name, Variant id,
        string caller, bool required) where T : GodotObject
    {
        if (registries == null)
        {
            if (required)
            {
                Log.Error($"{_caller_text(caller)}：注册表集合不可用");
            }
            return null;
        }
        var table = registries.get_registry(table_name);
        if (table == null)
        {
            if (required)
            {
                Log.Error($"{_caller_text(caller)}：注册表「{ModId.text_of(table_name)}」不存在（核心内容没登记？）");
            }
            else if (_missing_table_warned.Add(table_name))
            {
                Log.Warn($"RegistryAccess：注册表「{ModId.text_of(table_name)}」不存在，读取返回 null（本表只提醒一次）");
            }
            return null;
        }
        var entry = table.get_entry(id);
        if (entry.VariantType == Variant.Type.Nil)
        {
            if (required)
            {
                Log.Error($"{_caller_text(caller)}：注册表「{table.get_name_key()}」没有 {ModId.text_of(id)}");
            }
            return null;
        }
        if (entry.VariantType != Variant.Type.Object)
        {
            Log.Error($"{_caller_text(caller)}：注册表「{table.get_name_key()}」的 {ModId.text_of(id)} 是 "
                + $"{entry.VariantType}，期望 {typeof(T).Name}");
            return null;
        }
        var obj = entry.AsGodotObject();
        if (obj is not T typed)
        {
            Log.Error($"{_caller_text(caller)}：注册表「{table.get_name_key()}」的 {ModId.text_of(id)} 是 "
                + $"{obj?.GetType().Name ?? "null"}，期望 {typeof(T).Name}");
            return null;
        }
        return typed;
    }

    private static string _caller_text(string caller)
    {
        return string.IsNullOrEmpty(caller) ? "RegistryAccess" : caller;
    }
}
