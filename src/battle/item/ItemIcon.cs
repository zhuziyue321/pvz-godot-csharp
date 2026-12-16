using Godot;

namespace Pvz;

/// <summary>
/// 道具图标 / 跟手预览的「reanim 路基」：与打僵尸的锤子光标（`HammerCursor`）同一条渲染路径 ——
/// R2Ga 烘出来的 `.scn` + `ReanimAnimator`，播同一段动作、定格在同一帧，而不是拼贴图。
///
/// 为什么要有这一层：道具栏一格只有 34x34，而锤子这类 reanim 是按原版像素尺寸画的
/// （`Hammer` 连手柄约 130x80）。这里先建 animator 并定格，再按**当前帧所有 Sprite 的并集矩形**
/// 算包围盒，缩放到格子里居中 —— 换动作 / 换道具都不用再手调偏移。
///
/// 用法：
///   var node = ItemIcon.create(def);                  ## 原生尺寸（跟手预览用，偏移由 HeldItem 给）
///   ItemIcon.fit_into(node, 格心, 34, 0.92f);        ## 缩进格子
/// </summary>
public static class ItemIcon
{
	/// <summary>
	/// 按 `ItemDef.icon_scene_path` 建一个定格在动作末帧的 animator（外层包一个 Node2D，方便整体缩放 / 释放）
	///
	/// 返回 null = 没配场景 / 场景加载失败（调用方可回落静态贴图）。
	/// </summary>
	public static Node2D create(ItemDef def)
	{
		if (def == null || string.IsNullOrEmpty(def.icon_scene_path))
		{
			return null;
		}
		var root = new Node2D { Name = "IconArt" };
		var animator = new ReanimAnimator { Name = "Animator", force_legacy_backend = true };
		if (!animator.setup_scene(def.icon_scene_path, def.icon_scene_name))
		{
			animator.Free();
			root.Free();
			Log.Warn($"道具图标：reanim 场景装配失败（{def.icon_scene_path}）");
			return null;
		}
		root.AddChild(animator);
		var anim = def.icon_anim != "" ? def.icon_anim : new StringName("idle");
		var speed = def.icon_anim_speed > 0.0f ? def.icon_anim_speed : 1.0f;
		animator.set_frozen(false);
		if (animator.play(anim, false, speed))
		{
			// 与 `HammerCursor._hold_rest()` 同一口径：整段播完压成 0 倍速（原版写 mAnimTime = 1.0）
			var length = animator.get_animation_length(anim);
			if (length > 0.0f)
			{
				animator.seek_animation(anim, length);
			}
			animator.set_frozen(true);
		}
		return root;
	}

	/// <summary>
	/// 当前帧的可见包围盒（`IconArt` 本地坐标）：所有可见 `Sprite2D` 的 `GetRect()` 按各自变换叠起来
	///
	/// 没算出来（全隐藏 / 没贴图）返回空 `Rect2`。
	/// </summary>
	public static Rect2 get_bounds(Node2D root)
	{
		if (root == null || !GodotObject.IsInstanceValid(root))
		{
			return new Rect2();
		}
		var rect = new Rect2();
		var has_any = false;
		foreach (Node child in root.GetChildren())
		{
			_collect_bounds(child, Transform2D.Identity, ref rect, ref has_any);
		}
		return has_any ? rect : new Rect2();
	}

	/// <summary>
	/// 缩放并摆进 [param center] 为中心、[param max_size] 见方的框里（[param fill] = 占框比例）
	/// </summary>
	public static void fit_into(Node2D root, Vector2 center, float max_size, float fill)
	{
		if (root == null || !GodotObject.IsInstanceValid(root))
		{
			return;
		}
		var bounds = get_bounds(root);
		if (bounds.Size.X <= 0.0f || bounds.Size.Y <= 0.0f)
		{
			return;
		}
		var scale = Mathf.Min(max_size / bounds.Size.X, max_size / bounds.Size.Y) * Mathf.Clamp(fill, 0.1f, 1.0f);
		root.Scale = Vector2.One * scale;
		root.Position = center - bounds.GetCenter() * scale;
	}

	private static void _collect_bounds(Node node, Transform2D xform, ref Rect2 rect, ref bool has_any)
	{
		if (node is Sprite2D sprite)
		{
			if (sprite.Visible && sprite.Texture != null)
			{
				var sprite_rect = xform * sprite.Transform * sprite.GetRect();
				rect = has_any ? rect.Merge(sprite_rect) : sprite_rect;
				has_any = true;
			}
			return;
		}
		if (node is Node2D node_2d)
		{
			if (!node_2d.Visible)
			{
				return;
			}
			xform *= node_2d.Transform;
		}
		foreach (Node child in node.GetChildren())
		{
			_collect_bounds(child, xform, ref rect, ref has_any);
		}
	}
}
