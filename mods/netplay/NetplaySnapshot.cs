using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.Netplay;

/// <summary>
/// 战场快照：**房主每 1/15 秒把整份战场拍下去，客户端照着重画**
///
/// Dream 的 `NetplayStateSync` 是同一个思路（房主权威 + 客户端只有画面），本类按本项目的
/// 通用钩子重写了一遍，不做那 1500 行里的 MTU 字节预算 / 帧间差分（见 `docs/模块/联机.md`
/// 的「已知裁剪」）。一份快照的形状：
///
/// <code>
/// {
///   "z":  [{ i = entity_id, d = 僵尸类型 id, l = 行, x = 位置 X, h = 当前血量, m = 最大血量 }, ...],
///   "p":  [{ i = entity_id, h = 当前血量, m = 最大血量 }, ...],
///   "sn": [{ i = drop_id, x, y, v = 面值, s = 倍率 }, ...],
///   "c":  [{ id = 卡 id, cd = 剩余冷却, total = 总冷却 }, ...],
///   "s":  可用阳光,
///   "w":  当前波号, "aw": 最后一波已发完, "fin": 是否已分胜负, "won": 赢了没有
/// }
/// </code>
///
/// 客户端该做的事被拆成两条：
///   1. **闸门**（<see cref="install_gates()"/>）：本地不许出怪 / 出弹 / 出阳光 / 出钱 / 补传送带卡 /
///      开波 —— 所有这些「生成权」都归房主。少了任何一道，两端就会各打各的。
///   2. **对齐**（<see cref="_apply()"/>）：僵尸按 `entity_id` 认领（没见过的补一只木偶）、
///      位置 / 血量照抄（不再重算伤害），阳光按 `drop_id` 认领，卡槽整表覆盖。
///
/// 已知边界：**子弹 / 钱币不同步**，客户端子弹被闸门全拦、伤害以房主为准；中途加入的客户端
/// 只补僵尸与阳光，不补植物（植物靠种下发一笔下发时建）。
///
/// 关联：NetplayBattle.cs ｜ NetplaySession.cs ｜ src/core/battle/BattleManager.cs
/// </summary>
public sealed partial class NetplaySnapshot : Node
{
    /// <summary>快照间隔（秒）：15 次/秒，局域网够用，Reliable 也不心疼</summary>
    public const float INTERVAL = 1.0f / 15.0f;

    private NetplaySession _session;
    private BattleScreen _screen;
    private bool _is_host;
    private double _accum;

    /// <summary>客户端：上一拍见过的僵尸 / 阳光编号（这一拍不在 = 房主那边没了）</summary>
    private readonly System.Collections.Generic.HashSet<int> _seen_zombies = new();
    private readonly System.Collections.Generic.HashSet<int> _seen_suns = new();

    /// <summary>客户端：每只木偶的目标 x（一份快照更新一次，帧间靠插值靠过去）</summary>
    private readonly System.Collections.Generic.Dictionary<int, float> _targets = new();

    /// <summary>客户端：房主那边的胜负只收一次（`apply_host_finished()` 自己也幂等）</summary>
    private bool _finished_applied;

    public void setup(NetplaySession session, BattleScreen screen, bool is_host)
    {
        _session = session;
        _screen = screen;
        _is_host = is_host;
        Name = "NetplaySnapshot";
        _accum = 0.0;
        _finished_applied = false;
        _seen_zombies.Clear();
        _seen_suns.Clear();
        if (!_is_host)
        {
            install_gates();
        }
    }

    public override void _Process(double delta)
    {
        if (_session == null || !GodotObject.IsInstanceValid(_session) || !_session.is_linked())
        {
            return;
        }
        if (_screen == null || !GodotObject.IsInstanceValid(_screen) || _screen.get_battle_manager() == null)
        {
            return;
        }
        if (!_is_host)
        {
            // 客户端的僵尸位置每帧往房主给的目标点靠（15 次/秒的坐标直接硬套会一跳一跳）
            _smooth_zombies((float)delta);
            return;
        }
        _accum += delta;
        if (_accum < INTERVAL)
        {
            return;
        }
        _accum = 0.0;
        _send();
    }

