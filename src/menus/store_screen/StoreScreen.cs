using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 商店（原版 `StoreScreen`，实现见 `Lawn/Widget/StoreScreen.cpp`）
///
/// **只上架已经能用的商品**：`STORE_CATALOG` 里没有的货，货架上就没有格子。
/// 现在上架「卡片槽扩充」（4 档，写 `PlayerProfile.card_slot_upgrades`）、
/// 「泳池清洁车」（写 `PlayerProfile.pool_cleaner`）、
/// 「屋顶清洁车」（写 `PlayerProfile.roof_cleaner`）、
/// 「钉耙」（写 `PlayerProfile.rake_stock`，买一次 3 把）、
/// 「坚果愈合术」（写 `PlayerProfile.wall_nut_first_aid`）、
/// **9 张植物升级卡**（写 `PlayerProfile.upgrade_plants`）以及花园两页（写 `GardenSave`，
/// 只在 `PlayerProfile.is_garden_unlocked()` 之后上架）。
///
/// 坐标照 C++：
///   · 商品 8 格：第 0~3 格 `(422 + 74*i, 206)`；第 4~7 格 `(372 + 74*(i-4), 310)`
///     （`STORESCREEN_ITEMSIZE = 74`，不是 66；点击框 `Rect(x, y, 50, 87)`）
///   · 金币库 `(650,559)` 128x31，页码 `(470,500)`
///
/// 购买流程照原版 `PurchaseItem()`：先判「买不起」弹提示，再弹「是 / 否」确认；
/// 确认后扣钱、记档、落盘、刷新货架，并弹「更多卡片槽」的结果框。
///
/// 换页动画照原版 `mHatchTimer`：按一下就把 page 改掉、车厢**关上**并抖 0.15 秒、
/// 广播 `SOUND_HATCHBACK_CLOSE`，0.5 秒后车厢重新打开露出新一页的货（期间三个按钮全禁）。
///
/// 移植自 `src/menus/store_screen/store_screen.gd`（`extends Control`）。
/// </summary>
public partial class StoreScreen : Control
{
    public const string START_MENU_SCENE = "res://src/menus/start_menu/start_menu.tscn";

    public const string SFX_TAP = "res://pak/sounds/tap.ogg";
    public const string SFX_GRAVEBUTTON = "res://pak/sounds/gravebutton.ogg";
    public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

    /// <summary>换页时关车厢的声音（原版 `SOUND_HATCHBACK_CLOSE`）</summary>
    public const string SFX_HATCH_CLOSE = "res://pak/sounds/hatchback_close.ogg";

    /// <summary>原版 `NUM_STORE_PAGES`（升级 / 植物 / 花园 1 / 花园 2）；本作只保留有商品的页，页数按实际上架表算</summary>
    public const int PAGE_COUNT = 4;

    /// <summary>商品格：前 4 格一排在上，后 4 格一排在下（`STORESCREEN_ITEMOFFSET_*` / `STORESCREEN_ITEMSIZE`）</summary>
    public static readonly Vector2 SLOT_SIZE = new(67.0f, 89.0f);

    public static readonly Vector2 SLOT_ROW1_ORIGIN = new(422.0f, 206.0f);
    public static readonly Vector2 SLOT_ROW2_ORIGIN = new(372.0f, 310.0f);
    public const float SLOT_STEP = 74.0f;

    /// <summary>点击框（原版 `Rect(aItemX, aItemY, 50, 87)`）</summary>
    public static readonly Vector2 CLICK_SIZE = new(50.0f, 87.0f);

    /// <summary>商品 id（购买记录：卡片槽 = `PlayerProfile.card_slot_upgrades`，……，紫卡 = `PlayerProfile.upgrade_plants`）</summary>
    public static readonly StringName ITEM_PACKET_UPGRADE = "packet_upgrade";

    public static readonly StringName ITEM_POOL_CLEANER = "pool_cleaner";
    public static readonly StringName ITEM_ROOF_CLEANER = "roof_cleaner";
    public static readonly StringName ITEM_RAKE = "rake";
    public static readonly StringName ITEM_FIRST_AID = "wall_nut_first_aid";
    public static readonly StringName ITEM_PLANT_GATLING = "plant_gatling_pea";

    /// <summary>其余八张紫卡（原版 `STORE_ITEM_PLANT_*`）</summary>
    public static readonly StringName ITEM_PLANT_TWIN_SUNFLOWER = "plant_twin_sunflower";

    public static readonly StringName ITEM_PLANT_GLOOM_SHROOM = "plant_gloom_shroom";
    public static readonly StringName ITEM_PLANT_CATTAIL = "plant_cattail";
    public static readonly StringName ITEM_PLANT_WINTER_MELON = "plant_winter_melon";
    public static readonly StringName ITEM_PLANT_GOLD_MAGNET = "plant_gold_magnet";
    public static readonly StringName ITEM_PLANT_SPIKE_ROCK = "plant_spike_rock";
    public static readonly StringName ITEM_PLANT_COB_CANNON = "plant_cob_cannon";
    public static readonly StringName ITEM_PLANT_IMITATER = "plant_imitater";

    /// <summary>花园两页（原版 Store 的第 3 / 4 页）；`garden` 标记的货只在花园解锁后上架</summary>
    public static readonly StringName ITEM_GARDEN_GOLD_CAN = "garden_gold_can";

    public static readonly StringName ITEM_GARDEN_FERTILIZER = "garden_fertilizer";
    public static readonly StringName ITEM_GARDEN_BUG_SPRAY = "garden_bug_spray";
    public static readonly StringName ITEM_GARDEN_PHONOGRAPH = "garden_phonograph";
    public static readonly StringName ITEM_GARDEN_GLOVE = "garden_glove";
    public static readonly StringName ITEM_GARDEN_MUSHROOM = "garden_mushroom";
    public static readonly StringName ITEM_GARDEN_AQUARIUM = "garden_aquarium";
    public static readonly StringName ITEM_GARDEN_SNAIL = "garden_snail";
    public static readonly StringName ITEM_GARDEN_TREE = "garden_tree";
    public static readonly StringName ITEM_GARDEN_TREE_FOOD = "garden_tree_food";
    public static readonly StringName ITEM_GARDEN_MARIGOLD = "garden_marigold";

    /// <summary>原版 zen1 页上是三个独立的金盏花货位（每个每天限买一盆）</summary>
    public static readonly StringName[] ITEM_GARDEN_MARIGOLDS =
    {
        "garden_marigold_1", "garden_marigold_2", "garden_marigold_3",
    };

    public static readonly StringName ITEM_GARDEN_WHEELBARROW = "garden_wheelbarrow";

    /// <summary>花园商品的图标 / 尺寸 / 落点（原版也是把道具贴图直接画在货架上）</summary>
    public static readonly Dictionary<string, (string path, Vector2 size, Vector2 offset)> GARDEN_ICONS = new()
    {
        ["garden_gold_can"] = ("res://pak/images/WateringCanGold.png", new Vector2(65.0f, 65.0f), new Vector2(-7.0f, 7.0f)),
        ["garden_fertilizer"] = ("res://pak/images/Fertilizer.png", new Vector2(65.0f, 65.0f), new Vector2(-7.0f, 7.0f)),
        ["garden_bug_spray"] = ("res://pak/images/bug_spray.png", new Vector2(60.0f, 60.0f), new Vector2(-4.0f, 9.0f)),
        ["garden_phonograph"] = ("res://pak/images/Phonograph.png", new Vector2(60.0f, 60.0f), new Vector2(-2.0f, 9.0f)),
        ["garden_glove"] = ("res://pak/images/Zen_GardenGlove.png", new Vector2(65.0f, 65.0f), new Vector2(-7.0f, 7.0f)),
        ["garden_mushroom"] = ("res://pak/images/Store_MushroomGardenIcon.png", new Vector2(64.0f, 64.0f), new Vector2(-2.0f, 6.0f)),
        ["garden_aquarium"] = ("res://pak/images/Store_AquariumGardenIcon.png", new Vector2(64.0f, 64.0f), new Vector2(-2.0f, 6.0f)),
        ["garden_snail"] = ("res://pak/reanim/Stinky_turn3.png", new Vector2(58.0f, 58.0f), new Vector2(0.0f, 8.0f)),
        ["garden_tree"] = ("res://pak/images/Store_TreeOfWisdomIcon.png", new Vector2(62.0f, 62.0f), new Vector2(-1.0f, 5.0f)),
        ["garden_tree_food"] = ("res://pak/images/TreeFood.png", new Vector2(62.0f, 62.0f), new Vector2(-1.0f, 7.0f)),
        // 金盏花不是贴图：原版对 `STORE_ITEM_POTTED_MARIGOLD_*` 走 `DrawPottedPlantIcon()`，
        // 画的是带盆的整棵幼苗（0.7 倍）。这里只占个 key —— 价格 / 售罄 / 购买仍按它判定，
        // 图标由 `_add_marigold_icon()` 装配 `GardenPlant`。
        ["garden_marigold"] = ("", Vector2.Zero, Vector2.Zero),
        ["garden_wheelbarrow"] = ("res://pak/images/Zen_WheelBarrow.png", new Vector2(70.0f, 56.0f), new Vector2(-6.0f, 10.0f)),
    };

