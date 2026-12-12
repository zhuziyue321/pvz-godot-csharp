using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 一个用户档（原版 `PlayerInfo` 的精简版）
///
/// 分工：本类只持有「一个用户」的数据与派生判断；用户列表、当前用户、落盘
/// 全部归 `UserManager`。这样以后加关卡记录 / 商品 / 花圃时只动这里。
///
/// 当前只保留主菜单和后续存档会用到的基础字段。`from_dict()` 按可选字段读取，
/// 老档缺少新字段时走默认值，所以后续加字段不需要写迁移。
///
/// 移植自 `src/core/user/player_profile.gd`（`extends RefCounted` → `RefCounted`）。
/// </summary>
public partial class PlayerProfile : RefCounted
{
    /// <summary>原版 `PlayerInfo::AddCoins` 的上限</summary>
    public const int MAX_COINS = 99999;
    /// <summary>冒险模式总关数（5-10 = 50；口径在 `BattleLevels.LEVEL_COUNT`，这里只做常量别名）</summary>
    public const int MAX_LEVEL = BattleLevels.LEVEL_COUNT;
    /// <summary>一个大关 10 小关（口径在 `BattleLevels`，别在这里另写一份）</summary>
    public const int LEVELS_PER_AREA = BattleLevels.LEVELS_PER_AREA;
    /// <summary>
    /// 主菜单图鉴 / 商店 / 花园入口的解锁关口（原版 LawnApp::CanShowAlmanac / CanShowStore / CanShowZenGarden）：
    /// `level` 是「下一关序号」，所以 >=15 表示已通关 2-4、>=25 表示已通关 3-4、>=45 表示已通关 5-4。
    /// </summary>
    public const int ALMANAC_UNLOCK_LEVEL = 15;
    public const int SHOP_UNLOCK_LEVEL = 25;
    public const int GARDEN_UNLOCK_LEVEL = 45;
    /// <summary>
    /// 铲子解锁关口（原版 `CutScene` 里 `mPlayerLevelRef > 4 || mBoard->mLevel > 4` 才画铲子）：
    /// 通关 1-4（`level` 变成 5）之后才有这把铲子；1-5 的铲子教学正好接上。
    /// </summary>
    public const int SHOVEL_UNLOCK_LEVEL = 4;
    /// <summary>出战卡槽：初始 6 格，买满 4 档扩充到 10 格（原版 `StoreScreen::GetItemCost` 的 4 档）</summary>
    public const int BASE_CARD_SLOT_NUM = 6;
    public const int MAX_CARD_SLOT_NUM = 10;
    /// <summary>
    /// 每一档扩充的价格（原版内部币值 = 1/10 美元；显示走 `BattleHud.format_money()` ×10
    /// → $750 / $5,000 / $20,000 / $80,000）。源版是 `Array[int]`，C# 用 `int[]`，长度看 `.Length`。
    /// </summary>
    public static readonly int[] CARD_SLOT_UPGRADE_PRICES = { 75, 500, 2000, 8000 };
    /// <summary>玩家连续拒绝戴夫推销的上限（原版 `mDidntPurchasePacketUpgrade < 2` 才继续推销）</summary>
    public const int MAX_CARD_SLOT_DECLINES = 2;

    /// <summary>泳池清洁车价格（原版 `StoreScreen::GetItemCost(STORE_ITEM_POOL_CLEANER)` = 100 内部币 → $1,000）</summary>
    public const int POOL_CLEANER_PRICE = 100;
    /// <summary>屋顶清洁车价格（原版 `STORE_ITEM_ROOF_CLEANER` = 300 内部币 → $3,000）</summary>
    public const int ROOF_CLEANER_PRICE = 300;
    /// <summary>钉耙价格（原版 `STORE_ITEM_RAKE` = 20 内部币 → $200）与一次购买给的把数（原版写死 3）</summary>
    public const int RAKE_PRICE = 20;
    public const int RAKE_STOCK = 3;
    /// <summary>坚果愈合术价格（原版 `StoreScreen::GetItemCost(STORE_ITEM_FIRSTAID)` = 200 内部币 → $2,000）</summary>
    public const int FIRST_AID_PRICE = 200;
    /// <summary>植物升级（紫卡）价格：原版 `StoreScreen::GetItemCost()`，内部币 ×10 = 美元</summary>
    public static readonly GodotDictionary PLANT_UPGRADE_PRICES = new()
    {
        { (Variant)"pvz:gatling_pea", (Variant)500 },
        { (Variant)"pvz:twin_sunflower", (Variant)500 },
        { (Variant)"pvz:gloom_shroom", (Variant)750 },
        { (Variant)"pvz:cattail", (Variant)1000 },
        { (Variant)"pvz:winter_melon", (Variant)1000 },
        { (Variant)"pvz:gold_magnet", (Variant)300 },
        { (Variant)"pvz:spike_rock", (Variant)750 },
        { (Variant)"pvz:cob_cannon", (Variant)2000 },
        { (Variant)"pvz:imitater", (Variant)3000 },
    };

