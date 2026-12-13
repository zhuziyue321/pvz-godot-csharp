using Godot;

namespace Pvz;

/// <summary>
/// 「小鬼被扔」能力：`ZombieImpComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle` / `IEntityAnim`；只补投掷段要改的那几项：
/// 缩放、寒冷、策反、视觉高度、影子、两段专用动作。
///
/// 边界：抛物线积分、落地计时只存组件；宿主不记「飞没飞」。
/// </summary>
public interface IZombieImpHost : IZombieBattle, IEntityAnim
{
	/// <summary>整体缩放（巨人小鬼继承 `mScaleZombie`，血量一起乘 `s²`）</summary>
	void set_body_scale(float value);

	/// <summary>继承寒冷（`mChilledCounter`；默认 10 秒，同 `Zombie.CHILL_SECONDS`）</summary>
	void apply_chill(float seconds = 10.0f);

	/// <summary>继承策反（魅惑巨人扔出来的小鬼也朝右飞）</summary>
	void start_mind_controlled();

	/// <summary>视觉竖直偏移（飞行时按抛物线抬空）</summary>
	void set_visual_offset(float offset);

	/// <summary>影子显隐（腾空段不投影）</summary>
	void set_shadow_visible(bool visible);

	/// <summary>播 `anim_thrown`（24fps 播一次停住）</summary>
	bool play_imp_thrown();

	/// <summary>播 `anim_land`，返回秒数</summary>
	float play_imp_land();
}
