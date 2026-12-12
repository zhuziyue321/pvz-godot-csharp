using Godot;

namespace Pvz;

/// 分层动画诊断探针：把植物 reanim 场景里的节点和每条动画的轨道打出来。
///
/// 用途：R2GA 二进制重烘会把「没有贴图的 `Anim_*` 占位节点」当死节点剪掉，
/// 同时删掉指向它的动画轨道，`PlantAnimator` 的分层挂点就整条消失（只剩单场景可播）。
/// 判断某个植物能不能分层，先看这份 dump 里挂点节点 / 轨道还在不在。
///
/// Usage: powershell -ExecutionPolicy Bypass -File test/plant_layer_probe.ps1
public partial class PlantLayerProbe : Node
{
	private static readonly string[] SCENES =
	{
		"res://assets/reanim/plants/split_pea/SplitPea.scn",
		"res://assets/reanim/plants/threepeater/ThreePeater.scn",
		"res://assets/reanim/plants/gatling_pea/GatlingPea.scn",
	};

	public override void _Ready()
	{
		foreach (string path in SCENES)
		{
			_dump_scene(path);
		}
		GetTree().Quit(0);
	}

	private void _dump_scene(string path)
	{
		var packed = ResourceLoader.Load<PackedScene>(path);
		if (packed == null)
		{
			Log.Error($"dump: 载不到 {path}");
			return;
		}
		Node root = packed.Instantiate();
		var names = new Godot.Collections.Array<string> { };
		_collect_sprites(root, names);
		Log.Info($"dump: {path.GetFile()} sprites({names.Count})={string.Join(" ", names)}");
		var player = root.FindChild("AnimLib", true, false) as AnimationPlayer ?? root.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
		if (player == null)
		{
			Log.Error($"dump: {path} 里没有 AnimationPlayer");
			root.QueueFree();
			return;
		}
		foreach (StringName lib_name in player.GetAnimationLibraryList())
		{
			AnimationLibrary lib = player.GetAnimationLibrary(lib_name);
			foreach (StringName anim_name in lib.GetAnimationList())
			{
				Animation anim = lib.GetAnimation(anim_name);
				var nodes = new Godot.Collections.Array<string> { };
				for (int index = 0; index < anim.GetTrackCount(); index++)
				{
					NodePath track_path = anim.TrackGetPath(index);
					string node = track_path.GetConcatenatedNames().ToString();
					if (!nodes.Contains(node))
					{
						nodes.Add(node);
					}
				}
				Log.Info($"dump:   anim {anim_name} len={anim.Length:0.###} tracks={anim.GetTrackCount()} nodes={string.Join(",", nodes)}");
			}
		}
		_dump_sub_anims(path);
		root.QueueFree();
	}

	/// 同目录下的 `&lt;Reanim&gt;_&lt;动画&gt;.res`：分层实例真正按名字播的是这些子动画，
	/// 长度决定「一次动作要播多久」（原版按 `SetFramesForLayer()` 的帧窗口切出来）
	private static void _dump_sub_anims(string scene_path)
	{
		string dir = scene_path.GetBaseDir();
		string base_name = scene_path.GetFile().GetBaseName();
		DirAccess access = DirAccess.Open(dir);
		if (access == null)
		{
			return;
		}
		foreach (string file in access.GetFiles())
		{
			if (!file.EndsWith(".res") || !file.StartsWith(base_name + "_"))
			{
				continue;
			}
			var anim = ResourceLoader.Load<Animation>(dir.PathJoin(file));
			if (anim == null)
			{
				continue;
			}
			Log.Info($"dump:   sub {file.GetBaseName()} len={anim.Length:0.###} ({anim.Length * 12.0f:0.#} 帧@12fps) tracks={anim.GetTrackCount()} loop={anim.LoopMode}");
		}
	}

	private static void _collect_sprites(Node node, Godot.Collections.Array<string> names)
	{
		if (node is Sprite2D)
		{
			names.Add(node.Name);
		}
		foreach (Node child in node.GetChildren())
		{
			_collect_sprites(child, names);
		}
	}
}
