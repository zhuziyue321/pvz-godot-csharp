using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一株植物的静态定义：`plant` 注册表里登记的值。
///
/// 只放**数据**，不放行为：播种 / 攻击 / 血量都归未来的植物组件，这里只回答
/// 「这株植物叫什么、多少阳光、冷却多久、动画在哪个场景里、有哪些动作」。
///
/// 动画部分由 R2GA（`PVZ_reanim2godot_animation`）从 `pak/reanim/&lt;名&gt;.reanim` 转换而来：
///   · 场景：`assets/reanim/plants/&lt;plant_id&gt;/&lt;Reanim&gt;.scn`（每个部件一个 `Sprite2D`，
///     每个动作一个 `AnimationPlayer`，节点名 `Anim_&lt;Reanim&gt;_&lt;动作&gt;`）；
///   · 动作：`animations` 存的是**动作后缀**（`idle` / `shooting` / …），
///     完整动画名 = `&lt;reanim&gt;_&lt;后缀&gt;`，取它走 `get_animation_name()`；
///   · 场景里另有 R2GA 生成的 `ALL_ANIMS`（整条时间轴）兜底动作，一般不要用。
///
/// 移植自 `src/core/plant/plant_def.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantDef : RefCounted
{
	/// <summary>
	/// 常用动作角色（不在这张别名表里的角色按同名后缀直接找）
	/// </summary>
	public static readonly StringName ROLE_IDLE = "idle";

	public static readonly StringName ROLE_SHOOT = "shooting";

	public static readonly StringName ROLE_SLEEP = "sleep";

	public static readonly StringName ROLE_BLINK = "blink";

	/// <summary>
	/// 行为类型：种下之后这株植物每帧做什么（组件工厂按它挂 `PlantBehaviorComponent`）
	///
	/// 只登记**已移植**的行为；表里没写 `behavior` 的植物只是站着（血量 / 被啃 / 铲掉仍生效），
	/// 不会因为「没行为」报错 —— 数据表是全植物的，行为是分批补的。
	/// </summary>
	public static readonly StringName BEHAVIOR_NONE = "";

	/// <summary>
	/// 射击：按 `launch_rate` 找同行前方僵尸，开火打 `params.bullet`（豌豆 / 寒冰 / 双发）
	/// `params.three_rows = true` 时照原版三重射手：同时打本行 + 上下各一行（`PlantShooterComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_SHOOTER = "shooter";

	/// <summary>
	/// 产阳光：按 `launch_rate` 在自己的位置冒一颗 `params.sun_value` 的阳光
	/// </summary>
	public static readonly StringName BEHAVIOR_SUN_PRODUCER = "sun_producer";

	/// <summary>
	/// 定时炸弹：种下 `params.fuse` 秒后爆炸，伤害 / 半径 / 跨行见 `params`（樱桃炸弹）
	/// </summary>
	public static readonly StringName BEHAVIOR_BOMB = "bomb";

	/// <summary>
	/// 地雷：埋 `params.arm_time` 秒后起身待发，同行有僵尸踩上来就炸（土豆雷）
	/// </summary>
	public static readonly StringName BEHAVIOR_MINE = "mine";

	/// <summary>
	/// 吞食：咬死近身僵尸后嚼 `params.chew_time` 秒（大嘴花）
	/// </summary>
	public static readonly StringName BEHAVIOR_CHOMPER = "chomper";

	/// <summary>
	/// 坚果：只有血量 + 三段裂纹脸 / 大碎屑（坚果墙 / 高坚果，裂纹轨与贴图走 `params`）
	/// </summary>
	public static readonly StringName BEHAVIOR_NUT = "nut";

	/// <summary>
	/// 跳砸：找身边僵尸 → 抬头看 → 起跳压下来（窝瓜）
	/// </summary>
	public static readonly StringName BEHAVIOR_SQUASH = "squash";

	/// <summary>
	/// 全屏冰冻：引信到点冻住全部僵尸后自己消失（冰川菇）
	/// </summary>
	public static readonly StringName BEHAVIOR_FREEZE_BOMB = "freeze_bomb";

	/// <summary>
	/// 末日爆炸：大范围烧死 + 原地留弹坑（末日菇）
	/// </summary>
	public static readonly StringName BEHAVIOR_DOOM = "doom";

	/// <summary>
	/// 莲叶：水上载体，别的植物可以叠在它上面
	/// </summary>
	public static readonly StringName BEHAVIOR_LILY_PAD = "lily_pad";

	/// <summary>
	/// 咬咬碑：落地 → 咀嚼 → 咬掉本格墓碑后消失
	/// </summary>
	public static readonly StringName BEHAVIOR_GRAVE_BUSTER = "grave_buster";

	/// <summary>
	/// 迷糊菇：被僵尸吃掉时把那只僵尸策反（本身没有每帧行为）
	/// </summary>
	public static readonly StringName BEHAVIOR_HYPNOSIS = "hypnosis";

	/// <summary>
	/// 咖啡豆：叫醒同一格下面睡着的蘑菇后消失
	/// </summary>
	public static readonly StringName BEHAVIOR_WAKE = "wake";

	/// <summary>
	/// 地刺：僵尸踩着走过时每 1 秒扎一次（20 伤害，同一行攻击框里的全部僵尸）
	/// </summary>
	public static readonly StringName BEHAVIOR_SPIKE = "spike";

	/// <summary>
	/// 火炬树桩：经过自身格的豌豆变火弹、寒冰豌豆变普通豌豆（`PlantTorchwoodComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_TORCHWOOD = "torchwood";

	/// <summary>
	/// 缠绕水草：抓住踩进本格的僵尸，1 秒后把它拖进水里（`PlantTangleKelpComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_TANGLE_KELP = "tangle_kelp";

	/// <summary>
	/// 行火烧尽：引信到点烧掉整行僵尸 + 铺一排火（火爆辣椒）
	/// </summary>
	public static readonly StringName BEHAVIOR_ROW_FIRE = "row_fire";

	/// <summary>
	/// 照亮迷雾：每帧清掉自己周围的一片雾（路灯花，`PlantPlanternComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_LIGHT = "light";

	/// <summary>
	/// 吹风：种下 0.5 秒后吹走全部飞行僵尸 + 把雾推走 40 秒（三叶草，`PlantBloverComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_BLOVER = "blover";

	/// <summary>
	/// 仙人掌：低 / 高两种姿态，只在高姿态打飞行僵尸（`PlantCactusComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_CACTUS = "cactus";

	/// <summary>
	/// 南瓜头：只是血厚的外壳，罩住同格下面那株（`PlantPumpkinComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_PUMPKIN = "pumpkin";

	/// <summary>
	/// 磁力菇：吸走附近僵尸的铁桶 / 头盔 / 铁网门（`PlantMagnetComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_MAGNET = "magnet";

	/// <summary>
	/// 萝卜伞：保护 3×3 格不被蹦极 / 投石车抓走（`PlantUmbrellaComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_UMBRELLA = "umbrella";

	/// <summary>
	/// 金盏花：定时在自己脚下冒金币 / 银币（`PlantMarigoldComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_MARIGOLD = "marigold";

	/// <summary>
	/// 吸金磁：全场找最近的钱币吸过来入账（`PlantCoinMagnetComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_COIN_MAGNET = "coin_magnet";

	/// <summary>
	/// 玉米加农炮：装填 → 就绪闪玉米 → 点击选目标 → 发射一颗玉米炮弹（`PlantCobCannonComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_COB_CANNON = "cob_cannon";

	/// <summary>
	/// 模仿者：种下是本体，约 2 秒后播 `explode` 变身成被模仿的植物（`PlantImitaterComponent`）
	/// </summary>
	public static readonly StringName BEHAVIOR_IMITATER = "imitater";

	/// <summary>
	/// 默认血量（原版 `Plant::PlantInitialize()` 的 `mPlantHealth = 300`，各植物单独覆盖）
	/// </summary>
	public const int DEFAULT_HEALTH = 300;

	/// <summary>
	/// 「射击」这一动作在各株里的不同叫法：豌豆系 `shooting`、星星果 `shoot`（原版 `anim_shoot`）、
	/// 仙人掌高姿态 `shootinghigh`、三线射手的三个头 `shooting1..3`。
	///
	/// 星星果是唯一一株原版就叫 `anim_shoot` 的：角色常量 [constant ROLE_SHOOT] 是 `"shooting"`，
	/// 所以别名表必须同时挂 `"shooting"` 和 `"shoot"` 两个键 —— 只挂 `"shoot"` 时
	/// `get_animation_name("shooting")` 一条都匹配不上，攻击动画静默不播（2026-12-12 修）。
	/// </summary>
	private static readonly GodotArray SHOOT_SUFFIXES = new GodotArray
	{
		(Variant)"shooting", (Variant)"shoot", (Variant)"shootinghigh",
		(Variant)"shooting1", (Variant)"shooting2", (Variant)"shooting3", (Variant)"attack",
	};

	/// <summary>
	/// 角色 → 依次尝试的动作后缀。原版不同植物的「同一件事」叫法不一样（`shoot` / `shooting` /
	/// `shootinghigh`），这里收口成一张表，调用方只写角色名。
	/// </summary>
	public static readonly GodotDictionary ANIM_ALIASES = new GodotDictionary
	{
		{ (Variant)"idle", (Variant)new GodotArray { (Variant)"full_idle", (Variant)"idle", (Variant)"bigidle", (Variant)"idle_only", (Variant)"idle_noflower", (Variant)"head_idle" } },
		{ (Variant)"shoot", (Variant)SHOOT_SUFFIXES },
		{ (Variant)"shooting", (Variant)SHOOT_SUFFIXES },
		{ (Variant)"sleep", (Variant)new GodotArray { (Variant)"sleep", (Variant)"bigsleep" } },
		{ (Variant)"blink", (Variant)new GodotArray { (Variant)"blink", (Variant)"blink1", (Variant)"blink2", (Variant)"blink3", (Variant)"blink_twitch", (Variant)"blink_twice", (Variant)"blink_thrice" } },
		{ (Variant)"aquarium_idle", (Variant)new GodotArray { (Variant)"idle_aquarium" } },
	};

	/// <summary>
	/// 带命名空间的植物 id（`pvz:peashooter`）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 界面显示名（中文）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 一句话说明（颁奖屏「获得新植物」第三行 / 未来的图鉴；对应原版 `[&lt;植物名&gt;_TOOLTIP]`）
	///
	/// 原版这句来自多语言表，本仓库没有那份表，文案写在自己的植物表里；空串时颁奖屏退回「阳光 / 冷却」统计。
	/// </summary>
	public string desc = "";

	/// <summary>
	/// 种子包阳光消耗（原版 `mSeedCost`）
	/// </summary>
	public int sun_cost = 0;

	/// <summary>
	/// 冷却时间，**秒**（原版 `mRefreshTime` 是 1/100 秒，登记时已换算）
	/// </summary>
	public float refresh_seconds = 0.0f;

	/// <summary>
	/// 原版 `PlantSubClass`：`normal` / `shooter`
	/// </summary>
	public StringName subclass = "normal";

	/// <summary>
	/// 行为类型（`BEHAVIOR_*`；空 = 只有血量 / 动画）
	/// </summary>
	public StringName behavior = BEHAVIOR_NONE;

	/// <summary>
	/// 行为参数（`bullet` / `sun_value` / `damage` / `radius` …；键名由各组件自己认）
	/// </summary>
	public GodotDictionary @params = new GodotDictionary {  };

	/// <summary>
	/// 原版 `mLaunchRate`（射击 / 产阳光间隔，单位 1/100 秒）
	/// </summary>
	public int launch_rate = 0;

	/// <summary>
	/// 血量（原版 `mPlantHealth`；数据表没写时按 `DEFAULT_HEALTH`）
	/// </summary>
	public int health = DEFAULT_HEALTH;

	/// <summary>
	/// reanim 名（`PeaShooterSingle`），动画命名前缀
	/// </summary>
	public string reanim_name = "";

	/// <summary>
	/// 由 R2GA 生成、可直接实例化的动画场景
	/// </summary>
	public string scene_path = "";

	/// <summary>
	/// 可用的动作后缀（`idle` / `shooting` / …），顺序 = R2GA 生成顺序
	/// </summary>
	public Godot.Collections.Array<StringName> animations = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 卡面姿势：种子包卡面 / 手持幽灵定格在哪条动作的首帧（动作后缀，如 `armed`）；空 = 待机
	///
	/// 原版卡面是 `ReanimatorCache` 的预渲染缓存图，画哪一条由 `MakeCachedPlantFrame()` 与
	/// `Plant::DrawSeedType()` 的逐植物特判决定（土豆地雷 `anim_armed`、阳光菇 `anim_bigidle`、
	/// 咖啡豆 `anim_idle` ×0.8、爆炸坚果叠红色）。场上实体照样从 `idle` 起步，这里只影响卡面。
	/// </summary>
	public StringName card_pose = "";

	/// <summary>
	/// 整株绘制倍率（1.0 = 按 reanim 原尺寸画，见 `ReanimAnimator.DRAW_SCALE_PIVOT`）
	///
	/// 原版 `Plant::Draw()` 不做额外缩放，这条只为「原版贴图在 Godot 里量出来明显偏大」的个别
	/// 植物准备 —— 口径对齐 `../Dream`：那边是给 `BodyCorrect` 手工挂 scale（土豆地雷 0.8、
	/// 大喷菇 0.9）。卡面 / 手持幽灵 / 场上共用这一份倍率，三处不会打架。
	/// </summary>
	public float draw_scale = 1.0f;

	/// <summary>
	/// 额外标记（`is_mushroom` / `is_aquatic`）
	/// </summary>
	public GodotDictionary flags = new GodotDictionary {  };

	/// <summary>
	/// 能力标签（`StringName` 集合）：坚果一族 / 防守卡 / 大蒜 …
	///
	/// 口径同 `ZombieDef.tags`：核心只问 [method has_tag]，换一株同能力的植物只改数据条目。
	/// </summary>
	public Godot.Collections.Array<StringName> tags = new Godot.Collections.Array<StringName> {  };

	/// <summary>坚果一族（原版 `SEED_WALLNUT / SEED_TALLNUT / SEED_GIANT_WALLNUT`）：啃一口冒碎屑</summary>
	public static readonly StringName TAG_NUT_FAMILY = "nut_family";

	/// <summary>防守卡（原版 `Plant::IsDefender()`：坚果一族 + 南瓜头），对战里一口顶两口</summary>
	public static readonly StringName TAG_DEFENDER = "defender";

	/// <summary>大蒜：僵尸咬一口被恶心到换行，不继续啃</summary>
	public static readonly StringName TAG_GARLIC = "garlic";

	public static PlantDef from_dict(GodotDictionary data)
	{
		var def = new PlantDef();
		def.id = new StringName(data.ContainsKey("id") ? data["id"].AsString() : "");
		def.display_name = data.ContainsKey("name") ? data["name"].AsString() : "";
		def.desc = data.ContainsKey("desc") ? data["desc"].AsString() : "";
		def.sun_cost = data.ContainsKey("sun") ? data["sun"].AsInt32() : 0;
		def.refresh_seconds = data.ContainsKey("refresh") ? data["refresh"].AsSingle() : 0.0f;
		def.subclass = new StringName(data.ContainsKey("subclass") ? data["subclass"].AsString() : "normal");
		def.behavior = new StringName(data.ContainsKey("behavior") ? data["behavior"].AsString() : "");
		def.launch_rate = data.ContainsKey("launch_rate") ? data["launch_rate"].AsInt32() : 0;
		def.health = data.ContainsKey("health") ? data["health"].AsInt32() : DEFAULT_HEALTH;
		def.reanim_name = data.ContainsKey("reanim") ? data["reanim"].AsString() : "";
		def.scene_path = data.ContainsKey("scene") ? data["scene"].AsString() : "";
		if (data.ContainsKey("animations"))
		{
			var raw_animations = data["animations"];
			if (raw_animations.VariantType == Variant.Type.Array)
			{
				foreach (Variant suffix in raw_animations.AsGodotArray())
				{
					def.animations.Add(new StringName(suffix.AsString()));
				}
			}
		}
		def.card_pose = new StringName(data.ContainsKey("card_pose") ? data["card_pose"].AsString() : "");
		def.draw_scale = Mathf.Max(data.ContainsKey("draw_scale") ? data["draw_scale"].AsSingle() : 1.0f, 0.01f);
		if (data.ContainsKey("flags"))
		{
			Variant raw_flags = data["flags"];
			if (raw_flags.VariantType == Variant.Type.Dictionary)
			{
				def.flags = (GodotDictionary)raw_flags.AsGodotDictionary().Duplicate();
			}
		}
		if (data.ContainsKey("params"))
		{
			Variant raw_params = data["params"];
			if (raw_params.VariantType == Variant.Type.Dictionary)
			{
				def.@params = (GodotDictionary)raw_params.AsGodotDictionary().Duplicate();
			}
		}
		if (data.ContainsKey("tags"))
		{
			Variant raw_tags = data["tags"];
			if (raw_tags.VariantType == Variant.Type.Array)
			{
				foreach (Variant tag in raw_tags.AsGodotArray())
				{
					def.tags.Add(new StringName(tag.AsString()));
				}
			}
		}
		return def;
	}

	/// <summary>
	/// 有没有某个能力标签（见 `TAG_*`）；没登记 `tags` 时恒 false
	/// </summary>
	public bool has_tag(StringName tag)
	{
		return tags.Contains(tag);
	}

	/// <summary>
	/// 有没有行为组件
	/// </summary>
	public bool has_behavior()
	{
		return behavior != BEHAVIOR_NONE;
	}

	/// <summary>
	/// 行为参数（没写用 [param fallback]）
	/// </summary>
	public Variant get_param(StringName key, Variant fallback = default)
	{
		return @params.ContainsKey(key) ? @params[key] : fallback;
	}

	/// <summary>
	/// 占几列（原版玉米加农炮 `mWidth = 140`，横跨两格；其余植物 1）
	/// </summary>
	public int get_column_span()
	{
		return Mathf.Max(get_param("columns", 1).AsInt32(), 1);
	}

	/// <summary>
	/// 这个角色有没有可用动画（走别名表）
	/// </summary>
	public bool has_animation(StringName role)
	{
		return get_animation_name(role) != "";
	}

	/// <summary>
	/// 角色 → 完整动画名（`&lt;reanim&gt;_&lt;后缀&gt;`）；没有时返回空 `StringName`
	///
	/// 别名表里没有的角色按同名后缀直接找，所以 `&amp;"explode"` / `&amp;"bite"` 这类
	/// 单株植物专属动作也能直接点名播。
	/// </summary>
	public StringName get_animation_name(StringName role)
	{
		if (animations.Count == 0)
		{
			return "";
		}
		Variant candidates = ANIM_ALIASES.ContainsKey(role)
				? ANIM_ALIASES[role]
				: new GodotArray { (Variant)role };
		foreach (Variant suffix_variant in candidates.AsGodotArray())
		{
			var suffix = new StringName(suffix_variant.AsString());
			if (animations.Contains(suffix))
			{
				return new StringName(reanim_name + "_" + suffix.ToString());
			}
		}
		return "";
	}

	/// <summary>
	/// 全部可用动作的完整动画名（给调试面板 / 动画预览用）
	/// </summary>
	public Godot.Collections.Array<StringName> get_animation_full_names()
	{
		var names = new Godot.Collections.Array<StringName> {  };
		foreach (StringName suffix in animations)
		{
			names.Add(new StringName(reanim_name + "_" + suffix.ToString()));
		}
		return names;
	}

	public bool is_mushroom()
	{
		return flags.ContainsKey("is_mushroom") && flags["is_mushroom"].AsBool();
	}

	public bool is_aquatic()
	{
		return flags.ContainsKey("is_aquatic") && flags["is_aquatic"].AsBool();
	}

	/// <summary>
	/// 只能出现在坚果保龄球传送带上的植物（坚果 / 爆炸坚果 / 巨型坚果）：
	/// 原版这几张卡没有 `SEED_*` 的普通解锁位，选卡界面 / 卡槽不该出现
	/// </summary>
	public bool is_bowling_only()
	{
		return flags.ContainsKey("bowling_only") && flags["bowling_only"].AsBool();
	}

	/// <summary>
	/// 只在禅境花园里出现的植物（幼苗 `pvz:sprout`）：原版 `SEED_SPROUT` 排在
	/// `NUM_SEEDS_IN_CHOOSER` 之外，没有种子包，选卡界面 / 卡槽 / 图鉴都不该收它
	/// </summary>
	public bool is_garden_only()
	{
		return flags.ContainsKey("garden_only") && flags["garden_only"].AsBool();
	}

	public GodotDictionary get_stats()
	{
		return new GodotDictionary
		{
			{ (Variant)"id", (Variant)id.ToString() },
			{ (Variant)"name", (Variant)display_name },
			{ (Variant)"sun", (Variant)sun_cost },
			{ (Variant)"refresh", (Variant)refresh_seconds },
			{ (Variant)"subclass", (Variant)subclass.ToString() },
			{ (Variant)"animations", (Variant)animations.Count },
		};
	}
}
