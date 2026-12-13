using Godot;

namespace Pvz;

/// <summary>
/// 「跳跳僵尸」能力：`ZombiePogoComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`（含位姿、冰冻、走速、`_ground` 边沿、受击框）；
/// 只补高跷特有的几口：眩晕判定、弹跳动作、两个框覆盖。
///
/// 边界：弹跳曲线、档位、断杆下坠、扬尘与音效全在组件。
/// </summary>
public interface IZombiePogoHost : IZombieBattle, IEntityAnim
{
	/// <summary>是否被眩晕 / 定身（弹跳段整段不推进）</summary>
	bool is_stunned();

	/// <summary>播 `anim_pogo`（播一次停住；`start_time` 用于出场定格在动作后段）</summary>
	bool play_pogo_anim(float start_time = 0.0f);

	/// <summary>受击框临时覆盖（断杆后改回普通僵尸的尺寸）</summary>
	void set_zombie_rect_override(Rect2 rect);

	/// <summary>攻击框临时覆盖（断杆后改回普通僵尸的尺寸）</summary>
	void set_attack_rect_override(Rect2 rect);
}
