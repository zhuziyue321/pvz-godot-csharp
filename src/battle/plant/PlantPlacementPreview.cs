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
	/// 装配：接上管理器（要求它已经带地图）；[param reason_provider] = `(card_index, lane, col) -&gt; String`
	/// </summary>
	public bool setup(BattleManager manager, Callable reason_provider = default)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/plant_placement_preview.gd:41");
	}

	/// <summary>
	/// 开始给某张卡预览（下标用来问管理器「这一格能不能种这张卡」；换卡就重建幽灵）
	/// </summary>
	public void show_card(int index, CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/plant_placement_preview.gd:54");
	}

	/// <summary>
	/// 幽灵染色：默认白 ×100/255；模仿者复制卡的卡面是**洗淡的被模仿植物**（原版
	/// `DrawSeedType(SEED_IMITATER, mImitaterType, ...)` 挂 `FILTERVARIATION_WASHED_OUT`），
	/// 所以底色取同款灰，只保留幽灵的 alpha。
	/// </summary>
	public Color _ghost_tint(CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/plant_placement_preview.gd:92");
	}

	/// <summary>
	/// 收起幽灵（放下卡 / 换成铲子这类别的道具 / 种下之后）
	/// </summary>
	public void clear()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/plant_placement_preview.gd:102");
	}

	/// <summary>
	/// 现在是不是真的画着幽灵（测试 / 探针用）
	/// </summary>
	public bool is_showing()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/plant_placement_preview.gd:116");
	}

	public override void _Process(double _delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/plant_placement_preview.gd:120");
	}

	/// <summary>
	/// 每帧：鼠标所在格子能种就摆到那一格并显示，否则隐藏
	/// </summary>
	public void _sync_target()
	{
		throw new NotImplementedException("TODO 移植 src/battle/plant/plant_placement_preview.gd:125");
	}
}
