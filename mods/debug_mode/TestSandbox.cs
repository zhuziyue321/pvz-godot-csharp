using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Threading.Tasks;

namespace Pvz.Mods.DebugMode;

/// <summary>
/// 调试模组的**测试沙盒**关卡：白天前院、一只僵尸也不自动出、选卡里能挑植物与僵尸
///
/// 移植自 `../pvz-dream-refactor/mods/debug_mode/test_sandbox.gd`（源：`../Dream/mods_builtin/debug_mode`）。
/// 与正常关卡的差别：
///   1. 不出怪：`configure_flow()` 把波次整段关掉（`spawn_waves = false`），
///      草坪上一只僵尸都不会自己走过来 —— 想测什么植物就慢慢种；
///   2. 选卡给全：`on_load` 前把 `starting_cards` 填成「全部植物（含没买的紫卡）+ 全部僵尸卡」，
///      `get_chooser_cards()` 走 `starting_cards` 分支，于是不受解锁进度限制一次看全；
///   3. 僵尸卡能直接放到草坪：选中僵尸卡点格子 = 在那一列召唤一只
///      （`can_place_zombie_cards`，落点口径与我是僵尸同一条 `-30px`，见
///      `battle_screen._place_zombie_card()`）—— 僵尸照常走 / 咬植物，不挂脑子。
///
/// ★ 与源版的一处差异（等框架开一个口子，见文末 CONTRACT）：源版是**两页**（第 1 页植物、第 2 页僵尸），
///   靠重写 `get_chooser_pages()`；本仓库这个方法**不是 virtual**，模组盖不掉，
///   于是改走现成的 `starting_cards` 口子：一页里先植物后僵尸，能力都在，只是没分页。
///   等 `get_chooser_pages()` 变成 virtual，把 `_collect_all_card_ids()` 拆成两页即可（代码见文末）。
///
/// 不算进度：进关参数带 `custom_level = true`（见 `Main.cs`），
/// 不写冒险 / 挑战存档、赢了不掉战利品；退出用暂停菜单回主菜单。
///
/// 注册：本文件不放在 `levels/` 下（那是 `custom_level` 模组的扫描目录），
/// 由 `Main.cs` 在 `on_load()` 里登记成 `debug_mode:test_sandbox`。
///
/// 关联：Main.cs ｜ `docs/模块/测试沙盒.md`
/// </summary>
public partial class TestSandbox : BattleLevel
{
    /// <summary>开局阳光：测试不想被费用卡住（原版阳光上限 9990）</summary>
    public const int TEST_STARTING_SUN = 9990;
    /// <summary>卡槽格数：植物与僵尸混选，直接给到上限 10</summary>
    public const int TEST_CARD_SLOTS = 10;

    public TestSandbox()
    {
        adventure_level = 0;
        display_name = "测试沙盒";
        scene_id = BattleScenes.FRONT_DAY;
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
    /// 流程：填卡组 → 选卡 → 小推车入场 → 「准备…安放…植物」→ 开打（之后一直停在战斗段）
    ///
    /// 没有 `preview_zombie()`（本关没有出怪表可展示）；`gain()` 会一直等胜利，
    /// 沙盒里本来就没有胜负，玩家从暂停菜单退出。
    /// </summary>
    public override async Task run_flow(Node host)
    {
        bind_host(host);
        // 选卡界面读的是 `starting_cards`（→ `get_chooser_cards()`），所以必须在 `choose_card()` 之前填
        starting_cards = _collect_all_card_ids(ModLoader.Instance.registries);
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
    /// 全部卡：先全部植物（含紫卡 / 模仿者，按 `card` 表登记顺序），后全部僵尸卡
    /// （`ZombieCardData.CARDS` 的顺序 = 我是僵尸的卡片顺序）
    ///
    /// 与 `CardRegistry.get_available()` 同口径跳过保龄球专用的坚果卡（只走传送带，不进选卡池）；
    /// 僵尸卡不做过这道过滤 —— 它们是这一关的“放怪工具”。
    /// </summary>
    private static Godot.Collections.Array<StringName> _collect_all_card_ids(ModRegistries registries)
    {
        var ids = new Godot.Collections.Array<StringName>();
        foreach (var card_id in CardRegistry.get_ids(registries))
        {
            var card = CardRegistry.find(registries, card_id);
            if (card == null || card.is_zombie() || card.bowling_only)
            {
                continue;
            }
            ids.Add(card_id);
        }
        foreach (var zombie_id in ZombieCardData.CARDS.Keys)
        {
            var zombie_card = CardRegistry.find(registries, new StringName(zombie_id.AsString()));
            if (zombie_card != null && zombie_card.is_zombie())
            {
                ids.Add(zombie_card.id);
            }
        }
        return ids;
    }

    // CONTRACT：`BattleLevel.get_chooser_pages()` 目前不是 virtual（`get_chooser_cards()` 也不是），
    // 模组没法照源版拆成「植物 / 僵尸」两页。等核心把它改成 `public virtual` 后，这里补：

    // public override Godot.Collections.Array<GodotDictionary> get_chooser_pages(ModRegistries registries)
    // {
    //     var pages = new Godot.Collections.Array<GodotDictionary>();
    //     var plants = _collect_plants(registries);
    //     if (plants.Count > 0) pages.Add(new GodotDictionary { { "title", "植物" }, { "cards", plants } });
    //     var zombies = _collect_zombies(registries);
    //     if (zombies.Count > 0) pages.Add(new GodotDictionary { { "title", "僵尸" }, { "cards", zombies } });
    //     return pages;
    // }
}
