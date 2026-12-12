using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 末日菇的爆炸特效（原版 `PARTICLE_DOOM`）：`pak/particles/Doom.xml` 里 11 条发射器**逐条照抄**，
/// 按原版 `TodParticleSystem` 的 **100 tick/秒** 步进，不按渲染帧近似。
///
/// 为什么不复用 <see cref="TodParticle"/>：那套是给「按秒折算」的常规特效用的通用壳，参数表只覆盖
/// 到「起点 / 终点」两档；而末日菇这套的观感全压在几个必须逐 tick 对上的细节上：
///   · `ParticleAlpha 1,90 0` = 前 90%（= 1.35 秒）全不透明、最后 10% 才淡 —— 写成「整段线性淡」就糊；
///   · `FieldType Position` 是**加轨道求值差量**，且原版第一 tick 的「上次值」按 0 算（`FloatTrackEvaluateFromLastTime`
///     遇到 `mParticleLastTimeValue = -1` 直接返回 0）。所以 `Position Y 35 15` 是「起手先 +35，再走到 +15」；
///     少这一下菌柄（`DoomStem`）就整体抬高 35px —— 字下方那截柱子缩回字底下、花边中间只剩弹坑。
///   · `FieldType Shake` 是「先撤上一 tick 的随机偏移、再抽这一 tick 的」，振幅走轨道；
///     `DoomWord` 的 `Shake X 2 / Y 2` 只给了一个节点 = 整段寿命**恒抖 2px**（不是收到 0）。
///   · `ParticleBrightness` 逐粒子抽一次、只乘 RGB 不动 alpha，`DoomMushroomUnderCap` 亮、外圈几朵暗，
///     云才会「深浅交错」。
///   · `AnimationRate 5` + `ImageFrames 3` = 底座一圈花边按 15fps 抖。
///
/// 坐标口径：节点摆在爆炸原点（植物中心，原版 `mX + mWidth/2, mY + mHeight/2`），粒子坐标一律相对它。
/// 图层：原版 `RENDER_LAYER_TOP`，也就是压在所有行实体之上。
///
/// 原版对照：`Sexy.TodLib/TodParticle.cpp` 的 `SpawnParticle()` / `UpdateParticle()` / `UpdateParticleField()` /
/// `GetRenderParams()` / `RenderParticle()`，字段解析 `Definition.cpp` 的 `DefinitionReadFloatTrackField()`
/// （轨道时间 `mTime = 值 * 0.01`，缺时间的节点按前后时间戳摊平）。
/// </summary>
public partial class DoomExplosion : Node2D
{
	/// <summary>原版 tick 频率（`Board::Update` 每 10 毫秒一次）</summary>
	public const float TICKS_PER_SECOND = 100.0f;
	public const float TICK_SECONDS = 1.0f / TICKS_PER_SECOND;

	/// <summary>`Doom.xml` 里 11 条发射器的 `SystemDuration` 全都是 400 tick（4 秒）</summary>
	public const int SYSTEM_TICKS = 400;

	/// <summary>`ParticleDuration 150` = 1.5 秒（花边 / 菌柄 / 云 / 字都是它）</summary>
	public const int PARTICLE_TICKS = 150;

	/// <summary>`DoomFlash` 的 `ParticleDuration 50` = 0.5 秒</summary>
	public const int FLASH_TICKS = 50;

	/// <summary>全屏闪的边长（原版 `ParticleScale 1600` 的白像素；板坐标 800×600 足够盖满）</summary>
	public const float FLASH_SIZE = 1600.0f;

	#region 轨道

	/// <summary>
	/// 一条原版浮点轨道：节点 `(低值, 高值, 时间)`，每颗粒子出生抽一个 `interp`，
	/// 节点值 = `Lerp(低, 高, interp)`，节点之间线性插值（Doom.xml 全是线性 / 常量）。
	/// </summary>
	private sealed class Track
	{
		private readonly float[] _low;
		private readonly float[] _high;
		private readonly float[] _time;

		private Track(float[] low, float[] high, float[] time)
		{
			_low = low;
			_high = high;
			_time = time;
		}

