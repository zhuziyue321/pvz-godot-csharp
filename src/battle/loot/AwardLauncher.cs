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
		if (payload.Count == 0)
		{
			Log.Error("AwardLauncher：颁奖屏参数为空，无法进入");
			return false;
		}
		string loot_id = payload.ContainsKey("loot_id") ? payload["loot_id"].AsString() : "";
		if (string.IsNullOrEmpty(loot_id))
		{
			Log.Error("AwardLauncher：颁奖屏参数缺少 loot_id");
			return false;
		}
		if ((payload.ContainsKey("level") ? payload["level"].AsInt32() : 0) < 0)
		{
			Log.Error($"AwardLauncher：颁奖屏参数 level 非法（{(payload.ContainsKey("level") ? payload["level"].AsString() : "")}）");
			return false;
		}
		_pending_payload = (GodotDictionary)payload.Duplicate(true);
		return true;
	}

	/// <summary>
	/// 取走上一步寄存的参数（取完即清；没有则返回空字典）
	/// </summary>
	public static GodotDictionary take()
	{
		GodotDictionary payload = _pending_payload;
		_pending_payload = new GodotDictionary { };
		return payload;
	}

	/// <summary>
	/// 有没有待进颁奖屏的参数
	/// </summary>
	public static bool has_pending()
	{
		return _pending_payload.Count != 0;
	}

	/// <summary>
	/// 丢掉待进参数（进屏失败 / 测试收尾）
	/// </summary>
	public static void clear()
	{
		_pending_payload = new GodotDictionary { };
	}

	#endregion

	#region 切换场景

	/// <summary>
	/// 校验 → 寄存 → 切颁奖场景；返回是否已经发起切换
	/// </summary>
	public static bool enter(GodotDictionary payload)
	{
		if (!prepare(payload))
		{
			return false;
		}
		string loot_id = payload.ContainsKey("loot_id") ? payload["loot_id"].AsString() : "";
		string level = payload.ContainsKey("level") ? payload["level"].AsString() : "0";
		string next_level = payload.ContainsKey("next_level") ? payload["next_level"].AsString() : "0";
		Log.Info($"AwardLauncher：进入颁奖屏（战利品 {loot_id} / 第 {level} 关 / 下一关 {next_level}）→ {AWARD_SCENE_PATH}");
		GlobalUtils.Instance.change_scene(AWARD_SCENE_PATH);
		return true;
	}

	/// <summary>
	/// 用 `prepare()` 已经寄存的那份参数切场景（宿主要先收尾战斗、再切走时用）
	/// </summary>
	public static bool launch()
	{
		if (_pending_payload.Count == 0)
		{
			Log.Error("AwardLauncher：没有待进的颁奖屏参数，launch 被忽略");
			return false;
		}
		GlobalUtils.Instance.change_scene(AWARD_SCENE_PATH);
		return true;
	}

	#endregion
}
