using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 图鉴（原版 `AlmanacDialog`，实现见 `Lawn/Widget/AlmanacDialog.cpp`）
///
/// 三页：索引 → 植物 / 僵尸，页签在索引页是「查看植物 / 查看僵尸」，
/// 翻到任一页后左下角换成「索引」、右下角常驻「关闭」。
///
/// **数据来源**：
///   · 卡片：`AlmanacText.ALMANAC_SEEDS` 的原版种子顺序（0~48，与 `PlantData.PLANTS` 前 49 条一致）；
///     卡片底图 / 价格 / 冷却取 `CardRegistry`、`PlantDef`；
///   · 僵尸：`AlmanacText.ALMANAC_ZOMBIES` 的原版 enum 顺序（0~25，红眼巨人不在图鉴里）；
///     名字取 `ZombieDef`，文字取 `ZombieData` / `AlmanacText`；
///   · 解锁口径：植物 = 关卡进度（`PlayerProfile.plant_count_for_level()`）+ 商店买过的紫卡；
///     僵尸 = `ZombieDef.starting_level` + 是否击败过（`PlayerProfile.defeated_zombies`），
///     雪人按 `CanSpawnYetis()` 决定「剪影 / 完整」。
///
/// 坐标照 C++（画布 800x600；比例变了只补底图，整块正片按屏幕正中摆，元素相对位置一律不动）：
///   · 底图铺满画布；植物格 8 列 × 52、78 行距，起点 `(26,92)`；模仿者贴图 `(20,23)` 34x43；
///   · 僵尸格 5 列 × 85、80 行距，起点 `(22,86)`；僵王单独 `(192,486)`；
///   · 植物页：地面 `(521,107)`、卡片 `(459,86)`、名字 `(617,288)`、描述 `(485,309,258,230)`、
///     花费 `(485,520)`、冷却 `(600,520)`；植物本体 `(578,140)` + 按类型微调；
///   · 僵尸页：地面 `(518,110)`、卡片 `(455,78)`、名字 `(613,362)`、
///     描述框 `(484,377,258,170)`、僵尸本体 `(559,175)` + 绘制偏移；裁剪窗 `(517,124,197,187)`；
///   · 关闭 `(676,567)` 89x26、索引 `(32,567)` 164x26、「查看植物」`(130,345)` 156x42、
///     「查看僵尸」`(487,345)` 210x48。
///
/// 与原版的差异：
///   · 卡面 / 僵尸缩略图是**活的动画**（R2GA 场景），原版是 `ReanimatorCache` 的静态缓存图；
///     缩略图仍按原版逐类型偏移，蹦极 / 僵王按实际包围盒落位；
///   · 僵尸描述框用自绘 8px `AlmanacScrollBar` + 原版惯性滚动（`ScrollbarWidget` 分支）；
///   · 文案优先读 `LawnStrings` 的 `[%s_DESCRIPTION]`，僵尸 header 单独一行；
///   · 雪橇小队照缓存构图叠「车内 + 4 乘客 + 车头」，乘客用活动画定格。
/// </summary>
public partial class AlmanacScreen : Control
{
    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";

    public const string INDEX_BACK = "res://pak/images/Almanac_IndexBack.jpg";
    public const string PLANT_BACK = "res://pak/images/Almanac_PlantBack.jpg";
    public const string ZOMBIE_BACK = "res://pak/images/Almanac_ZombieBack.jpg";
    public const string ZOMBIE_WINDOW = "res://pak/images/Almanac_ZombieWindow.png";
    public const string ZOMBIE_WINDOW2 = "res://pak/images/Almanac_ZombieWindow2.png";
    public const string ZOMBIE_BLANK = "res://pak/images/Almanac_ZombieBlank.png";
    public const string IMITATER_IMAGE = "res://pak/images/Almanac_Imitater.png";
    public const string SEED_PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

    public const string GROUND_DAY = "res://pak/images/Almanac_GroundDay.jpg";
    public const string GROUND_NIGHT = "res://pak/images/Almanac_GroundNight.jpg";
    public const string GROUND_POOL = "res://pak/images/Almanac_GroundPool.jpg";
    public const string GROUND_NIGHT_POOL = "res://pak/images/Almanac_GroundNightPool.jpg";
    public const string GROUND_ROOF = "res://pak/images/Almanac_GroundRoof.jpg";
    public const string GROUND_ICE = "res://pak/images/Almanac_GroundIce.jpg";

    public const string SFX_TAP = "res://pak/sounds/tap.ogg";
    public const string SFX_GRAVEBUTTON = "res://pak/sounds/gravebutton.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

    public const int PAGE_INDEX = 0;
    public const int PAGE_PLANTS = 1;
    public const int PAGE_ZOMBIES = 2;

    /// <summary>
    /// 原版画布（`BOARD_WIDTH / BOARD_HEIGHT`）：800x600 的坐标一律不动，整块搬到屏幕正中，
    /// 视口多出来的宽度由底图两侧各拉一条 1px 竖条补满（见 `_apply_wide_layout()`）；
    /// 4:3 时补边宽 0，逐像素同原版。
    /// </summary>
    public const float DESIGN_WIDTH = 800.0f;
    public const float DESIGN_HEIGHT = 600.0f;

    /// <summary>标题的原版 x（宽 720，正好居中于 800 画布）</summary>
    private const float TITLE_X = 40.0f;

    /// <summary>原版 `NUM_ALMANAC_SEEDS`（0~48，模仿者收尾；花园幼苗 / 保龄球坚果不进图鉴）</summary>
    public const int SEED_COUNT = 49;

    /// <summary>普通种子数（0~39）；40~48 是商店紫卡，按 `PlayerProfile.upgrade_plants` 判</summary>
    public const int NORMAL_SEED_COUNT = 40;

    public const int SEED_IMITATER_INDEX = 48;

    /// <summary>原版 `SeedType` 顺序 = `PlantData.PLANTS` 前 49 条的登记顺序（图鉴格子按这条排）</summary>
    public static readonly StringName[] ALMANAC_SEEDS =
    {
        "pvz:peashooter", "pvz:sunflower", "pvz:cherry_bomb", "pvz:wall_nut",
        "pvz:potato_mine", "pvz:snow_pea", "pvz:chomper", "pvz:repeater",
        "pvz:puff_shroom", "pvz:sun_shroom", "pvz:fume_shroom", "pvz:grave_buster",
        "pvz:hypno_shroom", "pvz:scaredy_shroom", "pvz:ice_shroom", "pvz:doom_shroom",
        "pvz:lily_pad", "pvz:squash", "pvz:threepeater", "pvz:tangle_kelp",
        "pvz:jalapeno", "pvz:spikeweed", "pvz:torchwood", "pvz:tall_nut",
        "pvz:sea_shroom", "pvz:plantern", "pvz:cactus", "pvz:blover",
        "pvz:split_pea", "pvz:starfruit", "pvz:pumpkin", "pvz:magnet_shroom",
        "pvz:cabbage_pult", "pvz:flower_pot", "pvz:kernel_pult", "pvz:coffee_bean",
        "pvz:garlic", "pvz:umbrella_leaf", "pvz:marigold", "pvz:melon_pult",
        "pvz:gatling_pea", "pvz:twin_sunflower", "pvz:gloom_shroom", "pvz:cattail",
        "pvz:winter_melon", "pvz:gold_magnet", "pvz:spike_rock", "pvz:cob_cannon",
        "pvz:imitater",
    };

    /// <summary>
    /// 原版 `ZombieType` 顺序（0~25）；`ZombieData` 的登记顺序在路障 / 撑杆跳之后与它不同，
    /// 所以图鉴格子必须按这张表排，不能按注册顺序。
    /// </summary>
    public static readonly StringName[] ALMANAC_ZOMBIES =
    {
        "pvz:normal", "pvz:flag", "pvz:cone", "pvz:pole_vaulter", "pvz:bucket",
        "pvz:newspaper", "pvz:screen_door", "pvz:football", "pvz:dancer",
        "pvz:backup_dancer", "pvz:ducky_tube", "pvz:snorkel", "pvz:zomboni",
        "pvz:bobsled", "pvz:dolphin_rider", "pvz:jack_in_the_box", "pvz:balloon",
        "pvz:digger", "pvz:pogo", "pvz:yeti", "pvz:bungee", "pvz:ladder",
        "pvz:catapult", "pvz:gargantuar", "pvz:imp", "pvz:boss",
    };

    public static readonly StringName ZOMBIE_BOSS = "pvz:boss";
    public static readonly StringName ZOMBIE_YETI = "pvz:yeti";
    public static readonly StringName ZOMBIE_BOBSLED = "pvz:bobsled";
    public static readonly StringName ZOMBIE_ZOMBONI = "pvz:zomboni";
    public static readonly StringName ZOMBIE_BUNGEE = "pvz:bungee";
    public static readonly StringName ZOMBIE_CATAPULT = "pvz:catapult";
    public static readonly StringName ZOMBIE_IMITATER = "pvz:imitater";

    /// <summary>只能靠别的僵尸带出来的类型（原版 `Board::IsZombieTypeSpawnedOnly()`）</summary>
    public static readonly StringName[] SPAWN_ONLY = { "pvz:backup_dancer", "pvz:bobsled", "pvz:imp" };

    /// <summary>植物页地面：水生三株走泳池、海蘑菇走夜泳池；蘑菇 / 墓碑吞噬者 / 路灯花走夜晚；花盆走屋顶</summary>
    public static readonly StringName[] POOL_PLANTS = { "pvz:lily_pad", "pvz:tangle_kelp", "pvz:cattail" };

    public static readonly StringName[] NIGHT_PLANTS =
    {
        "pvz:puff_shroom", "pvz:sun_shroom", "pvz:fume_shroom", "pvz:hypno_shroom",
        "pvz:scaredy_shroom", "pvz:ice_shroom", "pvz:doom_shroom", "pvz:gloom_shroom",
        "pvz:magnet_shroom", "pvz:grave_buster", "pvz:plantern",
    };