		public static Track Of(params (float Low, float High, float Time)[] nodes)
		{
			var low = new float[nodes.Length];
			var high = new float[nodes.Length];
			var time = new float[nodes.Length];
			for (int i = 0; i < nodes.Length; i++)
			{
				low[i] = nodes[i].Low;
				high[i] = nodes[i].High;
				time[i] = nodes[i].Time;
			}
			return new Track(low, high, time);
		}

		public float at(float value, float interp)
		{
			if (value <= _time[0])
			{
				return Mathf.Lerp(_low[0], _high[0], interp);
			}
			for (int i = 1; i < _time.Length; i++)
			{
				if (value <= _time[i])
				{
					float span = _time[i] - _time[i - 1];
					float fraction = span <= 0.00001f ? 1.0f : (value - _time[i - 1]) / span;
					float left = Mathf.Lerp(_low[i - 1], _high[i - 1], interp);
					float right = Mathf.Lerp(_low[i], _high[i], interp);
					return Mathf.Lerp(left, right, fraction);
				}
			}
			return Mathf.Lerp(_low[^1], _high[^1], interp);
		}
	}

	/// <summary>缺省轨道 = 常量 1（原版 `FloatTrackSetDefault(..., 1.0f)`）</summary>
	private static readonly Track One = Track.Of((1.0f, 1.0f, 0.0f));

	/// <summary>`ParticleAlpha 1,90 0`：1 @0.9 → 0 @1.0，前面持平</summary>
	private static readonly Track FadeLate90 = Track.Of((1.0f, 1.0f, 0.9f), (0.0f, 0.0f, 1.0f));

	/// <summary>`ParticleAlpha 1,80 0`（`DoomWord`）：1 @0.8 → 0 @1.0</summary>
	private static readonly Track FadeLate80 = Track.Of((1.0f, 1.0f, 0.8f), (0.0f, 0.0f, 1.0f));

	/// <summary>`Shake 2 0`：2 @0 → 0 @1（抖着收到不抖）</summary>
	private static readonly Track ShakeDecay = Track.Of((2.0f, 2.0f, 0.0f), (0.0f, 0.0f, 1.0f));

	/// <summary>`Shake 2`：单节点 = 整段寿命恒 2px</summary>
	private static readonly Track ShakeSteady = Track.Of((2.0f, 2.0f, 0.0f));

	#endregion

	#region 参数表（Doom.xml 逐条）

	private enum Shape
	{
		Point,
		Box,
		Circle,
	}

	private sealed class Def
	{
		public readonly string Name;
		public readonly string Path;
		public int Cols = 1;
		public int Frames = 1;
		public int Duration = PARTICLE_TICKS;
		public Shape Shape = Shape.Point;
		public float BoxX0;
		public float BoxX1;
		public float BoxY0;
		public float BoxY1;
		public float Radius0;
		public float Radius1;
		public float OffsetX;
		public float OffsetY;
		public float SystemX;
		public float SystemY;
		public int Count = 1;
		public Track Scale = One;
		public Track Stretch = One;
		public Track Alpha = One;
		public Track Brightness = One;
		public Track Spin = null;
		public Track PosY = null;
		public Track ShakeX = null;
		public Track ShakeY = null;
		public Track Red = One;
		public Track Green = One;
		public Track Blue = One;
		public float AnimationRate = 0.0f;
		public bool RandomLaunchSpin = false;
		public bool FullScreen = false;

		public Def(string name, string path)
		{
			Name = name;
			Path = path;
		}
	}

	/// <summary>伞盖云 / 菌柄 / 底座 / 字共用的贴图（云那张 147×157 被 8 条发射器复用）</summary>
	private const string CAP_PATH = "res://pak/particles/DoomShroom_Explosion_Top.png";

