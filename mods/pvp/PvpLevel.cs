using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 双人对战关卡：白天前院、没有波次，双方按「谁突破防守谁赢」打一局（默认 3 分钟）。
///
/// 关卡脚本只「搭台」：
///   1. 开局先走 BP（电视版「自定义双选卡」+ `VSAutoPickResourceGen()`）：第 0 格固定
///      向日葵 / 墓碑，双方各禁 4 张、再各选「槽位数 - 1」张（默认 5、额外卡槽 6）；
///      设置里也能切回「固定 8 张卡直接开打」；
///   2. 小推车照电视版对战摆（`Board::InitLawnMowers()` 的 VS 分支只额外强制泳池 / 屋顶清洁车）：
///      一行一辆，「僵尸进屋」要先吃掉那一行的车，同一行第二次破防才判负；
///   3. 开一场没有自然出怪的战斗（`flow.spawn_waves = false`），僵尸全由对战导演放；
///   4. 胜负由 `PvpDirector` 判：打掉 3 个靶子 = 植物方胜，僵尸跨过推车进屋 = 僵尸方胜
///      （核心走 `notify_house_reached`）。
///
/// 与迷你游戏的分工一致：`BattleScreen` / `BattleManager` 不认识「对战」，
/// 只在本关的 `get_cell_plant_reject_reason()` 里多一条「植物只能种左六列」。
/// </summary>
public partial class PvpLevel : BattleLevel
{
    /// <summary>植物方的固定卡组（对战双方都不选卡，开场直接打）</summary>
    public static readonly Godot.Collections.Array<StringName> PLANT_DECK = new Godot.Collections.Array<StringName>
    {
        "pvz:sunflower",
        "pvz:peashooter",
        "pvz:wall_nut",
        "pvz:potato_mine",
        "pvz:snow_pea",
        "pvz:cherry_bomb",
        "pvz:repeater",
        "pvz:chomper",
    };

    /// <summary>对战导演（`run_flow()` 里挂上，判胜 / 计时都问它）</summary>
    private PvpDirector _director = null;

    /// <summary>BP 选出来的僵尸卡组（空 = 走固定五只）；导演开卡槽时读它</summary>
    private readonly List<StringName> _draft_zombies = new();

    /// <summary>BP 选出来的植物卡组（空 = 走固定卡组）</summary>
    private Godot.Collections.Array<StringName> _draft_plants = null;

    /// <summary>
    /// 1P（鼠标）选到的那一边；2P（键盘）拿另一边。取消选边 / 没走 BP 时退回默认的「鼠标种植物」
    /// </summary>
    private DraftSide _mouse_side = DraftSide.Plant;

    public PvpLevel()
    {
        display_name = Main.LEVEL_NAME;
        // 场景 / 起手资源 / 天降阳光都随设置走：设置里选「前院夜晚」才切夜间口径
        scene_id = PvpSettings.scene_id();
        flow_id = BattleFlows.NORMAL;
        // 没有自然波次，这个 1 只让流程 / HUD 有个合法计数
        wave_count = 1;
        // 默认卡组（BP 没走或中途退出时用它）：不走选卡界面
        can_choose_cards = false;
        starting_cards = PvpSettings.is_night() ? _night_deck() : PLANT_DECK;
        card_slot_count = starting_cards.Count;
        // 原作 VS 夜晚两边都是 150 起手（`Board::InitLevel()` 623-625）
        starting_sun = PvpSettings.is_night() ? PvpRules.START_SUN_NIGHT : PvpRules.START_SUN;
        // 推车照电视版对战摆：一行一辆，同一行第二次破防才判负
        has_lawn_mowers = true;
        // 不打钉耙：开局那一耙是给单机关卡留的
        allow_rake = false;
        // 白天照常天降阳光；夜晚原版本来就不落阳光，经济全靠向日葵
        drop_sky_sun = !PvpSettings.is_night();
        // 「最后一波之后墓碑爬僵尸」这一支在无波次关里不该触发
        rise_zombies_from_graves = false;
    }

    /// <summary>
    /// 夜晚固定卡组：第 0 张向日葵换成阳光菇。夜里不落阳光，固定按原版 `VSAutoPickResourceGen()`
    /// 给产阳光的那张（BP 那条路已经按 `StageIsNight()` 自动换，这里管「固定卡组直接开打」）。
    /// </summary>
    private static Godot.Collections.Array<StringName> _night_deck()
    {
        var deck = new Godot.Collections.Array<StringName>();
        foreach (var id in PLANT_DECK)
        {
            deck.Add(id);
        }
        deck[0] = PvpDraftRules.LOCKED_PLANT_NIGHT;
        return deck;
    }

