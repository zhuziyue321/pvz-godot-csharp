using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 手持物：一件「拿在鼠标上」的东西 —— 植物卡、铲子、模组道具都走这一份数据。
///
/// **谁建谁负责**：调用方 `new()` 一份、填好字段后交给 `HandSystem.take()`；
/// 之后这件东西的生命周期归手持系统（放下时释放预览节点）。手持物本身不碰节点、
/// 不碰输入、不认识卡槽 / 植物，只在被点击时把自己的回调交出去。
///
/// 用法：
///   var item := HeldItem.new()
///   item.setup(&amp;"plant_card", "豌豆射手", _on_card_clicked)
///   item.payload = slot_index          ## 回调里原样取（卡槽下标 / 道具数量 …）
///   item.preview_node = animator       ## 可选：跟随鼠标的外观（交给系统释放）
///   hand.take(item)
///
/// 回调签名：`func(item: HeldItem, at: Vector2) -&gt; bool`
///   · `at` 是点击时的全局鼠标位置（与地图格子同一套画布坐标）；
///   · 返回 `true` = 这次点击把手持物用掉了，系统自动放下；`false` / 无返回 = 继续拿着。
///
/// 移植自 `src/core/battle/held_item.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class HeldItem : RefCounted
{
	/// <summary>
	/// 带命名空间的标识（`pvz:peashooter` / `shovel` / 模组自己的道具 id）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 界面显示名（提示 / 日志用）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 业务参数：回调里原样取（植物卡放卡槽下标，道具放数量 / 目标等）
	/// </summary>
	public Variant payload;

	/// <summary>
	/// 点击回调：`(item, at) -&gt; bool`，见类注释
	/// </summary>
	public Callable callback = default;

	/// <summary>
	/// 跟随鼠标的外观节点（已经建好的，交给手持系统入树 / 跟随 / 释放）
	/// </summary>
	public CanvasItem preview_node = null;

	/// <summary>
	/// 跟随鼠标的静态贴图路径（`res://`；没有 `preview_node` 时用）
	/// </summary>
	public string preview_texture_path = "";

	/// <summary>
	/// 预览整体缩放
	/// </summary>
	public float preview_scale = 1.0f;

	/// <summary>
	/// 预览相对鼠标的偏移（单位与画布坐标一致）
	/// </summary>
	public Vector2 cursor_offset = Vector2.Zero;

	/// <summary>
	/// 预览染色（默认原色不透明：原版跟手的那株就是原色，半透明的是格子上的幽灵）
	/// </summary>
	public Color preview_tint = Colors.White;

	/// <summary>
	/// 可操作格判定：`(cell: Vector2i) -&gt; bool`；返回 true 的格子由操作提示
	/// （`OperationHintOverlay`）画绿色四角框。留空 = 这件东西不画提示；
	/// 模组道具想提示就自己给一个，别去改 `HandSystem`。
	/// </summary>
	public Callable hint_filter = default;

	/// <summary>
	/// 装配：id + 显示名 + 点击回调；返回自己方便链式写
	/// </summary>
	public HeldItem setup(StringName item_id, string name_text, Callable on_trigger)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/held_item.gd:45");
	}

	/// <summary>
	/// 数据是否可用（手持系统只收带有效回调的）
	/// </summary>
	public bool is_valid()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/held_item.gd:53");
	}
}
