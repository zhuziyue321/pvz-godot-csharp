using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 双人对战模组入口：登记对战关卡 + 在设置面板「模组」页的本模组详情里放「开始对战」与三项设置。
///
/// 入口就一个按钮：进关参数与自制关卡同形（`level = 0` + `custom_level = true`），
/// 不写冒险 / 挑战进度、不掉战利品，退出走暂停菜单回主菜单；
/// 输了由战斗界面的结算框接住，「再来一局」重进同一个关卡 id 即可。
/// </summary>
public partial class Main : ModBase
{
    /// <summary>对战关卡在 `level` 表里的 id（`pvp:duel`）</summary>
    public const string LEVEL_ID = "pvp:duel";

    /// <summary>关卡脚本（关卡表只登记路径，每次进关现造一份）</summary>
    public const string LEVEL_SCRIPT = "res://mods/pvp/PvpLevel.cs";

    /// <summary>关卡显示名（结算 / 关卡表都用这一个）</summary>
    public const string LEVEL_NAME = "双人对战";

    /// <summary>进关场地不写死：读 `PvpSettings.scene_id()`（默认白天前院，设置里可切前院夜晚）</summary>

    private Label _status = null;

    public override void on_load()
    {
        PvpSettings.load();
        PvpExtraZombies.register_into(this);
        // 僵尸卡底板是本模组带的电视版素材；核心只留可登记的空位
        SeedPacketWidget.ZombiePacketTexture = "res://mods/pvp/assets/image/pvp/seedpacket_zombie.png";
        _register_level();
        // 扩展僵尸出生就挂对战专属组件（爆炸小鬼的自爆计时；见 PvpSuperFanImpComponent）
        listen(CoreEvents.BATTLE_ZOMBIE_SPAWNED, _on_zombie_spawned);
        set_settings_builder(Callable.From<SettingsPage>(_build_settings));
    }

    public override void on_unload()
    {
        SeedPacketWidget.ZombiePacketTexture = "";
        PvpExtraZombies.unregister_from(this);
    }

    /// <summary>爆炸小鬼 / 普通小鬼一出生就挂组件；普通小鬼的自灭只在 `PvpRules.vs_active` 时打开计时</summary>
    private void _on_zombie_spawned(GodotDictionary payload)
    {
        if (payload["zombie"].AsGodotObject() is not Zombie zombie || zombie.definition == null)
        {
            return;
        }
        if (zombie.definition.has_flag("is_super_fan_imp"))
        {
            PvpSuperFanImpComponent.attach(zombie);

            return;
        }
        // 普通小鬼（巨人扔出来的那只也走这条路）：对战里出生即开 11~16.5 秒自灭计时
        if (zombie.definition.id == PvpRules.IMP_ID)
        {
            PvpImpPopComponent.attach(zombie);
            if (PvpRules.vs_active)
            {
                PvpImpPopComponent.arm_on(zombie);
            }

            return;
        }
        // 鸽子：飞 / 落 / 啄 / 起飞整段由组件接管（召唤出来的那几只由喂食者挂，这里兜底）
        if (zombie.definition.has_flag("is_pigeon"))
        {
            PvpPigeonComponent.attach(zombie);

            return;
        }
        if (zombie.definition.has_flag("is_pigeon_feeder"))
        {
            PvpPigeonFeederComponent.attach(zombie);
        }
    }

    /// <summary>
    /// 把对战关卡登记进 `level` 表（`on_load()` 是最后的登记窗口；全部装完就冻结）
    ///
    /// 只登记不建关卡：每次点按钮现造一份（`PvpLevel` 的构造器里有全部默认值）。
    /// </summary>
    private void _register_level()
    {
        var definition = new GodotDictionary
        {
            { "script", LEVEL_SCRIPT },
            { "adventure_level", 0 },
            { "display_name", LEVEL_NAME },
        };
        if (!register(BattleLevels.TABLE, "duel", definition))
        {
            Log.Warn($"[{id}] 对战关卡登记失败（{LEVEL_SCRIPT}）");
            return;
        }
        Log.Info($"[{id}] 对战关卡已登记：{LEVEL_ID}");
    }

    #region 模组页