    static StoreScreen()
    {
        foreach (var id in ITEM_GARDEN_MARIGOLDS)
        {
            GARDEN_ICONS[id] = GARDEN_ICONS["garden_marigold"];
        }
    }

    /// <summary>商品图标底图的透明度：原版 `SetColor(255,255,255,32)`（32/255）</summary>
    public const float ICON_ALPHA = 32.0f / 255.0f;

    /// <summary>
    /// 金盏花货位的盆栽缩放：原版 `ZenGarden::DrawPottedPlantIcon()` 写死 `DrawPottedPlant(..., 0.7f, true)`。
    /// </summary>
    public const float MARIGOLD_ICON_SCALE = 0.7f;

    /// <summary>
    /// 金盏花货位里盆栽原点（`GardenPlant` 的「格子左上角」）的落点：0.7 倍下盆底
    /// = 18 + 72×0.7 ≈ 68，刚好压在价签上沿；横向把 75×0.7 的格子居中进 67 宽的货位。
    /// </summary>
    public static readonly Vector2 MARIGOLD_ICON_POSITION = new(7.0f, 18.0f);

    /// <summary>悬停高亮：原版再加一层 additive 96；这里用提高 alpha 近似</summary>
    public const float ICON_ALPHA_HOVER = 0.55f;

    /// <summary>货架可以点之前的等待（原版 `mStoreTime &gt;= 120` tick = 1.2 秒）</summary>
    public const float INTERACT_UNLOCK_SECONDS = 1.2f;

    /// <summary>招牌滑入时长（原版 `TodAnimateCurve(50, 110, ..., -150, 0)` ≈ 0.6 秒）</summary>
    public const float SIGN_SLIDE_SECONDS = 0.6f;

    /// <summary>换页动画：原版 `mHatchTimer = 50` tick @100Hz，车厢关着 0.5 秒再开</summary>
    public const float HATCH_TURN_SECONDS = 0.5f;

    /// <summary>关箱那一下的抖动：原版 `mHatchTimer &gt; 35` 的 15 tick（0.15 秒）里每 tick `mShakeY = RandRangeInt(1, 3)`</summary>
    public const float HATCH_SHAKE_SECONDS = 0.15f;

    public const string DIALOG_BG = "res://assets/image/ui/ui_common/dialog_BG.png";
    public const string BUTTON_BG = "res://assets/image/ui/ui_common/button_BG.png";
    public const string UI_FONT = "res://assets/fonts/方正少儿_GBK.ttf";

    /// <summary>一件上架商品（原版 `STORE_CATALOG` 的一条）</summary>
    public sealed class StoreItem
    {
        public StringName id;
        public int page;
        public int slot;

        /// <summary>花园货：只有 `PlayerProfile.is_garden_unlocked()` 之后才上架</summary>
        public bool garden;
    }

    /// <summary>
    /// 上架表：**只有已经做完的商品才写在这里**。page / slot 是货架上的位置（8 格一页）。
    ///
    /// 9 张紫卡的货位照原版 `gStoreItemSpots`：第 1 页 4~7 格、第 2 页 0~4 格，
    /// 坚果愈合术是第 2 页第 5 格；屋顶清洁车照原版占第 1 页第 3 格。
    /// 花园两页（盆栽 / 肥料 / 水壶 / 蘑菇园 / 水族馆 / 蜗牛 / 智慧树）是第 3 / 4 页，`garden` 标记。
    /// </summary>
    public static readonly StoreItem[] STORE_CATALOG =
    {
        new() { id = ITEM_PACKET_UPGRADE, page = 0, slot = 0 },
        new() { id = ITEM_POOL_CLEANER, page = 0, slot = 1 },
        new() { id = ITEM_RAKE, page = 0, slot = 2 },
        new() { id = ITEM_ROOF_CLEANER, page = 0, slot = 3 },
        new() { id = ITEM_PLANT_GATLING, page = 0, slot = 4 },
        new() { id = ITEM_PLANT_TWIN_SUNFLOWER, page = 0, slot = 5 },
        new() { id = ITEM_PLANT_GLOOM_SHROOM, page = 0, slot = 6 },
        new() { id = ITEM_PLANT_CATTAIL, page = 0, slot = 7 },
        new() { id = ITEM_PLANT_SPIKE_ROCK, page = 1, slot = 0 },
        new() { id = ITEM_PLANT_GOLD_MAGNET, page = 1, slot = 1 },
        new() { id = ITEM_PLANT_WINTER_MELON, page = 1, slot = 2 },
        new() { id = ITEM_PLANT_COB_CANNON, page = 1, slot = 3 },
        new() { id = ITEM_PLANT_IMITATER, page = 1, slot = 4 },
        new() { id = ITEM_FIRST_AID, page = 1, slot = 5 },
        // 花园两页照原版 zen1 / zen2 的货位：第三页 8 格（金盏花 ×3 → 手套），
        // 第四页 6 格（蘑菇园 / 水族馆 / 独轮车 / 蜗牛 / 智慧树 / 树肥料）
        new() { id = ITEM_GARDEN_MARIGOLDS[0], page = 2, slot = 0, garden = true },
        new() { id = ITEM_GARDEN_MARIGOLDS[1], page = 2, slot = 1, garden = true },
        new() { id = ITEM_GARDEN_MARIGOLDS[2], page = 2, slot = 2, garden = true },
        new() { id = ITEM_GARDEN_GOLD_CAN, page = 2, slot = 3, garden = true },
        new() { id = ITEM_GARDEN_FERTILIZER, page = 2, slot = 4, garden = true },
        new() { id = ITEM_GARDEN_BUG_SPRAY, page = 2, slot = 5, garden = true },
        new() { id = ITEM_GARDEN_PHONOGRAPH, page = 2, slot = 6, garden = true },
        new() { id = ITEM_GARDEN_GLOVE, page = 2, slot = 7, garden = true },
        new() { id = ITEM_GARDEN_MUSHROOM, page = 3, slot = 0, garden = true },
        new() { id = ITEM_GARDEN_AQUARIUM, page = 3, slot = 1, garden = true },
        new() { id = ITEM_GARDEN_WHEELBARROW, page = 3, slot = 2, garden = true },
        new() { id = ITEM_GARDEN_SNAIL, page = 3, slot = 3, garden = true },
        new() { id = ITEM_GARDEN_TREE, page = 3, slot = 4, garden = true },
        new() { id = ITEM_GARDEN_TREE_FOOD, page = 3, slot = 5, garden = true },
    };

    /// <summary>买紫卡的结果框文案（原版 `LawnMessageBox` 的 2000~2008 号消息）</summary>
    public static readonly Dictionary<string, string[]> PLANT_UPGRADE_MESSAGES = new()
    {
        ["pvz:gatling_pea"] = new[] { "机枪射手！", "机枪射手已经加入你的卡组。选卡时把它带上，它一轮能连发 4 颗豌豆。" },
        ["pvz:twin_sunflower"] = new[] { "双胞向日葵！", "双胞向日葵已经加入你的卡组。它每一轮会冒出两颗阳光。" },
        ["pvz:gloom_shroom"] = new[] { "多嘴小蘑菇！", "多嘴小蘑菇已经加入你的卡组。它朝四面八方喷浓烟，上下三行一起照顾。" },
        ["pvz:cattail"] = new[] { "猫尾草！", "猫尾草已经加入你的卡组。种在水上，它发射的尖刺会追着僵尸跑，气球也打得下来。" },
        ["pvz:winter_melon"] = new[] { "冰西瓜！", "冰西瓜已经加入你的卡组。砸中一群僵尸，还会把它们冻得走不动。" },
        ["pvz:gold_magnet"] = new[] { "吸金菇！", "吸金菇已经加入你的卡组。它会自己把场上的钱吸进钱袋，不用再一个个点。" },
        ["pvz:spike_rock"] = new[] { "钢地刺！", "钢地刺已经加入你的卡组。它比地刺扎得更狠、扛得更久，还能扎破冰车的轮胎。" },
        ["pvz:cob_cannon"] = new[] { "玉米加农炮！", "玉米加农炮已经加入你的卡组。先点炮身、再点落点，一炮就能清掉一大片僵尸。" },
        ["pvz:imitater"] = new[] { "模仿者！", "模仿者已经加入你的卡组。带上它，你可以把任意一张卡再复制一张。" },
    };

    private Label _page_label;
    private Control _slots;
    private TextureButton _prev_button;
    private TextureButton _next_button;
    private TextureButton _back_button;
    private Label _coin_label;
    private TextureRect _sign;

    /// <summary>开着的车厢（`IMAGE_STORE_CAR`）与掀起的后备箱盖（`IMAGE_STORE_HATCHBACKOPEN`）</summary>
    private TextureRect _car;

