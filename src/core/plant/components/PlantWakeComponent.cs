using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 咖啡豆：照原版 `Plant::UpdateCoffeeBean()`。
///
/// 种在睡着的蘑菇头上（叠种一层），叫醒下面那株，自己播 `anim_crumble` 后消失。
/// 原版是 `mWakeUpCounter = 100` 慢慢醒；本作 `Plant.wake_up()` 直接换回待机 + `wakeup.ogg`。
///
/// 种下去时咖啡豆只占 `stack_level = 1`，下面的蘑菇仍是本格的主植物（见 `BattleManager`）。
///
/// 移植自 `src/core/plant/components/plant_wake_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantWakeComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `anim_crumble` 播完即 `Die()`；缺动画时按 0.6 秒兜底
	/// </summary>
	public const float CRUMBLE_FALLBACK_SECONDS = 0.6f;

	private bool _done = false;

	private float _fallback = CRUMBLE_FALLBACK_SECONDS;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_wake_component.gd:17");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_wake_component.gd:23");
	}

	#region 内部

	/// <summary>
	/// 叫醒下面那株（原版 `GetTopPlantAt(..., TOPPLANT_ONLY_NORMAL_POSITION)`）
	/// </summary>
	public void _wake()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_wake_component.gd:33");
	}

	public void _on_animation_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_wake_component.gd:43");
	}

	public void _finish()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_wake_component.gd:50");
	}

	/// <summary>
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_wake_component.gd:58");
	}

	#endregion
}
