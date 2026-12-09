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

	/// <summary>
	/// 进关闸门（可空）：返回 false = 这一次不许进关
	///
	/// 拦的是「界面 / 玩家自己发起的进关」；外部替玩家决定的进关用 `enter(entry, true)` 绕过。
	/// 缺省为空 = 不拦任何人。挂 / 摘都由模组自己做（本体不认识任何具体模组），
	/// 联机模组用它挡住客户端的「自己开一关」（打哪一关由房主决定，见 `docs/模块/联机.md`）。
	/// </summary>
	public static Func<bool> enter_level_gate = null;

	/// <summary>
	/// 进关参数的最后一道改写（`null` = 不改）：模组往参数包里塞自己的东西，
	/// 塞完的这一份会原样寄存、也会被联机广播给客户端
	///
	/// 联机用它塞本局的随机种子（`battle_seed`），单机恒为空。
	/// </summary>
	public static Func<GodotDictionary, GodotDictionary> entry_filter = null;

	#region 交接

	/// <summary>
	/// 校验并寄存进关参数；参数不全返回 false（已打日志，调用方留在原界面）
	///
	/// <paramref name="ignore_gate"/> = true 时不问 <see cref="enter_level_gate"/>（模组替玩家决定的进关）
	/// </summary>
	public static bool prepare(GodotDictionary entry, bool ignore_gate = false)
	{
		if (!ignore_gate && enter_level_gate != null && !enter_level_gate())
		{
			Log.Info("BattleLauncher：进关被闸门拦下（模组拒绝本次进关）");
			return false;
		}
		if (entry == null || entry.Count == 0)
		{
			Log.Error("BattleLauncher：进关参数为空，无法进入关卡");
			return false;
		}
		var level = entry.TryGetValue("level", out var level_value) ? level_value.AsInt32() : 0;
		var is_challenge = entry.ContainsKey("challenge_index");
		// 模组自制关卡（如 `mods/custom_level`）：不占冒险序号，`level` 恒为 0，
		// 靠 `level_id`（`命名空间:关卡`）+ `custom_level` 标记进关
		var is_custom = entry.TryGetValue("custom_level", out var custom_value) && custom_value.AsBool();
		if (level <= 0 && !is_challenge && !is_custom)
		{
			Log.Error(string.Format("BattleLauncher：进关参数缺少有效 level（{0}）",
				entry.TryGetValue("level", out var raw_level) ? raw_level.ToString() : "null"));
			return false;
		}
		var label = string.Format("第 {0} 关", level);
		if (is_challenge)
		{
			label = entry.TryGetValue("challenge_name", out var name_value) ? name_value.AsString() : "";
		}
		else if (is_custom)
		{
			var display = entry.TryGetValue("display_name", out var display_value)
				? display_value.AsString()
				: (entry.TryGetValue("level_id", out var level_id_value) ? level_id_value.AsString() : "");
			label = string.Format("自制关卡「{0}」", display);
		}
		var scene_id = entry.TryGetValue("scene_id", out var scene_value) ? new StringName(scene_value.AsString()) : new StringName("");
		if (scene_id == "")
		{
			Log.Error(string.Format("BattleLauncher：{0} 缺少 scene_id", label));
			return false;
		}
		var flow_id = entry.TryGetValue("flow_id", out var flow_value) ? new StringName(flow_value.AsString()) : new StringName("");
		if (flow_id == "")
		{
			Log.Error(string.Format("BattleLauncher：{0} 缺少 flow_id", label));
			return false;
		}
		var wave_count = entry.TryGetValue("wave_count", out var wave_value) ? wave_value.AsInt32() : 0;
		if (wave_count <= 0)
		{
			Log.Error(string.Format("BattleLauncher：{0} 的 wave_count 非法（{1}）", label,
				entry.TryGetValue("wave_count", out var raw_wave) ? raw_wave.ToString() : "null"));
			return false;
		}
		_pending_entry = entry.Duplicate(true);
		if (entry_filter != null)
		{
			var filtered = entry_filter((GodotDictionary)_pending_entry.Duplicate(true));
			if (filtered != null && filtered.Count > 0)
			{
				_pending_entry = (GodotDictionary)filtered.Duplicate(true);
			}
		}
		return true;
	}

	/// <summary>
	/// 取走上一步寄存的参数（取完即清；没有则返回空字典）
	/// </summary>
	public static GodotDictionary take()
	{
		var entry = _pending_entry;
		_pending_entry = new GodotDictionary();
		return entry;
	}

	/// <summary>
	/// 有没有待进关的参数（调试 / 自检用）
	/// </summary>
	public static bool has_pending()
	{
		return _pending_entry.Count > 0;
	}

	/// <summary>
	/// 丢掉待进关参数（进关失败 / 测试收尾）
	/// </summary>
	public static void clear()
	{
		_pending_entry = new GodotDictionary();
	}

	#endregion

	#region 切换场景

	/// <summary>
	/// 校验 → 寄存 → 切战斗场景；返回是否已经发起切换
	///
	/// <paramref name="ignore_gate"/> 见 <see cref="prepare"/>：房主同步下来的进关走 true
	/// </summary>
	public static bool enter(GodotDictionary entry, bool ignore_gate = false)
	{
		if (!prepare(entry, ignore_gate))
			return false;
		var display = entry.TryGetValue("challenge_name", out var name_value) ? name_value.AsString() : null;
		if (display == null)
		{
			display = entry.TryGetValue("display_name", out var display_value)
				? display_value.AsString()
				: string.Format("第 {0} 关", entry.TryGetValue("level", out var level_value) ? level_value.AsInt32() : 0);
		}
		var level_id = entry.TryGetValue("level_id", out var level_id_value) ? level_id_value.AsString() : "";
		var scene_id = entry.TryGetValue("scene_id", out var scene_value) ? scene_value.AsString() : "";
		Log.Info(string.Format("BattleLauncher：进入 {0}（{1} / {2}）→ {3}", display, level_id, scene_id, BATTLE_SCENE_PATH));
		GlobalUtils.Instance.change_scene(BATTLE_SCENE_PATH);
		return true;
	}

	/// <summary>
	/// 回主菜单（战斗退出 / 结算 / 参数异常时调）
	/// </summary>
	public static void leave_to_start_menu()
	{
		GlobalUtils.Instance.change_scene(START_MENU_PATH);
	}

	#endregion
}
