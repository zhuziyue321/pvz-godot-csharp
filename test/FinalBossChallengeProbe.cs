using Godot;

namespace Pvz;

/// <summary>
/// 「僵尸博士的复仇」（迷你游戏，挑战表下标 34）数据探针：关卡表 / 场景 / 传送带 / 血量 / 砸车概率 / 禁种。
///
/// 用法（headless，不跑整场战斗）：
///   godot --headless --path . test/final_boss_challenge_probe.tscn
///
/// 验证点：
///   · 挑战表下标 34 = 迷你游戏页「僵尸博士的复仇」，映射到 `pvz:minigame_final_boss`；
///   · 关卡是非冒险的僵王关：`adventure_level = 0`、`is_final_boss`、场景 `pvz:boss`；
///   · 传送带 6 卡与权重、开局 4 张、10 秒补卡、0.875 倍速全部继承自 5-10；
///   · 本体血量 60000（冒险 5-10 是 40000）、待机砸车 1/2（冒险 1/4）；
///   · 第 9 列（下标 8）仍禁种，第 8 列能种。
/// </summary>
public partial class FinalBossChallengeProbe : Node
{
	private bool _ok = true;

	public override void _Ready()
	{
		var registries = ModLoader.Instance.registries;

		// 挑战表：下标 34 的名字 / 页 / 关卡映射
		var entry = ChallengeDefs.ENTRIES[34].AsGodotDictionary();
		var entry_name = entry["name"].AsString();
		var entry_page = entry["page"].AsInt32();
		_check(entry_page == ChallengeDefs.PAGE_CHALLENGE, $"index 34 page={entry_page}");
		_check(entry_name == "僵尸博士的复仇", $"index 34 name={entry_name}");
		var mapped = ChallengeProgress.get_level_id(34).ToString();
		_check(mapped == "pvz:minigame_final_boss", $"index 34 level_id={mapped}");

		var level = BattleLevels.create(registries, "pvz:minigame_final_boss");
		if (level == null)
		{
			_fail("level did not load");
			_finish();
			return;
		}
		Log.Info($"probe: level id={level.level_id} name={level.display_name} scene={level.scene_id} waves={level.wave_count}");
		_check(level.adventure_level == 0, $"adventure_level={level.adventure_level}");
		_check(level.display_name == "僵尸博士的复仇", $"display_name={level.display_name}");
		_check(level.is_final_boss, "is_final_boss false");
		_check(level.scene_id == BattleScenes.BOSS, $"scene_id={level.scene_id}");
		_check(level.wave_count == 30, $"wave_count={level.wave_count}");
		_check(Mathf.IsEqualApprox(level.first_wave_delay, 2.0f), $"first_wave_delay={level.first_wave_delay}");
		_check(!level.can_choose_cards, "can_choose_cards should be false");
		_check(level.starting_sun == 0, $"starting_sun={level.starting_sun}");
		_check(!level.drop_sky_sun, "drop_sky_sun should be false");
		_check(level.conveyor_mode, "conveyor_mode should be true");

		// 传送带：6 卡 + 权重（原版 `Challenge::GetChallengeDefinition()` 的 IsFinalBossLevel 分支）
		var expected = new Godot.Collections.Dictionary
		{
			{ "pvz:flower_pot", 55 },
			{ "pvz:melon_pult", 10 },
			{ "pvz:jalapeno", 12 },
			{ "pvz:cabbage_pult", 10 },
			{ "pvz:kernel_pult", 5 },
			{ "pvz:ice_shroom", 8 },
		};
		_check(level.conveyor_cards.Count == 6, $"conveyor_cards={level.conveyor_cards.Count}");
		_check(level.conveyor_weights.Count == 6, $"conveyor_weights={level.conveyor_weights.Count}");
		var weight_sum = 0;
		foreach (var row in level.conveyor_weights)
		{
			var card = row["card"].AsString();
			var weight = row["weight"].AsInt32();
			weight_sum += weight;
			_check(expected.ContainsKey(card), $"unexpected conveyor card {card}");
			if (expected.ContainsKey(card))
			{
				_check(expected[card].AsInt32() == weight, $"weight {card}={weight}");
			}
		}
		_check(weight_sum == 100, $"weight sum={weight_sum}");

		// 开局 4 张 + 10 秒补卡 + 0.875 倍速
		_check(level.conveyor_initial_cards.Count == 4, $"initial cards={level.conveyor_initial_cards.Count}");
		_check(level.conveyor_initial_cards.Count == 4
			&& level.conveyor_initial_cards[0] == "pvz:cabbage_pult"
			&& level.conveyor_initial_cards[1] == "pvz:jalapeno"
			&& level.conveyor_initial_cards[2] == "pvz:cabbage_pult"
			&& level.conveyor_initial_cards[3] == "pvz:ice_shroom", "initial card order wrong");
		_check(Mathf.IsEqualApprox(level.conveyor_initial_delay, 10.0f), $"initial delay={level.conveyor_initial_delay}");
		_check(Mathf.IsEqualApprox(level.conveyor_interval_scale, 0.875f), $"interval scale={level.conveyor_interval_scale}");
		// 投放表：原版 `gBossZombieList` 12 种
		_check(level.boss_zombie_pool.Count == 12, $"boss pool={level.boss_zombie_pool.Count}");

		// 血量：挑战 60000、冒险 5-10 仍是 40000；砸车概率 1/2 vs 1/4
		var challenge_health = BossServices.boss_health_for(level);
		var adventure_health = BossServices.boss_health_for(new Adventure0510());
		Log.Info($"probe: boss health challenge={challenge_health} adventure={adventure_health}");
		_check(challenge_health == 60000, $"challenge boss health={challenge_health}");
		_check(adventure_health == 40000, $"adventure boss health={adventure_health}");
		_check(ZombieBossComponent.rv_odds_denominator(false) == 2, "challenge rv odds denominator wrong");
		_check(ZombieBossComponent.rv_odds_denominator(true) == 4, "adventure rv odds denominator wrong");

		// 禁种：第 9 列（下标 8）不给种，第 8 列能种
		var reject_9 = level.get_cell_plant_reject_reason(null, 0, 8);
		var reject_8 = level.get_cell_plant_reject_reason(null, 0, 7);
		_check(!string.IsNullOrEmpty(reject_9), "column 8 should be rejected");
		_check(string.IsNullOrEmpty(reject_8), $"column 7 rejected: {reject_8}");

		_finish();
	}

	private void _check(bool condition, string reason)
	{
		if (condition)
		{
			return;
		}
		_fail(reason);
	}

	private void _fail(string reason)
	{
		_ok = false;
		Log.Error($"probe: {reason}");
	}

	private void _finish()
	{
		Log.Info(_ok ? "probe: final boss challenge ok" : "probe: final boss challenge broken");
		GetTree().Quit(_ok ? 0 : 1);
	}
}
