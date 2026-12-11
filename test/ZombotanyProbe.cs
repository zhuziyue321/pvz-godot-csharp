using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 「植物僵尸 / 植物僵尸 2」冒烟探针：两关的允许列表、六种头的数据、以及**30 波里到底出不出**
/// （窝瓜头 / 辣椒头是这关的招牌，只验数据存在不算数 —— 要过一遍真实的 `ZombieWaves.build_wave`）。
///
/// 行为（辣椒走到半路自爆、窝瓜跳起来砸）需要一块草坪，探针不建战斗，见 `docs/模块/植物僵尸.md` §9 的人工回归。
///
/// 用法（headless）：
///   godot --headless --path . test/zombotany_probe.tscn
/// </summary>
public partial class ZombotanyProbe : Node
{
	/// <summary>第一关（挑战 15）：原版 `WAR_AND_PEAS` 只开豌豆 / 坚果</summary>
	private static readonly Godot.Collections.Array<StringName> LEVEL1_EXPECTED = new Godot.Collections.Array<StringName>
	{
		"pvz:pea_head", "pvz:wallnut_head",
	};

	/// <summary>第二关（挑战 31）：六种头，**含窝瓜 / 辣椒**</summary>
	private static readonly Godot.Collections.Array<StringName> LEVEL2_EXPECTED = new Godot.Collections.Array<StringName>
	{
		"pvz:pea_head", "pvz:wallnut_head", "pvz:jalapeno_head",
		"pvz:gatling_head", "pvz:tallnut_head", "pvz:squash_head",
	};

	/// <summary>第二关 30 波，跑几遍（每遍换种子）看六种是不是都能抽到</summary>
	private const int WAVE_SAMPLES = 6;

	private bool _ok = true;

	public override void _Ready()
	{
		var registries = ModLoader.Instance.registries;

		var level1 = _check_level(registries, "pvz:minigame_zombotany", "植物僵尸", LEVEL1_EXPECTED, 20);
		var level2 = _check_level(registries, "pvz:minigame_zombotany_2", "植物僵尸 2", LEVEL2_EXPECTED, 30);
		_check_defs(registries);
		_check_pool_rules();
		_check_pea_plants(registries);
		if (level1 != null && level2 != null)
		{
			_check_waves(registries, level1, 20, LEVEL1_EXPECTED);
			_check_waves(registries, level2, 30, LEVEL2_EXPECTED);
		}

		Log.Info(_ok ? "probe: zombotany ok" : "probe: zombotany broken");
		GetTree().Quit(_ok ? 0 : 1);
	}

	private BattleLevel _check_level(ModRegistries registries, string id, string name,
		Godot.Collections.Array<StringName> expected, int waves)
	{
		var level = BattleLevels.create(registries, id) as BattleLevel;
		if (level == null)
		{
			_fail($"{name}：关卡建不起来");
			return null;
		}
		var allowed = level.allowed_zombies ?? new Godot.Collections.Array<StringName>();
		Log.Info($"probe: level {name} scene={level.scene_id} waves={level.wave_count} "
			+ $"allowed={string.Join('/', allowed)}");
		if (level.wave_count != waves)
		{
			_fail($"{name}：波数应为 {waves}，实际 {level.wave_count}");
		}
		if (allowed.Count != expected.Count)
		{
			_fail($"{name}：允许出怪应是 {expected.Count} 种，实际 {allowed.Count}");
		}
		foreach (var want in expected)
		{
			if (!allowed.Contains(want))
			{
				_fail($"{name}：允许列表少了 {want}");
			}
		}
		return level;
	}

