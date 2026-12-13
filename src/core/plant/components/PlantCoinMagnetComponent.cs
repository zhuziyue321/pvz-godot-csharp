using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 吸金菇：照原版 `Plant::UpdateGoldMagnetShroom()` / `FindGoldMagnetTarget()` 的「吸钱」那一支。
///
/// 原版的状态机：
///   · READY：**每 tick** 掷 `Sexy::Rand(50) == 0`，并通过 `!IsAGoldMagnetAboutToSuck()`
///     （别的吸金菇吸钱动画前 0.5 秒内就让开），再 `FindGoldMagnetTarget()` 找得到钱才开吸；
///   · 吸钱：播 `anim_attract`（12 fps）；动画这一遍播完、手里没有还飞着的钱就 `PlayIdleAnim(14)`，
///     进充能；
///   · CHARGING：`mStateCountdown = RandRangeInt(200, 300)`，到点回 READY。
///
/// 本组件不持有金币层，也不认识 `CoinBase`：发 `battle.coin_magnet_requested`，
/// 由战斗场景从 UI 层挑最近的一枚「已经能捡」的钱并让它走收钱流程（账本仍然只有一处）。
///
/// 裁剪：原版一次最多同时带 3 枚钱（`MAX_MAGNET_ITEMS`）并自己画飞行轨迹，这里交给 UI 一枚一枚收。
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
	/// 吸完之后的充能区间（原版 `mStateCountdown = RandRangeInt(200, 300)`）
	/// </summary>
	public const int CHARGE_MIN_TICKS = 200;

	public const int CHARGE_MAX_TICKS = 300;

	/// <summary>
	/// 原版 `IsAGoldMagnetAboutToSuck()` 的「刚起手」窗口：吸钱动画前 0.5 秒内，别的吸金菇让开
	/// </summary>
	public const float ABOUT_TO_SUCK_SECONDS = 0.5f;

	public enum State
	{
		READY,
		SUCKING,
		CHARGING,
	}

	private State _state = State.READY;

	/// <summary>
	/// READY 态把帧时间攒成原版 100 tick/s 的拍子，逐 tick 掷骰
	/// </summary>
	private float _tick_acc = 0.0f;

	/// <summary>
	/// 吸钱动画还剩多少秒
	/// </summary>
	private float _suck_left = 0.0f;

	/// <summary>
	/// 这一轮吸钱已经播了多久（给别的吸金菇做「刚起手」判定）
	/// </summary>
	private float _suck_elapsed = 0.0f;

	/// <summary>
	/// 充能剩余秒数（`RandRangeInt(200, 300)` tick）
	/// </summary>
	private float _charge_left = 0.0f;

	private RandomNumberGenerator _rng;

	public override void _Ready()
	{
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		var dt = (float)delta;
		if (_state == State.SUCKING)
		{
			_advance_suck(dt);
			return;
		}
		if (_state == State.CHARGING)
		{
			_charge_left -= dt;
			if (_charge_left <= 0.0f)
			{
				_charge_left = 0.0f;
				_state = State.READY;
			}
			return;
		}
		_advance_ready(dt);
	}

	#region 内部

	/// <summary>
	/// READY：按原版逐 tick 掷 `Rand(50) == 0`（不是按帧，避免帧率改概率）
	/// </summary>
	public void _advance_ready(float dt)
	{
		float tick = 1.0f / TICKS_PER_SECOND;
		_tick_acc += dt;
		while (_tick_acc >= tick)
		{
			_tick_acc -= tick;
			if (_rng.RandiRange(0, 49) != 0)
			{
				continue;
			}
			if (_another_magnet_sucking())
			{
				continue;
			}
			if (_try_suck())
			{
				return;
			}
		}
	}

	/// <summary>
	/// 场上有没有别的吸金菇刚起手（原版 `!IsAGoldMagnetAboutToSuck()`）
	/// </summary>
	public bool _another_magnet_sucking()
	{
		var parent = plant != null ? plant.get_effect_layer() : null;
		if (parent == null)
		{
			return false;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant other || other == plant)
			{
				continue;
			}
			if (other.behavior is PlantCoinMagnetComponent magnet
				&& magnet._state == State.SUCKING
				&& magnet._suck_elapsed < ABOUT_TO_SUCK_SECONDS)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 问一句战斗场景「有没有能吸的钱」；吸到才播动作。返回有没有吸到
	/// </summary>
	public bool _try_suck()
	{
		var payload = CoreEvents.emit(CoreEvents.BATTLE_COIN_MAGNET_REQUESTED, new GodotDictionary
		{
			{ (Variant)"position", (Variant)plant.Position },
			{ (Variant)"plant", (Variant)plant },
		});
		if (payload == null || !payload.ContainsKey("found") || !payload["found"].AsBool())
		{
			return false;
		}
		_state = State.SUCKING;
		_suck_left = param("suck_seconds", 0.6f).AsSingle();
		_suck_elapsed = 0.0f;
		plant.play_animation(ATTRACT_ANIM, false, ATTRACT_FPS / Plant.REANIM_FPS,
				Plant.SHORT_BLEND_SECONDS);
		return true;
	}

	/// <summary>
	/// 吸钱动作播完：回待机，进 `RandRangeInt(200, 300)` 的充能
	/// </summary>
	public void _advance_suck(float dt)
	{
		_suck_elapsed += dt;
		_suck_left -= dt;
		if (_suck_left > 0.0f)
		{
			return;
		}
		_suck_left = 0.0f;
		plant.play_idle(Plant.SHORT_BLEND_SECONDS);
		_state = State.CHARGING;
		_charge_left = ticks_to_seconds(_rng.RandiRange(CHARGE_MIN_TICKS, CHARGE_MAX_TICKS));
	}

	#endregion
}
