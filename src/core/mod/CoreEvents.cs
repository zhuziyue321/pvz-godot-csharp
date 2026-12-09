using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 核心事件的**唯一事件名表 + 统一发射入口**（业务代码只认这里，不写事件名字符串）。
///
/// 移植自 `src/core/mod/core_events.gd`：
///   · 事件名集中在本类常量；
///   · 总线由 ModLoader 注入（bind_bus），未注入时事件静默丢弃；
///   · 核心命名空间只读：模组走 ModEventBus.emit() 发 core.* / battle.* 会被拒；
///   · payload 是 Dictionary，可取消事件把 payload["cancelled"] 置 true；
///   · emit() 返回同一个 payload，调用方读监听留下的结果。
/// </summary>
public static class CoreEvents
{
    //region 生命周期 / 启动
    public static readonly StringName MOD_LOADED = "mod.loaded";
    public static readonly StringName MOD_SKIPPED = "mod.skipped";
    public static readonly StringName MOD_ENABLED_CHANGED = "mod.enabled_changed";
    public static readonly StringName MOD_UNLOADING = "mod.unloading";
    public static readonly StringName MOD_UNLOADED = "mod.unloaded";
    public static readonly StringName CORE_MODS_LOADED = "core.mods_loaded";
    public static readonly StringName CORE_SCENE_CHANGING = "core.scene_changing";
    public static readonly StringName CORE_SCENE_CHANGED = "core.scene_changed";
    public static readonly StringName CORE_TITLE_SCREEN_READY = "core.title_screen_ready";
    //endregion

    //region 注册表
    public static readonly StringName REGISTRY_REGISTERED = "registry.registered";
    public static readonly StringName REGISTRY_OVERRIDDEN = "registry.overridden";
    public static readonly StringName REGISTRY_UNREGISTERED = "registry.unregistered";
    public static readonly StringName REGISTRY_FROZEN = "registry.frozen";
    public static readonly StringName REGISTRY_REJECTED = "registry.rejected";
    //endregion

    //region 战斗流程
    public static readonly StringName BATTLE_PREPARING = "battle.preparing";
    public static readonly StringName BATTLE_LEVEL_ENTERED = "battle.level_entered";
    public static readonly StringName BATTLE_LEVEL_FINISHED = "battle.level_finished";
    public static readonly StringName BATTLE_LEVEL_EXITED = "battle.level_exited";
    public static readonly StringName BATTLE_STARTED = "battle.started";
    public static readonly StringName BATTLE_PHASE_CHANGED = "battle.phase_changed";
    public static readonly StringName BATTLE_WAVE_STARTED = "battle.wave_started";
    public static readonly StringName BATTLE_ALL_WAVES_SPAWNED = "battle.all_waves_spawned";
    public static readonly StringName BATTLE_FINISHED = "battle.finished";
    public static readonly StringName BATTLE_SUN_CHANGED = "battle.sun_changed";
    public static readonly StringName BATTLE_SUN_SPAWN_REQUESTED = "battle.sun_spawn_requested";
    public static readonly StringName BATTLE_SUN_COLLECTED = "battle.sun_collected";
    public static readonly StringName BATTLE_COIN_SPAWN_REQUESTED = "battle.coin_spawn_requested";
    public static readonly StringName BATTLE_COIN_COLLECTED = "battle.coin_collected";
    public static readonly StringName BATTLE_COIN_MAGNET_REQUESTED = "battle.coin_magnet_requested";
    public static readonly StringName BATTLE_PLANT_PLACING = "battle.plant_placing";
    public static readonly StringName BATTLE_PLANT_PLACED = "battle.plant_placed";
    public static readonly StringName BATTLE_PLANT_REMOVED = "battle.plant_removed";
    public static readonly StringName BATTLE_PLANT_MORPH_REQUESTED = "battle.plant_morph_requested";
    public static readonly StringName BATTLE_ZOMBIE_SPAWNING = "battle.zombie_spawning";
    public static readonly StringName BATTLE_ZOMBIE_SPAWNED = "battle.zombie_spawned";
    public static readonly StringName BATTLE_ZOMBIE_DIED = "battle.zombie_died";
    public static readonly StringName BATTLE_ZOMBIE_HOUSE_REACHED = "battle.zombie_house_reached";
    public static readonly StringName BATTLE_JACKBOX_EXPLODED = "battle.jackbox_exploded";
    public static readonly StringName BATTLE_LAWN_MOWER_TRIGGERED = "battle.lawn_mower_triggered";
    public static readonly StringName BATTLE_PAUSED = "battle.paused";
    public static readonly StringName BATTLE_CARD_CHOOSE_OPENED = "battle.card_choose_opened";
    //endregion

