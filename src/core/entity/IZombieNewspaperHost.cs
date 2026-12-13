using Godot;

namespace Pvz;

/// <summary>
/// 「读报暴走」能力：`ZombieNewspaperComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`（含状态机，`gasp` 播完靠它的 `state_finished`）；
/// 只补破盾信号订阅、恶心脸清理、看傻 / 暴走两个专用口。
///
/// 边界：等待 `gasp` 的标记、暴走吼的条件只存组件。
/// </summary>
public interface IZombieNewspaperHost : IZombieBattle, IEntityAnim
{
	/// <summary>订阅「护盾破了」信号（`shield_depleted(kind, damage_index)`）</summary>
	void connect_shield_depleted(Callable handler);

	/// <summary>清掉大蒜恶心的脸与计时（原版破纸时一起清）</summary>
	void clear_yuck();

	/// <summary>播 `anim_gasp`（8fps 播一次停住），返回是否成功</summary>
	bool play_gasp();

	/// <summary>切到暴走档：换 `walk_nopaper` / `eat_nopaper`、换疯脸</summary>
	void set_newspaper_mad();
}
