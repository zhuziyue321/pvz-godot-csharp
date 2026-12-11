using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Threading.Tasks;

namespace Pvz.Mods.DebugMode;

/// <summary>
/// 调试模组的**测试沙盒**关卡：地图由调试页下拉框选（默认白天前院）、一只僵尸也不自动出、
/// 选卡里能挑植物与僵尸
///
/// 移植自 `../pvz-dream-refactor/mods/debug_mode/test_sandbox.gd`（源：`../Dream/mods_builtin/debug_mode`）。
/// 与正常关卡的差别：
///   0. 地图可选：`selected_scene_id` 换 `battle_scene` 表里的任意场景（前院昼夜 / 泳池 / 浓雾 /
///      屋顶 / 月夜 / 僵王 / 水族馆），调试页下拉框改它；
///   1. 不出怪：`configure_flow()` 把波次整段关掉（`spawn_waves = false`），
///      草坪上一只僵尸都不会自己走过来 —— 想测什么植物就慢慢种；
///   2. 选卡给全：`get_chooser_pages()` 拆成两页（第 1 页全部植物、第 2 页全部僵尸卡），
///      不看解锁进度 / 商店买没买（分页机制见 `模块/选卡界面.md` §4.1）；
///   3. 僵尸卡能直接放到草坪：选中僵尸卡点格子 = 在那一列召唤一只
///      （`can_place_zombie_cards`，落点口径与我是僵尸同一条 `-30px`，见
///      `battle_screen._place_zombie_card()`）—— 僵尸照常走 / 咬植物，不挂脑子。
///
/// 不算进度：进关参数带 `custom_level = true`（见 `Main.cs`），
/// 不写冒险 / 挑战存档、赢了不掉战利品；退出用暂停菜单回主菜单。
///
/// 注册：本文件不放在 `levels/` 下（那是 `custom_level` 模组的扫描目录），
/// 由 `Main.cs` 在 `on_load()` 里登记成 `debug_mode:test_sandbox`
/// （登记用的是**本文件的真实路径大小写**，见 `Main.TEST_LEVEL_SCRIPT`）。
///
/// 关联：Main.cs ｜ `docs/模块/测试沙盒.md`
/// </summary>
public partial class TestSandbox : BattleLevel
{
    /// <summary>开局阳光：测试不想被费用卡住（原版阳光上限 9990）</summary>
    public const int TEST_STARTING_SUN = 9990;
    /// <summary>卡槽格数：植物与僵尸混选，直接给到上限 10</summary>
    public const int TEST_CARD_SLOTS = 10;

    /// <summary>
    /// 本关用哪张地图（`battle_scene` 表 id），默认白天前院；调试页的「沙盒地图」下拉框改它
    ///
    /// 用静态字段是为了让**两份关卡实例看上同一个选择**：调试页拼进关参数时建一份
    /// （`Main._build_test_entry()`），`BattleScreen._setup_level()` 又按脚本路径建一份。
    /// 只改进关参数里的 `scene_id` 会出现「地图换了、规则还是前院白天」的错位 ——
    /// 规则（泳池 / 屋顶 / 夜晚）读的是关卡实例自己的 `scene_id`，见 `BattleLevel._can_dave_pick()`。
    /// 控制台 / 探针也可以直接改它。
    /// </summary>
    public static StringName selected_scene_id = BattleScenes.FRONT_DAY;

    public TestSandbox()
    {
        adventure_level = 0;
        display_name = "测试沙盒";
        // 空串当没选（静态字段被别处清掉时）退回白天前院，别让 is_valid() 挂掉
        scene_id = selected_scene_id != "" ? selected_scene_id : BattleScenes.FRONT_DAY;
        flow_id = BattleFlows.ADVENTURE;
        // 波数只为了过 `BattleLauncher.prepare()` 的校验：流程不发波，这个数不会真的出怪
        wave_count = 1;
        starting_sun = TEST_STARTING_SUN;
        card_slot_count = TEST_CARD_SLOTS;
        can_choose_cards = true;
        can_place_zombie_cards = true;
        drop_sky_sun = true;
        show_shovel = true;
    }

