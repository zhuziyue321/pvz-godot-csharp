using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 火爆辣椒：引信机制与樱桃炸弹完全一样（种下点燃、1 秒后 `DoSpecial()`），
/// 只有「炸什么」不同 —— 照原版 `Plant::DoSpecial()` 的 SEED_JALAPENO 分支：
///   · `FOLEY_JALAPENO_IGNITE`（`jalapeno.ogg`）+ `FOLEY_JUICY`；
///   · `Board::DoFwoosh(mRow)`：整行铺 12 团火（`REANIM_JALAPENO_FIRE`，先循环 `flame`，
///     50 tick 后换 `done`、100 tick 后消失）；
///   · `ShakeBoard(3, -4)`；
///   · `Plant::BurnRow(mRow)`：**整行**僵尸（不限 x）全部 `ApplyBurn()`，冰车留下的冰道清空。
/// 引信抖动、`explode` 动画拉满引信、响完 `Die()` 都复用 `PlantBombComponent`。
///
/// 移植自 `src/core/plant/components/plant_jalapeno_component.gd`（`extends PlantBombComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantJalapenoComponent : PlantBombComponent
{
	/// <summary>
	/// 原版 `FoleyType::FOLEY_JALAPENO_IGNITE`
	/// </summary>
	public const string IGNITE_SOUND = "res://pak/sounds/jalapeno.ogg";

	/// <summary>
	/// 原版 `DoFwoosh()`：12 团火，`x = 750 * i / 11 + 10`，`y = 该行 y - 10`
	/// </summary>
	public const int FWOOSH_COUNT = 12;

	public const float FWOOSH_SPAN = 750.0f;

	public const float FWOOSH_X_OFFSET = 10.0f;

	public const float FWOOSH_Y_OFFSET = -10.0f;

	/// <summary>
	/// 原版 `mFwooshCountDown = 100`：第 50 tick 换 `anim_done`、第 100 tick 消失
	/// </summary>
	public const float FWOOSH_SWITCH_SECONDS = 0.5f;

	public const float FWOOSH_TOTAL_SECONDS = 1.0f;

	/// <summary>
	/// 炸：整行烧掉 + 铺火 + 震屏（原版 `DoSpecial()` 的辣椒分支）
	/// </summary>
	public override void _explode()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_jalapeno_component.gd:25");
	}

	/// <summary>
	/// 原版 `Plant::BurnRow(mRow)`：整行僵尸全部烧死（不限 x），顺带清掉这一行的冰道
	/// </summary>
	public void _burn_row()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_jalapeno_component.gd:42");
	}

	/// <summary>
	/// 整行 12 团火（挂战场层，跟着这一行的 y 铺开）
	/// </summary>
	public void _spawn_fwoosh()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_jalapeno_component.gd:54");
	}
}
