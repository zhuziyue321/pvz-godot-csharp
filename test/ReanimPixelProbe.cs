using Godot;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 窗口模式像素探针：补上无头探针看不到的 shader / UV 方向 / 透明裁切回归。
///
/// 做法：构造一张「上半红、下半蓝」的测试图当轨道贴图覆盖，直接把 ReanimView 画进窗口，
/// 抓屏幕像素验证贴图上方是红、下方是蓝（此前 QuadMesh UV v 方向没翻就是这么漏掉的）；
/// 再用「上半不透明、下半透明」验证纸板 shader 的坐标也没有上下倒置。
///
/// 必须窗口跑（不能 --headless）：无头 dummy 渲染器不产生像素。
/// </summary>
public partial class ReanimPixelProbe : Node2D
{
	private int _checks = 0;
	private int _fails = 0;
	private double _elapsed = 0.0;
	private bool _finished = false;

	public override void _Process(double delta)
	{
		_elapsed += delta;
		if (_elapsed > 60.0 && !_finished)
		{
			Log.Error("pixel: timeout");
			_finish();
		}
	}

	public override async void _Ready()
	{
		await _run();
		_finish();
	}

	private async Task _run()
	{
		const string scene_path = "res://assets/reanim/plants/split_pea/SplitPea.scn";
		Vector2 viewport_size = GetViewport().GetVisibleRect().Size;
		var background = new ColorRect
		{
			Color = new Color(0.0f, 0.0f, 0.0f, 1.0f),
			Position = Vector2.Zero,
			Size = viewport_size,
			ZIndex = -100,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		AddChild(background);

		var view = new ReanimView { Name = "PixelView" };
		AddChild(view);
		if (!view.setup_scene(scene_path, "pixel"))
		{
			Expect(false, "setup_scene failed");
			return;
		}
		string anim_name = "";
		foreach (string name in view.get_animation_names())
		{
			if (view.get_animation_length(name) > 0.0f)
			{
				anim_name = name;
				break;
			}
		}
		if (anim_name == "")
		{
			Expect(false, "no animation");
			return;
		}
		if (!view.play(anim_name, true, 1.0f, 0.0f, 0.0f))
		{
			Expect(false, "play failed");
			return;
		}
		float time = view.get_current_time();
		int chosen = -1;
		for (int track = 0; track < view.track_count(); track++)
		{
			if (view.get_track_texture(track, time) != null)
			{
				chosen = track;
				break;
			}
		}
		if (chosen < 0)
		{
			Expect(false, "no textured track");
			return;
		}
		for (int track = 0; track < view.track_count(); track++)
		{
			view.set_track_visibility_policy(track, track == chosen ? 1 : 0);
		}

		const int tex_size = 64;
		Image normal_image = Image.Create(tex_size, tex_size, false, Image.Format.Rgba8);
		for (int y = 0; y < tex_size; y++)
		{
			for (int x = 0; x < tex_size; x++)
			{
				normal_image.SetPixel(x, y, y < tex_size / 2
					? new Color(1.0f, 0.0f, 0.0f, 1.0f)
					: new Color(0.0f, 0.0f, 1.0f, 1.0f));
			}
		}
		ImageTexture normal_tex = ImageTexture.CreateFromImage(normal_image);
		view.set_sprite_texture_override(view.get_track_name(chosen), normal_tex);
		view.set_frozen(true);

		// 把测试图的四边中心摆到视口正中，避免被动画初始偏移带出屏幕
		Transform2D local = view.sample_current_transform(chosen);
		Vector2 quad_center = local * new Vector2(tex_size * 0.5f, tex_size * 0.5f);
		view.Position = viewport_size * 0.5f - quad_center;

		await _wait_frames(3);
		await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
		Image shot = GetViewport().GetTexture().GetImage();
		if (shot == null || shot.IsEmpty())
		{
			Expect(false, "capture empty viewport");
			return;
		}
		Transform2D full = view.GlobalTransform * view.sample_current_transform(chosen);
		Color top = _sample_rect(shot, full * new Vector2(tex_size * 0.5f, tex_size * 0.25f));
		Color bottom = _sample_rect(shot, full * new Vector2(tex_size * 0.5f, tex_size * 0.75f));
		Expect(top.R > 0.6f && top.B < 0.3f, $"normal top should be red, got {top}");
		Expect(bottom.B > 0.6f && bottom.R < 0.3f, $"normal bottom should be blue, got {bottom}");

		// 纸板 shader：上半不透明、下半透明；只验证上下方向（上半应亮、下半应透出黑底）
		Image paper_image = Image.Create(tex_size, tex_size, false, Image.Format.Rgba8);
		for (int y = 0; y < tex_size; y++)
		{
			for (int x = 0; x < tex_size; x++)
			{
				paper_image.SetPixel(x, y, y < tex_size / 2
					? new Color(1.0f, 1.0f, 1.0f, 1.0f)
					: new Color(0.0f, 0.0f, 0.0f, 0.0f));
			}
		}
		ImageTexture paper_tex = ImageTexture.CreateFromImage(paper_image);
		Expect(paper_image.GetPixel(tex_size / 2, tex_size / 4).A > 0.9f, "paper test top opaque");
		Expect(paper_image.GetPixel(tex_size / 2, tex_size * 3 / 4).A < 0.1f, "paper test bottom transparent");
		view.set_sprite_texture_override(view.get_track_name(chosen), paper_tex);
		view.set_paper_filter(true);
		view.set_frozen(true);
		await _wait_frames(3);
		await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
		shot = GetViewport().GetTexture().GetImage();
		full = view.GlobalTransform * view.sample_current_transform(chosen);
		Color paper_top = _sample_rect(shot, full * new Vector2(tex_size * 0.5f, tex_size * 0.25f));
		Color paper_bottom = _sample_rect(shot, full * new Vector2(tex_size * 0.5f, tex_size * 0.75f));
		Expect(paper_top.R > 0.4f && paper_top.G > 0.3f, $"paper top should be opaque, got {paper_top}");
		Expect(paper_bottom.R < 0.1f && paper_bottom.G < 0.1f, $"paper bottom should be transparent, got {paper_bottom}");
	}

	private async Task _wait_frames(int frames)
	{
		for (int i = 0; i < frames; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
	}

	private static Color _sample_rect(Image image, Vector2 point)
	{
		int cx = Mathf.Clamp((int)Mathf.Round(point.X), 1, image.GetWidth() - 2);
		int cy = Mathf.Clamp((int)Mathf.Round(point.Y), 1, image.GetHeight() - 2);
		Color sum = Colors.Black;
		int count = 0;
		for (int dy = -1; dy <= 1; dy++)
		{
			for (int dx = -1; dx <= 1; dx++)
			{
				sum += image.GetPixel(cx + dx, cy + dy);
				count++;
			}
		}
		return sum / count;
	}

	private void Expect(bool condition, string message)
	{
		_checks++;
		if (!condition)
		{
			_fails++;
			Log.Error($"pixel: FAIL {message}");
		}
	}

	private void _finish()
	{
		if (_finished)
		{
			return;
		}
		_finished = true;
		Log.Info($"pixel: checks={_checks} fail={_fails}");
		GetTree().Quit(_fails == 0 && _checks > 0 ? 0 : 1);
	}
}