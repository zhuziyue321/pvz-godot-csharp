using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 我是僵尸（I, Zombie）解谜关：植物纸板盘 / 5 颗脑子 / 放僵尸吃脑 / 一轮吃完判胜 / 无尽换轮。
///
/// 这一整套（含原版 `Challenge::IZombieInitLevel()` / `CanPlantAt()` / `IZombiePlantDropRemainingSun()`）
/// 只有益智关会走到，所以按项目规范整体搬成一个模式节点：`battle_screen` 只留
/// `run_izombie_battle()` 一行转发，`battle_manager` 不再认识「我是僵尸」的摆放规则，
/// `plant` 也不再带纸板剪影字段。
///
/// 植物盘条目（`BattleLevel.izombie_layout` / `get_izombie_layout()`）：
///   · 定点：`{"plant": &amp;"pvz:sunflower", "col": 3, "row": 2}`；
///   · 随机：`{"plant": &amp;"pvz:peashooter", "count": 6, "row": 3}`（`row` 省略 = 任意行）；
///   · `"right_only": true`：坚果 / 火炬树桩之类只落最右 3 列（原版 `IZombiePlacePlants()`）。
///
/// 原版每关植物总数刚好铺满 `植物列 × 5` 格；这里多退少补：少了用豌豆补，多了丢弃并告警。
///
/// 移植自 `src/battle/izombie/izombie_director.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class IzombieDirector : BattleMode
{
	public static readonly StringName DEFAULT_FILLER = "pvz:peashooter";

	/// <summary>
	/// 坚果 / 火炬树桩的活动范围（原版 `IZombiePlacePlants()` 的 `aColumns - 3` 起）
	/// </summary>
	public const int RIGHT_ONLY_COLUMNS = 3;

	/// <summary>
	/// 纸板剪影的棕褐色（原版 `IZombieDrawPlant()` 的四层剪影，这里用 `modulate` 近似）
	/// </summary>
	public static readonly Color PAPER_TINT = new Color(0.88f, 0.74f, 0.56f, 1.0f);

	/// <summary>
	/// 向日葵每掉 40 血掉一颗阳光（原版 `IZombiePlantDropRemainingSun()`）
	/// </summary>
	public const int SUN_PER_HEALTH = 40;

	/// <summary>
	/// 死局判定：没僵尸 + 买不起最便宜的卡，持续这么久就按「僵尸进屋」判负
	/// </summary>
	public const float STUCK_SECONDS = 4.0f;

	/// <summary>
	/// 无尽换轮的停顿（原版 `mNextSurvivalStageCounter = 500` 的一半，留 1 秒看得清）
	/// </summary>
	public const float ROUND_GAP_SECONDS = 1.0f;

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 纸板植物：实例 id → true（伤害 / 死亡回调只认这些）
	/// </summary>
	private GodotDictionary _paper = new GodotDictionary {  };

	public bool setup(BattleManager battle_manager, Node host_node, BattleLevel level_def)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:34");
	}

	public override void _ExitTree()
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:46");
	}

	#region 整关流程

	/// <summary>
	/// 摆盘 → 放 5 颗脑子 → 玩家放僵尸吃脑 → 普通关吃完判胜 / 无尽关换轮
	///
	/// 原版解谜没有波次、没有小推车：僵尸走进房子不判负，只从场上消失（见
	/// `BattleManager._on_zombie_reached_house()`），输只有一种可能——阳光花光且一只僵尸都放不出。
	/// </summary>
	public void run_battle(bool endless = false)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:56");
	}

	/// <summary>
	/// 等这一轮 5 颗脑子吃完；输 / 退出也立刻返回，别把流程挂死
	///
	/// 死局兜底：场上没有僵尸、阳光又买不起最便宜的一张卡，且持续 [constant STUCK_SECONDS]
	/// （留时间捡场上已经掉的太阳），按「僵尸进屋」判负。原版解谜也是这样收场。
	/// </summary>
	public void _wait_round()
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:85");
	}

	/// <summary>
	/// 死局：没有活僵尸，阳光又买不起卡槽里最便宜的一张
	/// </summary>
	public bool _is_stuck()
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:105");
	}

	#endregion

	#region 轮次

	/// <summary>
	/// 开一轮：清场 → 摆植物盘 → 五行各放一颗脑子
	/// </summary>
	public bool start_round(int stage = 0)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:126");
	}

	/// <summary>
	/// 这一轮是否吃完（脑子全没了）
	/// </summary>
	public bool is_round_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:140");
	}

	/// <summary>
	/// 换轮清场（原版 `PuzzleNextStageClear()`）：不算击杀、不掉战利品
	/// </summary>
	public void clear_field()
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:145");
	}

	#endregion

	#region 放僵尸

	/// <summary>
	/// 这一点能不能放这张僵尸卡（空串 = 能）
	///
	/// 原版 `Challenge::CanPlantAt()` 的我是僵尸分支：
	///   · 蹦极只能投到植物区（`col &lt; aColumns`），用来偷植物；
	///   · 其余僵尸只能放在红线右侧（`col &gt;= aColumns`），可以叠在别的僵尸身上。
	/// </summary>
	public string reject_reason(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:167");
	}

	/// <summary>
	/// 放一只僵尸（成功返回实体，已扣阳光 / 进冷却）
	/// </summary>
	public Zombie place_card(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:200");
	}

	/// <summary>
	/// 我是僵尸的僵尸口径（原版 `ZombieInitialize()` 的几个分叉 + 接脑子）
	/// </summary>
	public void _apply_zombie_rules(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:237");
	}

	#endregion

	#region 植物盘

	public void _place_layout(Godot.Collections.Array<GodotDictionary> layout)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:250");
	}

	public bool _is_valid_cell(StringName plant_id, int col, int row, int columns, int rows)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:294");
	}

	public Vector2I _pick_free_cell(GodotDictionary occupied, int columns, int rows, int row, bool right_only)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:300");
	}

	/// <summary>
	/// 摆一株「纸板植物」：原版 `IZombieDrawPlant()` 的棕褐剪影，不产阳光
	/// </summary>
	public Plant _spawn_paper_plant(StringName plant_id, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:320");
	}

	#endregion

	#region 纸板植物掉阳光

	/// <summary>
	/// 向日葵每掉 40 血掉一颗阳光（原版 `Zombie::EatPlant()` 的 `IZombiePlantDropRemainingSun()`）
	/// </summary>
	public void _on_plant_damaged(GodotDictionary damage)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:334");
	}

	/// <summary>
	/// 向日葵被吃死时掉剩余阳光（原版 `Die()` 里啃到死那一档 = 1 颗）
	/// </summary>
	public void _on_paper_plant_died(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:352");
	}

	/// <summary>
	/// 由 `ZombieEatComponent` 调；位置 / 面值口径同植物产阳光（60x60 框左上角 → 根节点中心）
	/// </summary>
	public void drop_plant_sun(Plant plant, int count = 1)
	{
		throw new NotImplementedException("TODO 移植 src/battle/izombie/izombie_director.gd:362");
	}

	#endregion
}