    public int id = 0;
    public string name = "";
    /// <summary>下一关序号（1 = 1-1，50 = 5-10；通关 5-10 后回到 1 并累加周目）</summary>
    public int level = 1;
    public int coins = 0;
    /// <summary>卡槽扩充买过几档（0~4；6 + 本值 = 出战格数，见 `get_card_slot_num()`）</summary>
    public int card_slot_upgrades = 0;
    /// <summary>玩家拒绝戴夫推销的累计次数（原版 `mDidntPurchasePacketUpgrade`；到 2 就不再推销）</summary>
    public int card_slot_declines = 0;
    /// <summary>泳池清洁车（原版 `STORE_ITEM_POOL_CLEANER`）：买过之后泳池行的推车换成会吸僵尸的清洁车</summary>
    public bool pool_cleaner = false;
    /// <summary>屋顶清洁车（原版 `STORE_ITEM_ROOF_CLEANER`）：买过之后屋顶关才有车（每行一辆 `RoofCleaner`）</summary>
    public bool roof_cleaner = false;
    /// <summary>钉耙库存（原版 `mPurchases[STORE_ITEM_RAKE]`）：一次买 3 把，每关开始摆一把扣 1</summary>
    public int rake_stock = 0;
    /// <summary>
    /// 坚果愈合术（原版 `STORE_ITEM_FIRSTAID`）：买过之后可以把同种坚果 / 高坚果 / 南瓜头
    /// 再种到已经裂开的自己头上，旧株退场、新株满血顶上（判定在 `BattleManager`，见 `模块/商店.md`）
    /// </summary>
    public bool wall_nut_first_aid = false;
    /// <summary>已买过的植物升级（紫卡）id，存字符串（JSON 键 / 值只能是字符串）；原版 `mPurchases[...] > 0`</summary>
    public GodotArray upgrade_plants = new();
    /// <summary>已通关冒险模式周目数</summary>
    public int finished_adventure = 0;
    /// <summary>三个模式的解锁标记：原版由关卡里的「礼物」掉落设置，不是只看 level</summary>
    public bool has_unlocked_minigames = false;
    public bool has_unlocked_puzzle_mode = false;
    public bool has_unlocked_survival_mode = false;
    /// <summary>
    /// 选关界面的通关记录：`{ "关卡下标": 最高记录 }`，键存字符串（JSON 的键只能是字符串）。
    /// 原版是 `mChallengeRecords[NUM_GAME_MODES]`，>=1 表示通关过；生存 / 无尽模式里存的是最高波数。
    /// </summary>
    public GodotDictionary challenge_records = new();
    /// <summary>
    /// 「刚解锁了新关卡」标记（原版 `mHasNewMiniGame / mHasNewScaryPotter / mHasNewIZombie / mHasNewSurvival`）：
    /// 关卡首次通关时置位，选关界面进页读一次、清掉，用来播「锁头抖动 → 开锁」动画。
    /// 关卡结算还没接这段，现阶段只能手改个人档 `users/&lt;id&gt;/profile.json` 验证。
    /// </summary>
    public bool has_new_minigame = false;
    public bool has_new_scary_potter = false;
    public bool has_new_izombie = false;
    public bool has_new_survival = false;
    /// <summary>成就墙的达成标记：下标 = 原版 `AchievementId`，长度不足时按未达成算</summary>
    public GodotArray earned_achievements = new();
    /// <summary>
    /// 已经击败过的僵尸 id（原版全局 `gZombieDefeated[]`，只活一个进程；这里落盘，图鉴用来
    /// 判断「首次出现的关卡当关」里那只只能靠刷怪出现的僵尸要不要显示条目）
    /// </summary>
    public GodotArray defeated_zombies = new();
    /// <summary>
    /// 创造模式（调试用，原版没有这个开关）：打开后所有解锁判断直接放行，用来跳进度测内容。
    /// 只影响派生判断，不改 `level / completed / *_records` 这些真实进度，关掉即回到原样。
    /// </summary>
    public bool creator_mode = false;
    /// <summary>
    /// 上一场开战时选定的卡组（选卡界面「用上次的卡」按钮用）：每项 `{id, imitater_target}`。
    /// 存 id 而不是下标 / 对象：换关卡后候选表不同，按 id 重新在候选里找；模仿者复制卡的 id
    /// 都是 `pvz:imitater`，要靠 `imitater_target` 才知道它模仿的是哪一株。
    /// </summary>
    public GodotArray last_seed_cards = new();

