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

	/// <summary>
	/// 僵尸豌豆打植物时 `PARTICLE_PEA_SPLAT` 的落点（原版 `AddTodParticle(mPosX - 3, mPosY + 17, ...)`）
	/// </summary>
	public static readonly Vector2 PLANT_SPLAT_OFFSET = new Vector2(-3.0f, 17.0f);

	/// <summary>
	/// 原版 `FOLEY_IGNITE` 的样本表是 `ignite, ignite, ignite, ignite2`（75% / 25%），重复项就是权重
	/// </summary>
	public static readonly GodotArray IGNITE_FOLEY = new GodotArray { (Variant)"res://pak/sounds/ignite.ogg", (Variant)"res://pak/sounds/ignite.ogg", (Variant)"res://pak/sounds/ignite.ogg", (Variant)"res://pak/sounds/ignite2.ogg" };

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
		/* `ParticleAlpha .9,70 0`：70% 寿命起淡到 0 */
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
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
		/* `ParticleAlpha 1,80 0`：80% 寿命起淡到 0 */
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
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
		/* `ParticleScale .3,0 [.8 1.2],10 [.8 1.2],70 0,100`：10% 长到 .8~1.2，70% 之后收成 0 */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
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
		/* `ParticleAlpha 1,80 0`：80% 寿命起淡到 0 */
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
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
		/* `ParticleAlpha 1,80 0`：80% 寿命起淡到 0 */
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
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
		/* `ParticleAlpha 1,80 0`：80% 寿命起淡到 0 */
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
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
		/* 原版 `SpawnRate 200` + `SpawnMaxLaunched 15` */
		{ (Variant)"max_launched", (Variant)15 },
		{ (Variant)"spawn_rate", (Variant)200.0f },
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
		/* `Field Position X 0 20 / Y 0 10` */
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)20.0f, (Variant)20.0f, (Variant)1.0f } } },
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)10.0f, (Variant)10.0f, (Variant)1.0f } } },
		{ (Variant)"spin_min", (Variant)(-1120.0f) },
		{ (Variant)"spin_max", (Variant)1120.0f },
		/* `ParticleSpinSpeed [-1120 1120] [-300 300]`：末端约为开头的 27% */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.27f, (Variant)1.0f } } },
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
		/* `ParticleSpinSpeed [-720 720] [-90 90],80`：80% 之后角速度减到 1/8 */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.125f, (Variant)1.0f } } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// 火豌豆命中：`reanim/fire.reanim` 转出来的场景；原版从 t=0.25s 起播、倍率 24/12
	/// </summary>
	public const string FIRE_SCENE = "res://assets/reanim/effects/fire/fire.scn";

	public static readonly StringName FIRE_ANIMATION = "fire_done";

	public const float FIRE_SPEED = 2.0f;

	public static readonly Vector2 FIRE_SCALE = new Vector2(0.7f, 0.4f);

	public const float FIRE_FALLBACK_SECONDS = 1.0f;

	/// <summary>
	/// 玉米炮落地（原版 `Projectile::DoImpact(nullptr)`）：没有「被命中的那只僵尸」，
	/// 但 `PROJECTILE_COBBIG` 分支照样播爆炸粒子和 `SOUND_DOOMSHROOM`（`Projectile.cpp:1216`）。
	///
	/// 伤害不在这里结算：`KillAllZombiesInRadius(..., theBurn = true)` 已经走 `apply_burn()`。
	/// </summary>
	public static void play_cob(Bullet bullet)
	{
		if (bullet == null || !GodotObject.IsInstanceValid(bullet) || bullet.definition == null)
		{
			return;
		}
		_play_one(DOOM_FOLEY);
		Node parent = bullet.get_effect_layer();
		if (parent == null || !GodotObject.IsInstanceValid(parent))
		{
			return;
		}
		Vector2 blast = bullet.get_cob_impact_center();
		_spawn_system(parent, blast, _with_texture(BLAST_MARK, "res://pak/particles/BlastMark.png"));
		_spawn_system(parent, blast, _with_texture(POPCORN_SPLASH, "res://pak/images/CobCannon_popcorn.png"));
	}

	/// <summary>
	/// 弹体自己撞在坡面 / 地面上（原版 `Projectile::DoImpact(nullptr)`，屋顶斜坡最常见）：
	/// 没有被打中的僵尸，所以
	///   · 音效只播主样本（`PlayImpactSound(nullptr)` 没有头盔那一层）；
	///   · 溅痕 / 碎屑按原版「没有僵尸」那一支 `AddTodParticle(aSplatPosX, aSplatPosY, ...)` 落**世界坐标**；
	///   · 火豌豆照样喷火（`IsSplashDamage(nullptr)` 为真，走 `mPosX + 38, mPosY - 20` 那支）。
	/// </summary>
	public static void play_ground(Bullet bullet)
	{
		if (bullet == null || !GodotObject.IsInstanceValid(bullet) || bullet.definition == null)
		{
			return;
		}
		_play_one(_primary_foley(bullet.definition.id));
		if (bullet.definition.id == "pvz:fireball")
		{
			_spawn_fire(bullet.get_effect_layer(), bullet.Position + new Vector2(38.0f, -20.0f));
			return;
		}
		StringName style = _style_for(bullet.definition.id);
		Node parent = bullet.get_effect_layer();
		if (style == "" || parent == null || !GodotObject.IsInstanceValid(parent))
		{
			return;
		}
		Vector2 at = _world_offset(bullet, style, bullet.Position);
		foreach (GodotDictionary emitter in _emitters(style))
		{
			_spawn_system(parent, at, emitter);
		}
	}

	/// <summary>
	/// 一次命中：撞击音 + 粒子 / 火焰（僵尸闪白由 `Zombie._on_damaged()` 那一路负责）
	/// </summary>
	public static void play(Zombie zombie, Bullet bullet)
	{
		if (zombie == null || !GodotObject.IsInstanceValid(zombie) || bullet == null
			|| !GodotObject.IsInstanceValid(bullet) || bullet.definition == null)
		{
			return;
		}
		_play_sound(zombie, bullet.definition.id);
		_spawn_visual(zombie, bullet);
	}

	#region 音效

	/// <summary>
	/// 子弹打中植物（原版 `Projectile::CheckForCollision()` 的 `aPlant` 分支 / 投石车篮球那一支）：
	/// 播 `FOLEY_SPLAT`（植物没有头盔音）；僵尸豌豆再在弹体 `(-3, +17)` 处补一发 `PARTICLE_PEA_SPLAT`。
	///
	/// 原版这里**不**走 `DoImpact()`：粒子是世界坐标（`AddTodParticle`，不挂植物），
	/// 而且只有僵尸豌豆有这一步 —— 篮球打植物只有音效。
	/// </summary>
	public static void play_plant(Bullet bullet)
	{
		if (bullet == null || !GodotObject.IsInstanceValid(bullet) || bullet.definition == null)
		{
			return;
		}
		_play_one(SPLAT_FOLEY);
		if (bullet.definition.id != "pvz:zombie_pea")
		{
			return;
		}
		Node parent = bullet.get_effect_layer();
		if (parent == null || !GodotObject.IsInstanceValid(parent))
		{
			return;
		}
		Vector2 at = bullet.Position + PLANT_SPLAT_OFFSET;
		foreach (GodotDictionary emitter in _emitters("pea"))
		{
			_spawn_system(parent, at, emitter);
		}
	}

	/// <summary>
	/// 主撞击音（不含头盔那一层）：原版 `PlayImpactSound()` 按弹种选样本
	/// </summary>
	public static GodotArray _primary_foley(StringName bullet_id)
	{
		if (bullet_id == "pvz:kernel")
		{
			return KERNEL_FOLEY;
		}
		if (bullet_id == "pvz:butter")
		{
			return BUTTER_FOLEY;
		}
		if (bullet_id == "pvz:fireball")
		{
			return IGNITE_FOLEY;
		}
		if (bullet_id == "pvz:melon" || bullet_id == "pvz:wintermelon")
		{
			return MELON_FOLEY;
		}
		return SPLAT_FOLEY;
	}

	/// <summary>
	/// 原版 `PlayImpactSound()`：主音效按弹种选，头盔再叠一层金属 / 塑料
	/// </summary>
	public static void _play_sound(Zombie zombie, StringName bullet_id)
	{
		/* 路障 / 铁桶这类「打在身上」的弹种不叠头盔音；橄榄球 / 挖矿者的头盔也算路障那一档（见 `_helmet_kind`） */
		bool use_helmet = bullet_id != "pvz:kernel" && bullet_id != "pvz:fireball";
		if (use_helmet)
		{
			StringName helmet = _helmet_kind(zombie);
			if (helmet == "bucket")
			{
				_play_one(SHIELD_FOLEY);
				/* 黄油 / 西瓜打桶是「糊上去 / 砸上去」，桶声之外还要播主音效 */
				if (bullet_id != "pvz:butter" && bullet_id != "pvz:melon" && bullet_id != "pvz:wintermelon")
				{
					return;
				}
			}
			else if (helmet == "cone")
			{
				_play_one(PLASTIC_FOLEY);
			}
		}
		_play_one(_primary_foley(bullet_id));
		if (bullet_id == "pvz:cobbig")
		{
			/* 原版 `DoImpact()` 额外 `PlaySample(SOUND_DOOMSHROOM)` */
			_play_one(DOOM_FOLEY);
		}
	}

	/// <summary>
	/// 桶 / 路障 / 橄榄球 / 挖矿者的头盔声。用 `helmet_max_health` 判断「这一发之前戴着头盔」，
	/// 防止 `take_damage()` 刚好把头盔打掉时误判成裸僵尸。
	/// </summary>
	public static StringName _helmet_kind(Zombie zombie)
	{
		if (zombie == null || zombie.helmet_max_health <= 0)
		{
			return "";
		}
		if (zombie.definition != null && zombie.definition.helmet_kind != "")
		{
			return zombie.definition.helmet_kind;
		}
		/* 橄榄球 / 挖矿者的头盔是画在身体动画里的，没有单独头盔血条 */
		if (zombie.id == "pvz:football" || zombie.id == "pvz:digger")
		{
			return "cone";
		}
		return "";
	}

	public static void _play_one(GodotArray paths)
	{
		if (paths.Count == 0)
		{
			return;
		}
		string path = paths[(int)(GD.Randi() % (uint)paths.Count)].AsString();
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
	}

	#endregion

	#region 粒子 / 火焰

	public static void _spawn_visual(Zombie zombie, Bullet bullet)
	{
		BulletDef definition = bullet.definition;
		/* 原版 `mPosX - mVelX`：上一 tick 的弹体位置 */
		Vector2 last_pos = bullet.Position - bullet.velocity * 0.01f;
		Node parent = bullet.get_effect_layer();
		if (definition.id == "pvz:melon")
		{
			_spawn_system(parent, last_pos + new Vector2(30.0f, 30.0f),
				_with_texture(MELON_SPLASH, "res://pak/images/Melonpult_particles.png"));
			return;
		}
		if (definition.id == "pvz:wintermelon")
		{
			_spawn_system(parent, last_pos + new Vector2(30.0f, 30.0f),
				_with_texture(MELON_SPLASH, "res://pak/images/WinterMelon_particles.png"));
			return;
		}
		if (definition.id == "pvz:cobbig")
		{
			/* 原版 `AddTodParticle(mPosX + 80, mPosY + 40, ...)`：落点圆心由发射方算好，
			   别拿弹体贴图左上角再 +80/+40（玉米炮的 Position 是贴图左上，会差 (7, 5)） */
			Vector2 blast = bullet.get_cob_impact_center();
			_spawn_system(parent, blast, _with_texture(BLAST_MARK, "res://pak/particles/BlastMark.png"));
			_spawn_system(parent, blast, _with_texture(POPCORN_SPLASH, "res://pak/images/CobCannon_popcorn.png"));
			return;
		}
		if (definition.id == "pvz:fireball")
		{
			_spawn_fire(parent, bullet.Position + new Vector2(38.0f, -20.0f));
			return;
		}
		StringName style = _style_for(definition.id);
		if (style == "")
		{
			return;
		}
		Vector2 at;
		/* 原版 `AddAttachedParticle()` 挂在僵尸身上（跟着走）；僵王 / 未入树时退回世界坐标 */
		if (zombie.is_boss() || !zombie.IsInsideTree())
		{
			at = _world_offset(bullet, style, last_pos);
		}
		else
		{
			parent = zombie;
			at = _attached_offset(zombie, bullet, style, last_pos);
		}
		foreach (GodotDictionary emitter in _emitters(style))
		{
			_spawn_system(parent, at, emitter);
		}
	}

	public static StringName _style_for(StringName bullet_id)
	{
		if (bullet_id == "pvz:pea" || bullet_id == "pvz:zombie_pea" || bullet_id == "pvz:spike")
		{
			/* pak 缺 SpikeSplat.xml，尖刺借豌豆溅痕近似 */
			return "pea";
		}
		if (bullet_id == "pvz:snowpea")
		{
			return "snowpea";
		}
		if (bullet_id == "pvz:star" || bullet_id == "pvz:cabbage"
			|| bullet_id == "pvz:kernel" || bullet_id == "pvz:butter")
		{
			return "star";
		}
		if (bullet_id == "pvz:puff")
		{
			return "puff";
		}
		/* 篮球原版没有 splat emitter；其它弹种在上面已单独处理 */
		return "";
	}

	public static Godot.Collections.Array<GodotDictionary> _emitters(StringName style)
	{
		var result = new Godot.Collections.Array<GodotDictionary>();
		if (!SPLAT_TEXTURES.TryGetValue(style.ToString(), out Variant textures_v)
			|| textures_v.VariantType != Variant.Type.Array)
		{
			return result;
		}
		GodotArray textures = textures_v.AsGodotArray();
		if (textures.Count == 0)
		{
			return result;
		}
		string splat_path = textures[0].AsString();
		string bits_path = textures[1].AsString();
		if (splat_path != "")
		{
			result.Add(_with_texture(SPLAT_MARK, splat_path));
		}
		if (bits_path != "")
		{
			GodotDictionary bits = (GodotDictionary)SPLAT_BITS.Duplicate();
			if (style == "snowpea")
			{
				bits = (GodotDictionary)SNOW_BITS.Duplicate();
			}
			else if (style == "puff")
			{
				bits = (GodotDictionary)PUFF_BITS.Duplicate();
			}
			else if (style == "butter")
			{
				bits = (GodotDictionary)BUTTER_BITS.Duplicate();
			}
			bits["texture"] = bits_path;
			result.Add(bits);
		}
		return result;
	}

	public static GodotDictionary _with_texture(GodotDictionary @base, string path)
	{
		GodotDictionary result = (GodotDictionary)@base.Duplicate();
		result["texture"] = path;
		return result;
	}

	/// <summary>
	/// 挂僵尸身的局部坐标；X 用 `aSplatPos + 52 - mX`，Y 夹 20~100
	/// </summary>
	public static Vector2 _attached_offset(Zombie zombie, Bullet bullet, StringName style, Vector2 last_pos)
	{
		Vector2 splat = _splat_pos(bullet, style, last_pos);
		Vector2 local = new Vector2(
			splat.X + 52.0f - zombie.Position.X,
			Mathf.Clamp(splat.Y - zombie.Position.Y, 20.0f, 100.0f));
		StringName motion = bullet.definition.motion;
		if (motion == BulletDef.MOTION_BACKWARDS)
		{
			local.X -= 80.0f;
		}
		else if (bullet.Position.X > zombie.Position.X + 40.0f && motion != BulletDef.MOTION_LOBBED)
		{
			/* 越过了僵尸才命中（穿透弹）：溅痕往回收 60，别糊在僵尸前面 */
			local.X -= 60.0f;
		}
		return local;
	}

	/// <summary>
	/// 世界坐标（原版 `AddTodParticle()` 那一支）：抛物线弹体把溅点退回上一 tick 的 X
	/// </summary>
	public static Vector2 _world_offset(Bullet bullet, StringName style, Vector2 last_pos)
	{
		Vector2 splat = _splat_pos(bullet, style, last_pos);
		if (bullet.definition.motion == BulletDef.MOTION_LOBBED)
		{
			splat.X = last_pos.X;
		}
		return splat;
	}

	public static Vector2 _splat_pos(Bullet bullet, StringName style, Vector2 last_pos)
	{
		Vector2 splat = bullet.Position + new Vector2(12.0f, 12.0f);
		if (style == "pea" || style == "snowpea")
		{
			splat.X -= 15.0f;
		}
		else if (style == "puff")
		{
			splat.X -= 20.0f;
		}
		else if (style == "star")
		{
			if (bullet.definition.id == "pvz:cabbage" || bullet.definition.id == "pvz:kernel")
			{
				splat = last_pos + new Vector2(-38.0f, 23.0f);
			}
			else if (bullet.definition.id == "pvz:butter")
			{
				splat = last_pos + new Vector2(-20.0f, 63.0f);
			}
		}
		return splat;
	}

	public static void _spawn_system(Node parent, Vector2 at, GodotDictionary definition)
	{
		TodParticle.spawn(parent, at, definition);
	}

	/// <summary>
	/// 火豌豆：`fire_done` 从原版 t=0.25s（第 3 帧）起播，倍率 2 = 原版 24 fps / 12 fps
	/// </summary>
	public static void _spawn_fire(Node parent, Vector2 at)
	{
		if (parent == null || !GodotObject.IsInstanceValid(parent))
		{
			return;
		}
		var animator = new ReanimAnimator();
		if (!animator.setup_scene(FIRE_SCENE, "BulletImpact"))
		{
			animator.Free();
			return;
		}
		parent.AddChild(animator);
		animator.Position = at;
		animator.Scale = FIRE_SCALE;
		if (!animator.play(FIRE_ANIMATION, false, FIRE_SPEED))
		{
			animator.QueueFree();
			return;
		}
		animator.animation_finished += _ => _free_if_valid(animator);
		/* 动画信号丢了也要收场，别把一次性特效留在场上 */
		if (animator.IsInsideTree())
		{
			SceneTreeTimer timer = animator.GetTree().CreateTimer(FIRE_FALLBACK_SECONDS);
			timer.Timeout += () => _free_if_valid(animator);
		}
	}

	/// <summary>
	/// 火焰动画收场的小工具：延迟回调时节点可能已被清掉，先验活再 `queue_free()`
	/// </summary>
	private static void _free_if_valid(ReanimAnimator animator)
	{
		if (animator != null && GodotObject.IsInstanceValid(animator))
		{
			animator.QueueFree();
		}
	}

	#endregion
}
