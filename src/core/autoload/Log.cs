using Godot;
using System.Collections.Generic;
using System.Linq;

namespace Pvz;

/// <summary>
/// 统一日志工具（自动加载名: Log）
///
/// 移植自 GDScript `src/core/autoload/logger.gd`，口径不变：只有三级——
///     Log.Info("xxx")        大事件（关卡开始 / 结束、波次、判胜判负、通关解锁…）
///     Log.Warn("xxx")        警告
///     Log.Error("xxx")       错误（走 stderr）
///
/// 与 GDScript 版一样支持多参数拼接：Log.Info("a", value) → "a" + value。
/// 通过 Log.Level 控制最低输出级别，默认 INFO（静音设 Level.Off）。
///
/// 另外保留**最近若干行**的内存副本（get_recent_lines()），供调试模组的「日志」页读取。
/// </summary>
public partial class Log : Node
{
    /// <summary>内存里最多留多少行（超出从最旧的开始丢）</summary>
    public const int MAX_RECENT_LINES = 200;

    public enum LogLevel
    {
        Info = 0,
        Warn = 1,
        Error = 2,
        Off = 3,
    }

    /// <summary>当前日志实例（autoload 注入；未挂上时为 null，方法自动退回 GD.Print）</summary>
    public static Log Instance { get; private set; }

    /// <summary>低于该级别的日志不输出</summary>
    public static LogLevel Level = LogLevel.Info;
    /// <summary>输出是否带毫秒时间戳</summary>
    public static bool WithTimestamp = false;
    /// <summary>是否带级别前缀（[INFO]/[WARN]...）</summary>
    public static bool WithLevelPrefix = false;
    /// <summary>是否把最近日志留在内存里（调试窗口的「日志」页读它）</summary>
    public static bool StoreRecent = true;
    /// <summary>每追加一行 +1：外部靠它判断「有没有新日志」</summary>
    public static int RecentVersion = 0;

    private static readonly List<string> RecentLines = new();

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public static void Info(object msg, object arg1 = null, object arg2 = null,
        object arg3 = null, object arg4 = null)
    {
        if (Level > LogLevel.Info)
        {
            return;
        }
        Write(LogLevel.Info, "INFO", Join(msg, arg1, arg2, arg3, arg4));
    }

    public static void Warn(object msg, object arg1 = null, object arg2 = null,
        object arg3 = null, object arg4 = null)
    {
        if (Level > LogLevel.Warn)
        {
            return;
        }
        Write(LogLevel.Warn, "WARN", Join(msg, arg1, arg2, arg3, arg4));
    }

    public static void Error(object msg, object arg1 = null, object arg2 = null,
        object arg3 = null, object arg4 = null)
    {
        if (Level > LogLevel.Error)
        {
            return;
        }
        Write(LogLevel.Error, "ERROR", Join(msg, arg1, arg2, arg3, arg4));
    }

    /// <summary>与 print 一致：参数之间不加分隔符，直接拼接</summary>
    private static string Join(object msg, object arg1, object arg2, object arg3, object arg4)
    {
        var text = ToText(msg);
        if (arg1 != null)
        {
            text += ToText(arg1);
        }
        if (arg2 != null)
        {
            text += ToText(arg2);
        }
        if (arg3 != null)
        {
            text += ToText(arg3);
        }
        if (arg4 != null)
        {
            text += ToText(arg4);
        }
        return text;
    }

    private static string ToText(object value)
    {
        return value switch
        {
            null => "",
            string s => s,
            Variant v => v.ToString(),
            _ => value.ToString(),
        };
    }

    //region 最近日志（调试窗口用）

    /// <summary>最近 count 行（最旧在前；count 超过上限时按上限给）</summary>
    public static List<string> GetRecentLines(int count = MAX_RECENT_LINES)
    {
        if (count <= 0 || RecentLines.Count == 0)
        {
            return new List<string>();
        }
        var start = System.Math.Max(RecentLines.Count - count, 0);
        return RecentLines.Skip(start).ToList();
    }

    /// <summary>最近日志拼成一段文本（调试窗口「日志」页直接用）</summary>
    public static string GetRecentText()
    {
        return string.Join("\n", RecentLines);
    }

    /// <summary>清空内存副本（不影响已经打印出去的内容与引擎的日志文件）</summary>
    public static void ClearRecent()
    {
        RecentLines.Clear();
        RecentVersion += 1;
    }

    /// <summary>追加一行到内存副本；WARN / ERROR 行带上级别前缀</summary>
    private static void StoreRecentLine(LogLevel msgLevel, string levelName, string text)
    {
        if (!StoreRecent)
        {
            return;
        }
        var line = text;
        if (msgLevel >= LogLevel.Warn)
        {
            line = $"[{levelName}] {text}";
        }
        RecentLines.Add(line);
        if (RecentLines.Count > MAX_RECENT_LINES)
        {
            RecentLines.RemoveAt(0);
        }
        RecentVersion += 1;
    }

    //endregion

    private static void Write(LogLevel msgLevel, string levelName, string text)
    {
        StoreRecentLine(msgLevel, levelName, text);
        var prefix = "";
        if (WithTimestamp)
        {
            prefix += $"[{Time.GetTicksMsec()}] ";
        }
        if (WithLevelPrefix)
        {
            prefix += $"[{levelName}] ";
        }
        var line = prefix + text;
        // 这里必须用引擎原生的输出，不能再走 Log.*，否则会无限递归。
        if (msgLevel >= LogLevel.Error)
        {
            GD.PrintErr(line);
        }
        else
        {
            GD.Print(line);
        }
    }
}
