using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 把 `assets/reanim/` 下 R2Ga 烘出来的**文本**场景 / 动画重新保存成**二进制**（`.tscn` → `.scn`、`.tres` → `.res`）
///
/// 为什么要这一步：R2Ga 产物里每条轨道都内嵌一份逐帧 `Color` 数组，`Zombie.tscn` 文本 3.7 MB、
/// 3900 行里绝大多数是 `Color(1.000, 1.000, …)` 这种字面量。文本解析要在主线程逐 token 建 Variant，
/// 实测 `Zombie.tscn` 4425 ms、`Zombie_boss.tscn` 6045 ms；同样的资源存成二进制只要 110 / 269 ms（约 40× 差价），
/// 体积也小 40%（二进制是 PackedFloat32Array 之类，不用写 "Color(" ）。
///
/// 用法（**只能在仓库根跑**，跑完把产物一起提交，源码仍只有二进制这份）：
/// <code>
///   powershell -ExecutionPolicy Bypass -File tools/bake_reanim_binary.ps1
/// </code>
/// 脚本做三件事，顺序不能换：
///   1. 先把 `.tscn` 里的动画引用 `.tres"` 改写成 `.res"`（二进制资源不能挂 `.tres` 扩展名，Godot 按扩展名选加载器）；
///   2. 本节点把 `.tres` → `.res`、`.tscn` → `.scn` 逐个读进内存再 `ResourceSaver.save()`；
///   3. 把仓库里引用老路径的 `.cs` / `.md` 里的 `assets/reanim/…tscn|.res` 改成新后缀，删掉文本原件。
///
/// 重烘 reanim 之后（重新跑 R2Ga）要再跑一遍本工具，否则新来的还是文本场景。
/// </summary>
public partial class BakeReanimBinary : Node
{
	/// <summary>要烘的根目录</summary>
	private const string ROOT = "res://assets/reanim";

	private int _anim_ok;
	private int _anim_fail;
	private int _scene_ok;
	private int _scene_fail;

	public override void _Ready()
	{
		// 1. 动画先烘：场景的 ext_resource 指向它们，顺序反了会读到还没生成的 .res
		var anims = _collect(ROOT, ".tres");
		foreach (var path in anims)
		{
			Bake(path, ".res", ref _anim_ok, ref _anim_fail);
		}
		// 2. 再烘场景
		var scenes = _collect(ROOT, ".tscn");
		foreach (var path in scenes)
		{
			Bake(path, ".scn", ref _scene_ok, ref _scene_fail);
		}
		Log.Info($"二进制烘焙：动画 {_anim_ok} 成功 / {_anim_fail} 失败，场景 {_scene_ok} 成功 / {_scene_fail} 失败");
		if (_anim_fail + _scene_fail > 0)
		{
			// 有失败就别往下走（脚本按退出码判），免得留下半文本半二进制
			GetTree().Quit(1);
			return;
		}
		GetTree().Quit();
	}

	/// <summary>读一份文本资源、存成二进制（[param to_ext] 带点，如 `.scn`）</summary>
	private static void Bake(string path, string to_ext, ref int ok, ref int fail)
	{
		var res = ResourceLoader.Load<Resource>(path, null, ResourceLoader.CacheMode.Ignore);
		if (res == null)
		{
			fail += 1;
			Log.Error($"二进制烘焙：读不到 {path}");
			return;
		}
		var out_path = path.Substring(0, path.Length - path.GetExtension().Length - 1) + to_ext;
		var err = ResourceSaver.Save(res, out_path);
		if (err != Error.Ok)
		{
			fail += 1;
			Log.Error($"二进制烘焙：{out_path} 保存失败（{err}）");
			return;
		}
		ok += 1;
	}

	/// <summary>递归收集 [param root] 下指定扩展名的文件（不含 `.import` 之类旁挂）</summary>
	private static List<string> _collect(string root, string ext)
	{
		var found = new List<string>();
		_walk(root, ext, found);
		found.Sort(System.StringComparer.Ordinal);
		return found;
	}

	private static void _walk(string dir_path, string ext, List<string> found)
	{
		using var dir = DirAccess.Open(dir_path);
		if (dir == null)
		{
			Log.Error($"二进制烘焙：打不开目录 {dir_path}");
			return;
		}
		dir.ListDirBegin();
		for (var name = dir.GetNext(); !string.IsNullOrEmpty(name); name = dir.GetNext())
		{
			if (name == "." || name == "..")
			{
				continue;
			}
			var full = dir_path.PathJoin(name);
			if (dir.CurrentIsDir())
			{
				_walk(full, ext, found);
				continue;
			}
			if (name.EndsWith(ext, System.StringComparison.Ordinal))
			{
				found.Add(full);
			}
		}
		dir.ListDirEnd();
	}
}
