using Godot;

namespace Pvz;

/// <summary>
/// 「撑杆跳」能力：`ZombieVaultComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`（含播放器，起跳时长按动画长度算）；
/// 只补起跳 / 落地两口的梯子联动。
///
/// 边界：起跳距离、阻挡窗口、扬尘相位全在组件；宿主只记「跳没跳、跳完没有」。
/// </summary>
public interface IZombieVaultHost : IZombieBattle, IEntityAnim
{
	/// <summary>进入撑杆跳状态（行为切 VAULT、禁啃）</summary>
	void start_vault();

	/// <summary>落地收尾（回到正常走路）</summary>
	void finish_vault();

	/// <summary>这一格是不是已经架了梯子（有梯子就不跳，改翻梯）</summary>
	bool has_ladder_at(Plant plant);
}
