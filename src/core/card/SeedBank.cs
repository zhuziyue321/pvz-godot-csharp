using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 出战卡槽的**逻辑状态**：阳光余额 + 几张卡各自的冷却 / 当前拿起的是哪一张。
///
/// 不知道节点、不知道鼠标：表现层（`src/battle/card/seed_bank_ui.gd`）每帧读它，
/// 玩家点卡走 `select()`；真正把卡用掉（种植）走 `try_use()`，本任务还没接草坪，
/// 所以 UI 不调 `try_use()`，接口先留给种植系统。
///
/// 阳光账本：原版 `Board::mSunMoney`。初始值来自关卡脚本（`BattleLevel.starting_sun`），
/// 之后的掉落 / 收集由阳光系统调 `add_sun()`，本类不自己产阳光。
///
/// 移植自 `src/core/card/seed_bank.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SeedBank : RefCounted
{
	/// <summary>
	/// 阳光余额变化（捡阳光 / 种植物扣费）
	/// </summary>
	[Signal]
	public delegate void sun_changedEventHandler(int value);

	/// <summary>
	/// 某张卡的冷却状态变了（本帧刚好冷却完）
	/// </summary>
	[Signal]
	public delegate void packet_readyEventHandler(int index);

	/// <summary>
	/// 当前拿起的卡变了（-1 = 没有拿起任何卡）
	/// </summary>
	[Signal]
	public delegate void selection_changedEventHandler(int index);

	/// <summary>
	/// 收一颗阳光后，这几张卡**刚好**买得起（原版 `Coin::Collect()` → `SeedPacket::FlashIfReady()`）
	/// </summary>
	[Signal]
	public delegate void packets_now_affordableEventHandler(Godot.Collections.Array<int> indices);

	/// <summary>
	/// 阳光上限（原版 `Board::AddSunMoney()` 的 `mSunMoney &gt; 9990` 截断）
	/// </summary>
	public const int SUN_CAP = 9990;

	/// <summary>
	/// 阳光余额（原版 `mSunMoney`）
	/// </summary>
	public int sun = 0;

	/// <summary>
	/// 已经被点走、还在飞向卡槽的阳光（原版 `CountSunBeingCollected()`）
	///
	/// 不并进 [member sun]（卡槽数字要等飞到才跳），但**算可支配**：
	/// 原版 `CanTakeSunMoney()` 就是 `mSunMoney + CountSunBeingCollected()`，
	/// 所以点下阳光那一拍种子包就能解灰、能拿起来。
	/// </summary>
	public int pending_sun = 0;

	/// <summary>
	/// 卡槽里的卡（顺序 = 卡槽从左到右）
	/// </summary>
	public Godot.Collections.Array<SeedPacketState> packets = new Godot.Collections.Array<SeedPacketState> {  };

	/// <summary>
	/// 当前拿起的卡槽下标（-1 = 空手）
	/// </summary>
	public int selected_index = -1;

	/// <summary>
	/// `card.use_check` 的结果缓存：`index -&gt; {sig, ignored}`
	///
	/// UI 每帧读 [method is_use_ignored]，不能每帧问模组；按「冷却中 / 可支配阳光」这两类
	/// 稳定状态缓存，状态变了才重新发事件。
	/// </summary>
	private GodotDictionary _use_check_cache = new GodotDictionary {  };

	#region 传送带（原版 `SeedBank::mConveyorBelt`）

	/// <summary>
	/// 传送带模式：卡片不要阳光、不进冷却，按时间从右侧滑入
	/// </summary>
	public bool is_conveyor = false;

	/// <summary>
	/// 拉霸模式：三格是卷轴，卡面只当图案，**不能点、不能直接种**（原版 `CanPickUp()` 恒 false）
	/// </summary>
	public bool is_slot_machine = false;

	/// <summary>
	/// 卡片不进冷却（坚不可摧：原版 `SeedPacket::MouseDown()` 在这一关
	/// 「种下之后立刻 `mActive = true`，冷却照走的只有阳光」）
	///
	/// 只对摆阵阶段的**常规卡槽**生效：传送带本来就没有冷却，拉霸不能点。
	/// </summary>
	public bool no_cooldown = false;

	/// <summary>
	/// 卡冷却倍率选择器（默认 null = 原样）：返回 3 表示这张卡放下后冷却缩到 1/3。
	///
	/// 给对战死斗模式 1 用（原版 `Plant::GetRefreshTime()` 的 VS 死斗段：
	/// 防守卡不缩、灰烬 /2、其余 /3）。普通关卡不挂，行为与原版一致。
	/// </summary>
	public System.Func<CardDef, float> cooldown_scale_selector = null;

	/// <summary>
	/// 传送带卡池（`CardDef`）；点卡 / 抽卡都从这里取
	/// </summary>
	public Godot.Collections.Array<CardDef> conveyor_pool = new Godot.Collections.Array<CardDef> {  };

	/// <summary>
	/// 抽卡权重（每项 `{card: StringName, weight: int}`；空 = 等概率）
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> conveyor_weights = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 每张卡的滑动偏移（原版 `mOffsetX`；0 = 已滑到基准位，越大越靠右）
	/// </summary>
	public Godot.Collections.Array<float> conveyor_offsets = new Godot.Collections.Array<float> {  };

	/// <summary>
	/// 卡片名单变化（抽到新卡 / 用掉一张）时 +1，UI 据此重建控件
	/// </summary>
	public int conveyor_version = 0;

	/// <summary>
	/// 传送带是否暂停：原版 `mConveyorBeltCounter` 从开战才走，过场 / 铲子教学期间皮带不动
	/// </summary>
	public bool conveyor_paused = false;

	/// <summary>
	/// 补卡间隔倍率（1 = 原速；5-10 僵王战 0.875，原版 `aConveyorSpeedMultiplier`）
	/// </summary>
	public float conveyor_interval_scale = 1.0f;

	/// <summary>
	/// 抽卡前的权重钩子：`Callable(card_id, weight, bank, battlefield) -&gt; int`（0 = 本次不抽）
	/// </summary>
	public Callable conveyor_weight_rule = default;

	/// <summary>
	/// 权重钩子读场面用的战斗管理器（由宿主在 `setup_conveyor()` 后注入）
	/// </summary>
	public Node conveyor_context = null;

	/// <summary>
	/// 上一张放上传送带的卡（原版 `SeedBank::mLastConveyorSeedType`；5-10 的权重规则
	/// 用它做「连出两张同样的 → 后一张减半」）
	/// </summary>
	public StringName last_conveyor_card = "";

	/// <summary>
	/// 每张卡的基准 X（原版 `Board::GetSeedPacketPositionX()` 的传送带分支：
	/// `theIndex * 50 + 91`）
	/// </summary>
	public const float CONVEYOR_BASE_X = 91.0f;

	public const float CONVEYOR_INDEX_GAP = 50.0f;

	/// <summary>
	/// 新卡的起始偏移（原版 `AddSeed()`：`515 - 51 * aNumSeeds`）
	/// </summary>
	public const float CONVEYOR_START_X = 515.0f;

	public const float CONVEYOR_OFFSET_STEP = 51.0f;

	/// <summary>
	/// 新卡至少比前一张靠右 40px（原版 `AddSeed()` 的 `aPrevPacket-&gt;mOffsetX + 40`）
	/// </summary>
	public const float CONVEYOR_MIN_GAP = 40.0f;

	/// <summary>
	/// 传送带向左移动速度（原版 `CONVEYOR_SPEED = 4` tick/px → 25 px/s）
	/// </summary>
	public const float CONVEYOR_SLIDE_SPEED = 25.0f;

	/// <summary>
	/// 传送带上限（原版 `MAX_SEEDS_IN_BANK = 10`）
	/// </summary>
	public const int CONVEYOR_CAPACITY = 10;

	private float _conveyor_timer = 4.0f;

	private RandomNumberGenerator _conveyor_rng;

	#endregion

	/// <summary>
	/// 装配：卡片列表 + 初始阳光
	/// </summary>
	public bool setup(Godot.Collections.Array<CardDef> cards, int starting_sun)
	{
		packets.Clear();
		selected_index = -1;
		is_conveyor = false;
		conveyor_pool.Clear();
		conveyor_weights.Clear();
		conveyor_offsets.Clear();
		conveyor_version += 1;
		sun = Mathf.Clamp(starting_sun, 0, SUN_CAP);
		pending_sun = 0;
		_use_check_cache.Clear();
		foreach (CardDef card in cards)
		{
			if (card == null)
			{
				continue;
			}
			var packet = new SeedPacketState();
			if (!packet.setup(card))
			{
				continue;
			}
			if (!no_cooldown)
			{
				packet.start_initial_cooldown();
			}
			packets.Add(packet);
		}
		if (packets.Count == 0)
		{
			Log.Error("SeedBank：卡槽装配失败，没有任何有效卡片");
			return false;
		}
		return true;
	}

	/// <summary>
	/// 全部卡面刷回可用（原版 `SeedBank::RefreshAllPackets()`）
	///
	/// 只有坚不可摧用它：每守住一面旗刷一遍，上一阶用掉的卡重新亮起来。本关本来就不记冷却
	/// （`no_cooldown`），这里顺带把任何残留冷却清零，免得别处塞进来的冷却卡卡住。
	/// </summary>
	public void refresh_all_packets()
	{
		foreach (SeedPacketState packet in packets)
		{
			packet.set_cooldown_left(0.0f);
		}
		_use_check_cache.Clear();
	}

	/// <summary>
	/// 装配传送带卡槽：卡池 + 权重 + 开局已有的卡（原版坚果保龄球开局一张坚果）
	///
	/// 传送带的卡不花阳光、不进冷却；`sun` 固定 0（UI 会藏掉阳光数字）。
	/// [param initial_delay] 开转后第一张卡的间隔（原版 `mConveyorBeltCounter`：普通 400 tick，
	/// 小小大僵尸 200 tick）。
	/// </summary>
	public bool setup_conveyor(Godot.Collections.Array<CardDef> pool, Godot.Collections.Array<GodotDictionary> weights, Godot.Collections.Array<CardDef> initial, float initial_delay = 4.0f)
	{
		packets.Clear();
		selected_index = -1;
		sun = 0;
		pending_sun = 0;
		is_conveyor = true;
		_use_check_cache.Clear();
		conveyor_pool = pool.Duplicate();
		conveyor_weights = weights.Duplicate(true);
		conveyor_offsets.Clear();
		_conveyor_rng = new RandomNumberGenerator();
		_conveyor_rng.Randomize();
		_conveyor_timer = Mathf.Max(initial_delay, 0.0f);
		/* 原版传送带在「开战」那一拍才启动：过场 / 1-5 铲子教学期间卡片不滑、不补 */
		conveyor_paused = true;
		foreach (CardDef card in initial)
		{
			if (card != null)
			{
				_append_conveyor_card(card);
			}
		}
		if (packets.Count == 0 && conveyor_pool.Count > 0)
		{
			_append_conveyor_card(_pick_conveyor_card());
		}
		if (packets.Count == 0)
		{
			Log.Error("SeedBank：传送带卡槽装配失败，卡池和初始卡都为空");
			return false;
		}
		conveyor_version += 1;
		return true;
	}

	/// <summary>
	/// 传送带启停（原版开战才走；1-5 的铲子教学期间要停住皮带）
	/// </summary>
	public void set_conveyor_paused(bool paused)
	{
		conveyor_paused = paused;
	}

	/// <summary>
	/// 每帧推进全部卡的冷却（暂停 / 非战斗时由调用方决定要不要调）
	/// </summary>
	public void advance(float delta)
	{
		if (delta <= 0.0f)
		{
			return;
		}
		if (is_conveyor)
		{
			if (conveyor_paused)
			{
				return;
			}
			_advance_conveyor(delta);
			return;
		}
		for (int i = 0; i < packets.Count; i++)
		{
			if (packets[i].advance(delta))
			{
				_use_check_cache.Remove(i);
				EmitSignal(SignalName.packet_ready, i);
			}
		}
	}

	/// <summary>
	/// 联机客户端的出卡闸门：返回 true = 本地这一拍不补卡（传送带 / 拉霸的出卡全归房主）
	///
	/// 单机 / 房主不挂（null）。随机抽卡是房主的事，客户端抄结果；
	/// 见 `docs/模块/联机.md` 的「卡槽快照」。
	/// </summary>
	public static System.Func<SeedBank, bool> conveyor_spawn_gate = null;

	/// <summary>
	/// 把当前卡槽拍成快照（联机房主用）：每格 `{id, cd, total}`，纯基本类型可直接进字典载荷
	///
	/// 客户端拿它整表覆盖，两端看到的是同一副卡槽 —— 本项目的联机不做「多人各自选卡」，
	/// 房主那副就是唯一权威（见 `docs/模块/联机.md` 的「已知裁剪」）。
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> snapshot_packets()
	{
		var table = new Godot.Collections.Array<GodotDictionary>();
		for (int i = 0; i < packets.Count; i++)
		{
			SeedPacketState packet = packets[i];
			table.Add(new GodotDictionary
			{
				{ "id", packet.card != null ? packet.card.id : new StringName("") },
				{ "cd", packet.cooldown_left },
				{ "total", packet.cooldown_total },
			});
		}
		return table;
	}

	/// <summary>
	/// 客户端照房主的卡槽整表对齐（[param resolve] 把卡 id 换成 `CardDef`）
	///
	/// 普通卡槽：格数不变，只覆盖卡面与冷却；传送带：按房主的张数增删尾部（新卡仍走
	/// `_append_conveyor_card()`，滑入动画照走）。选卡阶段的卡槽不归这里管。
	/// </summary>
	public void apply_snapshot_packets(Godot.Collections.Array<GodotDictionary> table,
		System.Func<StringName, CardDef> resolve)
	{
		if (table == null || resolve == null)
		{
			return;
		}
		if (is_conveyor)
		{
			for (int i = 0; i < table.Count; i++)
			{
				StringName want = _snapshot_card_id(table[i]);
				if (i < packets.Count)
				{
					CardDef have = packets[i].card;
					if (have != null && have.id == want)
					{
						continue;
					}
					CardDef def = resolve(want);
					if (def == null)
					{
						continue;
					}
					packets[i].card = def;
					packets[i].cooldown_left = 0.0f;
					packets[i].cooldown_total = 0.0f;
					conveyor_version += 1;
				}
				else
				{
					CardDef def = resolve(want);
					if (def == null)
					{
						break;
					}
					_append_conveyor_card(def);
				}
			}
			bool trimmed = false;
			while (packets.Count > table.Count)
			{
				packets.RemoveAt(packets.Count - 1);
				if (conveyor_offsets.Count > 0)
				{
					conveyor_offsets.RemoveAt(conveyor_offsets.Count - 1);
				}
				trimmed = true;
			}
			if (trimmed)
			{
				conveyor_version += 1;
			}
			return;
		}
		int count = Mathf.Min(table.Count, packets.Count);
		for (int i = 0; i < count; i++)
		{
			StringName want = _snapshot_card_id(table[i]);
			CardDef have = packets[i].card;
			if (have != null && have.id != want)
			{
				CardDef def = resolve(want);
				if (def != null)
				{
					packets[i].card = def;
				}
			}
			GodotDictionary item = table[i];
			packets[i].cooldown_left = Mathf.Max(item.TryGetValue("cd", out Variant cd) ? (float)cd : 0.0f, 0.0f);
			packets[i].cooldown_total = Mathf.Max(item.TryGetValue("total", out Variant total) ? (float)total : 0.0f, 0.0f);
		}
	}

	/// <summary>
	/// 快照里某一格的卡 id
	/// </summary>
	private static StringName _snapshot_card_id(GodotDictionary item)
	{
		if (item == null || !item.TryGetValue("id", out Variant id))
		{
			return new StringName("");
		}
		return id.VariantType == Variant.Type.StringName ? id.AsStringName() : new StringName(id.AsString());
	}

	/// <summary>
	/// 传送带：整体左移 + 按「当前张数」决定补卡间隔（原版 `Challenge::UpdateConveyorBelt`）
	/// </summary>
	public void _advance_conveyor(float delta)
	{
		for (int i = 0; i < conveyor_offsets.Count; i++)
		{
			conveyor_offsets[i] = Mathf.Max(conveyor_offsets[i] - CONVEYOR_SLIDE_SPEED * delta, 0.0f);
		}
		_conveyor_timer -= delta;
		if (_conveyor_timer > 0.0f)
		{
			return;
		}
		if (packets.Count < CONVEYOR_CAPACITY)
		{
			if (conveyor_spawn_gate == null || !conveyor_spawn_gate(this))
			{
				_append_conveyor_card(_pick_conveyor_card());
			}
		}
		_conveyor_timer = _conveyor_interval();
	}

	/// <summary>
	/// 下一张卡要等多久（原版按当前张数分档：≤4 张 4 秒，5~6 张 4.25，7~8 张 5，&gt;8 张 10）
	/// </summary>
	public float _conveyor_interval()
	{
		int count = packets.Count;
		float interval = 4.0f;
		if (count > 8)
		{
			interval = 10.0f;
		}
		else if (count > 6)
		{
			interval = 5.0f;
		}
		else if (count > 4)
		{
			interval = 4.25f;
		}
		return interval * Mathf.Max(conveyor_interval_scale, 0.01f);
	}

	/// <summary>
	/// 往传送带末尾加一张卡；新卡从右侧滑入
	/// </summary>
	public void _append_conveyor_card(CardDef card)
	{
		if (card == null || packets.Count >= CONVEYOR_CAPACITY)
		{
			return;
		}
		var packet = new SeedPacketState();
		if (!packet.setup(card))
		{
			return;
		}
		int index = packets.Count;
		float offset = CONVEYOR_START_X - CONVEYOR_OFFSET_STEP * index;
		if (index > 0)
		{
			offset = Mathf.Max(offset, conveyor_offsets[index - 1] + CONVEYOR_MIN_GAP);
		}
		packets.Add(packet);
		conveyor_offsets.Add(Mathf.Max(offset, 0.0f));
		last_conveyor_card = card.id;
		conveyor_version += 1;
	}

	/// <summary>
	/// 按权重抽一张传送带卡
	/// </summary>
	public CardDef _pick_conveyor_card()
	{
		if (conveyor_pool.Count == 0)
		{
			return null;
		}
		if (_conveyor_rng == null)
		{
			_conveyor_rng = new RandomNumberGenerator();
			_conveyor_rng.Randomize();
		}
		if (conveyor_weights.Count == 0)
		{
			return conveyor_pool[_conveyor_rng.RandiRange(0, conveyor_pool.Count - 1)];
		}
		int total = 0;
		foreach (GodotDictionary item in conveyor_weights)
		{
			total += Mathf.Max(_weight_for(item), 0);
		}
		if (total <= 0)
		{
			return conveyor_pool[_conveyor_rng.RandiRange(0, conveyor_pool.Count - 1)];
		}
		int roll = _conveyor_rng.RandiRange(0, total - 1);
		foreach (GodotDictionary item in conveyor_weights)
		{
			roll -= Mathf.Max(_weight_for(item), 0);
			if (roll >= 0)
			{
				continue;
			}
			StringName want = new StringName(item.TryGetValue("card", out Variant id_v) ? id_v.AsString() : "");
			foreach (CardDef card in conveyor_pool)
			{
				if (card.id == want)
				{
					return card;
				}
			}
			return conveyor_pool[0];
		}
		return conveyor_pool[conveyor_pool.Count - 1];
	}

	/// <summary>
	/// 一张卡的权重：先取表里的原值，再过关卡的 `conveyor_weight_rule`（5-10 按场面浮动）
	/// </summary>
	public int _weight_for(GodotDictionary item)
	{
		StringName card_id = new StringName(item.TryGetValue("card", out Variant id_v) ? id_v.AsString() : "");
		int weight = Mathf.Max(item.TryGetValue("weight", out Variant weight_v) ? weight_v.AsInt32() : 1, 0);
		if (_callable_valid(conveyor_weight_rule))
		{
			weight = Mathf.Max(conveyor_weight_rule.Call(card_id, weight, this, conveyor_context).AsInt32(), 0);
		}
		return weight;
	}

	/// <summary>
	/// 传送带上某张卡有几张（5-10 的权重规则用来判「花盆堆在带上」）
	/// </summary>
	public int count_conveyor_card(StringName card_id)
	{
		int count = 0;
		foreach (SeedPacketState packet in packets)
		{
			if (packet.card != null && packet.card.id == card_id)
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 设置阳光余额（掉落收集 / 存档恢复 / 调试）
	///
	/// 上限照原版 `AddSunMoney()`：9990。**下界不夹**：原版 `TakeSunMoney()` 允许
	/// `mSunMoney` 先透支成负数（可支配里有在途阳光），那颗阳光到账再补回来；
	/// 夹到 0 会让「余额 0 + 在途 25 时买 25 的卡」白赚 25。
	/// </summary>
	public void set_sun(int value)
	{
		int next = Mathf.Min(value, SUN_CAP);
		if (next == sun)
		{
			return;
		}
		sun = next;
		/* 可支配阳光变了：放行结论可能变，全部重问（下一次 UI 读时按新状态问一次） */
		_use_check_cache.Clear();
		EmitSignal(SignalName.sun_changed, sun);
	}

	/// <summary>
	/// 增加 / 减少阳光（负数就是扣；正数封顶 9990）
	/// </summary>
	public void add_sun(int amount)
	{
		set_sun(sun + amount);
	}

	/// <summary>
	/// 可支配阳光 = 余额 + 飞行途中的（原版 `CanTakeSunMoney()` 的口径）
	/// </summary>
	public int get_available_sun()
	{
		return sun + pending_sun;
	}

	/// <summary>
	/// 一颗阳光被点走、开始飞向卡槽：先记进「在途」
	/// </summary>
	public void add_pending_sun(int amount)
	{
		if (amount == 0)
		{
			return;
		}
		pending_sun = Mathf.Max(pending_sun + amount, 0);
		/* 可支配阳光变了（在途也算）：放行结论可能变 */
		_use_check_cache.Clear();
	}

	/// <summary>
	/// 一颗阳光飞到卡槽：从「在途」转进余额，并让刚够买的卡闪一下
	///
	/// 原版顺序：`Coin::Collect()` 先把这颗从 `CountSunBeingCollected()` 里拿掉、
	/// 再 `AddSunMoney()`，然后对每张卡算 `mSunMoney + CountSunBeingCollected() - aCost`，
	/// 落在 `[0, GetSunValue())` 的那几张调 `FlashIfReady()`（白闪粒子）。
	/// </summary>
	public void collect_sun(int amount)
	{
		int value = Mathf.Max(amount, 0);
		/* 到账前后「可支配总额」不变，所以收之前 = 现在 − 这一颗 */
		int before = sun + pending_sun - value;
		pending_sun = Mathf.Max(pending_sun - value, 0);
		set_sun(sun + value);
		Godot.Collections.Array<int> flashable = get_flash_ready_indices(Mathf.Max(before, 0), get_available_sun());
		if (flashable.Count > 0)
		{
			EmitSignal(SignalName.packets_now_affordable, flashable);
		}
	}

	/// <summary>
	/// 收一颗阳光时，哪几张卡「正好靠这一颗变得买得起」（原版 `aSunProfit &gt;= 0 &amp;&amp; &lt; GetSunValue()`）
	///
	/// 纯函数，方便测试：`before` = 收之前的可支配，`after` = 收之后的可支配。
	/// </summary>
	public Godot.Collections.Array<int> get_flash_ready_indices(int before, int after)
	{
		var indices = new Godot.Collections.Array<int>();
		if (is_conveyor)
		{
			return indices;
		}
		for (int i = 0; i < packets.Count; i++)
		{
			CardDef card = packets[i].card;
			if (card == null || !packets[i].is_ready())
			{
				continue;
			}
			/* 冷却 / 阳光已被模组放行的卡（调试「创造模式」）本来就当成能用，不参加这一闪 */
			if (is_use_ignored(i))
			{
				continue;
			}
			if (before < card.sun_cost && after >= card.sun_cost)
			{
				indices.Add(i);
			}
		}
		return indices;
	}

	/// <summary>
	/// 这张卡现在能不能点：冷却完 + 阳光够（或被模组放行，见 [method is_use_ignored]）
	/// </summary>
	public bool can_use(int index)
	{
		return get_reject_reason(index).Length == 0;
	}

	/// <summary>
	/// 不能点的原因（空串 = 能点）；给 UI 弹提示用
	///
	/// 「冷却中 / 阳光不足」这两条是**可放行**的：先算出来，再发 `card.use_check` 问模组
	/// （`ignored = true` 就当作能用）。放行只免「拦」——[method try_use] 里照常扣阳光、
	/// 照常进冷却，卡槽结构与卡片数据缺失这两条永远不放行。
	/// </summary>
	public string get_reject_reason(int index)
	{
		if (index < 0 || index >= packets.Count)
		{
			return "卡槽里没有这张卡";
		}
		SeedPacketState packet = packets[index];
		if (packet.card == null)
		{
			return "卡片数据缺失";
		}
		/* 传送带上的卡直接可用：没有冷却，也不看阳光（原版 `SeedPacket::CanPickUp` 的传送带分支） */
		if (is_conveyor)
		{
			return "";
		}
		/* 拉霸：卡面只是卷轴图案（原版 `SeedPacket::CanPickUp()` 的 `IsSlotMachineLevel()` 早退） */
		if (is_slot_machine)
		{
			return "拉霸关的卡不能直接种，要拉杆抽";
		}
		string reason = _get_use_limit_reason(packet);
		if (reason.Length == 0 || _ask_use_check(index, packet, reason))
		{
			return "";
		}
		return reason;
	}

	/// <summary>
	/// 冷却 / 阳光这两条「可以放行」的限制（原版 `!mActive` / `CanTakeSunMoney()`）
	/// </summary>
	public string _get_use_limit_reason(SeedPacketState packet)
	{
		if (!packet.is_ready())
		{
			return $"{packet.card.display_name} 还在冷却（还剩 {packet.cooldown_left:F1} 秒）";
		}
		if (get_available_sun() < packet.card.sun_cost)
		{
			return $"阳光不足：{packet.card.display_name} 需要 {packet.card.sun_cost}";
		}
		return "";
	}

	/// <summary>
	/// 这张卡的冷却 / 阳光是不是被模组放行了（`card.use_check` 的 `ignored`）
	///
	/// 本来就能用的卡不发事件（不会白问一句）；传送带卡没有这两条限制，同样直接 false。
	/// UI 用它决定卡面还压不压暗：放行时按「能点」画，冷却遮罩 / 灰化都不出。
	/// </summary>
	public bool is_use_ignored(int index)
	{
		if (index < 0 || index >= packets.Count)
		{
			return false;
		}
		SeedPacketState packet = packets[index];
		if (packet.card == null || is_conveyor)
		{
			return false;
		}
		string reason = _get_use_limit_reason(packet);
		if (reason.Length == 0)
		{
			return false;
		}
		return _ask_use_check(index, packet, reason);
	}

	/// <summary>
	/// 发 `card.use_check`：任一监听把 `ignored` 置 true 就算放行
	///
	/// 结果按「冷却中 / 可支配阳光」缓存：UI 每帧读 [method is_use_ignored] 也只会在状态变化时
	/// 真正问一次模组。没有监听者时直接返回 false（连 payload 都不构造）。
	/// </summary>
	public bool _ask_use_check(int index, SeedPacketState packet, string reason)
	{
		if (!CoreEvents.has_listeners(CoreEvents.CARD_USE_CHECK))
		{
			return false;
		}
		string sig = _use_check_signature(packet);
		if (_use_check_cache.TryGetValue(index, out Variant cached) && cached.VariantType == Variant.Type.Dictionary)
		{
			GodotDictionary cached_dict = cached.AsGodotDictionary();
			if (cached_dict.TryGetValue("sig", out Variant cached_sig) && cached_sig.AsString() == sig)
			{
				return cached_dict.TryGetValue("ignored", out Variant cached_ignored) && cached_ignored.AsBool();
			}
		}
		var check = new CardUseCheckPayload
		{
			index = index,
			card = packet.card,
			card_id = packet.card.id,
			reason = reason,
		};
		CoreEvents.emit_typed(CoreEvents.CARD_USE_CHECK, check);
		bool ignored = check.ignored;
		_use_check_cache[index] = new GodotDictionary
		{
			{ "sig", sig },
			{ "ignored", ignored },
		};
		return ignored;
	}

	/// <summary>
	/// 放行结论的缓存签名：冷却中按「卡 + 冷却」算，阳光不足按「卡 + 可支配」算
	///
	/// 冷却剩余秒数不进签名 —— 否则每帧都变、缓存全失效；冷却完 / 阳光变都会换签名。
	/// </summary>
	public string _use_check_signature(SeedPacketState packet)
	{
		if (!packet.is_ready())
		{
			return $"cooldown|{packet.card.id}";
		}
		return $"sun|{packet.card.id}|{get_available_sun()}";
	}

	/// <summary>
	/// 换掉第 [param index] 格的卡面（拉霸卷轴停稳后把卷轴面写回卡槽，供判定与提示读）
	/// </summary>
	public void set_card(int index, CardDef card)
	{
		if (index < 0 || index >= packets.Count || card == null)
		{
			return;
		}
		packets[index].card = card;
	}

	/// <summary>
	/// 点卡：没拿起就拿起，已拿起同一张就放下；点不动时返回 false（原因走 `get_reject_reason()`）
	/// </summary>
	public bool select(int index)
	{
		if (index == selected_index)
		{
			selected_index = -1;
			EmitSignal(SignalName.selection_changed, selected_index);
			return true;
		}
		if (!can_use(index))
		{
			return false;
		}
		selected_index = index;
		EmitSignal(SignalName.selection_changed, selected_index);
		return true;
	}

	/// <summary>
	/// 放下手里的卡
	/// </summary>
	public void clear_selection()
	{
		if (selected_index == -1)
		{
			return;
		}
		selected_index = -1;
		EmitSignal(SignalName.selection_changed, selected_index);
	}

	/// <summary>
	/// 把第 [param index] 张卡用掉：扣阳光 + 进入冷却；失败返回 false
	///
	/// 留给种植系统调用（草坪层点下格子的那一刻）。本任务卡槽只负责到「拿起」
	/// 与状态展示，不调本方法。
	/// 被模组放行（[method is_use_ignored]）的卡同样走这里：阳光照扣（可能透支成负数）、
	/// 冷却照走 —— 放行的是「拦截」，不是「消耗」。
	///
	/// [param sun_cost] &gt;= 0 时按这个值扣（`battle.plant_placing` 允许模组改费用）；
	/// 小于 0 用卡片自己的价格。
	/// </summary>
	public bool try_use(int index, int sun_cost = -1)
	{
		if (!can_use(index))
		{
			return false;
		}
		if (is_conveyor)
		{
			return _use_conveyor_card(index);
		}
		SeedPacketState packet = packets[index];
		int cost = sun_cost < 0 ? packet.card.sun_cost : sun_cost;
		/* 模组抬高费用后可能变得买不起；放行（创造模式）的卡仍按原口径允许透支 */
		if (cost > 0 && get_available_sun() < cost && !is_use_ignored(index))
		{
			return false;
		}
		/* 照原版 `TakeSunMoney()`：只看可支配够不够，直接扣 `sun`（可能短暂透支成负数，
		   那颗在途阳光到账时补回来） */
		set_sun(sun - cost);
		/* 坚不可摧：同一张卡可以连着种（原版这一关不记冷却，只有阳光在扣） */
		if (!no_cooldown)
		{
			var refresh = packet.card.refresh_seconds;
			if (cooldown_scale_selector != null)
			{
				var scale = cooldown_scale_selector(packet.card);
				if (scale > 1.0f)
				{
					refresh /= scale;
				}
			}
			packet.start_cooldown(refresh);
		}
		_use_check_cache.Remove(index);
		if (selected_index == index)
		{
			selected_index = -1;
			EmitSignal(SignalName.selection_changed, selected_index);
		}
		return true;
	}

	/// <summary>
	/// 「先放后扣」的唯一写法：扣得动就返回 true；扣不动就把刚放出来的那个实体撤掉再返回 false
	///
	/// 我是僵尸下僵尸卡（`BattleScreen.command_place_zombie` / `IzombieDirector.place_card`）这类
	/// 「实体先入树、卡后结算」的路共用。少了这一句回滚，就会留一只白嫖的僵尸。
	/// </summary>
	public bool try_use_or_undo(int index, Node spawned = null, int sun_cost = -1)
	{
		if (try_use(index, sun_cost))
		{
			return true;
		}
		if (spawned != null && GodotObject.IsInstanceValid(spawned))
		{
			spawned.QueueFree();
		}
		return false;
	}

	/// <summary>
	/// 传送带用掉一张：后面的卡前移一格（原版 `SeedBank::RemoveSeed`：
	/// 后一张的 `mOffsetX + 51` 补进当前格，视觉上只挪 1px）
	/// </summary>
	public bool _use_conveyor_card(int index)
	{
		packets.RemoveAt(index);
		conveyor_offsets.RemoveAt(index);
		for (int i = index; i < conveyor_offsets.Count; i++)
		{
			conveyor_offsets[i] += CONVEYOR_OFFSET_STEP;
		}
		if (selected_index == index)
		{
			selected_index = -1;
			EmitSignal(SignalName.selection_changed, selected_index);
		}
		else if (selected_index > index)
		{
			selected_index -= 1;
		}
		conveyor_version += 1;
		return true;
	}

	/// <summary>
	/// 第 [param index] 张卡在传送带上的屏幕 x（UI 每帧读；原版
	/// `GetSeedPacketPositionX(i) + mOffsetX`）
	/// </summary>
	public float get_conveyor_offset(int index)
	{
		if (index < 0 || index >= conveyor_offsets.Count)
		{
			return 0.0f;
		}
		return CONVEYOR_BASE_X + CONVEYOR_INDEX_GAP * index + conveyor_offsets[index];
	}

	public CardDef get_card(int index)
	{
		if (index < 0 || index >= packets.Count)
		{
			return null;
		}
		return packets[index].card;
	}

	/// <summary>
	/// 取第 [param index] 张卡的运行时状态（冷却 / 已购买这类关卡扩展要直接改它）
	/// </summary>
	public SeedPacketState get_packet(int index)
	{
		if (index < 0 || index >= packets.Count)
		{
			return null;
		}
		return packets[index];
	}

	public int get_count()
	{
		return packets.Count;
	}

	/// <summary>
	/// 卡槽「占多宽」：常规卡槽按当前卡片数，传送带按**容量**算。
	///
	/// 铲子位置 = 456 + 卡槽延长宽（原版 `Board::GetShovelButtonRect()` 用
	/// `mSeedBank-&gt;mNumPackets`，传送带这边是固定 10 格）。开局传送带上只有 1~2 张卡，
	/// 按 `get_count()` 算会把铲子摆到第 7 张卡的位置（1-5 实测与卡重叠）。
	/// </summary>
	public int get_slot_count()
	{
		return is_conveyor ? CONVEYOR_CAPACITY : packets.Count;
	}

	/// <summary>
	/// 对应 GDScript 的 `callable.is_valid()`：4.7 的 C# `Callable` 没有 `IsValid()`，
	/// 绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Delegate != null || callable.Target != null;
	}
}
