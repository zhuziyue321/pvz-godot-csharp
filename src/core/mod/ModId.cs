using Godot;
using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Pvz;

/// <summary>
/// 带命名空间的全局唯一标识符（对齐 Minecraft / Forge 的 `ResourceLocation`）
///
/// 形状固定 `命名空间:路径`：
///   pvz:sunflower           核心内容（命名空间 = 本体）
///   example_mod:demo_pea    模组内容（命名空间 = 模组 id）
///
/// 为什么不用裸字符串：注册表是全局的，两个模组都叫 `sunflower` 时会互相覆盖；
/// 命名空间把「谁注册的」编进 id，撞名于是变成一条可读的错误，而不是静默替换。
///
/// 规则（与 Minecraft 一致，抄原版数据不用换算）：
///   · 命名空间：`a-z` `0-9` `_` `-` `.`，1~64 字符
///   · 路径：同上再加 `/`，1~128 字符
///   · **必须小写**：大写不自动转小写，直接判非法（免得同一份内容出现两种写法）
///
/// 用法：
///   ModId.parse("sunflower")                    ## → pvz:sunflower（省略命名空间补核心）
///   ModId.parse("example_mod:demo_pea")         ## → example_mod:demo_pea
///   ModId.of("example_mod", "demo_pea")         ## 显式两段
///   ModId.resolve(x)                            ## 接受 ModId / String / StringName
///
/// 查表直接用完整字符串即可（注册表内部就是先 `resolve()` 再比 `key()`）；
/// 只有要拆命名空间、拼路径时才需要构造对象。
/// </summary>
public partial class ModId : RefCounted
{
    /// <summary>核心内容的命名空间：本体注册的卡片 / 植物 / 僵尸 / 关卡都挂这里</summary>
    public const string CORE_NAMESPACE = "pvz";
    /// <summary>省略命名空间时补的值</summary>
    public const string DEFAULT_NAMESPACE = CORE_NAMESPACE;
    public const string SEPARATOR = ":";
    public const int MAX_NAMESPACE_LENGTH = 64;
    public const int MAX_PATH_LENGTH = 128;
    /// <summary>命名空间允许的字符</summary>
    public const string NAMESPACE_CHARS = "abcdefghijklmnopqrstuvwxyz0123456789_.-";
    /// <summary>路径允许的字符（多一个 `/` 分段）</summary>
    public const string PATH_CHARS = "abcdefghijklmnopqrstuvwxyz0123456789_.-/";

    /// <summary>惰性编译的校验器（RegEx 构造有开销，别每次校验都 new）</summary>
    private static Regex _namespace_pattern;
    private static Regex _path_pattern;

    /// <summary>
    /// 命名空间（注册方：`pvz` 或模组 id）
    ///
    /// 字段名不叫 `namespace`：`namespace` 是 GDScript 保留字，写上去直接 Parse Error。
    /// </summary>
    public string namespace_name = CORE_NAMESPACE;
    /// <summary>路径（注册方内部的名字）</summary>
    public string path = "";

    /// <summary>缓存 `命名空间:路径`，查表 / 比较走它，避免反复拼接</summary>
    private StringName _key = new("");

    // GDScript 的 `_init(namespace_value := CORE_NAMESPACE, path_value := "")`；
    // 另外给 Godot 一个无参构造（脚本类需要），默认即「核心命名空间 + 空路径」。
    public ModId() : this(CORE_NAMESPACE, "") { }

    public ModId(string namespace_value, string path_value)
    {
        namespace_name = namespace_value;
        path = path_value;
        _key = new StringName(namespace_name + SEPARATOR + path);
    }

    //region 构造

    /// <summary>显式两段构造；任一段非法返回 `null` 并记 warn（调用方照旧判空）</summary>
    public static ModId of(string namespace_value, string path_value)
    {
        var ns = namespace_value ?? "";
        var p = path_value ?? "";
        if (!is_valid_namespace(ns))
        {
            _log_warn($"命名空间非法「{ns}」：只允许 1~{MAX_NAMESPACE_LENGTH} 位 {NAMESPACE_CHARS}");
            return null;
        }
        if (!is_valid_path(p))
        {
            _log_warn($"路径非法「{p}」：只允许 1~{MAX_PATH_LENGTH} 位 {PATH_CHARS}");
            return null;
        }
        return new ModId(ns, p);
    }

