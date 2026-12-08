using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz.Mods.ExampleSimpleMode;

/// <summary>
/// 简单模式示例模组：设置面板「模组」页里的一个开关 + 一条改伤害的事件监听
///
/// 移植自 `../pvz-dream-refactor/mods/example_simple_mode/main.gd`（源：`../Dream/mods_builtin/example_simple_mode`）。
/// 演示一条完整的「模组设置 → 游戏行为」链路：
///   1. `on_load()` 里 `set_settings_builder()` 交出构建器，设置项出现在「模组」页右侧详情末尾；
///   2. 开关打开时才 `listen(CoreEvents.ENTITY_DAMAGE, ...)` 订阅受伤事件，关闭时 `unlisten()` 退订
///      —— 不是「一直听、再判开关」，这样能看清订阅的生命周期；
///   3. 监听里只改 `DamageKeys.AMOUNT`（×2），且只对僵尸动手；
///      事件发在护甲之前，所以护盾 / 头盔与本体一起翻倍（见 `docs/模块/伤害.md` §2）。
///
/// 开关状态存在 `user://example_simple_mode.cfg`：重启后按上次的值决定装完就订阅，还是等玩家打开。
/// 复制这个目录、改 id / name / 存档路径，就是一个新的「改伤害」模组。
///
/// 关联：`docs/模块/伤害.md` ｜ `CoreEvents.cs`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>僵尸受伤倍率（简单模式 = 僵尸更脆）</summary>
    public const int DAMAGE_MULTIPLIER = 2;
    /// <summary>开关存档：模组私有文件，不挤进核心的 `settings.cfg`</summary>
    public const string SAVE_PATH = "user://example_simple_mode.cfg";
    public const string SECTION = "settings";
    public const string KEY_SIMPLE_MODE = "simple_mode";

    /// <summary>当前是否已订阅 `entity.damage`（防止重复订阅 / 重复退订）</summary>
    private bool _subscribed;

    /// <summary>安装：读回开关、交出设置构建器；上次开着就立刻订阅</summary>
    public override void on_load()
    {
        data["simple_mode"] = _load_simple_mode();
        set_settings_builder(Callable.From<SettingsPage>(_build_settings));
        if (data["simple_mode"].AsBool())
        {
            _subscribe();
        }
        Log.Info($"[{id}] 已安装：简单模式 {_on_off(data["simple_mode"].AsBool())}");
    }

    /// <summary>卸载：`ModBase` 的释放流程也会兜底退订，这里先退干净</summary>
    public override void on_unload()
    {
        _unsubscribe();
    }

    /// <summary>设置面板「模组」页右侧详情末尾的一段：只有一个开关</summary>
    private void _build_settings(SettingsPage page)
    {
        page.add_toggle($"简单模式（僵尸受到伤害 ×{DAMAGE_MULTIPLIER}）",
            data.ContainsKey("simple_mode") && data["simple_mode"].AsBool(), _on_simple_mode_toggled);
        page.add_hint("打开后订阅 entity.damage：每只僵尸受到的伤害翻倍（护盾 / 头盔与本体一起算）。");
    }

    /// <summary>开关改动：记状态、落盘，并按新状态订阅 / 退订</summary>
    private void _on_simple_mode_toggled(bool pressed)
    {
        if (pressed == (data.ContainsKey("simple_mode") && data["simple_mode"].AsBool()))
        {
            return;
        }
        data["simple_mode"] = pressed;
        _save_simple_mode(pressed);
        if (pressed)
        {
            _subscribe();
            Log.Info($"[{id}] 简单模式已开启：僵尸受到伤害 ×{DAMAGE_MULTIPLIER}");
        }
        else
        {
            _unsubscribe();
            Log.Info($"[{id}] 简单模式已关闭：僵尸受到伤害恢复正常");
        }
    }

    /// <summary>订阅受伤事件（打开开关时）</summary>
    private void _subscribe()
    {
        if (_subscribed)
        {
            return;
        }
        listen(CoreEvents.ENTITY_DAMAGE, _on_entity_damage);
        _subscribed = true;
    }

    /// <summary>退订（关掉开关 / 卸载时）</summary>
    private void _unsubscribe()
    {
        if (!_subscribed)
        {
            return;
        }
        unlisten(CoreEvents.ENTITY_DAMAGE, _on_entity_damage);
        _subscribed = false;
    }

    /// <summary>
    /// `entity.damage`：扣血前、护甲前，payload 就是那本伤害字典
    ///
    /// 只认僵尸：植物 / 其它实体原样放行；`pvz:amount` 改了以后，护盾 / 头盔与本体都按新值结算。
    /// </summary>
    private static void _on_entity_damage(GodotDictionary payload)
    {
        if (!payload.ContainsKey(DamageKeys.ENTITY))
        {
            return;
        }
        var target = payload[DamageKeys.ENTITY];
        if (target.VariantType != Variant.Type.Object || target.AsGodotObject() is not Zombie)
        {
            return;
        }
        payload[DamageKeys.AMOUNT] = DamageKeys.amount(payload) * DAMAGE_MULTIPLIER;
    }

    //region 存档

    /// <summary>读开关（文件不存在 / 读失败都按关处理）</summary>
    private static bool _load_simple_mode()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SAVE_PATH) != Error.Ok)
        {
            return false;
        }
        return cfg.GetValue(SECTION, KEY_SIMPLE_MODE, false).AsBool();
    }

    /// <summary>只写自己这一段；写失败只告警，不影响本次会话里的开关</summary>
    private void _save_simple_mode(bool enabled)
    {
        var cfg = new ConfigFile();
        cfg.Load(SAVE_PATH);
        cfg.SetValue(SECTION, KEY_SIMPLE_MODE, enabled);
        var err = cfg.Save(SAVE_PATH);
        if (err != Error.Ok)
        {
            Log.Warn($"[{id}] 写入 {SAVE_PATH} 失败({(int)err})");
        }
    }

    private static string _on_off(bool enabled)
    {
        return enabled ? "开" : "关";
    }

    //endregion
}
