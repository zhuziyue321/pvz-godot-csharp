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
		if (_exploded)
		{
			return;
		}
		_exploded = true;
		// 抖动收掉，免得铺火的起点跟着偏
		if (plant != null && plant.animator != null)
		{
			plant.animator.Position = Vector2.Zero;
		}
		_play_sound(IGNITE_SOUND);
		_play_sound(JUICY_SOUND);
		_burn_row();
		_spawn_fwoosh();
		_shake_board();
		if (plant != null && IsInstanceValid(plant))
		{
			plant.die();
		}
	}

	/// <summary>
	/// 原版 `Plant::BurnRow(mRow)`：整行僵尸全部烧死（不限 x），顺带清掉这一行的冰道
	/// </summary>
	public void _burn_row()
	{
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.lane != plant.lane && !zombie.is_boss())
			{
				continue;
			}
			zombie.apply_burn(plant);
		}
		// 原版 `Plant::BurnRow()` 之后 `mIceTimer[mRow] = min(...,20)`：这一行的冰道立刻化掉
		var map = plant != null ? plant.find_battle_map() : default;
		if (map.VariantType == Variant.Type.Object && map.AsGodotObject().HasMethod("melt_ice_row"))
		{
			map.AsGodotObject().Call("melt_ice_row", plant.lane);
		}
	}

	/// <summary>
	/// 整行 12 团火（挂战场层，跟着这一行的 y 铺开）
	/// </summary>
	public void _spawn_fwoosh()
	{
		var parent = plant != null ? plant.GetParent() : null;
		if (parent == null)
		{
			return;
		}
		int z = plant.ZIndex + 1;
		for (int index = 0; index < FWOOSH_COUNT; index++)
		{
			var at = new Vector2(FWOOSH_X_OFFSET + FWOOSH_SPAN * index / (float)(FWOOSH_COUNT - 1),
					plant.Position.Y + FWOOSH_Y_OFFSET);
			OneShotEffect.spawn_fire(parent, at, z,
					FWOOSH_SWITCH_SECONDS, FWOOSH_TOTAL_SECONDS);
		}
	}
}
