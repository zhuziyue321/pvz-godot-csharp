using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 出战卡槽栏（原版 `SeedBank`）：左上角一条木条 + 卡槽里的种子包 + 阳光数。
///
/// 布局逐项照原版：
///   · 底图 `pak/images/SeedBank.png` 446x87，位置 (0,0)（挂在本控件里，由战斗场景把本控件
///     对齐到底图左沿 —— 800x600 底图在 1066 视口里居中，左沿是 133，见 `模块/战斗.md`）；
///   · 卡片 y = 8，x 按 `Board::GetSeedPacketPositionX()`；
///   · 卡槽 &gt; 6 时底图右端延长（`Board::GetSeedBankExtraWidth()`），右端 12px 复制一段；
///   · 阳光数字画在底图左侧那叠白纸的中央（原版 (34,78) 居中）。
///
/// 本控件**只管表现与点击**：状态都在 `SeedBank` 里，点卡交给 `select()`，
/// 拿起的结果通过信号告诉战斗场景（种植还没接，见 `docs/模块/卡槽.md`）。
///
/// 点卡反馈照原版 `SeedPacket::MouseDown` / `Board::TakeSunMoney`：
///   · 拿起成功 → `SOUND_SEEDLIFT`；点不动 → `SOUND_BUZZER`，不出文字；
///   · 点不动的原因如果是**阳光不足** → 阳光数红闪 70 tick（`% 20 &lt; 10` 那几拍画 `Color(255,0,0)`）；
///   · 再点一次同一张（放下）→ `FOLEY_DROP`（= `SOUND_TAP2`）；
///   · 原版没有卡面抖动，冷却只压顶部遮罩、不可用只压整卡，见 `SeedPacketWidget`。
///
/// 移植自 `src/battle/card/seed_bank_ui.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SeedBankWidget : Control
{
	/// <summary>
	/// 拿起一张卡（index, card）
	/// </summary>
	[Signal]
	public delegate void packet_selectedEventHandler(int index, CardDef card);

	/// <summary>
	/// 放下手里的卡
	/// </summary>
	[Signal]
	public delegate void packet_deselectedEventHandler();

	/// <summary>
	/// 点了一张现在不能用的卡（原因已拼好）
	/// </summary>
	[Signal]
	public delegate void packet_rejectedEventHandler(int index, string reason);

	/// <summary>
	/// 卡槽底板原始尺寸（`IMAGE_SEEDBANK`）
	/// </summary>
	public static readonly Vector2 BANK_SIZE = new Vector2(446.0f, 87.0f);

	/// <summary>
	/// 底板贴图路径（卡槽 &gt; 6 时右端要复制一段）
	/// </summary>
	public const string BANK_TEXTURE = "res://pak/images/SeedBank.png";

	/// <summary>
	/// 拉霸关的底板 / 尺寸（原版 `IMAGE_SUNBANK`：78x87 的白纸片，只显示阳光数）
	/// </summary>
	public const string SUN_BANK_TEXTURE = "res://pak/images/SunBank.png";

	public static readonly Vector2 SUN_BANK_SIZE = new Vector2(78.0f, 87.0f);

	/// <summary>
	/// 原版右端复制段的宽度（`DrawImage(..., mWidth - 12, ...)`）
	/// </summary>
	public const float RIGHT_EDGE_WIDTH = 12.0f;

	/// <summary>
	/// 卡片场景（`AssetRegistry.instantiate`）
	/// </summary>
	public const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	/// <summary>
	/// 拿起卡的音效（原版 `SeedPacket::MouseDown` 成功时 `PlaySample(SOUND_SEEDLIFT)`）
	/// </summary>
	public const string SEEDLIFT_SOUND = "res://pak/sounds/seedlift.ogg";

	/// <summary>
	/// 点不动的蜂鸣（原版冷却中 / 阳光不足 / 种植条件不满足都 `PlaySample(SOUND_BUZZER)`）
	/// </summary>
	public const string BUZZER_SOUND = "res://pak/sounds/buzzer.ogg";

	/// <summary>
	/// 放下手里的卡（原版 `PlayFoley(FOLEY_DROP)`；`TodFoley.cpp` 把它映射到 `SOUND_TAP2` = tap2.ogg）
	/// </summary>
	public const string DROP_SOUND = "res://pak/sounds/tap2.ogg";

	/// <summary>
	/// 阳光不足时原版把 `Board::mOutOfMoneyCounter` 置 70 tick，让阳光数红闪（0.7 秒）
	/// </summary>
	public const float OUT_OF_MONEY_SECONDS = 0.7f;

	/// <summary>
	/// 红闪节拍：`mOutOfMoneyCounter % 20 &lt; 10` 画红，折成秒是「0.2 秒一周期、前半红」
	/// </summary>
	public const float OUT_OF_MONEY_BLINK_PERIOD = 0.2f;

	public const float OUT_OF_MONEY_BLINK_RED = 0.1f;

	/// <summary>
	/// 阳光数颜色：平时黑（原版 `Color(0,0,0)`）/ 不足时红（原版 `Color(255,0,0)`）
	/// </summary>
	public static readonly Color SUN_NORMAL_COLOR = new Color(0.0f, 0.0f, 0.0f, 1.0f);

	public static readonly Color SUN_ALERT_COLOR = new Color(1.0f, 0.0f, 0.0f, 1.0f);

	#region 传送带（原版 `SeedBank::DrawConveyorBelt`）

	/// <summary>
	/// 传送带整条宽度（原版 `IMAGE_SEEDBANK` 446 + extra 153）
	/// </summary>
	public const float CONVEYOR_WIDTH = 599.0f;

	/// <summary>
	/// 传送带底板 / 滚动皮带贴图
	/// </summary>
	public const string CONVEYOR_BACKDROP = "res://pak/images/ConveyorBelt_backdrop.png";

	public const string CONVEYOR_BELT = "res://pak/images/ConveyorBelt.png";

	/// <summary>
	/// 皮带单帧尺寸与帧数：原版 `IMAGE_CONVEYORBELT` 是 502x96、6 帧竖排
	/// （`DrawImageCel(..., mConveyorBeltCounter / 4 % 6)` → 每帧 502x16，0.04 秒换一帧）
	/// </summary>
	public static readonly Vector2 BELT_FRAME_SIZE = new Vector2(502.0f, 16.0f);

	public const int BELT_FRAME_COUNT = 6;

	public const float BELT_FRAME_TIME = 0.04f;

	/// <summary>
	/// 皮带贴图落点（原版 `DrawImage(IMAGE_CONVEYORBELT_backdrop, 83, 0)`、
	/// `DrawImageCel(IMAGE_CONVEYORBELT, 90, 63, ...)`）
	/// </summary>
	public static readonly Vector2 BELT_BACKDROP_POS = new Vector2(83.0f, 0.0f);

	public static readonly Vector2 BELT_POS = new Vector2(90.0f, 63.0f);

	/// <summary>
	/// 卡片裁剪区（原版 `SeedBank::Draw()`：画完底板 / 皮带后 `SetClipRect(90, 0, 501, BOARD_HEIGHT)`，
	/// 画完卡再 `ClearClipRect()`）。新卡从 x≈600 滑进来，不裁就会飘在右边草坪上。
	/// </summary>
	public static readonly Vector2 CONVEYOR_CLIP_POS = new Vector2(90.0f, 0.0f);

	public static readonly Vector2 CONVEYOR_CLIP_SIZE = new Vector2(501.0f, 87.0f);

	#endregion

	/// <summary>
	/// 本栏显示的逻辑状态
	/// </summary>
	public SeedBank bank = null;

	/// <summary>
	/// 已建好的卡片控件（下标 = 卡槽下标）
	/// </summary>
	private Godot.Collections.Array<SeedPacketWidget> _packets = new Godot.Collections.Array<SeedPacketWidget> {  };

	/// <summary>
	/// 阳光数红闪还剩多少秒（`Board::mOutOfMoneyCounter`）
	/// </summary>
	private float _out_of_money_seconds = 0.0f;

	/// <summary>
	/// 本栏自己的计时（秒）：教程闪烁的相位
	/// </summary>
	private float _clock_seconds = 0.0f;

	/// <summary>
	/// 教程正指着哪张卡（-1 = 没有）；那张卡按原版 `GetFlashingColor()` 刷灰度
	/// </summary>
	private int _tutorial_flash_index = -1;

	/// <summary>
	/// 阳光数当前是否画红（只在变化时改主题色覆盖）
	/// </summary>
	private bool _sun_alert = false;

	/// <summary>
	/// 传送带视觉层（底板 + 皮带）
	/// </summary>
	private Control _conveyor_layer = null;

	/// <summary>
	/// 传送带卡片裁剪层（`clip_contents`；卡面挂这里面，x 以裁剪区左沿为 0）
	/// </summary>
	private Control _conveyor_clip = null;

	/// <summary>
	/// 皮带图集（每帧只改 `region.y`，6 帧竖排）
	/// </summary>
	private AtlasTexture _belt_texture = null;

	private float _belt_time = 0.0f;

	/// <summary>
	/// 当前 UI 是按哪一版名单建的
	/// </summary>
	private int _built_conveyor_version = -1;

	/// <summary>
	/// 已经订阅过「刚够买」信号的账本（换卡组时是同一个 `SeedBank`，别重复连）
	/// </summary>
	private SeedBank _flash_bank = null;

	/// <summary>
	/// 装配：按 `bank` 里的卡片建卡槽
	/// </summary>
	public void setup(SeedBank seed_bank)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:107");
	}

	/// <summary>
	/// 传送带：藏掉木条 / 阳光数，换 ConveyorBelt 底板 + 滚动皮带，再按名单建卡
	/// </summary>
	public void _setup_conveyor()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:151");
	}

	/// <summary>
	/// 拉霸：只换底板，卡面 / 机身由 `SlotMachineView` 盖在上面画
	///
	/// 原版 `SeedBank::Draw()` 拉霸分支（`SeedPacket.cpp:1015`）：先画 `IMAGE_SUNBANK`（78x87），
	/// 再把三张卡按 `x = 247 + 59i` 摆好，最后把 `IMAGE_SLOT_MACHINE` 压上去。
	/// 本作把「卡 + 机身」整包交给 `SlotMachineView`，这里只负责底板与尺寸。
	/// </summary>
	public void _setup_slot_machine()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:208");
	}

	/// <summary>
	/// 把拉霸视图挂到本栏上（`SlotMachineMode` 建好后调一次；同栏重复调只保留最新一层）
	/// </summary>
	public void attach_slot_view(Control view)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:221");
	}

	/// <summary>
	/// 名单变了（抽到 / 用掉一张）就整排重建；传送带位置由每帧从 `SeedBank` 读取
	/// </summary>
	public void _rebuild_conveyor_packets()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:234");
	}

	/// <summary>
	/// 每帧把卡面挪到传送带上的当前 x，并滚动皮带
	/// </summary>
	public void _process_conveyor(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:254");
	}

	public void _clear_conveyor_ui()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:270");
	}

	/// <summary>
	/// 选卡界面打开时：卡片由选卡界面自己画在卡槽位置上，这里先藏起来（底板 / 阳光数仍显示）
	/// </summary>
	public void set_packets_visible(bool value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:285");
	}

	/// <summary>
	/// 只藏 / 只露某一张卡（僵尸迷阵：开局三张升级 + 刷新不出现，第一次配对后才露出来；
	/// 填坑卡要等第一个弹坑出现才露）。底板与阳光数不受影响。
	/// </summary>
	public void set_packet_visible(int index, bool value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:296");
	}

	/// <summary>
	/// 把某一张卡整张换成自定义卡面（僵尸迷阵的「刷新盘面 / 填补弹坑」）
	/// </summary>
	public void set_packet_face(int index, string texture_path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:305");
	}

	/// <summary>
	/// 键盘选卡（默认数字 1~0）：走和点卡**完全相同**的一条路 ——
	/// 能拿就拿起（`SOUND_SEEDLIFT`）、再按一次放下（`FOLEY_DROP`）、不能用就蜂鸣 + 阳光数红闪。
	///
	/// 越界 / 卡槽还没建时静默忽略；「现在能不能选」由宿主把关（选卡界面 / 暂停 / 未放开操作）。
	/// </summary>
	public void activate_packet(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:317");
	}

	/// <summary>
	/// 每帧只刷新显示：冷却由 `BattleManager` 统一推进（卡槽状态只有一个推进口）
	/// </summary>
	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:324");
	}

	#region 教程闪烁（原版 `SeedPacket::Draw()` 的 PICK_UP 状态）

	/// <summary>
	/// 让某张卡按原版 `GetFlashingColor(mMainCounter, 75)` 闪（灰度 55..255 来回）；
	/// [param plant_id] 传空 = 全部不闪
	/// </summary>
	public void set_tutorial_flash(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:336");
	}

	/// <summary>
	/// 某张植物卡在屏幕上的矩形（教程箭头按它摆位）；卡槽里没有这张卡返回空矩形
	/// </summary>
	public Rect2 get_card_rect(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:341");
	}

	/// <summary>
	/// 卡槽里某个植物 id 的下标（-1 = 没有）
	/// </summary>
	public int find_packet_index(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:346");
	}

	/// <summary>
	/// 第 [param index] 张卡在屏幕上的矩形（箭头跟着卡槽栏滑入 / 滑出）
	/// </summary>
	public Rect2 get_packet_rect(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:357");
	}

	#endregion

	/// <summary>
	/// 原版 `Board::GetSeedPacketPositionX()`
	/// </summary>
	public static float get_packet_x(int packet_count, int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:368");
	}

	/// <summary>
	/// 原版 `Board::GetSeedBankExtraWidth()`
	/// </summary>
	public static float get_extra_width(int packet_count)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:379");
	}

	/// <summary>
	/// 右端复制段：源图从 `W - 12 - extra` 起取 `extra + 12` 宽（照原版再画一次，不是拉伸）
	/// </summary>
	public Texture2D _make_extension_texture(float extra)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:392");
	}

	public void _refresh()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:403");
	}

	/// <summary>
	/// 点卡：能够就拿起（`SOUND_SEEDLIFT`），点不动就蜂鸣（`SOUND_BUZZER`），
	/// 阳光不足再让阳光数红闪；再点同一张 = 放下（`FOLEY_DROP`）。
	///
	/// 判定顺序照原版 `SeedPacket::MouseDown`：先看冷却（`!mActive`），再看钱
	/// （`CanTakeSunMoney`，这一支才置 `mOutOfMoneyCounter`），最后才是种植条件。
	/// </summary>
	public void _on_packet_clicked(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:427");
	}

	/// <summary>
	/// 阳光不足：原版 `Board::mOutOfMoneyCounter = 70`，0.7 秒内阳光数按「0.2 秒一周期、前半红」闪
	/// </summary>
	public void _start_out_of_money_blink()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:448");
	}

	/// <summary>
	/// 拉霸拉不动时让阳光数红闪（与点卡点不动同一条 `mOutOfMoneyCounter`）
	/// </summary>
	public void flash_out_of_money()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:453");
	}

	/// <summary>
	/// 订阅账本的「刚够买」信号：收一颗阳光把某几张卡送进可购买区间时，那几张白闪一下
	/// </summary>
	public void _bind_flash_signal(SeedBank seed_bank)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:458");
	}

	public void _on_packets_affordable(Godot.Collections.Array<int> indices)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:468");
	}

	/// <summary>
	/// 推进计时（秒）：`_clock_seconds` 给教程闪烁取相位，顺带倒计时阳光数红闪
	/// （红闪到 0 时颜色由 `_refresh_sun_alert()` 收回黑色）
	/// </summary>
	public void _advance_clock(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:479");
	}

	/// <summary>
	/// 阳光数颜色：原版 `mOutOfMoneyCounter &gt; 0 &amp;&amp; mOutOfMoneyCounter % 20 &lt; 10` → 红
	/// </summary>
	public void _refresh_sun_alert()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:486");
	}

	public void _play_sfx(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:495");
	}

	public void _clear_packets()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_bank_ui.gd:501");
	}
}
