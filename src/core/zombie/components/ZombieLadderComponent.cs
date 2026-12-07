using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 梯子僵尸（原版 `ZOMBIE_LADDER`）的扛梯 / 架梯行为。
///
/// 原版 `Zombie::UpdateLadder()`：扛着梯子（`PHASE_LADDER_CARRYING`）时只找
/// **坚果 / 高坚果 / 南瓜头**，且该格还没有梯子；走到攻击框重叠就停下播
/// `anim_placeladder`（24fps、播一次停住），播完在格子上 `AddALadder()`、
/// 播 `SOUND_LADDER_ZOMBIE`、`DetachShield()`（摘掉 500 梯盾），然后自己先爬过去。
///
/// 扛梯期间不啃任何植物（原版 `CanTargetPlant()` 只认上面三种目标）；
/// 梯盾被打破（`mShieldHealth == 0`）后梯子没了，恢复普通僵尸的走 / 啃。
/// 架出去的梯子对所有僵尸生效，爬梯本身归 `ZombieClimbComponent`。
///
/// 移植自 `src/core/zombie/components/zombie_ladder_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieLadderComponent : Node
{
	/// <summary>
	/// 梯子只架在这三种植物上（原版 `ATTACKTYPE_LADDER` 的目标）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> LADDER_TARGET_IDS = new Godot.Collections.Array<StringName> { "pvz:wall_nut", "pvz:tall_nut", "pvz:pumpkin" };

	/// <summary>
	/// 原版 `GetRectOverlap(...) &gt;= 20` 才算够到
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// `placeladder` 缺失时的兜底时长（模组品种）
	/// </summary>
	public const float PLACE_FALLBACK_SECONDS = 0.9f;

	/// <summary>
	/// 原版架梯音效 `SOUND_LADDER_ZOMBIE`
	/// </summary>
	public const string SOUND_PLACE = "res://pak/sounds/ladder_zombie.ogg";

	private Zombie _zombie = null;

	/// <summary>
	/// 还扛着梯子、行为生效
	/// </summary>
	private bool _active = false;

	/// <summary>
	/// 正在播 `placeladder`，播完才真正落梯
	/// </summary>
	private bool _placing = false;

	private float _timer = 0.0f;

	private Plant _target = null;

	public void setup(Zombie host)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:34");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:44");
	}

	/// <summary>
	/// 找同行、攻击框重叠 ≥ 20、且该格还没有梯子的坚果 / 高坚果 / 南瓜头（叠种取最上层）
	/// </summary>
	public Plant _find_target()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:66");
	}

	public void _begin_place(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:90");
	}

	/// <summary>
	/// 架梯动画播完：落梯 → 摘梯盾 → 自己先爬过去
	/// </summary>
	public void _finish_place()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:100");
	}

	/// <summary>
	/// 梯子没了（梯盾碎 / 没有落梯服务）：解除扛梯限制，按普通僵尸继续
	/// </summary>
	public void _stop()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:125");
	}

	public void _play_place_sound()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:136");
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴交集
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_ladder_component.gd:147");
	}
}