    //region 实体 / 子弹
    public static readonly StringName ENTITY_DAMAGE = "entity.damage";
    public static readonly StringName ENTITY_DAMAGED = "entity.damaged";
    public static readonly StringName ENTITY_HEALED = "entity.healed";
    public static readonly StringName ENTITY_DIED = "entity.died";
    public static readonly StringName ENTITY_REMOVED = "entity.removed";
    public static readonly StringName BULLET_HIT = "bullet.hit";
    /// <summary>实体动画状态变了（联机用来把房主的画面状态下发给客户端）</summary>
    public static readonly StringName ENTITY_ANIM_STATE = "entity.anim_state";
    //endregion

    //region 卡槽 / 手持
    public static readonly StringName CARD_SELECTED = "card.selected";
    public static readonly StringName CARD_DESELECTED = "card.deselected";
    public static readonly StringName CARD_REJECTED = "card.rejected";
    public static readonly StringName CARD_USE_CHECK = "card.use_check";
    public static readonly StringName CARD_READY = "card.ready";
    public static readonly StringName CARD_USED = "card.used";
    public static readonly StringName CARD_CHOOSE_CONFIRMED = "card.choose_confirmed";
    public static readonly StringName HAND_TAKEN = "hand.taken";
    public static readonly StringName HAND_CLEARED = "hand.cleared";
    public static readonly StringName HAND_TRIGGERED = "hand.triggered";
    public static readonly StringName HAND_SHOVEL_TOGGLED = "hand.shovel_toggled";
    //endregion

    //region 用户 / 设置 / 冒险 / 存档
    public static readonly StringName USER_SWITCHED = "user.switched";
    public static readonly StringName USER_CREATED = "user.created";
    public static readonly StringName USER_RENAMED = "user.renamed";
    public static readonly StringName USER_DELETED = "user.deleted";
    public static readonly StringName USER_LIST_CHANGED = "user.list_changed";
    public static readonly StringName USER_PROFILE_CHANGED = "user.profile_changed";
    public static readonly StringName SETTINGS_RATIO_CHANGED = "settings.ratio_changed";
    public static readonly StringName SETTINGS_VOLUME_CHANGED = "settings.volume_changed";
    public static readonly StringName KEY_BINDING_CHANGED = "key.binding_changed";
    public static readonly StringName ADVENTURE_PROGRESS_CHANGED = "adventure.progress_changed";
    public static readonly StringName ADVENTURE_LEVEL_COMPLETED = "adventure.level_completed";
    public static readonly StringName SOUND_PLAYED = "sound.played";
    public static readonly StringName SAVE_BEFORE_WRITE = "save.before_write";
    public static readonly StringName SAVE_AFTER_WRITE = "save.after_write";
    //endregion

    //region 结果键
    /// <summary>取消：任一监听置 true 即中断后续监听，调用方据此放弃动作</summary>
    public static readonly StringName KEY_CANCELLED = ModEventBus.CANCEL_KEY;
    /// <summary>放行（card.use_check）：监听置 true = 这张卡视为能用</summary>
    public static readonly StringName KEY_IGNORED = "ignored";
    /// <summary>命中（battle.coin_magnet_requested）：监听置 true = 已吸到一枚钱</summary>
    public static readonly StringName KEY_FOUND = "found";
    //endregion

