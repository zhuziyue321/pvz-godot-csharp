using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 钻石：面值 100（原版 `Coin::GetCoinValue()` 的 `COIN_DIAMOND`）。
///
/// 外观是原版的挂件动画 `REANIM_DIAMOND`，这里走 R2GA 转出来的 `Diamond.tscn` 循环播；
/// 原版对钻石的两笔随机：`mAnimTime = RandRangeFloat(0, 0.99)`、
/// `mAnimRate = RandRangeFloat(50, 80)`（银 / 金是 `mAnimRate *= Rand(0.6, 1)`，见 `CoinBase`）。
/// 落地后停 15 秒才淡出（`GetDisappearTime()` 对钻石翻倍）。
///
/// 移植自 `src/battle/coin/diamond_coin.gd`（`extends CoinBase`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DiamondCoin : CoinBase
{
	public const int VALUE = 100;

	public const string DIAMOND_SCENE = "res://assets/reanim/coins/diamond/Diamond.scn";

	/// <summary>
	/// 捡钻石的响声（原版 `Coin::PlayCollectSound()` 的 `SOUND_DIAMOND`）。
	///
	/// `pak/sounds/diamond.au` 是 AU 格式，Godot 读不了，按红线转成 `assets/` 里的 wav
	/// （转换口径见 `docs/模块/拉霸.md`）。
	/// </summary>
	public const string DIAMOND_PICK_SOUND = "res://assets/sounds/sfx/diamond.wav";

	/// <summary>
	/// 判定框（原版钻石沿用 60x60，这里按贴图 68x52 报）
	/// </summary>
	public static readonly Vector2 DIAMOND_SIZE = new Vector2(68.0f, 52.0f);

	/// <summary>
	/// 原版 `mAnimRate = RandRangeFloat(50, 80)`；reanim 的 `&lt;fps&gt;` 是 30，除回去就是播放速率
	/// </summary>
	public const float DIAMOND_RATE_MIN = (50.0f / 30.0f);

	public const float DIAMOND_RATE_MAX = (80.0f / 30.0f);

	public override int coin_value()
	{
		return VALUE;
	}

	public override StringName coin_kind()
	{
		return "diamond";
	}

	public override string coin_label()
	{
		return "钻石";
	}

	public override float disappear_seconds()
	{
		return DISAPPEAR_DIAMOND_SECONDS;
	}

	public override string pick_sound()
	{
		return DIAMOND_PICK_SOUND;
	}

	public override void build_face()
	{
		make_face_anim(DIAMOND_SCENE, DIAMOND_SIZE, DIAMOND_RATE_MIN, DIAMOND_RATE_MAX);
	}
}