    /// <summary>序列化成用户档的 JSON 对象（字段名就是落盘字段名，顺序与原版一致）</summary>
    public GodotDictionary to_dict()
    {
        return new GodotDictionary
        {
            { (Variant)"id", (Variant)id },
            { (Variant)"name", (Variant)name },
            { (Variant)"level", (Variant)level },
            { (Variant)"coins", (Variant)coins },
            { (Variant)"card_slot_upgrades", (Variant)card_slot_upgrades },
            { (Variant)"card_slot_declines", (Variant)card_slot_declines },
            { (Variant)"pool_cleaner", (Variant)pool_cleaner },
            { (Variant)"roof_cleaner", (Variant)roof_cleaner },
            { (Variant)"rake_stock", (Variant)rake_stock },
            { (Variant)"wall_nut_first_aid", (Variant)wall_nut_first_aid },
            { (Variant)"upgrade_plants", (Variant)upgrade_plants.Duplicate() },
            { (Variant)"finished_adventure", (Variant)finished_adventure },
            { (Variant)"has_unlocked_minigames", (Variant)has_unlocked_minigames },
            { (Variant)"has_unlocked_puzzle_mode", (Variant)has_unlocked_puzzle_mode },
            { (Variant)"has_unlocked_survival_mode", (Variant)has_unlocked_survival_mode },
            { (Variant)"challenge_records", (Variant)challenge_records.Duplicate() },
            { (Variant)"has_new_minigame", (Variant)has_new_minigame },
            { (Variant)"has_new_scary_potter", (Variant)has_new_scary_potter },
            { (Variant)"has_new_izombie", (Variant)has_new_izombie },
            { (Variant)"has_new_survival", (Variant)has_new_survival },
            { (Variant)"earned_achievements", (Variant)earned_achievements.Duplicate() },
            { (Variant)"defeated_zombies", (Variant)defeated_zombies.Duplicate() },
            { (Variant)"creator_mode", (Variant)creator_mode },
            { (Variant)"last_seed_cards", (Variant)last_seed_cards.Duplicate() },
        };
    }

