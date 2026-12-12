using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 本体的六个战斗场景 + `battle_scene` 注册表的登记 / 取用。
///
/// 六个场景就是原版 `BackgroundType` 里会被冒险模式用到的那几套环境
/// （白天前院 / 夜晚前院 / 后院泳池 / 后院浓雾 / 屋顶 / 月夜屋顶）。
///
/// 拆成两半看：
///   · **数据**（本文件 + `BattleSceneSetting`）：昼夜 / 雾 / 地形 / 掉阳光 / 小推车，
///     进 `battle_scene` 注册表，关卡只记场景 id；
///   · **场景**（`src/battle/maps/*.tscn`，一图一个）：只放四层容器 + 底图纹理，
///     地图逻辑（几何 / 每格地形 / 昼夜 / 泳池 / 雾）全在 `BattleMap` 一个脚本里。
/// 与 Dream「一个场景一个 `.gd` 设置类 + 若干 bg 场景」等价，只是改成注册表登记（类 Forge 口径）。
///
/// 登记时机：`CoreBattleContent.register_all()`，由 `ModLoader.prepare_install()` 在
/// 任何模组 `on_load()` 之前调用 —— 所以模组在自己的关卡里可以直接引用 `pvz:front_day`。
///
/// 取用：`BattleScenes.find(ModLoader.registries, BattleScenes.ROOF)`
/// （本类刻意不引用 `ModLoader`，避免与 autoload 形成脚本环）。
///
/// 移植自 `src/core/battle/battle_scenes.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleScenes : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "battle_scene";

	#region 核心场景 id

	public static readonly StringName FRONT_DAY = "pvz:front_day";

	public static readonly StringName FRONT_NIGHT = "pvz:front_night";

	public static readonly StringName BACKYARD = "pvz:backyard";

	public static readonly StringName FOG = "pvz:fog";

	public static readonly StringName ROOF = "pvz:roof";

	public static readonly StringName MOON_ROOF = "pvz:moon_roof";

	/// <summary>
	/// 最终 boss（5-10）：夜屋顶 + `background6boss`，几何与屋顶逐格相同
	/// </summary>
	public static readonly StringName BOSS = "pvz:boss";

	/// <summary>
	/// 僵尸水族馆：不是草坪，整屏就是原版 `IMAGE_AQUARIUM1` 那口鱼缸
	/// </summary>
	public static readonly StringName ZOMBIQUARIUM = "pvz:zombiquarium";

	public static readonly Godot.Collections.Array<StringName> ALL_IDS = new Godot.Collections.Array<StringName>
	{
		FRONT_DAY,
		FRONT_NIGHT,
		BACKYARD,
		FOG,
		ROOF,
		MOON_ROOF,
		BOSS,
		ZOMBIQUARIUM,
	};

	#endregion

	#region 底图（原版 `IMAGE_BACKGROUND1..5`；pak 只读，不自制替代品）

	public const string BG_FRONT_DAY = "res://pak/images/background1.jpg";

	public const string BG_FRONT_NIGHT = "res://pak/images/background2.jpg";

	public const string BG_BACKYARD = "res://pak/images/background3.jpg";

	public const string BG_FOG = "res://pak/images/background4.jpg";

	public const string BG_ROOF = "res://pak/images/background5.jpg";

	/// <summary>
	/// 僵王关专属夜景（原版 `IMAGE_BACKGROUND6BOSS`，带月亮 / 星空）
	/// </summary>
	public const string BG_BOSS = "res://pak/images/background6boss.jpg";

	/// <summary>
	/// 僵尸水族馆（原版 `IMAGE_AQUARIUM1`）
	/// </summary>
	public const string BG_ZOMBIQUARIUM = "res://pak/images/aquarium1.jpg";

	#endregion

	#region 地图场景（一图一个；场景只有四层容器 + 底图，逻辑在 `BattleMap`）

	public const string MAP_FRONT_DAY = "res://src/battle/maps/front_day.tscn";

	public const string MAP_FRONT_NIGHT = "res://src/battle/maps/front_night.tscn";

	public const string MAP_BACKYARD = "res://src/battle/maps/backyard.tscn";

	public const string MAP_FOG = "res://src/battle/maps/fog.tscn";

	public const string MAP_ROOF = "res://src/battle/maps/roof.tscn";

	public const string MAP_MOON_ROOF = "res://src/battle/maps/moon_roof.tscn";

	/// <summary>
	/// 僵王关：同一套屋顶几何，只把底图换成 `background6boss`
	/// </summary>
	public const string MAP_BOSS = "res://src/battle/maps/boss.tscn";

	/// <summary>
	/// 僵尸水族馆：单屏鱼缸底图（800x600），无草坪 / 泳池层
	/// </summary>
	public const string MAP_ZOMBIQUARIUM = "res://src/battle/maps/zombiquarium.tscn";

	#endregion

	/// <summary>
	/// 月夜屋顶没有专属底图（DLC 素材不在仓库），用屋顶底图压暗 + 偏蓝模拟夜色。
	/// 将来 `assets/` 有了 1066x600 的月夜屋顶图，改成那边路径并把 tint 还原成白色即可。
	/// </summary>
	public static readonly Color MOON_ROOF_TINT = new Color(0.55f, 0.62f, 0.85f, 1.0f);

	/// <summary>
	/// 泳池 / 浓雾：6 行，第 3、4 行（下标 2、3）是水道 —— 原版 `map_pool.tres` 的 plant_cell_type。
	/// 常量数组刻意不标 `Array[BattleSceneSetting.Terrain]`：跨类枚举当泛型参数写容易踩类型擦除，
	/// 赋值时由 `BattleSceneSetting.row_terrain.assign()` 收口。
	/// </summary>
	public static readonly GodotArray POOL_ROW_TERRAIN = new GodotArray
	{
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
		(Variant)(int)BattleSceneSetting.Terrain.POOL,
		(Variant)(int)BattleSceneSetting.Terrain.POOL,
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
	};

	/// <summary>
	/// 前院 / 屋顶：5 行同一种地形
	/// </summary>
	public static readonly GodotArray FRONT_ROW_TERRAIN = new GodotArray
	{
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
		(Variant)(int)BattleSceneSetting.Terrain.LAND,
	};

	public static readonly GodotArray ROOF_ROW_TERRAIN = new GodotArray
	{
		(Variant)(int)BattleSceneSetting.Terrain.ROOF,
		(Variant)(int)BattleSceneSetting.Terrain.ROOF,
		(Variant)(int)BattleSceneSetting.Terrain.ROOF,
		(Variant)(int)BattleSceneSetting.Terrain.ROOF,
		(Variant)(int)BattleSceneSetting.Terrain.ROOF,
	};

	#region 登记

	/// <summary>
	/// 把六个核心场景登记进 `battle_scene` 表；返回成功条数
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("BattleScenes：注册表集合不可用，场景登记被跳过");
			return 0;
		}
		registries.define_schema(TABLE, EntrySchema.ForObject<BattleSceneSetting>("battle_scene"));
		var registered = 0;
		foreach (var setting in build_all())
		{
			if (!setting.is_valid())
			{
				Log.Error(string.Format("BattleScenes：场景数据不完整，登记被跳过（id={0}）", setting.id.ToString()));
				continue;
			}
			if (registries.register(TABLE, setting.id, setting))
				registered += 1;
		}
		return registered;
	}

	/// <summary>
	/// 建出六个核心场景（每次调用都是新实例；登记后由注册表持有，不要再改）
	/// </summary>
	public static Godot.Collections.Array<BattleSceneSetting> build_all()
	{
		return new Godot.Collections.Array<BattleSceneSetting>
		{
			_make(FRONT_DAY, "前院·白天", BattleSceneSetting.Stage.FRONT,
				FRONT_ROW_TERRAIN, true, false, true, true, BG_FRONT_DAY, MAP_FRONT_DAY),
			_make(FRONT_NIGHT, "前院·夜晚", BattleSceneSetting.Stage.FRONT,
				FRONT_ROW_TERRAIN, false, false, false, true, BG_FRONT_NIGHT, MAP_FRONT_NIGHT),
			_make(BACKYARD, "后院·泳池", BattleSceneSetting.Stage.POOL,
				POOL_ROW_TERRAIN, true, false, true, true, BG_BACKYARD, MAP_BACKYARD),
			_make(FOG, "后院·浓雾", BattleSceneSetting.Stage.POOL,
				POOL_ROW_TERRAIN, false, true, false, true, BG_FOG, MAP_FOG),
			_make(ROOF, "屋顶·白天", BattleSceneSetting.Stage.ROOF,
				ROOF_ROW_TERRAIN, true, false, true, true, BG_ROOF, MAP_ROOF),
			_make(MOON_ROOF, "月夜屋顶", BattleSceneSetting.Stage.ROOF,
				ROOF_ROW_TERRAIN, false, false, false, true, BG_ROOF, MAP_MOON_ROOF,
				MOON_ROOF_TINT),
			_make(BOSS, "屋顶·僵王", BattleSceneSetting.Stage.ROOF,
				ROOF_ROW_TERRAIN, false, false, false, true, BG_BOSS, MAP_BOSS),
			_make(ZOMBIQUARIUM, "僵尸水族馆", BattleSceneSetting.Stage.FRONT,
				FRONT_ROW_TERRAIN, true, false, false, false, BG_ZOMBIQUARIUM, MAP_ZOMBIQUARIUM),
		};
	}

	/// <summary>
	/// 一条场景数据的构造（字段顺序见 `BattleSceneSetting` 的声明）
	/// </summary>
	public static BattleSceneSetting _make(StringName scene_id, string scene_display_name, BattleSceneSetting.Stage scene_stage, GodotArray row_terrain, bool day, bool fog, bool day_sun, bool lawn_mower, string background, string map_scene, Color tint = default)
	{
		// 契约冻结时 `tint` 的默认值被写成 `default`（全 0），源版是 `Color.WHITE`；
		// 这里把「全 0」当作没传，还原成白色，保证不传 tint 的六个场景与源版一致。
		if (tint == default(Color))
			tint = Colors.White;
		var setting = new BattleSceneSetting();
		setting.id = scene_id;
		setting.display_name = scene_display_name;
		setting.stage = scene_stage;
		setting.row_terrain.Clear();
		foreach (var terrain in row_terrain)
			setting.row_terrain.Add((BattleSceneSetting.Terrain)terrain.AsInt32());
		setting.is_day = day;
		setting.is_fog = fog;
		setting.is_day_sun = day_sun;
		setting.has_lawn_mower = lawn_mower;
		// 灌木丛只长在原版那四张草坪图上（`Board.cpp` 里 `switch (mBackground)` 的
		// `BACKGROUND_1_DAY / 2_NIGHT / 3_POOL / 4_FOG`）；屋顶、僵王、水族馆不建 ——
		// 设置页的开关也就只对这几张地图有意义。模组自定义场景要草就自己把这位置 true。
		setting.has_lawn_bushes = scene_id == FRONT_DAY || scene_id == FRONT_NIGHT
			|| scene_id == BACKYARD || scene_id == FOG;
		setting.background_path = background;
		setting.map_scene = map_scene;
		// BGM 不走这个字段：曲子由 `MusicTracks` + `BattleScreen._battle_music_tune()` 按原版
		// `Music::StartGameMusic()` 的判定挑（见 `docs/模块/音乐.md`），这里留空只为兼容旧场景数据
		setting.bgm_path = "";
		setting.color_tint = tint;
		return setting;
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取场景设置；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static BattleSceneSetting find(ModRegistries registries, Variant scene_id)
	{
		return RegistryAccess.find<BattleSceneSetting>(registries, TABLE, scene_id);
	}

	/// <summary>
	/// 已登记的场景 id（登记顺序）；表不存在返回空数组
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		return RegistryAccess.ids(registries, TABLE);
	}

	#endregion
}
