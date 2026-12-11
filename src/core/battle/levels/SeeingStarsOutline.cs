using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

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
	public const int GHOST_Z_OFFSET = RenderLayers.ROW_GHOST;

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

	/// <summary>
	/// 虚影建过没有（`setup()` 可能在进树前调，真正的建在 `_Ready()` 里补，别建两遍）
	/// </summary>
	private bool _built = false;

	private float _refresh_left = 0.0f;

	/// <summary>
	/// 装配：一次给齐格子、植物 id、达标判定（**调用方负责 `add_child()`**）
	///
	/// [param cells] 轮廓点；越界的格子直接丢掉（不猜，宁可少画一格）。
	/// [param is_filled] `func(cell: Vector2i) -&gt; bool`，true = 这一格已经种好了、虚影该收。
	/// </summary>
	public void setup(BattleManager manager, Godot.Collections.Array<Vector2I> cells, StringName plant_id, Callable is_filled)
	{
				_manager = manager;
		_cells = cells.Duplicate();
		_plant_id = plant_id;
		_is_filled = is_filled;
		// 建虚影得等本层进树：定格姿势走 `AnimationPlayer`，离树的播放器不推进也不套用首帧，
		// 贴图全是空的 —— 画面上一棵虚影都看不到。调用方照文档先 `setup()` 再 `add_child()`，
		// 所以进树前只会走到 `_Ready()` 那一趟（见 `_build_ghosts()`）。
		if (IsInsideTree())
			_build_ghosts();
	}

	public override void _Ready()
	{
				if (!_built)
			_build_ghosts();
		_refresh();
	}

	public override void _Process(double delta)
	{
				_refresh_left -= (float)delta;
		if (_refresh_left > 0.0f)
			return;
		_refresh_left = REFRESH_STEP;
		_refresh();
	}

	/// <summary>
	/// 按格子建虚影：位置照植物的落点（`BattleMap.get_plant_anchor()`），层级按行
	///
	/// **每棵都要 `play_static()` 定格到待机首帧**（原版 `Plant::DrawSeedType()` 画的是
	/// `ReanimatorCache` 烘好的静态图）：R2GA 场景里 `Sprite2D` 的贴图是动画轨道写的，
	/// 没播过动画时六个部件全是「可见但没贴图」，画面上一棵虚影都没有。
	/// </summary>
	public void _build_ghosts()
	{
				if (_built)
			return;
		if (_manager == null || _manager.get_map() == null)
			return;
		_built = true;
		_ghosts.Clear();
		var map = _manager.get_map();
		int rows = _manager.get_row_count();
		foreach (Vector2I cell in _cells)
		{
			if (cell.X < 0 || cell.X >= BattleManager.PLANT_COLUMNS || cell.Y < 0 || cell.Y >= rows)
			{
				Log.Warn($"观星：轮廓点越界，已跳过 {cell}");
				continue;
			}
			var ghost = PlantRegistry.create_animator(ModLoader.Instance.registries, _plant_id);
			if (ghost == null)
				continue;
			ghost.Name = $"StarGhost_{cell.Y}_{cell.X}";
			ghost.Position = map.get_plant_anchor(cell.X, cell.Y);
			ghost.ZIndex = RenderLayers.row(cell.Y, GHOST_Z_OFFSET);
			var tint = ghost.Modulate;
			tint.A = GHOST_ALPHA;
			ghost.Modulate = tint;
			AddChild(ghost);
			StringName pose = ghost.definition != null ? ghost.definition.get_animation_name(PlantDef.ROLE_IDLE) : "";
			if (pose == "" || !ghost.play_static(pose))
			{
				Log.Warn($"观星：{_plant_id} 没有待机动画，{cell} 的虚影建不起来");
				ghost.QueueFree();
				continue;
			}
			_ghosts.Add(ghost);
		}
	}

	/// <summary>
	/// 重算每个虚影显不显示（有植物站在这一格 = 收起来）
	/// </summary>
	public void _refresh()
	{
				if (_manager == null)
			return;
		int count = Mathf.Min(_ghosts.Count, _cells.Count);
		for (int index = 0; index < count; index++)
		{
			var ghost = _ghosts[index];
			if (ghost == null || !GodotObject.IsInstanceValid(ghost))
				continue;
			ghost.Visible = !_is_cell_occupied(_cells[index]);
		}
	}

	/// <summary>
	/// 这一格现在有没有植物（任意一株；原版判的是「这一格有没有东西站着」）
	/// </summary>
	public bool _is_cell_occupied(Vector2I cell)
	{
				if (_manager == null)
			return false;
		// 关卡传进来的判定优先（贴纸 / 特殊格子由关卡自己认），再看这一格有没有植物站着
		if (_is_filled.Method != "" || _is_filled.Delegate != null)
		{
			if (_is_filled.Call(cell).AsBool())
				return true;
		}
		return _manager.get_plants_at(cell.Y, cell.X).Count > 0;
	}
}
