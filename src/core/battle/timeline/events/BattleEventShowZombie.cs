using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 展示僵尸：原版开场把镜头拉到草坪右侧、让玩家先看一眼要面对的僵尸。
///
/// 与 Dream `LevelTimelineEventShowZombie` 同序（摆预览僵尸 → 停 → 右移），停留时长照原版
/// `../stabledecompile-master/Lawn/CutScene.cpp` 的过场时间轴：
///   · 过场 0 ~ `TimePanRightStart`(1500 tick) 停在房子前，1.5 秒后才起右移；
///   · 右移 2000 tick（`TimePanRightStart` → `TimePanRightEnd`）到右侧马路；
///   · 停到最后一步选卡 / 左移开始（选卡关 3500 → 4000 是 0.5 秒，见 [member hold_seconds]）。
/// 摄像机归位交给 `choose_card()` / `camera_back()`。
///
/// [zombie_ids] 本关出怪表（`BattleLevel.preview_zombie()` 传进来；原版 `show_zombie(refresh_types)` 同口径）
///
/// 移植自 `src/core/battle/timeline/events/battle_event_show_zombie.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventShowZombie : BattleTimelineEvent
{
	public Godot.Collections.Array<StringName> zombie_ids = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 摆好僵尸后的停留秒数（原版过场 0 ~ `TimePanRightStart` = 1500 tick；Dream 写 1.0 秒）
	/// </summary>
	public float preview_seconds = 1.5f;

	/// <summary>
	/// 右移到位后的停留秒数：原版选卡关等到 `TimeSeedChoserSlideOnStart`(4000) = 0.5 秒，
	/// 不选卡的关直接等到左移开始 `TimePanLeftStart`(4500) = 1.0 秒（由宿主按 `can_choose_cards` 传）
	/// </summary>
	public float hold_seconds = 0.5f;

	public override async Task run(Node host)
	{
		if (host is not BattleScreen screen)
			return;
		// 等僵尸场景进缓存再摆（不再在过场第一帧同步读场景，那会硬卡几秒）
		await screen.show_zombie_preview(zombie_ids);
		if (!_is_host_alive(host))
			return;
		await wait_seconds(host, preview_seconds);
		if (!_is_host_alive(host))
			return;
		// 右移要等落地（2 秒）再算「停一会儿」：不等的话流程会在半路上就进下一步
		await screen.move_camera_look_zombie();
		if (!_is_host_alive(host))
			return;
		await wait_seconds(host, hold_seconds);
	}
}
