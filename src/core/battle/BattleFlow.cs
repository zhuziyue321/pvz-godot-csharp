using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一关的**战斗段**：开打 → 按原版节奏发波 → 胜利 / 失败。
///
/// **只管战斗段**：入场 / 选卡 / 演出由关卡脚本的 `run_flow()` 编排（见 `BattleLevel` 与
/// `timeline/`），本类只被 `BattleEventStartBattle` 当一段执行器用。Dream 里这一段由
/// `LevelTimelineEventStartBattle` 轮询出怪管理器，本作把「什么时候发波」收在同一个类里，
/// 好处是节奏可以按 id 整体替换（`BattleFlows` 表）。
///
/// **流程写在代码里，不是配置文件**：这是《植物大战僵尸》一关的时序本身
/// （原版 `Board::UpdateZombieSpawning()`），所以它是一份可继承的 `.gd`：
/// 模组要改节奏就注册自己的流程实现（见 `BattleFlows`）。
///
/// 本类只回答「什么时候发生什么」，**不碰任何节点 / 贴图 / 实体**：
///   · 表现层订阅信号自己播（阶段提示、旗帜、胜负画面、音效）；
///   · 出怪系统订阅 `wave_started` 生成僵尸，清完一波后调 `notify_battle_cleared()`；
///   · 开打由流程事件调 `start_battle()`；
///   · 阳光、卡片、植物、僵尸的状态各自归自己的系统，这里一概不存。
///
/// **波长的推进方式按浮点秒走**（原版 100 tick = 1 秒，这里把原版的 tick 判据折成秒阈值），
/// 一帧只扣一次 `delta`，到阈值就发那一次事件：
///   · 首波 18 秒（关卡可覆盖，1-2 首周目 50 秒）；
///   · 普通波 25 + rand(0, 6) 秒；
///   · **提前发波**：本波剩余总血量 ≤ 上一波开波时掷出的 0.5~0.65 倍（且间隔已过 4 秒）
///     → 倒计时直接压到 2 秒；本波清光（血量 0）同样算；
///   · **旗帜波**：倒计时剩 0.05 秒时进 7.5 秒的「一大群僵尸即将来袭」倒计时，走完才发波；
///   · 倒计时剩 0.05 秒时预告（原版 `Board::NextWaveComing()`：首波 AWOOGA / 旗帜波 SIREN），
///     最后一波插 `REANIM_FINAL_WAVE` 并在 0.6 秒后播 `finalwave`。
///
/// 「本波还剩多少血」不在本类里算：原版问 `Board::TotalZombiesHealthInWave()`，
/// 本作由 `BattleManager` 注入 `set_wave_health_provider()`（没注入就只按固定倒计时走）。
///
/// 每 10 波一个旗帜波（原版 `mCurrentWave % 10 == 0`）。
///
/// 移植自 `src/core/battle/battle_flow.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleFlow : RefCounted
{
	/// <summary>
	/// 战斗段阶段
	/// </summary>
	public enum Phase
	{
		IDLE,
		BATTLE,
		WIN,
		LOSE,
	}

	/// <summary>
	/// 阶段变化（表现层据此切提示 / 相机 / 卡片栏）
	/// </summary>
	[Signal]
	public delegate void phase_changedEventHandler(int phase, int previous);

	/// <summary>
	/// 发一波僵尸：wave 从 1 起，is_flag 表示这一波插旗
	/// </summary>
	[Signal]
	public delegate void wave_startedEventHandler(int wave, int total, bool is_flag);

	/// <summary>
	/// 最后一波已经发完（之后只等清场）
	/// </summary>
	[Signal]
	public delegate void all_waves_spawnedEventHandler();

	/// <summary>
	/// 旗帜波前 7.5 秒（原版 `mHugeWaveCountDown = 750`）：表现层此时出「一大群僵尸即将来袭」
	/// </summary>
	[Signal]
	public delegate void huge_wave_incomingEventHandler(int wave);

	/// <summary>
	/// 大波警报音（原版大波倒计时走到 725 tick 时播 `SOUND_HUGE_WAVE`）
	/// </summary>
	[Signal]
	public delegate void huge_wave_soundEventHandler();

	/// <summary>
	/// 一波即将到来（原版 `Board::NextWaveComing()`）：首波放 AWOOGA、旗帜波放 SIREN
	/// </summary>
	[Signal]
	public delegate void next_wave_comingEventHandler(int wave, bool is_flag);

	/// <summary>
	/// 最后一波的大字（原版 `REANIM_FINAL_WAVE`，在发波前 5 tick 就出）
	/// </summary>
	[Signal]
	public delegate void final_wave_incomingEventHandler();

	/// <summary>
	/// 最后一波的音效（原版 `mFinalWaveSoundCounter`：大字出现后 60 tick）
	/// </summary>
	[Signal]
	public delegate void final_wave_soundEventHandler();

	/// <summary>
	/// 关卡结束
	/// </summary>
	[Signal]
	public delegate void finishedEventHandler(bool won);

	/// <summary>
	/// 首波延迟（原版 `ZOMBIE_COUNTDOWN_FIRST_WAVE` = 1800 tick）
	/// </summary>
	public const float FIRST_WAVE_DELAY_SECONDS = 18.0f;

	/// <summary>
	/// 波与波之间的基础间隔（原版 `ZOMBIE_COUNTDOWN` = 2500 tick）
	/// </summary>
	public const float WAVE_INTERVAL_SECONDS = 25.0f;

	/// <summary>
	/// 间隔的随机抖动（原版 `ZOMBIE_COUNTDOWN_RANGE` = 600 tick）
	/// </summary>
	public const float WAVE_INTERVAL_RANGE_SECONDS = 6.0f;

	/// <summary>
	/// 旗帜波之后用 45 秒当下一波间隔（原版 `ZOMBIE_COUNTDOWN_BEFORE_FLAG` = 4500 tick）
	///
	/// 冒险模式**不用**它：原版只在坚果保龄球 / Last Stand 发完旗帜波后拿它当间隔；
	/// 冒险里旗帜波前的大波预告走大波倒计时，前后间隔仍是 25~31 秒。
	/// </summary>
	public const float FLAG_GAP_SECONDS = 45.0f;

	/// <summary>
	/// 旗帜波前的「一大群僵尸即将来袭」倒计时（原版 `mHugeWaveCountDown` = 750 tick）
	/// </summary>
	public const float HUGE_WAVE_SECONDS = 7.5f;

	/// <summary>
	/// 大波倒计时走到这里播 `SOUND_HUGE_WAVE`（原版 725 tick）
	/// </summary>
	public const float HUGE_WAVE_SOUND_SECONDS = 7.25f;

	/// <summary>
	/// 倒计时剩这么多秒时预告下一波（原版 `Board::NextWaveComing()`，剩 5 tick）
	/// </summary>
	public const float NEXT_WAVE_PREVIEW_SECONDS = 0.05f;

	/// <summary>
	/// 提前发波后倒计时压到的下限（原版 `mZombieCountDown = 200`）
	/// </summary>
	public const float SKIP_WAVE_FLOOR_SECONDS = 2.0f;

	/// <summary>
	/// 提前发波至少要走过这么多秒（原版 `mZombieCountDownStart - mZombieCountDown &gt; 400`）
	/// </summary>
	public const float SKIP_WAVE_AFTER_SECONDS = 4.0f;

	/// <summary>
	/// 最后一波大字出现后多久播音效（原版 `mFinalWaveSoundCounter` = 60 tick）
	/// </summary>
	public const float FINAL_WAVE_SOUND_DELAY_SECONDS = 0.6f;

	/// <summary>
	/// 下一波血量门槛的掷骰区间（原版 `RandRangeFloat(0.5f, 0.65f)`）
	/// </summary>
	public const float HEALTH_TO_NEXT_WAVE_MIN = 0.5f;

	public const float HEALTH_TO_NEXT_WAVE_MAX = 0.65f;

	/// <summary>
	/// 每几波插一面旗（原版 `GetNumWavesPerFlag()` 的默认值）
	/// </summary>
	public const int FLAG_WAVE_EVERY = 10;

	/// <summary>
	/// 单次 `advance()` 最多推进多少秒（掉帧 / 断点续跑时别一口气冲掉好几波）
	/// </summary>
	public const float MAX_STEP_SECONDS = 1.0f;

	/// <summary>
	/// 进度条刻度的总长（原版 `PROGRESS_METER_COUNTER` = 150）
	/// </summary>
	public const float METER_WIDTH_MAX = 150.0f;

	/// <summary>
	/// 进度条每面旗多分到的刻度（原版 `UpdateProgressMeter()` 里的 12）
	/// </summary>
	public const float METER_FLAG_BONUS = 12.0f;

	/// <summary>
	/// 进度条刻度的推进节拍（原版 1 tick = 0.01 秒，判据 `% 5` / `% 20` 都按这个节拍数）
	/// </summary>
	public const float METER_TICK_SECONDS = 0.01f;

	/// <summary>
	/// 当前阶段
	/// </summary>
	public Phase phase = Phase.IDLE;

	/// <summary>
	/// 本关所属场景（只读；流程不依赖它，留着给表现层与日志）
	/// </summary>
	public BattleSceneSetting scene = null;

	/// <summary>
	/// 冒险关卡序号（1-1 = 1 …… 5-10 = 50）；其它模式可为 0
	/// </summary>
	public int level = 0;

	/// <summary>
	/// 周目（1 = 首周目）
	/// </summary>
	public int round = 1;

	/// <summary>
	/// 总波数
	/// </summary>
	public int wave_count = 10;

	/// <summary>
	/// 已发波数（0 = 还没发第一波；也是下一波的 1 起波号）
	/// </summary>
	public int wave = 0;

	/// <summary>
	/// 开战从第几波开始发（1 起；1 = 从头开始）
	///
	/// 只有排山倒海用：原版 `Challenge::StartLevel()` 直接把 `mCurrentWave` 推到 9，
	/// 前面的波次视为已经打完（`wave` 预置成 `start_wave - 1`，首波倒计时照 `first_wave_delay`）。
	/// </summary>
	public int start_wave = 1;

	/// <summary>
	/// 首波延迟（秒）
	/// </summary>
	public float first_wave_delay = FIRST_WAVE_DELAY_SECONDS;

	/// <summary>
	/// 旗帜波之后用 45 秒当下一波间隔（原版只给坚果保龄球 / Last Stand 用）
	/// </summary>
	public bool use_flag_wave_gap = false;

	/// <summary>
	/// 是否使用旗帜波（打僵尸整关没有旗帜波，关掉后 `is_flag_wave()` 恒为 false）
	/// </summary>
	public bool use_flag_waves = true;

	/// <summary>
	/// 是否允许「本波打残 → 提前发下一波」（打僵尸是固定 20 秒窗口，不提前）
	/// </summary>
	public bool use_health_skip = true;

	/// <summary>
	/// 普通波间隔（秒；特殊关覆盖，比如打僵尸固定 20 秒）
	/// </summary>
	public float wave_interval_seconds = WAVE_INTERVAL_SECONDS;

	/// <summary>
	/// 普通波间隔的随机浮动（秒；0 = 每波定时）
	/// </summary>
	public float wave_interval_range_seconds = WAVE_INTERVAL_RANGE_SECONDS;

	/// <summary>
	/// 是否由流程自己发波（砸罐子关关掉：僵尸只从罐子里出来，`advance()` 不再数倒计时）
	/// </summary>
	public bool spawn_waves = true;

	/// <summary>
	/// 最后一波是否出 `REANIM_FINAL_WAVE` 大字（生存模式每阶只是旗波，原版不出）
	/// </summary>
	public bool use_final_wave_banner = true;

	/// <summary>
	/// 波次发满后是否继续发（原版 `IsContinuousChallenge()`：拉霸这类连续挑战，
	/// `mCurrentWave` 会涨过 `mNumWaves`，永远不会因为「波次打完」结束）
	/// </summary>
	public bool repeat_last_wave = false;

	/// <summary>
	/// 战斗已进行时长（秒，只在 BATTLE 阶段累加）
	/// </summary>
	public float elapsed = 0.0f;

	/// <summary>
	/// 最后一波是否已经发完
	/// </summary>
	public bool all_waves_are_spawned = false;

	/// <summary>
	/// 连续挑战（原版 `LawnApp::IsContinuousChallenge()`：僵尸迷阵 / 宝石迷阵）：
	/// 发完最后一波后不判胜、不锁倒计时，继续按普通间隔转；原版后续波次是空波，
	/// 这里同样只走倒计时不再发怪，胜负交给 `victory_provider`（配对次数达标）。
	/// </summary>
	public bool continuous_waves = false;

	/// <summary>
	/// 进度条是否画旗帜（僵尸迷阵的进度条是「配对次数 / 75」，没有旗帜刻度）
	/// </summary>
	public bool meter_flags_enabled = true;

	/// <summary>
	/// 这一关到底画不画进度条（原版 `Board::HasProgressMeter()` 的前半段）。
	/// 关卡用 `BattleLevel.has_progress_meter()` 关掉：观星这种艺术挑战原版整条不画，
	/// 右下角只剩关卡名（`LevelLabel` 会自己挪到 780）。
	/// </summary>
	public bool meter_enabled = true;

	/// <summary>
	/// 进度条数值的自定义来源（0~1）；有效时覆盖 `_meter_width` 的波次口径。
	/// 僵尸迷阵接的是「已配对次数 / 75」。
	/// </summary>
	public Callable meter_progress_provider = default;

	/// <summary>
	/// 距下一波还有多少秒（原版 `mZombieCountDown`）；IDLE / 胜负阶段不用
	/// </summary>
	protected float _countdown = 0.0f;

	/// <summary>
	/// 本次间隔开始时是多少秒（原版 `mZombieCountDownStart`，提前发波判据用）
	/// </summary>
	protected float _countdown_start = 0.0f;

	/// <summary>
	/// 大波倒计时（秒；原版 `mHugeWaveCountDown`；&gt; 0 期间正常倒计时冻结）
	/// </summary>
	protected float _huge_wave_left = 0.0f;

	/// <summary>
	/// 最后一波音效倒计时（秒；原版 `mFinalWaveSoundCounter`）
	/// </summary>
	protected float _final_wave_sound_left = 0.0f;

	/// <summary>
	/// 本波开波时的总血量（原版 `mZombieHealthWaveStart`）
	/// </summary>
	protected int _wave_health_start = 0;

	/// <summary>
	/// 提前发波的血量门槛（原版 `mZombieHealthToNextWave`；-1 = 还没掷过）
	/// </summary>
	protected int _health_to_next_wave = -1;

	/// <summary>
	/// 血量门槛随机（原版 `RandRangeFloat`）
	/// </summary>
	private RandomNumberGenerator _rng;

	/// <summary>
	/// 「某一波现在还剩多少血」的查询口（原版 `Board::TotalZombiesHealthInWave()`）
	/// </summary>
	private Callable _wave_health_provider = default;

	/// <summary>
	/// 进度条当前刻度（原版 `mProgressMeterWidth`，0~150；只增不减，见 `_step_meter()`）
	/// </summary>
	private float _meter_width = 0.0f;

	/// <summary>
	/// 刻度推进的 tick 累计（原版按 `mMainCounter % 5 / % 20` 的节拍爬）
	/// </summary>
	private float _meter_clock = 0.0f;

	private int _meter_tick = 0;

	/// <summary>
	/// 当前一波占多少刻度（原版 `aWaveLength`：落后超过一整波就加速爬）
	/// </summary>
	private float _meter_wave_length = 1.0f;

	/// <summary>
	/// 关卡自定义判胜口（原版 `Challenge::Update()` 里那种「每到一帧问一次达没达标」）：
	/// 有效时 `advance()` 每帧问一次，返回 true 就**立刻**判胜并 `finished(true)`，
	/// 不必等最后一波清完（观星：轮廓点种满就赢，见 `Minigame07SeeingStars`）。
	/// 没接的关（绝大多数）走原来的「最后一波清完 → WIN」。
	/// </summary>
	public Callable victory_provider = default;

	/// <summary>
	/// 接了 `victory_provider` 的关，最后一波清完但条件还没达成时是否**判负**
	/// （观星：4 面旗帜打完还没种满 = 输，原版手机版口径；PC 版是无限波次，这里不抄）
	/// </summary>
	public bool lose_on_waves_cleared = false;

	/// <summary>
	/// 配好一关（不开始）：场景 / 关卡序号 / 周目 / 波数 / 首波延迟
	/// </summary>
	public void setup(BattleSceneSetting scene_setting, int level_number, int round_number, int waves, float first_delay)
	{
		scene = scene_setting;
		level = level_number;
		round = round_number;
		wave_count = Mathf.Max(waves, 1);
		first_wave_delay = Mathf.Max(first_delay, 0.0f);
		_rng ??= new RandomNumberGenerator();
		_rng.Randomize();
		wave = 0;
		elapsed = 0.0f;
		_countdown = 0.0f;
		_countdown_start = 0.0f;
		_huge_wave_left = 0.0f;
		_final_wave_sound_left = 0.0f;
		_wave_health_start = 0;
		_health_to_next_wave = -1;
		_meter_width = 0.0f;
		_meter_clock = 0.0f;
		_meter_tick = 0;
		_meter_wave_length = 1.0f;
		all_waves_are_spawned = false;
		_set_phase(Phase.IDLE);
	}

	/// <summary>
	/// 注入「某一波还剩多少血」的查询口（原版 `Board::TotalZombiesHealthInWave()`）
	///
	/// 参数是 1 起的波号（与 `wave_started` 同口径）；由 `BattleManager` 在 `setup()` 时接上。
	/// 不注入也能跑，只是没有「清得快就提前发下一波」这一条（全程按固定倒计时）。
	/// </summary>
	public void set_wave_health_provider(Callable provider)
	{
		_wave_health_provider = provider;
	}

	/// <summary>
	/// 开打：从 IDLE 切到 BATTLE，开始首波倒计时。
	///
	/// 入场 / 选卡不在这里 —— 它们由关卡流程的事件表达（`BattleEventShowZombie` /
	/// `BattleEventChooseCard`），本类只接「战斗段」。
	/// </summary>
	public void start_battle()
	{
		if (phase != Phase.IDLE)
		{
			Log.Warn(string.Format("BattleFlow：流程已在 {0} 阶段，重复 start_battle 被忽略", (int)phase));
			return;
		}
		// 排山倒海：前面的波次视为已经打完（原版开局 `mCurrentWave = 9`）
		wave = Mathf.Clamp(start_wave - 1, 0, Mathf.Max(wave_count - 1, 0));
		_countdown = Mathf.Max(first_wave_delay, 0.0f);
		_countdown_start = _countdown;
		_set_phase(Phase.BATTLE);
	}

	/// <summary>
	/// 每帧推进（由 `BattleEventStartBattle` 在循环里调；暂停时不要调）
	///
	/// 一帧只扣一次 `delta`；阈值事件（预告 / 大波警报 / 最后一波音效）用「跨过阈值」判定，
	/// 掉帧时也不会漏发。
	/// </summary>
	public virtual void advance(float delta)
	{
		if (delta <= 0.0f || phase != Phase.BATTLE)
			return;
		// 关卡自定义判胜：达标这一刻就结算，不看出怪走到第几波（观星）
		if (_callable_valid(victory_provider))
		{
			var reached = victory_provider.Call();
			if (reached.VariantType == Variant.Type.Bool && reached.AsBool())
			{
				all_waves_are_spawned = true;
				_set_phase(Phase.WIN);
				EmitSignal(SignalName.finished, true);
				return;
			}
		}
		if (!spawn_waves)
		{
			// 没有波次的模式（砸罐子）：流程只当「在战斗中」的牌子，不推进倒计时
			return;
		}
		elapsed += delta;
		_step(Mathf.Min(delta, MAX_STEP_SECONDS));
	}

	/// <summary>
	/// 最后一波已清场（出怪 / 僵尸系统确认场上没有存活僵尸后调）
	/// </summary>
	public virtual void notify_battle_cleared()
	{
		if (phase != Phase.BATTLE)
			return;
		if (!all_waves_are_spawned)
			return;
		// 关卡自定义判胜的关：波次打完但条件还没达成 → 判负（观星 4 面旗帜内没种满）
		if (_callable_valid(victory_provider) && lose_on_waves_cleared)
		{
			var reached = victory_provider.Call();
			var is_reached = reached.VariantType == Variant.Type.Bool && reached.AsBool();
			if (!is_reached)
			{
				Log.Info("战斗流程：波次已打完，关卡自定义目标未达成，判负");
				_set_phase(Phase.LOSE);
				EmitSignal(SignalName.finished, false);
				return;
			}
		}
		_set_phase(Phase.WIN);
		EmitSignal(SignalName.finished, true);
	}

	/// <summary>
	/// 立刻推进一波（指令 `/wave` / 调试入口用）；推不动返回 false
	///
	/// 与倒计时自然到点的同一条路：
	///   · 下一波是旗帜波 → 先进 7.5 秒大波预告（`huge_wave_incoming`），走完自动发波；
	///   · 否则先发「即将到来」预告（`next_wave_coming`，最后一波还带大字），把倒计时压到 0，
	///     下一次 `advance()` 就发波。
	/// 最后一波已发完 / 正在大波预告 / 本关不出波（砸罐子）时不接受请求。
	/// </summary>
	public bool request_next_wave()
	{
		if (phase != Phase.BATTLE || all_waves_are_spawned || !spawn_waves)
			return false;
		if (_huge_wave_left > 0.0f)
			return false;
		var next_wave = wave + 1;
		if (is_flag_wave(next_wave))
		{
			_huge_wave_left = HUGE_WAVE_SECONDS;
			EmitSignal(SignalName.huge_wave_incoming, next_wave);
			return true;
		}
		_next_wave_coming();
		_countdown = 0.0f;
		return true;
	}

	/// <summary>
	/// 联机客户端的开波闸门：返回 true = 本地不许开波（波次全由房主下发）
	///
	/// 单机 / 房主不挂（null）。挂上之后 `_spawn_next_wave()` 直接返回，客户端一条本地
	/// 开波路径都不剩；演出与进度由 `apply_host_wave()` 推进。
	/// </summary>
	public static System.Func<bool> next_wave_gate = null;

	/// <summary>
	/// 客户端照房主的波次对齐：只推进波号 + 播演出（升旗 / 「一大波僵尸正在接近」），**不发怪**
	///
	/// 与 `_spawn_next_wave()` 的口径差一条：这里不 emit `wave_started`，
	/// 因为客户端没有出怪系统要听它；演出那几条信号照发，进度条与横幅才跟得上房主。
	/// </summary>
	public void apply_host_wave(int wave_number, bool is_flag, bool huge = false)
	{
		if (phase != Phase.BATTLE || wave_number <= wave)
		{
			return;
		}
		wave = wave_number;
		if (huge)
		{
			_huge_wave_left = HUGE_WAVE_SECONDS;
			EmitSignal(SignalName.huge_wave_incoming, wave_number);
		}
		else
		{
			if (use_final_wave_banner && wave_number == wave_count)
			{
				_final_wave_sound_left = FINAL_WAVE_SOUND_DELAY_SECONDS;
				EmitSignal(SignalName.final_wave_incoming);
			}
			EmitSignal(SignalName.next_wave_coming, wave_number, is_flag);
		}
		if (wave >= wave_count && !continuous_waves)
		{
			all_waves_are_spawned = true;
			EmitSignal(SignalName.all_waves_spawned);
		}
	}

	/// <summary>
	/// 客户端照房主的判定收尾（本段打完 / 输了）：客户端自己算不出「打完了」
	///
	/// 它一次波都不开、僵尸是快照补的木偶，`curr_zombie_num` 只增不减 —— 不靠这一条，
	/// 关卡流程会一直卡在「开战」那一步，走不到判胜。见 Dream 的 `battle_finished` 同款理由。
	/// </summary>
	public void apply_host_finished(bool won)
	{
		if (phase != Phase.BATTLE)
		{
			return;
		}
		all_waves_are_spawned = true;
		_set_phase(won ? Phase.WIN : Phase.LOSE);
		EmitSignal(SignalName.finished, won);
	}

	/// <summary>
	/// 没有波次的模式（砸罐子）整关打完：直接切 WIN（原版 `PuzzlePhaseComplete()` 最后一批那一下）
	/// </summary>
	public void finish_battle()
	{
		if (phase != Phase.BATTLE)
			return;
		all_waves_are_spawned = true;
		_set_phase(Phase.WIN);
		EmitSignal(SignalName.finished, true);
	}

	/// <summary>
	/// 有僵尸进屋（原版 `mBoard-&gt;ZombiesWon()`）：立即失败
	/// </summary>
	public void notify_house_reached()
	{
		if (phase != Phase.BATTLE)
			return;
		_set_phase(Phase.LOSE);
		EmitSignal(SignalName.finished, false);
	}

	/// <summary>
	/// 流程是否还在进行（只有战斗段算「进行中」）
	/// </summary>
	public bool is_running()
	{
		return phase == Phase.BATTLE;
	}

	/// <summary>
	/// 是否已经分出胜负
	/// </summary>
	public bool is_finished()
	{
		return phase == Phase.WIN || phase == Phase.LOSE;
	}

	/// <summary>
	/// 本关几波一面旗（原版 `Board::GetNumWavesPerFlag()`）
	///
	/// 首周目且整关不足 10 波时，整关只算一面旗（1-2 的 6 波、1-3 的 8 波都是第 6 / 8 波插旗）；
	/// 其余每 10 波一面旗。二周目加过波后一律走 10。
	/// </summary>
	public int get_waves_per_flag()
	{
		if (round <= 1 && wave_count < FLAG_WAVE_EVERY)
			return Mathf.Max(wave_count, 1);
		return FLAG_WAVE_EVERY;
	}

	/// <summary>
	/// 这一波（1 起）是否是旗帜波（原版 `Board::IsFlagWave()`）
	///
	/// 原版首周目 1-1 永远没有旗帜波；其余按 `get_waves_per_flag()` 取余。
	/// </summary>
	public bool is_flag_wave(int wave_index)
	{
		if (wave_index <= 0)
			return false;
		if (!use_flag_waves)
			return false;
		if (round <= 1 && BattleLevels.is_one_of(level, BattleLevels.FIRST_LEVEL_IDS))
			return false;
		var waves_per_flag = get_waves_per_flag();
		if (waves_per_flag <= 0)
			return false;
		return wave_index % waves_per_flag == 0;
	}

	/// <summary>
	/// 已发波数 / 总波数（0~1，进度条用）
	/// </summary>
	public float get_progress()
	{
		return Mathf.Clamp((float)wave / (float)Mathf.Max(wave_count, 1), 0.0f, 1.0f);
	}

	/// <summary>
	/// 进度条现在该有多长（0~1；原版 `mProgressMeterWidth / PROGRESS_METER_COUNTER`）
	///
	/// 和 `get_progress()` 不是一回事：这条是**连续**刻度，会随倒计时与本波僵尸掉血一路往上爬
	/// （原版 `Board::UpdateProgressMeter()`），HUD 每帧取它，玩家看到的是条一点点长，
	/// 而不是发一波跳一格。
	/// </summary>
	public float get_meter_progress()
	{
		if (_callable_valid(meter_progress_provider))
		{
			var value = meter_progress_provider.Call();
			if (value.VariantType == Variant.Type.Float || value.VariantType == Variant.Type.Int)
				return Mathf.Clamp(value.AsSingle(), 0.0f, 1.0f);
		}
		return Mathf.Clamp(_meter_width / METER_WIDTH_MAX, 0.0f, 1.0f);
	}

	/// <summary>
	/// 进度条现在该不该画（原版 `Board::HasProgressMeter()`）
	///
	/// 普通关第一波出来才有刻度；自定义进度条（僵尸迷阵）按配对次数从 0 起，
	/// 0 次配对时原版整条不画，这里同样让宿主先藏起来。
	/// </summary>
	public bool progress_meter_visible()
	{
		if (!meter_enabled)
			return false;
		if (wave_count <= 0 || wave <= 0)
			return false;
		if (_callable_valid(meter_progress_provider))
			return get_meter_progress() > 0.0f;
		return true;
	}

	/// <summary>
	/// 进度条是否画旗帜（原版 `ProgressMeterHasFlags()`）
	///
	/// 首周目 1-1 原版不插旗（整关就一面旗，画出来会顶在最右）；打僵尸 / 僵王 / 砸罐子那些模式
	/// 本来就没有旗帜波，`use_flag_waves` 已经关掉。
	/// </summary>
	public bool progress_meter_has_flags()
	{
		if (!meter_flags_enabled || !use_flag_waves)
			return false;
		return !(round <= 1 && BattleLevels.is_one_of(level, BattleLevels.FIRST_LEVEL_IDS));
	}

	/// <summary>
	/// 下一波还要等多少秒（UI 的「僵尸即将到来」提示用）
	/// </summary>
	public float get_countdown()
	{
		return Mathf.Max(_countdown, 0.0f);
	}

	/// <summary>
	/// 大波倒计时还剩多少秒（0 = 没有大波预告在进行）
	/// </summary>
	public float get_huge_wave_countdown()
	{
		return Mathf.Max(_huge_wave_left, 0.0f);
	}

	#region 内部

	/// <summary>
	/// `Callable` 是否有效（源版 `Callable.is_valid()`；Godot 4.7 的 C# 绑定已去掉该方法，
	/// 用「方法名非空或绑定了 C# 委托」等价判断）
	/// </summary>
	public static bool _callable_valid(Callable callback)
	{
		// 默认构造的 `Callable` 是 `null::null`：`Method` 读出来不是空串但一 Call 就报
		// 「call on a null instance」，所以必须看接收者对象还在不在
		if (callback.Delegate != null)
			return true;
		if (callback.Target == null || !GodotObject.IsInstanceValid(callback.Target))
			return false;
		return !string.IsNullOrEmpty(callback.Method);
	}

	public void _set_phase(Phase next)
	{
		if (phase == next)
			return;
		var previous = phase;
		phase = next;
		EmitSignal(SignalName.phase_changed, (int)phase, (int)previous);
	}

	/// <summary>
	/// 推进一帧（顺序照原版 `Board::UpdateZombieSpawning()`）
	/// </summary>
	public void _step(float delta)
	{
		// 进度条刻度独立于出怪推进（原版 `Board::Update()` 里和 `UpdateZombieSpawning()` 并列），
		// 大波倒计时冻结期间它也照爬
		_step_meter(delta);
		if (_final_wave_sound_left > 0.0f)
		{
			_final_wave_sound_left -= delta;
			if (_final_wave_sound_left <= 0.0f)
			{
				_final_wave_sound_left = 0.0f;
				EmitSignal(SignalName.final_wave_sound);
			}
		}
		// 大波倒计时期间正常倒计时冻结（原版在这里 return，一秒也不漏）
		if (_huge_wave_left > 0.0f)
		{
			var before = _huge_wave_left;
			_huge_wave_left = Mathf.Max(_huge_wave_left - delta, 0.0f);
			if (before > HUGE_WAVE_SOUND_SECONDS && _huge_wave_left <= HUGE_WAVE_SOUND_SECONDS)
				EmitSignal(SignalName.huge_wave_sound);
			if (_huge_wave_left <= 0.0f)
			{
				_next_wave_coming();
				_countdown = 0.01f;
			}
			return;
		}
		if (all_waves_are_spawned)
			return;
		var previous = _countdown;
		_countdown = Mathf.Max(_countdown - delta, 0.0f);
		_apply_wave_skip();
		if (previous > NEXT_WAVE_PREVIEW_SECONDS && _countdown <= NEXT_WAVE_PREVIEW_SECONDS)
		{
			if (is_flag_wave(wave + 1))
			{
				_huge_wave_left = HUGE_WAVE_SECONDS;
				EmitSignal(SignalName.huge_wave_incoming, wave + 1);
				return;
			}
			_next_wave_coming();
			return;
		}
		if (_countdown <= 0.0f)
			_spawn_next_wave();
	}

	/// <summary>
	/// 提前发波（原版 `canSkipWave`）：本波已经打残 / 打光，倒计时压到 2 秒
	///
	/// 原版判据：
	///   `mZombieCountDown &gt; 200 &amp;&amp; mZombieCountDownStart - mZombieCountDown &gt; 400 &amp;&amp;
	///    (本波血量 &lt;= 门槛 &amp;&amp; 下一波不是旗帜波 || 本波血量 &lt;= 0)`
	/// 其中「`mZombieHealthToNextWave == 0` 且是最后一波」那条在原版里恒为假（笔误），不抄。
	/// </summary>
	public void _apply_wave_skip()
	{
		if (!use_health_skip)
			return;
		if (!_callable_valid(_wave_health_provider) || wave <= 0)
			return;
		if (_countdown <= SKIP_WAVE_FLOOR_SECONDS)
			return;
		if (_countdown_start - _countdown <= SKIP_WAVE_AFTER_SECONDS)
			return;
		if (is_flag_wave(wave + 1))
			return;
		var current_health = _query_wave_health(wave);
		if (current_health > Mathf.Max(_health_to_next_wave, 0))
			return;
		_countdown = SKIP_WAVE_FLOOR_SECONDS;
	}

	/// <summary>
	/// 原版 `Board::NextWaveComing()`：最后一波大字 + 首波 / 旗帜波预告
	/// </summary>
	public void _next_wave_coming()
	{
		var next_wave = wave + 1;
		if (use_final_wave_banner && next_wave == wave_count)
		{
			_final_wave_sound_left = FINAL_WAVE_SOUND_DELAY_SECONDS;
			EmitSignal(SignalName.final_wave_incoming);
		}
		EmitSignal(SignalName.next_wave_coming, next_wave, is_flag_wave(next_wave));
	}

	/// <summary>
	/// 发下一波；发完最后一波后倒计时冻结（原版 `mCurrentWave == mNumWaves` 早退）
	///
	/// 血量门槛按**这一波开波后的总血量**掷：出怪系统在 `wave_started` 里同步把僵尸放进场，
	/// 所以 emit 返回时血量已经算得出来（原版也是先 `SpawnZombieWave()` 再统计）。
	/// </summary>
	public void _spawn_next_wave()
	{
		if (next_wave_gate != null && next_wave_gate())
		{
			return;
		}
		// 僵尸迷阵：原版 `IsContinuousChallenge()` 发完最后一波后 `mCurrentWave` 继续涨，
		// 但出怪表在 `mNumWaves` 之后全是空波（`mZombiesInWave` 不再预生成）。
		// 这里等价成「只转倒计时、不再发怪」，让流程一直停在 BATTLE，等配对次数达标。
		if (continuous_waves && wave >= wave_count)
		{
			_countdown = wave_interval_seconds + _rng.RandfRange(0.0f, wave_interval_range_seconds);
			_countdown_start = _countdown;
			_health_to_next_wave = -1;
			_wave_health_start = 0;
			return;
		}
		wave += 1;
		var is_flag = is_flag_wave(wave);
		EmitSignal(SignalName.wave_started, wave, wave_count, is_flag);
		if (wave >= wave_count && continuous_waves)
		{
			_countdown = wave_interval_seconds + _rng.RandfRange(0.0f, wave_interval_range_seconds);
			_countdown_start = _countdown;
			_health_to_next_wave = -1;
			_wave_health_start = 0;
			return;
		}
		if (wave >= wave_count && repeat_last_wave)
		{
			// 原版 `IsContinuousChallenge()`：最后一波发完不清场、不冻结倒计时，
			// 继续按「波号 +1」发（`mCurrentWave` 一直涨，`IsFlagWave()` 每 10 波自然又给一面旗）
			_wave_health_start = _query_wave_health(wave);
			var ratio_continuous = _rng.RandfRange(HEALTH_TO_NEXT_WAVE_MIN, HEALTH_TO_NEXT_WAVE_MAX);
			_health_to_next_wave = Mathf.RoundToInt(ratio_continuous * (float)_wave_health_start);
			if (is_flag && use_flag_wave_gap)
				_countdown = FLAG_GAP_SECONDS;
			else
				_countdown = wave_interval_seconds + _rng.RandfRange(0.0f, wave_interval_range_seconds);
			_countdown_start = _countdown;
			return;
		}
		if (wave >= wave_count)
		{
			all_waves_are_spawned = true;
			_countdown = 0.0f;
			EmitSignal(SignalName.all_waves_spawned);
			return;
		}
		_wave_health_start = _query_wave_health(wave);
		var ratio = _rng.RandfRange(HEALTH_TO_NEXT_WAVE_MIN, HEALTH_TO_NEXT_WAVE_MAX);
		_health_to_next_wave = Mathf.RoundToInt(ratio * (float)_wave_health_start);
		// 原版：旗帜波发完（`IsFlagWave(mCurrentWave) && (IsWallnutBowlingLevel || IsLastStand)`）
		// 直接把倒计时置成 45 秒，不走 25~31 秒的普通间隔。
		if (is_flag && use_flag_wave_gap)
			_countdown = FLAG_GAP_SECONDS;
		else
			_countdown = wave_interval_seconds + _rng.RandfRange(0.0f, wave_interval_range_seconds);
		_countdown_start = _countdown;
	}

	public int _query_wave_health(int wave_number)
	{
		if (!_callable_valid(_wave_health_provider))
			return 0;
		var result = _wave_health_provider.Call(wave_number);
		return result.AsInt32();
	}

	/// <summary>
	/// 每帧推进进度条刻度（原版 `Board::UpdateProgressMeter()` 的普通关分支）
	///
	/// 目标长度 = 本波起点 + 本波内已过比例 × 本波长度：
	///   · 150 均分给 `wave_count - 1` 段，跨过的每面旗再多分 12（旗帜波占得比小波长）；
	///   · 「本波内已过比例」取**倒计时比例**与**本波僵尸已掉血比例**的大者，
	///     所以把一波打残时条会往前赶；
	///   · 刻度向目标爬：落后超过一整波就每 5 tick 爬 1，否则每 20 tick 爬 1（1 tick = 0.01 秒）。
	/// </summary>
	public void _step_meter(float delta)
	{
		if (wave <= 0)
		{
			_meter_width = 0.0f;
			_meter_clock = 0.0f;
			_meter_tick = 0;
			return;
		}
		if (wave_count <= 1)
		{
			// 单波关原版会除以 `mNumWaves - 1`（= 0），这里直接当「一格顶满」
			_meter_width = METER_WIDTH_MAX;
			return;
		}
		var target = _target_meter_width();
		_meter_clock += delta;
		while (_meter_clock >= METER_TICK_SECONDS)
		{
			_meter_clock -= METER_TICK_SECONDS;
			_meter_tick += 1;
			var gap = target - _meter_width;
			if ((gap > _meter_wave_length && _meter_tick % 5 == 0)
				|| (gap > 0.0f && _meter_tick % 20 == 0))
				_meter_width = Mathf.Min(_meter_width + 1.0f, METER_WIDTH_MAX);
		}
	}

	/// <summary>
	/// 算这一刻进度条该有多长（原版 `UpdateProgressMeter()` 里 `aLength` 那一段）
	/// </summary>
	public float _target_meter_width()
	{
		var total = Mathf.Max(wave_count, 1);
		if (total <= 1 || wave <= 0)
			return METER_WIDTH_MAX;
		var has_flags = progress_meter_has_flags();
		var per_flag = Mathf.Max(get_waves_per_flag(), 1);
		var total_width = METER_WIDTH_MAX;
		if (has_flags)
			total_width -= METER_FLAG_BONUS * (float)(total / per_flag);
		var wave_length = total_width / (float)(total - 1);
		var current_length = (float)(wave - 1) * total_width / (float)(total - 1);
		var next_length = (float)wave * total_width / (float)(total - 1);
		if (has_flags)
		{
			var extra = (float)(wave / per_flag) * METER_FLAG_BONUS;
			current_length += extra;
			next_length += extra;
		}
		_meter_wave_length = wave_length;

		var fraction = 0.0f;
		if (_countdown_start > 0.0f)
			fraction = Mathf.Clamp((_countdown_start - _countdown) / _countdown_start, 0.0f, 1.0f);
		if (_health_to_next_wave >= 0 && _callable_valid(_wave_health_provider))
		{
			var current_health = (float)_query_wave_health(wave);
			var damage_target = Mathf.Max((float)(_wave_health_start - _health_to_next_wave), 1.0f);
			var health_fraction = (damage_target - current_health + (float)_health_to_next_wave) / damage_target;
			fraction = Mathf.Max(health_fraction, fraction);
		}
		var length = Mathf.Round(current_length + (next_length - current_length) * fraction);
		return Mathf.Clamp(length, 1.0f, METER_WIDTH_MAX);
	}

	#endregion
}