    /// <summary>从 JSON 对象还原；缺字段 / 类型不对时一律回默认值</summary>
    public static PlayerProfile from_dict(GodotDictionary data)
    {
        var profile = new PlayerProfile();
        profile.id = Math.Max(gd_int(data.GetValueOrDefault("id", 0)), 0);
        profile.name = gd_string(data.GetValueOrDefault("name", ""));
        profile.level = Math.Clamp(gd_int(data.GetValueOrDefault("level", 1)), 1, MAX_LEVEL);
        profile.coins = Math.Clamp(gd_int(data.GetValueOrDefault("coins", 0)), 0, MAX_COINS);
        profile.card_slot_upgrades = Math.Clamp(
            gd_int(data.GetValueOrDefault("card_slot_upgrades", 0)), 0, CARD_SLOT_UPGRADE_PRICES.Length);
        profile.card_slot_declines = Math.Clamp(gd_int(data.GetValueOrDefault("card_slot_declines", 0)), 0, 99);
        profile.pool_cleaner = gd_bool(data.GetValueOrDefault("pool_cleaner", false));
        profile.roof_cleaner = gd_bool(data.GetValueOrDefault("roof_cleaner", false));
        profile.rake_stock = Math.Clamp(gd_int(data.GetValueOrDefault("rake_stock", 0)), 0, RAKE_STOCK);
        profile.wall_nut_first_aid = gd_bool(data.GetValueOrDefault("wall_nut_first_aid", false));
        var raw_upgrades = data.GetValueOrDefault("upgrade_plants", new GodotArray());
        if (raw_upgrades.VariantType == Variant.Type.Array)
        {
            profile.upgrade_plants = raw_upgrades.AsGodotArray().Duplicate();
        }
        profile.finished_adventure = Math.Max(gd_int(data.GetValueOrDefault("finished_adventure", 0)), 0);
        profile.has_unlocked_minigames = gd_bool(data.GetValueOrDefault("has_unlocked_minigames", false));
        profile.has_unlocked_puzzle_mode = gd_bool(data.GetValueOrDefault("has_unlocked_puzzle_mode", false));
        profile.has_unlocked_survival_mode = gd_bool(data.GetValueOrDefault("has_unlocked_survival_mode", false));
        profile.challenge_records = _read_records(data.GetValueOrDefault("challenge_records", new GodotDictionary()));
        profile.has_new_minigame = gd_bool(data.GetValueOrDefault("has_new_minigame", false));
        profile.has_new_scary_potter = gd_bool(data.GetValueOrDefault("has_new_scary_potter", false));
        profile.has_new_izombie = gd_bool(data.GetValueOrDefault("has_new_izombie", false));
        profile.has_new_survival = gd_bool(data.GetValueOrDefault("has_new_survival", false));
        profile.earned_achievements = _read_achievements(data.GetValueOrDefault("earned_achievements", new GodotArray()));
        var raw_defeated = data.GetValueOrDefault("defeated_zombies", new GodotArray());
        if (raw_defeated.VariantType == Variant.Type.Array)
        {
            profile.defeated_zombies = raw_defeated.AsGodotArray().Duplicate();
        }
        profile.creator_mode = gd_bool(data.GetValueOrDefault("creator_mode", false));
        var raw_last_cards = data.GetValueOrDefault("last_seed_cards", new GodotArray());
        if (raw_last_cards.VariantType == Variant.Type.Array)
        {
            profile.last_seed_cards = raw_last_cards.AsGodotArray().Duplicate();
        }
        return profile;
    }

    /// <summary>加金币（原版 `AddCoins`：夹在 0~99999）</summary>
    public void add_coins(int amount)
    {
        coins = Math.Clamp(coins + amount, 0, MAX_COINS);
    }

    /// <summary>当前出战卡槽格数（原版 `Board::GetNumSeedsInBank()` 的上限那一半）</summary>
    public int get_card_slot_num()
    {
        return Math.Min(BASE_CARD_SLOT_NUM + card_slot_upgrades, MAX_CARD_SLOT_NUM);
    }

    /// <summary>下一档卡槽扩充的价格（内部币值）；已买满返回 -1</summary>
    public int get_card_slot_upgrade_price()
    {
        if (is_card_slot_upgrade_max())
        {
            return -1;
        }
        return CARD_SLOT_UPGRADE_PRICES[card_slot_upgrades];
    }

    /// <summary>卡槽是否已经买满（10 格）</summary>
    public bool is_card_slot_upgrade_max()
    {
        return card_slot_upgrades >= CARD_SLOT_UPGRADE_PRICES.Length;
    }

    /// <summary>记一档卡槽扩充（不动钱；扣费由调用方做）。已满返回 false</summary>
    public bool add_card_slot_upgrade()
    {
        if (is_card_slot_upgrade_max())
        {
            return false;
        }
        card_slot_upgrades += 1;
        return true;
    }

