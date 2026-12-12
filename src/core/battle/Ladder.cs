using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 场上的一把梯子（原版 `GridItem` 的 `GRIDITEM_LADDER`）：只做贴图，不参与碰撞。
///
/// 梯子由梯子僵尸架在坚果 / 高坚果 / 南瓜头那一格；之后任何地面僵尸走到这格都不再啃植物，
/// 改从梯子上翻过去（见 `ZombieClimbComponent`）。植物被吃掉 / 铲掉后梯子仍留在格子上，
/// 直到本场结束 —— 与原版 `GridItem` 同生命周期。
///
/// 贴图用 `Zombie_ladder_5.png`（原版 `GridItem::DrawLadder()` 的 `IMAGE_REANIM_ZOMBIE_LADDER_5`），
/// 画在格子左上 `(25, -4)`、缩放 0.8。
///
/// 移植自 `src/core/battle/ladder.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Ladder : Node2D
{
	public const string TEXTURE_PATH = "res://pak/reanim/Zombie_ladder_5.png";

	/// <summary>
	/// 原版 `DrawLadder()` 的贴图偏移与缩放
	/// </summary>
	public static readonly Vector2 DRAW_OFFSET = new Vector2(25.0f, -4.0f);

	public const float DRAW_SCALE = 0.8f;

	/// <summary>
	/// 压在植物（行步长 +10）之上、僵尸（+30）之下
	/// </summary>
	public const int Z_OFFSET = RenderLayers.ROW_LADDER;

	public int lane = 0;

	public int col = 0;

	private Sprite2D _sprite = null;

	/// <summary>
	/// 在 `at`（格子左上角，战场坐标）摆一把梯子
	/// </summary>
	public void setup(int grid_lane, int grid_col, Vector2 at)
	{
		lane = grid_lane;
		col = grid_col;
		Position = at;
		ZIndex = RenderLayers.row(lane, Z_OFFSET);
		_sprite = new Sprite2D();
		_sprite.Name = "Sprite";
		_sprite.Centered = false;
		_sprite.Texture = AssetRegistry.get_texture(TEXTURE_PATH);
		_sprite.Position = DRAW_OFFSET;
		_sprite.Scale = new Vector2(DRAW_SCALE, DRAW_SCALE);
		AddChild(_sprite);
	}

	/// <summary>
	/// 原版 `Board::KillAllZombiesInRadius()` 的收尾段：圆心格切比雪夫 ≤ [param range] 的梯子全部拆掉。
	/// 樱桃（115 / ±1 行）、毁灭菇（250 / ±3 行）、玉米炮（115 / ±1 行）都靠这条清梯子。
	///
	/// [param context] 只用来找 `BattleManager`（植物 / 子弹都行）：管理器是地图的**兄弟**节点，
	/// 植物 / 子弹沿父链先碰到的是 `BattleMap`，所以碰不到管理器就改问地图要（`manager` 是注入的）。
	/// </summary>
	public static void die_in_area(Node context, int lane, int col, int range)
	{
		BattleManager manager = null;
		BattleMap map = null;
		Node node = context;
		while (node != null)
		{
			if (node is BattleManager found)
			{
				manager = found;
				break;
			}
			if (node is BattleMap found_map)
			{
				map ??= found_map;
			}
			node = node.GetParent();
		}
		if (manager == null && map != null)
		{
			manager = map._resolve_manager() as BattleManager;
		}
		if (manager == null || manager.get_battlefield() == null)
		{
			return;
		}
		foreach (Node child in manager.get_battlefield().GetChildren())
		{
			if (child is not Ladder ladder || !IsInstanceValid(ladder))
			{
				continue;
			}
			if (Mathf.Abs(ladder.col - col) > range || Mathf.Abs(ladder.lane - lane) > range)
			{
				continue;
			}
			/* `GridItemDie()`：连字典一起清，下次还能量 */
			manager.remove_ladder(ladder.lane, ladder.col);
		}
	}
}
