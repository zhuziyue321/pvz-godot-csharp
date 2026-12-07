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
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:101");
	}

	public SlotMachineView get_view()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:142");
	}

	/// <summary>
	/// 每帧：推进卷轴（100Hz 逻辑帧）、查是否过关、刷手柄闪烁 / 待机字幕
	/// </summary>
	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:147");
	}

	public void clear_packets()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:157");
	}

	#region 拉杆 / 卷轴

	public void _on_lever_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:165");
	}

	/// <summary>
	/// 原版每 tick：位置 += flips*0.01，到 1 就换面；倒计时归零时再给一帧把这张翻完
	/// </summary>
	public void _advance_tick_clock(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:193");
	}

	public bool _any_reel_spinning()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:224");
	}

	/// <summary>
	/// 原版 `PvzpAnimateCurveFloat(400, 0, countdown, 6, 2)`
	/// </summary>
	public float _flips_per_tick(int countdown)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:232");
	}

	public void _render_reels()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:237");
	}

	public void _finish_spin()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:249");
	}

	#endregion

	#region 抽面权重

	public int _pick_next_face(int reel)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:265");
	}

	/// <summary>
	/// 权重：向日葵 / 寒冰豌豆 / 坚果 / 阳光各 100、钻石 30，豌豆 200→100；
	/// 第三根卷轴抽到与前两根「下一面」相同的数（钻石除外）时 ×1.5
	/// </summary>
	public Godot.Collections.Array<int> _face_weights(int reel)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:280");
	}

	#endregion

	#region 奖励

	/// <summary>
	/// 停稳结算：三个相同 / 两个相同（原版 `Challenge::UpdateSlotMachine`）
	/// </summary>
	public void _award()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:301");
	}

	public void _award_all_same(int face)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:313");
	}

	public void _award_pair(int face)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:330");
	}

	/// <summary>
	/// 阳光不够：卡槽上的阳光数红黑闪（`SeedBankWidget.flash_out_of_money()`）
	/// </summary>
	public void _flash_sun()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:346");
	}

	/// <summary>
	/// 掉一颗钻石：走项目已有的钻石币（值 100 阳光，点一下进钱袋）
	/// </summary>
	public void _drop_coin(float screen_x)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:358");
	}

	/// <summary>
	/// 掉一枚阳光币：从机器里弹出来落在地上（`SkySunSpawner` 那颗，值 25）
	/// </summary>
	public void _drop_sun(float screen_x)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:365");
	}

	/// <summary>
	/// 掉一张免费种子包：卡面落在草坪上，点一下端着去种（原版 `COIN_USABLE_SEED_PACKET`）
	/// </summary>
	public void _drop_seed_packet(StringName plant_id, float screen_x)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:375");
	}

	public void _point_out_packets()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:414");
	}

	public void _on_seed_packet_clicked(int _index, SeedPacketWidget packet)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:418");
	}

	/// <summary>
	/// 端着免费植物落地：走系统摆位（不扣阳光），水面 / 屋顶 / 已有植物照样拦
	/// </summary>
	public bool _on_hand_place(HeldItem item, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:446");
	}

	/// <summary>
	/// 操作提示：手里这张免费种子包能种在哪
	/// </summary>
	public bool _can_plant_hint(Vector2I cell)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:466");
	}

	public bool _is_operation_allowed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:479");
	}

	/// <summary>
	/// 胜利：原版 `UpdateSlotMachine` 在阳光 ≥ 2000 时掉奖杯；这里由关卡每帧读 `slot_award_ready`
	/// </summary>
	public void _check_win()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:486");
	}

	/// <summary>
	/// 没转、没赢的时候：机器上循环显示「再拉一次！」；从没拉过就提示怎么玩
	/// </summary>
	public void _refresh_idle_advice()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:501");
	}

	#endregion

	#region 小工具

	public GodotDictionary _face_spec(int face)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:510");
	}

	public CardDef _find_card(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:519");
	}

	public int _count_plants(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:523");
	}

	public void _play_sfx(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:533");
	}

	public void _pause_sky_sun()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:539");
	}

	public void _resume_sky_sun_once()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_machine_mode.gd:547");
	}

	#endregion
}
