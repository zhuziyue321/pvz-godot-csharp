using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一种子弹 / 投掷物的静态定义：`bullet` 注册表里登记的值。
///
/// 只放数据：外观（贴图 / R2GA 动画场景）、伤害、运动类型与参数、生命周期、效果标记。
/// 运行时的位移 / 旋转 / 命中 / 阵营结算都在 `Bullet`（`extends Entity`）里。
///
/// ⚠️ `speed` / `spin_*` / 抛物线的初速与加速度都是**原版每 tick**口径（100 tick/s），
///    `Bullet` 运行时乘 100 换成 px/s，别在这里提前换算。
///
/// 移植自 `src/core/bullet/bullet_def.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BulletDef : RefCounted
{
	/// <summary>
	/// 运动类型（照原版 `ProjectileMotion`）
	/// </summary>
	public static readonly StringName MOTION_STRAIGHT = "straight";

	public static readonly StringName MOTION_LOBBED = "lobbed";

	public static readonly StringName MOTION_THREEPEATER = "threepeater";

	public static readonly StringName MOTION_PUFF = "puff";

	public static readonly StringName MOTION_BACKWARDS = "backwards";

	public static readonly StringName MOTION_STAR = "star";

	public static readonly StringName MOTION_HOMING = "homing";

	/// <summary>
	/// 玉米加农炮：从炮口飞到目标点（1.2 秒弧线），落地按 115 半径结算 1800 伤害
	/// </summary>
	public static readonly StringName MOTION_COB = "cob";

	/// <summary>
	/// 带命名空间的 id（`pvz:pea`）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 显示名（中文）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 原版 `mDamage`
	/// </summary>
	public int damage = 0;

	/// <summary>
	/// 运动类型
	/// </summary>
	public StringName motion = MOTION_STRAIGHT;

	/// <summary>
	/// 水平速度（px/tick，正数向右）
	/// </summary>
	public float speed_per_tick = 3.33f;

	/// <summary>
	/// 初始旋转（度，正 = 顺时针）
	/// </summary>
	public float rotation_deg = 0.0f;

	/// <summary>
	/// 每 tick 自转区间（度/tick；实例在区间内取随机）
	/// </summary>
	public float spin_min = 0.0f;

	public float spin_max = 0.0f;

	/// <summary>
	/// 贴图缩放（原版 `aScaleX/aScaleY`）
	/// </summary>
	public float scale_factor = 1.0f;

	/// <summary>
	/// 出场时的缩放（原版孢子 0.3 → 1.0）；&lt;= 0 = 不渐变
	/// </summary>
	public float scale_from = 0.0f;

	/// <summary>
	/// 从 `scale_from` 长到 `scale_factor` 的秒数（原版孢子 30 tick）
	/// </summary>
	public float scale_ramp = 0.0f;

	/// <summary>
	/// 拖尾粒子参数表（原版 `AttachParticle()` 的 `PARTICLE_*`）；空 = 没有拖尾
	/// </summary>
	public GodotDictionary trail = new GodotDictionary {  };

	/// <summary>
	/// 拖尾相对弹体原点的偏移（原版 `AttachParticle(..., 13, 13)`）
	/// </summary>
	public Vector2 trail_offset = Vector2.Zero;

	/// <summary>
	/// 子弹自己的场景（`res://src/core/bullet/scenes/&lt;id&gt;.tscn`），注册表按它实例化
	/// </summary>
	public string scene_path = "";

	/// <summary>
	/// 静态贴图（`res://`）；与 `reanim_path` 二选一
	/// </summary>
	public string texture_path = "";

	/// <summary>
	/// R2GA 动画场景（`res://`）；火豌豆 / 孢子用
	/// </summary>
	public string reanim_path = "";

	/// <summary>
	/// 动画场景里要播的动画名（`ALL_ANIMS` / `Puff_puff`）
	/// </summary>
	public StringName animation = "";

	/// <summary>
	/// 动画场景相对子弹原点的偏移（原版 SetPosition 的 -25/-25）
	/// </summary>
	public Vector2 reanim_offset = Vector2.Zero;

	/// <summary>
	/// 抛物线初速（px/tick，`mVelZ`；默认 -7）
	/// </summary>
	public float lob_vz = -7.0f;

	/// <summary>
	/// 抛物线加速度（px/tick²，`mAccZ`；默认 0.115）
	/// </summary>
	public float lob_acc = 0.115f;

	/// <summary>
	/// 抛物线落地的「可命中高度」（px，`mPosZ` 超过它才允许撞僵尸；原版按弹种 -30 ~ -35）
	/// </summary>
	public float lob_min_z = -30.0f;

	/// <summary>
	/// 抛物线「过地面」的深度（px，`mPosZ` 超过它就收场；原版 80）
	///
	/// 僵尸投石车的篮球从屋顶高处往低处的植物砸，落点比出膛点低 200+ px，
	/// 所以这个弹种要单独放宽（见 `bullet_data.gd` 的 `pvz:basketball`）。
	/// </summary>
	public float lob_ground_z = 80.0f;

	/// <summary>
	/// 存活秒数（0 = 不自动过期）
	/// </summary>
	public float lifetime = 0.0f;

	/// <summary>
	/// 杨桃的 5 个发射角度（度）
	/// </summary>
	public float[] star_angles = new float[] {  };

	/// <summary>
	/// 效果标记：`splash` / `chills` / `burns` / `stuns` / `butters` / `pierces` / `hits_plants`
	/// </summary>
	public GodotDictionary flags = new GodotDictionary {  };

	/// <summary>
	/// 伤害范围位（`DamageRangeFlags`）：哪些状态的僵尸吃这一发（原版 `Projectile::GetDamageFlags()`）
	///
	/// 豌豆 / 寒冰 / 双发是 `DAMAGES_GROUND`（1）—— 打不到腾空的撑杆跳、钻地、气球；
	/// 没写走 `ALL`（还没接的特殊位移交给 `Zombie.effected_by_damage()` 兜）。
	/// </summary>
	public int damage_flags = DamageRangeFlags.ALL;

	public static BulletDef from_dict(GodotDictionary data)
	{
		var def = new BulletDef();
		def.id = new StringName(_get_string(data, "id", ""));
		def.display_name = _get_string(data, "name", "");
		def.damage = _get_int(data, "damage", 0);
		def.motion = new StringName(_get_string(data, "motion", "straight"));
		def.speed_per_tick = _get_float(data, "speed", 3.33f);
		def.rotation_deg = _get_float(data, "rotation", 0.0f);
		def.spin_min = _get_float(data, "spin_min", 0.0f);
		def.spin_max = _get_float(data, "spin_max", 0.0f);
		def.scale_factor = _get_float(data, "scale", 1.0f);
		def.scale_from = _get_float(data, "scale_from", 0.0f);
		def.scale_ramp = _get_float(data, "scale_ramp", 0.0f);
		if (data.TryGetValue("trail", out Variant trail_data) && trail_data.VariantType == Variant.Type.Dictionary)
		{
			def.trail = (GodotDictionary)((GodotDictionary)trail_data).Duplicate();
		}
		if (data.TryGetValue("trail_offset", out Variant trail_at) && trail_at.VariantType == Variant.Type.Array)
		{
			GodotArray trail_at_arr = trail_at.AsGodotArray();
			if (trail_at_arr.Count >= 2)
			{
				def.trail_offset = new Vector2(trail_at_arr[0].AsSingle(), trail_at_arr[1].AsSingle());
			}
		}
		def.scene_path = _get_string(data, "scene", "");
		def.texture_path = _get_string(data, "texture", "");
		def.reanim_path = _get_string(data, "reanim", "");
		def.animation = new StringName(_get_string(data, "animation", ""));
		if (data.TryGetValue("reanim_offset", out Variant offset) && offset.VariantType == Variant.Type.Array)
		{
			GodotArray offset_arr = offset.AsGodotArray();
			if (offset_arr.Count >= 2)
			{
				def.reanim_offset = new Vector2(offset_arr[0].AsSingle(), offset_arr[1].AsSingle());
			}
		}
		def.lob_vz = _get_float(data, "lob_vz", -7.0f);
		def.lob_acc = _get_float(data, "lob_acc", 0.115f);
		def.lob_min_z = _get_float(data, "lob_min_z", -30.0f);
		def.lob_ground_z = _get_float(data, "lob_ground_z", 80.0f);
		def.lifetime = _get_float(data, "lifetime", 0.0f);
		if (data.TryGetValue("star_angles", out Variant angles) && angles.VariantType == Variant.Type.Array)
		{
			GodotArray angles_arr = angles.AsGodotArray();
			def.star_angles = new float[angles_arr.Count];
			for (int i = 0; i < angles_arr.Count; i++)
			{
				def.star_angles[i] = angles_arr[i].AsSingle();
			}
		}
		if (data.TryGetValue("flags", out Variant raw_flags) && raw_flags.VariantType == Variant.Type.Dictionary)
		{
			def.flags = (GodotDictionary)((GodotDictionary)raw_flags).Duplicate();
		}
		def.damage_flags = _get_int(data, "damage_flags", DamageRangeFlags.ALL);
		return def;
	}

	/// <summary>
	/// 读字典的 string 字段（缺键 / 类型不符都回落默认值；C# 侧小工具，语义同 GDScript `data.get()`）
	/// </summary>
	private static string _get_string(GodotDictionary data, string key, string fallback)
	{
		return data.TryGetValue(key, out Variant value) ? value.AsString() : fallback;
	}

	private static int _get_int(GodotDictionary data, string key, int fallback)
	{
		return data.TryGetValue(key, out Variant value) ? value.AsInt32() : fallback;
	}

	private static float _get_float(GodotDictionary data, string key, float fallback)
	{
		return data.TryGetValue(key, out Variant value) ? value.AsSingle() : fallback;
	}

	/// <summary>
	/// 每 tick 自转角度（区间内随机，区间相同就是定值）
	/// </summary>
	public float spin_per_tick()
	{
		if (Mathf.IsEqualApprox(spin_min, spin_max))
		{
			return spin_min;
		}
		return (float)GD.RandRange(spin_min, spin_max);
	}

	public bool is_splash()
	{
		return flags.TryGetValue("splash", out Variant value) && value.AsBool();
	}

	public bool chills()
	{
		return flags.TryGetValue("chills", out Variant value) && value.AsBool();
	}

	public bool burns()
	{
		return flags.TryGetValue("burns", out Variant value) && value.AsBool();
	}

	public bool stuns()
	{
		return flags.TryGetValue("stuns", out Variant value) && value.AsBool();
	}

	public bool butters()
	{
		return flags.TryGetValue("butters", out Variant value) && value.AsBool();
	}

	public bool pierces()
	{
		return flags.TryGetValue("pierces", out Variant value) && value.AsBool();
	}

	public bool hits_plants()
	{
		return flags.TryGetValue("hits_plants", out Variant value) && value.AsBool();
	}

	public GodotDictionary get_stats()
	{
		return new GodotDictionary
		{
			{ "id", id.ToString() },
			{ "name", display_name },
			{ "damage", damage },
			{ "motion", motion.ToString() },
			{ "uses_reanim", reanim_path != "" },
		};
	}
}
