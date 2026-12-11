using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 战斗调试显示：植物 / 僵尸的**碰撞箱**与**血量条**（设置页「调试显示」四项开关，默认全关）。
///
/// 目的：对代码时看得见判定范围与血量，不靠猜。**只读**场上实体 —— 不改位置、不改血量、
/// 不碰任何战斗状态（与 `OperationHintOverlay` 同一个口径）。
///
/// 挂在 `BattleMap.get_lawn()`（实体父节点）上，坐标与实体同一套 800x600 棋盘坐标；
/// `z_index` 抬到 [constant Z_INDEX] 压在所有行之上（实体按 `lane * 50 + 偏移` 排到 295 以内）。
///
/// 画什么：
///   · 碰撞箱：白色 1px 方框。植物框 = `Plant.get_collision_rect()`（吃 / 撑杆跳判定用的
///     80x80），僵尸框 = `Zombie.get_zombie_rect()`（子弹 / 推车 / 攻击框判定的那一份）；
///   · 血量：两段橙色半透明横向胶囊**叠在同一个位置**（都在碰撞箱正中，y 完全一样），
///     长度 = 框宽 × [constant BAR_WIDTH_RATIO]（比框短一截）—— 下面那段整条 = 血量上限，
///     上面那段从左边起、长度按比例 = 当前血量，后画所以压在下面那段之上（透明度也拉开，
///     免得串色看成一条）；
///   · 血量数字：只写**当前血量**（不带上限），字号偏大、加粗、带黑描边，**压在胶囊之上**
///     （后画 = z 序在上），与胶囊同一竖直中线，水平与框同中线。
///
/// 每帧读一次 `GameplaySettings`：四个开关全关时连 `_process` 的重画都不做（`visible = false`）。
///
/// 移植自 `src/battle/debug/entity_debug_overlay.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class EntityDebugOverlay : Node2D
{
	/// <summary>
	/// 压在所有实体之上的层级（实体最高 = 5 行 * 50 + 45）
	/// </summary>
	public const int Z_INDEX = RenderLayers.WORLD_DEBUG;

	/// <summary>
	/// 碰撞箱：白线 1px
	/// </summary>
	public static readonly Color BOX_COLOR = new Color(1.0f, 1.0f, 1.0f, 1.0f);

	public const float BOX_WIDTH = 1.0f;

	/// <summary>
	/// 血量条（棋盘 800x600 口径）：条高 / 长度占框宽的比例 / 算完再收的长度
	/// </summary>
	public const float BAR_HEIGHT = 14.0f;

	public const float BAR_WIDTH_RATIO = 0.7f;

	/// <summary>
	/// 窄框（僵尸 42 宽）别缩得太短，数字压不住条
	/// </summary>
	public const float BAR_MIN_WIDTH = 40.0f;

	public const float BAR_SHORTEN = 6.0f;

	/// <summary>
	/// 橙色半透明：上限（底下一段）调淡当底，当前（上面一段）调实 —— 两段都是半透明，
	/// 颜色太接近时叠在一起会「串色」看成一条；拉开透明度差，第二段压在第一段上才看得出来
	/// </summary>
	public static readonly Color BAR_TRACK_COLOR = new Color(1.0f, 0.55f, 0.12f, 0.3f);

	public static readonly Color BAR_FILL_COLOR = new Color(1.0f, 0.55f, 0.12f, 0.92f);

	/// <summary>
	/// 血量数字：白色加粗，压在两段胶囊上（只写当前血量，不带上限）
	/// </summary>
	public static readonly Color TEXT_COLOR = new Color(1.0f, 1.0f, 1.0f, 1.0f);

	public static readonly Color TEXT_OUTLINE_COLOR = new Color(0.0f, 0.0f, 0.0f, 0.7f);

	public const int TEXT_OUTLINE_SIZE = 3;

	public const int TEXT_SIZE = 16;

	/// <summary>
	/// 加粗量（`FontVariation.variation_embolden`，0 = 原字形）
	/// </summary>
	public const float TEXT_EMBOLDEN = 0.9f;

	/// <summary>
	/// 本场战斗的管理器（场上植物 / 僵尸都问它要）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 血量文字用的字体（`UiStyle` 那一份加粗；取不到退回引擎兜底字体）
	/// </summary>
	private FontVariation _text_font = null;

	/// <summary>
	/// 装配：接上管理器；失败返回 false（已打日志）
	/// </summary>
	public bool setup(BattleManager manager)
	{
		if (manager == null)
		{
			Log.Error("调试显示：管理器为空，碰撞箱 / 血量不可用");
			return false;
		}
		_manager = manager;
		ZIndex = Z_INDEX;
		// 空场时不跑重画；开关打开后自己会恢复
		Visible = false;
		SetProcess(true);
		return true;
	}

	public override void _Process(double _delta)
	{
		var any = GameplaySettings.Instance.is_any_debug_show();
		if (Visible != any)
		{
			Visible = any;
		}
		if (any)
		{
			QueueRedraw();
		}
	}

	public override void _Draw()
	{
		if (_manager == null)
		{
			return;
		}
		var plant_box = GameplaySettings.Instance.is_show_plant_box();
		var plant_health = GameplaySettings.Instance.is_show_plant_health();
		if (plant_box || plant_health)
		{
			foreach (var plant in _manager.get_plants())
			{
				if (!IsInstanceValid(plant) || !plant.is_alive() || plant.health == null)
				{
					continue;
				}
				_draw_entity(plant.get_collision_rect(), plant, plant_box, plant_health);
			}
		}
		var zombie_box = GameplaySettings.Instance.is_show_zombie_box();
		var zombie_health = GameplaySettings.Instance.is_show_zombie_health();
		if (zombie_box || zombie_health)
		{
			foreach (var zombie in _manager.get_zombies())
			{
				if (!IsInstanceValid(zombie) || !zombie.is_alive() || zombie.health == null)
				{
					continue;
				}
				_draw_entity(zombie.get_zombie_rect(), zombie, zombie_box, zombie_health);
			}
		}
	}

	/// <summary>
	/// 一个实体：框 + 条（各自按开关画，互不依赖）
	/// </summary>
	public void _draw_entity(Rect2 rect, Entity entity, bool draw_box, bool draw_health)
	{
		if (draw_box)
		{
			DrawRect(rect, BOX_COLOR, false, BOX_WIDTH);
		}
		if (draw_health)
		{
			_draw_health_bars(rect, entity.get_health(), entity.get_max_health());
		}
	}

	/// <summary>
	/// 两段胶囊 + 加粗白字：两段同一位置（都在框中心），长度 = 框宽 × [constant BAR_WIDTH_RATIO]
	///
	/// 竖向排法：两段 y 完全一样（都以框中心为中线），先画上限、再画当前把它盖住；
	/// 数字最后画（= z 序压在胶囊之上），与胶囊同一竖直中线、水平按框宽居中。
	/// </summary>
	public void _draw_health_bars(Rect2 rect, int current, int maximum)
	{
		var width = Mathf.Max(rect.Size.X * BAR_WIDTH_RATIO, BAR_MIN_WIDTH) - BAR_SHORTEN;
		var left = rect.Position.X + (rect.Size.X - width) * 0.5f;
		// 两段共用一条带子：顶边 = 框中心往上半个条高
		var bar_top = rect.GetCenter().Y - BAR_HEIGHT * 0.5f;
		// 上限：整条（底）
		_draw_capsule(new Rect2(left, bar_top, width, BAR_HEIGHT), BAR_TRACK_COLOR);
		// 当前：同一位置，从左边起长（至少留一个圆头的宽度，短血也看得见），后画压在上限之上
		var ratio = 0.0f;
		if (maximum > 0)
		{
			ratio = Mathf.Clamp((float)current / (float)maximum, 0.0f, 1.0f);
		}
		if (ratio > 0.0f)
		{
			_draw_capsule(new Rect2(left, bar_top, Mathf.Max(width * ratio, BAR_HEIGHT), BAR_HEIGHT),
				BAR_FILL_COLOR);
		}
		// 数字：压在胶囊之上（后画），竖直居中于胶囊（先描黑边再压白字）
		var font = _get_text_font();
		if (font == null)
		{
			return;
		}
		var text = current.ToString();
		var baseline = bar_top + BAR_HEIGHT * 0.5f
			+ (font.GetAscent(TEXT_SIZE) - font.GetDescent(TEXT_SIZE)) * 0.5f;
		var text_pos = new Vector2(left, baseline);
		DrawStringOutline(font, text_pos, text, HorizontalAlignment.Center, width,
			TEXT_SIZE, TEXT_OUTLINE_SIZE, TEXT_OUTLINE_COLOR);
		DrawString(font, text_pos, text, HorizontalAlignment.Center, width, TEXT_SIZE, TEXT_COLOR);
	}

	/// <summary>
	/// 横向胶囊：中间一段矩形 + 左右两个圆头（比圆角矩形更像胶囊，宽度不足时退化成圆点）
	/// </summary>
	public void _draw_capsule(Rect2 rect, Color color)
	{
		var radius = Mathf.Min(rect.Size.Y * 0.5f, rect.Size.X * 0.5f);
		if (rect.Size.X <= rect.Size.Y)
		{
			DrawCircle(rect.GetCenter(), radius, color, true, -1.0f, true);
			return;
		}
		DrawRect(new Rect2(rect.Position.X + radius, rect.Position.Y,
			rect.Size.X - radius * 2.0f, rect.Size.Y), color);
		DrawCircle(new Vector2(rect.Position.X + radius, rect.Position.Y + radius), radius,
			color, true, -1.0f, true);
		DrawCircle(new Vector2(rect.End.X - radius, rect.Position.Y + radius), radius,
			color, true, -1.0f, true);
	}

	/// <summary>
	/// 加粗字体：`UiStyle` 的基础字体套一层 `FontVariation`（只建一次，之后每帧复用）
	/// </summary>
	public FontVariation _get_text_font()
	{
		if (_text_font == null)
		{
			var base_font = UiStyle.font();
			if (base_font == null)
			{
				base_font = ThemeDB.FallbackFont;
			}
			_text_font = new FontVariation
			{
				BaseFont = base_font,
				VariationEmbolden = TEXT_EMBOLDEN,
			};
		}
		return _text_font;
	}
}