    /// <summary>必填键表（开发期校验用；没登记的事件不校验）</summary>
    private static readonly GodotDictionary SCHEMA = new()
    {
        { "mod.loaded", new Array { "id", "name" } },
        { "mod.skipped", new Array { "id", "reason" } },
        { "mod.enabled_changed", new Array { "id", "enabled" } },
        { "mod.unloading", new Array { "id" } },
        { "mod.unloaded", new Array { "id" } },
        { "core.mods_loaded", new Array { "count", "order" } },
        { "core.scene_changing", new Array { "path" } },
        { "core.scene_changed", new Array { "path" } },
        { "core.title_screen_ready", new Array { "resource_count", "cached_count" } },
        { "registry.registered", new Array { "table", "id" } },
        { "registry.overridden", new Array { "table", "id", "previous_namespace" } },
        { "registry.unregistered", new Array { "table", "id" } },
        { "registry.frozen", new Array { "table", "entries" } },
        { "registry.rejected", new Array { "table", "id", "reason" } },
        { "battle.preparing", new Array { "level", "level_id" } },
        { "battle.level_entered", new Array { "level", "level_id" } },
        { "battle.level_finished", new Array { "won" } },
        { "battle.level_exited", new Array { "level" } },
        { "battle.started", new Array { "level_id" } },
        { "battle.phase_changed", new Array { "phase" } },
        { "battle.wave_started", new Array { "wave", "total" } },
        { "battle.finished", new Array { "won", "level_id" } },
        { "battle.sun_changed", new Array { "value" } },
        { "battle.sun_spawn_requested", new Array { "position", "value" } },
        { "battle.sun_collected", new Array { "value" } },
        { "battle.coin_spawn_requested", new Array { "position", "kind" } },
        { "battle.coin_collected", new Array { "value", "kind" } },
        { "battle.coin_magnet_requested", new Array { "position", "plant" } },
        { "battle.plant_placing", new Array { "card_index", "lane", "col", "plant_id", "sun_cost" } },
        { "battle.plant_placed", new Array { "plant", "lane", "col", "plant_id" } },
        { "battle.plant_removed", new Array { "plant", "lane", "col" } },
        { "battle.plant_morph_requested", new Array { "plant", "target_id", "lane", "col" } },
        { "battle.zombie_spawning", new Array { "zombie_id", "lane" } },
        { "battle.zombie_spawned", new Array { "zombie", "lane", "zombie_id" } },
        { "battle.zombie_died", new Array { "zombie", "lane" } },
        { "battle.zombie_house_reached", new Array { "zombie", "lane" } },
        { "battle.jackbox_exploded", new Array { "zombie", "lane", "position" } },
        { "battle.lawn_mower_triggered", new Array { "lane" } },
        { "battle.paused", new Array { "paused" } },
        { "battle.card_choose_opened", new Array { "level_id", "slots" } },
        { "entity.healed", new Array { "entity", "amount" } },
        { "entity.died", new Array { "entity" } },
        { "entity.removed", new Array { "entity" } },
        { "bullet.hit", new Array { "bullet", "target" } },
        { "entity.anim_state", new Array { "entity_id", "state" } },
        { "card.selected", new Array { "index", "card_id" } },
        { "card.rejected", new Array { "index", "reason" } },
        { "card.use_check", new Array { "index", "card_id", "reason" } },
        { "card.ready", new Array { "index", "card_id" } },
        { "card.used", new Array { "index", "card_id" } },
        { "card.choose_confirmed", new Array { "count", "card_ids" } },
        { "hand.taken", new Array { "item_id" } },
        { "hand.cleared", new Array { "item_id" } },
        { "hand.triggered", new Array { "item_id" } },
        { "hand.shovel_toggled", new Array { "held" } },
        { "user.switched", new Array { "name" } },
        { "user.created", new Array { "name", "id" } },
        { "user.renamed", new Array { "old_name", "new_name" } },
        { "user.deleted", new Array { "name" } },
        { "user.profile_changed", new Array { "name" } },
        { "settings.ratio_changed", new Array { "index" } },
        { "settings.volume_changed", new Array { "music", "sfx" } },
        { "key.binding_changed", new Array { "action", "binding" } },
        { "adventure.progress_changed", new Array { "level" } },
        { "adventure.level_completed", new Array { "level" } },
        { "sound.played", new Array { "path" } },
        { "save.before_write", new Array { "target" } },
        { "save.after_write", new Array { "target", "ok" } },
    };

