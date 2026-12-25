using Godot;
using System;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// `--scenario=` 的执行体：起一局 → 跑固定帧数 → 导出一行 JSON 状态 → 退出
///
/// 与 [ScenarioRunner] 配套：解析在那边，这里只负责「怎么进关 / 怎么读状态」。
/// 形态偏向无人值守跑批：不点鼠标、不等字幕，帧数到了就采样退出。
/// 真正的「模拟玩家操作」仍靠手动开一局；这批场景只保证**机制不崩 + 关键读数可核对**。
/// </summary>
public partial class ScenarioDriver : Node
{
    /// <summary>状态落盘路径（一行一个 JSON，追加写；跑批后直接 <c>Get-Content</c> 看）</summary>
    public const string DUMP_PATH = "user://scenario_state.jsonl";

    /// <summary>默认跑多少帧（60 fps 下约 10 秒）</summary>
    public const int DEFAULT_FRAMES = 600;

    private enum Kind
    {
        Menu,
        Battle,
        Challenge,
        Bad,
    }

    /// <summary>原始参数（`menu` / `battle:3` / `challenge:17:900`）</summary>
    public string Spec = "";

    private Kind _kind = Kind.Menu;
    private int _index = 0;
    private int _frames = DEFAULT_FRAMES;
    private int _waited = 0;
    private bool _counting = false;
    private BattleManager _manager = null;

    public override void _Ready()
    {
        Parse();
        if (_kind == Kind.Bad)
        {
            Log.Error($"SCENARIO 参数写错：{Spec}（支持 menu / battle:<关> / challenge:<下标>，可加 :<帧数>）");
            GetTree().Quit(2);
            return;
        }
        Log.Info($"SCENARIO 开始：{Spec}（跑 {_frames} 帧后导出状态）");
        Enter();
    }

    public override void _Process(double delta)
    {
        if (!_counting)
        {
            var path = GetTree().CurrentScene != null ? GetTree().CurrentScene.SceneFilePath : "";
            var target = _kind == Kind.Menu ? "start_menu.tscn" : "battle_screen.tscn";
            if (path.EndsWith(target, StringComparison.Ordinal))
            {
                _counting = true;
            }
            return;
        }
        _waited += 1;
        if (_waited >= _frames)
        {
            DumpAndQuit();
        }
    }

    //region 解析与进关

    private void Parse()
    {
        var parts = Spec.Split(':');
        var head = parts.Length > 0 ? parts[0].Trim().ToLowerInvariant() : "";
        switch (head)
        {
            case "menu":
                _kind = Kind.Menu;
                _frames = ReadInt(parts, 1, DEFAULT_FRAMES);
                break;
            case "battle":
                _kind = Kind.Battle;
                _index = ReadInt(parts, 1, 0);
                _frames = ReadInt(parts, 2, DEFAULT_FRAMES);
                if (_index <= 0)
                {
                    _kind = Kind.Bad;
                }
                break;
            case "challenge":
                _kind = Kind.Challenge;
                _index = ReadInt(parts, 1, -1);
                _frames = ReadInt(parts, 2, DEFAULT_FRAMES);
                if (_index < 0)
                {
                    _kind = Kind.Bad;
                }
                break;
            default:
                _kind = Kind.Bad;
                break;
        }
        if (_frames <= 0)
        {
            _frames = DEFAULT_FRAMES;
        }
    }

    private static int ReadInt(string[] parts, int index, int fallback)
    {
        if (index >= parts.Length)
        {
            return fallback;
        }
        return int.TryParse(parts[index].Trim(), out var value) ? value : fallback;
    }

    private void Enter()
    {
        if (_kind == Kind.Menu)
        {
            GlobalUtils.Instance.change_scene(BattleLauncher.START_MENU_PATH);
            return;
        }
        GodotDictionary entry;
        if (_kind == Kind.Battle)
        {
            entry = AdventureProgress.build_entry(_index);
        }
        else
        {
            entry = ChallengeProgress.build_entry(_index, ChallengeProgress.get_level_id(_index));
        }
        if (entry == null || entry.Count == 0)
        {
            Log.Error($"SCENARIO 进关参数拼不出来：{Spec}（没当前用户 / 关卡没登记 / 脚本坏了）");
            GetTree().Quit(3);
            return;
        }
        if (!BattleLauncher.enter(entry))
        {
            GetTree().Quit(3);
        }
    }

    //endregion

    //region 状态导出

    private BattleManager FindManager()
    {
        var scene = GetTree().CurrentScene;
        return scene as BattleScreen != null ? ((BattleScreen)scene).get_battle_manager() : null;
    }

    private GodotDictionary Snapshot()
    {
        var data = new GodotDictionary
        {
            { "scenario", Spec },
            { "frame", Engine.GetProcessFrames() },
            { "scene", GetTree().CurrentScene != null ? GetTree().CurrentScene.SceneFilePath : "" },
            { "fps", Engine.GetFramesPerSecond() },
        };
        var profile = UserManager.Instance != null ? UserManager.Instance.get_current_profile() : null;
        if (profile != null)
        {
            data["user"] = profile.name;
            data["coins"] = profile.coins;
            data["profile_level"] = profile.level;
        }
        if (_kind != Kind.Menu)
        {
            _manager ??= FindManager();
            if (_manager != null)
            {
                var flow = _manager.get_flow();
                var bank = _manager.get_seed_bank();
                data["phase"] = flow != null ? flow.phase.ToString() : "";
                data["wave"] = flow != null ? flow.wave : 0;
                data["wave_count"] = flow != null ? flow.wave_count : 0;
                data["all_waves_spawned"] = flow != null && flow.all_waves_are_spawned;
                data["sun"] = bank != null ? bank.sun : 0;
                data["plants"] = _manager.get_plants().Count;
                data["zombies"] = _manager.get_living_zombie_count();
                data["mowers"] = _manager.count_untriggered_mowers();
            }
        }
        return data;
    }

    private void DumpAndQuit()
    {
        var json = Json.Stringify(Snapshot());
        Log.Info($"SCENARIO_STATE {json}");
        // 追加写：`ReadWrite` 只对已存在的文件有效，第一次落盘要走 `Write` 建文件
        var mode = FileAccess.FileExists(DUMP_PATH) ? FileAccess.ModeFlags.ReadWrite : FileAccess.ModeFlags.Write;
        using (var file = FileAccess.Open(DUMP_PATH, mode))
        {
            if (file != null)
            {
                if (mode == FileAccess.ModeFlags.ReadWrite)
                {
                    file.SeekEnd();
                }
                file.StoreLine(json);
            }
            else
            {
                Log.Warn($"SCENARIO 状态落盘失败（{DUMP_PATH}）：{FileAccess.GetOpenError()}");
            }
        }
        GetTree().Quit(0);
    }

    //endregion
}
