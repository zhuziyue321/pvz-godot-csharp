using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 玉米加农炮：照原版 `Plant::UpdateCobCannon()` 的装填 / 上膛 / 就绪 / 开火四态。
///
///   · 种下先空膛装填 `arm_ticks`（原版 500 tick = 5 秒），此时播 `anim_unarmed_idle`；
///   · 装填到点播 `anim_charge` 上膛，播完进就绪（`anim_idle`，玉米已挂在炮口）；
///   · 就绪后由战斗场景接管点击：先点炮身、再点落点（原版 `Board::mCobCannonPlant` 那套）；
///   · 开炮播 `anim_shooting`，播完回空膛，再装填 `reload_ticks`（原版 3000 tick = 30 秒）。
///
/// 伤害结算不在本组件：开炮只负责按 `muzzle` 生成 `pvz:cobbig` 并 `launch_cob()` 到落点，
/// 落点圈内 1800 / 半径 115 / 上下各一行由 `Bullet._explode_cob()` 走。
///
/// 移植自 `src/core/plant/components/plant_cob_cannon_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantCobCannonComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 装备状态
	/// </summary>
	public const int STATE_ARMING = 0;

	public const int STATE_CHARGING = 1;

	public const int STATE_READY = 2;

	public const int STATE_FIRING = 3;

	/// <summary>
	/// `anim_charge` 的兜底时长（原版按动画 `mLoopCount` 播完上膛；取不到动画时按 1 秒）
	/// </summary>
	public const float CHARGE_SECONDS = 1.0f;

	/// <summary>
	/// 原版 `ShouldTriggerTimedEvent(0.5f)` 播 `FOLEY_SHOOP`（上膛的「咔哒」）
	/// </summary>
	public const float CHARGE_SHOOP_SECONDS = 0.5f;

	/// <summary>
	/// 原版开炮 `ShouldTriggerTimedEvent(0.48f)` 播 `FOLEY_COB_LAUNCH`
	/// </summary>
	public const float SHOOT_SOUND_SECONDS = 0.48f;

	/// <summary>
	/// `anim_shooting` 的时长（原版 `mShootingCounter = 206`）
	/// </summary>
	public const float SHOOT_SECONDS = 2.06f;

	/// <summary>
	/// 炮弹飞行时长（`Bullet.launch_cob()` 的弧线）
	/// </summary>
	public const float COB_FLIGHT_SECONDS = 1.2f;

	/// <summary>
	/// 原版 `FOLEY_SHOOP` / `FOLEY_COB_LAUNCH`
	/// </summary>
	public const string SHOOP_SOUND = "res://pak/sounds/shoop.ogg";

	public const string LAUNCH_SOUND = "res://pak/sounds/coblaunch.ogg";

	private int _state = STATE_ARMING;

	/// <summary>
	/// 当前阶段还剩多久（秒）
	/// </summary>
	private float _phase_left = 0.0f;

	/// <summary>
	/// 上膛 / 开炮的定时音效还剩多久（&lt; 0 = 不再响）
	/// </summary>
	private float _shoop_left = -1.0f;

	private float _launch_sound_left = -1.0f;

	/// <summary>
	/// 就绪时炮口玉米的闪烁（原版 `GetFlashingColor(mMainCounter, 75)`）
	/// </summary>
	private Sprite2D _cob_track = null;

	private float _flash_clock = 0.0f;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:44");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:51");
	}

	/// <summary>
	/// 现在能不能点它开炮（只剩「就绪」这一态）
	/// </summary>
	public bool is_ready_to_fire()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:70");
	}

	/// <summary>
	/// 战斗场景点炮身时问一句；没就绪返回 false（不接管点击）
	/// </summary>
	public bool try_begin_aim()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:75");
	}

	/// <summary>
	/// 取消瞄准：把提亮收回
	/// </summary>
	public void cancel_aim()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:85");
	}

	/// <summary>
	/// 开炮：落点是板坐标里的伤害圈圆心，[param row] 是点中的行
	/// </summary>
	public bool fire_at(Vector2 target_center, int row)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:91");
	}

	/// <summary>
	/// 定时音效（原版 `ShouldTriggerTimedEvent(0.5 / 0.48)`）
	/// </summary>
	public void _advance_sounds(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:118");
	}

	/// <summary>
	/// 就绪时炮口的玉米一闪一闪（原版 `aCobTrack-&gt;mTrackColor = GetFlashingColor(counter, 75)`，周期 0.75 秒）
	/// </summary>
	public void _advance_cob_flash(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:130");
	}

	/// <summary>
	/// 某段动作的原生时长（秒）；取不到用兜底
	/// </summary>
	public float _role_seconds(StringName role, float fallback)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:143");
	}

	/// <summary>
	/// 装填到点：播 `anim_charge` 上膛
	/// </summary>
	public void _begin_charge()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:154");
	}

	/// <summary>
	/// 上膛完成：换成挂着玉米的待机
	/// </summary>
	public void _become_ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:162");
	}

	/// <summary>
	/// 开炮动画播完：回空膛，开始下一轮 30 秒装填
	/// </summary>
	public void _begin_reload()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:173");
	}

	public void _play_arming_visual()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:179");
	}

	/// <summary>
	/// 按动作角色播（`unarmed_idle` / `charge` / `shooting` 在场景里叫
	/// `CobCannon_unarmed_idle` 这种带前缀的全名，要走 `PlantDef.get_animation_name()`）
	/// </summary>
	public bool _play_role(StringName role, bool loop)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cob_cannon_component.gd:190");
	}
}
