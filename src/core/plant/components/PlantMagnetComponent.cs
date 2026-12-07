using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 磁力菇：照原版 `Plant::UpdateMagnetShroom()` + `MagnetShroomAttactItem()`。
///
/// 每 0.2 秒扫一次附近（本行 ±2）的金属：铁桶 / 橄榄球头盔 / 铁网门（原版还包括梯子、
/// 跳跳杆、杰克盒子、矿工镐 —— 跳跳已移植但吸杆分支未接，其余品种未移植）。
/// 判定是植物中心 `(mX+40, mY+40)` 的椭圆（原版 230x270，僵尸正在吃时 280x320），
/// 取「距离 + |行差| * 80」最近的一只。
///
/// 吸到之后：
///   1. `anim_shooting` + `FOLEY_MAGNETSHROOM`，金属件从僵尸身上飞向磁力菇（0.5 秒补间）；
///   2. `mStateCountdown = 1500`（15 秒）内停在 `anim_nonactive_idle2`，金属件挂在头顶；
///   3. 到点回 `anim_idle`，金属件消失（原版 `GetFreeMagnetItem()` 的那个槽位清空）。
///
/// 僵尸侧的剥离走 `Zombie.strip_metal_item()`（不喷「掉地上」的粒子，只把部件藏掉）。
///
/// 移植自 `src/core/plant/components/plant_magnet_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantMagnetComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 一轮扫描的间隔（原版逐 tick，这里降到 5 tick 一次）
	/// </summary>
	public const float SCAN_INTERVAL = 0.2f;

	/// <summary>
	/// 金属件飞向头顶的补间时长
	/// </summary>
	public const float PULL_SECONDS = 0.5f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FOLEY_MAGNETSHROOM`
	/// </summary>
	public const string MAGNET_SOUND = "res://pak/sounds/magnetshroom.ogg";

	/// <summary>
	/// 金属件挂在植物原点（格子左上）的偏移：原版 `mDestOffsetX/Y` 是 20~30
	/// </summary>
	public static readonly Vector2 HOLD_OFFSET = new Vector2(40.0f, 5.0f);

	/// <summary>
	/// 僵尸正在吃植物时的判定椭圆（原版 280x320）
	/// </summary>
	public const float EATING_RADIUS_X = 280.0f;

	public const float EATING_RADIUS_Y = 320.0f;

	public enum State
	{
		READY,
		SUCKING,
		CHARGING,
	}

	private State _state = State.READY;

	private float _scan = 0.0f;

	private float _left = 0.0f;

	private float _suck_seconds = 1.5f;

	private float _hold_seconds = 15.0f;

	private float _radius_x = 230.0f;

	private float _radius_y = 270.0f;

	private Sprite2D _item = null;

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:43");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:51");
	}

	public override void _ExitTree()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:70");
	}

	#region 内部

	/// <summary>
	/// 扫最近的一只带金属僵尸；吸到就切 `anim_shooting`
	/// </summary>
	public void _try_suck()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:76");
	}

	/// <summary>
	/// 行 ±2、椭圆内的金属僵尸，按「距离 + |行差| * 80」取最近
	/// </summary>
	public Zombie _find_metal_zombie()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:92");
	}

	/// <summary>
	/// 椭圆命中（原版 `GetOvalRectOverlap()`：230x270 / 吃植物时 280x320）
	/// </summary>
	public bool _in_oval(Vector2 center, Vector2 point, float width, float height)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:119");
	}

	/// <summary>
	/// 金属件从僵尸身上飞到头顶：一个 Sprite2D + 0.5 秒补间
	/// </summary>
	public void _pull_item(GodotDictionary info)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:128");
	}

	/// <summary>
	/// 吸完换成「头顶挂着东西」的待机
	/// </summary>
	public void _enter_charging()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:156");
	}

	/// <summary>
	/// 15 秒到：回普通待机、金属件消失
	/// </summary>
	public void _finish()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:165");
	}

	public void _clear_item()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:171");
	}

	public StringName _anim(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_magnet_component.gd:177");
	}

	#endregion
}
