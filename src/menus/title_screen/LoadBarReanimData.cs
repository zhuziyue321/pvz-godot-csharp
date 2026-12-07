using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 加载条上两段 reanim 的逐帧数据 —— **由 `tools/gen_loadbar_reanim_data.py` 从
/// `pak/reanim/LoadBar_sprout.reanim` / `LoadBar_Zombiehead.reanim` 生成，请勿手改**
/// （要改数据就改 .reanim 再跑一遍脚本）。
///
/// 为什么不用现成的 `.tres` 动画：`animation/` 里的资源是 R2Ga 转换产物，这两段
/// 加载条动画从没转过来；而 `.reanim`（XML）导出时不会进包，运行时读不到。
/// 所以只能在脚本里存一份数据，由 `title_screen` 播放。
///
/// 字段（全部相对 reanim 原点，单位 = 原版像素）：
///   f     帧号
///   x/y   **左上角**坐标 —— 原版 `Reanimation::DrawTrack` 先把矩阵平移 (宽/2, 高/2)，
///         而 `BltMatrix` 的顶点本来就是 (-宽/2,-高/2)，两个半宽正好抵消：
///         平移量最后落在**左上角**，旋转/缩放也绕左上角做。
///         → 对应 Godot 的 `Sprite2D.centered = false`（本项目所有 reanim 角色场景都是这么做的）。
///   rot   原版 `&lt;kx&gt;`，单位**度** → Godot 的 `rotation = deg_to_rad(kx)`
///   rot2  原版 `&lt;ky&gt;`，单位**度**；ky != kx 时是**斜切**（相差 180° 就是镜像），
///         Godot 用 `skew = deg_to_rad(ky - kx)` 还原，不能只取 kx。
///   sx/sy 缩放
///
/// 缺省字段沿用上一帧 —— 与 `ReanimationFillInMissingData` 语义一致。
/// 帧率为 18fps（原版 `TitleScreen.cpp`：`mAnimRate = 18.0f`，不是文件里的 12）。
/// 播放到最后一帧后保持（原版 `REANIM_PLAY_ONCE_AND_HOLD`）。
/// </summary>
public static partial class LoadBarReanimData
{
    public const double FRAME_RATE = 18.0;

    public const string SPROUT_BODY = "res://pak/reanim/sprout_body.png";
    public const string SPROUT_PETAL = "res://pak/reanim/sprout_petal.png";
    public const string ROCK1 = "res://pak/reanim/PotatoMine_rock1.png";
    public const string ROCK3 = "res://pak/reanim/PotatoMine_rock3.png";
    public const string ZOMBIE_HEAD = "res://pak/reanim/Zombie_head.png";
    public const string ZOMBIE_HAIR = "res://pak/reanim/Zombie_hair.png";
    public const string ZOMBIE_JAW = "res://pak/reanim/Zombie_jaw.png";

