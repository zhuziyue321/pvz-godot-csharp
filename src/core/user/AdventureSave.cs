using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 冒险模式的详细存档：`user://users/&lt;id&gt;/adventure.json`。
///
/// 分工（**不要双份状态**）：
///   · 「下一关 / 金币 / 周目 / 模式解锁」的权威在 `PlayerProfile`
///     （`user://users/&lt;id&gt;/profile.json`），主菜单也直接读它；
///   · 本文件只放个人档之外的大块明细：每关通关记录、已解锁的奖励 id。
/// 关卡号 → 进关参数 / 通关推进的规则不在本类，见 `AdventureProgress`。
///
/// 与原版的对照：
///   · 原版 `PlayerInfo` 把所有东西塞进 `user&lt;id&gt;.dat`，每关续玩另存 `SaveGame` 文件
///     （本作不做关卡内续玩，只记录通关进度）；这里按「索引进 users.json、
///     基础档与明细进用户目录」拆开（架构文档 §5 的口径）。
///   · 原版记录里有 `Round`（这关是第几周目通的），二周目的「进度清零」靠比较它算出来，
///     不删记录 —— 这里保留同一口径（`is_cleared()` 的 `round` 参数）。
///
/// 读法：`AdventureSave.load_from_dir(UserManager.Instance.get_current_user_dir())`；
/// 写回：改完字段调 `save()`（不做自动落盘，调用方决定时机）。
///
/// 移植自 `src/core/user/adventure_save.gd`（`extends RefCounted` → `RefCounted`）。
/// </summary>
public partial class AdventureSave : RefCounted
{
    /// <summary>文件名（放在用户目录下，不跟 users.json 混）</summary>
    public const string FILE_NAME = "adventure.json";
    /// <summary>文件格式版本：读到更高版本时进入只读（拒绝覆盖别人的新档）</summary>
    public const int VERSION = 1;

    /// <summary>每关通关记录：`"1" -> {"cleared": true, "round": 1, "coins": 25}`（键是关卡序号字符串）</summary>
    public GodotDictionary records = new();
    /// <summary>冒险奖励已解锁的条目 id（如植物 / 道具的注册表 id；目前没有奖励表，先留空数组）</summary>
    public Godot.Collections.Array<string> unlocked_items = new();

    /// <summary>存档所在目录（`user://users/&lt;id&gt;`）；空 = 没有当前用户</summary>
    private string _dir = "";
    /// <summary>存档文件完整路径</summary>
    private string _path = "";
    /// <summary>读到更高版本时为 true：只读、不覆盖</summary>
    private bool _read_only = false;

    //region 读写

    /// <summary>存档文件路径：`&lt;dir&gt;/adventure.json`；dir 为空返回空串</summary>
    public static string file_path(string dir)
    {
        if (string.IsNullOrEmpty(dir))
        {
            return "";
        }
        return dir.PathJoin(FILE_NAME);
    }

    /// <summary>从用户目录读档；目录为空 / 文件不存在时返回一份空档（不记 error，第一次进关是正常路径）</summary>
    public static AdventureSave load_from_dir(string dir)
    {
        var save = new AdventureSave();
        save._dir = dir;
        save._path = file_path(dir);
        if (string.IsNullOrEmpty(save._path))
        {
            Log.Warn("冒险存档：没有当前用户目录，本次按空档处理（写回会被跳过）");
            return save;
        }
        if (!FileAccess.FileExists(save._path))
        {
            return save;
        }
        var file = FileAccess.Open(save._path, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            Log.Error($"冒险存档：读不到 {save._path}（错误码 {(int)FileAccess.GetOpenError()}），本次按空档处理");
            return save;
        }
        var text = file.GetAsText();
        file.Close();
        var json = new Json();
        if (json.Parse(text) != Error.Ok)
        {
            Log.Error($"冒险存档：{save._path} 解析失败（第 {json.GetErrorLine()} 行：{json.GetErrorMessage()}），本次按空档处理");
            return save;
        }
        if (json.Data.VariantType != Variant.Type.Dictionary)
        {
            Log.Error($"冒险存档：{save._path} 根节点不是对象，本次按空档处理");
            return save;
        }
        save._apply_dict(json.Data.AsGodotDictionary());
        return save;
    }