	private static readonly Def[] Defs =
	{
		/* ---- DoomStem：1 颗柱子，起手 +35（贴到地上），一路收到 +15；缩 1.15→0.9、压扁 0.6→1 ---- */
		new Def("DoomStem", "res://pak/particles/DoomShroom_Explosion_Stem.png")
		{
			Duration = PARTICLE_TICKS,
			OffsetY = -75.0f,
			Scale = Track.Of((1.15f, 1.15f, 0.0f), (0.9f, 0.9f, 1.0f)),
			Stretch = Track.Of((0.6f, 0.6f, 0.0f), (1.0f, 1.0f, 1.0f)),
			Alpha = FadeLate90,
			ShakeX = ShakeDecay,
			ShakeY = ShakeDecay,
			PosY = Track.Of((35.0f, 35.0f, 0.0f), (15.0f, 15.0f, 1.0f)),
		},
		/* ---- DoomBase：底座那圈花边，3 帧按 15fps 抖 ---- */
		new Def("DoomBase", "res://pak/particles/DoomShroom_Explosion_Base.png")
		{
			Duration = PARTICLE_TICKS,
			Cols = 3,
			Frames = 3,
			OffsetX = -4.0f,
			OffsetY = 10.0f,
			AnimationRate = 5.0f,
			Alpha = FadeLate90,
			ShakeX = ShakeDecay,
			ShakeY = ShakeDecay,
		},
		/* ---- 伞下 8 颗小云：盒子 [-70 70]×[0 10]，原点抬到 -60，往上飘 130 ---- */
		new Def("DoomMushroomUnderCap", CAP_PATH)
		{
			Duration = PARTICLE_TICKS,
			Shape = Shape.Box,
			BoxX0 = -70.0f,
			BoxX1 = 70.0f,
			BoxY0 = 0.0f,
			BoxY1 = 10.0f,
			SystemY = -60.0f,
			Count = 8,
			Scale = Track.Of((0.3f, 0.4f, 0.0f)),
			Brightness = Track.Of((0.7f, 1.0f, 0.0f)),
			Spin = Track.Of((200.0f, 300.0f, 0.0f)),
			PosY = Track.Of((0.0f, 0.0f, 0.0f), (-130.0f, -130.0f, 1.0f)),
			RandomLaunchSpin = true,
			Alpha = FadeLate90,
		},
		/* ---- 左侧 2 颗（暗一档），圆心 (-90,-120)，半径 1~20，顺时针 ---- */
		new Def("DoomMushroomLeft", CAP_PATH)
		{
			Duration = PARTICLE_TICKS,
			Shape = Shape.Circle,
			SystemX = -90.0f,
			SystemY = -120.0f,
			Radius0 = 1.0f,
			Radius1 = 20.0f,
			Count = 2,
			Scale = Track.Of((0.5f, 0.6f, 0.0f)),
			Brightness = Track.Of((0.3f, 0.6f, 0.0f)),
			Spin = Track.Of((200.0f, 300.0f, 0.0f)),
			PosY = Track.Of((0.0f, 0.0f, 0.0f), (-60.0f, -60.0f, 1.0f)),
			RandomLaunchSpin = true,
			Alpha = FadeLate90,
		},
		/* ---- 右侧 2 颗，圆心 (90,-120)，半径 1~30，逆时针 ---- */
		new Def("DoomMushroomRight", CAP_PATH)
		{
			Duration = PARTICLE_TICKS,
			Shape = Shape.Circle,
			SystemX = 90.0f,
			SystemY = -120.0f,
			Radius0 = 1.0f,
			Radius1 = 30.0f,
			Count = 2,
			Scale = Track.Of((0.5f, 0.6f, 0.0f)),
			Brightness = Track.Of((0.3f, 0.6f, 0.0f)),
			Spin = Track.Of((-300.0f, -200.0f, 0.0f)),
			PosY = Track.Of((0.0f, 0.0f, 0.0f), (-60.0f, -60.0f, 1.0f)),
			RandomLaunchSpin = true,
			Alpha = FadeLate90,
		},
		/* ---- 中左 2 颗，圆心 (-40,-140)，半径 1~30 ---- */
		new Def("DoomMushroomCenterLeft", CAP_PATH)
		{
			Duration = PARTICLE_TICKS,
			Shape = Shape.Circle,
			SystemX = -40.0f,
			SystemY = -140.0f,
			Radius0 = 1.0f,
			Radius1 = 30.0f,
			Count = 2,
			Scale = Track.Of((0.6f, 0.7f, 0.0f)),
			Brightness = Track.Of((0.3f, 0.6f, 0.0f)),
			Spin = Track.Of((200.0f, 300.0f, 0.0f)),
			PosY = Track.Of((0.0f, 0.0f, 0.0f), (-60.0f, -60.0f, 1.0f)),
			RandomLaunchSpin = true,
			Alpha = FadeLate90,
		},
		/* ---- 中右 2 颗，圆心 (40,-140)，半径 1~20，逆时针 ---- */
		new Def("DoomMushroomCenterRight", CAP_PATH)
		{
			Duration = PARTICLE_TICKS,
			Shape = Shape.Circle,
			SystemX = 40.0f,
			SystemY = -140.0f,
			Radius0 = 1.0f,
			Radius1 = 20.0f,
			Count = 2,
			Scale = Track.Of((0.6f, 0.7f, 0.0f)),
			Brightness = Track.Of((0.3f, 0.6f, 0.0f)),
			Spin = Track.Of((-300.0f, -200.0f, 0.0f)),
			PosY = Track.Of((0.0f, 0.0f, 0.0f), (-60.0f, -60.0f, 1.0f)),
			RandomLaunchSpin = true,
			Alpha = FadeLate90,
		},
		/* ---- 顶 2 颗，圆心 (0,-160)，半径 0~10，转得慢一点（100~200） ---- */
		new Def("DoomMushroomTopCenter", CAP_PATH)
		{
			Duration = PARTICLE_TICKS,
			Shape = Shape.Circle,
			SystemY = -160.0f,
			Radius0 = 0.0f,
			Radius1 = 10.0f,
			Count = 2,
			Scale = Track.Of((0.6f, 0.8f, 0.0f)),
			Brightness = Track.Of((0.3f, 0.6f, 0.0f)),
			Spin = Track.Of((100.0f, 200.0f, 0.0f)),
			PosY = Track.Of((0.0f, 0.0f, 0.0f), (-60.0f, -60.0f, 1.0f)),
			RandomLaunchSpin = true,
			Alpha = FadeLate90,
		},
		/* ---- 正中 1 颗（压在伞心），圆心 (0,-100)，逆时针 ---- */
		new Def("DoomMushroomMiddleCenter", CAP_PATH)
		{
			Duration = PARTICLE_TICKS,
			Shape = Shape.Circle,
			SystemY = -100.0f,
			Radius0 = 0.0f,
			Radius1 = 10.0f,
			Count = 1,
			Scale = Track.Of((0.6f, 0.8f, 0.0f)),
			Brightness = Track.Of((0.3f, 0.6f, 0.0f)),
			Spin = Track.Of((-200.0f, -100.0f, 0.0f)),
			PosY = Track.Of((0.0f, 0.0f, 0.0f), (-60.0f, -60.0f, 1.0f)),
			RandomLaunchSpin = true,
			Alpha = FadeLate90,
		},
		/* ---- DoomWord：「轰隆!!」，200×200 的整块贴图（字形只占 y 48..128），恒抖 2px ---- */
		new Def("DoomWord", "res://pak/particles/Doom.png")
		{
			Duration = PARTICLE_TICKS,
			OffsetY = -20.0f,
			Alpha = FadeLate80,
			ShakeX = ShakeSteady,
			ShakeY = ShakeSteady,
		},
		/* ---- DoomFlash：原版 `FullScreen 1` 铺满屏幕的闪光，颜色 1,.6,.4 → 收，0.5 秒淡完 ---- */
		new Def("DoomFlash", "res://pak/particles/WhitePixel.png")
		{
			Duration = FLASH_TICKS,
			FullScreen = true,
			Scale = Track.Of((FLASH_SIZE, FLASH_SIZE, 0.0f)),
			Alpha = Track.Of((1.0f, 1.0f, 0.0f), (0.0f, 0.0f, 1.0f)),
			Red = Track.Of((1.0f, 1.0f, 0.0f), (0.6f, 0.6f, 1.0f)),
			Green = Track.Of((1.0f, 1.0f, 0.0f), (0.0f, 0.0f, 1.0f)),
			Blue = Track.Of((1.0f, 1.0f, 0.0f), (0.4f, 0.4f, 1.0f)),
		},
	};