    /// <summary>植物本体在植物页的落点（原版 `ALMANAC_PLANT_POSITION_X/Y` + `SetupPlant()` 的微调）</summary>
    public static readonly Vector2 PLANT_POSITION = new(578.0f, 140.0f);

    public static readonly Dictionary<string, Vector2> PLANT_POSITION_OFFSETS = new()
    {
        ["pvz:tall_nut"] = new Vector2(0.0f, 18.0f),
        ["pvz:cob_cannon"] = new Vector2(-40.0f, 0.0f),
        ["pvz:flower_pot"] = new Vector2(0.0f, -20.0f),
        ["pvz:coffee_bean"] = new Vector2(0.0f, 20.0f),
        ["pvz:grave_buster"] = new Vector2(0.0f, 55.0f),
    };

    /// <summary>僵尸本体落点（原版 `ALMANAC_ZOMBIE_POSITION_X/Y`）</summary>
    public static readonly Vector2 ZOMBIE_POSITION = new(559.0f, 175.0f);

    /// <summary>僵尸页裁剪窗（原版 `g->SetClipRect(-42, -51, 197, 187)`，相对本体落点）</summary>
    public static readonly Vector2 ZOMBIE_CLIP_OFFSET = new(-42.0f, -51.0f);

    public static readonly Vector2 ZOMBIE_CLIP_SIZE = new(197.0f, 187.0f);

    /// <summary>
    /// 原版 `Zombie::GetDrawPos()` 的 `mImageOffsetX/Y`（画的时候整体挪，不影响逻辑坐标）。
    /// `ZombieDef.DRAW_OFFSETS` 只收了战斗用得到的那几条，图鉴这里按原版补全。
    /// </summary>
    public static readonly Dictionary<string, Vector2> ZOMBIE_IMAGE_OFFSETS = new()
    {
        ["pvz:football"] = new Vector2(0.0f, -16.0f),
        ["pvz:yeti"] = new Vector2(0.0f, -20.0f),
        ["pvz:catapult"] = new Vector2(-25.0f, -18.0f),
        ["pvz:pogo"] = new Vector2(0.0f, 16.0f),
        ["pvz:balloon"] = new Vector2(0.0f, 17.0f),
        ["pvz:pole_vaulter"] = new Vector2(-6.0f, -11.0f),
        ["pvz:zomboni"] = new Vector2(68.0f, -23.0f),
        ["pvz:gargantuar"] = new Vector2(0.0f, -8.0f),
        ["pvz:bobsled"] = new Vector2(0.0f, -12.0f),
    };

    /// <summary>僵尸页 `DrawZombies()` 在本体上再加的展示偏移（只影响这一页）</summary>
    public static readonly Dictionary<string, Vector2> ZOMBIE_DETAIL_OFFSETS = new()
    {
        ["pvz:zomboni"] = new Vector2(-30.0f, 5.0f),
        ["pvz:gargantuar"] = new Vector2(0.0f, 40.0f),
        ["pvz:football"] = new Vector2(-10.0f, 0.0f),
        ["pvz:balloon"] = new Vector2(0.0f, -20.0f),
        ["pvz:bungee"] = new Vector2(15.0f, 0.0f),
        ["pvz:catapult"] = new Vector2(-10.0f, 0.0f),
        ["pvz:boss"] = new Vector2(-540.0f, -175.0f),
    };

    /// <summary>
    /// 缩略图逐类型偏移（原版 `DrawZombies()` 的 `TranslateF` 表；坐标是缓存图的落点补偿）。
    ///
    /// 三条要把**缓存内的额外位移**算进去，不能只抄 `TranslateF`：
    ///   · 撑杆跳用「带杆」缓存，缓存里 `aPosX += 50*0.5` → 本表补 `+25`，净 `+0.75`；
    ///   · 巨人缓存 `aPosY = 60*0.5`（常规 40*0.5）→ 多 10，`TranslateF(15,17)` → `(15,27)`；
    ///   · 冰车缓存 `aPosX += 50*0.5` → 多 25，`TranslateF(-25,3)` → `(0,3)`。
    /// </summary>
    public static readonly Dictionary<string, Vector2> ZOMBIE_THUMB_OFFSETS = new()
    {
        ["pvz:pole_vaulter"] = new Vector2(0.75f, -3.0f),
        ["pvz:flag"] = new Vector2(2.0f, 10.0f),
        ["pvz:cone"] = new Vector2(0.0f, 12.0f),
        ["pvz:bucket"] = new Vector2(0.0f, 9.0f),
        ["pvz:football"] = new Vector2(-15.0f, -1.0f),
        ["pvz:zomboni"] = new Vector2(0.0f, 3.0f),
        ["pvz:dolphin_rider"] = new Vector2(-2.0f, -10.0f),
        ["pvz:pogo"] = new Vector2(0.0f, -3.0f),
        ["pvz:gargantuar"] = new Vector2(15.0f, 27.0f),
        ["pvz:imp"] = new Vector2(-8.0f, -7.0f),
        ["pvz:bungee"] = new Vector2(-4.0f, 3.0f),
        ["pvz:backup_dancer"] = new Vector2(-2.0f, 5.0f),
        ["pvz:snorkel"] = new Vector2(-10.0f, 0.0f),
        ["pvz:yeti"] = new Vector2(0.0f, 4.0f),
        ["pvz:catapult"] = new Vector2(-24.0f, -1.0f),
        ["pvz:bobsled"] = new Vector2(0.0f, -8.0f),
        ["pvz:ladder"] = new Vector2(0.0f, -3.0f),
    };

    /// <summary>雪橇小队缩略图：原版缓存是「车内叠图 + 4 名乘客 + 车头」四层拼出来的</summary>
    public const string BOBSLED_INSIDE = "res://pak/images/Zombie_bobsled_inside.png";

    public const string BOBSLED_FRONT = "res://pak/images/Zombie_bobsled1.png";

    /// <summary>雪橇小队缓存比例（原版舞者系 `0.79872 * 0.5`）</summary>
    public const float DANCER_CACHE_SCALE = 0.79872f;

    public static readonly Vector2 SEED_GRID_ORIGIN = new(26.0f, 92.0f);
    public static readonly Vector2 SEED_GRID_STEP = new(52.0f, 78.0f);
    public static readonly Vector2 IMITATER_POSITION = new(20.0f, 23.0f);
    public static readonly Vector2 ZOMBIE_GRID_ORIGIN = new(22.0f, 86.0f);
    public static readonly Vector2 ZOMBIE_GRID_STEP = new(85.0f, 80.0f);
    public static readonly Vector2 ZOMBIE_BOSS_POSITION = new(192.0f, 486.0f);

    /// <summary>僵尸缩略图：缓存图把 reanim 原点画在 (40,40)、再整体 ×0.5 → 落点补偿 (20,20)</summary>
    public static readonly Vector2 THUMB_CACHE_ORIGIN = new(20.0f, 20.0f);

    public const float THUMB_SCALE = 0.5f;

    private Control _stage;
    private TextureRect _back_page;
    private TextureRect _back_band_left;
    private TextureRect _back_band_right;

    private Label _title;
    private Control _index_layer;
    private Control _plant_spot;
    private Control _index_zombie_spot;
    private BaseButton _plant_tab;
    private BaseButton _zombie_tab;
    private Control _plant_layer;
    private Control _plant_grid;
    private Control _plant_detail;
    private TextureRect _flash;
    private TextureRect _plant_ground;
    private Control _plant_character;
    private Label _plant_name;
    private RichTextLabel _plant_desc;
    private Label _plant_cost;
    private Label _plant_recharge;
    private Control _zombie_layer;
    private Control _zombie_grid;
    private Control _zombie_detail;
    private TextureRect _zombie_ground;
    private Control _zombie_clip;
    private Label _zombie_name;
    private Label _zombie_header;
    private RichTextLabel _zombie_body;
    private Control _zombie_body_clip;
    private AlmanacScrollBar _zombie_bar;
    private TextureButton _close_button;
    private TextureButton _index_button;

    /// <summary>泳池水面（原版 `PoolEffectDraw()` 在植物页画的那块，只有水生植物有）</summary>
    private Control _plant_water;
    private ShaderMaterial _plant_water_material;
    private float _plant_pool_ticks = 0.0f;

    /// <summary>僵尸描述框：内容高、视口高、滚动值与惯性量（原版 `mScrollAmount` 那套）</summary>
    private float _zombie_body_height = 0.0f;
    private float _zombie_view_height = 0.0f;
    private float _zombie_scroll = 0.0f;
    private float _zombie_scroll_amount = 0.0f;

    /// <summary>僵尸页脚底的影子（原版 `Zombie::DrawShadow()`），跟角色实例一起释放</summary>
    private readonly List<ShadowSprite> _shadows = new();

    /// <summary>是否在看僵尸页（兼容旧的 `_zombie_page` 口径）</summary>
    private int _page = PAGE_INDEX;

    /// <summary>当前选中的种子下标 / 僵尸下标（都是 `ALMANAC_*` 表的下标）</summary>
    private int _selected_seed = 0;
    private int _selected_zombie = 0;

    /// <summary>鼠标悬停的格子（-1 = 没悬停）</summary>
    private int _hover_seed = -1;
    private int _hover_zombie = -1;

    /// <summary>植物 / 僵尸格子是否已建（这两页的动画实例多，只在第一次进页时建）</summary>
    private bool _plant_grid_built = false;
    private bool _zombie_grid_built = false;

    /// <summary>僵尸窗口格每帧补建几格（见 [method _build_zombie_grid]）</summary>
    private const int ZOMBIE_CELLS_PER_FRAME = 2;

