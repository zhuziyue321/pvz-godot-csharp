using Godot;
using System.Globalization;

namespace Pvz.Mods.ExampleSettings;

/// <summary>
/// 设置示例模组：演示「模组设置显示在设置面板『模组』页的右侧详情里」
///
/// 移植自 `../pvz-dream-refactor/mods/example_settings/main.gd`（源：`../Dream/mods_builtin/example_settings`）。
/// 模组在 `on_load()` 里 `set_settings_builder(_build_settings)` 交出构建器；玩家在
/// 「模组」页左侧选中本模组时，右侧详情末尾出现「设置」一段，四类设置项各一个：
///   · `add_toggle()` —— 开关（bool）
///   · `add_slider()` —— 滑条（float）
///   · `add_option()` —— 下拉（int 下标，对应候选数组第几项）
///   · `add_text()`   —— 文本（String）
///
/// **不实现具体功能**：改动只写进模组私有的 `data` 并记一行日志 —— 不影响游戏行为、
/// 也不落盘（每次启动回到默认值）。复制这个目录改 id / name 就是一个新模组；
/// 要真的起作用，把各回调里的赋值换成业务逻辑，要跨启动保留就自己存 `user://`。
///
/// 换掉 / 重启后禁用模组时 `data` 会随实例一起丢，所以设置项只在实例存在时显示
/// （详情由 `ModsBrowser` 重建，值从 `data` 现读）。
///
/// 关联：`docs/架构.md` §模组 ｜ `SettingsPage.cs`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>各类设置的默认值（本示例不落盘，每次启动回到这里）</summary>
    public const bool DEFAULT_ENABLED = true;
    public const float DEFAULT_SPEED = 1.0f;
    public const float SPEED_MIN = 0.5f;
    public const float SPEED_MAX = 3.0f;
    public const float SPEED_STEP = 0.1f;
    public const int DEFAULT_OPTION = 0;
    public const string DEFAULT_TEXT = "示例文本";
    /// <summary>下拉候选：下标即存的值，文案随便改</summary>
    public static readonly string[] OPTIONS = { "选项一", "选项二", "选项三" };

    public override void on_load()
    {
        _reset_values();
        // 交出构建器即可，不用自己建界面、也不占页签
        set_settings_builder(Callable.From<SettingsPage>(_build_settings));
    }

    /// <summary>默认值进 `data`：模组私有数据区，别的模组不该读写</summary>
    private void _reset_values()
    {
        data["enabled"] = DEFAULT_ENABLED;
        data["speed"] = DEFAULT_SPEED;
        data["option"] = DEFAULT_OPTION;
        data["text"] = DEFAULT_TEXT;
    }

    /// <summary>面板调用它拼设置项（此时 `SettingsPanel` 已就绪，模组在标题画面的安装阶段装）</summary>
    private void _build_settings(SettingsPage page)
    {
        page.add_toggle("开关（bool）",
            data.ContainsKey("enabled") ? data["enabled"].AsBool() : DEFAULT_ENABLED, _on_toggle_changed);
        page.add_slider("滑条（float）", SPEED_MIN, SPEED_MAX, SPEED_STEP,
            data.ContainsKey("speed") ? (float)data["speed"].AsDouble() : DEFAULT_SPEED, _on_slider_changed);
        page.add_option("下拉（枚举下标）", _option_items(),
            data.ContainsKey("option") ? data["option"].AsInt32() : DEFAULT_OPTION, _on_option_changed);
        page.add_text("文本（String）",
            data.ContainsKey("text") ? data["text"].AsString() : DEFAULT_TEXT, "输入后回车确认",
            _on_text_changed, _on_text_submitted);
    }

    private static Godot.Collections.Array<string> _option_items()
    {
        var items = new Godot.Collections.Array<string>();
        foreach (var option in OPTIONS)
        {
            items.Add(option);
        }
        return items;
    }

    private void _on_toggle_changed(bool value)
    {
        data["enabled"] = value;
        Log.Info($"[{id}] 开关 = {(value ? "开" : "关")}");
    }

    private void _on_slider_changed(float value)
    {
        data["speed"] = value;
        Log.Info($"[{id}] 滑条 = {value.ToString("F1", CultureInfo.InvariantCulture)}");
    }

    private void _on_option_changed(int index)
    {
        data["option"] = index;
        var text = index >= 0 && index < OPTIONS.Length ? OPTIONS[index] : "";
        Log.Info($"[{id}] 下拉 = 第 {index} 项（{text}）");
    }

    /// <summary>逐字回调：只收值，不记日志（否则打一个词就刷一片）</summary>
    private void _on_text_changed(string text)
    {
        data["text"] = text;
    }

    /// <summary>回车确认：落库 / 记日志放这里</summary>
    private void _on_text_submitted(string text)
    {
        data["text"] = text;
        Log.Info($"[{id}] 文本 = 「{text}」");
    }
}
