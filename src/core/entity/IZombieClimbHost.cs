using Godot;

namespace Pvz;

/// <summary>
/// 「爬梯」能力：`ZombieClimbComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 行为状态（活着没有 / 冻住没有 / 是否已在爬 / 啃食开关 / 定身锁）都在
/// `IZombieBattle`，这里只补「这一格有没有梯子」与视觉高度偏移。
///
/// 边界：正弦高度曲线、起终点、计时全在组件；宿主只负责挪 `Position` / 视觉偏移。
/// </summary>
public interface IZombieClimbHost : IZombieBattle
{
	/// <summary>这一格（该植物脚下）是不是已经架了梯子</summary>
	bool has_ladder_at(Plant plant);

	/// <summary>视觉竖直偏移（负值 = 抬高；爬梯时按正弦曲线来回摆）</summary>
	void set_visual_offset(float offset);
}