	#endregion

	private sealed class Particle
	{
		public int Age;
		public int Duration;
		public float TimeValue = -1.0f;
		public float LastTimeValue = -1.0f;
		public Vector2 Pos;
		public float Spin;
		public float SpinVelocity;
		public float AnimTime;
		public int Frame;
		public float Scale = 1.0f;
		public float Stretch = 1.0f;
		public float Alpha = 1.0f;
		public float Brightness = 1.0f;
		public float Red = 1.0f;
		public float Green = 1.0f;
		public float Blue = 1.0f;
		public int Id;
		public float InterpScale;
		public float InterpStretch;
		public float InterpAlpha;
		public float InterpBrightness;
		public float InterpSpin;
		public float InterpPosY;
		public float InterpShakeX;
		public float InterpShakeY;
		public float InterpRed;
		public float InterpGreen;
		public float InterpBlue;
	}

	private sealed class Emitter
	{
		public Def Config;
		public Texture2D Texture;
		public Vector2 Cel;
		public List<Particle> Particles = new List<Particle> {  };
		public int Age = -1;
		public int Spawned;
		public float TimeValue = -1.0f;
		public float LastTimeValue = -1.0f;
	}

	private readonly List<Emitter> _emitters = new List<Emitter> {  };

	private float _accumulator = 0.0f;

