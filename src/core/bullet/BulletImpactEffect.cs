using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 子弹命中僵尸的演出：原版 `Projectile::DoImpact()` 的粒子 / 火焰 +
/// `Projectile::PlayImpactSound()` 的撞击音。入口是 `ZombieParticles.hit()`，
/// 由 `Bullet._after_hit()` 在扣血之后调；闪白另有 `ZombieHitFlashComponent` 负责。
///
/// 落点 / 分档照原版 `DoImpact()`：
///   · 豌豆 / 寒冰 / 尖刺：`mPosX - 3`、`mPosY + 12`，挂到僵尸身上时
///     局部 X = 溅点 + 52 - 僵尸原点、Y 夹在 20~100；倒飞 / 越过僵尸再补 -80 / -60；
///   · 星星：`mPosX + 12`（不补 -15），碎屑与豌豆同源但用星星贴图；
///   · 孢子：`mPosX - 8`；卷心菜 / 玉米粒：`上一 tick 位置 + (-38, 23)`；
///     黄油：`上一 tick 位置 + (-20, 63)`；这几类都挂在僵尸身上；
///   · 西瓜 / 冰西瓜 / 玉米加农炮 / 火豌豆：原版本来就是**世界坐标**特效
///     （爆炸粒子 / `fire.reanim`），不跟僵尸走。
///
/// 原版粒子参数逐项照 `pak/particles/*.xml`（100 tick/s）；两个细节按现有
/// `TodParticle` 能力落地：`RandomLaunchSpin = 1` 时初始角随机，
/// `Friction 0.0,40 .1` 在寿命 &lt; 40 tick 的 emitter 上取 0。
/// `pak` 缺 `SpikeSplat.xml` / `IMAGE_SPIKE_SPLATS`，尖刺暂借豌豆溅痕，见 `docs/模块/子弹.md`。
///
/// 移植自 `src/core/bullet/bullet_impact_effect.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BulletImpactEffect : RefCounted
{
	/// <summary>
	/// 原版 `FOLEY_SPLAT`（3 个样本随机）
	/// </summary>
	public static readonly GodotArray SPLAT_FOLEY = new GodotArray
	{
		(Variant)"res://pak/sounds/splat.ogg",
		(Variant)"res://pak/sounds/splat2.ogg",
		(Variant)"res://pak/sounds/splat3.ogg",
	};

	public static readonly GodotArray KERNEL_FOLEY = new GodotArray
	{
		(Variant)"res://pak/sounds/kernelpult.ogg",
		(Variant)"res://pak/sounds/kernelpult2.ogg",
	};

	public static readonly GodotArray BUTTER_FOLEY = new GodotArray { (Variant)"res://pak/sounds/butter.ogg" };

	public static readonly GodotArray IGNITE_FOLEY = new GodotArray { (Variant)"res://pak/sounds/ignite.ogg", (Variant)"res://pak/sounds/ignite2.ogg" };

	public static readonly GodotArray MELON_FOLEY = new GodotArray
	{
		(Variant)"res://pak/sounds/melonimpact.ogg",
		(Variant)"res://pak/sounds/melonimpact2.ogg",
	};

	public static readonly GodotArray SHIELD_FOLEY = new GodotArray
	{
		(Variant)"res://pak/sounds/shieldhit.ogg",
		(Variant)"res://pak/sounds/shieldhit2.ogg",
	};

	public static readonly GodotArray PLASTIC_FOLEY = new GodotArray
	{
		(Variant)"res://pak/sounds/plastichit.ogg",
		(Variant)"res://pak/sounds/plastichit2.ogg",
	};

	public static readonly GodotArray DOOM_FOLEY = new GodotArray { (Variant)"res://pak/sounds/doomshroom.ogg" };

	/// <summary>
	/// 溅痕 / 碎屑贴图（原版 `IMAGE_*_SPLATS` / `IMAGE_*_PARTICLES`）
	/// </summary>
	public static readonly GodotDictionary SPLAT_TEXTURES = new GodotDictionary
	{
		{ (Variant)"pea", (Variant)new GodotArray { (Variant)"res://pak/particles/pea_splats.png", (Variant)"res://pak/particles/Pea_particles.png" } },
		{ (Variant)"snowpea", (Variant)new GodotArray { (Variant)"res://pak/particles/SnowPea_splats.png", (Variant)"res://pak/particles/SnowPea_particles.png" } },
		{ (Variant)"star", (Variant)new GodotArray { (Variant)"res://pak/particles/Star_splats.png", (Variant)"res://pak/particles/Star_particles.png" } },
		{ (Variant)"puff", (Variant)new GodotArray { (Variant)"", (Variant)"res://pak/particles/PuffShroom_puff2.png" } },
	};

	/// <summary>
	/// `particles/PeaSplat.xml` 第一 emitter：4 帧定格一张，放大 + 随机旋转，20 tick
	/// </summary>
	public static readonly GodotDictionary SPLAT_MARK = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)4 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)4 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)20 },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"scale_start_min", (Variant)0.4f },
		{ (Variant)"scale_start_max", (Variant)0.6f },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)1.2f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha", (Variant)0.9f },
		{ (Variant)"alpha_fade_from", (Variant)1.0f },
	};

	/// <summary>
	/// 第二 emitter：6~10 颗碎屑，150 px/tick/s × 0.01 = 1.5 px/tick，20 tick
	/// </summary>
	public static readonly GodotDictionary SPLAT_BITS = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count_min", (Variant)6 },
		{ (Variant)"count_max", (Variant)10 },
		{ (Variant)"duration", (Variant)20 },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)1.2f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"speed_min", (Variant)150.0f },
		{ (Variant)"speed_max", (Variant)150.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"accel_y", (Variant)10.0f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"alpha_fade_from", (Variant)1.0f },
	};

	/// <summary>
	/// `SnowPeaSplat.xml` 第二 emitter：0.3 起在 10 tick 内长到 0.8~1.2，活 30 tick
	/// </summary>
	public static readonly GodotDictionary SNOW_BITS = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)2 },
		{ (Variant)"count_min", (Variant)6 },
		{ (Variant)"count_max", (Variant)10 },
		{ (Variant)"duration", (Variant)30 },
		{ (Variant)"system_duration", (Variant)30 },
		{ (Variant)"scale_start_min", (Variant)0.3f },
		{ (Variant)"scale_start_max", (Variant)0.3f },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)1.2f },
		{ (Variant)"scale_ramp_ticks", (Variant)10 },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)1.0f },
		{ (Variant)"speed_min", (Variant)150.0f },
		{ (Variant)"speed_max", (Variant)150.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"accel_y", (Variant)10.0f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"alpha_fade_from", (Variant)1.0f },
	};

	/// <summary>
	/// `PuffSplat.xml`：只有碎屑，速度 50~100，加速度 3，20 tick
	/// </summary>
	public static readonly GodotDictionary PUFF_BITS = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count_min", (Variant)6 },
		{ (Variant)"count_max", (Variant)10 },
		{ (Variant)"duration", (Variant)20 },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"scale_min", (Variant)0.6f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"speed_min", (Variant)50.0f },
		{ (Variant)"speed_max", (Variant)100.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"accel_y", (Variant)3.0f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"alpha_fade_from", (Variant)1.0f },
	};

	/// <summary>
	/// `ButterSplat.xml`：`Star_particles.png`，散得更开、活 30 tick
	/// </summary>
	public static readonly GodotDictionary BUTTER_BITS = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count_min", (Variant)6 },
		{ (Variant)"count_max", (Variant)10 },
		{ (Variant)"duration", (Variant)30 },
		{ (Variant)"system_duration", (Variant)30 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)1.2f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)20.0f },
		{ (Variant)"speed_min", (Variant)150.0f },
		{ (Variant)"speed_max", (Variant)150.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"accel_y", (Variant)10.0f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"alpha_fade_from", (Variant)1.0f },
	};

	/// <summary>
	/// `melonimpact.xml` / `WinterMelonImpact.xml`：9 帧、15 颗、50 tick
	/// </summary>
	public static readonly GodotDictionary MELON_SPLASH = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)9 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)9 },
		{ (Variant)"count", (Variant)15 },
		{ (Variant)"duration", (Variant)50 },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"radius_min", (Variant)5.0f },
		{ (Variant)"radius_max", (Variant)30.0f },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.03f },
		{ (Variant)"friction_y", (Variant)0.03f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"spin_min", (Variant)(-1120.0f) },
		{ (Variant)"spin_max", (Variant)1120.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// `BlastMark.xml`：玉米加农炮的焦痕，100 tick 系统淡出
	/// </summary>
	public static readonly GodotDictionary BLAST_MARK = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)100 },
		{ (Variant)"system_duration", (Variant)100 },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// `PopcornSplash.xml`：50 颗爆米花，半径 1~50、速度 300~600
	/// </summary>
	public static readonly GodotDictionary POPCORN_SPLASH = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)5 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)5 },
		{ (Variant)"count", (Variant)50 },
		{ (Variant)"duration", (Variant)50 },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"radius_min", (Variant)1.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)300.0f },
		{ (Variant)"speed_max", (Variant)600.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.05f },
		{ (Variant)"friction_y", (Variant)0.05f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// 火豌豆命中：`reanim/fire.reanim` 转出来的场景；原版从 t=0.25s 起播、倍率 24/12
	/// </summary>
	public const string FIRE_SCENE = "res://assets/reanim/effects/fire/fire.tscn";

	public static readonly StringName FIRE_ANIMATION = "fire_done";

	public const float FIRE_SPEED = 2.0f;

	public static readonly Vector2 FIRE_SCALE = new Vector2(0.7f, 0.4f);

	public const float FIRE_FALLBACK_SECONDS = 1.0f;

	/// <summary>
	/// 一次命中：撞击音 + 粒子 / 火焰（僵尸闪白由 `Zombie._on_damaged()` 那一路负责）
	/// </summary>
	public static void play(Zombie zombie, Bullet bullet)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:235");
	}

	#region 音效

	/// <summary>
	/// 原版 `PlayImpactSound()`：主音效按弹种选，头盔再叠一层金属 / 塑料
	/// </summary>
	public static void _play_sound(Zombie zombie, StringName bullet_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:243");
	}

	/// <summary>
	/// 桶 / 路障 / 橄榄球 / 挖矿者的头盔声。用 `helmet_max_health` 判断「这一发之前戴着头盔」，
	/// 防止 `take_damage()` 刚好把头盔打掉时误判成裸僵尸。
	/// </summary>
	public static StringName _helmet_kind(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:274");
	}

	public static void _play_one(GodotArray paths)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:284");
	}

	#endregion

	#region 粒子 / 火焰

	public static void _spawn_visual(Zombie zombie, Bullet bullet)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:291");
	}

	public static StringName _style_for(StringName bullet_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:328");
	}

	public static Godot.Collections.Array<GodotDictionary> _emitters(StringName style)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:344");
	}

	public static GodotDictionary _with_texture(GodotDictionary @base, string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:367");
	}

	/// <summary>
	/// 挂僵尸身的局部坐标；X 用 `aSplatPos + 52 - mX`，Y 夹 20~100
	/// </summary>
	public static Vector2 _attached_offset(Zombie zombie, Bullet bullet, StringName style, Vector2 last_pos)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:374");
	}

	/// <summary>
	/// 世界坐标（原版 `AddTodParticle()` 那一支）：抛物线弹体把溅点退回上一 tick 的 X
	/// </summary>
	public static Vector2 _world_offset(Bullet bullet, StringName style, Vector2 last_pos)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:389");
	}

	public static Vector2 _splat_pos(Bullet bullet, StringName style, Vector2 last_pos)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:396");
	}

	public static void _spawn_system(Node parent, Vector2 at, GodotDictionary definition)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:412");
	}

	/// <summary>
	/// 火豌豆：`fire_done` 从原版 t=0.25s（第 3 帧）起播，倍率 2 = 原版 24 fps / 12 fps
	/// </summary>
	public static void _spawn_fire(Node parent, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/core/bullet/bullet_impact_effect.gd:417");
	}

	#endregion
}