    /// <summary>
    /// 植物方卡组：按当前配平口径把每张卡的价 / 冷却换成对战表
    /// （`TvBalanced` → `GetVSCost` / `GetVSRefreshTime`，`Legacy` → 两张 Legacy 表；见 `PvpRules`）。
    ///
    /// 这里**重建**一份 `CardDef`，不动注册表里那张共享卡 —— 否则改完对战，冒险关的豌豆也会变成 75。
    /// </summary>
    public override Godot.Collections.Array<CardDef> get_starting_cards(ModRegistries registries)
    {
        var cards = base.get_starting_cards(registries);
        var mode = (PvpRules.BalanceMode)PvpSettings.balance_mode;
        var night = PvpSettings.is_night();
        var tuned = new Godot.Collections.Array<CardDef>();
        foreach (var card in cards)
        {
            if (card == null)
            {
                continue;
            }
            var copy = card.plant_def != null ? CardDef.from_plant_def(card.plant_def) : card;
            tuned.Add(PvpRules.apply_vs_plant_balance(copy, mode, night));
        }
        return tuned;
    }

    /// <summary>
    /// 无波次战斗段：不发出怪表、不画旗帜、不喊「最后一波」
    ///
    /// 与砸罐子 / 我是僵尸同一条口径（`BattleLevel.configure_flow()` 对它们也是这么关的），
    /// 只是那几关的开关写在核心，这里由本关自己关。
    /// </summary>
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
    /// 植物只能种在左五列：右半边是僵尸方的落子区（原版对战模式的分界线）
    /// </summary>
    public override string get_cell_plant_reject_reason(PlantDef _def, int _lane, int col)
    {
        if (col > PvpRules.PLANT_MAX_COL)
        {
            return PvpRules.HINT_PLANT_ZONE_ONLY;
        }
        return "";
    }

    /// <summary>
    /// 输了不走「僵尸吃脑子」那段过场：对战要的是干脆的结算框（僵尸方赢）
    /// </summary>
    public override bool uses_zombies_won_cutscene()
    {
        return false;
    }

    /// <summary>
    /// 进度条不画旗帜：本关没有自然波次，旗帜位没有意义（剩余时间画在僵尸方面板上）
    /// </summary>
    public override bool progress_meter_shows_flags()
    {
        return false;
    }

    /// <summary>对战导演（测试 / 探针用；还没挂上时返回 null）</summary>
    public PvpDirector get_director()
    {
        return _director != null && GodotObject.IsInstanceValid(_director) ? _director : null;
    }

    public override async Task run_flow(Node host)
    {
        bind_host(host);
        if (host is not BattleScreen screen)
        {
            Log.Error("[pvp] 宿主不是 BattleScreen，对战流程跳过");
            return;
        }

        if (can_choose_cards)
        {
            await choose_card();
            if (_is_cancelled())
            {
                return;
            }
        }
        if (PvpSettings.draft_mode == (int)DraftMode.BanPick)
        {
            // 电视版 `VSSetupMenu` 的第一幕是选边：两边各自锁定后才轮到 BP
            var sides = await PvpSideSelectScreen.run(screen.get_ui_overlay());
            // 选边 / BP 都是「等玩家」的一步：面板被摘掉（退关）时流程就地收手，
            // 别拿一个正在拆的场景接着建节点
            if (_is_cancelled())
            {
                return;
            }
            if (sides != null && sides.ok)
            {
                // 1P 用鼠标、2P 用键盘：谁选到植物谁种植物，另一边整套操作换设备
                _mouse_side = sides.p1 ?? DraftSide.Plant;
                Log.Info($"[pvp] 设备分配：1P 鼠标 → {_side_label(_mouse_side)}，"
                    + $"2P 键盘 → {_side_label(_mouse_side == DraftSide.Plant ? DraftSide.Zombie : DraftSide.Plant)}");
                await _run_ban_pick(screen);
                if (_is_cancelled())
                {
                    return;
                }
            }
            else
            {
                Log.Warn("[pvp] 选边取消，本局退回固定卡组");
            }
        }
        // 屋顶：花盆先铺（电视版 `CutScene::AddFlowerPots()`，本作冒险 5-x 也是 `plant_flower_pot_columns(4)`），
        // 同时把屋顶清洁车强开（`InitLawnMowers()` 的 VS 分支不看冒险商店）。
        if (PvpSettings.is_roof() && screen.get_battle_manager() is { } roof_manager)
        {
            roof_manager.roof_cleaner_owned = true;
            await plant_flower_pot_columns(PvpRules.OPENING_UNDER_PLANT_COLUMNS, roof_manager.get_row_count());
            if (_is_cancelled())
            {
                return;
            }
        }
        // 泳池：水池行的推车一律是池子清洁车（电视版 `Board::InitLawnMowers()` 的 VS 分支强开，
        // 不看冒险商店买没买）。要在 `init_lawn_mover()` 之前置位才会生效。
        if (PvpSettings.is_pool() && screen.get_battle_manager() is { } pool_manager)
        {
            pool_manager.pool_cleaner_owned = true;
        }
        await init_lawn_mover();
        if (_is_cancelled())
        {
            return;
        }
        await ready_set_plant();
        if (_is_cancelled())
        {
            return;
        }

        // 卡槽栏落地：正常关卡这一步在入场过场（`CutScene`）里做，对战没有过场，
        // 不自己叫一次整条卡槽就停在屏幕上方（y = -87），植物方连一张卡都点不到。
        screen.show_seed_bank();

        // 导演要在开战前挂好：开战那一拍它才开始计时 / 放墓碑 / 收键盘
        _director = new PvpDirector { Name = "PvpDirector" };
        screen.AddChild(_director);
        if (!_director.setup(screen.get_battle_manager(), this, screen))
        {
            Log.Error("[pvp] 对战导演装配失败，本局只能当普通空场看");
        }

        await start_battle(1);
        if (_is_cancelled())
        {
            return;
        }
        await gain();
    }

