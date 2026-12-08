using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 关卡里的疯狂戴夫：站在屏幕左下的角色 + 对话气泡 + 「点一下 / 空格 / 回车」推进。
///
/// 本类只负责「把一段台词念完、播离场」，台词内容与触发事件由关卡脚本给
/// （1-5 的开场 7 句 / 惊喜 6 句见 `adventure_01_05.gd`）。
///
/// 资源口径：
///   · 角色 = R2GA 从 `pak/reanim/CrazyDave.reanim` 转出的
///     `assets/reanim/dave/CrazyDave.tscn`（每个动作一个 AnimationPlayer，由 `ReanimAnimator` 播）；
///   · 气泡 = 原版 `Store_SpeechBubble2.png`（280x183，按原尺寸画，不拉伸）；
///   · 版面照原版 `LawnApp::DrawCrazyDave()`：图钉在棋盘 (285, 20)，
///     文字框 = 图 +(25, 6)、233x144、框内水平 + 垂直居中（`FONT_BRIANNETOD16` → 16 号）；
///     底下再画一行「点击继续」（原版 `_S("click to continue")` / `FONT_PICO129`，
///     中文版就地翻成「点击继续」），中心 x = 图左 + 139、顶部 y = 图顶 + 140。
///
/// 动作口径照原版 `LawnApp::CrazyDave*()`（见 `docs/模块/关卡1-5~1-9.md` §2）：
///   · reanim 自带 fps=24，原版 `mAnimRate` 是「帧/秒」，所以 Godot 倍速 = 原版速率 / 24：
///     出场 / 离场 24（1.0 倍）、待机 / 说话 12（0.5 倍）、眨眼 15（0.625 倍）；
///   · 出场前先 `SetBasePoseFromAnim("anim_idle_handing")` 铺一遍基准姿势（`CrazyDaveEnter()`）；
///   · 换动作的混合时长照原版 `theBlendTime`：出场 0、说话 50 tick（0.5 秒）、
///     出场 / 说话 → 待机、离场 20 tick（0.2 秒）；
///   · 说话动作按「花括号之外的字符数」选：&lt; 23 smalltalk / &lt; 52 mediumtalk / 其余 blahblah，
///     且**播一次就停在末帧**（原版 `REANIM_PLAY_ONCE_AND_HOLD`），不是循环；手持说话
///     （`anim_talk_handing`）也按原版「转一圈」处理：播完换 `anim_idle_handing` 继续举着；
///   · 待机 / 说话时随机眨眼（原版 400~800 tick ≈ 4~8 秒一次，`anim_blink` 15 fps），
///     眨眼期间藏掉 `Dave_eye`（原版 `AssignRenderGroupToTrack("Dave_eye", HIDDEN)`）；
///   · 待机时按 `{MOUTH_*}` 给 `Dave_mouths` 贴表情，且每帧重贴（idle 自己也会写这张图）；
///   · 台词里的 `{...}` 是控制词（`{SCREAM}` / `{SHOW_WALLNUT}` / `{MOUTH_*}` …）：
///     显示时整段丢掉（原版 `TodDrawStringWrapped` 跳过花括号），这里按词换动作 / 音效；
///     `{SHAKE}` 另外每帧把文字框抖 1 像素（原版 `DrawCrazyDave()` 的 `rand() % 2`）；
///     `{SHOW_WALLNUT}` 会把坚果举到手里（原版 `AttachReanim(手部轨道, 坚果, 100, 393)`，缩放 1.2）。
///     唯一例外是 `{PLAYER_NAME}`（原版 `TodReplaceString` 的替换项，2-1 的问候句用），
///     显示时换成当前用户名。
///
/// 本节点挂在**棋盘原点**（`BattleScreen.play_dave_dialog()` 把 `position` 设成
/// `BattleMap.get_battle_origin()`），所以上面全部用原版 800x600 棋盘坐标；
/// 点击板反向铺回整屏（含宽屏左右黑边）。
///
/// 台词数组每项是 `{"text": String, "event": StringName}`，`event` 可省：
/// 念到这一句时通过 `talk_event` 信号把事件名发给宿主（1-5 的「我们去玩保龄球！」→ 显示红线）。
///
/// 移植自 `src/battle/dave/battle_crazy_dave.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleCrazyDave : Node2D
{
	/// <summary>
	/// 全部台词念完、离场动画也播完
	/// </summary>
	[Signal]
	public delegate void finishedEventHandler();

	/// <summary>
	/// 念到带 `event` 的那一句时发（宿主自己解释事件名）
	/// </summary>
	[Signal]
	public delegate void talk_eventEventHandler(StringName event_name);

	/// <summary>
	/// 念到带 `hold` 的那一句时发：这一句不等点击，宿主处理完（弹是 / 否框之类）
	/// 再调 [method resume_after_hold] 接着往下念
	/// </summary>
	[Signal]
	public delegate void hold_reachedEventHandler(int index);

	public const string REANIM_SCENE = "res://assets/reanim/dave/CrazyDave.tscn";

	public const string BUBBLE_TEXTURE = "res://pak/images/Store_SpeechBubble2.png";

	public const string FONT_PATH = "res://assets/fonts/方正少儿_GBK.ttf";

	/// <summary>
	/// 原版 `{SHOW_WALLNUT}` 举在手里的坚果：`AttachReanim(手部轨道, 坚果, 100, 393)`，缩放 1.2
	/// </summary>
	public const string WALLNUT_SCENE = "res://assets/reanim/plants/wall_nut/Wallnut.tscn";

	public static readonly StringName WALLNUT_ANIM = "Wallnut_idle";

	public static readonly Vector2 WALLNUT_POSITION = new Vector2(100.0f, 393.0f);

	public const float WALLNUT_SCALE = 1.2f;

	/// <summary>
	/// 表情覆盖：原版 `UpdateCrazyDave()` 在 idle 时给 `Dave_mouths` 换的图（嘴型编号同原版枚举）
	/// </summary>
	public static readonly GodotDictionary MOUTH_TEXTURES = new GodotDictionary
	{
		{ (Variant)"MOUTH_BIG_SMILE", (Variant)"res://pak/reanim/CrazyDave_mouth1.png" },
		{ (Variant)"MOUTH_SMALL_SMILE", (Variant)"res://pak/reanim/CrazyDave_mouth5.png" },
		{ (Variant)"MOUTH_BIG_OH", (Variant)"res://pak/reanim/CrazyDave_mouth4.png" },
		{ (Variant)"MOUTH_SMALL_OH", (Variant)"res://pak/reanim/CrazyDave_mouth6.png" },
	};

	/// <summary>
	/// 气泡在棋盘坐标里的位置（原版 `LawnApp::DrawCrazyDave()`：`aPosX = 285` / `aPosY = 20`），
	/// 尺寸直接用贴图原尺寸（280x183）
	/// </summary>
	public static readonly Vector2 BUBBLE_POSITION = new Vector2(285.0f, 20.0f);

	/// <summary>
	/// 气泡内文字框：原版 `Rect(aPosX + 25, aPosY + 6, 233, 144)`，框内水平 + 垂直居中
	/// </summary>
	public static readonly Rect2 TEXT_RECT = new Rect2(25.0f, 6.0f, 233.0f, 144.0f);

	public const int LABEL_FONT_SIZE = 16;

	/// <summary>
	/// 底部「点击继续」：原版 `TodDrawString(_S("click to continue"), aPosX + 139, aPosY + 140,
	/// FONT_PICO129, Color::Black, DS_ALIGN_CENTER)`；中文版这一行写「点击继续」
	/// </summary>
	public const string CLICK_TEXT = "点击继续";

	public const float CLICK_CENTER_X = 139.0f;

	public const float CLICK_TOP = 140.0f;

	public const int CLICK_FONT_SIZE = 12;

	/// <summary>
	/// 没有用户档案时 `{PLAYER_NAME}` 的兜底（与 `battle_screen.gd` / `start_menu.gd` 同口径）
	/// </summary>
	public const string PLACEHOLDER_PLAYER_NAME = "玩家";

	/// <summary>
	/// 动画名（R2GA 转出的完整名 = `CrazyDave_&lt;原版层名&gt;`）
	/// </summary>
	public static readonly StringName ANIM_ENTER = "CrazyDave_enter";

	public static readonly StringName ANIM_LEAVE = "CrazyDave_leave";

	public static readonly StringName ANIM_IDLE = "CrazyDave_idle";

	public static readonly StringName ANIM_SMALLTALK = "CrazyDave_smalltalk";

	public static readonly StringName ANIM_MEDIUMTALK = "CrazyDave_mediumtalk";

	public static readonly StringName ANIM_BLAHBLAH = "CrazyDave_blahblah";

	public static readonly StringName ANIM_TALK_HANDING = "CrazyDave_talk_handing";

	public static readonly StringName ANIM_IDLE_HANDING = "CrazyDave_idle_handing";

	public static readonly StringName ANIM_CRAZY = "CrazyDave_crazy";

	/// <summary>
	/// 说话动作（播完补表情用）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> TALK_ANIMS = new Godot.Collections.Array<StringName>
	{
		ANIM_SMALLTALK,
		ANIM_MEDIUMTALK,
		ANIM_BLAHBLAH,
		ANIM_CRAZY,
	};

	/// <summary>
	/// reanim 文件 fps=24；原版 `mAnimRate` 是「帧/秒」 → Godot 倍速 = 原版速率 / 24
	/// </summary>
	public const float REANIM_FPS = 24.0f;

	public const float RATE_ENTER = 24.0f;

	public const float RATE_IDLE = 12.0f;

	public const float RATE_TALK = 12.0f;

	public const float RATE_LEAVE = 24.0f;

	public const float RATE_BLINK = 15.0f;

	/// <summary>
	/// 原版 `CrazyDaveTalkMessage()` 的字数档：&lt; 23 smalltalk / &lt; 52 mediumtalk / 其余 blahblah
	/// （中文版 1-5 的 13 句都在 23 以下，所以整关只会播 smalltalk）
	/// </summary>
	public const int TALK_MEDIUM_CHARS = 23;

	public const int TALK_LONG_CHARS = 52;

	/// <summary>
	/// 原版 `PlayReanim(..., theBlendTime = 50)`：50 tick ≈ 0.5 秒的姿势混合
	/// </summary>
	public const float TALK_BLEND_SECONDS = 0.5f;

	/// <summary>
	/// 原版 `PlayReanim(..., theBlendTime = 20)`：20 tick ≈ 0.2 秒 —— 出场 / 说话播完转待机、
	/// 手持说话转 `anim_idle_handing`、离场，全走这一档（`UpdateCrazyDave()` / `CrazyDaveLeave()`）
	/// </summary>
	public const float IDLE_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// 原版眨眼：`mCrazyDaveBlinkCounter = RandRangeInt(400, 800)` tick（100 tick/秒）
	/// </summary>
	public const float BLINK_MIN_SECONDS = 4.0f;

	public const float BLINK_MAX_SECONDS = 8.0f;

	// 契约壳里写的是 `Variant`（类型拿不准），实现层确定为内嵌的 DaveAnimator
	private DaveAnimator _animator = null;

	private Panel _bubble = null;

	private Label _label = null;

	private Label _click_label = null;

	private Control _press_panel = null;

	/// <summary>
	/// `{SHOW_WALLNUT}` 举在手里的坚果（只在那一句存在）
	/// </summary>
	private ReanimAnimator _wallnut = null;

	private GodotArray _lines = new GodotArray {  };

	private int _index = -1;

	/// <summary>
	/// 当前停在「等宿主处理」的那一句（`-1` = 没有）；这期间点击 / 空格不推进
	/// </summary>
	private int _hold_index = -1;

	/// <summary>
	/// 当前这一句是否在等玩家推进（离场 / 出场动画期间为 false）
	/// </summary>
	private bool _waiting_press = false;

	/// <summary>
	/// 是否已经 `start()` 过（防止 `_ready` 与调用方抢时序）
	/// </summary>
	private bool _started = false;

	private bool _leaving = false;

	/// <summary>
	/// 当前这句的控制含义（`_parse_line()` 的结果）
	/// </summary>
	private GodotDictionary _line = new GodotDictionary {  };

	/// <summary>
	/// 当前这句要覆盖的嘴型贴图（没有就是 null）
	/// </summary>
	private Texture2D _mouth_texture = null;

	/// <summary>
	/// 当前这句带 `{SHAKE}`：原版 `DrawCrazyDave()` 每帧把文字框抖 `rand() % 2` 像素
	/// </summary>
	private bool _shake_line = false;

	public override void _Ready()
	{
		ZIndex = 4090;
		_build_press_panel();
		_build_animator();
		_build_bubble();
	}

	/// <summary>
	/// 开始播一段台词；调用前必须已经 `add_child()`（节点已进树、`_ready` 已跑过）
	/// </summary>
	public void start(GodotArray lines)
	{
		if (_started)
		{
			return;
		}
		_started = true;
		_lines = lines;
		// 延后一帧再开演：调用方紧接着 `await finished`，同步 emit 会漏掉这次 await
		CallDeferred("_begin");
	}

	public void _begin()
	{
		if (_animator == null)
		{
			Log.Error("BattleCrazyDave：角色场景没建起来，跳过对话");
			EmitSignal(SignalName.finished);
			return;
		}
		// 出场动画（原版 `CrazyDaveEnter()`：先 `SetBasePoseFromAnim("anim_idle_handing")` 铺底，
		// 再 `PlayReanim("anim_enter", PLAY_ONCE_AND_HOLD, 0, 24.0)`。
		// 锅（`Dave_pot`）翻起来那一截全在这 0.708 秒的烘帧里，代码不另做任何演出）
		_animator.sleeping = true;
		_animator.set_base_pose(ANIM_IDLE_HANDING);
		if (!_animator.play(ANIM_ENTER, false, RATE_ENTER / REANIM_FPS))
		{
			// 没有出场动画时直接站到 idle，别让整段对话卡住
			_animator.sleeping = false;
			_play_idle();
			_show_line(0);
		}
	}

	public void _build_press_panel()
	{
		_press_panel = new Control { Name = "PressPanel" };
		// 本节点挂在棋盘原点，点击板反向挪回去，再补上让出去的那截（宽屏时左右各 |origin|），
		// 保证左右黑边（1066 视口时每边 133）和超宽屏都能点
		var view = GetViewportRect().Size;
		_press_panel.Position = -Position - new Vector2(4.0f, 4.0f);
		_press_panel.Size = view + new Vector2(8.0f, 8.0f) + Position.Abs();
		_press_panel.MouseFilter = Control.MouseFilterEnum.Stop;
		_press_panel.GuiInput += _on_press_gui_input;
		_press_panel.Hide();
		AddChild(_press_panel);
	}

	public void _build_animator()
	{
		// 手动推进：戴夫的眨眼 / 表情覆盖要压在动画每帧写的 `visible` / `texture` 之后
		_animator = new DaveAnimator { Name = "Body" };
		AddChild(_animator);
		if (!_animator.setup_scene(REANIM_SCENE, "CrazyDave", true))
		{
			_animator.QueueFree();
			_animator = null;
			return;
		}
		_animator.animation_finished += _on_anim_finished;
		_animator.setup_blink(RATE_BLINK / REANIM_FPS,
			(float)GD.RandRange(BLINK_MIN_SECONDS, BLINK_MAX_SECONDS));
	}

	public void _build_bubble()
	{
		var texture = AssetRegistry.get_texture(BUBBLE_TEXTURE);
		if (texture == null)
		{
			Log.Error($"BattleCrazyDave：气泡贴图缺失（{BUBBLE_TEXTURE}）");
			return;
		}
		var style = new StyleBoxTexture { Texture = texture };

		_bubble = new Panel
		{
			Name = "SpeechBubble",
			Position = BUBBLE_POSITION,
			// 原版按贴图原尺寸画（280x183），不做 291x201 拉伸
			Size = texture.GetSize(),
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_bubble.AddThemeStyleboxOverride("panel", style);
		_bubble.Hide();
		AddChild(_bubble);

		// 中文字体：项目唯一中文 TTF（原版这一档 `FONT_BRIANNETOD16`，字号 16）
		var font = AssetRegistry.get_font(FONT_PATH);
		if (font == null)
		{
			Log.Warn($"BattleCrazyDave：中文字体缺失（{FONT_PATH}），气泡用默认字体");
		}

		// 文字框照原版 233x144，框内水平 + 垂直居中、自动换行；
		// 不铺满整张气泡 —— 底下要留出「点击继续」那一行，文字整体偏上
		_label = new Label
		{
			Name = "Text",
			Position = TEXT_RECT.Position,
			Size = TEXT_RECT.Size,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_label.AddThemeFontSizeOverride("font_size", LABEL_FONT_SIZE);
		_label.AddThemeColorOverride("font_color", Colors.Black);
		if (font != null)
		{
			_label.AddThemeFontOverride("font", font);
		}
		_bubble.AddChild(_label);

		// 底部「点击继续」（原版 `FONT_PICO129` 那一行，中心对齐到气泡左 + 139）
		_click_label = new Label
		{
			Name = "ClickHint",
			Position = new Vector2(0.0f, CLICK_TOP),
			Size = new Vector2(CLICK_CENTER_X * 2.0f, CLICK_FONT_SIZE + 6.0f),
			Text = CLICK_TEXT,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Top,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		_click_label.AddThemeFontSizeOverride("font_size", CLICK_FONT_SIZE);
		_click_label.AddThemeColorOverride("font_color", Colors.Black);
		if (font != null)
		{
			_click_label.AddThemeFontOverride("font", font);
		}
		_bubble.AddChild(_click_label);
	}

	public void _on_anim_finished(StringName anim_name)
	{
		if (anim_name == ANIM_ENTER)
		{
			// 出场结束：原版 `UpdateCrazyDave()` 的 ENTERING 支 → `anim_idle` 循环（12 fps、混 20 tick），
			// 这时才开始眨眼
			_animator.sleeping = false;
			_play_idle();
			_show_line(0);
		}
		else if (anim_name == ANIM_LEAVE)
		{
			EmitSignal(SignalName.finished);
			QueueFree();
		}
		else if (anim_name == ANIM_TALK_HANDING)
		{
			// 原版手持说话是 `REANIM_LOOP`：转完一圈（`mLoopCount > 0`）就换 `anim_idle_handing` 待机，
			// 手里的坚果继续举着（见 `UpdateCrazyDave()` 的 HANDING_TALKING 支）
			_play_idle_handing();
		}
		else if (TALK_ANIMS.Contains(anim_name))
		{
			// 原版 `UpdateCrazyDave()`：TALKING 播完 → `anim_idle`（20 tick 混合），
			// 表情覆盖等进了 IDLING 才由 `UpdateCrazyDave()` 每帧重贴（`_set_mouth_override()`）
			_play_idle();
		}
	}

	/// <summary>
	/// 待机：原版 `PlayReanim("anim_idle", REANIM_LOOP, 20, 12.0)`（12 / 24 = 0.5 倍速、混 0.2 秒）
	/// </summary>
	public void _play_idle()
	{
		_animator.play(ANIM_IDLE, true, RATE_IDLE / REANIM_FPS, 0.0f, IDLE_BLEND_SECONDS);
		_set_mouth_override(true);
	}

	/// <summary>
	/// 举着东西待机：原版 `PlayReanim("anim_idle_handing", REANIM_LOOP, 20, 12.0)`
	/// </summary>
	public void _play_idle_handing()
	{
		_animator.play(ANIM_IDLE_HANDING, true, RATE_IDLE / REANIM_FPS, 0.0f, IDLE_BLEND_SECONDS);
		_set_mouth_override(true);
	}

	/// <summary>
	/// 原版 `Reanimation::SetImageOverride("Dave_mouths", ...)`：**只有待机时才贴**，
	/// 而且 idle / idle_handing 自己每帧都会写 `Dave_mouths:texture`，所以要压在推进之后重贴
	/// （见 `DaveAnimator._apply_mouth_texture()`）；换台词（`CrazyDaveTalkMessage()` 开头）
	/// 与离场（`CrazyDaveLeave()`）都置 null。
	/// </summary>
	public void _set_mouth_override(bool enabled)
	{
		if (_animator == null)
		{
			return;
		}
		_animator.mouth_texture = enabled ? _mouth_texture : null;
	}

	public void _show_line(int index)
	{
		if (index < 0 || index >= _lines.Count)
		{
			_finish_dialog();
			return;
		}
		_index = index;
		var raw = _lines[index].AsGodotDictionary();
		var hold = raw.ContainsKey("hold") && (bool)raw["hold"];
		_line = _parse_line(raw.ContainsKey("text") ? raw["text"].AsString() : "");
		_mouth_texture = null;
		var mouth_tag = _line.ContainsKey("mouth") ? _line["mouth"].AsString() : "";
		if (MOUTH_TEXTURES.ContainsKey(mouth_tag))
		{
			_mouth_texture = AssetRegistry.get_texture(MOUTH_TEXTURES[mouth_tag].AsString());
		}
		_shake_line = _line.ContainsKey("shake") && (bool)_line["shake"];
		if (_label != null)
		{
			_label.Text = _line["text"].AsString();
			// `{SHAKE}` 的抖动在 `_Process()` 里加，换句时先把位移归零
			_label.Position = TEXT_RECT.Position;
		}
		// `{NO_CLICK}`：原版不画「点击继续」（1-5 用不到，留给后面的关卡）；
		// `hold` 那几句由宿主接管（报价框），同样不画
		if (_click_label != null)
		{
			_click_label.Visible = !(_line.ContainsKey("no_click") && (bool)_line["no_click"]) && !hold;
		}
		if (_bubble != null)
		{
			_bubble.Show();
		}
		if (_press_panel != null)
		{
			_press_panel.Show();
		}
		// `hold` 不加 `_waiting_press`：点击 / 空格都推不动，等宿主调 `resume_after_hold()`
		_waiting_press = !hold;
		_hold_index = hold ? index : -1;
		// `{SHOW_WALLNUT}`：这一句才把坚果举到手里，下一句收掉（原版 `CrazyDaveDoneHanding()`）
		if (_line.ContainsKey("wallnut") && (bool)_line["wallnut"])
		{
			_show_wallnut();
		}
		else
		{
			_hide_wallnut();
		}
		_play_talk();
		_play_voice();
		var event_name = raw.ContainsKey("event") ? new StringName(raw["event"].AsString()) : new StringName("");
		if (!string.IsNullOrEmpty(event_name.ToString()))
		{
			EmitSignal(SignalName.talk_event, event_name);
		}
		if (hold)
		{
			EmitSignal(SignalName.hold_reached, index);
		}
	}

	/// <summary>
	/// 宿主处理完 `hold` 那一句后调用：把 [param extra_lines] 插到当前句之后，接着往下念。
	/// 决定「同意 / 拒绝」的分支台词由宿主拼好传进来，本类不关心语义。
	/// </summary>
	public void resume_after_hold(GodotArray extra_lines = null)
	{
		if (_hold_index < 0 || _hold_index != _index)
		{
			return;
		}
		_hold_index = -1;
		if (extra_lines != null && extra_lines.Count > 0)
		{
			var merged = _lines.Slice(0, _index + 1);
			merged.AddRange(extra_lines);
			merged.AddRange(_lines.Slice(_index + 1));
			_lines = merged;
		}
		_show_line(_index + 1);
	}

	/// <summary>
	/// 把一句原文拆成「显示文本 + 控制含义」
	///
	/// 原版把 `{SCREAM}` / `{MOUTH_BIG_SMILE}` 这类控制词塞在台词里：
	/// `TodDrawStringWrapped` 画的时候跳过整段 `{...}`，`CrazyDaveTalkMessage` 按词选动作 / 音效，
	/// 字数也按「花括号之外」的字符数（含空格）算 —— 这里同一口径。
	/// </summary>
	public GodotDictionary _parse_line(string raw)
	{
		var tags = new Godot.Collections.Array<string>();
		var shown = "";
		var count = 0;
		var i = 0;
		var length = raw.Length;
		while (i < length)
		{
			var ch = raw[i];
			if (ch == '{')
			{
				var close = raw.Find("}", i + 1);
				if (close < 0)
				{
					shown += ch;
					count += 1;
					i += 1;
					continue;
				}
				var tag = raw.Substr(i + 1, close - i - 1);
				if (tag == "PLAYER_NAME")
				{
					// 原版 `TodReplaceString` 的替换项：直接写进正文，字数也跟着算
					var user_name = _player_name();
					shown += user_name;
					count += user_name.Length;
				}
				else
				{
					tags.Add(tag);
				}
				i = close + 1;
				continue;
			}
			shown += ch;
			count += 1;
			i += 1;
		}
		var parsed = new GodotDictionary
		{
			{ "text", shown },
			{ "count", count },
		};
		foreach (var tag in tags)
		{
			switch (tag)
			{
				case "SCREAM":
					parsed["scream"] = true;
					break;
				case "SCREAM2":
					parsed["scream2"] = true;
					break;
				case "SHAKE":
					parsed["shake"] = true;
					break;
				case "HANDING":
					parsed["handing"] = true;
					break;
				case "SHOW_WALLNUT":
					parsed["wallnut"] = true;
					parsed["handing"] = true;
					break;
				case "NO_SOUND":
					parsed["no_sound"] = true;
					break;
				case "NO_CLICK":
					parsed["no_click"] = true;
					break;
				case "SHORT_SOUND":
					parsed["short_sound"] = true;
					break;
				default:
					if (MOUTH_TEXTURES.ContainsKey(tag))
					{
						parsed["mouth"] = tag;
					}
					break;
			}
		}
		return parsed;
	}

	/// <summary>
	/// 原版 `{PLAYER_NAME}` 的取值：当前用户名；没有用户档案时用「玩家」
	/// </summary>
	public string _player_name()
	{
		var profile = UserManager.Instance.get_current_profile();
		return profile != null ? profile.name : PLACEHOLDER_PLAYER_NAME;
	}

	/// <summary>
	/// 按原版口径挑说话动作：带手持 → `anim_talk_handing` 循环；`{SHAKE}` → `anim_crazy`；
	/// `{SCREAM}` → smalltalk、`{SCREAM2}` → mediumtalk；其余按字数档 —— 都「播一次停在末帧」
	/// </summary>
	public void _play_talk()
	{
		if (_animator == null)
		{
			return;
		}
		var speed = RATE_TALK / REANIM_FPS;
		// 原版 `CrazyDaveTalkMessage()` 开头就 `SetImageOverride("Dave_mouths", nullptr)`
		_set_mouth_override(false);
		if (_line.ContainsKey("handing") && (bool)_line["handing"])
		{
			// 原版手持说话是 `REANIM_LOOP`：这里播一圈（`loop = false`），
			// 播完由 `_on_anim_finished()` 换 `anim_idle_handing`
			_animator.play(ANIM_TALK_HANDING, false, speed, 0.0f, TALK_BLEND_SECONDS);
			return;
		}
		if (_line.ContainsKey("shake") && (bool)_line["shake"])
		{
			_animator.play(ANIM_CRAZY, false, speed, 0.0f, TALK_BLEND_SECONDS);
			return;
		}
		if (_line.ContainsKey("scream") && (bool)_line["scream"])
		{
			_animator.play(ANIM_SMALLTALK, false, speed, 0.0f, TALK_BLEND_SECONDS);
			return;
		}
		if (_line.ContainsKey("scream2") && (bool)_line["scream2"])
		{
			_animator.play(ANIM_MEDIUMTALK, false, speed, 0.0f, TALK_BLEND_SECONDS);
			return;
		}
		var count = _line.ContainsKey("count") ? _line["count"].AsInt32() : 0;
		if (count < TALK_MEDIUM_CHARS)
		{
			_animator.play(ANIM_SMALLTALK, false, speed, 0.0f, TALK_BLEND_SECONDS);
		}
		else if (count < TALK_LONG_CHARS)
		{
			_animator.play(ANIM_MEDIUMTALK, false, speed, 0.0f, TALK_BLEND_SECONDS);
		}
		else
		{
			_animator.play(ANIM_BLAHBLAH, false, speed, 0.0f, TALK_BLEND_SECONDS);
		}
	}

	/// <summary>
	/// 音效照原版 `CrazyDaveTalkMessage()` 的分支：`{SHOW_WALLNUT}` → scream2，
	/// `{HANDING}` 里 `{SHORT_SOUND}` / `{SCREAM}` / 默认 long，`{SHAKE}` → crazy，
	/// 其余按字数档在 short / long / extralong 三套里随机挑一条（原版 foley 各带 3 个变体）
	/// </summary>
	public void _play_voice()
	{
		if (_line.ContainsKey("no_sound") && (bool)_line["no_sound"])
		{
			return;
		}
		AudioStream stream = null;
		if (_line.ContainsKey("wallnut") && (bool)_line["wallnut"])
		{
			stream = AssetRegistry.get_audio("res://pak/sounds/crazydavescream2.ogg");
		}
		else if (_line.ContainsKey("handing") && (bool)_line["handing"])
		{
			if (_line.ContainsKey("short_sound") && (bool)_line["short_sound"])
			{
				stream = AssetRegistry.get_audio($"res://pak/sounds/crazydaveshort{GD.RandRange(1, 3)}.ogg");
			}
			else if (_line.ContainsKey("scream") && (bool)_line["scream"])
			{
				stream = AssetRegistry.get_audio("res://pak/sounds/crazydavescream.ogg");
			}
			else
			{
				stream = AssetRegistry.get_audio($"res://pak/sounds/crazydavelong{GD.RandRange(1, 3)}.ogg");
			}
		}
		else if (_line.ContainsKey("shake") && (bool)_line["shake"])
		{
			stream = AssetRegistry.get_audio("res://pak/sounds/crazydavecrazy.ogg");
		}
		else if (_line.ContainsKey("scream") && (bool)_line["scream"])
		{
			stream = AssetRegistry.get_audio("res://pak/sounds/crazydavescream.ogg");
		}
		else if (_line.ContainsKey("scream2") && (bool)_line["scream2"])
		{
			stream = AssetRegistry.get_audio("res://pak/sounds/crazydavescream2.ogg");
		}
		else
		{
			var count = _line.ContainsKey("count") ? _line["count"].AsInt32() : 0;
			var folder = count < TALK_MEDIUM_CHARS
				? "short"
				: (count < TALK_LONG_CHARS ? "long" : "extralong");
			stream = AssetRegistry.get_audio($"res://pak/sounds/crazydave{folder}{GD.RandRange(1, 3)}.ogg");
		}
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// `{SHAKE}`：原版 `DrawCrazyDave()` 每帧把文字框 `+= rand() % 2`（1 像素抖动），气泡底图不动。
	/// 换句时 `_show_line()` 已经把位移归零。
	/// </summary>
	public override void _Process(double delta)
	{
		if (_label == null || !_shake_line || _bubble == null || !_bubble.Visible)
		{
			return;
		}
		_label.Position = TEXT_RECT.Position + new Vector2(GD.RandRange(0, 1), GD.RandRange(0, 1));
	}

	/// <summary>
	/// 举起坚果（原版 `{SHOW_WALLNUT}` 分支：`anim_talk_handing` + 手部轨道挂坚果，缩放 1.2）
	/// </summary>
	public void _show_wallnut()
	{
		if (_wallnut != null)
		{
			return;
		}
		_wallnut = new ReanimAnimator { Name = "HeldWallnut" };
		AddChild(_wallnut);
		if (!_wallnut.setup_scene(WALLNUT_SCENE, "Wallnut"))
		{
			_wallnut.QueueFree();
			_wallnut = null;
			return;
		}
		_wallnut.Position = WALLNUT_POSITION;
		_wallnut.Scale = Vector2.One * WALLNUT_SCALE;
		// 原版举着坚果时坚果 `anim_idle` 走 12 fps
		if (!_wallnut.play(WALLNUT_ANIM, true, RATE_TALK / REANIM_FPS))
		{
			_wallnut.QueueFree();
			_wallnut = null;
		}
	}

	public void _hide_wallnut()
	{
		if (_wallnut == null)
		{
			return;
		}
		_wallnut.QueueFree();
		_wallnut = null;
	}

	public void _on_press_gui_input(InputEvent @event)
	{
		var mouse = @event as InputEventMouseButton;
		if (mouse == null || !mouse.Pressed || mouse.ButtonIndex != MouseButton.Left)
		{
			return;
		}
		_advance();
		_press_panel.AcceptEvent();
	}

	public override void _Input(InputEvent @event)
	{
		if (!_started)
		{
			return;
		}
		var key = @event as InputEventKey;
		if (key == null || !key.Pressed || key.Echo)
		{
			return;
		}
		if (key.Keycode == Key.Space || key.Keycode == Key.Enter || key.Keycode == Key.KpEnter)
		{
			// 停在 `hold` 那句（宿主弹框）时不要把回车 / 空格吃掉，否则框上的
			// 「回车 = 是」收不到按键
			if (!_waiting_press)
			{
				return;
			}
			_advance();
			GetViewport().SetInputAsHandled();
		}
	}

	public void _advance()
	{
		if (!_waiting_press)
		{
			return;
		}
		_waiting_press = false;
		_show_line(_index + 1);
	}

	public void _finish_dialog()
	{
		if (_leaving)
		{
			return;
		}
		_leaving = true;
		_waiting_press = false;
		_hold_index = -1;
		_hide_wallnut();
		if (_bubble != null)
		{
			_bubble.Hide();
		}
		if (_press_panel != null)
		{
			_press_panel.Hide();
		}
		// 离场：原版 `CrazyDaveLeave()`：`PlayReanim("anim_leave", PLAY_ONCE_AND_HOLD, 20, 24.0)`
		// + `SetImageOverride("Dave_mouths", nullptr)`
		_set_mouth_override(false);
		_mouth_texture = null;
		if (_animator == null || !_animator.play(ANIM_LEAVE, false, RATE_LEAVE / REANIM_FPS, 0.0f, IDLE_BLEND_SECONDS))
		{
			EmitSignal(SignalName.finished);
			QueueFree();
		}
	}

	/// <summary>
	/// 戴夫的角色播放器：手动推进 + 每帧游标之后的眨眼 / 眼睑覆盖
	///
	/// 为什么手动推进：待机 / 说话动画每帧都会写 `Dave_eye.visible` / `Dave_blink.visible`，
	/// 眨眼要在这些写入之后覆盖，否则会闪一帧。
	/// </summary>
	public partial class DaveAnimator : ReanimAnimator
	{
		/// <summary>
		/// 原版 `anim_blink` 的贴图帧（时间已按 24 fps 烘进 `.tres`）
		/// </summary>
		public GodotArray blink_textures = new GodotArray {  };

		/// <summary>
		/// `Dave_blink:visible` 的关键帧
		/// </summary>
		public GodotArray blink_visible = new GodotArray {  };

		/// <summary>
		/// `Dave_blink` 这段动画的时长（烘进 `.tres` 的秒数）与播放倍速
		/// </summary>
		public float blink_length = 0.0f;

		public float blink_speed = 1.0f;

		/// <summary>
		/// 距离下一次眨眼还剩几秒；`blink_time &lt; 0` 表示没在眨
		/// </summary>
		public float blink_wait = 0.0f;

		public float blink_time = -1.0f;

		/// <summary>
		/// 出场 / 离场期间不眨眼（原版只在 IDLING / TALKING 状态数眨眼计时）
		/// </summary>
		public bool sleeping = true;

		/// <summary>
		/// 眼睑相对 `Dave_head` 的固定偏移（原版眨眼 reanim 是挂在 `Dave_head` 上的）
		/// </summary>
		public Vector2 blink_offset = Vector2.Zero;

		private Sprite2D _head = null;

		private Sprite2D _blink = null;

		/// <summary>
		/// `Dave_mouths` 与 `Dave_eye`（原版 `SetImageOverride("Dave_mouths", ...)` /
		/// `AssignRenderGroupToTrack("Dave_eye", RENDER_GROUP_HIDDEN)` 那两层）
		/// </summary>
		private Sprite2D _mouths = null;

		private Sprite2D _eye = null;

		/// <summary>
		/// 上一帧有没有把 `Dave_eye` 藏起来（恢复时只写一次，见 `_set_eye_hidden()`）
		/// </summary>
		private bool _eye_hidden = false;

		/// <summary>
		/// 原版 `SetImageOverride("Dave_mouths", ...)` 的当前值：非空就每帧压在动画写的贴图之上
		/// （只有 idle / idle_handing 状态由 `BattleCrazyDave` 挂上，说话 / 离场时为 null）
		/// </summary>
		public Texture2D mouth_texture = null;

		/// <summary>
		/// 取出眨眼动画的贴图 / 可见性 / 眼睑坐标关键帧，并让眼睑节点压到 `Dave_head` 之上
		///
		/// 原版 `anim_blink` 只动 `dave_blink` 一条轨道（盖住头贴图里那只眼），挂在 `Dave_head`
		/// 上跟着头动；R2GA 把坐标烘成绝对值，这里减去同一姿势的 `Dave_head` 位置，还原成偏移。
		/// </summary>
		public void setup_blink(float speed, float first_wait)
		{
			blink_speed = speed;
			blink_wait = first_wait;
			_head = get_sprite("Dave_head");
			_blink = get_sprite("Dave_blink");
			_mouths = get_sprite("Dave_mouths");
			_eye = get_sprite("Dave_eye");
			if (_head == null || _blink == null)
			{
				Log.Warn("BattleCrazyDave：角色里没有头 / 眼睑节点，跳过眨眼");
				return;
			}
			// 场景是扁平结构（Sprite2D 都挂在根下），眼睑要排在头之后才画得上去
			var body = _blink.GetParent();
			if (body != null)
			{
				body.MoveChild(_blink, _head.GetIndex() + 1);
			}
			_blink.Visible = false;

			var anim = get_animation("CrazyDave_blink");
			if (anim == null)
			{
				Log.Warn("BattleCrazyDave：角色里没有 CrazyDave_blink 动作，跳过眨眼");
				return;
			}
			blink_length = (float)anim.Length;
			var blink_pos = Vector2.Zero;
			var head_pos = Vector2.Zero;
			for (var i = 0; i < anim.GetTrackCount(); i++)
			{
				var path = anim.TrackGetPath(i).ToString();
				if (path == "Dave_blink:texture")
				{
					for (var k = 0; k < anim.TrackGetKeyCount(i); k++)
					{
						blink_textures.Add(new GodotDictionary
						{
							{ "time", anim.TrackGetKeyTime(i, k) },
							{ "texture", anim.TrackGetKeyValue(i, k) },
						});
					}
				}
				else if (path == "Dave_blink:visible")
				{
					for (var k = 0; k < anim.TrackGetKeyCount(i); k++)
					{
						blink_visible.Add(new GodotDictionary
						{
							{ "time", anim.TrackGetKeyTime(i, k) },
							{ "visible", anim.TrackGetKeyValue(i, k).AsBool() },
						});
					}
				}
				else if (path == "Dave_blink:position")
				{
					blink_pos = anim.TrackGetKeyValue(i, anim.TrackGetKeyCount(i) - 1).AsVector2();
				}
				else if (path == "Dave_head:position")
				{
					head_pos = anim.TrackGetKeyValue(i, anim.TrackGetKeyCount(i) - 1).AsVector2();
				}
			}
			blink_offset = blink_pos - head_pos;
		}

		public override void _Process(double delta)
		{
			base._Process(delta);
			_apply_mouth_texture();
			_tick_blink((float)delta);
		}

		/// <summary>
		/// 原版 `SetImageOverride("Dave_mouths", ...)`：idle / idle_handing 每帧都会自己写一次嘴型贴图，
		/// 覆盖必须压在 `base._Process()`（推进 + 遮罩 + `_after_advance()`）之后
		/// </summary>
		public void _apply_mouth_texture()
		{
			if (mouth_texture == null || _mouths == null || !IsInstanceValid(_mouths))
			{
				return;
			}
			_mouths.Texture = mouth_texture;
		}

		/// <summary>
		/// 原版 `AssignRenderGroupToTrack("Dave_eye", RENDER_GROUP_HIDDEN)`：眨眼时把白眼球那一层藏掉，
		/// 只留眼睑贴图；不藏的话闭眼那两帧会看到眼白从眼睑底下透出来。
		///
		/// 藏的时候**每帧都要写**（动画每帧都会把 `Dave_eye:visible` 写回来）；
		/// 恢复只在「上一帧是藏着的」时写一次，别每帧强推，免得盖掉动画自己的可见性。
		/// </summary>
		public void _set_eye_hidden(bool hidden)
		{
			if (_eye == null || !IsInstanceValid(_eye))
			{
				return;
			}
			if (hidden)
			{
				_eye.Visible = false;
				_eye_hidden = true;
				return;
			}
			if (!_eye_hidden)
			{
				return;
			}
			_eye.Visible = true;
			_eye_hidden = false;
		}

		public void _tick_blink(float delta)
		{
			if (_blink == null || _head == null || blink_length <= 0.0f)
			{
				return;
			}
			if (sleeping)
			{
				if (_blink.Visible)
				{
					_blink.Visible = false;
				}
				_set_eye_hidden(false);
				return;
			}
			if (blink_time >= 0.0f)
			{
				blink_time += delta * blink_speed;
				if (blink_time >= blink_length)
				{
					blink_time = -1.0f;
					blink_wait = (float)GD.RandRange(BLINK_MIN_SECONDS, BLINK_MAX_SECONDS);
					_blink.Visible = false;
					_set_eye_hidden(false);
					return;
				}
				_apply_blink_frame(blink_time);
				return;
			}
			blink_wait -= delta;
			if (blink_wait <= 0.0f)
			{
				blink_time = 0.0f;
				_apply_blink_frame(0.0f);
			}
		}

		/// <summary>
		/// 眼睑跟着头走：位置 = 头当前位置 + 原版偏移，缩放 / 旋转也跟头
		/// </summary>
		public void _apply_blink_frame(float time)
		{
			Texture2D texture = null;
			foreach (var entry in blink_textures)
			{
				var dict = entry.AsGodotDictionary();
				if (dict["time"].AsSingle() <= time)
				{
					texture = dict["texture"].As<Texture2D>();
				}
			}
			var shown = false;
			foreach (var entry in blink_visible)
			{
				var dict = entry.AsGodotDictionary();
				if (dict["time"].AsSingle() <= time)
				{
					shown = dict["visible"].AsBool();
				}
			}
			if (texture == null)
			{
				shown = false;
			}
			_blink.Texture = texture;
			_blink.Position = _head.Position + blink_offset;
			_blink.Rotation = _head.Rotation;
			_blink.Scale = _head.Scale;
			_blink.Skew = _head.Skew;
			_blink.SelfModulate = _head.SelfModulate;
			_blink.Visible = shown;
			_set_eye_hidden(shown);
		}
	}
}
