using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 三叶草：照原版 `Plant::UpdateBlover()` + `DoSpecial()` 的 `SEED_BLOVER` 分支。
///
/// 种下先播 `anim_blow`（一次性、18 fps），0.5 秒后：
///   · `mBoard-&gt;mFogBlownCountDown = 4000` —— 雾被推到棋盘右侧，前 20 秒全透、
///     后 20 秒慢慢滑回来（见 `BattleMap.blow_fog()`）；
///   · 全场 `IsFlying()` 的僵尸 `mBlowingAway = true`（气球僵尸往右上飞走）。
/// 吹完自己消失（原版这个对象留在场上不再复位，这里按玩家预期收掉）。
///
/// 原版还有 `SOUND_BLOVER` 与 `mFogOffset` 的逐帧缓动；音效接、缓动在 `BattleMap` 里。
///
/// 移植自 `src/core/plant/components/plant_blover_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantBloverComponent : PlantBehaviorComponent
{
	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps；原版三叶草 `anim_blow` 按 18 fps 播
	/// </summary>
	public const float BLOW_FPS = 18.0f;

	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FOLEY_BLOVER`
	/// </summary>
	public const string BLOVER_SOUND = "res://pak/sounds/blover.ogg";

	/// <summary>
	/// 吹完到消失的缓冲（让吹风动画播完）
	/// </summary>
	public const float DISMISS_DELAY = 0.6f;

	private float _fuse = 0.5f;

	private float _fog_blow_seconds = 40.0f;

	private float _left = 0.0f;

	private bool _blown = false;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_fuse = param("fuse", 0.5f).AsSingle();
		_fog_blow_seconds = param("fog_blow_seconds", 40.0f).AsSingle();
		_left = _fuse;
	}

	public override void _Ready()
	{
		Callable.From(_play_blow).CallDeferred();
	}

	public override void _Process(double delta)
	{
		if (_blown || !is_active())
		{
			return;
		}
		_left -= (float)delta;
		if (_left <= 0.0f)
		{
			_blow();
		}
	}

	public void _play_blow()
	{
		if (!is_active())
		{
			return;
		}
		var anim_name = definition != null ? definition.get_animation_name("blow") : new StringName("");
		if (anim_name != "")
		{
			plant.play_animation(anim_name, false, BLOW_FPS / REANIM_FPS);
		}
	}

	/// <summary>
	/// 原版 `BlowAwayFliers()`：吹飞全部飞行僵尸 + 把雾推走；吹完**留在场上**换 `anim_loop`
	/// </summary>
	public void _blow()
	{
		_blown = true;
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(BLOVER_SOUND));
		foreach (Zombie zombie in get_zombies())
		{
			if (zombie.is_flying())
			{
				zombie.blow_away();
			}
		}
		var map = plant.find_battle_map();
		if (map.VariantType == Variant.Type.Object && map.AsGodotObject().HasMethod("blow_fog"))
		{
			map.AsGodotObject().Call("blow_fog", _fog_blow_seconds);
		}
		// 原版 `UpdateBlover()`：`mLoopCount > 0` 后把当前动作换成 `anim_loop` 循环，植株不移除
		var loop_name = definition != null ? definition.get_animation_name("loop") : new StringName("");
		if (loop_name != "")
		{
			plant.play_animation(loop_name, true, 12.0f / REANIM_FPS, Plant.TRANSITION_BLEND_SECONDS);
		}
		else
		{
			plant.play_idle(Plant.TRANSITION_BLEND_SECONDS);
		}
	}
}
