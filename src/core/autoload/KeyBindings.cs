using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 快捷键注册表 + 重绑定 + 存档（autoload: KeyBindings）
///
/// 移植自 `src/core/autoload/key_bindings.gd`：项目没有 [input] 段，
/// 所有快捷键都在运行时注册成 InputMap 动作；存档在 `user://settings.cfg` 的 [keybindings] 段。
/// </summary>
public partial class KeyBindings : Node
{
    /// <summary>任一快捷键被改动（重绑定 / 恢复默认）后发出</summary>
    [Signal]
    public delegate void BindingChangedEventHandler(StringName action);

    public const string SAVE_PATH = "user://settings.cfg";
    public const string SECTION = "keybindings";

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
        // 默认快捷键：Ctrl+M 开关设置面板
        register_action(ACTION_TOGGLE_SETTINGS, "打开 / 关闭设置面板", (int)Key.M, true);
        // 战斗快捷键：第 1~10 槽 = 数字 1~9、0；铲子 Q；暂停空格；游戏菜单 Esc
        for (var slot = 1; slot <= CARD_SLOT_COUNT; slot++)
        {
            register_action(card_slot_action(slot), $"卡槽 {slot}", CardSlotKeycode(slot));
        }
        register_action(ACTION_SHOVEL, "拿起 / 放下铲子", (int)Key.Q);
        register_action(ACTION_PAUSE, "暂停 / 继续（战斗中）", (int)Key.Space);
        register_action(ACTION_MENU, "游戏菜单（战斗中）", (int)Key.Escape);
        register_action(ACTION_COLLECT, "一键收集掉落物（战斗中）", (int)Key.A);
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
        var keycode = binding.GetValueOrDefault("keycode", 0).AsInt32();
        parts.Add(keycode != 0 ? OS.GetKeycodeString((Key)keycode) : "未设置");
        return string.Join(" + ", parts);
    }

    //endregion

    //region 修改与重置

    /// <summary>改绑一个动作：立即写进 InputMap、落盘、发 binding_changed</summary>
    public bool set_binding(StringName action, int keycode,
        bool ctrl = false, bool shift = false, bool alt = false)
    {
        if (!_bindings.ContainsKey(action))
        {
            Log.Warn("KeyBindings：未注册的动作，无法改键：", action);
            return false;
        }
        if (keycode == 0)
        {
            Log.Warn("KeyBindings：按键无效（keycode=0），忽略：", action);
            return false;
        }
        _bindings[action] = MakeBinding(keycode, ctrl, shift, alt);
        ApplyToInputMap(action);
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
        Save();
    }

    /// <summary>与 action 撞键的其它动作（没有冲突返回空 StringName）</summary>
    public StringName find_conflict(StringName action)
    {
        var binding = get_binding(action);
        if (binding.Count == 0)
        {
            return default;
        }
        foreach (var other in _order)
        {
            if (other == action)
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

    /// <summary>把绑定写进 InputMap：没动作就建，有就清空事件再挂一条</summary>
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
        var inputEvent = new InputEventKey
        {
            // keycode 与 physical_keycode 一起给：非 QWERTY 布局下物理键位也能命中
            Keycode = (Key)keycode,
            PhysicalKeycode = (Key)keycode,
            CtrlPressed = binding["ctrl"].AsBool(),
            ShiftPressed = binding["shift"].AsBool(),
            AltPressed = binding["alt"].AsBool(),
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
        if (!cfg.HasSection(SECTION))
        {
            return;
        }
        foreach (var key in cfg.GetSectionKeys(SECTION))
        {
            var value = cfg.GetValue(SECTION, key);
            if (value.VariantType == Variant.Type.Dictionary)
            {
                _saved[key] = value.AsGodotDictionary();
            }
        }
    }

    //endregion
}
