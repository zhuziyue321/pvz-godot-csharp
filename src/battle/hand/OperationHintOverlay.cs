using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 手持物的「可操作位置」提示：在每一格上画四个绿色 L 形角，围成一个会呼吸的方框。
///
/// 只在手持 [HeldItem] 且设置里打开「操作提示」（`GameplaySettings.is_operation_hint()`）时出现。
/// 拿 / 放自己订阅 `HandSystem.item_taken` / `item_cleared`，宿主不用在每个入口喊一遍。
/// 哪些格子画框由 [member HeldItem.hint_filter] 决定（留空 = 不画）：
///   · 植物卡 → `BattleManager.get_place_reject_reason()` 为空（坚果保龄球关走
///     `get_bowling_launch_reject_reason()`，此时能点的是一整行，框就落在前三列）；
///   · 铲子   → 这一格有植物。
/// 判定直接复用点击时的只读校验，所以「框在的地方点了真能操作」，提示和结果不会打架。
///
/// 层级：挂 `BattleMap.get_terrain()`（地形层）的末尾 —— 压在泳池水面上，但让给
/// `Lawn` 里的植物 / 僵尸 / 小推车（框线画在格子边缘，被叶片盖住一点也不影响判断）。
/// 坐标 = 原版 800x600 棋盘坐标，与 `BattleMap.get_cell_rect()` 同一套。
///
/// 呼吸：`_phase` 累加秒数，方框按 `1 + PULSE_SCALE * sin()` 以格子中心缩放，
/// 一个周期「扩大 → 缩小」一次。可操作格子每 `REFRESH_INTERVAL` 秒重算一次
/// （铲子关里植物被吃掉、太阳变化都会让结果变），不必每帧跑 54 次判定。
///
/// 移植自 `src/battle/hand/operation_hint_overlay.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class OperationHintOverlay : Node2D
{
	/// <summary>
	/// 框线颜色（亮绿，压在草坪上仍看得清）
	/// </summary>
	public static readonly Color HINT_COLOR = new Color(0.35f, 0.95f, 0.3f, 0.95f);

	/// <summary>
	/// 线宽（棋盘 800x600 口径；草坪上要够厚才看得清）
	/// </summary>
	public const float LINE_WIDTH = 5.0f;

	/// <summary>
	/// 每个角的边长
	/// </summary>
	public const float CORNER_LENGTH = 20.0f;

	/// <summary>
	/// 框相对格子矩形的内缩（不压到相邻格）
	/// </summary>
	public const float INSET = 5.0f;

	/// <summary>
	/// 呼吸幅度（± 比例）与周期（秒）
	/// </summary>
	public const float PULSE_SCALE = 0.06f;

	public const float PULSE_PERIOD = 1.4f;

	/// <summary>
	/// 重算可操作格子的间隔（秒）
	/// </summary>
	public const float REFRESH_INTERVAL = 0.2f;

	/// <summary>
	/// 本场战斗的管理器（问它格子能不能操作）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 手持物系统（订阅拿 / 放；任何手持物进来都按它自己的 `hint_filter` 画）
	/// </summary>
	private HandSystem _hand = null;

	/// <summary>
	/// 本关地图（格子几何直接问它）
	/// </summary>
	private BattleMap _map = null;

	/// <summary>
	/// 当前手持物（null = 收起）
	/// </summary>
	private HeldItem _item = null;

	/// <summary>
	/// 要画框的格子（`Vector2i(col, row)`）
	/// </summary>
	private Godot.Collections.Array<Vector2I> _cells = new Godot.Collections.Array<Vector2I> {  };

	/// <summary>
	/// 呼吸相位（秒）
	/// </summary>
	private float _phase = 0.0f;

	/// <summary>
	/// 距下次重算格子的秒数
	/// </summary>
	private float _refresh_accum = 0.0f;

	/// <summary>
	/// 装配：接上管理器与手持物系统（要求管理器的地图已就绪）；失败返回 false（已打日志）
	/// </summary>
	public bool setup(BattleManager manager, HandSystem hand)
	{
		if (manager == null || manager.get_map() == null)
		{
			Log.Error("操作提示：管理器或地图为空，提示不可用");
			return false;
		}
		if (hand == null)
		{
			Log.Error("操作提示：手持物系统为空，提示不可用");
			return false;
		}
		_manager = manager;
		_hand = hand;
		_map = manager.get_map();
		// 世界层里 `z_index` 优先于树序：不设就排在所有行实体（10~296）下面，格子提示会被植物 / 僵尸盖住
		ZIndex = RenderLayers.WORLD_SELECT;
		// 订阅拿 / 放：宿主（含模组）建的任何 `HeldItem` 都自动纳入，不用每个入口再喊一遍
		_hand.item_taken += _on_item_taken;
		_hand.item_cleared += _on_item_cleared;
		Visible = false;
		SetProcess(false);
		return true;
	}

	/// <summary>
	/// 换成某件手持物（`null` 等于收起）；没有 `hint_filter` 的东西不画
	/// </summary>
	public void show_for(HeldItem item)
	{
		_item = item;
		_phase = 0.0f;
		_refresh_accum = 0.0f;
		_refresh_cells();
		SetProcess(item != null);
		_apply_visibility();
	}

	/// <summary>
	/// 收起提示（放下手持物 / 换手 / 离开战斗）
	/// </summary>
	public void clear()
	{
		_item = null;
		_cells.Clear();
		Visible = false;
		SetProcess(false);
	}

	/// <summary>
	/// 现在是不是真的画着框（测试 / 探针用）
	/// </summary>
	public bool is_showing()
	{
		return Visible && _cells.Count != 0;
	}

	public void _on_item_taken(HeldItem item)
	{
		show_for(item);
	}

	public void _on_item_cleared(HeldItem _previous)
	{
		clear();
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		if (_item == null)
		{
			return;
		}
		// 设置关掉时立刻收框；再打开会从当前手持物继续画（不必重新拿起）
		if (!GameplaySettings.Instance.is_operation_hint())
		{
			Visible = false;
			return;
		}
		_phase += dt;
		_refresh_accum += dt;
		if (_refresh_accum >= REFRESH_INTERVAL)
		{
			_refresh_accum = 0.0f;
			_refresh_cells();
		}
		_apply_visibility();
		if (Visible)
		{
			QueueRedraw();
		}
	}

	/// <summary>
	/// 每个 L 角都画成「缺口框」：两条边在格角处相接，另外两端各留一段空
	/// </summary>
	public override void _Draw()
	{
		if (_map == null)
		{
			return;
		}
		float pulse = 1.0f + PULSE_SCALE * Mathf.Sin(_phase * Mathf.Tau / PULSE_PERIOD);
		foreach (Vector2I cell in _cells)
		{
			_draw_cell_frame(_map.get_cell_rect(cell.X, cell.Y), pulse);
		}
	}

	/// <summary>
	/// 一格：内缩 + 呼吸缩放后画四个 L 角
	/// </summary>
	public void _draw_cell_frame(Rect2 cell_rect, float pulse)
	{
		Rect2 inner = cell_rect.Grow(-INSET);
		Vector2 center = inner.GetCenter();
		Vector2 half = inner.Size * 0.5f * pulse;
		float x0 = center.X - half.X;
		float x1 = center.X + half.X;
		float y0 = center.Y - half.Y;
		float y1 = center.Y + half.Y;
		// 角不能长过半格，屋顶 / 窄格上也不会连成一整条边
		float arm = Mathf.Min(CORNER_LENGTH, Mathf.Min(half.X, half.Y) * 0.9f);
		_draw_corner(new Vector2(x0, y0 + arm), new Vector2(x0, y0), new Vector2(x0 + arm, y0));
		_draw_corner(new Vector2(x1 - arm, y0), new Vector2(x1, y0), new Vector2(x1, y0 + arm));
		_draw_corner(new Vector2(x1, y1 - arm), new Vector2(x1, y1), new Vector2(x1 - arm, y1));
		_draw_corner(new Vector2(x0 + arm, y1), new Vector2(x0, y1), new Vector2(x0, y1 - arm));
	}

	public void _draw_corner(Vector2 a, Vector2 corner, Vector2 b)
	{
		DrawPolyline(new Vector2[] { a, corner, b }, HINT_COLOR, LINE_WIDTH, true);
	}

	/// <summary>
	/// 按当前手持物 / 设置决定显不显示（格子为空时也不显示）
	/// </summary>
	public void _apply_visibility()
	{
		Visible = _cells.Count != 0 && GameplaySettings.Instance.is_operation_hint();
	}

	/// <summary>
	/// 重算可操作格子：逐格问手持物自己的判定（只读，不改任何战斗状态）
	/// </summary>
	public void _refresh_cells()
	{
		_cells.Clear();
		if (_item == null || _map == null || !_callable_valid(_item.hint_filter))
		{
			return;
		}
		for (int row = 0; row < _map.rows; row++)
		{
			for (int col = 0; col < BattleMap.COLUMNS; col++)
			{
				var cell = new Vector2I(col, row);
				if (_item.hint_filter.Call(cell).AsBool())
				{
					_cells.Add(cell);
				}
			}
		}
	}

	/// <summary>
	/// 对应 GDScript 的 `callable.is_valid()`：4.7 的 C# `Callable` 没有 `IsValid()`，
	/// 只有 `Target` / `Method` / `Delegate`，绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`
	/// （与 `Bullet` / `SeedBank` / `Zombie` / `TodParticle` 里同名私有方法同一写法）
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Delegate != null || callable.Target != null;
	}
}