    /// <summary>
    /// 流程：选卡 → 小推车入场 → 「准备…安放…植物」→ 开打（之后一直停在战斗段）
    ///
    /// **不要填 `starting_cards`**：它一非空就有两个副作用 ——
    /// `get_preselected_cards()` 会把整份卡组直接塞进卡槽（10 格一次填满、玩家没得挑），
    /// `get_chooser_cards()` 又会把僵尸卡并进「植物」那一页。候选只由 `get_chooser_pages()` 给。
    ///
    /// 没有 `preview_zombie()`（本关没有出怪表可展示）；`gain()` 会一直等胜利，
    /// 沙盒里本来就没有胜负，玩家从暂停菜单退出。
    /// </summary>
    public override async Task run_flow(Node host)
    {
        bind_host(host);
        await choose_card();
        await init_lawn_mover();
        await ready_set_plant();
        await start_battle();
        await gain();
    }

    /// <summary>本关不出僵尸：把波次 / 旗帜波 / 最后一波大字一起关掉（罐子关 / 我是僵尸同一条口子）</summary>
    public override void configure_flow(BattleFlow flow, BattleSceneSetting scene, int round_index = 1,
        int base_wave_override = -1)
    {
        base.configure_flow(flow, scene, round_index, base_wave_override);
        if (flow == null)
        {
            return;
        }
        flow.spawn_waves = false;
        flow.use_flag_waves = false;
        flow.use_final_wave_banner = false;
        flow.meter_flags_enabled = false;
    }

    /// <summary>
    /// 本关没有常规出怪：直接给空表
    ///
    /// 不能靠「空表 = 让基类兜底」——基类会把空表当成「按关卡号解锁」，反而出一堆普僵
    /// （见 `BattleLevel.get_allowed_zombies()`）；这里覆盖掉，一只也不发。
    /// </summary>
    public override Godot.Collections.Array<StringName> get_allowed_zombies(ModRegistries registries)
    {
        return new Godot.Collections.Array<StringName>();
    }

    /// <summary>
    /// 选卡候选分两页：第 1 页全部植物、第 2 页全部僵尸卡
    ///
    /// 页的结构与界面侧的翻页口径见 `模块/选卡界面.md` §4.1；空页由界面自己跳过。
    /// 两页共用一条**全局候选下标**，翻页不动已选进卡槽的卡。
    /// </summary>
    public override Godot.Collections.Array<GodotDictionary> get_chooser_pages(ModRegistries registries)
    {
        var pages = new Godot.Collections.Array<GodotDictionary>();
        var plants = _collect_plants(registries);
        if (plants.Count > 0)
        {
            pages.Add(new GodotDictionary { { "title", "植物" }, { "cards", plants } });
        }
        var zombies = _collect_zombies(registries);
        if (zombies.Count > 0)
        {
            pages.Add(new GodotDictionary { { "title", "僵尸" }, { "cards", zombies } });
        }
        return pages;
    }

    /// <summary>
    /// 全部植物卡：按 `card` 表登记顺序（= 植物表顺序 = 原版选卡列表顺序），含没买的紫卡 / 模仿者
    ///
    /// 与 `CardRegistry.get_available()` 同口径跳过保龄球专用卡与花园幼苗 ——
    /// 前者只走传送带、后者只在禅境花园，放进草坪关卡的选卡池里也种不下去。
    /// </summary>
    private static Godot.Collections.Array<CardDef> _collect_plants(ModRegistries registries)
    {
        var cards = new Godot.Collections.Array<CardDef>();
        foreach (var card_id in CardRegistry.get_ids(registries))
        {
            var card = CardRegistry.find(registries, card_id);
            if (card == null || card.is_zombie() || card.bowling_only || card.garden_only)
            {
                continue;
            }
            cards.Add(card);
        }
        return cards;
    }

    /// <summary>
    /// 全部僵尸卡：按 `ZombieCardData.CARDS` 的登记顺序（价格 / 卡面同源，改手感去改那张表）
    ///
    /// 这里不过「解锁」那道闸 —— 僵尸卡是这一关的「放怪工具」，全给才好试。
    /// </summary>
    private static Godot.Collections.Array<CardDef> _collect_zombies(ModRegistries registries)
    {
        var cards = new Godot.Collections.Array<CardDef>();
        foreach (var zombie_id in ZombieCardData.CARDS.Keys)
        {
            var card = CardRegistry.find(registries, new StringName(zombie_id.AsString()));
            if (card != null && card.is_zombie())
            {
                cards.Add(card);
            }
        }
        return cards;
    }
}
