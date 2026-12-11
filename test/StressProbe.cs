using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 压力测试探针：一次放 1000 个子弹 / 植物 / 僵尸，分段计时。
///
/// 分段口径（和 `docs/模块/压力测试.md` 对齐）：
///   ① 创建：`XxxRegistry.create_xxx()`（场景实例化 + setup，**不入树**）
///   ② 入树：落位 + `AddChild()`（含 `_Ready()` 领编号、播首个动画）
///   ③ 运行：预热若干帧后连续测 N 帧的墙钟帧间隔（不锁帧，一帧 ≈ 该帧 CPU 耗时）
///   ④ 销毁：`QueueFree()` 入队耗时 + 等到全部回收完成的耗时
///
/// 跑法（无头、固定 60Hz 逻辑步长、不锁帧）：
///   powershell -ExecutionPolicy Bypass -File test/stress_run.ps1
///
/// 只测「实体 + 动画 + 组件」的 CPU 成本：没有战场地图，僵尸不走位不吃植物、
/// 豌豆射手也不出膛；渲染在无头模式下不计。
/// </summary>
public partial class StressProbe : Node2D
{
	/// <summary>每种实体放多少个</summary>
	[Export] public int EntityCount = 1000;
	/// <summary>正式计时的帧数</summary>
	[Export] public int MeasureFrames = 60;
	/// <summary>预热帧数（不计入）</summary>
	[Export] public int WarmupFrames = 15;

	/// <summary>只跑指定场景（逗号分隔：bullet / plant / zombie / mixed；空 = 前三种，mixed 要显式点名）</summary>
	private string _only = "";
	/// <summary>关掉动画推进（只测实体 + 组件；对照动画占多少）</summary>
	private bool _noAnim = false;
	/// <summary>关掉 `_Process` 做对照：`entity` = 只关宿主，`all` = 连子节点（组件 / 动画）一起</summary>
	private string _killProcess = "";
	/// <summary>关掉类名含该子串的子节点 `_Process`（定位热点用，如 `Walk` / `Eat` / `Animator`）</summary>
	private string _killChild = "";

	/// <summary>一次场景的计时结果</summary>
	private sealed class Scenario
	{
		public string tag = "";
		public int created;
		public double create_ms;
		public double attach_ms;
		public double frame_ms;
		public double frame_avg_ms;
		public double frame_median_ms;
		public double frame_p95_ms;
		public double frame_max_ms;
		public double free_queue_ms;
		public double free_done_ms;
		public long nodes;
		public long draw_calls;
		public double memory_mb;
	}

	private readonly Stopwatch _clock = new();
	private readonly List<Scenario> _results = new();

	public override async void _Ready()
	{
		ModRegistries registries = ModLoader.Instance != null ? ModLoader.Instance.registries : null;
		if (registries == null)
		{
			Log.Error("[Stress] 注册表不可用（ModLoader 没就绪），压力测试中止");
			GetTree().Quit(2);
			return;
		}
		ParseArgs();
		await NextFrame();
		Log.Info($"[Stress] 开始：每种 {EntityCount} 个，预热 {WarmupFrames} 帧、计时 {MeasureFrames} 帧，"
				+ $"场景 {(_only == "" ? "全部" : _only)}{(_noAnim ? "，动画推进已关闭" : "")}，"
				+ $"引擎 {Engine.GetVersionInfo()["string"]}，渲染 {(DisplayServer.GetName() == "headless" ? "无头" : "窗口")}");

		// 空白场景基线：帧间隔里扣掉引擎自身开销
		_results.Add(await RunBaseline());

		if (Wants("bullet"))
		{
			_results.Add(await Run("bullet",
					_ => BulletRegistry.create(registries, "pvz:pea", Entity.Faction.PLANT),
					(e, i) =>
					{
						var lane = i % 5;
						e.set_cell(lane);
						((Bullet)e).launch(new Vector2(80.0f + i % 20 * 40.0f, 90.0f + lane * 90.0f));
					}));
		}

		if (Wants("plant"))
		{
			_results.Add(await Run("plant",
					_ => PlantRegistry.create_plant(registries, "pvz:peashooter"),
					(e, i) =>
					{
						var lane = i % 5;
						var col = i / 5 % 9;
						e.set_cell(lane, col);
						e.Position = new Vector2(40.0f + col * 80.0f, 80.0f + lane * 90.0f);
					}));
		}

		if (Wants("zombie"))
		{
			_results.Add(await Run("zombie",
					_ => ZombieRegistry.create_zombie(registries, "pvz:cone"),
					(e, i) =>
					{
						var lane = i % 5;
						e.set_cell(lane);
						e.Position = new Vector2(320.0f + i % 20 * 40.0f, 80.0f + lane * 90.0f);
					}));
		}

		// 混编：三种同父节点，保留互相索敌（植物找僵尸 / 僵尸找植物）的真实开销
		if (Wants("mixed"))
		{
			_results.Add(await Run("mixed", i => (i % 3) switch
			{
				0 => BulletRegistry.create(registries, "pvz:pea", Entity.Faction.PLANT),
				1 => PlantRegistry.create_plant(registries, "pvz:peashooter"),
				_ => ZombieRegistry.create_zombie(registries, "pvz:cone"),
			}, PlaceMixed));
		}

		PrintSummary();
		GetTree().Quit();
	}

