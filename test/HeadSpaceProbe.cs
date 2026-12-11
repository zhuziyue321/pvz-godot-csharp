using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>临时探针：dump 植物头场景从根到每张贴图的累计变换，用来算「场景空间 → 原版 reanim 空间」的差额。用完即删。</summary>
public partial class HeadSpaceProbe : Node2D
{
	private int _frames = 0;

	private ReanimAnimator _anim = null;

	public override void _Ready()
	{
		_anim = new ReanimAnimator();
		_anim.Name = "ProbeHead";
		AddChild(_anim);
		if (!_anim.setup_scene("res://assets/reanim/plants/peashooter/PeaShooterSingle.scn", "ProbePea", false))
		{
			Log.Error("probe: setup 失败");
			GetTree().Quit(1);
			return;
		}
		_anim.play("PeaShooterSingle_head_idle", true, 15.0f / 12.0f);
	}

	public override void _Process(double delta)
	{
		_frames += 1;
		if (_frames != 6)
		{
			return;
		}
		Log.Info($"probe: animator pos={Fmt(_anim.Position)} global={Fmt(_anim.GlobalPosition)}");
		Walk(_anim, Transform2D.Identity, 0);
		GetTree().Quit(0);
	}

	private static void Walk(Node node, Transform2D acc, int depth)
	{
		Transform2D here = acc;
		if (node is Node2D node2d)
		{
			here = ((Node2D)node).GetTransform();
			here = acc * node2d.Transform;
		}
		string pad = new string(' ', depth * 2);
		if (node is Sprite2D sprite)
		{
			Vector2 size = sprite.Texture != null ? sprite.Texture.GetSize() : Vector2.Zero;
			Rect2 rect = RectIn(here, sprite);
			Log.Info($"probe: {pad}{node.Name} <Sprite> local={Fmt(sprite.Position)} acc={Fmt(here.Origin)} "
				+ $"vis={sprite.Visible} tex={size} scale={Fmt(sprite.Scale)} rect={Fmt(rect)}");
		}
		else if (node is Node2D n2)
		{
			Log.Info($"probe: {pad}{node.Name} <{node.GetType().Name}> local={Fmt(n2.Position)} acc={Fmt(here.Origin)} "
				+ $"rot={n2.Rotation:0.###} scale={Fmt(n2.Scale)}");
		}
		foreach (Node child in node.GetChildren())
		{
			Walk(child, here, depth + 1);
		}
	}

	private static Rect2 RectIn(Transform2D to_root, Sprite2D sprite)
	{
		Vector2 size = sprite.Texture != null ? sprite.Texture.GetSize() * sprite.Scale.Abs() : Vector2.Zero;
		Vector2 top_left = sprite.Offset + (sprite.Centered ? -size * 0.5f : Vector2.Zero);
		Rect2 box = new Rect2(to_root * top_left, Vector2.Zero);
		box = box.Expand(to_root * (top_left + new Vector2(size.X, 0.0f)));
		box = box.Expand(to_root * (top_left + new Vector2(0.0f, size.Y)));
		box = box.Expand(to_root * (top_left + size));
		return box;
	}

	private static string Fmt(Vector2 value)
	{
		return $"{value.X:0.##},{value.Y:0.##}";
	}

	private static string Fmt(Rect2 box)
	{
		return $"[{box.Position.X:0.##},{box.Position.Y:0.##} {box.Size.X:0.##}x{box.Size.Y:0.##}]";
	}
}
