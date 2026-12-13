using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using Pvz.Mods.Pvp;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>/// 双人对战冒烟探针：模组登记 → 关卡参数 → 真正的 BattleScreen →/// 僵尸方键盘落子 / 墓碑产脑 / **靶子僵尸（植物方的胜利条件）** / 死斗 一条链走通才 PASS。////// 用法（headless）：///   godot --headless --path . test/pvp_probe.tscn////// 为了跑得快，探针把「死斗倒计时」压到 6 秒、「产脑间隔」压到 1 秒（`PvpSettings` 是静态量，/// 导演在装配时读一次）；正常游玩走的是 `user:


//pvp.cfg` 里的值。/


// </summary>


public partial class PvpProbe : Node2D
{
    /// <summary>死斗倒计时（秒）：既够走完落子 / 产脑，又能很快验到死斗</summary>


    private const float PROBE_MATCH_SECONDS = 6.0f;

    private const float PROBE_BRAIN_INTERVAL = 1.0f;

    /// <summary>电视版固定那 2 座之外，再额外随机摆几座（探针取 0，保证光标那一格是空的）</summary>


    private const int PROBE_EXTRA_GRAVES = 0;

    private bool _ok = true;

    /// <summary>    /// true = 只验僵尸方胜的那条路（僵尸走到房子 → 没有推车救场 → 立刻判负 + 导演收手）


    /// </summary>


    [Export]
    public bool loss_only = false;

    public override async void _Ready()
    {
        // 非无头时按 16:9（1066×600）跑：僵尸方面板 / 靶子只在那个比例下有地方摆，


        // 这里只改内容缩放与窗口尺寸，**不动** `settings.cfg` 里玩家存的画面比例


        if (DisplayServer.GetName() != "headless")
        {
            var window = GetWindow();

            if (window != null)
            {
                window.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;

                window.ContentScaleSize = new Vector2I(1066, 600);

                window.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;

                window.Size = new Vector2I(1066, 600);
            }
        }

        var loader = ModLoader.Instance;

        if (loader == null)
        {
            _fail("ModLoader 没挂上");

            GetTree().Quit(1);

            return;
        }

        if (!loader.is_loaded("pvp"))
        {
            // 探针不经过标题画面的加载条：手动扫一遍模组目录再一口气装完


            loader.prepare_install();

            loader.install_all();
        }

        if (!loader.is_loaded("pvp"))
        {
            _fail("pvp 模组没装上");

            GetTree().Quit(1);

            return;
        }

        PvpSettings.match_seconds = (int)PROBE_MATCH_SECONDS;

        PvpSettings.brain_interval = PROBE_BRAIN_INTERVAL;

        PvpSettings.start_graves = PROBE_EXTRA_GRAVES;

        PvpSettings.balance_mode = (int)PvpRules.BalanceMode.TvBalanced;

        PvpSettings.resource_drop = 0;

        // 探针不开 BP 界面（那要等人点），规则本身单独在 _check_draft 里跑


        PvpSettings.draft_mode = (int)DraftMode.Fixed;

        PvpSettings.extra_slot = 0;

        // 探针默认跑白天口径；夜晚那套在 `_check_night_battle()` 里临时切过去再切回来
        PvpSettings.scene = 0;

        _check_draft(loader);

        _check_balance();

        _check_level(loader);

        if (loss_only)
        {
            await _check_loss();
        }
        else
        {
            await _check_bp_battle();

            await _check_night_battle();

            await _check_pool_battle();

            await _check_pool_battle(true);

            await _check_roof_battle();

            await _check_battle();
        }

        Log.Info(_ok ? "probe: pvp ok" : "probe: pvp broken");

        GetTree().Quit(_ok ? 0 : 1);
    }

    /// <summary>    /// 配平表抽检：期望值直接抄电视版源码（`Plant.cpp` 的 `GetVSCost` 2926 /    /// `GetVSRefreshTime` 3061 / 两张 Legacy 表），不复用 `PvpRules` 的表 —— 表写错了这里才抓得到。    /// 顺手验「没进表的卡 = 冒险值」这条等价规则。


    /// </summary>


    private void _check_balance()
    {
        var new_plants = new (string Id, int Cost, float Refresh)[]
        {
            ("pvz:sunflower", 50, 7.5f),
            ("pvz:peashooter", 75, 7.5f),
            ("pvz:wall_nut", 50, 30.0f), // 未列，落 mSeedCost 50（不是 100）
            ("pvz:potato_mine", 50, 30.0f),
            ("pvz:snow_pea", 125, 7.5f),
            ("pvz:cherry_bomb", 150, 6.0f),
            // 不洗牌：落 150（shuffle 才是 175）


            ("pvz:repeater", 150, 15.0f),
            // 旧表 150；冷却 1500


            ("pvz:chomper", 150, 7.5f),
            ("pvz:squash", 100, 30.0f), // 旧表 75 → 新表 100
            ("pvz:cactus", 175, 15.0f), // 100 → 175
            ("pvz:melon_pult", 200, 15.0f), // 300 → 200
            ("pvz:threepeater", 200, 15.0f),
            // 未列，落旧表 200


            ("pvz:starfruit", 175, 15.0f),
            // 未列，落旧表 175


            ("pvz:garlic", 75, 7.5f),
            // 未列，落旧表 75
        };

        foreach (var (id, cost, refresh) in new_plants)
        {
            if (!PvpRules.TV_PLANT_BALANCE.TryGetValue(id, out var row))
            {
                _fail($"{id} 不在新平衡表里");

                continue;
            }

            if (row.Cost != cost || !Mathf.IsEqualApprox(row.Refresh, refresh))
            {
                _fail($"{id} 新平衡应为 {cost}/{refresh}s，表里是 {row.Cost}/{row.Refresh:0.##}s");
            }
        }

        var legacy_plants = new (string Id, int Cost, float Refresh)[]
        {
            ("pvz:repeater", 150, 7.5f), // 旧表冷却不缩，仍 7.5s
            ("pvz:squash", 75, 30.0f),
            ("pvz:cherry_bomb", 150, 6.0f),
            ("pvz:melon_pult", 300, 15.0f),
            ("pvz:cactus", 100, 7.5f),
        };

        foreach (var (id, cost, refresh) in legacy_plants)
        {
            if (!PvpRules.LEGACY_PLANT_BALANCE.TryGetValue(id, out var row))
            {
                _fail($"{id} 不在旧平衡表里");

                continue;
            }

            if (row.Cost != cost || !Mathf.IsEqualApprox(row.Refresh, refresh))
            {
                _fail($"{id} 旧平衡应为 {cost}/{refresh}s，表里是 {row.Cost}/{row.Refresh:0.##}s");
            }
        }

        var new_zombies = new (string Id, int Cost, float Cooldown)[]
        {
            ("pvz:normal", 25, 15.0f),
            ("pvz:cone", 50, 30.0f),
            ("pvz:bucket", 100, 30.0f),
            ("pvz:screen_door", 100, 15.0f),
            ("pvz:pole_vaulter", 75, 30.0f),
            ("pvz:football", 150, 30.0f),
            ("pvz:dancer", 125, 30.0f),
            ("pvz:imp", 25, 30.0f),
            ("pvz:balloon", 100, 30.0f),
            ("pvz:digger", 125, 30.0f),
            ("pvz:ladder", 125, 30.0f),
            ("pvz:bungee", 125, 30.0f),
            ("pvz:gargantuar", 200, 60.0f),
            ("pvz:snorkel", 25, 15.0f),
            ("pvp:trash_can", 25, 30.0f),
            ("pvp:super_fan_imp", 25, 15.0f),
            ("pvz:flag", 175, 30.0f),
            ("pvz:newspaper", 50, 15.0f),
            ("pvz:pogo", 125, 60.0f),
            ("pvz:zomboni", 125, 60.0f),
            ("pvz:jack_in_the_box", 100, 15.0f),
            ("pvz:catapult", 100, 60.0f),
            ("pvz:yeti", 50, 30.0f),
            ("pvz:bobsled", 50, 30.0f),
            ("pvz:dolphin_rider", 75, 30.0f),
            // 植物头：新表 `GetVSCost` 75 / 125，冷却 1500 / 3000
            ("pvz:squash_head", 75, 15.0f),
            ("pvz:jalapeno_head", 125, 30.0f),
            // 杰克逊：`GetVSCost` 150、`GetVSRefreshTime` 6000
            ("pvp:jackson", 150, 60.0f),
            // 鸽子喂食者：`GetVSCost` 100、`GetVSRefreshTime` 3000
            ("pvp:pigeon_feeder", 100, 30.0f),
        };

        foreach (var (id, cost, cooldown) in new_zombies)
        {
            if (!PvpRules.TV_ZOMBIE_BALANCE.TryGetValue(id, out var row))
            {
                _fail($"僵尸 {id} 不在新平衡表里");

                continue;
            }

            if (row.Cost != cost || !Mathf.IsEqualApprox(row.Cooldown, cooldown))
            {
                _fail(
                    $"僵尸 {id} 新平衡应为 {cost}/{cooldown}s，表里是 {row.Cost}/{row.Cooldown:0.##}s"
                );
            }
        }

        var legacy_zombies = new (string Id, int Cost, float Cooldown)[]
        {
            ("pvz:normal", 25, 7.5f),
            ("pvz:cone", 75, 30.0f),
            ("pvz:pole_vaulter", 100, 30.0f),
            ("pvz:football", 150, 30.0f),
            ("pvz:gargantuar", 250, 60.0f),
            ("pvp:trash_can", 50, 30.0f),
            ("pvp:super_fan_imp", 50, 7.5f),
            ("pvz:flag", 300, 30.0f),
            ("pvz:newspaper", 50, 15.0f),
            ("pvz:pogo", 225, 60.0f),
            ("pvz:zomboni", 175, 60.0f),
            ("pvz:jack_in_the_box", 100, 30.0f),
            ("pvz:catapult", 200, 60.0f),
            ("pvz:yeti", 50, 7.5f),
            ("pvz:bobsled", 50, 7.5f),
            ("pvz:dolphin_rider", 75, 7.5f),
            // 植物头：旧表价未列 → mSeedCost（按卡面 75 / 125）、冷却 MP 默认 750
            ("pvz:squash_head", 75, 7.5f),
            ("pvz:jalapeno_head", 125, 7.5f),
        };

        foreach (var (id, cost, cooldown) in legacy_zombies)
        {
            if (!PvpRules.LEGACY_ZOMBIE_BALANCE.TryGetValue(id, out var row))
            {
                _fail($"僵尸 {id} 不在旧平衡表里");

                continue;
            }

            if (row.Cost != cost || !Mathf.IsEqualApprox(row.Cooldown, cooldown))
            {
                _fail(
                    $"僵尸 {id} 旧平衡应为 {cost}/{cooldown}s，表里是 {row.Cost}/{row.Cooldown:0.##}s"
                );
            }
        }

        // 两张表都没登记的植物：等价于原样返回（电视版也落 mSeedCost / mRefreshTime）


        var plain = new CardDef
        {
            id = new StringName("pvz:fume_shroom"),
            sun_cost = 75,
            refresh_seconds = 7.5f,
        };

        var kept = PvpRules.apply_vs_plant_balance(plain, PvpRules.BalanceMode.TvBalanced);

        if (kept.sun_cost != 75 || !Mathf.IsEqualApprox(kept.refresh_seconds, 7.5f))
        {
            _fail(
                $"没进表的植物不该被改价（大喷菇成了 {kept.sun_cost}/{kept.refresh_seconds:0.#}s）"
            );
        }

        // 开局脑：白天两套表都是 50（电视版只在夜晚抬到 150）


        if (
            PvpRules.starting_brains(PvpRules.BalanceMode.TvBalanced) != 50
            || PvpRules.starting_brains(PvpRules.BalanceMode.Legacy) != 50
        )
        {
            _fail("两套配平的开局脑都该是 50");
        }

        // 夜晚口径（`Board::InitLevel()` 623-625、`Plant.cpp` 3023-3025）：两边 150、只给夜行植物 +25
        if (
            PvpRules.starting_brains(PvpRules.BalanceMode.TvBalanced, true) != 150
            || PvpRules.starting_brains(PvpRules.BalanceMode.Legacy, true) != 150
            || PvpRules.START_SUN_NIGHT != 150
        )
        {
            _fail("夜晚两侧起手都该是 150");
        }

        if (PvpRules.first_side(false) != DraftSide.Zombie || PvpRules.first_side(true) != DraftSide.Plant)
        {
            _fail("BP 先手应为「白天僵尸、夜晚植物」");
        }

        var night_shroom = PvpRules.apply_vs_plant_balance(
            new CardDef { id = new StringName("pvz:puff_shroom"), sun_cost = 0, refresh_seconds = 15.0f },
            PvpRules.BalanceMode.TvBalanced, true);

        var day_shroom = PvpRules.apply_vs_plant_balance(
            new CardDef { id = new StringName("pvz:puff_shroom"), sun_cost = 0, refresh_seconds = 15.0f },
            PvpRules.BalanceMode.TvBalanced);

        if (night_shroom.sun_cost != 25 || day_shroom.sun_cost != 0)
        {
            _fail($"小喷菇应白天 0 / 夜晚 25（实际 {day_shroom.sun_cost} / {night_shroom.sun_cost}）");
        }

        var night_pea = PvpRules.apply_vs_plant_balance(
            new CardDef { id = new StringName("pvz:peashooter"), sun_cost = 100, refresh_seconds = 7.5f },
            PvpRules.BalanceMode.TvBalanced, true);

        if (night_pea.sun_cost != 75)
        {
            _fail($"白天植物夜里不该加价（豌豆成了 {night_pea.sun_cost}，应仍 75）");
        }

        Log.Info(
            $"probe: night rules sun=({day_shroom.sun_cost}->{night_shroom.sun_cost}) pea={night_pea.sun_cost} "
                + $"first={(PvpRules.first_side(true))}"
        );
    }

    /// <summary>关卡表里的定义：有小推车 / 固定 8 张卡 / 不选卡 / 前院白天</summary>


