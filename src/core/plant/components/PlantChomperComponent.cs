using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 大嘴花：照原版 `Plant::UpdateChomper()` 的四个状态（READY / BITING / DIGESTING / SWALLOWING）。
///
/// 节拍（全部是原版 tick 口径，100 tick/s）：
///   · 待机：同行前方 `Rect(mX + 80, mY, 40, mHeight)` 里出现目标（还要过
///     `EffectedByDamage(GROUND | DOG)`、且目标必须还有头）→ 播 `anim_bite`（24 fps）并等 **70 tick**；
///   · 咬下那一帧（原版 `mStateCountdown == 0`）**重新找一次目标**：咬之前那 0.7 秒里目标可能已走开 /
///     被别的植物打死，原版此刻找不到就走 `BITING_MISSED`（咬空），找到就吞掉；
///   · 吞掉之后**等咬合动画播完**（原版 `mLoopCount &gt; 0`）才切 `anim_chew`（15 fps）；
///   · 消化 **4000 tick**（40 秒）→ `anim_swallow`（12 fps，一次性）→ 回待机；
///   · 咬空则播完咬合动画直接回待机，**不进消化**（原版 `BITING_MISSED` 分支）。
///
/// 咬下时的目标是「咬下这一刻」重新找的那一只，不再用 0.7 秒前锁定的那只。
/// 巨人 / 冰车这类原版只咬 40 点、走 `BITING_MISSED` 的特殊种等它们接进来再补分支。
///
/// 移植自 `src/core/plant/components/plant_chomper_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantChomperComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `mStateCountdown = 70`：起手到咬下
	/// </summary>
	public const int BITE_TICKS = 70;

	/// <summary>
	/// 原版消化 `mStateCountdown = 4000`
	/// </summary>
	public const int DIGEST_TICKS = 4000;

	/// <summary>
	/// 原版 `GetPlantAttackRect(WEAPON_PRIMARY)` 的大嘴花分支：`Rect(mX + 80, mY, 40, mHeight)`
	/// </summary>
	public static readonly Rect2 BITE_RECT = new Rect2(new Vector2(80.0f, 0.0f), new Vector2(40.0f, 80.0f));

	/// <summary>
	/// 原版 `FindTargetZombie()`：目标正在啃东西 / 大嘴花自己在咬时，攻击框左扩 60
	/// </summary>
	public const float BITE_EXTRA_RANGE = 60.0f;

	/// <summary>
	/// 原版 `GetDamageRangeFlags()`：`DAMAGES_GROUND | DAMAGES_DOG`
	/// </summary>
	public const int BITE_DAMAGE_FLAGS = (DamageRangeFlags.GROUND | DamageRangeFlags.DOG);

	/// <summary>
	/// 原版 `PlayBodyReanim("anim_bite", ..., 24.0f)` / `anim_chew` 15 / `anim_swallow` 12
	/// </summary>
	public const float BITE_ANIM_FPS = 24.0f;

	public const float CHEW_ANIM_FPS = 15.0f;

	public const float SWALLOW_ANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `PlayBodyReanim()` 的 `theBlendTime`：咬合 / 吞咽 / 回待机都是 20 tick，咀嚼是 0。
	///
	/// 待机是 36 px 量级的整颗头呼吸摆动，硬切到 `bite` 第 0 帧会在一帧里把脑袋拽回起始姿势
	/// （实测 14~36 px，正值「遇到僵尸」那一拍，看着就是动画断了一下）。
	/// </summary>
	public const float TRANSITION_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FOLEY_BIGCHOMP`：咬下那一下（咬中 / 咬空都响）
	/// </summary>
	public const string BIG_CHOMP_SOUND = "res://pak/sounds/bigchomp.ogg";

	/// <summary>
	/// 原版 `FOLEY_SPLAT`：只咬得动 40 点的硬目标（巨人 / 冰车…）
	/// </summary>
	public const string SPLAT_SOUND = "res://pak/sounds/splat.ogg";

	/// <summary>
	/// 原版对巨人 / 冰车 / 投石车 / 雪橇队只咬 40 点（否则一口吞）
	/// </summary>
	public const int HARD_TARGET_DAMAGE = 40;

	public enum State
	{
		READY,
		BITING,
		BITE_SETTLED,
		DIGESTING,
		SWALLOWING,
	}

	private State _state = State.READY;

	/// <summary>
	/// 当前阶段的剩余秒数（BITING 是咬下倒计时；BITE_SETTLED 是「咬合动画剩余」；
	/// DIGESTING 是消化剩余；SWALLOWING 是吞咽动画剩余）
	/// </summary>
	private float _countdown = 0.0f;

	/// <summary>
	/// 这一咬有没有咬中（决定咬合动画播完是进消化还是回待机）
	/// </summary>
	private bool _bite_hit = false;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:55");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:59");
	}

	#region 状态机

	/// <summary>
	/// 起手：播 `anim_bite`（24 fps），70 tick 后咬下
	/// </summary>
	public void _start_bite()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:89");
	}

	/// <summary>
	/// 咬下那一帧：重新找目标 → 吞 / 只咬 40 / 咬空；咬合动画播完再决定下一步
	/// </summary>
	public void _resolve_bite()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:97");
	}

	/// <summary>
	/// 吞下：消化 40 秒，循环 `anim_chew`（15 fps）
	/// </summary>
	public void _start_digest()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:117");
	}

	/// <summary>
	/// 消化完：吞下去（`anim_swallow` 一次性，12 fps），播完回待机
	/// </summary>
	public void _start_swallow()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:124");
	}

	/// <summary>
	/// 咬空 / 吞完：回待机（原版 `PlayIdleAnim()`，同样带 20 tick 混合）
	/// </summary>
	public void _finish_ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:131");
	}

	#endregion

	#region 查询

	/// <summary>
	/// 攻击框里的目标：同行、还有头、过伤害范围位，取最靠前（x 最小）的一只
	///
	/// 原版 `FindTargetZombie()` 对土豆雷 / 大嘴花 / 缠绕草会跳过 `!mHasHead` 的僵尸 —— 没头的吞不下去。
	/// </summary>
	public Zombie find_target(float extra_range = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:141");
	}

	/// <summary>
	/// 一口吞不掉的（原版 `ZOMBIE_GARGANTUAR` / `REDEYE_GARGANTUAR` / `IsVehicle()`：冰车 / 投石车 / 雪橇队）
	/// </summary>
	public bool _is_hard_target(Zombie zombie)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:163");
	}

	#endregion

	#region 演出

	/// <summary>
	/// 播一段动作动画：速度按「原版 fps × 源帧长」，30 fps 的源也不会播快
	///
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, float fps, bool loop = false, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:177");
	}

	/// <summary>
	/// 这段动作播完要多久（取不到就按 0 处理，免得卡在中间态）
	/// </summary>
	public float _action_seconds(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:190");
	}

	public float _fps_for(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:205");
	}

	/// <summary>
	/// 动画的源帧长（秒）；取不到按 12 fps 兜底
	/// </summary>
	public float _animation_step(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:217");
	}

	/// <summary>
	/// 原版 `mApp-&gt;PlayFoley(FoleyType::FOLEY_BIGCHOMP)`
	/// </summary>
	public void _play_big_chomp()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_chomper_component.gd:225");
	}

	#endregion
}
