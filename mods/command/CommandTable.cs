using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Pvz.Mods.Command;

/// <summary>
/// 指令表（指令模组）：一条指令 = 一行元数据 + `_run()` 里的一支 `switch`
///
/// 移植自 `../pvz-dream-refactor/mods/command/command_table.gd`（源：`../Dream/mods_builtin/command/command_table.gd`）。
/// `/help`、模组详情里的列表、执行分发**读的是同一张表** —— 加一条指令只动两处
/// （`_builtin_commands()` 加一行、`_run()` 加一支），不会出现「帮助里写了但跑不动」
/// 或「能跑但没人知道」的漂移。
///
/// ★ 指令从哪来：聊天框回车要发出去的那条消息，先过指令模组登记在 `ChatService` 上的拦截器。
///   以 `/` 开头的吃掉执行，其余的**原样**当聊天发出去。
///
/// ★ 反馈怎么给玩家：一律 `ChatService.send_system()`（黄色、没有名字）。
///   成 / 败都用它：失败那句以「指令（失败）：」开头，别让人以为指令生效了。
///   唯一例外是 `/cls`：屏幕变空本身就是反馈，再回一行黄字等于没清干净，成功只写本地日志。
///
/// ★ 联机：世界在房主那一台机器上，**客户端输指令一律拒绝**；
///   `LOCAL_COMMANDS` 里那些只动本机界面的指令（`/cls`）不在此限。
///
/// ★ 与 Dream 的差异（都是本项目没有对应系统的部分，详见 `docs/模块/聊天与指令.md`）：
///   · 取战斗对象不用 Dream 的 `GameContext`，改走 `current_scene.get_battle_manager()`；
///   · 没有 `DamageSystem` 的 `is_instant_kill`：`/killall` 改成对每只僵尸发 999999 伤害，
///     僵王仍按自己的「只在低头窗口吃伤害、血量封 1」规则走；
///   · `/speed` 没有 `GlobalUtils.set_time_scale()`，直接写 `Engine.TimeScale`（UI 也会一起变速）；
///   · `/mod` 只写 `user://mods.cfg`，**重启后生效**（`ModLoader.set_enabled()` 的口径）。
///
/// 关联：Main.cs ｜ CommandApi.cs ｜ chat/ChatService.cs ｜ `docs/模块/聊天与指令.md`
/// </summary>
public static class CommandTable
{
    /// <summary>所有指令都带这个前缀；不带的 = 普通聊天</summary>
    public const string PREFIX = "/";
    /// <summary>
    /// 纯本地界面类指令：不改世界状态、反馈也不广播，所以联机客户端照常可用
    /// （加一条本地指令时，除了 `_builtin_commands()` / `_run()`，这里也要登记）
    ///
    /// 外部模组登记的指令不写死在这张表里：登记时带 `local = true`
    /// （`CommandApi.CommandSpec.local()`），本表只放内置的。
    /// </summary>
    public static readonly string[] LOCAL_COMMANDS = { "cls" };
    /// <summary>倍速指令的取值范围（超过 8 倍时帧步长会粗到出怪判定失真）</summary>
    public const float MIN_TIME_SCALE = 0.25f;
    public const float MAX_TIME_SCALE = 8.0f;
    /// <summary>`/mod` 的开关词</summary>
    public static readonly string[] ON_WORDS = { "on", "1", "true", "开", "开启" };
    public static readonly string[] OFF_WORDS = { "off", "0", "false", "关", "关闭" };

    /// <summary>
    /// 别的模组**运行期**登记进来的指令：主名 → 一条完整条目
    /// `{name, aliases, usage, desc, owner, handler}`
    ///
    /// 为什么放在静态表里：本文件全是静态函数，`/help` / 别名解析 / 执行分发读的是同一张表 ——
    /// 外部指令必须**混进来**，否则就会出现「能敲但帮助里没有」这类两边各记一份的漂移。
    /// 生命周期跟着指令模组走：它 `on_unload()` 时整表清空（见 `clear_external()`）。
    /// </summary>
    private static readonly GodotDictionary _external = new();

