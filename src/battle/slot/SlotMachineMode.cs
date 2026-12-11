using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 拉霸（迷你游戏 03）的玩法本体：拉杆扣阳光 → 三根卷轴转 → 结算奖太阳 / 钻石 / 免费植物。
///
/// 数值全照原版（`SeedPacket.cpp` / `Challenge::UpdateSlotMachine`）：
///   · 拉一次 25 阳光；三根卷轴一起起转，每根 300 tick（1 tick = 10ms → 3 秒），
///     翻转速度 `PvzpAnimateCurveFloat(400, 0, countdown, 6, 2)`，位置累加到 1 就换面；
///   · 抽面权重：向日葵 / 寒冰豌豆 / 坚果 / 阳光各 100，豌豆 200→100（场上每株 -20，5 株封底），
///     钻石 30；第三根卷轴若抽到与前两根「即将出现」的图案相同（钻石除外）权重 ×1.5；
///   · 奖励：三个钻石 → 5 钻；三个阳光 → 20 枚阳光币；三个植物 → 3 张免费种子包；
///     两个钻石 → 1 钻（360,85）；两个阳光 → 4 枚（x=320,335,350,365）；两个植物 → 1 张（360,85）；
///   · 卡片位上的三张卡（向日葵 / 豌豆 / 寒冰豌豆）就是三根卷轴的封面，不能点选、不显示价格
///     —— 原版 `SeedPacket::CanPickUp()` 对拉霸恒返回 false。
///
/// 与逐帧原版的差异（记在 `docs/模块/拉霸.md`）：
///   · 原版用 100Hz 逻辑帧推卷轴，这里在 `_process` 里按 100Hz 累积 tick 补步（卡顿时一帧最多补 20）；
///   · 原版奖励的太阳币 / 钻石币 / 种子包落地后可以被收集，这里太阳币走 `SkySunSpawner`、
///     钻石走宿主 `drop_bowling_coin`、免费种子包走「拿在手里的卡」+ `place_free_plant()`。
///
/// 移植自 `src/battle/slot/slot_machine_mode.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SlotMachineMode : BattleMode
{
	public const int PULL_COST = 25;

	/// <summary>
	/// 卷轴起转 tick 数（`SlotMachineStart()` 的 300；1 tick = 10ms）
	/// </summary>
	public const int SPIN_COUNTDOWN = 300;

	/// <summary>
	/// 翻转速度曲线的定义域（`SLOT_MACHINE_TIME`）
	/// </summary>
	public const float SPIN_TIME = 400.0f;

	public const float FLIPS_PER_SEC_FAST = 6.0f;

	public const float FLIPS_PER_SEC_SLOW = 2.0f;

	public const float TICKS_PER_SECOND = 100.0f;

	public const float SECONDS_PER_TICK = 0.01f;

	/// <summary>
	/// 一颗太阳币的价值（`COIN_SUN`）
	/// </summary>
	public const int SUN_VALUE = 25;

	/// <summary>
	/// 图案编号（与 `SlotReel` 的画面对应）
	/// </summary>
	public enum Face
	{
		SUNFLOWER,
		PEASHOOTER,
		SNOW_PEA,
		WALL_NUT,
		SUN,
		DIAMOND,
	}

	public const int FACE_COUNT = 6;

	/// <summary>
	/// 抽面权重用的植物 id
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> FACE_PLANTS = new Godot.Collections.Array<StringName>
	{
		"pvz:sunflower",
		"pvz:peashooter",
		"pvz:snow_pea",
		"pvz:wall_nut",
	};

	public static readonly StringName PEASHOOTER_PLANT = "pvz:peashooter";

	public const int PEASHOOTER_WEIGHT_MAX = 200;

	public const int PEASHOOTER_WEIGHT_MIN = 100;

	public const int PEASHOOTER_FULL_COUNT = 5;

	public const int DIAMOND_WEIGHT = 30;

	public const int BASE_WEIGHT = 100;

	public const float THIRD_REEL_BONUS = 1.5f;

	/// <summary>
	/// 奖励落点（棋盘坐标）：三连 x=320 起、成对 360
	/// </summary>
	public const float REWARD_Y = 85.0f;

	public const float COIN_START_X = 320.0f;

	public const float PAIR_X = 360.0f;

	public const float THREE_DIAMOND_STEP = 12.0f;

	public const float THREE_SUN_STEP = 3.0f;

	public const float THREE_PACKET_STEP = 20.0f;

	public const float PAIR_SUN_STEP = 15.0f;

	/// <summary>
	/// 免费种子包：卡面场景 / 存在时间 / 落地高度 / 层级
	/// </summary>
	public const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	public const float PACKET_LIFE_SECONDS = 15.0f;

	public static readonly Vector2 PACKET_SIZE = new Vector2(50.0f, 70.0f);

	public const float PACKET_DROP_HEIGHT = 34.0f;

	public const int PACKET_Z_INDEX = RenderLayers.WORLD_PACKET;

	/// <summary>
	/// 字幕文案（一律取 `LawnStrings.txt` 的同名 key，别在本文件里另写中文）
	/// </summary>
	public static readonly string ADVICE_PULL = LawnStrings.get("ADVICE_SLOT_MACHINE_PULL", "拉动手柄就有新的种子！");

	public static readonly string ADVICE_SPIN_AGAIN = LawnStrings.get("ADVICE_SLOT_MACHINE_SPIN_AGAIN", "再拉一次！");

	/// <summary>
	/// 底部大字（原版 `MESSAGE_STYLE_HINT_FAST`，不是机身字幕）
	/// </summary>
	public static readonly string ADVICE_ALMOST_THERE = LawnStrings.get("ADVICE_ALMOST_THERE", "就要成功了！");

	public static readonly string ADVICE_TWO_DIAMONDS = LawnStrings.get("ADVICE_SLOT_MACHINE_2_DIAMONDS", "两个图案相同！钻石！");

	public static readonly string ADVICE_TWO_SUNS = LawnStrings.get("ADVICE_SLOT_MACHINE_2_SUNS", "两个图案相同！奖励阳光！");

	public static readonly string ADVICE_TWO_OF_A_KIND = LawnStrings.get("ADVICE_SLOT_MACHINE_2_OF_A_KIND", "两个图案相同！一株免费植物！");

	public static readonly string ADVICE_DIAMOND_JACKPOT = LawnStrings.get("ADVICE_SLOT_MACHINE_DIAMOND_JACKPOT", "钻石大奖！");

	public static readonly string ADVICE_SUN_JACKPOT = LawnStrings.get("ADVICE_SLOT_MACHINE_SUN_JACKPOT", "阳光大奖！");

	public static readonly string ADVICE_THREE_OF_A_KIND = LawnStrings.get("ADVICE_SLOT_MACHINE_3_OF_A_KIND", "三个图案相同！三株免费植物！");

	/// <summary>
	/// 「收集 {SCORE} 点阳光即可过关」：原版 `UpdateSlotMachine()` 在没有字幕时补这一条（只补一次）
	/// </summary>
	public const string ADVICE_COLLECT_SUN_KEY = "ADVICE_SLOT_MACHINE_COLLECT_SUN";

	/// <summary>
	/// 拉杆悬停提示 + 阳光不够的红字（原版 `Challenge::UpdateToolTip()`）
	/// </summary>
	public const string PULL_TOOLTIP_KEY = "SLOT_MACHINE_PULL_TOOLTIP";

	public const string NOT_ENOUGH_SUN_KEY = "NOT_ENOUGH_SUN";

	/// <summary>
	/// 底部大字停多久（原版 `MessageWidget::SetLabel()` 的 HINT_FAST 档 `mDuration = 500` tick）
	/// </summary>
	public const float HINT_SECONDS = 5.0f;

	/// <summary>
	/// 音效（`Challenge::MouseDown` 的 `SOUND_SLOT_MACHINE` / `SOUND_DIAMOND` / `SOUND_BUZZER`）
	/// </summary>
	public const string SPIN_SOUND = "res://pak/sounds/slotmachine.ogg";

	/// <summary>
	/// 中奖声：原版是 `FOLEY_ART_CHALLENGE`，它在 `TodFoley.cpp:25` 里指向 `SOUND_DIAMOND`
	/// （`resources.xml` 的 `Sound id="DIAMOND" path="diamond"`）。
	///
	/// `pak/sounds/diamond.au` 是 8bit/8kHz 的 AU，Godot 不认这个格式，所以按红线把原文件
	/// 转成 `assets/sounds/sfx/diamond.wav`（见 `docs/模块/拉霸.md`），**别再拿 chime.ogg 顶替**
	/// —— 那是 `FOLEY_CHIME`，原版只在钻石币从机器里弹出来时响（[see CHIME_SOUND]）。
	/// </summary>
	public const string WIN_SOUND = "res://assets/sounds/sfx/diamond.wav";

	/// <summary>
	/// 钻石弹出机器那一下的响声（原版 `Coin::PlayLaunchSound()` 的 `FOLEY_CHIME`）
	/// </summary>
	public const string CHIME_SOUND = "res://pak/sounds/chime.ogg";

	public const string BUZZER_SOUND = "res://pak/sounds/buzzer.ogg";

	public const string PLANT_SOUND = "res://pak/sounds/plant.ogg";

	/// <summary>
	/// 前三次拉杆之前手柄闪烁（`mSlotMachineRollCount &lt; 3`）
	/// </summary>
	public const int LEVER_FLASH_ROLLS = 3;

	private SlotMachineView _view = null;

	private SeedBank _bank = null;

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 每根卷轴：当前图案 / 下一个图案 / 滚动位置 0..1 / 剩余 tick
	/// </summary>
	private Godot.Collections.Array<int> _faces = new Godot.Collections.Array<int> { (int)Face.SUNFLOWER, (int)Face.PEASHOOTER, (int)Face.SNOW_PEA };

	private Godot.Collections.Array<int> _next_faces = new Godot.Collections.Array<int> { (int)Face.SUNFLOWER, (int)Face.PEASHOOTER, (int)Face.SNOW_PEA };

	private Godot.Collections.Array<float> _positions = new Godot.Collections.Array<float> { 0.0f, 0.0f, 0.0f };

	private Godot.Collections.Array<int> _countdowns = new Godot.Collections.Array<int> { 0, 0, 0 };

	private bool _spinning = false;

	/// <summary>
	/// 100Hz tick 累积器（原版逻辑帧）
	/// </summary>
	private float _tick_accum = 0.0f;

	/// <summary>
	/// 已拉杆次数（前三次之前手柄闪）
	/// </summary>
	private int _roll_count = 0;

	/// <summary>
	/// 「收集 N 点阳光即可过关」只补一次（原版 `mHelpDisplayed[ADVICE_SLOT_MACHINE_COLLECT_SUN]` 的锁）
	/// </summary>
	private bool _collect_sun_shown = false;

	/// <summary>
	/// 「就要成功了！」只弹一次（原版 `mHelpDisplayed[ADVICE_ALMOST_THERE]` 的锁）
	/// </summary>
	private bool _almost_shown = false;

	/// <summary>
	/// 底部大字还剩几秒（在放的时候机身字幕让位，原版是同一个 MessageWidget）
	/// </summary>
	private float _hint_left = 0.0f;

	/// <summary>
	/// 拉杆提示现在是不是我们弹的（收的时候别误伤别人的提示）
	/// </summary>
	private bool _tooltip_shown = false;

	/// <summary>
	/// 第一次拉杆时才恢复天降阳光（原版 `TUTORIAL_SLOT_MACHINE_PULL` 期间 `UpdateSunSpawning` 直接 return）
	/// </summary>
	private bool _sky_sun_resumed = false;

	/// <summary>
	/// 场上的免费种子包（50x70 卡面）
	/// </summary>
	private Godot.Collections.Array<SeedPacketWidget> _packets = new Godot.Collections.Array<SeedPacketWidget> {  };

	/// <summary>
	/// 每张免费种子包还剩多少秒没收（原版 `Coin::GetDisappearTime()` 的 1500 tick；
	/// 端着的时候不走表 —— 原版硬币这时只是 `mIsBeingCollected`，还没 `Die()`）
	/// </summary>
	private readonly System.Collections.Generic.Dictionary<SeedPacketWidget, float> _packet_life =
		new System.Collections.Generic.Dictionary<SeedPacketWidget, float>();

	/// <summary>
	/// 已经被端在手里的那张（值 = 端着它的手持物；原版 `Coin::mIsBeingCollected`）
	/// </summary>
	private readonly System.Collections.Generic.Dictionary<SeedPacketWidget, HeldItem> _held_packets =
		new System.Collections.Generic.Dictionary<SeedPacketWidget, HeldItem>();

	/// <summary>
	/// 卡片下落的补间（点起来要停在原地，别让补间继续把它挪到落点）
	/// </summary>
	private readonly System.Collections.Generic.Dictionary<SeedPacketWidget, Tween> _packet_tweens =
		new System.Collections.Generic.Dictionary<SeedPacketWidget, Tween>();

	/// <summary>
	/// 手持物系统（订阅「放下」：端着的那张要退回场上）
	/// </summary>
	private HandSystem _hand = null;

	/// <summary>
	/// 是否已经报过胜利（关卡胜利用 `level.slot_award_ready`）
	/// </summary>
	private bool _win_reported = false;

	/// <summary>
	/// 装配：从 HUD 取出卡槽控件，挂上机身 / 卷轴 / 拉杆
	/// </summary>
	public bool setup_slot(Node host_node)
	{
		var battle_manager = host_node != null && host_node.HasMethod("get_battle_manager")
			? host_node.Call("get_battle_manager").As<BattleManager>()
			: null;
		var level_def = host_node != null && host_node.HasMethod("get_battle_level")
			? host_node.Call("get_battle_level").As<BattleLevel>()
			: null;
		if (!setup_mode(battle_manager, level_def, host_node))
		{
			Log.Error("SlotMachineMode：管理器或关卡为空，拉霸没有装上");
			return false;
		}
		var hud = host_node.HasMethod("get_battle_hud")
			? host_node.Call("get_battle_hud").As<BattleHud>()
			: null;
		if (hud == null)
		{
			Log.Error("SlotMachineMode：战斗 HUD 缺失，拉霸不可用");
			return false;
		}
		var widget = hud.get_seed_bank_widget();
		if (widget == null || widget.bank == null)
		{
			Log.Error("SlotMachineMode：卡槽控件缺失，拉霸不可用");
			return false;
		}
		_bank = widget.bank;
		_view = new SlotMachineView();
		widget.attach_slot_view(_view);
		if (!_view.setup())
		{
			Log.Error("SlotMachineMode：拉霸视图装配失败");
			_view.QueueFree();
			_view = null;
			return false;
		}
		_view.lever_pressed += _on_lever_pressed;
		for (var i = 0; i < SlotMachineView.REEL_COUNT; i++)
		{
			var reel = _view.get_reel(i);
			if (reel == null)
			{
				continue;
			}
			reel.set_faces(_face_spec(_faces[i]), _face_spec(_faces[i]));
			reel.set_spinning(false);
		}
		_view.set_message(ADVICE_PULL);
		_view.set_lever_flash(_roll_count < LEVER_FLASH_ROLLS);
		// 原版第一次拉杆之前不掉天降阳光：先掐住，拉到第一把再放开
		_pause_sky_sun();
		_rng = new RandomNumberGenerator();
		_rng.Randomize();
		_hand = host != null && IsInstanceValid(host) && host.HasMethod("get_hand_system")
			? host.Call("get_hand_system").As<HandSystem>()
			: null;
		if (_hand != null)
		{
			_hand.item_cleared += _on_hand_item_cleared;
		}
		return true;
	}

	public override void _ExitTree()
	{
		if (_hand != null && IsInstanceValid(_hand))
		{
			_hand.item_cleared -= _on_hand_item_cleared;
		}
		_hand = null;
	}

	public SlotMachineView get_view()
	{
		return _view;
	}

	/// <summary>
	/// 每帧：推进卷轴（100Hz 逻辑帧）、查是否过关、刷手柄闪烁 / 待机字幕
	/// </summary>
	public override void _Process(double delta)
	{
		if (_bank == null || _view == null)
		{
			return;
		}
		var step = (float)delta;
		_advance_tick_clock(step);
		_update_packet_life(step);
		_render_reels();
		_check_win();
		_update_advice(step);
		_update_tooltip();
	}

	public void clear_packets()
	{
		foreach (var packet in _packets)
		{
			if (IsInstanceValid(packet))
			{
				packet.QueueFree();
			}
		}
		_packets.Clear();
		_packet_life.Clear();
		_held_packets.Clear();
		_packet_tweens.Clear();
		_clear_ghost();
	}

	#region 拉杆 / 卷轴

	public void _on_lever_pressed()
	{
		if (_spinning || _win_reported || _view == null || !_view.is_lever_ready())
		{
			return;
		}
		// 手上端着免费植物时，原版把光标当成「非普通」状态，拉杆不响应
		if (host != null && host.HasMethod("get_hand_system"))
		{
			var hand = host.Call("get_hand_system").As<HandSystem>();
			if (hand != null && hand.has_item())
			{
				return;
			}
		}
		if (_bank.get_available_sun() < PULL_COST)
		{
			_play_sfx(BUZZER_SOUND);
			_flash_sun();
			return;
		}
		_bank.set_sun(_bank.get_available_sun() - PULL_COST);
		_play_sfx(SPIN_SOUND);
		_roll_count += 1;
		_view.set_lever_flash(_roll_count < LEVER_FLASH_ROLLS);
		_view.set_message("");
		_view.play_pull();
		_resume_sky_sun_once();
		for (var i = 0; i < SlotMachineView.REEL_COUNT; i++)
		{
			_countdowns[i] = SPIN_COUNTDOWN;
			_positions[i] = 0.0f;
			_next_faces[i] = _pick_next_face(i);
		}
		_spinning = true;
		_tick_accum = 0.0f;
	}

	/// <summary>
	/// 原版每 tick：位置 += flips*0.01，到 1 就换面；倒计时归零时再给一帧把这张翻完
	/// </summary>
	public void _advance_tick_clock(float delta)
	{
		if (!_spinning)
		{
			return;
		}
		_tick_accum += delta * TICKS_PER_SECOND;
		var ticks = Mathf.Min((int)_tick_accum, 20);
		if (ticks <= 0)
		{
			return;
		}
		_tick_accum -= (int)_tick_accum;
		for (var tick = 0; tick < ticks; tick++)
		{
			var any_spinning = false;
			for (var i = 0; i < SlotMachineView.REEL_COUNT; i++)
			{
				if (_countdowns[i] <= 0)
				{
					continue;
				}
				any_spinning = true;
				_countdowns[i] -= 1;
				_positions[i] += _flips_per_tick(_countdowns[i]) * SECONDS_PER_TICK;
				if (_positions[i] >= 1.0f)
				{
					_faces[i] = _next_faces[i];
					if (_countdowns[i] <= 0)
					{
						_positions[i] = 0.0f;
					}
					else
					{
						_positions[i] -= 1.0f;
						_next_faces[i] = _pick_next_face(i);
					}
				}
				else if (_countdowns[i] <= 0)
				{
					_countdowns[i] = 1;
				}
			}
			if (!any_spinning)
			{
				break;
			}
		}
		if (!_any_reel_spinning())
		{
			_finish_spin();
		}
	}

	public bool _any_reel_spinning()
	{
		foreach (var countdown in _countdowns)
		{
			if (countdown > 0)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 原版 `PvzpAnimateCurveFloat(400, 0, countdown, 6, 2)`
	/// </summary>
	public float _flips_per_tick(int countdown)
	{
		var progress = Mathf.Clamp((SPIN_TIME - countdown) / SPIN_TIME, 0.0f, 1.0f);
		return Mathf.Lerp(FLIPS_PER_SEC_FAST, FLIPS_PER_SEC_SLOW, progress);
	}

	public void _render_reels()
	{
		if (_view == null)
		{
			return;
		}
		for (var i = 0; i < SlotMachineView.REEL_COUNT; i++)
		{
			var reel = _view.get_reel(i);
			if (reel == null)
			{
				continue;
			}
			reel.set_faces(_face_spec(_faces[i]), _face_spec(_next_faces[i]));
			reel.set_scroll(_positions[i]);
			reel.set_spinning(_countdowns[i] > 0);
		}
	}

	public void _finish_spin()
	{
		_spinning = false;
		for (var i = 0; i < SlotMachineView.REEL_COUNT; i++)
		{
			_positions[i] = 0.0f;
			_next_faces[i] = _faces[i];
		}
		_render_reels();
		_view.play_return();
		// 停稳这一幕先报奖面（原版 `UpdateSlotMachine()` 里 DisplayAdvice 的三连 / 成对文案），
		// 7.5 秒后由 `_update_advice()` 接回「再拉一次！」；别再在这里无条件盖掉奖品文案
		_award();
	}

	#endregion

	#region 抽面权重

	public int _pick_next_face(int reel)
	{
		var weights = _face_weights(reel);
		var total = 0;
		foreach (var weight in weights)
		{
			total += weight;
		}
		var roll = _rng.RandiRange(0, Mathf.Max(total - 1, 0));
		for (var face = 0; face < FACE_COUNT; face++)
		{
			roll -= weights[face];
			if (roll < 0)
			{
				return face;
			}
		}
		return FACE_COUNT - 1;
	}

	/// <summary>
	/// 权重：向日葵 / 寒冰豌豆 / 坚果 / 阳光各 100、钻石 30，豌豆 200→100；
	/// 第三根卷轴抽到与前两根「下一面」相同的数（钻石除外）时 ×1.5
	/// </summary>
	public Godot.Collections.Array<int> _face_weights(int reel)
	{
		var weights = new Godot.Collections.Array<int>();
		var peashooters = _count_plants(PEASHOOTER_PLANT);
		for (var face = 0; face < FACE_COUNT; face++)
		{
			var weight = BASE_WEIGHT;
			if (face == (int)Face.PEASHOOTER)
			{
				var ratio = Mathf.Clamp((float)peashooters / PEASHOOTER_FULL_COUNT, 0.0f, 1.0f);
				weight = (int)Mathf.Round(Mathf.Lerp(PEASHOOTER_WEIGHT_MAX, PEASHOOTER_WEIGHT_MIN, ratio));
			}
			else if (face == (int)Face.DIAMOND)
			{
				weight = DIAMOND_WEIGHT;
			}
			if (reel == SlotMachineView.REEL_COUNT - 1 && face != (int)Face.DIAMOND)
			{
				if (face == _next_faces[0] || face == _next_faces[1])
				{
					weight = (int)Mathf.Round(weight * THIRD_REEL_BONUS);
				}
			}
			weights.Add(weight);
		}
		return weights;
	}

	#endregion

	#region 奖励

	/// <summary>
	/// 停稳结算：三个相同 / 两个相同（原版 `Challenge::UpdateSlotMachine`）
	///
	/// 中奖声就在这两个分支里响（原版 `Challenge.cpp:2204` 成对、`2228` 三连各一次），
	/// **空转（三面全不同）不响**；`_finish_spin()` 只负责停稳 + 收杆 + 结算。
	/// </summary>
	public void _award()
	{
		var a = _faces[0];
		var b = _faces[1];
		var c = _faces[2];
		if (a == b && b == c)
		{
			_play_sfx(WIN_SOUND);
			_award_all_same(a);
		}
		else if (a == b || b == c || a == c)
		{
			_play_sfx(WIN_SOUND);
			var matched = (a == b || a == c) ? a : b;
			_award_pair(matched);
		}
		_check_win();
	}

	public void _award_all_same(int face)
	{
		switch ((Face)face)
		{
			case Face.DIAMOND:
				_view.set_message(ADVICE_DIAMOND_JACKPOT);
				for (var i = 0; i < 5; i++)
				{
					_drop_coin(COIN_START_X + THREE_DIAMOND_STEP * i);
				}
				break;
			case Face.SUN:
				_view.set_message(ADVICE_SUN_JACKPOT);
				for (var i = 0; i < 20; i++)
				{
					_drop_sun(COIN_START_X + THREE_SUN_STEP * i);
				}
				break;
			default:
				_view.set_message(ADVICE_THREE_OF_A_KIND);
				for (var i = 0; i < 3; i++)
				{
					_drop_seed_packet(FACE_PLANTS[face], COIN_START_X + THREE_PACKET_STEP * i);
				}
				_point_out_packets();
				break;
		}
	}

	public void _award_pair(int face)
	{
		switch ((Face)face)
		{
			case Face.DIAMOND:
				_view.set_message(ADVICE_TWO_DIAMONDS);
				_drop_coin(PAIR_X);
				break;
			case Face.SUN:
				_view.set_message(ADVICE_TWO_SUNS);
				for (var i = 0; i < 4; i++)
				{
					_drop_sun(COIN_START_X + PAIR_SUN_STEP * i);
				}
				break;
			default:
				_view.set_message(ADVICE_TWO_OF_A_KIND);
				_drop_seed_packet(FACE_PLANTS[face], PAIR_X);
				_point_out_packets();
				break;
		}
	}

	/// <summary>
	/// 阳光不够：卡槽上的阳光数红黑闪（`SeedBankWidget.flash_out_of_money()`）
	/// </summary>
	public void _flash_sun()
	{
		if (host == null || !host.HasMethod("get_battle_hud"))
		{
			return;
		}
		var hud = host.Call("get_battle_hud").As<BattleHud>();
		if (hud == null)
		{
			return;
		}
		var widget = hud.get_seed_bank_widget();
		if (widget != null)
		{
			widget.flash_out_of_money();
		}
	}

	/// <summary>
	/// 掉一颗钻石：走项目已有的钻石币（值 100 阳光，点一下进钱袋）
	/// </summary>
	public void _drop_coin(float screen_x)
	{
		if (host == null || !host.HasMethod("drop_bowling_coin"))
		{
			return;
		}
		// 原版 `Coin::PlayLaunchSound()`：钻石币从机器里弹出来时响 `FOLEY_CHIME`。
		// 走 `play_foley()`（同族 0.1 秒限流），五钻大奖同一帧掉 5 颗也只会响一声；
		// 换 `_play_sfx()` 的轮转池就会叠成五重奏。
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(CHIME_SOUND));
		host.Call("drop_bowling_coin", new StringName("diamond"), new Vector2(screen_x, REWARD_Y));
	}

	/// <summary>
	/// 掉一枚阳光币：从机器里弹出来落在地上（`SkySunSpawner` 那颗，值 25）
	/// </summary>
	public void _drop_sun(float screen_x)
	{
		if (host == null || !host.HasMethod("get_sun_spawner"))
		{
			return;
		}
		// 必须走强类型调用：C# 的默认参数在 `Call("spawn_from_plant", 位置, 面值)` 这种动态调用里
		// 不会被补上（Godot 按实参个数找方法），少传第三个参数会报
		// 「Nonexistent function 'spawn_from_plant'」，整个阳光奖励都掉不出来。
		var spawner = host.Call("get_sun_spawner").As<SkySunSpawner>();
		if (spawner == null)
		{
			return;
		}
		spawner.spawn_from_plant(new Vector2(screen_x, REWARD_Y) + Sun.CENTER_OFFSET, SUN_VALUE);
	}

	/// <summary>
	/// 掉一张免费种子包：卡面落在草坪上，点一下端着去种（原版 `COIN_USABLE_SEED_PACKET`）
	/// </summary>
	public void _drop_seed_packet(StringName plant_id, float screen_x)
	{
		if (manager == null)
		{
			return;
		}
		var card = _find_card(plant_id);
		if (card == null)
		{
			Log.Error($"SlotMachineMode：{plant_id.ToString()} 没有登记卡片，免费种子包没有掉出来");
			return;
		}
		var battlefield = manager.get_battlefield();
		if (battlefield == null)
		{
			return;
		}
		var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
		if (packet == null)
		{
			Log.Error("SlotMachineMode：卡面场景取不到，免费种子包没有掉出来");
			return;
		}
		packet.Name = $"SlotPrizePacket_{plant_id.ToString()}";
		packet.ZIndex = PACKET_Z_INDEX;
		packet.Size = PACKET_SIZE;
		battlefield.AddChild(packet);
		if (!packet.setup(0, card))
		{
			packet.QueueFree();
			return;
		}
		// 免费卡口径：不画价格、不判冷却（原版 `aDrawCost = false`）
		packet.set_conveyor_mode();
		packet.clicked += (int index) => _on_seed_packet_clicked(index, packet);
		var land = new Vector2(screen_x - PACKET_SIZE.X * 0.5f, REWARD_Y + PACKET_SIZE.Y * 0.5f);
		packet.Position = land - new Vector2(0.0f, PACKET_DROP_HEIGHT);
		var tween = packet.CreateTween();
		tween.TweenProperty(packet, "position", land, 0.28)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
		_packets.Add(packet);
		// 到点没收：原版这张卡只存在 15 秒（`Coin::GetDisappearTime()` 的 1500 tick）；
		// 端着的时候（`mIsBeingCollected`）硬币没死，计时也不该把它收走 —— 见 `_update_packet_life()`
		_packet_life[packet] = PACKET_LIFE_SECONDS;
		_packet_tweens[packet] = tween;
	}

	/// <summary>
	/// 免费种子包的 15 秒寿命：只在「没被端着」时走表；到点收掉
	///
	/// 原版 `Coin::UpdateCollected()` 对 `COIN_USABLE_SEED_PACKET` 只 `mDisappearCounter++`、不淡出，
	/// 删除靠种植成功后的 `aCoin->Die()`；这里同样「端着不收」。
	/// </summary>
	public void _update_packet_life(float delta)
	{
		if (_packets.Count == 0)
		{
			return;
		}
		for (var i = _packets.Count - 1; i >= 0; i--)
		{
			var packet = _packets[i];
			if (packet == null || !IsInstanceValid(packet))
			{
				_packets.RemoveAt(i);
				_packet_life.Remove(packet);
				_packet_tweens.Remove(packet);
				_held_packets.Remove(packet);
				continue;
			}
			if (_held_packets.ContainsKey(packet))
			{
				// 端着的时候原版还在数 `mDisappearCounter`（`Coin::UpdateCollected()`），
				// 只是不淡出、硬币也还没 `Die()`；放下之后照这个计数接着走
				if (_packet_life.TryGetValue(packet, out var held_left))
				{
					_packet_life[packet] = Mathf.Max(held_left - delta, 0.0f);
				}
				continue;
			}
			if (!_packet_life.TryGetValue(packet, out var left))
			{
				_packet_life[packet] = PACKET_LIFE_SECONDS;
				continue;
			}
			left -= delta;
			if (left > 0.0f)
			{
				_packet_life[packet] = left;
				continue;
			}
			_packets.RemoveAt(i);
			_packet_life.Remove(packet);
			_packet_tweens.Remove(packet);
			packet.QueueFree();
		}
	}

	public void _point_out_packets()
	{
		hint("点一下免费种子包，端着去种！");
	}

	/// <summary>
	/// 点免费种子包：端到手上（原版 `Coin::Collect()` 只切光标、不删硬币）
	///
	/// 点起来这一拍：光标变成「端着这株植物」（`CURSOR_TYPE_PLANT_FROM_USABLE_COIN`），
	/// 种子包留在原地按 `mIsBeingCollected` 压到 grayness 128、不可再点；
	/// 种下成功才把它收掉（`aCoin->Die()`），放下（ESC）则退回场上（`DroppedUsableSeed()`）。
	/// </summary>
	public void _on_seed_packet_clicked(int _index, SeedPacketWidget packet)
	{
		if (!IsInstanceValid(packet) || _win_reported)
		{
			return;
		}
		if (_held_packets.ContainsKey(packet))
		{
			return;
		}
		var card = packet.card;
		if (card == null)
		{
			return;
		}
		// 统一走 `FreePlantHand`（种子雨 / 拉霸共用同一套「端着免费植物」协议）；
		// 回调是「把这张种子包删掉」，不扣阳光
		if (!FreePlantHand.take(host, manager, card, FreePlantHand.DEFAULT_CURSOR_OFFSET,
				Callable.From(() => _consume_packet(packet))))
		{
			return;
		}
		_held_packets[packet] = _hand != null ? _hand.get_item() : null;
		if (_packet_tweens.TryGetValue(packet, out var tween) && tween != null && tween.IsValid())
		{
			tween.Kill();
		}
		packet.Modulate = SeedPacketWidget.DISABLED_TINT;
		packet.set_clickable(false);
		// 端着的时候同样要画「将要种在这一格」的虚影（原版 `CursorPreview`）
		_show_ghost(card);
	}

	/// <summary>
	/// 落格虚影：与卡槽卡同一份 `PlantPlacementPreview`，判定用 `FreePlantHand.can_place`
	/// （和绿色角框提示同一个口径）
	/// </summary>
	private void _show_ghost(CardDef card)
	{
		if (host == null || !IsInstanceValid(host) || !host.HasMethod("show_free_plant_preview"))
		{
			return;
		}
		host.Call("show_free_plant_preview", card,
			Callable.From((int lane, int col) =>
				FreePlantHand.can_place(host, manager, new Vector2I(col, lane)) ? "" : "blocked"));
	}

	/// <summary>
	/// 收掉落格虚影（种下 / 放下 / 清场）
	/// </summary>
	private void _clear_ghost()
	{
		if (host != null && IsInstanceValid(host) && host.HasMethod("clear_plant_preview"))
		{
			host.Call("clear_plant_preview");
		}
	}

	/// <summary>
	/// 种下成功：这张种子包用掉了（原版 `aCoin->Die()`）
	/// </summary>
	public void _consume_packet(SeedPacketWidget packet)
	{
		if (!IsInstanceValid(packet))
		{
			return;
		}
		_packets.Remove(packet);
		_packet_life.Remove(packet);
		_packet_tweens.Remove(packet);
		_held_packets.Remove(packet);
		_clear_ghost();
		packet.QueueFree();
	}

	/// <summary>
	/// 手持物被放下（ESC / 换手）：端着的那张退回场上（原版 `DroppedUsableSeed()`）
	///
	/// 已经种下的那张在 `_consume_packet()` 里摘掉了，这里对不上号，不会误恢复。
	/// </summary>
	private void _on_hand_item_cleared(HeldItem previous)
	{
		if (previous == null || _held_packets.Count == 0)
		{
			return;
		}
		var released = new System.Collections.Generic.List<SeedPacketWidget>();
		foreach (var pair in _held_packets)
		{
			if (pair.Value == previous)
			{
				released.Add(pair.Key);
			}
		}
		foreach (var packet in released)
		{
			_held_packets.Remove(packet);
			if (!IsInstanceValid(packet))
			{
				_packets.Remove(packet);
				_packet_life.Remove(packet);
				_packet_tweens.Remove(packet);
				continue;
			}
			packet.Modulate = Colors.White;
			packet.set_clickable(true);
		}
		_clear_ghost();
	}

	/// <summary>
	/// 端着免费植物落地：走系统摆位（不扣阳光），水面 / 屋顶 / 已有植物照样拦
	/// </summary>
	public bool _on_hand_place(HeldItem item, Vector2 at)
	{
		return FreePlantHand.place(host, manager, item, at);
	}

	/// <summary>
	/// 操作提示：手里这张免费种子包能种在哪
	/// </summary>
	public bool _can_plant_hint(Vector2I cell)
	{
		return FreePlantHand.can_place(host, manager, cell);
	}

	public bool _is_operation_allowed()
	{
		if (host != null && host.HasMethod("is_operation_allowed"))
		{
			return (bool)host.Call("is_operation_allowed");
		}
		return true;
	}

	/// <summary>
	/// 胜利：原版 `UpdateSlotMachine` 在阳光 ≥ 2000 时掉奖杯；这里由关卡每帧读 `slot_award_ready`
	///
	/// 判据是 `mSunMoney`（卡槽余额，不含飞行途中的阳光）：原版 `aSunMoney = ClampInt(mBoard->mSunMoney, ...)`，
	/// 1900 的「就要成功了！」与 2000 的掉奖杯都按它算，这样进度条走满与判胜同一拍。
	/// </summary>
	public void _check_win()
	{
		if (_win_reported || _bank == null || level == null || level.slot_win_sun <= 0)
		{
			return;
		}
		var sun = _bank.sun;
		if (sun >= level.slot_win_sun)
		{
			_win_reported = true;
			level.slot_award_ready = true;
			_view.set_message("");
			_hint_left = 0.0f;
			_show_fast_hint("");
			_view.set_lever_flash(false);
		}
		else if (sun >= level.slot_win_sun - 100 && !_almost_shown)
		{
			// 原版：`DisplayAdvice("[ADVICE_ALMOST_THERE]", MESSAGE_STYLE_HINT_FAST, ...)` —— 底部大字，不是机身字幕
			_almost_shown = true;
			_view.set_message("");
			_hint_left = HINT_SECONDS;
			_show_fast_hint(ADVICE_ALMOST_THERE);
		}
	}

	/// <summary>
	/// 底部大字（`MESSAGE_STYLE_HINT_FAST`，空串 = 收起）
	/// </summary>
	public void _show_fast_hint(string text)
	{
		if (host != null && host.HasMethod("show_tutorial_hint_fast"))
		{
			host.Call("show_tutorial_hint_fast", text);
		}
	}

	/// <summary>
	/// 「就要成功了！」的大字现在在放吗（探针用）
	/// </summary>
	public bool is_almost_hint_active()
	{
		return _hint_left > 0.0f;
	}

	/// <summary>
	/// 拉杆悬停提示现在弹着吗（探针用）
	/// </summary>
	public bool is_tooltip_shown()
	{
		return _tooltip_shown;
	}

	/// <summary>
	/// 机身字幕的流水账，照 `Challenge::UpdateSlotMachine()` 逐条搬：
	///   1. 没有字幕在放 → 先补一次「收集 {SCORE} 点阳光即可过关」（原版 `ADVICE_SLOT_MACHINE_COLLECT_SUN`，
	///      `DisplayAdvice` + 帮助位锁，只补一次）；这条在转卷轴时也会补，和原版一样；
	///   2. 卷轴没在转、仍没有字幕在放 → 上「再拉一次！」（原版 `DisplayAdviceAgain`：
	///      先解锁再上屏，所以它每 7.5 秒消失后又能立刻补回来，看上去常驻）；
	///   3. 底部大字「就要成功了！」在放的 5 秒里，机身字幕让位（原版是同一个 MessageWidget）。
	/// </summary>
	public void _update_advice(float delta)
	{
		if (_view == null || _win_reported)
		{
			return;
		}
		if (_hint_left > 0.0f)
		{
			_hint_left = Mathf.Max(_hint_left - delta, 0.0f);
			if (_hint_left > 0.0f)
			{
				return;
			}
		}
		if (!_view.is_message_displayed() && !_collect_sun_shown)
		{
			_collect_sun_shown = true;
			_view.set_message(_collect_sun_text());
			return;
		}
		if (!_spinning && !_view.is_message_displayed())
		{
			_view.set_message(ADVICE_SPIN_AGAIN);
		}
	}

	/// <summary>
	/// 「收集 {SCORE} 点阳光即可过关」，`{SCORE}` = 本关过关线（拉霸 2000）
	/// </summary>
	public string _collect_sun_text()
	{
		var target = level != null && level.slot_win_sun > 0 ? level.slot_win_sun : 2000;
		return LawnStrings.format(ADVICE_COLLECT_SUN_KEY, ("{SCORE}", target.ToString()));
	}

	/// <summary>
	/// 拉杆悬停提示，照 `Challenge::UpdateToolTip()`：光标停在拉杆上、没在转、手上没端着东西时，
	/// 在 `handleRect + (15, 65)` 居中弹「花费 25 点阳光拉动手柄」；阳光不够再加一行红字。
	/// </summary>
	public void _update_tooltip()
	{
		if (_view == null || manager == null)
		{
			return;
		}
		var tip = ToolTipPanel.For(_view);
		if (tip == null)
		{
			return;
		}
		var hold_item = false;
		if (host != null && host.HasMethod("get_hand_system"))
		{
			var hand = host.Call("get_hand_system").As<HandSystem>();
			hold_item = hand != null && hand.has_item();
		}
		var ready = !_spinning && !_win_reported && !hold_item && _view.is_lever_ready() && _view.is_lever_hovered();
		if (!ready)
		{
			if (_tooltip_shown)
			{
				tip.hide_tip();
				_tooltip_shown = false;
			}
			return;
		}
		var warning = _bank != null && _bank.get_available_sun() < PULL_COST
			? LawnStrings.get(NOT_ENOUGH_SUN_KEY)
			: "";
		tip.show_tip("", LawnStrings.get(PULL_TOOLTIP_KEY), _view.get_tooltip_anchor(), warning);
		_tooltip_shown = true;
	}

	#endregion

	#region 小工具

	public GodotDictionary _face_spec(int face)
	{
		switch ((Face)face)
		{
			case Face.SUN:
				return new GodotDictionary { { "prize", 5 } };
			case Face.DIAMOND:
				return new GodotDictionary { { "prize", 6 } };
		}
		return new GodotDictionary { { "plant_id", FACE_PLANTS[face] } };
	}

	public CardDef _find_card(StringName plant_id)
	{
		return CardRegistry.find(ModLoader.Instance.registries, plant_id);
	}

	public int _count_plants(StringName plant_id)
	{
		if (manager == null)
		{
			return 0;
		}
		var count = 0;
		foreach (var plant in manager.get_plants())
		{
			if (plant != null && IsInstanceValid(plant) && plant.id == plant_id)
			{
				count += 1;
			}
		}
		return count;
	}

	public void _play_sfx(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	public void _pause_sky_sun()
	{
		if (host == null || !host.HasMethod("get_sun_spawner"))
		{
			return;
		}
		var spawner = host.Call("get_sun_spawner").As<Node>();
		if (spawner != null && spawner.HasMethod("set_enabled"))
		{
			spawner.Call("set_enabled", false);
		}
	}

	public void _resume_sky_sun_once()
	{
		if (_sky_sun_resumed)
		{
			return;
		}
		_sky_sun_resumed = true;
		if (host == null || !host.HasMethod("get_sun_spawner"))
		{
			return;
		}
		var spawner = host.Call("get_sun_spawner").As<Node>();
		if (spawner != null && spawner.HasMethod("set_enabled"))
		{
			spawner.Call("set_enabled", true);
		}
	}

	#endregion
}
