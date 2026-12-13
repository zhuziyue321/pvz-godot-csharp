using Godot;

namespace Pvz;

/// <summary>
/// 「能不能被减速 / 冻住」的门卫：组件自答，宿主只做合取（`docs/架构/重构路线.md` P0-2）。
///
/// 原版 `Zombie::CanBeChilled()` / `CanBeFrozen()` 里按类型写死的几条
/// （僵王要低头、矿工在地下 / 出土中、小丑炸盒中、蹦极没进可打段、跳跳弹跳中）
/// 各自归组件判断，`Zombie` 不再认识具体玩法，只按登记顺序问一遍。
///
/// 约定：只回答「这一条拦不拦」，true = 放行；「已死 / 被碾 / 被策反 / 标签」这类
/// 全类型共用前置留在宿主，不在这里重复。
/// </summary>
public interface IZombieChillGate
{
	/// <summary>这一条是否允许减速（寒冷）</summary>
	bool can_be_chilled();

	/// <summary>这一条是否允许冰封</summary>
	bool can_be_frozen();
}
