using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 进关的「{用户名}的房子」白字（原版 `MessageWidget` 的 `MESSAGE_STYLE_HOUSE_NAME` 档）。
///
/// 出现时机与文案照 `../stabledecompile-master/Lawn/CutScene.cpp` 的 `CutScene::StartLevelIntro()`：
/// 过场一开始就 `DisplayAdvice(名字 + 房子/后院/屋顶, HOUSE_NAME)`，名字是当前用户（`{PLAYER}`）。
/// 文案与场地后缀由宿主拼好传进来，本类只管「摆在哪、长什么样、怎么淡出」。
///
/// 落点照 `MessageWidget::Draw()` 的 HOUSE_NAME 分支（`GetFont()` / `Draw()`）：
///   · `aPosX = BOARD_WIDTH / 2`、`aPosY = 550`；
///     绘制矩形 `aRect = (aPosX - mBoard-&gt;mX - BOARD_WIDTH/2, aPosY - ascent, BOARD_WIDTH, BOARD_HEIGHT)`。
///     原版 `Board` 这个控件是按 `mBoard-&gt;mX` 平移画的，这个 `-mBoard-&gt;mX` 正好把平移抵掉 →
///     文字钉在**屏幕**上（原版屏幕宽就是 800，等于整屏水平居中），镜头右移看僵尸时字不动。
///     所以本类挂在 `UILayer`（CanvasLayer 10，屏幕坐标），**不要**挂世界层。
///   · `TodDrawStringWrapped` 的基线 = 框顶 + `ascent - ascentPadding`，框顶又是 `aPosY - ascent`，
///     所以基线 = `550 - ascentPadding`；`HouseofTerror28.txt` 里 `LayerSetAscentPadding = 3` → **547**。
///   · 字体 `FONT_HOUSEOFTERROR28`：`pak/data/HouseofTerror28.png` 是白色字芯 + 约 3px 黑描边、
///     黑边在右下再多出约 (2,3)（`&lt;A&gt;` 字模实测：上 3 / 下 6 / 左 3 / 右 5）。位图字本工程没接
///     （转换口径见 `docs/模块/关卡1-1.md`），这里用 `方正少儿_GBK` 28 号 + 3px 黑描边 +
///     偏移 (2,3) 的黑色副本复刻同一观感（`Shadow` 节点先画、`Text` 压在上面）。
///     `Shadow` 自己也带 3px 黑描边：不加的话副本整块落在 `Text` 的描边范围内（2,3 &lt; 3），
///     等于没画，下 / 右就只剩 3px 而不是字模实测的 6 / 5。
///
/// 时长：原版 `mDuration = 250` tick（100 tick = 1 秒 → 2.5 秒），
/// 显示期 `aColor.mAlpha = ClampInt(mDuration * 15, 0, 255)` → 只剩最后 17 tick（0.17 秒）在淡出。
///
/// 移植自 `src/battle/hud/house_name_notice.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class HouseNameNotice : Control
{
	/// <summary>
	/// 文字基线（原版 `aPosY = 550` 再减 `ascentPadding = 3`，见 `HouseofTerror28.txt`）
	/// </summary>
	public const float BASELINE_Y = 547.0f;

	/// <summary>
	/// 第二行（生存模式「N面旗帜完成」）的基线：原版 `aPosY + 26` = 576
	/// </summary>
	public const float SUB_BASELINE_Y = 576.0f;

	/// <summary>
	/// 黑色副本相对白字的偏移（原版字模的黑边在右下更厚）
	/// </summary>
	public static readonly Vector2 SHADOW_OFFSET = new Vector2(2.0f, 3.0f);

	/// <summary>
	/// 显示总时长（原版 `SetLabel()` 的 `mDuration = 250` tick）
	/// </summary>
	public const float SHOW_SECONDS = 2.5f;

	/// <summary>
	/// 末尾淡出时长（原版 `mDuration * 15` 从 255 降到 0 的那 17 tick）
	/// </summary>
	public const float FADE_SECONDS = 0.17f;

	/// <summary>
	/// 层级：在阳光（世界层 `Sun.Z_INDEX` = 4002）与卡槽栏（`HudLayer` -1）之上，
	/// 在跟手光标（`HandSystem` 4092）与全屏面板（`Overlay` 4096）之下
	/// （原版 `DrawUITop()` 里先 `mAdvice-&gt;Draw()`，再画 `mCursorObject`）
	/// </summary>
	public const int Z_INDEX = 4091;

	private Label _text_label = null;

	private Label _shadow_label = null;

	private Label _sub_label = null;

	private Tween _tween = null;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/house_name_notice.gd:49");
	}

	/// <summary>
	/// 子 Label 惰性取（宿主可能在 `_ready` 之前就调 `show_house_name()`，那时 `@onready` 还是 null）
	/// </summary>
	public void _ensure_labels()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/house_name_notice.gd:60");
	}

	/// <summary>
	/// 按字体度量把一行字摆到原版基线上（Label 没有基线对齐，只能从框顶反推）
	/// </summary>
	public void _layout()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/house_name_notice.gd:70");
	}

	/// <summary>
	/// 显示一句房屋名（空串 = 不显示）；[param sub_text] 是第二行的生存旗数，留空就不画
	/// </summary>
	public void show_house_name(string text, string sub_text = "")
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/house_name_notice.gd:105");
	}

	public override void _ExitTree()
	{
		throw new NotImplementedException("TODO 移植 src/battle/hud/house_name_notice.gd:128");
	}
}