	private int _particle_serial = 0;

	#region 对外入口

	/// <summary>
	/// 在 [param at]（爆炸原点 = 植物中心）播一次末日菇爆炸；播完自毁。
	///
	/// [param parent] 挂哪：植物所在那层（`BattleMap` 的草坪层，坐标 = 原版板坐标）
	/// </summary>
	public static DoomExplosion play(Node parent, Vector2 at)
	{
		if (parent == null)
		{
			return null;
		}
		var effect = new DoomExplosion
		{
			Name = "DoomExplosion",
			Position = at,
		};
		parent.AddChild(effect);
		return effect;
	}

	#endregion

	public override void _Ready()
	{
		ZIndex = RenderLayers.clamp(RenderLayers.WORLD_TOP);
		foreach (Def def in Defs)
		{
			Texture2D texture = AssetRegistry.get_texture(def.Path);
			if (texture == null)
			{
				Log.Error($"末日菇特效：取不到贴图 {def.Path}");
				continue;
			}
			Vector2 size = texture.GetSize();
			int cols = Mathf.Max(def.Cols, 1);
			var emitter = new Emitter
			{
				Config = def,
				Texture = texture,
				Cel = new Vector2(size.X / cols, size.Y),
			};
			_emitters.Add(emitter);
		}
		/* 原版 `TodEmitterInitialize()` 末尾就直接 `Update()` 一次：第一 tick 的粒子在出生那一刻就摆好 */
		_tick();
		QueueRedraw();
	}

	public override void _Process(double delta)
	{
		_accumulator += (float)delta;
		int steps = 0;
		while (_accumulator >= TICK_SECONDS && steps < 10)
		{
			_accumulator -= TICK_SECONDS;
			_tick();
			steps++;
		}
		if (steps > 0)
		{
			QueueRedraw();
		}
		if (!_has_work())
		{
			QueueFree();
		}
	}

	/// <summary>后面还有没有事要干（有粒子没死，或者还有发射器没撒完）</summary>
	private bool _has_work()
	{
		foreach (Emitter emitter in _emitters)
		{
			if (emitter.Particles.Count > 0 || emitter.Spawned < emitter.Config.Count)
			{
				return true;
			}
		}
		return false;
	}

	#region 逐 tick 模拟（TodParticleEmitter::Update）

	private void _tick()
	{
		foreach (Emitter emitter in _emitters)
		{
			if (emitter.Age >= SYSTEM_TICKS - 1)
			{
				continue;
			}
			emitter.Age++;
			emitter.TimeValue = emitter.Age / (float)(SYSTEM_TICKS - 1);
			/* 系统场 `SystemPosition`：常量轨道，第一 tick 的「上次值」按 0 算，等于整体挪过去一次 */
			for (int i = emitter.Particles.Count - 1; i >= 0; i--)
			{
				if (!_update_particle(emitter, emitter.Particles[i]))
				{
					emitter.Particles.RemoveAt(i);
				}
			}
			_spawn(emitter);
			emitter.LastTimeValue = emitter.TimeValue;
		}
	}