    /// <summary>小芽：数组顺序 = 原版 track 顺序 = 绘制顺序（先画的在下）</summary>
    public static readonly Godot.Collections.Array<GodotDictionary> SPROUT_TRACKS = new()
    {
        Track(ROCK3,
            new GodotDictionary { { "f", 4 }, { "x", 5.2 }, { "y", 22.6 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.2 }, { "sy", 0.2 } }),
        Track(SPROUT_BODY,
            new GodotDictionary { { "f", 4 }, { "x", 4.1 }, { "y", 25.5 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.134 }, { "sy", 0.025 } },
            new GodotDictionary { { "f", 5 }, { "x", 1.5 }, { "y", 17.1 }, { "sx", 0.452 }, { "sy", 0.304 } },
            new GodotDictionary { { "f", 6 }, { "x", 0.8 }, { "y", 7.5 }, { "sx", 0.569 }, { "sy", 0.624 } },
            new GodotDictionary { { "f", 7 }, { "y", -1.3 }, { "sx", 0.582 }, { "sy", 0.924 } },
            new GodotDictionary { { "f", 8 }, { "x", -1.5 }, { "y", 3.9 }, { "sx", 0.8 }, { "sy", 0.772 } },
            new GodotDictionary { { "f", 9 }, { "y", 4.2 }, { "sy", 0.763 } },
            new GodotDictionary { { "f", 10 }, { "y", 4.5 }, { "sy", 0.753 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 1 }, { "x", 3.3 }, { "y", 23.7 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.128 }, { "sy", 0.137 } },
            new GodotDictionary { { "f", 2 }, { "x", 1.7 }, { "y", 23.3 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.185 }, { "sy", 0.191 } },
            new GodotDictionary { { "f", 3 }, { "x", 0.2 }, { "rot", -14.7 }, { "rot2", -14.7 }, { "sx", 0.243 }, { "sy", 0.245 } },
            new GodotDictionary { { "f", 4 }, { "x", -1.2 }, { "y", 23.7 }, { "rot", -29.9 }, { "rot2", -29.9 }, { "sx", 0.3 }, { "sy", 0.3 } },
            new GodotDictionary { { "f", 5 }, { "x", -2.4 }, { "y", 25.6 }, { "rot", -59.9 }, { "rot2", -59.9 }, { "sx", 0.362 }, { "sy", 0.362 } },
            new GodotDictionary { { "f", 6 }, { "x", -2.1 }, { "y", 27.6 }, { "rot", -89.9 }, { "rot2", -89.9 }, { "sx", 0.424 }, { "sy", 0.424 } },
            new GodotDictionary { { "f", 7 }, { "x", -1.2 }, { "y", 28.8 }, { "rot", -104.9 }, { "rot2", -104.9 } },
            new GodotDictionary { { "f", 8 }, { "x", -0.2 }, { "y", 29.6 }, { "rot", -119.9 }, { "rot2", -119.9 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 6 }, { "x", 5.1 }, { "y", 24.5 }, { "rot", -29.9 }, { "rot2", -29.9 }, { "sx", 0.245 }, { "sy", 0.265 } },
            new GodotDictionary { { "f", 7 }, { "x", 5.3 }, { "y", 24 }, { "rot", -19.9 }, { "rot2", -19.9 }, { "sx", 0.29 }, { "sy", 0.296 } },
            new GodotDictionary { { "f", 8 }, { "x", 5.6 }, { "y", 23.3 }, { "rot", -9.9 }, { "rot2", -9.9 }, { "sx", 0.336 }, { "sy", 0.327 } },
            new GodotDictionary { { "f", 9 }, { "x", 6 }, { "y", 22.5 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.382 }, { "sy", 0.359 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 1 }, { "x", 1.9 }, { "y", 23.4 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 2 }, { "x", 1.7 }, { "y", 23.6 }, { "rot", 14.8 }, { "rot2", 14.8 } },
            new GodotDictionary { { "f", 3 }, { "x", 1.4 }, { "y", 23.9 } },
            new GodotDictionary { { "f", 4 }, { "x", 1.2 }, { "y", 24.1 }, { "rot", 15 }, { "rot2", 15 } },
            new GodotDictionary { { "f", 5 }, { "x", 1 }, { "y", 24 }, { "rot", 14.8 }, { "rot2", 14.8 } },
            new GodotDictionary { { "f", 6 }, { "x", 0.9 }, { "y", 23.8 }, { "rot", 15 }, { "rot2", 15 } },
            new GodotDictionary { { "f", 7 }, { "x", 1.2 }, { "y", 24.1 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 3 }, { "x", 6 }, { "y", 25.3 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.109 }, { "sy", 0.127 } },
            new GodotDictionary { { "f", 4 }, { "x", 6.4 }, { "y", 24.9 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 5 }, { "x", 6.6 }, { "y", 24.7 }, { "rot", 14.8 }, { "rot2", 14.8 } },
            new GodotDictionary { { "f", 6 }, { "x", 6.8 }, { "y", 24.3 }, { "rot", 15 }, { "rot2", 15 } },
            new GodotDictionary { { "f", 7 }, { "x", 6.4 }, { "y", 24.9 } }),
        Track(ROCK1,
            new GodotDictionary { { "f", 2 }, { "x", 4 }, { "y", 24.6 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 3 }, { "x", 3.2 }, { "y", 24.7 }, { "rot", -18.7 }, { "rot2", -18.7 }, { "sx", 0.288 }, { "sy", 0.288 } },
            new GodotDictionary { { "f", 4 }, { "x", 2.4 }, { "y", 25.3 }, { "rot", -37.5 }, { "rot2", -37.5 }, { "sx", 0.377 }, { "sy", 0.377 } },
            new GodotDictionary { { "f", 5 }, { "x", 1.8 }, { "y", 26.3 }, { "rot", -56.3 }, { "rot2", -56.3 }, { "sx", 0.466 }, { "sy", 0.466 } },
            new GodotDictionary { { "f", 6 }, { "y", 27.6 }, { "rot", -74.9 }, { "rot2", -74.9 }, { "sx", 0.555 }, { "sy", 0.555 } },
            new GodotDictionary { { "f", 7 }, { "x", 2.1 }, { "y", 28.1 }, { "rot", -89.9 }, { "rot2", -89.9 } },
            new GodotDictionary { { "f", 8 }, { "x", 2.6 }, { "y", 28.4 }, { "rot", -104.9 }, { "rot2", -104.9 } },
            new GodotDictionary { { "f", 9 }, { "x", 2.4 }, { "y", 28.7 } },
            new GodotDictionary { { "f", 10 }, { "x", 2.1 }, { "y", 28.9 } }),
        Track(SPROUT_PETAL,
            new GodotDictionary { { "f", 11 }, { "x", 5.1 }, { "y", 4.5 }, { "rot", 84.5 }, { "rot2", 82.5 }, { "sx", 0.035 }, { "sy", 0.027 } },
            new GodotDictionary { { "f", 12 }, { "x", 5.3 }, { "y", -1.3 }, { "sx", 0.467 }, { "sy", 0.463 } },
            new GodotDictionary { { "f", 13 }, { "x", 5.4 }, { "y", -7.3 }, { "sx", 0.9 }, { "sy", 0.9 } },
            new GodotDictionary { { "f", 14 }, { "x", 5.2 }, { "y", -6.9 }, { "rot", 84.7 }, { "sx", 0.85 }, { "sy", 0.85 } },
            new GodotDictionary { { "f", 15 }, { "x", 5 }, { "y", -6.4 }, { "rot", 84.5 }, { "sx", 0.8 }, { "sy", 0.8 } }),
        Track(SPROUT_PETAL,
            new GodotDictionary { { "f", 13 }, { "x", 5.8 }, { "y", 4.6 }, { "rot", 135 }, { "rot2", -44.9 }, { "sx", 0.024 }, { "sy", 0.024 } },
            new GodotDictionary { { "f", 14 }, { "x", 8.6 }, { "y", -0.2 }, { "sx", 0.462 }, { "sy", 0.462 } },
            new GodotDictionary { { "f", 15 }, { "x", 11.4 }, { "y", -5.2 }, { "sx", 0.9 }, { "sy", 0.9 } },
            new GodotDictionary { { "f", 16 }, { "x", 11.3 }, { "y", -4.5 }, { "sx", 0.85 }, { "sy", 0.85 } },
            new GodotDictionary { { "f", 17 }, { "x", 11.1 }, { "y", -4.1 }, { "sx", 0.8 }, { "sy", 0.8 } }),
        Track(SPROUT_PETAL,
            new GodotDictionary { { "f", 10 }, { "x", 3.3 }, { "y", 5.3 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.118 }, { "sy", 0.116 } },
            new GodotDictionary { { "f", 11 }, { "x", -1.7 }, { "y", 3.4 }, { "rot", 3.5 }, { "rot2", 3.5 }, { "sx", 0.509 }, { "sy", 0.508 } },
            new GodotDictionary { { "f", 12 }, { "x", -6.6 }, { "y", 0.8 }, { "rot", 7.3 }, { "rot2", 7.3 }, { "sx", 0.9 }, { "sy", 0.9 } },
            new GodotDictionary { { "f", 13 }, { "x", -6.2 }, { "y", 1.2 }, { "sx", 0.849 }, { "sy", 0.849 } },
            new GodotDictionary { { "f", 14 }, { "x", -5.7 }, { "y", 1.5 }, { "sx", 0.8 }, { "sy", 0.8 } }),
    };