    private void _check_level(ModLoader loader)
    {
        var level = BattleLevels.create(loader.registries, "pvp:duel");

        if (level == null)
        {
            _fail("对战关卡建不起来（pvp:duel）");

            return;
        }

        Log.Info(
            $"probe: level={level.level_id} name={level.display_name} scene={level.scene_id} "
                + $"mowers={level.has_lawn_mowers} cards={level.starting_cards.Count} chooser={level.can_choose_cards}"
        );

        if (!level.has_lawn_mowers)
        {
            _fail("对战关应该有小推车（电视版对战每行一辆）");
        }

        if (level.can_choose_cards)
        {
            _fail("对战关不该走选卡界面");
        }

        if (level.starting_cards.Count != 8)
        {
            _fail($"植物方固定卡组应为 8 张，实际 {level.starting_cards.Count}");
        }

        if (level.scene_id != BattleScenes.FRONT_DAY)
        {
            _fail($"场地应为前院白天，实际 {level.scene_id}");
        }

        // 设置切到夜晚：关卡定义自己就该换成前院夜晚 + 两边 150 + 不落阳光
        PvpSettings.scene = 1;

        var night_level = BattleLevels.create(loader.registries, "pvp:duel");

        PvpSettings.scene = 0;

        if (night_level == null)
        {
            _fail("夜晚对战关卡建不起来（pvp:duel）");
        }
        else
        {
            Log.Info(
                $"probe: night level scene={night_level.scene_id} sun={night_level.starting_sun} sky={night_level.drop_sky_sun}"
            );

            if (night_level.scene_id != BattleScenes.FRONT_NIGHT)
            {
                _fail($"夜晚场地的 scene_id 应为前院夜晚，实际 {night_level.scene_id}");
            }

            if (night_level.starting_sun != PvpRules.START_SUN_NIGHT)
            {
                _fail($"夜晚植物方起手应为 {PvpRules.START_SUN_NIGHT}，实际 {night_level.starting_sun}");
            }

            if (night_level.drop_sky_sun)
            {
                _fail("夜晚不该天降阳光");
            }

            if (night_level.starting_cards.Count != 8
                || night_level.starting_cards[0] != PvpDraftRules.LOCKED_PLANT_NIGHT)
            {
                _fail(
                    $"夜晚固定卡组应是 8 张、第 0 张阳光菇，实际 {night_level.starting_cards.Count} 张 / "
                        + $"{night_level.starting_cards[0]}"
                );
            }
        }

        // 设置切到泳池白天：场地换后院、起手仍是 50 / 天降阳光照旧
        PvpSettings.scene = 2;

        var pool_level = BattleLevels.create(loader.registries, "pvp:duel");

        // 泳池夜雾：泳池规则 + 夜晚规则叠一起（150 起手 / 不落阳光 / 阳光菇打头）
        PvpSettings.scene = 3;

        var fog_level = BattleLevels.create(loader.registries, "pvp:duel");

        PvpSettings.scene = 0;

        if (pool_level == null)
        {
            _fail("泳池对战关卡建不起来（pvp:duel）");
        }
        else
        {
            Log.Info(
                $"probe: pool level scene={pool_level.scene_id} sun={pool_level.starting_sun} sky={pool_level.drop_sky_sun}"
            );

            if (pool_level.scene_id != BattleScenes.BACKYARD)
            {
                _fail($"泳池场地的 scene_id 应为后院，实际 {pool_level.scene_id}");
            }

            if (pool_level.starting_sun != PvpRules.START_SUN || !pool_level.drop_sky_sun)
            {
                _fail("泳池白天起手应仍是 50 且照常天降阳光");
            }
        }

        if (fog_level == null)
        {
            _fail("泳池夜雾关卡建不起来（pvp:duel）");
        }
        else
        {
            Log.Info(
                $"probe: fog level scene={fog_level.scene_id} sun={fog_level.starting_sun} sky={fog_level.drop_sky_sun} "
                    + $"first={fog_level.starting_cards[0]}"
            );

            if (fog_level.scene_id != BattleScenes.FOG)
            {
                _fail($"泳池夜雾的 scene_id 应为雾夜，实际 {fog_level.scene_id}");
            }

            if (fog_level.starting_sun != PvpRules.START_SUN_NIGHT || fog_level.drop_sky_sun
                || fog_level.starting_cards[0] != PvpDraftRules.LOCKED_PLANT_NIGHT)
            {
                _fail("泳池夜雾应 150 起手、不落阳光、第 0 张阳光菇");
            }
        }

        // 设置切到屋顶白天：场地换屋顶、起手 50 / 天降阳光照旧
        PvpSettings.scene = 4;

        var roof_level = BattleLevels.create(loader.registries, "pvp:duel");

        PvpSettings.scene = 0;

        if (roof_level == null)
        {
            _fail("屋顶对战关卡建不起来（pvp:duel）");
        }
        else
        {
            Log.Info(
                $"probe: roof level scene={roof_level.scene_id} sun={roof_level.starting_sun} sky={roof_level.drop_sky_sun}"
            );

            if (roof_level.scene_id != BattleScenes.ROOF || roof_level.starting_sun != PvpRules.START_SUN
                || !roof_level.drop_sky_sun)
            {
                _fail("屋顶白天应为 pvz:roof、50 起手、照常天降阳光");
            }
        }

        // 分界线照电视版：植物 0~5 列（6 列），第 6 列起归僵尸方


        if (level.get_cell_plant_reject_reason(null, 0, PvpRules.PLANT_MAX_COL) != "")
        {
            _fail($"第 {PvpRules.PLANT_MAX_COL} 列应该还能种植物");
        }

        if (level.get_cell_plant_reject_reason(null, 0, PvpRules.PLANT_MAX_COL + 1) == "")
        {
            _fail($"第 {PvpRules.PLANT_MAX_COL + 1} 列不该还能种植物");
        }

        // 电视版口径：植物卡的对战价与冷却要在建卡时就换掉（`PvpRules.TV_PLANT_BALANCE`）


        var cards = level.get_starting_cards(loader.registries);

        foreach (var card in cards)
        {
            if (card == null || !PvpRules.TV_PLANT_BALANCE.TryGetValue(card.id, out var tv))
            {
                continue;
            }

            Log.Info(
                $"probe: card {card.id} cost={card.sun_cost} refresh={card.refresh_seconds:0.#}"
            );

            if (card.sun_cost != tv.Cost || !Mathf.IsEqualApprox(card.refresh_seconds, tv.Refresh))
            {
                _fail(
                    $"{card.id} 没换成电视版对战价（要 {tv.Cost}/{tv.Refresh}s，"
                        + $"实际 {card.sun_cost}/{card.refresh_seconds:0.#}s）"
                );
            }
        }
    }

    /// <summary>    /// BP 规则（`PvpDraftRules` / `PvpDraft`）：手数、先后手、禁令只动对方池、最后各 5 张。    /// 纯逻辑，不碰界面，所以 headless 也能验。


    /// </summary>


    private void _check_draft(ModLoader loader)
    {
        var registries = loader.registries;

        var plant_pool = PvpDraftRules.build_plant_pool(registries);

        var zombie_pool = PvpDraftRules.build_zombie_pool(registries);

        Log.Info($"probe: draft pool plant={plant_pool.Count} zombie={zombie_pool.Count}");

        if (
            plant_pool.Count < PvpDraftRules.BASE_SLOTS
            || zombie_pool.Count < PvpDraftRules.BASE_SLOTS
        )
        {
            _fail("BP 池子不够 5 张");

            return;
        }

        // 植物池按 `PLANT_POOL_ORDER` 的 8 列 × 5 行版面：40 张

        if (plant_pool.Count != PvpDraftRules.PLANT_POOL_ORDER.Length)
        {
            _fail(
                $"植物池应有 {PvpDraftRules.PLANT_POOL_ORDER.Length} 张（8 列 × 5 行），实际 {plant_pool.Count}"
            );
        }

        // 僵尸池按 `ZOMBIE_POOL_ORDER` 的版面：墓碑 + 22 只僵尸（5 列 × 5 行共 25 格，摆 23 格，空 2 格）

        if (zombie_pool.Count != PvpDraftRules.ZOMBIE_POOL_ORDER.Length)
        {
            _fail(
                $"僵尸池应有 {PvpDraftRules.ZOMBIE_POOL_ORDER.Length} 只（墓碑 + 22 只僵尸），实际 {zombie_pool.Count}"
            );
        }

        foreach (
            var must in new[]
            {
                "pvp:gravestone",
                "pvz:normal",
                "pvp:trash_can",
                "pvz:cone",
                "pvz:pole_vaulter",
                "pvz:bucket",
                "pvz:flag",
                "pvz:newspaper",
                "pvz:screen_door",
                "pvz:football",
                "pvz:dancer",
                "pvz:zomboni",
                "pvz:jack_in_the_box",
                "pvz:digger",
                "pvz:pogo",
                "pvz:bungee",
                "pvz:ladder",
                "pvz:catapult",
                "pvz:gargantuar",
                "pvz:jalapeno_head",
                "pvz:squash_head",
                "pvp:jackson",
                "pvp:pigeon_feeder",
            }
        )
        {
            if (!zombie_pool.Contains(new StringName(must)))
            {
                _fail($"僵尸池漏了 {must}（5 列 × 5 行版面的 23 张之一）");
            }
        }

        // 裁掉的七只不许再出现（池子只摆 23 格）
        foreach (var gone in new[] { "pvz:yeti", "pvz:bobsled", "pvz:snorkel", "pvz:dolphin_rider", "pvz:imp", "pvz:balloon", "pvp:super_fan_imp" })
        {
            if (zombie_pool.Contains(new StringName(gone)))
            {
                _fail($"僵尸池里还剩 {gone}（版面没有它）");
            }
        }

        // 池里每一只都得能出「可用的卡」（没卡面数据的会静默变空格子）；
        // 墓碑卡不在僵尸注册表里，走 `make_card_spec` 那一支（`is_grave`）
        foreach (var id in PvpDraftRules.ZOMBIE_POOL_ORDER)
        {
            if (
                PvpRules.make_card_spec(
                    registries,
                    id,
                    (PvpRules.BalanceMode)PvpSettings.balance_mode
                ) == null
            )
            {
                _fail($"僵尸池里的 {id} 没有卡面数据（本体 ZombieCardData / 模组卡面行缺行）");
            }
        }

        // 僵尸卡面：原版 switch 表的落点 + 缓存画布锚点，别把 offset 直接当像素用


        var normal_card = PvpRules
            .make_zombie_spec(
                registries,
                new StringName("pvz:normal"),
                (PvpRules.BalanceMode)PvpSettings.balance_mode
            )
            ?.card;

        if (
            normal_card == null
            || !Mathf.IsEqualApprox(normal_card.zombie_thumbnail_offset.X, -3.0f)
            || !Mathf.IsEqualApprox(normal_card.zombie_thumbnail_offset.Y, -7.0f)
            || !Mathf.IsEqualApprox(normal_card.zombie_thumbnail_scale, 0.35f)
            || !Mathf.IsEqualApprox(normal_card.zombie_thumbnail_canvas.X, 40.0f)
            || !Mathf.IsEqualApprox(normal_card.zombie_thumbnail_canvas.Y, 40.0f)
        )
        {
            _fail("普通僵尸卡面口径不对（应为 0.35 / (-3,-7) / 画布锚点 40,40）");
        }

        // 卡面**定格动作**：原版 `MakeCachedZombieFrame()` 的 `aTrackName` —— 默认 `anim_idle`，
        // 撑杆跳 `anim_walk`、跳跳 `anim_pogo`、冰车 `drive`。这条容易整个跑偏：`StringName pose = default`
        // 是空壳句柄（≠ `""`），判成「有指定动作」就会全池掉到 `anim_walk`，气球卡看着就像气球没打起来。
        var wanted_poses = new Dictionary<string, string>
        {
            { "pvz:normal", "Zombie_idle" },
            { "pvz:balloon", "Zombie_balloon_idle" },
            { "pvz:pole_vaulter", "Zombie_polevaulter_walk" },
            { "pvz:pogo", "Zombie_pogo_pogo" },
            { "pvz:zomboni", "Zombie_zamboni_drive" },
        };
        foreach (KeyValuePair<string, string> pair in wanted_poses)
        {
            var pose_card = PvpRules
                .make_zombie_spec(
                    registries,
                    new StringName(pair.Key),
                    (PvpRules.BalanceMode)PvpSettings.balance_mode
                )
                ?.card;
            var pose_anim = pose_card != null ? pose_card.thumbnail_animation.ToString() : "null";
            if (pose_anim != pair.Value)
            {
                _fail($"僵尸卡面动作 {pair.Key} 应为 {pair.Value}，实际 {pose_anim}");
            }
        }

        // 巨人：`MakeCachedZombieFrame()` 把画布锚点下移到 `aPosY = 60`（腿长，40 会裁到脚）
        var garg_card = PvpRules
            .make_zombie_spec(
                registries,
                new StringName("pvz:gargantuar"),
                (PvpRules.BalanceMode)PvpSettings.balance_mode
            )
            ?.card;
        if (garg_card == null || !Mathf.IsEqualApprox(garg_card.zombie_thumbnail_canvas.Y, 60.0f))
        {
            _fail("巨人卡面画布锚点应为 (40,60)");
        }
        Log.Info("probe: zombie card poses ok");

        var grave_card = PvpRules
            .make_card_spec(
                registries,
                PvpRules.GRAVE_KEY,
                (PvpRules.BalanceMode)PvpSettings.balance_mode
            )
            ?.card;

        Log.Info(
            $"probe: grave card kind={(int?)grave_card?.kind} body={grave_card?.seed_body_texture}"
        );

        if (
            grave_card == null
            || grave_card.kind != CardDef.Kind.ZOMBIE
            || grave_card.seed_body_texture != PvpRules.GRAVE_TOMBSTONE_TEXTURE
        )
        {
            _fail("墓碑卡没走「僵尸紫框 + IMAGE_MP_TOMBSTONE 单图」那条画法");
        }

        var draft = PvpDraft.create(registries, PvpDraftRules.BASE_SLOTS, DraftSide.Zombie);

        // 开局固定卡：第 0 格是向日葵 / 墓碑（原版 `VSAutoPickResourceGen()`，拿不掉也不能禁）
        if (
            !draft.locked
            || draft.locked_plant != PvpDraftRules.LOCKED_PLANT_DAY
            || draft.locked_zombie != PvpDraftRules.LOCKED_ZOMBIE
            || draft.pick_slots != PvpDraftRules.BASE_SLOTS - 1
        )
        {
            _fail(
                $"开局固定卡不对（应为向日葵 + 墓碑、每边只选 {PvpDraftRules.BASE_SLOTS - 1} 张）"
            );
        }

        if (draft.is_legal(draft.locked_plant) || draft.is_legal(draft.locked_zombie))
        {
            _fail("开局固定卡不该还能被选 / 被禁");
        }

        var expected_steps =
            PvpDraftRules.BANS_PER_SIDE * 2 + PvpDraftRules.pick_slots(false) * 2;

        Log.Info($"probe: draft steps={draft.step_count}（期望 {expected_steps}）");

        if (draft.step_count != expected_steps)
        {
            _fail($"BP 手数应为 {expected_steps}，实际 {draft.step_count}");
        }

        // 第一手：植物方禁僵尸方的卡（电视版禁令固定植物先提）


        if (
            draft.current_side != DraftSide.Plant
            || draft.current_action != DraftAction.Ban
            || draft.target_side != DraftSide.Zombie
        )
        {
            _fail("BP 第一手应是植物方禁僵尸卡");
        }

        // 第二轮禁令的时机（原作 `SeedChooserScreen.cpp` 3081-3090：`!mIsZombieChooser
        // && mSeedsInBanned > 0 && mSeedsIn1PBank == 4`）：植物方选满第 3 张的那一手之后
        // **立刻**开禁，不是先把前段选完再禁；禁令不占选卡轮次，禁完接着交替选到两边都满。
        foreach (var first_side in new[] { DraftSide.Zombie, DraftSide.Plant })
        {
            var steps = PvpDraftRules.build_steps(first_side, PvpDraftRules.pick_slots(false));
            var ban_total = 0;
            var plant_pick_total = 0;
            var zombie_pick_total = 0;
            var ban_after_plant_third = false;
            var plant_so_far = 0;
            for (var i = 0; i < steps.Count; i++)
            {
                if (steps[i].Action == DraftAction.Ban)
                {
                    ban_total++;
                    continue;
                }
                if (steps[i].Side == DraftSide.Plant)
                {
                    plant_pick_total++;
                    plant_so_far++;
                    if (plant_so_far == PvpDraftRules.PLANTS_BEFORE_SECOND_BAN)
                    {
                        ban_after_plant_third = i + 1 < steps.Count
                            && steps[i + 1].Action == DraftAction.Ban
                            && steps[i + 1].Side == DraftSide.Plant
                            && i + 4 < steps.Count
                            && steps[i + 4].Action == DraftAction.Ban;
                    }
                }
                else
                {
                    zombie_pick_total++;
                }
            }
            if (
                ban_total != PvpDraftRules.BANS_PER_SIDE * 2
                || plant_pick_total != PvpDraftRules.pick_slots(false)
                || zombie_pick_total != PvpDraftRules.pick_slots(false)
            )
            {
                _fail(
                    $"BP 手顺总数不对（{first_side} 先手）：应 {PvpDraftRules.BANS_PER_SIDE * 2} 禁 + 每边 {PvpDraftRules.pick_slots(false)} 选"
                );
            }
            if (!ban_after_plant_third)
            {
                _fail($"第二轮禁令的时机不对（{first_side} 先手）：应在植物方第 3 张落地后立刻开禁");
            }
        }

        // 首禁取僵尸池里第一张**能禁的**（池头是锁死的墓碑，点不动）
        var first_banned = new StringName("");

        foreach (var id in draft.zombie_pool)
        {
            if (draft.is_legal(id))
            {
                first_banned = id;
                break;
            }
        }

        if (first_banned == new StringName(""))
        {
            _fail("僵尸池里一张能禁的都没有");
        }

        if (!draft.commit(first_banned) || !draft.zombie_gone.Contains(first_banned))
        {
            _fail("BP 禁令没把对方那张卡拿掉");
        }

        var guard = 0;

        while (!draft.finished && guard++ < 200)
        {
            StringName pick = "";

            if (draft.target_side == DraftSide.Plant)
            {
                foreach (var card in draft.plant_pool)
                {
                    if (card != null && draft.is_legal(card.id))
                    {
                        pick = card.id;

                        break;
                    }
                }
            }
            else
            {
                foreach (var id in draft.zombie_pool)
                {
                    if (draft.is_legal(id))
                    {
                        pick = id;

                        break;
                    }
                }
            }

            if (pick == "" || !draft.commit(pick))
            {
                _fail($"BP 第 {draft.step_index} 手走不下去（池子空了？）");

                return;
            }
        }

        Log.Info(
            $"probe: draft plant picks={draft.plant_picks.Count} gone={draft.plant_gone.Count} "
                + $"| zombie picks={draft.zombie_picks.Count} gone={draft.zombie_gone.Count}"
        );

        if (!draft.finished)
        {
            _fail("BP 没走到头");
        }

        if (
            draft.plant_picks.Count != PvpDraftRules.pick_slots(false)
            || draft.zombie_picks.Count != PvpDraftRules.pick_slots(false)
        )
        {
            _fail($"BP 双方各应选 {PvpDraftRules.pick_slots(false)} 张（第 0 格固定不算手数）");
        }

        if (
            draft.plant_gone.Count != PvpDraftRules.pick_slots(false) + PvpDraftRules.BANS_PER_SIDE
            || draft.zombie_gone.Count != PvpDraftRules.pick_slots(false) + PvpDraftRules.BANS_PER_SIDE
        )
        {
            _fail(
                $"BP 每边应该 {PvpDraftRules.pick_slots(false)} 张已选 + {PvpDraftRules.BANS_PER_SIDE} 张被禁"
            );
        }

        if (draft.zombie_picks.Contains(first_banned))
        {
            _fail("被禁的卡不该被选进卡组");
        }

        var plant_deck = draft.plant_deck();

        if (plant_deck.Count != PvpDraftRules.BASE_SLOTS || plant_deck[0] != PvpDraftRules.LOCKED_PLANT_DAY)
        {
            _fail(
                $"植物卡组应为 {PvpDraftRules.BASE_SLOTS} 张（向日葵固定 + {PvpDraftRules.pick_slots(false)} 选），实际 {plant_deck.Count} 张"
            );
        }

        var zombie_deck = draft.zombie_deck();

        if (
            zombie_deck.Count != PvpDraftRules.BASE_SLOTS
            || zombie_deck[0] != PvpDraftRules.LOCKED_ZOMBIE
        )
        {
            _fail($"僵尸卡组应为 {PvpDraftRules.BASE_SLOTS} 张（墓碑固定 + 选卡）");
        }

        // 额外卡槽：双方各 6 张，手数跟着加 2


        var extra = PvpDraft.create(registries, PvpDraftRules.slots(true), DraftSide.Zombie);

        var extra_steps =
            PvpDraftRules.BANS_PER_SIDE * 2 + PvpDraftRules.pick_slots(true) * 2;

        Log.Info($"probe: draft extra steps={extra.step_count}（期望 {extra_steps}）");

        if (extra.step_count != extra_steps)
        {
            _fail($"额外卡槽的手数应为 {extra_steps}，实际 {extra.step_count}");
        }

        if (PvpDraftRules.slots(true) != 7 || PvpDraftRules.slots(false) != 6)
        {
            _fail("BP 槽位数换算不对（电视版对战 6 包 / 额外卡槽 7 包）");
        }

        // ── 选卡界面的「这场地不认这张」（原作 `SeedChooserScreen::SeedNotAllowedToPick()`）──        // 前院白天没水：潜水 / 海豚骑士留在柜里看得见，但点不动（原作僵尸柜压到 115/255 灰）


        var day = PvpDraftRules.StageFlags.front_day;

        var wet = new PvpDraftRules.StageFlags(true, false, false);

        var roof = new PvpDraftRules.StageFlags(false, true, false);

        var snorkel = new StringName("pvz:snorkel");

        var dolphin = new StringName("pvz:dolphin_rider");

        var dancer = new StringName("pvz:dancer");

        var coffee = new StringName("pvz:coffee_bean");

        if (
            !PvpDraftRules.not_allowed_to_pick(snorkel, false, day)
            || !PvpDraftRules.not_allowed_to_pick(dolphin, false, day)
        )
        {
            _fail("前院白天（没水）应该选不了潜水和海豚骑士");
        }

        if (
            PvpDraftRules.not_allowed_to_pick(snorkel, false, wet)
            || PvpDraftRules.not_allowed_to_pick(dolphin, false, wet)
        )
        {
            _fail("有水池的场地上潜水 / 海豚应该能选");
        }

        if (
            PvpDraftRules.not_allowed_to_pick(dancer, false, day)
            || !PvpDraftRules.not_allowed_to_pick(dancer, false, roof)
        )
        {
            _fail("舞王只该在屋顶不可选（前院照常能选）");
        }

        if (
            !PvpDraftRules.not_allowed_to_pick(coffee, true, day)
            || PvpDraftRules.not_allowed_to_pick(coffee, false, day)
            || !PvpDraftRules.not_allowed_to_pick(
                coffee,
                false,
                new PvpDraftRules.StageFlags(false, false, true)
            )
        )
        {
            _fail("咖啡豆只该在夜里 / 禁用阶段不可选");
        }

        // 池子级的「看得见、点不动」：潜水和海豚骑士已经不在 4 行版面的池里，这里改验
        // 禁用阶段的睡莲（同样走 `is_blocked_by_stage`：在池里、只是这一手不许点）。
        // 第一手是植物方禁僵尸，先随一张把光标推到「僵尸方禁植物」。
        var stage_draft = PvpDraft.create(
            registries,
            PvpDraftRules.BASE_SLOTS,
            DraftSide.Zombie,
            day
        );

        if (!stage_draft.commit(new StringName("pvz:normal")))
        {
            _fail("BP 第一手（植物方禁一张僵尸）提交失败");
        }

        var lily = new StringName("pvz:lily_pad");

        Log.Info(
            $"probe: stage block lily={stage_draft.is_blocked_by_stage(lily)} legal={stage_draft.is_legal(lily)}"
        );

        if (!stage_draft.is_blocked_by_stage(lily) || stage_draft.is_legal(lily))
        {
            _fail("BP 禁用阶段的睡莲应该是「看得见、点不动」");
        }
    }

