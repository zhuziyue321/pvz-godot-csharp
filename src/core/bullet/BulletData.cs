using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 全部子弹 / 投掷物的静态数据表（`bullet` 注册表的登记源）。
///
/// 数据来源：原版 `Lawn/Projectile.cpp`：
///   · `gProjectileDefinition[]` —— 伤害；
///   · `Projectile::ProjectileInitialize()` —— 初始旋转 / 自转速度 / 缩放 / 特效；
///   · `Projectile::UpdateNormalMotion()` —— 每 tick 速度（原版 100 tick/s，这里存**每 tick**值，
///     运行时乘 100 换成 px/s）；
///   · `Projectile::Draw()` —— 贴图 id，再到 `pak/properties/resources.xml` 查实际文件。
///
/// 每颗子弹都有自己的 `.tscn`（`src/core/bullet/scenes/&lt;id&gt;.tscn`）：
/// 场景里预置 `Sprite`（静态贴图）或 `Animator`（`ReanimAnimator`），注册表按 `scene` 实例化。
/// 表现分两种：
///   · `texture` —— 静态贴图（豌豆 / 西瓜 / 玉米 / 篮球 / 星星 …），旋转与缩放照原版；
///   · `reanim` —— 用 R2GA 从 `pak/reanim/*.reanim` 转出来的动画场景（火豌豆 / 孢子）。
///
/// ⚠️ 这张表是**登记顺序**，不要按字母重排。
/// ⚠️ 条件编译里的 `PROJECTILE_PIERCE_SPIKE` / `LETTUCE` / `BEE` 不在 pak 里，不登记。
///
/// 移植自 `src/core/bullet/bullet_data.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BulletData : RefCounted
{
	public static readonly Godot.Collections.Array<GodotDictionary> BULLETS = new Godot.Collections.Array<GodotDictionary>
	{
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:pea" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/pea.tscn" },
			{ (Variant)"name", (Variant)"豌豆" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"straight" },
			{ (Variant)"speed", (Variant)3.33f },
			{ (Variant)"texture", (Variant)"res://pak/images/ProjectilePea.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
			{ (Variant)"damage_flags", (Variant)1 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:snowpea" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/snowpea.tscn" },
			{ (Variant)"name", (Variant)"寒冰豌豆" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"straight" },
			{ (Variant)"speed", (Variant)3.33f },
			{ (Variant)"texture", (Variant)"res://pak/images/ProjectileSnowPea.png" },
			/* `SnowPeaTrail.xml`：20 颗/秒循环撒、粒子钉在原地（`ParticlesDontFollow 1`）、寿命走完再淡 50 tick */
			{ (Variant)"trail", (Variant)new GodotDictionary { { (Variant)"texture", (Variant)"res://pak/particles/SnowFlakes.png" }, { (Variant)"cols", (Variant)3 }, { (Variant)"rows", (Variant)1 }, { (Variant)"row", (Variant)0 }, { (Variant)"frames", (Variant)3 }, { (Variant)"spawn_rate", (Variant)20.0f }, { (Variant)"loop", (Variant)true }, { (Variant)"dont_follow", (Variant)true }, { (Variant)"duration_min", (Variant)20.0f }, { (Variant)"duration_max", (Variant)20.0f }, { (Variant)"system_duration", (Variant)20 }, { (Variant)"radius_min", (Variant)0.0f }, { (Variant)"radius_max", (Variant)10.0f }, { (Variant)"speed_min", (Variant)10.0f }, { (Variant)"speed_max", (Variant)10.0f }, { (Variant)"accel_y", (Variant)5.0f }, { (Variant)"random_launch_spin", (Variant)true }, { (Variant)"spin_min", (Variant)(-600.0f) }, { (Variant)"spin_max", (Variant)600.0f }, { (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } }, { (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.6f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } }, { (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)20.0f, (Variant)20.0f, (Variant)1.0f } } }, { (Variant)"die_fade_ticks", (Variant)50.0f } } },
			{ (Variant)"trail_offset", (Variant)new GodotArray { (Variant)8.0f, (Variant)13.0f } },
			{ (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"chills", (Variant)true } } },
			{ (Variant)"damage_flags", (Variant)1 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:cabbage" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/cabbage.tscn" },
			{ (Variant)"name", (Variant)"卷心菜" },
			{ (Variant)"damage", (Variant)40 },
			{ (Variant)"motion", (Variant)"lobbed" },
			{ (Variant)"speed", (Variant)5.6f },
			/* 原版 `Draw()`：卷心菜 / 西瓜 / 冰西瓜都是 1.0（`DrawShadow()` 那条 1.6 只作用于影子） */
			{ (Variant)"rotation", (Variant)(-50.4f) },
			{ (Variant)"spin_min", (Variant)(-0.08f) },
			{ (Variant)"spin_max", (Variant)(-0.02f) },
			{ (Variant)"lob_min_z", (Variant)(-30.0f) },
			{ (Variant)"texture", (Variant)"res://pak/reanim/Cabbagepult_cabbage.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
			{ (Variant)"damage_flags", (Variant)13 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:melon" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/melon.tscn" },
			{ (Variant)"name", (Variant)"西瓜" },
			{ (Variant)"damage", (Variant)80 },
			{ (Variant)"motion", (Variant)"lobbed" },
			{ (Variant)"speed", (Variant)5.6f },
			{ (Variant)"rotation", (Variant)(-72.0f) },
			{ (Variant)"spin_min", (Variant)(-0.08f) },
			{ (Variant)"spin_max", (Variant)(-0.02f) },
			{ (Variant)"lob_min_z", (Variant)(-35.0f) },
			{ (Variant)"texture", (Variant)"res://pak/reanim/Melonpult_melon.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"splash", (Variant)true } } },
			{ (Variant)"damage_flags", (Variant)13 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:puff" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/puff.tscn" },
			{ (Variant)"name", (Variant)"孢子" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"puff" },
			{ (Variant)"speed", (Variant)3.33f },
			{ (Variant)"texture", (Variant)"res://pak/particles/PuffShroom_puff1.png" },
			{ (Variant)"scale_from", (Variant)0.3f },
			{ (Variant)"scale_ramp", (Variant)0.3f },
			{ (Variant)"trail", (Variant)new GodotDictionary { { (Variant)"texture", (Variant)"res://pak/particles/PuffShroom_puff2.png" }, { (Variant)"spawn_rate", (Variant)20.0f }, { (Variant)"loop", (Variant)true }, { (Variant)"dont_follow", (Variant)true }, { (Variant)"duration_min", (Variant)20.0f }, { (Variant)"duration_max", (Variant)20.0f }, { (Variant)"system_duration", (Variant)20 }, { (Variant)"radius_min", (Variant)0.0f }, { (Variant)"radius_max", (Variant)10.0f }, { (Variant)"speed_min", (Variant)10.0f }, { (Variant)"speed_max", (Variant)10.0f }, { (Variant)"accel_y", (Variant)5.0f }, { (Variant)"random_launch_spin", (Variant)true }, { (Variant)"spin_min", (Variant)(-600.0f) }, { (Variant)"spin_max", (Variant)600.0f }, { (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } }, { (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.6f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } }, { (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)20.0f, (Variant)20.0f, (Variant)1.0f } } }, { (Variant)"die_fade_ticks", (Variant)50.0f } } },
			{ (Variant)"trail_offset", (Variant)new GodotArray { (Variant)13.0f, (Variant)13.0f } },
			{ (Variant)"lifetime", (Variant)0.75f },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
			{ (Variant)"damage_flags", (Variant)9 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:wintermelon" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/wintermelon.tscn" },
			{ (Variant)"name", (Variant)"冰西瓜" },
			{ (Variant)"damage", (Variant)80 },
			{ (Variant)"motion", (Variant)"lobbed" },
			{ (Variant)"speed", (Variant)5.6f },
			{ (Variant)"rotation", (Variant)(-72.0f) },
			{ (Variant)"spin_min", (Variant)(-0.08f) },
			{ (Variant)"spin_max", (Variant)(-0.02f) },
			{ (Variant)"lob_min_z", (Variant)(-35.0f) },
			{ (Variant)"texture", (Variant)"res://pak/reanim/WinterMelon_projectile.png" },
			/* 原版 `SEED_WINTERMELON` 同样挂 `PARTICLE_SNOWPEA_TRAIL`，但 `AttachParticle` 的挂点是 (18, 23) */
			{ (Variant)"trail", (Variant)new GodotDictionary { { (Variant)"texture", (Variant)"res://pak/particles/SnowFlakes.png" }, { (Variant)"cols", (Variant)3 }, { (Variant)"rows", (Variant)1 }, { (Variant)"row", (Variant)0 }, { (Variant)"frames", (Variant)3 }, { (Variant)"spawn_rate", (Variant)20.0f }, { (Variant)"loop", (Variant)true }, { (Variant)"dont_follow", (Variant)true }, { (Variant)"duration_min", (Variant)20.0f }, { (Variant)"duration_max", (Variant)20.0f }, { (Variant)"system_duration", (Variant)20 }, { (Variant)"radius_min", (Variant)0.0f }, { (Variant)"radius_max", (Variant)10.0f }, { (Variant)"speed_min", (Variant)10.0f }, { (Variant)"speed_max", (Variant)10.0f }, { (Variant)"accel_y", (Variant)5.0f }, { (Variant)"random_launch_spin", (Variant)true }, { (Variant)"spin_min", (Variant)(-600.0f) }, { (Variant)"spin_max", (Variant)600.0f }, { (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } }, { (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.6f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } }, { (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)20.0f, (Variant)20.0f, (Variant)1.0f } } }, { (Variant)"die_fade_ticks", (Variant)50.0f } } },
			{ (Variant)"trail_offset", (Variant)new GodotArray { (Variant)18.0f, (Variant)23.0f } },
			{ (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"splash", (Variant)true }, { (Variant)"chills", (Variant)true } } },
			{ (Variant)"damage_flags", (Variant)13 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:fireball" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/fireball.tscn" },
			{ (Variant)"name", (Variant)"火豌豆" },
			{ (Variant)"damage", (Variant)40 },
			{ (Variant)"motion", (Variant)"straight" },
			{ (Variant)"speed", (Variant)3.33f },
			{ (Variant)"reanim", (Variant)"res://assets/reanim/projectiles/firepea/FirePea.scn" },
			{ (Variant)"animation", (Variant)"ALL_ANIMS" },
			{ (Variant)"reanim_offset", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)(-25.0f) } },
			{ (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"splash", (Variant)true }, { (Variant)"burns", (Variant)true } } },
			{ (Variant)"damage_flags", (Variant)1 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:star" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/star.tscn" },
			{ (Variant)"name", (Variant)"星星" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"star" },
			{ (Variant)"speed", (Variant)3.33f },
			{ (Variant)"spin_min", (Variant)0.05f },
			{ (Variant)"spin_max", (Variant)0.1f },
			{ (Variant)"texture", (Variant)"res://pak/images/Projectile_star.png" },
			{ (Variant)"star_angles", (Variant)new GodotArray { (Variant)180.0f, (Variant)90.0f, (Variant)(-90.0f), (Variant)30.0f, (Variant)(-30.0f) } },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
			{ (Variant)"damage_flags", (Variant)1 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:spike" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/spike.tscn" },
			{ (Variant)"name", (Variant)"尖刺" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"straight" },
			{ (Variant)"speed", (Variant)3.33f },
			{ (Variant)"texture", (Variant)"res://pak/images/ProjectileCactus.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:cattail_spike" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/cattail_spike.tscn" },
			{ (Variant)"name", (Variant)"猫尾草尖刺" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"homing" },
			/* 原版 `PROJECTILE_SPIKE` 与仙人掌共用 `IMAGE_PROJECTILECACTUS`；追踪时按 2 px/tick 归一 */
			{ (Variant)"speed", (Variant)2.0f },
			{ (Variant)"texture", (Variant)"res://pak/images/ProjectileCactus.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
			{ (Variant)"damage_flags", (Variant)11 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:basketball" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/basketball.tscn" },
			{ (Variant)"name", (Variant)"篮球" },
			{ (Variant)"damage", (Variant)75 },
			{ (Variant)"motion", (Variant)"lobbed" },
			{ (Variant)"speed", (Variant)5.6f },
			{ (Variant)"scale", (Variant)1.1f },
			{ (Variant)"spin_min", (Variant)0.05f },
			{ (Variant)"spin_max", (Variant)0.1f },
			{ (Variant)"lob_ground_z", (Variant)400.0f },
			{ (Variant)"texture", (Variant)"res://pak/reanim/Zombie_catapult_basketball.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"hits_plants", (Variant)true } } },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:kernel" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/kernel.tscn" },
			{ (Variant)"name", (Variant)"玉米粒" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"lobbed" },
			{ (Variant)"speed", (Variant)5.6f },
			/* 原版 `Draw()`：玉米粒 0.95（贴图 21x22，比豌豆略小一圈） */
			{ (Variant)"scale", (Variant)0.95f },
			{ (Variant)"spin_min", (Variant)(-0.2f) },
			{ (Variant)"spin_max", (Variant)(-0.08f) },
			{ (Variant)"lob_min_z", (Variant)(-30.0f) },
			{ (Variant)"texture", (Variant)"res://pak/reanim/Cornpult_kernal.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
			{ (Variant)"damage_flags", (Variant)13 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:cobbig" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/cobbig.tscn" },
			{ (Variant)"name", (Variant)"玉米加农炮" },
			{ (Variant)"damage", (Variant)1800 },
			{ (Variant)"motion", (Variant)"cob" },
			{ (Variant)"speed", (Variant)5.6f },
			{ (Variant)"scale", (Variant)0.9f },
			{ (Variant)"rotation", (Variant)90.0f },
			{ (Variant)"lob_vz", (Variant)(-8.0f) },
			{ (Variant)"lob_acc", (Variant)0.0f },
			{ (Variant)"texture", (Variant)"res://pak/reanim/CobCannon_cob.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary {  } },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:butter" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/butter.tscn" },
			{ (Variant)"name", (Variant)"黄油" },
			{ (Variant)"damage", (Variant)40 },
			{ (Variant)"motion", (Variant)"lobbed" },
			{ (Variant)"speed", (Variant)5.6f },
			/* 原版 `Draw()`：黄油 0.8（贴图 49x50 比玉米粒大得多，靠缩放收到原版块头） */
			{ (Variant)"scale", (Variant)0.8f },
			{ (Variant)"rotation", (Variant)(-50.4f) },
			{ (Variant)"spin_min", (Variant)(-0.08f) },
			{ (Variant)"spin_max", (Variant)(-0.02f) },
			{ (Variant)"lob_min_z", (Variant)(-32.0f) },
			{ (Variant)"texture", (Variant)"res://pak/reanim/Cornpult_butter.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"butters", (Variant)true } } },
			{ (Variant)"damage_flags", (Variant)13 },
		},
		new GodotDictionary
		{
			{ (Variant)"id", (Variant)"pvz:zombie_pea" },
			{ (Variant)"scene", (Variant)"res://src/core/bullet/scenes/zombie_pea.tscn" },
			{ (Variant)"name", (Variant)"僵尸豌豆" },
			{ (Variant)"damage", (Variant)20 },
			{ (Variant)"motion", (Variant)"backwards" },
			{ (Variant)"speed", (Variant)3.33f },
			{ (Variant)"texture", (Variant)"res://pak/images/ProjectilePea.png" },
			{ (Variant)"flags", (Variant)new GodotDictionary { { (Variant)"hits_plants", (Variant)true } } },
		},
	};
}
