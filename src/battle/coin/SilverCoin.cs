using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 银币：面值 1（原版 `Coin::GetCoinValue()` 的 `COIN_SILVER`）。
///
/// 外观是原版的挂件动画 `REANIM_COIN_SILVER`（`Coin_silver.reanim`）：柔光 + 背光 + 银面 +
/// 阴影四条轨一起转，立面靠逐帧改横向 `sx` 模拟绕竖轴翻 —— 不是贴图旋转。
/// 转面场景由 R2GA 转到 `assets/reanim/coins/silver/CoinSilver.tscn`。
/// 原版落地闷响只给金币，银币不播。
///
/// 移植自 `src/battle/coin/silver_coin.gd`（`extends CoinBase`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SilverCoin : CoinBase
{
	public const int VALUE = 1;

	public const string FACE_SCENE = "res://assets/reanim/coins/silver/CoinSilver.tscn";

	public override int coin_value()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/silver_coin.gd:14");
	}

	public override StringName coin_kind()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/silver_coin.gd:18");
	}

	public override string coin_label()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/silver_coin.gd:22");
	}

	public override void build_face()
	{
		throw new NotImplementedException("TODO 移植 src/battle/coin/silver_coin.gd:26");
	}
}
