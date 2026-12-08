using Godot;
using System;

namespace Pvz;

/// <summary>
/// 一张注册表的条目校验规则：登记时由 `ModRegistry` 逐条执行，坏条目当场被拒
///
/// 两种形状（够用即可，不做通用校验框架）：
///   · 对象条目：`ForObject&lt;PlantDef&gt;()` —— 值必须是该 C# 类型的 Godot 对象；
///   · 字典条目：`ForDictionary("level", ("script", String), ...)` —— 值必须是字典，
///     且列出的键必须存在、Variant 类型对得上（Float 接受 Int）。
///
/// 约定：
///   · 表由谁登记谁定义规则（核心表在 `CoreBattleContent` 登记前定义，模组来不及改）；
///   · 只校验「必需键」，多余键一律放行（关卡 / 流程允许各自带扩展字段）；
///   · 没定义规则的表不校验（自定义表默认自由）。
/// </summary>
public sealed class EntrySchema
{
    /// <summary>日志里显示的表名 / 类型名</summary>
    private readonly string _label;
    /// <summary>对象条目的期望类型（字典条目为 null）</summary>
    private readonly Type _value_type;
    private readonly bool _expect_dictionary;
    private readonly string[] _required_keys;
    private readonly Variant.Type[] _required_types;

    private EntrySchema(string label, Type value_type, bool expect_dictionary,
        string[] required_keys, Variant.Type[] required_types)
    {
        _label = label ?? "";
        _value_type = value_type;
        _expect_dictionary = expect_dictionary;
        _required_keys = required_keys ?? Array.Empty<string>();
        _required_types = required_types ?? Array.Empty<Variant.Type>();
    }

    /// <summary>对象条目：值必须是 [param T] 的实例（C# 类型，不是 Godot 原生类名）</summary>
    public static EntrySchema ForObject<T>(string label = null) where T : GodotObject
    {
        return new EntrySchema(label ?? typeof(T).Name, typeof(T), false,
            Array.Empty<string>(), Array.Empty<Variant.Type>());
    }

    /// <summary>字典条目：列出的键必须存在且类型一致；顺序即日志里的顺序</summary>
    public static EntrySchema ForDictionary(string label, params (string key, Variant.Type type)[] required)
    {
        var count = required?.Length ?? 0;
        var keys = new string[count];
        var types = new Variant.Type[count];
        for (var index = 0; index < count; index++)
        {
            keys[index] = required[index].key;
            types[index] = required[index].type;
        }
        return new EntrySchema(label, null, true, keys, types);
    }

    /// <summary>校验一个登记值；合法返回 null，否则返回一句人能读懂的原因</summary>
    public string validate(Variant value)
    {
        if (_expect_dictionary)
        {
            if (value.VariantType != Variant.Type.Dictionary)
            {
                return $"应为 Dictionary（必填键：{describe_keys()}），实际是 {value.VariantType}";
            }
            var table = value.AsGodotDictionary();
            for (var index = 0; index < _required_keys.Length; index++)
            {
                var key = _required_keys[index];
                if (!table.ContainsKey(key))
                {
                    return $"缺必填键「{key}」（{_label} 必需：{describe_keys()}）";
                }
                var actual = table[key].VariantType;
                if (!_accepts(_required_types[index], actual))
                {
                    return $"键「{key}」应为 {_required_types[index]}，实际是 {actual}";
                }
            }
            return null;
        }

        if (_value_type == null)
        {
            return null;
        }
        if (value.VariantType != Variant.Type.Object)
        {
            return $"应为 {_value_type.Name} 对象，实际是 {value.VariantType}";
        }
        var obj = value.AsGodotObject();
        if (!_value_type.IsInstanceOfType(obj))
        {
            return $"应为 {_value_type.Name}，实际是 {obj?.GetType().Name ?? "null"}";
        }
        return null;
    }

    /// <summary>规则的一行描述（日志 / 调试面板用）</summary>
    public string describe()
    {
        if (_expect_dictionary)
        {
            return $"Dictionary{{{describe_keys()}}}";
        }
        return _value_type?.Name ?? "任意";
    }

    /// <summary>两张规则是否等价（重复定义同一条规则时静默放过，不刷错误日志）</summary>
    public bool same_as(EntrySchema other)
    {
        if (other == null)
        {
            return false;
        }
        if (_expect_dictionary != other._expect_dictionary || _value_type != other._value_type
            || _required_keys.Length != other._required_keys.Length)
        {
            return false;
        }
        for (var index = 0; index < _required_keys.Length; index++)
        {
            if (_required_keys[index] != other._required_keys[index]
                || _required_types[index] != other._required_types[index])
            {
                return false;
            }
        }
        return true;
    }

    private string describe_keys()
    {
        return string.Join(", ", _required_keys);
    }

    /// <summary>Variant 类型相容：Float 也收 Int（数据表里 7 和 7.0 都有人写）</summary>
    private static bool _accepts(Variant.Type expected, Variant.Type actual)
    {
        if (expected == actual)
        {
            return true;
        }
        return expected == Variant.Type.Float && actual == Variant.Type.Int;
    }
}
