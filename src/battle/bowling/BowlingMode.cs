using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 坚果保龄球（1-5 首周目 + 迷你游戏 01 / 02）：红线 + 「这一点能不能发射」+ 放坚果。
///
/// 原版这一支在 `Challenge::CanPlantAt()` / `Board::CanPlantAt()` 里按
/// `IsWallnutBowlingLevel()` 分叉；本地搬成一个模式节点，管理器不再认识「保龄球」。
///
/// 红线只是视觉提示（原版 `Challenge::Draw()` 的 `IMAGE_WALLNUT_BOWLINGSTRIPE`，画在 (268, 77)），
/// 判定看 [constant MAX_COL]：原版只判「行能走、列不超过第 3 列」。
///
/// 移植自 `src/battle/bowling/bowling_mode.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BowlingMode : BattleMode
{
	/// <summary>
	/// 红线贴图与落点（22×502）
	/// </summary>
	public const string STRIPE_TEXTURE = "res://pak/images/Wallnut_bowlingstripe.png";

	public static readonly Vector2 STRIPE_POSITION = new Vector2(268.0f, 77.0f);

	/// <summary>
	/// 能发射的最大列（原版 `BOWLING_LINE_COL`，第 3 列）
	/// </summary>
	public const int MAX_COL = 2;

	/// <summary>
	/// 首周目 1-5 的关号：那一关的红线要等戴夫说到「我们去玩保龄球！」才出现
	/// </summary>
	public const int FIRST_ADVENTURE_LEVEL = 5;

	/// <summary>
	/// 首周目「命中掉钱」开闸的关号（原版 `!IsFirstTimeAdventureMode() || level &gt; 10`）
	/// </summary>
	public const int COIN_REWARD_LEVEL = 10;

	private TextureRect _stripe = null;

	private Godot.Collections.Array<BowlingNut> _nuts = new Godot.Collections.Array<BowlingNut> {  };

	/// <summary>
	/// 这一关坚果撞僵尸掉不掉钱（1-5 首通不掉，重打 / 迷你游戏掉）
	/// </summary>
	private bool _coin_rewards = true;

	public override bool setup_mode(BattleManager battle_manager, BattleLevel level_def, Node host_node = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:27");
	}

	/// <summary>
	/// 原版条件 `(!IsFirstTimeAdventureMode() || mPlayerInfo-&gt;GetLevel() &gt; 10)`
	/// </summary>
	public bool _resolve_coin_rewards(BattleLevel level_def)
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:36");
	}

	/// <summary>
	/// 红线：挂在草坪层最底下（跟地图一起平移）
	/// </summary>
	public void _build_stripe()
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:45");
	}

	/// <summary>
	/// 显示 / 隐藏红线（1-5 台词念到时显示；幂等）
	/// </summary>
	public void show_stripe(bool visible = true)
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:70");
	}

	/// <summary>
	/// 这一点能不能发射（空串 = 能；否则是给玩家看的原因）
	///
	/// 原版 `Board::CanPlantAt()` 在 `IsWallnutBowlingLevel()` 下只判两件事：
	/// 行能走、列不超过 [constant MAX_COL]。
	/// </summary>
	public string reject_reason(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:79");
	}

	/// <summary>
	/// 在 [param lane] 行、[param col] 列放出一颗保龄坚果
	///
	/// 返回场上的坚果实体（已入树、卡已消耗）；发射被拒返回 null。
	/// </summary>
	public BowlingNut launch(int card_index, int lane, int col)
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:111");
	}

	/// <summary>
	/// 场上的保龄坚果（测试 / 关卡脚本读）
	/// </summary>
	public Godot.Collections.Array<BowlingNut> get_nuts()
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:145");
	}

	public void _on_nut_finished(BowlingNut nut)
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:149");
	}

	/// <summary>
	/// 命中掉钱：币挂在战斗场景的 UI 层（核心层不认屏幕坐标），交给宿主造
	/// </summary>
	public void _drop_bowling_coin(StringName kind, Vector2 board_pos)
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:154");
	}

	public bool _is_level_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/battle/bowling/bowling_mode.gd:159");
	}
}
