using Godot;
using Godot.Collections;

namespace Pvz;

/// <summary>
/// 玩法开关（autoload: GameplaySettings）
///
/// 移植自 `src/core/autoload/gameplay_settings.gd`：同一份 `user://settings.cfg` 的 [gameplay] 段，
/// 存「收集手感 / 操作辅助 / 调试显示 / 性能显示」四组开关，改动立即生效；
/// 真正读开关的是战斗侧外挂与 `PerfOverlay`，本体实体不认识这些 key。
/// </summary>
public partial class GameplaySettings : Node
{
    /// <summary>某个开关被改动后发出（参数是开关 key 与新值）</summary>
    [Signal]
    public delegate void ChangedEventHandler(StringName key, bool value);

    public const string SAVE_PATH = "user://settings.cfg";
    public const string SECTION = "gameplay";
    public const string KEY_SLIDE_COLLECT = "slide_collect";
    public const string KEY_AUTO_SUN = "auto_collect_sun";
    public const string KEY_AUTO_COIN = "auto_collect_coin";
    public const string KEY_OPERATION_HINT = "operation_hint";
    public const string KEY_START_WITHOUT_FULL_BANK = "start_without_full_bank";
    public const string KEY_SHOW_DAMAGE = "show_damage";
    public const string KEY_SHOW_PLANT_HEALTH = "show_plant_health";
    public const string KEY_SHOW_ZOMBIE_HEALTH = "show_zombie_health";
    public const string KEY_SHOW_PLANT_BOX = "show_plant_box";
    public const string KEY_SHOW_ZOMBIE_BOX = "show_zombie_box";
    public const string KEY_SHOW_PERF = "show_perf";
    public const string KEY_SHOW_LAWN_BUSHES = "show_lawn_bushes";
    public const string KEY_CARD_SLOT_WORLD_LAYER = "card_slot_world_layer";
    public const string KEY_HOTKEY_CARD_SLOTS = "hotkey_card_slots";
    public const string KEY_HOTKEY_SHOVEL = "hotkey_shovel";
    public const string KEY_HOTKEY_COLLECT = "hotkey_collect";
    public const string KEY_ITEM_GLOVE = "item_glove";
    public const string KEY_ITEM_HAMMER = "item_hammer";
    public const string KEY_ITEM_WHEELBARROW = "item_wheelbarrow";
    public const string KEY_REUSE_LAST_CARDS = "reuse_last_cards";

    public static GameplaySettings Instance { get; private set; }

    private bool _slideCollect;
    private bool _autoCollectSun;
    private bool _autoCollectCoin;
    private bool _operationHint;
    private bool _startWithoutFullBank;
    private bool _showDamage;
    private bool _showPlantHealth;
    private bool _showZombieHealth;
    private bool _showPlantBox;
    private bool _showZombieBox;
    private bool _showPerf;
    private bool _showLawnBushes = true;
    private bool _cardSlotWorldLayer;
    private bool _hotkeyCardSlots;
    private bool _hotkeyShovel;
    private bool _hotkeyCollect;
    private bool _itemGlove;
    private bool _itemHammer;
    private bool _itemWheelbarrow;
    private bool _reuseLastCards;

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public override void _Ready()
    {
        LoadSettings();
        Log.Info("玩法：滑动收集 " + OnOff(_slideCollect)
            + " / 自动收阳光 " + OnOff(_autoCollectSun)
            + " / 自动收钱币 " + OnOff(_autoCollectCoin)
            + " / 操作提示 " + OnOff(_operationHint)
            + " / 开战不必选满卡 " + OnOff(_startWithoutFullBank)
            + " / 显示僵尸受伤 " + OnOff(_showDamage)
            + " / 快捷键（卡槽 " + OnOff(_hotkeyCardSlots)
            + " / 铲子 " + OnOff(_hotkeyShovel)
            + " / 一键收集 " + OnOff(_hotkeyCollect)
            + "）/ 调试显示（植物血 " + OnOff(_showPlantHealth)
            + " / 僵尸血 " + OnOff(_showZombieHealth)
            + " / 植物框 " + OnOff(_showPlantBox)
            + " / 僵尸框 " + OnOff(_showZombieBox) + "）"
            + " / 性能显示 " + OnOff(_showPerf)
            + " / 宽屏额外元素 " + OnOff(_showLawnBushes)
            + " / 卡槽栏世界层 " + OnOff(_cardSlotWorldLayer)
            + " / 道具（手套 " + OnOff(_itemGlove)
            + " / 锤子 " + OnOff(_itemHammer)
            + " / 手推车 " + OnOff(_itemWheelbarrow) + "）"
            + " / 选卡「用上次的卡」" + OnOff(_reuseLastCards));
    }

