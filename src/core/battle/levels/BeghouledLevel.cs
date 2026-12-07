using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸迷阵 / 僵尸迷阵·旋风 的共用关卡壳（两个脚本只差 [member twist] 与入场提示）。
///
/// 原版 `Challenge::InitLevel()` 对这两关做的同一套：
///   夜前院 → 棋盘铺满 → 没有小推车 / 钉耙 → 不选卡 / 不铲 → 0 阳光开局 →
///   出怪表只放普 / 路障 / 铁桶（外加旗帜僵尸）→ 首波 2 秒后就来。
/// 胜负不看波次：75 次配对立刻判胜；最后一波之后流程挂着不结束（原版连续挑战，
/// 后面的波次在出怪表里是空的）。
///
/// 移植自 `src/core/battle/levels/beghouled_level.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BeghouledLevel : BattleLevel
{
	public const string ADVICE_DRAG = "点击并拖动来使3个相同植物配对";

	public const string ADVICE_TWIST = "点击并扭转来使3个相同植物配对";

	/// <summary>
	/// 原版 `Board::PickZombieWaves()` 默认白名单（挑战关没有单独写 Beghouled 分支，
	/// 走的是 normal / cone / bucket 三档；旗帜僵尸由旗帜波自带）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> ZOMBIES = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:cone", "pvz:bucket", "pvz:flag" };

	public void _configure_beghouled(bool twist_mode)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/beghouled_level.gd:23");
	}

	/// <summary>
	/// 五张卡：三档升级（升级后的植物卡面 / 原版价格）+ 刷新 100 + 填坑 200
	/// </summary>
	public override Godot.Collections.Array<CardDef> get_starting_cards(ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/beghouled_level.gd:42");
	}

	public CardDef _make_special_card(StringName card_id, string card_name, int sun)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/beghouled_level.gd:64");
	}

	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/beghouled_level.gd:73");
	}

	/// <summary>
	/// 胜负只看配对次数（原版 `Challenge::Update()` 的 `mChallengeScore &gt;= 75`）
	/// </summary>
	public override bool has_custom_victory()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/beghouled_level.gd:91");
	}

	public override bool is_custom_victory_met()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/beghouled_level.gd:95");
	}

	/// <summary>
	/// 连续挑战：波次不会「打完」，这里不会被问到；保守返回 false
	/// </summary>
	public override bool loses_when_waves_cleared()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/beghouled_level.gd:103");
	}
}