    /// <summary>有没有买过泳池清洁车（创造模式不白送，留出「没买」和「买了」两种状态可测）</summary>
    public bool owns_pool_cleaner()
    {
        return pool_cleaner;
    }

    /// <summary>记下泳池清洁车（不动钱；扣费由调用方做）。已经有了返回 false</summary>
    public bool grant_pool_cleaner()
    {
        if (pool_cleaner)
        {
            return false;
        }
        pool_cleaner = true;
        return true;
    }

    /// <summary>有没有买过屋顶清洁车（没买过时屋顶关一辆推车都不摆，原版 `Board::InitLawnMowers()`）</summary>
    public bool owns_roof_cleaner()
    {
        return roof_cleaner;
    }

    /// <summary>记下屋顶清洁车（不动钱；扣费由调用方做）。已经有了返回 false</summary>
    public bool grant_roof_cleaner()
    {
        if (roof_cleaner)
        {
            return false;
        }
        roof_cleaner = true;
        return true;
    }

    /// <summary>还有没有钉耙可用（每关开始消耗一把）</summary>
    public bool has_rake()
    {
        return rake_stock > 0;
    }

    /// <summary>
    /// 买钉耙：原版 `PurchaseItem(STORE_ITEM_RAKE)` 直接写 3，不与旧库存相加。
    /// 不动钱；扣费由调用方做。已有库存时返回 false（商店同时也显示售罄）。
    /// </summary>
    public bool grant_rake()
    {
        if (rake_stock >= RAKE_STOCK)
        {
            return false;
        }
        rake_stock = RAKE_STOCK;
        return true;
    }

    /// <summary>有没有买过坚果愈合术</summary>
    public bool owns_wall_nut_first_aid()
    {
        return wall_nut_first_aid;
    }

    /// <summary>记下坚果愈合术（不动钱；扣费由调用方做）。已经买过返回 false</summary>
    public bool grant_wall_nut_first_aid()
    {
        if (wall_nut_first_aid)
        {
            return false;
        }
        wall_nut_first_aid = true;
        return true;
    }

    /// <summary>消耗一把钉耙（每关摆出来时调；没库存返回 false）</summary>
    public bool consume_rake()
    {
        if (rake_stock <= 0)
        {
            return false;
        }
        rake_stock -= 1;
        return true;
    }

    /// <summary>有没有买过某张植物升级（紫卡）</summary>
    public bool owns_upgrade_plant(StringName plant_id)
    {
        return upgrade_plants.Contains(plant_id.ToString());
    }

    /// <summary>记下植物升级（不动钱；扣费由调用方做）。已经有了返回 false</summary>
    public bool grant_upgrade_plant(StringName plant_id)
    {
        if (owns_upgrade_plant(plant_id))
        {
            return false;
        }
        upgrade_plants.Add(plant_id.ToString());
        return true;
    }

    /// <summary>某张紫卡的原版售价（内部币）；没登记返回 -1</summary>
    public int get_plant_upgrade_price(StringName plant_id)
    {
        return gd_int(PLANT_UPGRADE_PRICES.GetValueOrDefault(plant_id.ToString(), -1));
    }

    /// <summary>某个选关记录的当前值（没有记录 = 0 = 没通关过）</summary>
    public int get_challenge_record(int challenge_index)
    {
        return Math.Max(gd_int(challenge_records.GetValueOrDefault(challenge_index.ToString(), 0)), 0);
    }

    /// <summary>写一条选关记录（只在破纪录时写；调用方负责落盘）</summary>
    public void set_challenge_record(int challenge_index, int record)
    {
        if (record <= get_challenge_record(challenge_index))
        {
            return;
        }
        challenge_records[challenge_index.ToString()] = record;
    }

    /// <summary>某个成就是否已达成（创造模式下全部算达成）</summary>
    public bool has_achievement(int index)
    {
        if (creator_mode)
        {
            return true;
        }
        if (index < 0 || index >= earned_achievements.Count)
        {
            return false;
        }
        return gd_bool(earned_achievements[index]);
    }

