using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 「显示僵尸受伤」的战斗侧实现：订阅全局 `entity.damaged`，在本场草坪层的僵尸身上弹数字。
///
/// 僵尸本体不再认识这个设置（没有 `GameplaySettings` 引用，也没有 `_show_damage_number()`）：
/// 伤害结算照常走 `Entity.take_damage()`，本节点只在事件之后补一个纯表现的 `DamageNumber`。
///
/// 口径：
///   · 只认本场草坪层上的僵尸（`pvz:entity is Zombie` 且父节点是建场时给的那层）；
///   · 残血流失（`TYPE_LOSS`）不弹，避免掉头后刷屏；
///   · 数值用 `pvz:amount`（含护盾 / 头盔吃掉的量），打铁桶 / 铁网门也能看到数字；
///   · 层级 = 僵尸 `z_index + 2`（压在同行僵尸之上、下一行之下），封顶 `RenderLayers.Z_MAX`。
///
/// 由 `BattleScreen._create_assists()` 建一次；`_exit_tree()` 退订，不留回调。
///
/// 移植自 `src/battle/assist/damage_number_layer.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DamageNumberLayer : Node
{
	/// <summary>
	/// 相对僵尸层级的偏移（与搬走前的僵尸实现同口径）
	/// </summary>
	public const int Z_OFFSET = RenderLayers.ROW_DAMAGE_NUMBER;

	/// <summary>
	/// 层级封顶（与实体 / 覆盖层的最高一层一致）
	/// </summary>
	public const int Z_MAX = RenderLayers.Z_MAX;

	/// <summary>
	/// 本场战场层（僵尸的父节点，平时就是 `BattleMap.get_lawn()`，由 `BattleManager.get_battlefield()` 给）
	/// </summary>
	private Node _lawn = null;

	/// <summary>
	/// 装配：记下草坪层并订阅伤害事件；失败返回 false（已打日志）
	/// </summary>
	public bool setup(Node lawn)
	{
		if (lawn == null)
		{
			Log.Error("伤害数字：草坪层为空，显示不可用");
			return false;
		}
		_lawn = lawn;
		ModLoader.Instance.events.subscribe(CoreEvents.ENTITY_DAMAGED, _on_entity_damaged, 0, this);
		return true;
	}

	public override void _ExitTree()
	{
		ModLoader.Instance.events.unsubscribe_owner(this);
	}

	/// <summary>
	/// 一发伤害结算完（`entity.damaged`）：是这场的僵尸、不是流失、量为正才弹
	/// </summary>
	public void _on_entity_damaged(GodotDictionary damage)
	{
		if (_lawn == null || !GameplaySettings.Instance.is_show_damage())
		{
			return;
		}
		var zombie = damage[DamageKeys.ENTITY].As<Zombie>();
		if (zombie == null || !GodotObject.IsInstanceValid(zombie) || zombie.GetParent() != _lawn)
		{
			return;
		}
		// 缺 type 时按普通伤害算（与 DamageKeys.create 的缺省一致）
		StringName damage_type = damage.ContainsKey(DamageKeys.TYPE)
			? (StringName)damage[DamageKeys.TYPE].AsStringName()
			: DamageKeys.TYPE_NORMAL;
		if (damage_type == DamageKeys.TYPE_LOSS)
		{
			return;
		}
		int amount = DamageKeys.amount(damage);
		if (amount <= 0)
		{
			return;
		}
		DamageNumber.spawn(_lawn, zombie.get_zombie_rect().GetCenter(),
				Math.Min(zombie.ZIndex + Z_OFFSET, Z_MAX), amount);
	}
}
