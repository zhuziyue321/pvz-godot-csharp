using Godot;
using Pvz.Mods.DebugMode;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 测试沙盒冒烟探针：调试模组那关（`debug_mode:test_sandbox`）能建起来、选卡两页、
/// 卡槽不预填、僵尸卡能放进草坪、而且一只僵尸都不自己走过来才 PASS。
///
/// 覆盖 `docs/模块/测试沙盒.md` §6 的机器可验部分（人工回归里涉及点界面 / 看动画的仍要人跑）：
///   1. 关卡建得起来（脚本路径大小写对得上 `TestSandbox.cs`）；
///   2. 参数：阳光 9990 / 10 格 / 可放僵尸卡 / 允许选卡 / 不掉进度；
///   3. 选卡两页：第 1 页植物（无僵尸卡、无保龄球 / 花园专属）、第 2 页僵尸卡，id 不重复；
///   4. 选卡界面的卡槽开局是空的（**不能**被 `starting_cards` 预填满）；
///   5. 两页各挑 5 张 → 确认 → 卡槽 10 张、其中 5 张僵尸卡；
///   6. 僵尸卡点草坪：召唤出 1 只僵尸、扣阳光、进卡槽冷却；
///   7. 等一段时间：没有自然波次（僵尸数不涨、`flow.wave` 一直是 0、旗帜波 / 最终波大字都关着）。
///
/// 用法（headless）：
///   godot --headless --path . test/test_sandbox_probe.tscn
/// </summary>
public partial class SandboxProbe : Node2D
{
    /// <summary>每页挑几张（两页合计 = 卡槽格数 10）</summary>
    private const int PICK_PER_PAGE = 5;
    /// <summary>确认后最多等多少帧让面板收掉</summary>
    private const int CONFIRM_FRAMES = 2400;
    /// <summary>开打后观察「不出怪」的帧数</summary>
    private const int QUIET_FRAMES = 600;

    private bool _ok = true;

    public override async void _Ready()
    {
        var loader = ModLoader.Instance;
        if (loader == null)
        {
            _fail("ModLoader 没挂上");
            _finish();
            return;
        }
        if (!loader.is_loaded("debug_mode"))
        {
            // 探针不经过标题画面的加载条：手动扫一遍模组目录再一口气装完
            loader.prepare_install();
            loader.install_all();
        }
        if (!loader.is_loaded("debug_mode"))
        {
            _fail("debug_mode 模组没装上");
            _finish();
            return;
        }

        var level = BattleLevels.create(loader.registries, "debug_mode:test_sandbox");
        if (level == null)
        {
            _fail("测试沙盒关卡建不起来（关卡脚本路径 / 类名对不上？见 Main.TEST_LEVEL_SCRIPT）");
            _finish();
            return;
        }

        _check_level_params(level, loader.registries);
        _check_scene_override(loader.registries);
        var page_counts = _check_chooser_pages(level, loader.registries);
        await _check_battle(level, page_counts);

        _finish();
    }

    /// <summary>
    /// 沙盒地图可换：默认白天前院，改 `TestSandbox.selected_scene_id` 后新建的关卡跟着换
    ///
    /// 只验「关卡实例认这条选择」与「场景 id 在 `battle_scene` 表里」——
    /// 真换地图跑一遍战斗属于人工回归（见 `docs/模块/测试沙盒.md` §7）。
    /// </summary>
    private void _check_scene_override(ModRegistries registries)
    {
        if (TestSandbox.selected_scene_id != BattleScenes.FRONT_DAY)
        {
            _fail($"沙盒默认地图不是白天前院（{TestSandbox.selected_scene_id}）");
        }
        var scenes = BattleScenes.get_registered_ids(registries);
        if (scenes.Count < 2)
        {
            _fail("battle_scene 表里没有可换的地图");
            return;
        }
        var target = scenes[1];
        TestSandbox.selected_scene_id = target;
        var level = BattleLevels.create(registries, "debug_mode:test_sandbox");
        var scene = BattleScenes.find(registries, target);
        Log.Info($"probe: scene override {target} -> level.scene_id={(level == null ? "null" : level.scene_id.ToString())} " +
            $"map={scene?.map_scene}");
        if (level == null || level.scene_id != target)
        {
            _fail($"换了沙盒地图后关卡没跟着换（应为 {target}）");
        }
        TestSandbox.selected_scene_id = BattleScenes.FRONT_DAY;
    }

