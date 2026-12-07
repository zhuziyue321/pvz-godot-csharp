using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 吸金菇：照原版 `Plant::UpdateGoldMagnetShroom()` / `FindGoldMagnetTarget()` 的「吸钱」那一支。
///
///   · 每 `mLaunchCounter`（原版 `RandRangeInt(200, 300)`，这里取 `scan_ticks` 的 2 倍节奏）问一次
///     「场上有能吸的钱吗」；
///   · 有就播 `anim_attract`，钱在 `suck_seconds` 内飞进钱袋；吸完回待机；
///   · 全场索敌（原版 `Rect(mX - 400, mY - 400, 800, 800)` 的近似：不限行、不限距离）。
///
/// 本组件不持有金币层，也不认识 `CoinBase`：发 `battle.coin_magnet_requested`，
/// 由战斗场景从 UI 层挑最近的一枚「已经能捡」的钱并让它走收钱流程（账本仍然只有一处）。
///
/// 移植自 `src/core/plant/components/plant_coin_magnet_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantCoinMagnetComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 吸钱动画（原版 `PlayBodyReanim("anim_attract", ...)`）
	/// </summary>
	public static readonly StringName ATTRACT_ANIM = "attract";

	/// <summary>
	/// 一轮吸钱动作的动画帧率（原版 `mAnimRate = 12`）
	/// </summary>
	public const float ATTRACT_FPS = 12.0f;

	/// <summary>
	/// 两次扫描之间的间隔区间（原版 `mLaunchCounter = RandRangeInt(200, 300)`）
	/// </summary>
	public const int NEXT_SCAN_MIN_TICKS = 200;

	public const int NEXT_SCAN_MAX_TICKS = 300;

	/// <summary>
	/// 距离下一次扫描还有多久
	/// </summary>
	private float _scan_left = 0.0f;

	/// <summary>
	/// 还在播吸钱动作的剩余秒数（&gt; 0 时不扫描）
	/// </summary>
	private float _suck_left = 0.0f;

	private RandomNumberGenerator _rng;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_coin_magnet_component.gd:28");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_coin_magnet_component.gd:33");
	}

	/// <summary>
	/// 场上有没有别的吸金菇正在吸（原版 `!IsAGoldMagnetAboutToSuck()`）
	/// </summary>
	public bool _another_magnet_sucking()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_coin_magnet_component.gd:53");
	}

	/// <summary>
	/// 问一句战斗场景「有没有能吸的钱」；吸到才播动作、才进入冷却
	/// </summary>
	public void _try_suck()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_coin_magnet_component.gd:68");
	}
}