	/// <summary>照原版 `SpawnParticle()`：抽插值 → 摆位 → 抽初速 / 自转 / 帧 → 立刻 `UpdateParticle()`</summary>
	private void _spawn(Emitter emitter)
	{
		Def def = emitter.Config;
		int alive = emitter.Particles.Count;
		int need = def.Count - alive;
		int room = def.Count - emitter.Spawned;
		int count = Mathf.Min(need, room);
		for (int i = 0; i < count; i++)
		{
			var particle = new Particle
			{
				Duration = def.Duration,
				Id = _particle_serial++,
				InterpScale = GD.Randf(),
				InterpStretch = GD.Randf(),
				InterpAlpha = GD.Randf(),
				InterpBrightness = GD.Randf(),
				InterpSpin = GD.Randf(),
				InterpPosY = GD.Randf(),
				InterpShakeX = GD.Randf(),
				InterpShakeY = GD.Randf(),
				InterpRed = GD.Randf(),
				InterpGreen = GD.Randf(),
				InterpBlue = GD.Randf(),
			};
			/* 发射形状：`LaunchAngle` 缺省 0（`FloatTrackIsConstantZero`）→ 角度取 0~2π */
			float angle = GD.Randf() * Mathf.Tau;
			Vector2 shape = Vector2.Zero;
			switch (def.Shape)
			{
				case Shape.Box:
					shape = new Vector2(
						Mathf.Lerp(def.BoxX0, def.BoxX1, GD.Randf()),
						Mathf.Lerp(def.BoxY0, def.BoxY1, GD.Randf()));
					break;
				case Shape.Circle:
					float radius = Mathf.Lerp(def.Radius0, def.Radius1, GD.Randf());
					shape = new Vector2(Mathf.Sin(angle) * radius, Mathf.Cos(angle) * radius);
					break;
			}
			particle.Pos = new Vector2(def.SystemX + shape.X + def.OffsetX, def.SystemY + shape.Y + def.OffsetY);
			/* `RandomLaunchSpin`：初始自转在 [0, 2π) 里抽一个 */
			particle.Spin = def.RandomLaunchSpin ? GD.Randf() * Mathf.Tau : 0.0f;
			particle.SpinVelocity = 0.0f;
			particle.AnimTime = 0.0f;
			particle.Frame = 0;
			emitter.Spawned++;
			emitter.Particles.Add(particle);
			_update_particle(emitter, particle);
		}
	}

	/// <summary>照原版 `UpdateParticle()` + `UpdateParticleField()`：场 → 位移 → 自转 → 动画 → 年龄</summary>
	private bool _update_particle(Emitter emitter, Particle particle)
	{
		if (particle.Age >= particle.Duration)
		{
			/* 没写 `OnDuration`、也没有交叉混合：到点直接删 */
			return false;
		}
		Def def = emitter.Config;
		particle.TimeValue = particle.Age / (particle.Duration - 1.0f);
		/* `Doom.xml` 只用到两种粒子场：Stem 是 `Shake` 然后 `Position`，Word 只有 `Shake` */
		if (def.ShakeX != null || def.ShakeY != null)
		{
			float x = def.ShakeX != null ? def.ShakeX.at(particle.TimeValue, particle.InterpShakeX) : 0.0f;
			float y = def.ShakeY != null ? def.ShakeY.at(particle.TimeValue, particle.InterpShakeY) : 0.0f;
			float lastX = particle.LastTimeValue < 0.0f || def.ShakeX == null
				? 0.0f : def.ShakeX.at(particle.LastTimeValue, particle.InterpShakeX);
			float lastY = particle.LastTimeValue < 0.0f || def.ShakeY == null
				? 0.0f : def.ShakeY.at(particle.LastTimeValue, particle.InterpShakeY);
			/* 先撤上一 tick 的随机量、再抽这一 tick 的（原版就是靠这一减一加保持不漂） */
			particle.Pos.X -= lastX * _shake_rand(particle.Id, particle.Age - 1, 0);
			particle.Pos.Y -= lastY * _shake_rand(particle.Id, particle.Age - 1, 1);
			particle.Pos.X += x * _shake_rand(particle.Id, particle.Age, 0);
			particle.Pos.Y += y * _shake_rand(particle.Id, particle.Age, 1);
		}
		if (def.PosY != null)
		{
			float y = def.PosY.at(particle.TimeValue, particle.InterpPosY);
			float lastY = particle.LastTimeValue < 0.0f ? 0.0f : def.PosY.at(particle.LastTimeValue, particle.InterpPosY);
			particle.Pos.Y += y - lastY;
		}
		/* `ParticleSpinSpeed` 是「度/tick」，`*0.01` 之后再转弧度（`TodParticle.cpp` 646 行） */
		if (def.Spin != null)
		{
			particle.Spin += Mathf.DegToRad(def.Spin.at(particle.TimeValue, particle.InterpSpin) * 0.01f);
		}
		particle.Spin += particle.SpinVelocity;
		if (def.AnimationRate > 0.0f)
		{
			/* `AnimationRate 5` = 每 tick 0.05 个循环 → 3 帧图按 15fps 抖（原版 `RenderParticle()` 的取帧） */
			particle.AnimTime += def.AnimationRate * 0.01f;
			while (particle.AnimTime >= 1.0f)
			{
				particle.AnimTime -= 1.0f;
			}
			int frames = Mathf.Max(def.Frames, 1);
			particle.Frame = Mathf.Clamp((int)(particle.AnimTime * frames), 0, frames - 1);
		}
		particle.Age++;
		particle.LastTimeValue = particle.TimeValue;
		return true;
	}