    /// <summary>
    /// 还没建出来的僵尸窗口格（分帧建，避免 26 只动画器同时装配卡住一帧）
    /// </summary>
    private readonly Queue<int> _zombie_pending = new();

    /// <summary>建僵尸格时用的档（进页那一刻取一次，和 [method _build_zombie_grid] 同源）</summary>
    private PlayerProfile _zombie_profile = null;

    /// <summary>下标 → 格子节点 / 可点区域（悬停高亮与命中测试用）</summary>
    private readonly Dictionary<int, Rect2> _seed_rects = new();
    private readonly Dictionary<int, Control> _zombie_cells = new();

    /// <summary>正在展示的植物 / 僵尸（切页 / 换条目时释放）</summary>
    private PlantAnimator _plant_animator = null;
    private ZombieAnimator _zombie_animator = null;
    private readonly List<Node2D> _followers = new();

    /// <summary>
    /// 覆盖层模式：由战斗暂停菜单实例化时置 true，关闭只销毁自己、不切场景
    /// （原版图鉴是模态子对话框，关掉回到暂停菜单；独立进图鉴才回主菜单）
    /// </summary>
    public bool overlay_mode = false;

    /// <summary>打开时直接翻到某一株植物 / 某一只僵尸（原版 `DoAlmanacDialog(aSeed, aZombie)`）</summary>
    public StringName initial_plant = "";
    public StringName initial_zombie = "";

    /// <summary>由宿主在 `add_child()` 前调用（战斗暂停菜单里的「查看图鉴」）</summary>
    public void set_overlay_mode(bool value)
    {
        overlay_mode = value;
    }

    /// <summary>由宿主在 `add_child()` 前调用：直接看某株植物（选卡界面右键卡面）</summary>
    public void set_initial_plant(StringName plant_id)
    {
        initial_plant = plant_id;
    }

    /// <summary>由宿主在 `add_child()` 前调用：直接看某只僵尸（原版 `DoAlmanacDialog(SEED_NONE, aZombie)`）</summary>
    public void set_initial_zombie(StringName zombie_id)
    {
        initial_zombie = zombie_id;
    }

    public override void _Ready()
    {
        // 原版 `AlmanacDialog` 一打开就切选卡曲；本作的图鉴既能从主菜单整页进、也能在暂停菜单里
        // 叠在战场上，叠层时不碰音乐（战斗曲已被 pause_music 停住，换曲会和恢复态打架）
        if (!overlay_mode)
        {
            SoundManager.Instance.make_sure_music(MusicTracks.MUSIC_TUNE_CHOOSE_YOUR_SEEDS);
        }
        _stage = GetNode<Control>("Stage");
        _back_band_left = GetNode<TextureRect>("BackBandLeft");
        _back_band_right = GetNode<TextureRect>("BackBandRight");
        _back_page = GetNode<TextureRect>("Stage/BackPage");
        _title = GetNode<Label>("Stage/Title");
        _index_layer = GetNode<Control>("Stage/IndexLayer");
        _plant_spot = GetNode<Control>("Stage/IndexLayer/PlantSpot");
        _index_zombie_spot = GetNode<Control>("Stage/IndexLayer/ZombieSpot");
        _plant_tab = GetNode<BaseButton>("Stage/IndexLayer/PlantButton");
        _zombie_tab = GetNode<BaseButton>("Stage/IndexLayer/ZombieButton");
        _plant_layer = GetNode<Control>("Stage/PlantLayer");
        _plant_grid = GetNode<Control>("Stage/PlantLayer/Grid");
        _plant_detail = GetNode<Control>("Stage/PlantLayer/Detail");
        _flash = GetNode<TextureRect>("Stage/PlantLayer/Flash");
        _plant_ground = GetNode<TextureRect>("Stage/PlantLayer/Detail/Ground");
        _plant_character = GetNode<Control>("Stage/PlantLayer/Detail/Character");
        _plant_name = GetNode<Label>("Stage/PlantLayer/Detail/Name");
        _plant_desc = GetNode<RichTextLabel>("Stage/PlantLayer/Detail/DescScroll/Desc");
        _plant_cost = GetNode<Label>("Stage/PlantLayer/Detail/Cost");
        _plant_recharge = GetNode<Label>("Stage/PlantLayer/Detail/Recharge");
        _zombie_layer = GetNode<Control>("Stage/ZombieLayer");
        _zombie_grid = GetNode<Control>("Stage/ZombieLayer/Grid");
        _zombie_detail = GetNode<Control>("Stage/ZombieLayer/Detail");
        _zombie_ground = GetNode<TextureRect>("Stage/ZombieLayer/Detail/Ground");
        _zombie_clip = GetNode<Control>("Stage/ZombieLayer/Detail/CharacterClip");
        _zombie_name = GetNode<Label>("Stage/ZombieLayer/Detail/Name");
        _zombie_header = GetNode<Label>("Stage/ZombieLayer/Detail/Header");
        _zombie_body = GetNode<RichTextLabel>("Stage/ZombieLayer/Detail/BodyScroll/Body");
        _zombie_body_clip = GetNode<Control>("Stage/ZombieLayer/Detail/BodyScroll");
        _close_button = GetNode<TextureButton>("Stage/CloseButton");
        _index_button = GetNode<TextureButton>("Stage/IndexButton");

        _zombie_bar = new AlmanacScrollBar { Name = "Scrollbar", Visible = false };
        _zombie_body_clip.AddChild(_zombie_bar);
        _zombie_bar.scrolled += _on_zombie_bar_scrolled;
        _zombie_body_clip.GuiInput += _on_zombie_body_gui_input;
        _zombie_body_clip.MouseFilter = MouseFilterEnum.Stop;

        _close_button.Pressed += _on_close_pressed;
        _index_button.Pressed += _on_index_pressed;
        _plant_tab.Pressed += _on_plant_tab_pressed;
        _zombie_tab.Pressed += _on_zombie_tab_pressed;
        foreach (BaseButton button in new BaseButton[] { _close_button, _index_button, _plant_tab, _zombie_tab })
        {
            button.MouseEntered += () => _play_sfx(SFX_BLEEP);
        }
        _build_index_previews();
        // 视口宽度变了（换比例 / 全屏）就把正片重新居中、重算底图补边
        Resized += _apply_wide_layout;
        _show_page(PAGE_INDEX);
        _open_initial_page();
        var profile = UserManager.Instance.get_current_profile();
        Log.Info($"图鉴：打开（等级 {(profile != null ? profile.level : 0)}，已击败僵尸 {(profile != null ? profile.defeated_zombies.Count : 0)} 种）");
    }

    /// <summary>每帧做格子悬停：原版 `SeedHitTest()` / `ZombieHitTest()` 每帧算一次</summary>
    public override void _Process(double delta)
    {
        _build_pending_zombie_cells(ZOMBIE_CELLS_PER_FRAME);
        _advance_zombie_scroll();
        _advance_pool_water((float)delta);
        var mouse = _stage.GetLocalMousePosition();
        if (_page == PAGE_PLANTS)
        {
            _update_seed_hover(_seed_hit_test(mouse));
        }
        else if (_page == PAGE_ZOMBIES)
        {
            _update_zombie_hover(_zombie_hit_test(mouse));
        }
        else if (_hover_seed != -1 || _hover_zombie != -1)
        {
            _update_seed_hover(-1);
            _update_zombie_hover(-1);
        }
    }

    /// <summary>宿主定的初始页：植物 / 僵尸直接翻过去（选卡界面右键 / 后续从别处跳页）</summary>
    private void _open_initial_page()
    {
        if (initial_plant.ToString().Length > 0)
        {
            var index = Array.IndexOf(ALMANAC_SEEDS, initial_plant);
            if (index >= 0)
            {
                _show_page(PAGE_PLANTS);
                _selected_seed = index;
                _refresh_plant_detail();
                return;
            }
        }
        if (initial_zombie.ToString().Length > 0)
        {
            var index = Array.IndexOf(ALMANAC_ZOMBIES, initial_zombie);
            if (index >= 0 && _zombie_is_shown(initial_zombie, UserManager.Instance.get_current_profile()))
            {
                _show_page(PAGE_ZOMBIES);
                _selected_zombie = index;
                _refresh_zombie_detail();
            }
        }
    }

