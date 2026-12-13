using Godot;

namespace Pvz;

/// <summary>
/// 「雪人逃跑」能力：`ZombieYetiComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（活着 / 冻住 / 策反 / 有没有头 / 啃食开关 / 走速 / 出场消失）；
/// 只补倒着走与被动走两个开关。
///
/// 边界：倒计时、是否已掉头只存组件；宿主不知道「这是雪人」。
/// </summary>
public interface IZombieYetiHost : IZombieBattle
{
	/// <summary>倒着走（镜像身体、朝右；矿工出土 / 雪人逃跑共用）</summary>
	void set_walking_backwards(bool value);

	/// <summary>行走组件被动模式（掉头跑时关掉，改由组件直接推 `Position`）</summary>
	void set_walk_passive(bool passive);
}
