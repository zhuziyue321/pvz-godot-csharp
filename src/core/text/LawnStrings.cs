using System.Collections.Generic;
using Godot;

namespace Pvz;

/// <summary>
/// 原版文本表（`properties/LawnStrings.txt`，UTF-8 转码副本放在 `assets/text/`）。
///
/// 文件格式：`[KEY]` 一行开头，后面若干行是这个 key 的正文，空行结束；正文里的换行原样保留。
/// 原版用 `&cr;` 当对话框换行，`&nbsp;` 当不换行空格，`{XXX}` 当占位符——
/// 取文本统一走 [method get] / [method format]，别自己拼字符串。
///
/// `pak/` 只读，所以这张表不是源头，是从原版安装目录的 `properties/LawnStrings.txt`
/// 转码后随仓库走的（`docs/架构.md` §5.1 的查表原则）。
/// </summary>
public static class LawnStrings
{
    public const string PATH = "res://assets/text/LawnStrings.txt";

    private static Dictionary<string, string> _table = null;

    /// <summary>取一条文本；没有这个 key 时返回 `fallback`（仍为空就回 `[KEY]`，方便肉眼发现缺条目）</summary>
    public static string get(string key, string fallback = "")
    {
        ensure_loaded();
        if (_table != null && _table.TryGetValue(key, out var text))
        {
            return text;
        }
        return fallback.Length > 0 ? fallback : $"[{key}]";
    }

    public static bool has(string key)
    {
        ensure_loaded();
        return _table != null && _table.ContainsKey(key);
    }

    /// <summary>取一条文本并替换占位符（`{HEIGHT}` / `{PLAYER_NAME}` 之类）</summary>
    public static string format(string key, params (string Token, string Value)[] subs)
    {
        var text = get(key);
        foreach (var (token, value) in subs)
        {
            text = text.Replace(token, value);
        }
        return clean(text);
    }

    /// <summary>把原版的排版标记换成 Godot Label 能吃的字符</summary>
    public static string clean(string text)
    {
        return text
            .Replace("&cr;", "\n")
            .Replace("&nbsp;", " ")
            .Replace("&amp;", "&");
    }

    private static void ensure_loaded()
    {
        if (_table != null)
        {
            return;
        }
        _table = new Dictionary<string, string>();
        using var file = FileAccess.Open(PATH, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            Log.Warn($"文本表打不开：{PATH}（{FileAccess.GetOpenError()}）");
            return;
        }
        var lines = file.GetAsText().Split('\n');
        string key = null;
        var body = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("[") && line.EndsWith("]"))
            {
                flush(key, body);
                key = line.Substring(1, line.Length - 2);
                body.Clear();
                continue;
            }
            if (key == null)
            {
                continue;
            }
            if (line.Length == 0)
            {
                flush(key, body);
                key = null;
                body.Clear();
                continue;
            }
            body.Add(line);
        }
        flush(key, body);
    }

    private static void flush(string key, List<string> body)
    {
        if (key == null)
        {
            return;
        }
        var text = string.Join("\n", body).Trim('\n');
        if (text.Length > 0)
        {
            _table[key] = clean(text);
        }
    }
}
