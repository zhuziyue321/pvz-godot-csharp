using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 阳光的点击 / 悬停判定（原版 `Coin::MouseHitTest()`），挂在 `sun.tscn` 的 `Button` 上。
///
/// 为什么不用控件自己的矩形：`Button` 是 `Sun` 的子节点，会跟着 `Sun.scale` 缩放
/// （向日葵刚冒出的阳光是 0.4 倍 → 只剩 36x36；大阳光 2 倍 → 180x180），
/// 而原版判定框是 60x60 外扩 15，跟 `mScale` 无关。所以命中交给基类
/// `DropItem.hit_test()`（`Sun` 在 `_ready()` 里 `fit_hit_box(60x60, 15, 最小 90)`），
/// 这里只把「控件局部点」按控件自己的变换还原成画布全局点。
///
/// 返回 false 时 Godot 会把鼠标事件继续往下找（卡槽卡片 / 草坪）：
///   · 点在卡槽条上 → 由卡槽栏吃下（原版 `mSeedBank-&gt;MouseHitTest()` 排在 Coin 之前）；
///   · 手里拿着植物卡 / 铲子 → 落到 `HandSystem._unhandled_input`，这一下是种 / 铲（原版同序）。
/// 于是「拿着卡点阳光」不会再把卡憋在手上。
///
/// 移植自 `src/battle/sun/sun_pick_button.gd`（`extends Button`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SunPickButton : Button
{
	private Sun _sun = null;

	public override void _Ready()
	{
		_sun = GetParent() as Sun;
		if (_sun == null)
		{
			Log.Warn("阳光点击框：父节点不是 Sun，这颗阳光将无法拾取");
		}
	}

	/// <summary>
	/// 引擎回调名必须是 `_HasPoint`（C# 侧 PascalCase）；保留冻结的 `_has_point` 作为实现体。
	/// </summary>
	public override bool _HasPoint(Vector2 point)
	{
		return _has_point(point);
	}

	public bool _has_point(Vector2 point)
	{
		if (_sun == null || !IsInstanceValid(_sun))
		{
			return false;
		}
		return _sun.accepts_click(GetGlobalTransform() * point);
	}
}