    /// <summary>
    /// 关键事件的**键类型**表（开发期校验用；只登记高频 / 可取消 / 有强类型 payload 的事件）
    ///
    /// 值 = `{ 键 → Variant.Type }`；String 与 StringName 互认（模组常写字符串）。
    /// 没登记的事件不校验类型，只校验 `SCHEMA` 的必填键。
    /// </summary>
    private static readonly GodotDictionary SCHEMA_TYPES = new()
    {
        { "battle.sun_changed", new GodotDictionary { { "value", (int)Variant.Type.Int } } },
        { "battle.plant_placing", new GodotDictionary
            {
                { "card_index", (int)Variant.Type.Int },
                { "lane", (int)Variant.Type.Int },
                { "col", (int)Variant.Type.Int },
                { "plant_id", (int)Variant.Type.StringName },
                { "sun_cost", (int)Variant.Type.Int },
            }
        },
        { "battle.zombie_spawning", new GodotDictionary
            {
                { "zombie_id", (int)Variant.Type.StringName },
                { "lane", (int)Variant.Type.Int },
                { "wave", (int)Variant.Type.Int },
                { "summoned", (int)Variant.Type.Bool },
            }
        },
        { "card.use_check", new GodotDictionary
            {
                { "index", (int)Variant.Type.Int },
                { "ignored", (int)Variant.Type.Bool },
            }
        },
    };

    /// <summary>进程内缓存的总线：由 ModLoader 创建时注入</summary>
    private static ModEventBus _cachedBus;
    /// <summary>开发期必填键校验开关</summary>
    private static bool _validationEnabled;

    //region 注入 / 发射

    /// <summary>注入总线（只给 ModLoader 初始化用；正常业务不要调）</summary>
    public static void bind_bus(ModEventBus bus)
    {
        _cachedBus = bus;
        _validationEnabled = OS.IsDebugBuild();
    }

    /// <summary>发出一个核心事件，返回同一个 payload（监听可在里面塞结果 / 置 cancelled）</summary>
    public static GodotDictionary emit(StringName @event, GodotDictionary payload = null)
    {
        payload ??= new GodotDictionary();
        if (_validationEnabled)
        {
            ValidateOrLog(@event, payload);
        }
        var bus = Bus();
        return bus == null ? payload : bus.emit_core(@event, payload);
    }

    /// <summary>
    /// 发一个强类型 payload 的核心事件（推荐写法）：字段写入 → 转字典校验 → 分发 → 结果回写
    ///
    /// 监听侧拿到的仍是 Dictionary（模组 API 不变）；发射侧用字段，键名拼错编译期就报。
    /// </summary>
    public static GodotDictionary emit_typed<T>(StringName @event, T payload) where T : class, IEventPayload
    {
        var dict = payload.ToDictionary();
        if (_validationEnabled)
        {
            ValidateOrLog(@event, dict);
        }
        var bus = Bus();
        return bus == null ? dict : bus.emit_typed(@event, payload, dict);
    }

    /// <summary>
    /// 用掉一张卡（`card.used`）的唯一发射口：卡槽按卡种种下 / 我是僵尸下僵尸卡 / 保龄球滚坚果
    /// 三条出卡路共用。少发一次，教程计数、成就、统计就少一次。
    /// </summary>
    public static void emit_card_used(int card_index, StringName card_id, int sun_cost)
    {
        emit(CARD_USED, new GodotDictionary
        {
            { "index", card_index },
            { "card_id", card_id },
            { "sun_cost", sun_cost },
        });
    }

    /// <summary>下一帧再发（表现类事件用；可取消 / 改值的核心玩法事件必须同步 emit）</summary>
    public static void emit_deferred(StringName @event, GodotDictionary payload = null)
    {
        Bus()?.emit_deferred_core(@event, payload);
    }

    /// <summary>这个事件有没有监听者（高频事件先问一句，没人听就别构造 payload）</summary>
    public static bool has_listeners(StringName @event)
    {
        var bus = Bus();
        return bus != null && bus.has_listeners(@event);
    }

    /// <summary>取消一个可取消事件（唯一写法）</summary>
    public static void cancel(GodotDictionary payload)
    {
        payload[ModEventBus.CANCEL_KEY] = true;
    }

    /// <summary>这次事件是否已被取消</summary>
    public static bool is_cancelled(GodotDictionary payload)
    {
        return payload.ContainsKey(ModEventBus.CANCEL_KEY) && payload[ModEventBus.CANCEL_KEY].AsBool();
    }

