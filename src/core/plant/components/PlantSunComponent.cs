using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 产阳光植物（向日葵 / 以后的双子向日葵、阳光菇）：照原版 `Plant::UpdateProductionPlant()`。
///
/// 节拍（原版口径，100 tick/s）：
///   · 出场时 `mLaunchCounter = RandRangeInt(300, 1250)`（3~12.5 秒后第一颗）；
///   · 之后每次 `RandRangeInt(mLaunchRate - 150, mLaunchRate)`（向日葵 23.5~25 秒）。
///
/// 阳光落在哪：原版 `AddCoin(mX, mY, COIN_SUN, COIN_MOTION_FROM_PLANT)`，60x60 框左上角
/// = 格子左上角；本项目的 `Sun` 根节点是 reanim 原点（框中心），所以偏移 `(30, 30)`。
///
/// 冒阳光前整株会亮一下（原版 `Plant::UpdateProductionPlant()` 的 `mEatenFlashCountdown`）：
///   · 倒数 100 tick（1 秒）内 `TodAnimateCurve(100, 0, mLaunchCounter, 0, 100, LINEAR)`，
///     即从 0 线性爬到 100，冒的那一刻最亮；
///   · 冒完每 tick 掉 1（`mEatenFlashCountdown--`），再用 1 秒褪掉；
///   · 亮度 = `ClampInt(mEatenFlashCountdown * 3, 0, 255)`，喂给 `Plant.set_flash()` 的 additive。
/// 原版是整株 additive 提亮，看起来就是向日葵「深呼吸憋着光」再吐一颗阳光。
///
/// 本组件不持有阳光层、也不认识 `BattleManager`：发一条 `battle.sun_spawn_requested` 事件，
/// 由战斗场景把它交给阳光生成器（账本仍然只有 `SeedBank` 一份）。
///
/// 移植自 `src/core/plant/components/plant_sun_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantSunComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 首颗的最短 / 最长等待（原版 `RandRangeInt(300, 1250)`）
	/// </summary>
	public const int FIRST_PRODUCE_MIN_TICKS = 300;

	public const int FIRST_PRODUCE_MAX_TICKS = 1250;

	/// <summary>
	/// 后续每颗的随机提前量（原版 `mLaunchCounter = RandRangeInt(mLaunchRate - 150, mLaunchRate)`）
	/// </summary>
	public const int PRODUCE_JITTER_TICKS = 150;

	/// <summary>
	/// 阳光根节点相对植物原点的偏移（原版 60x60 框左上 → 框中心）
	/// </summary>
	public static readonly Vector2 SUN_OFFSET = new Vector2(30.0f, 30.0f);

	/// <summary>
	/// 冒阳光前开始憋亮的窗口（原版 `if (mLaunchCounter &lt;= 100)`）
	/// </summary>
	public const float FLASH_WINDOW_TICKS = 100.0f;

	/// <summary>
	/// 憋亮的峰值（原版那条曲线的上界，也是 `mEatenFlashCountdown` 的最大值）
	/// </summary>
	public const float FLASH_PEAK_TICKS = 100.0f;

	/// <summary>
	/// 每 tick 的亮度增量（原版 `mEatenFlashCountdown * 3`，上限 255）
	/// </summary>
	public const float FLASH_GRAYNESS_PER_TICK = 3.0f;

	/// <summary>
	/// additive 强度的上限口径（原版灰度是 0~255）
	/// </summary>
	public const float FLASH_FULL_GRAYNESS = 255.0f;

	/// <summary>
	/// 原版 `UpdateSunShroom()`：`FOLEY_PLANTGROW`
	/// </summary>
	public const string GROW_SOUND = "res://pak/sounds/plantgrow.ogg";

	/// <summary>
	/// 原版 `UpdateProductionPlant()` 冒阳光那一下：`FOLEY_SPAWN_SUN`
	///
	/// 查 `Sexy.TodLib/TodFoley.cpp` 的映射表，`FOLEY_SPAWN_SUN` 挂的就是 `SOUND_THROW`
	/// （和射手开火同一个采样，不是缺失素材）。
	/// </summary>
	public const string SPAWN_SUN_SOUND = "res://pak/sounds/throw.ogg";

	/// <summary>
	/// 原版 `PlayBodyReanim("anim_grow", ..., 12.0f)` / `anim_bigidle` 12~15 fps
	/// </summary>
	public const float GROW_ANIM_FPS = 12.0f;

	public const float BIG_IDLE_RATE_MIN = 12.0f;

	public const float BIG_IDLE_RATE_MAX = 15.0f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 阳光菇小形态的影子缩放（原版 `Plant::DrawShadow()` 的 `STATE_SUNSHROOM_SMALL`）
	/// </summary>
	public const float SMALL_SHADOW_SCALE = 0.5f;

	private int _sun_value = 25;

	/// <summary>
	/// 一次冒几颗（双胞向日葵 = 2，其余 1）
	/// </summary>
	private int _sun_count = 1;

	/// <summary>
	/// 长大后的面值（阳光菇 15 → 25）
	/// </summary>
	private int _big_sun_value = 25;

	/// <summary>
	/// 距长大还有多少秒（&lt;= 0 = 不会长大）
	/// </summary>
	private float _grow_left = 0.0f;

	private bool _grown = true;

	private bool _growing = false;

	/// <summary>
	/// 生长动画的兜底计时（动画缺失时也能长大）
	/// </summary>
	private float _grow_anim_left = 0.0f;

	private float _countdown = 0.0f;

	/// <summary>
	/// 现在有多亮（单位 tick，0~100）；原版 `mEatenFlashCountdown`
	/// </summary>
	private float _flash_ticks = 0.0f;

	private RandomNumberGenerator _rng;

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:70");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:80");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:89");
	}

	/// <summary>
	/// 冒阳光前的白闪（原版 `mEatenFlashCountdown`）：先爬到峰值，再每 tick 掉 1
	/// </summary>
	public void _update_flash(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:119");
	}

	#region 内部

	/// <summary>
	/// 阳光菇的影子跟着生长状态缩放（原版 `Plant::DrawShadow()`）：
	/// 小形态 0.5、生长动画里按 `mAnimTime` 从 0.5 线性到 1.0、长成后 1.0。
	/// 其余产阳光植物（向日葵 / 双胞）`_grown` 恒真，落到 1.0，等于不动。
	/// </summary>
	public void _update_shadow()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:134");
	}

	/// <summary>
	/// 到点长大：播 `grow`（原版 `UpdateSunShroom()` 的 SMALL → GROWING），期间停产出
	/// </summary>
	public void _start_grow()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:151");
	}

	/// <summary>
	/// 生长动画兜底：动画缺失 / 信号丢了也能在 1 秒后长大
	/// </summary>
	public void _advance_grow_anim(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:162");
	}

	/// <summary>
	/// 长成：换 `bigidle` 循环，面值升到 25
	/// </summary>
	public void _finish_grow()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:169");
	}

	public void _on_animation_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:181");
	}

	/// <summary>
	/// 播一个动作（没有该动作时静默返回 false）
	///
	/// [param blend_seconds] 换动作的姿势混合（原版 `UpdateSunShroom()` 的 `theBlendTime = 10`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:191");
	}

	/// <summary>
	/// 冒一颗：位置是板坐标（阳光层的局部坐标与之一致），生成与入账归战斗场景
	///
	/// 双胞向日葵照原版一次 `AddCoin` 两枚、**位置完全相同**（`COIN_MOTION_FROM_PLANT` 各给一套
	/// 随机初速，两枚自然散开），所以这里也只循环发同一个点，不额外加偏移。
	/// </summary>
	public void _produce()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_sun_component.gd:205");
	}

	#endregion
}
