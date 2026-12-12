using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 手持植物卡时，鼠标所在格子上的半透明「将要种在这里」幽灵（原版 `CursorPreview`）。
///
/// 口径照 `../stabledecompile-master/Lawn/CursorObject.cpp` 的 `CursorPreview`：
///   · 只有这一格能种（`BattleManager.get_place_reject_reason()` 为空）才出现，否则整株隐藏；
///   · 位置 = 那一格的植物锚点（`BattleMap.get_plant_anchor()`），与真正种下的植物是同一个点；
///   · 半透明：原版 `SetColorizeImages(true)` + `Color(255, 255, 255, 100)`，即白 ×100/255 ≈ 0.39；
///   · 姿势是**静态**图（原版 `Plant::DrawSeedType()` 画 `ReanimatorCache` 的缓存图，不播动画），
///     取的是卡面同一条姿势的首帧（`CardDef.thumbnail_animation`，默认 `idle`、土豆地雷 `armed`），
///     所以幽灵和卡面长得一模一样。
///
/// 与跟手预览的分工：跟手那株（`HeldItem.preview_node`，对应原版 `CursorObject`）是不透明的、
/// 跟着鼠标到处走；本节点只画「落在格子上」的那株。原版两个同时存在，这里也一样。
///
/// 层级：挂在草坪层（`Lawn`）下，坐标 = 原版 800x600 棋盘坐标（与植物同一套）；
/// **不设 `z_index`**（保持 0，靠 `Lawn` 里的树序排）：`z_index` 在 Godot 里是跨控件全局
/// 排序的，给到 100 会连带压过 HUD 和暂停面板；本节点所在格必然是空格，
/// 只需和同层地面 / 水面比顺序，不需要压植物。
///
/// 移植自 `src/battle/plant/plant_placement_preview.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantPlacementPreview : Node2D
{
	/// <summary>
	/// 原版 `CursorPreview::Draw()` 的染色：白 + alpha 100/255
	/// </summary>
	public static readonly Color GHOST_TINT = new Color(1.0f, 1.0f, 1.0f, (100.0f / 255.0f));

	/// <summary>
	/// 本场战斗的管理器（问它这一格能不能种）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 本关地图（格子几何直接问它）
	/// </summary>
	private BattleMap _map = null;

	/// <summary>
	/// 「这一格能不能用这张卡」的判定出口（砸罐子 / 保龄球 / 我是僵尸各自由模式节点回答；
	/// 没注入时退回管理器的普通种植判定）
	/// </summary>
	private Callable _reason_provider = default;

	/// <summary>
	/// `show_card()` 临时换的判定出口（免费种子包：`(lane, col) -&gt; String`）。
	/// 有效时优先于 <see cref="_reason_provider"/>；`clear()` 会清掉
	/// </summary>
	private Callable _reason_override = default;

	/// <summary>
	/// 当前预览的卡槽下标（-1 = 没有预览）
	/// </summary>
	private int _card_index = -1;

	/// <summary>
	/// 幽灵的动画实例（定格在 idle 首帧）
	/// </summary>
	private PlantAnimator _animator = null;

	/// <summary>
	/// 我是僵尸：僵尸卡的幽灵
	/// </summary>
	private ZombieAnimator _zombie_animator = null;

	private bool _is_zombie = false;

	/// <summary>
	/// 键盘 / 手柄种植：把落点钉在某一格（`null` = 还在跟鼠标）。
	/// 鼠标玩家全程不给，走的就是下面 <see cref="_sync_target"/> 的鼠标分支。
	/// </summary>
	private Vector2I? _target_cell = null;

	/// <summary>
	/// 整列种植关（排山倒海）的「同一列其它行」幽灵：原版 `CursorPreview::Draw()` 在
	/// `GAMEMODE_CHALLENGE_COLUMN` 下从光标那一行往上 / 往下各画一份，位置按
	/// `85 * (row - mGridY) + PlantDrawHeightOffset()` 叠；本作直接摆到各行的植物锚点上，
	/// 与真正补种下来的那一列重合。
	/// </summary>
	private readonly Godot.Collections.Array<PlantAnimator> _column_animators = new Godot.Collections.Array<PlantAnimator>();

	/// <summary>
	/// 当前预览的植物 id（空 = 僵尸卡 / 没有预览）：咬咬碑要按原版 `OffsetYForPlanting()`
	/// 把判定点下移 15 px，跟真正种下去的格子对齐
	/// </summary>
	private StringName _plant_id = "";

	/// <summary>
	/// 装配：接上管理器（要求它已经带地图）；[param reason_provider] = `(card_index, lane, col) -&gt; String`
	/// </summary>
	public bool setup(BattleManager manager, Callable reason_provider = default)
	{
		if (manager == null || manager.get_map() == null)
		{
			Log.Error("植物落点预览：管理器或地图为空，预览不可用");
			return false;
		}
		_manager = manager;
		_map = manager.get_map();
		_reason_provider = reason_provider;
		// 世界层里 `z_index` 优先于树序：不设就排在所有行实体（10~296）下面，预览会被植物 / 僵尸吃掉
		// （原版 CursorPreview 在 `Board::Draw()` 末尾立即绘制，压在所有 render item 之上）
		ZIndex = RenderLayers.WORLD_SELECT;
		Visible = false;
		SetProcess(false);
		return true;
	}

	/// <summary>
	/// 开始给某张卡预览（下标用来问管理器「这一格能不能种这张卡」；换卡就重建幽灵）
	///
	/// [param reason_override] 可选：这次预览专用的判定出口 `(lane, col) -&gt; String`（空串 = 能种）。
	/// 卡槽里的卡走默认的 `_reason_provider`；**草坪上捡起来的免费种子包没有卡槽下标**，
	/// 由 `BattleScreen.show_free_plant_preview()` 传这一项进来，判定口径与它自己的
	/// `hint_filter` / 落位回调保持一致。
	/// </summary>
	public void show_card(int index, CardDef card, Callable reason_override = default)
	{
		clear();
		_reason_override = reason_override;
		if (card == null)
		{
			return;
		}
		// 我是僵尸：卡槽里是僵尸卡，幽灵画整只僵尸
		if (card.is_zombie())
		{
			ZombieAnimator zombie_ghost = ZombieRegistry.create_animator(
				ModLoader.Instance.registries, card.zombie_id);
			if (zombie_ghost == null)
			{
				return;
			}
			zombie_ghost.Name = "ZombieGhost";
			zombie_ghost.Modulate = GHOST_TINT;
			// 原版 `CursorPreview::Draw()` 画的是真 `Zombie`，`GetDrawPos()` 那套按类型的贴图偏移
			// 一样生效（冰车 `(68,-23)`、投石车 `(-25,-18)`）。虚影是裸 `ZombieAnimator`，
			// 不叠这一下就会和放下后站出来的真僵尸差 68 / 25 px。
			zombie_ghost.Position = ZombieDef.get_draw_offset(card.zombie_id);
			AddChild(zombie_ghost);
			_zombie_animator = zombie_ghost;
			_is_zombie = true;
			_plant_id = "";
			_card_index = index;
			zombie_ghost.play_static(card.thumbnail_animation);
			SetProcess(true);
			_sync_target();
			return;
		}
		if (card.plant_id == "")
		{
			return;
		}
		PlantAnimator animator = PlantRegistry.create_animator(ModLoader.Instance.registries, card.plant_id);
		if (animator == null)
		{
			return;
		}
		animator.Name = "Ghost";
		animator.Modulate = _ghost_tint(card);
		AddChild(animator);
		_animator = animator;
		_card_index = index;
		_plant_id = card.plant_id;
		animator.play_static(card.thumbnail_animation);
		_build_column_ghosts(card);
		SetProcess(true);
		_sync_target();
	}

	/// <summary>
	/// 整列种植关：给同一列的其它行各造一份同样的幽灵（原版 `CursorPreview::Draw()` 的
	/// `GAMEMODE_CHALLENGE_COLUMN` 分支）。非整列关什么都不做。
	/// </summary>
	private void _build_column_ghosts(CardDef card)
	{
		if (_manager == null || _manager.level == null || !_manager.level.plants_whole_column)
		{
			return;
		}
		int rows = _manager.get_row_count();
		for (int row = 0; row < rows; row += 1)
		{
			PlantAnimator ghost = PlantRegistry.create_animator(ModLoader.Instance.registries, card.plant_id);
			if (ghost == null)
			{
				return;
			}
			ghost.Name = $"ColumnGhost{row}";
			ghost.Modulate = _ghost_tint(card);
			ghost.Visible = false;
			AddChild(ghost);
			ghost.play_static(card.thumbnail_animation);
			_column_animators.Add(ghost);
		}
	}

	/// <summary>
	/// 幽灵染色：默认白 ×100/255；模仿者复制卡的卡面是**洗淡的被模仿植物**（原版
	/// `DrawSeedType(SEED_IMITATER, mImitaterType, ...)` 挂 `FILTERVARIATION_WASHED_OUT`），
	/// 所以底色取同款灰，只保留幽灵的 alpha。
	///
	/// 爆炸坚果例外：原版 `DrawSeedType()` 画的是 `ReanimatorCache` 的缓存图，而那张图在烘的时候
	/// 已经乘过 `Color(255, 64, 64)`（`ReanimatorCache::DrawCachedPlant()` 的
	/// `SEED_EXPLODE_O_NUT` 分支），再套 `(255,255,255,100)` 就是「红 × 半透明」。
	/// </summary>
	public Color _ghost_tint(CardDef card)
	{
		if (card == null)
		{
			return GHOST_TINT;
		}
		if (card.plant_id == Plant.EXPLODE_O_NUT_ID && !card.is_imitater_copy)
		{
			Color red = Plant.EXPLODE_O_NUT_TINT;
			return new Color(red.R, red.G, red.B, GHOST_TINT.A);
		}
		if (!card.is_imitater_copy)
		{
			return GHOST_TINT;
		}
		Color wash = Plant.IMITATER_WASHED_TINT;
		if (Plant.IMITATER_LESS_WASHED_IDS.Contains(card.plant_id))
		{
			wash = Plant.IMITATER_LESS_WASHED_TINT;
		}
		return new Color(wash.R, wash.G, wash.B, GHOST_TINT.A);
	}

	/// <summary>
	/// 收起幽灵（放下卡 / 换成铲子这类别的道具 / 种下之后）
	/// </summary>
	public void clear()
	{
		SetProcess(false);
		Visible = false;
		_card_index = -1;
		_is_zombie = false;
		_plant_id = "";
		_reason_override = default;
		if (_animator != null && GodotObject.IsInstanceValid(_animator))
		{
			_animator.QueueFree();
		}
		_animator = null;
		if (_zombie_animator != null && GodotObject.IsInstanceValid(_zombie_animator))
		{
			_zombie_animator.QueueFree();
		}
		_zombie_animator = null;
		foreach (PlantAnimator ghost in _column_animators)
		{
			if (ghost != null && GodotObject.IsInstanceValid(ghost))
			{
				ghost.QueueFree();
			}
		}
		_column_animators.Clear();
	}

	/// <summary>
	/// 现在是不是真的画着幽灵（测试 / 探针用）
	/// </summary>
	public bool is_showing()
	{
		return Visible && (_animator != null || _zombie_animator != null);
	}

	public override void _Process(double _delta)
	{
		_sync_target();
	}

	/// <summary>
	/// 键盘 / 手柄种植：幽灵钉到某一格（`null` 交回鼠标）。位置在下一帧 `_sync_target()` 里生效。
	/// </summary>
	public void set_target_cell(Vector2I? cell)
	{
		_target_cell = cell;
	}

	/// <summary>
	/// 每帧：鼠标所在格子能种就摆到那一格并显示，否则隐藏；
	/// 键盘 / 手柄给了 `_target_cell` 就改用那一格（不再读鼠标）
	/// </summary>
	public void _sync_target()
	{
		// 先按「这一帧不画整列」处理，往下任何一条提前返回都不会留下上一帧的整列幽灵
		_hide_column();
		if (_manager == null || _map == null)
		{
			Visible = false;
			return;
		}
		Vector2I cell;
		if (_target_cell.HasValue)
		{
			cell = _target_cell.Value;
		}
		else
		{
			Vector2 mouse = GetGlobalMousePosition();
			// 原版 `Board::OffsetYForPlanting()`：咬咬碑把判定点下移 15 px，与 `_on_hand_place_plant()` 同口径
			if (_plant_id == BattleManager.GRAVE_BUSTER_ID)
			{
				mouse += new Vector2(0.0f, BattleScreen.GRAVE_BUSTER_PLANTING_OFFSET_Y);
			}
			cell = _map.get_cell_at(mouse);
		}
		if (cell.X < 0 || cell.Y < 0)
		{
			Visible = false;
			return;
		}
		string reason = _reject_reason(cell.Y, cell.X);
		if (!string.IsNullOrEmpty(reason))
		{
			Visible = false;
			return;
		}
		Vector2 anchor = _map.get_plant_anchor(cell.X, cell.Y);
		if (_is_zombie)
		{
			// 原版 `mPosX = GridToPixelX(col) - 30`；蹦极落在格中心（`IzombieDirector.place_card()`
			// 里同一口径），这里用 -30 的近似已经够看
			Position = new Vector2(anchor.X - 30.0f, _map.get_zombie_y(anchor.X - 30.0f, cell.Y));
		}
		else
		{
			// 幽灵要和真种下去的样子重合：咬咬碑的原版 `PlantDrawHeightOffset()` 是 −40，
			// 真株由 `Plant._update_draw_offset()` 每帧抬上去，预览这里得同口径
			Position = _plant_id == BattleManager.GRAVE_BUSTER_ID
				? anchor + new Vector2(0.0f, Plant.GRAVE_BUSTER_DRAW_Y)
				: anchor;
		}
		Visible = true;
		_sync_column(cell, anchor);
	}

	/// <summary>
	/// 整列幽灵：每一行按「这一行能不能种」单独显隐，位置取该行的植物锚点
	/// （相对本节点 = 行锚点 − 光标格锚点）
	/// </summary>
	private void _sync_column(Vector2I cell, Vector2 anchor)
	{
		for (int row = 0; row < _column_animators.Count; row += 1)
		{
			PlantAnimator ghost = _column_animators[row];
			if (ghost == null || !GodotObject.IsInstanceValid(ghost))
			{
				continue;
			}
			if (row == cell.Y)
			{
				ghost.Visible = false;
				continue;
			}
			string reason = _reject_reason(row, cell.X);
			if (!string.IsNullOrEmpty(reason))
			{
				ghost.Visible = false;
				continue;
			}
			ghost.Position = _map.get_plant_anchor(cell.X, row) - anchor;
			ghost.Visible = true;
		}
	}

	/// <summary>
	/// 这一格能不能放：先问本次预览的临时出口（免费种子包），再问模式注入的出口，
	/// 都没有就退回管理器的普通种植判定
	/// </summary>
	private string _reject_reason(int lane, int col)
	{
		if (_callable_valid(_reason_override))
		{
			return _reason_override.Call(lane, col).AsString();
		}
		if (_callable_valid(_reason_provider))
		{
			return _reason_provider.Call(_card_index, lane, col).AsString();
		}
		return _manager.get_place_reject_reason(_card_index, lane, col);
	}

	/// <summary>
	/// 把整列幽灵全收起来（换格 / 放下卡 / 这一帧不能种）
	/// </summary>
	private void _hide_column()
	{
		foreach (PlantAnimator ghost in _column_animators)
		{
			if (ghost != null && GodotObject.IsInstanceValid(ghost))
			{
				ghost.Visible = false;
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
