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

	/// <summary>
	/// 本次生长动画的总时长（影子进度按它算，不读播放头）
	/// </summary>
	private float _grow_anim_total = 0.0f;

	private float _countdown = 0.0f;

	/// <summary>
	/// 现在有多亮（单位 tick，0~100）；原版 `mEatenFlashCountdown`
	/// </summary>
	private float _flash_ticks = 0.0f;

	private RandomNumberGenerator _rng;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_sun_value = Mathf.Max(param("sun_value", 25).AsInt32(), 1);
		_sun_count = Mathf.Max(param("sun_count", 1).AsInt32(), 1);
		_big_sun_value = Mathf.Max(param("big_sun_value", _sun_value).AsInt32(), 1);
		_grow_left = param("grow_time", 0.0f).AsSingle();
		_grown = _grow_left <= 0.0f;
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
	}

	/// <summary>
	/// 是否已经长成（原版 `mState == STATE_SUNSHROOM_BIG`）。
	///
	/// 僵尸豌豆打不到「小的阳光菇」（`Projectile::FindCollisionTargetPlant()` 的矮植物表），
	/// 生长动画期间还按小的算。
	/// </summary>
	public bool is_big()
	{
		return _grown;
	}

	public override void _Ready()
	{
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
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
		_update_shadow();
		// 我是僵尸：纸板向日葵不产阳光，改成被啃掉血时掉（`IzombieDirector._on_plant_damaged()`）
		if (plant != null && plant.paper_plant)
		{
			return;
		}
		// 原版 `UpdateProductionPlant()` 开头：`if (mBoard->HasLevelAwardDropped()) return;`
		if (plant != null && plant.is_level_award_dropped())
		{
			plant.set_flash(0.0f);
			return;
		}
		var dt = (float)delta;
		if (_growing)
		{
			_advance_grow_anim(dt);
			return;
		}
		if (!_grown)
		{
			_grow_left -= dt;
			if (_grow_left <= 0.0f)
			{
				_start_grow();
				return;
			}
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
	/// 冒阳光前的白闪（原版 `mEatenFlashCountdown`）：先爬到峰值，再每 tick 掉 1
	/// </summary>
	public void _update_flash(float delta)
	{
		float window = ticks_to_seconds(FLASH_WINDOW_TICKS);
		if (_countdown <= window)
		{
			// TodAnimateCurve(100, 0, mLaunchCounter, 0, 100, LINEAR)：越接近 0 越亮
			float ramp = Mathf.Clamp(1.0f - _countdown / window, 0.0f, 1.0f);
			_flash_ticks = Mathf.Max(_flash_ticks, ramp * FLASH_PEAK_TICKS);
		}
		_flash_ticks = Mathf.Max(_flash_ticks - delta * TICKS_PER_SECOND, 0.0f);
		plant.set_flash(Mathf.Clamp(_flash_ticks * FLASH_GRAYNESS_PER_TICK / FLASH_FULL_GRAYNESS,
				0.0f, 1.0f));
	}

	#region 内部

	/// <summary>
	/// 阳光菇的影子跟着生长状态缩放（原版 `Plant::DrawShadow()`）：
	/// 小形态 0.5、生长动画里按 `mAnimTime` 从 0.5 线性到 1.0、长成后 1.0。
	/// 其余产阳光植物（向日葵 / 双胞）`_grown` 恒真，落到 1.0，等于不动。
	/// </summary>
	public void _update_shadow()
	{
		if (plant == null || plant.shadow == null)
		{
			return;
		}
		float shadow_scale = 1.0f;
		if (!_grown)
		{
			shadow_scale = SMALL_SHADOW_SCALE;
		}
		else if (_growing && _grow_anim_total > 0.0f)
		{
			// 进度按逻辑计时算（原来读播放头，无播放器时会永远停在 0.5）
			float progress = Mathf.Clamp(1.0f - _grow_anim_left / _grow_anim_total, 0.0f, 1.0f);
			shadow_scale = SMALL_SHADOW_SCALE + (1.0f - SMALL_SHADOW_SCALE) * progress;
		}
		plant.shadow.set_scale_factor(shadow_scale);
	}

	/// <summary>
	/// 到点长大：播 `grow`（原版 `UpdateSunShroom()` 的 SMALL → GROWING），期间停产出
	/// </summary>
	public void _start_grow()
	{
		_growing = true;
		float speed = GROW_ANIM_FPS / REANIM_FPS;
		_grow_anim_left = _role_seconds("grow", speed, 1.0f);
		_grow_anim_total = _grow_anim_left;
		plant.set_flash(0.0f);
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(GROW_SOUND));
		play_action("grow", false, speed, Plant.SHORT_BLEND_SECONDS);
	}

	/// <summary>
	/// 生长动画兜底：动画缺失 / 信号丢了也能在 1 秒后长大
	/// </summary>
	public void _advance_grow_anim(float delta)
	{
		_grow_anim_left -= delta;
		if (_grow_anim_left <= 0.0f)
		{
			_finish_grow();
		}
	}

	/// <summary>
	/// 长成：换 `bigidle` 循环，面值升到 25
	/// </summary>
	public void _finish_grow()
	{
		if (!_growing)
		{
			return;
		}
		_growing = false;
		_grown = true;
		_sun_value = _big_sun_value;
		// 之后 `play_idle()`（含眨眼回待机）都站大形态
		plant.idle_role = "bigidle";
		float rate = _rng.RandfRange(BIG_IDLE_RATE_MIN, BIG_IDLE_RATE_MAX) / REANIM_FPS;
		bool played = play_action("bigidle", true, rate, Plant.SHORT_BLEND_SECONDS);
		// `bigidle` 是直连播的：把状态机对齐回 `idle`，待机眨眼才会照常起
		// （眨眼叠的是小体型 `blink`，大形态能看到一帧小眼睛；原版靠挂到 `Anim_face` 轨道规避）
		if (played && plant.anim_state != null)
		{
			plant.anim_state.mark_state(PlantDef.ROLE_IDLE, definition.get_animation_name("bigidle"));
		}
	}

	/// <summary>
	/// 某角色按给定倍速播完要几秒（按动画资源时长折算；读不到用 [param fallback]）
	/// </summary>
	public float _role_seconds(StringName role, float speed, float fallback)
	{
		if (definition == null || plant == null)
		{
			return fallback;
		}
		float clip = plant.clip_seconds(definition.get_animation_name(role));
		if (clip <= 0.0f)
		{
			return fallback;
		}
		return clip / Mathf.Max(speed, 0.01f);
	}

	/// <summary>
	/// 播一个动作（没有该动作时静默返回 false）
	///
	/// [param blend_seconds] 换动作的姿势混合（原版 `UpdateSunShroom()` 的 `theBlendTime = 10`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		if (definition == null || plant == null)
		{
			return false;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == "")
		{
			return false;
		}
		return plant.play_animation(anim_name, loop, speed, blend_seconds);
	}

	/// <summary>
	/// 冒一颗：位置是板坐标（阳光层的局部坐标与之一致），生成与入账归战斗场景
	///
	/// 双胞向日葵照原版一次 `AddCoin` 两枚、**位置完全相同**（`COIN_MOTION_FROM_PLANT` 各给一套
	/// 随机初速，两枚自然散开），所以这里也只循环发同一个点，不额外加偏移。
	/// </summary>
	public void _produce()
	{
		// 原版 `UpdateProductionPlant()`：先 `PlayFoley(FOLEY_SPAWN_SUN)` 再生成
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(SPAWN_SUN_SOUND), 0.0f, "foley_spawn_sun");
		for (int index = 0; index < _sun_count; index++)
		{
			CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
			{
				{ (Variant)"position", (Variant)(plant.Position + SUN_OFFSET) },
				{ (Variant)"value", (Variant)_sun_value },
				{ (Variant)"scale", (Variant)(_grown ? 1.0f : 0.5f) },
				{ (Variant)"plant", (Variant)plant },
			});
		}
	}

	#endregion
}