	/// <summary>六种头的数据：`zombotany` 标记、血量、窝瓜头不能下水</summary>
	private void _check_defs(ModRegistries registries)
	{
		var kinds = new Dictionary<string, string>
		{
			{ "pvz:pea_head", "pea" },
			{ "pvz:wallnut_head", "wallnut" },
			{ "pvz:jalapeno_head", "jalapeno" },
			{ "pvz:gatling_head", "gatling" },
			{ "pvz:tallnut_head", "tallnut" },
			{ "pvz:squash_head", "squash" },
		};
		foreach (var pair in kinds)
		{
			var def = ZombieRegistry.find(registries, pair.Key);
			if (def == null)
			{
				_fail($"僵尸 {pair.Key} 没登记");
				continue;
			}
			if (!def.is_zombotany() || def.zombotany_head != pair.Value)
			{
				_fail($"{pair.Key}：植物头应是 {pair.Value}，实际「{def.zombotany_head}」");
			}
		}
		var jalapeno = ZombieRegistry.find(registries, "pvz:jalapeno_head");
		var squash = ZombieRegistry.find(registries, "pvz:squash_head");
		if (jalapeno != null && squash != null)
		{
			Log.Info($"probe: heads jalapeno hp={jalapeno.body_health} squash hp={squash.body_health} "
				+ $"squash_speed={squash.walk_speed_min:0.##}~{squash.walk_speed_max:0.##} "
				+ $"squash_damage={ZombieZombotanyComponent.SQUASH_DAMAGE}");
			if (jalapeno.body_health != 500 || squash.body_health != 270)
			{
				_fail($"头僵尸血量不对：辣椒 {jalapeno.body_health}（应 500）、窝瓜 {squash.body_health}（应 270）");
			}
			if (ZombieZombotanyComponent.SQUASH_DAMAGE != 1800)
			{
				_fail($"窝瓜砸击伤害应是 1800，实际 {ZombieZombotanyComponent.SQUASH_DAMAGE}");
			}
		}
	}

	/// <summary>窝瓜头不进泳道（原版 `ZombieTypeCanGoInPool()` 漏了它），其余五种能下水</summary>
	private void _check_pool_rules()
	{
		bool squash_pool = ZombieWaves.POOL_CAPABLE_IDS.Contains("pvz:squash_head");
		bool jalapeno_pool = ZombieWaves.POOL_CAPABLE_IDS.Contains("pvz:jalapeno_head");
		Log.Info($"probe: pool capable squash={squash_pool} jalapeno={jalapeno_pool}");
		if (squash_pool)
		{
			_fail("窝瓜头不该进泳道（原版漏它，照抄）");
		}
		if (!jalapeno_pool)
		{
			_fail("辣椒头能下水，池子里该有它");
		}
	}

	/// <summary>
	/// 过一遍真实的出怪表：30 波 × 若干种子，六种头都要抽到；第一关只该出豌豆 / 坚果，且都不出普僵。
	/// </summary>
	private void _check_waves(ModRegistries registries, BattleLevel level, int waves,
		Godot.Collections.Array<StringName> expected)
	{
		var counts = new Dictionary<string, int>();
		foreach (var id in expected)
		{
			counts[id.ToString()] = 0;
		}
		int plain = 0;
		for (int sample = 0; sample < WAVE_SAMPLES; sample++)
		{
			var rng = new RandomNumberGenerator();
			rng.Seed = (ulong)(9001 + sample * 37);
			for (int wave = 1; wave <= waves; wave++)
			{
				bool flag = wave % 10 == 0;
				var opts = new GodotDictionary { { "flag_wave_plain", false } };
				var ids = ZombieWaves.build_wave(registries, level.allowed_zombies, 0, 0, wave,
					flag, waves, rng, level.zombie_points_multiplier, false, opts);
				foreach (var id in ids)
				{
					string key = id.ToString();
					if (counts.ContainsKey(key))
					{
						counts[key] += 1;
					}
					else if (key == "pvz:normal")
					{
						plain += 1;
					}
				}
			}
		}
		var parts = new List<string>();
		foreach (var pair in counts)
		{
			parts.Add($"{pair.Key.Replace("pvz:", "")}={pair.Value}");
		}
		Log.Info($"probe: waves {level.display_name} {string.Join(' ', parts)} normal={plain}");
		foreach (var pair in counts)
		{
			if (pair.Value == 0)
			{
				_fail($"{level.display_name}：{WAVE_SAMPLES} × {waves} 波里一次都没出 {pair.Key}");
			}
		}
		if (plain != 0)
		{
			_fail($"{level.display_name}：不该有普僵，实际出了 {plain} 只");
		}
	}

