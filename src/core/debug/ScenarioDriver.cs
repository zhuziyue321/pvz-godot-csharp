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

    /// <summary>带 `:plant` 时，进关后第几帧动手（够选卡收工、卡槽就绪）</summary>
    public const int ACTION_AT_FRAME = 30;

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

    /// <summary>多带一个 `:plant` = 进关跑到第 30 帧后「种一株 + 放一只僵尸」（验落地路径不靠手点）</summary>
    private bool _do_plant = false;
    private bool _acted = false;
    private string _action_log = "";

    /// <summary>落地动作放的僵尸（`:zombie=<后缀>` 可换型，默认 `pvz:normal`；只写后缀时自动补 `pvz:`）</summary>
    private StringName _spawn_zombie_id = "pvz:normal";

    public override void _Ready()
    {
        Parse();
        if (_kind == Kind.Bad)
        {
            Log.Error($"SCENARIO 参数写错：{Spec}（支持 menu / battle:<关> / challenge:<下标>，可加 :<帧数> / :plant / :zombie=<型>）");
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
        if (_do_plant && !_acted && _waited >= ACTION_AT_FRAME)
        {
            _acted = true;
            RunAction();
        }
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
                _do_plant = HasToken(parts, "plant");
                _spawn_zombie_id = ReadZombieId(parts);
                if (_index <= 0)
                {
                    _kind = Kind.Bad;
                }
                break;
            case "challenge":
                _kind = Kind.Challenge;
                _index = ReadInt(parts, 1, -1);
                _frames = ReadInt(parts, 2, DEFAULT_FRAMES);
                _do_plant = HasToken(parts, "plant");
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

    private static bool HasToken(string[] parts, string token)
    {
        for (var i = 1; i < parts.Length; i++)
        {
            if (string.Equals(parts[i].Trim(), token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 落地动作放的僵尸：`:zombie=<后缀>`（如 `zombie=bobsled` / `zombie=dolphin_rider`），
    /// 不写 `pvz:` 时自动补；没给就还是 `pvz:normal`（老命令不变）
    /// </summary>
    private static StringName ReadZombieId(string[] parts)
    {
        const string prefix = "zombie=";
        for (var i = 1; i < parts.Length; i++)
        {
            var token = parts[i].Trim();
            if (!token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var id = token.Substring(prefix.Length);
            if (id.Length == 0)
            {
                break;
            }
            return id.Contains(':') ? new StringName(id) : new StringName("pvz:" + id);
        }
        return new StringName("pvz:normal");
    }

    /// <summary>
    /// 落地路径的跑批动作：按卡种一株 + 放一只僵尸，把两条「入树 + 记账 + 发事件」的路真的走一遍
    ///
    /// 不模拟鼠标，只调 `BattleManager` 的公开入口 —— 这一步挂了说明落地收尾（`_admit_plant` /
    /// `_admit_zombie`）坏了，比手点更早暴露。
    /// </summary>
    private void RunAction()
    {
        if (_manager == null)
        {
            _manager = FindManager();
        }
        if (_manager == null)
        {
            _action_log = "no-manager";
            Log.Warn("SCENARIO_ACTION 拿不到战斗管理器，落地动作跳过");
            return;
        }
        // 我是僵尸：卡槽里全是僵尸卡，走 `BattleScreen.command_place_plant()` 验放怪路径，
        // 顺带确认红线左侧被拒（普通关没有僵尸卡，这一段不会进）
        if (_manager.level != null && _manager.level.is_izombie && GetTree().CurrentScene is BattleScreen izombie_screen)
        {
            RunIzombieAction(izombie_screen);
            return;
        }
        var bank = _manager.get_seed_bank();
        var planted = "none";
        if (bank != null)
        {
            var count = bank.get_count();
            for (var i = 0; i < count; i++)
            {
                var packet = bank.get_packet(i);
                if (packet?.card == null || packet.card.is_zombie())
                {
                    continue;
                }
                var plant = _manager.place_plant(i, 2, 3);
                if (plant == null)
                {
                    // 开局阳光只有 50，而 2-1 的卡是 100 的豌豆：先补够再种，这条只验「落地路径」通不通
                    _manager.add_sun(200);
                    plant = _manager.place_plant(i, 2, 3);
                }
                planted = plant != null ? plant.id.ToString() : "rejected";
                break;
            }
        }
        // `from_host = true`：跑批要能指定任意僵尸型（不按关卡出怪白名单拦）
        var zombie = _manager.spawn_zombie(_spawn_zombie_id, 2, 0.0f, 1, 0, true);
        _action_log = $"plant={planted} zombie={(zombie != null ? zombie.id.ToString() : "null")}"
            + $" plants={_manager.get_plants().Count} zombies={_manager.get_living_zombie_count()}";
        Log.Info($"SCENARIO_ACTION {_action_log}");
    }

    /// <summary>
    /// 我是僵尸的落地动作：挑一张僵尸卡，在红线右侧放一只、在红线左侧试放一只（应被拒）
    ///
    /// 与普通关一样只走公开入口，不模拟鼠标：`command_place_plant()` 内部会重做
    /// 阳光 / 冷却 / 红线判定，再落到 `IzombieDirector.place_card()`。
    /// </summary>
    private void RunIzombieAction(BattleScreen screen)
    {
        var bank = _manager.get_seed_bank();
        if (bank == null)
        {
            _action_log = "izombie=no-bank";
            Log.Warn("SCENARIO_ACTION 我是僵尸：拿不到卡槽");
            return;
        }
        int lane = Mathf.Max(0, _manager.get_row_count() / 2);
        int line = _manager.get_izombie_plant_columns();
        int card_index = -1;
        var card = (CardDef)null;
        for (int i = 0; i < bank.get_count(); i++)
        {
            var candidate = bank.get_card(i);
            if (candidate != null && candidate.is_zombie())
            {
                card_index = i;
                card = candidate;
                break;
            }
        }
        if (card == null)
        {
            _action_log = "izombie=no-zombie-card";
            Log.Warn("SCENARIO_ACTION 我是僵尸：卡槽里没有僵尸卡");
            return;
        }
        bool right_ok = screen.command_place_plant(card_index, card.id, lane, line, out string right_reject);
        // 左侧试放：蹦极本来就能投植物区，换一张不能投的卡再试
        string left_reason = "";
        bool left_tried = false;
        for (int i = 0; i < bank.get_count(); i++)
        {
            var probe = bank.get_card(i);
            if (probe == null || !probe.is_zombie())
            {
                continue;
            }
            var def = ZombieRegistry.find(ModLoader.Instance.registries, probe.zombie_id);
            if (def == null || def.is_bungee())
            {
                continue;
            }
            screen.command_place_plant(i, probe.id, lane, Mathf.Max(line - 1, 0), out left_reason);
            left_tried = true;
            break;
        }
        int brains = GetTree().CurrentScene is BattleScreen brain_screen
            ? brain_screen.get_izombie_director()?.get_brain_count() ?? 0
            : 0;
        int alive = _manager.get_living_zombie_count();
        string left = !left_tried ? "no-card" : (left_reason.Length == 0 ? "BAD-ok" : "rejected");
        _action_log = $"izombie card={card.id} right={(right_ok ? "ok" : right_reject)}"
            + $" left={left} brains={brains} zombies={alive}";
        Log.Info($"SCENARIO_ACTION {_action_log}");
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
                if (_manager.level != null && _manager.level.is_izombie)
                {
                    var director = (GetTree().CurrentScene as BattleScreen)?.get_izombie_director();
                    data["brains"] = director != null ? director.get_brain_count() : 0;
                    data["izombie_columns"] = _manager.get_izombie_plant_columns();
                    var map = _manager.get_map();
                    var lawn = map != null ? map.get_lawn() : null;
                    data["red_line"] = lawn != null && lawn.GetNodeOrNull("IzombieRedLine") != null;
                    data["paper_shader"] = lawn != null && _has_paper_shader(lawn);
                }
                if (_do_plant)
                {
                    data["action"] = _action_log;
                }
            }
        }
        return data;
    }

    /// <summary>
    /// 草坪子树里有没有挂上纸板 shader（我是僵尸的植物盘应当全是它）
    /// </summary>
    private static bool _has_paper_shader(Node node)
    {
        if (node is Sprite2D sprite && sprite.Material is ShaderMaterial material
            && material.Shader != null && material.Shader.Code.Contains("shade_color"))
        {
            return true;
        }
        foreach (Node child in node.GetChildren())
        {
            if (_has_paper_shader(child))
            {
                return true;
            }
        }
        return false;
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