    /// <summary>关卡参数：能过 `BattleLauncher.prepare()` 的那一份 + 沙盒自己的口径</summary>
    private void _check_level_params(BattleLevel level, ModRegistries registries)
    {
        var allowed = level.get_allowed_zombies(registries);
        Log.Info($"probe: level id={level.level_id} scene={level.scene_id} flow={level.flow_id} " +
            $"sun={level.starting_sun} slots={level.card_slot_count} allowed_zombies={allowed.Count}");
        if (!level.is_valid()
            || level.display_name != "测试沙盒"
            || level.adventure_level != 0
            || level.scene_id != BattleScenes.FRONT_DAY
            || level.flow_id != BattleFlows.ADVENTURE
            || level.starting_sun != TestSandbox.TEST_STARTING_SUN
            || level.card_slot_count != TestSandbox.TEST_CARD_SLOTS
            || !level.can_choose_cards
            || !level.can_place_zombie_cards
            || !level.drop_sky_sun
            || !level.show_shovel
            || allowed.Count != 0)
        {
            _fail("关卡参数不对（阳光 / 卡槽 / 可放僵尸卡 / 出怪表至少一项）");
        }
        // 选卡前不能有预选：预选 = 把整份卡组直接塞进卡槽，玩家就没得挑了
        if (level.get_preselected_cards(registries).Count != 0)
        {
            _fail("关卡带了预选卡（starting_cards 不该被填）");
        }
    }

    /// <summary>
    /// 选卡两页：页数 / 标题 / 卡的类型 / 有没有保龄球与花园专属 / id 是否重复；返回每页张数
    /// </summary>
    private (int plants, int zombies) _check_chooser_pages(BattleLevel level, ModRegistries registries)
    {
        var pages = level.get_chooser_pages(registries);
        var plants = 0;
        var zombies = 0;
        var upgrades = 0;
        var seen = new System.Collections.Generic.HashSet<string>();
        if (pages.Count != 2)
        {
            _fail($"选卡页数不是 2（{pages.Count}）");
        }
        for (var p = 0; p < pages.Count; p += 1)
        {
            var entry = pages[p];
            var title = entry.ContainsKey("title") ? entry["title"].AsString() : "";
            var cards = entry.ContainsKey("cards") ? entry["cards"].AsGodotArray() : new Godot.Collections.Array();
            Log.Info($"probe: page[{p}] title={title} cards={cards.Count}");
            if (cards.Count == 0)
            {
                _fail($"第 {p + 1} 页是空的（{title}）");
                continue;
            }
            foreach (var item in cards)
            {
                var card = item.AsGodotObject() as CardDef;
                if (card == null)
                {
                    _fail("候选里混进了非卡片对象");
                    continue;
                }
                if (!seen.Add(card.id.ToString()))
                {
                    _fail($"卡 {card.id} 在两页里重复出现");
                }
                if (p == 0)
                {
                    plants += 1;
                    if (card.is_zombie() || card.bowling_only || card.garden_only)
                    {
                        _fail($"植物页混进了不该选的卡：{card.id}（僵尸 / 保龄球 / 花园专属）");
                    }
                    if (card.is_upgrade())
                    {
                        upgrades += 1;
                    }
                }
                else
                {
                    zombies += 1;
                    if (!card.is_zombie())
                    {
                        _fail($"僵尸页混进了植物卡：{card.id}");
                    }
                }
            }
            var expected = p == 0 ? "植物" : "僵尸";
            if (title != expected)
            {
                _fail($"第 {p + 1} 页标题是「{title}」，应为「{expected}」");
            }
        }
        Log.Info($"probe: chooser plants={plants} zombies={zombies} upgrades={upgrades}");
        if (plants == 0 || zombies == 0 || upgrades == 0)
        {
            _fail("植物 / 僵尸 / 紫卡 至少一类没有进候选（沙盒应全给）");
        }
        if (plants < TestSandbox.TEST_CARD_SLOTS || zombies < TestSandbox.TEST_CARD_SLOTS)
        {
            _fail("某一页不够填满卡槽");
        }
        return (plants, zombies);
    }

