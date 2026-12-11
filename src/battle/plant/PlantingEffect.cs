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
	/// 取 <see cref="RenderLayers.WORLD_TOP"/>：行实体最高 `5 * 50 + 46 = 296`，留足余量。
	/// </summary>
	public const int Z_INDEX = RenderLayers.WORLD_TOP;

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
	private bool _play_sound = true;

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
	public static PlantingEffect spawn(Node parent, Vector2 plant_anchor, StringName plant_id, bool in_pool, bool on_roof, bool play_sound = true)
	{
		if (parent == null)
		{
			return null;
		}
		string foley = PLANT_FOLEY;
		GodotDictionary definition = DIRT;
		if (in_pool)
		{
			foley = PLANT_WATER_FOLEY;
			definition = WATER;
		}
		else if (plant_id == FLOWER_POT_ID && on_roof)
		{
			// 原版：`BACKGROUND_5_ROOF` / `BACKGROUND_6_BOSS` 上种花盆走陶瓷音效这一支
			_play_foley(CERAMIC_FOLEY);
			return null;
		}
		var effect = new PlantingEffect();
		effect.Name = "PlantingEffect";
		effect._definition = definition;
		effect._foley = foley;
		effect._play_sound = play_sound;
		effect.Position = plant_anchor + _offset_for(plant_id);
		parent.AddChild(effect);
		return effect;
	}

	#endregion

	public override void _Ready()
	{
		ZIndex = Z_INDEX;
		if (_play_sound)
		{
			_play_foley(_foley);
		}
		if (!_setup_particles())
		{
			QueueFree();
			return;
		}
		SetProcess(true);
	}

	#region 装配

	/// <summary>
	/// 取贴图、切帧、撒第一批粒子；取不到贴图返回 false（已打日志）
	/// </summary>
	public bool _setup_particles()
	{
		string path = _definition.ContainsKey("texture") ? _definition["texture"].AsString() : "";
		_texture = AssetRegistry.get_texture(path);
		if (_texture == null)
		{
			Log.Error($"种植特效：取不到粒子贴图 {path}");
			return false;
		}
		int cols = Math.Max(_definition.ContainsKey("cols") ? _definition["cols"].AsInt32() : 1, 1);
		int rows = Math.Max(_definition.ContainsKey("rows") ? _definition["rows"].AsInt32() : 1, 1);
		Vector2 texture_size = _texture.GetSize();
		_cel_size = new Vector2(texture_size.X / (float)cols, texture_size.Y / (float)rows);
		int frames = Math.Min(_definition.ContainsKey("frames") ? _definition["frames"].AsInt32() : cols, cols);
		int row = Math.Clamp(_definition.ContainsKey("row") ? _definition["row"].AsInt32() : 0, 0, rows - 1);
		_regions.Clear();
		for (int frame = 0; frame < frames; frame++)
		{
			_regions.Add(new Rect2(new Vector2((float)frame * _cel_size.X, (float)row * _cel_size.Y),
				_cel_size));
		}
		if (_regions.Count == 0)
		{
			Log.Error($"种植特效：帧表为空（{path}）");
			return false;
		}
		// 原版一次「补足到 SpawnMinActive 个」，这批粒子同时出生、各自的随机量互不相同
		int count = _definition.ContainsKey("count") ? _definition["count"].AsInt32() : 1;
		for (int i = 0; i < count; i++)
		{
			_particles.Add(_make_particle());
		}
		QueueRedraw();
		return true;
	}

	/// <summary>
	/// 造一颗粒子：随机帧 / 随机缩放 / 随机发射角与初速 / 随机自转；建完当帧先走一步
	/// （原版 `SpawnParticle()` 末尾会调一次 `UpdateParticle()`）
	/// </summary>
	public Particle _make_particle()
	{
		var particle = new Particle();
		float angle = Mathf.DegToRad(_randf_range(
			_def_float("angle_min", 0.0f), _def_float("angle_max", 0.0f)));
		Vector2 direction = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
		float radius = _randf_range(_def_float("radius_min", 0.0f), _def_float("radius_max", 0.0f));
		float speed = _randf_range(_def_float("speed_min", 0.0f), _def_float("speed_max", 0.0f));
		particle.region = _regions[(int)(GD.Randi() % (uint)_regions.Count)];
		particle.offset = direction * radius;
		particle.velocity = direction * speed;
		particle.scale = _randf_range(_def_float("scale_min", 1.0f), _def_float("scale_max", 1.0f));
		if (_definition.ContainsKey("random_launch_spin") && _definition["random_launch_spin"].AsBool())
		{
			particle.spin = GD.Randf() * Mathf.Tau;
		}
		particle.spin_speed = Mathf.DegToRad(_randf_range(
			_def_float("spin_min", 0.0f), _def_float("spin_max", 0.0f)));
		particle.duration = Mathf.Max(_def_float("duration", 1.0f), 1.0f) / TICKS_PER_SECOND;
		_advance(particle, 1.0f / TICKS_PER_SECOND);
		return particle;
	}

	/// <summary>
	/// 原版落点偏移：格子左上 + (41, 74)，睡莲 / 花盆再往下压
	/// </summary>
	public static Vector2 _offset_for(StringName plant_id)
	{
		Vector2 offset = EFFECT_OFFSET;
		if (plant_id == LILY_PAD_ID)
		{
			offset.Y += LILYPAD_EXTRA_Y;
		}
		else if (plant_id == FLOWER_POT_ID)
		{
			offset.Y += FLOWERPOT_EXTRA_Y;
		}
		return offset;
	}

	/// <summary>
	/// 播一条 foley（走 `AssetRegistry` 缓存 + 音效池）
	/// </summary>
	public static void _play_foley(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return;
		}
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
	}

	/// <summary>
	/// 参数表取 float（缺字段时给默认值；`DIRT` / `WATER` 是常量表，正常不会缺）
	/// </summary>
	private float _def_float(string key, float fallback)
	{
		return _definition.ContainsKey(key) ? _definition[key].AsSingle() : fallback;
	}

	/// <summary>
	/// 区间随机 float（`GD.RandRange` 返回 double，这里统一折成 float）
	/// </summary>
	private static float _randf_range(float from, float to)
	{
		return (float)GD.RandRange((double)from, (double)to);
	}

	#endregion

	#region 推进

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		if (dt <= 0.0f)
		{
			return;
		}
		_system_age += dt;
		_alpha = _evaluate_alpha();
		var alive = new System.Collections.Generic.List<Particle>();
		foreach (Particle particle in _particles)
		{
			if (_advance(particle, dt))
			{
				alive.Add(particle);
			}
		}
		_particles = alive;
		if (_particles.Count == 0)
		{
			QueueFree();
			return;
		}
		QueueRedraw();
	}

	/// <summary>
	/// 推进一颗粒子（顺序照原版 `TodParticleEmitter::UpdateParticle()`）；
	/// 返回 false = 这一颗到此为止（原版把粒子从发射器里删掉）
	/// </summary>
	public bool _advance(Particle particle, float delta)
	{
		if (particle.age >= particle.duration)
		{
			return false;
		}
		// 粒子场：先摩擦（速度 ×(1-f)，折成秒就是 `(1-f)^(delta*100)`），后加速度
		// （原版每 tick `mVelocity += 0.01a`，折成 px/秒² 要 ×100，见文件头）
		float tick_step = delta * TICKS_PER_SECOND;
		particle.velocity = new Vector2(
			particle.velocity.X * Mathf.Pow(1.0f - _def_float("friction_x", 0.0f), tick_step),
			particle.velocity.Y * Mathf.Pow(1.0f - _def_float("friction_y", 0.0f), tick_step));
		particle.velocity += new Vector2(_def_float("accel_x", 0.0f), _def_float("accel_y", 0.0f))
			* TICKS_PER_SECOND * delta;
		particle.offset += particle.velocity * delta;
		particle.spin += particle.spin_speed * delta;
		particle.age += delta;
		return true;
	}

	/// <summary>
	/// 原版 `SystemAlpha` 轨道：`alpha_fade_from`（0.85）之前恒 1，之后线性淡到 0
	/// </summary>
	public float _evaluate_alpha()
	{
		float fade_from = Mathf.Clamp(_def_float("alpha_fade_from", 1.0f), 0.0f, 1.0f);
		float system_duration = Mathf.Max(_def_float("system_duration", 1.0f), 2.0f)
			/ TICKS_PER_SECOND;
		float value = Mathf.Clamp(_system_age / Mathf.Max(system_duration - 1.0f / TICKS_PER_SECOND,
			1.0f / TICKS_PER_SECOND), 0.0f, 1.0f);
		if (value <= fade_from)
		{
			return 1.0f;
		}
		if (fade_from >= 1.0f)
		{
			return 1.0f;
		}
		return 1.0f - (value - fade_from) / (1.0f - fade_from);
	}

	#endregion

	#region 绘制

	/// <summary>
	/// 每颗粒子画一张居中、旋转、缩放的 cel（原版 `RenderParticle()` 的变换）
	/// </summary>
	public override void _Draw()
	{
		if (_texture == null)
		{
			return;
		}
		Color color = new Color(1.0f, 1.0f, 1.0f, _alpha);
		foreach (Particle particle in _particles)
		{
			DrawSetTransform(particle.offset, particle.spin,
				new Vector2(particle.scale, particle.scale));
			DrawTextureRectRegion(_texture,
				new Rect2(-_cel_size * 0.5f, _cel_size), particle.region, color);
		}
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
