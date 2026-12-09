using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 战利品这条线上的原版粒子（`.xml` → [TodParticle] 参数表）。
///
/// 翻译了 `Coin::Collect()` 真正用到的三支：
///   · `PARTICLE_STARBURST`（`pak/particles/Starburst.xml`）—— 点开任何奖励都炸的一圈星；
///   · `PARTICLE_PRESENT_PICKUP`（`pak/particles/PresentPickup.xml`）—— 纸条在星爆之外再补一层
///     更大、更慢、往下掉的星（原版 `if (mType == COIN_NOTE)`）；
///   · `PARTICLE_SEED_PACKET_PICKUP`（**`pak/particles/Award.xml`**，不是同名那个 `SeedPacketPickup.xml`）——
///     除纸条外的奖励（钱袋 / 奖杯 / 向日葵 / 铁铲 / 种子包…）从中心放出一团**逐渐撑开的光芒**：
///     8 条缓慢旋转的光线 + 一颗 0.1→25 倍的大光斑 + 4 圈先后炸开的光环
///     （原版 `else if (!aIsEndlessAward) AddTodParticle(SEED_PACKET_PICKUP, 中心, renderOrder - 1)`）。
///
/// `PARTICLE_AWARD_PICKUP_ARROW`（`AwardPickupArrow.xml`）不在这——它挂在这件战利品上跟着走，
/// 由 [LootDrop] 自己画（柔光呼吸 + 下箭头 0→10→0），点开那一刻一起收掉。
///
/// 坐标：传给各方法的 `at` 是 **`UILayer` 的屏幕坐标**（战利品就在那一层）。
///
/// 移植自 `src/battle/loot/loot_effects.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class LootEffects : RefCounted
{
	/// <summary>
	/// 星爆贴图（`IMAGE_STAR40` / `IMAGE_AWARDRAYS_STAR`）
	/// </summary>
	public const string STAR40_TEXTURE = "res://pak/particles/Star40.png";

	public const string AWARD_STAR_TEXTURE = "res://pak/particles/AwardRays_star.png";

	/// <summary>
	/// `Award.xml` 的三张图：两条长光线（104x298 / 42x295）与一颗 32x32 软光斑
	/// </summary>
	public const string AWARD_RAYS1_TEXTURE = "res://pak/particles/AwardRays1.png";

	public const string AWARD_RAYS2_TEXTURE = "res://pak/particles/AwardRays2.png";

	public const string AWARD_GLOW_TEXTURE = "res://pak/particles/AwardGlow.png";

	/// <summary>
	/// 光线「保底存活几条」的轨道（进度 = 系统寿命的百分比）：
	/// `SpawnMinActive 0,1 1,1 4,20`（Ray1~4）/ `0,2 1,2 4,21`（Ray5~8）
	/// </summary>
	public static readonly GodotArray RAY_TRACK_EARLY = new GodotArray
	{
		(Variant)new GodotArray { (Variant)0.0f, (Variant)0.01f },
		(Variant)new GodotArray { (Variant)1.0f, (Variant)0.01f },
		(Variant)new GodotArray { (Variant)4.0f, (Variant)0.20f },
	};

	public static readonly GodotArray RAY_TRACK_LATE = new GodotArray
	{
		(Variant)new GodotArray { (Variant)0.0f, (Variant)0.01f },
		(Variant)new GodotArray { (Variant)2.0f, (Variant)0.01f },
		(Variant)new GodotArray { (Variant)4.0f, (Variant)0.21f },
	};

	/// <summary>
	/// 点开奖励的星爆（原版 `Coin::Collect()` 末尾那一发 `AddTodParticle(STARBURST)`）
	/// </summary>
	public static void burst(Node parent, Vector2 at, int z_index = 0)
	{
		if (parent == null)
		{
			return;
		}
		foreach (GodotDictionary emitter in _emitters(z_index, false))
		{
			TodParticle.spawn(parent, at, emitter);
		}
	}

	/// <summary>
	/// 纸条专用的第二层星（原版 `if (mType == COIN_NOTE) AddTodParticle(PRESENT_PICKUP)`）
	/// </summary>
	public static void present_pickup(Node parent, Vector2 at, int z_index = 0)
	{
		if (parent == null)
		{
			return;
		}
		foreach (GodotDictionary emitter in _emitters(z_index, true))
		{
			TodParticle.spawn(parent, at, emitter);
		}
	}

	/// <summary>
	/// 除纸条外的奖励：中心放一团逐渐撑开的光芒（`Award.xml`，原版 `PARTICLE_SEED_PACKET_PICKUP`）
	///
	/// 原版 `else if (!aIsEndlessAward) AddTodParticle(SEED_PACKET_PICKUP, 中心, renderOrder - 1)`。
	/// 13 个发射器逐项照 `Award.xml` 的**轨道**翻（进度 = 该粒子 / 系统寿命的百分比，原版
	/// `FloatTrackEvaluate` 语义，`EaseIn` 就是 t²）：
	///   · `AwardRay1~8`：`ParticleScale .4 EaseIn 10,10` —— 0.4 倍起，在寿命前 10%（150 tick）
	///     里按 t² 长到 **10 倍**（`AwardRays1/2.png` 本身就是 104x298 / 42x295 的长光条，
	///     10 倍就是戳出屏幕的光柱）；`SpawnMinActive 0,1 1,1 4,20` —— 第 1%（15 tick）先冒
	///     1 条（Ray5~8 是 2 条），到 20%~21%（300~315 tick）才长到 4 条，所以是**一条条多起来的**；
	///     `ParticleAlpha .7 .9,50` —— 出生 0.7，寿命过半亮到 0.9；`ParticleBrightness .1~.4` 折进 tint；
	///   · `AwardGlow`：`SpawnMinActive 0,18 1,18` —— 第 18%（270 tick ≈ 2.7 s）才出现；
	///     `ParticleScale .1 EaseIn 150,25` —— 0.1 倍在前 25%（375 tick）里按 t² 撑到 **150 倍**
	///     （32x32 的软光斑 → 4800 px，把屏幕浇白，正好接上后段 `LOOT_FADE_WHITE` 的白场）；
	///   · `AwardFlash1~4`：`ParticleScale 1 25`（整段寿命线性 1→25 倍）、`ParticleAlpha .2,50 0`
	///     （前半段 0.2、后半段淡到 0；Flash1 是 `.6,50 0` 且只活 30 tick）——出现时刻是
	///     `SpawnMinActive` 的**阶跃**：Flash1 第 0 tick，Flash2~4 在 40% / 60% / 80% ×
	///     `SystemDuration 200` = 80 / 120 / 160 tick。
	///
	/// 时间轴：0 tick 第一圈闪光 → 15 tick 起光柱 → 160 tick 第四圈闪光 → 270 tick 光斑撑开 →
	/// 600 tick 白场盖住。全部压在奖励下面（`z_index`）。
	///
	/// [param follow]：原版 `AttachParticle(mAttachmentID, aParticle, w/2, h/2)` —— 点开后奖励自己
	/// 飞向棋盘中心并放大到 2 倍，这团光是**挂在他身上**一起走的。传一个返回 `Vector2` 的
	/// `Callable`（战利品中心），整个粒子系统每帧跟着挪。
	/// </summary>
	public static void seed_packet_pickup(Node parent, Vector2 at, int z_index = 0, Variant follow = default)
	{
		if (parent == null)
		{
			return;
		}
		// 8 条光线：图 / 初始角 `ParticleSpinAngle` / 亮度 / 转速 / 保底数量轨道
		var rays = new GodotArray
		{
			(Variant)new GodotArray { (Variant)AWARD_RAYS1_TEXTURE, (Variant)0.0f, (Variant)0.1f, (Variant)(-30.0f), (Variant)(-60.0f), (Variant)RAY_TRACK_EARLY },
			(Variant)new GodotArray { (Variant)AWARD_RAYS2_TEXTURE, (Variant)90.0f, (Variant)0.3f, (Variant)(-30.0f), (Variant)(-60.0f), (Variant)RAY_TRACK_EARLY },
			(Variant)new GodotArray { (Variant)AWARD_RAYS1_TEXTURE, (Variant)180.0f, (Variant)0.2f, (Variant)(-30.0f), (Variant)(-60.0f), (Variant)RAY_TRACK_EARLY },
			(Variant)new GodotArray { (Variant)AWARD_RAYS2_TEXTURE, (Variant)270.0f, (Variant)0.4f, (Variant)(-30.0f), (Variant)(-60.0f), (Variant)RAY_TRACK_EARLY },
			(Variant)new GodotArray { (Variant)AWARD_RAYS1_TEXTURE, (Variant)0.0f, (Variant)0.1f, (Variant)(-41.0f), (Variant)(-70.0f), (Variant)RAY_TRACK_LATE },
			(Variant)new GodotArray { (Variant)AWARD_RAYS1_TEXTURE, (Variant)180.0f, (Variant)0.2f, (Variant)(-41.0f), (Variant)(-70.0f), (Variant)RAY_TRACK_LATE },
			(Variant)new GodotArray { (Variant)AWARD_RAYS2_TEXTURE, (Variant)90.0f, (Variant)0.3f, (Variant)(-41.0f), (Variant)(-70.0f), (Variant)RAY_TRACK_LATE },
			(Variant)new GodotArray { (Variant)AWARD_RAYS2_TEXTURE, (Variant)270.0f, (Variant)0.4f, (Variant)(-41.0f), (Variant)(-70.0f), (Variant)RAY_TRACK_LATE },
		};
		foreach (Variant ray in rays)
		{
			TodParticle.spawn(parent, at, _award_ray(z_index, ray.AsGodotArray(), follow));
		}
		// `AwardGlow`：第 18% 出现，0.1 → 150 倍在寿命前 25% 里撑开，一直亮到系统结束
		TodParticle.spawn(parent, at, _award_glow(z_index, new GodotDictionary
		{
			{ (Variant)"spawn", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.18f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.18f } } },
			{ (Variant)"scale", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.1f, (Variant)0.0f, (Variant)"ease_in" }, (Variant)new GodotArray { (Variant)150.0f, (Variant)0.25f } } },
			{ (Variant)"duration", (Variant)1500 },
			{ (Variant)"system_duration", (Variant)1500 },
			{ (Variant)"fade_from", (Variant)0.0f },
			{ (Variant)"tint", (Variant)Colors.White },
			{ (Variant)"additive", (Variant)true },
		}, follow));
		// `AwardFlash1~4`：整段寿命 1→25 倍、前半段恒定后半段淡到 0
		var flashes = new GodotArray
		{
			(Variant)new GodotDictionary
			{
				{ (Variant)"spawn", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f } } },
				{ (Variant)"duration", (Variant)30 },
				{ (Variant)"system_duration", (Variant)30 },
				{ (Variant)"fade_from", (Variant)0.6f },
				{ (Variant)"tint", (Variant)new Color(0.5f, 0.5f, 0.25f) },
				{ (Variant)"additive", (Variant)true },
			},
			(Variant)new GodotDictionary
			{
				{ (Variant)"spawn", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.4f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.4f } } },
				{ (Variant)"duration", (Variant)40 },
				{ (Variant)"system_duration", (Variant)200 },
				{ (Variant)"fade_from", (Variant)0.2f },
				{ (Variant)"tint", (Variant)new Color(1.0f, 1.0f, 0.8f) },
				{ (Variant)"additive", (Variant)false },
			},
			(Variant)new GodotDictionary
			{
				{ (Variant)"spawn", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.6f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.6f } } },
				{ (Variant)"duration", (Variant)40 },
				{ (Variant)"system_duration", (Variant)200 },
				{ (Variant)"fade_from", (Variant)0.2f },
				{ (Variant)"tint", (Variant)new Color(1.0f, 1.0f, 0.8f) },
				{ (Variant)"additive", (Variant)false },
			},
			(Variant)new GodotDictionary
			{
				{ (Variant)"spawn", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.8f } } },
				{ (Variant)"duration", (Variant)40 },
				{ (Variant)"system_duration", (Variant)200 },
				{ (Variant)"fade_from", (Variant)0.2f },
				{ (Variant)"tint", (Variant)new Color(1.0f, 1.0f, 0.8f) },
				{ (Variant)"additive", (Variant)false },
			},
		};
		foreach (Variant flash in flashes)
		{
			TodParticle.spawn(parent, at, _award_glow(z_index, flash.AsGodotDictionary(), follow));
		}
	}

	/// <summary>
	/// 一条光线（`AwardRay1~8`）：初始角固定、慢慢反向转；0.4 → 10 倍在寿命前 10% 里 EaseIn 长开
	/// </summary>
	public static GodotDictionary _award_ray(int z_index, GodotArray ray, Variant follow = default)
	{
		var definition = new GodotDictionary
		{
			{ (Variant)"texture", (Variant)ray[0].AsString() },
			{ (Variant)"cols", (Variant)1 },
			{ (Variant)"rows", (Variant)1 },
			{ (Variant)"frames", (Variant)1 },
			{ (Variant)"count", (Variant)0 },
			{ (Variant)"spawn_min_active_track", (Variant)ray[5] },
			{ (Variant)"duration", (Variant)1500 },
			{ (Variant)"system_duration", (Variant)1500 },
			// `ParticleScale .4 EaseIn 10,10`
			{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.4f, (Variant)0.0f, (Variant)"ease_in" }, (Variant)new GodotArray { (Variant)10.0f, (Variant)0.10f } } },
			{ (Variant)"spin_start", (Variant)ray[1] },
			{ (Variant)"spin_min", (Variant)ray[3] },
			{ (Variant)"spin_max", (Variant)ray[4] },
			// `ParticleAlpha .7 .9,50`
			{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.7f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)0.9f, (Variant)0.5f } } },
			// `ParticleBrightness` 原版是乘在 RGB 上，这里折成灰度 tint
			{ (Variant)"tint", (Variant)new Color(ray[2].AsSingle(), ray[2].AsSingle(), ray[2].AsSingle()) },
			{ (Variant)"additive", (Variant)true },
			{ (Variant)"z_index", (Variant)z_index },
		};
		if (follow.VariantType == Variant.Type.Callable)
		{
			definition["follow"] = follow;
		}
		return definition;
	}

	/// <summary>
	/// 一颗光斑 / 一圈闪光：`AwardGlow.png` 按 `scale` 轨道撑开，按 `spawn` 轨道决定何时出现
	/// </summary>
	public static GodotDictionary _award_glow(int z_index, GodotDictionary spec, Variant follow = default)
	{
		int duration = spec.ContainsKey("duration") ? spec["duration"].AsInt32() : 1500;
		float fade_from = spec.ContainsKey("fade_from") ? spec["fade_from"].AsSingle() : 0.2f;
		var definition = new GodotDictionary
		{
			{ (Variant)"texture", (Variant)AWARD_GLOW_TEXTURE },
			{ (Variant)"cols", (Variant)1 },
			{ (Variant)"rows", (Variant)1 },
			{ (Variant)"frames", (Variant)1 },
			{ (Variant)"count", (Variant)0 },
			{ (Variant)"spawn_min_active_track", (Variant)(spec.ContainsKey("spawn")
				? spec["spawn"]
				: (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f } }) },
			{ (Variant)"duration", (Variant)duration },
			{ (Variant)"system_duration", (Variant)(spec.ContainsKey("system_duration") ? spec["system_duration"].AsInt32() : duration) },
			{ (Variant)"scale_track", (Variant)(spec.ContainsKey("scale")
				? spec["scale"]
				: (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)25.0f, (Variant)1.0f } }) },
			{ (Variant)"tint", (Variant)(spec.ContainsKey("tint") ? spec["tint"].AsColor() : Colors.White) },
			{ (Variant)"additive", (Variant)(spec.ContainsKey("additive") ? spec["additive"].AsBool() : true) },
			{ (Variant)"z_index", (Variant)z_index },
		};
		// `ParticleAlpha .2,50 0`：前半段恒定、50% 寿命后淡到 0（`0` 表示没这条轨道 = 恒 1）
		if (fade_from > 0.0f)
		{
			definition["alpha_track"] = new GodotArray
			{
				(Variant)new GodotArray { (Variant)fade_from, (Variant)0.5f },
				(Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f },
			};
		}
		if (follow.VariantType == Variant.Type.Callable)
		{
			definition["follow"] = follow;
		}
		return definition;
	}

	/// <summary>
	/// 三个发射器：25 黄星 / 20 白蓝星 / 5 黄光芒星（`tint` = 原版 `ParticleRed/Green/Blue`）
	///
	/// [param heavy] = `PresentPickup` 那支：更慢更大、往下沉（`Acceleration Y 5.0`）。
	/// </summary>
	public static Godot.Collections.Array<GodotDictionary> _emitters(int z_index, bool heavy)
	{
		return new Godot.Collections.Array<GodotDictionary>
		{
			_emitter(STAR40_TEXTURE, 25, new Color(1.0f, 0.9f, 0.2f), z_index, heavy),
			_emitter(STAR40_TEXTURE, 20, new Color(1.0f, 1.0f, 0.7f), z_index, heavy),
			_emitter(AWARD_STAR_TEXTURE, 5, new Color(1.0f, 0.65f, 0.0f), z_index, heavy),
		};
	}

	/// <summary>
	/// 一个发射器：两个 xml 的公共段 + 这一支的数量 / 颜色
	/// </summary>
	public static GodotDictionary _emitter(string texture, int count, Color tint, int z_index, bool heavy)
	{
		return new GodotDictionary
		{
			{ (Variant)"texture", (Variant)texture },
			{ (Variant)"cols", (Variant)1 },
			{ (Variant)"rows", (Variant)1 },
			{ (Variant)"frames", (Variant)1 },
			{ (Variant)"count", (Variant)count },
			{ (Variant)"radius_min", (Variant)1.0f },
			{ (Variant)"radius_max", (Variant)(heavy ? 50.0f : 75.0f) },
			{ (Variant)"speed_min", (Variant)(heavy ? 300.0f : 500.0f) },
			{ (Variant)"speed_max", (Variant)(heavy ? 600.0f : 1800.0f) },
			{ (Variant)"duration", (Variant)50 },
			{ (Variant)"system_duration", (Variant)50 },
			{ (Variant)"scale_min", (Variant)(heavy ? 0.2f : 0.1f) },
			{ (Variant)"scale_max", (Variant)(heavy ? 0.5f : 0.3f) },
			{ (Variant)"random_angle", (Variant)true },
			{ (Variant)"friction_x", (Variant)0.05f },
			{ (Variant)"friction_y", (Variant)0.05f },
			{ (Variant)"accel_y", (Variant)(heavy ? 5.0f : 0.5f) },
			{ (Variant)"spin_min", (Variant)(-720.0f) },
			{ (Variant)"spin_max", (Variant)720.0f },
			/* `ParticleSpinSpeed [-720 720] [-90 90],80`：80% 之后角速度减到 1/8 */
			{ (Variant)"spin_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.125f, (Variant)1.0f } } },
			{ (Variant)"random_launch_spin", (Variant)true },
			{ (Variant)"alpha_fade_from", (Variant)0.8f },
			{ (Variant)"additive", (Variant)true },
			{ (Variant)"tint", (Variant)tint },
			{ (Variant)"z_index", (Variant)z_index },
		};
	}
}
