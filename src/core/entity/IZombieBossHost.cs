namespace Pvz;

/// <summary>
/// 「僵王」能力：`ZombieBossComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（位姿 / 行为状态 / 血量 / 冻减速 / 场地都在那两层），
/// 只补僵王特有的两口：进眩晕收场（停走 / 停啃 / 换相位）与顶层绘制。
///
/// 边界：招式相位、计数器、头部动画全在组件；宿主只被切状态、被抬层。
/// </summary>
public interface IZombieBossHost : IZombieBattle, IEntityAnim
{
	/// <summary>进眩晕：行为状态切 `STUN`、关啃食、停行走组件的处理（原版 `mZombiePhase = PHASE_BOSS_STUN`）</summary>
	void enter_boss_stun();

	/// <summary>抬到指定 `z_index`（僵王要压在整行之上，原版 `mZIndex = ...`）</summary>
	void set_z_index(int value);
}