    /// <summary>覆盖层模式下 `Esc` 也能收起来（回到下面的暂停菜单）</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (overlay_mode && @event.IsActionPressed("ui_cancel"))
        {
            GetViewport().SetInputAsHandled();
            _on_close_pressed();
        }
    }

    //region 页面切换
    private void _show_page(int page)
    {
        _page = page;
        var zombie_page = page == PAGE_ZOMBIES;
        var index_page = page == PAGE_INDEX;
        _set_back(page);
        // 标题文案 / 字号 / 落点照原版：`[SUBURBAN_ALMANAC_*]`，
        // 索引 HouseOfTerror28 @y=60、植物 20 @y=48、僵尸 DwarvenTodCraft24 @y=54（y 是文字顶端）
        _title.Text = AlmanacStrings.title(page);
        _title.AddThemeColorOverride("font_color",
            index_page ? new Color(0.86f, 0.86f, 0.86f)
            : zombie_page ? new Color(0.0f, 0.77f, 0.0f)
            : new Color(0.84f, 0.62f, 0.17f));
        _title.AddThemeFontSizeOverride("font_size", index_page ? 28 : zombie_page ? 24 : 20);
        // 标题压在石头横幅上：横幅跟着正片 1:1 居中，标题只按原版落点摆，不做二次偏移
        _title.Position = new Vector2(
            TITLE_X, index_page ? 60.0f : zombie_page ? 54.0f : 48.0f);
        _title.Size = new Vector2(720.0f, 40.0f);
        _apply_wide_layout();
        _set_layer_active(_index_layer, index_page);
        _set_layer_active(_plant_layer, !index_page && !zombie_page);
        _set_layer_active(_zombie_layer, zombie_page);
        _index_button.Visible = !index_page;
        _plant_tab.Visible = index_page;
        _zombie_tab.Visible = index_page;
        _flash.Visible = false;
        _hover_seed = -1;
        _hover_zombie = -1;
        if (index_page)
        {
            _clear_characters();
            return;
        }
        if (zombie_page)
        {
            _build_zombie_grid();
            _refresh_zombie_detail();
            return;
        }
        _build_plant_grid();
        _refresh_plant_detail();
    }

    private void _set_layer_active(Control layer, bool active)
    {
        layer.Visible = active;
        layer.ProcessMode = active ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
    }

    //region 宽屏
    /// <summary>切页换底图：书页用整张原图 1:1，左右补边各取原图最外 1px 竖条（`AtlasTexture`，不产新素材）</summary>
    private void _set_back(int page)
    {
        var path = page == PAGE_INDEX ? INDEX_BACK : page == PAGE_ZOMBIES ? ZOMBIE_BACK : PLANT_BACK;
        var tex = AssetRegistry.get_texture(path);
        _back_page.Texture = tex;
        _back_band_left.Texture = _slice(tex, 0, 1);
        _back_band_right.Texture = _slice(tex, (int)DESIGN_WIDTH - 1, 1);
        _apply_wide_layout();
    }

    /// <summary>从原图切一块竖条（原版 800x600 的坐标口径）</summary>
    private static AtlasTexture _slice(Texture2D tex, int x, int width)
    {
        return new AtlasTexture
        {
            Atlas = tex,
            Region = new Rect2(x, 0.0f, width, DESIGN_HEIGHT),
        };
    }

    /// <summary>
    /// 比例变了只动底图：800x600 的正片（格子 / 卡片 / 详情 / 关闭键 / 标题……）整块按屏幕正中摆，
    /// 元素之间的相对位置一个都不改；视口多出来的宽度左右各取一半，由底图最外那条 1px 竖条横向拉伸补满。
    /// 书页本身始终 1:1 贴着正片 —— 植物 / 僵尸页底图的虚线格子与卡片格必须逐像素对齐，不能缩放。
    /// 高度恒 600（`window/stretch/aspect = keep_height`），纵向不补边。
    /// </summary>
    private void _apply_wide_layout()
    {
        if (_stage == null || _back_page == null)
        {
            return;
        }
        var size = GetViewportRect().Size;
        if (size.X <= 0.0f && DisplaySettings.Instance != null)
        {
            size = DisplaySettings.Instance.get_viewport_size();
        }
        // 视口比 800 宽出来的部分左右各分一半，补边挂在屏幕坐标系（Stage 的兄弟节点）上
        var side = Mathf.Max(size.X - DESIGN_WIDTH, 0.0f) * 0.5f;
        // 正片整块居中：锚点全压到左上角，位置直接算屏幕中央，子节点坐标仍是原版 800x600 口径
        _stage.AnchorRight = 0.0f;
        _stage.AnchorBottom = 0.0f;
        _stage.Position = new Vector2(side, Mathf.Max((size.Y - DESIGN_HEIGHT) * 0.5f, 0.0f));
        _stage.Size = new Vector2(DESIGN_WIDTH, DESIGN_HEIGHT);
        // 底图：书页 1:1 贴住正片，两侧补边用 1px 竖条拉出来
        _back_page.Position = Vector2.Zero;
        _back_page.Size = new Vector2(DESIGN_WIDTH, DESIGN_HEIGHT);
        _back_band_left.Position = Vector2.Zero;
        _back_band_left.Size = new Vector2(side, DESIGN_HEIGHT);
        _back_band_right.Position = new Vector2(side + DESIGN_WIDTH, 0.0f);
        _back_band_right.Size = new Vector2(size.X - side - DESIGN_WIDTH, DESIGN_HEIGHT);
    }
    //endregion

    private void _on_plant_tab_pressed()
    {
        _play_sfx(SFX_TAP);
        _show_page(PAGE_PLANTS);
    }

    private void _on_zombie_tab_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        _show_page(PAGE_ZOMBIES);
    }

    private void _on_index_pressed()
    {
        _play_sfx(SFX_TAP);
        _show_page(PAGE_INDEX);
    }

    private void _on_close_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        if (overlay_mode)
        {
            QueueFree();
            return;
        }
        GlobalUtils.Instance.change_scene(START_MENU_SCENE);
    }

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }
    //endregion

    //region 索引页
    /// <summary>索引页的向日葵 + 普通僵尸（原版 `SetPage(ALMANAC_PAGE_INDEX)` 里临时建的那两只）</summary>
    private void _build_index_previews()
    {
        var plant = PlantRegistry.create_animator(ModLoader.Instance.registries, "pvz:sunflower");
        if (plant != null)
        {
            _plant_spot.AddChild(plant);
            plant.Position = new Vector2(167.0f, 255.0f);
            plant.play_idle();
        }
        var zombie = ZombieRegistry.create_animator(ModLoader.Instance.registries, "pvz:normal");
        if (zombie != null)
        {
            _add_zombie_shadow(_index_zombie_spot, "pvz:normal", new Vector2(535.0f, 215.0f));
            _index_zombie_spot.AddChild(zombie);
            zombie.Position = new Vector2(535.0f, 215.0f);
            zombie.play_idle();
        }
    }
    //endregion

    //region 植物页
    /// <summary>按原版种子顺序摆卡：进关卡能拿到的普通卡 + 商店买过的 9 张紫卡</summary>
    private void _build_plant_grid()
    {
        if (_plant_grid_built)
        {
            return;
        }
        _plant_grid_built = true;
        var profile = UserManager.Instance.get_current_profile();
        var unlocked = _unlocked_plant_count(profile);
        for (int index = 0; index < ALMANAC_SEEDS.Length; index++)
        {
            var plant_id = ALMANAC_SEEDS[index];
            if (!_is_seed_available(index, plant_id, unlocked, profile))
            {
                continue;
            }
            if (plant_id == ZOMBIE_IMITATER)
            {
                _build_imitater_cell(index);
                continue;
            }
            var card = CardRegistry.find(ModLoader.Instance.registries, plant_id);
            var packet = AssetRegistry.instantiate(SEED_PACKET_SCENE) as SeedPacketWidget;
            if (packet == null || card == null)
            {
                Log.Warn($"图鉴：{plant_id} 的卡片 / 场景建不起来，跳过这一格");
                continue;
            }
            _plant_grid.AddChild(packet);
            packet.Position = _seed_position(index);
            packet.setup(-1, card);
            packet.set_chooser_mode();
            packet.MouseDefaultCursorShape = CursorShape.PointingHand;
            var captured = index;
            packet.clicked += (int slot) => _select_seed(captured);
            _seed_rects[index] = new Rect2(packet.Position, SeedPacketWidget.CARD_SIZE);
        }
    }

    /// <summary>模仿者格子：原版画 `Almanac_Imitater`（34x43），不是一张卡片</summary>
    private void _build_imitater_cell(int index)
    {
        var icon = new TextureRect
        {
            Texture = AssetRegistry.get_texture(IMITATER_IMAGE),
            Position = IMITATER_POSITION,
            Size = new Vector2(34.0f, 43.0f),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _plant_grid.AddChild(icon);
        var button = new Button
        {
            Flat = true,
            FocusMode = FocusModeEnum.None,
            Position = IMITATER_POSITION,
            Size = new Vector2(34.0f, 46.0f),
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        var captured = index;
        button.Pressed += () => _select_seed(captured);
        _plant_grid.AddChild(button);
        _seed_rects[index] = new Rect2(IMITATER_POSITION, new Vector2(34.0f, 46.0f));
    }

    /// <summary>种子格落点：原版 `GetSeedPosition()`（模仿者单独摆在左上角）</summary>
    private Vector2 _seed_position(int index)
    {
        if (index == SEED_IMITATER_INDEX)
        {
            return IMITATER_POSITION;
        }
        return SEED_GRID_ORIGIN + new Vector2(
            (float)(index % 8) * SEED_GRID_STEP.X, (float)(index / 8) * SEED_GRID_STEP.Y);
    }

    private void _select_seed(int index)
    {
        if (index == _selected_seed && _page == PAGE_PLANTS)
        {
            return;
        }
        _selected_seed = index;
        _play_sfx(SFX_TAP);
        _refresh_plant_detail();
    }

    private void _refresh_plant_detail()
    {
        var plant_id = ALMANAC_SEEDS[_selected_seed];
        var def = PlantRegistry.find(ModLoader.Instance.registries, plant_id);
        var card = CardRegistry.find(ModLoader.Instance.registries, plant_id);
        _clear_characters();
        _plant_ground.Texture = AssetRegistry.get_texture(_plant_ground_path(plant_id));
        if (def != null)
        {
            var animator = PlantRegistry.create_animator(ModLoader.Instance.registries, plant_id);
            if (animator != null)
            {
                _plant_character.AddChild(animator);
                animator.Position = PLANT_POSITION + _offset(PLANT_POSITION_OFFSETS, plant_id);
                animator.play_idle();
                _plant_animator = animator;
            }
            _plant_name.Text = def.display_name;
        }
        var entry = AlmanacText.plant_entry(plant_id);
        // 正文优先取原版 `[%s_DESCRIPTION]`（自带参数行 + 分隔线 + 简介）；
        // 文本表缺条目时才回退旧文案表（Dream 的 desc + flavor），并补上排版标记的转换
        var body = AlmanacStrings.plant_body(plant_id);
        if (string.IsNullOrEmpty(body))
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(entry.desc))
            {
                parts.Add(AlmanacStrings.to_bbcode(entry.desc));
            }
            if (!string.IsNullOrEmpty(entry.flavor))
            {
                parts.Add(AlmanacStrings.to_bbcode(entry.flavor));
            }
            body = string.Join("\n\n", parts);
        }
        _plant_desc.Text = body;
        _plant_desc.Position = Vector2.Zero;
        _rebuild_pool_water(plant_id);

        // 模仿者没有花费 / 冷却（原版这两项对 SEED_IMITATER 不画）；拿不到卡片时也不画
        var shows_stats = plant_id != ZOMBIE_IMITATER && card != null;
        _plant_cost.Visible = shows_stats;
        _plant_recharge.Visible = shows_stats;
        if (shows_stats)
        {
            _plant_cost.Text = $"阳光：{card.sun_cost}";
            _plant_recharge.Text = $"冷却：{_recharge_text(card.refresh_seconds)}";
        }
    }

    /// <summary>水生植物才画泳池水面（原版 `DrawPlants()` 的 `GROUND_POOL / GROUND_NIGHT_POOL` 分支）</summary>
    private static bool _is_pool_plant(StringName plant_id)
    {
        return plant_id == "pvz:sea_shroom" || Array.IndexOf(POOL_PLANTS, plant_id) >= 0;
    }

    /// <summary>把上一条目的水面摘掉（换植物 / 离开植物页时）</summary>
    private void _clear_pool_water()
    {
        if (_plant_water != null && IsInstanceValid(_plant_water))
        {
            _plant_water.QueueFree();
        }
        _plant_water = null;
        _plant_water_material = null;
        _plant_pool_ticks = 0.0f;
    }

    /// <summary>
    /// 植物页的泳池水面：原版在植物页 `g->mTransY -= 145` 后整块 `PoolEffectDraw()`，
    /// 再裁到 `(475,0,397,500)`。这里用同一张 shader / 底色 / 明暗层，按原版 720x159 的
    /// 水面矩形摆在裁切窗里（矩形被窗口裁掉左边 440，正好露出水边到卡片右侧）。
    /// </summary>
    private void _rebuild_pool_water(StringName plant_id)
    {
        _clear_pool_water();
        if (!_is_pool_plant(plant_id))
        {
            return;
        }
        bool night = plant_id == "pvz:sea_shroom";
        var shader = AssetRegistry.get_resource(BattleMap.POOL_WATER_SHADER) as Shader;
        var shading = AssetRegistry.get_texture(
            night ? BattleMap.POOL_SHADING_NIGHT : BattleMap.POOL_SHADING_DAY);
        var caustic = AssetRegistry.get_texture(BattleMap.POOL_CAUSTIC);
        if (shader == null || shading == null || caustic == null)
        {
            Log.Warn("图鉴：泳池水面缺资源（shader / 明暗层 / 焦散），退回静态底图");
            return;
        }
        var clip = new Control
        {
            Name = "WaterClip",
            Position = new Vector2(475.0f, 0.0f),
            Size = new Vector2(397.0f, 500.0f),
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var water = new TextureRect
        {
            Name = "Water",
            Texture = AssetRegistry.get_texture(night ? BattleMap.POOL_BASE_NIGHT : BattleMap.POOL_BASE_DAY),
            Position = new Vector2(-440.0f, 134.0f),
            Size = BattleMap.POOL_SIZE,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var material = new ShaderMaterial { Shader = shader };
        material.SetShaderParameter("shading_tex", shading);
        material.SetShaderParameter("caustic_tex", caustic);
        material.SetShaderParameter("is_night", night ? 1.0f : 0.0f);
        material.SetShaderParameter("pool_ticks", 0.0f);
        water.Material = material;
        clip.AddChild(water);
        _plant_detail.AddChild(clip);
        // 压在植物下面、地面之上（原版先画地面，再画水，再画植物）；水面跟着详情页一起右移
        _plant_detail.MoveChild(clip, _plant_character.GetIndex());
        _plant_water = clip;
        _plant_water_material = material;
        _plant_pool_ticks = 0.0f;
    }

    private void _advance_pool_water(float delta)
    {
        if (_plant_water_material == null || _plant_layer == null || !_plant_layer.Visible)
        {
            return;
        }
        _plant_pool_ticks += delta * BattleMap.POOL_TICKS_PER_SECOND;
        _plant_water_material.SetShaderParameter("pool_ticks", _plant_pool_ticks);
    }

    /// <summary>这一株的地面底图：原版 `DrawPlants()` 的分支</summary>
    private string _plant_ground_path(StringName plant_id)    {
        if (plant_id == "pvz:sea_shroom")
        {
            return GROUND_NIGHT_POOL;
        }
        if (Array.IndexOf(POOL_PLANTS, plant_id) >= 0)
        {
            return GROUND_POOL;
        }
        if (Array.IndexOf(NIGHT_PLANTS, plant_id) >= 0)
        {
            return GROUND_NIGHT;
        }
        if (plant_id == "pvz:flower_pot")
        {
            return GROUND_ROOF;
        }
        return GROUND_DAY;
    }

    /// <summary>冷却文案：原版 `mRefreshTime == 750 / 3000 / 其它`（本作存的是秒）</summary>
    private string _recharge_text(float refresh_seconds)
    {
        var ticks = Mathf.RoundToInt(refresh_seconds * 100.0f);
        if (ticks <= 750)
        {
            return "快";
        }
        if (ticks <= 3000)
        {
            return "慢";
        }
        return "很慢";
    }

    /// <summary>已解锁的普通植物数（原版 `GetSeedsAvailable()`）：通关冒险 / 创造模式直接全开</summary>
    private int _unlocked_plant_count(PlayerProfile profile)
    {
        if (profile == null)
        {
            return SEED_COUNT;
        }
        if (profile.creator_mode || profile.finished_adventure > 0)
        {
            return SEED_COUNT;
        }
        return PlayerProfile.plant_count_for_level(profile.level, SEED_COUNT);
    }

    /// <summary>某张种子包是否在图鉴里出现：普通卡看关卡进度，紫卡看商店购买记录</summary>
    private bool _is_seed_available(int index, StringName plant_id, int unlocked, PlayerProfile profile)
    {
        if (index >= NORMAL_SEED_COUNT)
        {
            return profile != null && profile.owns_upgrade_plant(plant_id);
        }
        return index < unlocked;
    }

    private int _seed_hit_test(Vector2 mouse)
    {
        if (!_plant_layer.Visible)
        {
            return -1;
        }
        foreach (var pair in _seed_rects)
        {
            if (pair.Value.HasPoint(mouse))
            {
                return pair.Key;
            }
        }
        return -1;
    }

    private void _update_seed_hover(int index)
    {
        if (index == _hover_seed)
        {
            return;
        }
        _hover_seed = index;
        if (index < 0 || index == SEED_IMITATER_INDEX)
        {
            _flash.Visible = false;
            return;
        }
        _flash.Position = _seed_position(index);
        _flash.Visible = true;
    }
    //endregion

    //region 僵尸页
    /// <summary>按原版 enum 顺序摆 26 个窗口；没解锁的格子画空白图，不可点</summary>
    ///
    /// 分帧建：每格要实例化一份僵尸场景 + 装配动画器（8~15 ms），一口气建 26 格是
    /// 250~500 ms 的单帧冻结。先建首格让页面立刻有东西，其余在 [_Process] 里每帧补 [constant ZOMBIE_CELLS_PER_FRAME] 格。
    private void _build_zombie_grid()
    {
        if (_zombie_grid_built)
        {
            return;
        }
        _zombie_grid_built = true;
        _zombie_profile = UserManager.Instance.get_current_profile();
        _zombie_pending.Clear();
        for (int index = 0; index < ALMANAC_ZOMBIES.Length; index++)
        {
            _zombie_pending.Enqueue(index);
        }
        _build_pending_zombie_cells(ZOMBIE_CELLS_PER_FRAME);
    }

    /// <summary>把队列里的僵尸窗口格补建一批（见 [method _build_zombie_grid]）</summary>
    private void _build_pending_zombie_cells(int limit)
    {
        for (int n = 0; n < limit && _zombie_pending.Count > 0; n++)
        {
            var index = _zombie_pending.Dequeue();
            var cell = _create_zombie_cell(index, ALMANAC_ZOMBIES[index], _zombie_profile);
            if (cell != null)
            {
                _zombie_cells[index] = cell;
            }
        }
    }

    /// <summary>建一个窗口格并**立刻挂进栅格**（缩略图要对齐裁切窗，得先在树里才有全局变换）</summary>
    private Control _create_zombie_cell(int index, StringName zombie_id, PlayerProfile profile)
    {
        var position = _zombie_position(index);
        var cell = new Control
        {
            Name = $"Zombie_{_local_id(zombie_id)}",
            Position = position,
            Size = new Vector2(76.0f, 76.0f),
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _zombie_grid.AddChild(cell);
        var window = new TextureRect
        {
            Size = new Vector2(76.0f, 76.0f),
            MouseFilter = MouseFilterEnum.Ignore,
            Texture = AssetRegistry.get_texture(ZOMBIE_WINDOW),
        };
        cell.AddChild(window);
        var shown = _zombie_is_shown(zombie_id, profile);
        if (!shown)
        {
            window.Texture = AssetRegistry.get_texture(ZOMBIE_BLANK);
            return cell;
        }
        var clip = new Control
        {
            Position = new Vector2(2.0f, 2.0f),
            Size = new Vector2(72.0f, 72.0f),
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        cell.AddChild(clip);
        var def = ZombieRegistry.find(ModLoader.Instance.registries, zombie_id);
        if (zombie_id == ZOMBIE_BOBSLED && def != null)
        {
            _build_bobsled_thumbnail(clip, def, profile);
            return _finish_zombie_cell(cell, index);
        }
        var animator = ZombieRegistry.create_animator(ModLoader.Instance.registries, zombie_id);
        if (animator != null)
        {
            clip.AddChild(animator);
            animator.Scale = new Vector2(THUMB_SCALE, THUMB_SCALE);
            animator.Position = _thumb_position(zombie_id);
            _apply_thumbnail_pose(animator, zombie_id);
            _play_static(animator, def);
            // 旗帜僵尸：原版缩略图是 `MakeCachedZombieFrame()` 的缓存图，里面另画了一条
            // `REANIM_FLAG` 的 `Zombie_flag` 层（举着的旗）；只播待机就只剩一只空手的僵尸。
            // 定格口径同上，旗子不挥。
            if (def != null && def.has_flag_pole() && !_zombie_is_silhouette(zombie_id, profile))
            {
                animator.install_flag_pole(false);
            }
            // 植物僵尸：图鉴只建 animator，植物头得手动挂（原版图鉴建的是真 `Zombie`）；
            // 剪影（还没解锁）不挂，否则黑身上顶着一颗彩色的头
            if (def != null && !_zombie_is_silhouette(zombie_id, profile))
            {
                ZombiePreview.attach_zombotany_head(clip, animator, def);
            }
            if (_zombie_is_silhouette(zombie_id, profile))
            {
                animator.set_body_tint(new Color(0.0f, 0.0f, 0.0f, 0.157f));
            }
            // 蹦极 / 僵王的缓存落点和本体原点对不上，按实际包围盒落进窗口
            _fit_thumbnail(animator, clip);
        }
        return _finish_zombie_cell(cell, index);
    }

    /// <summary>窗口第二层底板 + 悬停高亮 + 点击区：两种缩略图建完后共用</summary>
    private Control _finish_zombie_cell(Control cell, int index)
    {
        var overlay = new TextureRect
        {
            Size = new Vector2(76.0f, 76.0f),
            MouseFilter = MouseFilterEnum.Ignore,
            Texture = AssetRegistry.get_texture(ZOMBIE_WINDOW2),
        };
        cell.AddChild(overlay);
        var glow = new TextureRect
        {
            Name = "Glow",
            Size = new Vector2(76.0f, 76.0f),
            MouseFilter = MouseFilterEnum.Ignore,
            Texture = AssetRegistry.get_texture(ZOMBIE_WINDOW),
            Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add },
            Modulate = new Color(1.0f, 1.0f, 1.0f, 48.0f / 255.0f),
            Visible = false,
        };
        cell.AddChild(glow);
        var button = new Button
        {
            Flat = true,
            FocusMode = FocusModeEnum.None,
            Size = new Vector2(76.0f, 76.0f),
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        var captured = index;
        button.Pressed += () => _select_zombie(captured);
        cell.AddChild(button);
        return cell;
    }

    /// <summary>
    /// 雪橇小队缩略图：原版缓存画的是「车内图 (-55,80) + 4 名乘客 (40/90/140/190,30) + 车头 (-55,80)」，
    /// 全部按 0.5 缩进 200x210 的画布；这里照抄四层，按缓存坐标摆在同一个 0.5 缩放的容器里。
    /// </summary>
    private void _build_bobsled_thumbnail(Control clip, ZombieDef def, PlayerProfile profile)
    {
        var silhouette = _zombie_is_silhouette(ZOMBIE_BOBSLED, profile);
        var tint = new Color(0.0f, 0.0f, 0.0f, 0.157f);
        var group = new Node2D
        {
            Name = "BobsledComposite",
            Position = new Vector2(-1.0f, -16.0f),
            Scale = new Vector2(THUMB_SCALE, THUMB_SCALE),
        };
        clip.AddChild(group);
        var inside = new Sprite2D
        {
            Name = "Inside",
            Texture = AssetRegistry.get_texture(BOBSLED_INSIDE),
            Centered = false,
            Position = new Vector2(-55.0f, 80.0f),
        };
        if (silhouette)
        {
            inside.Modulate = tint;
        }
        group.AddChild(inside);
        var jump = new StringName(def.reanim_name + "_jump");
        for (int i = 0; i < 4; i++)
        {
            var rider = ZombieRegistry.create_animator(ModLoader.Instance.registries, ZOMBIE_BOBSLED);
            if (rider == null)
            {
                continue;
            }
            rider.Position = new Vector2(40.0f + 50.0f * (float)i, 30.0f);
            group.AddChild(rider);
            rider.play(jump, false, 20.0f / 12.0f, 1.0f);
            if (silhouette)
            {
                rider.set_body_tint(tint);
            }
        }
        var front = new Sprite2D
        {
            Name = "Front",
            Texture = AssetRegistry.get_texture(BOBSLED_FRONT),
            Centered = false,
            Position = new Vector2(-55.0f, 80.0f),
        };
        if (silhouette)
        {
            front.Modulate = tint;
        }
        group.AddChild(front);
    }

    /// <summary>舞者 / 伴舞的缓存姿势：原版缩到 0.79872、原点再挪 (+8,+32) 缓存像素</summary>
    private void _apply_thumbnail_pose(ZombieAnimator animator, StringName zombie_id)
    {
        if (zombie_id != "pvz:dancer" && zombie_id != "pvz:backup_dancer")
        {
            return;
        }
        animator.Scale *= DANCER_CACHE_SCALE;
        animator.Position += new Vector2(-8.0f, -2.0f);
    }

    /// <summary>缩略图落点：原版缓存图 `(aPosX + 1, aPosY - 6)` + 缓存原点补偿 `(20,20)` + 逐类型偏移</summary>
    private Vector2 _thumb_position(StringName zombie_id)
    {
        // 相对格子裁切区（裁切区在格子内偏移 (2,2)）
        var base_pos = new Vector2(1.0f, -6.0f) + THUMB_CACHE_ORIGIN - new Vector2(2.0f, 2.0f);
        return base_pos + _offset(ZOMBIE_THUMB_OFFSETS, zombie_id);
    }

    /// <summary>用实际包围盒把整只推进裁切窗（只给落点对不上的类型用：蹦极 / 僵王）</summary>
    private void _fit_thumbnail(Node2D animator, Control clip)
    {
        var def = (animator as ZombieAnimator)?.definition;
        if (def == null)
        {
            return;
        }
        if (def.id != ZOMBIE_BUNGEE && def.id != ZOMBIE_BOSS)
        {
            return;
        }
        var bounds = _bounds_in(clip, animator);
        if (bounds.Size.X <= 0.0f || bounds.Size.Y <= 0.0f)
        {
            return;
        }
        var center = bounds.GetCenter();
        var boss = def.id == ZOMBIE_BOSS;
        if (boss)
        {
            // 僵王是巨型机体，76x76 里按比例缩进整只（原版是硬裁一块，认不出是谁）
            _fit_box(animator, clip, 4.0f);
            return;
        }
        var offset = new Vector2(clip.Size.X * 0.5f - center.X, 0.0f);
        offset.Y = clip.Size.Y - 4.0f - bounds.End.Y;
        animator.Position += offset;
    }

    /// <summary>整只按比例缩进目标框并居中（给窗口塞不下的大体型用）</summary>
    private void _fit_box(Node2D animator, Control clip, float pad)
    {
        var local = _bounds_in(animator, animator);
        if (local.Size.X <= 0.0f || local.Size.Y <= 0.0f)
        {
            return;
        }
        var scale = Mathf.Min(
            (clip.Size.X - pad * 2.0f) / local.Size.X,
            (clip.Size.Y - pad * 2.0f) / local.Size.Y);
        animator.Scale = new Vector2(scale, scale);
        animator.Position = clip.Size * 0.5f - local.GetCenter() * scale;
    }

    private void _select_zombie(int index)
    {
        if (index == _selected_zombie && _page == PAGE_ZOMBIES)
        {
            return;
        }
        _selected_zombie = index;
        _play_sfx(SFX_TAP);
        _refresh_zombie_detail();
    }

    private void _refresh_zombie_detail()
    {
        var zombie_id = ALMANAC_ZOMBIES[_selected_zombie];
        var def = ZombieRegistry.find(ModLoader.Instance.registries, zombie_id);
        var profile = UserManager.Instance.get_current_profile();
        var silhouette = _zombie_is_silhouette(zombie_id, profile);
        _clear_characters();
        _zombie_ground.Texture = AssetRegistry.get_texture(
            zombie_id == ZOMBIE_ZOMBONI || zombie_id == ZOMBIE_BOBSLED ? GROUND_ICE : GROUND_DAY);
        _zombie_name.Text = silhouette ? "???" : (def != null ? def.display_name : "");
        var animator = ZombieRegistry.create_animator(ModLoader.Instance.registries, zombie_id);
        if (animator != null)
        {
            // 雪橇小队：4 名乘客先加（压在车体下面），原版位置 mPosX + 50 + 50 * i
            if (zombie_id == ZOMBIE_BOBSLED && def != null)
            {
                _add_bobsled_followers(def);
            }
            _add_zombie_shadow(_zombie_clip, zombie_id, _zombie_detail_position(zombie_id));
            _zombie_clip.AddChild(animator);
            animator.Position = _zombie_detail_position(zombie_id);
            _play_zombie_detail(animator, def);
            // 旗帜僵尸：展示页是活动画（原版是缓存图），旗子跟着 15fps 一起挥
            if (def != null && def.has_flag_pole() && !silhouette)
            {
                animator.install_flag_pole();
            }
            // 植物僵尸：同上，大头像页也要挂植物头
            if (def != null && !silhouette)
            {
                ZombiePreview.attach_zombotany_head(_zombie_clip, animator, def);
            }
            if (silhouette)
            {
                animator.set_body_tint(new Color(0.0f, 0.0f, 0.0f, 0.157f));
            }
            _zombie_animator = animator;
            if (zombie_id == ZOMBIE_BUNGEE || zombie_id == ZOMBIE_BOSS)
            {
                _fit_detail(animator);
            }
        }
        _refresh_zombie_text(zombie_id, def, profile, silhouette);
    }

    /// <summary>
    /// 本体落点：`(559,175)` 换到裁切窗 `(517,124)` 的局部坐标 = `(42,51)`，
    /// 再加 `GetDrawPos()` 偏移与本页展示偏移
    /// </summary>
    private Vector2 _zombie_detail_position(StringName zombie_id)
    {
        return -ZOMBIE_CLIP_OFFSET
            + _offset(ZOMBIE_IMAGE_OFFSETS, zombie_id)
            + _offset(ZOMBIE_DETAIL_OFFSETS, zombie_id);
    }

    /// <summary>蹦极：本体原点在吊索上，按包围盒把身体落到窗口底部；僵王：巨体只居中</summary>
    private void _fit_detail(ZombieAnimator animator)
    {
        var bounds = _bounds_in(_zombie_clip, animator);
        if (bounds.Size.X <= 0.0f || bounds.Size.Y <= 0.0f)
        {
            return;
        }
        var def = animator.definition;
        var center = bounds.GetCenter();
        var offset = new Vector2(_zombie_clip.Size.X * 0.5f - center.X, 0.0f);
        if (def != null && def.id == ZOMBIE_BOSS)
        {
            _fit_box(animator, _zombie_clip, 6.0f);
            return;
        }
        offset.Y = _zombie_clip.Size.Y - 8.0f - bounds.End.Y;
        animator.Position += offset;
    }

    private void _add_bobsled_followers(ZombieDef def)
    {
        var jump = new StringName(def.reanim_name + "_jump");
        for (int i = 0; i < 4; i++)
        {
            var follower = ZombieRegistry.create_animator(ModLoader.Instance.registries, ZOMBIE_BOBSLED);
            if (follower == null)
            {
                continue;
            }
            var follower_position = -ZOMBIE_CLIP_OFFSET + new Vector2(50.0f + 50.0f * (float)i, 0.0f)
                + _offset(ZOMBIE_IMAGE_OFFSETS, ZOMBIE_BOBSLED);
            _add_zombie_shadow(_zombie_clip, ZOMBIE_BOBSLED, follower_position);
            _zombie_clip.AddChild(follower);
            follower.Position = follower_position;
            follower.play(jump, false, 20.0f / 12.0f, 1.0f);
            _followers.Add(follower);
        }
    }

    private void _refresh_zombie_text(StringName zombie_id, ZombieDef def,
        PlayerProfile profile, bool silhouette)
    {
        var described = _zombie_has_description(zombie_id, profile);
        _zombie_header.Visible = false;
        _zombie_header.Text = "";
        var header_height = 0;
        string body;
        if (described)
        {
            var entry = AlmanacText.zombie_entry(zombie_id);
            // 原版：上面 `[%s_DESCRIPTION_HEADER]` 一句话，下面 `[%s_DESCRIPTION]`（参数行 + 简介）
            var header_raw = AlmanacStrings.zombie_header(zombie_id);
            if (string.IsNullOrEmpty(header_raw))
            {
                header_raw = entry.desc;
            }
            _zombie_header.Text = AlmanacStrings.plain(header_raw).Trim();
            _zombie_header.Visible = _zombie_header.Text.Length > 0;
            if (_zombie_header.Visible)
            {
                var font = _zombie_header.GetThemeFont("font");
                if (font != null)
                {
                    var measured = font.GetMultilineStringSize(
                        _zombie_header.Text, HorizontalAlignment.Left, 258.0f, 13);
                    header_height = Mathf.CeilToInt(measured.Y) + 4;
                }
            }
            body = AlmanacStrings.zombie_body(zombie_id);
            if (string.IsNullOrEmpty(body))
            {
                // 文本表缺条目：回退旧文案表（参数行 + 简介）
                var lines = new List<string>();
                foreach (var pair in entry.parameters)
                {
                    if (pair != null && pair.Length >= 2)
                    {
                        lines.Add($"{pair[0]}：{pair[1]}");
                    }
                }
                if (!string.IsNullOrEmpty(entry.flavor))
                {
                    lines.Add(entry.flavor);
                }
                body = AlmanacStrings.to_bbcode(string.Join("\n", lines));
            }
        }
        else
        {
            // 原版 `[NOT_ENCOUNTERED_YET]` 是居中的一条（`DS_ALIGN_CENTER_VERTICAL_MIDDLE`）
            body = "[center]" + AlmanacStrings.not_encountered() + "[/center]";
        }
        _zombie_header.Position = new Vector2(484.0f, 377.0f);
        _zombie_header.Size = new Vector2(258.0f, (float)header_height);
        var body_top = 377.0f + (float)header_height + (header_height > 0 ? 6.0f : 0.0f);
        _zombie_body_clip.Position = new Vector2(484.0f, body_top);
        _zombie_body_clip.Size = new Vector2(262.0f, 547.0f - body_top);

        // 描述高度按同一字体量（BBCode 的颜色标记不占宽度，纯文本量出来的行高一致）
        var body_font = _zombie_body.GetThemeFont("normal_font");
        var body_size = _zombie_body.GetThemeFontSize("normal_font_size");
        var plain_body = AlmanacStrings.plain(body);
        var view_height = Mathf.Max(20.0f, _zombie_body_clip.Size.Y);
        var content_width = 248.0f;
        var content_height = 170.0f;
        if (body_font != null)
        {
            content_height = body_font.GetMultilineStringSize(
                plain_body, HorizontalAlignment.Left, content_width, body_size).Y + 4.0f;
        }
        // 原版 `mScrollbar->SetDisabled(mScrollRange <= 34)`：不用滚时文字宽 258、不出滚动条
        var disabled = content_height - view_height <= 34.0f;
        if (disabled)
        {
            content_width = 258.0f;
            if (body_font != null)
            {
                content_height = body_font.GetMultilineStringSize(
                    plain_body, HorizontalAlignment.Left, content_width, body_size).Y + 4.0f;
            }
        }
        _zombie_body.Text = body;
        _zombie_body.Size = new Vector2(content_width, content_height);
        _zombie_body_height = content_height;
        _zombie_view_height = view_height;
        _zombie_scroll = 0.0f;
        _zombie_scroll_amount = 0.0f;
        _zombie_bar.disabled = disabled || !described;
        _zombie_bar.Visible = !_zombie_bar.disabled;
        _zombie_bar.Position = new Vector2(254.0f, 0.0f);
        _zombie_bar.Size = new Vector2(8.0f, view_height);
        _zombie_body.Position = Vector2.Zero;
        _apply_zombie_scroll();
        if (!described)
        {
            _zombie_body.Position = new Vector2(0.0f, Mathf.Max(0.0f, (view_height - content_height) * 0.5f));
        }
    }

    /// <summary>把滚动值落到画面上（文字整体上移、滚动条同步）</summary>
    private void _apply_zombie_scroll()
    {
        if (_zombie_bar.disabled)
        {
            _zombie_bar.configure(0.0f, 0.0f);
            return;
        }
        var max = Mathf.Max(0.0f, _zombie_body_height - _zombie_view_height);
        _zombie_scroll = Mathf.Clamp(_zombie_scroll, 0.0f, max);
        _zombie_body.Position = new Vector2(0.0f, -_zombie_scroll);
        _zombie_bar.configure(max, _zombie_scroll);
    }

    /// <summary>原版滚轮那套：`mScrollAmount += 0.5`，每帧 `scroll += amount * (1 + |amount| * 0.1)`、再 ×0.9</summary>
    private void _advance_zombie_scroll()
    {
        if (_zombie_body_clip == null || !_zombie_body_clip.Visible || _zombie_bar == null || _zombie_bar.disabled)
        {
            return;
        }
        if (Mathf.Abs(_zombie_scroll_amount) < 0.001f)
        {
            return;
        }
        _zombie_scroll += _zombie_scroll_amount * (1.0f + Mathf.Abs(_zombie_scroll_amount) * 0.1f);
        _zombie_scroll_amount *= 0.9f;
        _apply_zombie_scroll();
    }

    private void _on_zombie_body_gui_input(InputEvent @event)
    {
        if (@event is not InputEventMouseButton button || !button.Pressed)
        {
            return;
        }
        if (button.ButtonIndex == MouseButton.WheelUp)
        {
            _zombie_scroll_amount = Mathf.Clamp(_zombie_scroll_amount - 0.5f, -3.0f, 3.0f);
            GetViewport().SetInputAsHandled();
        }
        else if (button.ButtonIndex == MouseButton.WheelDown)
        {
            _zombie_scroll_amount = Mathf.Clamp(_zombie_scroll_amount + 0.5f, -3.0f, 3.0f);
            GetViewport().SetInputAsHandled();
        }
    }

    private void _on_zombie_bar_scrolled(float value)
    {
        _zombie_scroll = value;
        _zombie_scroll_amount = 0.0f;
        _apply_zombie_scroll();
    }

    private Vector2 _zombie_position(int index)
    {
        if (ALMANAC_ZOMBIES[index] == ZOMBIE_BOSS)
        {
            return ZOMBIE_BOSS_POSITION;
        }
        return ZOMBIE_GRID_ORIGIN + new Vector2(
            (float)(index % 5) * ZOMBIE_GRID_STEP.X, (float)(index / 5) * ZOMBIE_GRID_STEP.Y);
    }

    private int _zombie_hit_test(Vector2 mouse)
    {
        if (!_zombie_layer.Visible)
        {
            return -1;
        }
        foreach (var pair in _zombie_cells)
        {
            var cell = pair.Value;
            if (cell != null && new Rect2(cell.Position, cell.Size).HasPoint(mouse))
            {
                return pair.Key;
            }
        }
        return -1;
    }

    private void _update_zombie_hover(int index)
    {
        if (index == _hover_zombie)
        {
            return;
        }
        if (_hover_zombie >= 0 && _zombie_cells.TryGetValue(_hover_zombie, out var old_cell))
        {
            var glow = old_cell.GetNodeOrNull<TextureRect>("Glow");
            if (glow != null)
            {
                glow.Visible = false;
            }
        }
        _hover_zombie = index;
        if (index >= 0 && _zombie_cells.TryGetValue(index, out var cell))
        {
            var glow = cell.GetNodeOrNull<TextureRect>("Glow");
            if (glow != null)
            {
                glow.Visible = true;
            }
        }
    }
    //endregion

    //region 僵尸解锁口径（照 `AlmanacDialog::ZombieIsShown / ZombieHasDescription / ZombieHasSilhouette`）
    /// <summary>原版 `LawnApp::CanSpawnYetis()`：通关一轮，且第二轮打到雪人关（或已经通关两轮）</summary>
    private bool _can_spawn_yetis(PlayerProfile profile)
    {
        if (profile == null)
        {
            return false;
        }
        return profile.finished_adventure >= 1
            && (profile.finished_adventure >= 2 || profile.level >= 40);
    }

    /// <summary>雪人「剪影」：还不能刷出来，但已经知道它存在（通关一周目 / 打到 2-10 之后）</summary>
    private bool _zombie_is_silhouette(StringName zombie_id, PlayerProfile profile)
    {
        if (zombie_id != ZOMBIE_YETI || profile == null || _can_spawn_yetis(profile))
        {
            return false;
        }
        return profile.finished_adventure >= 1 || profile.level > 40;
    }

    /// <summary>窗口里有没有这只僵尸（没解锁画空白格）</summary>
    private bool _zombie_is_shown(StringName zombie_id, PlayerProfile profile)
    {
        if (profile == null)
        {
            return true;
        }
        if (zombie_id == ZOMBIE_YETI)
        {
            return _can_spawn_yetis(profile) || _zombie_is_silhouette(zombie_id, profile);
        }
        if (profile.creator_mode || profile.finished_adventure >= 1)
        {
            return true;
        }
        var def = ZombieRegistry.find(ModLoader.Instance.registries, zombie_id);
        var start = def != null ? def.starting_level : 0;
        if (start <= 0)
        {
            return true;
        }
        return start <= profile.level
            && (start != profile.level || Array.IndexOf(SPAWN_ONLY, zombie_id) < 0
                || profile.has_defeated_zombie(zombie_id));
    }

    /// <summary>窗口里有没有描述文字（没遇到就只画「尚未遇到」）</summary>
    private bool _zombie_has_description(StringName zombie_id, PlayerProfile profile)
    {
        if (profile == null)
        {
            return true;
        }
        var def = ZombieRegistry.find(ModLoader.Instance.registries, zombie_id);
        var start = def != null ? def.starting_level : 0;
        if (zombie_id == ZOMBIE_YETI)
        {
            if (!_can_spawn_yetis(profile))
            {
                return false;
            }
            if (profile.finished_adventure >= 2)
            {
                return true;
            }
        }
        else if (profile.creator_mode || profile.finished_adventure >= 1)
        {
            return true;
        }
        if (start <= 0)
        {
            return true;
        }
        return start <= profile.level
            && (start != profile.level || profile.has_defeated_zombie(zombie_id));
    }
    //endregion

    //region 角色实例 / 动画
    private void _clear_characters()
    {
        foreach (var node in new Node[] { _plant_animator, _zombie_animator })
        {
            if (node != null && IsInstanceValid(node))
            {
                node.QueueFree();
            }
        }
        foreach (var node in _followers)
        {
            if (node != null && IsInstanceValid(node))
            {
                node.QueueFree();
            }
        }
        foreach (var shadow in _shadows)
        {
            if (shadow != null && IsInstanceValid(shadow))
            {
                shadow.QueueFree();
            }
        }
        _shadows.Clear();
        _clear_pool_water();
        _plant_animator = null;
        _zombie_animator = null;
        _followers.Clear();
    }

    /// <summary>给僵尸加一块脚底影子（原版 `DrawZombies()` 在 `Draw()` 前调 `DrawShadow()`）</summary>
    private void _add_zombie_shadow(Node parent, StringName zombie_id, Vector2 body_position)
    {
        // 原版这四种不画影子：蹦极（吊着）/ 僵王 / 冰车 / 投石车
        if (zombie_id == ZOMBIE_BUNGEE || zombie_id == ZOMBIE_BOSS
            || zombie_id == ZOMBIE_ZOMBONI || zombie_id == ZOMBIE_CATAPULT)
        {
            return;
        }
        var profile = ShadowProfile.for_zombie(zombie_id);
        if (profile == null || !profile.visible)
        {
            return;
        }
        var shadow = new ShadowSprite { Name = "Shadow" };
        parent.AddChild(shadow);
        shadow.apply(profile);
        shadow.set_night(false);
        shadow.Position += body_position;
        _shadows.Add(shadow);
    }

    /// <summary>缩略图 / 卡面口径：定格在原版缓存用的那一帧（默认待机，蹦蹦 / 舞者系有专用姿势）</summary>
    private void _play_static(ZombieAnimator animator, ZombieDef def)
    {
        if (def == null)
        {
            return;
        }
        var anim_name = def.get_animation_name(ZombieDef.ROLE_IDLE);
        if (def.id == "pvz:pogo")
        {
            anim_name = new StringName(def.reanim_name + "_pogo");
        }
        else if (def.id == "pvz:dancer")
        {
            anim_name = new StringName(def.reanim_name + "_moonwalk");
        }
        else if (def.id == "pvz:backup_dancer")
        {
            // 原版 `anim_armraise` 定格在 0.5 秒
            animator.play(new StringName(def.reanim_name + "_armraise"), false, 1.0f, 0.5f);
            animator.set_frozen(true);
            return;
        }
        else if (def.id == "pvz:imp")
        {
            // 小鬼没有 `anim_idle`：`idle` 的别名表会掉到 `land`（被扔出来那段），第 0 帧还在半空。
            // 原版缓存图是站姿，和卡面（`ZombieCardData` 那只点名 `walk`）保持一致。
            anim_name = def.get_animation_name(ZombieDef.ROLE_WALK);
        }
        if (anim_name.ToString().Length == 0)
        {
            anim_name = def.get_animation_name(ZombieDef.ROLE_WALK);
        }
        if (anim_name.ToString().Length == 0)
        {
            return;
        }
        animator.play_static(anim_name);
    }

    /// <summary>展示页动画：原版图鉴里的僵尸不在棋盘上，播 idle / idle2；三种只有专用动作的走覆盖表</summary>
    private void _play_zombie_detail(ZombieAnimator animator, ZombieDef def)
    {
        if (def == null)
        {
            return;
        }
        if (def.id == ZOMBIE_ZOMBONI)
        {
            animator.play(new StringName(def.reanim_name + "_drive"), true, 1.0f);
        }
        else if (def.id == ZOMBIE_BUNGEE)
        {
            animator.play(new StringName(def.reanim_name + "_drop"), true, 2.0f);
        }
        else if (def.id == ZOMBIE_CATAPULT)
        {
            animator.play(new StringName(def.reanim_name + "_idle"), true, 8.0f / 12.0f);
        }
        else
        {
            animator.play_idle();
        }
    }

    /// <summary>节点在某坐标系下的实际画面包围盒（只算可见、有贴图的 `Sprite2D`）</summary>
    private Rect2 _bounds_in(CanvasItem space, Node2D root)
    {
        var result = new Rect2();
        var first = true;
        var inv = space.GetGlobalTransform().AffineInverse();
        if (root is ReanimAnimator animator)
        {
            Rect2 world = animator.get_visible_bounds_global();
            if (world.Size.X <= 0.0f || world.Size.Y <= 0.0f)
            {
                return result;
            }
            var xf = inv;
            var rect = _transformed_rect(xf, world);
            return rect;
        }
        foreach (var child in root.FindChildren("*", "Sprite2D", true, false))
        {
            var sprite = child as Sprite2D;
            if (sprite == null || !sprite.Visible || sprite.Texture == null)
            {
                continue;
            }
            var xf = inv * sprite.GetGlobalTransform();
            var rect = _transformed_rect(xf, sprite.GetRect());
            result = first ? rect : result.Merge(rect);
            first = false;
        }
        return result;
    }

    private Rect2 _transformed_rect(Transform2D xf, Rect2 rect)
    {
        var p0 = xf * rect.Position;
        var p1 = xf * new Vector2(rect.End.X, rect.Position.Y);
        var p2 = xf * rect.End;
        var p3 = xf * new Vector2(rect.Position.X, rect.End.Y);
        var min_x = Mathf.Min(Mathf.Min(p0.X, p1.X), Mathf.Min(p2.X, p3.X));
        var min_y = Mathf.Min(Mathf.Min(p0.Y, p1.Y), Mathf.Min(p2.Y, p3.Y));
        var max_x = Mathf.Max(Mathf.Max(p0.X, p1.X), Mathf.Max(p2.X, p3.X));
        var max_y = Mathf.Max(Mathf.Max(p0.Y, p1.Y), Mathf.Max(p2.Y, p3.Y));
        return new Rect2(new Vector2(min_x, min_y), new Vector2(max_x - min_x, max_y - min_y));
    }
    //endregion

    /// <summary>字典取 Vector2（缺省 (0,0)），对应源版 `DICT.get(id, Vector2.ZERO)`</summary>
    private static Vector2 _offset(Dictionary<string, Vector2> table, StringName id)
    {
        return table.TryGetValue(id.ToString(), out var value) ? value : Vector2.Zero;
    }

    /// <summary>`pvz:normal` → `normal`（对应源版 `String(id).get_slice(":", 1)`）</summary>
    private static string _local_id(StringName id)
    {
        var text = id.ToString();
        var colon = text.IndexOf(':');
        return colon >= 0 ? text.Substring(colon + 1) : text;
    }
}
