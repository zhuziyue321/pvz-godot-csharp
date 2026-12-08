using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 花园里三个原版光效的手翻参数表（`pak/particles/PottedZenGlow.xml` /
/// `PottedPlantGlow.xml` / `PottedWaterPlantGlow.xml` → [TodParticle]）。
///
/// 项目没有通用的 `.xml → 参数表` 加载器（见 `docs/架构.md` §5.2），粒子一律像
/// `LootEffects` / `PlantingEffect` 那样逐字段翻。口径与本文件同源的注释在 `TodParticle`：
///   · `SpawnRate 30` → `spawn_rate 30`（每秒 30 颗）；
///   · `ParticleDuration [30 60]` → `duration_min/max`（单位 tick，100 tick/s）；
///   · `LaunchSpeed [40 70]` → `speed_min/max`（px/秒，数值不变）；
///   · `EmitterRadius [40 50]` → `radius_min/max`；
///   · `Friction 0.015` → `friction_x/y`（每 tick 乘 `1-f`）；
///   · `Acceleration Y 1.0` → `accel_y 100`（px/秒²，×100）；
///   · `ParticleAlpha 0 .5,30 .5,70 0` → `alpha_track`（`[值, 进度]`，进度 = 粒子寿命百分比）；
///   · `SystemLoops 1` → `loop true`（发射器寿命到点重来，靠调用方 `QueueFree` 收走）。
///
/// 原版挂点（`ZenGarden::AddHappyEffect`）：没有花盆时挂植物本体 `+40,+60`；有花盆时挂花盆
/// `+40,+63`（水生 `+61`），再叠 `EmitterOffsetY 20` 的撒点高度。坐标都是 800×600 板坐标，
/// 与花园界面一致。
/// </summary>
public static class GardenEffects
{
    /// <summary>`IMAGE_GLOW_PARTICLE2`（`pottedzen_glow` 的火花贴图）</summary>
    public const string SPARK_TEXTURE = "res://pak/particles/Glow_particle2.png";

    /// <summary>`IMAGE_REANIM_POT_GLOW`（土盆那圈光）</summary>
    public const string POT_GLOW_TEXTURE = "res://pak/reanim/Pot_glow.png";

    /// <summary>`IMAGE_REANIM_POT_WATER_TOP_GLOW`（水盆那圈光）</summary>
    public const string POT_WATER_GLOW_TEXTURE = "res://pak/reanim/Pot_water_top_glow.png";

    /// <summary>撒点相对挂点的高度（`EmitterOffsetY 20`）</summary>
    public const float SPARK_OFFSET_Y = 20.0f;

    /// <summary>土盆光圈相对盆顶的高度（`EmitterOffsetY 4`）、水盆 2</summary>
    public const float POT_GLOW_OFFSET_Y = 4.0f;
    public const float POT_WATER_GLOW_OFFSET_Y = 2.0f;

    /// <summary>`ParticleAlpha 0 .5,30 .5,70 0`：0 → 0.5 → 0.5 → 0</summary>
    private static readonly GodotArray SPARK_ALPHA = new GodotArray
    {
        new GodotArray { 0.0f, 0.0f },
        new GodotArray { 0.5f, 0.3f },
        new GodotArray { 0.0f, 0.7f },
        new GodotArray { 0.0f, 1.0f },
    };

    /// <summary>一条常驻火花（`PottedZenGlow.xml` 的 `Sparks` 发射器）</summary>
    public static GodotDictionary sparks()
    {
        return new GodotDictionary
        {
            { (Variant)"texture", (Variant)SPARK_TEXTURE },
            { (Variant)"additive", (Variant)true },
            { (Variant)"spawn_rate", (Variant)30.0f },
            { (Variant)"duration_min", (Variant)30.0f },
            { (Variant)"duration_max", (Variant)60.0f },
            { (Variant)"system_duration", (Variant)100.0f },
            { (Variant)"loop", (Variant)true },
            { (Variant)"scale_min", (Variant)0.7f },
            { (Variant)"scale_max", (Variant)0.9f },
            { (Variant)"radius_min", (Variant)40.0f },
            { (Variant)"radius_max", (Variant)50.0f },
            { (Variant)"speed_min", (Variant)40.0f },
            { (Variant)"speed_max", (Variant)70.0f },
            { (Variant)"angle_min", (Variant)90.0f },
            { (Variant)"angle_max", (Variant)270.0f },
            { (Variant)"friction_x", (Variant)0.015f },
            { (Variant)"friction_y", (Variant)0.015f },
            { (Variant)"accel_x", (Variant)0.0f },
            { (Variant)"accel_y", (Variant)100.0f },
            { (Variant)"alpha_track", (Variant)SPARK_ALPHA },
        };
    }

    /// <summary>`Ring` 发射器：一颗常驻光圈（`SpawnMinActive 1`，100~150 tick）</summary>
    public static GodotDictionary ring(string texture)
    {
        return new GodotDictionary
        {
            { (Variant)"texture", (Variant)texture },
            { (Variant)"additive", (Variant)true },
            { (Variant)"spawn_min_active", (Variant)new GodotArray { new GodotArray { 1, 0 } } },
            { (Variant)"duration_min", (Variant)100.0f },
            { (Variant)"duration_max", (Variant)150.0f },
            { (Variant)"system_duration", (Variant)150.0f },
            { (Variant)"loop", (Variant)true },
            { (Variant)"scale_min", (Variant)0.85f },
            { (Variant)"scale_max", (Variant)0.85f },
            { (Variant)"alpha", (Variant)1.0f },
        };
    }

    /// <summary>
    /// 开心光效（`PARTICLE_POTTED_ZEN_GLOW` / `_PLANT_` / `_WATER_PLANT_` 三选一）：
    /// 建一个容器挂到 [param parent]，返回容器 —— 调用方不再需要时 `QueueFree()` 整组回收。
    /// </summary>
    public static Node2D happy_glow(Node parent, Vector2 at, bool with_pot, bool aquatic)
    {
        if (parent == null || !GodotObject.IsInstanceValid(parent))
        {
            return null;
        }
        var holder = new Node2D { Name = "HappyGlow", Position = at };
        parent.AddChild(holder);
        if (with_pot)
        {
            TodParticle.spawn(holder,
                new Vector2(0, aquatic ? POT_WATER_GLOW_OFFSET_Y : POT_GLOW_OFFSET_Y),
                ring(aquatic ? POT_WATER_GLOW_TEXTURE : POT_GLOW_TEXTURE));
        }
        TodParticle.spawn(holder, new Vector2(0, SPARK_OFFSET_Y), sparks());
        return holder;
    }
}
