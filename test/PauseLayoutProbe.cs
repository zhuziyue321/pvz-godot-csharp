using Godot;

namespace Pvz;

/// <summary>
/// 暂停面板落位探针：按 `battle_screen.tscn` 的层级复现
/// 「根 Control(全屏) → CanvasLayer(10) → Overlay(全屏) → options_dialog 实例」，
/// 打开面板后把视口 / Overlay / 对话框 / Panel 的矩形写进 `test/out/pause_layout_probe.txt` 并存一张 PNG。
///
/// 环境变量：
///   · `PVZ_PROBE_ZERO=1` —— 把 Overlay 压成 (0,0) 尺寸，复现安卓实机「暂停面板缩在左上角」那条链路
///   · `PVZ_PROBE_SCALE=expand` —— 模拟安卓全屏（窗口比例 ≠ 视口比例）
///
/// Usage: powershell -ExecutionPolicy Bypass -File test/pause_layout_probe.ps1
/// </summary>
public partial class PauseLayoutProbe : Control
{
	private OptionsDialog _dialog = null;
	private Control _overlay = null;

	public override async void _Ready()
	{
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		if (OS.GetEnvironment("PVZ_PROBE_SCALE") == "expand")
		{
			var win = GetWindow();
			win.Size = new Vector2I(1600, 720);
			win.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
			win.ContentScaleSize = new Vector2I(1066, 600);
			win.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
		}
		var layer = new CanvasLayer { Name = "UILayer", Layer = 10 };
		AddChild(layer);
		_overlay = new Control
		{
			Name = "Overlay",
			MouseFilter = MouseFilterEnum.Ignore,
			ZIndex = 160,
		};
		_overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		layer.AddChild(_overlay);

		var packed = GD.Load<PackedScene>("res://src/menus/start_menu/options_dialog.tscn");
		_dialog = packed.Instantiate<OptionsDialog>();
		_dialog.Name = "PauseDialog";
		_dialog.ProcessMode = ProcessModeEnum.Always;
		_dialog.Visible = false;
		_overlay.AddChild(_dialog);

		// 模拟安卓实机：Overlay 停在 (0,0) 尺寸（面板于是会缩到屏幕左上角）
		if (OS.GetEnvironment("PVZ_PROBE_ZERO") == "1")
		{
			_overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
			_overlay.Size = Vector2.Zero;
		}

		for (var i = 0; i < 3; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
		_dialog.setup_in_game();
		_dialog.open();
		for (var i = 0; i < 2; i++)
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}

		var panel = _dialog.GetNode<Control>("Panel");
		var window = GetWindow();
		var lines = new System.Collections.Generic.List<string>
		{
			$"window={window.Size} viewport={GetViewport().GetVisibleRect().Size}",
			$"overlay_size={_overlay.Size} overlay_rect={_overlay.GetGlobalRect()}",
			$"dialog_size={_dialog.Size} dialog_rect={_dialog.GetGlobalRect()} visible={_dialog.Visible}",
			$"panel_rect={panel.GetGlobalRect()}",
		};

		// 设置面板（autoload `SettingsPanel` 的 `SettingsScreen`）同一条链路：
		// 压成 0 尺寸后按 `SettingsPanel.open()` 的口径钉一次，再看矩形
		var settings = SettingsPanel.Instance != null ? SettingsPanel.Instance.screen : null;
		if (settings != null && IsInstanceValid(settings))
		{
			settings.SetAnchorsPreset(LayoutPreset.TopLeft);
			settings.Size = Vector2.Zero;
			var ok = PvzViewportFit.fit(settings);
			lines.Add($"settings_fit={ok} settings_rect={settings.GetGlobalRect()}");
		}

		// 开着面板改窗口比例：钉过的矩形要跟着视口走（不留在旧尺寸）
		if (OS.GetEnvironment("PVZ_PROBE_RESIZE") == "1")
		{
			window.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
			window.ContentScaleSize = new Vector2I(1066, 600);
			window.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
			window.Size = new Vector2I(1600, 720);
			for (var i = 0; i < 3; i++)
			{
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			}
			lines.Add($"after_resize viewport={GetViewport().GetVisibleRect().Size} " +
				$"dialog_rect={_dialog.GetGlobalRect()} panel_rect={panel.GetGlobalRect()}");
		}
		var tag = OS.GetEnvironment("PVZ_PROBE_TAG");
		if (tag == "")
		{
			tag = "base";
		}
		var textPath = ProjectSettings.GlobalizePath($"res://test/out/pause_layout_probe_{tag}.txt");
		using (var file = FileAccess.Open(textPath, FileAccess.ModeFlags.Write))
		{
			if (file != null)
			{
				foreach (var line in lines)
				{
					file.StoreLine(line);
				}
			}
		}
		foreach (var line in lines)
		{
			Log.Info($"pause_probe: {line}");
		}

		var image = GetViewport().GetTexture().GetImage();
		var path = ProjectSettings.GlobalizePath($"res://test/out/pause_layout_probe_{tag}.png");
		var err = image.SavePng(path);
		Log.Info($"pause_probe: save {path} err={(int)err}");
		GetTree().Quit(err == Error.Ok ? 0 : 1);
	}
}