	/// <summary>
	/// 读参数：先看环境变量 `STRESS_ARGS`（空格分隔，启动脚本用这个，绕开 Windows 的命令行引号），
	/// 再看 `--` 之后的用户参数
	///
	/// 可选项：`--count=200` / `--frames=10` / `--warmup=5` / `--scenarios=zombie` / `--no-anim`
	/// </summary>
	private void ParseArgs()
	{
		var argv = new List<string>();
		string from_env = OS.GetEnvironment("STRESS_ARGS");
		if (!string.IsNullOrWhiteSpace(from_env))
		{
			argv.AddRange(from_env.Split(' ', StringSplitOptions.RemoveEmptyEntries));
		}
		argv.AddRange(OS.GetCmdlineUserArgs());
		foreach (string arg in argv)
		{
			if (arg.StartsWith("--count="))
			{
				EntityCount = Math.Max(1, arg.Substring("--count=".Length).ToInt());
			}
			else if (arg.StartsWith("--frames="))
			{
				MeasureFrames = Math.Max(1, arg.Substring("--frames=".Length).ToInt());
			}
			else if (arg.StartsWith("--warmup="))
			{
				WarmupFrames = Math.Max(0, arg.Substring("--warmup=".Length).ToInt());
			}
			else if (arg.StartsWith("--scenarios="))
			{
				_only = arg.Substring("--scenarios=".Length);
			}
			else if (arg == "--no-anim")
			{
				_noAnim = true;
			}
			else if (arg.StartsWith("--kill-process="))
			{
				_killProcess = arg.Substring("--kill-process=".Length);
			}
			else if (arg.StartsWith("--kill-child="))
			{
				_killChild = arg.Substring("--kill-child=".Length);
			}
		}
	}

