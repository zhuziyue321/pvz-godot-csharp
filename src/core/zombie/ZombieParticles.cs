using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 僵尸掉部件的粒子 + 音效：原版 `Zombie::DropHead()` 与 `SetupReanimForLostArm()` 的尾部。
///
/// | 掉什么 | 粒子表 | 贴图 | 音效 |
/// | ------ | ------ | ---- | ---- |
/// | 头 | `pak/particles/ZombieHead.xml` | `ZombieHead.png`（64x61 单帧） | `limbs_pop.ogg` |
/// | 胳膊 | `pak/particles/ZombieArm.xml` | `ZombieArm.png`（26x50 单帧） | `limbs_pop.ogg` |
///
/// 出生点照原版 `GetTrackPosition()`：取身体 reanim 里对应 track 的当前位置
/// （`Anim_head1` / `Zombie_outerarm_lower`），找不到 track 才退回按原版手调偏移的近似值。
/// 头掉下来后翻滚落地弹一下（`GroundConstraint 90` + `CollisionReflect .3`），
/// 胳膊飞得更近、落地弹得更高（`GroundConstraint 60` + `CollisionReflect .5`），0.6 秒消失。
///
/// 音效只有一种（原版两处都 `PlayFoley(FOLEY_LIMBS_POP)`）；粒子只负责视觉，
/// 不跟着僵尸移动 —— 与原版一致（掉下来就留在原地）。
///
/// 移植自 `src/core/zombie/zombie_particles.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieParticles : RefCounted
{
	/// <summary>
	/// 原版 `FOLEY_LIMBS_POP`
	/// </summary>
	public const string LIMBS_POP_FOLEY = "res://pak/sounds/limbs_pop.ogg";

	/// <summary>
	/// 头部 track（原版 `GetTrackPosition("anim_head1")`；R2GA 后节点名首字母大写）
	/// </summary>
	public static readonly StringName HEAD_TRACK = "Anim_head1";

	/// <summary>
	/// 外臂下段 track（原版 `SetupReanimForLostArm()` default 分支取的 `Zombie_outerarm_lower`）
	/// </summary>
	public static readonly StringName ARM_TRACK = "Zombie_outerarm_lower";

	/// <summary>
	/// 找不到 track 时的近似落点（相对僵尸原点；原版 mPos + imageOffset + 手调偏移）
	/// </summary>
	public static readonly Vector2 HEAD_FALLBACK = new Vector2(11.0f, -58.0f);

	public static readonly Vector2 ARM_FALLBACK = new Vector2(45.0f, 78.0f);

	/// <summary>
	/// `particles/ZombieHead.xml` 逐字段翻译
	/// </summary>
	public static readonly GodotDictionary HEAD = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ZombieHead.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)180 },
		{ (Variant)"system_duration", (Variant)180 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)330.0f },
		{ (Variant)"speed_max", (Variant)330.0f },
		{ (Variant)"angle_min", (Variant)150.0f },
		{ (Variant)"angle_max", (Variant)185.0f },
		{ (Variant)"friction_x", (Variant)0.0f },
		{ (Variant)"friction_y", (Variant)0.0f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)17.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"ground_y", (Variant)90.0f },
		{ (Variant)"bounce", (Variant)0.3f },
		{ (Variant)"collision_spin_min", (Variant)(-3.0f) },
		{ (Variant)"collision_spin_max", (Variant)(-6.0f) },
		/* `ParticleSpinSpeed [-720 720] 0,40`：40% 寿命内转到停 */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f } } },
		/* `CollisionReflect .3 .3,40 0,50` / `CollisionSpin [-3 -6] 0,40` 的倍率轨道 */
		{ (Variant)"bounce_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.4f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.5f } } },
		{ (Variant)"collision_spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f } } },
		{ (Variant)"alpha_fade_from", (Variant)0.95f },
	};

	/// <summary>
	/// `particles/ZombieHeadPool.xml` 逐字段翻译：泳池里掉头不喷普通头，而是往水面砸一颗
	/// 「水花头」—— 没有 `GroundConstraint`、没有反弹，飞起来直接落进水里化掉
	/// </summary>
	public static readonly GodotDictionary HEAD_POOL = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ZombieHead.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50 },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)330.0f },
		{ (Variant)"speed_max", (Variant)330.0f },
		{ (Variant)"angle_min", (Variant)150.0f },
		{ (Variant)"angle_max", (Variant)185.0f },
		{ (Variant)"friction_x", (Variant)0.0f },
		{ (Variant)"friction_y", (Variant)0.0f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)17.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f } } },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// `particles/ZombieArm.xml` 逐字段翻译（没写 `ParticleDuration`，用 `SystemDuration`）
	/// </summary>
	public static readonly GodotDictionary ARM = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ZombieArm.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"system_duration", (Variant)60 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)40.0f },
		{ (Variant)"speed_max", (Variant)40.0f },
		{ (Variant)"angle_min", (Variant)90.0f },
		{ (Variant)"angle_max", (Variant)185.0f },
		{ (Variant)"friction_x", (Variant)0.0f },
		{ (Variant)"friction_y", (Variant)0.0f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)15.0f },
		{ (Variant)"spin_min", (Variant)0.0f },
		{ (Variant)"spin_max", (Variant)360.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"ground_y", (Variant)60.0f },
		{ (Variant)"bounce", (Variant)0.5f },
		{ (Variant)"collision_spin_min", (Variant)3.0f },
		{ (Variant)"collision_spin_max", (Variant)6.0f },
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f } } },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
	};

	/// <summary>
	/// `particles/Dust_Foot.xml` 逐字段翻译（撑杆跳跑动扬尘；6~8 颗、0.2 秒）
	///
	/// `Field Position X 0 EaseOut [10 20] / Y 0 EaseOut [-10 0]` 走 `pos_x_track` /
	/// `pos_y_track`（每颗粒子抽一次插值，整段寿命漂 10~20 px 往右上）；
	/// `ParticleAlpha [.4 .6],20 0` = 0.5 保持到 20%，余下 80% 淡到 0。
	/// </summary>
	public static readonly GodotDictionary DUST_FOOT = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Dust_puffs.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count_min", (Variant)6 },
		{ (Variant)"count_max", (Variant)8 },
		{ (Variant)"duration", (Variant)20 },
		{ (Variant)"system_duration", (Variant)20 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)0.0f, (Variant)10.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)0.0f, (Variant)4.0f } },
		{ (Variant)"scale_start_min", (Variant)0.2f },
		{ (Variant)"scale_start_max", (Variant)0.3f },
		{ (Variant)"scale_min", (Variant)0.6f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"scale_ramp_from", (Variant)0.7f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.2f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)10.0f, (Variant)20.0f, (Variant)1.0f } } },
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)(-10.0f), (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"tint", (Variant)new Color(0.5f, 0.4f, 0.1f) },
		{ (Variant)"random_angle", (Variant)false },
		{ (Variant)"angle_min", (Variant)0.0f },
		{ (Variant)"angle_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)0.0f },
		{ (Variant)"speed_max", (Variant)0.0f },
		{ (Variant)"friction_x", (Variant)0.0f },
		{ (Variant)"friction_y", (Variant)0.0f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)0.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
	};

	/// <summary>
	/// 扬尘的出生点（原版 `mX + 81, mY + 106`，相对僵尸原点）
	/// </summary>
	public static readonly Vector2 DUST_FOOT_OFFSET = new Vector2(81.0f, 106.0f);

	/// <summary>
	/// 化冻的碎冰：`particles/IceTrapRelease.xml`
	///
	/// 5~10 颗冰晶（`icetrap_particles.png` 4 帧）从脚下 60×80 的框里朝四周崩开
	/// （速度 100~150、随机自转 ±600），50 tick 寿命；`Acceleration Y 0 15,40` 是 40 tick 内
	/// 把下落加速度从 0 拉到 15，这里按常值 15 近似。
	/// </summary>
	public static readonly GodotDictionary ICE_TRAP_RELEASE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/icetrap_particles.png" },
		{ (Variant)"cols", (Variant)4 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)4 },
		{ (Variant)"count_min", (Variant)5 },
		{ (Variant)"count_max", (Variant)10 },
		{ (Variant)"duration", (Variant)50 },
		{ (Variant)"system_duration", (Variant)100 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-20.0f), (Variant)0.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-70.0f), (Variant)(-10.0f) } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)150.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"accel_y", (Variant)15.0f },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.5f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)1.5f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-600.0f) },
		{ (Variant)"spin_max", (Variant)600.0f },
	};

	/// <summary>
	/// 化冻碎冰的出生点（原版 `AddAttachedParticle(75, 106, ...)`，相对僵尸原点）
	/// </summary>
	public static readonly Vector2 ICE_TRAP_RELEASE_OFFSET = new Vector2(75.0f, 106.0f);

	/// <summary>
	/// 冰封解除：在僵尸脚下撒一撮碎冰（原版 `PARTICLE_ICE_TRAP_RELEASE`）
	/// </summary>
	public static void ice_trap_release(Zombie zombie)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		TodParticle.spawn(parent, zombie.Position + ICE_TRAP_RELEASE_OFFSET, ICE_TRAP_RELEASE);
	}

	/// <summary>
	/// 伴舞从地里升起：`particles/DancerRise.xml` 的「土块飞溅」一支
	///
	/// 原版同一系统里还有一簇大土块（`DIRTBIG`，2 秒后落定）；这里只保留飞溅那支，
	/// 大土块在草坪上滞留 2 秒会盖住僵尸，视觉噪音比原版大。
	/// </summary>
	public static readonly GodotDictionary DANCER_RISE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"count_min", (Variant)10 },
		{ (Variant)"count_max", (Variant)14 },
		{ (Variant)"duration_min", (Variant)30 },
		{ (Variant)"duration_max", (Variant)40 },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)25.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-30.0f), (Variant)0.0f } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"angle_min", (Variant)120.0f },
		{ (Variant)"angle_max", (Variant)240.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-1720.0f) },
		{ (Variant)"spin_max", (Variant)1720.0f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
	};

	/// <summary>
	/// 升起时的音效（原版 `FOLEY_GRAVESTONE_RUMBLE`）
	/// </summary>
	public const string GRAVESTONE_RUMBLE_FOLEY = "res://pak/sounds/gravestone_rumble.ogg";

	/// <summary>
	/// 升起时在「僵尸脚下 + (60, 110)」撒一把土（原版 `PARTICLE_DANCER_RISE` 的出生点）
	/// </summary>
	public static void dancer_rise(Node parent, Vector2 at, int z_index_)
	{
		if (parent == null)
		{
			return;
		}
		GodotDictionary definition = (GodotDictionary)DANCER_RISE.Duplicate();
		definition["z_index"] = z_index_ - 1;
		TodParticle.spawn(parent, at, definition);
		_play_rise_foley(GRAVESTONE_RUMBLE_FOLEY, GRAVESTONE_RUMBLE_PITCH);
	}

	/// <summary>
	/// 从墓碑里爬出来：`particles/ZombieRise.xml` 的「土块飞溅」一支（`SpawnRate 50,70 0,90`）
	///
	/// 原版同一系统还有一簇 `DIRTBIG` 大土块，见下面的 `GRAVE_RISE_CLUMPS`。
	/// </summary>
	public static readonly GodotDictionary GRAVE_RISE_SPLASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_rate", (Variant)50.0f },
		{ (Variant)"spawn_rate_end", (Variant)70.0f },
		{ (Variant)"spawn_rate_end_at", (Variant)0.9f },
		{ (Variant)"max_active", (Variant)50 },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)25.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-30.0f), (Variant)0.0f } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"angle_min", (Variant)120.0f },
		{ (Variant)"angle_max", (Variant)240.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-1720.0f) },
		{ (Variant)"spin_max", (Variant)1720.0f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
	};

	/// <summary>
	/// `ZombieRise.xml` 的 `DirtClumps`：6 颗大土块、2 秒、`ParticleScale 0 → [.7 .9],10`
	/// （爬到寿命的 10% 就到位），横向漂 `-25~25`、下沉 `12~18`、带 `Shake 2 0` 的抖动
	/// </summary>
	public static readonly GodotDictionary GRAVE_RISE_CLUMPS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtbig.png" },
		{ (Variant)"cols", (Variant)4 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)4 },
		{ (Variant)"count", (Variant)6 },
		{ (Variant)"duration", (Variant)200 },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)5.0f, (Variant)15.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-18.0f), (Variant)(-12.0f) } },
		{ (Variant)"speed_min", (Variant)0.0f },
		{ (Variant)"speed_max", (Variant)0.0f },
		{ (Variant)"scale_start_min", (Variant)0.0f },
		{ (Variant)"scale_start_max", (Variant)0.0f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"scale_ramp_end", (Variant)0.1f },
		{ (Variant)"pos_x_track", (Variant)new GodotArray
			{
				new GodotArray { (Variant)(-5.0f), (Variant)5.0f, (Variant)0.0f },
				new GodotArray { (Variant)(-25.0f), (Variant)25.0f, (Variant)0.5f },
			} },
		{ (Variant)"pos_y_track", (Variant)new GodotArray
			{
				new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f },
				new GodotArray { (Variant)12.0f, (Variant)18.0f, (Variant)0.5f },
			} },
		{ (Variant)"shake_x", (Variant)2.0f },
		{ (Variant)"shake_y", (Variant)2.0f },
		{ (Variant)"alpha_fade_from", (Variant)0.94f },
	};

	/// <summary>
	/// 打僵尸关的 `DirtClumps`（`WhackAZombieRise.xml`）：和普通关同一把大土块，
	/// 但寿命 / 系统都是 100 tick，`SystemAlpha` 收到 94%
	/// </summary>
	public static readonly GodotDictionary WHACK_RISE_CLUMPS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtbig.png" },
		{ (Variant)"cols", (Variant)4 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)4 },
		{ (Variant)"count", (Variant)6 },
		{ (Variant)"duration", (Variant)100 },
		{ (Variant)"system_duration", (Variant)100 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)5.0f, (Variant)15.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-18.0f), (Variant)(-12.0f) } },
		{ (Variant)"speed_min", (Variant)0.0f },
		{ (Variant)"speed_max", (Variant)0.0f },
		{ (Variant)"scale_start_min", (Variant)0.0f },
		{ (Variant)"scale_start_max", (Variant)0.0f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"scale_ramp_end", (Variant)0.1f },
		{ (Variant)"pos_x_track", (Variant)new GodotArray
			{
				new GodotArray { (Variant)(-5.0f), (Variant)5.0f, (Variant)0.0f },
				new GodotArray { (Variant)(-25.0f), (Variant)25.0f, (Variant)0.5f },
			} },
		{ (Variant)"pos_y_track", (Variant)new GodotArray
			{
				new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f },
				new GodotArray { (Variant)12.0f, (Variant)18.0f, (Variant)0.5f },
			} },
		{ (Variant)"shake_x", (Variant)2.0f },
		{ (Variant)"shake_y", (Variant)2.0f },
		{ (Variant)"alpha_fade_from", (Variant)0.94f },
	};

	/// <summary>
	/// 打僵尸关从墓碑冒出来的土（原版 `PARTICLE_WHACK_A_ZOMBIE_RISE`，`WhackAZombieRise.xml`
	/// 的 `DirtSplash`；同文件还有一支大土块，见 `WHACK_RISE_CLUMPS`）
	/// </summary>
	public static readonly GodotDictionary WHACK_RISE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_rate", (Variant)50.0f },
		{ (Variant)"spawn_rate_end", (Variant)60.0f },
		{ (Variant)"spawn_rate_end_at", (Variant)0.8f },
		{ (Variant)"max_active", (Variant)50 },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)100 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)25.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-30.0f), (Variant)0.0f } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"angle_min", (Variant)120.0f },
		{ (Variant)"angle_max", (Variant)240.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-1720.0f) },
		{ (Variant)"spin_max", (Variant)1720.0f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
	};

	/// <summary>
	/// 原版 `FOLEY_DIRT_RISE`（打僵尸关从墓碑冒出来时播）
	/// </summary>
	public const string DIRT_RISE_FOLEY = "res://pak/sounds/dirt_rise.ogg";

	/// <summary>
	/// 原版 `FOLEY_DIRT_RISE` 的 `mPitchRange`（随机升 0~5 个半音）
	/// </summary>
	public const float DIRT_RISE_PITCH = 5.0f;

	/// <summary>
	/// 原版 `FOLEY_GRAVESTONE_RUMBLE` 的 `mPitchRange`（随机升 0~10 个半音）
	/// </summary>
	public const float GRAVESTONE_RUMBLE_PITCH = 10.0f;

	/// <summary>
	/// 同一 foley 的最小间隔（原版 `SoundSystemHasFoleyPlayedTooRecently()`：10 cs 内不再叠一遍）
	/// </summary>
	private const ulong RISE_FOLEY_GAP_MS = 100;

	private static readonly System.Collections.Generic.Dictionary<string, ulong> _rise_foley_last =
		new System.Collections.Generic.Dictionary<string, ulong>();

	/// <summary>
	/// 出土 foley 的去重闸：同一组 2~3 只僵尸同一帧冒出来时，原版只响一次
	/// </summary>

	/// <summary>
	/// 特效该挂的层：优先进场时注入的 `Entity.context.battlefield`，
	/// 没注入（非实体 / 老调用方）才退回父节点（P1-2：不再到处 `GetParent()`）
	/// </summary>
	private static Node _effects_parent(Node2D node)
	{
		var context = (node as Entity)?.context;
		if (context != null && context.battlefield != null && GodotObject.IsInstanceValid(context.battlefield))
		{
			return context.battlefield;
		}
		return node.GetParent();
	}

		private static bool _rise_foley_ready(string path)
	{
		if (path.Length == 0)
		{
			return false;
		}
		ulong now = Time.GetTicksMsec();
		if (_rise_foley_last.TryGetValue(path, out ulong last) && now - last < RISE_FOLEY_GAP_MS)
		{
			return false;
		}
		_rise_foley_last[path] = now;
		return true;
	}

	/// <summary>
	/// 播一声出土 foley（带原版的音高随机）
	/// </summary>
	private static void _play_rise_foley(string path, float pitchRange)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream, 0.0f, default, pitchRange);
		}
	}

	/// <summary>
	/// 从墓碑里爬出来的一拍：脚下撒土 + 播对应 foley（原版 `Zombie::RiseFromGrave()` 的地面分支）
	///
	/// [param whack] 打僵尸关换 `WhackAZombieRise`（细土 + 大土块两支）+ `FOLEY_DIRT_RISE`；
	/// 普通关走 `ZombieRise`（同样两支）+ `FOLEY_GRAVESTONE_RUMBLE`。
	///
	/// 粒子不写 `z_index`：原版这支落在 `RENDER_LAYER_PARTICLE`（压住僵尸 / 植物），
	/// 本作同样走缺省的粒子带（`TodParticle.DEFAULT_Z_INDEX`）。
	/// </summary>
	public static void grave_rise(Node parent, Vector2 at, bool whack = false)
	{
		if (parent == null)
		{
			return;
		}
		// 两个 foley 在原版都带音高随机（`FOLEY_DIRT_RISE` 5、`FOLEY_GRAVESTONE_RUMBLE` 10，
		// 即每次随机升 0~N 个半音），这里自己播，不再交给粒子系统那条无音高通道
		if (_rise_foley_ready(whack ? DIRT_RISE_FOLEY : GRAVESTONE_RUMBLE_FOLEY))
		{
			_play_rise_foley(whack ? DIRT_RISE_FOLEY : GRAVESTONE_RUMBLE_FOLEY,
				whack ? DIRT_RISE_PITCH : GRAVESTONE_RUMBLE_PITCH);
		}
		var splash = (GodotDictionary)(whack ? WHACK_RISE : GRAVE_RISE_SPLASH).Duplicate();
		TodParticle.spawn(parent, at, splash);
		var clumps = (GodotDictionary)(whack ? WHACK_RISE_CLUMPS : GRAVE_RISE_CLUMPS).Duplicate();
		TodParticle.spawn(parent, at, clumps);
	}

	/// <summary>
	/// `particles/TallNutBlock.xml` 逐字段翻译（撑杆跳撞高坚果那一下的星星）
	/// `ParticleAlpha 1,40 0` = 前 40% 不透明，剩下 60% 淡到 0
	/// </summary>
	public static readonly GodotDictionary TALL_NUT_BLOCK = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Star40.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)6 },
		{ (Variant)"duration", (Variant)20 },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)100.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"angle_min", (Variant)0.0f },
		{ (Variant)"angle_max", (Variant)0.0f },
		{ (Variant)"scale_min", (Variant)0.2f },
		{ (Variant)"scale_max", (Variant)0.4f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.4f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"tint", (Variant)new Color(1.0f, 0.9f, 0.0f) },
		{ (Variant)"friction_x", (Variant)0.0f },
		{ (Variant)"friction_y", (Variant)0.0f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)0.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-1400.0f) },
		{ (Variant)"spin_max", (Variant)1400.0f },
	};

	/// <summary>
	/// `particles/ZombieTrafficCone.xml` / `ZombiePail.xml` / `ZombieDoor.xml`
	/// 的共同骨架（三者只有角度 / 寿命 / 落地高度 / 贴图不同）
	/// </summary>
	public static readonly GodotDictionary GEAR = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)200.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"friction_x", (Variant)0.0f },
		{ (Variant)"friction_y", (Variant)0.0f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)17.0f },
		{ (Variant)"spin_min", (Variant)(-400.0f) },
		{ (Variant)"spin_max", (Variant)(-200.0f) },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"bounce", (Variant)0.3f },
		{ (Variant)"collision_spin_min", (Variant)(-6.0f) },
		{ (Variant)"collision_spin_max", (Variant)(-3.0f) },
		/* 四张文具 xml 都是 `ParticleSpinSpeed … 0,40`：40% 寿命内转到停 */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f } } },
	};

	/// <summary>
	/// 头盔 / 护盾 / 杆的静态贴图（原版 `IMAGE_REANIM_ZOMBIE_*` / `IMAGE_ZOMBIEPOLE`）
	/// </summary>
	public static readonly GodotDictionary REANIM_TEXTURES = new GodotDictionary
	{
		{ (Variant)"cone", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_cone1.png", (Variant)"res://pak/reanim/Zombie_cone2.png", (Variant)"res://pak/reanim/Zombie_cone3.png" } },
		{ (Variant)"bucket", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_bucket1.png", (Variant)"res://pak/reanim/Zombie_bucket2.png", (Variant)"res://pak/reanim/Zombie_bucket3.png" } },
		{ (Variant)"door", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_screendoor1.png", (Variant)"res://pak/reanim/Zombie_screendoor2.png", (Variant)"res://pak/reanim/Zombie_screendoor3.png" } },
		{ (Variant)"football", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_football_helmet.png", (Variant)"res://pak/reanim/Zombie_football_helmet2.png", (Variant)"res://pak/reanim/Zombie_football_helmet3.png" } },
		{ (Variant)"newspaper", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_paper_paper1.png", (Variant)"res://pak/reanim/Zombie_paper_paper2.png", (Variant)"res://pak/reanim/Zombie_paper_paper3.png" } },
		{ (Variant)"pole", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_polevaulter_pole.png" } },
		{ (Variant)"digger_hardhat", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_digger_hardhat.png", (Variant)"res://pak/reanim/Zombie_digger_hardhat2.png", (Variant)"res://pak/reanim/Zombie_digger_hardhat3.png" } },
		/* 磁力菇吸走的杆 / 镐（原版 `IMAGE_ZOMBIEPOGO` 图集没导出，用 reanim 里同名的单帧） */
		{ (Variant)"pogo", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_pogo_stick.png", (Variant)"res://pak/reanim/Zombie_pogo_stick2.png", (Variant)"res://pak/reanim/Zombie_pogo_stick3.png" } },
		{ (Variant)"pickaxe", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_digger_pickaxe.png" } },
	};

	/// <summary>
	/// 破损分档 / 掉落粒子的部件 track
	/// </summary>
	public static readonly GodotDictionary TRACKS = new GodotDictionary
	{
		{ (Variant)"cone", (Variant)"Anim_cone" },
		{ (Variant)"bucket", (Variant)"Anim_bucket" },
		{ (Variant)"door", (Variant)"Anim_screendoor" },
		{ (Variant)"football", (Variant)"Zombie_football_helmet" },
		{ (Variant)"newspaper", (Variant)"Zombie_paper_paper" },
		{ (Variant)"pole", (Variant)"Zombie_polevaulter_pole" },
		{ (Variant)"digger_hardhat", (Variant)"Zombie_digger_hardhat" },
		{ (Variant)"pogo", (Variant)"Zombie_pogo_stick" },
		{ (Variant)"pickaxe", (Variant)"Zombie_digger_pickaxe" },
	};

	/// <summary>
	/// 模组扩展的「头盔 / 护盾件」：贴图三档、部件 track、掉落粒子借用哪一档参数、
	/// 以及是不是整块挡在身前的 `anim_screendoor` 类护盾。
	/// </summary>
	public sealed class GearSpec
	{
		/// <summary>三档贴图（0 完好 / 1 一档破 / 2 二档破），至少一张</summary>
		public string[] textures = Array.Empty<string>();

		/// <summary>挂在哪根 reanim 轨道上（如 `Anim_screendoor`）</summary>
		public StringName track = "";

		/// <summary>按整块护盾处理（摘盾要撤门手臂、磁力菇能吸、不许掉胳膊）</summary>
		public bool screen_shield;

		/// <summary>装配动画器时就套第 1 档贴图（预览 / 图鉴 / 卡面也生效）</summary>
		public bool equip_at_spawn;

		/// <summary>掉落粒子借用哪种件的参数（`door` / `newspaper` / …；空 = 用 kind 自己）</summary>
		public StringName particle_kind = "";
	}

	/// <summary>模组登记的扩展件：kind → GearSpec（本体表 `REANIM_TEXTURES` / `TRACKS` 不动）</summary>
	private static readonly Dictionary<string, GearSpec> _extra_gears = new();

	/// <summary>
	/// 登记一件模组自带的头盔 / 护盾（如电视版垃圾桶）：贴图、轨道与掉落参数都走数据，
	/// 核心不再写死具体盾种。
	/// </summary>
	public static void register_gear(StringName kind, string[] textures, StringName track,
		bool screen_shield = false, bool equip_at_spawn = false, StringName particle_kind = default)
	{
		if (kind == "" || textures == null || textures.Length == 0)
		{
			Log.Error($"ZombieParticles：扩展件 {kind} 的贴图为空，登记被拒");
			return;
		}
		_extra_gears[kind.ToString()] = new GearSpec
		{
			textures = textures,
			track = track,
			screen_shield = screen_shield,
			equip_at_spawn = equip_at_spawn,
			particle_kind = particle_kind,
		};
	}

	/// <summary>撤销一件扩展件登记（模组卸载用）</summary>
	public static void unregister_gear(StringName kind)
	{
		_extra_gears.Remove(kind.ToString());
	}

	/// <summary>这个盾种是不是「整块挡在身前」的 screendoor 类护盾（模组登记的看 `screen_shield`）</summary>
	public static bool is_screen_shield_gear(StringName kind)
	{
		return _extra_gears.TryGetValue(kind.ToString(), out var spec) && spec.screen_shield;
	}

	/// <summary>扩展件的 track；没登记返回空（本体件不走这里）</summary>
	public static StringName get_gear_track(StringName kind)
	{
		return _extra_gears.TryGetValue(kind.ToString(), out var spec) ? spec.track : "";
	}

	/// <summary>装配动画器时套的出生贴图（track + 第 1 档贴图）；没登记 / 不需要返回空字典</summary>
	public static GodotDictionary get_spawn_gear(StringName kind)
	{
		if (!_extra_gears.TryGetValue(kind.ToString(), out var spec) || !spec.equip_at_spawn
			|| spec.track == "" || spec.textures.Length == 0)
		{
			return new GodotDictionary();
		}
		return new GodotDictionary
		{
			{ "track", (Variant)spec.track },
			{ "texture", (Variant)spec.textures[0] },
		};
	}

	/// <summary>给动画器套上「出生自带护盾贴图」（`get_spawn_gear()` 为空时什么都不做）</summary>
	public static void apply_spawn_gear(ZombieAnimator animator, StringName kind)
	{
		if (animator == null)
		{
			return;
		}
		GodotDictionary gear = get_spawn_gear(kind);
		if (gear.Count == 0)
		{
			return;
		}
		animator.set_texture_override(gear["track"].AsStringName(),
			AssetRegistry.get_texture(gear["texture"].AsString()));
	}

	/// <summary>
	/// 头盔掉落：按破损档取 `cone1/2/3`、`bucket1/2/3`（原版 `DropHelm()` 的 `OverrideImage`）
	/// </summary>
	public static void drop_gear(Zombie zombie, StringName kind, int damage_index)
	{
		if (kind == "digger_hardhat")
		{
			drop_headlight(zombie);
			return;
		}
		GodotDictionary definition = _gear_definition(kind, damage_index);
		if (definition.Count == 0)
		{
			return;
		}
		_spawn(zombie, definition, Zombie.get_gear_track(kind), Vector2.Zero, "");
	}

	/// <summary>
	/// `ZombieHeadLight.xml`：矿工安全帽被打掉（原版 `DropHelm()` 的 `HELMTYPE_DIGGER` 分支，
	/// 用 `IMAGE_REANIM_ZOMBIE_DIGGER_HARDHAT3` + `PARTICLE_ZOMBIE_HEADLIGHT`，帽子带自转弹出去）
	/// </summary>
	public static void drop_headlight(Zombie zombie)
	{
		var definition = new GodotDictionary
		{
			{ (Variant)"texture", (Variant)"res://pak/reanim/Zombie_digger_hardhat3.png" },
			{ (Variant)"spawn_min_active", (Variant)1 },
			{ (Variant)"speed_min", (Variant)200.0f },
			{ (Variant)"speed_max", (Variant)200.0f },
			{ (Variant)"system_duration", (Variant)50 },
			{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
			{ (Variant)"stretch", (Variant)(-1.0f) },
			{ (Variant)"scale_start_min", (Variant)0.8f },
			{ (Variant)"scale_start_max", (Variant)0.8f },
			{ (Variant)"scale_min", (Variant)0.8f },
			{ (Variant)"scale_max", (Variant)0.8f },
			{ (Variant)"angle_min", (Variant)180.0f },
			{ (Variant)"angle_max", (Variant)240.0f },
			{ (Variant)"accel_y", (Variant)17.0f },
			{ (Variant)"ground_y", (Variant)90.0f },
			{ (Variant)"spin_min", (Variant)200.0f },
			{ (Variant)"spin_max", (Variant)400.0f },
			{ (Variant)"bounce", (Variant)0.3f },
			{ (Variant)"collision_spin_min", (Variant)3.0f },
			{ (Variant)"collision_spin_max", (Variant)6.0f },
		};
		_spawn(zombie, definition, "Zombie_digger_hardhat", Vector2.Zero, "");
	}

	/// <summary>
	/// 撑杆跳落地掉杆：借用 `ZombieHead.xml` 的翻滚 + `IMAGE_ZOMBIEPOLE` 覆盖
	/// （原版 `DropZombiePole()` 的 `PARTICLE_ZOMBIE_HEAD` + `OverrideImage`）
	/// </summary>
	public static void drop_pole(Zombie zombie)
	{
		GodotDictionary definition = (GodotDictionary)HEAD.Duplicate();
		GodotArray pole_textures = REANIM_TEXTURES["pole"].AsGodotArray();
		definition["texture"] = pole_textures[0].AsString();
		_spawn(zombie, definition, TRACKS["pole"].AsStringName(), Vector2.Zero, "");
	}

	/// <summary>
	/// 掉头：喷一颗头 + `limbs_pop`（原版 `Zombie::DropHead()` 末尾）
	///
	/// 泳池里换成 `ZombieHeadPool.xml`（没有落地约束 / 反弹，落水即化）。
	/// </summary>
	public static void drop_head(Zombie zombie)
	{
		GodotDictionary definition = zombie != null && zombie.is_in_pool() ? HEAD_POOL : HEAD;
		_spawn(zombie, definition, HEAD_TRACK, HEAD_FALLBACK);
	}

	/// <summary>
	/// 撑杆跳跑动时脚下的尘土（原版 `PARTICLE_DUST_FOOT`，`UpdateZombieWalking()` 每圈
	/// 0.16 / 0.67 各撒一把，位置 `(mX + 81, mY + 106)`；不挂在僵尸身上，落地就不动）
	///
	/// z 排在僵尸下一层（原版传的是 `mRenderOrder - 1`）：压着植物、压在僵尸身后。
	/// </summary>
	public static void dust_foot(Zombie zombie)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		GodotDictionary definition = (GodotDictionary)DUST_FOOT.Duplicate();
		definition["z_index"] = zombie.ZIndex - 1;
		TodParticle.spawn(parent, zombie.Position + DUST_FOOT_OFFSET, definition);
	}

	/// <summary>
	/// 撑杆跳撞上高坚果 / 巨型坚果的那一下（原版 `PARTICLE_TALL_NUT_BLOCK`，在
	/// `(植物 mX + 60, 植物 mY - 20)` 炸一把星星，z 压在本行僵尸之上 = `mRenderOrder + 1`）
	///
	/// [param at] 已经是草坪层坐标（调用方拿植物的 `position` 算）
	/// </summary>
	public static void tall_nut_block(Node2D zombie, Vector2 at)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		GodotDictionary definition = (GodotDictionary)TALL_NUT_BLOCK.Duplicate();
		definition["z_index"] = zombie.ZIndex + 1;
		TodParticle.spawn(parent, at, definition);
	}

	/// <summary>
	/// 掉胳膊：喷一条手臂 + `limbs_pop`（原版 `SetupReanimForLostArm()` 尾部；
	/// 泳池里的僵尸原版不喷，`Zombie._drop_arm()` 已经按 `is_in_pool()` 挡掉，这里只管陆地那一支）。
	/// `track` 是手臂粒子出生点：default 分支取 `Zombie_outerarm_lower`，撑杆跳取自己的下臂。
	/// </summary>
	public static void drop_arm(Zombie zombie, StringName track = default)
	{
		// C# 的 `default(StringName)` 是空的 StringName，源版默认值就是 `ARM_TRACK`
		StringName arm_track = track == default ? ARM_TRACK : track;
		_spawn(zombie, ARM, arm_track, ARM_FALLBACK);
	}

	/// <summary>
	/// 子弹命中僵尸的溅射 / 撞击音：具体分弹种演出交给 `BulletImpactEffect`
	/// （原版 `Projectile::DoImpact()` 的 `AddAttachedParticle()` + `PlayImpactSound()`）
	/// </summary>
	public static void hit(Zombie zombie, Bullet bullet)
	{
		BulletImpactEffect.play(zombie, bullet);
	}

	#region 内部

	/// <summary>
	/// 头盔 / 护盾按破损档取贴图（0 完好 / 1 一档破 / 2 二档破）
	/// </summary>
	public static string get_gear_texture(StringName kind, int damage_index)
	{
		if (_extra_gears.TryGetValue(kind.ToString(), out var spec) && spec.textures.Length > 0)
		{
			return spec.textures[Mathf.Clamp(damage_index, 0, spec.textures.Length - 1)];
		}
		GodotArray list = REANIM_TEXTURES.ContainsKey(kind) ? REANIM_TEXTURES[kind].AsGodotArray() : new GodotArray();
		if (list.Count == 0)
		{
			return "";
		}
		return list[Mathf.Clamp(damage_index, 0, list.Count - 1)].AsString();
	}

	/// <summary>掉落粒子借用哪一种件的参数：模组件可点名（垃圾桶借 `door`），其余用 kind 自己</summary>
	private static string _gear_particle_kind(StringName kind)
	{
		if (_extra_gears.TryGetValue(kind.ToString(), out var spec) && spec.particle_kind != "")
		{
			return spec.particle_kind.ToString();
		}
		return kind.ToString();
	}

	/// <summary>
	/// 三种掉落粒子的差异（逐字段照 `pak/particles/Zombie*.xml`）
	/// </summary>
	public static GodotDictionary _gear_definition(StringName kind, int damage_index)
	{
		if (get_gear_texture(kind, 0) == "" || kind == "pole")
		{
			return new GodotDictionary();
		}
		GodotDictionary definition = (GodotDictionary)GEAR.Duplicate();
		definition["texture"] = get_gear_texture(kind, damage_index);
		switch (_gear_particle_kind(kind))
		{
			case "cone":
				definition["angle_min"] = 100.0f;
				definition["angle_max"] = 140.0f;
				definition["system_duration"] = 50;
				definition["alpha_fade_from"] = 0.8f;
				definition["ground_y"] = 90.0f;
				break;
			case "bucket":
				definition["angle_min"] = 120.0f;
				definition["angle_max"] = 180.0f;
				definition["system_duration"] = 50;
				definition["alpha_fade_from"] = 0.8f;
				definition["ground_y"] = 90.0f;
				break;
			case "door":
				// 铁网门 / 模组登记的 screendoor 类护盾（如电视版垃圾桶，粒子参数借这一档）
				definition["angle_min"] = 120.0f;
				definition["angle_max"] = 180.0f;
				definition["system_duration"] = 40;
				definition["alpha_fade_from"] = 0.6f;
				definition["ground_y"] = 30.0f;
				break;
			case "football":
				// `ZombieHelmet.xml`：50 tick、落地 90、反弹 .3、自转 -200~-400
				definition["angle_min"] = 120.0f;
				definition["angle_max"] = 180.0f;
				definition["system_duration"] = 50;
				definition["alpha_fade_from"] = 0.8f;
				definition["ground_y"] = 90.0f;
				break;
			case "digger_hardhat":
				// 借 `ZombieHelmet.xml` 一套（原版 `DropHelm()` 对硬帽没有单独粒子表）
				definition["angle_min"] = 120.0f;
				definition["angle_max"] = 180.0f;
				definition["system_duration"] = 50;
				definition["alpha_fade_from"] = 0.8f;
				definition["ground_y"] = 90.0f;
				break;
			case "newspaper":
				// `ZombieNewspaper.xml`：40 tick、无落地约束、自转 -200~-400
				definition["angle_min"] = 120.0f;
				definition["angle_max"] = 180.0f;
				definition["system_duration"] = 40;
				definition["alpha_fade_from"] = 0.6f;
				// `ParticleScale .8 .33`：整段寿命从 0.8 缩到 0.33
				definition["scale_track"] = new GodotArray
				{
					(Variant)new GodotArray { (Variant)0.8f, (Variant)0.0f },
					(Variant)new GodotArray { (Variant)0.33f, (Variant)1.0f },
				};
				// `ParticleStretch 1 3`：Y 轴越拉越长（画的时候是 scale × stretch）
				definition["stretch_track"] = new GodotArray
				{
					(Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f },
					(Variant)new GodotArray { (Variant)3.0f, (Variant)1.0f },
				};
				definition["bounce"] = 0.0f;
				break;
		}
		return definition;
	}

	/// <summary>
	/// 在僵尸所在层（草坪层）原地播粒子；僵尸没入树 / 没父节点时静默跳过
	/// </summary>
	public static void _spawn(Zombie zombie, GodotDictionary definition, StringName track, Vector2 fallback, string foley = null)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		// C# 的 `null` 默认参数与源版 `foley = LIMBS_POP_FOLEY` 对齐
		string play_foley = foley ?? LIMBS_POP_FOLEY;
		Vector2 at = zombie.Position + _track_offset(zombie, track, fallback);
		TodParticle.spawn(parent, at, definition, play_foley);
	}

	/// <summary>
	/// 取 track 当前位置（相对僵尸原点）；找不到节点 / 不在动画场景里时用 `fallback`
	/// </summary>
	public static Vector2 _track_offset(Node2D zombie, StringName track, Vector2 fallback)
	{
		var animator = (zombie as Entity)?.get_animator();
		if (track == "" || animator == null)
		{
			return fallback;
		}
		var sprite = animator.FindChild(track.ToString(), true, false) as Sprite2D;
		if (sprite == null)
		{
			return fallback;
		}
		// 动画把 track 变换写在 `Sprite2D.position` 上（R2GA 场景根 = reanim 原点）
		return sprite.GlobalPosition - zombie.GlobalPosition;
	}

	#endregion

	#region 迷雾世界：小丑爆炸 / 矿工泥土 / 跳跳掉棒

	/// <summary>
	/// `JackExplode.xml` 的小云：14 颗、紫红、飞得快（原版 `JackSmallClouds`）
	/// </summary>
	public static readonly GodotDictionary JACK_SMALL_CLOUDS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ExplosionCloud.png" },
		{ (Variant)"count", (Variant)14 },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)2000.0f },
		{ (Variant)"speed_max", (Variant)2500.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.15f },
		{ (Variant)"friction_y", (Variant)0.18f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_start_min", (Variant)0.5f },
		{ (Variant)"scale_start_max", (Variant)0.5f },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.5f },
		/* `ParticleScale .5,60 0`：60% 寿命起收成 0 */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"tint", (Variant)new Color(0.4f, 0.0f, 0.6f) },
	};

	/// <summary>
	/// `JackExplode.xml` 的大云：14 颗、暗紫、铺满爆炸范围（原版 `JackExplodeBigCloud`）
	/// </summary>
	public static readonly GodotDictionary JACK_BIG_CLOUDS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ExplosionCloud.png" },
		{ (Variant)"count", (Variant)14 },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)500.0f },
		{ (Variant)"speed_max", (Variant)1200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.12f },
		{ (Variant)"friction_y", (Variant)0.18f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_start_min", (Variant)1.2f },
		{ (Variant)"scale_start_max", (Variant)1.6f },
		{ (Variant)"scale_min", (Variant)1.2f },
		{ (Variant)"scale_max", (Variant)1.6f },
		/* `ParticleScale [.6 .8],60 0`（这里整体放大过）：60% 寿命起收成 0 */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.4f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"tint", (Variant)new Color(0.4f, 0.0f, 0.6f) },
	};

	/// <summary>
	/// `DiggerTunnel.xml` 的「Tossed Rocks」：`IMAGE_DIRTSMALL` = `pak/images/dirtsmall.png`
	/// （320×80 = 8 列 × 2 行，每格 40×40，`ImageRow 0` / `ImageFrames 8`）
	/// 原版 `SpawnRate 20` + `SystemLoops 1`；这里靠组件每 0.1 秒撒一把 2 颗 ≈ 20 颗/秒
	///
	/// `LaunchAngle [140 175]` 是往斜上方甩的锥形（180° = 正上），**不能**按全向圆处理；
	/// `Field Shake X 1 0 / Y 1 0` = 出生抖 1 px、随寿命收到 0。
	/// </summary>
	public static readonly GodotDictionary DIGGER_DIRT = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"count", (Variant)2 },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-35.0f), (Variant)10.0f } },
		/* `EmitterBoxY -2` 是「单值 = 固定偏移」，不是区间 */
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f } },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"angle_min", (Variant)140.0f },
		{ (Variant)"angle_max", (Variant)175.0f },
		{ (Variant)"speed_min", (Variant)150.0f },
		{ (Variant)"speed_max", (Variant)300.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"accel_y", (Variant)10.0f },
		{ (Variant)"shake_x", (Variant)1.0f },
		{ (Variant)"shake_y", (Variant)1.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
	};

	/// <summary>
	/// `DiggerTunnel.xml` 的「Ground Rocks」：`IMAGE_DIRTBIG` = `pak/images/dirtbig.png`
	/// （320×160 = 4 列 × 2 行，每格 80×80，`ImageRow 0` / `ImageFrames 4`）
	///
	/// 挖出来的大块土疙瘩：从 `[-40 -10] × [14 20]`（脚下偏左）起、`ParticlesDontFollow 1` 钉在原地，
	/// `Field Velocity X -1 0` = 每 tick 左移 1 px（这里折成 `vel_x -100`），`Shake 2 0` 抖 2 px。
	/// `ParticleScale 0,0 [.3 .5],10`：出生 0、10% 寿命长到 0.3~0.5 后不再变。
	/// </summary>
	public static readonly GodotDictionary DIGGER_GROUND_CLUMPS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtbig.png" },
		{ (Variant)"cols", (Variant)4 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)4 },
		{ (Variant)"count", (Variant)2 },
		{ (Variant)"duration_min", (Variant)60.0f },
		{ (Variant)"duration_max", (Variant)80.0f },
		{ (Variant)"system_duration", (Variant)80 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-40.0f), (Variant)(-10.0f) } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)14.0f, (Variant)20.0f } },
		{ (Variant)"scale_start_min", (Variant)0.0f },
		{ (Variant)"scale_start_max", (Variant)0.0f },
		{ (Variant)"scale_min", (Variant)0.3f },
		{ (Variant)"scale_max", (Variant)0.5f },
		{ (Variant)"scale_ramp_from", (Variant)0.0f },
		{ (Variant)"scale_ramp_end", (Variant)0.1f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"dont_follow", (Variant)true },
		{ (Variant)"vel_x", (Variant)(-100.0f) },
		{ (Variant)"shake_x", (Variant)2.0f },
		{ (Variant)"shake_y", (Variant)2.0f },
		{ (Variant)"spin_min", (Variant)(-700.0f) },
		{ (Variant)"spin_max", (Variant)(-100.0f) },
		{ (Variant)"random_launch_spin", (Variant)true },
	};

	/// <summary>
	/// `REANIM_DIGGER_DIRT`：钻出地面时拱起来的那堆土（8 帧，原 reanim 12 fps → 24 fps 播）
	/// </summary>
	public const string DIGGER_RISING_DIRT_SCENE = "res://assets/reanim/zombies/digger_rising_dirt/Digger_rising_dirt.scn";

	/// <summary>
	/// 原版 `AddReanimation(mPosX + 13, mPosY + 97, ...)`
	/// </summary>
	public static readonly Vector2 DIGGER_RISING_DIRT_OFFSET = new Vector2(13.0f, 97.0f);

	/// <summary>
	/// 原版 `aDirtReanim->mAnimRate = 24`（reanim 内建 12 fps，即两倍速）
	/// </summary>
	public const float DIGGER_RISING_DIRT_RATE = 2.0f;

	/// <summary>
	/// `DiggerRise.xml` 的「Rocks」：钻出地面的一大把土
	/// `SpawnMinActive 20,0 0,5`（50% 寿命内从 20 颗衰减到 0，这里按 20 颗一次撒替代）
	///
	/// `LaunchAngle [140 220]` 是绕正上方展开的扇形（180° = 正上），不能按全向圆撒；
	/// `EmitterBoxY -14` 单值 = 固定偏移；`ParticleAlpha 1,70 0` + `SystemAlpha 1,92 0` 两条淡出都接。
	/// </summary>
	public static readonly GodotDictionary DIGGER_RISE_DIRT = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"count", (Variant)20 },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)500 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-35.0f), (Variant)35.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-14.0f), (Variant)(-14.0f) } },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
		{ (Variant)"angle_min", (Variant)140.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"speed_min", (Variant)50.0f },
		{ (Variant)"speed_max", (Variant)400.0f },
		{ (Variant)"friction_x", (Variant)0.015f },
		{ (Variant)"friction_y", (Variant)0.015f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
	};

	/// <summary>
	/// `ZombiePogo.xml` 的掉棒：1 根、0.4 秒、落地弹一下
	/// 贴图 132×86 = 3 格 44 宽，`ImageCol 2` 取第 3 格
	/// </summary>
	public static readonly GodotDictionary POGO_STICK = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ZombiePogo.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"frame_start", (Variant)2 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)40 },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"speed_min", (Variant)200.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)100.0f },
		{ (Variant)"angle_max", (Variant)120.0f },
		{ (Variant)"accel_y", (Variant)17.0f },
		{ (Variant)"ground_y", (Variant)30.0f },
		{ (Variant)"bounce", (Variant)0.3f },
		{ (Variant)"spin_min", (Variant)(-400.0f) },
		{ (Variant)"spin_max", (Variant)(-200.0f) },
		/* `ParticleSpinSpeed [-200 -400] 0,40`：40% 寿命内转到停 */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f } } },
		{ (Variant)"collision_spin_min", (Variant)(-6.0f) },
		{ (Variant)"collision_spin_max", (Variant)(-3.0f) },
		{ (Variant)"alpha_fade_from", (Variant)0.6f },
	};

	/// <summary>
	/// 小丑炸开（原版 `PARTICLE_JACKEXPLODE`）：两团紫云压在本行僵尸之上
	/// </summary>
	public static void jackbox_explode(Node parent, Vector2 at, int z)
	{
		if (parent == null)
		{
			return;
		}
		GodotDictionary small = (GodotDictionary)JACK_SMALL_CLOUDS.Duplicate();
		small["z_index"] = z + 1;
		TodParticle.spawn(parent, at, small);
		GodotDictionary big = (GodotDictionary)JACK_BIG_CLOUDS.Duplicate();
		big["z_index"] = z + 1;
		TodParticle.spawn(parent, at, big);
	}

	/// <summary>
	/// 地下挖掘时脚下冒的土（原版 `AddAttachedParticle(60, 100, PARTICLE_DIGGER_TUNNEL)`）
	///
	/// 原版是挂在僵尸身上的一台常驻发射器，钻出地面时 `AttachmentDetachCrossFadeParticleType` 才摘掉；
	/// 这里靠组件每 0.1 秒在当前位置补一把，等效持续冒土。两路发射器都要发：
	/// 「Tossed Rocks」飞出去的小碎土（`dirtsmall`）+「Ground Rocks」留在原地的大土块（`dirtbig`）。
	/// </summary>
	public static void digger_tunnel(Node2D zombie)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		int z = zombie.ZIndex + 1;
		Vector2 at = zombie.Position + new Vector2(60.0f, 100.0f);
		GodotDictionary flying = (GodotDictionary)DIGGER_DIRT.Duplicate();
		flying["z_index"] = z;
		TodParticle.spawn(parent, at, flying);
		GodotDictionary clumps = (GodotDictionary)DIGGER_GROUND_CLUMPS.Duplicate();
		clumps["z_index"] = z;
		TodParticle.spawn(parent, at, clumps);
	}

	/// <summary>
	/// 从地下钻出时的一大把土（原版出生点是 `mPosX + 60, mPosY + 118`）
	///
	/// 原版这一段是「粒子 + 一条 reanim」两件事：
	/// `AddTodParticle(..., PARTICLE_DIGGER_RISE)` 撒碎土，另
	/// `AddReanimation(mPosX + 13, mPosY + 97, mRenderOrder + 1, REANIM_DIGGER_DIRT)`
	/// 以 24 fps（原 reanim 12 fps 的两倍速）播 8 帧的土堆拱起 —— 那条土堆才是肉眼看到的主体，
	/// 缺了它只剩零散碎土在飞。场景 `Digger_rising_dirt.scn` 只带 `ALL_ANIMS`。
	/// </summary>
	public static void digger_rise(Node2D zombie)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		GodotDictionary definition = (GodotDictionary)DIGGER_RISE_DIRT.Duplicate();
		definition["z_index"] = zombie.ZIndex + 1;
		TodParticle.spawn(parent, zombie.Position + new Vector2(60.0f, 118.0f), definition);
		OneShotEffect.spawn(parent, DIGGER_RISING_DIRT_SCENE,
			zombie.Position + DIGGER_RISING_DIRT_OFFSET, OneShotEffect.SPLASH_ANIM,
			DIGGER_RISING_DIRT_RATE, 1.0f, zombie.ZIndex + 1);
	}

	/// <summary>
	/// 高跷崩断掉棒
	///
	/// 原版 `PogoBreak()` 取 `GetTrackPosition("Zombie_pogo_stick")` 的位置，再给粒子的
	/// system center 加上 `mAltitude`（僵尸腾空高度）；这里直接从杆的轨道位置往上抬
	/// [param altitude]，让碎片在僵尸脚下爆开，而不是留在地面。
	/// </summary>
	public static void pogo_break(Node2D zombie, float altitude = 0.0f)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		Vector2 at = zombie.Position
			+ _track_offset(zombie, "Zombie_pogo_stick", new Vector2(20.0f, 80.0f))
			+ new Vector2(0.0f, -altitude);
		TodParticle.spawn(parent, at, POGO_STICK, "");
	}

	#endregion

	#region 被小推车碾

	/// <summary>
	/// 原版 `REANIM_PUFF`：不能翻滚的僵尸被碾时炸开的一团白烟
	/// （`puff.reanim` 转出的场景里 `Puff_puff` 这条动画自带「半秒后才显形」的帧表）
	/// </summary>
	public const string PUFF_SCENE = "res://assets/reanim/projectiles/puff/Puff.scn";

	public static readonly StringName PUFF_ANIM = "Puff_puff";

	/// <summary>
	/// 原版 `AddReanimation(mPosX - 73, mPosY - 56, mRenderOrder + 2, REANIM_PUFF)`
	/// </summary>
	public static readonly Vector2 PUFF_OFFSET = new Vector2(-73.0f, -56.0f);

	/// <summary>
	/// `particles/MowerCloud.xml` 第一台（`PowieSmallClouds`）：细碎的小灰云，初速 2000+ 一下炸开
	/// </summary>
	public static readonly GodotDictionary MOWER_CLOUD_SMALL = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ExplosionCloud.png" },
		/* 原版 `SpawnRate 150` + `SpawnMaxLaunched 3`：瞬间撒 3 颗就停 */
		{ (Variant)"max_launched", (Variant)3 },
		{ (Variant)"spawn_rate", (Variant)150.0f },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)2000.0f },
		{ (Variant)"speed_max", (Variant)2500.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.30f },
		{ (Variant)"friction_y", (Variant)0.24f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_start_min", (Variant)0.5f },
		{ (Variant)"scale_start_max", (Variant)0.5f },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.5f },
		/* `ParticleScale .5,60 0`：60% 寿命起收成 0 */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"tint", (Variant)new Color(0.5f, 0.55f, 0.45f) },
	};

	/// <summary>
	/// `particles/MowerCloud.xml` 第二台（`PowieBigClouds`）：大团灰云，铺满车后那一片
	/// </summary>
	public static readonly GodotDictionary MOWER_CLOUD_BIG = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ExplosionCloud.png" },
		/* 原版 `SpawnRate 150` + `SpawnMaxLaunched 10` */
		{ (Variant)"max_launched", (Variant)10 },
		{ (Variant)"spawn_rate", (Variant)150.0f },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)400.0f },
		{ (Variant)"speed_max", (Variant)700.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.20f },
		{ (Variant)"friction_y", (Variant)0.10f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_start_min", (Variant)0.6f },
		{ (Variant)"scale_start_max", (Variant)0.8f },
		{ (Variant)"scale_min", (Variant)0.6f },
		{ (Variant)"scale_max", (Variant)0.8f },
		/* `ParticleScale [0.6 0.8],60 0`：60% 寿命起收成 0 */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.7f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"tint", (Variant)new Color(0.5f, 0.55f, 0.45f) },
	};

	/// <summary>
	/// 原版 `AddTodParticle(mPosX + 110, mPosY, mRenderOrder + 1, PARTICLE_MOWER_CLOUD)`
	/// </summary>
	public static readonly Vector2 MOWER_CLOUD_OFFSET = new Vector2(110.0f, 0.0f);

	/// <summary>
	/// `particles/MoweredZombieHead.xml`：`ZombieHead.xml` 的「被碾」版本 —— 往车后上方甩，落地才滚
	/// </summary>
	public static readonly GodotDictionary MOWERED_HEAD = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ZombieHead.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)180 },
		{ (Variant)"system_duration", (Variant)180 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)330.0f },
		{ (Variant)"speed_max", (Variant)330.0f },
		{ (Variant)"angle_min", (Variant)190.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"accel_y", (Variant)17.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"ground_y", (Variant)0.0f },
		{ (Variant)"bounce", (Variant)0.3f },
		/* `ParticleSpinSpeed [-720 720] 0,30`：30% 寿命内转到停 */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.3f } } },
		/* `CollisionReflect .3 .3,40 0,50` */
		{ (Variant)"bounce_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.4f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.5f } } },
		{ (Variant)"alpha_fade_from", (Variant)0.95f },
	};

	/// <summary>
	/// `particles/MoweredZombieArm.xml`：比普通掉臂飞得更猛，`EmitterOffsetX 30` 往车后偏一点
	/// </summary>
	public static readonly GodotDictionary MOWERED_ARM = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ZombieArm.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"system_duration", (Variant)60 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)340.0f },
		{ (Variant)"speed_max", (Variant)340.0f },
		{ (Variant)"angle_min", (Variant)190.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"accel_y", (Variant)15.0f },
		{ (Variant)"spin_start", (Variant)(-90.0f) },
		{ (Variant)"spin_min", (Variant)(-360.0f) },
		{ (Variant)"spin_max", (Variant)(-180.0f) },
		/* `ParticleSpinSpeed [-180 -360] 0,40` */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f } } },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"ground_y", (Variant)0.0f },
		{ (Variant)"bounce", (Variant)0.5f },
		{ (Variant)"collision_spin_min", (Variant)15.0f },
		{ (Variant)"collision_spin_max", (Variant)15.0f },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
	};

	/// <summary>
	/// 原版 `EmitterOffsetX 30`（只在出生点往车后挪，不进粒子场）
	/// </summary>
	public static readonly Vector2 MOWERED_ARM_OFFSET = new Vector2(30.0f, 0.0f);

	/// <summary>
	/// `particles/ZombieFlag.xml`：旗杆脱手，旗子飞出去插在地上（`IMAGE_REANIM_ZOMBIE_FLAG3`）
	/// </summary>
	public static readonly GodotDictionary FLAG = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/reanim/Zombie_flag3.png" },
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)200.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)120.0f },
		{ (Variant)"angle_max", (Variant)160.0f },
		{ (Variant)"accel_y", (Variant)17.0f },
		/* `Field Velocity X 100`：旗子插地过程中一直往右飘 100 px/秒 */
		{ (Variant)"vel_x", (Variant)100.0f },
		{ (Variant)"spin_start", (Variant)30.0f },
		{ (Variant)"spin_min", (Variant)(-600.0f) },
		{ (Variant)"spin_max", (Variant)(-200.0f) },
		/* `ParticleSpinSpeed [-200 -600] [-100 -300]`：整段寿命角速度减半 */
		{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.5f, (Variant)1.0f } } },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"ground_y", (Variant)90.0f },
		{ (Variant)"bounce", (Variant)0.3f },
		{ (Variant)"collision_spin_min", (Variant)(-3.0f) },
		{ (Variant)"collision_spin_max", (Variant)(-6.0f) },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// 旗手那只手（原版 `GetTrackPosition("Zombie_flaghand")`）
	/// </summary>
	public static readonly StringName FLAG_TRACK = "Zombie_flaghand";

	/// <summary>
	/// 找不到 track 时的近似落点（原版手位 + (-10.75, -63.025)，再补回发射器中心的 63.025）
	/// </summary>
	public static readonly Vector2 FLAG_FALLBACK = new Vector2(-10.75f, -63.0f);

	/// <summary>
	/// 原版 `PARTICLE_CATAPULT_EXPLOSION` / `PARTICLE_ZAMBONI_EXPLOSION` 的出生点 `(mPosX + 80, mPosY + 60)`
	/// </summary>
	public static readonly Vector2 VEHICLE_EXPLOSION_OFFSET = new Vector2(80.0f, 60.0f);

	/// <summary>
	/// 爆胎（原版 `PARTICLE_ZAMBONI_TIRE`）的出生点 `(mPosX + 29, mPosY + 114)`：
	/// `ZamboniDeath()` / `CatapultDeath()` 的 spike 分支共用这一处
	/// </summary>
	public static readonly Vector2 VEHICLE_TIRE_OFFSET = new Vector2(29.0f, 114.0f);

	/// <summary>
	/// 冰车爆胎冒烟的挂点：原版 `AttachParticleToTrack("zombie_zamboni_1", …, 35, 85)`
	/// </summary>
	public static readonly Vector2 ZAMBONI_SMOKE_OFFSET = new Vector2(35.0f, 85.0f);

	/// <summary>
	/// 投石车爆胎冒烟的挂点：原版 `AddAttachedParticle(47, 77, PARTICLE_ZAMBONI_SMOKE)`
	/// </summary>
	public static readonly Vector2 CATAPULT_SMOKE_OFFSET = new Vector2(47.0f, 77.0f);

	/// <summary>
	/// 原版 `FOLEY_TIRE_POP`：`TodFoley.cpp` 那条 `{ SOUND_BALLOON_POP }`，变调 0
	/// </summary>
	public const string TIRE_POP_FOLEY = "res://pak/sounds/balloon_pop.ogg";

	/// <summary>
	/// `ZamboniTire.xml` 第一支「Rocks」：爆胎甩出来的泥块（`IMAGE_DIRTSMALL` 第 1 行 8 帧）
	///
	/// 原版 `SpawnMinActive 10,0 0,5`（开头发 10 颗、5% 之后降回 0）+ `LaunchSpeed 50~200` +
	/// `LaunchAngle 140~220` + `ParticleSpinSpeed ±720` + `Field Acceleration Y 5` +
	/// `ParticleDuration 30~40` + `ParticleAlpha 1,70% 0` + `SystemDuration 500`。
	/// 发射器改「开场一次性 10 颗」（本作 `count`），其余照抄。
	/// </summary>
	public static readonly GodotDictionary VEHICLE_TIRE_DIRT = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"animated", (Variant)true },
		{ (Variant)"animation_rate", (Variant)12.0f },
		{ (Variant)"count", (Variant)10 },
		{ (Variant)"alpha", (Variant)1.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.6f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"speed_min", (Variant)50.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)140.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)500 },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
	};

	/// <summary>
	/// 爆胎（原版 `ZamboniDeath()` / `CatapultDeath()` 的 spike 分支）：
	/// `FOLEY_TIRE_POP` + `PARTICLE_ZAMBONI_TIRE`（泥块 + 烟两支一起放，同点 `(mPosX+29, mPosY+114)`）
	/// </summary>
	public static void vehicle_tire(Node2D zombie)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		AudioStream stream = AssetRegistry.get_audio(TIRE_POP_FOLEY);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream, 0.0f);
		}
		Vector2 at = zombie.Position + VEHICLE_TIRE_OFFSET;
		int z = zombie.ZIndex + 1;
		GodotDictionary dirt = (GodotDictionary)VEHICLE_TIRE_DIRT.Duplicate();
		dirt["z_index"] = z;
		TodParticle.spawn(parent, at, dirt);
		// `ZamboniTire.xml` 第二支：同点再起一股轮胎烟（`IMAGE_ZAMBONISMOKE` 3 帧）
		vehicle_smoke(zombie, VEHICLE_TIRE_OFFSET);
	}

	/// <summary>
	/// `PARTICLE_ZAMBONI_SMOKE`（`ZamboniSmoke.xml`）：冰车 / 投石车爆胎后车身持续冒烟
	///
	/// 原版是挂到 reanim 轨道上的（`AttachParticleToTrack` / `AddAttachedParticle`，跟着轨道走）；
	/// 本作只按轨道的固定偏移出生一次（车身基本不动，偏差看不出来），`ParticlesDontFollow` 让烟留在原地飘。
	/// </summary>
	public static void vehicle_smoke(Node2D zombie, Vector2 offset)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		GodotDictionary smoke = (GodotDictionary)BossParticles.ZAMBONI_SMOKE.Duplicate();
		smoke["z_index"] = zombie.ZIndex + 1;
		TodParticle.spawn(parent, zombie.Position + offset, smoke);
	}

	/// <summary>
	/// 投石车爆炸的两团云（`CatapultExplosion.xml` 的 `ZamboniSmallClouds` / `ZamboniBigClouds`）
	/// </summary>
	public static readonly GodotDictionary VEHICLE_CLOUD_SMALL = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ExplosionCloud.png" },
		/* 原版 `SpawnRate 150` + `SpawnMaxLaunched 14` */
		{ (Variant)"max_launched", (Variant)14 },
		{ (Variant)"spawn_rate", (Variant)150.0f },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)2000.0f },
		{ (Variant)"speed_max", (Variant)2500.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.15f },
		{ (Variant)"friction_y", (Variant)0.18f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.5f },
		{ (Variant)"scale_start_min", (Variant)0.5f },
		{ (Variant)"scale_start_max", (Variant)0.5f },
		/* `ParticleScale .5,60 0` */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	public static readonly GodotDictionary VEHICLE_CLOUD_BIG = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ExplosionCloud.png" },
		/* 原版 `SpawnRate 150` + `SpawnMaxLaunched 14` */
		{ (Variant)"max_launched", (Variant)14 },
		{ (Variant)"spawn_rate", (Variant)150.0f },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"radius_min", (Variant)10.0f },
		{ (Variant)"radius_max", (Variant)50.0f },
		{ (Variant)"speed_min", (Variant)500.0f },
		{ (Variant)"speed_max", (Variant)1200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"friction_x", (Variant)0.12f },
		{ (Variant)"friction_y", (Variant)0.18f },
		{ (Variant)"spin_min", (Variant)(-200.0f) },
		{ (Variant)"spin_max", (Variant)200.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"scale_min", (Variant)1.2f },
		{ (Variant)"scale_max", (Variant)1.6f },
		{ (Variant)"scale_start_min", (Variant)1.2f },
		{ (Variant)"scale_start_max", (Variant)1.6f },
		/* `ParticleScale [1.2 1.6],60 0` */
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.4f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// 爆炸里飞出来的单个大零件（井盖 / 炮杆 / 篮球 / 车头 / 轮子 / 刷子）：一帧、80 tick、往车后上方甩
	/// </summary>
	public static readonly GodotDictionary VEHICLE_PART = new GodotDictionary
	{
		{ (Variant)"cols", (Variant)1 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)1 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)80 },
		{ (Variant)"system_duration", (Variant)80 },
		{ (Variant)"scale_min", (Variant)0.8f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)0.0f },
		{ (Variant)"speed_min", (Variant)600.0f },
		{ (Variant)"speed_max", (Variant)600.0f },
		{ (Variant)"angle_min", (Variant)130.0f },
		{ (Variant)"angle_max", (Variant)200.0f },
		{ (Variant)"accel_y", (Variant)13.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
	};

	/// <summary>
	/// 爆炸里的碎渣（`IMAGE_ZOMBOSS_PARTICLES` 5 帧、`EmitterBoxX [-35 35]` / `EmitterBoxY 30`）
	/// </summary>
	public static readonly GodotDictionary VEHICLE_DEBRIS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Zomboss_particles.png" },
		{ (Variant)"cols", (Variant)5 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)5 },
		{ (Variant)"count_min", (Variant)6 },
		{ (Variant)"count_max", (Variant)10 },
		{ (Variant)"duration", (Variant)80 },
		{ (Variant)"system_duration", (Variant)80 },
		{ (Variant)"scale_min", (Variant)0.4f },
		{ (Variant)"scale_max", (Variant)0.6f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-35.0f), (Variant)35.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)30.0f, (Variant)30.0f } },
		{ (Variant)"speed_min", (Variant)600.0f },
		{ (Variant)"speed_max", (Variant)800.0f },
		{ (Variant)"angle_min", (Variant)130.0f },
		{ (Variant)"angle_max", (Variant)200.0f },
		{ (Variant)"accel_y", (Variant)13.0f },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"random_launch_spin", (Variant)false },
		{ (Variant)"alpha_fade_from", (Variant)0.9f },
	};

	/// <summary>
	/// 投石车 / 冰车的零件表（原版两个 xml 的 3~4 台发射器）
	/// </summary>
	public static readonly GodotDictionary VEHICLE_PARTS = new GodotDictionary
	{
		{ (Variant)"catapult", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_catapult_manhole.png", (Variant)"res://pak/reanim/Zombie_catapult_pole_damage.png", (Variant)"res://pak/reanim/Zombie_catapult_basketball.png" } },
		{ (Variant)"zamboni", (Variant)new GodotArray { (Variant)"res://pak/reanim/Zombie_zamboni_1_damage1.png", (Variant)"res://pak/reanim/Zombie_zamboni_wheel.png", (Variant)"res://pak/reanim/Zombie_zamboni_brush.png" } },
	};

	/// <summary>
	/// 原版 `FOLEY_EXPLOSION`
	/// </summary>
	public const string EXPLOSION_FOLEY = "res://pak/sounds/explosion.ogg";

	/// <summary>
	/// 不能翻滚的僵尸被碾（原版 `MowDown()` 的 `REANIM_PUFF` + `PARTICLE_MOWER_CLOUD` 那一支）：
	/// 白烟压在僵尸身上（`mRenderOrder + 2`），两团灰云甩在车后（`mPosX + 110`、`mRenderOrder + 1`）
	/// </summary>
	public static void mow_puff(Zombie zombie)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		OneShotEffect.spawn(parent, PUFF_SCENE, zombie.Position + PUFF_OFFSET,
			PUFF_ANIM, 1.0f, 1.0f, zombie.ZIndex + 2);
		foreach (GodotDictionary definition in new GodotDictionary[] { MOWER_CLOUD_SMALL, MOWER_CLOUD_BIG })
		{
			GodotDictionary cloud = (GodotDictionary)definition.Duplicate();
			cloud["z_index"] = zombie.ZIndex + 1;
			TodParticle.spawn(parent, zombie.Position + MOWER_CLOUD_OFFSET, cloud);
		}
	}

	/// <summary>
	/// 被碾掉的胳膊（原版 `DropArm()` 在 `PHASE_ZOMBIE_MOWERED` 时换 `PARTICLE_MOWERED_ZOMBIE_ARM`）
	/// </summary>
	public static void mowered_arm(Zombie zombie)
	{
		_spawn(zombie, MOWERED_ARM, ARM_TRACK, ARM_FALLBACK + MOWERED_ARM_OFFSET);
	}

	/// <summary>
	/// 被碾掉的头（原版 `DropHead()` 在 `PHASE_ZOMBIE_MOWERED` 时换 `PARTICLE_MOWERED_ZOMBIE_HEAD`）
	/// </summary>
	public static void mowered_head(Zombie zombie)
	{
		_spawn(zombie, MOWERED_HEAD, HEAD_TRACK, HEAD_FALLBACK);
	}

	/// <summary>
	/// 旗杆脱手（原版 `DropFlag()`）：旗子从手上甩出去，插在地上
	///
	/// 原版还要把杆的 reanim 摘掉、换回内臂的显隐；杆本身由 `ZombieAnimator.release_flag_pole()` 收掉。
	/// </summary>
	public static void drop_flag(Zombie zombie)
	{
		_spawn(zombie, FLAG, FLAG_TRACK, FLAG_FALLBACK, "");
	}

	/// <summary>
	/// 投石车 / 冰车被碾（原版 `PARTICLE_CATAPULT_EXPLOSION` / `PARTICLE_ZAMBONI_EXPLOSION`）：
	/// 两团橙云 + 碎渣 + 车上甩出来的大零件，僵尸本体当场 `DieWithLoot()` 消失
	///
	/// [param flipped]：冰车爆胎抽到 `anim_wheelie2` 时原版换 `PARTICLE_ZAMBONI_EXPLOSION2`
	/// （`ZamboniExplosion2.xml`）—— 与普通那支只差两处：所有发射器 `EmitterOffsetX 100`（从车头那侧甩）、
	/// `Parts` 的 `EmitterBoxX [-35 35]` 变 `[65 135]`，其余参数（云速 2000~2500 / 500~1200、
	/// 车头 / 轮子 / 刷子的 600~800 甩速与 `Acceleration Y 11~13`）两版一致
	/// </summary>
	public static void vehicle_explosion(Zombie zombie, bool zamboni, bool flipped = false)
	{
		if (zombie == null || !zombie.IsInsideTree())
		{
			return;
		}
		Node parent = _effects_parent(zombie);
		if (parent == null)
		{
			return;
		}
		Vector2 at = zombie.Position + VEHICLE_EXPLOSION_OFFSET + (flipped ? new Vector2(100.0f, 0.0f) : Vector2.Zero);
		int z = zombie.ZIndex + 1;
		// 云色 = 原版 `ParticleRed/Green/Blue` 的首值（`ParticleRGB` 是一条往黑收的斜坡，
		// 这里只取出生那一段的色相：冰车 `.5 .8 1` 偏蓝、投石车 `.55 .3 .2` 偏红棕）
		Color tint = zamboni ? new Color(0.5f, 0.8f, 1.0f) : new Color(0.55f, 0.3f, 0.2f);
		foreach (GodotDictionary definition in new GodotDictionary[] { VEHICLE_CLOUD_SMALL, VEHICLE_CLOUD_BIG })
		{
			GodotDictionary cloud = (GodotDictionary)definition.Duplicate();
			cloud["tint"] = tint;
			cloud["z_index"] = z;
			TodParticle.spawn(parent, at, cloud);
		}
		GodotDictionary debris = (GodotDictionary)VEHICLE_DEBRIS.Duplicate();
		debris["z_index"] = z;
		if (flipped)
		{
			/* `ZamboniExplosion2.xml` 的 `EmitterBoxX [65 135]`（普通那支是 `[-35 35]`） */
			debris["box_x"] = new GodotArray { (Variant)65.0f, (Variant)135.0f };
		}
		TodParticle.spawn(parent, at, debris);
		StringName vehicle = zamboni ? "zamboni" : "catapult";
		foreach (Variant path in VEHICLE_PARTS[vehicle].AsGodotArray())
		{
			GodotDictionary part = (GodotDictionary)VEHICLE_PART.Duplicate();
			part["texture"] = path.AsString();
			part["z_index"] = z;
			TodParticle.spawn(parent, at, part);
		}
		AudioStream stream = AssetRegistry.get_audio(EXPLOSION_FOLEY);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	#endregion
}
