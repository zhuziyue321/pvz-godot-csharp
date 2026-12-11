using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pvz;

/// <summary>
/// 烘焙审计探针：数一份（或一整批）reanim 场景的播放器 / 动画 / 轨道结构，
/// 找出「任何动画里都不给贴图」的纯 `anim_*` 标记节点，并给每段动画留一份指纹，
/// 用于重烘前后逐份比对（重烘脚本按它判断能不能替换）。
///
/// 跑法：
///   $env:AUDIT_SCENE="res://assets/reanim/zombies/zombie/Zombie.scn"
///   $env:AUDIT_DIR="res://assets/reanim"          # 或整目录递归，一行一份 JSON
///   godot --headless --path . res://test/reanim_audit_probe.tscn
/// </summary>
public partial class ReanimAuditProbe : Node
{
	public override void _Ready()
	{
		string one = OS.GetEnvironment("AUDIT_SCENE");
		string dir = OS.GetEnvironment("AUDIT_DIR");
		if (!string.IsNullOrWhiteSpace(one))
		{
			Report(one, human: true);
		}
		else if (!string.IsNullOrWhiteSpace(dir))
		{
			foreach (string path in CollectScenes(dir))
			{
				Report(path, human: false);
			}
		}
		else
		{
			Log.Error("[Audit] 没有 AUDIT_SCENE / AUDIT_DIR");
			GetTree().Quit(2);
			return;
		}
		GetTree().Quit();
	}

	/// <summary>递归收 .scn / .tscn</summary>
	private static List<string> CollectScenes(string root)
	{
		var found = new List<string>();
		Walk(root, found);
		found.Sort(StringComparer.Ordinal);
		return found;
	}

	private static void Walk(string dirPath, List<string> found)
	{
		using var dir = DirAccess.Open(dirPath);
		if (dir == null) return;
		dir.ListDirBegin();
		for (string name = dir.GetNext(); !string.IsNullOrEmpty(name); name = dir.GetNext())
		{
			if (name == "." || name == "..") continue;
			string full = dirPath.PathJoin(name);
			if (dir.CurrentIsDir()) { Walk(full, found); continue; }
			if (name.EndsWith(".scn", StringComparison.Ordinal) || name.EndsWith(".tscn", StringComparison.Ordinal))
				found.Add(full);
		}
		dir.ListDirEnd();
	}

	private void Report(string path, bool human)
	{
		var packed = ResourceLoader.Load<PackedScene>(path);
		if (packed == null)
		{
			Log.Error($"[Audit] 读不到 {path}");
			return;
		}
		Node root = packed.Instantiate();
		var players = new List<AnimationPlayer>();
		var sprites = new List<Sprite2D>();
		Collect(root, players, sprites);

		var anim_names = new List<string>();
		var textured = new HashSet<string>();
		var fp = new Dictionary<string, string>();
		int total_tracks = 0, total_keys = 0;
		foreach (AnimationPlayer player in players)
		{
			foreach (string animName in player.GetAnimationList())
			{
				Animation anim = player.GetAnimation(animName);
				if (anim == null) continue;
				anim_names.Add(animName);
				int tCount = anim.GetTrackCount();
				int kSum = 0;
				double xSum = 0, ySum = 0, rSum = 0;
				for (int i = 0; i < tCount; i++)
				{
					if (anim.TrackGetType(i) != Animation.TrackType.Value) continue;
					string p = anim.TrackGetPath(i).ToString();
					int colon = p.LastIndexOf(':');
					string prop = colon >= 0 ? p.Substring(colon + 1) : p;
					string nodePath = colon >= 0 ? p.Substring(0, colon) : p;
					int keys = anim.TrackGetKeyCount(i);
					kSum += keys;
					if (prop == "texture")
					{
						for (int k = 0; k < keys; k++)
							if (anim.TrackGetKeyValue(i, k).Obj != null) { textured.Add(nodePath); break; }
					}
					else if (keys > 0)
					{
						Variant v = anim.TrackGetKeyValue(i, 0);
						if (v.VariantType == Variant.Type.Vector2)
						{
							Vector2 vec = v.AsVector2();
							xSum += vec.X; ySum += vec.Y;
						}
						else if (v.VariantType == Variant.Type.Float)
						{
							rSum += v.AsDouble();
						}
					}
				}
				total_tracks += tCount;
				total_keys += kSum;
				fp[animName] = $"{tCount},{kSum},{xSum:F1},{ySum:F1},{rSum:F2}";
			}
		}

		var dead = sprites
			.Where(s => s.Name.ToString().StartsWith("Anim_") && s.Texture == null && !textured.Contains(s.Name.ToString()))
			.Select(s => s.Name.ToString())
			.OrderBy(n => n, StringComparer.Ordinal)
			.ToList();
		var sprite_names = sprites.Select(s => s.Name.ToString()).OrderBy(n => n, StringComparer.Ordinal).ToList();

		if (human)
		{
			Log.Info($"[Audit] {path}");
			Log.Info($"[Audit] 节点 {CountNodes(root)} / Sprite2D {sprites.Count} / 播放器 {players.Count} / 动画 {anim_names.Count}");
			Log.Info($"[Audit] 轨道 {total_tracks} / 关键帧 {total_keys}");
			Log.Info($"[Audit] 纯标记节点 {dead.Count} 个：{string.Join(", ", dead)}");
		}
		else
		{
			var fpDict = new Godot.Collections.Dictionary();
			foreach (var pair in fp) fpDict[pair.Key] = pair.Value;
			var row = new Godot.Collections.Dictionary
			{
				{ "path", path },
				{ "nodes", CountNodes(root) },
				{ "sprites", sprite_names.Count > 0 ? string.Join("|", sprite_names) : "" },
				{ "anims", string.Join("|", anim_names.OrderBy(n => n, StringComparer.Ordinal)) },
				{ "dead", string.Join("|", dead) },
				{ "tracks", total_tracks },
				{ "keys", total_keys },
				{ "fp", fpDict },
			};
			Log.Info("AUDIT " + Json.Stringify(row));
		}
		root.Free();
	}

	private static void Collect(Node node, List<AnimationPlayer> players, List<Sprite2D> sprites)
	{
		if (node is AnimationPlayer p) players.Add(p);
		if (node is Sprite2D s) sprites.Add(s);
		foreach (Node child in node.GetChildren()) Collect(child, players, sprites);
	}

	private static int CountNodes(Node node)
	{
		int n = 1;
		foreach (Node child in node.GetChildren()) n += CountNodes(child);
		return n;
	}
}
