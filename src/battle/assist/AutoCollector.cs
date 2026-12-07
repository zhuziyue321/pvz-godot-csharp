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
	/// 实例 id → 还剩多少秒（阳光 / 钱币各一份）
	/// </summary>
	private GodotDictionary _sun_left = new GodotDictionary {  };

	private GodotDictionary _coin_left = new GodotDictionary {  };

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/assist/auto_collector.gd:27");
	}

	/// <summary>
	/// 阳光：落地 + 会淡出 + 没被点走，才开始倒计时
	/// </summary>
	public void _step_suns(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/assist/auto_collector.gd:41");
	}

	/// <summary>
	/// 钱币：停在草坪上才计时（扇开 / 下落那两档本来就自己进收集）
	/// </summary>
	public void _step_coins(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/assist/auto_collector.gd:60");
	}

	/// <summary>
	/// 已经释放的掉落物把倒计时条目一起清掉（场上掉落物个位数，每帧扫一遍没负担）
	/// </summary>
	public void _prune(GodotDictionary timers)
	{
		throw new NotImplementedException("TODO 移植 src/battle/assist/auto_collector.gd:79");
	}
}