    /// <summary>置一个布尔结果键（KEY_IGNORED / KEY_FOUND）</summary>
    public static void set_flag(GodotDictionary payload, StringName key, bool value = true)
    {
        payload[key] = value;
    }

    /// <summary>读一个布尔结果键（缺省 false）</summary>
    public static bool get_flag(GodotDictionary payload, StringName key)
    {
        return payload.ContainsKey(key) && payload[key].AsBool();
    }

    /// <summary>开发期开关（探针 / 无头工具用）</summary>
    public static void set_validation(bool enabled)
    {
        _validationEnabled = enabled;
    }

    public static bool is_validation_enabled()
    {
        return _validationEnabled;
    }

    /// <summary>调试：返回缺失的必填键（没登记 schema 的事件返回空数组）</summary>
    public static List<string> validate(StringName @event, GodotDictionary payload)
    {
        var missing = new List<string>();
        if (!SCHEMA.ContainsKey(@event))
        {
            return missing;
        }
        var required = SCHEMA[@event].AsGodotArray();
        foreach (var key in required)
        {
            if (!payload.ContainsKey(key))
            {
                missing.Add(key.ToString());
            }
        }
        return missing;
    }

    /// <summary>调试：返回键类型不符的条目（`键: 期望 → 实际`；没登记类型表的事件返回空列表）</summary>
    public static List<string> validate_types(StringName @event, GodotDictionary payload)
    {
        var bad = new List<string>();
        if (!SCHEMA_TYPES.ContainsKey(@event))
        {
            return bad;
        }
        var rules = SCHEMA_TYPES[@event].AsGodotDictionary();
        foreach (var key in rules.Keys)
        {
            if (!payload.ContainsKey(key))
            {
                continue;
            }
            var expected = (Variant.Type)rules[key].AsInt32();
            var actual = payload[key].VariantType;
            if (!_type_matches(expected, actual))
            {
                bad.Add($"{key}: 期望 {expected} → 实际 {actual}");
            }
        }
        return bad;
    }

    /// <summary>类型是否相容：String / StringName 互认，其余必须完全一致</summary>
    private static bool _type_matches(Variant.Type expected, Variant.Type actual)
    {
        if (expected == actual)
        {
            return true;
        }
        var expected_str = expected == Variant.Type.String || expected == Variant.Type.StringName;
        var actual_str = actual == Variant.Type.String || actual == Variant.Type.StringName;
        return expected_str && actual_str;
    }

    //endregion

    //region 诊断

    /// <summary>打开 / 关闭分发日志（转发给总线）</summary>
    public static void set_trace(bool enabled)
    {
        Bus()?.set_trace(enabled);
    }

    /// <summary>每事件监听数 + emit 次数（调试页用）</summary>
    public static GodotDictionary get_stats()
    {
        return Bus()?.get_stats() ?? new GodotDictionary();
    }

    /// <summary>清空 emit 计数</summary>
    public static void reset_stats()
    {
        Bus()?.reset_stats();
    }

    //endregion

    /// <summary>校验并记日志（只在开发期跑；缺键 / 类型不符都不阻断分发）</summary>
    private static void ValidateOrLog(StringName @event, GodotDictionary payload)
    {
        var missing = validate(@event, payload);
        var bad_types = validate_types(@event, payload);
        if (missing.Count == 0 && bad_types.Count == 0)
        {
            return;
        }
        var problems = new List<string>();
        if (missing.Count > 0)
        {
            problems.Add($"缺必填键 [{string.Join(", ", missing)}]");
        }
        if (bad_types.Count > 0)
        {
            problems.Add($"键类型不符 [{string.Join("; ", bad_types)}]");
        }
        var keys = string.Join(", ", System.Linq.Enumerable.Select(payload.Keys, k => k.ToString()));
        Log.Error($"CoreEvents：事件「{@event}」{string.Join("；", problems)}（payload 键：[{keys}]）");
    }

    /// <summary>取事件总线：ModLoader 注入的那一个（总线还没建好时返回 null，事件静默丢弃）</summary>
    private static ModEventBus Bus()
    {
        if (_cachedBus != null)
        {
            return _cachedBus;
        }
        return null;
    }
}
