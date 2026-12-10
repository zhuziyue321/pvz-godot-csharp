using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 全局工具（autoload: GlobalUtils）
///
/// 移植自 `src/core/autoload/global_utils.gd`：模态覆盖层登记、原版动画小工具、
/// 「后台加载 + 帧末切换」的统一场景切换。
/// </summary>
public partial class GlobalUtils : Node
{
    public static GlobalUtils Instance { get; private set; }

    /// <summary>
    /// 判空用的「由 `""` 构造出来的空 StringName」（`default` 那个不能拿来比大小 / 转字符串）
    /// </summary>
    private static readonly StringName EMPTY_NAME = "";

    /// <summary>
    /// 是不是空 StringName。C0 契约把 GDScript 的 `&amp;""` 折成了 C# 的 `default`，
    /// 那种未初始化的 StringName 一调 `ToString()` / `IsEmpty` 就 NRE（只有 `==` 是安全的）。
    ///
    /// 判空一律走这里，别写 `x.ToString().Length == 0`。
    /// </summary>
    public static bool is_empty_name(StringName value)
    {
        return value == default(StringName) || value == EMPTY_NAME;
    }

    /// <summary>当前这次切换的序号：加载完成时序号变了 = 期间又发起了别的切换，旧结果丢弃</summary>
    private int _switchSerial;

    /// <summary>全屏模态覆盖层的登记表（设置面板这类常驻层自己登记）</summary>
    private readonly System.Collections.Generic.Dictionary<StringName, bool> _modalOverlays = new();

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

    //region 模态覆盖层

    /// <summary>登记 / 撤销一个全屏模态覆盖层；source 用稳定 id（如 settings_panel）</summary>
    public void set_modal_overlay(StringName source, bool open)
    {
        if (is_empty_name(source))
        {
            Log.Warn("GlobalUtils：模态登记缺少 id，忽略");
            return;
        }
        if (open)
        {
            _modalOverlays[source] = true;
        }
        else
        {
            _modalOverlays.Remove(source);
        }
    }

    /// <summary>现在有没有模态覆盖层开着（有 = 下层界面不该响应键鼠）</summary>
    public bool is_modal_overlay_open()
    {
        return _modalOverlays.Count > 0;
    }

    //endregion

    //region 原版动画小工具

    /// <summary>
    /// 原版 GetFlashingColor() 的秒口径版本：灰度呼吸，
    /// 灰度 = clamp(55 + 200 * |半周期 - 相位| / 半周期, 0, 255)。
    /// </summary>
    public Color flashing_color_at(float timeSeconds, float periodSeconds = 0.75f)
    {
        var period = Mathf.Max(periodSeconds, 0.001f);
        var half = period * 0.5f;
        var phase = Mathf.PosMod(Mathf.Max(timeSeconds, 0.0f), period);
        var gray = Mathf.RoundToInt(Mathf.Clamp(55.0f + 200.0f * Mathf.Abs(half - phase) / half, 0.0f, 255.0f));
        return Color.Color8((byte)gray, (byte)gray, (byte)gray);
    }

    /// <summary>原版 GetFlashingColor() 的 tick 口径（只留给还在用 tick 的数据表）</summary>
    public Color flashing_color(int counter, int flashTime = 75)
    {
        var period = Mathf.Max(flashTime, 1);
        var half = Mathf.Max(period / 2, 1);
        var gray = Mathf.Clamp(55 + 200 * Mathf.Abs(half - Mathf.PosMod(counter, period)) / half, 0, 255);
        return Color.Color8((byte)gray, (byte)gray, (byte)gray);
    }

    //endregion

    /// <summary>
    /// 切换主场景（全项目统一走这里，不要直接 change_scene_to_file）。
    /// 后台加载期间旧场景照常显示；加载完成后帧末切换。调用方 fire-and-forget。
    /// </summary>
    public void change_scene(string scenePath)
    {
        if (string.IsNullOrEmpty(scenePath))
        {
            Log.Error("GlobalUtils.change_scene：场景路径为空，忽略本次切换");
            return;
        }
        CoreEvents.emit(CoreEvents.CORE_SCENE_CHANGING, new GodotDictionary { { "path", scenePath } });
        _switchSerial += 1;
        ChangeSceneAsync(scenePath, _switchSerial);
    }

