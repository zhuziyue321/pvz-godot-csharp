using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 教程「种草闪烁期」开关：原版 `Board::DrawBackdrop()` 在
/// `TUTORIAL_LEVEL_1_PLANT_PEASHOOTER` 状态下把 `IMAGE_SOD1ROW` 按
/// `GetFlashingColor(mMainCounter, 75)` 再画一遍 → 整条草皮一明一暗地闪。
///
/// 注意这一段状态是**跟着手里那张卡**走的：`SeedPacket::MouseDown` 拿起卡进状态
/// （草皮开始闪），种下 / 把卡放回出去（`TUTORIAL_LEVEL_1_PICK_UP_PEASHOOTER` / `COMPLETED`）。
/// 所以本事件只负责「这一整段能不能闪」，真正每帧判「手里拿的是不是教程那张卡」在宿主
/// （`BattleScreen.set_tutorial_sod_flash()` → 卡槽 `selected_index`），
/// 拿几次卡都自动对上，不用在流程里一处一处补。
///
/// 原版只有 1-1 用得上（1-2 的教程是向日葵，不进这个状态）。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_sod_flash.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSodFlash : BattleTimelineEvent
{
	/// <summary>
	/// true = 进入闪烁期，false = 离开
	/// </summary>
	public bool active = true;

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.set_tutorial_sod_flash(active);
		await wait_seconds(host, 0.0f);
	}
}
