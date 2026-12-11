using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 实体动画状态机：「现在画面播哪一段」的唯一真相源，植物 / 僵尸共用（`Entity.anim_state`）。
///
/// 为什么需要：切换动画原本散在宿主与各行为组件里（植物 `play_idle/play_shoot`、
/// 僵尸 `play_walk/play_eat`、大嘴花自己 `play_action`），「一次性动作播完回哪个状态」
/// 「倒地之后谁都不许盖掉」全靠各自约定。收进这里后：
///   · 状态 = 角色名 + 循环口径 + 倍率 + 回退状态（+ 可选的可见并集）；
///   · 一次性状态播完自动回退到 `fallback`；没有 `fallback` 就停在末帧；
///   · `locked` 状态（倒地）不被普通切换覆盖，只能 `force` / `unlock()`。
///
/// **行为状态仍归宿主**（`Zombie.State`、大嘴花的 `_state`）：本组件只答「画面在播哪一段」，
/// 不参与「能不能走 / 能不能咬」这类判定（红线 6）。
///
/// **逻辑不依赖动画**：一次性状态播多久由本组件自己的**逻辑时钟**判定
/// （时长 = 登记时给的 `duration`，否则读动画资源的时长，再否则兜底），
/// 不监听 `animator.animation_finished`；没有播放器时状态与时钟照样推进，只是没画面。
/// 所以「射击播完回待机」「起身播完待发」这类节拍在无头环境里也成立。
///
/// 状态里的 `role` / `speed` 可以写 `Callable`：僵尸走路角色（撑杆跳 `run` → `walk`）
/// 和倍率（`mVelX` / 冰冻）都是现算的，登记时只能给「怎么算」。
///
/// 用法（`Entity` 装配时自动建好并调 `setup()`）：
///   anim_state.register(&amp;"walk", &amp;"walk", true, Callable(self, "_walk_speed"))
///   anim_state.register(&amp;"shoot", &amp;"shoot", false, 1.0, &amp;"idle")
///   anim_state.play(&amp;"walk")
///
/// 移植自 `src/core/entity/components/animation_state_machine.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class AnimationStateMachine : Node
{
	/// <summary>
	/// 状态真的变了才发（重播同一状态不发）；参数是「旧状态 → 新状态」
	/// </summary>
	[Signal]
	public delegate void state_changedEventHandler(StringName previous, StringName next_state);

	/// <summary>
	/// 一次性状态播完（回退之前发；参数是刚播完的状态名）
	/// </summary>
	[Signal]
	public delegate void state_finishedEventHandler(StringName finished_state);

	/// <summary>
	/// `play()` 的 `speed` 参数取这个值 = 用登记时的倍率
	/// </summary>
	public const float NO_SPEED = -1.0f;

	/// <summary>
	/// 一次性状态既没登记时长、又读不到动画资源时用的兜底秒数（逻辑要往前走，宁短勿停）
	/// </summary>
	public const float FALLBACK_ONE_SHOT_SECONDS = 0.4f;

	/// <summary>
	/// 宿主实体（`Entity`）；`setup()` 之后才有
	/// </summary>
	public Entity host = null;

	/// <summary>
	/// 房主：状态变化时把「谁播哪一段」发成 `entity.anim_state` 事件（联机模组据此下发给客户端）
	///
	/// 默认关（单机 / 客户端都不广播）。只发事件、不认识联机，模组听不听与它无关。
	/// </summary>
	public static bool broadcast_enabled = false;

	/// <summary>
	/// 客户端：画面以房主下发的状态为准（本端逻辑仍照常切状态，但最终被镜像消息盖回去）
	///
	/// 默认关；打开后本端不再广播（避免回声），且 `mirror_state()` 会带上倍率 / 混帧原样重放。
	/// </summary>
	public static bool mirror_enabled = false;

	/// <summary>正在应用镜像状态（期间不广播，避免回环）</summary>
	private bool _applying_mirror = false;

	/// <summary>
	/// 宿主播放器（`PlantAnimator` / `ZombieAnimator` / 子弹的 `ReanimAnimator`）
	/// </summary>
	private ReanimAnimator _animator = null;

	/// <summary>
	/// 状态表：状态名 → {role, loop, speed, fallback, locked, union}
	/// </summary>
	private GodotDictionary _states = new GodotDictionary {  };

	/// <summary>
	/// 当前状态名；空 = 不在任何状态
	/// </summary>
	private StringName _current = "";

	/// <summary>
	/// 当前状态正在播的完整动画名（判断 `animation_finished` 是不是本状态发出来的）
	/// </summary>
	private StringName _playing_name = "";

	/// <summary>
	/// 当前状态的回退状态（空 = 播完停在末帧）
	/// </summary>
	private StringName _fallback = "";

	/// <summary>
	/// 当前状态是否锁定（倒地这类终态，普通切换打不动）
	/// </summary>
	private bool _locked = false;

	/// <summary>
	/// 当前状态要求的可见并集角色（退出时清掉）
	/// </summary>
	private Godot.Collections.Array<StringName> _union_roles = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 一次性状态的剩余逻辑时长（秒）；&lt;= 0 = 没有在计时的状态
	/// </summary>
	private float _clock_left = 0.0f;

	/// <summary>
	/// 一次性状态的总时长（秒，已除过倍率）；换倍率时按比例折剩余
	/// </summary>
	private float _clock_total = 0.0f;

	/// <summary>
	/// 启动这次计时用的倍率（`refresh_speed()` 折算剩余用）
	/// </summary>
	private float _clock_rate = 1.0f;

	/// <summary>
	/// 绑定宿主与它的播放器（没有播放器也照样绑，逻辑自己走）
	/// </summary>
	public void setup(Entity host_)
	{
		host = host_;
		_animator = host_ != null ? host_.animator : null;
		// 不再连 `animation_finished`：一次性状态的结束由本组件的逻辑时钟判定（见类注释）
	}

	#region 登记 / 查询

	/// <summary>
	/// 登记一个动画状态
	///
	/// [param state] 状态名（调用方自己定的角色名，如 `&amp;"walk"` / `&amp;"die"`）
	/// [param role] 角色名或 `Callable`（返回角色名）；播放走 `animator` 的别名表
	/// [param loop] 是否循环；`false` = 一次性，播完看 [param fallback]
	/// [param speed] 播放倍率或 `Callable`（返回 float）；1.0 = reanim 原始帧率
	/// [param fallback] 一次性播完后自动切过去的状态（空 = 停在末帧）
	/// [param locked] 是否终态（倒地）：普通 `play()` 不许覆盖
	/// [param union_roles] 可见并集：这些角色亮过的部件一起显示（植物「动作 + 待机」用）
	/// [param duration] 逻辑时长（秒，1.0 倍速口径）；&lt;0 = 读动画资源时长，再读不到用兜底
	/// </summary>
	public void register(StringName state, Variant role, bool loop = true, Variant speed = default, StringName fallback = default, bool locked = false, GodotArray union_roles = null, float duration = -1.0f)
	{
		if (state.ToString().Length == 0)
		{
			Log.Error("AnimationStateMachine：状态名为空，登记被拒绝");
			return;
		}
		// C0 冻结签名把源版默认值 1.0 折成了 default（空 Variant），这里补回源版口径
		if (speed.VariantType == Variant.Type.Nil)
		{
			speed = 1.0f;
		}
		_states[state] = new GodotDictionary
		{
			{ (Variant)"role", role },
			{ (Variant)"loop", (Variant)loop },
			{ (Variant)"speed", speed },
			{ (Variant)"fallback", (Variant)fallback },
			{ (Variant)"locked", (Variant)locked },
			// 必须复制：调用方常常把登记表里共享的那份数组传进来
			{ (Variant)"union", union_roles != null ? union_roles.Duplicate() : (Variant)new GodotArray() },
			{ (Variant)"duration", (Variant)duration },
		};
	}

	public bool has_state(StringName state)
	{
		return _states.ContainsKey(state);
	}

	public StringName get_current_state()
	{
		return _current;
	}

	/// <summary>
	/// 当前状态正在播的完整动画名（`&amp;"Zombie_walk"`）；不在状态 / 没播起来时是空
	/// </summary>
	public StringName get_current_animation()
	{
		return _playing_name;
	}

	public bool is_in_state(StringName state)
	{
		return _current == state;
	}

	public bool is_locked()
	{
		return _locked;
	}

	/// <summary>
	/// 当前状态是否还在走（循环状态一直算走；一次性状态看逻辑时钟，不看画面）
	/// </summary>
	public bool is_playing()
	{
		return _current.ToString().Length > 0 && (_clock_total <= 0.0f || _clock_left > 0.0f);
	}

	#endregion

	#region 播放

	/// <summary>
	/// 切到某个状态并播放；返回是否播起来了（没登记 / 没动画 / 被锁都会拒）
	///
	/// [param force] 越过 `locked` 锁
	/// [param restart] 状态名相同也重播（冰冻开始 / 结束这类倍率变化走它）
	/// [param speed] &gt;= 0 时覆盖登记倍率（植物开火由组件按 `shoot_fps` 现算）
	/// [param blend_seconds] &gt; 0 时从当前画面姿势混过去（原版 `theBlendTime`；僵尸倒地要混 20 帧）
	/// </summary>
	public bool play(StringName state, bool force = false, bool restart = false, float speed = NO_SPEED, float blend_seconds = 0.0f)
	{
		if (state.ToString().Length == 0)
		{
			return false;
		}
		if (!_states.ContainsKey(state))
		{
			Log.Warn($"AnimationStateMachine：没有登记状态 {state}");
			return false;
		}
		if (_locked && state != _current && !force)
		{
			return false;
		}
		var entry = _states[state].AsGodotDictionary();
		var role = _to_role(_resolve(entry["role"]));
		if (role.ToString().Length == 0)
		{
			Log.Warn($"AnimationStateMachine：状态 {state} 没有角色");
			return false;
		}
		// 没有播放器时不解析完整动画名：逻辑照样切状态，画面缺省
		var anim_name = _animator != null ? _animator.resolve_role_name(role) : new StringName("");
		if (_animator != null && anim_name.ToString().Length == 0)
		{
			Log.Warn($"AnimationStateMachine：状态 {state} 的角色 {role} 没有动画");
			return false;
		}
		var loop = entry["loop"].AsBool();
		var rate = speed >= 0.0f ? speed : (float)_resolve(entry["speed"]);
		// 同状态同动画且还在走：不必打断（外部直连播了别的动画时 `_playing_name` 对不上，会重播）
		if (_current == state && !restart && _playing_name == anim_name && is_playing())
		{
			return true;
		}
		var previous = _current;
		_leave_state();
		_stop_clock();
		if (_animator != null && !_animator.play_role(role, loop, rate, blend_seconds))
		{
			// 画面没播起来不影响逻辑：状态与时钟照走，只是这一帧没画面
			Log.Warn($"AnimationStateMachine：状态 {state} 的画面没播起来（逻辑继续）");
		}
		_current = state;
		_playing_name = anim_name;
		_fallback = entry["fallback"].AsStringName();
		_locked = entry["locked"].AsBool();
		_enter_state(entry);
		if (!loop)
		{
			_start_clock(entry, anim_name, rate);
		}
		if (previous != state)
		{
			EmitSignal(SignalName.state_changed, previous, state);
		}
		_broadcast_state(previous, restart, rate, blend_seconds);
		return true;
	}

	/// <summary>
	/// 应用房主下发的状态（客户端镜像）：原样重放，不广播
	///
	/// 与 `play()` 的唯一差别是不发 `entity.anim_state`，其余（锁 / 时钟 / 并集）完全一致 ——
	/// 这样「房主说到哪一段」在客户端就是同一段，而客户端的逻辑节拍不受影响（时钟照走）。
	/// </summary>
	public bool mirror_state(StringName state, bool force = false, bool restart = false, float speed = NO_SPEED, float blend_seconds = 0.0f)
	{
		bool was = _applying_mirror;
		_applying_mirror = true;
		bool ok = play(state, force, restart, speed, blend_seconds);
		_applying_mirror = was;
		return ok;
	}

	/// <summary>
	/// 房主广播：状态真的变了（或显式重播）才发，载荷只带编号与状态名（不带节点，能过 RPC）
	/// </summary>
	private void _broadcast_state(StringName previous, bool restart, float rate, float blend_seconds)
	{
		if (!broadcast_enabled || mirror_enabled || _applying_mirror || host == null)
		{
			return;
		}
		if (previous == _current && !restart)
		{
			return;
		}
		CoreEvents.emit(CoreEvents.ENTITY_ANIM_STATE, new GodotDictionary
		{
			{ "entity_id", host.entity_id },
			{ "entity", host.id },
			{ "lane", host.lane },
			{ "col", host.col },
			{ "state", _current.ToString() },
			{ "previous", previous.ToString() },
			{ "restart", restart },
			{ "speed", rate },
			{ "blend", blend_seconds },
		});
	}

	/// <summary>
	/// 重播当前状态（倍率按登记值现算）：需要从第 0 帧重来的时候用
	/// </summary>
	public bool replay(float speed = NO_SPEED)
	{
		if (_current.ToString().Length == 0)
		{
			return false;
		}
		return play(_current, false, true, speed);
	}

	/// <summary>
	/// 倍率变了但动作不变（冰冻开始 / 结束、速度变化）：只写播放器倍率，**不重播**
	///
	/// 原版 `Zombie::ApplyAnimRate()` 改的是 `mAnimRate`，`mAnimTime` 原地继续；
	/// 走 `replay()` 会把走 / 吃拉回第 0 帧，看着就是「减速那一下动画跳了一下」。
	/// </summary>
	public bool refresh_speed()
	{
		if (_current.ToString().Length == 0)
		{
			return false;
		}
		if (!_states.ContainsKey(_current))
		{
			return false;
		}
		var entry = _states[_current].AsGodotDictionary();
		var rate = (float)_resolve(entry["speed"]);
		// 一次性状态还在计时：剩余按倍率比例折算，不把时钟拉回起点
		if (_clock_total > 0.0f && _clock_rate > 0.01f && Mathf.Abs(rate) > 0.01f)
		{
			float scale = _clock_rate / Mathf.Abs(rate);
			_clock_left *= scale;
			_clock_total *= scale;
			_clock_rate = Mathf.Abs(rate);
		}
		if (_animator != null)
		{
			_animator.set_play_rate(rate);
		}
		return true;
	}

	/// <summary>
	/// 外部直接播了别的动画（`Entity.play_animation()`）：状态机不再认自己记的那一段
	///
	/// 不清 `locked`：倒地后有人手播别的动画，也不该把终态解开。
	/// </summary>
	public void mark_external()
	{
		_current = "";
		_playing_name = "";
		_fallback = "";
		_stop_clock();
		_clear_union();
	}

	/// <summary>
	/// 外部直连播的「其实就是某个状态」的画面之后，把状态机对齐过去（不重播、不广播）
	///
	/// 给**备用待机**用：阳光菇长大后的 `bigidle`、玉米加农炮空膛的 `unarmed_idle` 不是登记过
	/// 的状态名，组件只能直连播；播完若不对齐，`_current` 一直是空，`Plant._advance_blink()`
	/// 就永远认为「还在动作里」—— 那株植物从此不眨眼（仙人掌射击后冻在末帧也是同一类漏对齐）。
	/// </summary>
	/// <param name="state">对齐到的状态名（植物备用待机传 `ROLE_IDLE`）</param>
	/// <param name="anim_name">画面正在播的完整动画名（`get_current_animation()` 要对得上）</param>
	public void mark_state(StringName state, StringName anim_name)
	{
		if (_locked || state.ToString().Length == 0)
		{
			return;
		}
		_stop_clock();
		_current = state;
		_playing_name = anim_name;
		_fallback = "";
	}

	/// <summary>
	/// 显式停：回「不在任何状态」，并解锁
	/// </summary>
	public void reset()
	{
		_current = "";
		_playing_name = "";
		_fallback = "";
		_locked = false;
		_stop_clock();
		_clear_union();
	}

	/// <summary>
	/// 锁 / 解锁终态（宿主死亡流程用；`play(..., force)` 也能越过）
	/// </summary>
	public void @lock()
	{
		_locked = true;
	}

	public void unlock()
	{
		_locked = false;
	}

	#endregion

	#region 内部

	/// <summary>
	/// 逻辑时钟：一次性状态到点就结束（与画面无关，进程停走 / 无播放器都照走）
	/// </summary>
	public override void _Process(double delta)
	{
		if (_clock_left <= 0.0f)
		{
			return;
		}
		_clock_left -= (float)delta;
		if (_clock_left > 0.0f)
		{
			return;
		}
		_clock_left = 0.0f;
		_finish_one_shot();
	}

	/// <summary>
	/// 启动一次性状态的计时：登记时长 → 动画资源时长 → 兜底，再按倍率折算
	/// </summary>
	public void _start_clock(GodotDictionary entry, StringName anim_name, float rate)
	{
		float seconds = entry.ContainsKey("duration") ? (float)entry["duration"] : -1.0f;
		if (seconds < 0.0f && host != null && !GlobalUtils.is_empty_name(anim_name))
		{
			seconds = host.clip_seconds(anim_name);
		}
		if (seconds < 0.0f)
		{
			seconds = FALLBACK_ONE_SHOT_SECONDS;
		}
		_clock_rate = Mathf.Max(Mathf.Abs(rate), 0.01f);
		_clock_total = seconds / _clock_rate;
		_clock_left = _clock_total;
	}

	public void _stop_clock()
	{
		_clock_left = 0.0f;
		_clock_total = 0.0f;
		_clock_rate = 1.0f;
	}

	/// <summary>
	/// 一次性状态到点：先发 `state_finished` 给宿主，再自动回退
	/// </summary>
	public void _finish_one_shot()
	{
		if (_current.ToString().Length == 0)
		{
			return;
		}
		var finished_state = _current;
		_playing_name = "";
		_clock_total = 0.0f;
		EmitSignal(SignalName.state_finished, finished_state);
		// 宿主可能在 `state_finished` 里直接切了状态 / 锁了终态，这里以它为准
		if (finished_state != _current || GlobalUtils.is_empty_name(_fallback))
		{
			return;
		}
		play(_fallback);
	}

	/// <summary>
	/// 退出当前状态：清可见并集（`AnimationPlayer` 每帧写 `visible`，并集必须在它之后撤掉）
	/// </summary>
	public void _leave_state()
	{
		_clear_union();
	}

	/// <summary>
	/// 进入状态：登记了可见并集的，按角色解析成完整动画名再交给播放器
	/// </summary>
	public void _enter_state(GodotDictionary entry)
	{
		var roles = entry.ContainsKey("union") ? entry["union"] : default;
		if (roles.VariantType != Variant.Type.Array)
		{
			return;
		}
		if (_animator == null)
		{
			// 没有画面就没有并集可开
			return;
		}
		var role_list = roles.AsGodotArray();
		if (role_list.Count == 0)
		{
			return;
		}
		_union_roles.Clear();
		var names = new Godot.Collections.Array<StringName>();
		foreach (var item in role_list)
		{
			var role = _to_role(item);
			if (role.ToString().Length == 0)
			{
				continue;
			}
			var anim_name = _animator.resolve_role_name(role);
			if (anim_name.ToString().Length == 0)
			{
				continue;
			}
			names.Add(anim_name);
			_union_roles.Add(role);
		}
		if (names.Count > 0)
		{
			_animator.set_visible_union(names);
		}
	}

	public void _clear_union()
	{
		if (_union_roles.Count == 0)
		{
			return;
		}
		_union_roles.Clear();
		if (_animator != null)
		{
			_animator.clear_visible_union();
		}
	}

	public Variant _resolve(Variant value)
	{
		if (value.VariantType == Variant.Type.Callable)
		{
			// 登记时只给「怎么算」：角色名 / 倍率现调现得
			return value.AsCallable().Call();
		}
		return value;
	}

	public StringName _to_role(Variant value)
	{
		if (value.VariantType == Variant.Type.StringName)
		{
			return value.AsStringName();
		}
		if (value.VariantType == Variant.Type.String)
		{
			return new StringName(value.AsString());
		}
		return "";
	}

	#endregion
}