    /// <summary>后台加载目标场景，加载完成后帧末切换；serial 与 _switchSerial 不符时放弃</summary>
    private async void ChangeSceneAsync(string scenePath, int serial)
    {
        var tree = GetTree();
        if (tree == null)
        {
            return;
        }

        // 启动阶段预热过的场景（见 `AssetPreloader`）：模板已经在 `AssetRegistry` 缓存里，
        // 直接切，不再向 ResourceLoader 发起一次请求 —— 缓存命中时那个请求虽然也会拿到同一份
        // 资源，但仍要等后台线程回一轮，切屏会多顿一帧；这里连那一帧都省掉。
        if (AssetRegistry.is_cached(scenePath))
        {
            var preloaded = AssetRegistry.get_scene(scenePath);
            if (preloaded != null)
            {
                tree.CallDeferred(SceneTree.MethodName.ChangeSceneToPacked, preloaded);
                NotifySceneChanged(scenePath, serial);
                return;
            }
        }

        var oldScene = tree.CurrentScene;
        var oldProcessMode = Node.ProcessModeEnum.Inherit;
        if (oldScene != null && IsInstanceValid(oldScene) && oldScene.IsInsideTree())
        {
            oldProcessMode = oldScene.ProcessMode;
            oldScene.ProcessMode = Node.ProcessModeEnum.Disabled;
        }

        var err = ResourceLoader.LoadThreadedRequest(scenePath, "PackedScene");
        if (err != Error.Ok)
        {
            Log.Warn($"GlobalUtils.change_scene：后台加载请求失败({(int)err})，回落到同步切换：{scenePath}");
            RestoreOldScene(oldScene, oldProcessMode);
            tree.CallDeferred(SceneTree.MethodName.ChangeSceneToFile, scenePath);
            NotifySceneChanged(scenePath, serial);
            return;
        }

        while (true)
        {
            var status = ResourceLoader.LoadThreadedGetStatus(scenePath);
            if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                break;
            }
            if (status != ResourceLoader.ThreadLoadStatus.InProgress)
            {
                Log.Error($"GlobalUtils.change_scene：后台加载失败({(int)status})：{scenePath}");
                RestoreOldScene(oldScene, oldProcessMode);
                tree.CallDeferred(SceneTree.MethodName.ChangeSceneToFile, scenePath);
                NotifySceneChanged(scenePath, serial);
                return;
            }
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (serial != _switchSerial)
            {
                return;
            }
        }

        var packed = ResourceLoader.LoadThreadedGet(scenePath) as PackedScene;
        if (packed == null)
        {
            Log.Error($"GlobalUtils.change_scene：加载结果不是 PackedScene：{scenePath}");
            RestoreOldScene(oldScene, oldProcessMode);
            tree.CallDeferred(SceneTree.MethodName.ChangeSceneToFile, scenePath);
            NotifySceneChanged(scenePath, serial);
            return;
        }
        tree.CallDeferred(SceneTree.MethodName.ChangeSceneToPacked, packed);
        NotifySceneChanged(scenePath, serial);
    }

    /// <summary>切换完成后广播：等一帧让新场景 _ready 跑完，监听方拿到的就是可用场景</summary>
    private async void NotifySceneChanged(string scenePath, int serial)
    {
        var tree = GetTree();
        if (tree == null)
        {
            return;
        }
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (serial != _switchSerial)
        {
            return;
        }
        CoreEvents.emit(CoreEvents.CORE_SCENE_CHANGED, new GodotDictionary { { "path", scenePath } });
    }

    /// <summary>后台加载走不通时回落：把旧场景的 process_mode 放回去，交给引擎同步切</summary>
    private static void RestoreOldScene(Node oldScene, Node.ProcessModeEnum oldProcessMode)
    {
        if (oldScene != null && IsInstanceValid(oldScene))
        {
            oldScene.ProcessMode = oldProcessMode;
        }
    }
}
