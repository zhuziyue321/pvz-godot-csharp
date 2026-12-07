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
	/// 宿主实体（`Entity`）；`setup()` 之后才有
	/// </summary>
	public Entity host = null;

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
	/// 绑定宿主与它的播放器；`Entity._setup_entity()` 在 animator 建好后调
	/// </summary>
	public void setup(Entity host_)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:51");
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
	/// </summary>
	public void register(StringName state, Variant role, bool loop = true, Variant speed = default, StringName fallback = default, bool locked = false, GodotArray union_roles = null)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:72");
	}

	public bool has_state(StringName state)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:88");
	}

	public StringName get_current_state()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:92");
	}

	/// <summary>
	/// 当前状态正在播的完整动画名（`&amp;"Zombie_walk"`）；不在状态 / 没播起来时是空
	/// </summary>
	public StringName get_current_animation()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:97");
	}

	public bool is_in_state(StringName state)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:101");
	}

	public bool is_locked()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:105");
	}

	public bool is_playing()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:109");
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
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:121");
	}

	/// <summary>
	/// 重播当前状态（倍率按登记值现算）：需要从第 0 帧重来的时候用
	/// </summary>
	public bool replay(float speed = NO_SPEED)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:169");
	}

	/// <summary>
	/// 倍率变了但动作不变（冰冻开始 / 结束、速度变化）：只写播放器倍率，**不重播**
	///
	/// 原版 `Zombie::ApplyAnimRate()` 改的是 `mAnimRate`，`mAnimTime` 原地继续；
	/// 走 `replay()` 会把走 / 吃拉回第 0 帧，看着就是「减速那一下动画跳了一下」。
	/// </summary>
	public bool refresh_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:179");
	}

	/// <summary>
	/// 外部直接播了别的动画（`Entity.play_animation()`）：状态机不再认自己记的那一段
	///
	/// 不清 `locked`：倒地后有人手播别的动画，也不该把终态解开。
	/// </summary>
	public void mark_external()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:193");
	}

	/// <summary>
	/// 显式停：回「不在任何状态」，并解锁
	/// </summary>
	public void reset()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:201");
	}

	/// <summary>
	/// 锁 / 解锁终态（宿主死亡流程用；`play(..., force)` 也能越过）
	/// </summary>
	public void @lock()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:210");
	}

	public void unlock()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:214");
	}

	#endregion

	#region 内部

	/// <summary>
	/// 退出当前状态：清可见并集（`AnimationPlayer` 每帧写 `visible`，并集必须在它之后撤掉）
	/// </summary>
	public void _leave_state()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:221");
	}

	/// <summary>
	/// 进入状态：登记了可见并集的，按角色解析成完整动画名再交给播放器
	/// </summary>
	public void _enter_state(GodotDictionary entry)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:226");
	}

	public void _clear_union()
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:245");
	}

	/// <summary>
	/// 一次性状态播完：先发 `state_finished` 给宿主，再自动回退
	/// </summary>
	public void _on_animation_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:254");
	}

	public Variant _resolve(Variant value)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:266");
	}

	public StringName _to_role(Variant value)
	{
		throw new NotImplementedException("TODO 移植 src/core/entity/components/animation_state_machine.gd:272");
	}

	#endregion
}
