using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 搭本关的草皮层（原版 `Board::Draw()` 的逐关 unsodded 分支）：固定层进关就是满宽，
/// 揭示层宽 0 等着「铺草坪」那一拍（`BattleEventRollSod` / `roll_sod()`）从左往右铺开。
///
/// 铺满时长固定 2 秒（原版 `TimeRollSodStart=6000..End=8000`），关卡不再各自配。
/// 没有揭示层的关（1-3）只搭固定层，流程里不用 `roll_sod()`。
/// 二周目起宿主整份忽略（满 5 行草皮，没有铺草演出）。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_set_sod_layers.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSetSodLayers : BattleTimelineEvent
{
	/// <summary>
	/// 草皮层（每层 `{texture, position, reveal, width, src_x}`）：
	///   · `reveal = false`：进关就是满宽（继承上一关已经铺好的草皮）；
	///   · `reveal = true`：宽 0 起步，等 `roll_sod()` 铺满；
	///   · `width` 缺省 = 贴图宽；`src_x &gt; 0` 时从源图该 x 起裁（1-4 用正常底图揭开最后两行）。
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> layers = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 铺草过程中的草皮卷 + 泥点（每项 `{offset, particle}`）；空 = 1-1 的单卷口径
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> rolls = new Godot.Collections.Array<GodotDictionary> {  };

	public override async Task run(Node host)
	{
		if (host is BattleScreen screen)
			screen.set_sod_layers(BattleLevel.ToVariantArray(layers), BattleLevel.ToVariantArray(rolls));
		await wait_seconds(host, 0.0f);
	}
}