    /// <summary>「模组」页选中本模组时拼进右侧详情的内容</summary>
    private void _build_settings(SettingsPage page)
    {
        page.add_section("双人对战");
        page.add_hint("同一台电脑两个人打：1P 拿鼠标、2P 拿键盘，开局先选阵营（1P 点板、2P ←/→），选到哪边就用自己那套设备打哪边。\n"
            + "开局先走一遍 BP：双方各禁对方 4 张、各选 5 张（植物方固定带一张向日葵），"
            + "也可以切回固定卡组直接开打。\n"
            + "植物方赢：打穿 3 个靶子僵尸（每行右边缘一个，头顶有血量，只有豌豆这类飞行物打得到）。\n"
            + "僵尸方赢：任何一只僵尸走进房子。倒计时归零不是结束，而是进死斗。");

        var start_button = UiStyle.make_button("开始对战", 200.0f);
        start_button.Pressed += _on_start_pressed;
        page.add_node(start_button);

        _status = page.add_hint(_build_status_text());

        page.add_section("键位与规则");
        page.add_hint("鼠标那一家：植物点卡种植物（阳光落地自动收）；僵尸点卡槽换卡、左键点草坪放置（只有右半边亮）。"
            + "多余的植物打不到靶子 —— 一条路要先清干净，豌豆才能飞到最右边打穿靶子。\n"
            + "键盘那一家：方向键移动光标 / 选框（植物限左六列），Z / X 前后换卡，回车种下或放下。\n"
            + "BP：左边植物池、右边僵尸池。禁对方的卡就点对方那一柜、选卡点自己那一柜；僵尸方也能方向键 + 回车。\n"
            + "大脑：开局 50（电视版白天口径；场景切到前院夜晚则两边各 150，且不落阳光、夜行植物 +25）；"
            + "每座墓碑每过一会儿冒一颗脑子（25），自动飞进右边的计数里。\n"
            + "墓碑：50 大脑一座，场上最多 8 座，350 血 —— 植物方的子弹能把它打塌，碑立着时本行靶子也打不到。\n"
            + "死斗：倒计时到点后固定为电视版模式 1（产资源卡停用 / 冷却缩短 / 阳光与脑掉落双倍加速）。");

        page.add_section("对战设置");
        var scenes = new Godot.Collections.Array<string>();
        foreach (var label in PvpRules.SCENE_LABELS)
        {
            scenes.Add(label);
        }
        page.add_option("对战场景", scenes, PvpSettings.scene, _on_scene_changed);
        page.add_option("开局卡组",
            new Godot.Collections.Array<string> { "先走 BP 选卡（电视版自定义双选卡）", "固定卡组直接开打" },
            PvpSettings.draft_mode, _on_draft_mode_changed);
        page.add_option("额外卡槽",
            new Godot.Collections.Array<string> { "关闭（各 6 张）", "开启（各 7 张）" },
            PvpSettings.extra_slot, _on_extra_slot_changed);
        var items = new Godot.Collections.Array<string>();
        foreach (var label in PvpRules.MATCH_SECONDS_LABELS)
        {
            items.Add(label);
        }
        page.add_option("死斗倒计时", items, PvpSettings.match_option_index(), _on_match_length_changed);
        page.add_slider("墓碑产脑间隔（秒）", PvpSettings.BRAIN_INTERVAL_MIN, PvpSettings.BRAIN_INTERVAL_MAX,
            PvpSettings.BRAIN_INTERVAL_STEP, PvpSettings.brain_interval, _on_brain_interval_changed);
        page.add_slider("额外开局墓碑（固定 2 座之外）", PvpSettings.START_GRAVES_MIN, PvpSettings.START_GRAVES_MAX, 1.0f,
            PvpSettings.start_graves, _on_start_graves_changed);

        page.add_section("平衡性（移植自电视版对战）");
        page.add_option("配平口径",
            new Godot.Collections.Array<string> { "电视版新平衡", "电视版 Legacy 旧表" },
            PvpSettings.balance_mode, _on_balance_mode_changed);
        page.add_option("资源掉落",
            new Godot.Collections.Array<string> { "关闭", "墓碑被打掉掉脑", "向日葵死亡掉阳光", "两者都掉" },
            PvpSettings.resource_drop, _on_resource_drop_changed);
        page.add_hint("电视版口径（新平衡、不洗牌）：豌豆 75 / 坚果 50 / 土豆雷 50 / 寒冰 125 / 樱桃 150（冷却 6 秒）"
            + " / 双发 150（15 秒）；僵尸普通 25 / 路障 50 / 撑杆 75 / 铁桶 100 / 橄榄球 150，墓碑 50 脑、0.75 秒一张。"
            + "Legacy 旧表是电视版的另一套（坚果 50、撑杆 100、普通僵尸 25 / 0.75 秒）。"
            + "死斗固定为电视版模式 1（产资源卡停用 + 冷却缩短 + 掉落双份）。"
            + "改动立刻存到 user://pvp.cfg，下一局生效。");
    }

    private string _build_status_text()
    {
        var balance = PvpSettings.balance_mode == (int)PvpRules.BalanceMode.TvBalanced
            ? "电视版新平衡"
            : "电视版 Legacy 旧表";
        var drop = PvpSettings.resource_drop switch
        {
            1 => "墓碑掉脑",
            2 => "向日葵掉阳光",
            3 => "墓碑 + 向日葵",
            _ => "关",
        };
        return $"当前配置：{PvpRules.SCENE_LABELS[PvpSettings.scene]}\n"
            + $"死斗倒计时 {PvpSettings.match_seconds} 秒 · 墓碑每 {PvpSettings.brain_interval:0.#} 秒一颗脑子"
            + $" · 开局固定 2 座碑 + 额外 {PvpSettings.start_graves} 座\n"
            + $"开局 {(PvpSettings.draft_mode == (int)DraftMode.BanPick ? "BP 选卡" : "固定卡组")}"
            + $" · {PvpDraftRules.slots(PvpSettings.extra_slot != 0)} 张卡 · 配平 {balance} · 资源掉落 {drop}";
    }

