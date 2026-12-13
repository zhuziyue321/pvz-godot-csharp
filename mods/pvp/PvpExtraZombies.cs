using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 电视版对战扩展僵尸：本作冒险（本体）里没有这两只，数据和表现都归对战模组。
///
/// | id | 来源 | 要点 |
/// | -- | ---- | ---- |
/// | `pvp:super_fan_imp` | 电视版 `ZOMBIE_SUPER_FAN_IMP` | 外形借 `Zombie_imp`；进对战前装自爆组件（[PvpSuperFanImpComponent]） |
/// | `pvp:trash_can` | 电视版 `ZOMBIE_TRASHCAN` | 普通僵尸 + 2200 点 screendoor 槽位护盾，三档贴图在 `mods/pvp/assets/reanim/` |
/// | `pvp:jackson` | 电视版 `ZOMBIE_JACKSON` | 舞王的换皮：`is_dancer` 直接复用核心 [ZombieDancerComponent]（太空步 → 指天 → 召唤 4 只伴舞 → 舞蹈循环） |
///
/// 登记只在 [Main.on_load] 里做一次；卡池 / 配平表见 [PvpRules]、[PvpDraftRules]。
/// </summary>
public static class PvpExtraZombies
{
    /// <summary>爆炸小鬼（原版 `ZOMBIE_SUPER_FAN_IMP`）</summary>
    public static readonly StringName SUPER_FAN_IMP = new("pvp:super_fan_imp");

    /// <summary>垃圾桶僵尸（原版 `ZOMBIE_TRASHCAN`）</summary>
    public static readonly StringName TRASH_CAN = new("pvp:trash_can");

    /// <summary>杰克逊僵尸（原版 `ZOMBIE_JACKSON`）</summary>
    public static readonly StringName JACKSON = new("pvp:jackson");

    /// <summary>鸽子喂食者（原版 `ZOMBIE_PIGEON_FEEDER`，对战卡就是这一只）</summary>
    public static readonly StringName PIGEON_FEEDER = new("pvp:pigeon_feeder");

    /// <summary>鸽子（原版 `ZOMBIE_PIGEON`，只由喂食者召唤，不进选卡池）</summary>
    public static readonly StringName PIGEON = new("pvp:pigeon");

    /// <summary>护盾种类：挂在 `anim_screendoor` 槽位（和铁网门同一根轨道）</summary>
    public const string TRASHCAN_GEAR = "trashcan";

    /// <summary>
    /// 垃圾桶三档贴图（原版 `IMAGE_REANIM_ZOMBIE_TRASHCAN1/2/3`）：PC 素材包里没有，
    /// 从电视版 pak 补进模组自己的 `assets/`。
    /// </summary>
    public static readonly string[] TRASHCAN_TEXTURES =
    {
        "res://mods/pvp/assets/reanim/Zombie_trashcan1.png",
        "res://mods/pvp/assets/reanim/Zombie_trashcan2.png",
        "res://mods/pvp/assets/reanim/Zombie_trashcan3.png",
    };

