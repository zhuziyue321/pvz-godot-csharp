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
		throw new NotImplementedException("TODO 移植 src/battle/assist/battle_extras.gd:23");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/assist/battle_extras.gd:31");
	}

	public override void _Input(InputEvent @event)
	{
		throw new NotImplementedException("TODO 移植 src/battle/assist/battle_extras.gd:35");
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
		throw new NotImplementedException("TODO 移植 src/battle/assist/battle_extras.gd:51");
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
		throw new NotImplementedException("TODO 移植 src/battle/assist/battle_extras.gd:68");
	}

	/// <summary>
	/// 一键收集：把场上所有能捡的阳光 / 钱币一起收走，**明确跳过关卡战利品**
	/// （`LootDrop` 要玩家亲手点开，原版 `Coin::Collect()` 之后还有掉落 / 淡出 / 颁奖一整段演出）
	/// </summary>
	public void _collect_all_drops()
	{
		throw new NotImplementedException("TODO 移植 src/battle/assist/battle_extras.gd:93");
	}

	#endregion
}
