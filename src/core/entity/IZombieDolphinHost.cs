using Godot;

namespace Pvz;

/// <summary>
/// 「海豚骑士」能力：`ZombieDolphinComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（位姿 / 行为状态 / 攻击框 / 走速与啃食开关都在那层），
/// 只补海豚特有的表现口：进出水、两支跳水动画、画面偏移与受击框覆盖。
///
/// 边界：五段相位 / 定时点 / 落地高度只存组件。
/// </summary>
public interface IZombieDolphinHost : IZombieBattle
{
	/// <summary>进水（挂鸭子圈 / 水波纹，藏影子；`with_sound = false` 时不出水花声）</summary>
	void enter_pool(bool with_sound = true);

	/// <summary>出水（放回影子、换回走路；`with_sound = false` 时不出水花声）</summary>
	void exit_pool(bool with_sound = true);

	/// <summary>播普通跳水（`jumpinpool`），返回秒数</summary>
	float play_pool_jump();

	/// <summary>播海豚跃起（`dolphinjump`），返回秒数</summary>
	float play_dolphin_jump();

	/// <summary>只挪画面（原版 `mImageOffsetX/Y`；碰撞框不动）</summary>
	void set_image_draw_offset(Vector2 offset);

	/// <summary>写 `mBodyY` 偏移（跳水高度 / 撞坚果后的下落，组件算好取反传进来）</summary>
	void set_visual_offset(float offset);

	/// <summary>临时覆盖受击框（撞高坚果后 `(20,0,42,115)`）</summary>
	void set_zombie_rect_override(Rect2 rect);
}
