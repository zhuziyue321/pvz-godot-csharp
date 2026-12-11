using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz.Mods.DebugMode;

/// <summary>
/// 调试模式模组：往设置面板挂一个「调试」页签，里面放调试开关 / 按钮
///
/// 移植自 `../pvz-dream-refactor/mods/debug_mode/main.gd`（源：`../Dream/mods_builtin/debug_mode`）。
/// 页签走 `SettingsPanel.register_page()`，内容由 `SettingsPage` 的 `add_*` 拼。现在七项：
///   · 「沙盒地图」下拉框 + 「测试沙盒」按钮：进本模组的 `debug_mode:test_sandbox` 关
///     （地图 = 下拉框选的 `battle_scene`，默认白天前院，不出僵尸；选卡第 1 页植物 / 第 2 页僵尸，
///     僵尸卡选中后点草坪就放一只，见 `TestSandbox.cs`）；
///   · 「创造模式」：打开后当前用户档的所有解锁判断一律放行
///     （三个模式 / 图鉴 / 商店 / 花园 / 选关奖杯锁 / 成就墙），用来跳进度测内容；
///     战斗里卡槽的「冷却中 / 阳光不足」也放行（`card.use_check`）—— 只免「拦」，
///     用掉时照常扣阳光、照常进冷却，不是「无冷却无消耗」；
///   · 「一键购买」按钮：不扣金币，把商店里还能买的货一次全记进档（卡片槽买到满、
///     两辆清洁车、钉耙、坚果愈合术、九张紫卡；花园解锁后花园两页一起买），
///     写入逻辑与货架同一份口径（`StoreScreen.buy_all_for_debug()`）；
///   · 「直接过关」按钮：把眼前这一关直接过掉 —— 战斗里点 = 本关判胜（照常掉战利品 / 颁奖），
///     不在战斗里点 = 把当前该打的那关记成已通关（0 金币）、进度推到下一关；
///   · 「杀死僵尸」按钮：战斗里点 = 场上所有活着的僵尸一起走 `Zombie.die(默认)` ——
///     不是 `queue_free()`，倒地动画 / 掉钱 / 波次里的血量统计 / 清场判定都照常；
///   · 「按名进关」通道：一个输入框（关卡注册名，即 `level` 表的 id，如
///     `pvz:adventure_01_01` / `pvz:minigame_01_bowling`，`pvz:` 前缀可省）+ 一个按钮，
///     按名字直接进那一关 —— 冒险关照当前进度算周目 / 重玩，迷你游戏照常写挑战记录；
///   · 「事件总线」：把每个事件的 emit 次数与监听数打到日志。
///
/// 状态落在个人档里（`PlayerProfile.creator_mode` → `user://users/&lt;id&gt;/profile.json`），所以：
///   · 关掉开关就回到真实进度，不动 `level / 记录 / 成就` 这些存档字段；
///   · 每个用户各开各的；没有当前用户时无处保存，勾选框会弹回原位。
///
/// 面板在标题画面就建好了，那时可能还没有用户，所以勾选框 / 进度行在切换用户后要重新同步。
///
/// 关联：TestSandbox.cs ｜ `docs/模块/测试沙盒.md`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>页签 key，带模组命名空间：面板按它去重，卸载也用同一个</summary>
    public static readonly StringName PAGE_KEY = "debug_mode:settings";

    /// <summary>
    /// 测试沙盒：关卡脚本（不放在 `levels/` 下，免得被 `custom_level` 模组再扫一遍）
    ///
    /// 路径**大小写必须和文件名一致**：C# 脚本按 `[ScriptPath]` 的路径串在程序集里查类，
    /// 串不相等就是 null（`AssetRegistry.get_resource()` 不会在 Windows 上兜底，实测取不到）。
    /// </summary>
    public const string TEST_LEVEL_SCRIPT = "res://mods/debug_mode/TestSandbox.cs";
    /// <summary>关卡注册 id（`register()` 会加模组命名空间，正好就是这个串）</summary>
    public static readonly StringName TEST_LEVEL_ID = "debug_mode:test_sandbox";

    /// <summary>创造模式勾选框（切换用户后要同步显示，所以自己留着引用）</summary>
    private CheckBox _creator_check;
    /// <summary>「一键购买」按钮与它下面那行状态（只显示本次结果，不随用户重刷）</summary>
    private Button _shop_button;
    private Label _shop_status;
    /// <summary>「直接过关」按钮与它下面那行状态（切用户 / 过关后要重刷，所以自己留着引用）</summary>
    private Button _pass_button;
    private Label _pass_status;
    /// <summary>「杀死僵尸」按钮与它下面那行状态（只显示本次结果，不随用户重刷）</summary>
    private Button _kill_button;
    private Label _kill_status;
    /// <summary>「按名进关」的输入框 / 按钮 / 状态行（只用来判空，不随用户重刷）</summary>
    private LineEdit _jump_edit;
    private Button _jump_button;
    private Label _jump_status;
    /// <summary>事件总线统计行（点「打印统计」后显示一行摘要）</summary>
    private Label _event_status;
    /// <summary>「测试沙盒」按钮与它下面那行状态（只显示本次结果，不随用户重刷）</summary>
    private Button _test_button;
    private Label _test_status;
    /// <summary>「沙盒地图」下拉框与它自己的 id 表（下标 ↔ `battle_scene` 表 id）</summary>
    private OptionButton _map_option;
    private readonly List<StringName> _map_scene_ids = new();

    public override void on_load()
    {
        _register_test_level();
        if (!SettingsPanel.Instance.register_page(PAGE_KEY, "调试", _build_page))
        {
            Log.Warn($"[{id}] 设置页「调试」注册失败");
        }
        // 页签内容只建一次，档换了（切用户）得自己把控件拉回新档的值
        UserManager.Instance.CurrentUserChanged += _on_current_user_changed;
        // 战斗打完 / 本模组按钮推进进度都会发这条，状态行跟着刷
        listen(CoreEvents.ADVENTURE_LEVEL_COMPLETED, _on_level_completed);
        // 卡槽判「冷却 / 阳光」不放行时问一句：创造模式里一律放行
        listen(CoreEvents.CARD_USE_CHECK, _on_card_use_check);
    }

    public override void on_unload()
    {
        UserManager.Instance.CurrentUserChanged -= _on_current_user_changed;
        SettingsPanel.Instance.unregister_page(PAGE_KEY);
    }

    /// <summary>面板调用它拼设置项（此时 `SettingsPanel` / `UserManager` 都已就绪）</summary>
    private void _build_page(SettingsPage page)
    {
        var map_row = page.add_row("沙盒地图");
        _map_option = UiStyle.make_option_button();
        _map_option.TooltipText = "调试：测试沙盒用哪张地图（battle_scene 表里已登记的全部场景，含模组登记的）";
        _fill_scene_options();
        _map_option.ItemSelected += _on_map_selected;
        map_row.add_control(_map_option);

        var test_row = page.add_row("测试沙盒");
        _test_button = UiStyle.make_button("进入");
        _test_button.TooltipText = "调试：按上面选的地图进沙盒、不出僵尸；选卡翻到第二页可以挑僵尸放到草坪上";
        _test_button.Pressed += _on_test_level_pressed;
        test_row.add_control(_test_button);
        _test_status = page.add_hint(
            "按上面选的地图进关 · 不出僵尸；选卡第 1 页植物、第 2 页僵尸，选中僵尸卡点草坪就放一只。");

        var row = page.add_row("创造模式");
        _creator_check = UiStyle.make_check_box("");
        _creator_check.ButtonPressed = _is_creator_mode();
        _creator_check.Toggled += _on_creator_mode_toggled;
        row.add_control(_creator_check);

        var shop_row = page.add_row("一键购买");
        _shop_button = UiStyle.make_button("全部商品");
        _shop_button.TooltipText = "调试：不扣金币，把商店里还能买的货一次全记进当前用户档（花园解锁后含花园两页）";
        _shop_button.Pressed += _on_buy_all_pressed;
        shop_row.add_control(_shop_button);
        _shop_status = page.add_hint("点一下把商店全部商品记为已购（不扣金币；花园两页要先解锁花园）。");

        var pass_row = page.add_row("直接过关");
        _pass_button = UiStyle.make_button("过关");
        _pass_button.TooltipText = "调试：把眼前这一关直接过掉";
        _pass_button.Pressed += _on_pass_pressed;
        pass_row.add_control(_pass_button);
        _pass_status = page.add_hint("");
        _refresh_pass_status();

        var kill_row = page.add_row("杀死僵尸");
        _kill_button = UiStyle.make_button("全部杀死");
        _kill_button.TooltipText = "调试：场上活着的僵尸一起走默认倒地流程（动画 / 掉钱照常）";
        _kill_button.Pressed += _on_kill_pressed;
        kill_row.add_control(_kill_button);
        _kill_status = page.add_hint("战斗中点击：场上僵尸全部走默认倒地流程（动画 / 掉钱照常）。");

        var jump_row = page.add_row("按名进关");
        _jump_edit = UiStyle.make_line_edit("", "pvz:adventure_01_01");
        _jump_edit.CustomMinimumSize = new Vector2(210.0f, 0.0f);
        _jump_edit.TextSubmitted += _on_jump_submitted;
        jump_row.add_control(_jump_edit);
        _jump_button = UiStyle.make_button("进入");
        _jump_button.TooltipText = "调试：按关卡注册名（level 表 id）直接进关";
        _jump_button.Pressed += _on_jump_pressed;
        jump_row.add_control(_jump_button);
        _jump_status = page.add_hint("");

        // 事件总线：排查「事件发了没人听 / 听了没发」；详细列表打到日志
        var bus_row = page.add_row("事件总线");
        var bus_button = UiStyle.make_button("打印统计");
        bus_button.TooltipText = "调试：把每事件的 emit 次数与监听数打到日志";
        bus_button.Pressed += _on_dump_event_stats;
        bus_row.add_control(bus_button);
        _event_status = page.add_hint("点按钮打印事件统计（emit 次数 / 监听数）。");
    }

    //region 创造模式

    /// <summary>当前档是否已开创造模式（没有用户档 = 没开）</summary>
    private static bool _is_creator_mode()
    {
        var profile = UserManager.Instance.get_current_profile();
        return profile != null && profile.creator_mode;
    }

    private void _on_creator_mode_toggled(bool pressed)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            Log.Warn($"[{id}] 当前没有用户档，创造模式无处保存");
            _sync_check();
            return;
        }
        profile.creator_mode = pressed;
        UserManager.Instance.save_users();
        // 通知界面按新档重刷（主菜单监听 `current_user_changed`）
        UserManager.Instance.notify_profile_changed();
        Log.Info($"[{id}] 创造模式 = {(pressed ? "开" : "关")}");
    }

    /// <summary>
    /// 卡槽判「冷却中 / 阳光不足」拦下来时问一句：创造模式里放行
    ///
    /// 放行的只是「拦」：`SeedBank.try_use()` 里阳光照扣（可能透支成负数）、冷却照走，
    /// 所以这不是「无冷却无消耗」—— 卡面不压暗只是不再拦人，账上的费与计时一分没少。
    /// </summary>
    private void _on_card_use_check(GodotDictionary payload)
    {
        if (_is_creator_mode())
        {
            CoreEvents.set_flag(payload, CoreEvents.KEY_IGNORED);
        }
    }

    /// <summary>打印事件总线统计：先按 emit 次数降序，最多列 15 条；状态行给总量</summary>
    private void _on_dump_event_stats()
    {
        var stats = CoreEvents.get_stats();
        var events = stats.ContainsKey("events") ? stats["events"].AsGodotDictionary() : new GodotDictionary();
        var keys = new List<Variant>();
        foreach (var key in events.Keys)
        {
            keys.Add(key);
        }
        keys.Sort((a, b) => events[b].AsGodotDictionary()["emits"].AsInt32()
            .CompareTo(events[a].AsGodotDictionary()["emits"].AsInt32()));
        var lines = new List<string>();
        var limit = Mathf.Min(keys.Count, 15);
        for (var i = 0; i < limit; i++)
        {
            var key = keys[i];
            var row = events[key].AsGodotDictionary();
            lines.Add($"{key}：emit {(row.ContainsKey("emits") ? row["emits"].AsInt32() : 0)}"
                + $" / 监听 {(row.ContainsKey("listeners") ? row["listeners"].AsInt32() : 0)}");
        }
        var event_count = stats.ContainsKey("event_count") ? stats["event_count"].AsInt32() : 0;
        var total_emits = stats.ContainsKey("total_emits") ? stats["total_emits"].AsInt32() : 0;
        var deferred = stats.ContainsKey("deferred") ? stats["deferred"].AsInt32() : 0;
        Log.Info($"[{id}] 事件总线统计：{event_count} 个事件 / 共 {total_emits} 次 emit / 待发 {deferred}\n"
            + string.Join("\n", lines));
        if (_event_status != null && GodotObject.IsInstanceValid(_event_status))
        {
            _event_status.Text = $"事件 {event_count} 个 / emit {total_emits} 次（明细见日志）";
        }
    }

    //endregion

    //region 一键购买

    /// <summary>
    /// 点「全部商品」：不扣金币，把商店里还能买的货一次全记进当前用户档
    ///
    /// 判定与写入都在 `StoreScreen.buy_all_for_debug()` 里（和货架同一份口径：售罄的不买、
    /// 花园未解锁不买、盆栽要阳光房有空位）；这里只管三件事：落盘、通知界面重刷、
    /// 商店正好开着时把它的货架也刷一遍 —— 否则关掉调试页会看到旧价签 / 旧「售罄」。
    /// 没有用户档就没有地方写，只改状态行。
    /// </summary>
    private void _on_buy_all_pressed()
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            _set_shop_status("没有当前用户：先在主菜单选 / 新建一个用户。");
            return;
        }
        var result = StoreScreen.buy_all_for_debug(profile);
        if (result.bought > 0)
        {
            UserManager.Instance.save_users();
            // 主菜单木牌 / 花园入口按新档重刷（和创造模式开关同一条通知）
            UserManager.Instance.notify_profile_changed();
        }
        _refresh_store_if_open();
        if (result.bought <= 0)
        {
            _set_shop_status("商店里没有可买的货了（已经全买过）。");
            Log.Info($"[{id}] 调试：一键购物 —— 没有可买的商品");
            return;
        }
        var money = BattleHud.format_money(result.nominal_cost);
        var garden = profile.is_garden_unlocked()
            ? "，花园两页一起买"
            : "；花园未解锁，花园两页没买";
        _set_shop_status($"买下 {result.bought} 件（标价合计 {money}，调试不扣金币）{garden}。");
        Log.Info($"[{id}] 调试：一键购物 —— 买下 {result.bought} 件（标价合计 {money}，未扣金币）"
            + $"{(result.garden_included ? "，含花园两页" : "")}，余额 {BattleHud.format_money(profile.coins)}");
    }

    /// <summary>商店就是当前场景时让它按新档重刷货架（重分页 + 重摆商品格）</summary>
    private static void _refresh_store_if_open()
    {
        if (Engine.GetMainLoop() is not SceneTree loop)
        {
            return;
        }
        if (loop.CurrentScene is StoreScreen store)
        {
            store.refresh_after_profile_change();
        }
    }

    private void _set_shop_status(string text)
    {
        if (_shop_status != null && GodotObject.IsInstanceValid(_shop_status))
        {
            _shop_status.Text = text;
        }
    }

    //endregion

    //region 直接过关

    /// <summary>
    /// 点按钮：战斗里就把本关判胜，否则直接推进存档进度
    ///
    /// 两条路都按「真的通关」写档：战斗里走 `gain → finish_level()`，
    /// 不在战斗里走 `AdventureProgress.complete_level()`，不走第二条结算。
    /// </summary>
    private void _on_pass_pressed()
    {
        var host = _find_battle_host();
        if (host != null)
        {
            _pass_battle(host);
            return;
        }
        _pass_profile_level();
        _refresh_pass_status();
    }

    /// <summary>
    /// 战斗里：补「最后一波已发完」再走正常清场判胜（掉战利品 → 淡出 → 颁奖 → 写进度）
    ///
    /// 只在战斗段（`BATTLE`）可用：过场 / 选卡期间流程协程正卡在 `show_zombie()` /
    /// `choose_card()` 上，光改阶段也跳不过那几步，这时的点击直接提示等开打。
    /// </summary>
    private void _pass_battle(Node host)
    {
        var flow = host.Call("get_battle_flow").AsGodotObject() as BattleFlow;
        if (flow == null)
        {
            Log.Warn($"[{id}] 直接过关：战斗段取不到");
            return;
        }
        if (flow.phase != BattleFlow.Phase.BATTLE)
        {
            Log.Warn($"[{id}] 直接过关：战斗还没开打（phase={(int)flow.phase}），忽略");
            _set_pass_status("战斗还没开打（过场 / 选卡中）：等「准备…安放…植物」之后再点。");
            return;
        }
        flow.all_waves_are_spawned = true;
        flow.notify_battle_cleared();
        _set_pass_status("已把本关判胜：战利品 / 淡出 / 颁奖照常走，结束时会写回存档。");
        Log.Info($"[{id}] 调试：本关直接判胜（第 {flow.level} 关 / 第 {flow.wave} 波 / 共 {flow.wave_count} 波）");
    }

    /// <summary>不在战斗里：把当前该打的那关记成通关（0 金币），进度推到下一关</summary>
    private void _pass_profile_level()
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            Log.Warn($"[{id}] 直接过关：当前没有用户档，进度无处写");
            _set_pass_status("没有当前用户：先在主菜单选 / 新建一个用户。");
            return;
        }
        var level = profile.level;
        var result = AdventureProgress.complete_level(level, 0);
        if (!(result.ContainsKey("ok") && result["ok"].AsBool()))
        {
            _set_pass_status($"第 {level} 关的结算被拒（详见日志）。");
            return;
        }
        // 主菜单 / 木牌按新档重刷（和创造模式开关同一条通知）
        UserManager.Instance.notify_profile_changed();
        Log.Info($"[{id}] 调试：第 {level} 关直接记为通关"
            + $"（下一关 {(result.ContainsKey("next_level") ? result["next_level"].AsInt32() : 0)}）");
    }

    /// <summary>状态行：当前该打的关 → 点一次之后到哪（没有用户就说清楚）</summary>
    private void _refresh_pass_status()
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            _set_pass_status("当前进度：没有用户档（先在主菜单选 / 新建一个用户）。");
            return;
        }
        var next = profile.level + 1;
        var note = "";
        if (next > PlayerProfile.MAX_LEVEL)
        {
            next = 1;
            note = "（下一周目）";
        }
        _set_pass_status($"当前进度：{_level_text(profile.level)}（第 {profile.level} 关）"
            + $"→ 过关后 {_level_text(next)}{note}");
    }

    private void _set_pass_status(string text)
    {
        if (_pass_status != null && GodotObject.IsInstanceValid(_pass_status))
        {
            _pass_status.Text = text;
        }
    }

    /// <summary>关卡序号 →「大关-小关」文案（1 → 1-1，50 → 5-10）</summary>
    private static string _level_text(int level)
    {
        var clamped = Mathf.Clamp(level, 1, PlayerProfile.MAX_LEVEL);
        var stage = (clamped - 1) / PlayerProfile.LEVELS_PER_AREA + 1;
        var sub = (clamped - 1) % PlayerProfile.LEVELS_PER_AREA + 1;
        return $"{stage}-{sub}";
    }

    /// <summary>
    /// 当前场景是不是战斗场景（模组是 `RefCounted`，没有 `GetTree()`，走主循环取）
    ///
    /// 用方法探测而不是类名：模组不绑具体脚本，战斗场景换实现也还能用。
    /// </summary>
    private static Node _find_battle_host()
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
        if (!scene.HasMethod("get_battle_flow") || !scene.HasMethod("finish_level"))
        {
            return null;
        }
        return scene;
    }

    //endregion

    //region 杀死僵尸

    /// <summary>
    /// 点「全部杀死」：场上活着的僵尸逐只走 `die(DeathMethods.DEFAULT)`
    ///
    /// 走默认死亡方法是这条按钮的全部意义：`Entity.die()` 只挑死亡方法，收场仍是
    /// `Zombie._play_default_death()`（倒地 → 停尸 → 淡出 → `queue_free`），
    /// 顺带照常发 `zombie_died`（掉落 / 掉钱 / 本波血量统计）与清场判定；
    /// 直接 `queue_free()` 会把动画、掉钱、波次血量全跳过。
    ///
    /// 已经死过（倒地 / 被吞 / 烧死中）的不重复 `die()`：`is_alive()` 已经把这些挡掉。
    /// 不在战斗里点只改状态行，什么都不做。
    /// </summary>
    private void _on_kill_pressed()
    {
        var host = _find_battle_host();
        if (host == null || !host.HasMethod("get_battle_manager"))
        {
            _set_kill_status("不在战斗里：没有僵尸可杀。");
            return;
        }
        var manager = host.Call("get_battle_manager").AsGodotObject() as BattleManager;
        if (manager == null)
        {
            _set_kill_status("战斗管理器还没建好，进关后再点。");
            Log.Warn($"[{id}] 杀死僵尸：战斗管理器取不到");
            return;
        }
        var killed = 0;
        foreach (var zombie in manager.get_zombies())
        {
            if (zombie == null || !GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
            {
                continue;
            }
            // 被推车碾的已经在演自己的收场（翻滚完自己 `die(CRUSH)`），别再插一脚
            if (zombie.is_mowed())
            {
                continue;
            }
            zombie.die(DeathMethods.DEFAULT);
            killed += 1;
        }
        if (killed <= 0)
        {
            _set_kill_status("场上没有存活的僵尸。");
            Log.Info($"[{id}] 调试：杀死僵尸 —— 场上没有存活的僵尸");
            return;
        }
        _set_kill_status($"已让 {killed} 只僵尸走默认倒地流程（动画 / 掉钱 / 清场照常）。");
        Log.Info($"[{id}] 调试：杀死场上所有僵尸（{killed} 只，死亡方法 = {DeathMethods.DEFAULT}）");
    }

    private void _set_kill_status(string text)
    {
        if (_kill_status != null && GodotObject.IsInstanceValid(_kill_status))
        {
            _kill_status.Text = text;
        }
    }

    //endregion

    //region 测试沙盒

    /// <summary>
    /// 把 `battle_scene` 表里已登记的场景填进「沙盒地图」下拉框（登记顺序：本体六张在前、模组场景在后）
    ///
    /// 上次选的 id 已经不在表里（模组场景跟着模组卸载了）就退回白天前院，
    /// 别把一条失效的选择带进关卡 —— `BattleLevels.create()` 会因 `scene_id` 非法直接建不出来。
    /// </summary>
    private void _fill_scene_options()
    {
        var registries = ModLoader.Instance.registries;
        var selected = -1;
        foreach (var scene_id in BattleScenes.get_registered_ids(registries))
        {
            var scene = BattleScenes.find(registries, scene_id);
            if (scene == null)
            {
                continue;
            }
            if (scene_id == TestSandbox.selected_scene_id)
            {
                selected = _map_option.ItemCount;
            }
            _map_option.AddItem(scene.display_name);
            _map_scene_ids.Add(scene_id);
        }
        if (_map_option.ItemCount == 0)
        {
            // 注册表空着（理论上不会）也得能点：直接把白天前院塞进去
            _map_option.AddItem("前院·白天");
            _map_scene_ids.Add(BattleScenes.FRONT_DAY);
            selected = 0;
        }
        if (selected < 0)
        {
            selected = 0;
            for (var i = 0; i < _map_scene_ids.Count; i++)
            {
                if (_map_scene_ids[i] == BattleScenes.FRONT_DAY)
                {
                    selected = i;
                    break;
                }
            }
            TestSandbox.selected_scene_id = _map_scene_ids[selected];
        }
        _map_option.Select(selected);
    }

    /// <summary>换地图：只改静态选择（关卡下次建实例时生效），状态行提示要点「进入」</summary>
    private void _on_map_selected(long index)
    {
        if (index < 0 || index >= _map_scene_ids.Count)
        {
            return;
        }
        TestSandbox.selected_scene_id = _map_scene_ids[(int)index];
        var scene = BattleScenes.find(ModLoader.Instance.registries, TestSandbox.selected_scene_id);
        var scene_name = scene != null ? scene.display_name : TestSandbox.selected_scene_id.ToString();
        _set_test_status($"沙盒地图：{scene_name}（点「进入」生效）");
        Log.Info($"[{id}] 调试：测试沙盒地图 = {scene_name}（{TestSandbox.selected_scene_id}）");
    }

    /// <summary>
    /// 把沙盒关卡登记进 `level` 表：`on_load()` 里做（全部模组装完就冻结，这里是最后的窗口）
    ///
    /// 只登记不建关卡：每次点按钮现造一份，重复进关不会共用同一份状态。
    /// </summary>
    private void _register_test_level()
    {
        var definition = new GodotDictionary
        {
            { "script", TEST_LEVEL_SCRIPT },
            { "adventure_level", 0 },
            { "display_name", "测试沙盒" },
        };
        if (!register(BattleLevels.TABLE, "test_sandbox", definition))
        {
            Log.Warn($"[{id}] 测试沙盒关卡登记失败（{TEST_LEVEL_SCRIPT}）");
            return;
        }
        Log.Info($"[{id}] 测试沙盒已登记：{TEST_LEVEL_ID}");
    }

    /// <summary>
    /// 点「进入」：现造关卡 → 拼进关参数 → 校验 → 停旧战斗 → 关面板 → 切场景
    ///
    /// 进关参数与自制关卡同形（`custom_level = true`）：不写冒险 / 挑战进度、不掉战利品，
    /// 退出走暂停菜单回主菜单。没有用户档也能进（卡槽格数在关卡里写死 10）。
    /// </summary>
    private void _on_test_level_pressed()
    {
        var entry = _build_test_entry();
        if (entry.Count == 0)
        {
            _set_test_status("测试沙盒建不起来：关卡脚本没登记或数据不完整，详见日志。");
            return;
        }
        if (!BattleLauncher.prepare(entry))
        {
            _set_test_status("测试沙盒的进关参数校验没过，详见日志。");
            return;
        }
        _stop_battle_if_any();
        // 面板是常驻层，不关就会盖在新进的战斗上
        SettingsPanel.Instance.close();
        _set_test_status("正在进入测试沙盒…");
        if (!BattleLauncher.enter(entry))
        {
            _set_test_status("测试沙盒进关失败，详见日志。");
        }
    }

    /// <summary>现造一次关卡，按它的字段拼进关参数（空 = 关卡建不起来）</summary>
    private static GodotDictionary _build_test_entry()
    {
        var level = BattleLevels.create(ModLoader.Instance.registries, TEST_LEVEL_ID);
        if (level == null)
        {
            return new GodotDictionary();
        }
        return new GodotDictionary
        {
            // 不占冒险序号：`level = 0` + `custom_level` 才是合法的自制关卡形状
            { "level", 0 },
            { "level_id", level.level_id },
            { "display_name", level.display_name },
            { "custom_level", true },
            { "round", 1 },
            { "scene_id", level.scene_id },
            { "flow_id", level.flow_id },
            { "wave_count", level.get_wave_count(1) },
            { "first_wave_delay", level.get_first_wave_delay(1) },
            { "is_replay", false },
        };
    }

    private void _set_test_status(string text)
    {
        if (_test_status != null && GodotObject.IsInstanceValid(_test_status))
        {
            _test_status.Text = text;
        }
    }

    //endregion

    //region 按名进关

    /// <summary>
    /// 点「进入」/ 在输入框里回车：注册名 → 进关参数 → `BattleLauncher`
    ///
    /// 只认 `level` 表里登记过的名字（`BattleLevels.find_definition`）：
    ///   · 冒险关（`adventure_level &gt; 0`）走 `AdventureProgress.build_entry()`，
    ///     周目 / 重玩 / 波数 / 首波与主菜单进关完全同一份口径；
    ///   · 迷你游戏必须已经在挑战表里挂了号（`ChallengeProgress.IMPLEMENTED_LEVELS`）——
    ///     没挂号的关打赢了也无处写记录，这里直接拒掉，别让它进到一半结算不了。
    /// 名字对不上 / 缺用户只改状态行，不切场景。
    /// </summary>
    private void _on_jump_pressed()
    {
        if (_jump_edit == null || !GodotObject.IsInstanceValid(_jump_edit))
        {
            return;
        }
        var text = _jump_edit.Text.StripEdges();
        if (text.Length == 0)
        {
            _set_jump_status("先填一个关卡注册名，如 pvz:adventure_01_01。");
            return;
        }
        var level_id = _normalize_level_id(text);
        if (UserManager.Instance.get_current_profile() == null)
        {
            _set_jump_status("没有当前用户：先在主菜单选 / 新建一个用户。");
            return;
        }
        var entry = _build_jump_entry(level_id);
        if (entry.Count == 0)
        {
            return;
        }
        // 先过一遍参数校验：战斗里跳关要先拆掉旧战斗，参数不对就别拆
        if (!BattleLauncher.prepare(entry))
        {
            _set_jump_status($"「{level_id}」的进关参数校验没过，详见日志。");
            return;
        }
        _stop_battle_if_any();
        // 面板是常驻层，不关就会盖在新进的那一关上
        SettingsPanel.Instance.close();
        _set_jump_status($"正在进入「{(entry.ContainsKey("display_name") ? entry["display_name"].AsString() : "")}」"
            + $"（{level_id}）…");
        if (!BattleLauncher.enter(entry))
        {
            _set_jump_status($"「{level_id}」进关失败，详见日志。");
        }
    }

    private void _on_jump_submitted(string _text)
    {
        _on_jump_pressed();
    }

    /// <summary>
    /// 输入 → `level` 表 key：去空白，缺命名空间的补 `pvz:`
    /// （`adventure_01_01` → `pvz:adventure_01_01`；带冒号的原样用，模组命名空间也照此写）
    /// </summary>
    private static StringName _normalize_level_id(string text)
    {
        var key = text.StripEdges();
        if (key.Length == 0 || key.Contains(':'))
        {
            return new StringName(key);
        }
        return new StringName($"{BattleLevels.ID_NAMESPACE}:{key}");
    }

    /// <summary>注册名 → 进关参数；没登记 / 没接挑战表都返回空（状态行已写原因）</summary>
    private GodotDictionary _build_jump_entry(StringName level_id)
    {
        var definition = BattleLevels.find_definition(ModLoader.Instance.registries, level_id);
        if (definition.Count == 0)
        {
            _set_jump_status($"「{level_id}」不在 level 表里"
                + $"（已登记 {BattleLevels.get_registered_ids(ModLoader.Instance.registries).Count} 个，完整名单见日志）。");
            _log_registered_levels();
            return new GodotDictionary();
        }
        var adventure_level = definition.ContainsKey("adventure_level") ? definition["adventure_level"].AsInt32() : 0;
        if (adventure_level > 0)
        {
            var adventure_entry = AdventureProgress.build_entry(adventure_level);
            if (adventure_entry.Count == 0)
            {
                _set_jump_status($"「{level_id}」的冒险进关参数拼不出来，详见日志。");
            }
            return adventure_entry;
        }
        var challenge_index = _find_challenge_index(level_id);
        if (challenge_index < 0)
        {
            _set_jump_status($"「{level_id}」还没接挑战表（选关界面也进不去），调试不放行。");
            return new GodotDictionary();
        }
        var challenge_entry = ChallengeProgress.build_entry(challenge_index, level_id);
        if (challenge_entry.Count == 0)
        {
            _set_jump_status($"「{level_id}」的挑战进关参数拼不出来，详见日志。");
        }
        return challenge_entry;
    }

    /// <summary>关卡 id → 挑战表下标（没挂到 `ChallengeProgress.IMPLEMENTED_LEVELS` 的返回 -1）</summary>
    private static int _find_challenge_index(StringName level_id)
    {
        foreach (var index in ChallengeProgress.IMPLEMENTED_LEVELS.Keys)
        {
            if (new StringName(ChallengeProgress.IMPLEMENTED_LEVELS[index].AsString()) == level_id)
            {
                return index.AsInt32();
            }
        }
        return -1;
    }

    /// <summary>
    /// 在战斗里跳关：先走战斗自己的收尾（停流程 / 停管理器 / 解除暂停 / 发退出事件），
    /// 免得上一场的暂停状态和流程带进新关。场景切换本身仍由 `BattleLauncher` 发起。
    /// </summary>
    private void _stop_battle_if_any()
    {
        var host = _find_battle_host();
        if (host == null || !host.HasMethod("_stop_battle"))
        {
            return;
        }
        if (!host.Call("_stop_battle").AsBool())
        {
            Log.Warn($"[{id}] 按名进关：上一场战斗已在收尾，直接交给场景切换");
        }
    }

    /// <summary>名单只在名字对不上时打一次，方便照着抄一个能用的 id</summary>
    private void _log_registered_levels()
    {
        var names = new List<string>();
        foreach (var level_id in BattleLevels.get_registered_ids(ModLoader.Instance.registries))
        {
            names.Add(level_id.ToString());
        }
        Log.Info($"[{id}] 已登记关卡（{names.Count}）：{string.Join("、", names)}");
    }

    private void _set_jump_status(string text)
    {
        if (_jump_status != null && GodotObject.IsInstanceValid(_jump_status))
        {
            _jump_status.Text = text;
        }
    }

    //endregion

    private void _on_current_user_changed(string _user_name)
    {
        _sync_check();
        _refresh_pass_status();
    }

    /// <summary>战斗打完 / 按钮推进了进度：状态行按新档重刷</summary>
    private void _on_level_completed(GodotDictionary _payload)
    {
        _refresh_pass_status();
    }

    /// <summary>勾选框回到当前档的值（`SetPressedNoSignal`：不回写存档、不递归触发回调）</summary>
    private void _sync_check()
    {
        if (_creator_check == null || !GodotObject.IsInstanceValid(_creator_check))
        {
            return;
        }
        _creator_check.SetPressedNoSignal(_is_creator_mode());
    }
}
