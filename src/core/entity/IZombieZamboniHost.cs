using Godot;

namespace Pvz;

/// <summary>
/// 「冰车」能力：`ZombieZamboniComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` + `IEntityAnim`（行为状态 / 位姿 / 动画机都在那两层），
/// 只补载具特有的四口：爆胎收场动画、抖动偏移、破损档位、wheelie 折算倍率。
///
/// 边界：平胎计时 / 抖动幅度 / 已换到第几档这些状态只存组件。
/// </summary>
public interface IZombieZamboniHost : IZombieBattle, IEntityAnim
{
	/// <summary>只挪画面（原版 `Draw()` 的 `anOffsetX/anOffsetY`；影子不跟）</summary>
	void set_image_draw_offset(Vector2 offset);

	/// <summary>播爆胎倒地（`wheelie1` / `wheelie2`），返回是否有动画</summary>
	bool play_zamboni_wheelie(bool flipped);

	/// <summary>wheelie 动画的资源秒 → 原版秒折算倍率（抖动曲线按原版 `mAnimTime` 取）</summary>
	float get_zamboni_wheelie_anim_speed(bool flipped);

	/// <summary>本体破损档位（0 完好 / 1 &lt;2/3 / 2 &lt;1/3），由组件决定换哪套图</summary>
	int get_body_damage_index();
}