    /// <summary>
    /// 全部指令的元数据（顺序 = `/help` 的显示顺序；**内置在前，联动进来的在后**）
    ///
    /// 每项：`name` 主名 / `aliases` 别名 / `usage` 用法 / `desc` 一句话说明
    /// </summary>
    public static Godot.Collections.Array<GodotDictionary> commands()
    {
        var rows = _builtin_commands();
        foreach (var name in _external.Keys)
        {
            rows.Add(_external[name].AsGodotDictionary());
        }
        return rows;
    }

    /// <summary>内置指令的元数据（唯一的一份；`commands()` 在它后面接上外部登记的那些）</summary>
    private static Godot.Collections.Array<GodotDictionary> _builtin_commands()
    {
        return new Godot.Collections.Array<GodotDictionary>
        {
            new GodotDictionary
            {
                { "name", "help" },
                { "aliases", new Godot.Collections.Array { "h", "?" } },
                { "usage", "/help [指令名]" },
                { "desc", "列出全部指令名；带一个指令名就只看那一条（用法 + 说明）" },
            },
            new GodotDictionary
            {
                { "name", "cls" },
                { "aliases", new Godot.Collections.Array { "清屏" } },
                { "usage", "/cls" },
                { "desc", "清空聊天框的消息（只清本机，联机客户端也能用）" },
            },
            new GodotDictionary
            {
                { "name", "sun" },
                { "aliases", new Godot.Collections.Array() },
                { "usage", "/sun <数量>" },
                { "desc", "加阳光（负数是扣），只在关卡里生效" },
            },
            new GodotDictionary
            {
                { "name", "coin" },
                { "aliases", new Godot.Collections.Array() },
                { "usage", "/coin <数量>" },
                { "desc", "加金币（负数是扣，夹在 0~99999），主菜单里也能用" },
            },
            new GodotDictionary
            {
                { "name", "kill" },
                { "aliases", new Godot.Collections.Array { "clear" } },
                { "usage", "/kill" },
                { "desc", "清场：场上僵尸走正常死亡流程（跳过僵王）" },
            },
            new GodotDictionary
            {
                { "name", "killall" },
                { "aliases", new Godot.Collections.Array() },
                { "usage", "/killall" },
                { "desc", "对每只僵尸发一次大伤害（含僵王；僵王仍要等低头窗口）" },
            },
            new GodotDictionary
            {
                { "name", "spawn" },
                { "aliases", new Godot.Collections.Array { "zombie" } },
                { "usage", "/spawn <僵尸id> [行]" },
                { "desc", "刷一只僵尸，行从 1 数（不给 = 中间那行），如 /spawn pvz:cone 2" },
            },
            new GodotDictionary
            {
                { "name", "wave" },
                { "aliases", new Godot.Collections.Array() },
                { "usage", "/wave" },
                { "desc", "立刻推进一波（旗帜波会先播预警）" },
            },
            new GodotDictionary
            {
                { "name", "win" },
                { "aliases", new Godot.Collections.Array() },
                { "usage", "/win" },
                { "desc", "走真实通关流程（掉战利品 / 奖杯，点开才结算；只有关卡里有效）" },
            },
            new GodotDictionary
            {
                { "name", "speed" },
                { "aliases", new Godot.Collections.Array { "timescale" } },
                { "usage", "/speed <倍率>" },
                {
                    "desc", string.Format(CultureInfo.InvariantCulture,
                        "全局倍速 {0:F2} - {1:F1}（含界面），如 /speed 2", MIN_TIME_SCALE, MAX_TIME_SCALE)
                },
            },
            new GodotDictionary
            {
                { "name", "mod" },
                { "aliases", new Godot.Collections.Array() },
                { "usage", "/mod <模组id> [on|off]" },
                { "desc", "开关模组（不给 on/off = 切换），重启后生效，如 /mod chat off" },
            },
        };
    }

