using Godot;

namespace Pvz;

/// <summary>
/// 「雪橇车」能力：`ZombieBobsledComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` + `IEntityAnim`（行为状态 / 位姿 / 动画机都在那两层），
/// 只补雪橇特有的三个口：车上还剩几名队员、滑行段换 `push` 走路角色、队员召唤。
///
/// 边界：滑行计时 / 脱轨累积 / 下过车这些状态只存组件，宿主只被问、被指挥。
/// </summary>
public interface IZombieBobsledHost : IZombieBattle, IEntityAnim
{
	/// <summary>关卡配的队员数（原版 `NUM_BOBSLED_FOLLOWERS`；3-6~3-9 是 0，全面冻结是 3）</summary>
	int bobsled_rider_count { get; }

	/// <summary>换走路角色（滑行段 `push`，下车回 `walk`）</summary>
	bool play_walk_as(StringName role, float blend_seconds);

	/// <summary>按召唤口子建一只僵尸（队员下车；进存活表、参与清场）</summary>
	Zombie request_summon(StringName zombie_id, int lane, Vector2 at);
}
