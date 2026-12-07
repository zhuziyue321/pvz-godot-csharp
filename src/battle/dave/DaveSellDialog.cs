using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 戴夫推销卡槽时的「是 / 否」框（原版 `DoDialog(DIALOG_STORE_PURCHASE, ..., BUTTONS_YES_NO)`）
///
/// 只负责问一句 + 收回「买 / 不买」；扣钱、扩容、台词分支都在
/// `BattleScreen.play_dave_sell()`，这里不碰存档。
///
/// 视觉：石框 + 石按钮全在 `dave_sell_dialog.tscn`（与用户面板同款 413x308 普通底）。
///
/// 移植自 `src/battle/dave/dave_sell_dialog.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DaveSellDialog : Control
{
	/// <summary>
	/// 玩家作答（`true` = 买）
	/// </summary>
	[Signal]
	public delegate void answeredEventHandler(bool accepted);

	public const string SFX_TAP = "res://pak/sounds/tap.ogg";

	public const string SFX_BLEEP = "res://pak/sounds/bleep.ogg";

	private Label _title = null;

	private Label _prompt = null;

	private PvzStoneButton _yes = null;

	private PvzStoneButton _no = null;

	public override void _Ready()
	{
		_title = GetNode<Label>("Panel/Title");
		_prompt = GetNode<Label>("Panel/Prompt");
		_yes = GetNode<PvzStoneButton>("Panel/Yes");
		_no = GetNode<PvzStoneButton>("Panel/No");
		Visible = false;
		_yes.Pressed += () => _answer(true);
		_no.Pressed += () => _answer(false);
		foreach (var button in new PvzStoneButton[] { _yes, _no })
		{
			button.MouseEntered += () => _play_sfx(SFX_BLEEP);
			button.Pressed += () => _play_sfx(SFX_TAP);
		}
	}

	/// <summary>
	/// 打开：`next_slots` = 买完后的格数，`price_text` 已经带 `$` 与千分位
	/// </summary>
	public void open(int next_slots, string price_text)
	{
		// 原版 `DoDialog` 的标题与正文：「买下这个物品？」+ `UPGRADE_DIALOG_BODY`
		_title.Text = "买下这个物品？";
		_prompt.Text = $"升级到 {next_slots} 个卡片槽？\n价格：{price_text}";
		Visible = true;
	}

	public override void _Input(InputEvent @event)
	{
		if (!Visible)
		{
			return;
		}
		if (@event.IsActionPressed("ui_cancel"))
		{
			GetViewport().SetInputAsHandled();
			_answer(false);
		}
		else if (@event.IsActionPressed("ui_accept"))
		{
			GetViewport().SetInputAsHandled();
			_answer(true);
		}
	}

	/// <summary>
	/// 作答：先收面板，延后一帧再发信号
	///
	/// 延后一帧是为了别让「回车确认」这同一下按键继续传下去、把戴夫刚接上的下一句
	/// 直接翻过去（`BattleCrazyDave._input` 也在听回车）。
	/// </summary>
	public void _answer(bool accepted)
	{
		if (!Visible)
		{
			return;
		}
		Visible = false;
		CallDeferred("_emit_answer", accepted);
	}

	public void _emit_answer(bool accepted)
	{
		EmitSignal(SignalName.answered, accepted);
	}

	public void _play_sfx(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}
}
