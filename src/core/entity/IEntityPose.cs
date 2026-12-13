using Godot;

namespace Pvz;

/// <summary>
/// 「位姿」能力：组件只要知道实体在哪、朝哪、第几行、多大，就不该拿到整个宿主。
///
/// 出处：`docs/架构/重构路线.md` P0-2。`Zombie` 组件曾经人手一个 `Zombie host`，
/// 于是「25 个组件文件」并没有真正解耦 —— 每个组件都能直调宿主 400+ 个成员里的任意一个。
/// 这里按**组件实际调用面**切：只放走位 / 朝向 / 落点，不涉及战斗、动画、僵尸特有状态。
///
/// 约定：实现方只能是场景里的实体节点（`Position` 就是 `Node2D.Position`），
/// 组件拿它当「宿主的位置面」，写 `Position` 等于挪实体本身。
/// </summary>
public interface IEntityPose
{
	/// <summary>
	/// 场上坐标（棋盘像素）。**只挪逻辑位置**：绘制高度偏移走 `Entity.set_draw_offset_y()`，
	/// 碰撞框 / 索敌 / 出膛点都读这里，所以别拿它做画面微调。
	/// </summary>
	Vector2 Position { get; set; }

	/// <summary>
	/// 所在行（-1 = 还没落位；僵尸只占行）
	/// </summary>
	int get_lane();

	/// <summary>
	/// 朝向：1 = 右，-1 = 左。僵尸原画朝左（`Entity._native_facing() = -1`），
	/// 所以默认 -1 是「不镜像」，掉头才变 1。
	/// </summary>
	int get_facing();

	/// <summary>
	/// 本体缩放倍率（原版 `mScaleZombie`）：位移、动画帧率、影子都跟着它走
	/// </summary>
	float get_body_scale();

	/// <summary>
	/// 节点本体：组件需要场景层级（同层找植物 / 往上找地图）或只收 `Node` 的旧口
	/// （伤害字典的 `pvz:source`）时用，避免为了一个 `Node` 再持一份具体类型
	/// </summary>
	Node2D get_host_node();

	/// <summary>
	/// 特效 / 贴附件该挂的层（入场时注入的 `BattleContext.battlefield`；没注入退回父节点）
	///
	/// P1-2：组件要「同层遍历 / 挂粒子」时问它，别再 `get_host_node().GetParent()` 反向摸。
	/// </summary>
	Node get_effect_layer();
}
