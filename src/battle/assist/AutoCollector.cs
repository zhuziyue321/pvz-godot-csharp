using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 设置页「收集」组的自动收集（阳光 / 钱币）—— **完全外挂**在战斗侧的一份实现。
///
/// 本体（`Sun` / `CoinBase`）不认识这个设置，也不再保存自动收集倒计时：
/// 本节点每帧扫 `DropItem.GROUP`，按实例记「落地后还差多久」，到点走
/// `DropItem.request_collect()` —— 与点击 / 滑动同一条收集路径，飞行、入账、音效都不另写。
///
/// 口径（与原版手感一致）：
///   · 阳光：只对「落地」且会淡出的那档计时（教程那颗 `linger &lt;= 0` = 等玩家自己点，不计时），
///     落地 0.35 秒后自己飞向卡槽；
///   · 钱币：只对停在草坪上（`CoinBase.State.IDLE`）的那档计时，落地 0.3 秒后自己飞向钱袋；
///   · 开关关掉就丢掉全部倒计时，再打开从「第一次看见它落地」重新算（与原实现一致）。
///
/// 由 `BattleScreen._create_assists()` 建一次，挂在战斗场景下。
///
/// 移植自 `src/battle/assist/auto_collector.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class AutoCollector : Node
{
	/// <summary>
	/// 阳光落地后多久自己飞走
	/// </summary>
	public const float SUN_DELAY = 0.35f;

	/// <summary>
	/// 钱币落地后多久自己飞走
	/// </summary>
	public const float COIN_DELAY = 0.3f;

	/// <summary>
	/// 关卡强制开阳光自动收集：只盖阳光这一路，钱币仍看设置。
	/// 给「鼠标不一定在植物方」的模式用（对战里 1P 选了僵尸时，种植物那家只有键盘），
	/// 由模式方在装配后打开，见 `PvpDirector._force_auto_sun()`。
	/// </summary>
	public bool force_sun = false;

	/// <summary>
	/// 实例 id → 还剩多少秒（阳光 / 钱币各一份）
	/// </summary>
	private GodotDictionary _sun_left = new GodotDictionary {  };

	private GodotDictionary _coin_left = new GodotDictionary {  };

	public override void _Process(double delta)
	{
		bool sun_on = force_sun || GameplaySettings.Instance.is_auto_collect_sun();
		bool coin_on = GameplaySettings.Instance.is_auto_collect_coin();
		if (sun_on)
		{
			_step_suns((float)delta);
		}
		else if (_sun_left.Count != 0)
		{
			_sun_left.Clear();
		}
		if (coin_on)
		{
			_step_coins((float)delta);
		}
		else if (_coin_left.Count != 0)
		{
			_coin_left.Clear();
		}
	}

	/// <summary>
	/// 阳光：落地 + 会淡出 + 没被点走，才开始倒计时
	/// </summary>
	public void _step_suns(float delta)
	{
		foreach (Node node in GetTree().GetNodesInGroup(DropItem.GROUP))
		{
			var sun = node as Sun;
			if (sun == null)
			{
				continue;
			}
			// 实例 id 当字典键：同一颗阳光跨帧记同一个倒计时
			Variant key = sun.GetInstanceId();
			if (sun.is_picked() || sun.get_state() != Sun.State.LANDED || !sun.will_fade())
			{
				_sun_left.Remove(key);
				continue;
			}
			float left = _sun_left.ContainsKey(key) ? (float)_sun_left[key].AsDouble() : SUN_DELAY;
			left -= delta;
			if (left <= 0.0f)
			{
				_sun_left.Remove(key);
				// 走统一入口：联机客户端的自动收集也要上交房主（不能本地白收）
				sun.try_request_collect();
			}
			else
			{
				_sun_left[key] = left;
			}
		}
		_prune(_sun_left);
	}

	/// <summary>
	/// 钱币：停在草坪上才计时（扇开 / 下落那两档本来就自己进收集）
	/// </summary>
	public void _step_coins(float delta)
	{
		foreach (Node node in GetTree().GetNodesInGroup(DropItem.GROUP))
		{
			var coin = node as CoinBase;
			if (coin == null)
			{
				continue;
			}
			Variant key = coin.GetInstanceId();
			if (coin.get_state() != CoinBase.State.IDLE)
			{
				_coin_left.Remove(key);
				continue;
			}
			float left = _coin_left.ContainsKey(key) ? (float)_coin_left[key].AsDouble() : COIN_DELAY;
			left -= delta;
			if (left <= 0.0f)
			{
				_coin_left.Remove(key);
				coin.try_request_collect();
			}
			else
			{
				_coin_left[key] = left;
			}
		}
		_prune(_coin_left);
	}

	/// <summary>
	/// 已经释放的掉落物把倒计时条目一起清掉（场上掉落物个位数，每帧扫一遍没负担）
	/// </summary>
	public void _prune(GodotDictionary timers)
	{
		// 先拷一份键：遍历中删除会让 Godot 字典报「容器被修改」
		foreach (Variant id in timers.Keys)
		{
			if (!GodotObject.IsInstanceIdValid((ulong)id.AsInt64()))
			{
				timers.Remove(id);
			}
		}
	}
}