    //region 读取
    public bool is_slide_collect() => _slideCollect;
    public bool is_auto_collect_sun() => _autoCollectSun;
    public bool is_auto_collect_coin() => _autoCollectCoin;
    public bool is_operation_hint() => _operationHint;

    /// <summary>
    /// 开战不必选满卡：打开后选卡界面的「一起摇滚！」只要至少挑了一张就能按，
    /// 卡槽里的空位不影响开打（默认关 = 原版，必须填满才亮）
    /// </summary>
    public bool is_start_without_full_bank() => _startWithoutFullBank;

    public bool is_show_damage() => _showDamage;
    public bool is_show_plant_health() => _showPlantHealth;
    public bool is_show_zombie_health() => _showZombieHealth;
    public bool is_show_plant_box() => _showPlantBox;
    public bool is_show_zombie_box() => _showZombieBox;
    public bool is_show_perf() => _showPerf;

    /// <summary>每行右侧的灌木丛（原版 `Board::InitBushes()`）；关掉 = 只少一层装饰，不影响出怪</summary>
    public bool is_show_lawn_bushes() => _showLawnBushes;

    /// <summary>
    /// 卡槽栏（连同铲子 / 菜单木牌）画在世界层：默认关 = 抬在世界层之上（`RenderLayers.LAYER_HUD`），
    /// 打开 = 回原版同层（`RenderLayers.LAYER_HUD_WORLD`，-1），阳光 / 雾 / 植物会盖住卡槽
    /// </summary>
    public bool is_card_slot_world_layer() => _cardSlotWorldLayer;

    /// <summary>四组调试显示里有没有一项开着</summary>
    public bool is_any_debug_show()
    {
        return _showPlantHealth || _showZombieHealth || _showPlantBox || _showZombieBox;
    }

    public bool is_hotkey_card_slots() => _hotkeyCardSlots;
    public bool is_hotkey_shovel() => _hotkeyShovel;
    public bool is_hotkey_collect() => _hotkeyCollect;

    //region 道具开关（手套 / 锤子 / 手推车）

    public bool is_item_glove() => _itemGlove;
    public bool is_item_hammer() => _itemHammer;
    public bool is_item_wheelbarrow() => _itemWheelbarrow;

    /// <summary>
    /// 选卡界面「一起摇滚！」右侧显示「用上次的卡」按钮：打开且本用户有上一场记录时才画，
    /// 点一下把上一场开战的卡组填进卡槽（记录在 `PlayerProfile.last_seed_cards`）
    /// </summary>
    public bool is_reuse_last_cards() => _reuseLastCards;

    /// <summary>
    /// 按 `pvz:item` 的 id 问「这一件放行了吗」（道具栏与 `BattleItems` 共用这一条）
    ///
    /// 只认三件本体道具；模组自己登记的道具默认放行（没有开关就当作可选能力）。
    /// </summary>
    public bool is_item_enabled(StringName item_id)
    {
        if (item_id == ItemRegistry.GLOVE)
        {
            return _itemGlove;
        }
        if (item_id == ItemRegistry.HAMMER)
        {
            return _itemHammer;
        }
        if (item_id == ItemRegistry.WHEELBARROW)
        {
            return _itemWheelbarrow;
        }
        return true;
    }