    /// <summary>把当前内存状态写回文件；没有用户目录 / 只读 / 写失败都只记日志</summary>
    public void save()
    {
        if (_read_only)
        {
            Log.Error($"冒险存档：存档版本高于本程序，处于只读模式，跳过写入 {_path}");
            return;
        }
        if (string.IsNullOrEmpty(_path))
        {
            Log.Warn("冒险存档：没有可写的路径（没有当前用户），本次不落盘");
            return;
        }
        CoreEvents.emit(CoreEvents.SAVE_BEFORE_WRITE, new GodotDictionary
        {
            { (Variant)"target", (Variant)new StringName("adventure") },
            { (Variant)"path", (Variant)_path },
        });
        var file = FileAccess.Open(_path, FileAccess.ModeFlags.Write);
        if (file == null)
        {
            Log.Error($"冒险存档：写不了 {_path}（错误码 {(int)FileAccess.GetOpenError()}）");
            CoreEvents.emit(CoreEvents.SAVE_AFTER_WRITE, new GodotDictionary
            {
                { (Variant)"target", (Variant)new StringName("adventure") },
                { (Variant)"path", (Variant)_path },
                { (Variant)"ok", (Variant)false },
            });
            return;
        }
        file.StoreString(Json.Stringify(_to_dict(), "\t"));
        file.Close();
        CoreEvents.emit(CoreEvents.SAVE_AFTER_WRITE, new GodotDictionary
        {
            { (Variant)"target", (Variant)new StringName("adventure") },
            { (Variant)"path", (Variant)_path },
            { (Variant)"ok", (Variant)true },
        });
    }
    //endregion

    //region 查询

    /// <summary>某一关是否在某周目通关过（原版口径：记录里的 Round >= 当前周目才算）</summary>
    public bool is_cleared(int level, int round = 1)
    {
        var record = get_record(level);
        if (record.Count == 0 || !gd_bool(record.GetValueOrDefault("cleared", false)))
        {
            return false;
        }
        return gd_int(record.GetValueOrDefault("round", 1)) >= round;
    }

    /// <summary>某周目已通关的最大关卡序号（0 = 一关都没通）</summary>
    public int get_max_cleared_level(int round = 1)
    {
        var max_level = 0;
        foreach (Variant key in records.Keys)
        {
            var level = key.ToString().ToInt();
            if (level <= max_level)
            {
                continue;
            }
            if (is_cleared(level, round))
            {
                max_level = level;
            }
        }
        return max_level;
    }

    /// <summary>某周目已通关的关卡序号（升序）</summary>
    public Godot.Collections.Array<int> get_cleared_levels(int round = 1)
    {
        var levels = new Godot.Collections.Array<int>();
        foreach (Variant key in records.Keys)
        {
            var level = key.ToString().ToInt();
            if (level > 0 && is_cleared(level, round))
            {
                levels.Add(level);
            }
        }
        levels.Sort();
        return levels;
    }

    /// <summary>一关的记录副本；没有记录返回空字典</summary>
    public GodotDictionary get_record(int level)
    {
        var value = records.GetValueOrDefault(level.ToString());
        if (value.VariantType == Variant.Type.Dictionary)
        {
            return value.AsGodotDictionary().Duplicate();
        }
        return new GodotDictionary();
    }

    /// <summary>这个奖励 id 是否已解锁</summary>
    public bool has_unlocked_item(string item_id)
    {
        return unlocked_items.Contains(item_id);
    }
    //endregion

    //region 写入

    /// <summary>记一关通关（同一关重玩只更新周目 / 金币，不重复计数）</summary>
    public void mark_cleared(int level, int round, int coins)
    {
        if (level <= 0)
        {
            Log.Warn($"冒险存档：关卡序号非法（{level}），通关记录被忽略");
            return;
        }
        records[level.ToString()] = new GodotDictionary
        {
            { (Variant)"cleared", (Variant)true },
            { (Variant)"round", (Variant)Math.Max(round, 1) },
            { (Variant)"coins", (Variant)Math.Max(coins, 0) },
        };
    }

    /// <summary>解锁一个奖励条目（幂等）；返回是否本次新解锁</summary>
    public bool unlock_item(string item_id)
    {
        if (string.IsNullOrEmpty(item_id) || unlocked_items.Contains(item_id))
        {
            return false;
        }
        unlocked_items.Add(item_id);
        return true;
    }
    //endregion

    //region 序列化
    private GodotDictionary _to_dict()
    {
        return new GodotDictionary
        {
            { (Variant)"version", (Variant)VERSION },
            { (Variant)"records", (Variant)records.Duplicate(true) },
            { (Variant)"unlocked_items", (Variant)unlocked_items.Duplicate() },
        };
    }

