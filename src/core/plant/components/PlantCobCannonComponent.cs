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
///   · 开炮播 `anim_shooting`（2.06 秒）——炮弹不在点下去那一拍出膛，而是**播到第 205 tick**
///     （原版 `UpdateShooting()` 里 `mShootingCounter == 1` 才 `Fire()`）才在炮口生成 `pvz:cobbig`；
///     播完回空膛，再装填 `reload_ticks`（原版 3000 tick = 30 秒）。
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
	/// 出膛时刻：原版 `Fire()` 在 `mShootingCounter == 1` 那一拍（= 205 tick = 2.05 秒）
	/// </summary>
	public const float LAUNCH_DELAY_SECONDS = 2.05f;

	/// <summary>
	/// 伤害圈圆心相对点击点的横向偏移：原版 `mTargetX = x - 47`、
	/// `mCobTargetX = mTargetX - 40`、爆炸圆心 `mCobTargetX + 80` → 净 `x - 7`
	/// </summary>
	public const float COB_IMPACT_OFFSET_X = 7.0f;

	/// <summary>
	/// 伤害圈圆心相对落点格顶的纵向偏移（原版 `mPosY + 40`）
	/// </summary>
	public const float COB_IMPACT_OFFSET_Y = 40.0f;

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
	/// 距离出膛还有多久（&lt; 0 = 这一炮已经打出去了）
	/// </summary>
	private float _launch_left = -1.0f;

	/// <summary>
	/// 待出膛那一炮的点击点（板坐标）与落点行
	/// </summary>
	private Vector2 _pending_click = Vector2.Zero;

	private int _pending_row = 0;

	/// <summary>
	/// 就绪时炮口玉米的闪烁（原版 `GetFlashingColor(mMainCounter, 75)`）
	/// </summary>
	private Sprite2D _cob_track = null;

	private float _flash_clock = 0.0f;

	public override void _Ready()
	{
		_state = STATE_ARMING;
		_phase_left = ticks_to_seconds(param("arm_ticks", 500).AsSingle());
		// 宿主 `Plant._ready()` 还要 `play_idle()`，空膛姿势得等它播完再盖
		Callable.From(_play_arming_visual).CallDeferred();
	}

	/// <summary>
	/// 阶间把装填倒计时压到 [param seconds] 以内（原版 `Challenge::LastStandCompletedStage()`：
	/// `STATE_COBCANNON_ARMING` 的 `mStateCountdown` 压到 200 tick）
	/// </summary>
	public override void cap_state_countdown(float seconds)
	{
		if (_state == STATE_ARMING && _phase_left > seconds)
		{
			_phase_left = seconds;
		}
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		float dt = (float)delta;
		_advance_sounds(dt);
		/* 原版 `Fire()` 在开炮动画播到第 205 tick 才生成炮弹：先到点再走阶段倒计时 */
		if (_launch_left >= 0.0f)
		{
			_launch_left -= dt;
			if (_launch_left < 0.0f)
			{
				_launch_cob();
			}
		}
		if (_state == STATE_READY)
		{
			_advance_cob_flash(dt);
		}
		_phase_left -= dt;
		if (_phase_left > 0.0f)
		{
			return;
		}
		if (_state == STATE_ARMING)
		{
			_begin_charge();
		}
		else if (_state == STATE_CHARGING)
		{
			_become_ready();
		}
		else if (_state == STATE_FIRING)
		{
			_begin_reload();
		}
	}

	/// <summary>
	/// 现在能不能点它开炮（只剩「就绪」这一态）
	/// </summary>
	public bool is_ready_to_fire()
	{
		return _state == STATE_READY && is_active();
	}

	/// <summary>
	/// 战斗场景点炮身时问一句；没就绪返回 false（不接管点击）
	/// </summary>
	public bool try_begin_aim()
	{
		if (!is_ready_to_fire())
		{
			return false;
		}
		// 原版点炮身那拍给整株加一层「可以点了」的提亮
		plant.set_flash(1.0f);
		plant.play_idle(Plant.SHORT_BLEND_SECONDS);
		return true;
	}

	/// <summary>
	/// 取消瞄准：把提亮收回
	/// </summary>
	public void cancel_aim()
	{
		if (plant != null && IsInstanceValid(plant) && plant.is_alive())
		{
			plant.set_flash(0.0f);
		}
	}

	/// <summary>
	/// 开炮：落点是板坐标里的点击点，[param row] 是点中的行
	///
	/// 这一拍只进 FIRING 并播 `anim_shooting`；真正生成炮弹在 [member LAUNCH_DELAY_SECONDS]
	/// 之后（原版 `mShootingCounter == 1` 那一拍），见 `_launch_cob()`。
	/// </summary>
	public bool fire_at(Vector2 target_center, int row)
	{
		if (!is_ready_to_fire())
		{
			return false;
		}
		_state = STATE_FIRING;
		_phase_left = SHOOT_SECONDS;
		_launch_sound_left = SHOOT_SOUND_SECONDS;
		_launch_left = LAUNCH_DELAY_SECONDS;
		_pending_click = target_center;
		_pending_row = row;
		if (_cob_track != null)
		{
			_cob_track.Modulate = Colors.White;
		}
		plant.set_flash(0.0f);
		_play_role("shooting", false);
		Log.Info($"玉米加农炮：开炮（行 {row}，落点 {target_center}）");
		return true;
	}

	/// <summary>
	/// 出膛：按炮口生成 `pvz:cobbig`，落点按原版口径换算成伤害圈圆心（`x - 7`、格顶 + 40）
	/// </summary>
	public void _launch_cob()
	{
		_launch_left = -1.0f;
		if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
		{
			return;
		}
		var parent = plant.GetParent();
		if (parent == null)
		{
			return;
		}
		var muzzle = plant.Position + param("muzzle", new Vector2(-44.0f, -184.0f)).AsVector2();
		StringName bullet_id = new StringName(param("bullet", new StringName("pvz:cobbig")).AsString());
		var bullet = BulletRegistry.create(ModLoader.Instance.registries, bullet_id,
				plant.faction, plant);
		if (bullet == null)
		{
			return;
		}
		bullet.set_cell(_pending_row);
		parent.AddChild(bullet);
		bullet.launch_cob(muzzle, get_impact_point(_pending_click, _pending_row), _pending_row);
	}

	/// <summary>
	/// 点击点 → 伤害圈圆心（原版 `mCobTargetX + 80` / `GridToPixelY(落点列, 落点行) + 40`）
	///
	/// 对不上棋盘（不在战场里）就退回点击点本身，至少保证伤害落在玩家点的地方。
	/// </summary>
	public Vector2 get_impact_point(Vector2 click, int row)
	{
		BattleMap map = plant != null && IsInstanceValid(plant) ? plant.find_battle_map() : null;
		float x = click.X - COB_IMPACT_OFFSET_X;
		if (map == null)
		{
			return new Vector2(x, click.Y);
		}
		int col = Mathf.Clamp(
			Mathf.FloorToInt((click.X - BattleMap.LAWN_XMIN) / map.cell_width),
			0, BattleMap.COLUMNS - 1);
		return new Vector2(x, map.grid_to_pixel(col, row).Y + COB_IMPACT_OFFSET_Y);
	}

	/// <summary>
	/// 定时音效（原版 `ShouldTriggerTimedEvent(0.5 / 0.48)`）
	/// </summary>
	public void _advance_sounds(float delta)
	{
		if (_shoop_left >= 0.0f)
		{
			_shoop_left -= delta;
			if (_shoop_left < 0.0f)
			{
				SoundManager.Instance.play_foley(AssetRegistry.get_audio(SHOOP_SOUND));
			}
		}
		if (_launch_sound_left >= 0.0f)
		{
			_launch_sound_left -= delta;
			if (_launch_sound_left < 0.0f)
			{
				SoundManager.Instance.play_foley(AssetRegistry.get_audio(LAUNCH_SOUND));
			}
		}
	}

	/// <summary>
	/// 就绪时炮口的玉米一闪一闪（原版 `aCobTrack-&gt;mTrackColor = GetFlashingColor(counter, 75)`，周期 0.75 秒）
	/// </summary>
	public void _advance_cob_flash(float delta)
	{
		if (_cob_track == null && plant != null && plant.animator != null)
		{
			_cob_track = plant.animator.FindChild("CobCannon_cob", true, false) as Sprite2D;
		}
		if (_cob_track == null)
		{
			return;
		}
		_flash_clock += delta;
		float pulse = (Mathf.Sin(_flash_clock / 0.75f * Mathf.Tau) + 1.0f) * 0.5f;
		// 0.75 周期里从原色亮到 1.6 倍再回来（大于 1 的 modulate 在 HDR 管线里就是提亮）
		float gain = Mathf.Lerp(1.0f, 1.6f, pulse);
		_cob_track.Modulate = new Color(gain, gain, gain, 1.0f);
	}

	/// <summary>
	/// 某段动作的原生时长（秒）；取不到用兜底
	/// </summary>
	public float _role_seconds(StringName role, float fallback)
	{
		if (definition == null || plant == null || plant.animator == null)
		{
			return fallback;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == new StringName(""))
		{
			return fallback;
		}
		float length = plant.animator.get_animation_length(anim_name);
		return length > 0.0f ? length : fallback;
	}

	/// <summary>
	/// 装填到点：播 `anim_charge` 上膛
	/// </summary>
	public void _begin_charge()
	{
		_state = STATE_CHARGING;
		_phase_left = _role_seconds("charge", CHARGE_SECONDS);
		_shoop_left = CHARGE_SHOOP_SECONDS;
		_play_role("charge", false);
	}

	/// <summary>
	/// 上膛完成：换成挂着玉米的待机
	/// </summary>
	public void _become_ready()
	{
		_state = STATE_READY;
		_phase_left = 0.0f;
		_flash_clock = 0.0f;
		// 就绪后的待机 / 眨眼都站「玉米已上膛」那条
		plant.idle_role = "idle";
		plant.play_idle(Plant.SHORT_BLEND_SECONDS);
		Log.Info($"玉米加农炮：就绪（行 {plant.lane} 列 {plant.col}）");
	}

	/// <summary>
	/// 开炮动画播完：回空膛，开始下一轮 30 秒装填
	/// </summary>
	public void _begin_reload()
	{
		_state = STATE_ARMING;
		_phase_left = ticks_to_seconds(param("reload_ticks", 3000).AsSingle());
		_launch_left = -1.0f;
		_play_arming_visual();
	}

	public void _play_arming_visual()
	{
		if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
		{
			return;
		}
		// 空膛待机也是「待机」：眨眼 / 回待机都得站这一条
		plant.idle_role = "unarmed_idle";
		if (_play_role("unarmed_idle", true))
		{
			// 直连播完把状态机对齐回 `idle`，否则整段装填（30 秒）都不眨眼（原版 `DoBlink()` 没排除这个姿态）
			if (plant.anim_state != null)
			{
				plant.anim_state.mark_state(PlantDef.ROLE_IDLE, definition.get_animation_name("unarmed_idle"));
			}
			return;
		}
		plant.play_idle(Plant.SHORT_BLEND_SECONDS);
	}

	/// <summary>
	/// 按动作角色播（`unarmed_idle` / `charge` / `shooting` 在场景里叫
	/// `CobCannon_unarmed_idle` 这种带前缀的全名，要走 `PlantDef.get_animation_name()`）
	/// </summary>
	public bool _play_role(StringName role, bool loop)
	{
		if (definition == null || plant == null)
		{
			return false;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == new StringName(""))
		{
			return false;
		}
		return plant.play_animation(anim_name, loop, 1.0f, Plant.SHORT_BLEND_SECONDS);
	}
}