    /// <summary>BP 真接一局：开着 BP 起战斗 → 自动走完选卡 → 卡槽按 BP 结果重建</summary>


    private async Task _check_bp_battle()
    {
        // 这一幕全靠「1P 鼠标点板 + 2P 方向键」：headless 的视口不派发鼠标事件，
        // 点不动是显示后端的事，不是规则的事 —— 纯逻辑已经在 `_check_draft` 里验过
        if (DisplayServer.GetName() == "headless")
        {
            Log.Info("probe: headless 不跑选边 / BP 真接局（要点鼠标），改在本地开窗口跑");

            return;
        }

        PvpSettings.draft_mode = (int)DraftMode.BanPick;

        PvpSettings.extra_slot = 0;

        var screen = await _instantiate_battle();

        if (screen == null)
        {
            return;
        }

        var overlay = screen.get_ui_overlay();

        // 电视版第一幕是选边：先等它出来、两边自动锁定，再等 BP 界面


        var sides =
            overlay != null
                ? overlay.GetNodeOrNull<PvpSideSelectScreen>("PvpSideSelectScreen")
                : null;

        if (sides == null)
        {
            _fail("选边界面没开出来");

            return;
        }

        Log.Info("probe: side select up");

        // 先留一张选阵营界面（电视版 VSSetupSides 那一幕的复刻），再按真实输入选边：


        // 1P 鼠标点「植物」板、2P 键盘 →（僵尸）
        // 设 `PVP_PROBE_P1_ZOMBIE=1` 时改成 1P 点「僵尸」板：验「植物改键盘、僵尸改鼠标」那一套


        var p1_zombie = OS.GetEnvironment("PVP_PROBE_P1_ZOMBIE") == "1";

        await _frames(20);

        _save_layout_shot("pvp_shot_sides");

        var plant_point = p1_zombie
            ? new Vector2(133.0f + 472.0f + 128.0f, 156.0f + 128.0f)
            : new Vector2(133.0f + 30.0f + 128.0f, 164.0f + 128.0f);

        Input.ParseInputEvent(
            new InputEventMouseMotion { Position = plant_point, GlobalPosition = plant_point }
        );

        Input.ParseInputEvent(
            new InputEventMouseButton
            {
                Position = plant_point,
                GlobalPosition = plant_point,
                ButtonIndex = MouseButton.Left,
                Pressed = true,
            }
        );

        Input.ParseInputEvent(
            new InputEventMouseButton
            {
                Position = plant_point,
                GlobalPosition = plant_point,
                ButtonIndex = MouseButton.Left,
                Pressed = false,
            }
        );

        await _frames(2);

        // 2P 拿走剩下那块（1P 点了植物就连按 →，点了僵尸就连按 ←）


        _press(p1_zombie ? Key.Left : Key.Right);

        await _frames(2);

        // 两边锁好、光标各自归位的画面（0.55s 后才进 BP，这一拍还截得到）


        _save_layout_shot("pvp_shot_sides_locked");

        if (
            !await _wait_until(
                () =>
                    overlay != null
                    && overlay.GetNodeOrNull<PvpDraftScreen>("PvpDraftScreen") != null,
                5.0f
            )
        )
        {
            _fail("选边之后 BP 界面没开出来");

            return;
        }

        var draft = overlay.GetNodeOrNull<PvpDraftScreen>("PvpDraftScreen");

        if (draft == null)
        {
            _fail("BP 界面没开出来");

            return;
        }

        Log.Info("probe: bp screen up");

        // 先存一张 BP 界面（本地非无头才有）：看板头 / 名牌 / 禁用叉的落位


        await _frames(4);

        _save_layout_shot("pvp_shot_bp");

        draft.auto_play();

        if (
            !await _wait_until(
                () => screen.get_battle_flow() != null && screen.get_battle_flow().is_running(),
                20.0f
            )
        )
        {
            _fail("BP 走完之后战斗没开起来");

            return;
        }

        var bank = screen.get_seed_bank();

        if (p1_zombie)
        {
            // 1P 选了僵尸：剩下的都不再是这套期望（僵尸键位换成鼠标），另起一支验
            await _check_reversed_input(screen);
            screen.QueueFree();
            await _frames(3);
            PvpSettings.draft_mode = (int)DraftMode.Fixed;
            return;
        }

        var count = bank != null ? bank.get_count() : -1;

        Log.Info($"probe: bp bank cards={count}");

        if (bank == null || count != PvpDraftRules.BASE_SLOTS)
        {
            _fail(
                $"BP 之后植物卡槽应为 {PvpDraftRules.BASE_SLOTS} 张（全是选出来的），实际 {count}"
            );
        }

        var bar = screen.FindChild("PvpZombieBar", true, false) as PvpZombieBar;

        if (bar == null)
        {
            _fail("BP 之后僵尸面板没建出来");
        }

        PvpSettings.draft_mode = (int)DraftMode.Fixed;

        screen.QueueFree();

        await _frames(3);
    }

    /// <summary>
    /// 1P 选了僵尸那一支：植物改键盘（方向键 / 回车）、僵尸改鼠标（移过去左键放）。
    /// </summary>
    private async Task _check_reversed_input(BattleScreen screen)
    {
        var manager = screen.get_battle_manager();
        var lawn = manager.get_battlefield();
        var map = manager.get_map();
        var bank = screen.get_seed_bank();
        var director = screen.FindChild("PvpDirector", true, false);

        Log.Info($"probe: reversed input director={(director != null)} lawn={lawn?.GetType().Name}");

        // 1) 键盘种植物：右移两格 → 回车
        var plants_before = manager.get_plants().Count;
        var sun_before = bank != null ? bank.get_available_sun() : -1;

        _press(Key.Right);
        await _frames(2);
        _press(Key.Right);
        await _frames(2);
        _press(Key.Enter);
        await _frames(8);

        var plants_after = manager.get_plants().Count;
        Log.Info(
            $"probe: keyboard plant {plants_before} -> {plants_after} "
                + $"sun {sun_before} -> {(bank != null ? bank.get_available_sun() : -1)} "
                + $"selected={(bank != null ? bank.selected_index : -9)}"
        );

        _save_layout_shot("pvp_shot_keys");

        if (plants_after <= plants_before)
        {
            _fail("键盘回车没种下植物");
        }

        // 2) 鼠标打僵尸：把鼠标挪到僵尸区中间那格，左键点一下
        //    草坪层是 Control（不是 Node2D），用 `GetGlobalTransformWithCanvas()` 换成视口坐标；
        //    核心读的是 `GetLocalMousePosition()`（真光标），所以先 `WarpMouse` 真移过去再点
        var cell = new Vector2I(PvpRules.ZOMBIE_MIN_COL + 3, 2);
        var point =
            ((CanvasItem)lawn).GetGlobalTransformWithCanvas() * map.get_cell_rect(cell.X, cell.Y).GetCenter();
        var zombies_before = manager.get_zombies().Count;
        var old_mouse = screen.GetViewport().GetMousePosition();

        Log.Info($"probe: mouse zombie point={point} old={old_mouse}");

        Input.WarpMouse(point);
        await _frames(2);

        Input.ParseInputEvent(
            new InputEventMouseMotion { Position = point, GlobalPosition = point }
        );
        await _frames(2);
        Input.ParseInputEvent(
            new InputEventMouseButton
            {
                Position = point,
                GlobalPosition = point,
                ButtonIndex = MouseButton.Left,
                Pressed = true,
            }
        );
        Input.ParseInputEvent(
            new InputEventMouseButton
            {
                Position = point,
                GlobalPosition = point,
                ButtonIndex = MouseButton.Left,
                Pressed = false,
            }
        );
        await _frames(8);

        var zombies_after = manager.get_zombies().Count;
        Log.Info($"probe: mouse zombie {zombies_before} -> {zombies_after} at {point}");

        _save_layout_shot("pvp_shot_keys_zombie");

        // 把光标还回原处，别把用户的鼠标留在测试窗口里
        Input.WarpMouse(old_mouse);
        await _frames(2);

        if (zombies_after <= zombies_before)
        {
            _fail("鼠标点草坪没放僵尸");
        }
    }

    /// <summary>按对战关的进关参数把真正的 BattleScreen 当子场景装起来，等它开打</summary>


    private async Task<BattleScreen> _spawn_battle(string scene_id = "pvz:front_day")    {
        var screen = await _instantiate_battle(scene_id);

        if (screen == null)
        {
            return null;
        }

        if (
            !await _wait_until(
                () => screen.get_battle_flow() != null && screen.get_battle_flow().is_running(),
                30.0f
            )
        )
        {
            _fail("战斗没有开起来");

            return null;
        }

        return screen;
    }

