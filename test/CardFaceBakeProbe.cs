using Godot;

namespace Pvz;

/// <summary>
/// 种子包卡面烘焙探针：把每一张卡的**静态卡面**离屏渲染成 50x70 透明 PNG，
/// 落到 `res://assets/image/card_faces/`（`SeedPacketWidget.BAKED_FACE_DIR`）。
///
/// 口径与运行时完全一致：直接建一张真的 `seed_packet_ui.tscn`，藏掉底板 / 价格 / 遮罩 / 按钮，
/// 走 `setup(..., defer: true)` + `_spawn_thumbnail(def, allow_baked: false)`，
/// 于是植物 / 僵尸的缩放、落点、补头层（豌豆系、双向、三线）都是现役代码算的，工具里不复制一份。
///
/// 为什么要烘：卡面本来就是「动画器播到第 0 帧定格」（原版是 `ReanimatorCache` 的静态图），
/// 每建一张 = 实例化整份场景 + 装配动画器（3~8 ms）。选卡一页最多 48 张、图鉴一页 49 张、
/// 卡槽一次 3~10 张，全在同一帧建完 → 单帧 100~400 ms 的尖峰。烘成贴图后每张只剩一个
/// `TextureRect`，贴图由启动「图片总表」阶段顺带读进 `AssetRegistry`。
///
/// 跑法（必须有窗口 / 渲染设备，`--headless` 截不出图）：
///   powershell -ExecutionPolicy Bypass -File tools/bake_card_faces.ps1
///   只重烤某几张：先 `$env:CARD_FACE_ONLY="pvz:flag"`（可逗号分隔），再跑同一条脚本
/// 产物要提交；跑完脚本会自动 `--import`，让新 PNG 进导入缓存。
///
/// 叠色（爆炸坚果红 / 模仿者洗淡）**不烘进图里**：运行时按 `CardDef` 走
/// `SeedPacketWidget.thumbnail_tint()`，同一张底图可以被洗淡卡复用。
/// </summary>
public partial class CardFaceBakeProbe : Node
{
	/// <summary>卡面场景（和运行时同一个）</summary>
	private const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	/// <summary>烘焙时藏掉的节点：只留 PlantLayer 里的卡面内容</summary>
	private static readonly string[] HIDDEN_NODES = { "CardBg", "CooldownMask", "CostLabel", "Button" };

	/// <summary>
	/// 只重烤点名的卡（`CARD_FACE_ONLY=pvz:flag` / 逗号分隔多张）：改了一张卡的卡面时用，
	/// 免得整表重烤在 `git status` 里刷出一堆时间戳变了的 PNG。
	/// </summary>
	private static readonly string CARD_FACE_ONLY_ENV = "CARD_FACE_ONLY";