    /// <summary>记一个成就（幂等）</summary>
    public void give_achievement(int index)
    {
        // GDScript 的负下标会打到末位（`earned_achievements[-1]`），这里直接忽略非法下标，避免越界抛异常。
        if (index < 0)
        {
            return;
        }
        while (earned_achievements.Count <= index)
        {
            earned_achievements.Add(false);
        }
        earned_achievements[index] = true;
    }

    /// <summary>记一只被击败的僵尸（幂等；原版 `AlmanacPlayerDefeatedZombie()`）</summary>
    public void mark_zombie_defeated(StringName zombie_id)
    {
        var text = zombie_id.ToString();
        if (string.IsNullOrEmpty(text) || defeated_zombies.Contains(text))
        {
            return;
        }
        defeated_zombies.Add(text);
    }

    /// <summary>有没有击败过这只僵尸（图鉴里「首次出现的当关」判据）</summary>
    public bool has_defeated_zombie(StringName zombie_id)
    {
        return defeated_zombies.Contains(zombie_id.ToString());
    }

    /// <summary>
    /// 某个冒险关卡序号下已经拿到的普通植物数（原版 `LawnApp::GetAwardSeedForLevel()` 的折算）
    ///
    /// `level` 是「下一关序号」：通关 1-1 后 level=2 → 拿到 2 株（豌豆 + 向日葵）；
    /// 每大关第 5 关的奖励是紫卡、第 10 关是强化卡，所以那两关的数要减掉
    /// （原版这两关不发普通种子）。`total` 是普通种子总数（49，不含花园幼苗）。
    /// </summary>
    public static int plant_count_for_level(int level, int total)
    {
        if (level <= 0)
        {
            return total;
        }
        var area = BattleLevels.area_of(level);
        var sub = BattleLevels.sub_of(level);
        var count = (area - 1) * 8 + sub;
        if (sub >= 10)
        {
            count -= 2;
        }
        else if (sub >= 5)
        {
            count -= 1;
        }
        // 等价 clampi(count, 1, total)：写成 min(max()) 而不是 Math.Clamp，min > max（total <= 0）时保底不抛异常
        return Math.Min(Math.Max(count, 1), total);
    }

    /// <summary>存档里的记录表 → 只保留「键能转成整数、值 >= 0」的项，脏数据直接丢</summary>
    private static GodotDictionary _read_records(Variant raw)
    {
        var result = new GodotDictionary();
        if (raw.VariantType != Variant.Type.Dictionary)
        {
            return result;
        }
        var source = raw.AsGodotDictionary();
        foreach (Variant key in source.Keys)
        {
            var text = key.ToString();
            if (!text.IsValidInt())
            {
                continue;
            }
            result[text.ToInt().ToString()] = Math.Max(gd_int(source[key]), 0);
        }
        return result;
    }

    /// <summary>存档里的成就表 → bool 数组（非 bool 项按未达成算）</summary>
    private static GodotArray _read_achievements(Variant raw)
    {
        var result = new GodotArray();
        if (raw.VariantType != Variant.Type.Array)
        {
            return result;
        }
        foreach (Variant item in raw.AsGodotArray())
        {
            result.Add(gd_bool(item));
        }
        return result;
    }

    //region 主菜单需要的派生状态
    //
    // 以下判断（铲子除外）都多一条 `creator_mode`：创造模式（调试页开关）一开，
    // 全部入口视为已解锁。只是放行判断，不改真实存档字段。
    // 铲子不进这一组：它跟着原版由 1-4 的通关奖励发，创造模式也不提前发。

    /// <summary>是否已经开打冒险模式：原版 `mShowStartButton = mLevel >= 2`（通关过 1-1）</summary>
    public bool is_adventure_started()
    {
        return creator_mode || finished_adventure > 0 || level >= 2;
    }

    /// <summary>当前该打的冒险关卡在木牌上的大关号（1-1 -> 1，5-10 -> 5）</summary>
    public int get_adventure_stage()
    {
        return BattleLevels.area_of(level);
    }

    /// <summary>当前该打的冒险关卡在木牌上的小关号（1-1 -> 1，5-10 -> 10）</summary>
    public int get_adventure_sub_level()
    {
        return BattleLevels.sub_of(level);
    }