    /// <summary>模组详情里的指令清单（`用法 ｜ 说明`）；`/help` 只列名字，详情走 `/help <指令名>`</summary>
    public static Godot.Collections.Array<string> help_lines()
    {
        var lines = new Godot.Collections.Array<string>();
        foreach (var row in commands())
        {
            lines.Add($"{row["usage"].AsString()} ｜ {row["desc"].AsString()}");
        }
        return lines;
    }

    /// <summary>
    /// 执行一条聊天消息；**返回 true = 这条已被本模组吃掉**（调用方不再当聊天发出去）
    ///
    /// 只认 `/` 开头；`/` 后面是空的话给一句提示，也算吃掉（不该当聊天发出去）。
    /// </summary>
    public static bool execute(string raw_text, Node chat)
    {
        var body = raw_text.StripEdges();
        if (!body.StartsWith(PREFIX, StringComparison.Ordinal))
        {
            return false;
        }
        body = body.Substring(PREFIX.Length).StripEdges();
        if (body.Length == 0)
        {
            _reply(chat, "只敲一个斜杠没有指令；/help 看全部", true);
            return true;
        }
        // 参数按空白切（连续空格 / Tab 都算一个分隔）
        var parts = body.Replace("\t", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            _reply(chat, "只敲一个斜杠没有指令；/help 看全部", true);
            return true;
        }
        var typed = parts[0].ToLowerInvariant();
        var name = _canonical(typed);
        if (name.Length == 0)
        {
            _reply(chat, $"没有这条指令：{PREFIX}{typed}（/help 看全部）", true);
            return true;
        }
        var args = new Godot.Collections.Array();
        for (var i = 1; i < parts.Length; i++)
        {
            args.Add(parts[i]);
        }
        // 联机时客户端不许改世界；`LOCAL_COMMANDS` 那些只动本机界面，客户端照常可用
        if (!_is_local_command(name) && _is_remote_client(chat))
        {
            _reply(chat, "联机时指令只在房主那台机器上生效", true);
            return true;
        }
        _run(name, args, chat);
        return true;
    }

    //region 分发

    private static void _run(string name, Godot.Collections.Array args, Node chat)
    {
        // 联动进来的指令先查（内置名字不许被外部占用，所以两边不会撞）
        if (_external.ContainsKey(name))
        {
            _invoke_external(_external[name].AsGodotDictionary(), args, chat);
            return;
        }
        switch (name)
        {
            case "help":
                _cmd_help(args, chat);
                break;
            case "cls":
                _cmd_cls(chat);
                break;
            case "sun":
                _cmd_sun(args, chat);
                break;
            case "coin":
                _cmd_coin(args, chat);
                break;
            case "kill":
                _cmd_kill(chat);
                break;
            case "killall":
                _cmd_killall(chat);
                break;
            case "spawn":
                _cmd_spawn(args, chat);
                break;
            case "wave":
                _cmd_wave(chat);
                break;
            case "win":
                _cmd_win(chat);
                break;
            case "speed":
                _cmd_speed(args, chat);
                break;
            case "mod":
                _cmd_mod(args, chat);
                break;
            default:
                _reply(chat, $"没有这条指令：{PREFIX}{name}", true);
                break;
        }
    }

    /// <summary>指令主名（含别名）→ 主名；不认识给空串</summary>
    private static string _canonical(string typed)
    {
        foreach (var row in commands())
        {
            if (row["name"].AsString() == typed)
            {
                return typed;
            }
            foreach (var alias in row["aliases"].AsGodotArray())
            {
                if (alias.AsString() == typed)
                {
                    return row["name"].AsString();
                }
            }
        }
        return "";
    }

    /// <summary>一条指令的元数据（`/help <指令名>` 用）；不认识给空字典</summary>
    private static GodotDictionary _row_of(string name)
    {
        foreach (var row in commands())
        {
            if (row["name"].AsString() == name)
            {
                return row;
            }
        }
        return new GodotDictionary();
    }

