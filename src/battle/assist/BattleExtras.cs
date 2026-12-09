using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 战斗里「原版没有」的键鼠扩展：滑动收集 / 卡槽 1~0 / 铲子 Q / 一键收集 A。
///
/// 全部集中在这个外挂节点上：`BattleScreen` 只建一次，并把「现在能不能操作」「怎么激活卡槽 /
/// 铲子」四个回调交进来；本体（`battle_screen.gd`）不再出现这些设置的判断。
/// 开关本身仍在 `GameplaySettings`，键位在 `KeyBindings`（「快捷键」页可改）。
///
/// 输入顺序：本节点是战斗场景的子节点，`_input` 早于 `BattleScreen._input`；
/// 面板类模态（设置面板等）统一由 `GlobalUtils.is_modal_overlay_open()` 挡掉。
///
/// 移植自 `src/battle/assist/battle_extras.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleExtras : Node
{
	/// <summary>
	/// 现在能不能滑动收集（没离场 / 操作已放开 / 手上没东西 / 没开暂停 / 没开图鉴）
	/// </summary>
	private Callable _can_slide = default;

	/// <summary>
	/// 现在能不能用战斗快捷键（没离场 / 操作已放开 / 没开选卡 / 暂停 / 图鉴）
	/// </summary>
	private Callable _can_hotkey = default;

	/// <summary>
	/// 激活第 N 槽（1 起）—— 宿主转到 HUD 的 `activate_packet(index - 1)`
	/// </summary>
	private Callable _activate_card = default;

	/// <summary>
	/// 拿 / 放铲子 —— 宿主转到 HUD 的 `toggle_shovel()`
	/// </summary>
	private Callable _toggle_shovel = default;

	/// <summary>
	/// 装配：四个回调都由宿主给（`Callable(self, "方法名")`）
	/// </summary>
	public void setup(Callable can_slide, Callable can_hotkey, Callable activate_card, Callable toggle_shovel)
	{
		_can_slide = can_slide;
		_can_hotkey = can_hotkey;
		_activate_card = activate_card;
		_toggle_shovel = toggle_shovel;
	}

	public override void _Ready()
	{
		SetProcessInput(true);
	}

	public override void _Input(InputEvent @event)
	{
		if (GlobalUtils.Instance.is_modal_overlay_open())
		{
			return;
		}
		if (@event is InputEventMouseMotion)
		{
			_try_slide_collect();
			return;
		}
		if (!(@event is InputEventKey key) || !key.Pressed || key.Echo)
		{
			return;
		}
		_handle_hotkeys(key);
	}

	#region 滑动收集

	/// <summary>
	/// 光标扫过掉落物即拾取（默认关），不吞事件 —— 该种 / 该铲的点击仍按原优先级走
	///
	/// 掉落物各在自己的画布里（`SunLayer` 世界层 / `UILayer`），所以先按它自己的画布变换
	/// 把视口坐标换算过去，再走 `DropItem.accepts_click()`（与原点击同一套判定 + 宿主门禁）。
	/// </summary>
	public void _try_slide_collect()
	{
		if (!GameplaySettings.Instance.is_slide_collect() || !_callable_valid(_can_slide) || !_can_slide.Call().AsBool())
		{
			return;
		}
		Vector2 at = GetViewport().GetMousePosition();
		foreach (Node node in GetTree().GetNodesInGroup(DropItem.GROUP))
		{
			var item = node as DropItem;
			if (item == null || !GodotObject.IsInstanceValid(item))
			{
				continue;
			}
			if (item.accepts_click(item.GetCanvasTransform().AffineInverse() * at))
			{
				item.try_request_collect();
			}
		}
	}

	#endregion

	#region 快捷键

	/// <summary>
	/// 卡槽 1~0 / 铲子 Q / 一键收集 A：三个开关各自放行，键位本身仍可改
	///
	/// 一键收集：手上拿着卡 / 铲子也照样能按（显式按键，不是点草坪那种误触）。
	/// </summary>
	public void _handle_hotkeys(InputEventKey @event)
	{
		if (!_callable_valid(_can_hotkey) || !_can_hotkey.Call().AsBool())
		{
			return;
		}
		if (@event.IsActionPressed(KeyBindings.ACTION_COLLECT))
		{
			if (GameplaySettings.Instance.is_hotkey_collect())
			{
				GetViewport().SetInputAsHandled();
				_collect_all_drops();
			}
			return;
		}
		if (GameplaySettings.Instance.is_hotkey_shovel() && @event.IsActionPressed(KeyBindings.ACTION_SHOVEL))
		{
			GetViewport().SetInputAsHandled();
			if (_callable_valid(_toggle_shovel))
			{
				_toggle_shovel.Call();
			}
			return;
		}
		if (!GameplaySettings.Instance.is_hotkey_card_slots())
		{
			return;
		}
		for (int slot = 1; slot <= KeyBindings.CARD_SLOT_COUNT; slot++)
		{
			if (@event.IsActionPressed(KeyBindings.card_slot_action(slot)))
			{
				GetViewport().SetInputAsHandled();
				if (_callable_valid(_activate_card))
				{
					_activate_card.Call(slot);
				}
				return;
			}
		}
	}

	/// <summary>
	/// 一键收集：把场上所有能捡的阳光 / 钱币一起收走，**明确跳过关卡战利品**
	/// （`LootDrop` 要玩家亲手点开，原版 `Coin::Collect()` 之后还有掉落 / 淡出 / 颁奖一整段演出）
	/// </summary>
	public void _collect_all_drops()
	{
		int count = 0;
		foreach (Node node in GetTree().GetNodesInGroup(DropItem.GROUP))
		{
			var item = node as DropItem;
			if (item == null || !GodotObject.IsInstanceValid(item) || item is LootDrop)
			{
				continue;
			}
			if (!item.can_be_picked())
			{
				continue;
			}
			item.try_request_collect();
			count += 1;
		}
		if (count > 0)
		{
			Log.Info($"战斗扩展：一键收集 {count} 件掉落物");
		}
	}

	#endregion

	/// <summary>
	/// 对应 GDScript 的 `callable.is_valid()`：4.7 的 C# `Callable` 没有 `IsValid()`，
	/// 只有 `Target` / `Method` / `Delegate`，绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`
	/// （与 `Bullet._callable_valid` / `SeedBank._callable_valid` 同一写法，那两处是 private）
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Delegate != null || callable.Target != null;
	}
}