    /// <summary>这条设置 key 是不是道具开关（战斗侧据此决定要不要重刷道具栏）</summary>
    public static bool is_item_key(StringName key)
    {
        return key == KEY_ITEM_GLOVE || key == KEY_ITEM_HAMMER || key == KEY_ITEM_WHEELBARROW;
    }
    //endregion
    //endregion

    //region 修改
    public void set_slide_collect(bool enabled)
    {
        if (_slideCollect == enabled)
        {
            return;
        }
        _slideCollect = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SLIDE_COLLECT, enabled);
        Log.Info($"玩法：滑动收集掉落物 {OnOff(enabled)}");
    }

    public void set_auto_collect_sun(bool enabled)
    {
        if (_autoCollectSun == enabled)
        {
            return;
        }
        _autoCollectSun = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_AUTO_SUN, enabled);
        Log.Info($"玩法：自动收集阳光 {OnOff(enabled)}");
    }

    public void set_auto_collect_coin(bool enabled)
    {
        if (_autoCollectCoin == enabled)
        {
            return;
        }
        _autoCollectCoin = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_AUTO_COIN, enabled);
        Log.Info($"玩法：自动收集钱币 {OnOff(enabled)}");
    }

    public void set_operation_hint(bool enabled)
    {
        if (_operationHint == enabled)
        {
            return;
        }
        _operationHint = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_OPERATION_HINT, enabled);
        Log.Info($"玩法：操作提示 {OnOff(enabled)}");
    }

    /// <summary>开战不必选满卡：选择界面只要求至少一张，卡槽空位不再挡住「一起摇滚！」</summary>
    public void set_start_without_full_bank(bool enabled)
    {
        if (_startWithoutFullBank == enabled)
        {
            return;
        }
        _startWithoutFullBank = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_START_WITHOUT_FULL_BANK, enabled);
        Log.Info($"玩法：开战不必选满卡 {OnOff(enabled)}");
    }

    public void set_show_damage(bool enabled)
    {
        if (_showDamage == enabled)
        {
            return;
        }
        _showDamage = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SHOW_DAMAGE, enabled);
        Log.Info($"玩法：显示僵尸受伤 {OnOff(enabled)}");
    }

    public void set_show_plant_health(bool enabled)
    {
        if (_showPlantHealth == enabled)
        {
            return;
        }
        _showPlantHealth = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SHOW_PLANT_HEALTH, enabled);
        Log.Info($"玩法：显示植物血量 {OnOff(enabled)}");
    }

    public void set_show_zombie_health(bool enabled)
    {
        if (_showZombieHealth == enabled)
        {
            return;
        }
        _showZombieHealth = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SHOW_ZOMBIE_HEALTH, enabled);
        Log.Info($"玩法：显示僵尸血量 {OnOff(enabled)}");
    }

    public void set_show_plant_box(bool enabled)
    {
        if (_showPlantBox == enabled)
        {
            return;
        }
        _showPlantBox = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SHOW_PLANT_BOX, enabled);
        Log.Info($"玩法：显示植物碰撞箱 {OnOff(enabled)}");
    }

    public void set_show_zombie_box(bool enabled)
    {
        if (_showZombieBox == enabled)
        {
            return;
        }
        _showZombieBox = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SHOW_ZOMBIE_BOX, enabled);
        Log.Info($"玩法：显示僵尸碰撞箱 {OnOff(enabled)}");
    }

    public void set_show_perf(bool enabled)
    {
        if (_showPerf == enabled)
        {
            return;
        }
        _showPerf = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SHOW_PERF, enabled);
        Log.Info($"玩法：显示 FPS / MSPT {OnOff(enabled)}");
    }

    /// <summary>每行右侧灌木丛：只影响战场画不画那 6 丛，出怪 / 判定都不读它</summary>
    public void set_show_lawn_bushes(bool enabled)
    {
        if (_showLawnBushes == enabled)
        {
            return;
        }
        _showLawnBushes = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_SHOW_LAWN_BUSHES, enabled);
        Log.Info($"玩法：宽屏额外元素 {OnOff(enabled)}");
    }

    /// <summary>卡槽栏改用世界层：只改 `HudLayer` 的层号，卡槽状态 / 点击都不受影响</summary>
    public void set_card_slot_world_layer(bool enabled)
    {
        if (_cardSlotWorldLayer == enabled)
        {
            return;
        }
        _cardSlotWorldLayer = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_CARD_SLOT_WORLD_LAYER, enabled);
        Log.Info($"玩法：卡槽栏使用世界层 {OnOff(enabled)}");
    }

    public void set_hotkey_card_slots(bool enabled)
    {
        if (_hotkeyCardSlots == enabled)
        {
            return;
        }
        _hotkeyCardSlots = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_HOTKEY_CARD_SLOTS, enabled);
        Log.Info($"玩法：卡槽快捷键 {OnOff(enabled)}");
    }

    public void set_hotkey_shovel(bool enabled)
    {
        if (_hotkeyShovel == enabled)
        {
            return;
        }
        _hotkeyShovel = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_HOTKEY_SHOVEL, enabled);
        Log.Info($"玩法：铲子快捷键 {OnOff(enabled)}");
    }

    public void set_hotkey_collect(bool enabled)
    {
        if (_hotkeyCollect == enabled)
        {
            return;
        }
        _hotkeyCollect = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_HOTKEY_COLLECT, enabled);
        Log.Info($"玩法：一键收集掉落物 {OnOff(enabled)}");
    }

    /// <summary>手套：允许拿起来搬植物（冷却 30 秒）</summary>
    public void set_item_glove(bool enabled)
    {
        if (_itemGlove == enabled)
        {
            return;
        }
        _itemGlove = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_ITEM_GLOVE, enabled);
        Log.Info($"玩法：道具「手套」{OnOff(enabled)}");
    }

    /// <summary>锤子：允许拿起来砸僵尸（3x3 格 1800 伤害，冷却 60 秒）</summary>
    public void set_item_hammer(bool enabled)
    {
        if (_itemHammer == enabled)
        {
            return;
        }
        _itemHammer = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_ITEM_HAMMER, enabled);
        Log.Info($"玩法：道具「锤子」{OnOff(enabled)}");
    }

    /// <summary>手推车：允许拿起来装 / 放植物（冷却 60 秒）</summary>
    public void set_item_wheelbarrow(bool enabled)
    {
        if (_itemWheelbarrow == enabled)
        {
            return;
        }
        _itemWheelbarrow = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_ITEM_WHEELBARROW, enabled);
        Log.Info($"玩法：道具「手推车」{OnOff(enabled)}");
    }

    /// <summary>选卡界面显示「用上次的卡」按钮：只影响选卡界面画不画那颗按钮，不碰已存的卡组</summary>
    public void set_reuse_last_cards(bool enabled)
    {
        if (_reuseLastCards == enabled)
        {
            return;
        }
        _reuseLastCards = enabled;
        Save();
        EmitSignal(SignalName.Changed, KEY_REUSE_LAST_CARDS, enabled);
        Log.Info($"玩法：选卡「用上次的卡」{OnOff(enabled)}");
    }
    //endregion

    //region 存档

    /// <summary>只改自己这一段；同文件里还有 [display] / [keybindings] / [audio]，先读回来再写</summary>
    private void Save()
    {
        var cfg = new ConfigFile();
        cfg.Load(SAVE_PATH);
        cfg.SetValue(SECTION, KEY_SLIDE_COLLECT, _slideCollect);
        cfg.SetValue(SECTION, KEY_AUTO_SUN, _autoCollectSun);
        cfg.SetValue(SECTION, KEY_AUTO_COIN, _autoCollectCoin);
        cfg.SetValue(SECTION, KEY_OPERATION_HINT, _operationHint);
        cfg.SetValue(SECTION, KEY_START_WITHOUT_FULL_BANK, _startWithoutFullBank);
        cfg.SetValue(SECTION, KEY_SHOW_DAMAGE, _showDamage);
        cfg.SetValue(SECTION, KEY_SHOW_PLANT_HEALTH, _showPlantHealth);
        cfg.SetValue(SECTION, KEY_SHOW_ZOMBIE_HEALTH, _showZombieHealth);
        cfg.SetValue(SECTION, KEY_SHOW_PLANT_BOX, _showPlantBox);
        cfg.SetValue(SECTION, KEY_SHOW_ZOMBIE_BOX, _showZombieBox);
        cfg.SetValue(SECTION, KEY_SHOW_PERF, _showPerf);
        cfg.SetValue(SECTION, KEY_SHOW_LAWN_BUSHES, _showLawnBushes);
        cfg.SetValue(SECTION, KEY_CARD_SLOT_WORLD_LAYER, _cardSlotWorldLayer);
        cfg.SetValue(SECTION, KEY_HOTKEY_CARD_SLOTS, _hotkeyCardSlots);
        cfg.SetValue(SECTION, KEY_HOTKEY_SHOVEL, _hotkeyShovel);
        cfg.SetValue(SECTION, KEY_HOTKEY_COLLECT, _hotkeyCollect);
        cfg.SetValue(SECTION, KEY_ITEM_GLOVE, _itemGlove);
        cfg.SetValue(SECTION, KEY_ITEM_HAMMER, _itemHammer);
        cfg.SetValue(SECTION, KEY_ITEM_WHEELBARROW, _itemWheelbarrow);
        cfg.SetValue(SECTION, KEY_REUSE_LAST_CARDS, _reuseLastCards);
        var err = cfg.Save(SAVE_PATH);
        if (err != Error.Ok)
        {
            Log.Warn($"玩法：写入 {SAVE_PATH} 失败({(int)err})");
        }
    }

    private void LoadSettings()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SAVE_PATH) != Error.Ok)
        {
            return;
        }
        _slideCollect = GetBool(cfg, KEY_SLIDE_COLLECT);
        _autoCollectSun = GetBool(cfg, KEY_AUTO_SUN);
        _autoCollectCoin = GetBool(cfg, KEY_AUTO_COIN);
        _operationHint = GetBool(cfg, KEY_OPERATION_HINT);
        _startWithoutFullBank = GetBool(cfg, KEY_START_WITHOUT_FULL_BANK);
        _showDamage = GetBool(cfg, KEY_SHOW_DAMAGE);
        _showPlantHealth = GetBool(cfg, KEY_SHOW_PLANT_HEALTH);
        _showZombieHealth = GetBool(cfg, KEY_SHOW_ZOMBIE_HEALTH);
        _showPlantBox = GetBool(cfg, KEY_SHOW_PLANT_BOX);
        _showZombieBox = GetBool(cfg, KEY_SHOW_ZOMBIE_BOX);
        _showPerf = GetBool(cfg, KEY_SHOW_PERF);
        // 没写过这一项的老存档按「开着」处理（原版本来就有这层草，别默认把功能关掉）
        _showLawnBushes = cfg.GetValue(SECTION, KEY_SHOW_LAWN_BUSHES, true).AsBool();
        // 默认关 = 卡槽栏抬在世界层之上（宽屏后草坪灌木会伸进卡槽区），与改开关之前的现行为一致
        _cardSlotWorldLayer = GetBool(cfg, KEY_CARD_SLOT_WORLD_LAYER);
        _hotkeyCardSlots = GetBool(cfg, KEY_HOTKEY_CARD_SLOTS);
        _hotkeyShovel = GetBool(cfg, KEY_HOTKEY_SHOVEL);
        _hotkeyCollect = GetBool(cfg, KEY_HOTKEY_COLLECT);
        _itemGlove = GetBool(cfg, KEY_ITEM_GLOVE);
        _itemHammer = GetBool(cfg, KEY_ITEM_HAMMER);
        _itemWheelbarrow = GetBool(cfg, KEY_ITEM_WHEELBARROW);
        _reuseLastCards = GetBool(cfg, KEY_REUSE_LAST_CARDS);
    }

    private static bool GetBool(ConfigFile cfg, string key)
    {
        return cfg.GetValue(SECTION, key, false).AsBool();
    }

    private static string OnOff(bool enabled)
    {
        return enabled ? "开" : "关";
    }

    //endregion
}
