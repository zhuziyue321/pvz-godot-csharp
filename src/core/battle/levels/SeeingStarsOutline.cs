using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 「观星」的星星轮廓虚影层（原版 `Challenge::DrawArtChallenge()`）：
/// 给每个还没种上目标植物的轮廓点摆一棵**半透明、不动的植物虚影**，标出「这里要种它」。
///
/// 只画、不判（「算不算达标」由关卡脚本的判定函数回答，见 `minigame_07_seeing_stars.gd`），
/// 与 Dream 的 `CellStarOverlay` 同分工：一层只认「格子 + 植物 id + 达标判定」三样输入，
/// 换图案 / 换植物不用改这里。
///
/// 原版是每帧 `Plant::DrawSeedType(SEED_STARFRUIT, x, y, 100)` —— 白色半透明（alpha 100/255），
/// 画的是这株植物的**静态姿势**，有植物站在那一格了就先不画。本类照抄这三条：
///   · 虚影 = 该植物的待机动画定格（`PlantAnimator.setup()` 自带，与卡面同一份）；
///   · alpha 0.39 左右（100/255）；
///   · 格子被占（任意一株，不分层）就藏起来。
///
/// 增删都由本类自己来：退出场景树时把虚影一起带走，宿主不必记着清。
///
/// 移植自 `src/core/battle/levels/seeing_stars_outline.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SeeingStarsOutline : Node2D
{
	/// <summary>
	/// 虚影透明度（原版 `DrawSeedType(..., 255, 255, 255, 100)` 的 alpha）
	/// </summary>
	public const float GHOST_ALPHA = (100.0f / 255.0f);

	/// <summary>
	/// 虚影画的层级：比小推车 / 墓碑高一层、比植物（+10）低一层，压在草皮上
	/// </summary>
	public const int GHOST_Z_OFFSET = 2;

	/// <summary>
	/// 多久重算一次「这一格有没有植物」（秒）：虚影只是个提示，0.1 秒的延迟看不出来
	/// </summary>
	public const float REFRESH_STEP = 0.1f;

	/// <summary>
	/// 本层要标的格子（`Vector2i(x = 列, y = 行)`，与 `BattleMap.get_cell_at()` 同序）
	/// </summary>
	private Godot.Collections.Array<Vector2I> _cells = new Godot.Collections.Array<Vector2I> {  };

	/// <summary>
	/// 目标植物 id（虚影画的就是它）
	/// </summary>
	private StringName _plant_id = "";

	/// <summary>
	/// 这一格算不算已经被目标植物占上的判定（由关卡脚本传进来）
	/// </summary>
	private Callable _is_filled = default;

	/// <summary>
	/// 战斗管理器（取地图落点 / 查格子占用）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 每个格子对应的虚影节点（与 `_cells` 同序）
	/// </summary>
	private Godot.Collections.Array<PlantAnimator> _ghosts = new Godot.Collections.Array<PlantAnimator> {  };

	private float _refresh_left = 0.0f;

	/// <summary>
	/// 装配：一次给齐格子、植物 id、达标判定（**调用方负责 `add_child()`**）
	///
	/// [param cells] 轮廓点；越界的格子直接丢掉（不猜，宁可少画一格）。
	/// [param is_filled] `func(cell: Vector2i) -&gt; bool`，true = 这一格已经种好了、虚影该收。
	/// </summary>
	public void setup(BattleManager manager, Godot.Collections.Array<Vector2I> cells, StringName plant_id, Callable is_filled)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/seeing_stars_outline.gd:42");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/seeing_stars_outline.gd:51");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/seeing_stars_outline.gd:55");
	}

	/// <summary>
	/// 按格子建虚影：位置照植物的落点（`BattleMap.get_plant_anchor()`），层级按行
	/// </summary>
	public void _build_ghosts()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/seeing_stars_outline.gd:64");
	}

	/// <summary>
	/// 重算每个虚影显不显示（有植物站在这一格 = 收起来）
	/// </summary>
	public void _refresh()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/seeing_stars_outline.gd:86");
	}

	/// <summary>
	/// 这一格现在有没有植物（任意一株；原版判的是「这一格有没有东西站着」）
	/// </summary>
	public bool _is_cell_occupied(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/seeing_stars_outline.gd:97");
	}
}
