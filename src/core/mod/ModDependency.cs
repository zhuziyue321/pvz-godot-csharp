using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;
using System.Globalization;

namespace Pvz;

/// <summary>
/// 一条模组依赖声明（对齐 Forge 的 dependency，砍到够用）
///
/// 写在 `mod.json` 的 `dependencies` 数组里，字符串 / 字典两种写法都认：
///   "base_lib"                          必需，任意版本，本模组排在它之后装
///   "base_lib@&gt;=1.2.0"                  必需，版本要满足范围
///   {"id": "ui_kit", "optional": true}  可选：在就排在它之后，不在也不报错
///   {"id": "zombies", "before": true}   排序：本模组要排在它**之前**（Forge 的 BEFORE）
///
/// 版本范围（逗号分隔取交集；空 / `*` / `+` 表示不限）：
///   "1.2.3" / "=1.2.3" | "&gt;=1.2.0" | "&gt;1.2" | "&lt;=2.0.0" | "&lt;2.0" | "&gt;=1.0,&lt;2.0"
/// 版本号逐段比：都是数字按数值（`1.10` &gt; `1.9`），否则按字符串；缺的段当 `0`。
/// **不做完整 semver**：没有 `~` / `^` / 预发布优先级，够表达「至少要哪个版本」就停。
///
/// 依赖只决定**装不装、谁先装**，不建立运行期引用：装了之后互相取用仍走
/// `ModLoader.get_mod()` / 注册表 / 事件总线，不要互相持引用。
/// </summary>
public sealed class ModDependency
{
    /// <summary>字符串写法里 id 与版本范围的分隔符</summary>
    public const string VERSION_SEPARATOR = "@";
    /// <summary>不限制版本</summary>
    public const string ANY_VERSION = "*";
    /// <summary>版本比较运算符（顺序有意义：先匹配两字符的，否则 `&lt;=` 会被认成 `&lt;`）</summary>
    public static readonly string[] OPERATORS = { "<=", ">=", "<", ">", "=" };

    /// <summary>被依赖的模组 id</summary>
    public string mod_id = "";
    /// <summary>版本范围（空 / `*` / `+` = 不限）</summary>
    public string version_range = ANY_VERSION;
    /// <summary>可选依赖：缺席不报错，只在存在时约束安装顺序</summary>
    public bool optional;
    /// <summary>true = 本模组要排在它**之前**（默认排在它之后）</summary>
    public bool before;

    public ModDependency(string id_value = "", string range_value = ANY_VERSION)
    {
        mod_id = id_value;
        version_range = string.IsNullOrEmpty((range_value ?? "").Trim()) ? ANY_VERSION : range_value;
    }

    //region 解析

    /// <summary>解析一个依赖条目（字符串 / 字典 / 字符串数组元素）；非法返回 null 并记 warn</summary>
    public static ModDependency parse(object spec)
    {
        switch (spec)
        {
            case null:
                break;
            case string text:
                return parse_text(text);
            case StringName name:
                return parse_text(name.ToString());
            case GodotDictionary dict:
                return _parse_dict(dict);
            case Variant variant:
                switch (variant.VariantType)
                {
                    case Variant.Type.String:
                    case Variant.Type.StringName:
                        return parse_text(variant.AsString());
                    case Variant.Type.Dictionary:
                        return _parse_dict(variant.AsGodotDictionary());
                }
                break;
        }
        Log.Warn($"ModDependency：依赖条目写法不认识（{spec}），跳过");
        return null;
    }

    /// <summary>解析 `"id"` / `"id@范围"` 两种字符串写法</summary>
    public static ModDependency parse_text(string text)
    {
        var s = (text ?? "").Trim();
        if (s.Length == 0)
        {
            Log.Warn("ModDependency：依赖条目是空字符串，跳过");
            return null;
        }
        var dep = new ModDependency();
        var at = s.IndexOf(VERSION_SEPARATOR, System.StringComparison.Ordinal);
        if (at >= 0)
        {
            dep.mod_id = s.Substring(0, at).Trim();
            dep.version_range = s.Substring(at + 1).Trim();
        }
        else
        {
            dep.mod_id = s;
        }
        if (dep.mod_id.Length == 0)
        {
            Log.Warn($"ModDependency：依赖条目「{text}」缺模组 id，跳过");
            return null;
        }
        return dep;
    }

    /// <summary>解析 `{"id": ..., "version": ..., "optional": ..., "before": ...}`</summary>
    private static ModDependency _parse_dict(GodotDictionary raw)
    {
        var dep = new ModDependency
        {
            mod_id = (raw.ContainsKey("id") ? raw["id"].AsString() : "").Trim(),
            version_range = (raw.ContainsKey("version") ? raw["version"].AsString() : ANY_VERSION).Trim(),
            optional = raw.ContainsKey("optional") && raw["optional"].AsBool(),
            before = raw.ContainsKey("before") && raw["before"].AsBool(),
        };
        if (dep.mod_id.Length == 0)
        {
            Log.Warn($"ModDependency：依赖条目缺 id（{raw}），跳过");
            return null;
        }
        return dep;
    }

