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
		Visible = false;
		SetProcess(false);
		return true;
	}

	/// <summary>
	/// 开始给某张卡预览（下标用来问管理器「这一格能不能种这张卡」；换卡就重建幽灵）
	/// </summary>
	public void show_card(int index, CardDef card)
	{
		clear();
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
		SetProcess(true);
		_sync_target();
	}

	/// <summary>
	/// 幽灵染色：默认白 ×100/255；模仿者复制卡的卡面是**洗淡的被模仿植物**（原版
	/// `DrawSeedType(SEED_IMITATER, mImitaterType, ...)` 挂 `FILTERVARIATION_WASHED_OUT`），
	/// 所以底色取同款灰，只保留幽灵的 alpha。
	/// </summary>
	public Color _ghost_tint(CardDef card)
	{
		if (card == null || !card.is_imitater_copy)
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
	/// 每帧：鼠标所在格子能种就摆到那一格并显示，否则隐藏
	/// </summary>
	public void _sync_target()
	{
		if (_manager == null || _map == null)
		{
			Visible = false;
			return;
		}
		Vector2 mouse = GetGlobalMousePosition();
		// 原版 `Board::OffsetYForPlanting()`：咬咬碑把判定点下移 15 px，与 `_on_hand_place_plant()` 同口径
		if (_plant_id == BattleManager.GRAVE_BUSTER_ID)
		{
			mouse += new Vector2(0.0f, BattleScreen.GRAVE_BUSTER_PLANTING_OFFSET_Y);
		}
		Vector2I cell = _map.get_cell_at(mouse);
		if (cell.X < 0 || cell.Y < 0)
		{
			Visible = false;
			return;
		}
		string reason = "";
		if (!_callable_valid(_reason_provider))
		{
			reason = _reason_provider.Call(_card_index, cell.Y, cell.X).AsString();
		}
		else
		{
			reason = _manager.get_place_reject_reason(_card_index, cell.Y, cell.X);
		}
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
