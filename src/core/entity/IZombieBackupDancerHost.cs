using Godot;

namespace Pvz;

/// <summary>
/// 「伴舞僵尸」能力：`ZombieBackupDancerComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`（活着 / 冻 / 黄油 / 啃食 / 起身 / 定身 / 动作）；
/// 只补伴舞特有的三口：从地里升、冻在举手第一帧、两段舞蹈动作。
///
/// 边界：跟哪一拍、跟不跟老大、自己 4.6 秒循环全在组件；「老大」以
/// `IZombieBattle + ZombieDancerComponent` 两半交给组件，不持整个 `Zombie`。
/// </summary>
public interface IZombieBackupDancerHost : IZombieBattle, IEntityAnim
{
	/// <summary>原版伴舞出土：`mAltitude` 从 -200 匀速到 0（`hold_underground = false`）</summary>
	void rise_from_grave(Vector2 at, float seconds, bool hold_underground);

	/// <summary>升起段冻在 `anim_armraise` 第 0 帧（原版 `SetAnimRate(0)`）</summary>
	void pose_rise_armraise();

	/// <summary>播舞蹈走步段 `walk`</summary>
	bool play_dance_walk();

	/// <summary>播舞蹈举手段 `armraise`</summary>
	bool play_dance_raise();
}