    //endregion

    //region 联动：别的模组登记进来的指令（由 `CommandApi` 调用，模组别直接调这里）

    /// <summary>
    /// 登记一条外部指令
    ///
    /// [param row] 元数据（`name` / `usage` / `desc` / `aliases`）
    /// [param handler] 处理函数：`void handler(Array args, Node chat, Callable reply)`
    /// [param owner] 登记它的模组 id（关掉那个模组时靠它整批撤走）
    ///
    /// 校验（都只打 error 返回 false，不抛异常 —— 一个模组写歪了不该把玩家的指令表搞坏）：
    ///   · 名字不能为空 / 带空格 / 带斜杠；
    ///   · **内置指令的名字与别名不许被占**；
    ///   · 别的模组已登记的名字 / 别名也不许占；
    ///   · 自己的同名指令重复登记 = 覆盖（幂等，方便「关掉再打开」时不用先撤）。
    /// </summary>
    public static bool register_external(GodotDictionary row, Callable handler, StringName owner)
    {
        var name = row.ContainsKey("name") ? row["name"].AsString().StripEdges() : "";
        if (name.Length == 0 || name.Contains(' ') || name.Contains(PREFIX))
        {
            Log.Error($"指令模组: 外部指令名不合法「{name}」（不能为空 / 带空格 / 带斜杠）");
            return false;
        }
        if (!_is_valid_callable(handler))
        {
            Log.Error($"指令模组: 外部指令 /{name} 没给处理函数，登记失败");
            return false;
        }
        var aliases = new Godot.Collections.Array<string>();
        if (row.ContainsKey("aliases"))
        {
            foreach (var alias in row["aliases"].AsGodotArray())
            {
                var text = alias.AsString().StripEdges();
                if (text.Length > 0 && !aliases.Contains(text))
                {
                    aliases.Add(text);
                }
            }
        }
        var candidates = new List<string> { name };
        candidates.AddRange(aliases);
        // 内置优先：外部登记只能**新增**，不能拿内置的名字 / 别名
        foreach (var builtin in _builtin_commands())
        {
            foreach (var candidate in candidates)
            {
                if (_row_has_name(builtin, candidate))
                {
                    Log.Error($"指令模组: /{candidate} 是内置指令（或它的别名），模组 [{owner}] 不能占用");
                    return false;
                }
            }
        }
        // 别的模组已经登记的也不许撞
        foreach (var other_name in _external.Keys)
        {
            var other = _external[other_name].AsGodotDictionary();
            var other_owner = other.ContainsKey("owner") ? other["owner"].AsStringName() : new StringName("");
            if (other_owner == owner)
            {
                continue;
            }
            foreach (var candidate in candidates)
            {
                if (_row_has_name(other, candidate))
                {
                    Log.Error($"指令模组: /{candidate} 已被模组 [{other_owner}] 占了，模组 [{owner}] 登记失败");
                    return false;
                }
            }
        }
        var usage = row.ContainsKey("usage") ? row["usage"].AsString().StripEdges() : "";
        if (usage.Length == 0)
        {
            usage = PREFIX + name;
        }
        _external[name] = new GodotDictionary
        {
            { "name", name },
            { "aliases", aliases },
            { "usage", usage },
            { "desc", row.ContainsKey("desc") ? row["desc"].AsString() : "" },
            { "owner", owner },
            { "handler", handler },
            // 只动本机的指令：联机客户端也放行（`_is_local_command()` 读这个键）
            { "local", row.ContainsKey("local") && row["local"].AsBool() },
        };
        Log.Info($"指令模组: 模组 [{owner}] 登记了指令 /{name}");
        return true;
    }