    private TextureRect _hatchback;

    /// <summary>关着的车厢（`IMAGE_STORE_CARCLOSED`），只在换页动画里露脸</summary>
    private TextureRect _car_closed;

    /// <summary>
    /// 颁奖屏（25 / 35 / 42 关）进店时寄存的「下一关」：按返回键直接续打这一关。
    /// 0 = 普通进店（返回回主菜单 / 花园，见 `GardenDefs.store_return_scene`）。
    /// 原版 `AwardScreen::StartButtonPressed()` 在 `aLevel == 25/35/42` 时
    /// `ShowStoreScreen() → SetupForIntro() → WaitForResult()`，关掉商店后 `PreNewGame(ADVENTURE)` 续打。
    /// </summary>
    public static int award_next_level = 0;

    /// <summary>当前页在本作「有商品的页」列表里的下标</summary>
    private int _page = 0;

    /// <summary>每页的商品：只收有商品的页</summary>
    private readonly List<List<StoreItem>> _pages = new();

    /// <summary>招牌滑入结束前 / 进店 1.2 秒内不吃点击（原版 `CanInteractWithButtons()`）</summary>
    private bool _interact_locked = true;

    /// <summary>换页动画进行中（原版 `mHatchTimer &gt; 0`）：车厢关着、货架藏起来、三个钮都禁</summary>
    private bool _turning;

    /// <summary>换页动画已经走了多久（秒）</summary>
    private float _turn_elapsed;

    /// <summary>换页后各按钮该有的禁用态（动画结束再恢复，动画里一律禁）</summary>
    private bool _prev_disabled_after_turn;

    private bool _next_disabled_after_turn;

    /// <summary>抖动目标（车身 + 掀盖 + 三个按钮）和它们的原位（原版 `mShakeX` / `mShakeY`）</summary>
    private readonly List<(Control Node, Vector2 Home)> _shake_targets = new();

    //region 弹窗
    private Control _dialog;
    private ColorRect _dialog_dim;
    private TextureRect _dialog_frame;
    private Label _dialog_title;
    private Label _dialog_body;
    private TextureButton _dialog_ok;
    private TextureButton _dialog_yes;
    private TextureButton _dialog_no;

    /// <summary>「是」按钮的动作（只在确认框里用）</summary>
    private Action _dialog_yes_action = null;
    //endregion

    public override void _Ready()
    {
        // 原版 StoreScreen 沿用主菜单曲（戴夫的主题曲），从禅境花园进商店也会换过来
        SoundManager.Instance.make_sure_music(MusicTracks.MUSIC_TUNE_TITLE_CRAZY_DAVE_MAIN_THEME);
        _page_label = GetNode<Label>("Stage/PageLabel");
        _slots = GetNode<Control>("Stage/Slots");
        _prev_button = GetNode<TextureButton>("Stage/PrevButton");
        _next_button = GetNode<TextureButton>("Stage/NextButton");
        _back_button = GetNode<TextureButton>("Stage/BackButton");
        _coin_label = GetNode<Label>("Stage/CoinLabel");
        _sign = GetNode<TextureRect>("Stage/Sign");
        _car = GetNode<TextureRect>("Stage/Car");
        _car_closed = GetNode<TextureRect>("Stage/CarClosed");
        _hatchback = GetNode<TextureRect>("Stage/HatchbackOpen");
        _shake_targets.Clear();
        foreach (Control node in new Control[] { _car, _car_closed, _hatchback, _prev_button, _next_button, _back_button })
        {
            _shake_targets.Add((node, node.Position));
        }

        _build_pages();
        // 花园 / 智慧树页进店：原版 `aStore->mPage = STORE_PAGE_ZEN1 / ZEN2`，直接落到那一页
        if (GardenDefs.store_open_page >= 0)
        {
            _page = Mathf.Clamp(GardenDefs.store_open_page, 0, Mathf.Max(_pages.Count - 1, 0));
            GardenDefs.store_open_page = -1;
        }
        _prev_button.Pressed += _on_prev_pressed;
        _next_button.Pressed += _on_next_pressed;
        _back_button.Pressed += _on_back_pressed;
        foreach (TextureButton button in new TextureButton[] { _prev_button, _next_button, _back_button })
        {
            button.MouseEntered += () => _play_sfx(SFX_BLEEP);
        }
        _build_dialog();
        _play_sign_intro();
        _refresh_page();
        _unlock_after_intro();
        // 颁奖屏进店（原版 `SetupForIntro()`）：返回键变成「下一关」，关掉商店就续打下一关
        if (award_next_level > 0)
        {
            _set_back_label("下一关");
        }
        // 花园 / 智慧树页进店：原版 `aStore->mBackButton->SetLabel(_S("[STORE_BACK_TO_GAME]"))`
        else if (!string.IsNullOrEmpty(GardenDefs.store_return_scene) && LawnStrings.has("STORE_BACK_TO_GAME"))
        {
            _set_back_label(LawnStrings.get("STORE_BACK_TO_GAME"));
        }
        var profile = UserManager.Instance.get_current_profile();
        Log.Info($"商店：进店（{STORE_CATALOG.Length} 件商品 / {_pages.Count} 页，金币 {(profile != null ? BattleHud.format_money(profile.coins) : "$0")}）");
    }