    /// <summary>
    /// 鼠标种植物：点哪一格就种哪一格（回归用户报的「种下来往右一格」）
    ///
    /// ① 坐标回环：格子中心 → 视口点 → `cell_at_viewport()` 必须换回同一格、`viewport_to_board()` 必须换回格心；
    /// ② 真点一遍：点卡槽第一张（开局固定向日葵，阳光够）→ `WarpMouse` 到 (2,2) 中心 → 左键；
    ///    验 `get_plant_at(2,2)` 有植物、`get_plant_at(3,2)` 没有。
    /// </summary>
    private async Task _check_plant_cell(BattleScreen screen)
    {
        var manager = screen.get_battle_manager();

        var map = manager?.get_map();

        var bank = screen.get_seed_bank();

        var lawn = map?.get_lawn();

        if (manager == null || map == null || bank == null || lawn == null)
        {
            _fail("种植落格：管理器 / 地图 / 草坪 / 卡槽缺一个");

            return;
        }

        // 格子中心落到窗口上的**视口**坐标（鼠标事件给的就是这个）
        Vector2 to_viewport(int col, int row) =>
            map.GetCanvasTransform() * (map.get_battle_origin() + map.get_cell_center(col, row));

        for (int col = 0; col < BattleMap.COLUMNS; col++)
        {
            Vector2 viewport = to_viewport(col, 2);

            Vector2I back = map.cell_at_viewport(viewport);

            if (back != new Vector2I(col, 2))
            {
                _fail($"种植落格：({col},2) 的格心换回格子成了 {back}");
            }

            // 统一接口的自洽：视口点绕一圈必须回到原来的棋盘局部点
            Vector2 board = map.viewport_to_board(viewport);

            if (!board.IsEqualApprox(map.get_cell_center(col, 2)))
            {
                _fail($"坐标口径：({col},2) 视口 {viewport} → 棋盘 {board}，应为 {map.get_cell_center(col, 2)}");
            }

            // 棋盘点换格（砸罐 `pot_at()` / 迷阵盘面 / 僵尸站位都走这条；传错会整体偏左一格多）
            if (map.cell_at_board(map.get_cell_center(col, 2)) != new Vector2I(col, 2))
            {
                _fail($"坐标口径：({col},2) 的棋盘格心换回格子错了");
            }
        }

        SeedBankWidget widget = null;

        foreach (var node in screen.FindChildren("*", "Control", true, false))
        {
            if (node is SeedBankWidget found)
            {
                widget = found;

                break;
            }
        }

        if (widget == null)
        {
            _fail("种植落格：找不到卡槽控件");

            return;
        }

        widget._on_packet_clicked(0);

        await _frames(3);

        var hand = screen.get_hand_system();

        Vector2 point = to_viewport(2, 2);

        Vector2 before = screen.GetViewport().GetMousePosition();

        Input.WarpMouse(point);

        await _frames(3);

        Input.ParseInputEvent(new InputEventMouseMotion { Position = point, GlobalPosition = point });

        foreach (bool pressed in new[] { true, false })
        {
            Input.ParseInputEvent(
                new InputEventMouseButton
                {
                    Position = point,
                    GlobalPosition = point,
                    ButtonIndex = MouseButton.Left,
                    Pressed = pressed,
                }
            );
        }

        await _frames(6);

        Input.WarpMouse(before);

        // 无头下这段开场有可能还挂着模态（手持系统关着输入），这时直接从同一条入口硬触发：
        // `_trigger()` 收的 `at` 与鼠标事件一样是**视口**坐标，被测的坐标换算一模一样。
        if (hand != null && hand.has_item())
        {
            hand._trigger(point);

            await _frames(6);
        }

        bool hit = manager.get_plant_at(2, 2) != null;

        // `get_plant_at(lane, col)`：右边那格是 (col 3, lane 2)
        bool right = manager.get_plant_at(2, 3) != null;

        Log.Info($"probe: mouse plant cell=(2,2) hit={hit} right={right}");

        if (!hit)
        {
            _fail("鼠标点 (2,2) 没把植物种在那格");
        }

        if (right)
        {
            _fail("鼠标种植物偏了一格：落到 (3,2) 去了");
        }
    }

    /// <summary>只把战斗场景装起来（不等开打：BP 会先卡在选卡界面）</summary>


    private async Task<BattleScreen> _instantiate_battle(string scene_id = "pvz:front_day")
    {
        var entry = new GodotDictionary
        {
            { "level", 0 },
            { "level_id", "pvp:duel" },
            { "display_name", "双人对战" },
            { "custom_level", true },
            { "scene_id", scene_id },
            { "flow_id", "pvz:normal" },
            { "wave_count", 1 },
        };

        if (!BattleLauncher.prepare(entry, true))
        {
            _fail("进关参数被拒");

            return null;
        }

        var packed = GD.Load<PackedScene>(BattleLauncher.BATTLE_SCENE_PATH);

        if (packed == null)
        {
            _fail("战斗场景取不到");

            return null;
        }

        var screen = packed.Instantiate<BattleScreen>();

        AddChild(screen);

        await _frames(3);

        return screen;
    }

    /// <summary>    /// 僵尸方的胜负线：每行一辆小推车（电视版对战口径）——    /// 第一次破防被车吃掉，同一行第二次破防才判负。


    /// </summary>


