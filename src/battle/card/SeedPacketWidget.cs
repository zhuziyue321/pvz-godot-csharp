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
///     默认 `anim_idle`、土豆地雷 `anim_armed`；豌豆系再叠一层 `anim_head_idle` 的首帧，
///     双向射手还要叠后脑 `anim_splitpea_idle`、三线射手叠 `anim_head_idle1/3/2`），
///     这里把 R2GA 场景播到 `CardDef.thumbnail_animation` 第 0 帧后**定格**，不播动画；
///     缺头的那几种（没有 `anim_full_idle` 的机枪 / 双向 / 三线）由
///     `PlantAnimator.play_static()` 按同一份叠画表补层，见 `PlantAnimator.get_static_face_suffixes()`；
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
	/// 右键点这张卡（原版选卡界面 `theClickCount == -1` → `DoAlmanacDialog(aSeedType)`）
	/// </summary>
	[Signal]
	public delegate void alt_clickedEventHandler(int index);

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
	/// 僵尸卡底板（原版 `IMAGE_ZOMBIE_SEEDPACKET` = `seedpacket_Zombie.png`，50x70 原尺寸）：
	/// 紫框 + 墓地背景 + 右下角一颗脑子。原版 `DrawSeedPacket()` 里凡 `theIsZombieSeed` 一张卡
	/// （对战僵尸方、我是僵尸）都用它替掉 `seeds.png` 的植物面。PC 的 `pak/` 里没有这张，
	/// 只有电视版素材；贴图归 `mods/pvp`，由模组在 `on_load()` 登记，空串则退回普通卡面。
	/// </summary>
	public static string ZombiePacketTexture = "";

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
	/// 烘焙好的卡面贴图目录：50x70 透明底、植物 / 僵尸已按
	/// `THUMBNAIL_TABLE` / 僵尸缓存画布摆好位置，运行时直接贴图，不再实例化动画器。
	///
	/// 由 `powershell -ExecutionPolicy Bypass -File tools/bake_card_faces.ps1` 生成
	/// （探针 `test/CardFaceBakeProbe.cs` 逐卡离屏渲染），目录在 `assets/image/` 下，
	/// 启动时被「图片总表」阶段一并读进 `AssetRegistry`，选卡 / 卡槽 / 图鉴只用缓存里的贴图。
	/// 缺图（模组新加植物、没重跑烘焙）自动回落动画器，行为与以前一致。
	/// </summary>
	public const string BAKED_FACE_DIR = "res://assets/image/card_faces";

	/// <summary>
	/// 僵尸卡面缓存画布里的锚点（原版 `ReanimatorCache::MakeCachedZombieFrame()` 把 reanim 画在
	/// 256x256 画布的 `(40,40)`；巨人系 `aPosY = 60`、冰车 `aPosX = 140`，那一档记在
	/// `CardDef.zombie_thumbnail_canvas` 里）
	/// </summary>
	public const float ZOMBIE_CANVAS_PAD = 40.0f;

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
	/// 悬停提示里额外那行红字警告（原版 `ToolTip` 的 `[CRAZY_DAVE_WANTS]` / `[NOT_ENOUGH_SUN]`）：
	/// 空串 = 不显示。对战选卡用它标「开局固定卡」
	/// </summary>
	public string tooltip_warning = "";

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
	/// 烘焙卡面的贴图节点（有烘焙图时用它顶替动画器，见 [constant BAKED_FACE_DIR]）
	/// </summary>
	private TextureRect _baked_face = null;

	/// <summary>
	/// 卡面在等动画场景读进来（见 [method ensure_thumbnail]）：挂起期间每帧问一次缓存
	/// </summary>
	private bool _thumbnail_pending = false;

	/// <summary>挂起开始时刻（毫秒），超时后退回同步读</summary>
	private ulong _thumbnail_pending_since = 0;

	/// <summary>
	/// 卡面最多挂起多久（毫秒）
	///
	/// 正常情况 `AssetWarmup` 一两秒内就把植物场景读进来（卡面要的那一刻会自己排进队列）；
	/// 超过这个点还没到（读失败）才同步读 —— 宁可卡一下也不留一张没有植物的空卡。
	/// 别调太小：读一份植物场景本身就要 200~700 ms，超时退同步读等于白挂起。
	/// </summary>
	private const ulong THUMBNAIL_PENDING_TIMEOUT_MS = 8000;

	/// <summary>
	/// 僵尸卡的卡面动画（我是僵尸）
	/// </summary>
	private ZombieAnimator _zombie_animator = null;

	/// <summary>
	/// 白闪层：`IMAGE_SEEDPACKETFLASH` 贴图（原版 `FlashIfReady()` 的粒子）
	/// </summary>
	private TextureRect _flash_overlay = null;

	private Tween _flash_tween = null;

	private TextureRect _background;
	private Control _plant_layer;
	private ColorRect _cooldown_mask;
	private Label _cost_label;
	private Button _button;

	public override void _Ready()
	{
		_background = GetNode<TextureRect>("CardBg");
		_plant_layer = GetNode<Control>("PlantLayer");
		_cooldown_mask = GetNode<ColorRect>("CooldownMask");
		_cost_label = GetNode<Label>("CostLabel");
		_button = GetNode<Button>("Button");

		// 原版 `FlashIfReady()` 的白闪粒子是 `IMAGE_SEEDPACKETFLASH`：一张 50x70 的整卡方形白光，
		// 发射器偏移 (25,35) 正好压在卡片中心，所以这里按卡面矩形原尺寸铺一层贴图
		_flash_overlay = new TextureRect
		{
			Name = "ReadyFlash",
			Texture = AssetRegistry.get_texture(FLASH_TEXTURE),
			Position = Vector2.Zero,
			Size = CARD_SIZE,
			Visible = false,
			Modulate = Colors.White,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		AddChild(_flash_overlay);
		// 悬停提示（原版 `SeedChooserScreen::ShowToolTip()` / 卡槽同款）：卡片正下方出植物名 + 图鉴描述
		_button.MouseEntered += _on_hover_enter;
		_button.MouseExited += _on_hover_exit;
		_button.GuiInput += _on_button_gui_input;
	}

	/// <summary>右键 = 看这株植物的图鉴（原版 `SeedChooserScreen` 的 `theClickCount == -1` 分支）</summary>
	private void _on_button_gui_input(InputEvent @event)
	{
		if (@event is InputEventMouseButton button
			&& button.ButtonIndex == MouseButton.Right && button.Pressed)
		{
			EmitSignal(SignalName.alt_clicked, index);
			AcceptEvent();
		}
	}

	/// <summary>
	/// 装配一张卡：底板帧、价格、卡面
	///
	/// [param defer_thumbnail] = true 时先不建卡面植物（选卡界面一次开几十张卡，
	/// 只给真正落在可视区里的那些建），之后由 [method ensure_thumbnail] 补上。
	/// </summary>
	public bool setup(int packet_index, CardDef def, bool defer_thumbnail = false)
	{
		index = packet_index;
		card = def;
		if (def == null)
		{
			Log.Error("SeedPacketWidget：卡片定义为空，卡面无法装配");
			return false;
		}
		_background.Texture = _make_packet_texture(def.get_packet_style(), def.is_zombie());
		_cost_label.Text = def.sun_cost.ToString();
		if (!defer_thumbnail)
		{
			ensure_thumbnail();
		}
		return true;
	}

	/// <summary>
	/// 补建卡面植物（延迟装配用；已经建过就什么也不做）
	///
	/// ★ **不阻塞**：卡面要的是植物 / 僵尸动画场景，而首次读一份要 200~700 ms（解析动画轨道）。
	/// 卡槽一开 3~10 张、选卡界面一次几十张，同步建就是成片的硬卡 —— 所以这里先看
	/// `AssetRegistry` 里有没有：有就当场建（实例化只要几毫秒），没有就**排进预热队列并挂起**，
	/// 每帧问一次，等 `AssetWarmup` 把它读进来再补上。等超过 [constant THUMBNAIL_PENDING_TIMEOUT_MS]
	/// 还没到（读失败），退回同步读：宁可卡一下，也不留一张空卡。
	/// </summary>
	public void ensure_thumbnail()
	{
		if (card == null || _has_thumbnail())
		{
			return;
		}
		if (_thumbnail_ready_to_build())
		{
			_clear_thumbnail_pending();
			_spawn_thumbnail(card);
			return;
		}
		if (!_thumbnail_pending)
		{
			_thumbnail_pending = true;
			_thumbnail_pending_since = Time.GetTicksMsec();
			SetProcess(true);
			// 过场会暂停整棵树，挂起的卡也得跟着出帧，否则等预热读完也补不上
			ProcessMode = ProcessModeEnum.Always;
		}
		// 谁要就排谁（已在缓存 / 已在队列的会被跳过），保证这张卡迟早能补上
		var path = _thumbnail_scene_path(card);
		if (!string.IsNullOrEmpty(path))
		{
			AssetWarmup.warm(new[] { path });
		}
	}

	public override void _Process(double delta)
	{
		if (!_thumbnail_pending)
		{
			SetProcess(false);
			return;
		}
		if (card == null)
		{
			_clear_thumbnail_pending();
			return;
		}
		var waited = Time.GetTicksMsec() - _thumbnail_pending_since;
		if (!_thumbnail_ready_to_build() && waited < THUMBNAIL_PENDING_TIMEOUT_MS)
		{
			return;
		}
		if (!_thumbnail_ready_to_build())
		{
			Log.Warn($"卡面 {card.plant_id} 等 {waited} ms 仍未读到场景，退回同步读");
		}
		_clear_thumbnail_pending();
		if (!_has_thumbnail())
		{
			_spawn_thumbnail(card);
		}
	}

	/// <summary>卡面上已经有植物 / 僵尸 / 单图了</summary>
	private bool _has_thumbnail()
	{
		return (_animator != null && IsInstanceValid(_animator))
			|| (_zombie_animator != null && IsInstanceValid(_zombie_animator))
			|| (_baked_face != null && IsInstanceValid(_baked_face))
			|| _plant_layer.GetNodeOrNull<Control>("SeedBody") != null;
	}

	/// <summary>卡面现在贴的是烘焙图（工具 / 自检用）</summary>
	public bool has_baked_face()
	{
		return _baked_face != null && IsInstanceValid(_baked_face);
	}

	/// <summary>卡面现在建的是动画器（烘焙图缺失时的回落路径，工具 / 自检用）</summary>
	public bool has_animator()
	{
		return (_animator != null && IsInstanceValid(_animator))
			|| (_zombie_animator != null && IsInstanceValid(_zombie_animator));
	}

	/// <summary>
	/// 现在就能建卡面：不需要动画场景（单图 / 水族馆那种藏卡面的）或者场景已经在缓存里
	/// </summary>
	private bool _thumbnail_ready_to_build()
	{
		// 有烘焙图就不用等场景：卡面已经在「图片总表」阶段进缓存了
		if (_baked_face_texture(card) != null)
		{
			return true;
		}
		var path = _thumbnail_scene_path(card);
		return string.IsNullOrEmpty(path) || AssetRegistry.is_cached(path);
	}

	private void _clear_thumbnail_pending()
	{
		_thumbnail_pending = false;
		SetProcess(false);
		ProcessMode = ProcessModeEnum.Inherit;
	}

	/// <summary>这张卡的卡面要读哪份场景（没有动画卡面时返回空串）</summary>
	private static string _thumbnail_scene_path(CardDef def)
	{
		if (def == null || def.hide_thumbnail || !string.IsNullOrEmpty(def.seed_body_texture))
		{
			return "";
		}
		if (def.is_zombie())
		{
			var zombie_def = ZombieRegistry.find(ModLoader.Instance.registries, def.zombie_id);
			return zombie_def != null ? zombie_def.scene_path : "";
		}
		return def.source_scene ?? "";
	}

	/// <summary>
	/// 换一张卡定义重画（模仿者在选卡界面定下模仿对象后，把卡面换成对方的灰版）
	///
	/// 旧的卡面植物拆掉重建：底板帧 / 价格 / 卡面一起换，选卡界面的那张卡也就地变了。
	/// </summary>
	public bool apply_card(CardDef def)
	{
		if (def == null)
		{
			return false;
		}
		if (_animator != null && IsInstanceValid(_animator))
		{
			_animator.QueueFree();
			_animator = null;
		}
		if (_baked_face != null && IsInstanceValid(_baked_face))
		{
			_baked_face.QueueFree();
			_baked_face = null;
		}
		if (_zombie_animator != null && IsInstanceValid(_zombie_animator))
		{
			_zombie_animator.QueueFree();
			_zombie_animator = null;
		}
		card = def;
		_slot_prize_style = 0;
		_background.Texture = _make_packet_texture(def.get_packet_style(), def.is_zombie());
		_cost_label.Text = def.sun_cost.ToString();
		ensure_thumbnail();
		_hide_tooltip();
		return true;
	}

	/// <summary>
	/// 选卡界面用：静态展示，不显示冷却遮罩 / 阳光不足压暗（选卡时还没有阳光账本）
	///
	/// 卡槽栏的卡每帧走 [method refresh]；选卡界面的卡只调一次本方法，之后不再刷新。
	/// </summary>
	public void set_chooser_mode()
	{
		_cooldown_mask.Visible = false;
		Modulate = Colors.White;
		_cost_label.Modulate = Colors.White;
		SelfModulate = Colors.White;
	}

	/// <summary>
	/// 在卡面中央叠一张静态图（僵尸水族馆的「购买奖杯」：底板仍是普通种子包，
	/// 中间换成奖杯贴图，按比例缩进 [param max_size] 并居中）
	/// </summary>
	public void set_center_icon(string texture_path, Vector2 max_size)
	{
		var texture = AssetRegistry.get_texture(texture_path);
		if (texture == null)
		{
			Log.Error($"SeedPacketWidget：居中图标缺失（{texture_path}）");
			return;
		}
		if (_plant_layer.GetNodeOrNull<Control>("CenterIcon") != null)
		{
			return;
		}
		if (_animator != null && IsInstanceValid(_animator))
		{
			_animator.Visible = false;
		}
		if (_baked_face != null && IsInstanceValid(_baked_face))
		{
			_baked_face.Visible = false;
		}
		if (_zombie_animator != null && IsInstanceValid(_zombie_animator))
		{
			_zombie_animator.Visible = false;
		}
		var body = _plant_layer.GetNodeOrNull<Control>("SeedBody");
		if (body != null)
		{
			body.Visible = false;
		}
		var size = texture.GetSize();
		var scale = Mathf.Min(max_size.X / Mathf.Max(size.X, 1.0f), max_size.Y / Mathf.Max(size.Y, 1.0f));
		var icon_size = size * scale;
		var icon = new TextureRect
		{
			Name = "CenterIcon",
			Texture = texture,
			Position = (CARD_SIZE - icon_size) * 0.5f,
			Size = icon_size,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_plant_layer.AddChild(icon);
	}

	/// <summary>
	/// 整张自定义卡面（僵尸迷阵的「刷新盘面 / 填补弹坑」：卡图本身已含卡框，价格照旧叠在上面）
	/// </summary>
	public void set_custom_face(string texture_path)
	{
		var texture = AssetRegistry.get_texture(texture_path);
		if (texture == null)
		{
			Log.Error($"SeedPacketWidget：自定义卡面缺失（{texture_path}）");
			return;
		}
		if (_plant_layer.GetNodeOrNull<Control>("CustomFace") != null)
		{
			return;
		}
		if (_animator != null && IsInstanceValid(_animator))
		{
			_animator.Visible = false;
		}
		if (_baked_face != null && IsInstanceValid(_baked_face))
		{
			_baked_face.Visible = false;
		}
		if (_zombie_animator != null && IsInstanceValid(_zombie_animator))
		{
			_zombie_animator.Visible = false;
		}
		var face = new TextureRect
		{
			Name = "CustomFace",
			Texture = texture,
			Position = Vector2.Zero,
			Size = CARD_SIZE,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_plant_layer.AddChild(face);
	}

	/// <summary>
	/// 传送带上的卡：原版 `SeedPacket::Draw()` 的传送带分支 `aDrawCost = false` —— 不画价格，
	/// 也就不走 `CanTakeSunMoney()` 那条整卡压暗；`CanPickUp()` 同样不看钱。
	/// </summary>
	public void set_conveyor_mode()
	{
		_conveyor = true;
		_cost_label.Visible = false;
		_cooldown_mask.Visible = false;
		Modulate = Colors.White;
		SelfModulate = Colors.White;
		// 传送带卡没有「刚能点」这一拍（钱那关本来就不判），先记成能点，免得第一帧刷出白闪
		_pickable = true;
	}

	/// <summary>
	/// 老虎机（拉霸）的卷轴面：不画价格、不画冷却，点击穿透（卡面由 `SlotMachineMode` 驱动）
	///
	/// 原版 `SeedPacket::Draw()` 的拉霸分支：`aDrawCost = false`，画卡时 `theGrayness = 128`
	/// （旋转中整面压暗，停稳后才恢复原色；压暗由 `SlotReel` 每帧给 `modulate`）。
	/// </summary>
	public void set_slot_face_mode()
	{
		_conveyor = true;
		_slot_prize_style = 0;
		_cost_label.Visible = false;
		_cooldown_mask.Visible = false;
		_button.MouseFilter = MouseFilterEnum.Ignore;
		Modulate = Colors.White;
		SelfModulate = Colors.White;
		_pickable = true;
		_hide_tooltip();
	}

	/// <summary>
	/// 把这张卡换成老虎机的「阳光 / 钻石」奖面（原版 `SEED_SLOT_MACHINE_SUN` / `_DIAMOND`）
	///
	/// 两种奖面没有植物卡面：底板直接取 `seeds.png` 的第 5 / 6 帧（原版
	/// `DrawSeedPacket()` 里 `aPacketBackground = 5 / 6` 那两支），价格与冷却都不画。
	/// </summary>
	public void setup_slot_prize(int style)
	{
		_clear_thumbnail();
		_slot_prize_style = style;
		card = null;
		_background.Texture = _make_packet_texture(style);
		_cost_label.Visible = false;
		_cooldown_mask.Visible = false;
		_button.MouseFilter = MouseFilterEnum.Ignore;
		Modulate = Colors.White;
		SelfModulate = Colors.White;
		_pickable = true;
		_hide_tooltip();
	}

	/// <summary>
	/// 这张卡接不接点击（草坪上的种子包被端起来之后要「不可再点」，
	/// 原版 `Coin::MouseHitTest()` 里 `mIsBeingCollected` 就让命中失败）
	/// </summary>
	public void set_clickable(bool value)
	{
		_button.MouseFilter = value ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore;
	}

	/// <summary>
	/// 选卡界面用：留在候选格里的暗版卡（原版 `DrawSeedPacket(..., theGrayness = 55, theDrawCost = true)`）。
	/// 只当背景板用：整卡压暗，点击穿过（原版这张不是可点控件，选中 / 退回都判 `mChosenSeeds` 的状态）。
	/// </summary>
	public void set_ghost_mode()
	{
		set_chooser_mode();
		Modulate = GHOST_TINT;
		_button.MouseFilter = MouseFilterEnum.Ignore;
	}

	/// <summary>
	/// 底板贴图：僵尸卡返回 `IMAGE_ZOMBIE_SEEDPACKET`（紫框墓地卡，50x70 原尺寸）；
	/// 普通卡返回 2 倍图（`TextureRect` 会把它拉到 50x70，等于原版 0.5 缩放）；
	/// 升级卡的 2 倍图本 pak 没有，退回 `seeds.png` 第 1 帧（同样是 50x70）
	/// </summary>
	public Texture2D _make_packet_texture(int style, bool zombie = false)
	{
		if (zombie && !string.IsNullOrEmpty(ZombiePacketTexture))
		{
			var zombie_frame = AssetRegistry.get_texture(ZombiePacketTexture);
			if (zombie_frame != null)
			{
				return zombie_frame;
			}
		}
		if (style == PACKET_STYLE_NORMAL)
		{
			var larger = AssetRegistry.get_texture(LARGER_TEXTURE);
			if (larger != null)
			{
				return larger;
			}
		}
		var source = AssetRegistry.get_texture(SEEDS_TEXTURE);
		if (source == null)
		{
			return null;
		}
		// `seeds.png` 是 9 帧横排图集，`TextureRect` 不支持区域，套 `AtlasTexture`
		return new AtlasTexture
		{
			Atlas = source,
			Region = new Rect2(style * CARD_SIZE.X, 0.0f, CARD_SIZE.X, CARD_SIZE.Y),
		};
	}

	/// <summary>
	/// 教程指着这张卡时打开 / 关掉闪烁：真正闪不闪由 [method refresh] 按「这张卡现在能不能点」
	/// （原版 `CanPickUp()`）判 —— 冷却中 / 阳光不够时原版停在 `REFRESH_*` 状态，不闪
	/// </summary>
	public void set_tutorial_flash(bool active)
	{
		_tutorial_flash = active;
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
		if (packet == null || card == null)
		{
			return;
		}
		var dark_ratio = packet.get_dark_ratio();
		// 拿在手上 = 原版 `SeedPacket::MouseDown` 成功那拍调了 `Deactivate()`：
		// `mActive = false` 且 `mRefreshTime = 0`，`Draw()` 里 `aPercentDark = 1.0` → 整卡压暗，
		// 直到种下（`WasPlanted()`）或放下（`Activate()`）才恢复成正常卡面。
		if (selected)
		{
			dark_ratio = 1.0f;
		}
		else if (ignore_limits)
		{
			dark_ratio = 0.0f;
		}
		var cooling = dark_ratio > 0.0f;
		if (cooling)
		{
			_cooldown_mask.Visible = true;
			// 原版 `int aDarknessHeight = FloatRoundToInt(68.0f * thePercentDark) + 2`
			// 遮罩是黑 50%（见 `seed_packet_ui.tscn`）：叠在整卡那层 ×0.5 上正好是原版重画的 64
			_cooldown_mask.Size = new Vector2(CARD_SIZE.X, (float)Mathf.RoundToInt(MASK_HEIGHT * dark_ratio) + 2.0f);
		}
		else
		{
			_cooldown_mask.Visible = false;
		}
		// 原版 `SeedPacket::Draw()`：`(!CanTakeSunMoney(aCost) && aDrawCost) || ...` —— 传送带
		// （`aDrawCost = false`）不参与这一支，卡面保持正常亮度；被模组放行的卡同理（本来就能点）
		var affordable = _conveyor || ignore_limits || available_sun >= card.sun_cost;
		// 原版 `SeedPacket::CanPickUp()`：冷却完 + 阳光够（拿在手上 = `Deactivate()` 后不算）
		var pickable = !cooling && affordable;
		// 原版 `SeedPacket::FlashIfReady()`：卡从「不能点」变成「能点」那一拍贴一张白闪。
		// `FlashIfReady()` 头一句就是 `if (!CanPickUp()) return;` —— 冷却中 / 阳光不足都不闪，
		// 所以这里只看 `pickable` 的上升沿。
		if (pickable && !_pickable)
		{
			flash_ready();
		}
		_pickable = pickable;
		// 原版分支顺序：教程闪烁排在「阳光不足压暗」之前，而且闪烁时价格数字一起刷同一个灰度。
		// 教程那张卡只在 `PICK_UP_*` 状态才闪；这个状态是 `FlashIfReady()` / `AddPlant()` 按
		// `CanPickUp()` 切进来的（`TUTORIAL_LEVEL_2_REFRESH_SUNFLOWER` 期间不闪），所以这里同样要求 `pickable`。
		if (_tutorial_flash && pickable)
		{
			Modulate = GlobalUtils.Instance.flashing_color_at(clock_seconds, TUTORIAL_FLASH_SECONDS);
			_cost_label.Modulate = Colors.White;
			return;
		}
		// 原版 `DrawSeedPacket()` 的取色顺序：
		//   · `theGrayness != 255`（阳光不够 / 拿在手上被 `Board` 判灰）→ 整卡先按 128 画；
		//   · 否则 `thePercentDark > 0`（冷却中 / 拿在手上）→ **整卡也先按 128 画**；
		//   · 之后不论哪一支，只要 `thePercentDark > 0`，再在顶部
		//     `round(68 * 剩余比例) + 2` 那一条里把底板 + 卡面植物重画成 64。
		// 所以「整卡 ×0.5」= 阳光不够 **或** 冷却中（两者整卡亮度一样，冷却只多那条更暗的顶条）；
		// 顶条由 `CooldownMask`（黑 50%）叠在这层 ×0.5 上 → 净 ×0.25。
		Modulate = (!affordable || cooling) ? DISABLED_TINT : Colors.White;
		// 原版冷却中价格数字也按 128 压暗（`else if (aPercentDark > 0)` 那一支）；
		// 阳光不足时整卡已经压暗过，别叠第二次
		_cost_label.Modulate = (cooling && affordable) ? DISABLED_TINT : Colors.White;
	}

	/// <summary>
	/// 清掉卡面植物（奖面 / 切卡时用）
	/// </summary>
	public void _clear_thumbnail()
	{
		var body = _plant_layer.GetNodeOrNull<Control>("SeedBody");
		if (body != null)
		{
			body.QueueFree();
		}
		if (_baked_face != null && IsInstanceValid(_baked_face))
		{
			_baked_face.QueueFree();
		}
		_baked_face = null;
		if (_animator != null && IsInstanceValid(_animator))
		{
			_animator.QueueFree();
		}
		_animator = null;
		if (_zombie_animator != null && IsInstanceValid(_zombie_animator))
		{
			_zombie_animator.QueueFree();
			_zombie_animator = null;
		}
	}

	/// <summary>
	/// 卡面动画的根（测试 / 探针用）
	/// </summary>
	public PlantAnimator get_thumbnail()
	{
		return _animator;
	}

	/// <summary>
	/// 拉霸奖面帧号（0 = 植物面，5 = 阳光，6 = 钻石；调试 / 判定用）
	/// </summary>
	public int get_slot_prize_style()
	{
		return _slot_prize_style;
	}

	/// <summary>
	/// 僵尸卡的卡面动画根（我是僵尸；测试 / 探针用）
	/// </summary>
	public ZombieAnimator get_zombie_thumbnail()
	{
		return _zombie_animator;
	}

	/// <summary>
	/// 卡面缩放 / 落点：原版按植物查表（返回值只读：`[缩放, 像素偏移]`）
	/// </summary>
	public static GodotArray get_thumbnail_transform(StringName plant_id)
	{
		var raw = plant_id.ToString();
		var colon = raw.IndexOf(':');
		var local = new StringName(colon >= 0 ? raw.Substring(colon + 1) : raw);
		if (THUMBNAIL_TABLE.ContainsKey(local))
		{
			return THUMBNAIL_TABLE[local].AsGodotArray();
		}
		return new GodotArray { THUMBNAIL_DEFAULT_SCALE, THUMBNAIL_DEFAULT_OFFSET };
	}

	public void _spawn_thumbnail(CardDef def, bool allow_baked = true)
	{
		if (def == null)
		{
			return;
		}
		if (def.hide_thumbnail)
		{
			// 水族馆的蓝色卡：底板里已经画好脸 / 奖杯，不再叠动画
			return;
		}
		// 卡面是单张图（墓碑卡：原版 `DrawSeedType()` 里 `SEED_ZOMBIE_GRAVESTONE` 走
		// `TodDrawImageCelScaledF(IMAGE_MP_TOMBSTONE, ...)`）：落点 / 缩放都由卡定义给全
		if (!string.IsNullOrEmpty(def.seed_body_texture))
		{
			var body = AssetRegistry.get_texture(def.seed_body_texture);
			if (body == null)
			{
				Log.Error($"SeedPacketWidget：卡面图缺失（{def.seed_body_texture}）");
				return;
			}
			var body_rect = new TextureRect
			{
				Name = "SeedBody",
				Texture = body,
				Position = def.seed_body_offset,
				Scale = new Vector2(def.seed_body_scale, def.seed_body_scale),
				Size = body.GetSize(),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.Scale,
				MouseFilter = MouseFilterEnum.Ignore,
			};
			_plant_layer.AddChild(body_rect);
			return;
		}
		// 有烘焙卡面就直接贴图：这是启动「图片总表」阶段已经读进缓存的那张 50x70，
		// 卡槽 / 选卡 / 图鉴一次开几十张也只剩建 TextureRect（见 [constant BAKED_FACE_DIR]）
		if (allow_baked && _spawn_baked_face(def))
		{
			return;
		}
		if (string.IsNullOrEmpty(def.source_scene))
		{
			return;
		}
		// 我是僵尸：僵尸卡的卡面是僵尸 idle 首帧，缩放 / 落点来自原版 DrawSeedPacket 的僵尸表
		if (def.is_zombie())
		{
			_zombie_animator = ZombieRegistry.create_animator(ModLoader.Instance.registries, def.zombie_id);
			if (_zombie_animator == null)
			{
				return;
			}
			// 原版 `DrawSeedPacket()`：`v28 = offsetX * mScaleX`、`v29 = (offsetY + 1) * mScaleY`，
			// 这两个数是**卡面像素**（乘的是种子包缩放 `g->mScaleX`，不是模型缩放），只有那张
			// 200x210 的缓存画布按 `theDrawScale` 缩。卡面 50x70 是原尺寸（包缩放 = 1），于是：
			//   Position = (offsetX + padX * s, (offsetY + 1) + padY * s)
			// 画布里的 reanim 原点在 `(padX, padY)`（`CardDef.zombie_thumbnail_canvas`），
			// 本工程的动画器原点就是 reanim 原点。
			var zombie_scale = def.zombie_thumbnail_scale;
			var canvas = def.zombie_thumbnail_canvas;
			_zombie_animator.Name = "ZombieThumbnail";
			_zombie_animator.Scale = new Vector2(zombie_scale, zombie_scale);
			_zombie_animator.Position = new Vector2(
				def.zombie_thumbnail_offset.X + canvas.X * zombie_scale,
				def.zombie_thumbnail_offset.Y + 1.0f + canvas.Y * zombie_scale);
			_plant_layer.AddChild(_zombie_animator);
			_zombie_animator.play_static(def.thumbnail_animation);
			// 旗帜僵尸：原版缓存图里那只僵尸举着旗（`MakeCachedZombieFrame()` 额外画了一条
			// `REANIM_FLAG` 的 `Zombie_flag` 层），只播 `anim_idle` 会画成一只空手的普通僵尸。
			// 旗子按原版缓存取第 0 帧定格，不挥。
			if (_zombie_animator.definition != null && _zombie_animator.definition.has_flag_pole())
			{
				_zombie_animator.install_flag_pole(false);
			}
			// 植物头僵尸（窝瓜 / 辣椒）：那株植物头是 `ZombieZombotanyComponent` 运行时挂上去的，
			// 缓存图里只画僵尸本体，不补这一手卡面就是一只没头的僵尸。
			// 复用开场展示 / 图鉴那条预览通路（只挂头 + 对位，不推战斗状态机）。
			ZombiePreview.attach_zombotany_head(_plant_layer, _zombie_animator, _zombie_animator.definition);
			return;
		}
		if (def.plant_id == "")
		{
			return;
		}
		_animator = PlantRegistry.create_animator(ModLoader.Instance.registries, def.plant_id);
		if (_animator == null)
		{
			return;
		}
		var transform = get_thumbnail_transform(def.plant_id);
		var thumbnail_scale = transform[0].AsSingle();
		var thumbnail_offset = transform[1].AsVector2();
		_animator.Name = "Thumbnail";
		_animator.Scale = new Vector2(thumbnail_scale, thumbnail_scale);
		_animator.Position = thumbnail_offset;
		// 叠色（爆炸坚果红 / 模仿者洗淡）与烘焙贴图共用一份口径，保证两条路画面一致
		_animator.Modulate = thumbnail_tint(def);
		_plant_layer.AddChild(_animator);
		// 原版卡面是静态缓存图：播到该动作首帧后定格（默认 `anim_idle`；
		// 土豆地雷是 `anim_armed`；豌豆系要 head_idle 一起，`def.thumbnail_animation` 已经优先取 `full_idle`，
		// 没有 `full_idle` 的机枪 / 双向 / 三线由 `PlantAnimator.play_static()` 补头层）
		_animator.play_static(def.thumbnail_animation);
	}

	/// <summary>
	/// 这张卡的烘焙卡面路径（工具与运行时同一口径）；没有可烘焙的动画卡面时返回空串
	///
	/// 单图卡面（墓碑）与 `hide_thumbnail` 不烘 —— 它们本来就不建动画器。
	/// </summary>
	public static string baked_face_path(CardDef def)
	{
		if (def == null || def.hide_thumbnail || !string.IsNullOrEmpty(def.seed_body_texture))
		{
			return "";
		}
		if (def.is_zombie())
		{
			return def.zombie_id == "" ? "" : $"{BAKED_FACE_DIR}/zombie_{_local_id(def.zombie_id)}.png";
		}
		if (def.plant_id == "" || string.IsNullOrEmpty(def.source_scene))
		{
			return "";
		}
		return $"{BAKED_FACE_DIR}/plant_{_local_id(def.plant_id)}.png";
	}

	/// <summary>烘焙卡面的贴图（没有 / 没导入时返回 null）</summary>
	private static Texture2D _baked_face_texture(CardDef def)
	{
		var path = baked_face_path(def);
		if (path == "" || !ResourceLoader.Exists(path))
		{
			return null;
		}
		return AssetRegistry.get_texture(path);
	}

	/// <summary>卡面叠色（爆炸坚果红 / 模仿者洗淡）：动画器与烘焙贴图共用，保证两条路画面一致</summary>
	public static Color thumbnail_tint(CardDef def)
	{
		if (def == null || def.is_zombie())
		{
			return Colors.White;
		}
		// 坚果保龄球的爆炸坚果：原版卡面是烘缓存图时就乘了 `Color(255, 64, 64)`
		if (def.plant_id == Plant.EXPLODE_O_NUT_ID)
		{
			return Plant.EXPLODE_O_NUT_TINT;
		}
		// 模仿者的复制卡：原版卡面按 `FILTERVARIATION_WASHED_OUT` 洗淡
		// （迷糊菇 / 窝瓜 / 土豆雷 / 大蒜 / 莲叶按 `LESS_WASHED_OUT` 轻一档）
		if (def.is_imitater_copy)
		{
			return Plant.IMITATER_LESS_WASHED_IDS.Contains(def.plant_id)
				? Plant.IMITATER_LESS_WASHED_TINT
				: Plant.IMITATER_WASHED_TINT;
		}
		return Colors.White;
	}

	/// <summary>id 去掉命名空间并转成文件名安全的形式（`pvz:tall_nut` → `tall_nut`）</summary>
	private static string _local_id(StringName id)
	{
		var raw = id.ToString();
		var colon = raw.IndexOf(':');
		return (colon >= 0 ? raw.Substring(colon + 1) : raw).Replace('/', '_');
	}

	/// <summary>
	/// 有烘焙卡面就贴一张 TextureRect（贴图已在启动「图片总表」里读过，这里不再碰磁盘）
	///
	/// 烘焙图按原版 `ReanimatorCache` 的口径画在整张 50x70 上（植物按 `THUMBNAIL_TABLE` 摆好，
	/// 僵尸按缓存画布摆好），所以这里不需要再缩放 / 偏移，叠色照旧走 [method thumbnail_tint]。
	/// </summary>
	private bool _spawn_baked_face(CardDef def)
	{
		var texture = _baked_face_texture(def);
		if (texture == null)
		{
			return false;
		}
		_baked_face = new TextureRect
		{
			Name = "BakedFace",
			Texture = texture,
			Position = Vector2.Zero,
			Size = CARD_SIZE,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
			MouseFilter = MouseFilterEnum.Ignore,
			Modulate = thumbnail_tint(def),
		};
		_plant_layer.AddChild(_baked_face);
		return true;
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
		if (_flash_overlay == null || !IsInstanceValid(_flash_overlay))
		{
			return;
		}
		if (_flash_tween != null && _flash_tween.IsValid())
		{
			_flash_tween.Kill();
		}
		_flash_overlay.Visible = true;
		_flash_overlay.Modulate = Colors.White;
		_flash_tween = CreateTween();
		_flash_tween.TweenProperty(_flash_overlay, "modulate:a", 0.0f, READY_FLASH_SECONDS);
		_flash_tween.TweenCallback(Callable.From(_hide_flash));
	}

	public void _hide_flash()
	{
		if (_flash_overlay != null && IsInstanceValid(_flash_overlay))
		{
			_flash_overlay.Visible = false;
		}
	}

	public void _on_button_pressed()
	{
		EmitSignal(SignalName.clicked, index);
	}

	/// <summary>
	/// 悬停：卡片正下方出提示（原版 `mToolTip->mY = aSeedY + 70`，即贴着 70 高的卡片底边）
	/// </summary>
	public void _on_hover_enter()
	{
		if (card == null || _slot_prize_style != 0)
		{
			return;
		}
		var tip = ToolTipPanel.For(this);
		if (tip == null)
		{
			return;
		}
		Rect2 rect = GetGlobalRect();
		var bottom_center = new Vector2(rect.Position.X + rect.Size.X * 0.5f,
			rect.Position.Y + CARD_SIZE.Y);
		tip.show_card(card, bottom_center, tooltip_warning);
	}

	public void _on_hover_exit()
	{
		var tip = ToolTipPanel.For(this);
		if (tip != null)
		{
			tip.hide_tip();
		}
	}

	/// <summary>
	/// 切卡 / 换奖面时把提示收掉（不然卡片变了提示还停在旧内容上）
	/// </summary>
	public void _hide_tooltip()
	{
		_on_hover_exit();
	}
}
