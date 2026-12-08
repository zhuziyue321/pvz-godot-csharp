using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 伤害字典的键表 + 伤害类型注册表 + 读写小工具：一次伤害的**所有信息都装在同一个 Dictionary 里**。
///
/// 为什么是字典而不是一个类：模组拿到的事件 payload 就是它，不用再认识第二个类型；
/// 字段增删只改这张表，模组还能按同一套命名规则往字典里加自己的信息，不会撞键。
///
/// 键规则与注册表一致（`ModId`）：`命名空间:名称`，核心一律 `pvz:`，模组用自己的模组 id 当命名空间
/// （如 `example_mod:crit`）。业务代码只认这里的常量，不写字面量键。
///
/// 键分三段：
///   · 输入：`pvz:entity` / `pvz:amount` / `pvz:requested` / `pvz:source` / `pvz:flags` /
///     `pvz:type`，以及**摊平的效果键**（`pvz:chill` / `pvz:freeze` / `pvz:butter` ...）
///     —— 模组（事件总线）与宿主（`_modify_damage()`）都可改；
///   · 结算：`pvz:absorbed` / `pvz:applied` / `pvz:health` / `pvz:maximum` —— 管线扣血后写，监听只读；
///   · 宿主私有：`pvz:hit_layers` —— `_modify_damage()` 写、`_on_damaged()` 读，不承诺给模组。
///
/// 效果不再塞进 `pvz:effects` 子字典：一个效果就是字典里的一个顶层键，接收方直接 `has()`。
/// 例外：取消位 `cancelled` 是**总线协议**（所有可取消事件共用），不是伤害信息，见 `ModEventBus.CANCEL_KEY`。
///
/// 移植自 `src/core/entity/damage_keys.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DamageKeys : RefCounted
{
	/// <summary>
	/// 受伤实体（`Entity`；管线只从实体自己的 `take_damage(damage)` 进，归一化时强制写成宿主）
	/// </summary>
	public static readonly StringName ENTITY = "pvz:entity";

	/// <summary>
	/// 当前伤害值（模组与宿主钩子都可改；&lt;= 0 视为这一发无效）
	/// </summary>
	public static readonly StringName AMOUNT = "pvz:amount";

	/// <summary>
	/// 进入管线时的原始值（只读参考）
	/// </summary>
	public static readonly StringName REQUESTED = "pvz:requested";

	/// <summary>
	/// 直接来源对象：子弹 / 啃食的僵尸 / 爆炸物 / null（残血流失这类没有具体来源）
	///
	/// 子弹的发射者不在这里 —— 那是 `Bullet.source`；本键只答「谁直接打的」。
	/// </summary>
	public static readonly StringName SOURCE = "pvz:source";

	/// <summary>
	/// 伤害标记（`Entity.DamageFlag` 位标记；可改：模组可加「绕过护盾」等）
	/// </summary>
	public static readonly StringName FLAGS = "pvz:flags";

	/// <summary>
	/// 伤害类型 id，取值见下方 `TYPE_*` / `TYPES`（给模组 / 宿主判断用，结算本身只看 `FLAGS`）
	/// </summary>
	public static readonly StringName TYPE = "pvz:type";

	#region 伤害类型（`pvz:type` 的取值）

	/// <summary>
	/// 核心伤害类型：名称照 `stabledecompile-master` 的原始标识符 —— 去掉 `DAMAGE_` 前缀，
	/// 方法名取核心动词转小写（`ApplyChill` → `chill`、`DoSquashDamage` → `squash`、`EatPlant` → `eat`），
	/// 全部按 `pvz:名称` 注册；模组可直接用 `&lt;模组 id&gt;:&lt;名称&gt;` 加新类型，不强制登记。
	/// </summary>
	public static readonly StringName TYPE_NORMAL = "pvz:normal";

	public static readonly StringName TYPE_BURN = "pvz:burn";

	public static readonly StringName TYPE_PIERCE = "pvz:pierce";

	public static readonly StringName TYPE_CHILL = "pvz:chill";

	public static readonly StringName TYPE_FREEZE = "pvz:freeze";

	public static readonly StringName TYPE_BUTTER = "pvz:butter";

	public static readonly StringName TYPE_SPIKE = "pvz:spike";

	public static readonly StringName TYPE_SQUISH = "pvz:squish";

	public static readonly StringName TYPE_SQUASH = "pvz:squash";

	public static readonly StringName TYPE_EAT = "pvz:eat";

	public static readonly StringName TYPE_EXPLOSION = "pvz:explosion";

	public static readonly StringName TYPE_FIRE = "pvz:fire";

	public static readonly StringName TYPE_LOSS = "pvz:loss";

	/// <summary>
	/// 核心类型注册表：id → 中文名（调试 / 日志用；模组类型不在表里也能正常进管线）
	/// </summary>
	public static readonly GodotDictionary TYPES = new GodotDictionary
	{
		{ (Variant)TYPE_NORMAL, (Variant)"普通" },
		{ (Variant)TYPE_BURN, (Variant)"灰烬" },
		{ (Variant)TYPE_PIERCE, (Variant)"穿透" },
		{ (Variant)TYPE_CHILL, (Variant)"减速" },
		{ (Variant)TYPE_FREEZE, (Variant)"冻结" },
		{ (Variant)TYPE_BUTTER, (Variant)"黄油" },
		{ (Variant)TYPE_SPIKE, (Variant)"地刺" },
		{ (Variant)TYPE_SQUISH, (Variant)"碾压" },
		{ (Variant)TYPE_SQUASH, (Variant)"砸击" },
		{ (Variant)TYPE_EAT, (Variant)"啃食" },
		{ (Variant)TYPE_EXPLOSION, (Variant)"爆炸" },
		{ (Variant)TYPE_FIRE, (Variant)"火焰" },
		{ (Variant)TYPE_LOSS, (Variant)"流失" },
	};

	#endregion

	#region 附加效果（顶层键，值是参数；目前统一按“秒”）

	/// <summary>
	/// 减速：原版 `ApplyChill()` / `mChilledCounter`，值 = 持续秒数
	/// </summary>
	public static readonly StringName CHILL = "pvz:chill";

	/// <summary>
	/// 冻结：原版 `DAMAGE_FREEZE`，值 = 持续秒数
	/// </summary>
	public static readonly StringName FREEZE = "pvz:freeze";

	/// <summary>
	/// 黄油：原版 `ApplyButter()` / `mButteredCounter`，值 = 持续秒数
	/// </summary>
	public static readonly StringName BUTTER = "pvz:butter";

	#endregion

	/// <summary>
	/// 被护盾 / 无敌吃掉、没落到血量上的量（结算后由管线写）
	/// </summary>
	public static readonly StringName ABSORBED = "pvz:absorbed";

	/// <summary>
	/// 真正扣到血量上的量（结算后由管线写）
	/// </summary>
	public static readonly StringName APPLIED = "pvz:applied";

	/// <summary>
	/// 结算后剩余血量 / 血量上限（由管线写）
	/// </summary>
	public static readonly StringName HEALTH = "pvz:health";

	public static readonly StringName MAXIMUM = "pvz:maximum";

	/// <summary>
	/// 宿主私有的命中层便签（`shield` / `helm`，照原版 `mShieldType` / `mHelmType`），不承诺给模组
	/// </summary>
	public static readonly StringName HIT_LAYERS = "pvz:hit_layers";

	/// <summary>
	/// 建一本伤害字典：输入键都填好，`pvz:entity` 留给 `take_damage()` 进管线时补
	///
	/// [param effects] 附加效果，**直接摊进顶层**（键用 `DamageKeys.CHILL` 这类，如
	/// `{DamageKeys.CHILL: 10.0}`）；与核心键重名时以核心键为准。
	/// </summary>
	public static GodotDictionary create(int amount, Node source = null, int flags = 0, StringName damage_type = default, GodotDictionary effects = null)
	{
		var damage = effects != null ? effects.Duplicate() : new GodotDictionary();
		// C0 冻结签名把源版默认值 TYPE_NORMAL 折成了 default（空 StringName），这里补回源版口径：
		// 空类型等于「普通平伤」，否则 create() 出来的字典会带一个查不到的空类型。
		if (GlobalUtils.is_empty_name(damage_type))
		{
			damage_type = TYPE_NORMAL;
		}
		damage[AMOUNT] = amount;
		damage[REQUESTED] = amount;
		damage[SOURCE] = source;
		damage[FLAGS] = flags;
		damage[TYPE] = damage_type;
		return damage;
	}

	/// <summary>
	/// 补齐缺失的核心输入键（`DamageKeys.create()` 或模组自建字典进 `take_damage()` 时用）；
	/// `ENTITY` 永远写成宿主
	///
	/// 字典可被复用：`REQUESTED` 每次都重置为这次进管线的 `AMOUNT`，上一轮的结算键 / 命中层清掉。
	/// </summary>
	public static void normalize(GodotDictionary damage, Entity host)
	{
		damage[ENTITY] = host;
		damage[REQUESTED] = amount(damage);
		damage.Remove(ABSORBED);
		damage.Remove(APPLIED);
		damage.Remove(HEALTH);
		damage.Remove(MAXIMUM);
		damage.Remove(HIT_LAYERS);
		if (!damage.ContainsKey(SOURCE))
		{
			damage[SOURCE] = default;
		}
		if (!damage.ContainsKey(FLAGS))
		{
			damage[FLAGS] = 0;
		}
		if (!damage.ContainsKey(TYPE))
		{
			damage[TYPE] = TYPE_NORMAL;
		}
	}

	/// <summary>
	/// 当前伤害值（键缺失按 0）
	/// </summary>
	public static int amount(GodotDictionary damage)
	{
		return damage.ContainsKey(AMOUNT) ? damage[AMOUNT].AsInt32() : 0;
	}

	/// <summary>
	/// 是否带某个 `Entity.DamageFlag`
	/// </summary>
	public static bool has_flag(GodotDictionary damage, int flag)
	{
		var flags = damage.ContainsKey(FLAGS) ? damage[FLAGS].AsInt32() : 0;
		return (flags & flag) != 0;
	}

	/// <summary>
	/// 是否登记过的核心类型（模组自建类型返回 false，但不影响使用）
	/// </summary>
	public static bool is_known_type(StringName damage_type)
	{
		return TYPES.ContainsKey(damage_type);
	}

	/// <summary>
	/// 类型的中文名（未登记的类型直接回显 id，便于日志排查）
	/// </summary>
	public static string type_name(StringName damage_type)
	{
		return TYPES.ContainsKey(damage_type) ? TYPES[damage_type].AsString() : damage_type.ToString();
	}

	/// <summary>
	/// 取秒数型效果（`CHILL` / `FREEZE` / `BUTTER`）；缺省或类型不对时给 fallback
	/// </summary>
	public static float effect_seconds(GodotDictionary damage, StringName key, float fallback = 0.0f)
	{
		var value = damage.ContainsKey(key) ? damage[key] : default;
		if (value.VariantType == Variant.Type.Float || value.VariantType == Variant.Type.Int)
		{
			return value.AsSingle();
		}
		return fallback;
	}

	/// <summary>
	/// 宿主记一条命中层（`_modify_damage()` 里用）
	/// </summary>
	public static void add_hit_layer(GodotDictionary damage, StringName layer)
	{
		var layers = damage.ContainsKey(HIT_LAYERS) ? damage[HIT_LAYERS] : default;
		if (layers.VariantType != Variant.Type.Array)
		{
			layers = new GodotArray();
			damage[HIT_LAYERS] = layers;
		}
		// Godot 的 Array 是引用类型：这里改的就是字典里那一份
		layers.AsGodotArray().Add(layer);
	}

	/// <summary>
	/// 这一发是否打过某个命中层（`_on_damaged()` 里用）
	/// </summary>
	public static bool has_hit_layer(GodotDictionary damage, StringName layer)
	{
		var layers = damage.ContainsKey(HIT_LAYERS) ? damage[HIT_LAYERS] : default;
		return layers.VariantType == Variant.Type.Array && layers.AsGodotArray().Contains(layer);
	}
}