    private async Task _check_loss()
    {
        var screen = await _spawn_battle();

        if (screen == null)
        {
            return;
        }

        var flow = screen.get_battle_flow();

        var director = screen.FindChild("PvpDirector", true, false) as PvpDirector;

        if (director == null)
        {
            _fail("对战导演没挂上");

            return;
        }

        var manager = screen.get_battle_manager();

        // 直接把一只僵尸摆到房子门口，省得等它走完十列


        var first = manager.spawn_summoned_zombie(
            new StringName("pvz:normal"),
            2,
            new Vector2(24.0f, 0.0f),
            0
        );

        if (first == null)
        {
            _fail("房子门口放不下僵尸");

            return;
        }

        await _wait_until(() => !GodotObject.IsInstanceValid(first) || !first.is_alive(), 8.0f);

        Log.Info(
            $"probe: 第一只僵尸 alive={(GodotObject.IsInstanceValid(first) && first.is_alive())} "
                + $"phase={(flow != null ? flow.phase.ToString() : "?")}"
        );

        if (flow != null && flow.phase == BattleFlow.Phase.LOSE)
        {
            _fail("第一次破防就判负（小推车没摆上？）");

            return;
        }

        if (GodotObject.IsInstanceValid(first) && first.is_alive())
        {
            _fail("第一只僵尸没被小推车吃掉");

            return;
        }

        // 等车跑出这一段，再放第二只（不然会被同一辆车接着压掉）


        for (var i = 0; i < 40; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        var second = manager.spawn_summoned_zombie(
            new StringName("pvz:normal"),
            2,
            new Vector2(24.0f, 0.0f),
            0
        );

        if (second == null)
        {
            _fail("第二只僵尸放不下");

            return;
        }

        await _wait_until(() => flow != null && flow.phase == BattleFlow.Phase.LOSE, 12.0f);

        var phase = flow != null ? flow.phase.ToString() : "?";

        Log.Info(
            $"probe: lose phase={phase} finished={director.is_finished()} paused={GetTree().Paused}"
        );

        if (flow == null || flow.phase != BattleFlow.Phase.LOSE)
        {
            _fail("推车用掉之后僵尸走到房子没有判负");
        }

        if (!director.is_finished())
        {
            _fail("判负后导演没亮结果横幅");
        }
    }

    /// <summary>


    /// 对战气球（原版 `Zombie::ZombieInitialize()` 的 `case ZOMBIE_BALLOON: if (IsVSMode() &amp;&amp; IsOnBoard())`）：    /// `mAltitude = 0` 贴地飞 → 地面伤害也打得中；`mFlyingHealth = 370`（普通 20）；速度固定 0.3。


    /// 这里直接起两只：一只走 `PvpRules.apply_vs_zombie_balance()`（导演放下那一刻做的事），一只不动当对照。    /// </summary>    /// <summary>    /// 对战「新平衡」的植物本体三条（原作都带 `!msVSLegacyMode`）：    /// 投手命中口径 13 → 15（能打高空气球）、三重射手边路补偿、地刺穿透 30/15/10。    /// 走真实种植物（`spawn_plant_at` 会发 `plant_placed`），验的是导演那条接线。


    /// </summary>


    private void _check_plant_side(BattleManager manager)
    {
        if (manager == null)
        {
            _fail("拿不到战斗管理器，植物侧配平验不了");

            return;
        }

        var pult = manager.spawn_plant_at(new StringName("pvz:cabbage_pult"), 3, 1);

        var three = manager.spawn_plant_at(new StringName("pvz:threepeater"), 3, 2);

        var spike = manager.spawn_plant_at(new StringName("pvz:spikeweed"), 4, 1);

        if (pult == null || three == null || spike == null)
        {
            _fail("植物侧配平：三株测试植物种不下去");

            return;
        }

        int pult_flags = pult.behavior is PlantShooterComponent pult_shooter
            ? pult_shooter.get_damage_flags()
            : 0;

        bool three_edge =
            three.behavior is PlantShooterComponent three_shooter
            && three_shooter.edge_compensation;

        var pierce = spike.behavior is PlantSpikeComponent spike_comp
            ? spike_comp.pierce_damages
            : new Godot.Collections.Array<int>();

        Log.Info(
            $"probe: plant side pult_flags={pult_flags} three_edge={three_edge} "
                + $"pierce={(pierce.Count > 0 ? string.Join('/', pierce) : "-")}"
        );

        if ((pult_flags & DamageRangeFlags.FLYING) == 0)
        {
            _fail("对战投手应补上 DAMAGES_FLYING（15），能打高空气球");
        }

        if (!three_edge)
        {
            _fail("对战三重射手应开边路补偿");
        }

        if (
            pierce.Count != PvpRules.VS_SPIKE_PIERCE_DAMAGE.Length
            || pierce[0] != PvpRules.VS_SPIKE_PIERCE_DAMAGE[0]
            || pierce[pierce.Count - 1] != PvpRules.VS_SPIKE_PIERCE_DAMAGE[^1]
        )
        {
            _fail("对战地刺穿透表应为 30/15/10");
        }

        pult.QueueFree();

        three.QueueFree();

        spike.QueueFree();
    }

    private async Task _check_balloon(BattleManager manager)
    {
        if (manager == null)
        {
            _fail("拿不到战斗管理器，气球平衡验不了");

            return;
        }

        var tuned = manager.spawn_summoned_zombie(
            PvpRules.BALLOON_ID,
            0,
            new Vector2(760.0f, 0.0f),
            0
        );

        var plain = manager.spawn_summoned_zombie(
            PvpRules.BALLOON_ID,
            2,
            new Vector2(760.0f, 0.0f),
            0
        );

        if (tuned == null || plain == null || tuned.balloon == null || plain.balloon == null)
        {
            _fail("气球僵尸起不来");

            return;
        }

        Log.Info(
            $"probe: balloon plain flying={plain.is_flying()} hp={plain.balloon.get_flying_health()} "
                + $"ground_hit={plain.effected_by_damage(DamageRangeFlags.GROUND)}"
        );

        if (
            !plain.is_flying()
            || plain.balloon.get_flying_health() != 20
            || plain.effected_by_damage(DamageRangeFlags.GROUND)
        )
        {
            _fail("普通气球应是「25 px 飞行 + 20 飞血 + 只吃 FLYING」");
        }

        PvpRules.apply_vs_zombie_balance(tuned, PvpRules.BalanceMode.TvBalanced);

        var tuned_speed = tuned.walk != null ? tuned.walk.speed : -1.0f;

        Log.Info(
            $"probe: balloon vs flying={tuned.is_flying()} low={tuned.balloon.is_low_flight()} "
                + $"hp={tuned.balloon.get_flying_health()} speed={tuned_speed:0.##} "
                + $"ground_hit={tuned.effected_by_damage(DamageRangeFlags.GROUND)}"
        );

        if (!tuned.balloon.is_low_flight())
        {
            _fail("对战气球没切成贴地飞");
        }

        if (!tuned.is_flying())
        {
            _fail("对战气球还得是「飞」的（要飞过植物，只是高度 0）");
        }

        if (tuned.balloon.get_flying_health() != PvpRules.VS_BALLOON_FLYING_HEALTH)
        {
            _fail(
                $"对战气球飞行血应为 {PvpRules.VS_BALLOON_FLYING_HEALTH}，实际 {tuned.balloon.get_flying_health()}"
            );
        }

        if (tuned.walk == null || !Mathf.IsEqualApprox(tuned_speed, PvpRules.VS_BALLOON_SPEED))
        {
            _fail($"对战气球速度应为 {PvpRules.VS_BALLOON_SPEED}，实际 {tuned_speed:0.##}");
        }

        if (!tuned.effected_by_damage(DamageRangeFlags.GROUND))
        {
            _fail("贴地飞的气球应该吃地面伤害（豌豆能打）");
        }

        Log.Info(
            $"probe: balloon hover={tuned.balloon.is_vs_hover()} alt={tuned.balloon.get_altitude():0.#} "
                + $"plain_hover={plain.balloon.is_vs_hover()} defender_bite={tuned.defender_bite_bonus}"
        );

        if (!tuned.balloon.is_vs_hover() || tuned.balloon.get_altitude() > 0.01f)
        {
            _fail("对战气球应开着「越植物爬升」且初始高度 0");
        }

        if (plain.balloon.is_vs_hover())
        {
            _fail("普通气球不该开对战爬升档");
        }

        if (!tuned.defender_bite_bonus || plain.defender_bite_bonus)
        {
            _fail("新平衡下僵尸应开「啃防守卡翻倍」，普通档不该开");
        }

        // 高空（≥25）时地面伤害打不到：爬升段的口径，用反射不进来，改用组件口径直接问


        if (
            tuned.balloon.accepts_hit(DamageRangeFlags.GROUND) != true
            || !tuned.balloon.accepts_hit(DamageRangeFlags.FLYING)
        )
        {
            _fail("贴地档：地面 / 对空都该打得中");
        }

        // 越植物爬升：贴地飞靠到坚果身上要往上爬到 50 并停住（原版 `UpdateZombieFlyer()` 的 VS 分支）


        var nut = manager.spawn_plant_at(new StringName("pvz:wall_nut"), 3, 5);

        var riser = manager.spawn_summoned_zombie(
            PvpRules.BALLOON_ID,
            3,
            new Vector2(760.0f, 0.0f),
            0
        );

        if (nut == null || riser == null || riser.balloon == null)
        {
            _fail("爬升测试：坚果或气球起不来");
        }
        else
        {
            PvpRules.apply_vs_zombie_balance(riser, PvpRules.BalanceMode.TvBalanced);

            // 把气球贴到坚果左边、攻击框压进植物 10 px（重叠 30 px，≥ 20 才算够到）


            riser.Position = new Vector2(
                nut.get_collision_rect().Position.X + 10.0f - riser.get_attack_rect().Position.X,
                riser.Position.Y
            );

            await ToSignal(GetTree().CreateTimer(0.45), SceneTreeTimer.SignalName.Timeout);

            var lift = riser.balloon.get_altitude();

            var speed = riser.walk != null ? riser.walk.speed : -1.0f;

            Log.Info($"probe: balloon rise alt={lift:0.#} speed={speed:0.##}");

            if (!GodotObject.IsInstanceValid(riser))
            {
                _fail("爬升测试：气球提前没了");
            }
            else if (lift < 20.0f)
            {
                _fail($"贴着坚果该往上爬，实际高度 {lift:0.#}");
            }
            else if (speed > 1.0f)
            {
                _fail($"爬升期间速度应为 0，实际 {speed:0.##}");
            }

            if (GodotObject.IsInstanceValid(riser))
            {
                riser.QueueFree();
            }
        }

        // 高坚果直接扎爆（原版 `UpdateZombieFlyer()` 的 `SEED_TALLNUT` 分支 → `LandFlyer()`）


        var tall = manager.spawn_plant_at(new StringName("pvz:tall_nut"), 4, 5);

        var popper = manager.spawn_summoned_zombie(
            PvpRules.BALLOON_ID,
            4,
            new Vector2(760.0f, 0.0f),
            0
        );

        if (tall == null || popper == null || popper.balloon == null)
        {
            _fail("高坚果测试：植物或气球起不来");
        }
        else
        {
            PvpRules.apply_vs_zombie_balance(popper, PvpRules.BalanceMode.TvBalanced);

            popper.Position = new Vector2(
                tall.get_collision_rect().Position.X + 10.0f - popper.get_attack_rect().Position.X,
                popper.Position.Y
            );

            await ToSignal(GetTree().CreateTimer(0.15), SceneTreeTimer.SignalName.Timeout);

            var popped = popper.balloon.is_popping() || !popper.balloon.is_flying_phase();

            Log.Info($"probe: balloon tallnut popped={popped}");

            if (!popped)
            {
                _fail("撞上高坚果应该直接扎爆");
            }

            if (GodotObject.IsInstanceValid(popper))
            {
                popper.QueueFree();
            }
        }

        tuned.QueueFree();

        plain.QueueFree();
    }

    /// <summary>


    /// 电视版 VS 池里的两只扩展僵尸（PC 版没有的）：    ///   · 垃圾桶 `ZOMBIE_TRASHCAN`：普通僵尸 + 2200 点 `anim_screendoor` 槽位护盾，对战移速 ×0.2；    ///   · 爆炸小鬼 `ZOMBIE_SUPER_FAN_IMP`：小鬼本体，开着「啃够 11~16.5 秒自爆」（半径 40 清僵尸 + 打植物 301）。    ///    /// 期望值直接抄电视版源码（`Zombie.h:54-57`、`Zombie.cpp:10122`、`Zombie.cpp:10652-10674`、`Plant.cpp:2935/3078`）。


    /// </summary>


    private async Task _check_new_zombies(BattleManager manager)
    {
        if (manager == null)
        {
            _fail("拿不到战斗管理器，新僵尸验不了");

            return;
        }

        var can = manager.spawn_summoned_zombie(
            new StringName("pvp:trash_can"),
            1,
            new Vector2(760.0f, 0.0f),
            0
        );

        if (can == null)
        {
            _fail("垃圾桶僵尸起不来（ZombieData 里没登记？）");
        }
        else
        {
            var base_speed = can.walk != null ? can.walk.speed : -1.0f;

            var shield = can.get_shield_health();

            var metal = can.has_metal_item();

            PvpRules.apply_vs_zombie_balance(can, PvpRules.BalanceMode.TvBalanced);

            var slow = can.walk != null ? can.walk.speed : -1.0f;

            Log.Info(
                $"probe: trashcan shield={shield} metal={metal} speed {base_speed:0.##} -> {slow:0.##}"
            );

            if (shield != 2200)
            {
                _fail($"垃圾桶护盾应为 2200，实际 {shield}");
            }

            if (!metal)
            {
                _fail("垃圾桶该算「可被磁力菇吸走的金属件」");
            }

            if (
                base_speed <= 0.0f
                || Mathf.Abs(slow - base_speed * PvpRules.VS_TRASHCAN_SPEED_SCALE) > 0.02f
            )
            {
                _fail(
                    $"对战垃圾桶移速应为 {base_speed * PvpRules.VS_TRASHCAN_SPEED_SCALE:0.##}（×0.2），实际 {slow:0.##}"
                );
            }

            can.QueueFree();
        }

        // 小丑（玩偶匣）：对战新平衡下「空跑不炸」—— 倒计时走到底还得身边 90 px 内有植物才炸        // （`Zombie.cpp` 2896-2916）；旧表只在啃食时炸。非对战照旧「到点就炸」。


        var jack = manager.spawn_summoned_zombie(
            new StringName("pvz:jack_in_the_box"),
            0,
            new Vector2(900.0f, 0.0f),
            0
        );

        if (jack == null || jack.jackbox == null)
        {
            _fail("小丑僵尸起不来（ZombieData / 组件没登记？）");
        }
        else
        {
            PvpRules.apply_vs_zombie_balance(jack, PvpRules.BalanceMode.TvBalanced);

            // 空跑 60 秒（倒计时最长 ~22 秒）：身边没有植物压在 90 px 内就不该炸


            for (var i = 0; i < 600; i++)
            {
                jack.jackbox._Process(0.1);
            }

            Log.Info(
                $"probe: jackbox vs={jack.jackbox.is_vs_mode()} popping={jack.jackbox.is_popping()} "
                    + $"radius={ZombieJackboxComponent.PLANT_RADIUS}"
            );

            if (!jack.jackbox.is_vs_mode() || jack.jackbox.is_popping())
            {
                _fail("对战新平衡下空跑的小丑不该自爆（要身边 90 px 内有植物）");
            }

            if (!Mathf.IsEqualApprox(ZombieJackboxComponent.PLANT_RADIUS, 90.0f))
            {
                _fail("小丑的引爆判定半径应为 90");
            }

            jack.QueueFree();
        }

        var fan = manager.spawn_summoned_zombie(
            new StringName("pvp:super_fan_imp"),
            2,
            new Vector2(760.0f, 0.0f),
            0
        );

        var plain_imp = manager.spawn_summoned_zombie(
            new StringName("pvz:imp"),
            3,
            new Vector2(760.0f, 0.0f),
            0
        );

        if (fan == null || plain_imp == null || fan.imp == null || plain_imp.imp == null)
        {
            _fail("爆炸小鬼 / 小鬼起不来");

            return;
        }

        var fan_pop = PvpSuperFanImpComponent.of(fan);

        if (fan_pop == null)
        {
            _fail("爆炸小鬼出生后没挂上自爆组件（`battle.zombie_spawned` 监听）");

            return;
        }

        Log.Info($"probe: super_fan_imp armed_before={fan_pop.is_pop_armed()}");

        if (fan_pop.is_pop_armed())
        {
            _fail("爆炸小鬼没进对战前不该已经装好自爆");
        }

        PvpRules.apply_vs_zombie_balance(fan, PvpRules.BalanceMode.TvBalanced);

        Log.Info(
            $"probe: super_fan_imp armed={fan_pop.is_pop_armed()} "
                + $"damage={PvpSuperFanImpComponent.POP_DAMAGE} radius={PvpSuperFanImpComponent.POP_PLANT_RADIUS}"
        );

        if (!fan_pop.is_pop_armed())
        {
            _fail("对战爆炸小鬼应开自爆（`DoSpecial()` 的 SUPER_FAN_IMP 分支）");
        }

        if (
            PvpSuperFanImpComponent.POP_DAMAGE != 301
            || !Mathf.IsEqualApprox(PvpSuperFanImpComponent.POP_PLANT_RADIUS, 40.0f)
            || !Mathf.IsEqualApprox(PvpSuperFanImpComponent.POP_ZOMBIE_RADIUS, 40.0f)
        )
        {
            _fail("爆炸小鬼口径应为「打植物 301 / 植物半径 40 / 僵尸半径 40」");
        }

        fan.QueueFree();

        // 普通小鬼（`pvz:imp`）：对战里出生就装自灭 —— 11~16.5 秒倒计时，啃着植物归零 → 定格 0.20 秒 →
        // `DieNoLoot()`（不掉血、不掉战利品）。巨人扔出来的那只不走 `apply_vs_zombie_balance()`，靠同一路出生事件。
        var imp_pop = PvpImpPopComponent.of(plain_imp);

        if (imp_pop == null)
        {
            _fail("普通小鬼出生后没挂上自灭组件（`battle.zombie_spawned` 监听）");
        }
        else
        {
            if (PvpRules.vs_active && !imp_pop.is_pop_armed())
            {
                _fail("对战窗口里普通小鬼出生就该开自灭计时");
            }
            // 直接推表：倒计时归零 + 正在啃 → 定格 → 消失
            plain_imp.state = Zombie.State.EAT;
            imp_pop.arm(0, 0);
            imp_pop._advance(0.05f);
            bool popping = imp_pop.is_popping();
            imp_pop._advance(PvpImpPopComponent.POP_HOLD_SECONDS + 0.01f);
            bool gone = plain_imp.IsQueuedForDeletion();
            Log.Info($"probe: plain_imp vs_active={PvpRules.vs_active} popping={popping} gone={gone}");
            if (!popping)
            {
                _fail("普通小鬼啃食中倒计时归零应进 0.20 秒定格（`PHASE_IMP_POPPING`）");
            }
            if (!gone)
            {
                _fail("普通小鬼定格走完应自灭（`DieNoLoot()`）");
            }
        }

        plain_imp.QueueFree();

        // 杰克逊（电视版 `ZOMBIE_JACKSON`）：舞王的 VS 换皮 —— 电视版 `UpdateZombieJackson()`
        // 就是 `UpdateZombieDancer()` 的变体，所以本作直接在数据里打 `is_dancer`，
        // 复用核心 [ZombieDancerComponent]。这里验三件容易接歪的事：
        //   1. 起得来、组件挂上了（不是只有数据没有行为）；
        //   2. 血 500（`ZombieInitialize()` 的 `mBodyHealth = 500`）；
        //   3. 指天结束召唤出来的 4 只是核心 `pvz:backup_dancer`（电视版的 `ZOMBIE_BACKUP_JACKSON`
        //      用的就是同一份 `Zombie_backup` 动画与数据，没另登记影子僵尸）。
        var jackson = manager.spawn_summoned_zombie(
            new StringName("pvp:jackson"),
            4,
            new Vector2(760.0f, 0.0f),
            0
        );

        if (jackson == null || jackson.dancer == null)
        {
            _fail("杰克逊僵尸起不来（`pvp:jackson` 没登记 / `is_dancer` 没接上舞王组件？）");
        }
        else
        {
            // 直接推到「指天播完」这一拍：入场 3 秒太久，headless 里也不会自己跑完动画
            jackson.dancer._enter_point(false);

            jackson.dancer._on_point_finished();

            var backups = new List<Zombie>();

            for (var i = 0; i < 4; i++)
            {
                IZombieBattle slot = jackson.dancer.get_backup_slot(i);
                if (slot != null && GodotObject.IsInstanceValid(slot.get_host_node()) && slot is Zombie backup)
                {
                    backups.Add(backup);
                }
            }

            Log.Info(
                $"probe: jackson health={jackson.get_health()} backups={backups.Count} "
                    + $"ids=[{string.Join(",", backups.ConvertAll(z => z.definition?.id.ToString() ?? "?"))}]"
            );

            if (jackson.get_health() != 500)
            {
                _fail($"杰克逊血量应为 500（电视版 `mBodyHealth = 500`），实际 {jackson.get_health()}");
            }

            if (backups.Count == 0)
            {
                _fail("杰克逊指天结束后一只伴舞都没召唤出来");
            }

            foreach (Zombie backup in backups)
            {
                if (backup.definition == null || backup.definition.id != new StringName("pvz:backup_dancer"))
                {
                    _fail($"杰克逊的伴舞召成了 {backup.definition?.id}（应为 `pvz:backup_dancer`）");
                }
                backup.QueueFree();
            }

            jackson.QueueFree();
        }

        // 鸽子喂食者（电视版 `ZOMBIE_PIGEON_FEEDER`）：走近了撒面包召唤 4~5 只鸽子；
        // 鸽子自己一套「隐身 1 秒 → 进场 → 飞 → 落地啄 → 起飞」。这里验：
        //   1. 喂食者出生就挂了组件；
        //   2. `SummonPigeons()` 在 3 行 × 3 列里抽 4~5 只、不重位、不落水路；
        //   3. 鸽子起手是 WAITING（隐身 + 抬空 + 不许啃），1 秒后现身播 `enter`，之后 `fly` 循环；
        //   4. 飞行时受击框是 `air_zombie_rect`、`is_flying()` 为真（直线豌豆打不到）；
        //   5. 每口只咬 2 血（`GetBiteDamage()` 鸽子 0.5 倍）。
        var feeder = manager.spawn_summoned_zombie(
            new StringName("pvp:pigeon_feeder"),
            2,
            new Vector2(300.0f, 0.0f),
            0
        );

        if (feeder == null || PvpPigeonFeederComponent.of(feeder) == null)
        {
            _fail("鸽子喂食者起不来 / 出生没挂 PvpPigeonFeederComponent");
        }
        else
        {
            PvpPigeonFeederComponent feeder_component = PvpPigeonFeederComponent.of(feeder);
            feeder_component._summon_pigeons();

            var pigeons = new List<Zombie>();
            var slots = new List<string>();

            foreach (Node child in feeder.GetParent().GetChildren())
            {
                if (child is Zombie other && other.definition != null
                    && other.definition.id == new StringName("pvp:pigeon"))
                {
                    pigeons.Add(other);
                    slots.Add($"{other.lane}@{Mathf.RoundToInt(other.Position.X)}");
                }
            }

            Log.Info($"probe: pigeon feeder summoned={pigeons.Count} slots=[{string.Join(",", slots)}]");

            if (pigeons.Count < 4 || pigeons.Count > 5)
            {
                _fail($"喂食者应召 4~5 只鸽子，实际 {pigeons.Count}");
            }

            if (new HashSet<string>(slots).Count != slots.Count)
            {
                _fail($"鸽子召唤位置重了：[{string.Join(",", slots)}]");
            }

            if (pigeons.Count > 0)
            {
                Zombie pigeon = pigeons[0];
                PvpPigeonComponent pigeon_component = PvpPigeonComponent.of(pigeon);

                if (pigeon_component == null)
                {
                    _fail("召唤出来的鸽子没挂 PvpPigeonComponent");
                }
                else
                {
                    if (pigeon.Visible || !pigeon.is_flying() || pigeon.can_eat())
                    {
                        _fail("鸽子起手应是 WAITING：隐身 + 抬空 + 不许啃");
                    }

                    if (pigeon.definition.bite_damage != 2)
                    {
                        _fail($"鸽子每口应咬 2 血，实际 {pigeon.definition.bite_damage}");
                    }

                    // 1 秒等待 → 现身播 enter
                    pigeon_component._Process(1.2);

                    if (!pigeon.Visible)
                    {
                        _fail("鸽子过完 WAITING 还隐身");
                    }

                    if (pigeon.get_current_animation() != new StringName("Zombie_pigeon_enter"))
                    {
                        _fail($"鸽子进场应播 `Zombie_pigeon_enter`，实际 {pigeon.get_current_animation()}");
                    }

                    // 受击框的 y 口径：飞行时贴 `air_zombie_rect`（15），落地回 `zombie_rect`（75）
                    float air_y = pigeon.get_zombie_rect().Position.Y - pigeon.Position.Y;
                    pigeon.set_airborne(false);
                    float ground_y = pigeon.get_zombie_rect().Position.Y - pigeon.Position.Y;
                    pigeon.set_airborne(true);

                    if (!pigeon.is_flying() || !Mathf.IsEqualApprox(air_y, 15.0f)
                        || !Mathf.IsEqualApprox(ground_y, 75.0f))
                    {
                        _fail($"鸽子受击框应飞 15 / 落 75，实际 飞 {air_y} / 落 {ground_y}；is_flying={pigeon.is_flying()}");
                    }

                    // 进场播完（`Zombie_pigeon_enter` 有 3.67 秒）→ `fly` 循环
                    pigeon_component._Process(4.0);

                    if (pigeon.get_current_animation() != new StringName("Zombie_pigeon_fly"))
                    {
                        _fail($"鸽子进场后应循环 `Zombie_pigeon_fly`，实际 {pigeon.get_current_animation()}");
                    }

                    Log.Info($"probe: pigeon phase flying anim={pigeon.get_current_animation()} "
                        + $"flying={pigeon.is_flying()} rect={pigeon.get_zombie_rect()}");
                }
            }

            foreach (Zombie pigeon in pigeons)
            {
                pigeon.QueueFree();
            }

            feeder.QueueFree();
        }

        // 植物头（窝瓜 / 辣椒）：电视版这两只在 VS 下另有口径        //   · 窝瓜：本体半血及以下才碾压（`mBodyHealth <= mBodyMaxHealth / 2`）；        //   · 辣椒：出生改走 PRE_BURN 倒计时，到点还得「前方有目标」或「啃到有效植物」才炸。


        var squash = manager.spawn_summoned_zombie(
            new StringName("pvz:squash_head"),
            4,
            new Vector2(760.0f, 0.0f),
            0
        );

        var chili = manager.spawn_summoned_zombie(
            new StringName("pvz:jalapeno_head"),
            4,
            new Vector2(640.0f, 0.0f),
            0
        );

        if (squash == null || chili == null || squash.zombotany == null || chili.zombotany == null)
        {
            _fail("窝瓜头 / 辣椒头僵尸起不来");

            return;
        }

        if (squash.zombotany.vs_mode || chili.zombotany.vs_mode)
        {
            _fail("没进对战前植物头不该是对战口径");
        }

        PvpRules.apply_vs_zombie_balance(squash, PvpRules.BalanceMode.TvBalanced);

        PvpRules.apply_vs_zombie_balance(chili, PvpRules.BalanceMode.TvBalanced);

        var full_ok = squash.zombotany.squash_allowed();

        squash.take_body_damage(squash.get_health() / 2 + 1);

        var half_ok = squash.zombotany.squash_allowed();

        Log.Info(
            $"probe: zombotany vs squash_full={full_ok} squash_half={half_ok} "
                + $"chili_vs={chili.zombotany.vs_mode}"
        );

        if (!squash.zombotany.vs_mode || !chili.zombotany.vs_mode)
        {
            _fail("对战里窝瓜头 / 辣椒头都该切到 VS 口径");
        }

        if (full_ok)
        {
            _fail("对战窝瓜头满血不该能起跳（要半血及以下）");
        }

        if (!half_ok)
        {
            _fail("对战窝瓜头掉到半血及以下后应该能起跳");
        }

        squash.QueueFree();

        chili.QueueFree();

        // 旗帜僵尸：本体是冒险关早就有的那只（旗波领头），这轮补的是「对战卡」——        // 卡拿得到、价 / 冷却走电视版（新平衡 175 / 30s，旧表 300 / 30s），旗杆贴图在场上要显示。


        var registries = ModLoader.Instance != null ? ModLoader.Instance.registries : null;

        // 对战开局初始冷却（`SeedPacket::SetPacketType()` 的 VS 分支，仅新平衡）：
        // 原版 `mRefreshTime` 是 tick（100/s），1000 / 2000 / 3500 = 10 / 20 / 35 秒
        var cooldown_table = new (string Id, bool Night, float Seconds)[]
        {
            ("pvz:normal", false, 10.0f),
            ("pvz:puff_shroom", false, 10.0f),
            ("pvz:pumpkin", false, 0.0f),
            ("pvz:zomboni", false, 20.0f),
            ("pvz:catapult", false, 20.0f),
            ("pvz:cone", false, 35.0f),
            ("pvz:dolphin_rider", false, 35.0f),
            ("pvz:sun_shroom", true, 0.0f),
            ("pvz:sun_shroom", false, -1.0f),
            ("pvz:cherry_bomb", false, -1.0f),
        };

        foreach (var (id, night, seconds) in cooldown_table)
        {
            float got = PvpRules.vs_initial_cooldown(new StringName(id), night);
            if (!Mathf.IsEqualApprox(got, seconds))
            {
                _fail($"开局初始冷却 {id}（夜晚={night}）应为 {seconds}s，实际 {got}s");
            }
        }

        // 写进一组状态：普通 10 秒、路障 35 秒、没列的（樱桃）保持原样
        var cd_states = new List<SeedPacketState>();
        foreach (var id in new[] { "pvz:normal", "pvz:cone", "pvz:cherry_bomb" })
        {
            var def = registries != null ? CardRegistry.find(registries, id) : null;
            var state = new SeedPacketState();
            if (def == null || !state.setup(def))
            {
                _fail($"开局冷却探针拿不到卡 {id}");

                continue;
            }
            cd_states.Add(state);
        }

        if (cd_states.Count == 3)
        {
            PvpRules.apply_vs_initial_cooldowns(cd_states, false);
            Log.Info(
                $"probe: vs initial cooldown normal={cd_states[0].cooldown_left:0.#} "
                    + $"cone={cd_states[1].cooldown_left:0.#} cherry={cd_states[2].cooldown_left:0.#}"
            );
            if (
                !Mathf.IsEqualApprox(cd_states[0].cooldown_left, 10.0f)
                || !Mathf.IsEqualApprox(cd_states[1].cooldown_left, 35.0f)
                || cd_states[2].cooldown_left > 0.0f
            )
            {
                _fail("开局初始冷却写进状态后数值不对（普通 10 / 路障 35 / 没列的 0）");
            }
        }

        var flag_spec = PvpRules.make_zombie_spec(
            registries,
            new StringName("pvz:flag"),
            PvpRules.BalanceMode.TvBalanced
        );

        var flag_legacy = PvpRules.make_zombie_spec(
            registries,
            new StringName("pvz:flag"),
            PvpRules.BalanceMode.Legacy
        );

        Log.Info(
            $"probe: flag card new={(flag_spec != null ? $"{flag_spec.cost}/{flag_spec.cooldown:0.#}" : "null")} "
                + $"legacy={(flag_legacy != null ? $"{flag_legacy.cost}/{flag_legacy.cooldown:0.#}" : "null")}"
        );

        if (
            flag_spec == null
            || flag_spec.cost != 175
            || !Mathf.IsEqualApprox(flag_spec.cooldown, 30.0f)
        )
        {
            _fail("旗帜卡新平衡应为 175 脑 / 30 秒");
        }

        if (
            flag_legacy == null
            || flag_legacy.cost != 300
            || !Mathf.IsEqualApprox(flag_legacy.cooldown, 30.0f)
        )
        {
            _fail("旗帜卡旧表应为 300 脑 / 30 秒");
        }

        // 旗帜卡在电视版里不是「放一只」：`GamepadControls.cpp` 1316 放 `ZOMBIE_FLAG` 走的是


        // 「一大波僵尸」横幅 + `SOUND_HUGE_WAVE` + `Board::SpawnZombieWave()`，而 `Board::IsFlagWave()` 在 `GAMEMODE_MP_VS` 下恒
        // return true（Board.cpp 4302），所以放一次 = 出**一整波**：`min(points, 8)` 只普通 + 1 只旗帜 + `points × 2.5` 点数按权重买来的僵尸。


        var wave0 = PvpRules.build_flag_wave(0, registries);

        var wave12 = PvpRules.build_flag_wave(12, registries);

        var w0_plain = wave0.FindAll(id => id == PvpRules.NORMAL_ID).Count;

        var w12_plain = wave12.FindAll(id => id == PvpRules.NORMAL_ID).Count;

        var w0_flag = wave0.FindAll(id => id == PvpRules.FLAG_ID).Count;

        var w12_flag = wave12.FindAll(id => id == PvpRules.FLAG_ID).Count;

        Log.Info(
            $"probe: flag wave0 points={PvpRules.flag_wave_points(0)} size={wave0.Count} plain={w0_plain} "
                + $"wave12 points={PvpRules.flag_wave_points(12)} size={wave12.Count} plain={w12_plain}"
        );

        if (PvpRules.flag_wave_points(0) != 1 || PvpRules.flag_wave_points(12) != 5)
        {
            _fail("旗帜波点数应为 `aWave / 3 + 1`（第 0 波 1 点、第 12 波 5 点）");
        }

        if (w0_flag != 1 || w12_flag != 1)
        {
            _fail($"每波应恰好 1 只旗帜僵尸（第 0 波 {w0_flag}、第 12 波 {w12_flag}）");
        }

        if (
            w0_plain < Mathf.Min(PvpRules.flag_wave_points(0), PvpRules.VS_FLAG_PLAIN_MAX)
            || w12_plain < Mathf.Min(PvpRules.flag_wave_points(12), PvpRules.VS_FLAG_PLAIN_MAX)
        )
        {
            _fail(
                $"每波打底的普通僵尸不足 `min(points, 8)`（第 0 波 {w0_plain}、第 12 波 {w12_plain}）"
            );
        }

        if (
            wave0.Count <= Mathf.Min(PvpRules.flag_wave_points(0), PvpRules.VS_FLAG_PLAIN_MAX) + 1
            || wave12.Count
                <= Mathf.Min(PvpRules.flag_wave_points(12), PvpRules.VS_FLAG_PLAIN_MAX) + 1
        )
        {
            _fail("旗帜波没按点数买到额外僵尸（`points × 2.5` 的加权抽取没跑）");
        }

        foreach (var wave_id in wave0)
        {
            if (ZombieRegistry.find(registries, wave_id) == null)
            {
                _fail($"旗帜波里混进了没登记的僵尸（{wave_id}）");
            }
        }

        // 真按这一波放一遍：每只都从右缘进得来（`SpawnZombieWave()` 逐只 `AddZombie` 的走法）


        var wave_spawned = 0;

        foreach (var wave_id in wave0)
        {
            var member = manager.spawn_zombie(wave_id, 2, 0.0f, 0);

            if (member != null)
            {
                wave_spawned += 1;

                member.QueueFree();
            }
        }

        Log.Info($"probe: flag wave spawned={wave_spawned}/{wave0.Count}");

        if (wave_spawned != wave0.Count)
        {
            _fail($"旗帜波有僵尸放不下来（{wave_spawned}/{wave0.Count}）");
        }

        var flag = manager.spawn_summoned_zombie(
            new StringName("pvz:flag"),
            0,
            new Vector2(760.0f, 0.0f),
            0
        );

        if (flag == null)
        {
            _fail("旗帜僵尸放不下来");
        }
        else
        {
            // 旗杆贴图是动画上上去的（场景里两张 Sprite2D 是空图），等两帧才看得到


            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

            var hand = flag.FindChild("Zombie_flaghand", true, false) as Sprite2D;

            var animator = flag.animator as ZombieAnimator;

            var pole = flag.FindChild("Zombie_flagpole", true, false) as Node2D;

            var flag_sprite = pole != null ? pole.GetNodeOrNull<Sprite2D>("Zombie_flag") : null;

            var pole_sprite = pole != null ? pole.GetNodeOrNull<Sprite2D>("Zombie_flagpole") : null;

            var player = pole != null ? pole.GetNodeOrNull<AnimationPlayer>("AnimLib") : null;

            Log.Info(
                $"probe: flag speed={(flag.walk != null ? flag.walk.speed : -1.0f):0.##} "
                    + $"flaghand={(hand != null && hand.Visible)} pole={(pole != null)} "
                    + $"anim={(player != null ? player.CurrentAnimation.ToString() : "-")} "
                    + $"pole_tex={(pole_sprite != null && pole_sprite.Texture != null)} "
                    + $"flag_tex={(flag_sprite != null && flag_sprite.Texture != null)}"
            );

            if (hand != null && !hand.Visible)
            {
                _fail("旗帜僵尸的举旗手被遮住了（`shown` 里少了 `Zombie_flaghand`？）");
            }

            // 对战里放下来就得是「举旗前进」：杆挂在手上、ALL_ANIMS 在播、两张图都上好了


            if (animator == null || !animator.has_flag_pole() || pole == null)
            {
                _fail("对战里放下的旗帜僵尸没挂上旗杆（`_install_flag_pole()` 没走？）");
            }

            if (player == null || player.CurrentAnimation != "ALL_ANIMS" || !player.IsPlaying())
            {
                _fail("旗杆没在播 `ALL_ANIMS`（杆和旗面会是透明的）");
            }

            if (
                flag_sprite == null
                || flag_sprite.Texture == null
                || pole_sprite == null
                || pole_sprite.Texture == null
            )
            {
                _fail("旗杆 / 旗面没有贴图（`ALL_ANIMS` 没把图打到 Sprite2D 上）");
            }

            // 被打死要掉旗（原作 `PlayDeathAnim()` 先 `DropFlag()`）：杆当场脱手，尸体不举旗倒下


            flag.take_damage(DamageKeys.create(9999));

            Log.Info(
                $"probe: flag dead pole_after={(animator != null && animator.has_flag_pole())} "
                    + $"phase={(flag.is_alive() ? "alive" : "dead")}"
            );

            if (animator != null && animator.has_flag_pole())
            {
                _fail("旗帜僵尸死了旗杆还在手上（`DropFlag()` 没接上）");
            }

            flag.QueueFree();
        }
    }

    /// <summary>
    /// 夜晚场景整局起来一遍：地面确实切成夜、两边 150 起手、不落阳光。
    ///
    /// 白天那套在 `_check_battle()` 里验；这里只加夜晚独有的三条（`Board::InitLevel()` 623-625
    /// 的 `mSunMoney1 = mDeathMoney = 150` 与「夜晚不落阳光」）。
    /// </summary>
    private async Task _check_night_battle()
    {
        PvpSettings.scene = 1;

        var scene = PvpSettings.scene_id().ToString();

        var screen = await _spawn_battle(scene);

        if (screen == null)
        {
            PvpSettings.scene = 0;

            return;
        }

        var manager = screen.get_battle_manager();

        var director = screen.FindChild("PvpDirector", true, false) as PvpDirector;

        var bank = screen.get_seed_bank();

        var level = screen.get_battle_level() as PvpLevel;

        var night = manager != null && manager.is_night_stage();

        var sun = bank != null ? bank.sun : -1;

        var brains = director != null ? director.get_brains() : -1;

        Log.Info(
            $"probe: night battle scene={scene} night={night} sun={sun} brains={brains} "
                + $"sky={(level != null && level.drop_sky_sun)}"
        );

        if (!night)
        {
            _fail("夜晚场景的地图仍是白天（`BattleScenes.FRONT_NIGHT` 没生效）");
        }

        if (sun != PvpRules.START_SUN_NIGHT)
        {
            _fail($"夜晚植物方起手应为 {PvpRules.START_SUN_NIGHT}，实际 {sun}");
        }

        if (brains != PvpRules.START_BRAINS_NIGHT)
        {
            _fail($"夜晚僵尸方起手应为 {PvpRules.START_BRAINS_NIGHT}，实际 {brains}");
        }

        if (level != null && level.drop_sky_sun)
        {
            _fail("夜晚关卡还开着天降阳光");
        }

        screen.QueueFree();

        await _frames(4);

        PvpSettings.scene = 0;
    }

    /// <summary>
    /// 泳池场景整局起来一遍：6 行 / 中间两行是水、池子替推车、VS 水路全放开（除蹦极）、
    /// 助战垫子每轮往右长一格、墓碑不落水、普通僵尸进水池会切泳姿。
    /// </summary>
    private async Task _check_pool_battle(bool fog = false)
    {
        PvpSettings.scene = fog ? 3 : 2;

        var scene = PvpSettings.scene_id().ToString();

        var screen = await _spawn_battle(scene);

        if (screen == null)
        {
            PvpSettings.scene = 0;

            return;
        }

        var manager = screen.get_battle_manager();

        var director = screen.FindChild("PvpDirector", true, false) as PvpDirector;

        var map = manager != null ? manager.get_map() : null;

        if (manager == null || map == null || director == null)
        {
            _fail("泳池局没起全（管理器 / 地图 / 导演缺一个）");

            screen.QueueFree();

            await _frames(4);

            PvpSettings.scene = 0;

            return;
        }

        var pool_level_def = screen.get_battle_level() as PvpLevel;

        Log.Info(
            $"probe: {(fog ? "fog" : "pool")} battle rows={manager.get_row_count()} "
                + $"pool_rows={map.pool_rows.Count} pool={map.is_pool_stage()} night={map.is_night()} "
                + $"sun={screen.get_seed_bank()?.sun} brains={director.get_brains()} "
                + $"sky={(pool_level_def != null && pool_level_def.drop_sky_sun)}"
        );

        if (!map.is_pool_stage())
        {
            _fail("泳池场景的地图不是泳池（BACKYARD / FOG 没生效）");
        }

        if (map.is_night() != fog)
        {
            _fail($"雾夜场景的地图昼夜不对（night={map.is_night()}，期望 {fog}）");
        }

        if (manager.get_row_count() != 6 || map.pool_rows.Count != 2)
        {
            _fail($"泳池应是 6 行、其中 2 行水，实际 {manager.get_row_count()} 行 / {map.pool_rows.Count} 行水");
        }

        // VS 水路：除蹦极外全放开（含冒险里进不了水的橄榄球）
        if (!ZombieWaves.can_enter_pool(new StringName("pvz:football"))
            || !ZombieWaves.can_enter_pool(new StringName("pvz:newspaper"))
            || ZombieWaves.can_enter_pool(ZombieWaves.VS_POOL_EXCLUDED_ID))
        {
            _fail("VS 水路应为「除蹦极外全员可下水」");
        }

        // 开局：两条水行第 0~3 列各预铺一张睡莲（`CutScene::PlaceLawnItems()` 188-192）
        var water_row = map.pool_rows[0];

        var opening_pads = 0;

        for (var col = 0; col < PvpRules.OPENING_UNDER_PLANT_COLUMNS; col++)
        {
            var pad = manager.get_plant_at(water_row, col);
            if (pad != null && pad.is_lily_pad())
            {
                opening_pads++;
            }
        }

        // 助战垫子：开局占了 0~3，第一轮补第 4 列，第二轮补第 5 列
        var first = director.add_under_plants();

        var pad4 = manager.get_plant_at(water_row, 4);

        var second = director.add_under_plants();

        var pad5 = manager.get_plant_at(water_row, 5);

        Log.Info(
            $"probe: under plants opening={opening_pads} first={first} second={second} "
                + $"pad4={(pad4 != null && pad4.is_lily_pad())} pad5={(pad5 != null && pad5.is_lily_pad())}"
        );

        if (opening_pads != PvpRules.OPENING_UNDER_PLANT_COLUMNS)
        {
            _fail($"泳池开局应预铺 {PvpRules.OPENING_UNDER_PLANT_COLUMNS} 张睡莲，实际 {opening_pads}");
        }

        if (first <= 0 || pad4 == null || !pad4.is_lily_pad())
        {
            _fail("助战垫子第一轮没补到第 4 列（开局已占 0~3）");
        }

        if (second <= 0 || pad5 == null || !pad5.is_lily_pad())
        {
            _fail("助战垫子第二轮没补到第 5 列");
        }

        // 墓碑不落水：开局两座固定碑 + 场上所有碑都不该在水行
        foreach (var ward in director.get_grave_wards())
        {
            if (GodotObject.IsInstanceValid(ward) && map.is_pool_row(ward.lane))
            {
                _fail($"水行 {ward.lane} 上立了墓碑");
            }
        }

        // 普通僵尸进水池：切泳姿（`is_in_pool()`），也就是 `vs_pool_all` 真的传到组件里了
        var x = map.get_plant_anchor(7, water_row).X - 30.0f;

        var zombie = manager.spawn_summoned_zombie(new StringName("pvz:football"), water_row,
            new Vector2(x, 0.0f), 0);

        await _frames(8);

        Log.Info(
            $"probe: pool zombie={(zombie != null)} in_pool={(zombie != null && zombie.is_in_pool())}"
        );

        if (zombie == null)
        {
            _fail("橄榄球僵尸放不进水池行");
        }
        else
        {
            if (!zombie.is_in_pool())
            {
                _fail("橄榄球僵尸进了水池却没切泳姿（`ZombiePoolComponent` 还被冒险白名单挡着）");
            }

            zombie.QueueFree();
        }

        var expected_brains = PvpRules.starting_brains(PvpRules.BalanceMode.TvBalanced, fog);

        var expected_sun = fog ? PvpRules.START_SUN_NIGHT : PvpRules.START_SUN;

        if (director.get_brains() != expected_brains)
        {
            _fail($"{(fog ? "雾夜" : "泳池白天")}开局脑应为 {expected_brains}，实际 {director.get_brains()}");
        }

        if (screen.get_seed_bank() != null && screen.get_seed_bank().sun != expected_sun)
        {
            _fail($"{(fog ? "雾夜" : "泳池白天")}植物方起手应为 {expected_sun}，实际 {screen.get_seed_bank().sun}");
        }

        if (pool_level_def != null && pool_level_def.drop_sky_sun == fog)
        {
            _fail($"{(fog ? "雾夜不该天降阳光" : "泳池白天该照常天降阳光")}");
        }

        screen.QueueFree();

        await _frames(4);

        PvpSettings.scene = 0;
    }

    /// <summary>
    /// 屋顶场景整局起来一遍：5 行、第 0~3 列预铺花盆（`plant_flower_pot_columns(4)`）、
    /// 免费向日葵种在盆上、屋顶清洁车强开、助战花盆每轮把盆链往右长一格。
    /// </summary>
    private async Task _check_roof_battle()
    {
        PvpSettings.scene = 4;

        var scene = PvpSettings.scene_id().ToString();

        var screen = await _spawn_battle(scene);

        if (screen == null)
        {
            PvpSettings.scene = 0;

            return;
        }

        var manager = screen.get_battle_manager();

        var director = screen.FindChild("PvpDirector", true, false) as PvpDirector;

        var map = manager != null ? manager.get_map() : null;

        if (manager == null || map == null || director == null)
        {
            _fail("屋顶局没起全（管理器 / 地图 / 导演缺一个）");

            screen.QueueFree();

            await _frames(4);

            PvpSettings.scene = 0;

            return;
        }

        var pots = 0;

        for (var lane = 0; lane < manager.get_row_count(); lane++)
        {
            var pot = manager.get_plant_at(lane, PvpRules.OPENING_UNDER_PLANT_COLUMNS - 1);
            if (pot != null && pot.id == PvpRules.UNDER_PLANT_POT_ID)
            {
                pots++;
            }
        }

        var opening_sun = manager.get_plant_at(1, 0);

        Log.Info(
            $"probe: roof battle rows={manager.get_row_count()} roof={map.is_roof_stage()} needs_pot={map.needs_flower_pot()} "
                + $"pots={pots} sun_plant={(opening_sun != null ? opening_sun.id.ToString() : "null")} "
                + $"sun={screen.get_seed_bank()?.sun} brains={director.get_brains()}"
        );

        if (!map.is_roof_stage() || !map.needs_flower_pot())
        {
            _fail("屋顶场景的地图不是屋顶（ROOF 没生效）");
        }

        // 屋顶禁行：冰车 / 雪橇上不了坡道（BP 灰掉 + 放不下），橄榄球照常能上
        var roof_flags = new PvpDraftRules.StageFlags(false, true, false);

        if (ZombieWaves.can_walk_roof(PvpDraftRules.ZOMBONI_ID)
            || ZombieWaves.can_walk_roof(PvpDraftRules.BOBSLED_ID)
            || !ZombieWaves.can_walk_roof(new StringName("pvz:football")))
        {
            _fail("屋顶禁行表不对（冰车 / 雪橇应禁、橄榄球应放）");
        }

        if (!PvpDraftRules.not_allowed_to_pick(PvpDraftRules.ZOMBONI_ID, false, roof_flags)
            || !PvpDraftRules.not_allowed_to_pick(PvpDraftRules.BOBSLED_ID, false, roof_flags)
            || PvpDraftRules.not_allowed_to_pick(new StringName("pvz:football"), false, roof_flags))
        {
            _fail("屋顶 BP 应把冰车 / 雪橇灰掉、橄榄球照常可选");
        }

        if (manager.get_row_count() != 5)
        {
            _fail($"屋顶应是 5 行，实际 {manager.get_row_count()}");
        }

        if (pots != manager.get_row_count())
        {
            _fail($"屋顶开局应每行第 0~{PvpRules.OPENING_UNDER_PLANT_COLUMNS - 1} 列都有花盆，只有 {pots} 行有");
        }

        if (opening_sun == null || opening_sun.id != PvpRules.OPENING_PLANT_ID)
        {
            _fail("屋顶开局的免费向日葵没种上（花盆没先铺？）");
        }

        // 助战花盆：开局占 0~3，第一轮每行补第 4 列
        var added = director.add_under_plants();

        var row0_pot4 = manager.get_plant_at(0, 4);

        var row4_pot4 = manager.get_plant_at(4, 4);

        Log.Info(
            $"probe: roof under plants added={added} "
                + $"p0={(row0_pot4 != null ? row0_pot4.id.ToString() : "null")} "
                + $"p4={(row4_pot4 != null ? row4_pot4.id.ToString() : "null")}"
        );

        if (added != manager.get_row_count() || row0_pot4 == null || row0_pot4.id != PvpRules.UNDER_PLANT_POT_ID
            || row4_pot4 == null || row4_pot4.id != PvpRules.UNDER_PLANT_POT_ID)
        {
            _fail("助战花盆没给 5 行都补上第 4 列");
        }

        if (director.get_brains() != PvpRules.starting_brains(PvpRules.BalanceMode.TvBalanced)
            || (screen.get_seed_bank() != null && screen.get_seed_bank().sun != PvpRules.START_SUN))
        {
            _fail("屋顶白天开局应仍是 50 阳光 / 50 脑");
        }

        screen.QueueFree();

        await _frames(4);

        PvpSettings.scene = 0;
    }

    private async Task _check_battle()
    {
        var screen = await _spawn_battle();

        if (screen == null)
        {
            return;
        }

        var flow = screen.get_battle_flow();

        var director = screen.FindChild("PvpDirector", true, false) as PvpDirector;

        if (director == null)
        {
            _fail("对战导演没挂上");

            return;
        }

        var bar = screen.FindChild("PvpZombieBar", true, false);

        var cursor = screen.FindChild("PvpCellCursor", true, false);

        var bank = screen.get_seed_bank();

        Log.Info(
            $"probe: battle brains={director.get_brains()} graves={director.get_grave_count()} "
                + $"bar={(bar != null)} cursor={(cursor != null)} cards={(bank != null ? bank.get_count() : -1)}"
        );

        if (bar == null || cursor == null)
        {
            _fail("僵尸面板 / 格光标没建出来");
        }

        if (bank == null || bank.get_count() != 8)
        {
            _fail($"植物方卡槽应为 8 张，实际 {(bank != null ? bank.get_count() : -1)}");
        }

        var expected_graves = PvpRules.OPENING_GRAVES + PROBE_EXTRA_GRAVES;

        if (director.get_grave_count() != expected_graves)
        {
            _fail(
                $"开局墓碑应为 {expected_graves} 座（固定 {PvpRules.OPENING_GRAVES} + 额外 {PROBE_EXTRA_GRAVES}），实际 {director.get_grave_count()}"
            );
        }

        if (director.get_brains() != PvpRules.starting_brains(PvpRules.BalanceMode.TvBalanced))
        {
            _fail(
                $"开局大脑应为 {PvpRules.starting_brains(PvpRules.BalanceMode.TvBalanced)}，实际 {director.get_brains()}"
            );
        }

        if (director.get_flag_wave_count() != 0)
        {
            _fail($"开局不该有旗帜波（{director.get_flag_wave_count()}）");
        }

        // 本地（非无头）跑一遍时顺手存张图，方便肉眼看面板 / 靶子 / 光标的落位


        await _frames(6);

        // 阳光在这关一律自动收：导演第一帧把核心 AutoCollector 的 force_sun 打开

        var collector = screen.get_auto_collector();

        if (collector == null)
        {
            _fail("拿不到 AutoCollector");
        }
        else if (!collector.force_sun)
        {
            _fail("对战关没强制打开阳光自动收集（AutoCollector.force_sun）");
        }

        // 鼠标种植物落格（回归：点一格却种到右边那格）

        await _check_plant_cell(screen);

        // 1) 僵尸方：开局先把碑立上（50 脑只够一张卡，先修产脑的家底）


        var manager = screen.get_battle_manager();

        _check_plant_side(manager);

        await _check_balloon(manager);

        await _check_new_zombies(manager);

        var brains_before_grave = director.get_brains();

        var graves_before = director.get_grave_count();

        _press(Key.Enter);

        await _frames(4);

        Log.Info(
            $"probe: opening grave {graves_before} -> {director.get_grave_count()} brains={director.get_brains()}"
        );

        if (director.get_grave_count() != graves_before + 1)
        {
            _fail("回车没立起墓碑");
        }

        if (brains_before_grave - director.get_brains() != PvpRules.TV_GRAVE_COST)
        {
            _fail(
                $"立碑没扣 {PvpRules.TV_GRAVE_COST} 脑（{brains_before_grave} -> {director.get_brains()}）"
            );
        }

        // 2) 等这颗碑冒一颗脑（一颗 25，够买一只普通僵尸）


        await _wait_until(() => director.get_grave_brain_count() >= 1, 12.0f);

        Log.Info(
            $"probe: grave brains={director.get_grave_brain_count()} brains={director.get_brains()}"
        );

        if (director.get_grave_brain_count() < 1)
        {
            _fail("墓碑没产脑 / 脑子没入账");
        }

        // 3) 僵尸方：X 换到「普通僵尸」，右移一格回车放下


        var zombies_before = manager.get_zombies().Count;

        var brains_before_zombie = director.get_brains();

        _press(Key.X);

        await _frames(2);

        if (director.get_selected() != 1)
        {
            _fail($"Z / X 换卡没生效（selected={director.get_selected()}）");
        }

        _press(Key.Right);

        await _frames(2);

        // 开局初始冷却（新平衡）：普通僵尸 10 秒，这时候还没就绪 —— 先按到就绪再测「回车放僵尸」
        director.get_packet_state(director.get_selected())?.start_cooldown(0.0f);

        _press(Key.Enter);

        await _frames(4);

        var zombies_after = manager.get_zombies().Count;

        Log.Info(
            $"probe: place zombie {zombies_before} -> {zombies_after} brains={director.get_brains()} "
                + $"cell={director.get_cursor_cell()}"
        );

        if (zombies_after != zombies_before + 1)
        {
            _fail("回车没放下僵尸");
        }

        var cost = brains_before_zombie - director.get_brains();

        Log.Info($"probe: zombie cost={cost}");

        if (cost <= 0)
        {
            _fail($"放僵尸没扣大脑（{brains_before_zombie} -> {director.get_brains()}）");
        }

        // 4) 天降脑：白天每拍和天降阳光同一串拍子（首颗 4.25~7 秒后）


        await _wait_until(() => director.get_sky_brain_count() >= 1, 12.0f);

        Log.Info(
            $"probe: sky brains={director.get_sky_brain_count()} brains={director.get_brains()}"
        );

        if (director.get_sky_brain_count() < 1)
        {
            _fail("天降脑一颗都没掉（白天对战僵尸方应有天空资源）");
        }

        // 本地（非无头）跑的时候顺手存一张，方便肉眼看面板 / 靶子 / 光标的落位


        _save_layout_shot();

        await _check_grave_ward(screen, director);

        await _check_targets(screen, director);

        // 打掉一个靶子后再存一张：看面板下沿那排靶纸上有没有盖上叉（等两帧让画布重画）


        await _frames(3);

        _save_layout_shot("pvp_shot_target_x");

        await _check_sudden_death(screen, director);

        // 4) 再打掉 2 个（豌豆已经打穿 1 个）→ 3/3，植物方胜


        var need = PvpRules.TARGETS_TO_WIN - director.get_targets_killed();

        foreach (var target in director.get_targets())
        {
            if (need <= 0)
            {
                break;
            }

            if (!GodotObject.IsInstanceValid(target) || !target.is_alive())
            {
                continue;
            }

            target.die();

            need--;
        }

        Log.Info(
            $"probe: killed={director.get_targets_killed()}/{PvpRules.TARGETS_TO_WIN} "
                + $"alive={director.get_targets_alive()} finished={director.is_finished()} "
                + $"phase={(flow != null ? flow.phase.ToString() : "?")}"
        );

        if (!director.is_finished())
        {
            _fail("打穿 3 个靶子导演没判植物方胜");
        }

        if (director.get_targets_killed() != PvpRules.TARGETS_TO_WIN)
        {
            _fail(
                $"靶子击杀数应为 {PvpRules.TARGETS_TO_WIN}，实际 {director.get_targets_killed()}"
            );
        }

        if (director.get_targets_alive() > 5 - PvpRules.TARGETS_TO_WIN)
        {
            _fail(
                $"靶子应该只剩 {5 - PvpRules.TARGETS_TO_WIN} 个，实际 {director.get_targets_alive()}"
            );
        }

        // 判胜之后停两帧：看结算奖杯有没有升上来


        await _frames(30);

        _save_layout_shot("pvp_shot_win");
    }

    /// <summary>    /// 墓碑受击：电视版口径下墓碑 350 血、吃豌豆全额伤害，打空就塌（原作 `mVSGraveStoneHealth`）


    /// </summary>


    private async Task _check_grave_ward(BattleScreen screen, PvpDirector director)
    {
        var wards = director.get_grave_wards();

        Log.Info(
            $"probe: grave wards={wards.Count} hp={(wards.Count > 0 ? wards[0].get_max_health() : -1)}"
        );

        if (wards.Count == 0)
        {
            _fail("墓碑没有受击代理（350 血那条没接上）");

            return;
        }

        var ward = wards[0];

        if (ward.get_max_health() != PvpRules.GRAVE_HP)
        {
            _fail($"墓碑血量应为 {PvpRules.GRAVE_HP}，实际 {ward.get_max_health()}");
        }

        var graves_before = director.get_grave_count();

        for (var i = 0; i < 18 && ward.is_alive(); i++)
        {
            ward.take_damage(DamageKeys.create(20));
        }

        await _frames(6);

        Log.Info(
            $"probe: grave ward hp={ward.get_health()} alive={ward.is_alive()} "
                + $"graves {graves_before} -> {director.get_grave_count()}"
        );

        if (director.get_grave_count() >= graves_before)
        {
            _fail($"墓碑吃满 350 血还没塌（{graves_before} 座没变）");
        }

        await _check_fume_and_buster(screen, director);
    }

    /// <summary>


    /// 对战里两张跟墓碑打交道的小卡（原作都在 `Plant::DoRowAreaDamage()` / `UpdateGraveBuster()` 里


    /// 单独给 VS 开了支路）：    ///    ///   1. **大喷菇**会顺带喷本行前方 1~3 格里第一个可攻击的格子物件（墓碑 / 靶子）——    ///      `Plant.cpp` 2001-2021，本作等价物是 `IBulletTarget.GROUP` 里的 `PvpGraveWard`；    ///   2. **咬咬碑**在对战里不是「按格拆碑」，而是给碑 420 伤害（`Plant.cpp` 4615-4621），    ///      墓碑 350 血 → 一下打塌。


    /// </summary>


    private async Task _check_fume_and_buster(BattleScreen screen, PvpDirector director)
    {
        var manager = screen.get_battle_manager();

        PvpGraveWard ward = null;

        foreach (var item in director.get_grave_wards())
        {
            if (GodotObject.IsInstanceValid(item) && item.is_alive() && item.col > 0)
            {
                ward = item;

                break;
            }
        }

        if (ward == null)
        {
            Log.Info("probe: fume vs grave skipped（没有可站在碑左边的格子）");

            return;
        }

        var col = Mathf.Max(0, ward.col - 2);

        var fume = manager.spawn_plant_at(new StringName("pvz:fume_shroom"), ward.lane, col);

        if (fume?.behavior is not PlantShooterComponent shooter)
        {
            _fail("大喷菇种不下去，浓烟打碑验不了");

            return;
        }

        var hp_before = ward.get_health();

        shooter._fire_fume(fume.Position);

        await _frames(3);

        var hp_after = GodotObject.IsInstanceValid(ward) ? ward.get_health() : 0;

        Log.Info($"probe: fume vs grave hp {hp_before} -> {hp_after}（列差 {ward.col - col}）");

        if (hp_after >= hp_before)
        {
            _fail("大喷菇的浓烟没打到前方墓碑（原作 `DoRowAreaDamage()` 的 VS 分支）");
        }

        fume.QueueFree();

        // 咬咬碑：种在碑上，4 秒后那口 420 直接打塌 350 血的碑


        var buster = manager.spawn_plant_at(
            new StringName("pvz:grave_buster"),
            ward.lane,
            ward.col
        );

        if (buster == null)
        {
            _fail("咬咬碑种不下去，对战的 420 那口验不了");

            return;
        }

        await _wait_until(() => !GodotObject.IsInstanceValid(ward) || !ward.is_alive(), 8.0f);

        Log.Info(
            $"probe: grave buster alive={GodotObject.IsInstanceValid(ward) && ward.is_alive()} "
                + $"damage={PlantGraveBusterComponent.VS_GRAVE_BUSTER_DAMAGE:0} "
                + $"buster_cell=({buster.lane},{buster.col}) ward_cell=({ward.lane},{ward.col}) "
                + $"behavior={buster.behavior?.GetType().Name}"
        );

        if (GodotObject.IsInstanceValid(ward) && ward.is_alive())
        {
            _fail(
                $"咬咬碑 4 秒后没打塌墓碑（{PlantGraveBusterComponent.VS_GRAVE_BUSTER_DAMAGE:0} 伤害）"
            );
        }
    }

    /// <summary>    /// 靶子僵尸：每行一个、10 血、只有飞行物打得到（原作 `GRIDITEM_MP_TARGET_ZOMBIE`）


    /// </summary>


    private async Task _check_targets(BattleScreen screen, PvpDirector director)
    {
        var targets = director.get_targets();

        // 先把场上僵尸清掉：豌豆压靶那一步要保证「僵尸没挡住」才走得到靶子那条路


        foreach (var zombie in screen.get_battle_manager().get_zombies())
        {
            if (zombie != null && GodotObject.IsInstanceValid(zombie) && zombie.is_alive())
            {
                zombie.die();
            }
        }

        await _frames(4);

        Log.Info(
            $"probe: targets={director.get_targets_alive()} hp={(targets.Count > 0 ? targets[0].get_max_health() : -1)}"
        );

        if (director.get_targets_alive() != 5)
        {
            _fail($"靶子应该每行一个（5 个），实际 {director.get_targets_alive()}");

            return;
        }

        // 本行有墓碑时靶子收不到子弹（原作 `FindCollisionTarget()` 的墓碑挡靶）：先确认这条生效


        var blocked = 0;

        foreach (var item in targets)
        {
            if (GodotObject.IsInstanceValid(item) && item.is_blocked_by_grave())
            {
                blocked++;
            }
        }

        Log.Info($"probe: targets blocked by gravestone = {blocked}");

        if (blocked == 0 && director.get_grave_count() > 0)
        {
            _fail("场上有墓碑，却没有一行的靶子被挡住");
        }

        PvpTarget target = null;

        foreach (var item in targets)
        {
            if (GodotObject.IsInstanceValid(item) && item.is_alive() && !item.is_blocked_by_grave())
            {
                target = item;

                break;
            }
        }

        if (target == null)
        {
            _fail("每行的靶子都被墓碑挡着，没法验子弹");

            return;
        }

        if (!GodotObject.IsInstanceValid(target))
        {
            _fail("靶子节点无效");

            return;
        }

        if (target.get_max_health() != PvpRules.TARGET_HP)
        {
            _fail($"靶子血量应为 {PvpRules.TARGET_HP}，实际 {target.get_max_health()}");
        }

        // 一发静止的豌豆压在靶子身上：走 BulletCollision 的「僵尸没挡住 → 打靶子」那条路


        var battlefield = screen.get_battle_manager().get_battlefield();

        var pea = BulletRegistry.create(
            ModLoader.Instance.registries,
            new StringName("pvz:pea"),
            Entity.Faction.PLANT,
            null
        );

        if (pea == null || battlefield == null)
        {
            _fail("豌豆子弹造不出来");

            return;
        }

        pea.lane = target.lane;

        // 落点按靶子自己的子弹框（原作 `GetItemRect()`：格子中线起算的 54×97）算，
        // 别拿节点画点推 —— 画点在框左上方 26 / 54 px 那里。
        var aim = target.get_bullet_rect();

        pea.Position = new Vector2(aim.Position.X, aim.Position.Y + aim.Size.Y * 0.4f - 20.0f);

        battlefield.AddChild(pea);

        var hp_before = target.get_target_health();

        await _wait_until(() => target.get_target_health() < hp_before, 3.0f);

        Log.Info($"probe: pea hit target hp {hp_before} -> {target.get_target_health()}");

        if (target.get_target_health() != hp_before - PvpRules.TARGET_DAMAGE_PER_HIT)
        {
            _fail(
                $"一发豌豆应该只扣 {PvpRules.TARGET_DAMAGE_PER_HIT} 点（{hp_before} -> {target.get_target_health()}）"
            );
        }

        if (pea.is_alive())
        {
            _fail("豌豆打完靶子没有收场");
        }

        // 剩下 9 发：10 发打穿一个靶子


        for (var i = target.get_target_health(); i > 0; i--)
        {
            target.take_damage(DamageKeys.create(20));
        }

        Log.Info(
            $"probe: target hp={target.get_target_health()} alive={target.is_alive()} "
                + $"killed={director.get_targets_killed()}"
        );

        if (target.is_alive())
        {
            _fail("靶子打满 10 点还活着");
        }

        if (director.get_targets_killed() != 1)
        {
            _fail($"打穿一个靶子应该记 1 个，实际 {director.get_targets_killed()}");
        }
    }

    /// <summary>死斗（电视版固定 `gVSSuddenDeathMode == 1`）：产资源卡停用 + 冷却缩短 + 墓碑不能立</summary>


    private async Task _check_sudden_death(BattleScreen screen, PvpDirector director)
    {
        // 先清掉场上僵尸，免得它先进屋判负把死斗计时冻住


        var manager = screen.get_battle_manager();

        foreach (var zombie in manager.get_zombies())
        {
            if (zombie != null && GodotObject.IsInstanceValid(zombie) && zombie.is_alive())
            {
                zombie.die();
            }
        }

        await _wait_until(() => director.is_sudden_death(), PROBE_MATCH_SECONDS + 10.0f);

        Log.Info(
            $"probe: sudden={director.is_sudden_death()} sudden_seconds={director.get_sudden_seconds():0.0}"
        );

        if (!director.is_sudden_death())
        {
            _fail("死斗倒计时到了没进死斗");

            return;
        }

        _check_sudden_cooldown(screen, director);

        var graves_before = director.get_grave_count();

        _press(Key.Z);

        await _frames(2);

        _press(Key.Enter);

        await _frames(4);

        Log.Info($"probe: sudden grave {graves_before} -> {director.get_grave_count()}");

        if (director.get_grave_count() != graves_before)
        {
            _fail("死斗期间还能立碑");
        }
    }

    /// <summary>    /// 死斗冷却（原作 `Plant::GetRefreshTime` 的 `gVSSuddenDeathMode == 1` 段）：    /// 僵尸方路障 3s → 1s；植物方土豆雷 /2、坚果不缩、豌豆 /3。


    /// </summary>


    private void _check_sudden_cooldown(BattleScreen screen, PvpDirector director)
    {
        var cone = _card_index(director, "pvz:cone");

        if (cone >= 0)
        {
            var actual = director.preview_cooldown(cone);

            Log.Info($"probe: cone cooldown {actual:0.00}（期望 10.00）");

            if (Mathf.Abs(actual - 10.0f) > 0.01f)
            {
                _fail($"死斗路障冷却 {actual:0.00}，应为 10.00（30 秒 /3）");
            }
        }

        var bank = screen.get_seed_bank();

        if (bank == null || bank.cooldown_scale_selector == null)
        {
            _fail("死斗没挂植物卡冷却倍率");

            return;
        }

        var potato_scale = 0.0f;

        var wall_scale = 0.0f;

        var pea_scale = 0.0f;

        foreach (var packet in bank.packets)
        {
            if (packet?.card == null)
            {
                continue;
            }

            var id = packet.card.id.ToString();

            if (id == "pvz:potato_mine")
            {
                potato_scale = bank.cooldown_scale_selector(packet.card);
            }
            else if (id == "pvz:wall_nut")
            {
                wall_scale = bank.cooldown_scale_selector(packet.card);
            }
            else if (id == "pvz:peashooter")
            {
                pea_scale = bank.cooldown_scale_selector(packet.card);
            }
        }

        Log.Info(
            $"probe: plant scales 土豆雷={potato_scale:0.0} 坚果={wall_scale:0.0} 豌豆={pea_scale:0.0}"
        );

        if (
            Mathf.Abs(potato_scale - 2.0f) > 0.01f
            || Mathf.Abs(wall_scale - 1.0f) > 0.01f
            || Mathf.Abs(pea_scale - 3.0f) > 0.01f
        )
        {
            _fail("死斗植物卡冷却倍率不对（土豆雷应 /2、坚果不缩、豌豆 /3）");
        }
    }

    private static int _card_index(PvpDirector director, string key)
    {
        for (var index = 0; index < director.get_card_count(); index++)
        {
            if (director.get_card_key(index).ToString() == key)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// 非无头跑（本地肉眼看布局）时顺手存一张截图到 `user://<paramref name="name"/>.png`；
    /// headless 下没有渲染，直接跳过。
    /// </summary>
    private void _save_layout_shot(string name = "pvp_shot")
    {
        if (DisplayServer.GetName() == "headless")
        {
            return;
        }

        var image = GetViewport()?.GetTexture()?.GetImage();

        if (image == null)
        {
            Log.Warn($"probe: 截图 {name} 没取到（视口这一帧还没画出来）");

            return;
        }

        var path = ProjectSettings.GlobalizePath($"user://{name}.png");

        image.SavePng(path);

        Log.Info($"probe: shot {path}");
    }

    private void _press(Key key)
    {
        Input.ParseInputEvent(
            new InputEventKey
            {
                Keycode = key,
                PhysicalKeycode = key,
                Pressed = true,
            }
        );

        Input.ParseInputEvent(
            new InputEventKey
            {
                Keycode = key,
                PhysicalKeycode = key,
                Pressed = false,
            }
        );
    }

    private async Task _frames(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    /// <summary>    /// 按**真实时间**等条件（无头下帧率高得离谱，数帧等于没等；产脑 / 计时都是秒级的）


    /// </summary>


    private async Task<bool> _wait_until(System.Func<bool> condition, float timeout_seconds)
    {
        var start = Time.GetTicksMsec();

        var limit = (ulong)(timeout_seconds * 1000.0f);

        while (!condition())
        {
            if (Time.GetTicksMsec() - start > limit)
            {
                return false;
            }

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        return true;
    }

    private void _fail(string why)
    {
        _ok = false;

        Log.Error("probe: " + why);
    }
}