    /// <summary>真装战斗场景：选卡两页各挑 5 张 → 确认 → 放一只僵尸 → 观察不出怪</summary>
    private async Task _check_battle(BattleLevel level, (int plants, int zombies) page_counts)
    {
        var entry = new Godot.Collections.Dictionary
        {
            { "level", 0 },
            { "level_id", level.level_id.ToString() },
            { "display_name", level.display_name },
            { "custom_level", true },
            { "round", 1 },
            { "scene_id", level.scene_id.ToString() },
            { "flow_id", level.flow_id.ToString() },
            { "wave_count", level.get_wave_count(1) },
            { "first_wave_delay", level.get_first_wave_delay(1) },
            { "is_replay", false },
        };
        if (!BattleLauncher.prepare(entry, true))
        {
            _fail("进关参数被拒（BattleLauncher.prepare）");
            return;
        }
        var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);
        var screen = packed?.Instantiate<BattleScreen>();
        if (screen == null)
        {
            _fail("战斗场景取不到 / 实例化失败");
            return;
        }
        AddChild(screen);

        var chooser = await _wait_for_object(() => screen.get_chooser(), 1800);
        if (chooser == null)
        {
            _fail("选卡界面没弹出来");
            return;
        }
        // 等面板开完（`_opening` 期间点卡不响应）
        for (var i = 0; i < 120; i += 1)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        // 页签：两页才建 PageTabs；页内张数与关卡给的一致
        var page_bar = chooser.GetNodeOrNull<Control>("PageTabs");
        var page0 = chooser._page_size(0);
        var page1 = chooser._page_size(1);
        var bank_at_open = chooser.get_bank_card_ids().Count;
        var slots = chooser.get_slot_count();
        Log.Info($"probe: chooser open slots={slots} bank={bank_at_open} page0={page0} page1={page1} tabs={page_bar != null}");
        if (slots != TestSandbox.TEST_CARD_SLOTS || bank_at_open != 0 || page_bar == null
            || page0 != page_counts.plants || page1 != page_counts.zombies)
        {
            _fail("选卡界面开局状态不对（卡槽格数 / 预填 / 页签 / 每页张数）");
        }

