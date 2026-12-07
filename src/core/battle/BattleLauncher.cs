using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 进关的唯一入口：把「这一关怎么打」的参数交给战斗场景，并切过去。
///
/// 为什么需要它：`GlobalUtils.change_scene()` 只吃路径，`change_scene_to_packed` 也不带参数；
/// 战斗场景 `_ready()` 时需要一个**进关参数包**（关卡 / 场景 / 流程 / 波数 / 首波 / 周目）。
/// 参数在这里寄存一份，战斗场景 `take()` 取走即清，避免重进同一关时读到上一次的残值。
///
/// 用法：
///   var entry := AdventureProgress.build_entry()
///   BattleLauncher.enter(entry)          ## 校验 + 寄存 + 切场景
///   ## 战斗场景 _ready(): var entry := BattleLauncher.take()
///
/// 为什么用 static 变量而不是 autoload：只在切场景这一瞬间传递、生命周期极短，
/// 加一个 autoload 反而多一个常驻节点；脚本级 static 在场景切换（以及 `reload_mods`
/// 重新编译脚本）时正好清掉，符合「一次性交接」的语义。
///
/// 移植自 `src/core/battle/battle_launcher.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleLauncher : RefCounted
{
	/// <summary>
	/// 战斗场景（表现层）路径：装配底图 / HUD / 流程宿主
	/// </summary>
	public const string BATTLE_SCENE_PATH = "res://src/battle/battle_screen.tscn";

	/// <summary>
	/// 主菜单路径：战斗里退出 / 结算后回这里
	/// </summary>
	public const string START_MENU_PATH = "res://src/menus/start_menu/start_menu.tscn";

	/// <summary>
	/// 选关界面路径（生存 / 迷你游戏 / 解谜三页共用；进哪一页写在 `ChallengeScreen.requested_page`）
	/// </summary>
	public const string CHALLENGE_SCREEN_PATH = "res://src/menus/challenge_screen/challenge_screen.tscn";

	/// <summary>
	/// 待进关的参数包（`AdventureProgress.build_entry()` 的形状）
	/// </summary>
	private static GodotDictionary _pending_entry = new GodotDictionary {  };

	#region 交接

	/// <summary>
	/// 校验并寄存进关参数；参数不全返回 false（已打日志，调用方留在原界面）
	/// </summary>
	public static bool prepare(GodotDictionary entry)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_launcher.gd:31");
	}

	/// <summary>
	/// 取走上一步寄存的参数（取完即清；没有则返回空字典）
	/// </summary>
	public static GodotDictionary take()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_launcher.gd:63");
	}

	/// <summary>
	/// 有没有待进关的参数（调试 / 自检用）
	/// </summary>
	public static bool has_pending()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_launcher.gd:70");
	}

	/// <summary>
	/// 丢掉待进关参数（进关失败 / 测试收尾）
	/// </summary>
	public static void clear()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_launcher.gd:75");
	}

	#endregion

	#region 切换场景

	/// <summary>
	/// 校验 → 寄存 → 切战斗场景；返回是否已经发起切换
	/// </summary>
	public static bool enter(GodotDictionary entry)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_launcher.gd:82");
	}

	/// <summary>
	/// 回主菜单（战斗退出 / 结算 / 参数异常时调）
	/// </summary>
	public static void leave_to_start_menu()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/battle_launcher.gd:94");
	}

	#endregion
}
