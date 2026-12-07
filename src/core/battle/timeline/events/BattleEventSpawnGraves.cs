using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 立夜晚关的墓碑（原版 `CutScene` 的 `aTimeGraveStoneStart`：`mBoard-&gt;mEnableGraveStones = true`
/// + `AddGraveStoneParticles()`）。
///
/// 只负责「让墓碑开始从土里升起来」，**不等它们立完**：原版这一刻卡槽落下、小推车入场、
/// 「准备…安放…植物」都在同一条时间轴上并行推进，墓碑在 1 秒里自己升到位。
///
/// [member graves] 直接沿用关卡字段（`BattleLevel.grave_stones`），事件不复制一份配置。
///
/// 移植自 `src/core/battle/timeline/events/battle_event_spawn_graves.gd`（`extends BattleTimelineEvent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleEventSpawnGraves : BattleTimelineEvent
{
	/// <summary>
	/// 本关的墓碑配置（每项 `{col, count}`）
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> graves = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 宿主（`battle_screen.gd`）上的方法名
	/// </summary>
	public static readonly StringName HOST_METHOD = "spawn_graves";

	public override async Task run(Node host)
	{
		if (host is not BattleScreen screen || graves.Count == 0)
		{
			await wait_seconds(host, 0.0f);
			return;
		}
		screen.spawn_graves(graves);
		await wait_seconds(host, 0.0f);	}
}
