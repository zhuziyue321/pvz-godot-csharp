using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 萝卜伞（雨伞叶）：保护自己周围 3×3 格的植物，挡下蹦极僵尸的空降抓取。
///
/// 原版口径：
///   · `Board::FindUmbrellaPlant()`：行差 / 列差都 ≤ 1（`GridInRange(..., 1, 1)`）；
///   · `Zombie::BungeeLanding()`：落到目标格前先找伞；找到就播 `SOUND_BOING` +
///     `FOLEY_UMBRELLA`，伞播 `anim_block`，蹦极直接改回 `PHASE_BUNGEE_RISING`，不抓植物；
///   · 投石车的篮球落到伞上也会被弹开（投石车僵尸已有 `ZombieCatapultComponent`、5-6 起会出场，
///     但「篮球撞伞弹开」这一支还没接，见 `docs/模块/僵尸.md`）。
///
/// 本组件不持有别的植物 / 僵尸，只回答「这格在不在我的保护圈里」并在被挡时播一下动作。
///
/// 移植自 `src/core/plant/components/plant_umbrella_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantUmbrellaComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 保护半径（原版 `GridInRange(..., 1, 1)`）
	/// </summary>
	public const int PROTECT_RANGE = 1;

	/// <summary>
	/// `anim_block` 原版按 12 fps 播一遍（R2GA 的 `.tres` 就是 12 fps）
	/// </summary>
	public const float BLOCK_FPS = 12.0f;

	/// <summary>
	/// 挡下时的「弹开」音效（原版 `SOUND_BOING` + `FOLEY_UMBRELLA`）
	/// </summary>
	public const string BOUNCE_SOUND = "res://pak/sounds/boing.ogg";

	private bool _blocking = false;

	/// <summary>
	/// 挡下动作还剩多少秒（逻辑计时，不依赖动画信号）
	/// </summary>
	private float _block_left = 0.0f;

	public override void _Process(double delta)
	{
		if (!_blocking)
		{
			return;
		}
		_block_left -= (float)delta;
		if (_block_left > 0.0f)
		{
			return;
		}
		_block_left = 0.0f;
		_blocking = false;
		if (plant != null && IsInstanceValid(plant) && plant.is_alive())
		{
			plant.play_idle(Plant.TRANSITION_BLEND_SECONDS);
		}
	}

	/// <summary>
	/// 这一格在不在保护圈里（含斜对角，行 / 列差都 ≤ 1）
	/// </summary>
	public bool protects_cell(int lane_, int col_)
	{
		if (!is_active() || plant == null)
		{
			return false;
		}
		return Mathf.Abs(lane_ - plant.lane) <= PROTECT_RANGE
				&& Mathf.Abs(col_ - plant.col) <= PROTECT_RANGE;
	}

	/// <summary>
	/// 挡下蹦极 / 投石车：播 `block`（播完回 idle），补一声 boing
	/// </summary>
	public void block()
	{
		if (plant == null || !is_active())
		{
			return;
		}
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(BOUNCE_SOUND));
		if (_blocking)
		{
			return;
		}
		_blocking = true;
		var anim_name = definition != null ? definition.get_animation_name("block") : new StringName("");
		if (anim_name == "")
		{
			_blocking = false;
			return;
		}
		// `BLOCK_FPS` 与素材的 12 fps 相同 → 1.0 倍速（原版同样按原速播一遍）
		float speed = 1.0f;
		float clip = plant.clip_seconds(anim_name);
		_block_left = clip > 0.0f ? clip : 0.3f;
		plant.play_animation(anim_name, false, speed, Plant.SHORT_BLEND_SECONDS);
	}
}
