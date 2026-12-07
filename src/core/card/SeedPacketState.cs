using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 卡槽里的**一张卡**：卡片定义 + 这一轮的冷却计时。
///
/// 单纯状态，不碰节点：卡面 / 遮罩怎么画由 `src/battle/card/seed_packet_ui.gd` 负责。
/// 冷却口径照原版 `SeedPacket`：
///   · `mRefreshCounter / mRefreshTime` 为 1/100 秒，这里直接存秒；
///   · 种下时 `mRefreshing = true`，计时到 0 才算能再点；
///   · 遮罩高度比例 = 剩余冷却 / 总冷却（原版 `(mRefreshTime - mRefreshCounter) / mRefreshTime`）。
///
/// 移植自 `src/core/card/seed_packet_state.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SeedPacketState : RefCounted
{
	/// <summary>
	/// 卡片定义（`setup()` 成功后才有）
	/// </summary>
	public CardDef card = null;

	/// <summary>
	/// 这一轮冷却总时长（秒；0 = 没有冷却）
	/// </summary>
	public float cooldown_total = 0.0f;

	/// <summary>
	/// 剩余冷却（秒；&lt;= 0 = 可以点）
	/// </summary>
	public float cooldown_left = 0.0f;

	/// <summary>
	/// 绑定卡片；失败返回 false
	/// </summary>
	public bool setup(CardDef def)
	{
		if (def == null)
		{
			Log.Error("SeedPacketState：卡片定义为空，无法装配");
			return false;
		}
		card = def;
		cooldown_total = 0.0f;
		cooldown_left = 0.0f;
		return true;
	}

	/// <summary>
	/// 按原版 `SetPacketType()` 给开局冷却（升级卡 35 秒 / 30 秒冷却卡 20 秒 / 其余 0）
	/// </summary>
	public void start_initial_cooldown()
	{
		if (card != null)
		{
			start_cooldown(card.get_initial_cooldown());
		}
	}

	/// <summary>
	/// 开始一轮冷却；[param seconds] &lt;= 0 视为不冷却
	/// </summary>
	public void start_cooldown(float seconds)
	{
		cooldown_total = Mathf.Max(seconds, 0.0f);
		cooldown_left = cooldown_total;
	}

	/// <summary>
	/// 推进冷却；返回 true 表示这一帧刚好冷却完成（调用方据此播闪光 / 刷新）
	/// </summary>
	public bool advance(float delta)
	{
		if (cooldown_left <= 0.0f || delta <= 0.0f)
		{
			return false;
		}
		cooldown_left = Mathf.Max(cooldown_left - delta, 0.0f);
		return cooldown_left <= 0.0f;
	}

	/// <summary>
	/// 冷却是否已经结束（可以点）
	/// </summary>
	public bool is_ready()
	{
		return cooldown_left <= 0.0f;
	}

	/// <summary>
	/// 遮罩高度比例：1 = 刚开始冷却，0 = 结束（原版把卡面顶部 68px 压暗）
	/// </summary>
	public float get_dark_ratio()
	{
		if (cooldown_total <= 0.0f)
		{
			return 0.0f;
		}
		return Mathf.Clamp(cooldown_left / cooldown_total, 0.0f, 1.0f);
	}

	/// <summary>
	/// 直接摆到「还剩 [param seconds] 秒」（存档 / 联机对时用；&lt;= 0 直接结束）
	/// </summary>
	public void set_cooldown_left(float seconds)
	{
		if (cooldown_total <= 0.0f)
		{
			cooldown_total = Mathf.Max(seconds, 0.0f);
		}
		cooldown_left = Mathf.Clamp(seconds, 0.0f, cooldown_total);
	}

	public GodotDictionary to_dict()
	{
		return new GodotDictionary
		{
			{ "card", card != null ? card.id.ToString() : "" },
			{ "cooldown_total", cooldown_total },
			{ "cooldown_left", cooldown_left },
		};
	}
}