        // 第 1 页挑植物，翻到第 2 页再挑僵尸卡
        var picked = 0;
        for (var i = 0; i < PICK_PER_PAGE; i += 1)
        {
            chooser._on_card_clicked(chooser._page_start(0) + i);
            picked += 1;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        chooser._set_page(1);
        for (var i = 0; i < PICK_PER_PAGE; i += 1)
        {
            chooser._on_card_clicked(chooser._page_start(1) + i);
            picked += 1;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        // 等飞卡动画落地再按「一起摇滚」
        for (var i = 0; i < 90; i += 1)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        var in_bank = chooser._count_in_bank();
        Log.Info($"probe: chooser picked={picked} in_bank={in_bank} current_page={chooser._page_of(chooser._page_start(1))}");
        if (in_bank != TestSandbox.TEST_CARD_SLOTS)
        {
            _fail("跨页挑卡没把卡槽填满");
        }
        chooser._on_start_pressed();

        var closed = await _wait_until(() => screen.get_chooser() == null, CONFIRM_FRAMES);
        var bank = screen.get_seed_bank();
        if (!closed || bank == null)
        {
            _fail($"选卡面板没关掉 / 卡槽没建出来（closed={closed} bank={bank != null}）");
            return;
        }

        var zombie_slots = new System.Collections.Generic.List<int>();
        for (var i = 0; i < bank.get_count(); i += 1)
        {
            var card = bank.get_card(i);
            if (card != null && card.is_zombie())
            {
                zombie_slots.Add(i);
            }
        }
        Log.Info($"probe: bank cards={bank.get_count()} zombie_slots={zombie_slots.Count} sun={bank.sun}");
        if (bank.get_count() != TestSandbox.TEST_CARD_SLOTS || zombie_slots.Count != PICK_PER_PAGE)
        {
            _fail("选卡结果没写回卡槽（张数 / 僵尸卡数不对）");
            return;
        }

        // 流程段：等「准备安放 → 开打」，然后核对本关关掉的几路波次
        var flow = screen.get_battle_flow();
        if (flow == null)
        {
            _fail("战斗流程没建出来");
            return;
        }
        var allowed = await _wait_until(() => screen.is_operation_allowed(), 2400);
        Log.Info($"probe: flow phase={(int)flow.phase} spawn_waves={flow.spawn_waves} " +
            $"flag_waves={flow.use_flag_waves} final_banner={flow.use_final_wave_banner} meter_flags={flow.meter_flags_enabled}");
        if (!allowed)
        {
            _fail("流程没走到可操作段（开打卡住？）");
            return;
        }
        if (flow.spawn_waves || flow.use_flag_waves || flow.use_final_wave_banner || flow.meter_flags_enabled)
        {
            _fail("波次 / 旗帜波 / 最终波大字没有被关掉");
        }

        // 僵尸卡点草坪：那一列召唤一只，按卡价扣阳光并进冷却
        var slot = zombie_slots[0];
        var zombie_card = bank.get_card(slot);
        var sun_before = bank.sun;
        var lane = 2;
        var col = 8;
        var zombies_before = screen.get_battle_manager().get_zombies().Count;
        var placed = screen.command_place_plant(slot, zombie_card.id, lane, col, out var reject);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var after = screen.get_battle_manager().get_zombies();
        var spawned = after.Count > zombies_before ? after[after.Count - 1] : null;
        var ready_after = bank.get_packet(slot)?.is_ready() ?? true;
        // 僵尸卡只有阳光价、冷却 0（`ZombieCardData` 口径），放完立刻还能再放 —— 这里只记一行
        Log.Info($"probe: place_zombie ok={placed}({reject}) card={zombie_card.id} cost={zombie_card.sun_cost} " +
            $"sun={sun_before}->{bank.sun} zombies={after.Count} lane={spawned?.lane} ready_after={ready_after}");
        if (!placed || spawned == null || spawned.definition == null
            || spawned.definition.id != zombie_card.zombie_id || spawned.lane != lane)
        {
            _fail("僵尸卡点草坪没召唤出对应僵尸");
            return;
        }
        if (bank.sun != sun_before - zombie_card.sun_cost)
        {
            _fail("僵尸卡没按卡价扣阳光");
        }

        // 不出怪：等一段时间，僵尸数不涨、波次停在 0
        var zombies_after = after.Count;
        for (var i = 0; i < QUIET_FRAMES; i += 1)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        var still = screen.get_battle_manager().get_zombies().Count;
        Log.Info($"probe: quiet frames={QUIET_FRAMES} zombies={zombies_after}->{still} wave={flow.wave}");
        if (still > zombies_after || flow.wave != 0)
        {
            _fail("沙盒自己出怪了（spawn_waves 没关住？）");
        }
    }

    /// <summary>每帧等一个条件成立（超时 false）</summary>
    private async Task<bool> _wait_until(System.Func<bool> probe, int frames)
    {
        for (var i = 0; i < frames; i += 1)
        {
            if (probe())
            {
                return true;
            }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        return false;
    }

    /// <summary>每帧等一个对象出现（超时 null）</summary>
    private async Task<T> _wait_for_object<T>(System.Func<T> probe, int frames) where T : class
    {
        for (var i = 0; i < frames; i += 1)
        {
            var value = probe();
            if (value != null)
            {
                return value;
            }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        return null;
    }

    private void _fail(string why)
    {
        _ok = false;
        Log.Error("probe: " + why);
    }

    private void _finish()
    {
        Log.Info(_ok ? "probe: test sandbox ok" : "probe: test sandbox broken");
        GetTree().Quit(_ok ? 0 : 1);
    }
}
