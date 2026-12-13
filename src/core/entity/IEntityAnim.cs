using Godot;

namespace Pvz;

/// <summary>
/// 「动画」能力：播放器 + 状态机的窄口（`docs/架构/重构路线.md` P0-2）。
///
/// 组件要播动作 / 读当前动画名 / 问状态机在不在某一段时只认这里，
/// 不需要认识 `Zombie` / `Plant` 这类宿主。实现方直接转发 `Entity` 现有的
/// `play_animation()` / `play_state()` / `animator` / `anim_state`，没有第二套状态。
///
/// 注意：状态机负责「逻辑在播哪一段」，播放器负责画面；没有播放器时两者照样能推进
/// （无头测试 / 纯逻辑），组件不要假设 `get_animator()` 一定非空。
/// </summary>
public interface IEntityAnim
{
	/// <summary>
	/// 动画播放器（`ZombieAnimator` / `PlantAnimator`）；装配失败 / 无头测试时可能为 null
	/// </summary>
	ReanimAnimator get_animator();

	/// <summary>
	/// 动画状态机（逻辑时钟，与播放器解耦）
	/// </summary>
	AnimationStateMachine get_anim_state();

	/// <summary>
	/// 按完整动画名播放；`loop = false` 时播完停在末帧（绕过状态机，见 `Entity.play_animation()`）
	/// </summary>
	bool play_animation(StringName anim_name, bool loop = true, float speed = 1.0f, float blend_seconds = 0.0f);

	/// <summary>
	/// 按角色直接播放（不走状态机）
	/// </summary>
	bool play_role(StringName role, bool loop = true, float speed = 1.0f);

	/// <summary>
	/// 按动画状态播放（`force` 越过终态锁 / `restart` 同状态重播 / `speed` 覆盖登记倍率）
	/// </summary>
	bool play_state(StringName state, bool force = false, bool restart = false, float speed = AnimationStateMachine.NO_SPEED, float blend_seconds = 0.0f);

	/// <summary>
	/// 当前播放的完整动画名；没在播是空
	/// </summary>
	StringName get_current_animation();

	/// <summary>
	/// 当前动画状态名（空 = 不在任何状态）
	/// </summary>
	StringName get_current_state();

	/// <summary>
	/// 某段动画按 1.0 倍速播完要多久（秒；查不到 -1，无播放器也是 -1）
	/// </summary>
	float clip_seconds(StringName anim_name);

	/// <summary>
	/// 停播并把状态机复位
	/// </summary>
	void stop_animation();
}
