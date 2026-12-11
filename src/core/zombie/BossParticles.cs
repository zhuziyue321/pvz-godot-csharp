using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵王专用的一次性粒子（原版 `BossExplosion.xml` / `Fireball_Trail.xml`）。
///
/// 参数逐项照 `pak/particles/*.xml`（贴图、帧数、秒数都不另做美术）；`.xml` 里的量是
/// 「每 tick」口径（100 tick/秒），各键含义与换算见 [TodParticle] 文件头。
///
/// 两个用途：
///   · [method explode]：`BossStartDeath()` 那一发大爆炸（原版 `PARTICLE_BOSS_EXPLOSION`，
///     板坐标 `(700, 150)`、渲染层 400000 压在最上）；
///   · [method ground_mark] / [method embers]：火球 / 冰球滚动时的地面碎石与火星
///     （原版 `Fireball_Trail.xml` 挂在球 reanim 上的两个发射器）。
///
/// 原版 `BossExplosion.xml` 还有一支 `Flash`（全屏白闪 + 橙红染色），本作没有整屏着色通道，
/// 只做前四个发射器。
///
/// 移植自 `src/core/zombie/boss_particles.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BossParticles : RefCounted
{
	/// <summary>
	/// 原版渲染层 400000（压在最上）：本作落在世界层的「顶特效」档 —— 在僵王、种植特效与普通粒子
	/// （`RenderLayers.WORLD_TOP`）之上、雾与阳光之下即可。取 <see cref="RenderLayers.WORLD_BOSS_PARTICLES"/>，
	/// **不要**再写 4090+：贴着 `z_index` 上限写，后面谁加个偏移就整条特效静默失效。
	/// （Godot 越界直接丢掉赋值并报错）。
	/// </summary>
	public const int TOP_Z_INDEX = RenderLayers.WORLD_BOSS_PARTICLES;

	/// <summary>
	/// 原版 `PARTICLE_BOSS_EXPLOSION` 的摆放点（板坐标，`BossStartDeath()` 里写死）
	/// </summary>
	public static readonly Vector2 EXPLOSION_AT = new Vector2(700.0f, 150.0f);

	/// <summary>
	/// `BossExplosion.xml` 的 `Parts`：1~3 块机甲碎片，盒状撒在 ±35 px 内，抛 600 px/s 后下坠
	/// </summary>
	public static readonly GodotDictionary EXPLOSION_PARTS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Zomboss_particles.png" },
		{ (Variant)"cols", (Variant)5 },
		{ (Variant)"frames", (Variant)5 },
		{ (Variant)"count_min", (Variant)1 },
		{ (Variant)"count_max", (Variant)3 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-35.0f), (Variant)35.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f } },
		{ (Variant)"duration_min", (Variant)80.0f },
		{ (Variant)"duration_max", (Variant)80.0f },
		{ (Variant)"system_duration", (Variant)100 },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
		{ (Variant)"angle_min", (Variant)130.0f },
		{ (Variant)"angle_max", (Variant)200.0f },
		{ (Variant)"speed_min", (Variant)600.0f },
		{ (Variant)"speed_max", (Variant)600.0f },
		{ (Variant)"accel_y", (Variant)13.0f },
		{ (Variant)"scale_start_min", (Variant)0.7f },
		{ (Variant)"scale_start_max", (Variant)0.9f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"z_index", (Variant)TOP_Z_INDEX },
	};

	/// <summary>
	/// `BossExplosion1`：半透明大亮斑，50 tick 内从 0.7~0.9 涨到 1 倍并淡出
	/// </summary>
	public static readonly GodotDictionary EXPLOSION_CORE_1 = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/BossExplosion1.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
		/* `ParticleAlpha .5,50 0`：0.5 保持到 50% 再淡到 0 */
		{ (Variant)"alpha", (Variant)0.5f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.5f },
		{ (Variant)"scale_start_min", (Variant)0.7f },
		{ (Variant)"scale_start_max", (Variant)0.9f },
		{ (Variant)"scale_min", (Variant)1.0f },
		{ (Variant)"scale_max", (Variant)1.0f },
		{ (Variant)"scale_ramp_ticks", (Variant)25.0f },
		{ (Variant)"z_index", (Variant)TOP_Z_INDEX },
	};

	/// <summary>
	/// `BossExplosion2`：实心亮斑，80% 寿命后才淡
	/// </summary>
	public static readonly GodotDictionary EXPLOSION_CORE_2 = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/BossExplosion2.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
		{ (Variant)"scale_start_min", (Variant)0.7f },
		{ (Variant)"scale_start_max", (Variant)0.8f },
		{ (Variant)"scale_min", (Variant)0.85f },
		{ (Variant)"scale_max", (Variant)0.85f },
		{ (Variant)"scale_ramp_ticks", (Variant)15.0f },
		{ (Variant)"z_index", (Variant)TOP_Z_INDEX },
	};

	/// <summary>
	/// `BossExplosion3`：先淡入再淡出，边转边涨
	/// </summary>
	public static readonly GodotDictionary EXPLOSION_CORE_3 = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/BossExplosion3.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.3f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.8f } } },
		{ (Variant)"scale_start_min", (Variant)0.5f },
		{ (Variant)"scale_start_max", (Variant)0.7f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"spin_min", (Variant)(-20.0f) },
		{ (Variant)"spin_max", (Variant)20.0f },
		{ (Variant)"z_index", (Variant)TOP_Z_INDEX },
	};

	/// <summary>
	/// `Fireball_Trail.xml` 的 `ground`：球滚过留下的碎石（1 块，5~6 秒才消失）
	/// </summary>
	public static readonly GodotDictionary FIRE_GROUND_MARK = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Zombie_boss_fireball_groundparticles.png" },
		{ (Variant)"cols", (Variant)4 },
		{ (Variant)"frames", (Variant)4 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration_min", (Variant)500.0f },
		{ (Variant)"duration_max", (Variant)600.0f },
		{ (Variant)"system_duration", (Variant)600 },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.05f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.95f } } },
		{ (Variant)"scale_start_min", (Variant)0.1f },
		{ (Variant)"scale_start_max", (Variant)0.1f },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)1.1f },
		{ (Variant)"scale_ramp_ticks", (Variant)100.0f },
	};

	/// <summary>
	/// 冰球的地面碎冰：同一套参数，换 `iceball` 的 4 帧贴图
	/// </summary>
	public static readonly GodotDictionary ICE_GROUND_MARK = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Zombie_boss_iceball_groundparticles.png" },
		{ (Variant)"cols", (Variant)4 },
		{ (Variant)"frames", (Variant)4 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration_min", (Variant)500.0f },
		{ (Variant)"duration_max", (Variant)600.0f },
		{ (Variant)"system_duration", (Variant)600 },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.05f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.95f } } },
		{ (Variant)"scale_start_min", (Variant)0.1f },
		{ (Variant)"scale_start_max", (Variant)0.1f },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)1.1f },
		{ (Variant)"scale_ramp_ticks", (Variant)100.0f },
	};

	/// <summary>
	/// `Fireball_Trail.xml` 的 `embers`：加色火星，圆发射器 0~30 px、120°~240° 甩出
	/// </summary>
	public static readonly GodotDictionary FIRE_EMBERS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Zombie_boss_fireball_additiveparticle.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration_min", (Variant)10.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)30.0f },
		{ (Variant)"angle_min", (Variant)120.0f },
		{ (Variant)"angle_max", (Variant)240.0f },
		{ (Variant)"speed_min", (Variant)15.0f },
		{ (Variant)"speed_max", (Variant)60.0f },
		{ (Variant)"scale_start_min", (Variant)0.2f },
		{ (Variant)"scale_start_max", (Variant)0.7f },
		{ (Variant)"scale_min", (Variant)0.2f },
		{ (Variant)"scale_max", (Variant)0.7f },
		{ (Variant)"friction_x", (Variant)0.1f },
		{ (Variant)"additive", (Variant)true },
		{ (Variant)"tint", (Variant)new Color(1.0f, 0.75f, 0.3f) },
	};

	/// <summary>
	/// 冰球的火星：原版用冰球自己的 6 帧小冰晶贴图，非加色
	/// </summary>
	public static readonly GodotDictionary ICE_EMBERS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Zombie_boss_iceball_particles.png" },
		{ (Variant)"cols", (Variant)6 },
		{ (Variant)"frames", (Variant)6 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration_min", (Variant)10.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)30.0f },
		{ (Variant)"angle_min", (Variant)120.0f },
		{ (Variant)"angle_max", (Variant)240.0f },
		{ (Variant)"speed_min", (Variant)15.0f },
		{ (Variant)"speed_max", (Variant)60.0f },
		{ (Variant)"scale_start_min", (Variant)0.15f },
		{ (Variant)"scale_start_max", (Variant)0.3f },
		{ (Variant)"scale_min", (Variant)0.15f },
		{ (Variant)"scale_max", (Variant)0.3f },
		{ (Variant)"tint", (Variant)new Color(0.75f, 0.9f, 1.0f) },
	};

	/// <summary>
	/// `BossExplosion.xml` 的 `Flash`（`FullScreen 1`）：一颗白像素撑到 1600 倍、0.2 不透明糊满屏幕
	/// （原版靠 `FullScreen` 直接铺屏幕，这里用超大尺寸白方块近似，差异见 `docs/模块/粒子.md`）
	/// </summary>
	public static readonly GodotDictionary EXPLOSION_FLASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/WhitePixel.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"scale_min", (Variant)1600.0f },
		{ (Variant)"scale_max", (Variant)1600.0f },
		{ (Variant)"alpha", (Variant)0.2f },
		{ (Variant)"tint", (Variant)new Color(1.0f, 0.75f, 0.1f) },
		{ (Variant)"additive", (Variant)true },
		{ (Variant)"z_index", (Variant)TOP_Z_INDEX },
	};

	/// <summary>
	/// `ZamboniSmoke.xml`：僵王机甲冒烟（二阶段起三处排气口各挂一支）
	///
	/// 原版 `SystemDuration 20` + `SystemLoops 1` = 每 0.2 秒重开一轮发射器（粒子不删），
	/// 这里照抄；`ParticlesDontFollow 1` 让烟留在原地往上飘。
	/// </summary>
	public static readonly GodotDictionary ZAMBONI_SMOKE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ZamboniSmoke.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"spawn_rate", (Variant)30.0f },
		/* `ParticleAlpha 1 [.4 .8],80 0`：出生 1，80% 收到 0.4~0.8，末尾 0 */
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.6f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		/* `ParticleScale .3,0 [.5 .8],20 [.8 1.0],60 0,100` */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.65f, (Variant)0.2f }, (Variant)new GodotArray { (Variant)0.9f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)4.0f },
		{ (Variant)"speed_min", (Variant)10.0f },
		{ (Variant)"speed_max", (Variant)10.0f },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"loop", (Variant)true },
		{ (Variant)"dont_follow", (Variant)true },
		{ (Variant)"accel_y", (Variant)(-1.0f) },
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)(-20.0f), (Variant)1.0f } } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-800.0f) },
		{ (Variant)"spin_max", (Variant)800.0f },
		{ (Variant)"z_index", (Variant)TOP_Z_INDEX },
	};

	/// <summary>
	/// 僵王机甲身上的三个排气口（`ReanimZombieBoss` 的轨名 + 偏移，原版 `ApplyBossSmokeParticles()`）
	/// </summary>
	public static readonly GodotArray SMOKE_ATTACHMENTS = new GodotArray
	{
		(Variant)new GodotDictionary { { (Variant)"track", (Variant)"Boss_head" }, { (Variant)"offset", (Variant)new Vector2(120.0f, 30.0f) } },
		(Variant)new GodotDictionary { { (Variant)"track", (Variant)"Boss_head" }, { (Variant)"offset", (Variant)new Vector2(205.0f, 58.0f) } },
		(Variant)new GodotDictionary { { (Variant)"track", (Variant)"Boss_head" }, { (Variant)"offset", (Variant)new Vector2(193.0f, 27.0f) } },
	};

	/// <summary>
	/// 死亡那一发：四个发射器同点起（原版一个 `BossExplosion.xml` 就是四支一起播）
	/// </summary>
	public static void explode(Node parent, Vector2 at)
	{
		if (parent == null)
		{
			return;
		}
		foreach (GodotDictionary definition in new GodotDictionary[] { EXPLOSION_PARTS, EXPLOSION_CORE_1, EXPLOSION_CORE_2, EXPLOSION_CORE_3, EXPLOSION_FLASH })
		{
			TodParticle.spawn(parent, at, definition);
		}
	}

	/// <summary>
	/// 给冒烟挂到机甲某个 track 的偏移点（原版 `ApplyBossSmokeParticles()` 的 `AttachParticle`）
	///
	/// 返回的粒子要由调用方留着，关烟时 `release()`；被挂的 reanim 节点先没了就停在最后位置
	/// </summary>
	public static TodParticle attach_smoke(Node parent, Node2D anchor, Vector2 offset)
	{
		if (parent == null || anchor == null || !GodotObject.IsInstanceValid(anchor))
		{
			return null;
		}
		Vector2 last = anchor.GlobalPosition + offset;
		var definition = (GodotDictionary)ZAMBONI_SMOKE.Duplicate();
		definition["follow"] = Callable.From(() =>
		{
			if (GodotObject.IsInstanceValid(anchor))
			{
				last = anchor.GlobalPosition + offset;
			}
			return last;
		});
		return TodParticle.spawn(parent, last, definition);
	}

	/// <summary>
	/// 球滚过的一块地面碎石 / 碎冰
	/// </summary>
	public static void ground_mark(Node parent, Vector2 at, bool fire)
	{
		TodParticle.spawn(parent, at, fire ? FIRE_GROUND_MARK : ICE_GROUND_MARK);
	}

	/// <summary>
	/// 球身上甩出的一小撮火星 / 冰晶
	/// </summary>
	public static void embers(Node parent, Vector2 at, bool fire)
	{
		TodParticle.spawn(parent, at, fire ? FIRE_EMBERS : ICE_EMBERS);
	}
}
