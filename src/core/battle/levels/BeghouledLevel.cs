using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 僵尸迷阵 / 僵尸迷阵·旋风 的共用关卡壳（两个脚本只差 [member twist] 与入场提示）。
///
/// 原版 `Challenge::InitLevel()` 对这两关做的同一套：
///   夜前院 → 棋盘铺满 → 没有小推车 / 钉耙 → 不选卡 / 不铲 → 0 阳光开局 →
///   出怪表放普 / 路障 / 铁桶 / 读报 / 铁门 / 橄榄球（外加旗帜僵尸）→ 首波 2 秒后就来。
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
	/// 本关允许出的僵尸：普 / 路障 / 铁桶 / 读报 / 铁门 / 橄榄球（外加旗帜僵尸）。
	///
	/// 照原版 `Challenge::InitZombieWaves()` 的 `GAMEMODE_CHALLENGE_BEGHOULED` /
	/// `BEGHOULED_TWIST` 分支（`Challenge.cpp:2858`）；列表顺序 = 本作 `ZombieData` 登记顺序，
	/// 最后一波补齐也按这个顺序追加。
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> ZOMBIES = new Godot.Collections.Array<StringName>
	{
		"pvz:normal", "pvz:flag", "pvz:cone", "pvz:bucket", "pvz:newspaper", "pvz:screen_door", "pvz:football",
	};

	/// <summary>
	/// 本局盘面模式（un_flow 从宿主取到后留一份：基类的 _host 是私有的，判定胜负要自己拿）
	/// </summary>
	private BeghouledMode _beghouled_mode = null;

	public void _configure_beghouled(bool twist_mode)
	{
				scene_id = BattleScenes.FRONT_NIGHT;
		display_name = twist_mode ? "僵尸迷阵 旋风" : "僵尸迷阵";
		is_beghouled = !twist_mode;
		is_beghouled_twist = twist_mode;
		wave_count = 40;
		first_wave_delay = 2.0f;
		can_choose_cards = false;
		show_shovel = false;
		drop_sky_sun = false;
		starting_sun = 0;
		has_lawn_mowers = false;
		allow_rake = false;
		card_slot_count = 5;
		flag_wave_gap = false;
		respect_zombie_first_wave = true;
		// 解锁雪人后进随机池（原版 `Challenge::InitZombieWaves()` 末尾统一追加）
		yeti_in_random_pool = true;
	}

	/// <summary>
	/// 五张卡：三档升级（升级后的植物卡面 / 原版价格）+ 刷新 100 + 填坑 200
	/// </summary>
	public override Godot.Collections.Array<CardDef> get_starting_cards(ModRegistries registries)
	{
				var cards = new Godot.Collections.Array<CardDef>();
		var upgrades = new GodotArray
		{
			new GodotDictionary { { "from", "pvz:peashooter" }, { "to", "pvz:repeater" }, { "sun", 1000 } },
			new GodotDictionary { { "from", "pvz:puff_shroom" }, { "to", "pvz:fume_shroom" }, { "sun", 500 } },
			new GodotDictionary { { "from", "pvz:wall_nut" }, { "to", "pvz:tall_nut" }, { "sun", 250 } },
		};
		foreach (Variant raw in upgrades)
		{
			var info = (GodotDictionary)raw;
			var to_id = info["to"].AsStringName();
			var def = PlantRegistry.find(registries, to_id);
			if (def == null)
			{
				Log.Error($"僵尸迷阵：升级卡面的植物 {to_id} 没登记");
				continue;
			}
			var card = CardDef.from_plant_def(def);
			card.id = $"beghouled:upgrade_{to_id}";
			card.sun_cost = info["sun"].AsInt32();
			card.refresh_seconds = 0.0f;
			card.display_name = def.display_name;
			cards.Add(card);
		}
		cards.Add(_make_special_card("beghouled:shuffle", "刷新盘面", 100));
		cards.Add(_make_special_card("beghouled:crater", "填补弹坑", 200));
		return cards;
	}

	public CardDef _make_special_card(StringName card_id, string card_name, int sun)
	{
				var card = new CardDef();
		card.id = card_id;
		card.display_name = card_name;
		card.sun_cost = sun;
		card.refresh_seconds = 0.0f;
		return card;
	}

	public override async Task run_flow(Node host)
	{
				bind_host(host);
		await preview_zombie(ZOMBIES);
		await camera_back();
		var screen = host as BattleScreen;
		var mode = screen != null ? screen.get_beghouled() : null;
		if (mode == null)
		{
			Log.Error("僵尸迷阵：盘面模式没建起来，本关无法开局");
			return;
		}
		// 记下来给 `is_custom_victory_met()` 用：宿主句柄在基类里是私有的，本关只能自己留一份
		_beghouled_mode = mode;
		mode.setup_board();
		// 原版 `StartLevelIntro()` 没有把僵尸迷阵 / 旋风列进 `mReadySetPlantTime = 0` 的名单（不选卡也照播红字）
		await ready_set_plant();
		await allow_operation(false);
		mode.show_intro_hint();
		await start_battle(wave_count, ZOMBIES);
		await gain();
	}

	/// <summary>
	/// 胜负只看配对次数（原版 `Challenge::Update()` 的 `mChallengeScore &gt;= 75`）
	/// </summary>
	public override bool has_custom_victory()
	{
				return true;
	}

	public override bool is_custom_victory_met()
	{
				if (_beghouled_mode == null || !GodotObject.IsInstanceValid(_beghouled_mode))
			return false;
		return _beghouled_mode.get_score() >= BeghouledMode.WIN_SCORE;
	}

	/// <summary>
	/// 进度条：配对次数 / 75（原版 `Challenge::UpdateBeghouled()` 的
	/// `mProgressMeterWidth = TodAnimateCurve(0, BEGHOULED_WINNING_SCORE, mChallengeScore, 0, PROGRESS_METER_COUNTER)`）
	///
	/// 返回 0 而不是 -1：原版 `Board::HasProgressMeter()` 把僵尸迷阵列在「就算宽度 0 也画」的
	/// 头一批里，所以盘面一摆好条就在（长度 0），别让它等到第一次配对才冒出来。
	/// </summary>
	public override float get_progress_ratio_override()
	{
				if (_beghouled_mode == null || !GodotObject.IsInstanceValid(_beghouled_mode))
			return 0.0f;
		return Mathf.Clamp((float)_beghouled_mode.get_score() / BeghouledMode.WIN_SCORE, 0.0f, 1.0f);
	}

	/// <summary>
	/// 进度条正中写「配对/75 匹配」（原版 `DrawProgressMeter()` 的 BEGHOULED 分支：
	/// `%d/%d [MATCHES]`、`ClampInt(mChallengeScore, 0, 75)`）
	/// </summary>
	public override string get_progress_meter_text()
	{
				if (_beghouled_mode == null || !GodotObject.IsInstanceValid(_beghouled_mode))
			return "";
		var score = Mathf.Clamp(_beghouled_mode.get_score(), 0, BeghouledMode.WIN_SCORE);
		return $"{score}/{BeghouledMode.WIN_SCORE} {LawnStrings.get("MATCHES", "匹配")}";
	}

	/// <summary>
	/// 连续挑战：波次不会「打完」，这里不会被问到；保守返回 false
	/// </summary>
	public override bool loses_when_waves_cleared()
	{
				return false;
	}

	/// <summary>
	/// 僵尸迷阵：连续挑战，进度条换成「配对次数 / 75」，没有旗帜刻度
	/// （比例 / 文字由 `get_progress_ratio_override()` / `get_progress_meter_text()` 给）
	/// </summary>
	protected override void configure_mode_flow(BattleFlow flow)
	{
		base.configure_mode_flow(flow);
		if (!(is_beghouled || is_beghouled_twist))
			return;
		flow.continuous_waves = true;
		flow.use_final_wave_banner = false;
		flow.meter_flags_enabled = false;
	}
}
