using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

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
	/// 首周目 1-5：那一关的红线要等戴夫说到「我们去玩保龄球！」才出现
	/// </summary>
	public static readonly HashSet<StringName> FIRST_ADVENTURE_LEVEL_IDS = BattleLevels.make_id_set(5);

	/// <summary>
	/// 首周目「命中掉钱」的关（原版 `!IsFirstTimeAdventureMode() || level &gt; 10`：
	/// 1-1~1-10 之外、以及重打都掉钱）
	/// </summary>
	public static readonly HashSet<StringName> COIN_REWARD_LEVEL_IDS = BattleLevels.make_id_set(
		1, 2, 3, 4, 5, 6, 7, 8, 9, 10);

	private TextureRect _stripe = null;

	private Godot.Collections.Array<BowlingNut> _nuts = new Godot.Collections.Array<BowlingNut> {  };

	/// <summary>
	/// 这一关坚果撞僵尸掉不掉钱（1-5 首通不掉，重打 / 迷你游戏掉）
	/// </summary>
	private bool _coin_rewards = true;

	public override bool setup_mode(BattleManager battle_manager, BattleLevel level_def, Node host_node = null)
	{
		if (!base.setup_mode(battle_manager, level_def, host_node))
		{
			return false;
		}
		_coin_rewards = _resolve_coin_rewards(level_def);
		_build_stripe();
		return true;
	}

	/// <summary>
	/// 原版条件 `(!IsFirstTimeAdventureMode() || mPlayerInfo-&gt;GetLevel() &gt; 10)`
	/// </summary>
	public bool _resolve_coin_rewards(BattleLevel level_def)
	{
		if (level_def == null || level_def.adventure_level <= 0)
		{
			return true;
		}
		if (!BattleLevels.is_one_of(level_def.adventure_level, COIN_REWARD_LEVEL_IDS))
		{
			return true;
		}
		return _is_level_cleared();
	}

	/// <summary>
	/// 红线：挂在草坪层最底下（跟地图一起平移）
	/// </summary>
	public void _build_stripe()
	{
		var map = manager != null ? manager.get_map() : null;
		if (map == null)
		{
			return;
		}
		var texture = AssetRegistry.get_texture(STRIPE_TEXTURE);
		if (texture == null)
		{
			Log.Error($"保龄球：红线贴图缺失（{STRIPE_TEXTURE}）");
			return;
		}
		var stripe = new TextureRect();
		stripe.Name = "BowlingStripe";
		stripe.Texture = texture;
		stripe.Position = STRIPE_POSITION;
		stripe.Size = texture.GetSize();
		stripe.MouseFilter = Control.MouseFilterEnum.Ignore;
		stripe.ZIndex = -1;
		// 首周目 1-5 先藏（原版由戴夫那句台词的 on_talk_event 打开）
		stripe.Visible = !(level != null
			&& BattleLevels.is_one_of(level.adventure_level, FIRST_ADVENTURE_LEVEL_IDS)
			&& !_is_level_cleared());
		_stripe = stripe;
		var lawn = map.get_lawn();
		lawn.AddChild(stripe);
		lawn.MoveChild(stripe, 0);
	}

	/// <summary>
	/// 显示 / 隐藏红线（1-5 台词念到时显示；幂等）
	/// </summary>
	public void show_stripe(bool visible = true)
	{
		if (_stripe != null && IsInstanceValid(_stripe))
		{
			_stripe.Visible = visible;
		}
	}

	/// <summary>
	/// 这一点能不能发射（空串 = 能；否则是给玩家看的原因）
	///
	/// 原版 `Board::CanPlantAt()` 在 `IsWallnutBowlingLevel()` 下只判两件事：
	/// 行能走、列不超过 [constant MAX_COL]。
	/// </summary>
	public string reject_reason(int card_index, int lane, int col)
	{
		if (manager == null)
		{
			return "战斗已经结束";
		}
		if (!flow_is_running())
		{
			// 开战之前（1-5 的铲子教学）只能拿铲子：原版保龄球关这一拍还不收发射
			return "还没开战";
		}
		var seed_bank = manager.seed_bank;
		if (seed_bank == null)
		{
			return "卡槽不可用";
		}
		var reason = seed_bank.get_reject_reason(card_index);
		if (reason != "")
		{
			return reason;
		}
		if (lane < 0 || lane >= manager.get_row_count())
		{
			return "这里不能发射（行号越界）";
		}
		var map = manager.get_map();
		if (map != null && !map.can_use_row(lane))
		{
			return "这一行还没铺草皮";
		}
		if (col < 0)
		{
			return "这里不能发射（列号越界）";
		}
		if (col > MAX_COL)
		{
			return "只能在前三列发射";
		}
		var card = seed_bank.get_card(card_index);
		if (card == null)
		{
			return "卡片数据缺失";
		}
		if (PlantRegistry.find(ModLoader.Instance.registries, card.plant_id) == null)
		{
			return "这张卡没有对应的坚果";
		}
		return "";
	}

	/// <summary>
	/// 在 [param lane] 行、[param col] 列放出一颗保龄坚果
	///
	/// 返回场上的坚果实体（已入树、卡已消耗）；发射被拒返回 null。
	/// </summary>
	public BowlingNut launch(int card_index, int lane, int col)
	{
		var reason = reject_reason(card_index, lane, col);
		if (reason != "")
		{
			Log.Warn($"保龄球：发射被拒（{lane}, {col}）：{reason}");
			return null;
		}
		var seed_bank = manager.seed_bank;
		var map = manager.get_map();
		if (seed_bank == null || map == null)
		{
			return null;
		}
		var card = seed_bank.get_card(card_index);
		if (card == null)
		{
			return null;
		}
		var nut = new BowlingNut();
		nut.Name = "BowlingNut";
		nut.Position = map.get_plant_anchor(col, lane);
		nut.ZIndex = RenderLayers.row(lane, RenderLayers.ROW_BOWLING_NUT);
		manager.get_battlefield().AddChild(nut);
		if (!nut.setup(manager, card.plant_id, lane,
			Callable.From((StringName kind, Vector2 at) => _drop_bowling_coin(kind, at)), _coin_rewards))
		{
			nut.QueueFree();
			return null;
		}
		if (!seed_bank.try_use_or_undo(card_index, nut))
		{
			return null;
		}
		_nuts.Add(nut);
		nut.finished += (BowlingNut ended) => _on_nut_finished(ended);
		CoreEvents.emit_card_used(card_index, card.id, card.sun_cost);
		return nut;
	}

	/// <summary>
	/// 场上的保龄坚果（测试 / 关卡脚本读）
	/// </summary>
	public Godot.Collections.Array<BowlingNut> get_nuts()
	{
		return _nuts;
	}

	public void _on_nut_finished(BowlingNut nut)
	{
		_nuts.Remove(nut);
	}

	/// <summary>
	/// 命中掉钱：币挂在战斗场景的 UI 层（核心层不认屏幕坐标），交给宿主造
	/// </summary>
	public void _drop_bowling_coin(StringName kind, Vector2 board_pos)
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("drop_bowling_coin"))
		{
			host.Call("drop_bowling_coin", kind, board_pos);
		}
	}

	public bool _is_level_cleared()
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("is_level_cleared"))
		{
			return (bool)host.Call("is_level_cleared");
		}
		return false;
	}
}
