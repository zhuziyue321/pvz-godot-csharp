using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 进颁奖屏的唯一入口：把「这一屏画哪件战利品」寄存给 `award_screen.tscn`，再切过去。
///
/// 为什么需要它：颁奖屏现在是**独立场景**（原版 `LawnApp::ShowAwardScreen()` 也是整屏换过去），
/// `GlobalUtils.change_scene()` 只吃路径、不带参数；颁奖场景 `_ready()` 时需要一个参数包：
///   `{loot_id, level, adventure, award_override, next_level}`
/// 参数在这里寄存一份，场景 `take()` 取走即清，重进同一屏不会读到上一次的残值。
///
/// 用法（战斗结束回调里）：
///   AwardLauncher.enter({
///       "loot_id": String(_level_loot.id),
///       "level": 8,
///       "adventure": true,
///       "award_override": -1,          ## -1 = 跟战利品走；`CREDITS_NOTE` 只给终关第二屏
///       "next_level": 9,
///   })
///   ## 颁奖场景 _ready(): var payload := AwardLauncher.take()
///
/// 为什么用 static 变量而不是 autoload：与 `BattleLauncher` 同口径，只在切场景这一瞬间
/// 传递；场景切换 / 脚本重编译时自然清掉，符合「一次性交接」的语义。
///
/// 移植自 `src/battle/loot/award_launcher.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class AwardLauncher : RefCounted
{
	/// <summary>
	/// 颁奖屏场景路径
	/// </summary>
	public const string AWARD_SCENE_PATH = "res://src/battle/loot/award_screen.tscn";

	/// <summary>
	/// 待进颁奖屏的参数包
	/// </summary>
	private static GodotDictionary _pending_payload = new GodotDictionary {  };

	#region 交接

	/// <summary>
	/// 校验并寄存参数；战利品 id 为空 / 关卡号为负返回 false（已打日志，调用方自己兜底）
	/// </summary>
	public static bool prepare(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_launcher.gd:32");
	}

	/// <summary>
	/// 取走上一步寄存的参数（取完即清；没有则返回空字典）
	/// </summary>
	public static GodotDictionary take()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_launcher.gd:47");
	}

	/// <summary>
	/// 有没有待进颁奖屏的参数
	/// </summary>
	public static bool has_pending()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_launcher.gd:54");
	}

	/// <summary>
	/// 丢掉待进参数（进屏失败 / 测试收尾）
	/// </summary>
	public static void clear()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_launcher.gd:59");
	}

	#endregion

	#region 切换场景

	/// <summary>
	/// 校验 → 寄存 → 切颁奖场景；返回是否已经发起切换
	/// </summary>
	public static bool enter(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_launcher.gd:66");
	}

	/// <summary>
	/// 用 `prepare()` 已经寄存的那份参数切场景（宿主要先收尾战斗、再切走时用）
	/// </summary>
	public static bool launch()
	{
		throw new NotImplementedException("TODO 移植 src/battle/loot/award_launcher.gd:77");
	}

	#endregion
}