    /// <summary>通关冒险模式后三个模式全开（原版 `GameSelector::SyncProfile` 的 `HasFinishedAdventure()` 分支）</summary>
    public bool is_minigames_unlocked()
    {
        return creator_mode || finished_adventure > 0 || has_unlocked_minigames;
    }

    public bool is_puzzle_mode_unlocked()
    {
        return creator_mode || finished_adventure > 0 || has_unlocked_puzzle_mode;
    }

    public bool is_survival_mode_unlocked()
    {
        return creator_mode || finished_adventure > 0 || has_unlocked_survival_mode;
    }

    public bool is_almanac_unlocked()
    {
        return creator_mode || finished_adventure > 0 || level >= ALMANAC_UNLOCK_LEVEL;
    }

    public bool is_shop_unlocked()
    {
        return creator_mode || finished_adventure > 0 || level >= SHOP_UNLOCK_LEVEL;
    }

    /// <summary>
    /// 商店是否已由**真实进度**解锁（不看创造模式）：戴夫只在商店开门前卖卡槽，
    /// 创造模式下仍按真实进度判断，方便调试「推销」这一段。
    /// </summary>
    public bool is_shop_unlocked_by_progress()
    {
        return finished_adventure > 0 || level >= SHOP_UNLOCK_LEVEL;
    }

    public bool is_garden_unlocked()
    {
        return creator_mode || finished_adventure > 0 || level >= GARDEN_UNLOCK_LEVEL;
    }

    /// <summary>
    /// 是否已解锁铲子：**只认真实进度** —— 通关 1-4 之后（`level` 已推到 5 起），
    /// 或已经打过一轮冒险（二周目起老玩家不会重新被锁）。
    /// 这一条**不看 `creator_mode`**：创造模式只放行菜单入口，不把 1-4 的奖励提前发出来，
    /// 否则 1-1~1-4 的战斗 HUD 里就会多出一把本关不该有的铲子（原版这几关不画）。
    /// </summary>
    public bool is_shovel_unlocked()
    {
        return finished_adventure > 0 || level > SHOVEL_UNLOCK_LEVEL;
    }
    //endregion

    //region 宽松取值（GDScript `int() / bool() / str()` 的等价物）
    //
    // 存档读盘宁可「脏字段回默认值」也不能抛异常：GDScript 的 int()/bool() 对任何类型都返回
    // 一个值，而 Variant.AsInt32() 遇到字符串会抛 InvalidCastException。三处存档类各留一份，
    // 语义完全一致，都只服务各自的 from_dict / 读盘清洗。

    /// <summary>等价 GDScript `int(value)`：Nil→0、Bool→0/1、Int/Float→截断、String→前导数字、其它→0</summary>
    private static int gd_int(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Bool:
                return value.AsBool() ? 1 : 0;
            case Variant.Type.Int:
                return (int)value.AsInt64();
            case Variant.Type.Float:
                return (int)value.AsDouble();
            case Variant.Type.String:
            case Variant.Type.StringName:
                return value.AsString().ToInt();
            default:
                return 0;
        }
    }

    /// <summary>等价 GDScript `bool(value)`：Nil/0/空串/空容器→false，其余→true</summary>
    private static bool gd_bool(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Nil:
                return false;
            case Variant.Type.Bool:
                return value.AsBool();
            case Variant.Type.Int:
                return value.AsInt64() != 0;
            case Variant.Type.Float:
                return value.AsDouble() != 0.0;
            case Variant.Type.String:
            case Variant.Type.StringName:
                return !string.IsNullOrEmpty(value.AsString());
            case Variant.Type.Array:
                return value.AsGodotArray().Count > 0;
            case Variant.Type.Dictionary:
                return value.AsGodotDictionary().Count > 0;
            default:
                return true;
        }
    }

    /// <summary>等价 GDScript `str(value)`：字符串 / StringName 原样，其余走 Variant 的文本形式</summary>
    private static string gd_string(Variant value)
    {
        if (value.VariantType == Variant.Type.Nil)
        {
            return "";
        }
        if (value.VariantType == Variant.Type.String || value.VariantType == Variant.Type.StringName)
        {
            return value.AsString();
        }
        return value.ToString();
    }
    //endregion
}
