using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 传送门粒子（原版 `PortalCircle.xml` / `PortalSquare.xml`）。
///
/// 两个发射器都是 `IMAGE_WHITEELLIPSE`（白色椭圆）叠出来的光晕：
///   · 圆形：`SpawnRate 20` 持续往外冒，`EmitterOffsetX 30`、`EmitterOffsetY 40~100`，
///     50~100 tick 寿命，`Position X 0 EaseOut 10` 往右飘；
///   · 方形：`SpawnMinActive 20` 一次铺满，`Box` 20x40 ~ 10x110，100~400 tick 寿命。
///
/// 原版给 `GridItem` 的 `GRIDITEM_PORTAL` 用（「传送门大作战」）。本仓库还没有那个迷你游戏 /
/// 格子道具类型，这里只把参数与入口备好，等模式接上后直接 `PortalParticles.open()`。
/// 参数逐项照 `pak/particles/*.xml`，量纲换算见 [TodParticle] 文件头。
/// </summary>
public partial class PortalParticles : RefCounted
{
	/// <summary>
	/// `PortalCircle.xml`
	/// </summary>
	public static readonly GodotDictionary CIRCLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/WhiteEllipse.png" },
		{ (Variant)"spawn_rate", (Variant)20.0f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.33f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.66f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.1f, (Variant)0.0f, (Variant)"ease_in" }, (Variant)new GodotArray { (Variant)0.5f, (Variant)1.0f } } },
		{ (Variant)"stretch_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)1.0f } } },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)30.0f },
		{ (Variant)"offset_x", (Variant)30.0f },
		{ (Variant)"offset_y_min", (Variant)40.0f },
		{ (Variant)"offset_y_max", (Variant)100.0f },
		{ (Variant)"duration_min", (Variant)50.0f },
		{ (Variant)"duration_max", (Variant)100.0f },
		{ (Variant)"system_duration", (Variant)100 },
		{ (Variant)"loop", (Variant)true },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f, (Variant)"ease_out" }, (Variant)new GodotArray { (Variant)10.0f, (Variant)10.0f, (Variant)1.0f } } },
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)(-5.0f), (Variant)5.0f, (Variant)1.0f } } },
	};

	/// <summary>
	/// `PortalSquare.xml`
	/// </summary>
	public static readonly GodotDictionary SQUARE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/WhiteEllipse.png" },
		{ (Variant)"spawn_min_active", (Variant)20 },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.33f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.66f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.1f, (Variant)0.0f, (Variant)"ease_in" }, (Variant)new GodotArray { (Variant)0.5f, (Variant)1.0f } } },
		{ (Variant)"stretch_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)1.0f } } },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)20.0f, (Variant)40.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)10.0f, (Variant)110.0f } },
		{ (Variant)"duration_min", (Variant)100.0f },
		{ (Variant)"duration_max", (Variant)400.0f },
		{ (Variant)"system_duration", (Variant)400 },
		{ (Variant)"loop", (Variant)true },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"pos_x_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)4.0f, (Variant)4.0f, (Variant)1.0f } } },
		{ (Variant)"pos_y_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.0f, (Variant)0.0f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)(-0.5f), (Variant)0.5f, (Variant)1.0f } } },
	};

	/// <summary>
	/// 开一个传送门特效（[param square] = true 用方的那支）
	/// </summary>
	public static TodParticle open(Node parent, Vector2 at, bool square)
	{
		return TodParticle.spawn(parent, at, square ? SQUARE : CIRCLE);
	}
}