    /// <summary>读清单里的 `dependencies`（也接受只写一个字符串）；坏条目跳过，不中断安装</summary>
    public static List<ModDependency> parse_list(GodotDictionary manifest)
    {
        // 源版返回 `Array[ModDependency]`；C# 侧只用 List（ModDependency 是纯数据类，不进 Variant）
        var out_list = new List<ModDependency>();
        if (!manifest.ContainsKey("dependencies"))
        {
            return out_list;
        }
        var raw = manifest["dependencies"];
        if (raw.VariantType == Variant.Type.Nil)
        {
            return out_list;
        }
        if (raw.VariantType == Variant.Type.Array)
        {
            foreach (var item in raw.AsGodotArray())
            {
                var dep = parse(item);
                if (dep != null)
                {
                    out_list.Add(dep);
                }
            }
            return out_list;
        }
        var single = parse(raw);
        if (single != null)
        {
            out_list.Add(single);
        }
        return out_list;
    }

    //endregion

    //region 版本

    /// <summary>版本是否满足本条依赖声明的范围</summary>
    public bool satisfies(string version)
    {
        return version_satisfies(version ?? "", version_range);
    }

    /// <summary>版本是否落在 `range_text` 内；空 / `*` / `+` 一律满足</summary>
    public static bool version_satisfies(string version, string range_text)
    {
        var text = (range_text ?? "").Trim();
        if (text.Length == 0 || text == ANY_VERSION || text == "+")
        {
            return true;
        }
        foreach (var raw_term in text.Split(',', System.StringSplitOptions.RemoveEmptyEntries))
        {
            var term = raw_term.Trim();
            if (term.Length == 0 || term == ANY_VERSION || term == "+")
            {
                continue;
            }
            var op = "=";
            foreach (var candidate in OPERATORS)
            {
                if (term.StartsWith(candidate, System.StringComparison.Ordinal))
                {
                    op = candidate;
                    term = term.Substring(candidate.Length).Trim();
                    break;
                }
            }
            if (term.Length == 0)
            {
                Log.Warn($"ModDependency：版本范围「{range_text}」缺版本号，按满足处理");
                continue;
            }
            var cmp = compare_versions(version ?? "", term);
            var hit = op switch
            {
                ">=" => cmp >= 0,
                ">" => cmp > 0,
                "<=" => cmp <= 0,
                "<" => cmp < 0,
                _ => cmp == 0,
            };
            if (!hit)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>比版本号：逐段比，返回 -1 / 0 / 1</summary>
    public static int compare_versions(string a, string b)
    {
        var left = _split_version(a);
        var right = _split_version(b);
        var count = System.Math.Max(left.Count, right.Count);
        for (var i = 0; i < count; i++)
        {
            var x = i < left.Count ? left[i] : "0";
            var y = i < right.Count ? right[i] : "0";
            if (_is_valid_int(x) && _is_valid_int(y))
            {
                var diff = long.Parse(x, CultureInfo.InvariantCulture) - long.Parse(y, CultureInfo.InvariantCulture);
                if (diff != 0)
                {
                    return diff > 0 ? 1 : -1;
                }
            }
            else if (x != y)
            {
                return string.CompareOrdinal(x, y) > 0 ? 1 : -1;
            }
        }
        return 0;
    }

    /// <summary>`1.2.3-rc1` → ["1", "2", "3", "rc1"]（`+` / `-` 都当分隔符）</summary>
    private static List<string> _split_version(string text)
    {
        var normalized = (text ?? "").Trim().ToLowerInvariant().Replace("+", ".").Replace("-", ".");
        var parts = new List<string>(normalized.Split('.', System.StringSplitOptions.RemoveEmptyEntries));
        return parts;
    }

    /// <summary>GDScript 的 `is_valid_int()`：可选正负号 + 纯数字（不接受空白 / 小数点）</summary>
    private static bool _is_valid_int(string text)
    {
        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    }

    //endregion

    /// <summary>日志用写法：`ui_kit@&gt;=1.2.0（可选）`</summary>
    public string to_text()
    {
        var text = mod_id;
        if (version_range != ANY_VERSION)
        {
            text += VERSION_SEPARATOR + version_range;
        }
        if (optional)
        {
            text += "（可选）";
        }
        if (before)
        {
            text += "（先于它装）";
        }
        return text;
    }

    public override string ToString()
    {
        return to_text();
    }
}
