using Godot;

namespace Pvz;

/// 分层动画出图：同一株植物按两个待机相位并排画一张 PNG 到 `test/out/`（要窗口跑，headless 画不出）
///
/// 看的是「头有没有坐在茎上」：挂点被剪枝的植物以前退回单场景、头整个不画。
/// 换植物用环境变量 `PVZ_SHOT_ID`（默认 `pvz:threepeater`）。
///
/// Usage: powershell -ExecutionPolicy Bypass -File test/plant_layer_shot.ps1
/// 产出: test/out/plant_layer_shot.png
public partial class PlantLayerShot : Node2D
{
	private sealed class Entry
	{
		public string id;
		public float seconds;
		public Vector2 at;
		public bool shoot;
	}

	private readonly Godot.Collections.Array<PlantAnimator> _anims = new Godot.Collections.Array<PlantAnimator> { };

	private int _frames = 0;

	public override void _Ready()
	{
		string id = OS.GetEnvironment("PVZ_SHOT_ID");
		if (id == "")
		{
			id = "pvz:threepeater";
		}
		var entries = new[]
		{
			new Entry { id = id, seconds = 0.0f, at = new Vector2(80, 170) },
			new Entry { id = id, seconds = 1.0f, at = new Vector2(200, 170) },
		};
		// `PVZ_SHOT_MODE=shoot`：右边那株改成「开火」——三线射手三个头这一拍都在射击，
		// 0.35 秒后被 `mShootingCounter` 切回待机（见 `PlantAnimator.MULTI_SHOOT_SECONDS`）
		bool shoot = OS.GetEnvironment("PVZ_SHOT_MODE") == "shoot";
		if (shoot)
		{
			entries[1] = new Entry { id = id, seconds = 0.0f, at = new Vector2(200, 170), shoot = true };
		}
		var bg = new ColorRect();
		bg.Color = new Color("6fa84a");
		bg.Size = new Vector2(720, 320);
		bg.ZIndex = -100;
		AddChild(bg);
		// 放大看清楚头是不是坐在茎上（不改素材，只推镜头）
		var camera = new Camera2D();
		camera.Position = new Vector2(140, 165);
		camera.Zoom = new Vector2(3.0f, 3.0f);
		AddChild(camera);
		camera.MakeCurrent();
		foreach (Entry entry in entries)
		{
			var def = PlantRegistry.find(ModLoader.Instance.registries, entry.id);
			if (def == null)
			{
				Log.Error($"shot: 找不到 {entry.id}");
				continue;
			}
			var anim = new PlantAnimator();
			anim.Name = "Shot_" + entry.id.Replace(":", "_") + "_" + entry.seconds;
			anim.Position = entry.at;
			AddChild(anim);
			if (!anim.setup_layered(def))
			{
				Log.Error($"shot: {entry.id} 装不起来");
				anim.QueueFree();
				continue;
			}
			anim.play_idle();
			if (entry.shoot)
			{
				anim.set_shoot_heads(true, true, true);
				anim.play_role(PlantDef.ROLE_SHOOT, false, 20.0f / PlantAnimator.REANIM_FPS,
						PlantAnimator.MULTI_SHOOT_BLEND_SECONDS);
			}
			else if (entry.seconds > 0.0f)
			{
				anim.seek_animation(def.get_animation_name(PlantDef.ROLE_IDLE), entry.seconds);
			}
			_anims.Add(anim);
		}
		_shoot_mode = shoot;
	}

	/// <summary>
	/// 开火模式在第 12 帧（约 0.2 秒，射击窗口 0.35 秒内）截图，正好卡在三个头后仰那一拍
	/// </summary>
	private bool _shoot_mode = false;

	public override void _Process(double delta)
	{
		_frames += 1;
		int target = _shoot_mode ? 12 : 20;
		if (_frames < target)
		{
			return;
		}
		var image = GetViewport().GetTexture().GetImage();
		string path = ProjectSettings.GlobalizePath("res://test/out/plant_layer_shot.png");
		Error err = image.SavePng(path);
		Log.Info($"shot: save {path} err={err}");
		GetTree().Quit(err == Error.Ok ? 0 : 1);
	}
}
