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
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:88");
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
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:118");
	}

	/// <summary>
	/// 传送带启停（原版开战才走；1-5 的铲子教学期间要停住皮带）
	/// </summary>
	public void set_conveyor_paused(bool paused)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:146");
	}

	/// <summary>
	/// 每帧推进全部卡的冷却（暂停 / 非战斗时由调用方决定要不要调）
	/// </summary>
	public void advance(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:151");
	}

	/// <summary>
	/// 传送带：整体左移 + 按「当前张数」决定补卡间隔（原版 `Challenge::UpdateConveyorBelt`）
	/// </summary>
	public void _advance_conveyor(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:166");
	}

	/// <summary>
	/// 下一张卡要等多久（原版按当前张数分档：≤4 张 4 秒，5~6 张 4.25，7~8 张 5，&gt;8 张 10）
	/// </summary>
	public float _conveyor_interval()
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:178");
	}

	/// <summary>
	/// 往传送带末尾加一张卡；新卡从右侧滑入
	/// </summary>
	public void _append_conveyor_card(CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:191");
	}

	/// <summary>
	/// 按权重抽一张传送带卡
	/// </summary>
	public CardDef _pick_conveyor_card()
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:208");
	}

	/// <summary>
	/// 一张卡的权重：先取表里的原值，再过关卡的 `conveyor_weight_rule`（5-10 按场面浮动）
	/// </summary>
	public int _weight_for(GodotDictionary item)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:231");
	}

	/// <summary>
	/// 传送带上某张卡有几张（5-10 的权重规则用来判「花盆堆在带上」）
	/// </summary>
	public int count_conveyor_card(StringName card_id)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:240");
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
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:253");
	}

	/// <summary>
	/// 增加 / 减少阳光（负数就是扣；正数封顶 9990）
	/// </summary>
	public void add_sun(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:264");
	}

	/// <summary>
	/// 可支配阳光 = 余额 + 飞行途中的（原版 `CanTakeSunMoney()` 的口径）
	/// </summary>
	public int get_available_sun()
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:269");
	}

	/// <summary>
	/// 一颗阳光被点走、开始飞向卡槽：先记进「在途」
	/// </summary>
	public void add_pending_sun(int amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:274");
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
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:287");
	}

	/// <summary>
	/// 收一颗阳光时，哪几张卡「正好靠这一颗变得买得起」（原版 `aSunProfit &gt;= 0 &amp;&amp; &lt; GetSunValue()`）
	///
	/// 纯函数，方便测试：`before` = 收之前的可支配，`after` = 收之后的可支配。
	/// </summary>
	public Godot.Collections.Array<int> get_flash_ready_indices(int before, int after)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:301");
	}

	/// <summary>
	/// 这张卡现在能不能点：冷却完 + 阳光够（或被模组放行，见 [method is_use_ignored]）
	/// </summary>
	public bool can_use(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:318");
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
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:327");
	}

	/// <summary>
	/// 冷却 / 阳光这两条「可以放行」的限制（原版 `!mActive` / `CanTakeSunMoney()`）
	/// </summary>
	public string _get_use_limit_reason(SeedPacketState packet)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:346");
	}

	/// <summary>
	/// 这张卡的冷却 / 阳光是不是被模组放行了（`card.use_check` 的 `ignored`）
	///
	/// 本来就能用的卡不发事件（不会白问一句）；传送带卡没有这两条限制，同样直接 false。
	/// UI 用它决定卡面还压不压暗：放行时按「能点」画，冷却遮罩 / 灰化都不出。
	/// </summary>
	public bool is_use_ignored(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:358");
	}

	/// <summary>
	/// 发 `card.use_check`：任一监听把 `ignored` 置 true 就算放行
	///
	/// 结果按「冷却中 / 可支配阳光」缓存：UI 每帧读 [method is_use_ignored] 也只会在状态变化时
	/// 真正问一次模组。没有监听者时直接返回 false（连 payload 都不构造）。
	/// </summary>
	public bool _ask_use_check(int index, SeedPacketState packet, string reason)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:374");
	}

	/// <summary>
	/// 放行结论的缓存签名：冷却中按「卡 + 冷却」算，阳光不足按「卡 + 可支配」算
	///
	/// 冷却剩余秒数不进签名 —— 否则每帧都变、缓存全失效；冷却完 / 阳光变都会换签名。
	/// </summary>
	public string _use_check_signature(SeedPacketState packet)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:396");
	}

	/// <summary>
	/// 换掉第 [param index] 格的卡面（拉霸卷轴停稳后把卷轴面写回卡槽，供判定与提示读）
	/// </summary>
	public void set_card(int index, CardDef card)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:403");
	}

	/// <summary>
	/// 点卡：没拿起就拿起，已拿起同一张就放下；点不动时返回 false（原因走 `get_reject_reason()`）
	/// </summary>
	public bool select(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:410");
	}

	/// <summary>
	/// 放下手里的卡
	/// </summary>
	public void clear_selection()
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:423");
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
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:439");
	}

	/// <summary>
	/// 传送带用掉一张：后面的卡前移一格（原版 `SeedBank::RemoveSeed`：
	/// 后一张的 `mOffsetX + 51` 补进当前格，视觉上只挪 1px）
	/// </summary>
	public bool _use_conveyor_card(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:462");
	}

	/// <summary>
	/// 第 [param index] 张卡在传送带上的屏幕 x（UI 每帧读；原版
	/// `GetSeedPacketPositionX(i) + mOffsetX`）
	/// </summary>
	public float get_conveyor_offset(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:478");
	}

	public CardDef get_card(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:484");
	}

	/// <summary>
	/// 取第 [param index] 张卡的运行时状态（冷却 / 已购买这类关卡扩展要直接改它）
	/// </summary>
	public SeedPacketState get_packet(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:491");
	}

	public int get_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:497");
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
		throw new NotImplementedException("TODO 移植 src/core/card/seed_bank.gd:506");
	}
}
