using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 种植特效：原版 `Board::DoPlantingEffects()`（`Lawn/Board.cpp`）的那一套「撒土 / 溅水」。
///
/// 两种外观按**种在哪**二选一：
///   · 草地 → `PARTICLE_PLANTING`（`pak/particles/Planting.xml`，贴图 `IMAGE_DIRTSMALL` 泥土团）；
///   · 水面 → `PARTICLE_PLANTING_POOL`（`pak/particles/PlantingPool.xml`，贴图 `IMAGE_WATERPARTICLE` 水花）。
/// 音效同一时刻播（原版 `FOLEY_PLANT` / `FOLEY_PLANT_WATER`；屋顶种花盆是 `FOLEY_CERAMIC`、不撒粒子）。
///
/// **一次调用 = 一个临时节点**：`spawn()` 建好、撒完、自己 `queue_free()`，调用方不用管回收。
///
/// 参数逐项照原版粒子表（**原版 tick 100 次/秒**，速度 / 自转 / 加速度一律是「每 tick」口径）：
///   · `LaunchSpeed` / `ParticleSpinSpeed` 运行时 ×0.01 → 折成每秒数值不变（px/秒、度/秒）；
///   · `Acceleration` 运行时 ×0.01（px/tick 每 tick）→ 折成 px/秒² 要 **×100**，漏了泥点不落地；
///   · `LaunchAngle` 单位是度，**0 = 正下方**（原版按 `sin` 取 x、`cos` 取 y），110~250 即向上撒开；
///   · `Friction` 每 tick 直接把速度乘 `1 - f`，先摩擦后加速度（顺序照 `UpdateParticleField()`）；
///   · `SystemAlpha "1,85 0"`：生命前 85% 全不透明，最后 15% 线性淡到 0；
///   · 每颗粒子开局随机定格一帧（原版没开 `Animated`，`mImageFrame = Rand(mImageFrames)`），
///     所以这里按帧切区域画一次，不逐帧换图。
///
/// 绘制 = 原版的「居中 + 旋转 + 等比缩放」：`draw_set_transform()` + `draw_texture_rect_region()`，
/// 比建 8~16 个 `Sprite2D` 省事。层级挂在草坪层（原版板坐标），`z_index` 压在植物 / 僵尸之上
/// （原版 `RENDER_LAYER_TOP`；实体 `z_index` 最多 6 行 × `Entity.Z_INDEX_STEP`）。
///
/// 移植自 `src/battle/plant/planting_effect.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantingEffect : Node2D
{
	/// <summary>
	/// 原版粒子系统的刷新率（`TodParticle` 每 tick 更新一次；这里只在把 `.xml` 的
	/// tick 口径折成秒时用得到，运行时一律按秒推进）
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 画在所有行实体之上（`RENDER_LAYER_TOP`，与 `TodParticle.DEFAULT_Z_INDEX` 同值）。
	/// 取 4000 是 Dream 的顶层基准：行实体最高 `5 * 50 + 45 = 295`，留足余量。
	/// </summary>
	public const int Z_INDEX = 4000;

	/// <summary>
	/// 泥土粒子贴图：320x80 = **8 列 × 2 行**，每格 40x40（原版 `IMAGE_DIRTSMALL`，`ImageRow = 0`）
	/// </summary>
	public const string DIRT_TEXTURE = "res://pak/images/dirtsmall.png";

	/// <summary>
	/// 水花粒子贴图：240x40 = **6 列 × 1 行**，每格 40x40（原版 `IMAGE_WATERPARTICLE`）
	/// </summary>
	public const string WATER_TEXTURE = "res://pak/images/waterparticle.png";

	/// <summary>
	/// 原版 `DoPlantingEffects()` 的落点：格子左上 + (41, 74)
	/// </summary>
	public static readonly Vector2 EFFECT_OFFSET = new Vector2(41.0f, 74.0f);

	/// <summary>
	/// 睡莲：原版 `aYPos += 15`（特效点压到莲叶上）
	/// </summary>
	public const float LILYPAD_EXTRA_Y = 15.0f;

	/// <summary>
	/// 花盆：原版 `aYPos += 30`（特效点压到盆口）
	/// </summary>
	public const float FLOWERPOT_EXTRA_Y = 30.0f;

	/// <summary>
	/// 垫子类植物 id（只影响落点高低）
	/// </summary>
	public static readonly StringName FLOWER_POT_ID = "pvz:flower_pot";

	public static readonly StringName LILY_PAD_ID = "pvz:lily_pad";

	/// <summary>
	/// 音效（原版 `FOLEY_PLANT` / `FOLEY_PLANT_WATER` / `FOLEY_CERAMIC`）
	/// </summary>
	public const string PLANT_FOLEY = "res://pak/sounds/plant.ogg";

	public const string PLANT_WATER_FOLEY = "res://pak/sounds/plant_water.ogg";

	public const string CERAMIC_FOLEY = "res://pak/sounds/ceramic.ogg";

	/// <summary>
	/// 草地泥土：`particles/Planting.xml` 逐字段翻译
	/// </summary>
	public static readonly GodotDictionary DIRT = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)DIRT_TEXTURE },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"count", (Variant)8 },
		{ (Variant)"duration", (Variant)30 },
		{ (Variant)"system_duration", (Variant)30 },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"speed_min", (Variant)300.0f },
		{ (Variant)"speed_max", (Variant)500.0f },
		{ (Variant)"angle_min", (Variant)110.0f },
		{ (Variant)"angle_max", (Variant)250.0f },
		{ (Variant)"friction_x", (Variant)0.08f },
		{ (Variant)"friction_y", (Variant)0.08f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)8.0f },
		{ (Variant)"spin_min", (Variant)(-520.0f) },
		{ (Variant)"spin_max", (Variant)520.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha_fade_from", (Variant)0.85f },
	};

	/// <summary>
	/// 水面水花：`particles/PlantingPool.xml` 逐字段翻译
	/// </summary>
	public static readonly GodotDictionary WATER = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)WATER_TEXTURE },
		{ (Variant)"cols", (Variant)6 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)6 },
		{ (Variant)"count", (Variant)16 },
		{ (Variant)"duration", (Variant)40 },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)1.0f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"speed_min", (Variant)200.0f },
		{ (Variant)"speed_max", (Variant)300.0f },
		{ (Variant)"angle_min", (Variant)110.0f },
		{ (Variant)"angle_max", (Variant)250.0f },
		{ (Variant)"friction_x", (Variant)0.03f },
		{ (Variant)"friction_y", (Variant)0.01f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)8.0f },
		{ (Variant)"spin_min", (Variant)(-100.0f) },
		{ (Variant)"spin_max", (Variant)100.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"alpha_fade_from", (Variant)0.85f },
	};

	private GodotDictionary _definition = new GodotDictionary {  };

	/// <summary>
	/// 本次播的音效路径
	/// </summary>
	private string _foley = "";

	/// <summary>
	/// 粒子贴图（整张图，按帧切区域画）
	/// </summary>
	private Texture2D _texture = null;

	/// <summary>
	/// 单帧尺寸（40x40，由贴图尺寸 ÷ 列行算出）
	/// </summary>
	private Vector2 _cel_size = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 可用的取图矩形（按 `frames` 从第 `row` 行切）
	/// </summary>
	private Godot.Collections.Array<Rect2> _regions = new Godot.Collections.Array<Rect2> {  };

	/// <summary>
	/// 活着的粒子
	/// </summary>
	private System.Collections.Generic.List<Particle> _particles = new System.Collections.Generic.List<Particle> {  };

	/// <summary>
	/// 系统已经活了多少秒（原版 `mSystemAge`）
	/// </summary>
	private float _system_age = 0.0f;

	/// <summary>
	/// 当前系统不透明度（原版 `SystemAlpha` 轨道的输出）
	/// </summary>
	private float _alpha = 1.0f;

	#region 对外入口

	/// <summary>
	/// 种下一株植物后播一次种植特效（原版 `Board::AddPlant()` → `DoPlantingEffects()`）
	///
	/// [param parent] 特效挂哪：草坪层（`Lawn`，坐标 = 原版 800x600 板坐标）
	/// [param plant_anchor] 这一格植物的落位锚点（`BattleMap.get_plant_anchor()`）
	/// [param plant_id] 植物 id：睡莲 / 花盆把特效点往下压（原版 `aYPos += 15 / 30`）
	/// [param in_pool] 是不是种在水面（决定水花还是泥土）
	/// [param on_roof] 是不是屋顶（屋顶种花盆原版只播陶瓷音效、不撒泥）
	/// 返回建好的节点（已入树）；原版这一支不撒粒子时返回 null（音效仍然会播）
	/// </summary>
	public static PlantingEffect spawn(Node parent, Vector2 plant_anchor, StringName plant_id, bool in_pool, bool on_roof)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:154");
	}

	#endregion

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:177");
	}

	#region 装配

	/// <summary>
	/// 取贴图、切帧、撒第一批粒子；取不到贴图返回 false（已打日志）
	/// </summary>
	public bool _setup_particles()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:188");
	}

	/// <summary>
	/// 造一颗粒子：随机帧 / 随机缩放 / 随机发射角与初速 / 随机自转；建完当帧先走一步
	/// （原版 `SpawnParticle()` 末尾会调一次 `UpdateParticle()`）
	/// </summary>
	public Particle _make_particle()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:216");
	}

	/// <summary>
	/// 原版落点偏移：格子左上 + (41, 74)，睡莲 / 花盆再往下压
	/// </summary>
	public static Vector2 _offset_for(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:240");
	}

	/// <summary>
	/// 播一条 foley（走 `AssetRegistry` 缓存 + 音效池）
	/// </summary>
	public static void _play_foley(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:250");
	}

	#endregion

	#region 推进

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:258");
	}

	/// <summary>
	/// 推进一颗粒子（顺序照原版 `TodParticleEmitter::UpdateParticle()`）；
	/// 返回 false = 这一颗到此为止（原版把粒子从发射器里删掉）
	/// </summary>
	public bool _advance(Particle particle, float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:276");
	}

	/// <summary>
	/// 原版 `SystemAlpha` 轨道：`alpha_fade_from`（0.85）之前恒 1，之后线性淡到 0
	/// </summary>
	public float _evaluate_alpha()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:295");
	}

	#endregion

	#region 绘制

	/// <summary>
	/// 每颗粒子画一张居中、旋转、缩放的 cel（原版 `RenderParticle()` 的变换）
	/// </summary>
	public override void _Draw()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/planting_effect.gd:311");
	}

	#endregion

	/// <summary>
	/// 本次用的参数表（`DIRT` / `WATER` 之一）
	/// </summary>
	public class Particle
	{
		/// <summary>
		/// 这一帧在贴图上的取图矩形
		/// </summary>
		public Rect2 region = new Rect2();
		/// <summary>
		/// 相对特效原点（`mSystemCenter`）的位置，原版 `mPosition`
		/// </summary>
		public Vector2 offset = Vector2.Zero;
		/// <summary>
		/// 速度（px/秒），原版 `mVelocity` 是 px/tick
		/// </summary>
		public Vector2 velocity = Vector2.Zero;
		/// <summary>
		/// 当前旋转（弧度），原版 `mSpinPosition`
		/// </summary>
		public float spin = 0.0f;
		/// <summary>
		/// 旋转速度（弧度/秒），原版是弧度/tick
		/// </summary>
		public float spin_speed = 0.0f;
		/// <summary>
		/// 等比缩放，原版 `ParticleScale`
		/// </summary>
		public float scale = 1.0f;
		/// <summary>
		/// 已经活了多少秒
		/// </summary>
		public float age = 0.0f;
		/// <summary>
		/// 总共能活多少秒（`ParticleDuration` 折成秒）
		/// </summary>
		public float duration = 0.01f;
	}
}