    /// <summary>
    /// 五只扩展僵尸的 `ZombieDef` 数据（字段口径同 `ZombieData`）。
    ///
    /// `weight` 都写 0：电视版那 4000 只服务于它自己的对战 / 砸罐子列表，
    /// 本作冒险波次按 weight 抽，照抄会满地扩展僵尸；对战里由选卡点名，不靠权重。
    /// </summary>
    public static readonly GodotDictionary[] ZOMBIES =
    {
        new GodotDictionary
        {
            { (Variant)"id", (Variant)"pvp:super_fan_imp" },
            { (Variant)"name", (Variant)"爆炸小鬼" },
            { (Variant)"reanim", (Variant)"Zombie_super_fan_imp" },
            // 电视版 `Zombie_super_fan_imp.reanim.compiled` 解回来的场景（38 轨 × 175 帧，12 fps）：
            // 比小鬼多 `whistle`（第 104~123 帧，吹哨）和 `explode`（124~174，炸开）
            { (Variant)"scene", (Variant)"res://mods/pvp/assets/reanim/pvp/super_fan_imp/Zombie_super_fan_imp.tscn" },
            { (Variant)"animations", (Variant)new GodotArray { (Variant)"land", (Variant)"thrown", (Variant)"walk", (Variant)"eat", (Variant)"death", (Variant)"head1", (Variant)"head2", (Variant)"whistle", (Variant)"explode" } },
            { (Variant)"value", (Variant)1 },
            { (Variant)"level", (Variant)99 },
            { (Variant)"wave", (Variant)1 },
            { (Variant)"weight", (Variant)0 },
            { (Variant)"health", (Variant)270 },
            { (Variant)"eat_rate", (Variant)20.0f },
            // is_imp = 复用核心的小鬼抛物线 / 落地（原版 `IsImp()` 也把这只算进来）；
            // is_super_fan_imp = 对战模组自己的标记，进对战时装自爆组件
            { (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"is_imp", (Variant)true }, { (Variant)"is_super_fan_imp", (Variant)true } } },
            { (Variant)"hidden", (Variant)new GodotArray { (Variant)"Anim_cone", (Variant)"Anim_bucket", (Variant)"Anim_screendoor", (Variant)"Zombie_flaghand", (Variant)"Zombie_duckytube", (Variant)"Anim_tongue", (Variant)"Zombie_mustache", (Variant)"Zombie_innerarm_screendoor", (Variant)"Zombie_outerarm_screendoor" } },
            { (Variant)"shown", (Variant)new GodotArray {  } },
        },
        new GodotDictionary
        {
            { (Variant)"id", (Variant)"pvp:trash_can" },
            { (Variant)"name", (Variant)"垃圾桶僵尸" },
            { (Variant)"reanim", (Variant)"Zombie" },
            { (Variant)"scene", (Variant)"res://assets/reanim/zombies/zombie/Zombie.scn" },
            { (Variant)"animations", (Variant)new GodotArray { (Variant)"superlongdeath", (Variant)"swim", (Variant)"death2", (Variant)"death", (Variant)"walk2", (Variant)"walk", (Variant)"idle2", (Variant)"idle", (Variant)"eat", (Variant)"waterdeath", (Variant)"dance", (Variant)"innerarm3", (Variant)"innerarm2", (Variant)"innerarm1", (Variant)"head1", (Variant)"head2", (Variant)"tongue", (Variant)"screendoor", (Variant)"hair", (Variant)"cone", (Variant)"bucket" } },
            { (Variant)"value", (Variant)1 },
            { (Variant)"level", (Variant)99 },
            { (Variant)"wave", (Variant)1 },
            { (Variant)"weight", (Variant)0 },
            { (Variant)"health", (Variant)270 },
            { (Variant)"shield", (Variant)"trashcan" },
            { (Variant)"shield_health", (Variant)2200 },
            { (Variant)"attack_rect", (Variant)new GodotArray { (Variant)20, (Variant)0, (Variant)50, (Variant)115 } },
            // falls_like_normal：倒地相位走普通系三档（核心数据字段，不再写死 id）
            { (Variant)"falls_like_normal", (Variant)true },
            { (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"is_trashcan", (Variant)true } } },
            { (Variant)"hidden", (Variant)new GodotArray { (Variant)"Anim_cone", (Variant)"Anim_bucket", (Variant)"Anim_screendoor", (Variant)"Zombie_flaghand", (Variant)"Zombie_duckytube", (Variant)"Anim_tongue", (Variant)"Zombie_mustache", (Variant)"Zombie_innerarm_screendoor", (Variant)"Zombie_outerarm_screendoor", (Variant)"Zombie_outerarm_hand", (Variant)"Zombie_outerarm_lower", (Variant)"Zombie_outerarm_upper", (Variant)"Anim_innerarm" } },
            { (Variant)"shown", (Variant)new GodotArray { (Variant)"Anim_screendoor", (Variant)"Zombie_innerarm_screendoor", (Variant)"Zombie_outerarm_screendoor" } },
        },
        new GodotDictionary
        {
            { (Variant)"id", (Variant)"pvp:jackson" },
            { (Variant)"name", (Variant)"杰克逊僵尸" },
            { (Variant)"reanim", (Variant)"Zombie_jackson" },
            // 电视版 `Zombie_jackson.reanim.compiled` 解回来的场景（`reanim/tv/zombies/zombie_jackson/`）
            { (Variant)"scene", (Variant)"res://mods/pvp/assets/reanim/tv/zombies/zombie_jackson/Zombie_jackson.tscn" },
            { (Variant)"animations", (Variant)new GodotArray { (Variant)"moonwalk", (Variant)"point", (Variant)"walk", (Variant)"armraise", (Variant)"eat", (Variant)"death", (Variant)"head1", (Variant)"head2", (Variant)"hair" } },
            { (Variant)"value", (Variant)5 },
            { (Variant)"level", (Variant)18 },
            { (Variant)"wave", (Variant)5 },
            { (Variant)"weight", (Variant)0 },
            { (Variant)"health", (Variant)500 },
            { (Variant)"speed_min", (Variant)0.45f },
            { (Variant)"speed_max", (Variant)0.45f },
            { (Variant)"ticks_per_frame", (Variant)12 },
            // is_dancer = 复用核心 [ZombieDancerComponent]（原版 `UpdateZombieJackson()` 就是
            // `UpdateZombieDancer()` 的 VS 变体：同一套 DANCING_IN → SNAPPING_FINGERS → HOLD → 舞蹈循环）。
            // 伴舞照电视版 `SummonBackupDancers()` 出的 `ZOMBIE_BACKUP_JACKSON`：它用的 reanim 就是核心
            // `Zombie_backup`（`{..., 1, 18, 1, 0, "BACKUP_JACKSON"}`，血 270 / 走 0.45 全同），
            // 所以直接召唤 `pvz:backup_dancer`，不必再登记一只同数据的影子僵尸。
            { (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"is_dancer", (Variant)true }, { (Variant)"is_jackson", (Variant)true } } },
            { (Variant)"hidden", (Variant)new GodotArray { (Variant)"Anim_cone", (Variant)"Anim_bucket", (Variant)"Anim_screendoor", (Variant)"Zombie_flaghand", (Variant)"Zombie_duckytube", (Variant)"Anim_tongue", (Variant)"Zombie_mustache", (Variant)"Zombie_innerarm_screendoor", (Variant)"Zombie_outerarm_screendoor" } },
            { (Variant)"shown", (Variant)new GodotArray {  } },
        },
        new GodotDictionary
        {
            { (Variant)"id", (Variant)"pvp:pigeon_feeder" },
            { (Variant)"name", (Variant)"鸽子喂食者" },
            { (Variant)"reanim", (Variant)"Zombie_pigeon_feeder" },
            { (Variant)"scene", (Variant)"res://mods/pvp/assets/reanim/tv/zombies/zombie_pigeon_feeder/Zombie_pigeon_feeder.tscn" },
            { (Variant)"animations", (Variant)new GodotArray { (Variant)"walk", (Variant)"eat", (Variant)"feed", (Variant)"idle", (Variant)"losearm_eat", (Variant)"death" } },
            { (Variant)"value", (Variant)5 },
            { (Variant)"level", (Variant)18 },
            { (Variant)"wave", (Variant)5 },
            { (Variant)"weight", (Variant)0 },
            { (Variant)"health", (Variant)500 },
            { (Variant)"speed_min", (Variant)0.23f },
            { (Variant)"speed_max", (Variant)0.37f },
            { (Variant)"ticks_per_frame", (Variant)12 },
            // is_pigeon_feeder = 出生挂 [PvpPigeonFeederComponent]（走近了就撒面包召唤鸽子）
            { (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"is_pigeon_feeder", (Variant)true } } },
            { (Variant)"hidden", (Variant)new GodotArray { (Variant)"Anim_cone", (Variant)"Anim_bucket", (Variant)"Anim_screendoor", (Variant)"Zombie_flaghand", (Variant)"Zombie_duckytube", (Variant)"Anim_tongue", (Variant)"Zombie_mustache", (Variant)"Zombie_innerarm_screendoor", (Variant)"Zombie_outerarm_screendoor" } },
            { (Variant)"shown", (Variant)new GodotArray {  } },
        },
        new GodotDictionary
        {
            { (Variant)"id", (Variant)"pvp:pigeon" },
            { (Variant)"name", (Variant)"鸽子" },
            { (Variant)"reanim", (Variant)"Zombie_pigeon" },
            { (Variant)"scene", (Variant)"res://mods/pvp/assets/reanim/tv/zombies/zombie_pigeon/Zombie_pigeon.tscn" },
            { (Variant)"animations", (Variant)new GodotArray { (Variant)"enter", (Variant)"fly", (Variant)"land", (Variant)"take_off", (Variant)"idle_peck", (Variant)"idle", (Variant)"walk", (Variant)"eat", (Variant)"death", (Variant)"flydeath", (Variant)"bandage", (Variant)"eyelid" } },
            { (Variant)"value", (Variant)1 },
            { (Variant)"level", (Variant)18 },
            { (Variant)"wave", (Variant)1 },
            { (Variant)"weight", (Variant)0 },
            // 原版 `ZombieInitialize()`：`mBodyHealth = 25`
            { (Variant)"health", (Variant)25 },
            { (Variant)"speed_min", (Variant)0.23f },
            { (Variant)"speed_max", (Variant)0.37f },
            { (Variant)"ticks_per_frame", (Variant)12 },
            // `mZombieRect = (30, mHasObject ? 15 : 75, 50, 55)`：飞 / 落两套框
            { (Variant)"zombie_rect", (Variant)new GodotArray { (Variant)30, (Variant)75, (Variant)50, (Variant)55 } },
            { (Variant)"air_zombie_rect", (Variant)new GodotArray { (Variant)30, (Variant)15, (Variant)50, (Variant)55 } },
            // `mZombieAttackRect = (20, 60, 55, 65)`：啄的位置贴近地面
            { (Variant)"attack_rect", (Variant)new GodotArray { (Variant)20, (Variant)60, (Variant)55, (Variant)65 } },
            // `GetBiteDamage()` 对鸽子是 0.5 倍：4 → 2
            { (Variant)"bite_damage", (Variant)2 },
            // is_pigeon = 出生挂 [PvpPigeonComponent]（飞 / 落 / 啄 / 起飞）；同时钉住
            // 「直线豌豆打不到、只有对空能打」与「啃防守卡不翻倍」两条
            { (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"is_pigeon", (Variant)true } } },
            { (Variant)"hidden", (Variant)new GodotArray {  } },
            { (Variant)"shown", (Variant)new GodotArray {  } },
        },
    };

    /// <summary>
    /// 四只扩展僵尸的卡面行（鸽子只由喂食者召唤，没有卡面）：`[阳光价, 缩放, 落点, 画布锚点, 定格动作]`（与 `ZombieCardData` 同口径）。
    ///
    /// 放在模组里而不是本体卡表：本体卡表只登记冒险 / 我是僵尸用得上的卡，
    /// 对战卡由 [PvpRules.make_zombie_spec] 现拼。
    /// </summary>
    public static readonly GodotDictionary CARD_ROWS = new()
    {
        // 爆炸小鬼：`Zombie_super_fan_imp` 也没有 `anim_idle`（land / thrown / walk / eat /
        // death / whistle / explode），别名表会掉到 `land`（被扔出来那段的落地帧，还在半空），
        // 和本体小鬼同一处坑；点名 `walk` 第 0 帧才是原版那只探身站姿
        { (Variant)SUPER_FAN_IMP, (Variant)new GodotArray { (Variant)50, (Variant)0.40f, (Variant)new Vector2(-12.0f, -17.0f), (Variant)new Vector2(40.0f, 40.0f), (Variant)new StringName("walk") } },
        { (Variant)TRASH_CAN, (Variant)new GodotArray { (Variant)50, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
        // 杰克逊：和舞王同档缩放落点（`SeedPacket.cpp` 也没有 `SEED_ZOMBIE_JACKSON` 的特例，
        // 原版那张缓存图同样取不到 `anim_idle`，停的就是首段动作的第 0 帧）
        { (Variant)JACKSON, (Variant)new GodotArray { (Variant)150, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
        // 鸽子喂食者：半人高、不动画时取 `idle` 首帧；落点比普通僵尸再往下压一点
        { (Variant)PIGEON_FEEDER, (Variant)new GodotArray { (Variant)100, (Variant)0.38f, (Variant)new Vector2(-3.0f, -6.0f) } },
    };

    /// <summary>某个 id 的卡面行（不是扩展僵尸返回 null）</summary>
    public static GodotArray find_card_row(StringName zombie_id)
    {
        return CARD_ROWS.ContainsKey(zombie_id) ? CARD_ROWS[zombie_id].AsGodotArray() : null;
    }

    /// <summary>把五只僵尸与垃圾桶护盾登记进注册表（`on_load()` 里调）</summary>
    public static void register_into(Main mod)
    {
        if (mod == null)
        {
            return;
        }
        foreach (GodotDictionary data in ZOMBIES)
        {
            ZombieDef definition = ZombieDef.from_dict(data);
            if (!mod.register(ZombieRegistry.TABLE, _local_id(definition.id), definition))
            {
                Log.Error($"[{mod.id}] 扩展僵尸登记失败：{definition.id}");
            }
        }
        ZombieParticles.register_gear(
            TRASHCAN_GEAR,
            TRASHCAN_TEXTURES,
            "Anim_screendoor",
            screen_shield: true,
            equip_at_spawn: true,
            particle_kind: "door");
    }

    /// <summary>撤销护盾登记（`on_unload()` 里调；僵尸 / 关卡由注册表统一清）</summary>
    public static void unregister_from(Main mod)
    {
        ZombieParticles.unregister_gear(TRASHCAN_GEAR);
    }

    /// <summary>`pvp:trash_can` → `trash_can`（`register()` 自己会补 `pvp:` 前缀）</summary>
    private static string _local_id(StringName zombie_id)
    {
        string text = zombie_id.ToString();
        int colon = text.IndexOf(':');
        return colon >= 0 ? text[(colon + 1)..] : text;
    }
}