	/// <summary>
	/// 僵尸豌豆 × 植物：弹种口径（20 伤害 / 倒飞 / `hits_plants`）+ 矮植物表（`is_low_profile()`）
	/// + 打植物的闪白不定身、20 伤害真的落到血条上。
	///
	/// 碰撞本体（`BulletCollision._resolve_plants`）要一块草坪和真子弹，探针不建战斗，
	/// 所以这里只验它依赖的三件数据，手感仍走 `docs/模块/植物僵尸.md` §5 的人工回归。
	/// </summary>
	private void _check_pea_plants(ModRegistries registries)
	{
		var pea = BulletRegistry.find(registries, "pvz:zombie_pea");
		if (pea == null)
		{
			_fail("僵尸豌豆没登记");
			return;
		}
		Log.Info($"probe: zombie pea damage={pea.damage} hits_plants={pea.hits_plants()} "
			+ $"motion={pea.motion} speed={pea.speed_per_tick:0.##}");
		if (!pea.hits_plants() || pea.damage != 20 || pea.motion != BulletDef.MOTION_BACKWARDS)
		{
			_fail($"僵尸豌豆口径不对：damage={pea.damage}、hits_plants={pea.hits_plants()}、motion={pea.motion}");
		}

		string[] low_ids =
		{
			"pvz:puff_shroom", "pvz:sea_shroom", "pvz:sun_shroom", "pvz:potato_mine",
			"pvz:spikeweed", "pvz:spike_rock", "pvz:lily_pad", "pvz:flower_pot", "pvz:tangle_kelp",
		};
		string[] tall_ids =
		{
			"pvz:peashooter", "pvz:sunflower", "pvz:wall_nut", "pvz:pumpkin", "pvz:scaredy_shroom",
		};
		foreach (var id in low_ids)
		{
			var plant = PlantRegistry.create_plant(registries, id);
			if (plant == null)
			{
				_fail($"{id} 建不出来（矮植物表没法验）");
				continue;
			}
			if (!plant.is_low_profile())
			{
				_fail($"{id} 该算矮植物（僵尸豌豆打不到）");
			}
			plant.Free();
		}
		foreach (var id in tall_ids)
		{
			var plant = PlantRegistry.create_plant(registries, id);
			if (plant == null)
			{
				_fail($"{id} 建不出来（矮植物表没法验）");
				continue;
			}
			if (plant.is_low_profile())
			{
				_fail($"{id} 不该算矮植物");
			}
			plant.Free();
		}

		var nut_def = PlantRegistry.find(registries, "pvz:wall_nut");
		var nut = PlantRegistry.create_plant(registries, "pvz:wall_nut");
		if (nut == null || nut_def == null)
		{
			_fail("坚果建不出来（打植物的伤害 / 闪白没法验）");
			return;
		}
		nut.flash_eaten();
		Log.Info($"probe: nut hp={nut.get_health()} frozen={nut.animator != null && nut.animator.is_frozen()}");
		// 原版打植物只顶闪白，不把 `mRecentlyEatenCountdown` 置 50 —— 动画不能定住
		if (nut.animator != null && nut.animator.is_frozen())
		{
			_fail("flash_eaten() 只该闪白，不该定身");
		}
		nut.take_damage(DamageKeys.create(20, null, 0, DamageKeys.TYPE_NORMAL, new GodotDictionary()));
		if (nut.get_health() != nut_def.health - 20)
		{
			_fail($"僵尸豌豆 20 伤害没落到坚果身上：{nut_def.health} → {nut.get_health()}");
		}
		nut.Free();
	}

	private void _fail(string message)
	{
		_ok = false;
		Log.Info($"probe: {message}");
	}
}