    private void _apply_dict(GodotDictionary data)
    {
        var version = gd_int(data.GetValueOrDefault("version", 0));
        if (version > VERSION)
        {
            _read_only = true;
            Log.Error($"冒险存档：{_path} 版本 {version} 高于本程序支持的 {VERSION}，进入只读模式（拒绝覆盖）");
            return;
        }
        records = _read_records(data.GetValueOrDefault("records", new GodotDictionary()));
        unlocked_items = _read_string_array(data.GetValueOrDefault("unlocked_items", new GodotArray()));
    }

    /// <summary>记录表清洗：键必须能转正整数，值必须带 `cleared` 语义；脏数据直接丢</summary>
    private static GodotDictionary _read_records(Variant raw)
    {
        var result = new GodotDictionary();
        if (raw.VariantType != Variant.Type.Dictionary)
        {
            return result;
        }
        var source = raw.AsGodotDictionary();
        foreach (Variant key in source.Keys)
        {
            var level = key.ToString().ToInt();
            if (level <= 0)
            {
                continue;
            }
            var value = source[key];
            if (value.VariantType != Variant.Type.Dictionary)
            {
                continue;
            }
            var entry = value.AsGodotDictionary();
            if (!gd_bool(entry.GetValueOrDefault("cleared", false)))
            {
                continue;
            }
            result[level.ToString()] = new GodotDictionary
            {
                { (Variant)"cleared", (Variant)true },
                { (Variant)"round", (Variant)Math.Max(gd_int(entry.GetValueOrDefault("round", 1)), 1) },
                { (Variant)"coins", (Variant)Math.Max(gd_int(entry.GetValueOrDefault("coins", 0)), 0) },
            };
        }
        return result;
    }

    /// <summary>字符串数组清洗（非字符串项按 `str()` 收，空串丢掉）</summary>
    private static Godot.Collections.Array<string> _read_string_array(Variant raw)
    {
        var result = new Godot.Collections.Array<string>();
        if (raw.VariantType != Variant.Type.Array)
        {
            return result;
        }
        foreach (Variant item in raw.AsGodotArray())
        {
            var text = gd_string(item);
            if (!string.IsNullOrEmpty(text) && !result.Contains(text))
            {
                result.Add(text);
            }
        }
        return result;
    }
    //endregion

    //region 宽松取值（GDScript `int() / bool() / str()` 的等价物）
    //
    // 存档读盘宁可「脏字段回默认值」也不能抛异常：GDScript 的 int()/bool() 对任何类型都返回
    // 一个值，而 Variant.AsInt32() 遇到字符串会抛 InvalidCastException。三处存档类各留一份，
    // 语义完全一致，都只服务各自的读盘清洗。

    /// <summary>等价 GDScript `int(value)`：Nil→0、Bool→0/1、Int/Float→截断、String→前导数字、其它→0</summary>
    private static int gd_int(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Bool:
                return value.AsBool() ? 1 : 0;
            case Variant.Type.Int:
                return (int)value.AsInt64();
            case Variant.Type.Float:
                return (int)value.AsDouble();
            case Variant.Type.String:
            case Variant.Type.StringName:
                return value.AsString().ToInt();
            default:
                return 0;
        }
    }

    /// <summary>等价 GDScript `bool(value)`：Nil/0/空串/空容器→false，其余→true</summary>
    private static bool gd_bool(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Nil:
                return false;
            case Variant.Type.Bool:
                return value.AsBool();
            case Variant.Type.Int:
                return value.AsInt64() != 0;
            case Variant.Type.Float:
                return value.AsDouble() != 0.0;
            case Variant.Type.String:
            case Variant.Type.StringName:
                return !string.IsNullOrEmpty(value.AsString());
            case Variant.Type.Array:
                return value.AsGodotArray().Count > 0;
            case Variant.Type.Dictionary:
                return value.AsGodotDictionary().Count > 0;
            default:
                return true;
        }
    }

    /// <summary>等价 GDScript `str(value)`：字符串 / StringName 原样，其余走 Variant 的文本形式</summary>
    private static string gd_string(Variant value)
    {
        if (value.VariantType == Variant.Type.Nil)
        {
            return "";
        }
        if (value.VariantType == Variant.Type.String || value.VariantType == Variant.Type.StringName)
        {
            return value.AsString();
        }
        return value.ToString();
    }
    //endregion
}