	public override async void _Ready()
	{
		// 注册表（植物 / 僵尸 / 卡）都靠模组安装建起来，验证与烘焙前都先装完
		ModLoader.Instance.prepare_install();
		ModLoader.Instance.install_all();

		// 自检模式：不起渲染设备，只确认每张卡都命中烘焙图、且没有再建动画器（无头可跑）
		if (OS.GetEnvironment("CARD_FACE_VERIFY") == "1")
		{
			VerifyFaces();
			return;
		}

		if (DisplayServer.GetName() == "headless")
		{
			Log.Error("[Bake] 需要在窗口模式跑：无头没有渲染设备，截出来是空图");
			GetTree().Quit(2);
			return;
		}
		if (DirAccess.MakeDirRecursiveAbsolute(SeedPacketWidget.BAKED_FACE_DIR) != Error.Ok)
		{
			Log.Error($"[Bake] 建不了目录 {SeedPacketWidget.BAKED_FACE_DIR}");
			GetTree().Quit(2);
			return;
		}

		var viewport = new SubViewport
		{
			Name = "BakeViewport",
			Size = new Vector2I((int)SeedPacketWidget.CARD_SIZE.X, (int)SeedPacketWidget.CARD_SIZE.Y),
			TransparentBg = true,
			Disable3D = true,
			RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
			RenderTargetClearMode = SubViewport.ClearMode.Always,
		};
		AddChild(viewport);

		var baked = 0;
		var skipped = 0;
		var failed = 0;
		var only = _only_filter();
		var seen = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
		var ids = CardRegistry.get_ids(ModLoader.Instance.registries);
		Log.Info($"[Bake] 卡表 {ids.Count} 张{(only.Count > 0 ? $"（只烤 {string.Join(" / ", only)}）" : "")}，开始逐张渲染到 {SeedPacketWidget.BAKED_FACE_DIR}");

		foreach (var id in ids)
		{
			if (only.Count > 0 && !only.Contains(id.ToString()))
			{
				skipped += 1;
				continue;
			}
			var def = CardRegistry.find(ModLoader.Instance.registries, id);
			var path = SeedPacketWidget.baked_face_path(def);
			if (path == "")
			{
				skipped += 1;
				continue;
			}
			if (!seen.Add(path))
			{
				// 同一株植物被多张卡引用（模仿者的复制卡）：底图是同一张，只烘一次
				continue;
			}
			var widget = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
			if (widget == null)
			{
				Log.Error($"[Bake] 卡面场景实例化失败：{id}");
				failed += 1;
				continue;
			}
			viewport.AddChild(widget);
			foreach (var node_name in HIDDEN_NODES)
			{
				if (widget.HasNode(node_name) && widget.GetNode(node_name) is CanvasItem item)
				{
					item.Visible = false;
				}
			}
			widget.setup(-1, def, true);
			// 强制走动画器（不读已有烘焙图），这样重跑烘焙不会拿旧图当新图
			widget._spawn_thumbnail(def, false);
			var has_animator = widget.get_thumbnail() != null || widget.get_zombie_thumbnail() != null;

			// 等两帧：一帧让新挂的节点进渲染树，一帧让动画器把首帧姿势写进精灵
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			RenderingServer.ForceDraw();

			var image = viewport.GetTexture()?.GetImage();
			if (!has_animator)
			{
				Log.Warn($"[Bake] {id} 没有建出动画器（缺场景 / 未登记），跳过");
				skipped += 1;
			}
			else if (image == null || image.IsEmpty())
			{
				Log.Error($"[Bake] {id} 截图为空");
				failed += 1;
			}
			else
			{
				var err = image.SavePng(path);
				if (err == Error.Ok)
				{
					baked += 1;
				}
				else
				{
					Log.Error($"[Bake] {id} 写 PNG 失败：{path}（err={(int)err}）");
					failed += 1;
				}
			}
			widget.QueueFree();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}

		Log.Info($"[Bake] 完成：烘焙 {baked} 张 / 跳过 {skipped} 张 / 失败 {failed} 张");
		GetTree().Quit(failed > 0 ? 1 : 0);
	}

	/// <summary>
	/// `CARD_FACE_ONLY` 解析成卡 id 集合；没设就是空集合（整表烤）
	/// </summary>
	private static System.Collections.Generic.HashSet<string> _only_filter()
	{
		var set = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
		foreach (var raw in OS.GetEnvironment(CARD_FACE_ONLY_ENV).Split(',', System.StringSplitOptions.RemoveEmptyEntries))
		{
			var id = raw.Trim();
			if (id.Length > 0)
			{
				set.Add(id);
			}
		}
		return set;
	}

	/// <summary>
	/// 自检：每张该烘的卡都必须命中烘焙图、且不再建动画器（`CARD_FACE_VERIFY=1`，无头可跑）。
	/// 烘焙完、导入完跑一遍，防止「图在但路径对不上 / 又回落动画器」。
	/// </summary>
	private void VerifyFaces()
	{
		var host = new Node { Name = "VerifyHost" };
		AddChild(host);
		var checked_count = 0;
		var baked = 0;
		var animator = 0;
		var missing = 0;
		foreach (var id in CardRegistry.get_ids(ModLoader.Instance.registries))
		{
			var def = CardRegistry.find(ModLoader.Instance.registries, id);
			var path = SeedPacketWidget.baked_face_path(def);
			if (path == "")
			{
				continue;
			}
			checked_count += 1;
			if (!ResourceLoader.Exists(path))
			{
				missing += 1;
				Log.Error($"[Verify] 缺烘焙图：{id} -> {path}");
				continue;
			}
			var widget = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
			if (widget == null)
			{
				Log.Error($"[Verify] 卡面场景实例化失败：{id}");
				continue;
			}
			host.AddChild(widget);
			widget.setup(-1, def, true);
			widget.ensure_thumbnail();
			if (widget.has_baked_face())
			{
				baked += 1;
			}
			else
			{
				Log.Error($"[Verify] {id} 没贴烘焙图（回落动画器={widget.has_animator()}）");
			}
			if (widget.has_animator())
			{
				animator += 1;
			}
			widget.QueueFree();
		}
		Log.Info($"[Verify] 卡 {checked_count} 张：烘焙图 {baked} / 意外建动画器 {animator} / 缺图 {missing}");
		GetTree().Quit(baked == checked_count && missing == 0 ? 0 : 1);
	}
}