    /// <summary>`Esc`：有弹窗先关弹窗，否则回主菜单（原版 `StoreScreen::KeyDown`）</summary>
    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey key)
        {
            return;
        }
        if (!key.Pressed || key.Echo)
        {
            return;
        }
        if (key.Keycode != Key.Escape)
        {
            return;
        }
        if (_dialog != null && _dialog.Visible)
        {
            _close_dialog();
        }
        else
        {
            _on_back_pressed();
        }
    }

    //region 换页动画（原版 `mHatchTimer` / `mShakeX` / `mShakeY`）
    /// <summary>
    /// 换页动画计时：原版在 `StoreScreen::Update()` 里每 tick 减 `mHatchTimer`，
    /// 前 15 tick（`&gt; 35`）给车和三个按钮加 `mShakeY = RandRangeInt(1, 3)` 的抖动，
    /// 归零时 `EnableButtons(true)`、车厢重新打开露出新一页的货。
    /// </summary>
    public override void _Process(double delta)
    {
        if (!_turning)
        {
            return;
        }
        _turn_elapsed += (float)delta;
        if (_turn_elapsed < HATCH_SHAKE_SECONDS)
        {
            // `mShakeX` 原版恒 0（抖动分支里被写死），只抖纵向
            var shake = new Vector2(0.0f, (float)GD.RandRange(1, 3));
            foreach (var (node, home) in _shake_targets)
            {
                node.Position = home + shake;
            }
        }
        else
        {
            _restore_shake();
        }
        if (_turn_elapsed >= HATCH_TURN_SECONDS)
        {
            _finish_turn();
        }
    }

    /// <summary>
    /// 翻页：原版 `ButtonDepress()` —— 先按 `SOUND_HATCHBACK_CLOSE`，page 当场改，
    /// `EnableButtons(false)`，`mHatchTimer = 50`；货架要等动画走完才重新出现。
    /// </summary>
    private void _begin_turn(int step)
    {
        if (_turning || _pages.Count < 2)
        {
            return;
        }
        var target = _page + step;
        if (target < 0 || target >= _pages.Count)
        {
            return;
        }
        _turning = true;
        _turn_elapsed = 0.0f;
        _page = target;
        _play_sfx(SFX_HATCH_CLOSE);
        _refresh_page();
        _prev_disabled_after_turn = _prev_button.Disabled;
        _next_disabled_after_turn = _next_button.Disabled;
        _set_hatch_open(false);
        _prev_button.Disabled = true;
        _next_button.Disabled = true;
        _back_button.Disabled = true;
        Log.Info($"商店：换页 → 第 {_page + 1} / {_pages.Count} 页");
    }

    /// <summary>动画走完：车厢重新打开、按钮恢复成这一页该有的样子</summary>
    private void _finish_turn()
    {
        _turning = false;
        _restore_shake();
        _set_hatch_open(true);
        _prev_button.Disabled = _prev_disabled_after_turn;
        _next_button.Disabled = _next_disabled_after_turn;
        _back_button.Disabled = false;
    }

    /// <summary>开箱 / 关箱：原版 `Draw()` 只有 `!mHatchTimer &amp;&amp; mHatchOpen` 才画车身、掀盖和货</summary>
    private void _set_hatch_open(bool open)
    {
        _car.Visible = open;
        _hatchback.Visible = open;
        _slots.Visible = open;
        _car_closed.Visible = !open;
    }

    private void _restore_shake()
    {
        foreach (var (node, home) in _shake_targets)
        {
            node.Position = home;
        }
    }
    //endregion

    //region 货架
    /// <summary>按上架表分页：没有商品的页直接不收（原版也是「这一页不显示就不参与翻页」）</summary>
    private void _build_pages()
    {
        _pages.Clear();
        var profile = UserManager.Instance.get_current_profile();
        for (int page_index = 0; page_index < PAGE_COUNT; page_index++)
        {
            var items = new List<StoreItem>();
            foreach (var item in STORE_CATALOG)
            {
                if (item.garden && (profile == null || !profile.is_garden_unlocked()))
                {
                    continue;
                }
                if (item.page == page_index)
                {
                    items.Add(item);
                }
            }
            if (items.Count > 0)
            {
                _pages.Add(items);
            }
        }
    }

    /// <summary>招牌从屏幕上方滑到原位（原版 `Draw()` 的 `aStoreSignPosY`）</summary>
    private void _play_sign_intro()
    {
        var home = _sign.Position;
        _sign.Position = home + new Vector2(0.0f, -150.0f);
        var tween = CreateTween();
        tween.TweenProperty(_sign, "position", home, SIGN_SLIDE_SECONDS)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
    }

    /// <summary>进店 1.2 秒后货架才可点（原版 `CanInteractWithButtons()`）；用 Timer 而不是 await</summary>
    private void _unlock_after_intro()
    {
        var timer = new Timer { OneShot = true, WaitTime = INTERACT_UNLOCK_SECONDS };
        AddChild(timer);
        timer.Timeout += () => _interact_locked = false;
        timer.Start();
    }

    private void _refresh_page()
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null)
        {
            _coin_label.Text = "$0";
            _clear_slots();
            return;
        }
        _coin_label.Text = BattleHud.format_money(profile.coins);
        _clear_slots();
        if (_pages.Count == 0)
        {
            _page_label.Visible = false;
            _prev_button.Disabled = true;
            _next_button.Disabled = true;
            return;
        }
        _page = Mathf.Clamp(_page, 0, _pages.Count - 1);
        var items = _pages[_page];
        for (int i = 0; i < items.Count; i++)
        {
            _slots.AddChild(_create_item_slot(items[i], i, profile));
        }
        // 页码只在多页时显示（原版只有一页时连页码都不画）
        var multiple = _pages.Count > 1;
        _page_label.Visible = multiple;
        if (multiple)
        {
            _page_label.Text = $"第 {_page + 1} / {_pages.Count} 页";
        }
        _prev_button.Disabled = !multiple || _page <= 0;
        _next_button.Disabled = !multiple || _page >= _pages.Count - 1;
    }

    private void _clear_slots()
    {
        foreach (Node child in _slots.GetChildren())
        {
            _slots.RemoveChild(child);
            child.QueueFree();
        }
    }

    /// <summary>
    /// 摆一件商品：图标（原版 packet upgrade 是半透明底图 + 槽数文字）、价签、
    /// 售罄字样、点击框。所有子节点按原版 `DrawItemIcon()` / `DrawItem()` 的偏移摆。
    /// </summary>
    private Control _create_item_slot(StoreItem item, int index, PlayerProfile profile)
    {
        var item_id = item.id;
        var root = new Control
        {
            Name = $"Item_{item_id}",
            Size = SLOT_SIZE,
            Position = _slot_position(index),
            MouseFilter = MouseFilterEnum.Pass,
        };

        var icon = new TextureRect
        {
            Position = new Vector2(-7.0f, 7.0f),
            Size = new Vector2(65.0f, 65.0f),
            StretchMode = TextureRect.StretchModeEnum.Keep,
            MouseFilter = MouseFilterEnum.Ignore,
            Modulate = new Color(1.0f, 1.0f, 1.0f, ICON_ALPHA),
        };
        root.AddChild(icon);

        if (item_id == ITEM_POOL_CLEANER)
        {
            // 原版 `DrawItemIcon()`：清洁车图标是实色，落点 `(aPosX + 1, aPosY + 7)`
            icon.Texture = AssetRegistry.get_texture("res://pak/images/icon_poolcleaner.png");
            icon.Position = new Vector2(1.0f, 7.0f);
            icon.Size = new Vector2(47.0f, 64.0f);
            icon.Modulate = Colors.White;
        }
        else if (item_id == ITEM_ROOF_CLEANER)
        {
            // 原版 `DrawItemIcon()`：屋顶清洁车图标实色，落点 `(aPosX, aPosY + 28)`，原图 56x43
            icon.Texture = AssetRegistry.get_texture("res://pak/images/icon_roofcleaner.png");
            icon.Position = new Vector2(0.0f, 28.0f);
            icon.Size = new Vector2(56.0f, 43.0f);
            icon.Modulate = Colors.White;
        }
        else if (item_id == ITEM_RAKE)
        {
            // 原版：钉耙图标实色，落点 `(aPosX - 5, aPosY + 10)`，60x61
            icon.Texture = AssetRegistry.get_texture("res://pak/images/icon_rake.png");
            icon.Position = new Vector2(-5.0f, 10.0f);
            icon.Size = new Vector2(60.0f, 61.0f);
            icon.Modulate = Colors.White;
        }
        else if (item_id == ITEM_FIRST_AID)
        {
            // 原版 `DrawItemIcon()`：`IMAGE_STORE_FIRSTAIDWALLNUTICON` 实色，落点 `(aPosX - 1, aPosY + 13)`，原图 50x57
            icon.Texture = AssetRegistry.get_texture("res://pak/images/Store_FirstAidWallnutIcon.png");
            icon.Position = new Vector2(-1.0f, 13.0f);
            icon.Size = new Vector2(50.0f, 57.0f);
            icon.Modulate = Colors.White;
        }
        else if (!_is_empty_id(_item_plant_id(item_id)))
        {
            // 原版 `DrawItemIcon()` 走 `DrawSeedPacket()`：整张紫卡原样画在格子上（50x70）
            icon.Visible = false;
            var card = CardRegistry.find(ModLoader.Instance.registries, _item_plant_id(item_id));
            var packet = AssetRegistry.instantiate("res://src/battle/card/seed_packet_ui.tscn") as SeedPacketWidget;
            if (packet != null && card != null)
            {
                root.AddChild(packet);
                packet.Position = Vector2.Zero;
                // `SeedPacketWidget` 用 `@onready` 拿子节点，得等 root 进树后才能 setup
                var captured_card = card;
                root.Ready += () =>
                {
                    packet.setup(-1, captured_card);
                    packet.set_chooser_mode();
                };
            }
        }
        else if (_is_marigold(item_id))
        {
            // 原版 `StoreScreen::DrawItemIcon()`：`STORE_ITEM_POTTED_MARIGOLD_*` 不走贴图，
            // 走 `mApp->mZenGarden->DrawPottedPlantIcon(g, aPosX, aPosY, &mPottedPlantSpecs)`，
            // 即 `DrawPottedPlant(..., 0.7f, true)` —— 连盆画整棵幼苗。
            icon.Visible = false;
            _add_marigold_icon(root);
        }
        else if (GARDEN_ICONS.TryGetValue(item_id.ToString(), out var garden))
        {
            // 花园道具：实色贴图，直接按原版图标大小画
            icon.Texture = AssetRegistry.get_texture(garden.path);
            icon.Position = garden.offset;
            icon.Size = garden.size;
            icon.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            icon.Modulate = Colors.White;
        }
        else
        {
            icon.Texture = AssetRegistry.get_texture("res://pak/images/Store_PacketUpgrade.png");
            var slot_text = new Label
            {
                Text = $"{Math.Min(profile.get_card_slot_num() + 1, PlayerProfile.MAX_CARD_SLOT_NUM)}\n卡片槽",
                Position = new Vector2(0.0f, 6.0f),
                Size = new Vector2(55.0f, 70.0f),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            var font = AssetRegistry.get_font(UI_FONT);
            if (font != null)
            {
                slot_text.AddThemeFontOverride("font", font);
            }
            slot_text.AddThemeFontSizeOverride("font_size", 16);
            slot_text.AddThemeColorOverride("font_color", Colors.White);
            slot_text.AddThemeColorOverride("font_outline_color", new Color(0.1f, 0.1f, 0.1f, 1.0f));
            slot_text.AddThemeConstantOverride("outline_size", 3);
            root.AddChild(slot_text);
        }

        var price_tag = new TextureRect
        {
            Texture = AssetRegistry.get_texture("res://pak/images/Store_PriceTag.png"),
            Position = new Vector2(-3.0f, 70.0f),
            Size = new Vector2(56.0f, 17.0f),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        root.AddChild(price_tag);

        var price_label = new Label
        {
            Text = BattleHud.format_money(_item_price(profile, item_id)),
            Size = price_tag.Size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var price_font = AssetRegistry.get_font(UI_FONT);
        if (price_font != null)
        {
            price_label.AddThemeFontOverride("font", price_font);
        }
        price_label.AddThemeFontSizeOverride("font_size", 12);
        price_label.AddThemeColorOverride("font_color", Colors.Black);
        price_tag.AddChild(price_label);

        var sold_out = new Label
        {
            Text = "售罄",
            Position = Vector2.Zero,
            Size = CLICK_SIZE,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var sold_font = AssetRegistry.get_font(UI_FONT);
        if (sold_font != null)
        {
            sold_out.AddThemeFontOverride("font", sold_font);
        }
        sold_out.AddThemeFontSizeOverride("font_size", 16);
        sold_out.AddThemeColorOverride("font_color", new Color(1.0f, 0.0f, 0.0f, 1.0f));
        sold_out.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 1.0f));
        sold_out.AddThemeConstantOverride("outline_size", 3);
        sold_out.Visible = _is_sold_out(profile, item_id);
        root.AddChild(sold_out);

        var button = new Button
        {
            Flat = true,
            Text = "",
            Size = CLICK_SIZE,
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand,
            Disabled = _is_sold_out(profile, item_id),
        };
        var hover_color = item_id == ITEM_PACKET_UPGRADE
            ? new Color(1.0f, 1.0f, 1.0f, ICON_ALPHA_HOVER)
            : new Color(1.15f, 1.15f, 1.15f, 1.0f);
        var idle_color = item_id == ITEM_PACKET_UPGRADE
            ? new Color(1.0f, 1.0f, 1.0f, ICON_ALPHA)
            : Colors.White;
        button.MouseEntered += () => icon.Modulate = hover_color;
        button.MouseExited += () => icon.Modulate = idle_color;
        button.Pressed += () => _on_item_pressed(item, profile);
        root.AddChild(button);
        return root;
    }

    /// <summary>
    /// 金盏花货位的图标：复用花园的 `GardenPlant`（花盆 + 幼苗同一套装配），缩到原版的 0.7 倍。
    ///
    /// 原版 `StoreScreen` 的 `mPottedPlantSpecs` 由 `InitializePottedPlant(SEED_MARIGOLD)` 初始化：
    /// 幼苗（`PLANTAGE_SPROUT`）、朝向随机；`DrawPottedPlant` 对「金盏花 + 幼苗」不换成
    /// `VARIATION_SPROUT_NO_FLOWER`，所以画出来是一株**带花的小芽**。这边没有颜色变体系统，
    /// 直接用花园里那株幼苗。气泡 / 产币都不需要，`SetProcess(false)` 让它整帧静止。
    /// </summary>
    private static void _add_marigold_icon(Control root)
    {
        var potted = new GardenPlant
        {
            Name = "MarigoldPotted",
            Position = MARIGOLD_ICON_POSITION,
            Scale = new Vector2(MARIGOLD_ICON_SCALE, MARIGOLD_ICON_SCALE),
            suppress_bubble = true,
        };
        root.AddChild(potted);
        var data = GardenSave.make_new_plant("pvz:marigold");
        // `GardenPlant.setup()` 里的 `_build()` 要 `GetTree()`，得等 root 进树后（与紫卡的 SeedPacketWidget 同理）
        root.Ready += () =>
        {
            if (!GodotObject.IsInstanceValid(potted))
            {
                return;
            }
            potted.setup(GardenDefs.Area.GREENHOUSE, -1, data);
            potted.SetProcess(false);
        };
    }

    private Vector2 _slot_position(int index)
    {
        if (index <= 3)
        {
            return SLOT_ROW1_ORIGIN + new Vector2(SLOT_STEP * (float)index, 0.0f);
        }
        return SLOT_ROW2_ORIGIN + new Vector2(SLOT_STEP * (float)(index - 4), 0.0f);
    }

    /// <summary>商品 → 植物 id（紫卡）；非植物商品返回空</summary>
    private static StringName _item_plant_id(StringName item_id)
    {
        if (item_id == ITEM_PLANT_GATLING) return "pvz:gatling_pea";
        if (item_id == ITEM_PLANT_TWIN_SUNFLOWER) return "pvz:twin_sunflower";
        if (item_id == ITEM_PLANT_GLOOM_SHROOM) return "pvz:gloom_shroom";
        if (item_id == ITEM_PLANT_CATTAIL) return "pvz:cattail";
        if (item_id == ITEM_PLANT_WINTER_MELON) return "pvz:winter_melon";
        if (item_id == ITEM_PLANT_GOLD_MAGNET) return "pvz:gold_magnet";
        if (item_id == ITEM_PLANT_SPIKE_ROCK) return "pvz:spike_rock";
        if (item_id == ITEM_PLANT_COB_CANNON) return "pvz:cob_cannon";
        if (item_id == ITEM_PLANT_IMITATER) return "pvz:imitater";
        return "";
    }

    /// <summary>该商品当前价（内部币值，显示时 ×10）；卡片槽买满也停在最后一档（原版 `GetItemCost` 口径）</summary>
    private static int _item_price(PlayerProfile profile, StringName item_id)
    {
        if (GARDEN_ICONS.ContainsKey(item_id.ToString()))
        {
            return _garden_item_price(item_id);
        }
        if (item_id == ITEM_POOL_CLEANER)
        {
            return PlayerProfile.POOL_CLEANER_PRICE;
        }
        if (item_id == ITEM_ROOF_CLEANER)
        {
            return PlayerProfile.ROOF_CLEANER_PRICE;
        }
        if (item_id == ITEM_RAKE)
        {
            return PlayerProfile.RAKE_PRICE;
        }
        if (item_id == ITEM_FIRST_AID)
        {
            return PlayerProfile.FIRST_AID_PRICE;
        }
        var plant_id = _item_plant_id(item_id);
        if (!_is_empty_id(plant_id))
        {
            var plant_price = profile.get_plant_upgrade_price(plant_id);
            if (plant_price >= 0)
            {
                return plant_price;
            }
        }
        var price = profile.get_card_slot_upgrade_price();
        if (price < 0)
        {
            return PlayerProfile.CARD_SLOT_UPGRADE_PRICES[^1];
        }
        return price;
    }

    private static bool _is_sold_out(PlayerProfile profile, StringName item_id)
    {
        if (GARDEN_ICONS.ContainsKey(item_id.ToString()))
        {
            return _garden_item_sold_out(item_id);
        }
        if (item_id == ITEM_POOL_CLEANER)
        {
            return profile.owns_pool_cleaner();
        }
        if (item_id == ITEM_ROOF_CLEANER)
        {
            return profile.owns_roof_cleaner();
        }
        if (item_id == ITEM_RAKE)
        {
            return profile.has_rake();
        }
        if (item_id == ITEM_FIRST_AID)
        {
            return profile.owns_wall_nut_first_aid();
        }
        var plant_id = _item_plant_id(item_id);
        if (!_is_empty_id(plant_id))
        {
            return profile.owns_upgrade_plant(plant_id);
        }
        return profile.is_card_slot_upgrade_max();
    }

    private static bool _is_empty_id(StringName id)
    {
        return id.ToString().Length == 0;
    }
    //endregion

    //region 购买
    private void _on_item_pressed(StoreItem item, PlayerProfile profile)
    {
        if (_interact_locked || _turning)
        {
            return;
        }
        var item_id = item.id;
        var price = _item_price(profile, item_id);
        if (_is_sold_out(profile, item_id))
        {
            return;
        }
        _play_sfx(SFX_TAP);
        if (profile.coins < price)
        {
            _show_message("金币不足", "你现在还无法购买这一物品。打倒更多僵尸，挣更多的钱吧！");
            return;
        }
        Action on_yes;
        if (item_id == ITEM_PACKET_UPGRADE)
        {
            on_yes = () => _buy_packet_upgrade(price);
        }
        else if (item_id == ITEM_POOL_CLEANER)
        {
            on_yes = () => _buy_pool_cleaner(price);
        }
        else if (item_id == ITEM_ROOF_CLEANER)
        {
            on_yes = () => _buy_roof_cleaner(price);
        }
        else if (item_id == ITEM_RAKE)
        {
            on_yes = () => _buy_rake(price);
        }
        else if (item_id == ITEM_FIRST_AID)
        {
            on_yes = () => _buy_first_aid(price);
        }
        else if (!_is_empty_id(_item_plant_id(item_id)))
        {
            on_yes = () => _buy_plant_upgrade(item_id, price);
        }
        else if (GARDEN_ICONS.ContainsKey(item_id.ToString()))
        {
            on_yes = () => _buy_garden_item(item_id, price);
        }
        else
        {
            Log.Warn($"商店：{item_id} 还没有购买逻辑");
            return;
        }
        _show_confirm("购买这件商品？", $"你确定要买这件商品吗？\n（花费 {BattleHud.format_money(price)}）", on_yes);
    }

    /// <summary>扣钱 + 记一档卡槽扩充 + 落盘；刷新货架并弹「更多卡片槽」</summary>
    private void _buy_packet_upgrade(int price)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null || price <= 0 || profile.is_card_slot_upgrade_max())
        {
            return;
        }
        if (profile.coins < price)
        {
            return;
        }
        if (!profile.add_card_slot_upgrade())
        {
            return;
        }
        profile.add_coins(-price);
        UserManager.Instance.save_users();
        _refresh_page();
        Log.Info($"商店：买下第 {profile.card_slot_upgrades} 档卡片槽（-{BattleHud.format_money(price)}，现 {profile.get_card_slot_num()} 格，余额 {BattleHud.format_money(profile.coins)}）");
        _show_message("更多卡片槽！", $"现在你可以在每个关卡选择 {profile.get_card_slot_num()} 种植物种子了！");
    }

    /// <summary>扣钱 + 记下泳池清洁车 + 落盘；之后所有泳池关的泳池行都换成清洁车</summary>
    private void _buy_pool_cleaner(int price)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null || price <= 0 || profile.owns_pool_cleaner())
        {
            return;
        }
        if (profile.coins < price)
        {
            return;
        }
        if (!profile.grant_pool_cleaner())
        {
            return;
        }
        profile.add_coins(-price);
        UserManager.Instance.save_users();
        _refresh_page();
        Log.Info($"商店：买下泳池清洁车（-{BattleHud.format_money(price)}，余额 {BattleHud.format_money(profile.coins)}）");
        _show_message("泳池清洁车！", "现在你的泳池每一行都有清洁车了！它会吸走僵尸，而且不会沉。");
    }

    /// <summary>扣钱 + 记下屋顶清洁车 + 落盘；之后所有屋顶关每一行才摆一辆 `RoofCleaner`</summary>
    private void _buy_roof_cleaner(int price)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null || price <= 0 || profile.owns_roof_cleaner())
        {
            return;
        }
        if (profile.coins < price)
        {
            return;
        }
        if (!profile.grant_roof_cleaner())
        {
            return;
        }
        profile.add_coins(-price);
        UserManager.Instance.save_users();
        _refresh_page();
        Log.Info($"商店：买下屋顶清洁车（-{BattleHud.format_money(price)}，余额 {BattleHud.format_money(profile.coins)}）");
        _show_message("屋顶清洁车！", "现在你的屋顶每一行都有清洁车了！爬到房顶上的僵尸会被它一路扫下去。");
    }

    /// <summary>扣钱 + 补满 3 把钉耙 + 落盘；之后每关开始摆一把</summary>
    private void _buy_rake(int price)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null || price <= 0 || profile.has_rake())
        {
            return;
        }
        if (profile.coins < price)
        {
            return;
        }
        if (!profile.grant_rake())
        {
            return;
        }
        profile.add_coins(-price);
        UserManager.Instance.save_users();
        _refresh_page();
        Log.Info($"商店：买下钉耙 {PlayerProfile.RAKE_STOCK} 把（-{BattleHud.format_money(price)}，余额 {BattleHud.format_money(profile.coins)}）");
        _show_message("钉耙！", "现在每关开始时会多一把钉耙，帮你耙掉靠近房子的僵尸。一共 3 把，用完再来买。");
    }

    /// <summary>扣钱 + 记下坚果愈合术 + 落盘；之后裂开的坚果可以再种一次</summary>
    private void _buy_first_aid(int price)
    {
        var profile = UserManager.Instance.get_current_profile();
        if (profile == null || price <= 0 || profile.owns_wall_nut_first_aid())
        {
            return;
        }
        if (profile.coins < price)
        {
            return;
        }
        if (!profile.grant_wall_nut_first_aid())
        {
            return;
        }
        profile.add_coins(-price);
        UserManager.Instance.save_users();
        _refresh_page();
        Log.Info($"商店：买下坚果愈合术（-{BattleHud.format_money(price)}，余额 {BattleHud.format_money(profile.coins)}）");
        // 原版 `STORE_ITEM_FIRSTAID` 的 2033 号戴夫台词（`[CRAZY_DAVE_2033]`）
        _show_message("坚果愈合术！", "现在你可以把坚果再种在受伤的坚果上，让它焕然一新。对高坚果和南瓜头同样有效！");
    }

    /// <summary>扣钱 + 记下紫卡 + 落盘；之后选卡界面才会出现这张卡</summary>
    private void _buy_plant_upgrade(StringName item_id, int price)
    {
        var profile = UserManager.Instance.get_current_profile();
        var plant_id = _item_plant_id(item_id);
        if (_is_empty_id(plant_id) || profile == null || price <= 0 || profile.owns_upgrade_plant(plant_id))
        {
            return;
        }
        if (profile.coins < price)
        {
            return;
        }
        if (!profile.grant_upgrade_plant(plant_id))
        {
            return;
        }
        profile.add_coins(-price);
        UserManager.Instance.save_users();
        _refresh_page();
        Log.Info($"商店：买下 {plant_id}（-{BattleHud.format_money(price)}，余额 {BattleHud.format_money(profile.coins)}）");
        var message = PLANT_UPGRADE_MESSAGES.TryGetValue(plant_id.ToString(), out var found)
            ? found
            : new[] { "卡片已加入卡组！", "" };
        _show_message(message[0], message[1]);
    }
    //endregion

    //region 花园商品
    private static GardenSave _garden_save()
    {
        var dir = UserManager.Instance.get_current_user_dir();
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }
        return GardenSave.load_from_dir(dir);
    }

    private static int _garden_item_price(StringName item_id)
    {
        if (item_id == ITEM_GARDEN_GOLD_CAN) return GardenDefs.PRICE_GOLD_CAN;
        if (item_id == ITEM_GARDEN_FERTILIZER) return GardenDefs.PRICE_FERTILIZER;
        if (item_id == ITEM_GARDEN_BUG_SPRAY) return GardenDefs.PRICE_BUG_SPRAY;
        if (item_id == ITEM_GARDEN_PHONOGRAPH) return GardenDefs.PRICE_PHONOGRAPH;
        if (item_id == ITEM_GARDEN_GLOVE) return GardenDefs.PRICE_GLOVE;
        if (item_id == ITEM_GARDEN_MUSHROOM) return GardenDefs.PRICE_MUSHROOM;
        if (item_id == ITEM_GARDEN_AQUARIUM) return GardenDefs.PRICE_AQUARIUM;
        if (item_id == ITEM_GARDEN_SNAIL) return GardenDefs.PRICE_SNAIL;
        if (item_id == ITEM_GARDEN_TREE) return GardenDefs.PRICE_TREE;
        if (item_id == ITEM_GARDEN_TREE_FOOD) return GardenDefs.PRICE_TREE_FOOD;
        if (item_id == ITEM_GARDEN_MARIGOLD || _is_marigold(item_id)) return GardenDefs.PRICE_MARIGOLD;
        if (item_id == ITEM_GARDEN_WHEELBARROW) return GardenDefs.PRICE_WHEELBARROW;
        return 0;
    }

    /// <summary>三个金盏花货位共用一个价格 / 图标，但各自每天限买一盆</summary>
    private static bool _is_marigold(StringName item_id)
    {
        return item_id == ITEM_GARDEN_MARIGOLD
            || item_id == ITEM_GARDEN_MARIGOLDS[0]
            || item_id == ITEM_GARDEN_MARIGOLDS[1]
            || item_id == ITEM_GARDEN_MARIGOLDS[2];
    }

    private static int _marigold_slot(StringName item_id)
    {
        for (var i = 0; i < ITEM_GARDEN_MARIGOLDS.Length; i++)
        {
            if (item_id == ITEM_GARDEN_MARIGOLDS[i])
            {
                return i;
            }
        }
        return 0;
    }

    private static bool _garden_item_sold_out(StringName item_id)
    {
        var save = _garden_save();
        if (save == null)
        {
            return true;
        }
        if (item_id == ITEM_GARDEN_GOLD_CAN)
        {
            return save.is_tool_bought(GardenDefs.Tool.GOLD_WATERING_CAN);
        }
        if (item_id == ITEM_GARDEN_FERTILIZER)
        {
            return save.get_tool_num(GardenDefs.Tool.FERTILIZER) >= GardenDefs.TOOL_MAX_OWN;
        }
        if (item_id == ITEM_GARDEN_BUG_SPRAY)
        {
            return save.get_tool_num(GardenDefs.Tool.BUG_SPRAY) >= GardenDefs.TOOL_MAX_OWN;
        }
        if (item_id == ITEM_GARDEN_PHONOGRAPH)
        {
            return save.is_tool_bought(GardenDefs.Tool.PHONOGRAPH);
        }
        if (item_id == ITEM_GARDEN_GLOVE)
        {
            return save.is_tool_bought(GardenDefs.Tool.GLOVE);
        }
        if (item_id == ITEM_GARDEN_MUSHROOM)
        {
            return GardenDefs.area_is_owned(save, GardenDefs.Area.MUSHROOM);
        }
        if (item_id == ITEM_GARDEN_AQUARIUM)
        {
            return GardenDefs.area_is_owned(save, GardenDefs.Area.AQUARIUM);
        }
        if (item_id == ITEM_GARDEN_SNAIL)
        {
            return save.is_tool_bought(GardenDefs.Tool.SNAIL);
        }
        if (item_id == ITEM_GARDEN_TREE)
        {
            return save.tree_bought;
        }
        if (item_id == ITEM_GARDEN_TREE_FOOD)
        {
            return !save.tree_bought || save.get_tool_num(GardenDefs.Tool.TREE_FOOD) >= GardenDefs.TREE_FOOD_MAX_OWN;
        }
        if (_is_marigold(item_id))
        {
            var profile = UserManager.Instance.get_current_profile();
            // 原版 `IsComingSoon`：盆栽要通关冒险模式后才上架
            if (profile == null || profile.finished_adventure <= 0)
            {
                return true;
            }
            if (!save.has_empty_greenhouse())
            {
                return true;
            }
            return save.marigold_bought_today(_marigold_slot(item_id));
        }
        if (item_id == ITEM_GARDEN_WHEELBARROW)
        {
            // 原版 `IsComingSoon`：蘑菇园或水族馆至少买过一个才上架；买过一次就售罄
            if (save.is_tool_bought(GardenDefs.Tool.WHEELBARROW))
            {
                return true;
            }
            return !GardenDefs.area_is_owned(save, GardenDefs.Area.MUSHROOM)
                && !GardenDefs.area_is_owned(save, GardenDefs.Area.AQUARIUM);
        }
        return false;
    }

    private void _buy_garden_item(StringName item_id, int price)
    {
        var profile = UserManager.Instance.get_current_profile();
        var save = _garden_save();
        if (profile == null || save == null || price <= 0 || _garden_item_sold_out(item_id))
        {
            return;
        }
        if (profile.coins < price)
        {
            return;
        }
        if (!_apply_garden_purchase(save, item_id))
        {
            _show_message("买不了", LawnStrings.get("DIALOG_ZEN_GARDEN_FULL"));
            return;
        }
        profile.add_coins(-price);
        UserManager.Instance.save_users();
        save.save();
        _refresh_page();
        Log.Info($"商店：买下花园商品 {item_id}（-{BattleHud.format_money(price)}，余额 {BattleHud.format_money(profile.coins)}）");
        var message = _garden_item_message(item_id);
        _show_message(message[0], message[1]);
    }

    /// <summary>
    /// 真正把一件花园商品写进 `GardenSave`（不动钱、不落盘、不弹窗）：货架点「是」和调试页一键购物共用
    ///
    /// 返回 false = 这件货现在写不进去（阳光房没空位 / 树已经买过 / 今天的盆栽份额用掉了），
    /// 由调用方决定是弹「买不了」还是直接跳过。
    /// </summary>
    private static bool _apply_garden_purchase(GardenSave save, StringName item_id)
    {
        if (save == null)
        {
            return false;
        }
        if (item_id == ITEM_GARDEN_GOLD_CAN)
        {
            return save.buy_tool(GardenDefs.Tool.GOLD_WATERING_CAN);
        }
        if (item_id == ITEM_GARDEN_FERTILIZER)
        {
            return save.add_tool_num(GardenDefs.Tool.FERTILIZER, GardenDefs.FERTILIZER_PER_BUY);
        }
        if (item_id == ITEM_GARDEN_BUG_SPRAY)
        {
            return save.add_tool_num(GardenDefs.Tool.BUG_SPRAY, GardenDefs.BUG_SPRAY_PER_BUY);
        }
        if (item_id == ITEM_GARDEN_PHONOGRAPH)
        {
            return save.buy_tool(GardenDefs.Tool.PHONOGRAPH);
        }
        if (item_id == ITEM_GARDEN_GLOVE)
        {
            return save.buy_tool(GardenDefs.Tool.GLOVE);
        }
        if (item_id == ITEM_GARDEN_MUSHROOM)
        {
            return save.grant_area(GardenDefs.Area.MUSHROOM);
        }
        if (item_id == ITEM_GARDEN_AQUARIUM)
        {
            return save.grant_area(GardenDefs.Area.AQUARIUM);
        }
        if (item_id == ITEM_GARDEN_WHEELBARROW)
        {
            return save.buy_tool(GardenDefs.Tool.WHEELBARROW);
        }
        if (item_id == ITEM_GARDEN_SNAIL)
        {
            return save.buy_tool(GardenDefs.Tool.SNAIL);
        }
        if (item_id == ITEM_GARDEN_TREE)
        {
            if (save.tree_bought)
            {
                return false;
            }
            // 原版买树不附赠树肥料，树肥料要另外买；树苗一开始就是 1 英尺（`anim_grow1`）
            save.tree_bought = true;
            if (save.tree_height <= 0)
            {
                save.tree_height = 1;
            }
            save.grant_area(GardenDefs.Area.TREE);
            return true;
        }
        if (item_id == ITEM_GARDEN_TREE_FOOD)
        {
            return save.add_tool_num(GardenDefs.Tool.TREE_FOOD, GardenDefs.TREE_FOOD_PER_BUY);
        }
        if (_is_marigold(item_id))
        {
            var slot = _marigold_slot(item_id);
            if (save.marigold_bought_today(slot)
                || save.add_plant(GardenDefs.Area.GREENHOUSE, "pvz:marigold") < 0)
            {
                return false;
            }
            save.mark_marigold_bought(slot);
            return true;
        }
        return false;
    }

    private static string[] _garden_item_message(StringName item_id)
    {
        if (item_id == ITEM_GARDEN_GOLD_CAN)
        {
            // 原版买金水壶弹的是戴夫那句 `CRAZY_DAVE_2019`（`aMessageIndex = 2019`），
            // 不是店里另写的说明；`{NO_SOUND}{NO_CLICK}` 是原版台词表的排版标记，去掉
            var text = LawnStrings.get("CRAZY_DAVE_2019")
                .Replace("{NO_SOUND}", "")
                .Replace("{NO_CLICK}", "");
            return new[] { "金水壶！", text };
        }
        if (item_id == ITEM_GARDEN_FERTILIZER)
            return new[] { "肥料 ×5", "植物想要肥料时，选肥料点它。一次买 5 包。" };
        if (item_id == ITEM_GARDEN_BUG_SPRAY)
            return new[] { "杀虫剂 ×5", "气泡里出现虫子时，用杀虫剂点那盆植物。" };
        if (item_id == ITEM_GARDEN_PHONOGRAPH)
            return new[] { "留声机！", "气泡里出现音符时，选留声机点那盆植物，它就会开心。" };
        if (item_id == ITEM_GARDEN_GLOVE)
            return new[] { "花园手套！", "选手套可以拿起一盆植物，翻页或换花盆重新放下。" };
        if (item_id == ITEM_GARDEN_MUSHROOM)
            return new[] { "蘑菇园！", "花园右上角的箭头现在能翻到蘑菇园了，蘑菇直接种在土里（水生的会配一只水盆）。" };
        if (item_id == ITEM_GARDEN_AQUARIUM)
            return new[] { "水族馆！", "水族馆只收水生植物。翻页过去，把它们从阳光房搬进来。" };
        if (item_id == ITEM_GARDEN_WHEELBARROW)
            return new[] { "独轮车！", "在蘑菇园或水族馆点独轮车，就能把一盆植物推到别的花园。" };
        if (item_id == ITEM_GARDEN_SNAIL)
            return new[] { "臭臭！", "蜗牛臭臭会在阳光房帮你把地上的钱捡进钱袋。点它一下可以叫醒它。" };
        if (item_id == ITEM_GARDEN_TREE)
            return new[] { "智慧树！", "第 4 页多了一棵智慧树。喂它树肥料就会长高，点它还会说话。" };
        if (item_id == ITEM_GARDEN_TREE_FOOD)
            return new[] { "树肥料 ×1", "选树肥料，点智慧树，它就会长高一英尺。" };
        if (_is_marigold(item_id))
            return new[] { "金盏花幼苗！", "已经种到阳光房的空花盆里了。每个货位每天限买一盆。" };
        return new[] { "买好了", "这件花园商品已经送到。" };
    }
    //endregion

    //region 调试：一键购物

    /// <summary>一键购物的结果（调试页只拿它写状态行）</summary>
    public sealed class DebugPurchaseResult
    {
        /// <summary>这次新买下的件数（卡片槽按档算，一档一件；已经买过的不算）</summary>
        public int bought;

        /// <summary>这些货的标价合计（内部币，显示时 ×10；调试入口不扣钱，只用来报个数）</summary>
        public int nominal_cost;

        /// <summary>花园两页这次有没有一起买（没解锁花园 / 没有用户目录时为 false）</summary>
        public bool garden_included;
    }

    /// <summary>
    /// 把商店里还能买的货一次全记进档（调试页「一键购买」用）：不扣金币、不弹窗、不刷界面，
    /// 落盘（`UserManager.save_users()` / `GardenSave.save()`）由调用方做。
    ///
    /// 判定与货架同一份口径（`_is_sold_out()` / `_item_price()` / `_garden_item_sold_out()`），
    /// 所以买完就是这个档「钱无限地一件件买光」的样子：
    ///   · 卡片槽按档买到满（4 档价格不同，标价逐档累加）；
    ///   · 泳池 / 屋顶清洁车、钉耙、坚果愈合术、九张紫卡直接 `grant_*()`；
    ///   · 花园两页只在 `is_garden_unlocked()` 之后买；盆栽仍要「通关过冒险 + 阳光房有空位」，
    ///     树肥料仍要「先有树」，和货架上一样按顺序买（表里树在树肥料前，所以一轮就能买齐）。
    ///
    /// 金币一分不扣：这是调试入口，扣钱会把「买完能不能用」变成「够不够钱」，
    /// 想验购买流程本身请直接在货架上点。
    /// </summary>
    public static DebugPurchaseResult buy_all_for_debug(PlayerProfile profile)
    {
        var result = new DebugPurchaseResult();
        if (profile == null)
        {
            return result;
        }
        while (!profile.is_card_slot_upgrade_max())
        {
            var price = profile.get_card_slot_upgrade_price();
            if (!profile.add_card_slot_upgrade())
            {
                break;
            }
            result.bought += 1;
            result.nominal_cost += Math.Max(price, 0);
        }
        foreach (var item in STORE_CATALOG)
        {
            if (item.garden || item.id == ITEM_PACKET_UPGRADE || _is_sold_out(profile, item.id))
            {
                continue;
            }
            var price = Math.Max(_item_price(profile, item.id), 0);
            if (!_grant_store_item(profile, item.id))
            {
                continue;
            }
            result.bought += 1;
            result.nominal_cost += price;
        }
        var save = _garden_save();
        if (save != null && profile.is_garden_unlocked())
        {
            foreach (var item in STORE_CATALOG)
            {
                if (!item.garden || _garden_item_sold_out(item.id))
                {
                    continue;
                }
                var price = Math.Max(_garden_item_price(item.id), 0);
                if (!_apply_garden_purchase(save, item.id))
                {
                    continue;
                }
                result.bought += 1;
                result.nominal_cost += price;
            }
            save.save();
            result.garden_included = true;
        }
        return result;
    }

    /// <summary>把一件非花园商品记进档（不动钱）；不认识 / 已经买过返回 false</summary>
    private static bool _grant_store_item(PlayerProfile profile, StringName item_id)
    {
        if (item_id == ITEM_POOL_CLEANER)
        {
            return profile.grant_pool_cleaner();
        }
        if (item_id == ITEM_ROOF_CLEANER)
        {
            return profile.grant_roof_cleaner();
        }
        if (item_id == ITEM_RAKE)
        {
            return profile.grant_rake();
        }
        if (item_id == ITEM_FIRST_AID)
        {
            return profile.grant_wall_nut_first_aid();
        }
        var plant_id = _item_plant_id(item_id);
        if (!_is_empty_id(plant_id))
        {
            return profile.grant_upgrade_plant(plant_id);
        }
        return false;
    }

    /// <summary>
    /// 外部改了档（调试页一键购物）之后重刷货架：重分页（花园刚解锁时多出两页）+ 重摆商品 + 金币库
    ///
    /// 只在商店自己是当前场景时由调用方点进来，所以 `_slots` 这些 `_Ready` 里取的节点一定在。
    /// </summary>
    public void refresh_after_profile_change()
    {
        _build_pages();
        _refresh_page();
    }
    //endregion

    //region 翻页 / 返回
    private void _on_prev_pressed()
    {
        _begin_turn(-1);
    }

    private void _on_next_pressed()
    {
        _begin_turn(1);
    }

    /// <summary>返回键上的文字（原版 `mBackButton->mLabel`：普通「主菜单」/ 颁奖屏进店「下一关」）</summary>
    private void _set_back_label(string text)
    {
        var label = _back_button.GetNodeOrNull<Label>("Label");
        if (label != null)
        {
            label.Text = text;
        }
    }

    private void _on_back_pressed()
    {
        _play_sfx(SFX_GRAVEBUTTON);
        // 颁奖屏进店：关掉商店续打下一关（原版 `PreNewGame(GAMEMODE_ADVENTURE)`）
        if (award_next_level > 0)
        {
            var level = award_next_level;
            award_next_level = 0;
            GardenDefs.store_return_scene = "";
            var entry = AdventureProgress.build_entry(level);
            if (entry.Count > 0 && BattleLauncher.enter(entry))
            {
                return;
            }
            Log.Error($"商店：颁奖屏后第 {level} 关进不去，回主菜单");
            GlobalUtils.Instance.change_scene(START_MENU_SCENE);
            return;
        }
        var back = GardenDefs.store_return_scene;
        GardenDefs.store_return_scene = "";
        GlobalUtils.Instance.change_scene(string.IsNullOrEmpty(back) ? START_MENU_SCENE : back);
    }
    //endregion

    //region 弹窗（对话框底图 + 按钮底图，和主菜单 MessageBox 同一套素材）
    private void _build_dialog()
    {
        _dialog = new Control
        {
            Name = "StoreDialog",
            MouseFilter = MouseFilterEnum.Stop,
            ZIndex = 200,
            Visible = false,
        };
        _dialog.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_dialog);

        _dialog_dim = new ColorRect
        {
            Color = new Color(0.0f, 0.0f, 0.0f, 0.45f),
            MouseFilter = MouseFilterEnum.Stop,
        };
        _dialog_dim.SetAnchorsPreset(LayoutPreset.FullRect);
        _dialog.AddChild(_dialog_dim);

        _dialog_frame = new TextureRect
        {
            Texture = AssetRegistry.get_texture(DIALOG_BG),
            MouseFilter = MouseFilterEnum.Stop,
        };
        _dialog_frame.SetAnchorsPreset(LayoutPreset.Center);
        _dialog_frame.OffsetLeft = -161.5f;
        _dialog_frame.OffsetTop = -155.0f;
        _dialog_frame.OffsetRight = 161.5f;
        _dialog_frame.OffsetBottom = 155.0f;
        _dialog.AddChild(_dialog_frame);

        _dialog_title = _make_label(_dialog_frame, new Vector2(30.0f, 16.0f), new Vector2(263.0f, 34.0f), 18,
            new Color(1.0f, 0.93f, 0.45f, 1.0f));
        _dialog_body = _make_label(_dialog_frame, new Vector2(34.0f, 56.0f), new Vector2(255.0f, 188.0f), 16,
            new Color(0.96f, 0.94f, 0.82f, 1.0f));
        _dialog_body.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        _dialog_ok = _make_button(_dialog_frame, new Vector2(101.0f, 258.0f), "确定");
        _dialog_ok.Pressed += _close_dialog;
        _dialog_yes = _make_button(_dialog_frame, new Vector2(20.0f, 258.0f), "是");
        _dialog_yes.Pressed += _on_dialog_yes;
        _dialog_no = _make_button(_dialog_frame, new Vector2(182.0f, 258.0f), "否");
        _dialog_no.Pressed += _close_dialog;
    }

    private Label _make_label(Control parent, Vector2 at, Vector2 box, int font_size, Color color)
    {
        var label = new Label
        {
            Position = at,
            Size = box,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var font = AssetRegistry.get_font(UI_FONT);
        if (font != null)
        {
            label.AddThemeFontOverride("font", font);
        }
        label.AddThemeFontSizeOverride("font_size", font_size);
        label.AddThemeColorOverride("font_color", color);
        parent.AddChild(label);
        return label;
    }

    private TextureButton _make_button(Control parent, Vector2 at, string text)
    {
        var button = new TextureButton
        {
            Position = at,
            Size = new Vector2(120.0f, 50.0f),
            TextureNormal = AssetRegistry.get_texture(BUTTON_BG),
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };
        button.TexturePressed = button.TextureNormal;
        button.TextureHover = button.TextureNormal;
        parent.AddChild(button);
        var label = _make_label(button, Vector2.Zero, button.Size, 18, new Color(0.98f, 0.95f, 0.78f, 1.0f));
        label.Text = text;
        return button;
    }

    /// <summary>单按钮提示</summary>
    private void _show_message(string title, string body)
    {
        _dialog_yes_action = null;
        _dialog_title.Text = title;
        _dialog_body.Text = body;
        _dialog_ok.Visible = true;
        _dialog_yes.Visible = false;
        _dialog_no.Visible = false;
        _dialog.Visible = true;
    }

    /// <summary>是 / 否确认（「是」执行 <paramref name="on_yes"/>）</summary>
    private void _show_confirm(string title, string body, Action on_yes)
    {
        _dialog_yes_action = on_yes;
        _dialog_title.Text = title;
        _dialog_body.Text = body;
        _dialog_ok.Visible = false;
        _dialog_yes.Visible = true;
        _dialog_no.Visible = true;
        _dialog.Visible = true;
    }

    private void _on_dialog_yes()
    {
        var action = _dialog_yes_action;
        _dialog_yes_action = null;
        _close_dialog();
        action?.Invoke();
    }

    private void _close_dialog()
    {
        _dialog_yes_action = null;
        if (_dialog != null)
        {
            _dialog.Visible = false;
        }
    }
    //endregion

    private void _play_sfx(string path)
    {
        SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
    }
}
