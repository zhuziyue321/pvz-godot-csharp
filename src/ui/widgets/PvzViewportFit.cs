using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 把「挂在 CanvasLayer 下的 Control」按视口钉成固定矩形 / 固定宽度。
///
/// 为什么需要：安卓实机（2026-12-11 反馈，APK 导出后）战斗里按暂停，面板整体缩在屏幕
/// **左上角**，只剩右下四分之一露在画面里 —— 说明它父级（`UILayer/Overlay`）的矩形是
/// `(0,0)`：面板按 0.5 锚点居中，就落在原点四周。桌面上同一条链路的尺寸是 1066x600，
/// 所以这个问题只在手机上暴露。
///
/// 踩过的坑：只改 `Size` 没用 —— 节点带着全屏锚点，任何一次父级尺寸重算都会把它够回 0，
/// 必须连**锚点**一起换成左上 / 上宽，矩形只剩偏移量，不再随父级变化。
///
/// 同类受害者（都是 CanvasLayer 的直接子节点，都靠父级尺寸摆位）：`UILayer/Overlay` 下的
/// 暂停 / 确认 / 结算 / 失败 / 图鉴、`BackdropLayer` 的黑底、转场用的白幕 / 黑幕 / 闪白、
/// 进关「{用户名}的房子」（横向铺满居中）、autoload 设置面板、右下角快捷键提示列。
///
/// <see cref="attach"/> 是给「长期存在」的宿主用的：钉一次 + 视口变化自动重钉 + 视口还没尺寸时
/// 逐帧重试（安卓启动早期视口可能是 0）。<see cref="fit"/> 留给「弹面板之前再钉一次」这种一次性兜底。
/// </summary>
public static class PvzViewportFit
{
    /// <summary>
    /// 把 [param node] 摆成「原点 = 视口左上、大小 = 视口」。视口尺寸还没就绪时什么都不做，
    /// 返回是否真的钉上了。
    /// </summary>
    public static bool fit(Control node)
    {
        if (!_usable(node))
        {
            return false;
        }
        var view = node.GetViewportRect().Size;
        if (view.X <= 0.0f || view.Y <= 0.0f)
        {
            return false;
        }
        node.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        if (node.Position != Vector2.Zero)
        {
            node.Position = Vector2.Zero;
        }
        if (!node.Size.IsEqualApprox(view))
        {
            node.Size = view;
        }
        return true;
    }

    /// <summary>
    /// 只把横向铺满视口（左上 + 右上锚点，纵向偏移原样保留）：
    /// 给「贴屏幕顶部、按整屏中线居中」这类窄条用（进关的房子名）。
    /// </summary>
    public static bool fit_width(Control node)
    {
        if (!_usable(node))
        {
            return false;
        }
        if (node.GetViewportRect().Size.X <= 0.0f)
        {
            return false;
        }
        node.AnchorLeft = 0.0f;
        node.AnchorRight = 1.0f;
        node.OffsetLeft = 0.0f;
        node.OffsetRight = 0.0f;
        return true;
    }

    /// <summary>
    /// 长期宿主：立刻钉一次，并在视口尺寸变化时重钉；视口还没尺寸（安卓启动早期）就逐帧重试。
    ///
    /// [param width_only] = 只跟宽度（见 <see cref="fit_width"/>）。
    /// 只能对「自己铺满视口」的节点用：对容器里的子控件调会把布局压平。
    /// </summary>
    public static void attach(Control node, bool width_only = false)
    {
        if (!_usable(node))
        {
            return;
        }
        node.GetViewport().SizeChanged += () =>
        {
            if (_usable(node))
            {
                _apply(node, width_only);
            }
        };
        if (!_apply(node, width_only))
        {
            _ = _retry(node, width_only);
        }
    }

    private static bool _apply(Control node, bool width_only)
    {
        return width_only ? fit_width(node) : fit(node);
    }

    /// <summary>视口尺寸迟到时逐帧补钉（最多 4 秒，够安卓把 surface 建好）</summary>
    private static async Task _retry(Control node, bool width_only)
    {
        for (var i = 0; i < 240; i++)
        {
            if (!_usable(node))
            {
                return;
            }
            await node.ToSignal(node.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!_usable(node))
            {
                return;
            }
            if (_apply(node, width_only))
            {
                return;
            }
        }
    }

    private static bool _usable(Control node)
    {
        return node != null && GodotObject.IsInstanceValid(node) && node.IsInsideTree();
    }
}