	/// <summary>
	/// 原版震动用的 `srand(age * (int)particle)`：同一个粒子同一个年龄永远抽到同一个数，
	/// 这样「先撤上一 tick 的值」才对得上。这里用整数散列代替 CRT 的 `rand()`。
	/// </summary>
	private static float _shake_rand(int id, int tick, int axis)
	{
		unchecked
		{
			uint hash = (uint)(id * 374761393 + tick * 668265263 + axis * 2246822519);
			hash = (hash ^ (hash >> 13)) * 1274126177u;
			hash ^= hash >> 16;
			return (hash & 0xFFFFFFu) / 8388607.5f - 1.0f;
		}
	}

	#endregion

	public override void _Draw()
	{
		foreach (Emitter emitter in _emitters)
		{
			Def def = emitter.Config;
			/* 原版 `AddHead` 入表，绘制从头到尾 = 后出生的先画（压在前面那些下面） */
			for (int i = emitter.Particles.Count - 1; i >= 0; i--)
			{
				Particle particle = emitter.Particles[i];
				float alpha = def.Alpha.at(particle.TimeValue, particle.InterpAlpha);
				if (alpha <= 0.002f)
				{
					continue;
				}
				float brightness = def.Brightness.at(particle.TimeValue, particle.InterpBrightness);
				var color = new Color(
					def.Red.at(particle.TimeValue, particle.InterpRed) * brightness,
					def.Green.at(particle.TimeValue, particle.InterpGreen) * brightness,
					def.Blue.at(particle.TimeValue, particle.InterpBlue) * brightness,
					alpha);
				float scale = def.Scale.at(particle.TimeValue, particle.InterpScale);
				float stretch = def.Stretch.at(particle.TimeValue, particle.InterpStretch);
				if (def.FullScreen)
				{
					/* 原版 `FullScreen` 走 `FillRect`：整屏一块纯色，不跟着 scale 变形 */
					DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
					DrawRect(new Rect2(-FLASH_SIZE * 0.5f, -FLASH_SIZE * 0.5f, FLASH_SIZE, FLASH_SIZE), color);
					continue;
				}
				int frame = Mathf.Clamp(particle.Frame, 0, Mathf.Max(def.Frames, 1) - 1);
				var region = new Rect2(emitter.Cel.X * frame, 0.0f, emitter.Cel.X, emitter.Cel.Y);
				DrawSetTransform(particle.Pos, particle.Spin, new Vector2(scale, scale * stretch));
				DrawTextureRectRegion(emitter.Texture, new Rect2(-emitter.Cel * 0.5f, emitter.Cel), region, color);
			}
		}
	}
}