    /// <summary>这条元数据里的这个名字算不算「它的」：主名或任一别名</summary>
    private static bool _row_has_name(GodotDictionary row, string name)
    {
        if (row.ContainsKey("name") && row["name"].AsString() == name)
        {
            return true;
        }
        if (!row.ContainsKey("aliases"))
        {
            return false;
        }
        var aliases = row["aliases"];
        if (aliases.VariantType != Variant.Type.Array)
        {
            return false;
        }
        foreach (var alias in aliases.AsGodotArray())
        {
            if (alias.AsString() == name)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>撤销一条外部指令（按主名）：撤掉了返回 true</summary>
    public static bool unregister_external(string name)
    {
        if (!_external.ContainsKey(name))
        {
            return false;
        }
        _external.Remove(name);
        return true;
    }

    /// <summary>撤销**某个模组**登记的全部外部指令：返回撤掉了几条</summary>
    public static int unregister_external_owner(StringName owner)
    {
        var removed = new List<string>();
        foreach (var name in _external.Keys)
        {
            var entry = _external[name].AsGodotDictionary();
            var entry_owner = entry.ContainsKey("owner") ? entry["owner"].AsStringName() : new StringName("");
            if (entry_owner == owner)
            {
                removed.Add(name.AsString());
            }
        }
        foreach (var name in removed)
        {
            _external.Remove(name);
        }
        if (removed.Count > 0)
        {
            Log.Info($"指令模组: 模组 [{owner}] 撤销了 {removed.Count} 条指令 [{string.Join(", ", removed)}]");
        }
        return removed.Count;
    }

    /// <summary>这个模组有没有登记过这条指令</summary>
    public static bool has_external(string name)
    {
        return _external.ContainsKey(name);
    }

    /// <summary>清空**全部**外部指令（本模组自己 `on_unload()` 时调）</summary>
    public static void clear_external()
    {
        _external.Clear();
    }

    /// <summary>调用一条外部指令：把「回一句话」包成 Callable 交给它，反馈口径与内置指令完全一致</summary>
    private static void _invoke_external(GodotDictionary row, Godot.Collections.Array args, Node chat)
    {
        var handler = row.ContainsKey("handler") ? row["handler"].AsCallable() : default;
        if (!_is_valid_callable(handler))
        {
            _reply(chat, "这条指令已经被它的模组撤掉了", true);
            return;
        }
        // C# 侧 Reply 是两个参数：外部模组写 `reply.Call("文本", false)`（失败传 true）
        var reply = Callable.From<string, bool>((text, is_error) => _reply(chat, text, is_error));
        handler.Call(args, chat, reply);
    }

    //endregion

    //region 各条指令

    private static void _cmd_help(Godot.Collections.Array args, Node chat)
    {
        if (args.Count > 0)
        {
            var name = _canonical(args[0].AsString().ToLowerInvariant());
            var row = _row_of(name);
            if (row.Count == 0)
            {
                _reply(chat, $"没有这条指令：{PREFIX}{args[0].AsString()}（/help 看全部）", true);
                return;
            }
            _reply(chat, $"{row["usage"].AsString()} ｜ {row["desc"].AsString()}");
            return;
        }
        // 只列名字：说明留给 `/help <指令名>`，全堆在这里会刷屏
        var names = new List<string>();
        foreach (var row in commands())
        {
            names.Add(PREFIX + row["name"].AsString());
        }
        _reply(chat, string.Join("、", names));
    }

    /// <summary>
    /// 清屏：把聊天框的历史与已画出来的消息行一起清掉（走聊天模组的 `clear_history()`）
    ///
    /// ★ 这里**故意不回系统消息**：屏幕变空本身就是看得见的反馈，
    ///   再补一行黄字等于没清干净；联机时那行还会广播给全屋，看着像别人也被清了。
    ///   成功只写一条本地 `Log`，失败才照旧用 `_reply()` 报错。
    /// </summary>
    private static void _cmd_cls(Node chat)
    {
        if (chat == null || !chat.HasMethod("clear_history"))
        {
            _reply(chat, "拿不到聊天服务，/cls 没生效", true);
            return;
        }
        var count = chat.Call("clear_history").AsInt32();
        Log.Info($"指令：已清空聊天框（{count} 条消息）");
    }

    private static void _cmd_sun(Godot.Collections.Array args, Node chat)
    {
        if (args.Count == 0 || !_is_int(args[0].AsString()))
        {
            _reply(chat, "用法：/sun <数量>（例：/sun 500；负数是扣）", true);
            return;
        }
        var manager = _battle_manager(chat);
        if (manager == null)
        {
            _reply(chat, "不在关卡里，/sun 没生效", true);
            return;
        }
        var value = _to_int(args[0].AsString());
        // 与玩家点掉一颗阳光同一入口：卡槽自己刷新数字并重判每张卡够不够钱
        manager.add_sun(value);
        _reply(chat, $"阳光 {_signed(value)}");
    }

    private static void _cmd_coin(Godot.Collections.Array args, Node chat)
    {
        if (args.Count == 0 || !_is_int(args[0].AsString()))
        {
            _reply(chat, "用法：/coin <数量>（例：/coin 1000；负数是扣）", true);
            return;
        }
        var manager = UserManager.Instance;
        var profile = manager?.get_current_profile();
        if (profile == null)
        {
            _reply(chat, "没有当前用户，/coin 没生效", true);
            return;
        }
        var value = _to_int(args[0].AsString());
        profile.add_coins(value);
        manager.save_users();
        manager.notify_profile_changed();
        _reply(chat, $"金币 {_signed(value)}（当前 {profile.coins}）");
    }

    private static void _cmd_kill(Node chat)
    {
        var manager = _battle_manager(chat);
        if (manager == null)
        {
            _reply(chat, "不在关卡里，/kill 没生效", true);
            return;
        }
        var killed = 0;
        foreach (var zombie in manager.get_zombies())
        {
            if (zombie == null || !GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
            {
                continue;
            }
            // 僵王不吃这条（Dream 的「清场」同样跳过僵王）
            if (zombie.is_boss() || zombie.is_mowed())
            {
                continue;
            }
            zombie.die(DeathMethods.DEFAULT);
            killed += 1;
        }
        _reply(chat, $"已清场 {killed} 只（僵王不受影响）");
    }

    /// <summary>
    /// 秒杀全屏：对每只僵尸发一次 999999 伤害 —— 走完整伤害管线，死亡流程 / 亡语 / 掉落与被打死一致
    ///
    /// 与 Dream 的差异：本项目没有 `DamageSystem.is_instant_kill`，所以僵王仍按自己的规则
    /// （只在低头窗口吃伤害、血量封 1）走，这一发不一定当场打死它。
    /// </summary>
    private static void _cmd_killall(Node chat)
    {
        var manager = _battle_manager(chat);
        if (manager == null)
        {
            _reply(chat, "不在关卡里，/killall 没生效", true);
            return;
        }
        var hit = 0;
        foreach (var zombie in manager.get_zombies())
        {
            if (zombie == null || !GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
            {
                continue;
            }
            zombie.take_damage(DamageKeys.create(999999, null, 0, DamageKeys.TYPE_NORMAL));
            hit += 1;
        }
        _reply(chat, $"对 {hit} 只僵尸造成大伤害（僵王只在低头窗口吃）");
    }

    private static void _cmd_spawn(Godot.Collections.Array args, Node chat)
    {
        if (args.Count == 0)
        {
            _reply(chat, "用法：/spawn <僵尸id> [行]（例：/spawn pvz:cone 2）", true);
            return;
        }
        var zombie_type = new StringName(args[0].AsString().StripEdges().ToLowerInvariant());
        if (ZombieRegistry.find(ModLoader.Instance.registries, zombie_type) == null)
        {
            _reply(chat, $"未知僵尸类型：{args[0].AsString()}（带命名空间，如 pvz:cone）", true);
            return;
        }
        if (args.Count >= 2 && !_is_int(args[1].AsString()))
        {
            _reply(chat, "行号要写数字（从 1 数），如 /spawn pvz:cone 2", true);
            return;
        }
        var manager = _battle_manager(chat);
        if (manager == null)
        {
            _reply(chat, "不在关卡里，/spawn 没生效", true);
            return;
        }
        var flow = manager.get_flow();
        if (flow == null || !flow.is_running())
        {
            _reply(chat, "还没开战（选卡 / 准备阶段不能刷僵尸）", true);
            return;
        }
        var rows = manager.get_row_count();
        if (rows <= 0)
        {
            _reply(chat, "本关没有僵尸行", true);
            return;
        }
        // 不给行 = 中间那行（5 行时是第 3 行）
        var lane = (int)((rows - 1) / 2.0f);
        if (args.Count >= 2)
        {
            lane = Mathf.Clamp(_to_int(args[1].AsString()) - 1, 0, rows - 1);
        }
        var spawned = manager.spawn_zombie(zombie_type, lane);
        if (spawned == null)
        {
            _reply(chat, $"第 {lane + 1} 行刷不出 {zombie_type}（类型没登记？详见日志）", true);
            return;
        }
        _reply(chat, $"第 {lane + 1} 行刷出一只 {zombie_type}");
    }

    private static void _cmd_wave(Node chat)
    {
        var manager = _battle_manager(chat);
        if (manager == null)
        {
            _reply(chat, "不在关卡里，/wave 没生效", true);
            return;
        }
        var flow = manager.get_flow();
        if (flow == null)
        {
            _reply(chat, "拿不到波次管理器", true);
            return;
        }
        if (!flow.is_running())
        {
            _reply(chat, "还没开战，/wave 没生效", true);
            return;
        }
        if (!flow.request_next_wave())
        {
            _reply(chat, "这一波推不动（最后一波已发 / 正播大波预告 / 本关不出波）", true);
            return;
        }
        _reply(chat, "已请求下一波（旗帜波会先播预警）");
    }

    private static void _cmd_win(Node chat)
    {
        var manager = _battle_manager(chat);
        if (manager == null)
        {
            _reply(chat, "不在关卡里，/win 没生效", true);
            return;
        }
        var flow = manager.get_flow();
        if (flow == null || !flow.is_running())
        {
            _reply(chat, "战斗还没开打，/win 没生效", true);
            return;
        }
        // 与「最后一波已发完 + 已清场」同一出口：战利品 / 淡出 / 颁奖照常走
        flow.all_waves_are_spawned = true;
        flow.notify_battle_cleared();
        _reply(chat, "已触发通关流程（点开奖杯 / 战利品即结算）");
    }

    private static void _cmd_speed(Godot.Collections.Array args, Node chat)
    {
        if (args.Count == 0 || !_is_float(args[0].AsString()))
        {
            _reply(chat, string.Format(CultureInfo.InvariantCulture,
                "用法：/speed <倍率>（{0:F2} - {1:F1}，例：/speed 2）", MIN_TIME_SCALE, MAX_TIME_SCALE), true);
            return;
        }
        var value = Mathf.Clamp(_to_float(args[0].AsString()), MIN_TIME_SCALE, MAX_TIME_SCALE);
        // Dream 走 `GlobalUtils.set_time_scale()`；本工程没有倍速系统，直接改引擎时间缩放
        Engine.TimeScale = value;
        _reply(chat, string.Format(CultureInfo.InvariantCulture,
            "全局倍速：{0:F2}（界面也会一起变速）", value));
    }

    private static void _cmd_mod(Godot.Collections.Array args, Node chat)
    {
        if (args.Count == 0)
        {
            _reply(chat, "用法：/mod <模组id> [on|off]（不给 on/off = 切换），如 /mod chat off", true);
            return;
        }
        var mod_id = args[0].AsString().StripEdges().ToLowerInvariant();
        if (!ModLoader.Instance.get_mod_ids().Contains(mod_id))
        {
            _reply(chat, $"未登记的模组 id：{args[0].AsString()}", true);
            return;
        }
        var enable = !ModLoader.Instance.is_enabled(mod_id);
        if (args.Count >= 2)
        {
            var flag = args[1].AsString().ToLowerInvariant();
            if (Array.IndexOf(ON_WORDS, flag) >= 0)
            {
                enable = true;
            }
            else if (Array.IndexOf(OFF_WORDS, flag) >= 0)
            {
                enable = false;
            }
            else
            {
                _reply(chat, "第二个参数只能是 on / off", true);
                return;
            }
        }
        if (!ModLoader.Instance.set_enabled(mod_id, enable))
        {
            var state = enable ? "开启" : "关闭";
            _reply(chat, $"模组 [{mod_id}] 已经是{state}状态（重启后仍{state}）", true);
            return;
        }
        _reply(chat, $"模组 [{mod_id}] 将于下次启动{(enable ? "启用" : "禁用")}");
    }

    //endregion

    //region 工具

    /// <summary>当前战斗管理器：`current_scene` 是 `battle_screen` 时才有（模组不绑具体场景脚本）</summary>
    private static BattleManager _battle_manager(Node _chat = null)
    {
        if (Engine.GetMainLoop() is not SceneTree loop)
        {
            return null;
        }
        var scene = loop.CurrentScene;
        if (scene == null || !GodotObject.IsInstanceValid(scene))
        {
            return null;
        }
        if (!scene.HasMethod("get_battle_manager"))
        {
            return null;
        }
        return scene.Call("get_battle_manager").AsGodotObject() as BattleManager;
    }

    /// <summary>是不是「联机里的客户端」（世界在房主那台机器上，客户端不执行指令）</summary>
    private static bool _is_remote_client(Node chat)
    {
        if (chat == null)
        {
            return false;
        }
        var mp = chat.Multiplayer;
        if (mp == null || mp.MultiplayerPeer == null)
        {
            return false;
        }
        return !mp.IsServer();
    }

    /// <summary>
    /// 这条指令是不是「只动本机」的：内置看 `LOCAL_COMMANDS`，外部登记看条目里的 `local`
    ///
    /// 联机客户端只放行这一类（见 `parse_and_execute`）；`/room` 就是外部登记的一个例子 ——
    /// 它改的是本机连接，不是世界状态，客户端必须能用。
    /// </summary>
    private static bool _is_local_command(string name)
    {
        if (Array.IndexOf(LOCAL_COMMANDS, name) >= 0)
        {
            return true;
        }
        if (_external.TryGetValue(name, out var value))
        {
            var row = value.AsGodotDictionary();
            return row.ContainsKey("local") && row["local"].AsBool();
        }
        return false;
    }

    /// <summary>
    /// 回一句话（黄色系统消息，没有名字）：走聊天模组的 `send_system()`
    /// [param is_error] true = 失败那一类（前缀写成「指令（失败）：」，别让人以为生效了）
    /// </summary>
    private static void _reply(Node chat, string text, bool is_error = false)
    {
        var line = is_error ? $"指令（失败）：{text}" : $"指令：{text}";
        if (chat == null || !chat.HasMethod("send_system"))
        {
            Log.Info(line);
            return;
        }
        chat.Call("send_system", line);
    }

    /// <summary>GDScript 的 `%+d`：正数带 `+`，负数自带 `-`，零是 `+0`</summary>
    private static string _signed(int value)
    {
        return value >= 0 ? $"+{value}" : value.ToString(CultureInfo.InvariantCulture);
    }

    private static bool _is_int(string text)
    {
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
    }

    private static bool _is_float(string text)
    {
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    private static int _to_int(string text)
    {
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static float _to_float(string text)
    {
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0.0f;
    }

    /// <summary>
    /// 对应 GDScript 的 `callable.is_valid()`（4.7 的 C# `Callable` 没有 `IsValid()`）
    /// </summary>
    private static bool _is_valid_callable(Callable callable)
    {
        return callable.Delegate != null || callable.Target != null;
    }

    //endregion
}
