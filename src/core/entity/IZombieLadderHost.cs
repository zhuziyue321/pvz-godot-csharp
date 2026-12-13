using Godot;

namespace Pvz;

/// <summary>
/// 「扛梯」能力：`ZombieLadderComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（定义 / 攻击框 / 梯子判定 / 啃食开关 / 定身锁）；
/// 只补梯子特有的三口：梯盾血量、架梯动作、落梯 + 摘梯。
///
/// 边界：找目标、播放计时、声音只存组件；「梯子服务」是宿主持的 `Callable`，
/// 组件只问「架成功没有」，不碰 `Callable` 本身。
/// </summary>
public interface IZombieLadderHost : IZombieBattle
{
	/// <summary>梯盾剩余血量（&lt;= 0 表示梯子已碎）</summary>
	int get_shield_health();

	/// <summary>这一格是不是已经架了梯子（找下一个目标时跳过）</summary>
	bool has_ladder_at(Plant plant);

	/// <summary>播 `anim_placeladder`，返回秒数</summary>
	float play_ladder_place();

	/// <summary>把梯子架到这一格；宿主没有落梯服务时返回 false</summary>
	bool add_ladder_at(int lane, int col);

	/// <summary>摘掉肩上梯子的视觉</summary>
	void detach_carried_ladder();
}