	/// <summary>本次要不要跑某个场景（默认三样分开跑；mixed 要显式点名）</summary>
	private bool Wants(string tag)
	{
		if (_only == "")
		{
			return tag != "mixed";
		}
		foreach (string part in _only.Split(','))
		{
			if (part.Trim() == tag)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>空白基准：只测引擎空转的帧间隔</summary>
	private async Task<Scenario> RunBaseline()
	{
		var scenario = new Scenario { tag = "baseline" };
		for (var i = 0; i < WarmupFrames; i++)
		{
			await NextFrame();
		}
		await Measure(scenario);
		Log.Info($"[Stress][baseline] 空场景 帧间隔 均 {scenario.frame_avg_ms:F2} ms");
		return scenario;
	}

	/// <summary>跑一个场景：创建 → 入树 → 预热 → 计时 → 销毁</summary>
	private async Task<Scenario> Run(string tag, Func<int, Entity> factory, Action<Entity, int> place)
	{
		var scenario = new Scenario { tag = tag };
		var list = new List<Entity>(EntityCount);

		_clock.Restart();
		for (var i = 0; i < EntityCount; i++)
		{
			Entity entity = factory(i);
			if (entity == null)
			{
				continue;
			}
			list.Add(entity);
			if (_killProcess == "entity")
			{
				// 对照项：只关宿主实体的 `_Process`（组件 / 动画照跑）
				entity.SetProcess(false);
			}
		}
		_clock.Stop();
		scenario.create_ms = _clock.Elapsed.TotalMilliseconds;
		scenario.created = list.Count;

		_clock.Restart();
		for (var i = 0; i < list.Count; i++)
		{
			place(list[i], i);
			AddChild(list[i]);
			// 动画宿主的 `_process` 是 `_ready` 里开的：关它要放在入树之后
			if (_noAnim && list[i].animator != null)
			{
				list[i].animator.SetProcess(false);
			}
			if (_killProcess == "all")
			{
				DisableProcessDeep(list[i]);
			}
			if (_killChild != "")
			{
				DisableMatching(list[i], _killChild);
			}
		}
		_clock.Stop();
		scenario.attach_ms = _clock.Elapsed.TotalMilliseconds;
		if (list.Count > 0)
		{
			Log.Info($"[Stress][{tag}] 单个样本：{Describe(list[0])}");
		}

		for (var i = 0; i < WarmupFrames; i++)
		{
			await NextFrame();
		}

		await Measure(scenario);

		scenario.nodes = (long)Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
		scenario.draw_calls = (long)Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
		scenario.memory_mb = Performance.GetMonitor(Performance.Monitor.MemoryStatic) / (1024.0 * 1024.0);

		_clock.Restart();
		foreach (Entity entity in list)
		{
			if (GodotObject.IsInstanceValid(entity))
			{
				entity.QueueFree();
			}
		}
		scenario.free_queue_ms = _clock.Elapsed.TotalMilliseconds;

		var guard = 0;
		while (AliveCount(list) > 0 && guard < 600)
		{
			await NextFrame();
			guard += 1;
		}
		scenario.free_done_ms = _clock.Elapsed.TotalMilliseconds;

		Log.Info($"[Stress][{tag}] 创建 {scenario.created} 个 {scenario.create_ms:F1} ms"
				+ $"（{PerItem(scenario.create_ms, scenario.created):F3} ms/个）");
		Log.Info($"[Stress][{tag}] 入树 {scenario.created} 个 {scenario.attach_ms:F1} ms"
				+ $"（{PerItem(scenario.attach_ms, scenario.created):F3} ms/个）");
		Log.Info($"[Stress][{tag}] 运行 {MeasureFrames} 帧 总 {scenario.frame_ms:F1} ms"
				+ $"；帧间隔 均 {scenario.frame_avg_ms:F2} / 中位 {scenario.frame_median_ms:F2}"
				+ $" / p95 {scenario.frame_p95_ms:F2} / 最大 {scenario.frame_max_ms:F2} ms");
		Log.Info($"[Stress][{tag}] 销毁 排队 {scenario.free_queue_ms:F1} ms，回收完成 {scenario.free_done_ms:F1} ms"
				+ $"；节点 {scenario.nodes}，绘制调用 {scenario.draw_calls}，静态内存 {scenario.memory_mb:F1} MB");
		return scenario;
	}

	/// <summary>连续测 N 帧的帧间隔（墙钟；无头 + 不锁帧 ≈ 每帧真实 CPU 耗时）</summary>
	private async Task Measure(Scenario scenario)
	{
		var frames = new List<double>(MeasureFrames);
		var previous = Stopwatch.GetTimestamp();
		for (var i = 0; i < MeasureFrames; i++)
		{
			await NextFrame();
			var now = Stopwatch.GetTimestamp();
			frames.Add((now - previous) * 1000.0 / Stopwatch.Frequency);
			previous = now;
		}
		frames.Sort();
		double total = 0.0;
		foreach (double sample in frames)
		{
			total += sample;
		}
		scenario.frame_ms = total;
		scenario.frame_avg_ms = total / frames.Count;
		scenario.frame_median_ms = frames[frames.Count / 2];
		scenario.frame_p95_ms = frames[Math.Min(frames.Count - 1, (int)(frames.Count * 0.95))];
		scenario.frame_max_ms = frames[frames.Count - 1];
	}

	/// <summary>单个实体挂了多少节点 / 精灵 / 动画播放器 / 轨道（解释每帧成本用）</summary>
	private static string Describe(Node root)
	{
		var nodes = 0;
		var sprites = 0;
		var players = 0;
		var tracks = 0;
		void Walk(Node node)
		{
			nodes += 1;
			if (node is Sprite2D)
			{
				sprites += 1;
			}
			if (node is AnimationPlayer player)
			{
				players += 1;
				StringName current = player.CurrentAnimation;
				if (current != "")
				{
					Animation playing = player.GetAnimation(current);
					if (playing != null)
					{
						tracks += playing.GetTrackCount();
					}
				}
			}
			foreach (Node child in node.GetChildren())
			{
				Walk(child);
			}
		}
		Walk(root);
		return $"节点 {nodes} / Sprite2D {sprites} / AnimationPlayer {players} / 动画轨道合计 {tracks}";
	}

	/// <summary>递归关掉 `_Process`（对照项：彻底不跑任何脚本逻辑，只剩引擎节点开销）</summary>
	private static void DisableProcessDeep(Node node)
	{
		node.SetProcess(false);
		foreach (Node child in node.GetChildren())
		{
			DisableProcessDeep(child);
		}
	}

	/// <summary>递归关掉类名含 [param key] 的节点 `_Process`（定位热点用）</summary>
	private static void DisableMatching(Node node, string key)
	{
		foreach (Node child in node.GetChildren())
		{
			if (child.GetType().Name.Contains(key, StringComparison.OrdinalIgnoreCase))
			{
				child.SetProcess(false);
			}
			DisableMatching(child, key);
		}
	}

	private int AliveCount(List<Entity> list)	{
		var alive = 0;
		foreach (Entity entity in list)
		{
			if (GodotObject.IsInstanceValid(entity))
			{
				alive += 1;
			}
		}
		return alive;
	}

	private static double PerItem(double total_ms, int count)
	{
		return count > 0 ? total_ms / count : 0.0;
	}

	private async Task NextFrame()
	{
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
	}

	/// <summary>混编场景的落位：按实体类型分流</summary>
	private static void PlaceMixed(Entity entity, int index)
	{
		var lane = index % 5;
		if (entity is Bullet bullet)
		{
			bullet.set_cell(lane);
			bullet.launch(new Vector2(80.0f + index % 20 * 40.0f, 90.0f + lane * 90.0f));
		}
		else if (entity is Plant plant)
		{
			var col = index / 5 % 9;
			plant.set_cell(lane, col);
			plant.Position = new Vector2(40.0f + col * 80.0f, 80.0f + lane * 90.0f);
		}
		else if (entity is Zombie zombie)
		{
			zombie.set_cell(lane);
			zombie.Position = new Vector2(320.0f + index % 20 * 40.0f, 80.0f + lane * 90.0f);
		}
	}

	private void PrintSummary()
	{
		Log.Info("[Stress] ==== 汇总（ms；帧间隔含引擎自身开销，baseline 为参照）====");
		Log.Info("[Stress] 场景        创建      入树     帧均    中位     p95     最大   销毁(回收)");
		foreach (Scenario s in _results)
		{
			Log.Info($"[Stress] {s.tag,-10} {s.create_ms,9:F1} {s.attach_ms,9:F1} {s.frame_avg_ms,7:F2} {s.frame_median_ms,6:F2} {s.frame_p95_ms,6:F2} {s.frame_max_ms,7:F2} {s.free_done_ms,9:F1}");
		}
	}
}
