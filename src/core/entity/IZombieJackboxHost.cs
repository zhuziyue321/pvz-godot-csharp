using Godot;

namespace Pvz;

/// <summary>
/// 「小丑玩偶匣」能力：`ZombieJackboxComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（活着 / 冻住 / 策反 / 有没有头 / 行 / 受击框 / 消失）；
/// 只补匣子特有的几口：走速、啃食目标、进被动走、爆盒动作、砸罐子关标记。
///
/// 边界：倒计时、早爆、对战口径、爆炸半径与结算全在组件；宿主不认识「匣子」。
/// </summary>
public interface IZombieJackboxHost : IZombieBattle
{
	/// <summary>当前走速（`walk.speed`；没建行走组件时由调用方兜底）</summary>
	float get_walk_speed();

	/// <summary>播 `anim_pop`（28fps 播一次停住）</summary>
	bool play_jackbox_pop();

	/// <summary>本关是不是砸罐子（落地 0.1 秒就炸）</summary>
	bool is_potter_level { get; }
}
