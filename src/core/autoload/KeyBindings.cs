using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 快捷键注册表 + 重绑定 + 存档 + 屏幕按钮（autoload: KeyBindings）
///
/// 移植自 `src/core/autoload/key_bindings.gd`：项目没有 [input] 段，
/// 所有快捷键都在运行时注册成 InputMap 动作；存档在 `user://settings.cfg` 的 [keybindings] 段。
///
/// 除键位外还管「按钮」：某个动作可以绑成 <see cref="BUTTON_KEYCODE"/>，
/// 此时 InputMap 里没有事件（键盘不响），右下角会出现一个同名按钮，点它 = 按一次那个键
/// （交互入口在 `KeyBindingRow`：捕获中再点一下）。按钮列就挂在本次 autoload 自己身上，
/// 换场景不丢。
/// </summary>
public partial class KeyBindings : Node
{
    /// <summary>任一快捷键被改动（重绑定 / 恢复默认）后发出</summary>
    [Signal]
    public delegate void BindingChangedEventHandler(StringName action);

    public const string SAVE_PATH = "user://settings.cfg";
    public const string SECTION = "keybindings";
    /// <summary>存档里的「迁移标记」段：记某一批默认值已经迁过，别再来一遍</summary>
    public const string META_SECTION = "meta";
    /// <summary>迁移标记：设置面板的默认快捷键已从 Ctrl+M 换成「按钮」</summary>
    public const string MIGRATION_DEFAULT_BUTTON = "default_button_toggle";

    /// <summary>
    /// 「按钮」这种绑定的键码：键盘上不存在这个键，只有右下角的屏幕按钮会合成它
    ///
    /// 绑定把它当成**一个普通的键值**：`keycode == BUTTON_KEYCODE` 就是「这个动作绑的是按钮」。
    /// 所以设成按钮时原来的键盘键直接被覆盖掉（不保存、不恢复），不会出现
    /// 「一个动作既有 F 又有个按钮」这种半吊子状态。
    /// </summary>
    public const int BUTTON_KEYCODE = 1;

    /// <summary>「按钮」在面板 / 屏幕按钮上的显示文本</summary>
    public const string BUTTON_TEXT = "按钮";

    /// <summary>屏幕按钮那一列的画布层号：在设置面板（128）之下、场景之上</summary>
    public const int SCREEN_LAYER = 127;

    /// <summary>
    /// 屏幕按钮列贴**右下角**的留白（像素）
    ///
    /// 固定右下角、不避让原 UI：和主菜单的「选项 / 帮助 / 退出」、图鉴的「关闭」重叠时就压在上面
    /// （玩家要求；只在设置面板打开时整列藏起来，免得露在面板下方又点不到）。
    /// </summary>
    public static readonly Vector2 SCREEN_MARGIN = new(24.0f, 20.0f);

    /// <summary>屏幕按钮之间的竖直间距</summary>
    private const int SCREEN_SEPARATION = 8;

    /// <summary>设置面板的开关动作 id</summary>
    public static readonly StringName ACTION_TOGGLE_SETTINGS = "settings.toggle";

    /// <summary>战斗内动作 id</summary>
    public static readonly StringName ACTION_SHOVEL = "battle.shovel";
    public static readonly StringName ACTION_PAUSE = "battle.pause";
    public static readonly StringName ACTION_MENU = "battle.menu";
    public static readonly StringName ACTION_COLLECT = "battle.collect";
    /// <summary>卡槽动作 id 前缀（battle.slot.1 … battle.slot.10）</summary>
    public static readonly StringName ACTION_CARD_SLOT = "battle.slot";
    public const int CARD_SLOT_COUNT = 10;

    public static KeyBindings Instance { get; private set; }

