using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 模仿者本体：种下后先是一株 300 血的茄子，约 3 秒后「变身」成被模仿的植物（原版 `Plant::UpdateImitater()`）。
///
/// 三段（原版 `PlantState::STATE_IMITATER_MORPHING` 那一套）：
///   ① 落地：`mStateCountdown = 200` tick（2 秒）里只是本体，**被啃掉就白种了**（原版的惩罚，
///      不要提前变身）；
///   ② 变身：`anim_explode` 以 26 fps 播一次（原版 `PlayBodyReanim("anim_explode",
///      PLAY_ONCE_AND_HOLD, 0, 26.0f)`），播到 80% 时原地撒 `PARTICLE_IMITATER_MORPH`
///      （`ShouldTriggerTimedEvent(0.8f)`）；
///   ③ 播完：发 `battle.plant_morph_requested`，由 `BattleManager.morph_plant()` 收掉本体、
///      在**同一格同一层**建被模仿的植物（洗淡，见 `Plant.set_imitater_copy()`）。
///
/// 被模仿的 id 存在宿主 `plant.imitater_target` 上（`BattleManager.place_plant()` 按卡面写入）。
/// 本体自己始终 `id = pvz:imitater`（原版 `mSeedType = SEED_IMITATER`）：被吃 / 被铲 / 被
/// 关卡清场都按本体算，变身只是「本体退场 + 目标上场」。
///
/// 移植自 `src/core/plant/components/plant_imitater_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantImitaterComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `mStateCountdown = 200` tick：先站 2 秒再变身
	/// </summary>
	public const float MORPH_TICKS = 200.0f;

	/// <summary>
	/// 原版 `PlayBodyReanim(..., 26.0f)`：变身动画 26 fps（.tres 是 48 fps 源帧，按 step 折算）
	/// </summary>
	public const float EXPLODE_FPS = 26.0f;

	/// <summary>
	/// `anim_explode` 找不到时的兜底源帧率（R2GA 默认 12 fps）
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `ShouldTriggerTimedEvent(0.8f)`：动画播到 80% 冒烟
	/// </summary>
	public const float PARTICLE_AT = 0.8f;

	/// <summary>
	/// 原版 `ImitaterMorph()` 的 `(mX + 40, mY + 40)`：一格 80x80 的正中
	/// </summary>
	public static readonly Vector2 PARTICLE_OFFSET = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 原版 `PARTICLE_IMITATER_MORPH` 的 `ImitaterClouds`：一圈慢慢胀开的雾
	///
	/// `.xml`：SpawnMinActive 1 / ParticleAlpha 1,70 0,90 / ParticleScale .3 1.2 /
	/// ParticleDuration 60 / Animated 1（2 帧）/ RandomLaunchSpin 1 / ParticleSpinSpeed 200
	/// </summary>
	public static readonly GodotDictionary MORPH_CLOUDS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ImitaterClouds.png" },
		{ (Variant)"cols", (Variant)2 },
		{ (Variant)"frames", (Variant)2 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)60 },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.2f, (Variant)1.0f } } },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.9f } } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)200.0f },
		{ (Variant)"spin_max", (Variant)200.0f },
	};

	/// <summary>
	/// 原版 `ImitaterMorph` 的 `ImitaterPuffs`：40% 起补到 10 颗、向外飞散的碎雾
	///
	/// `.xml`：SpawnMinActive 0,20 10,40 / SpawnMaxLaunched 10 / ParticleAlpha 0 1,20 /
	/// ParticleScale [0.6 .8] [1.2 1.5] / SystemAlpha 1,60 0 / Circle 半径 1~10 /
	/// ParticleDuration 60 / ParticleSpinSpeed [300 400]；`Field Away` 用「初速 + 摩擦」近似。
	/// </summary>
	public static readonly GodotDictionary MORPH_PUFFS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/ImitaterPuffs.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_min_active_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.0f, (Variant)0.2f }, (Variant)new GodotArray { (Variant)10.0f, (Variant)0.4f } } },
		{ (Variant)"duration", (Variant)60.0f },
		{ (Variant)"system_duration", (Variant)60 },
		{ (Variant)"alpha_fade_from", (Variant)0.6f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.2f } } },
		{ (Variant)"scale_start_min", (Variant)0.6f },
		{ (Variant)"scale_start_max", (Variant)0.8f },
		{ (Variant)"scale_min", (Variant)1.2f },
		{ (Variant)"scale_max", (Variant)1.5f },
		{ (Variant)"radius_min", (Variant)1.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)150.0f },
		{ (Variant)"friction_x", (Variant)0.05f },
		{ (Variant)"friction_y", (Variant)0.05f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)300.0f },
		{ (Variant)"spin_max", (Variant)400.0f },
	};

	public enum Phase
	{
		WAITING,
		MORPHING,
		DONE,
	}

	private Phase _phase = Phase.WAITING;

	/// <summary>
	/// 变身前剩下的秒数（原版 `mStateCountdown` 折成秒）
	/// </summary>
	private float _countdown = 2.0f;

	/// <summary>
	/// 变身动画名（`&lt;reanim&gt;_explode`）
	/// </summary>
	private StringName _explode_name = "";

	/// <summary>
	/// 烟雾是否已经冒过（一场只冒一次）
	/// </summary>
	private bool _puff_played = false;

	public override void _Ready()
	{
		if (plant != null && plant.animator != null)
		{
			plant.animator.Connect("animation_finished", Callable.From<StringName>(_on_animation_finished));
		}
		_countdown = ticks_to_seconds(param("morph_ticks", MORPH_TICKS).AsSingle());
		if (plant != null && plant.imitater_target == new StringName(""))
		{
			Log.Warn($"模仿者：种下时没有模仿对象，本体将一直站着（{_log_tag()}）");
			SetProcess(false);
		}
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		if (_phase == Phase.WAITING)
		{
			_countdown -= (float)delta;
			if (_countdown <= 0.0f)
			{
				_begin_morph();
			}
		}
		else if (_phase == Phase.MORPHING)
		{
			_play_puff_when_due();
		}
	}

	#region 内部

	/// <summary>
	/// 2 秒到：播 `anim_explode`（26 fps，一次不循环）；没有这条动画就直接变身
	/// </summary>
	public void _begin_morph()
	{
		_phase = Phase.MORPHING;
		if (definition == null || plant == null || plant.animator == null)
		{
			_morph();
			return;
		}
		_explode_name = definition.get_animation_name("explode");
		if (_explode_name == new StringName(""))
		{
			_morph();
			return;
		}
		var animation = plant.animator.get_animation(_explode_name);
		float step = animation != null ? (float)animation.Step : 1.0f / REANIM_FPS;
		// 原版 `PLAY_ONCE_AND_HOLD`：播完停在最后一帧，等 `mLoopCount > 0` 再收场
		if (!plant.play_animation(_explode_name, false, EXPLODE_FPS * step))
		{
			_explode_name = new StringName("");
			_morph();
		}
	}

	/// <summary>
	/// 动画播到 80%：原版 `ShouldTriggerTimedEvent(0.8f)` → `PARTICLE_IMITATER_MORPH`
	/// </summary>
	public void _play_puff_when_due()
	{
		if (_puff_played || _explode_name == new StringName("")
				|| plant == null || plant.animator == null)
		{
			return;
		}
		float length = plant.animator.get_animation_length(_explode_name);
		float playhead = plant.animator.get_playback_position(_explode_name);
		if (length <= 0.0f || playhead < length * PARTICLE_AT)
		{
			return;
		}
		_puff_played = true;
		var parent = plant.GetParent();
		if (parent == null)
		{
			return;
		}
		var at = plant.Position + PARTICLE_OFFSET;
		TodParticle.spawn(parent, at, MORPH_CLOUDS);
		TodParticle.spawn(parent, at, MORPH_PUFFS);
	}

	/// <summary>
	/// `anim_explode` 播完：原版 `mLoopCount &gt; 0` → `ImitaterMorph()`
	/// </summary>
	public void _on_animation_finished(StringName anim_name)
	{
		if (_phase != Phase.MORPHING || !is_active())
		{
			return;
		}
		if (anim_name == _explode_name)
		{
			_morph();
		}
	}

	/// <summary>
	/// 变身：交给战斗管理器换株（收本体 + 原地建目标植物），成功与否都由它兜底
	/// </summary>
	public void _morph()
	{
		if (_phase == Phase.DONE)
		{
			return;
		}
		_phase = Phase.DONE;
		if (plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		var target = plant.imitater_target;
		if (target == new StringName(""))
		{
			return;
		}
		CoreEvents.emit(CoreEvents.BATTLE_PLANT_MORPH_REQUESTED, new GodotDictionary
		{
			{ (Variant)"plant", (Variant)plant },
			{ (Variant)"target_id", (Variant)target },
			{ (Variant)"lane", (Variant)plant.lane },
			{ (Variant)"col", (Variant)plant.col },
		});
	}

	/// <summary>
	/// 日志前缀（同族组件口径：`模仿者 @ (lane, col)`）
	/// </summary>
	public string _log_tag()
	{
		if (plant == null)
		{
			return "模仿者";
		}
		return $"模仿者 @ ({plant.lane}, {plant.col})";
	}

	#endregion
}
