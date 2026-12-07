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
///   · 说话动作按「花括号之外的字符数」选：&lt; 23 smalltalk / &lt; 52 mediumtalk / 其余 blahblah，
///     且**播一次就停在末帧**（原版 `REANIM_PLAY_ONCE_AND_HOLD`），不是循环；
///   · 说话 / 待机时随机眨眼（原版 400~800 tick ≈ 4~8 秒一次，`anim_blink` 15 fps）；
///   · 台词里的 `{...}` 是控制词（`{SCREAM}` / `{SHOW_WALLNUT}` / `{MOUTH_*}` …）：
///     显示时整段丢掉（原版 `TodDrawStringWrapped` 跳过花括号），这里按词换动作 / 音效；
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
	/// 原版 `{SHOW_WALLNUT}` 举在手里的坚果：`AttachReanim(手部轨道, REANIM_WALLNUT, 100, 393)`，缩放 1.2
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
	/// 原版眨眼：`mCrazyDaveBlinkCounter = RandRangeInt(400, 800)` tick（100 tick/秒）
	/// </summary>
	public const float BLINK_MIN_SECONDS = 4.0f;

	public const float BLINK_MAX_SECONDS = 8.0f;

	// 待核对：_animator 的类型拿不准，暂用 Variant
	private Variant _animator;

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

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:128");
	}

	/// <summary>
	/// 开始播一段台词；调用前必须已经 `add_child()`（节点已进树、`_ready` 已跑过）
	/// </summary>
	public void start(GodotArray lines)
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:136");
	}

	public void _begin()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:145");
	}

	public void _build_press_panel()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:159");
	}

	public void _build_animator()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:173");
	}

	public void _build_bubble()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:187");
	}

	public void _on_anim_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:242");
	}

	/// <summary>
	/// 待机：原版 `PlayReanim("anim_idle", REANIM_LOOP, 20, 12.0)`（12 / 24 = 0.5 倍速）
	/// </summary>
	public void _play_idle()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:257");
	}

	public void _show_line(int index)
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:261");
	}

	/// <summary>
	/// 宿主处理完 `hold` 那一句后调用：把 [param extra_lines] 插到当前句之后，接着往下念。
	/// 决定「同意 / 拒绝」的分支台词由宿主拼好传进来，本类不关心语义。
	/// </summary>
	public void resume_after_hold(GodotArray extra_lines = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:302");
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
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:319");
	}

	/// <summary>
	/// 原版 `{PLAYER_NAME}` 的取值：当前用户名；没有用户档案时用「玩家」
	/// </summary>
	public string _player_name()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:374");
	}

	/// <summary>
	/// 按原版口径挑说话动作：带手持 → `anim_talk_handing` 循环；`{SHAKE}` → `anim_crazy`；
	/// `{SCREAM}` → smalltalk、`{SCREAM2}` → mediumtalk；其余按字数档 —— 都「播一次停在末帧」
	/// </summary>
	public void _play_talk()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:381");
	}

	/// <summary>
	/// 音效照原版 `CrazyDaveTalkMessage()` 的分支：`{SHOW_WALLNUT}` → scream2，
	/// `{HANDING}` 里 `{SHORT_SOUND}` / `{SCREAM}` / 默认 long，`{SHAKE}` → crazy，
	/// 其余按字数档在 short / long / extralong 三套里随机挑一条（原版 foley 各带 3 个变体）
	/// </summary>
	public void _play_voice()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:409");
	}

	/// <summary>
	/// 说话播完才贴表情：原版 idle 时按 `{MOUTH_*}` 给 `Dave_mouths` 设置覆盖图
	/// </summary>
	public void _apply_mouth_override()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:438");
	}

	/// <summary>
	/// 举起坚果（原版 `{SHOW_WALLNUT}` 分支：`anim_talk_handing` + 手部轨道挂坚果，缩放 1.2）
	/// </summary>
	public void _show_wallnut()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:447");
	}

	public void _hide_wallnut()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:465");
	}

	public void _on_press_gui_input(InputEvent @event)
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:472");
	}

	public override void _Input(InputEvent @event)
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:480");
	}

	public void _advance()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:495");
	}

	public void _finish_dialog()
	{
		throw new NotImplementedException("TODO 移植 src/battle/dave/battle_crazy_dave.gd:502");
	}
}
