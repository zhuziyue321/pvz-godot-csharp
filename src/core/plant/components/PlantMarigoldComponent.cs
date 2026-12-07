using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 金盏花：照原版 `Plant::UpdateProductionPlant()` 的「产钱」那一支。
///
/// 节拍与向日葵同源（`mLaunchRate = 2500` = 25 秒）：
///   · 出场 `mLaunchCounter = RandRangeInt(300, 1250)`（3~12.5 秒后第一枚）；
///   · 之后每 `RandRangeInt(mLaunchRate - 150, mLaunchRate)`（23.5~25 秒）；
///   · 冒钱前 1 秒整株 additive 提亮（同 `mEatenFlashCountdown`）。
///
/// 币种：原版 `Rand(100) &lt; 10 ? COIN_GOLD : COIN_SILVER`（10% 金币 / 90% 银币），
/// 运动是 `COIN_MOTION_COIN`（往上抛、落到草坪上等玩家点）。
///
/// 本组件不持有金币层：发 `battle.coin_spawn_requested` 事件，由战斗场景换算屏幕坐标、
/// 生成 `SilverCoin` / `GoldCoin` 并记账（账本仍然只有一处）。
///
/// 移植自 `src/core/plant/components/plant_marigold_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantMarigoldComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 首枚的等待区间（原版 `RandRangeInt(300, 1250)`）
	/// </summary>
	public const int FIRST_PRODUCE_MIN_TICKS = 300;

	public const int FIRST_PRODUCE_MAX_TICKS = 1250;

	/// <summary>
	/// 后续每枚的随机提前量（原版 `RandRangeInt(mLaunchRate - 150, mLaunchRate)`）
	/// </summary>
	public const int PRODUCE_JITTER_TICKS = 150;

	/// <summary>
	/// 金币概率（原版 `Rand(100) &lt; 10`）
	/// </summary>
	public const int GOLD_CHANCE = 10;

	/// <summary>
	/// 冒钱前开始憋亮的窗口（原版 `if (mLaunchCounter &lt;= 100)`）
	/// </summary>
	public const float FLASH_WINDOW_TICKS = 100.0f;

	public const float FLASH_PEAK_TICKS = 100.0f;

	/// <summary>
	/// 亮度 = `mEatenFlashCountdown * 3`（0~255）
	/// </summary>
	public const float FLASH_GRAYNESS_PER_TICK = 3.0f;

	public const float FLASH_FULL_GRAYNESS = 255.0f;

	/// <summary>
	/// 钱从植株上冒出来的位置（原版 `AddCoin(mX, mY, ...)`，60x60 框左上 = 格子左上；
	/// 这里取格子中心偏下一点，看起来像从花心掉出来）
	/// </summary>
	public static readonly Vector2 COIN_OFFSET = new Vector2(40.0f, 55.0f);

	private float _countdown = 0.0f;

	private float _flash_ticks = 0.0f;

	/// <summary>
	/// 最后一波出完后进入 `STATE_MARIGOLD_ENDING`，再产 6000 tick 就停（原版）
	/// </summary>
	private float _ending_left = -1.0f;

	private RandomNumberGenerator _rng;

	public override void _Ready()
	{
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
		int rate = definition != null ? definition.launch_rate : 2500;
		int first = _rng.RandiRange(FIRST_PRODUCE_MIN_TICKS,
				Mathf.Min(FIRST_PRODUCE_MAX_TICKS, Mathf.Max(rate, FIRST_PRODUCE_MIN_TICKS)));
		_countdown = ticks_to_seconds(first);
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		// 原版 `UpdateProductionPlant()`：`HasLevelAwardDropped()` 之后停手；
		// 金盏花另有 `STATE_MARIGOLD_ENDING` —— 最后一波出完再产 6000 tick（60 秒）就收
		if (plant != null && plant.is_level_award_dropped())
		{
			plant.set_flash(0.0f);
			return;
		}
		var dt = (float)delta;
		if (_advance_ending(dt))
		{
			return;
		}
		_countdown -= dt;
		_update_flash(dt);
		if (_countdown > 0.0f)
		{
			return;
		}
		_produce();
		int rate = definition != null ? definition.launch_rate : 2500;
		_countdown = ticks_to_seconds(rate - _rng.RandiRange(0, PRODUCE_JITTER_TICKS));
	}

	/// <summary>
	/// 最后一波出完之后再产 6000 tick（原版 `STATE_MARIGOLD_ENDING` 的 `mStateCountdown = 6000`）
	///
	/// 返回 true = 已经收工，这一帧不再产钱。
	/// </summary>
	public bool _advance_ending(float delta)
	{
		if (plant == null)
		{
			return false;
		}
		var flow = plant.find_battle_flow();
		if (flow.VariantType != Variant.Type.Object
				|| !flow.AsGodotObject().Get("all_waves_are_spawned").AsBool())
		{
			return false;
		}
		if (_ending_left < 0.0f)
		{
			_ending_left = 60.0f;
		}
		_ending_left -= delta;
		if (_ending_left > 0.0f)
		{
			return false;
		}
		plant.set_flash(0.0f);
		return true;
	}

	/// <summary>
	/// 冒钱前的白闪（与向日葵同一套 `mEatenFlashCountdown` 口径）
	/// </summary>
	public void _update_flash(float delta)
	{
		float window = ticks_to_seconds(FLASH_WINDOW_TICKS);
		if (_countdown <= window)
		{
			float ramp = Mathf.Clamp(1.0f - _countdown / window, 0.0f, 1.0f);
			_flash_ticks = Mathf.Max(_flash_ticks, ramp * FLASH_PEAK_TICKS);
		}
		_flash_ticks = Mathf.Max(_flash_ticks - delta * TICKS_PER_SECOND, 0.0f);
		plant.set_flash(Mathf.Clamp(_flash_ticks * FLASH_GRAYNESS_PER_TICK / FLASH_FULL_GRAYNESS,
				0.0f, 1.0f));
	}

	/// <summary>
	/// 冒一枚：先定币种，再交给战斗场景生成（屏幕坐标换算与入账都在那边）
	/// </summary>
	public void _produce()
	{
		if (plant == null)
		{
			return;
		}
		var kind = _rng.RandiRange(0, 99) < GOLD_CHANCE ? new StringName("gold") : new StringName("silver");
		CoreEvents.emit(CoreEvents.BATTLE_COIN_SPAWN_REQUESTED, new GodotDictionary
		{
			{ (Variant)"position", (Variant)(plant.Position + COIN_OFFSET) },
			{ (Variant)"kind", (Variant)kind },
			{ (Variant)"plant", (Variant)plant },
		});
	}
}
