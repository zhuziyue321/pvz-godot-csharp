using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 白天泳池的常驻波光（原版 `PARTICLE_POOL_SPARKLY`）。
///
/// `Board::Update()` 在 `BACKGROUND_3_POOL` 且 `mDrawCount &gt; 0` 时往 (450, 295) 挂一个只会加、
/// 不会删的粒子系统（`RENDER_LAYER_GROUND` order 2，所以压在植物下面、盖在水面之上），
/// 定义见 `pak/particles/PoolSparkly.xml`：两个发射器、`SystemLoops 1`（一直发）。
///
/// 逐项翻译（原版 tick 100 次/秒；`Field Velocity` 的数值口径本来就是 px/秒）：
///   · 发射器 1：`SpawnRate 150`、寿命 20~80 tick、boxX [0,290] / boxY [0,135]、
///     `EmitterSkewX -.3`（x += y * -0.3）、速度 x 0~-10 / y -2~2；
///   · 发射器 2：`SpawnRate 20`、寿命 20~60 tick、boxX [-330,260]、速度 x 0~-5、y -2~2；
///   · 共用 `ParticleAlpha .8` 与 `PoolSparkly.png`（38x29 一颗柔光点），点一直往左上漂、
///     先变大再缩小，缩到起始大小就消失（没有淡出，原版靠缩放退场）。
///
/// 缩放轨道是「区间轨道」：每个节点存 [低, 高]，每颗粒子开局抽一个固定插值 u，取
/// `lerp(低, 高, u)`（原版 `FloatTrackEvaluate` 的 `theInterp` 就是这个 u），节点之间线性过渡。
/// 进度 = `age / (duration - 1 tick)`（原版 `mParticleTimeValue`）。
///
/// 挂哪：`BattleMap` 的 `Terrain` 层（泳池水面之后、植物之前），坐标 = 原版 800x600 板坐标。
/// 只给**白天**泳池挂（浓雾 / 夜晚泳池原版没有这一层）。
///
/// 移植自 `src/battle/lawn/pool_sparkly.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PoolSparkly : Node2D
{
	public const string TEXTURE = "res://pak/particles/PoolSparkly.png";

	/// <summary>
	/// 系统原点（原版 `AddTodParticle(450, 295, ...)`）
	/// </summary>
	public static readonly Vector2 ORIGIN = new Vector2(450.0f, 295.0f);

	/// <summary>
	/// `ParticleAlpha .8`：每颗恒定不透明度
	/// </summary>
	public const float ALPHA = 0.8f;

	/// <summary>
	/// 原版逻辑帧率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 两个发射器（`PoolSparkly.xml` 逐项翻译；`Vector2` = [min, max] 区间）
	/// </summary>
	public static readonly Godot.Collections.Array<GodotDictionary> EMITTERS = new Godot.Collections.Array<GodotDictionary>
	{
		new GodotDictionary
		{
			{ (Variant)"rate", (Variant)150.0f },
			{ (Variant)"duration", (Variant)new Vector2(20.0f, 80.0f) },
			{ (Variant)"box_x", (Variant)new Vector2(0.0f, 290.0f) },
			{ (Variant)"box_y", (Variant)new Vector2(0.0f, 135.0f) },
			{ (Variant)"skew_x", (Variant)(-0.3f) },
			{ (Variant)"velocity_x", (Variant)new Vector2(0.0f, -10.0f) },
			{ (Variant)"velocity_y", (Variant)new Vector2(-2.0f, 2.0f) },
			{ (Variant)"scale_keys", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.3f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.1f, (Variant)0.4f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.5f, (Variant)0.5f, (Variant)1.0f }, (Variant)new GodotArray { (Variant)0.9f, (Variant)0.4f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.3f, (Variant)0.6f } } },
		},
		new GodotDictionary
		{
			{ (Variant)"rate", (Variant)20.0f },
			{ (Variant)"duration", (Variant)new Vector2(20.0f, 60.0f) },
			{ (Variant)"box_x", (Variant)new Vector2(-330.0f, 260.0f) },
			{ (Variant)"box_y", (Variant)new Vector2(0.0f, 135.0f) },
			{ (Variant)"skew_x", (Variant)0.0f },
			{ (Variant)"velocity_x", (Variant)new Vector2(0.0f, -5.0f) },
			{ (Variant)"velocity_y", (Variant)new Vector2(-2.0f, 2.0f) },
			{ (Variant)"scale_keys", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.3f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.2f, (Variant)0.4f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.5f, (Variant)0.5f, (Variant)1.0f }, (Variant)new GodotArray { (Variant)0.8f, (Variant)0.4f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.3f, (Variant)0.6f } } },
		},
	};

	private Texture2D _texture = null;

	private Vector2 _cel = Vector2.One;

	private System.Collections.Generic.List<Sparkle> _sparkles = new System.Collections.Generic.List<Sparkle> {  };

	/// <summary>
	/// 每个发射器的 SpawnRate 余量
	/// </summary>
	private Godot.Collections.Array<float> _spawn_accum = new Godot.Collections.Array<float> {  };

	/// <summary>
	/// 往 [param parent]（`BattleMap.get_terrain()`）挂一套波光；取不到贴图返回 null
	/// </summary>
	public static PoolSparkly attach(Node parent)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:86");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:99");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:109");
	}

	/// <summary>
	/// 按 `SpawnRate`（每秒）把余量积成整数个新粒子
	/// </summary>
	public void _emit(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:125");
	}

	/// <summary>
	/// 造一颗：发射器盒子里随机取点（带 skew），再抽速度 / 寿命 / 缩放插值
	/// </summary>
	public Sparkle _make_sparkle(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:137");
	}

	public override void _Draw()
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:157");
	}

	/// <summary>
	/// 区间缩放轨道取值：进度 = `age / (duration - 1 tick)`，节点之间线性过渡
	/// </summary>
	public float _scale_at(Sparkle sparkle)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:168");
	}

	/// <summary>
	/// 一个节点存 [进度, 低, 高]：按这颗粒子的固定插值取区间里的一个点
	/// </summary>
	public static float _range_at(GodotArray key, float interp)
	{
		throw new NotImplementedException("TODO 移植 src/battle/lawn/pool_sparkly.gd:188");
	}

	public class Sparkle
	{
		/// <summary>
		/// 属于哪个发射器（`EMITTERS` 下标）
		/// </summary>
		public int emitter = 0;
		/// <summary>
		/// 相对系统原点的位置
		/// </summary>
		public Vector2 offset = Vector2.Zero;
		/// <summary>
		/// 速度（px/秒）
		/// </summary>
		public Vector2 velocity = Vector2.Zero;
		/// <summary>
		/// 已经活了多少秒
		/// </summary>
		public float age = 0.0f;
		/// <summary>
		/// 总共能活多少秒
		/// </summary>
		public float duration = 0.1f;
		/// <summary>
		/// 缩放区间的插值（原版 `FloatTrackEvaluate` 的 `theInterp`），整条命不变
		/// </summary>
		public float interp = 0.0f;
	}
}
