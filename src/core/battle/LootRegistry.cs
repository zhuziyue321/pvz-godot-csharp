using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// `loot` 注册表：战利品 id → [LootDef]。
///
/// 它回答一个问题：**关卡脚本末尾 `gain(loot)` 里的那个名字，掉出来是什么、点开显示什么**。
/// 与原版 `Zombie::TrySpawnLevelAward()`（`Lawn/Zombie.cpp`）的分支同构：
///   · 冒险首通 → 本关奖励（新植物种子包 / 铁铲 / 年鉴 / 车钥匙 / 玉米卷 / 洒水壶 / 纸条 / 银向日葵）；
///   · 重玩 / 已通关的挑战 → 钱袋（[constant MONEY_BAG]）；
///   · 挑战首通 → 奖杯（[constant TROPHY]），最后一座换成金向日葵（[constant GOLD_SUNFLOWER]）。
/// 选哪一支的口径在 `LootAwards`；本类只管「每一支长什么样」。
///
/// 登记时机与植物 / 僵尸 / 卡片相同：`CoreBattleContent.register_all()`，
/// 且**排在植物登记之后**（种子包类战利品从 `plant` 表批量派生，一株植物一条）。
///
/// 模组加自己的战利品：`ModBase.register(&amp;"loot", "my_loot", loot_def)`，
/// 关卡脚本里写 `complete_loot = "my_loot"` 即可（id 自动带模组命名空间）。
///
/// 移植自 `src/core/battle/loot_registry.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class LootRegistry : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "loot";

	#region 核心战利品 id

	/// <summary>
	/// 奖杯：冒险以外的首通（原版 `COIN_TROPHY`）
	/// </summary>
	public static readonly StringName TROPHY = "pvz:trophy";

	/// <summary>
	/// 钱袋：重玩已通关的关 / 已通关的挑战（原版 `COIN_AWARD_MONEY_BAG`）
	/// </summary>
	public static readonly StringName MONEY_BAG = "pvz:money_bag";

	/// <summary>
	/// 铁铲（冒险 1-4；解锁判定在 `PlayerProfile.is_shovel_unlocked()`）
	/// </summary>
	public static readonly StringName SHOVEL = "pvz:shovel";

	/// <summary>
	/// 大图鉴（冒险 2-4）
	/// </summary>
	public static readonly StringName ALMANAC = "pvz:almanac";

	/// <summary>
	/// 戴夫的车钥匙（冒险 3-4）
	/// </summary>
	public static readonly StringName CAR_KEYS = "pvz:car_keys";

	/// <summary>
	/// 戴夫的玉米卷（冒险 4-4）
	/// </summary>
	public static readonly StringName TACO = "pvz:taco";

	/// <summary>
	/// 禅境花园的洒水壶（冒险 5-4）
	/// </summary>
	public static readonly StringName WATERING_CAN = "pvz:watering_can";

	/// <summary>
	/// 银向日葵奖杯（冒险 5-10 首通，原版 `COIN_AWARD_SILVER_SUNFLOWER`）
	/// </summary>
	public static readonly StringName SILVER_SUNFLOWER = "pvz:silver_sunflower";

	/// <summary>
	/// 金向日葵奖杯（第 48 座奖杯，原版 `COIN_AWARD_GOLD_SUNFLOWER`）
	/// </summary>
	public static readonly StringName GOLD_SUNFLOWER = "pvz:gold_sunflower";

	/// <summary>
	/// 没有专属奖励时的兜底（奖杯）
	/// </summary>
	public static readonly StringName DEFAULT_LOOT = TROPHY;

	#endregion

	#region 贴图 / 音效（pak 只读，路径按原版文件名）

	public const string TROPHY_TEXTURE = "res://pak/images/trophy_hi_res.png";

	/// <summary>
	/// 原版 `IMAGE_TROPHY_HI_RES` 是 2 倍图，`Draw()` 里按 0.5 缩放
	/// </summary>
	public const float TROPHY_SCALE = 0.5f;

	public const string MONEY_BAG_TEXTURE = "res://pak/images/moneybag_hi_res.png";

	public const float MONEY_BAG_SCALE = 0.5f;

	/// <summary>
	/// 原版 `IMAGE_SHOVEL_HI_RES`，同样按 0.5 画（等于 `Shovel.png` 的 1 倍大小）
	/// </summary>
	public const string SHOVEL_TEXTURE = "res://pak/images/Shovel_hi_res.png";

	public const float SHOVEL_SCALE = 0.5f;

	public const string ALMANAC_TEXTURE = "res://pak/images/Almanac.png";

	public const string CAR_KEYS_TEXTURE = "res://pak/images/CarKeys.png";

	public const string TACO_TEXTURE = "res://pak/images/Taco.png";

	public const string WATERING_CAN_TEXTURE = "res://pak/images/WateringCan.png";

	/// <summary>
	/// 纸条在草坪上是小张的（原版 `IMAGE_ZOMBIE_NOTE_SMALL`），颁奖屏才铺大图
	/// </summary>
	public const string NOTE_TEXTURE = "res://pak/images/ZombieNoteSmall.png";

	/// <summary>
	/// `IMAGE_SUNFLOWER_TROPHY` 是两帧横排图（第 0 帧银、第 1 帧金）。
	/// 草坪上掉的那枚按 `Coin::Draw()` 的 `aDrawScale *= 0.6` 画（0.7 是颁奖屏 `AwardScreen`
	/// 自己那支的倍率，别混用：两处差 17%）
	/// </summary>
	public const string SUNFLOWER_TROPHY_TEXTURE = "res://pak/images/Sunflower_trophy.png";

	public const float SUNFLOWER_TROPHY_SCALE = 0.6f;

	public static readonly Rect2 SUNFLOWER_TROPHY_CEL = new Rect2(0.0f, 0.0f, 157.0f, 269.0f);

	/// <summary>
	/// 点开音效：原版 `SOUND_DIAMOND`（钻石）不在 pak 里，奖杯 / 钱袋统一用金币音
	/// </summary>
	public const string SFX_COIN = "res://pak/sounds/coin.ogg";

	public const string SFX_SHOVEL = "res://pak/sounds/shovel.ogg";

	public const string SFX_TAP = "res://pak/sounds/tap2.ogg";

	/// <summary>
	/// 种子包类：原版点开是 `SOUND_SEEDLIFT` + `SOUND_TAP2`
	/// </summary>
	public const string SFX_SEEDLIFT = "res://pak/sounds/seedlift.ogg";

	#endregion

	/// <summary>
	/// 种子包类战利品的 id 后缀（`pvz:sunflower_seed_packet`）：按它从植物 id 反推
	/// </summary>
	public const string SEED_PACKET_SUFFIX = "_seed_packet";

	#region 登记

	/// <summary>
	/// 把内置战利品登记进 `loot` 表；返回成功条数
	///
	/// 必须在 `PlantRegistry.register_into()` 之后调用（种子包类要一株一株派生）。
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("LootRegistry：注册表集合不可用，战利品登记被跳过");
			return 0;
		}
		registries.define_schema(TABLE, EntrySchema.ForObject<LootDef>("loot"));
		var registered = 0;
		foreach (var loot in build_items())
		{
			if (!loot.is_valid())
			{
				Log.Error(string.Format("LootRegistry：战利品数据不完整，登记被跳过（{0}）", loot.id.ToString()));
				continue;
			}
			if (registries.register(TABLE, loot.id, loot))
				registered += 1;
		}
		foreach (var loot in build_seed_packets(registries))
		{
			if (registries.register(TABLE, loot.id, loot))
				registered += 1;
		}
		return registered;
	}

	/// <summary>
	/// 内置的贴图类战利品（奖杯 / 钱袋 / 五件里程碑道具 / 纸条 / 两座向日葵奖杯）
	/// </summary>
	public static Godot.Collections.Array<LootDef> build_items()
	{
		return new Godot.Collections.Array<LootDef>
		{
			_item(TROPHY, "奖杯", TROPHY_TEXTURE, TROPHY_SCALE, SFX_COIN,
				LootDef.Award.TROPHY, 100),
			_item(MONEY_BAG, "钱袋", MONEY_BAG_TEXTURE, MONEY_BAG_SCALE, SFX_COIN,
				LootDef.Award.MONEY_BAG, 25),
			_item(SHOVEL, "铁铲", SHOVEL_TEXTURE, SHOVEL_SCALE, SFX_SHOVEL,
				LootDef.Award.SHOVEL, 0),
			_item(ALMANAC, "郊区年鉴", ALMANAC_TEXTURE, 1.0f, SFX_TAP,
				LootDef.Award.ALMANAC, 0),
			_item(CAR_KEYS, "戴夫的车钥匙", CAR_KEYS_TEXTURE, 1.0f, SFX_TAP,
				LootDef.Award.CAR_KEYS, 0),
			_item(TACO, "戴夫的玉米卷", TACO_TEXTURE, 1.0f, SFX_TAP,
				LootDef.Award.TACO, 0),
			_item(WATERING_CAN, "洒水壶", WATERING_CAN_TEXTURE, 1.0f, SFX_TAP,
				LootDef.Award.WATERING_CAN, 0),
			_note(1, "僵尸纸条 1", SFX_TAP),
			_note(2, "僵尸纸条 2", SFX_TAP),
			_note(3, "僵尸纸条 3", SFX_TAP),
			_note(4, "僵尸纸条 4", SFX_TAP),
			_note(5, "僵尸的最终纸条", SFX_TAP),
			_sunflower(SILVER_SUNFLOWER, "银向日葵奖杯", 0, SFX_COIN,
				LootDef.Award.SILVER_SUNFLOWER, 300),
			_sunflower(GOLD_SUNFLOWER, "金向日葵奖杯", 1, SFX_COIN,
				LootDef.Award.GOLD_SUNFLOWER, 500),
		};
	}

	/// <summary>
	/// 种子包类战利品的 id：`pvz:&lt;植物路径&gt;_seed_packet`（原版 `COIN_FINAL_SEED_PACKET` 的命名口径）
	/// </summary>
	public static StringName seed_packet_id(StringName plant_id)
	{
		// 沿用植物自己的命名空间：模组植物 `example_mod:demo_pea` → `example_mod:demo_pea_seed_packet`
		var entry_id = ModId.parse(plant_id);
		var plant_namespace = entry_id != null ? entry_id.namespace_name : ModId.CORE_NAMESPACE;
		return new StringName(string.Format("{0}:{1}{2}", plant_namespace, _plant_path(plant_id), SEED_PACKET_SUFFIX));
	}

	/// <summary>
	/// 纸条类战利品的 id（1..4 = 大关纸条，5 = 最终纸条）
	/// </summary>
	public static StringName note_id(int index)
	{
		return new StringName(string.Format("{0}:note_{1}", ModId.CORE_NAMESPACE, index));
	}

	/// <summary>
	/// 种子包类战利品：从已登记的植物批量派生（一株植物一条）
	///
	/// 关卡脚本里写 `complete_loot = "sunflower_seed_packet"` 就能命中。
	/// </summary>
	public static Godot.Collections.Array<LootDef> build_seed_packets(ModRegistries registries)
	{
		var out_list = new Godot.Collections.Array<LootDef>();
		foreach (var plant_id in PlantRegistry.get_registered_ids(registries))
		{
			var loot = build_seed_packet(registries, plant_id);
			if (loot != null)
			{
				out_list.Add(loot);
			}
		}
		return out_list;
	}

	/// <summary>
	/// 一株植物对应的一条种子包战利品；植物没登记返回 null
	/// </summary>
	public static LootDef build_seed_packet(ModRegistries registries, StringName plant_id)
	{
		var plant = PlantRegistry.find(registries, plant_id);
		if (plant == null)
		{
			return null;
		}
		var loot = new LootDef();
		loot.kind = LootDef.Kind.SEED_PACKET;
		loot.award = LootDef.Award.SEED_PACKET;
		loot.id = seed_packet_id(plant_id);
		loot.display_name = plant.display_name;
		loot.plant_id = plant_id;
		loot.sound_path = SFX_SEEDLIFT;
		loot.glow = true;
		return loot;
	}

	/// <summary>
	/// 补登记「漏掉的种子包」：模组在 `on_load()` 里加的植物，核心登记那一刻还不在表里，
	/// 由 `ModLoader` 在全部模组装完、冻结之前调一次（已有的种子包一律不动）
	/// </summary>
	public static int refresh(ModRegistries registries)
	{
		if (registries == null)
		{
			return 0;
		}
		var table = registries.get_registry(TABLE);
		if (table == null)
		{
			Log.Error("LootRegistry：`loot` 表不存在，种子包补算被跳过（核心内容没登记？）");
			return 0;
		}
		var added = 0;
		foreach (var plant_id in PlantRegistry.get_registered_ids(registries))
		{
			var loot_id = seed_packet_id(plant_id);
			if (table.has(loot_id))
			{
				continue;
			}
			var loot = build_seed_packet(registries, plant_id);
			if (loot == null || !loot.is_valid())
			{
				continue;
			}
			if (registries.register(TABLE, loot_id, loot))
			{
				added += 1;
			}
		}
		return added;
	}

	/// <summary>
	/// 一条贴图类战利品
	/// </summary>
	public static LootDef _item(StringName loot_id, string loot_name, string texture, float scale_value, string sound, LootDef.Award award, int coins)
	{
		var loot = new LootDef();
		loot.kind = LootDef.Kind.ITEM;
		loot.award = award;
		loot.id = loot_id;
		loot.display_name = loot_name;
		loot.texture_path = texture;
		loot.texture_scale = scale_value;
		loot.sound_path = sound;
		loot.coins = coins;
		loot.glow = true;
		return loot;
	}

	/// <summary>
	/// 一条纸条（贴图一致，编号区分颁奖屏画哪一张）
	/// </summary>
	public static LootDef _note(int index, string loot_name, string sound)
	{
		var loot = _item(note_id(index), loot_name, NOTE_TEXTURE, 1.0f, sound,
			LootDef.Award.NOTE, 0);
		loot.note_index = index;
		return loot;
	}

	/// <summary>
	/// 一座向日葵奖杯（`cel` = 0 银 / 1 金）
	/// </summary>
	public static LootDef _sunflower(StringName loot_id, string loot_name, int cel, string sound, LootDef.Award award, int coins)
	{
		var loot = _item(loot_id, loot_name, SUNFLOWER_TROPHY_TEXTURE,
			SUNFLOWER_TROPHY_SCALE, sound, award, coins);
		loot.texture_region = new Rect2(
			SUNFLOWER_TROPHY_CEL.Position.X + SUNFLOWER_TROPHY_CEL.Size.X * (float)cel, 0.0f,
			SUNFLOWER_TROPHY_CEL.Size.X, SUNFLOWER_TROPHY_CEL.Size.Y);
		return loot;
	}

	/// <summary>
	/// 植物 id 的路径段（`pvz:sunflower` → `sunflower`）
	/// </summary>
	public static string _plant_path(StringName plant_id)
	{
		var text = plant_id.ToString();
		var index = text.Find(":");
		return index >= 0 ? text.Substring(index + 1) : text;
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取战利品；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static LootDef find(ModRegistries registries, Variant loot_id)
	{
		return RegistryAccess.find<LootDef>(registries, TABLE, loot_id);
	}

	/// <summary>
	/// 已登记的战利品 id（登记顺序：先道具、后种子包；表不存在返回空数组）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_ids(ModRegistries registries)
	{
		return RegistryAccess.ids(registries, TABLE);
	}

	#endregion
}