    /// <summary>僵尸头（最后一处触发点）：头 + 头发 + 下巴 + 一堆土屑</summary>
    public static readonly Godot.Collections.Array<GodotDictionary> ZOMBIE_TRACKS = new()
    {
        Track(ZOMBIE_HEAD,
            new GodotDictionary { { "f", 9 }, { "x", -1.7 }, { "y", 18.9 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.328 }, { "sy", 0.216 } },
            new GodotDictionary { { "f", 10 }, { "x", -4.4 }, { "y", 5.1 }, { "rot", 2.3 }, { "rot2", 1.8 }, { "sx", 0.455 }, { "sy", 0.474 } },
            new GodotDictionary { { "f", 11 }, { "x", -6.5 }, { "y", -9 }, { "rot", 4.5 }, { "rot2", 3.5 }, { "sx", 0.582 }, { "sy", 0.732 } },
            new GodotDictionary { { "f", 12 }, { "x", -8.3 }, { "y", -23.4 }, { "rot", 7 }, { "rot2", 5.3 }, { "sx", 0.709 }, { "sy", 0.99 } },
            new GodotDictionary { { "f", 13 }, { "x", -11.7 }, { "y", -17.5 }, { "rot", 4.1 }, { "rot2", 3.3 }, { "sx", 0.754 }, { "sy", 0.894 } },
            new GodotDictionary { { "f", 14 }, { "x", -14.8 }, { "y", -11.8 }, { "rot", 1.5 }, { "rot2", 1.5 }, { "sx", 0.799 }, { "sy", 0.799 } },
            new GodotDictionary { { "f", 15 }, { "y", -11.2 }, { "rot", 1.3 }, { "sy", 0.792 } },
            new GodotDictionary { { "f", 16 }, { "y", -10.6 }, { "sy", 0.784 } },
            new GodotDictionary { { "f", 17 }, { "y", -10.1 }, { "rot", 1.5 }, { "rot2", 1.6 }, { "sy", 0.776 } }),
        Track(ZOMBIE_HAIR,
            new GodotDictionary { { "f", 9 }, { "x", -2.4 }, { "y", 18.1 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.303 }, { "sy", 0.214 } },
            new GodotDictionary { { "f", 10 }, { "x", -5 }, { "y", 4.1 }, { "rot", 0.8 }, { "rot2", 0.8 }, { "sx", 0.413 }, { "sy", 0.394 } },
            new GodotDictionary { { "f", 11 }, { "x", -7.4 }, { "y", -9.9 }, { "rot", 1.8 }, { "rot2", 1.8 }, { "sx", 0.524 }, { "sy", 0.574 } },
            new GodotDictionary { { "f", 12 }, { "x", -9.7 }, { "y", -24.1 }, { "rot", 2.8 }, { "rot2", 2.8 }, { "sx", 0.635 }, { "sy", 0.754 } },
            new GodotDictionary { { "f", 13 }, { "x", -11.1 }, { "y", -21.1 }, { "sy", 0.798 } },
            new GodotDictionary { { "f", 14 }, { "x", -18.4 }, { "y", -15 }, { "sx", 0.8 }, { "sy", 0.8 } },
            new GodotDictionary { { "f", 15 }, { "y", -14.2 }, { "sy", 0.791 } },
            new GodotDictionary { { "f", 16 }, { "x", -18.5 }, { "y", -13.4 }, { "sy", 0.782 } },
            new GodotDictionary { { "f", 17 }, { "y", -12.6 }, { "sy", 0.774 } }),
        Track(ZOMBIE_JAW,
            new GodotDictionary { { "f", 12 }, { "x", -8.3 }, { "y", 19 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.769 }, { "sy", 0.724 } },
            new GodotDictionary { { "f", 13 }, { "x", -9.1 }, { "y", 18.1 }, { "sx", 0.794 }, { "sy", 0.77 } },
            new GodotDictionary { { "f", 14 }, { "x", -9.9 }, { "y", 17.1 }, { "sx", 0.82 }, { "sy", 0.815 } },
            new GodotDictionary { { "f", 15 }, { "x", -10.2 }, { "y", 17.3 }, { "sx", 0.845 }, { "sy", 0.749 } },
            new GodotDictionary { { "f", 16 }, { "x", -10 }, { "y", 17.7 }, { "sx", 0.833 }, { "sy", 0.771 } },
            new GodotDictionary { { "f", 17 }, { "x", -9.9 }, { "y", 18 }, { "sx", 0.82 }, { "sy", 0.792 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 6 }, { "x", 10.5 }, { "y", 24.9 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 7 }, { "x", 11.1 }, { "y", 24.3 }, { "rot", 19.8 }, { "rot2", 19.8 }, { "sx", 0.233 }, { "sy", 0.233 } },
            new GodotDictionary { { "f", 8 }, { "x", 11.8 }, { "y", 23.6 }, { "rot", 24.8 }, { "rot2", 24.8 }, { "sx", 0.266 }, { "sy", 0.266 } },
            new GodotDictionary { { "f", 9 }, { "x", 12.5 }, { "y", 22.9 }, { "rot", 30 }, { "rot2", 30 }, { "sx", 0.3 }, { "sy", 0.3 } },
            new GodotDictionary { { "f", 10 }, { "x", 15.4 }, { "y", 22 }, { "rot", 44.9 }, { "rot2", 44.9 }, { "sx", 0.345 }, { "sy", 0.345 } },
            new GodotDictionary { { "f", 11 }, { "x", 18.6 }, { "y", 21.3 }, { "rot", 60 }, { "rot2", 60 }, { "sx", 0.391 }, { "sy", 0.391 } },
            new GodotDictionary { { "f", 12 }, { "x", 22.2 }, { "y", 20.9 }, { "rot", 75 }, { "rot2", 75 }, { "sx", 0.437 }, { "sy", 0.437 } },
            new GodotDictionary { { "f", 13 }, { "x", 23.9 }, { "y", 21.9 }, { "rot", 93.5 }, { "rot2", 93.5 }, { "sx", 0.436 }, { "sy", 0.436 } },
            new GodotDictionary { { "f", 14 }, { "x", 25.3 }, { "y", 23.3 }, { "rot", 112.3 }, { "rot2", 112.3 } },
            new GodotDictionary { { "f", 15 }, { "x", 25.9 }, { "y", 24.9 }, { "rot", 124.8 }, { "rot2", 124.8 } },
            new GodotDictionary { { "f", 16 }, { "x", 26.3 }, { "y", 26.5 }, { "rot", 137.4 }, { "rot2", 137.4 } },
            new GodotDictionary { { "f", 17 }, { "y", 28.1 }, { "rot", 150 }, { "rot2", 150 }, { "sx", 0.437 }, { "sy", 0.437 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 7 }, { "x", 9.4 }, { "y", 29.3 }, { "rot", -89.9 }, { "rot2", -89.9 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 8 }, { "x", 9.2 }, { "y", 28.9 }, { "rot", -74.9 }, { "rot2", -74.9 }, { "sx", 0.235 }, { "sy", 0.237 } },
            new GodotDictionary { { "f", 9 }, { "x", 9.1 }, { "y", 28.3 }, { "rot", -59.9 }, { "rot2", -59.9 }, { "sx", 0.27 }, { "sy", 0.274 } },
            new GodotDictionary { { "f", 10 }, { "x", 9.7 }, { "y", 27.3 }, { "rot", -39.8 }, { "rot2", -39.8 }, { "sx", 0.313 }, { "sy", 0.315 } },
            new GodotDictionary { { "f", 11 }, { "x", 10.9 }, { "y", 25.9 }, { "rot", -19.7 }, { "rot2", -19.7 }, { "sx", 0.356 }, { "sy", 0.358 } },
            new GodotDictionary { { "f", 12 }, { "x", 12.6 }, { "y", 24.2 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.4 }, { "sy", 0.4 } },
            new GodotDictionary { { "f", 13 }, { "y", 23.8 } },
            new GodotDictionary { { "f", 14 }, { "y", 23.4 } }),
        Track(ROCK1,
            new GodotDictionary { { "f", 10 }, { "x", 13.8 }, { "y", 27.5 }, { "rot", 135 }, { "rot2", 135 }, { "sx", 0.7 }, { "sy", 0.7 } },
            new GodotDictionary { { "f", 11 }, { "x", 14.4 }, { "y", 25.9 } },
            new GodotDictionary { { "f", 12 }, { "x", 15 }, { "y", 24.3 } },
            new GodotDictionary { { "f", 13 }, { "x", 15.7 }, { "y", 22.7 } },
            new GodotDictionary { { "f", 14 }, { "x", 16.8 }, { "y", 24.5 }, { "rot", 142.6 }, { "rot2", 142.6 }, { "sx", 0.699 }, { "sy", 0.699 } },
            new GodotDictionary { { "f", 15 }, { "x", 17.9 }, { "y", 26.4 }, { "rot", 150.1 }, { "rot2", 150.1 } },
            new GodotDictionary { { "f", 16 }, { "x", 18.7 }, { "y", 28 }, { "rot", 157.7 }, { "rot2", 157.7 } },
            new GodotDictionary { { "f", 17 }, { "x", 19.6 }, { "y", 29.8 }, { "rot", 165 }, { "rot2", 165 }, { "sx", 0.7 }, { "sy", 0.7 } }),
        Track(ROCK1,
            new GodotDictionary { { "f", 10 }, { "x", -0.3 }, { "y", 29.9 }, { "rot", -104.9 }, { "rot2", -104.9 }, { "sx", 0.555 }, { "sy", 0.555 } },
            new GodotDictionary { { "f", 11 }, { "x", -0.6 }, { "y", 28.6 }, { "rot", -114.9 }, { "rot2", -114.9 }, { "sx", 0.554 }, { "sy", 0.554 } },
            new GodotDictionary { { "f", 12 }, { "x", -0.7 }, { "y", 27.1 }, { "rot", -125 }, { "rot2", -125 } },
            new GodotDictionary { { "f", 13 }, { "x", -0.9 }, { "y", 25.6 }, { "rot", -134.9 }, { "rot2", -134.9 }, { "sx", 0.555 }, { "sy", 0.555 } },
            new GodotDictionary { { "f", 14 }, { "x", -0.5 }, { "y", 26.8 }, { "rot", -157.6 }, { "rot2", -157.6 }, { "sx", 0.554 }, { "sy", 0.554 } },
            new GodotDictionary { { "f", 15 }, { "x", -0.3 }, { "y", 27.6 }, { "rot", -179.9 }, { "rot2", -179.9 }, { "sx", 0.555 }, { "sy", 0.555 } }),
        Track(ROCK1,
            new GodotDictionary { { "f", 1 }, { "x", 4.1 }, { "y", 23.8 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.3 }, { "sy", 0.3 } },
            new GodotDictionary { { "f", 2 }, { "x", 5.1 }, { "y", 23.5 }, { "rot", 4.8 }, { "rot2", 4.8 }, { "sx", 0.367 }, { "sy", 0.367 } },
            new GodotDictionary { { "f", 3 }, { "x", 6.1 }, { "y", 23.2 }, { "rot", 9.8 }, { "rot2", 9.8 }, { "sx", 0.433 }, { "sy", 0.433 } },
            new GodotDictionary { { "f", 4 }, { "x", 7.3 }, { "y", 22.9 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.5 }, { "sy", 0.5 } },
            new GodotDictionary { { "f", 5 }, { "x", 8.5 }, { "y", 22.5 }, { "rot", 29.9 }, { "rot2", 29.9 }, { "sx", 0.508 }, { "sy", 0.508 } },
            new GodotDictionary { { "f", 6 }, { "x", 9.7 }, { "rot", 44.9 }, { "rot2", 44.9 }, { "sx", 0.517 }, { "sy", 0.517 } },
            new GodotDictionary { { "f", 7 }, { "x", 11 }, { "y", 22.7 }, { "rot", 60 }, { "rot2", 60 }, { "sx", 0.527 }, { "sy", 0.527 } },
            new GodotDictionary { { "f", 9 }, { "x", 13.3 }, { "y", 24.4 }, { "rot", 90 }, { "rot2", 90 } },
            new GodotDictionary { { "f", 10 }, { "x", 14.6 }, { "y", 25 }, { "rot", 104.8 }, { "rot2", 104.8 }, { "sx", 0.584 }, { "sy", 0.584 } },
            new GodotDictionary { { "f", 11 }, { "x", 15.8 }, { "y", 26 }, { "rot", 119.9 }, { "rot2", 119.9 }, { "sx", 0.641 }, { "sy", 0.641 } },
            new GodotDictionary { { "f", 12 }, { "x", 16.9 }, { "y", 27.3 }, { "rot", 135 }, { "rot2", 135 }, { "sx", 0.7 }, { "sy", 0.7 } },
            new GodotDictionary { { "f", 14 }, { "y", 26.9 } },
            new GodotDictionary { { "f", 15 }, { "y", 27.3 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 1 }, { "x", 3.3 }, { "y", 23.7 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.128 }, { "sy", 0.137 } },
            new GodotDictionary { { "f", 2 }, { "x", 1.7 }, { "y", 23.3 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.185 }, { "sy", 0.191 } },
            new GodotDictionary { { "f", 3 }, { "x", 0.2 }, { "rot", -14.7 }, { "rot2", -14.7 }, { "sx", 0.243 }, { "sy", 0.245 } },
            new GodotDictionary { { "f", 4 }, { "x", -1.2 }, { "y", 23.7 }, { "rot", -29.9 }, { "rot2", -29.9 }, { "sx", 0.3 }, { "sy", 0.3 } },
            new GodotDictionary { { "f", 5 }, { "x", -1.6 }, { "y", 24.4 }, { "rot", -39.8 }, { "rot2", -39.8 } },
            new GodotDictionary { { "f", 6 }, { "x", -1.7 }, { "y", 25 }, { "rot", -50 }, { "rot2", -50 } },
            new GodotDictionary { { "f", 7 }, { "x", -1.9 }, { "y", 25.6 }, { "rot", -59.9 }, { "rot2", -59.9 } },
            new GodotDictionary { { "f", 8 }, { "x", -2.9 }, { "y", 27 }, { "rot", -75.1 }, { "rot2", -75.1 } },
            new GodotDictionary { { "f", 9 }, { "x", -3.6 }, { "y", 28.1 }, { "rot", -89.9 }, { "rot2", -89.9 } },
            new GodotDictionary { { "f", 10 }, { "x", -4.1 }, { "y", 29.5 }, { "rot", -114.7 }, { "rot2", -114.7 }, { "sx", 0.357 }, { "sy", 0.348 } },
            new GodotDictionary { { "f", 11 }, { "x", -4 }, { "y", 30.2 }, { "rot", -140 }, { "rot2", -139.8 }, { "sx", 0.413 }, { "sy", 0.396 } },
            new GodotDictionary { { "f", 12 }, { "x", -3.4 }, { "y", 29.5 }, { "rot", -164.9 }, { "rot2", -164.9 }, { "sx", 0.471 }, { "sy", 0.445 } },
            new GodotDictionary { { "f", 13 }, { "y", 29.2 }, { "rot", -165.1 } },
            new GodotDictionary { { "f", 14 }, { "y", 28.9 }, { "rot", -164.9 } },
            new GodotDictionary { { "f", 15 }, { "x", -2.4 }, { "y", 29.2 }, { "rot", -179.9 }, { "rot2", -179.9 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 1 }, { "x", 1.9 }, { "y", 23.4 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 2 }, { "x", 1.7 }, { "y", 23.6 }, { "rot", 14.8 }, { "rot2", 14.8 } },
            new GodotDictionary { { "f", 3 }, { "x", 1.4 }, { "y", 23.9 } },
            new GodotDictionary { { "f", 4 }, { "x", 1.2 }, { "y", 24.1 }, { "rot", 15 }, { "rot2", 15 } },
            new GodotDictionary { { "f", 5 }, { "x", 0.1 }, { "rot", 4.8 }, { "rot2", 4.8 }, { "sx", 0.233 }, { "sy", 0.233 } },
            new GodotDictionary { { "f", 6 }, { "x", -0.8 }, { "y", 24.2 }, { "rot", -4.7 }, { "rot2", -4.7 }, { "sx", 0.267 }, { "sy", 0.267 } },
            new GodotDictionary { { "f", 7 }, { "x", -1.9 }, { "y", 24.7 }, { "rot", -14.9 }, { "rot2", -14.9 }, { "sx", 0.3 }, { "sy", 0.3 } },
            new GodotDictionary { { "f", 8 }, { "x", -2.7 }, { "y", 25.3 }, { "rot", -22.2 }, { "rot2", -22.2 } },
            new GodotDictionary { { "f", 9 }, { "x", -3.3 }, { "y", 25.9 }, { "rot", -29.9 }, { "rot2", -29.9 } },
            new GodotDictionary { { "f", 10 }, { "x", -5.4 }, { "y", 26.9 }, { "rot", -44.8 }, { "rot2", -44.8 }, { "sx", 0.364 }, { "sy", 0.384 } },
            new GodotDictionary { { "f", 11 }, { "x", -7.2 }, { "y", 28.2 }, { "rot", -60 }, { "rot2", -59.9 }, { "sx", 0.428 }, { "sy", 0.469 } },
            new GodotDictionary { { "f", 12 }, { "x", -8.5 }, { "y", 29.8 }, { "rot", -74.9 }, { "rot2", -74.9 }, { "sx", 0.492 }, { "sy", 0.555 } },
            new GodotDictionary { { "f", 13 }, { "y", 29.5 }, { "rot", -75.1 } },
            new GodotDictionary { { "f", 14 }, { "y", 29.2 }, { "rot", -74.9 } },
            new GodotDictionary { { "f", 15 }, { "x", -8.7 }, { "y", 29.1 }, { "rot", -70.1 }, { "rot2", -69.9 } },
            new GodotDictionary { { "f", 16 }, { "x", -9.1 }, { "y", 28.9 }, { "rot", -65.1 }, { "rot2", -65.1 }, { "sy", 0.554 } },
            new GodotDictionary { { "f", 17 }, { "x", -9.3 }, { "y", 28.7 }, { "rot", -59.9 }, { "rot2", -59.9 }, { "sy", 0.555 } }),
        Track(ROCK3,
            new GodotDictionary { { "f", 3 }, { "x", 6 }, { "y", 25.3 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.109 }, { "sy", 0.127 } },
            new GodotDictionary { { "f", 4 }, { "x", 6.4 }, { "y", 24.9 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 5 }, { "x", 6.3 }, { "y", 24.7 }, { "rot", 14.8 }, { "rot2", 14.8 }, { "sx", 0.233 }, { "sy", 0.233 } },
            new GodotDictionary { { "f", 6 }, { "x", 6.1 }, { "y", 24.5 }, { "sx", 0.266 }, { "sy", 0.266 } },
            new GodotDictionary { { "f", 7 }, { "x", 6 }, { "y", 24.3 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.3 }, { "sy", 0.3 } },
            new GodotDictionary { { "f", 8 }, { "x", 5.3 }, { "y", 24.8 }, { "rot", 7.3 }, { "rot2", 7.3 } },
            new GodotDictionary { { "f", 9 }, { "x", 4.8 }, { "y", 25.2 }, { "rot", 0 }, { "rot2", 0 } },
            new GodotDictionary { { "f", 10 }, { "y", 24.7 }, { "rot", 5 }, { "rot2", 5 }, { "sx", 0.333 }, { "sy", 0.333 } },
            new GodotDictionary { { "f", 11 }, { "y", 24.3 }, { "rot", 10 }, { "rot2", 10 }, { "sx", 0.366 }, { "sy", 0.366 } },
            new GodotDictionary { { "f", 12 }, { "x", 5.1 }, { "y", 23.8 }, { "rot", 15 }, { "rot2", 15 }, { "sx", 0.4 }, { "sy", 0.4 } },
            new GodotDictionary { { "f", 13 }, { "y", 23.7 } },
            new GodotDictionary { { "f", 14 }, { "y", 23.6 } },
            new GodotDictionary { { "f", 15 }, { "y", 23.8 } }),
        Track(ROCK1,
            new GodotDictionary { { "f", 1 }, { "x", 4 }, { "y", 24.6 }, { "rot", 0 }, { "rot2", 0 }, { "sx", 0.2 }, { "sy", 0.2 } },
            new GodotDictionary { { "f", 2 }, { "x", 3.2 }, { "y", 24.7 }, { "rot", -18.7 }, { "rot2", -18.7 }, { "sx", 0.288 }, { "sy", 0.288 } },
            new GodotDictionary { { "f", 3 }, { "x", 2.4 }, { "y", 25.3 }, { "rot", -37.5 }, { "rot2", -37.5 }, { "sx", 0.377 }, { "sy", 0.377 } },
            new GodotDictionary { { "f", 4 }, { "x", 1.8 }, { "y", 26.3 }, { "rot", -56.3 }, { "rot2", -56.3 }, { "sx", 0.466 }, { "sy", 0.466 } },
            new GodotDictionary { { "f", 5 }, { "y", 27.6 }, { "rot", -74.9 }, { "rot2", -74.9 }, { "sx", 0.555 }, { "sy", 0.555 } },
            new GodotDictionary { { "f", 6 }, { "x", 2.1 }, { "y", 28.8 }, { "rot", -89.9 }, { "rot2", -89.9 } },
            new GodotDictionary { { "f", 7 }, { "x", 2.6 }, { "y", 29.7 }, { "rot", -104.9 }, { "rot2", -104.9 } },
            new GodotDictionary { { "f", 8 }, { "x", 5.1 }, { "y", 30.9 }, { "rot", -150 }, { "rot2", -150 }, { "sx", 0.552 }, { "sy", 0.552 } },
            new GodotDictionary { { "f", 9 }, { "x", 6.9 }, { "y", 29.9 }, { "rot", -194.9 }, { "rot2", -194.9 }, { "sx", 0.55 }, { "sy", 0.55 } },
            new GodotDictionary { { "f", 10 }, { "x", 7.1 }, { "y", 29.3 }, { "rot", -204.9 }, { "rot2", -204.7 }, { "sx", 0.582 }, { "sy", 0.582 } },
            new GodotDictionary { { "f", 11 }, { "x", 7.2 }, { "y", 28.4 }, { "rot", -215 }, { "rot2", -214.8 }, { "sx", 0.614 }, { "sy", 0.614 } },
            new GodotDictionary { { "f", 12 }, { "y", 27.5 }, { "rot", -224.9 }, { "rot2", -224.9 }, { "sx", 0.648 }, { "sy", 0.648 } }),
    };

    /// <summary>一条 track = 一张贴图 + 按帧号排列的关键帧（顺序即原版 `<t>` 顺序）</summary>
    private static GodotDictionary Track(string image, params GodotDictionary[] frames)
    {
        var frame_array = new Godot.Collections.Array<GodotDictionary>();
        foreach (var frame in frames)
        {
            frame_array.Add(frame);
        }
        return new GodotDictionary
        {
            { "image", image },
            { "frames", frame_array },
        };
    }
}
