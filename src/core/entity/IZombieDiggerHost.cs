using Godot;

namespace Pvz;

/// <summary>
/// 「矿工僵尸」能力：`ZombieDiggerComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`（活着 / 冻 / 走速 / 位姿 / 阴影 / 倒走 / 动作）；
/// 只补钻地特有的四口：藏本体、地面裁剪、四段钻地动作。
///
/// 边界：隧道推进、出土曲线、眩晕计时、镐在不在全在组件。
/// </summary>
public interface IZombieDiggerHost : IZombieBattle, IEntityAnim
{
	/// <summary>藏 / 显示本体（地下段整只不可见，只留土）</summary>
	void set_animator_hidden(bool hidden);

	/// <summary>地面裁剪量（出土时把地下那截切掉）</summary>
	void set_ground_clip(float extra);

	/// <summary>取消地面裁剪</summary>
	void clear_ground_clip();

	/// <summary>播挖掘 `anim_dig`（循环）</summary>
	bool play_digger_dig();

	/// <summary>播钻头 `anim_drill`（循环）</summary>
	bool play_digger_drill();

	/// <summary>播落地 `anim_landing`</summary>
	bool play_digger_landing();

	/// <summary>播打转 `anim_dizzy`，返回一圈秒数</summary>
	float play_digger_dizzy();
}
