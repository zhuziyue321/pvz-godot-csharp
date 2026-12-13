using Godot;

namespace Pvz;

/// <summary>
/// 「舞王」能力：`ZombieDancerComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`（活着 / 冻 / 黄油 / 啃食 / 定身 / 位姿 / 动画）；
/// 只补舞王特有的几口：入场太空步、指天、两段舞蹈、画面镜像、召唤伴舞。
///
/// 边界：相位、计时、补人节奏、全组停走判定全在组件；槽位放 `IZombieBackupDancerMember`。
/// </summary>
public interface IZombieDancerHost : IZombieBattle, IEntityAnim
{
	/// <summary>这一口有没有能咬的植物（入场太空步撞上就转指天）</summary>
	bool has_eat_prey();

	/// <summary>画面镜像（太空步要反着画，但行走方向仍由 `facing` 决定）</summary>
	void set_draw_mirror(bool mirrored);

	/// <summary>画面镜像回到 `facing` 口径（转指天时用）</summary>
	void refresh_facing_mirror();

	/// <summary>播太空步 `moonwalk`</summary>
	bool play_moonwalk();

	/// <summary>播指天 `anim_point`</summary>
	bool play_point();

	/// <summary>播舞蹈走步段</summary>
	bool play_dance_walk();

	/// <summary>播舞蹈举手段</summary>
	bool play_dance_raise();

	/// <summary>召唤一只伴舞（服务内部建、入存活表、按波次记账）</summary>
	IZombieBackupDancerMember summon_backup(StringName zombie_id, int lane, Vector2 at);

	/// <summary>行为状态切回普通走路（指天 / 定格结束回舞蹈时用）</summary>
	void set_behavior_walk();
}
