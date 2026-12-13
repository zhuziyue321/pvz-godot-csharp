using Godot;

namespace Pvz;

/// <summary>
/// 「气球僵尸」能力：`ZombieBalloonComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（活着 / 走速 / 被动走 / 视觉偏移 / 啃食口）与 `IEntityAnim`（`anim_pop` 收尾判断）；
/// 只补气球特有：飞行态标记、落水、两个气球动作、找啃食目标。
///
/// 边界：高度、爆气、落水计时、对战悬停全在组件；宿主不认识「气球」。
/// </summary>
public interface IZombieBalloonHost : IZombieBattle, IEntityAnim
{
	/// <summary>飞行 / 落地切换（影响受击框与影子那套）</summary>
	void set_airborne(bool value);

	/// <summary>落水自沉（把视觉偏移整个换成传入的下沉量）</summary>
	void drown(float sink);

	/// <summary>播飞行 `idle`（原版 `PlayZombieReanim("anim_idle", ...)` 那个档）</summary>
	bool play_balloon_fly();

	/// <summary>播 `anim_pop`（爆气那一下）</summary>
	bool play_balloon_pop();

	/// <summary>当前啃食目标（对战悬停判高坚果用；没目标返回 null）</summary>
	Plant find_eat_prey();
}
