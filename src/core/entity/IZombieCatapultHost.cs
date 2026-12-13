using Godot;

namespace Pvz;

/// <summary>
/// 「投石车」能力：`ZombieCatapultComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`；只补投石车特有的服务与三段动作。
/// 服务仍是宿主持的 `Callable`，组件只问「能不能开火 / 开火 / 找目标」，不碰 `Callable`。
///
/// 边界：弹药、装填计时、扎胎倒计时只存组件。
/// </summary>
public interface IZombieCatapultHost : IZombieBattle, IEntityAnim
{
	/// <summary>有没有开火服务（没有 = 这只投石车打不出球）</summary>
	bool can_fire_catapult();

	/// <summary>朝目标开一炮（服务内部建子弹 / 走抛物线）</summary>
	void fire_catapult(Plant target);

	/// <summary>按本行 + 当前 x 找一个可投目标（没有服务 / 没有目标返回 null）</summary>
	Plant find_catapult_target();

	/// <summary>播 `anim_shoot`，返回秒数</summary>
	float play_catapult_shoot();

	/// <summary>播装填待机 `anim_idle`</summary>
	bool play_catapult_idle();

	/// <summary>扎胎后的 `anim_bounce`（播一次停住）</summary>
	bool play_catapult_bounce();
}