    private void _on_scene_changed(int index)
    {
        PvpSettings.scene = Mathf.Clamp(index, 0, PvpRules.SCENE_LABELS.Length - 1);
        PvpSettings.save();
        _refresh_status();
    }

    private void _on_balance_mode_changed(int index)
    {
        PvpSettings.balance_mode = Mathf.Clamp(index, (int)PvpRules.BalanceMode.TvBalanced,
            (int)PvpRules.BalanceMode.Legacy);
        PvpSettings.save();
        _refresh_status();
    }

    private void _on_resource_drop_changed(int index)
    {
        PvpSettings.resource_drop = Mathf.Clamp(index, 0, 3);
        PvpSettings.save();
        _refresh_status();
    }

    private void _on_draft_mode_changed(int index)
    {
        PvpSettings.draft_mode = Mathf.Clamp(index, (int)DraftMode.Fixed, (int)DraftMode.BanPick);
        PvpSettings.save();
        _refresh_status();
    }

    private void _on_extra_slot_changed(int index)
    {
        PvpSettings.extra_slot = Mathf.Clamp(index, 0, 1);
        PvpSettings.save();
        _refresh_status();
    }

    private void _on_match_length_changed(int index)
    {
        if (index < 0 || index >= PvpRules.MATCH_SECONDS_OPTIONS.Length)
        {
            return;
        }
        PvpSettings.match_seconds = PvpRules.MATCH_SECONDS_OPTIONS[index];
        PvpSettings.save();
        _refresh_status();
    }

    private void _on_brain_interval_changed(float value)
    {
        PvpSettings.brain_interval = Mathf.Clamp(value, PvpSettings.BRAIN_INTERVAL_MIN,
            PvpSettings.BRAIN_INTERVAL_MAX);
        PvpSettings.save();
        _refresh_status();
    }

    private void _on_start_graves_changed(float value)
    {
        PvpSettings.start_graves = Mathf.Clamp(Mathf.RoundToInt(value), PvpSettings.START_GRAVES_MIN,
            PvpSettings.START_GRAVES_MAX);
        PvpSettings.save();
        _refresh_status();
    }

    private void _refresh_status()
    {
        if (_status == null || !GodotObject.IsInstanceValid(_status))
        {
            return;
        }
        _status.Text = _build_status_text();
    }

    #endregion

    #region 进关

    private void _on_start_pressed()
    {
        _ensure_wide_screen();
        var entry = new GodotDictionary
        {
            { "level", 0 },
            { "level_id", LEVEL_ID },
            { "display_name", LEVEL_NAME },
            { "custom_level", true },
            { "scene_id", PvpSettings.scene_id() },
            { "flow_id", BattleFlows.NORMAL },
            { "wave_count", 1 },
        };
        if (!BattleLauncher.prepare(entry))
        {
            _set_status("进关参数校验没过，详见日志。");
            return;
        }
        _stop_battle_if_any();
        // 面板是常驻层，不关就会盖在新进的战斗上
        SettingsPanel.Instance.close();
        if (!BattleLauncher.enter(entry))
        {
            _set_status("进关失败，详见日志。");
        }
    }

    /// <summary>
    /// 僵尸方面板钉在草坪右侧那条空边上，只有 16:9（1066×600，右侧各空 133 px）放得下：
    /// 4:3 / 3:2 / 16:10 的视口只比草坪宽 0~160 px，面板会盖到第 8 列（靶子和僵尸落点）。
    /// 所以进关前把画面比例抬到 16:9 —— 设置项照常生效，玩家之后可以自己改回去。
    /// </summary>
    private void _ensure_wide_screen()
    {
        var display = DisplaySettings.Instance;
        if (display == null || display.get_ratio_index() >= DisplaySettings.DEFAULT_INDEX)
        {
            return;
        }
        Log.Info($"[pvp] 画面比例 {display.get_ratio_label()} 放不下僵尸方面板，切到 16:9");
        display.set_ratio_index(DisplaySettings.DEFAULT_INDEX);
    }

    private void _set_status(string text)
    {
        if (_status == null || !GodotObject.IsInstanceValid(_status))
        {
            return;
        }
        _status.Text = text;
    }

    /// <summary>已经在一场战斗里时先让那一场收手（暂停中的先把暂停解开）</summary>
    private void _stop_battle_if_any()
    {
        if (Engine.GetMainLoop() is not SceneTree tree)
        {
            return;
        }
        if (tree.Paused)
        {
            tree.Paused = false;
        }
        var scene = tree.CurrentScene;
        if (scene == null || !GodotObject.IsInstanceValid(scene) || !scene.HasMethod("_stop_battle"))
        {
            return;
        }
        scene.Call("_stop_battle");
    }

    #endregion
}
