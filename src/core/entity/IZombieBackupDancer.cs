using Godot;

namespace Pvz;

/// <summary>
/// 伴舞组件对外的窄口（`docs/架构/重构路线.md` P0-2）：舞王只认这四件事，
/// 不需要知道伴舞内部在跟哪一拍。
/// </summary>
public interface IZombieBackupDancer
{
	/// <summary>接老大（宿主 + 舞王组件两半）并从地里升起</summary>
	void attach_leader(IZombieBattle leader, ZombieDancerComponent leader_dancer);

	/// <summary>断线（被策反 / 老大清槽），之后按自己的 4.6 秒循环跳</summary>
	void detach_leader();

	/// <summary>是否正在从地里升起</summary>
	bool is_rising();

	/// <summary>升起这一段不许啃</summary>
	bool blocks_eating();
}
