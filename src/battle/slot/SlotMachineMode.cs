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

	public const int PACKET_Z_INDEX = 3000;

	public static readonly Vector2 HAND_PREVIEW_OFFSET = new Vector2(-35.0f, -60.0f);

	/// <summary>
	/// 字幕文案（原版 `lawn_strings.txt` 同 key 的中文口径）
	/// </summary>
	public const string ADVICE_PULL = "拉动手柄就有新的种子！";

	public const string ADVICE_SPIN_AGAIN = "再拉一次！";

	public const string ADVICE_ALMOST_THERE = "就要成功了！";

	public const string ADVICE_TWO_DIAMONDS = "两个图案相同！钻石！";

	public const string ADVICE_TWO_SUNS = "两个图案相同！奖励阳光！";

	public const string ADVICE_TWO_OF_A_KIND = "两个图案相同！一株免费植物！";

	public const string ADVICE_DIAMOND_JACKPOT = "钻石大奖！";

	public const string ADVICE_SUN_JACKPOT = "阳光大奖！";

	public const string ADVICE_THREE_OF_A_KIND = "三个图案相同！三株免费植物！";

	/// <summary>
	/// 音效（`Challenge::MouseDown` 的 `SOUND_SLOTMACHINE` / `SOUND_DIAMOND` / `SOUND_BUZZER`）
	/// </summary>
	public const string SPIN_SOUND = "res://pak/sounds/slotmachine.ogg";

	public const string WIN_SOUND = "res://pak/sounds/chime.ogg";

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
	/// 第一次拉杆时才恢复天降阳光（原版 `TUTORIAL_SLOT_MACHINE_PULL` 期间 `UpdateSunSpawning` 直接 return）
	/// </summary>
	private bool _sky_sun_resumed = false;

	/// <summary>
	/// 场上的免费种子包（50x70 卡面）
	/// </summary>
	private Godot.Collections.Array<SeedPacketWidget> _packets = new Godot.Collections.Array<SeedPacketWidget> {  };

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
		return true;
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
		_render_reels();
		_check_win();
		if (!_spinning && !_win_reported)
		{
			_refresh_idle_advice();
		}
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
		_play_sfx(WIN_SOUND);
		_view.play_return();
		_award();
		if (_win_reported)
		{
			return;
		}
		_view.set_message(ADVICE_SPIN_AGAIN);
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
	/// </summary>
	public void _award()
	{
		var a = _faces[0];
		var b = _faces[1];
		var c = _faces[2];
		if (a == b && b == c)
		{
			_award_all_same(a);
		}
		else if (a == b || b == c || a == c)
		{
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
		var spawner = host.Call("get_sun_spawner").As<Node>();
		if (spawner == null || !spawner.HasMethod("spawn_from_plant"))
		{
			return;
		}
		spawner.Call("spawn_from_plant", new Vector2(screen_x, REWARD_Y) + Sun.CENTER_OFFSET, SUN_VALUE);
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
		// 到点没收：原版这张卡只存在 15 秒
		GetTree().CreateTimer(PACKET_LIFE_SECONDS, false).Timeout += () =>
		{
			if (!IsInstanceValid(packet))
			{
				return;
			}
			_packets.Remove(packet);
			packet.QueueFree();
		};
	}

	public void _point_out_packets()
	{
		hint("点一下免费种子包，端着去种！");
	}

	public void _on_seed_packet_clicked(int _index, SeedPacketWidget packet)
	{
		if (!IsInstanceValid(packet) || _win_reported)
		{
			return;
		}
		if (host == null || !host.HasMethod("get_hand_system"))
		{
			return;
		}
		var hand = host.Call("get_hand_system").As<HandSystem>();
		if (hand == null || hand.has_item())
		{
			return;
		}
		var card = packet.card;
		if (card == null)
		{
			return;
		}
		var item = new HeldItem();
		item.setup(card.id, $"{card.display_name}（免费）",
			Callable.From((HeldItem held, Vector2 at) => _on_hand_place(held, at)));
		item.payload = new GodotDictionary
		{
			{ "plant_id", card.plant_id },
			{ "slot_packet", true },
		};
		item.preview_node = host.HasMethod("make_plant_preview")
			? host.Call("make_plant_preview", card).As<Node2D>()
			: null;
		item.cursor_offset = HAND_PREVIEW_OFFSET;
		item.hint_filter = Callable.From((Vector2I cell) => _can_plant_hint(cell));
		if (!hand.take(item))
		{
			if (item.preview_node != null && IsInstanceValid(item.preview_node))
			{
				item.preview_node.Free();
			}
			return;
		}
		if (item.preview_node is PlantAnimator animator)
		{
			animator.play_static(card.thumbnail_animation);
		}
		_packets.Remove(packet);
		packet.QueueFree();
	}

	/// <summary>
	/// 端着免费植物落地：走系统摆位（不扣阳光），水面 / 屋顶 / 已有植物照样拦
	/// </summary>
	public bool _on_hand_place(HeldItem item, Vector2 at)
	{
		if (manager == null || item == null || item.payload.VariantType != Variant.Type.Dictionary)
		{
			return false;
		}
		if (!_is_operation_allowed())
		{
			return false;
		}
		var payload = item.payload.AsGodotDictionary();
		var plant_id = payload.ContainsKey("plant_id")
			? new StringName(payload["plant_id"].AsString())
			: new StringName("");
		var map = manager.get_map();
		if (map == null)
		{
			return false;
		}
		var cell = map.get_cell_at(at);
		if (cell.X < 0)
		{
			return false;
		}
		var plant = manager.place_free_plant(plant_id, cell.Y, cell.X);
		if (plant == null)
		{
			return false;
		}
		_play_sfx(PLANT_SOUND);
		return true;
	}

	/// <summary>
	/// 操作提示：手里这张免费种子包能种在哪
	/// </summary>
	public bool _can_plant_hint(Vector2I cell)
	{
		if (manager == null || cell.X < 0 || !_is_operation_allowed())
		{
			return false;
		}
		var hand = host != null && host.HasMethod("get_hand_system")
			? host.Call("get_hand_system").As<HandSystem>()
			: null;
		if (hand == null || !hand.has_item())
		{
			return false;
		}
		var item = hand.get_item();
		if (item == null || item.payload.VariantType != Variant.Type.Dictionary)
		{
			return false;
		}
		var payload = item.payload.AsGodotDictionary();
		var plant_id = payload.ContainsKey("plant_id")
			? new StringName(payload["plant_id"].AsString())
			: new StringName("");
		return manager.get_plant_place_reject_reason(plant_id, cell.Y, cell.X) == "";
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
	/// </summary>
	public void _check_win()
	{
		if (_win_reported || _bank == null || level == null || level.slot_win_sun <= 0)
		{
			return;
		}
		var sun = _bank.get_available_sun();
		if (sun >= level.slot_win_sun)
		{
			_win_reported = true;
			level.slot_award_ready = true;
			_view.set_message("");
			_view.set_lever_flash(false);
		}
		else if (sun >= level.slot_win_sun - 100)
		{
			if (_view != null && _view.get_message() == "")
			{
				_view.set_message(ADVICE_ALMOST_THERE);
			}
		}
	}

	/// <summary>
	/// 没转、没赢的时候：机器上循环显示「再拉一次！」；从没拉过就提示怎么玩
	/// </summary>
	public void _refresh_idle_advice()
	{
		if (_view == null || _spinning)
		{
			return;
		}
		if (_view.get_message() == "")
		{
			_view.set_message(_roll_count == 0 ? ADVICE_PULL : ADVICE_SPIN_AGAIN);
		}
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