    /// <summary>解析字符串：带 `:` 就按原样拆，不带就把 `default_namespace` 补上</summary>
    public static ModId parse(object text, string default_namespace = DEFAULT_NAMESPACE)
    {
        var s = text_of(text).Trim();
        if (s.Length == 0)
        {
            _log_warn("标识符为空");
            return null;
        }
        var at = s.IndexOf(SEPARATOR, StringComparison.Ordinal);
        if (at >= 0)
        {
            // 对应 GDScript `s.split(SEPARATOR, true, 1)`：最多切一刀，空段保留
            return of(s.Substring(0, at), s.Substring(at + 1));
        }
        return of(default_namespace, s);
    }

    /// <summary>把「ModId / 字符串」统一成 ModId；`null` 与非法值都返回 `null`</summary>
    public static ModId resolve(object value, string default_namespace = DEFAULT_NAMESPACE)
    {
        if (value is ModId mod_id)
        {
            return mod_id;
        }
        return parse(value, default_namespace);
    }

    //endregion

    //region 校验

    /// <summary>字符串形式的标识符是否合法（必须带命名空间那一段）</summary>
    public static bool is_valid_text(object text)
    {
        var s = text_of(text);
        var at = s.IndexOf(SEPARATOR, StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }
        return is_valid_namespace(s.Substring(0, at)) && is_valid_path(s.Substring(at + 1));
    }

    public static bool is_valid_namespace(object text)
    {
        return _get_namespace_pattern().IsMatch(text_of(text));
    }

    public static bool is_valid_path(object text)
    {
        return _get_path_pattern().IsMatch(text_of(text));
    }

    /// <summary>
    /// 把任意字符串净化成合法命名空间：小写、非法字符换 `_`、超长截断
    ///
    /// 只给「用模组 id 派生命名空间」这类场合兜底用；业务代码别拿它当万能转换。
    /// </summary>
    public static string sanitize_namespace(string text)
    {
        var out_text = new StringBuilder();
        foreach (var raw in text ?? "")
        {
            var ch = char.ToLowerInvariant(raw).ToString();
            // GDScript 按码点迭代，这里按 UTF-16 单元（非 BMP 字符会变成两个 `_`，可接受）
            out_text.Append(NAMESPACE_CHARS.Contains(ch, StringComparison.Ordinal) ? ch : "_");
        }
        var result = out_text.ToString();
        return result.Length > MAX_NAMESPACE_LENGTH ? result.Substring(0, MAX_NAMESPACE_LENGTH) : result;
    }

    //endregion

    //region 实例

    /// <summary>完整 id（`命名空间:路径`），也是注册表内部的 key</summary>
    public StringName key()
    {
        return _key;
    }

    public string to_text()
    {
        return _key.ToString();
    }

    /// <summary>只换命名空间，路径不变</summary>
    public ModId with_namespace(string namespace_value)
    {
        return of(namespace_value, path);
    }

    public bool equals(object other)
    {
        return other is ModId mod_id && mod_id._key == _key;
    }

    public override string ToString()
    {
        return _key.ToString();
    }

    //endregion

    //region 内部

    private static Regex _get_namespace_pattern()
    {
        // `\z` 而不是 `$`：GDScript 的 `$` 只匹配结尾，.NET 的 `$` 还会匹配结尾换行前
        _namespace_pattern ??= new Regex($@"^[a-z0-9_.-]{{1,{MAX_NAMESPACE_LENGTH}}}\z",
            RegexOptions.CultureInvariant);
        return _namespace_pattern;
    }

    private static Regex _get_path_pattern()
    {
        _path_pattern ??= new Regex($@"^[a-z0-9_./-]{{1,{MAX_PATH_LENGTH}}}\z",
            RegexOptions.CultureInvariant);
        return _path_pattern;
    }

    /// <summary>
    /// 本类可能被 autoload 初始化早期调用，`Log` 未必就绪 → 取不到就走 push_warning
    /// （C# 的 Log 是静态门面，不依赖 autoload 实例，所以这里直接记 warn）
    /// </summary>
    private static void _log_warn(string msg)
    {
        Log.Warn("ModId：" + msg);
    }

    /// <summary>
    /// 把「String / StringName / Variant」统一成文本（对应 GDScript 的 `String(x)`）。
    /// 给本类与 `ModRegistry` / `ModDependency` 共用，只在本程序集内可见。
    /// </summary>
    internal static string text_of(object value)
    {
        switch (value)
        {
            case null:
                return "";
            case string s:
                return s;
            case StringName name:
                return name.ToString();
            case Variant variant:
                return variant.VariantType == Variant.Type.Nil ? "" : variant.AsString();
            default:
                return value.ToString();
        }
    }

    //endregion
}
