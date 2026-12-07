using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 卡槽里的一张卡：种子包底板 + 植物卡面 + 价格 + 冷却遮罩。
///
/// 口径照原版 `../stabledecompile-master/Lawn/SeedPacket.cpp` 的 `SeedPacket::Draw` /
/// `DrawSeedPacket()`：
///   · 底板：普通卡是 `IMAGE_SEEDPACKET_LARGER`（100x140 的 2 倍图，缩一半画），
///     升级卡是 `seeds.png` 第 1 帧（原版的 `IMAGE_SEEDPACKETUPGRADE_LARGER` 本 pak 没有）；
///   · 卡面：原版是 `ReanimatorCache` 的**静态缓存图**（轨道由 `MakeCachedPlantFrame()` 逐植物挑，
///     默认 `anim_idle`、土豆地雷 `anim_armed`；豌豆系再叠一层 `anim_head_idle` 的首帧），
///     这里把 R2GA 场景播到 `CardDef.thumbnail_animation` 第 0 帧后**定格**，不播动画；
///   · 卡面缩放 / 落点：照原版 `DrawSeedPacket()` 的 switch 表（默认 0.5、偏移 (5,9)）；
///   · 价格数字：右沿 `x = 32`、基线 `y = 64`（原版 `aTextOffsetX = 32 - StringWidth`、
///     `aTextOffsetY = ascent + 54` 是**基线**，`Pico129.txt` 的 `LayerSetAscent Main 10` →
///     基线 64，字框 54~66；本场景 `CostLabel` 顶对齐 + 13 号字（ascent 12）→ `offset_top = 52`）；
///   · 冷却：`DrawSeedPacket()` 的 `thePercentDark &gt; 0` 一支会给**整卡**先上 128（×0.5），
///     再把顶部 `round(68 * 剩余比例) + 2` 高那一条重画成 colorize(64)（×0.25）。
///     这里用「整卡 modulate ×0.5 + 顶部黑 50% 遮罩」等价实现（0.5 × 0.5 = 0.25）；
///   · 拿在手上：原版 `SeedPacket::MouseDown` 成功那拍 `Deactivate()`（`mActive = false`、
///     `mRefreshTime = 0`），`Draw()` 算出 `aPercentDark = 1.0` → 顶条盖满整卡，净 ×0.25；
///   · 用不起（阳光不足）：整卡按原版 grayness 128 压暗（×0.5）；与冷却中整卡亮度**一样**，
///     差别只在冷却多一条顶部更暗的条。判据里带 `aDrawCost` —— 传送带 / 老虎机不画价格，
///     整条压暗也就不生效；
///   · 刚能点：原版 `SeedPacket::FlashIfReady()` 贴一张 `IMAGE_SEEDPACKETFLASH` 白闪（`SeedPacketFlash.png`），
///     判据是 `CanPickUp()`（冷却完 + 阳光够），见 `flash_ready()`；
///   · 选卡界面里「已被选走」的格子：留一张整卡压暗的暗版卡（原版 grayness 55，见 `set_ghost_mode()`）。
///
/// 卡面底板 / 卡面植物都在 `clip_contents` 里，超出卡片的部分会被裁掉（原版靠 ClipRect）。
///
/// 移植自 `src/battle/card/seed_packet_ui.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SeedPacketWidget : Control
{
	/// <summary>
	/// 点这张卡（不管能不能用，交给卡槽栏判）
	/// </summary>
	[Signal]
	public delegate void clickedEventHandler(int index);

	/// <summary>
	/// 原版卡片尺寸（`SEED_PACKET_WIDTH` / `SEED_PACKET_HEIGHT`）
	/// </summary>
	public static readonly Vector2 CARD_SIZE = new Vector2(50.0f, 70.0f);

	/// <summary>
	/// 普通 / 升级卡底板图集（9 帧 × 50x70）
	/// </summary>
	public const string SEEDS_TEXTURE = "res://pak/images/seeds.png";

	/// <summary>
	/// 普通卡底板 2 倍图（`IMAGE_SEEDPACKET_LARGER`，100x140，原版按 0.5 缩放画）
	/// </summary>
	public const string LARGER_TEXTURE = "res://pak/images/SeedPacket_Larger.png";

	/// <summary>
	/// `CardDef.get_packet_style()` 的取值（= `seeds.png` 的帧号）
	/// </summary>
	public const int PACKET_STYLE_UPGRADE = 1;

	public const int PACKET_STYLE_NORMAL = 2;

	/// <summary>
	/// 原版冷却遮罩覆盖卡面顶部的高度（`68 * percentDark`，再 +2）
	/// </summary>
	public const float MASK_HEIGHT = 68.0f;

	/// <summary>
	/// 冷却遮罩：原版是 colorize(64) 的暗版卡面，等价于 75% 黑（保留下层色彩 ×0.25）
	/// </summary>
	public static readonly Color COOLDOWN_TINT = new Color(0.0f, 0.0f, 0.0f, 0.75f);

	/// <summary>
	/// 用不起时整卡压暗（原版 `aGrayness = 128`，128/255 ≈ 0.5）
	/// </summary>
	public static readonly Color DISABLED_TINT = new Color(0.5f, 0.5f, 0.5f, 1.0f);

	/// <summary>
	/// 选卡里「已经选走」留在格子的暗版卡：原版 `DrawSeedPacket(..., theGrayness = 55, ...)`，
	/// 55/255 ≈ 0.216，整卡（底板 + 卡面 + 价格）一起压暗
	/// </summary>
	public static readonly Color GHOST_TINT = new Color(0.2157f, 0.2157f, 0.2157f, 1.0f);

	/// <summary>
	/// 教程闪烁一轮的秒数（原版 `GetFlashingColor(mMainCounter, 75)`，75 tick = 0.75 秒）
	/// </summary>
	public const float TUTORIAL_FLASH_SECONDS = 0.75f;

	/// <summary>
	/// 「刚能点」白闪贴图：原版 `FlashIfReady()` 的 `PARTICLE_SEED_PACKET_FLASH` 用的就是
	/// `IMAGE_SEEDPACKETFLASH`（`pak/particles/SeedPacketFlash.png`，50x70，与卡面同尺寸）
	/// </summary>
	public const string FLASH_TEXTURE = "res://pak/particles/SeedPacketFlash.png";

	/// <summary>
	/// 白闪淡出时长：原版粒子 `ParticleDuration 25`、`ParticleAlpha 0 1,40 0`
	/// （轨道时间是百分比 ×0.01，40 即寿命的 40%）→ 25 × 0.4 = 10 tick = 0.1 秒
	/// </summary>
	public const float READY_FLASH_SECONDS = 0.1f;

	/// <summary>
	/// 卡面植物默认缩放 / 落点（原版 `aScale = 0.5`、`aOffsetX = 5`、`aOffsetY = 8 + 1`）
	/// </summary>
	public const float THUMBNAIL_DEFAULT_SCALE = 0.5f;

	public static readonly Vector2 THUMBNAIL_DEFAULT_OFFSET = new Vector2(5.0f, 9.0f);

	/// <summary>
	/// 卡面植物的缩放 / 落点表：原版 `DrawSeedPacket()` 的 `switch (aSeedType)`
	///
	/// 键 = 植物 id 去掉命名空间（`pvz:tall_nut` → `tall_nut`）；值 = [缩放, 像素偏移]。
	/// 偏移已经是原版 `aOffsetY + 1` 之后的值，坐标原点 = 植物动画的 (0,0)（R2GA 场景根）。
	/// 表里没有的植物按默认值（0.5 / (5,9)）——原版同样只有这些特例。
	///
	/// 例外：原版 `MakeCachedPlantFrame()` 还会对个别植物再叠一层「缓存画布」（120x120 画布、
	/// 额外的缩放与内缩）。只有土豆地雷现在画的是缓存里那条姿势（`card_pose = armed`），
	/// 所以这一格是两层合成出来的值，不是 switch 表的原数，别照表回填。
	/// </summary>
	public static readonly GodotDictionary THUMBNAIL_TABLE = new GodotDictionary
	{
		{ (Variant)"tall_nut", (Variant)new GodotArray { (Variant)0.3f, (Variant)new Vector2(12.0f, 23.0f) } },
		{ (Variant)"coffee_bean", (Variant)new GodotArray { (Variant)0.55f, (Variant)new Vector2(0.0f, 10.0f) } },
		{ (Variant)"cob_cannon", (Variant)new GodotArray { (Variant)0.26f, (Variant)new Vector2(6.5f, 24.0f) } },
		{ (Variant)"cactus", (Variant)new GodotArray { (Variant)0.5f, (Variant)new Vector2(9.0f, 14.0f) } },
		{ (Variant)"potato_mine", (Variant)new GodotArray { (Variant)0.34f, (Variant)new Vector2(12.8f, 17.8f) } },
		{ (Variant)"giant_wall_nut", (Variant)new GodotArray { (Variant)0.375f, (Variant)new Vector2(52.0f, 59.0f) } },
		{ (Variant)"magnet_shroom", (Variant)new GodotArray { (Variant)0.5f, (Variant)new Vector2(5.0f, 13.0f) } },
		{ (Variant)"pumpkin", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"chomper", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"hypno_shroom", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"spike_rock", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"fume_shroom", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"doom_shroom", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"squash", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"spikeweed", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"plantern", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"torchwood", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"tangle_kelp", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 13.0f) } },
		{ (Variant)"twin_sunflower", (Variant)new GodotArray { (Variant)0.45f, (Variant)new Vector2(7.0f, 15.0f) } },
		{ (Variant)"gloom_shroom", (Variant)new GodotArray { (Variant)0.45f, (Variant)new Vector2(7.0f, 15.0f) } },
		{ (Variant)"cattail", (Variant)new GodotArray { (Variant)0.45f, (Variant)new Vector2(8.0f, 14.0f) } },
		{ (Variant)"umbrella_leaf", (Variant)new GodotArray { (Variant)0.5f, (Variant)new Vector2(5.0f, 11.0f) } },
		{ (Variant)"kernel_pult", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(13.0f, 15.0f) } },
		{ (Variant)"cabbage_pult", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(15.0f, 15.0f) } },
		{ (Variant)"melon_pult", (Variant)new GodotArray { (Variant)0.35f, (Variant)new Vector2(18.0f, 20.0f) } },
		{ (Variant)"winter_melon", (Variant)new GodotArray { (Variant)0.35f, (Variant)new Vector2(18.0f, 20.0f) } },
		{ (Variant)"grave_buster", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(10.0f, 16.0f) } },
		{ (Variant)"split_pea", (Variant)new GodotArray { (Variant)0.45f, (Variant)new Vector2(12.0f, 13.0f) } },
		{ (Variant)"blover", (Variant)new GodotArray { (Variant)0.4f, (Variant)new Vector2(8.0f, 18.0f) } },
		{ (Variant)"starfruit", (Variant)new GodotArray { (Variant)0.5f, (Variant)new Vector2(6.0f, 9.0f) } },
		{ (Variant)"threepeater", (Variant)new GodotArray { (Variant)0.5f, (Variant)new Vector2(5.0f, 11.0f) } },
		{ (Variant)"gatling_pea", (Variant)new GodotArray { (Variant)0.5f, (Variant)new Vector2(2.0f, 9.0f) } },
		{ (Variant)"imitater", (Variant)new GodotArray { (Variant)0.5f, (Variant)new Vector2(5.0f, 11.0f) } },
	};

	/// <summary>
	/// 卡槽下标（`SeedBank.packets` 的下标）
	/// </summary>
	public int index = -1;

	/// <summary>
	/// 本卡的定义
	/// </summary>
	public CardDef card = null;

	/// <summary>
	/// 教程是否正指着这张卡：原版 `SeedPacket::Draw()` 在 `TUTORIAL_LEVEL_1_PICK_UP_PEASHOOTER` /
	/// `TUTORIAL_LEVEL_2_PICK_UP_SUNFLOWER` 状态下把整卡灰度刷成 `GetFlashingColor(mMainCounter, 75)`
	/// （55..255 之间来回闪）；**状态本身要求 `CanPickUp()`**，冷却中 / 阳光不够时原版停在
	/// `REFRESH_*` 状态、不闪，见 [method refresh]。
	/// </summary>
	private bool _tutorial_flash = false;

	/// <summary>
	/// 上一帧这张卡是不是「能点」（原版 `SeedPacket::CanPickUp()`：冷却完 + 阳光够），
	/// 用来抓 `FlashIfReady()` 的上升沿
	/// </summary>
	private bool _pickable = false;

	/// <summary>
	/// 传送带上的卡（原版 `HasConveyorBeltSeedBank()`）：`Draw()` 里 `aDrawCost = false`，
	/// 于是「阳光不够就压暗」那一支整条不生效，卡面永远是正常亮度
	/// </summary>
	private bool _conveyor = false;

	/// <summary>
	/// 拉霸奖面：0 = 不是奖面，5 = 阳光，6 = 钻石（`seeds.png` 的帧号）
	/// </summary>
	private int _slot_prize_style = 0;

	private PlantAnimator _animator = null;

	/// <summary>
	/// 僵尸卡的卡面动画（我是僵尸）
	/// </summary>
	private ZombieAnimator _zombie_animator = null;

	/// <summary>
	/// 白闪层：`IMAGE_SEEDPACKETFLASH` 贴图（原版 `FlashIfReady()` 的粒子）
	/// </summary>
	private TextureRect _flash_overlay = null;

	private Tween _flash_tween = null;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:146");
	}

	/// <summary>
	/// 装配一张卡：底板帧、价格、卡面
	///
	/// [param defer_thumbnail] = true 时先不建卡面植物（选卡界面一次开几十张卡，
	/// 只给真正落在可视区里的那些建），之后由 [method ensure_thumbnail] 补上。
	/// </summary>
	public bool setup(int packet_index, CardDef def, bool defer_thumbnail = false)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:164");
	}

	/// <summary>
	/// 补建卡面植物（延迟装配用；已经建过就什么也不做）
	/// </summary>
	public void ensure_thumbnail()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:178");
	}

	/// <summary>
	/// 换一张卡定义重画（模仿者在选卡界面定下模仿对象后，把卡面换成对方的灰版）
	///
	/// 旧的卡面植物拆掉重建：底板帧 / 价格 / 卡面一起换，选卡界面的那张卡也就地变了。
	/// </summary>
	public bool apply_card(CardDef def)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:190");
	}

	/// <summary>
	/// 选卡界面用：静态展示，不显示冷却遮罩 / 阳光不足压暗（选卡时还没有阳光账本）
	///
	/// 卡槽栏的卡每帧走 [method refresh]；选卡界面的卡只调一次本方法，之后不再刷新。
	/// </summary>
	public void set_chooser_mode()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:210");
	}

	/// <summary>
	/// 整张自定义卡面（僵尸迷阵的「刷新盘面 / 填补弹坑」：卡图本身已含卡框，价格照旧叠在上面）
	/// </summary>
	public void set_custom_face(string texture_path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:218");
	}

	/// <summary>
	/// 传送带上的卡：原版 `SeedPacket::Draw()` 的传送带分支 `aDrawCost = false` —— 不画价格，
	/// 也就不走 `CanTakeSunMoney()` 那条整卡压暗；`CanPickUp()` 同样不看钱。
	/// </summary>
	public void set_conveyor_mode()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:242");
	}

	/// <summary>
	/// 老虎机（拉霸）的卷轴面：不画价格、不画冷却，点击穿透（卡面由 `SlotMachineMode` 驱动）
	///
	/// 原版 `SeedPacket::Draw()` 的拉霸分支：`aDrawCost = false`，画卡时 `theGrayness = 128`
	/// （旋转中整面压暗，停稳后才恢复原色；压暗由 `SlotReel` 每帧给 `modulate`）。
	/// </summary>
	public void set_slot_face_mode()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:256");
	}

	/// <summary>
	/// 把这张卡换成老虎机的「阳光 / 钻石」奖面（原版 `SEED_SLOT_MACHINE_SUN` / `_DIAMOND`）
	///
	/// 两种奖面没有植物卡面：底板直接取 `seeds.png` 的第 5 / 6 帧（原版
	/// `DrawSeedPacket()` 里 `aPacketBackground = 5 / 6` 那两支），价格与冷却都不画。
	/// </summary>
	public void setup_slot_prize(int style)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:271");
	}

	/// <summary>
	/// 选卡界面用：留在候选格里的暗版卡（原版 `DrawSeedPacket(..., theGrayness = 55, theDrawCost = true)`）。
	/// 只当背景板用：整卡压暗，点击穿过（原版这张不是可点控件，选中 / 退回都判 `mChosenSeeds` 的状态）。
	/// </summary>
	public void set_ghost_mode()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:286");
	}

	/// <summary>
	/// 底板贴图：普通卡返回 2 倍图（`TextureRect` 会把它拉到 50x70，等于原版 0.5 缩放）；
	/// 升级卡的 2 倍图本 pak 没有，退回 `seeds.png` 第 1 帧（同样是 50x70）
	/// </summary>
	public Texture2D _make_packet_texture(int style)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:294");
	}

	/// <summary>
	/// 教程指着这张卡时打开 / 关掉闪烁：真正闪不闪由 [method refresh] 按「这张卡现在能不能点」
	/// （原版 `CanPickUp()`）判 —— 冷却中 / 阳光不够时原版停在 `REFRESH_*` 状态，不闪
	/// </summary>
	public void set_tutorial_flash(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:311");
	}

	/// <summary>
	/// 每帧刷新：冷却遮罩高度 / 阳光不足灰化 / 拿在手上时的整卡压暗 / 教程闪烁
	///
	/// [param available_sun] = 可支配阳光（余额 + 飞行途中的，原版 `CanTakeSunMoney()` 的口径）；
	/// [param clock_seconds] 本栏自己的计时（秒），只给教程闪烁取相位用（`GetFlashingColor(..., 75)`）；
	/// [param ignore_limits] = true 时这张卡的冷却 / 阳光已被模组放行（`card.use_check`，调试页
	/// 「创造模式」就是这条）：卡面按「能点」画 —— 不画冷却遮罩、不压暗，底下的冷却照常走、
	/// 阳光照常扣。拿在手上（[param selected]）那层整卡暗版属于原版 `Deactivate()`，照旧保留。
	/// </summary>
	public void refresh(SeedPacketState packet, int available_sun, bool selected, float clock_seconds = 0.0f, bool ignore_limits = false)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:322");
	}

	/// <summary>
	/// 清掉卡面植物（奖面 / 切卡时用）
	/// </summary>
	public void _clear_thumbnail()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:374");
	}

	/// <summary>
	/// 卡面动画的根（测试 / 探针用）
	/// </summary>
	public PlantAnimator get_thumbnail()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:384");
	}

	/// <summary>
	/// 拉霸奖面帧号（0 = 植物面，5 = 阳光，6 = 钻石；调试 / 判定用）
	/// </summary>
	public int get_slot_prize_style()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:389");
	}

	/// <summary>
	/// 僵尸卡的卡面动画根（我是僵尸；测试 / 探针用）
	/// </summary>
	public ZombieAnimator get_zombie_thumbnail()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:394");
	}

	/// <summary>
	/// 卡面缩放 / 落点：原版按植物查表（返回值只读：`[缩放, 像素偏移]`）
	/// </summary>
	public static GodotArray get_thumbnail_transform(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:399");
	}

	public void _spawn_thumbnail(CardDef def)
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:406");
	}

	/// <summary>
	/// 原版 `SeedPacket::FlashIfReady()`：卡刚变成「能点」时贴一张白闪
	///
	/// 原版是 `PARTICLE_SEED_PACKET_FLASH` 粒子（`SeedPacketFlash.xml` 只有一个发射器：
	/// `Image = IMAGE_SEEDPACKETFLASH`、`EmitterOffset (25,35)`、`ParticleDuration 25`、
	/// `ParticleAlpha 0 1,40 0`）。本工程没有粒子系统，用同一张 `SeedPacketFlash.png`
	/// 原尺寸盖在卡面上、按原版 alpha 轨道淡出（0.1 秒）。
	/// </summary>
	public void flash_ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:452");
	}

	public void _hide_flash()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:464");
	}

	public void _on_button_pressed()
	{
		throw new NotImplementedException("TODO 移植 src/battle/card/seed_packet_ui.gd:469");
	}
}
