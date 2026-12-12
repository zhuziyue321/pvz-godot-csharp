using Godot;

namespace Pvz;

/// <summary>
/// 打僵尸（冒险 2-5 / 迷你游戏 15）的关卡底座。
///
/// 本模式没有常规出怪表（僵尸全由墓碑一只只放），原版把波写成**固定 20 秒窗口**、
/// 不画旗帜波、也不按血量跳波。墓碑节奏与锤子判定都在 `WhackAZombieDirector`，
/// 关卡自己的开场词 / 卡表留在各自的类里。
/// </summary>
public partial class WhackLevel : BattleLevel
{
	protected override void configure_mode_flow(BattleFlow flow)
	{
		base.configure_mode_flow(flow);
		flow.use_flag_waves = false;
		flow.use_health_skip = false;
		flow.wave_interval_seconds = 20.0f;
		flow.wave_interval_range_seconds = 0.0f;
	}
}