    /// <summary>
    /// 客户端：把每只木偶的 x 往目标点插值（房主的坐标是目标，帧间自己补动画）
    /// </summary>
    private void _smooth_zombies(float delta)
    {
        if (_targets.Count == 0)
        {
            return;
        }
        BattleManager manager = _screen.get_battle_manager();
        if (manager == null)
        {
            return;
        }
        float blend = 1.0f - Mathf.Exp(-12.0f * delta);
        foreach (Zombie zombie in manager.get_zombies())
        {
            if (zombie == null || !GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
            {
                continue;
            }
            if (!_targets.TryGetValue(zombie.entity_id, out float target_x))
            {
                continue;
            }
            var position = zombie.Position;
            position.X = Mathf.Lerp(position.X, target_x, blend);
            zombie.Position = position;
        }
    }

    public override void _ExitTree()
    {
        if (!_is_host)
        {
            uninstall_gates();
        }
        _session = null;
        _screen = null;
    }

    #region 客户端闸门

    /// <summary>
    /// 客户端的六道生成闸门：本地一条「自己长东西」的路都不留
    ///
    /// 与 Dream `netplay_*_sync` 各自的 gate 一一对应：出怪 / 出弹 / 出阳光 / 出钱 / 传送带补卡 / 开波。
    /// </summary>
    public static void install_gates()
    {
        BattleManager.zombie_spawn_gate = _block_zombie;
        BulletRegistry.spawn_gate = _block_bullet;
        SkySunSpawner.spawn_gate = _block_sun;
        SeedBank.conveyor_spawn_gate = _block_conveyor;
        BattleScreen.coin_spawn_gate = _block_coin;
        BattleFlow.next_wave_gate = _block_wave;
    }

    /// <summary>摘闸门：退关 / 关房 / 卸载模组都必须调，否则下一次单机进关什么都长不出来</summary>
    public static void uninstall_gates()
    {
        BattleManager.zombie_spawn_gate = null;
        BulletRegistry.spawn_gate = null;
        SkySunSpawner.spawn_gate = null;
        SeedBank.conveyor_spawn_gate = null;
        BattleScreen.coin_spawn_gate = null;
        BattleFlow.next_wave_gate = null;
    }

    private static bool _block_zombie(StringName zombie_id, int lane)
    {
        return true;
    }

    private static bool _block_bullet(StringName bullet_id, Entity source)
    {
        return true;
    }

    private static bool _block_sun()
    {
        return true;
    }

    private static bool _block_conveyor(SeedBank bank)
    {
        return true;
    }

    private static bool _block_coin()
    {
        return true;
    }

    private static bool _block_wave()
    {
        return true;
    }

    #endregion

    #region 房主：采样 / 下发

    private void _send()
    {
        var payload = _sample();
        if (payload.Count == 0)
        {
            return;
        }
        _session.send_snapshot(payload);
    }

    /// <summary>把当前战场拍成一份字典（纯基本类型：数字 / 字符串 / 数组 / 字典）</summary>
    private GodotDictionary _sample()
    {
        BattleManager manager = _screen.get_battle_manager();
        if (manager == null)
        {
            return new GodotDictionary();
        }
        var payload = new GodotDictionary();
        var zombies = new Godot.Collections.Array<GodotDictionary>();
        foreach (Zombie zombie in manager.get_zombies())
        {
            if (zombie == null || !GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
            {
                continue;
            }
            zombies.Add(new GodotDictionary
            {
                { "i", zombie.entity_id },
                { "d", zombie.definition != null ? zombie.definition.id : new StringName("") },
                { "l", zombie.lane },
                { "x", zombie.Position.X },
                { "h", zombie.get_health() },
                { "m", zombie.health != null ? zombie.health.maximum : 0 },
            });
        }
        payload["z"] = zombies;

        var plants = new Godot.Collections.Array<GodotDictionary>();
        foreach (Plant plant in manager.get_plants())
        {
            if (plant == null || !GodotObject.IsInstanceValid(plant) || !plant.is_alive())
            {
                continue;
            }
            plants.Add(new GodotDictionary
            {
                { "i", plant.entity_id },
                { "h", plant.get_health() },
                { "m", plant.health != null ? plant.health.maximum : 0 },
            });
        }
        payload["p"] = plants;

        var suns = new Godot.Collections.Array<GodotDictionary>();
        SkySunSpawner spawner = _screen.get_sun_spawner();
        if (spawner != null && GodotObject.IsInstanceValid(spawner))
        {
            foreach (Sun sun in spawner.get_suns())
            {
                if (sun == null || !GodotObject.IsInstanceValid(sun) || sun.drop_id <= 0)
                {
                    continue;
                }
                suns.Add(new GodotDictionary
                {
                    { "i", sun.drop_id },
                    { "x", sun.Position.X },
                    { "y", sun.Position.Y },
                    { "v", sun.get_value() },
                    { "s", sun.Scale.X },
                });
            }
        }
        payload["sn"] = suns;

        SeedBank bank = _screen.get_seed_bank();
        if (bank != null && GodotObject.IsInstanceValid(bank))
        {
            payload["c"] = bank.snapshot_packets();
            payload["s"] = bank.get_available_sun();
        }

        BattleFlow flow = manager.get_flow();
        if (flow != null && GodotObject.IsInstanceValid(flow))
        {
            payload["w"] = flow.wave;
            payload["aw"] = flow.all_waves_are_spawned;
            bool finished = flow.phase == BattleFlow.Phase.WIN || flow.phase == BattleFlow.Phase.LOSE;
            payload["fin"] = finished;
            payload["won"] = flow.phase == BattleFlow.Phase.WIN;
        }
        return payload;
    }

    #endregion

    #region 客户端：对齐

    /// <summary>收到一份快照：照着重画（找不到的补、多出来的抹掉、其余照抄）</summary>
    public void on_snapshot(GodotDictionary payload)
    {
        if (_is_host || _screen == null || !GodotObject.IsInstanceValid(_screen) || payload == null)
        {
            return;
        }
        _apply(payload);
    }

    private void _apply(GodotDictionary payload)
    {
        BattleManager manager = _screen.get_battle_manager();
        if (manager == null)
        {
            return;
        }
        _apply_zombies(manager, payload);
        _apply_plants(manager, payload);
        _apply_suns(payload);
        _apply_cards(payload);
        _apply_wave(manager, payload);
    }

    private void _apply_zombies(BattleManager manager, GodotDictionary payload)
    {
        _seen_zombies.Clear();
        _targets.Clear();
        if (payload.ContainsKey("z") && payload["z"].VariantType == Variant.Type.Array)
        {
            foreach (Variant raw in payload["z"].AsGodotArray())
            {
                if (raw.VariantType != Variant.Type.Dictionary)
                {
                    continue;
                }
                GodotDictionary entry = raw.AsGodotDictionary();
                int id = entry.ContainsKey("i") ? entry["i"].AsInt32() : 0;
                if (id <= 0)
                {
                    continue;
                }
                _seen_zombies.Add(id);
                var zombie = Entity.find_by_id(id) as Zombie;
                if (zombie == null || !GodotObject.IsInstanceValid(zombie))
                {
                    var def_id = entry.ContainsKey("d") ? new StringName(entry["d"].AsString()) : new StringName("");
                    int lane = entry.ContainsKey("l") ? entry["l"].AsInt32() : -1;
                    if (GlobalUtils.is_empty_name(def_id) || lane < 0)
                    {
                        continue;
                    }
                    // 补一只木偶：编号用房主的（不被重分配），出生走本体同一条路（缩放 / 影子照旧）
                    zombie = manager.spawn_zombie(def_id, lane, 0.0f, 0, id, true);
                    if (zombie == null)
                    {
                        continue;
                    }
                    zombie.set_puppet(true);
                }
                if (entry.ContainsKey("x"))
                {
                    _targets[id] = entry["x"].AsSingle();
                }
                _write_health(zombie.health, entry);
            }
        }
        // 这一拍不在名单里的 = 房主那边已经死了：抹掉（倒下动画由房主的 anim_state 负责）
        var dead = new Godot.Collections.Array<Zombie>();
        foreach (Zombie zombie in manager.get_zombies())
        {
            if (zombie == null || !GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
            {
                continue;
            }
            if (!_seen_zombies.Contains(zombie.entity_id))
            {
                dead.Add(zombie);
            }
        }
        foreach (Zombie zombie in dead)
        {
            zombie.disappear("netplay");
        }
    }

    private void _apply_plants(BattleManager manager, GodotDictionary payload)
    {
        // 客户端的植物只当画面：行为组件全冻住（产阳光 / 开火 / 吞食都不在本地跑），
        // 生成与消失由房主决定 —— 不冻的话「客户端咬掉一株、房主那边还在」会永久对不上
        foreach (Plant alive_plant in manager.get_plants())
        {
            if (alive_plant == null || !GodotObject.IsInstanceValid(alive_plant))
            {
                continue;
            }
            if (alive_plant.behavior != null && GodotObject.IsInstanceValid(alive_plant.behavior))
            {
                alive_plant.behavior.SetProcess(false);
            }
        }
        if (!payload.ContainsKey("p") || payload["p"].VariantType != Variant.Type.Array)
        {
            return;
        }
        var seen = new System.Collections.Generic.HashSet<int>();
        foreach (Variant raw in payload["p"].AsGodotArray())
        {
            if (raw.VariantType != Variant.Type.Dictionary)
            {
                continue;
            }
            GodotDictionary entry = raw.AsGodotDictionary();
            int id = entry.ContainsKey("i") ? entry["i"].AsInt32() : 0;
            if (id <= 0)
            {
                continue;
            }
            seen.Add(id);
            var plant = Entity.find_by_id(id) as Plant;
            if (plant == null || !GodotObject.IsInstanceValid(plant))
            {
                // 中途加入的客户端没看过那一笔种植：只补血量的口径到这里为止（不补种，见类注释）
                continue;
            }
            _write_health(plant.health, entry);
        }
        // 房主那边没了的植物（挖掉 / 被吃 / 炸掉）：本地也收掉
        // 只收房主号段（`id < MIRROR_ID_BASE`）：客户端刚种下、还没套上房主编号的那一株不算
        var gone = new Godot.Collections.Array<Plant>();
        foreach (Plant plant in manager.get_plants())
        {
            if (plant == null || !GodotObject.IsInstanceValid(plant) || plant.entity_id <= 0
                || plant.entity_id >= NetplayBattle.MIRROR_ID_BASE)
            {
                continue;
            }
            if (!seen.Contains(plant.entity_id))
            {
                gone.Add(plant);
            }
        }
        foreach (Plant plant in gone)
        {
            plant.QueueFree();
        }
    }

    private void _apply_suns(GodotDictionary payload)
    {
        SkySunSpawner spawner = _screen.get_sun_spawner();
        if (spawner == null || !GodotObject.IsInstanceValid(spawner))
        {
            return;
        }
        _seen_suns.Clear();
        if (payload.ContainsKey("sn") && payload["sn"].VariantType == Variant.Type.Array)
        {
            foreach (Variant raw in payload["sn"].AsGodotArray())
            {
                if (raw.VariantType != Variant.Type.Dictionary)
                {
                    continue;
                }
                GodotDictionary entry = raw.AsGodotDictionary();
                int id = entry.ContainsKey("i") ? entry["i"].AsInt32() : 0;
                if (id <= 0)
                {
                    continue;
                }
                _seen_suns.Add(id);
                var sun = DropItem.find_by_drop_id(id) as Sun;
                if (sun == null || !GodotObject.IsInstanceValid(sun))
                {
                    int value = entry.ContainsKey("v") ? entry["v"].AsInt32() : Sun.DEFAULT_VALUE;
                    float scale = entry.ContainsKey("s") ? entry["s"].AsSingle() : Sun.DEFAULT_SCALE;
                    var at = new Vector2(
                        entry.ContainsKey("x") ? entry["x"].AsSingle() : 0.0f,
                        entry.ContainsKey("y") ? entry["y"].AsSingle() : 0.0f);
                    spawner.spawn_from_host(id, at, value, scale);
                    continue;
                }
                sun.Position = new Vector2(
                    entry.ContainsKey("x") ? entry["x"].AsSingle() : sun.Position.X,
                    entry.ContainsKey("y") ? entry["y"].AsSingle() : sun.Position.Y);
            }
        }
        // 房主那边没了（被捡 / 淡出）：本地也撤掉
        var gone = new Godot.Collections.Array<Sun>();
        foreach (Sun sun in _screen.get_sun_spawner().get_suns())
        {
            if (sun == null || !GodotObject.IsInstanceValid(sun) || sun.drop_id <= 0)
            {
                continue;
            }
            if (!_seen_suns.Contains(sun.drop_id))
            {
                gone.Add(sun);
            }
        }
        foreach (Sun sun in gone)
        {
            sun.QueueFree();
        }
    }

    private void _apply_cards(GodotDictionary payload)
    {
        SeedBank bank = _screen.get_seed_bank();
        if (bank == null || !GodotObject.IsInstanceValid(bank))
        {
            return;
        }
        if (payload.ContainsKey("c") && payload["c"].VariantType == Variant.Type.Array)
        {
            bank.apply_snapshot_packets(payload["c"].AsGodotArray<GodotDictionary>(), _resolve_card);
        }
        if (payload.ContainsKey("s"))
        {
            bank.set_sun(payload["s"].AsInt32());
        }
    }

    private void _apply_wave(BattleManager manager, GodotDictionary payload)
    {
        BattleFlow flow = manager.get_flow();
        if (flow == null || !GodotObject.IsInstanceValid(flow))
        {
            return;
        }
        if (payload.ContainsKey("w") && payload["w"].VariantType == Variant.Type.Int)
        {
            int wave = payload["w"].AsInt32();
            if (wave > flow.wave)
            {
                flow.apply_host_wave(wave, flow.is_flag_wave(wave));
            }
        }
        if (payload.ContainsKey("aw") && payload["aw"].AsBool())
        {
            flow.all_waves_are_spawned = true;
        }
        if (payload.ContainsKey("fin") && payload["fin"].AsBool() && !_finished_applied)
        {
            _finished_applied = true;
            flow.apply_host_finished(payload.ContainsKey("won") && payload["won"].AsBool());
        }
    }

    private static void _write_health(HealthComponent health, GodotDictionary entry)
    {
        if (health == null)
        {
            return;
        }
        if (entry.ContainsKey("m"))
        {
            int maximum = entry["m"].AsInt32();
            if (maximum > 0)
            {
                health.maximum = maximum;
            }
        }
        if (entry.ContainsKey("h"))
        {
            health.current = Mathf.Clamp(entry["h"].AsInt32(), 0, Mathf.Max(health.maximum, 1));
        }
    }

    private static CardDef _resolve_card(StringName card_id)
    {
        if (GlobalUtils.is_empty_name(card_id) || ModLoader.Instance == null)
        {
            return null;
        }
        return CardRegistry.find(ModLoader.Instance.registries, card_id);
    }

    #endregion
}
