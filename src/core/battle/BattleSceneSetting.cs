using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一个战斗场景（关卡环境）的数据：地形 / 行数 / 昼夜 / 雾 / 天降阳光 / 底图。
///
/// 登记在 `battle_scene` 注册表里（见 `BattleScenes` 与 `CoreBattleContent`），
/// 关卡只记场景 id（`pvz:front_day` …），具体「几行、哪几行是水、掉不掉阳光」
/// 一律由这里的字段给出 —— 业务代码不要按关卡号硬编码这些。
///
/// 地形口径照原版 `Board::StageHasPool()` / `StageHasRoof()` / `StageHas6Rows()`：
///   前院 5 行全草地；后院（泳池）6 行，第 3、4 行是水道；屋顶 5 行斜面。
///
/// 与 Dream `SceneSettingBase` 的差别：那边是带 `@export` 的 `Resource` 脚本类；
/// 本项目内容一律进注册表（类 Forge 口径），所以这里是纯数据对象，
/// 由 `BattleScenes` 建好并登记，模组登记自己的场景同样只是 `new()` 一份填字段。
///
/// 移植自 `src/core/battle/battle_scene_setting.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleSceneSetting : RefCounted
{
	/// <summary>
	/// 主场景槽位（原版三种「草坪几何」；具体格子由地图数据给，这里只用于判定水生 / 花盆 / 坡度）
	/// </summary>
	public enum Stage
	{
		FRONT,
		POOL,
		ROOF,
	}

	/// <summary>
	/// 单行地形
	/// </summary>
	public enum Terrain
	{
		LAND,
		POOL,
		ROOF,
	}

	/// <summary>
	/// 注册表 key（`pvz:front_day` 这类，由 `BattleScenes` 填）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 显示名（日志 / 提示用，如「前院·白天」）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 主场景槽位
	/// </summary>
	public Stage stage = Stage.FRONT;

	/// <summary>
	/// 逐行地形：数组长度就是行数（前院 / 屋顶 5，后院 6）
	/// </summary>
	public Godot.Collections.Array<Terrain> row_terrain = new Godot.Collections.Array<Terrain> {  };

	/// <summary>
	/// 是否白天（false = 夜晚：蘑菇不睡觉、咖啡豆不推荐）
	/// </summary>
	public bool is_day = true;

	/// <summary>
	/// 是否有浓雾
	/// </summary>
	public bool is_fog = false;

	/// <summary>
	/// 是否天降阳光（夜晚关为 false，阳光靠阳光菇）
	/// </summary>
	public bool is_day_sun = true;

	/// <summary>
	/// 本场地有没有小推车（屋顶由商店购买决定：没买屋顶清洁车时整个屋顶关一辆都不摆）
	/// </summary>
	public bool has_lawn_mower = true;

	/// <summary>
	/// 草坪右沿有没有那 6 丛灌木（原版 `Board::InitBushes()` 只认 `BACKGROUND_1_DAY / 2_NIGHT /
	/// 3_POOL / 4_FOG` 这四张底图；屋顶 5、僵王 6boss、水族馆都没有）。
	/// 设置页的「宽屏额外元素」开关也只对这几张图有意义。
	/// </summary>
	public bool has_lawn_bushes = false;

	/// <summary>
	/// 底图（`res://` 绝对路径；原版 background1~5）
	/// </summary>
	public string background_path = "";

	/// <summary>
	/// 地图场景（`res://src/battle/maps/*.tscn`）：**一个地图一个场景**，根节点 `BattleMap`
	/// </summary>
	public string map_scene = "";

	/// <summary>
	/// 背景音乐（`res://` 绝对路径；pak 里只有音效、没有原版曲子时留空）
	/// </summary>
	public string bgm_path = "";

	/// <summary>
	/// 整张底图的染色（月夜屋顶这类没有专属底图的场景用；白 = 不染）
	/// </summary>
	public Color color_tint = Colors.White;

	/// <summary>
	/// 行数（= `row_terrain` 长度；没填地形时按槽位给默认 5 / 6）
	/// </summary>
	public int get_rows()
	{
		if (row_terrain.Count > 0)
			return row_terrain.Count;
		return stage == Stage.POOL ? 6 : 5;
	}

	/// <summary>
	/// 格子高（原版 `GridToPixelY()` 的步长：前院 100，6 行场景 / 屋顶 85）
	/// </summary>
	public float get_cell_height()
	{
		return stage == Stage.FRONT ? 100.0f : 85.0f;
	}

	/// <summary>
	/// 水道行号（`row_terrain` 里 `POOL` 的行；没有水返回空数组）
	/// </summary>
	public Godot.Collections.Array<int> get_pool_rows()
	{
		var rows = new Godot.Collections.Array<int>();
		for (int row = 0; row < get_rows(); row++)
		{
			if (get_terrain(row) == Terrain.POOL)
				rows.Add(row);
		}
		return rows;
	}

	/// <summary>
	/// 某一行地形；越界按草地算
	/// </summary>
	public Terrain get_terrain(int row)
	{
		if (row < 0 || row >= row_terrain.Count)
			return stage == Stage.POOL ? Terrain.POOL : Terrain.LAND;
		return row_terrain[row];
	}

	/// <summary>
	/// 这一行是不是水道（原版 `Plant::IsAquatic()` 的落位判据）
	/// </summary>
	public bool is_aquatic_row(int row)
	{
		return get_terrain(row) == Terrain.POOL;
	}

	/// <summary>
	/// 是否泳池场地（原版 `Board::StageHasPool()`）
	/// </summary>
	public bool is_pool_stage()
	{
		return stage == Stage.POOL;
	}

	/// <summary>
	/// 是否屋顶场地（原版 `Board::StageHasRoof()`）：斜面、要花盆、地刺不可用
	/// </summary>
	public bool is_roof_stage()
	{
		return stage == Stage.ROOF;
	}

	/// <summary>
	/// 是否夜晚（原版 `Board::StageIsNight()`）
	/// </summary>
	public bool is_night()
	{
		return !is_day;
	}

	/// <summary>
	/// 种植是否必须垫花盆
	/// </summary>
	public bool needs_flower_pot()
	{
		return is_roof_stage();
	}

	/// <summary>
	/// 数据是否可用（登记前自检；缺 id / 名字 / 底图 / 地图场景都算坏数据）
	/// </summary>
	public bool is_valid()
	{
		return id != ""
			&& !string.IsNullOrEmpty(display_name)
			&& !string.IsNullOrEmpty(background_path)
			&& !string.IsNullOrEmpty(map_scene);
	}
}