    /// <summary>
    /// 走一遍 BP：第 0 格固定向日葵 / 墓碑，双方各禁 4 张、再各选「槽位数 - 1」张，
    /// 结果写回本关的卡组（`[0]` 就是那张固定卡）。
    ///
    /// 电视版的先手是「白天僵尸先选、夜晚植物先选」；本关按设置里的场景决定。
    /// 中途退出（返回 null）就退回固定卡组，不把开局卡死。
    /// </summary>
    private async Task _run_ban_pick(BattleScreen screen)
    {
        var overlay = screen.get_ui_overlay();
        if (overlay == null)
        {
            Log.Warn("[pvp] 没有覆盖层，BP 跳过、改用固定卡组");
            return;
        }
        var slots = PvpDraftRules.slots(PvpSettings.extra_slot != 0);
        var result = await PvpDraftScreen.run(overlay, ModLoader.Instance.registries, slots,
            PvpRules.first_side(PvpSettings.is_night()), _draft_stage(screen));
        // BP 面板被摘掉（退关）时 `result` 是 null，宿主可能已经作废：这一步不要再动卡槽
        if (_is_cancelled())
        {
            return;
        }
        if (result == null || result.plant_deck.Count == 0)
        {
            Log.Warn("[pvp] BP 没有结果，本局改用固定卡组");
            return;
        }
        _draft_plants = result.plant_deck;
        starting_cards = result.plant_deck;
        card_slot_count = result.plant_deck.Count;
        _draft_zombies.Clear();
        foreach (var id in result.zombie_deck)
        {
            _draft_zombies.Add(id);
        }
        Log.Info($"[pvp] BP 结果：植物 {starting_cards.Count} 张、僵尸 {_draft_zombies.Count} 张");
        // 卡槽在进场景时就按固定卡组建好了，这里按 BP 结果重设一次（价格走 `get_starting_cards()` 的 TV 表）
        await set_seed_bank();
    }

    /// <summary>
    /// BP 里「这张卡点不点得动」要看的场地三样（原作选卡界面直接问 `Board`：
    /// `StageHasPool()` / `StageHasRoof()` / `StageIsNight()`）。
    ///
    /// 本作 BP 发生在草坪建好之后（`run_flow()` 里卡槽、地图都已经在场景里），所以照实读地图；
    /// 拿不到地图时退回「前院白天」（不会因为读不到就全锁）。
    /// </summary>
    private static PvpDraftRules.StageFlags _draft_stage(BattleScreen screen)
    {
        var map = screen != null ? screen.get_battle_manager()?.get_map() : null;
        var setting = map != null ? map.setting : null;
        if (setting == null)
        {
            return PvpDraftRules.StageFlags.front_day;
        }
        return new PvpDraftRules.StageFlags(
            setting.is_pool_stage(), setting.is_roof_stage(), setting.is_night());
    }

    /// <summary>BP 选出来的僵尸卡组（导演用；空表示走固定五只）</summary>
    public IReadOnlyList<StringName> get_draft_zombies()
    {
        return _draft_zombies;
    }

    /// <summary>鼠标（1P）这一局打哪一边；导演拿它决定输入路由</summary>
    public DraftSide get_mouse_side()
    {
        return _mouse_side;
    }

    /// <summary>植物方是不是鼠标操作（默认是；1P 选僵尸就变成键盘）</summary>
    public bool is_plant_mouse()
    {
        return _mouse_side == DraftSide.Plant;
    }

    private static string _side_label(DraftSide side)
    {
        return side == DraftSide.Plant ? "植物方" : "僵尸方";
    }
}
