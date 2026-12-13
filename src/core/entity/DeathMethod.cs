using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一种死亡方法（`death_method` 注册表里的值）：实体死亡时「演哪一套」。
///
/// 不持有任何状态：注册表里一行就是一个无状态句柄，实体 `die(method_id)` 时才解析、执行。
/// 执行方式是调实体上的收场钩子（[member hook]）：`Entity` 为六种核心方法各留了一个
/// `_play_*_death()`，默认实现都汇到 `_play_default_death()`，子类按需覆盖其中一个即可：
///
///   Entity._play_default_death()   植物 / 子弹立刻消失；僵尸覆写成倒地动画
///   Entity._play_ash_death()       僵尸覆写成炭黑尸体
///   Entity._play_devour_death()    被一口吞掉，整只立刻不见
///   Entity._play_burst_death()     载具爆胎（演出未接，先退回默认）
///   Entity._play_smash_death()     被砸扁（植物覆写成压扁尸体；其余退回默认）
///   Entity._play_crush_death()     僵尸覆写成推车翻滚
///
/// 想加一套实体没有的演法：继承本类覆写 `apply()`（可直接播粒子 / 建节点 / 调 `_dispose()`），
/// 再 `ModBase.register(&amp;"death_method", "zap", 实例)`；不需要改 `Entity`。
///
/// 为什么是「注册表 + 钩子」而不是 `die()` 里写 `match`：模组要能加自己的死法，
/// 而 `Entity` 不认识任何具体玩法（见 `docs/模块/实体.md` §3.2）。
///
/// 移植自 `src/core/entity/death_method.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DeathMethod : RefCounted
{
	/// <summary>
	/// 带命名空间的 id（`pvz:ash` / `example_mod:zap`）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 界面 / 日志显示名（如 `灰烬`）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 实体上的收场钩子名（如 `_play_ash_death`）；`apply()` 只认这一个方法
	/// </summary>
	public StringName hook = "";

	public DeathMethod(StringName method_id = default, string name_text = "", StringName hook_name = default)
	{
		id = method_id;
		display_name = name_text;
		hook = hook_name;
	}

	/// <summary>
	/// 登记前自检：id / 显示名 / 钩子都得有
	/// </summary>
	public bool is_valid()
	{
		return id.ToString().Length != 0 && !string.IsNullOrEmpty(display_name) && hook.ToString().Length != 0;
	}

	/// <summary>
	/// 执行这套死法；返回 false = 没接上（实体没有对应钩子），由 `Entity` 兜底默认收场
	/// </summary>
	public bool apply(Node target)
	{
		if (target == null || hook.ToString().Length == 0)
		{
			return false;
		}
		// 钩子按名调：Entity 各子类只覆盖自己关心的 `_play_*_death()`，不要求都实现
		if (!target.HasMethod(hook))
		{
			return false;
		}
		target.Call(hook);
		return true;
	}
}
