using Godot;

namespace Pvz;

/// <summary>
/// 「伴舞成员」窄口：舞王槽位里放的东西（`docs/架构/重构路线.md` P0-2）。
/// 继承 `IZombieBattle` 拿活着 / 冻 / 黄油 / 啃食 / 定身；只多一个「拿伴舞组件」。
/// </summary>
public interface IZombieBackupDancerMember : IZombieBattle
{
	/// <summary>伴舞组件（这一只不是伴舞时返回 null）</summary>
	IZombieBackupDancer get_backup_dancer();

	/// <summary>出生即继承老大的策反阵营（不播音效、不判胜）</summary>
	void inherit_mind_control();
}
