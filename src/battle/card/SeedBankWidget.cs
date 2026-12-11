using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 出战卡槽栏（原版 `SeedBank`）：左上角一条木条 + 卡槽里的种子包 + 阳光数。
///
/// 布局逐项照原版：
///   · 底图 `pak/images/SeedBank.png` 446x87，位置 (0,0)（挂在本控件里，由 `BattleHud`
///     绑在棋盘坐标左上角 —— 4:3 下正好是屏幕左上角，16:9 起跟着居中的草坪走，见 `模块/战斗.md`）；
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
	/// 点卡接不接：对战里鼠标归僵尸方时关掉（键盘种植自己管选中态，别让鼠标把卡抓到手上）
	/// </summary>
	private bool _clickable = true;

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
	/// 整排卡一起闪（打僵尸的 `TUTORIAL_WHACK_A_ZOMBIE_*`：原版 `SeedPacket::Draw()` 不分卡型）
	/// </summary>
	private bool _tutorial_flash_all = false;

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

	private TextureRect _background;
	private TextureRect _background_extension;
	private Label _sun_label;
	private Control _packet_layer;

	/// <summary>
	/// 装配：按 `bank` 里的卡片建卡槽
	/// </summary>
	/// <summary>
	/// 装配：按 `bank` 里的卡片建卡槽
	/// </summary>
	public void setup(SeedBank seed_bank)
	{
		_background = GetNode<TextureRect>("Bg");
		_background_extension = GetNode<TextureRect>("BgExtension");
		_sun_label = GetNode<Label>("SunLabel");
		_packet_layer = GetNode<Control>("PacketLayer");

		_clear_packets();
		bank = seed_bank;
		_bind_flash_signal(seed_bank);
		// 换一批卡（选卡写回）后旧的教程下标不再有效，由宿主需要时重新指
		_tutorial_flash_index = -1;
		if (bank != null && bank.is_conveyor)
		{
			_setup_conveyor();
			return;
		}
		// 拉霸：底板换 SunBank（78x87），三张固定卡不画成静态卡面 —— 卷轴 / 拉杆 / 机身
		// 由 `SlotMachineMode` 建成 `SlotMachineView` 挂在本栏上（见 `attach_slot_view()`）
		if (bank != null && bank.is_slot_machine)
		{
			_setup_slot_machine();
			return;
		}
		_clear_conveyor_ui();
		if (bank == null || bank.packets.Count == 0)
		{
			Log.Warn("SeedBankWidget：卡槽状态为空，本栏只画底板");
			return;
		}
		var count = bank.get_count();
		var extra = get_extra_width(count);
		Size = new Vector2(BANK_SIZE.X + extra, BANK_SIZE.Y);
		_background.Size = BANK_SIZE;
		_background_extension.Visible = false;
		if (extra > 0.0f)
		{
			_background_extension.Visible = true;
			_background_extension.Position = new Vector2(BANK_SIZE.X - RIGHT_EDGE_WIDTH, 0.0f);
			// 先换贴图再定尺寸：TextureRect 的 `ExpandMode = KeepSize` 下最小尺寸跟着
			// **当前**贴图走，场景里它还是 446 宽的底图，先写 Size 会被夹回 446 —— 整条
			// 卡槽栏就多出半截空木条（10 格时本该 599，实际画到 880）。换了 12px 窄条
			// 贴图后再写 Size 才是 `extra + 12`。
			_background_extension.Texture = _make_extension_texture(extra);
			_background_extension.Size = new Vector2(extra + RIGHT_EDGE_WIDTH, BANK_SIZE.Y);
		}
		for (var i = 0; i < count; i++)
		{
			var card = bank.get_card(i);
			var widget = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
			if (widget == null)
			{
				Log.Error($"SeedBankWidget：第 {i} 张卡的卡面场景建不起来");
				continue;
			}
			// 先入树再 setup：卡面脚本的 `@onready` 节点在入树后才拿到
			_packet_layer.AddChild(widget);
			widget.setup(i, card);
			widget.Position = new Vector2(get_packet_x(count, i), 8.0f);
			widget.clicked += _on_packet_clicked;
			_packets.Add(widget);
		}
		_refresh();
	}

	/// <summary>
	/// 传送带：藏掉木条 / 阳光数，换 ConveyorBelt 底板 + 滚动皮带，再按名单建卡
	/// </summary>
	public void _setup_conveyor()
	{
		_clear_conveyor_ui();
		_background.Visible = false;
		_background_extension.Visible = false;
		_sun_label.Visible = false;
		Size = new Vector2(CONVEYOR_WIDTH, BANK_SIZE.Y);
		_packet_layer.Size = Size;

		_conveyor_layer = new Control
		{
			Name = "ConveyorLayer",
			Size = Size,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		AddChild(_conveyor_layer);
		MoveChild(_conveyor_layer, 0);

		var backdrop = new TextureRect
		{
			Name = "Backdrop",
			Texture = AssetRegistry.get_texture(CONVEYOR_BACKDROP),
			Position = BELT_BACKDROP_POS,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		if (backdrop.Texture != null)
		{
			backdrop.Size = backdrop.Texture.GetSize();
		}
		_conveyor_layer.AddChild(backdrop);

		var belt = new TextureRect
		{
			Name = "Belt",
			Position = BELT_POS,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		var sheet = AssetRegistry.get_texture(CONVEYOR_BELT);
		if (sheet != null)
		{
			_belt_texture = new AtlasTexture
			{
				Atlas = sheet,
				Region = new Rect2(0.0f, 0.0f, BELT_FRAME_SIZE.X, BELT_FRAME_SIZE.Y),
			};
			belt.Texture = _belt_texture;
			belt.Size = BELT_FRAME_SIZE;
		}
		_conveyor_layer.AddChild(belt);
		_belt_time = 0.0f;

		// 卡面单独放一层裁掉右半边：原版在画卡之前 SetClipRect(90, 0, 501, ...)，
		// 还没滑到皮带上的新卡只露已进入区域的那条，不会整张悬在草坪上
		_conveyor_clip = new Control
		{
			Name = "ConveyorClip",
			Position = CONVEYOR_CLIP_POS,
			Size = CONVEYOR_CLIP_SIZE,
			ClipContents = true,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		AddChild(_conveyor_clip);

		_rebuild_conveyor_packets();
		_refresh();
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
		_clear_conveyor_ui();
		_background.Texture = AssetRegistry.get_texture(SUN_BANK_TEXTURE);
		_background.Size = SUN_BANK_SIZE;
		_background_extension.Visible = false;
		_packet_layer.Visible = false;
		_sun_label.Visible = true;
		// 整条仍按 446 占位：HUD 的铲子 / 菜单 / 卡槽点击区都按这条宽度算，拉霸关了铲子但别挪木牌
		Size = BANK_SIZE;
		_refresh();
	}

	/// <summary>
	/// 把拉霸视图挂到本栏上（`SlotMachineMode` 建好后调一次；同栏重复调只保留最新一层）
	/// </summary>
	public void attach_slot_view(Control view)
	{
		if (view == null)
		{
			return;
		}
		view.Name = "SlotMachineView";
		var old = GetNodeOrNull<Control>("SlotMachineView");
		if (old != null && old != view)
		{
			old.QueueFree();
		}
		if (view.GetParent() != this)
		{
			AddChild(view);
		}
		view.Position = Vector2.Zero;
	}

	/// <summary>
	/// 名单变了（抽到 / 用掉一张）就整排重建；传送带位置由每帧从 `SeedBank` 读取
	/// </summary>
	public void _rebuild_conveyor_packets()
	{
		_clear_packets();
		if (bank == null)
		{
			return;
		}
		for (var i = 0; i < bank.get_count(); i++)
		{
			var card = bank.get_card(i);
			var widget = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
			if (widget == null)
			{
				Log.Error($"SeedBankWidget：传送带第 {i} 张卡的卡面场景建不起来");
				continue;
			}
			_conveyor_clip.AddChild(widget);
			widget.setup(i, card);
			widget.set_conveyor_mode();
			widget.Position = new Vector2(bank.get_conveyor_offset(i) - CONVEYOR_CLIP_POS.X, 8.0f);
			widget.clicked += _on_packet_clicked;
			_packets.Add(widget);
		}
		_built_conveyor_version = bank.conveyor_version;
	}

	/// <summary>
	/// 每帧把卡面挪到传送带上的当前 x，并滚动皮带
	/// </summary>
	public void _process_conveyor(float delta)
	{
		if (_belt_texture != null)
		{
			_belt_time += delta;
			var frame = (int)(_belt_time / BELT_FRAME_TIME) % BELT_FRAME_COUNT;
			_belt_texture.Region = new Rect2(0.0f, BELT_FRAME_SIZE.Y * frame,
				BELT_FRAME_SIZE.X, BELT_FRAME_SIZE.Y);
		}
		if (bank == null)
		{
			return;
		}
		if (bank.conveyor_version != _built_conveyor_version)
		{
			_rebuild_conveyor_packets();
		}
		for (var i = 0; i < _packets.Count; i++)
		{
			if (i >= bank.get_count())
			{
				break;
			}
			var widget = _packets[i];
			if (widget != null)
			{
				widget.Position = new Vector2(bank.get_conveyor_offset(i) - CONVEYOR_CLIP_POS.X, widget.Position.Y);
			}
		}
	}

	public void _clear_conveyor_ui()
	{
		if (_conveyor_clip != null && IsInstanceValid(_conveyor_clip))
		{
			_conveyor_clip.QueueFree();
		}
		_conveyor_clip = null;
		if (_conveyor_layer != null && IsInstanceValid(_conveyor_layer))
		{
			_conveyor_layer.QueueFree();
		}
		_conveyor_layer = null;
		_belt_texture = null;
		_belt_time = 0.0f;
		_built_conveyor_version = -1;
		_background.Visible = true;
		_sun_label.Visible = true;
	}

	/// <summary>
	/// 选卡界面打开时：卡片由选卡界面自己画在卡槽位置上，这里先藏起来（底板 / 阳光数仍显示）
	/// </summary>
	public void set_packets_visible(bool value)
	{
		// 拉霸：卡面层永远藏（三根卷轴由 `SlotMachineView` 自己画），选卡模式切换也不许把它翻出来
		if (bank != null && bank.is_slot_machine)
		{
			value = false;
		}
		_packet_layer.Visible = value;
		if (_conveyor_clip != null && IsInstanceValid(_conveyor_clip))
		{
			_conveyor_clip.Visible = value;
		}
	}

	/// <summary>
	/// 只藏 / 只露某一张卡（僵尸迷阵：开局三张升级 + 刷新不出现，第一次配对后才露出来；
	/// 填坑卡要等第一个弹坑出现才露）。底板与阳光数不受影响。
	/// </summary>
	public void set_packet_visible(int index, bool value)
	{
		if (index < 0 || index >= _packets.Count)
		{
			return;
		}
		var widget = _packets[index];
		if (widget != null)
		{
			widget.Visible = value;
		}
	}

	/// <summary>
	/// 在卡面中央叠一张静态图（僵尸水族馆的「购买奖杯」）
	/// </summary>
	public void set_packet_center_icon(int index, string texture_path, Vector2 max_size)
	{
		if (index < 0 || index >= _packets.Count)
		{
			return;
		}
		var widget = _packets[index];
		if (widget != null)
		{
			widget.set_center_icon(texture_path, max_size);
		}
	}

	/// <summary>
	/// 把某一张卡整张换成自定义卡面（僵尸迷阵的「刷新盘面 / 填补弹坑」）
	/// </summary>
	public void set_packet_face(int index, string texture_path)
	{
		if (index < 0 || index >= _packets.Count)
		{
			return;
		}
		var widget = _packets[index];
		if (widget != null)
		{
			widget.set_custom_face(texture_path);
		}
	}

	/// <summary>
	/// 键盘选卡（默认数字 1~0）：走和点卡**完全相同**的一条路 ——
	/// 能拿就拿起（`SOUND_SEEDLIFT`）、再按一次放下（`FOLEY_DROP`）、不能用就蜂鸣 + 阳光数红闪。
	///
	/// 越界 / 卡槽还没建时静默忽略；「现在能不能选」由宿主把关（选卡界面 / 暂停 / 未放开操作）。
	/// </summary>
	public void activate_packet(int index)
	{
		if (bank == null || index < 0 || index >= _packets.Count)
		{
			return;
		}
		_on_packet_clicked(index);
	}

	/// <summary>
	/// 每帧只刷新显示：冷却由 `BattleManager` 统一推进（卡槽状态只有一个推进口）
	/// </summary>
	public override void _Process(double delta)
	{
		if (bank == null)
		{
			return;
		}
		_advance_clock((float)delta);
		if (bank.is_conveyor)
		{
			_process_conveyor((float)delta);
		}
		_refresh();
	}

	#region 教程闪烁（原版 `SeedPacket::Draw()` 的 PICK_UP 状态）

	/// <summary>
	/// 让某张卡按原版 `GetFlashingColor(mMainCounter, 75)` 闪（灰度 55..255 来回）；
	/// [param plant_id] 传空 = 全部不闪
	/// </summary>
	public void set_tutorial_flash(StringName plant_id)
	{
		_tutorial_flash_index = find_packet_index(plant_id);
	}

	/// <summary>
	/// 整排卡一起闪（打僵尸：攒到第一颗阳光后提示「随便点一张卡」）
	/// </summary>
	public void set_tutorial_flash_all(bool active)
	{
		_tutorial_flash_all = active;
	}

	/// <summary>
	/// 某张植物卡在屏幕上的矩形（教程箭头按它摆位）；卡槽里没有这张卡返回空矩形
	/// </summary>
	public Rect2 get_card_rect(StringName plant_id)
	{
		return get_packet_rect(find_packet_index(plant_id));
	}

	/// <summary>
	/// 卡槽里某个植物 id 的下标（-1 = 没有）
	/// </summary>
	public int find_packet_index(StringName plant_id)
	{
		if (bank == null || plant_id == "")
		{
			return -1;
		}
		for (var i = 0; i < bank.packets.Count; i++)
		{
			var card = bank.get_card(i);
			if (card != null && card.plant_id == plant_id)
			{
				return i;
			}
		}
		return -1;
	}

	/// <summary>
	/// 第 [param index] 张卡在屏幕上的矩形（箭头跟着卡槽栏滑入 / 滑出）
	/// </summary>
	public Rect2 get_packet_rect(int index)
	{
		if (index < 0 || index >= _packets.Count)
		{
			return new Rect2();
		}
		var widget = _packets[index];
		if (widget == null || !IsInstanceValid(widget))
		{
			return new Rect2();
		}
		return widget.GetGlobalRect();
	}

	#endregion

	/// <summary>
	/// 原版 `Board::GetSeedPacketPositionX()`
	/// </summary>
	public static float get_packet_x(int packet_count, int index)
	{
		if (packet_count <= 7)
		{
			return index * 59.0f + 85.0f;
		}
		if (packet_count == 8)
		{
			return index * 54.0f + 81.0f;
		}
		if (packet_count == 9)
		{
			return index * 52.0f + 80.0f;
		}
		return index * 51.0f + 79.0f;
	}

	/// <summary>
	/// 原版 `Board::GetSeedBankExtraWidth()`
	/// </summary>
	public static float get_extra_width(int packet_count)
	{
		if (packet_count <= 6)
		{
			return 0.0f;
		}
		if (packet_count == 7)
		{
			return 60.0f;
		}
		if (packet_count == 8)
		{
			return 76.0f;
		}
		if (packet_count == 9)
		{
			return 112.0f;
		}
		return 153.0f;
	}

	/// <summary>
	/// 右端复制段：源图从 `W - 12 - extra` 起取 `extra + 12` 宽（照原版再画一次，不是拉伸）
	/// </summary>
	public Texture2D _make_extension_texture(float extra)
	{
		var source = AssetRegistry.get_texture(BANK_TEXTURE);
		if (source == null)
		{
			return null;
		}
		return new AtlasTexture
		{
			Atlas = source,
			Region = new Rect2(BANK_SIZE.X - RIGHT_EDGE_WIDTH - extra, 0.0f,
				extra + RIGHT_EDGE_WIDTH, BANK_SIZE.Y),
		};
	}

	public void _refresh()
	{
		if (bank == null)
		{
			return;
		}
		var sun_text = bank.sun.ToString();
		if (_sun_label.Text != sun_text)
		{
			_sun_label.Text = sun_text;
		}
		_refresh_sun_alert();
		// 卡面灰不灰看「可支配」（含飞行途中的阳光），数字仍只显示到账的余额 ——
		// 原版 `Draw()` 判 `CanTakeSunMoney()`，`mSunMoney` 那条数字是另一处
		var available = bank.get_available_sun();
		for (var i = 0; i < _packets.Count; i++)
		{
			if (i >= bank.packets.Count)
			{
				break;
			}
			var widget = _packets[i];
			if (widget == null)
			{
				continue;
			}
			widget.set_tutorial_flash(_tutorial_flash_all || i == _tutorial_flash_index);
			// 冷却 / 阳光被模组放行（`card.use_check`）的卡照常亮度画：不压暗、不画冷却遮罩
			widget.refresh(bank.packets[i], available, i == bank.selected_index,
				_clock_seconds, bank.is_use_ignored(i));
		}
	}

	/// <summary>
	/// 点卡接不接（键盘种植时关掉鼠标抓卡；选中态由种植方自己写 `bank.selected_index`）
	/// </summary>
	public void set_clickable(bool value)
	{
		_clickable = value;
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
		if (bank == null || !_clickable)
		{
			return;
		}
		if (!bank.select(index))
		{
			_play_sfx(BUZZER_SOUND);
			var packet = index >= 0 && index < bank.packets.Count ? bank.packets[index] : null;
			var card = bank.get_card(index);
			if (packet != null && packet.is_ready() && card != null
				&& bank.get_available_sun() < card.sun_cost)
			{
				_start_out_of_money_blink();
			}
			EmitSignal(SignalName.packet_rejected, index, bank.get_reject_reason(index));
			return;
		}
		if (bank.selected_index == index)
		{
			_play_sfx(SEEDLIFT_SOUND);
			EmitSignal(SignalName.packet_selected, index, bank.get_card(index));
		}
		else
		{
			_play_sfx(DROP_SOUND);
			EmitSignal(SignalName.packet_deselected);
		}
	}

	/// <summary>
	/// 阳光不足：原版 `Board::mOutOfMoneyCounter = 70`，0.7 秒内阳光数按「0.2 秒一周期、前半红」闪
	/// </summary>
	public void _start_out_of_money_blink()
	{
		_out_of_money_seconds = OUT_OF_MONEY_SECONDS;
	}

	/// <summary>
	/// 拉霸拉不动时让阳光数红闪（与点卡点不动同一条 `mOutOfMoneyCounter`）
	/// </summary>
	public void flash_out_of_money()
	{
		_start_out_of_money_blink();
	}

	/// <summary>
	/// 订阅账本的「刚够买」信号：收一颗阳光把某几张卡送进可购买区间时，那几张白闪一下
	/// </summary>
	public void _bind_flash_signal(SeedBank seed_bank)
	{
		if (_flash_bank == seed_bank)
		{
			return;
		}
		if (_flash_bank != null)
		{
			_flash_bank.packets_now_affordable -= _on_packets_affordable;
		}
		_flash_bank = seed_bank;
		if (_flash_bank != null)
		{
			_flash_bank.packets_now_affordable += _on_packets_affordable;
		}
	}

	public void _on_packets_affordable(Godot.Collections.Array<int> indices)
	{
		foreach (var i in indices)
		{
			if (i < 0 || i >= _packets.Count)
			{
				continue;
			}
			var widget = _packets[i];
			if (widget != null && IsInstanceValid(widget))
			{
				widget.flash_ready();
			}
		}
	}

	/// <summary>
	/// 推进计时（秒）：`_clock_seconds` 给教程闪烁取相位，顺带倒计时阳光数红闪
	///（红闪到 0 时颜色由 `_refresh_sun_alert()` 收回黑色）
	/// </summary>
	public void _advance_clock(float delta)
	{
		_clock_seconds += delta;
		if (_out_of_money_seconds > 0.0f)
		{
			_out_of_money_seconds = Mathf.Max(_out_of_money_seconds - delta, 0.0f);
		}
	}

	/// <summary>
	/// 阳光数颜色：原版 `mOutOfMoneyCounter > 0 && mOutOfMoneyCounter % 20 < 10` → 红
	/// </summary>
	public void _refresh_sun_alert()
	{
		var alert = _out_of_money_seconds > 0.0f
			&& _out_of_money_seconds % OUT_OF_MONEY_BLINK_PERIOD < OUT_OF_MONEY_BLINK_RED;
		if (alert == _sun_alert)
		{
			return;
		}
		_sun_alert = alert;
		_sun_label.AddThemeColorOverride("font_color", alert ? SUN_ALERT_COLOR : SUN_NORMAL_COLOR);
	}

	public void _play_sfx(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	public void _clear_packets()
	{
		foreach (var widget in _packets)
		{
			if (IsInstanceValid(widget))
			{
				widget.QueueFree();
			}
		}
		_packets.Clear();
	}
}
