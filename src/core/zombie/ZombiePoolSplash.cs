using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 泳池水花：原版 `Zombie::PoolSplash()` 的三样东西 —— `REANIM_SPLASH` + 水花粒子。
///
/// | 来源 | 资源 | 用在哪 |
/// | ---- | ---- | ------ |
/// | 溅起的水环 | `assets/reanim/effects/splash/splash.scn`（`pak/reanim/splash.reanim`） | 进出水 / 潜水僵尸跳水 |
/// | 水滴 | `pak/particles/PlantingPool.xml`（16 颗，`PlantingEffect.WATER`） | 原版 `PARTICLE_PLANTING_POOL`，两种水花都有 |
/// | 水面碎花 | `pak/particles/PoolSplash.xml`（`waterparticle.png`） | 原版 `PARTICLE_POOL_SPLASH`，只有 `PoolSplash()` 有 |
///
/// 原版只有两套组合：
///   · `PoolSplash()`（普通僵尸进 / 出水、潜水僵尸爬上岸）= 水环 + 水滴 + 水面碎花，落点 `(mX+23, mY+78)`；
///   · 潜水僵尸跳水那一下 = 水环 + 水滴，落点 `(mX-47, mY+73)`、缩放 `(1.2, 0.8)`，没有水面碎花。
///
/// **一次调用 = 一个临时节点**：建好、播完自己 `queue_free()`，调用方不用管回收。
///
/// 与原版的差异：`PoolSplash.xml` 的 `ParticleStretch`（水滴拉长）与 `ImageRow 1`
/// （越界行，贴图只有一行）没做，统一取第 0 行；水滴的 `Field Position Y 6 -20 -5`
/// 折成一点向上漂的加速度。
///
/// 移植自 `src/core/zombie/zombie_pool_splash.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombiePoolSplash : Node2D
{
	/// <summary>
	/// 原版 `REANIM_SPLASH`
	/// </summary>
	public const string SPLASH_SCENE = "res://assets/reanim/effects/splash/splash.scn";

	/// <summary>
	/// 水环播完后还留一点余量再删（动画 0.722 秒，保险 1.2 秒）
	/// </summary>
	public const float EFFECT_LIFETIME = 1.2f;

	/// <summary>
	/// 水花粒子相对水环原点的落点：原版 `mYPos + 42` / `mXPos + 37`
	/// </summary>
	public static readonly Vector2 DROPS_OFFSET = new Vector2(37.0f, 42.0f);

	/// <summary>
	/// 水花组合（原版只有这两套）
	/// </summary>
	public enum Burst
	{
		FULL,
		JUMP,
	}

	/// <summary>
	/// `particles/PlantingPool.xml` 的水滴表（源版是 `PlantingEffect.WATER`）
	///
	/// `PlantingEffect`（`src/battle/plant/`）还没移植到本仓库，这里按源版那张表**原样抄一份**
	/// 只给水花用；等 D 波次落地后应改成直接引用 `PlantingEffect.WATER`（见交付的 CONTRACT-REQUEST）。
	/// </summary>
	public static readonly GodotDictionary WATER_DROPS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/waterparticle.png" },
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

	/// <summary>
	/// `particles/PoolSplash.xml` 逐字段翻译（原版 tick 100 次/秒）
	///
	/// `SpawnMinActive 1,49 0,50`：1 颗一直保持到 49% 寿命，50% 时归 0；
	/// `ParticleStretch .1 .8 .5` = Y 轴先拉开再收；`Field Position Y 6 -20 -5` = 先上浮 20 px 再落回 -5；
	/// 贴图 `waterparticle.png`（240×40 = 6 格 40 宽），`ImageCol 1` 取第 2 格。
	/// </summary>
	public static readonly GodotDictionary POOL_SPLASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/waterparticle.png" },
		{ (Variant)"cols", (Variant)6 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"frame_start", (Variant)1 },
		/* `SpawnMinActive 1,49 0,50` */
		{ (Variant)"spawn_min_active_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.49f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.5f } } },
		{ (Variant)"duration", (Variant)50 },
		{ (Variant)"system_duration", (Variant)60 },
		{ (Variant)"scale_min", (Variant)1.5f },
		{ (Variant)"scale_max", (Variant)1.5f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)0.0f },
		{ (Variant)"speed_max", (Variant)0.0f },
		{ (Variant)"angle_min", (Variant)0.0f },
		{ (Variant)"angle_max", (Variant)0.0f },
		{ (Variant)"friction_x", (Variant)0.0f },
		{ (Variant)"friction_y", (Variant)0.0f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)0.0f },
		/* `ParticleStretch .1 .8 .5` */
		{ (Variant)"stretch_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.1f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.8f, (Variant)0.5f }, (Variant)new GodotArray { (Variant)0.5f, (Variant)1.0f } } },
		/* `Field Position Y 6 -20 -5` */
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)6.0f, (Variant)6.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)(-20.0f), (Variant)(-20.0f), (Variant)0.5f }, (Variant)new GodotArray { (Variant)(-5.0f), (Variant)(-5.0f), (Variant)1.0f } } },
		{ (Variant)"spin_min", (Variant)0.0f },
		{ (Variant)"spin_max", (Variant)0.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		/* `ParticleAlpha 1,95 0` */
		{ (Variant)"alpha_fade_from", (Variant)0.95f },
	};

	/// <summary>
	/// 在泳池里放一次水花（节点自己入树、播完自毁）
	///
	/// [param host] 溅水的实体（只取父层 / 位置 / 层级，`Node2D` 即可）
	/// [param offset] 相对僵尸原点的偏移（照原版 `PoolSplash()` 的几组数）
	/// [param scale] 水环缩放（普通 `(0.8, 0.8)`；潜水僵尸跳水 `(1.2, 0.8)`）
	/// [param burst] `Burst.FULL` = 水滴 + 水面碎花；`Burst.JUMP` = 只有水滴
	/// </summary>
	public static ZombiePoolSplash spawn(Node2D host, Vector2 offset, Vector2 scale, Burst burst = Burst.FULL)
	{
		if (host == null || !host.IsInsideTree())
		{
			return null;
		}
		return spawn_at(host.GetParent(), host.Position + offset, host.ZIndex + 1, scale, burst);
	}

	/// <summary>
	/// 不挂在僵尸身上的那一版（小推车冲进水里自毁 / 清洁车下水上岸都播同一组水花）
	///
	/// [param parent] 草坪层
	/// [param at] 草坪层坐标（调用方自己算好落点）
	/// [param drops_offset] 水滴相对水环原点的落点；null = 僵尸口径 `(37, 42)`
	/// （原版推车那几处是 `(50, 17)` / `(50, 42)`，与僵尸的落点不同）
	/// </summary>
	public static ZombiePoolSplash spawn_at(Node parent, Vector2 at, int z, Vector2 scale,
		Burst burst = Burst.FULL, Vector2? drops_offset = null)
	{
		if (parent == null)
		{
			return null;
		}
		var effect = new ZombiePoolSplash();
		effect.Name = "ZombiePoolSplash";
		effect.Position = at;
		effect.ZIndex = z;
		parent.AddChild(effect);
		effect._setup(scale, burst, drops_offset ?? DROPS_OFFSET);
		return effect;
	}

	public void _setup(Vector2 scale, Burst burst, Vector2 drops_offset)
	{
		var splash = AssetRegistry.instantiate(SPLASH_SCENE) as Node2D;
		if (splash != null)
		{
			splash.Scale = scale;
			AddChild(splash);
			var player = splash.GetNodeOrNull<AnimationPlayer>("AnimLib");
			if (player != null)
			{
				player.Play("ALL_ANIMS");
			}
		}
		else
		{
			Log.Warn($"泳池水花：取不到 {SPLASH_SCENE}");
		}
		GodotDictionary drops = (GodotDictionary)WATER_DROPS.Duplicate();
		drops["z_index"] = 0;
		TodParticle.spawn(this, drops_offset, drops);
		if (burst == Burst.FULL)
		{
			GodotDictionary mist = (GodotDictionary)POOL_SPLASH.Duplicate();
			mist["z_index"] = 0;
			TodParticle.spawn(this, drops_offset, mist);
		}
		SceneTree tree = GetTree();
		if (tree != null)
		{
			SceneTreeTimer timer = tree.CreateTimer(EFFECT_LIFETIME, false);
			timer.Timeout += QueueFree;
		}
	}
}
