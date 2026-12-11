using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 手持物系统：一场战斗一个（`battle_screen` 建在 `UILayer` 里：卡槽栏之上、全屏面板之下）。
///
/// 层级是刻意的：跟手预览属于「鼠标上的东西」，原版也是最后才画
/// （`Board::Draw()`：`mSeedBank-&gt;Draw()` 在 Board.cpp 8771、`mCursorObject-&gt;Draw()` 在 9583），
/// 所以它盖住卡槽 / 铲子 / 菜单，但仍让给 `Overlay` 上的暂停菜单 / 图鉴 / 结算。
/// 也正因为挂在 CanvasLayer 上、不跟相机，预览用的是屏幕坐标（原版 `CursorObject` 同样只减
/// 宽屏偏移、不跟镜头）；落格幽灵 `PlantPlacementPreview` 才是跟着地图走的那一份。
///
/// 只做三件事：
///   1. `take(item)` 把手持物拿到鼠标上；同一时间只拿一件，换手直接覆盖；
///   2. 手持物不为空时，左键点击触发它自己的回调（`HeldItem.callback`）；
///      回调返回 `true` 自动放下，返回 `false` 继续拿着；
///   3. ESC 主动放下；右键不响应（原版 `Board` 只处理左键，右键在草坪上没有任何效果）；
///      `item_taken` / `item_cleared` / `item_triggered` 给表现层订阅。
///
/// 输入走 `_unhandled_input`：点 HUD 按钮（卡槽 / 铲子 / 菜单）时事件已被按钮吃掉，
/// 不会误触；只有点在草坪这类没人消费的地方才触发。全屏面板（`Overlay`）打开时
/// 它把点击吃掉，手持物自然也不响应（宿主另可调 `set_click_enabled()` 再收一道）。
/// **宿主根 Control 必须是 `MOUSE_FILTER_IGNORE`**：铺满屏的 `STOP` 控件会把草坪上的
/// 点击全部吃掉，`_unhandled_input` 就再也收不到了（`battle_screen.tscn` 根节点因此是 IGNORE）。
///
/// 边界：只认 [HeldItem] 里的回调，不认识任何具体道具 / 植物，也不碰 SeedBank / BattleManager；
/// 想拿植物卡就由宿主建 `HeldItem` 并在回调里种。
///
/// 移植自 `src/battle/hand/hand_system.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class HandSystem : Control
{
	/// <summary>
	/// 拿起一件手持物（换手时旧的那件静默丢掉，不发 `item_cleared`）
	/// </summary>
	[Signal]
	public delegate void item_takenEventHandler(HeldItem item);

	/// <summary>
	/// 放下（ESC / 触发返回 true / 换手不触发）
	/// </summary>
	[Signal]
	public delegate void item_clearedEventHandler(HeldItem previous);

	/// <summary>
	/// 点击触发了一次回调（不管回调返回什么都会发；`at` 是点击位置）
	/// </summary>
	[Signal]
	public delegate void item_triggeredEventHandler(HeldItem item, Vector2 at);

	/// <summary>
	/// 手持物 / 预览节点
	/// </summary>
	private HeldItem _item = null;

	/// <summary>
	/// 跟随鼠标的预览根（子节点是 `HeldItem.preview_node` 或静态贴图）
	/// </summary>
	private Node2D _preview = null;

	/// <summary>
	/// 左键是否触发（宿主在全屏面板期间可关掉）
	/// </summary>
	private bool _click_enabled = true;

	public override void _Ready()
	{
		// 跟前预览压住卡槽栏（`HudLayer` 是 1，本节点在 `UILayer` 10，层号已经赢了），
		// 同层里仍让给全屏面板（见 `RenderLayers.UI_OVERLAY`）
		// （原版 `Board::Draw()`：`mCursorObject->Draw()` 排在 `mSeedBank->Draw()` 之后）
		ZIndex = RenderLayers.UI_HAND;
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		MouseFilter = MouseFilterEnum.Ignore;
		SetProcess(true);
	}

	public override void _Process(double _delta)
	{
		if (_item != null)
		{
			_update_preview();
		}
	}

	#region 取用

	/// <summary>
	/// 把手持物拿到鼠标上；失败返回 false（空 / 没有回调，已打日志）
	/// </summary>
	public bool take(HeldItem item)
	{
		if (item == null)
		{
			Log.Warn("手持物：要拿的东西为空");
			return false;
		}
		if (!_callable_valid(item.callback))
		{
			Log.Error($"手持物：{item.id} 没有有效回调，不能拿在手上");
			return false;
		}
		_release_preview();
		_item = item;
		_build_preview(item);
		_update_preview();
		EmitSignal(SignalName.item_taken, item);
		return true;
	}

	/// <summary>
	/// 放下手持物；空手时是空操作
	/// </summary>
	public void clear()
	{
		if (_item == null)
		{
			return;
		}
		HeldItem previous = _item;
		_item = null;
		_release_preview();
		EmitSignal(SignalName.item_cleared, previous);
	}

	/// <summary>
	/// 手上有没有东西
	/// </summary>
	public bool has_item()
	{
		return _item != null;
	}

	/// <summary>
	/// 当前手持物（空手返回 null）
	/// </summary>
	public HeldItem get_item()
	{
		return _item;
	}

	/// <summary>
	/// 关掉 / 打开手持物的输入（左键触发、ESC 放下；全屏面板期间宿主调 false）
	/// </summary>
	public void set_click_enabled(bool value)
	{
		_click_enabled = value;
	}

	#endregion

	#region 输入

	public override void _UnhandledInput(InputEvent @event)
	{
		if (_item == null || !_click_enabled)
		{
			return;
		}
		// ESC：先放下手持物，再轮到宿主弹暂停（本节点比战斗场景先收到）
		if (@event.IsActionPressed("ui_cancel"))
		{
			clear();
			AcceptEvent();
			return;
		}
		var button = @event as InputEventMouseButton;
		if (button == null || !button.Pressed)
		{
			return;
		}
		// 只有左键算「用一次」；右键在原版里对草坪没有任何效果，这里也不接
		if (button.ButtonIndex != MouseButton.Left)
		{
			return;
		}
		AcceptEvent();
		// 用事件坐标而不是实时鼠标位置：点到哪儿就是哪儿（触屏 / 测试也一致）
		_trigger(button.Position);
	}

	#endregion

	#region 内部

	/// <summary>
	/// 触发一次：回调返回 true 表示用掉了，自动放下
	/// </summary>
	public void _trigger(Vector2 at)
	{
		HeldItem item = _item;
		if (item == null)
		{
			return;
		}
		Variant consumed = item.callback.Call(item, at);
		EmitSignal(SignalName.item_triggered, item, at);
		// 只有明确回 bool 的才算「用掉了」；别的返回类型一律继续拿着
		if (consumed.VariantType == Variant.Type.Bool && consumed.AsBool())
		{
			clear();
		}
	}

	/// <summary>
	/// 建预览：优先用调用方给的节点，其次用静态贴图；都没有就不画
	/// </summary>
	public void _build_preview(HeldItem item)
	{
		if (item.preview_node != null && !GodotObject.IsInstanceValid(item.preview_node))
		{
			item.preview_node = null;
		}
		if (item.preview_node == null && string.IsNullOrEmpty(item.preview_texture_path))
		{
			return;
		}
		_preview = new Node2D();
		_preview.Name = "Preview";
		_preview.Scale = Vector2.One * Mathf.Max(item.preview_scale, 0.01f);
		_preview.Modulate = item.preview_tint;
		AddChild(_preview);
		if (item.preview_node != null)
		{
			_preview.AddChild(item.preview_node);
			_place_visual(item.preview_node, item.cursor_offset);
			return;
		}
		Texture2D texture = AssetRegistry.get_texture(item.preview_texture_path);
		if (texture == null)
		{
			_release_preview();
			return;
		}
		var sprite = new Sprite2D();
		sprite.Texture = texture;
		sprite.Centered = true;
		_preview.AddChild(sprite);
		_place_visual(sprite, item.cursor_offset);
	}

	/// <summary>
	/// 预览子节点的落点：Node2D / Control 都有 position，其它类型保持原样
	/// </summary>
	public void _place_visual(CanvasItem node, Vector2 offset)
	{
		if (node is Node2D node2d)
		{
			node2d.Position = offset;
		}
		else if (node is Control control)
		{
			control.Position = offset;
		}
	}

	/// <summary>
	/// 预览跟着鼠标走（本节点铺满屏又挂在 `UILayer` 上，局部坐标 = 屏幕坐标，与相机无关）
	/// </summary>
	public void _update_preview()
	{
		if (_preview == null || !GodotObject.IsInstanceValid(_preview))
		{
			return;
		}
		_preview.Position = GetLocalMousePosition();
	}

	/// <summary>
	/// 释放预览（连同调用方给的 preview_node 一起）
	/// </summary>
	public void _release_preview()
	{
		if (_preview != null && GodotObject.IsInstanceValid(_preview))
		{
			_preview.QueueFree();
		}
		_preview = null;
	}

	#endregion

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