    /// <summary>action → {keycode:int, ctrl:bool, shift:bool, alt:bool}</summary>
    private readonly System.Collections.Generic.Dictionary<StringName, GodotDictionary> _bindings = new();
    /// <summary>action → 默认值（恢复默认用）</summary>
    private readonly System.Collections.Generic.Dictionary<StringName, GodotDictionary> _defaults = new();
    /// <summary>action → 显示名</summary>
    private readonly System.Collections.Generic.Dictionary<StringName, string> _labels = new();
    /// <summary>注册顺序（面板列表按它排）</summary>
    private readonly List<StringName> _order = new();
    /// <summary>存档里的覆盖值（action → binding），注册时才合并进来</summary>
    private readonly System.Collections.Generic.Dictionary<string, GodotDictionary> _saved = new();

    /// <summary>屏幕按钮那一列（右下角；只在有动作绑成「按钮」时才显示）</summary>
    private CanvasLayer _screenLayer;
    private VBoxContainer _screenButtons;
    /// <summary>本次启动是否把老存档的 Ctrl+M 迁成了「按钮」（迁过要在注册完动作后落盘）</summary>
    private bool _migrated_default_button;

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
        ReadSaved();
        // 默认快捷键：设置面板默认绑成「按钮」（右下角那个），不占键盘
        register_action(ACTION_TOGGLE_SETTINGS, "打开 / 关闭设置面板", BUTTON_KEYCODE);
        // 战斗快捷键：第 1~10 槽 = 数字 1~9、0；铲子 Q；暂停空格；游戏菜单 Esc
        for (var slot = 1; slot <= CARD_SLOT_COUNT; slot++)
        {
            register_action(card_slot_action(slot), $"卡槽 {slot}", CardSlotKeycode(slot));
        }
        register_action(ACTION_SHOVEL, "拿起 / 放下铲子", (int)Key.Q);
        register_action(ACTION_PAUSE, "暂停 / 继续（战斗中）", (int)Key.Space);
        register_action(ACTION_MENU, "游戏菜单（战斗中）", (int)Key.Escape);
        register_action(ACTION_COLLECT, "一键收集掉落物（战斗中）", (int)Key.A);
        // 屏幕按钮列：右下角，按钮绑定的动作在这里各占一格（没有就整列隐藏）
        _build_screen_ui();
        if (_migrated_default_button)
        {
            // 迁完立刻落盘：把结果与 [meta] 标记一起写死，下次启动不再迁
            Save();
        }
    }

    /// <summary>模态浮层（设置面板）盖着时把按钮列藏起来：它垫在面板下层，露出来也点不到</summary>
    public override void _Process(double delta)
    {
        if (_screenLayer == null)
        {
            return;
        }
        var hidden = GlobalUtils.Instance != null && GlobalUtils.Instance.is_modal_overlay_open();
        _screenLayer.Visible = !hidden;
    }

    /// <summary>第 slot 槽（1 起）的动作 id</summary>
    public static StringName card_slot_action(int slot)
    {
        return $"{ACTION_CARD_SLOT}.{slot}";
    }

    /// <summary>第 slot 槽的默认键：1~9 槽是数字键 1~9，第 10 槽是 0</summary>
    private static int CardSlotKeycode(int slot)
    {
        if (slot < 1 || slot > CARD_SLOT_COUNT)
        {
            return 0;
        }
        return slot == CARD_SLOT_COUNT ? (int)Key.Key0 : (int)Key.Key1 + (slot - 1);
    }

    //region 注册与读取

    /// <summary>注册一个快捷键动作（幂等：同 id 重复注册直接返回）</summary>
    public void register_action(StringName action, string label, int keycode,
        bool ctrl = false, bool shift = false, bool alt = false)
    {
        if (_bindings.ContainsKey(action))
        {
            Log.Warn("KeyBindings：动作重复注册，已忽略：", action);
            return;
        }
        var fallback = MakeBinding(keycode, ctrl, shift, alt);
        var binding = fallback.Duplicate();
        if (_saved.TryGetValue(action.ToString(), out var stored))
        {
            binding = MergeSaved(stored, fallback);
        }
        _defaults[action] = fallback;
        _bindings[action] = binding;
        _labels[action] = label;
        _order.Add(action);
        ApplyToInputMap(action);
        // 存档里这个动作可能存的是「按钮」：模组晚注册的动作也要把按钮摆出来
        _refresh_screen_ui();
    }

    /// <summary>所有已注册动作（注册顺序）</summary>
    public Godot.Collections.Array<StringName> get_actions()
    {
        var result = new Godot.Collections.Array<StringName>();
        foreach (var action in _order)
        {
            result.Add(action);
        }
        return result;
    }

    /// <summary>动作是否存在</summary>
    public bool has_action(StringName action)
    {
        return _bindings.ContainsKey(action);
    }

    /// <summary>面板显示名</summary>
    public string get_label(StringName action)
    {
        return _labels.TryGetValue(action, out var label) ? label : action.ToString();
    }

    /// <summary>当前绑定（副本；空字典 = 未注册）</summary>
    public GodotDictionary get_binding(StringName action)
    {
        return _bindings.TryGetValue(action, out var binding) ? binding.Duplicate() : new GodotDictionary();
    }

    /// <summary>默认绑定（副本；恢复默认用）</summary>
    public GodotDictionary get_default(StringName action)
    {
        return _defaults.TryGetValue(action, out var binding) ? binding.Duplicate() : new GodotDictionary();
    }

    /// <summary>当前绑定的文字形式，如 "Ctrl + M"</summary>
    public string action_text(StringName action)
    {
        return binding_to_text(get_binding(action));
    }

    /// <summary>绑定 → 文字（面板按钮上显示）</summary>
    public string binding_to_text(GodotDictionary binding)
    {
        if (binding.Count == 0)
        {
            return "未设置";
        }
        var keycode = binding.GetValueOrDefault("keycode", 0).AsInt32();
        // 「按钮」就是一种键：只写「按钮」，不再提原来那个键盘键（它已经不在绑定里了）
        if (keycode == BUTTON_KEYCODE)
        {
            return BUTTON_TEXT;
        }
        var parts = new List<string>();
        if (binding.GetValueOrDefault("ctrl", false).AsBool())
        {
            parts.Add("Ctrl");
        }
        if (binding.GetValueOrDefault("shift", false).AsBool())
        {
            parts.Add("Shift");
        }
        if (binding.GetValueOrDefault("alt", false).AsBool())
        {
            parts.Add("Alt");
        }
        parts.Add(keycode != 0 ? OS.GetKeycodeString((Key)keycode) : "未设置");
        return string.Join(" + ", parts);
    }

    //endregion

    //region 修改与重置

    /// <summary>
    /// 改绑一个动作：立即写进 InputMap、落盘、发 binding_changed
    ///
    /// `keycode` 传 0 = 解绑（这个动作以后不响应键盘）；传 <see cref="BUTTON_KEYCODE"/> = 绑成
    /// 屏幕按钮。三种绑定互相覆盖，不留历史。
    /// </summary>
    public bool set_binding(StringName action, int keycode,
        bool ctrl = false, bool shift = false, bool alt = false)
    {
        if (!_bindings.ContainsKey(action))
        {
            Log.Warn("KeyBindings：未注册的动作，无法改键：", action);
            return false;
        }
        if (keycode < 0)
        {
            Log.Warn("KeyBindings：按键无效（keycode < 0），忽略：", action);
            return false;
        }
        _bindings[action] = MakeBinding(keycode, ctrl, shift, alt);
        ApplyToInputMap(action);
        // 绑定本身决定右下角有没有按钮：进 / 出按钮模式都要重排那一列
        _refresh_screen_ui();
        Save();
        EmitSignal(SignalName.BindingChanged, action);
        CoreEvents.emit(CoreEvents.KEY_BINDING_CHANGED, new GodotDictionary
        {
            { "action", action },
            { "binding", get_binding(action) },
        });
        return true;
    }

    /// <summary>单个动作恢复默认</summary>
    public bool reset_action(StringName action)
    {
        if (!_bindings.ContainsKey(action) || !_defaults.ContainsKey(action))
        {
            return false;
        }
        _bindings[action] = _defaults[action].Duplicate();
        ApplyToInputMap(action);
        _refresh_screen_ui();
        Save();
        EmitSignal(SignalName.BindingChanged, action);
        CoreEvents.emit(CoreEvents.KEY_BINDING_CHANGED, new GodotDictionary
        {
            { "action", action },
            { "binding", get_binding(action) },
        });
        return true;
    }

    /// <summary>全部恢复默认（逐个发 binding_changed）</summary>
    public void reset_all()
    {
        foreach (var action in _order)
        {
            if (!_defaults.ContainsKey(action))
            {
                continue;
            }
            _bindings[action] = _defaults[action].Duplicate();
            ApplyToInputMap(action);
            EmitSignal(SignalName.BindingChanged, action);
            CoreEvents.emit(CoreEvents.KEY_BINDING_CHANGED, new GodotDictionary
            {
                { "action", action },
                { "binding", get_binding(action) },
            });
        }
        _refresh_screen_ui();
        Save();
    }

    /// <summary>
    /// 把绑定换成 / 换出「按钮」（快捷键页「点两次」走的就是这里）
    ///
    /// 开 = 绑定变成 <see cref="BUTTON_KEYCODE"/>，原来那个键盘键直接丢弃（不保存、也不恢复）；
    /// 关 = 变成未绑定（0），等玩家按一个新键 —— 不会把旧键捡回来。
    /// </summary>
    public bool set_screen_button_on(StringName action, bool on)
    {
        return set_binding(action, on ? BUTTON_KEYCODE : 0, false, false, false);
    }

    /// <summary>某个动作现在绑的是不是「按钮」（= 右下角有没有它的屏幕按钮）</summary>
    public bool is_screen_button_on(StringName action)
    {
        return _bindings.TryGetValue(action, out var binding)
            && binding.Count > 0
            && binding["keycode"].AsInt32() == BUTTON_KEYCODE;
    }

    /// <summary>与 action 撞键的其它动作（没有冲突返回空 StringName）</summary>
    public StringName find_conflict(StringName action)
    {
        var binding = get_binding(action);
        if (binding.Count == 0)
        {
            return default;
        }
        // 「按钮」不占键盘（键盘按不出来），所以它既不和谁冲突、别人也不用避开它
        if (is_screen_button_on(action))
        {
            return default;
        }
        foreach (var other in _order)
        {
            if (other == action || is_screen_button_on(other))
            {
                continue;
            }
            if (SameBinding(get_binding(other), binding))
            {
                return other;
            }
        }
        return default;
    }

    //endregion

    //region 屏幕按钮（右下角）

    /// <summary>
    /// 模拟按一下绑成「按钮」的动作（点右下角那个按钮走这里）
    ///
    /// `Input.ActionPress()` 不行：它只改动作状态、不产生 `InputEventKey`，而全工程的快捷键
    /// 都挂在 `_input` 里判 `event.IsActionPressed(...)`，收不到事件就等于没按。
    ///
    /// 按钮代替键盘：这个动作平时在 InputMap 里没有事件（键盘按不出来），
    /// 所以合成按键前先把绑定临时挂回去，松手后再摘掉。
    /// </summary>
    public bool trigger_action(StringName action)
    {
        if (!is_screen_button_on(action))
        {
            return false;
        }
        var binding = get_binding(action);
        _add_binding_event(action, binding);
        var press = new InputEventKey
        {
            Keycode = (Key)BUTTON_KEYCODE,
            PhysicalKeycode = (Key)BUTTON_KEYCODE,
            Pressed = true,
        };
        Input.ParseInputEvent(press);
        _release_after_frame(action, press);
        return true;
    }

    /// <summary>下一帧补一个「松开」，再把临时挂回去的事件摘掉（回到「键盘不响」）</summary>
    private async void _release_after_frame(StringName action, InputEventKey press)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var release = (InputEventKey)press.Duplicate();
        release.Pressed = false;
        Input.ParseInputEvent(release);
        ApplyToInputMap(action);
    }

    /// <summary>建右下角那一列（`KeyBindings` 是 autoload，换场景不丢）</summary>
    private void _build_screen_ui()
    {
        _screenLayer = new CanvasLayer
        {
            Name = "ScreenShortcuts",
            Layer = SCREEN_LAYER,
            // 进关卡暂停时照样能点（与设置面板同口径）
            ProcessMode = ProcessModeEnum.Always,
        };
        AddChild(_screenLayer);

        var margin = new MarginContainer
        {
            Name = "Margin",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_bottom", (int)SCREEN_MARGIN.Y);
        margin.AddThemeConstantOverride("margin_right", (int)SCREEN_MARGIN.X);
        _screenLayer.AddChild(margin);
        // 安卓实机：CanvasLayer 下的全屏 Control 可能停在 0 尺寸 —— 整列会跑到左上角，
        // 自己钉住视口（右下角对齐靠这个矩形），见 `PvzViewportFit`
        PvzViewportFit.attach(margin);

        _screenButtons = new VBoxContainer
        {
            Name = "Buttons",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            // 整列贴右下角，往上排
            Alignment = BoxContainer.AlignmentMode.End,
        };
        _screenButtons.AddThemeConstantOverride("separation", SCREEN_SEPARATION);
        margin.AddChild(_screenButtons);
        _refresh_screen_ui();
    }

    /// <summary>按「哪些动作绑成按钮」重建那一列（开 / 关按钮模式、恢复默认都走它）</summary>
    private void _refresh_screen_ui()
    {
        if (_screenButtons == null)
        {
            return;
        }
        foreach (var child in _screenButtons.GetChildren())
        {
            _screenButtons.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var action in _order)
        {
            if (!is_screen_button_on(action))
            {
                continue;
            }
            var label = get_label(action);
            var button = UiStyle.make_button(label);
            // 节点名里的 `.` 会被引擎换成 `_`，这里先换掉，路径才和实际一致
            button.Name = "ScreenButton_" + action.ToString().Replace('.', '_');
            // 靠右对齐：VBox 撑满整行，按钮只占文字宽
            button.SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd;
            button.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
            button.TooltipText = $"{label}：按一下 = {BUTTON_TEXT}（它代替键盘：键盘按原键不响）";
            button.Pressed += () => trigger_action(action);
            _screenButtons.AddChild(button);
        }
        _screenButtons.Visible = _screenButtons.GetChildCount() > 0;
    }

    //endregion

    //region 内部

    private static GodotDictionary MakeBinding(int keycode, bool ctrl, bool shift, bool alt)
    {
        return new GodotDictionary
        {
            { "keycode", keycode },
            { "ctrl", ctrl },
            { "shift", shift },
            { "alt", alt },
        };
    }

    private static bool SameBinding(GodotDictionary a, GodotDictionary b)
    {
        return a.GetValueOrDefault("keycode", 0).AsInt32() == b.GetValueOrDefault("keycode", 0).AsInt32()
            && a.GetValueOrDefault("ctrl", false).AsBool() == b.GetValueOrDefault("ctrl", false).AsBool()
            && a.GetValueOrDefault("shift", false).AsBool() == b.GetValueOrDefault("shift", false).AsBool()
            && a.GetValueOrDefault("alt", false).AsBool() == b.GetValueOrDefault("alt", false).AsBool();
    }

    /// <summary>存档值 → 绑定；缺字段 / 非法 keycode 时逐项回落到默认</summary>
    private static GodotDictionary MergeSaved(GodotDictionary stored, GodotDictionary fallback)
    {
        var keycode = stored.GetValueOrDefault("keycode", fallback["keycode"]).AsInt32();
        if (keycode == 0)
        {
            return fallback.Duplicate();
        }
        return MakeBinding(keycode,
            stored.GetValueOrDefault("ctrl", fallback["ctrl"]).AsBool(),
            stored.GetValueOrDefault("shift", fallback["shift"]).AsBool(),
            stored.GetValueOrDefault("alt", fallback["alt"]).AsBool());
    }

    /// <summary>
    /// 把绑定写进 InputMap：没动作就建，有就清空事件再挂一条
    ///
    /// 「按钮」与「未设置」都不挂事件 —— 绑成按钮 = 这个动作由屏幕按钮代替键盘，
    /// 键盘按原键不响；按钮那一下由 <see cref="trigger_action"/> 临时挂回去。
    /// </summary>
    private void ApplyToInputMap(StringName action)
    {
        if (!_bindings.TryGetValue(action, out var binding) || binding.Count == 0)
        {
            return;
        }
        if (InputMap.HasAction(action))
        {
            InputMap.ActionEraseEvents(action);
        }
        else
        {
            InputMap.AddAction(action);
        }
        var keycode = binding["keycode"].AsInt32();
        if (keycode == 0 || keycode == BUTTON_KEYCODE)
        {
            return;
        }
        _add_binding_event(action, binding);
    }

    /// <summary>把一份绑定挂成 InputMap 事件（不管当前是不是「按钮」模式）</summary>
    private static void _add_binding_event(StringName action, GodotDictionary binding)
    {
        var keycode = binding.GetValueOrDefault("keycode", 0).AsInt32();
        if (keycode == 0)
        {
            return;
        }
        var inputEvent = new InputEventKey
        {
            // keycode 与 physical_keycode 一起给：非 QWERTY 布局下物理键位也能命中
            Keycode = (Key)keycode,
            PhysicalKeycode = (Key)keycode,
            CtrlPressed = binding.GetValueOrDefault("ctrl", false).AsBool(),
            ShiftPressed = binding.GetValueOrDefault("shift", false).AsBool(),
            AltPressed = binding.GetValueOrDefault("alt", false).AsBool(),
        };
        InputMap.ActionAddEvent(action, inputEvent);
    }

    private void Save()
    {
        var cfg = new ConfigFile();
        foreach (var action in _order)
        {
            cfg.SetValue(SECTION, action.ToString(), _bindings[action]);
        }
        // 迁移标记：写过一次就代表「默认值改按钮」这件事已经处理过，`ReadSaved()` 不再重迁
        cfg.SetValue(META_SECTION, MIGRATION_DEFAULT_BUTTON, true);
        var err = cfg.Save(SAVE_PATH);
        if (err != Error.Ok)
        {
            Log.Warn($"KeyBindings：写入 {SAVE_PATH} 失败({(int)err})");
        }
    }

    private void ReadSaved()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SAVE_PATH) != Error.Ok)
        {
            return;
        }
        if (cfg.HasSection(SECTION))
        {
            foreach (var key in cfg.GetSectionKeys(SECTION))
            {
                var value = cfg.GetValue(SECTION, key);
                if (value.VariantType == Variant.Type.Dictionary)
                {
                    _saved[key] = value.AsGodotDictionary();
                }
            }
        }
        _migrate_default_button(cfg);
    }

    /// <summary>
    /// 老存档迁移：设置面板的默认快捷键从 Ctrl+M 改成「按钮」（右下角）
    ///
    /// 只在 `[meta]` 里没有标记时跑一次：存档里仍是**旧默认**（Ctrl+M）= 玩家没改过，换成按钮；
    /// 玩家自己改过的键一律不动。标记由 `Save()` 写，迁完之后再把键改回 Ctrl+M 也不会被改。
    /// </summary>
    private void _migrate_default_button(ConfigFile cfg)
    {
        if (cfg.GetValue(META_SECTION, MIGRATION_DEFAULT_BUTTON, false).AsBool())
        {
            return;
        }
        _migrated_default_button = true;
        var key = ACTION_TOGGLE_SETTINGS.ToString();
        if (_saved.TryGetValue(key, out var saved)
            && SameBinding(saved, MakeBinding((int)Key.M, true, false, false)))
        {
            _saved[key] = MakeBinding(BUTTON_KEYCODE, false, false, false);
        }
    }

    //endregion
}
