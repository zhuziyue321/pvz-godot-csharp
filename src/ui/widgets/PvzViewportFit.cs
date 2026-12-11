using Godot;

namespace Pvz;

/// <summary>
/// 把一个「挂在 CanvasLayer 下的全屏 Control」按当前视口改成固定矩形（左上锚 + 视口尺寸）。
///
/// 为什么需要：安卓实机（2026-12-11 反馈，APK 导出后）战斗里按暂停，面板整体缩在屏幕
/// **左上角**，只剩右下四分之一露在画面里 —— 说明它父级（`UILayer/Overlay`）的矩形是
/// `(0,0)`：面板按 0.5 锚点居中，就落在原点四周。桌面上同一条链路的尺寸是 1066x600，
/// 所以这个问题只在手机上暴露。
///
/// 只改 `Size` 没用：控制节点带着全屏锚点，任何一次父级尺寸重算都会把它够回 0。
/// 所以这里连锚点一起改成**左上锚**，矩形只剩偏移量，不再随父级变化；换比例时由调用方
/// （`BattleScreen._place_layers()` / `open()`）再钉一次。
///
/// 剩一个前提：宿主的原点必须是视口原点（`UILayer` 的 CanvasLayer 不跟随相机，成立）。
/// </summary>
public static class PvzViewportFit
{
    /// <summary>
    /// 把 [param node] 摆成「原点 = 视口左上、大小 = 视口」。视口尺寸还没就绪时什么都不做，
    /// 返回是否真的钉上了。
    /// </summary>
    public static bool fit(Control node)
    {
        if (node == null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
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
}
