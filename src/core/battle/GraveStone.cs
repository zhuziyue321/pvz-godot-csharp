using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 夜晚关的墓碑（原版 `GridItemType::GRIDITEM_GRAVESTONE`，`Lawn/GridItem.cpp`）。
///
/// 一棵墓碑只管两件事：**画自己**（从土里升起来 / 被咬咬碑啃掉）与**占住这一格**
/// （`BattleManager` 拿它挡种植）。「最后一波之后从墓碑里爬僵尸」也归管理器调度，
/// 本类只回答 `is_risen()`。
///
/// 贴图：`assets/image/battle/tombstones.png`（5 列 × 4 行，每格 86×91，RGBA）画墓碑，
/// `pak/images/Tombstone_mounds.png`（同尺寸）画土包，两层的 `look` 一致。
/// pak 里墓碑是 `Tombstones.jpg`（彩图，黑底）+ `Tombstones_.png`（灰度蒙版）两张，
/// `_` 结尾的蒙版不能直接当贴图画（那是一整块白色剪影），所以离线烘进 alpha 存到 assets。
/// 原版 `DrawGraveStone()` 的落点 = 格子左上 + (-4, -9)，底边压在格子底边上方 9 px：
///   · `look` 决定用第几列 / 第几行（原版 `mGridCelLook` / `mGridCelRow`）：
///     顶行（`lane == 0`）固定第 1 行，特殊墓碑（`GRIDITEM_STATE_GRAVESTONE_SPECIAL`）取第 0 行，
///     其余取第 2~3 行；每关会随机挑一座变特殊（原版 `Board::PickSpecialGraveStone()`）；
///   · 升起时只露上半段（原版 `TodAnimateCurve(0, 100, counter, 1000, 0, EASE_IN_OUT)`
///     折出来的可见高度），高度到 91 就是完全立起来。
///
/// 与原版的差异：
///   · 原版用 `mGridItemCounter` 从 -Rand(50) 涨到 100（0.5~1.5 秒）驱动升起；
///     这里等价成「随机 0~0.5 秒延迟 + 1 秒缓入缓出」，可见高度曲线相同；
///   · 被咬掉时原版只是 `mDead` + 淡出；这里同样淡出 0.5 秒再 `queue_free()`。
///
/// 移植自 `src/core/battle/grave_stone.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class GraveStone : Node2D
{
	/// <summary>
	/// 升起完成时发一次（管理器据此放「最后一波之后的墓碑僵尸」）
	/// </summary>
	[Signal]
	public delegate void risenEventHandler();

	/// <summary>
	/// 从场上消失（淡出结束 / 立刻移除）时发一次
	/// </summary>
	[Signal]
	public delegate void removedEventHandler();

	/// <summary>
	/// 墓碑 / 土包贴图（同尺寸、同切格）
	/// </summary>
	public const string TOMBSTONE_TEXTURE = "res://assets/image/battle/tombstones.png";

	public const string MOUND_TEXTURE = "res://pak/images/Tombstone_mounds.png";

	/// <summary>
	/// 每格像素（原版 `IMAGE_TOMBSTONES` 430x364 = 5 列 × 4 行）
	/// </summary>
	public static readonly Vector2 CEL_SIZE = new Vector2(86.0f, 91.0f);

	/// <summary>
	/// 列数（原版 `NUM_MOUNDS` / 墓碑图的列数）
	/// </summary>
	public const int LOOK_COLUMNS = 5;

	/// <summary>
	/// 相对格子左上的绘制偏移（原版 `DrawGraveStone()` 的 (-4, -9)）
	/// </summary>
	public static readonly Vector2 DRAW_OFFSET = new Vector2(-4.0f, -9.0f);

	/// <summary>
	/// 升起前的随机延迟上限（原版 `mGridItemCounter = -Rand(50)`，0~0.5 秒）
	/// </summary>
	public const float RISE_DELAY_MAX = 0.5f;

	/// <summary>
	/// 升起时长（原版 counter 从 0 长到 100 tick）
	/// </summary>
	public const float RISE_SECONDS = 1.0f;

	/// <summary>
	/// 被咬掉后的淡出时长
	/// </summary>
	public const float FADE_SECONDS = 0.5f;

	/// <summary>
	/// 升起时扬起的土（`pak/particles/GraveStoneRise.xml`）
	/// </summary>
	public static readonly GodotDictionary RISE_PARTICLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"count", (Variant)8 },
		{ (Variant)"duration", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)120.0f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)0.0f, (Variant)75.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)25.0f } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)150.0f },
		{ (Variant)"angle_max", (Variant)210.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"spin_min", (Variant)(-1720.0f) },
		{ (Variant)"spin_max", (Variant)1720.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
		{ (Variant)"random_angle", (Variant)false },
	};

	/// <summary>
	/// 墓碑节点组（原版 `GetGraveStoneAt()` 的替代：咬咬碑按组找本格墓碑）
	/// </summary>
	public static readonly StringName GRAVESTONE_GROUP = "pvz:gravestone";

	/// <summary>
	/// 所在行 / 列（-1 = 还没摆）
	/// </summary>
	public int lane = -1;

	public int col = -1;

	/// <summary>
	/// 墓碑 / 土包的切格（列 0..4，行 0..3）
	/// </summary>
	public int look = 0;

	private Sprite2D _tombstone = null;

	private Sprite2D _mound = null;

	/// <summary>
	/// 升起前还要等多久 / 已经升起多少（0~1）
	/// </summary>
	private float _delay_left = 0.0f;

	private float _rise = 0.0f;

	private bool _risen = false;

	/// <summary>
	/// 淡出剩余秒数（&gt; 0 = 正在消失）
	/// </summary>
	private float _fade_left = 0.0f;

	private bool _dying = false;

	/// <summary>
	/// 摆到一格：`look` 决定切格，[param delay] 是升起前的随机等待（原版 `Rand(50)` 那一段）
	/// </summary>
	public void setup(int lane_, int col_, int look_, float delay = -1.0f)
	{
		lane = lane_;
		col = col_;
		look = Mathf.Max(look_, 0);
		_delay_left = delay < 0.0f ? (float)GD.RandRange(0.0, RISE_DELAY_MAX) : Mathf.Max(delay, 0.0f);
		AddToGroup(GRAVESTONE_GROUP);
		_build_sprites();
		_apply_visible_height(0.0f);
		SetProcess(true);
	}

	public override void _Ready()
	{
		if (_tombstone == null)
		{
			_build_sprites();
			_apply_visible_height(_rise * CEL_SIZE.Y);
		}
	}

	#region 施工

	public void _build_sprites()
	{
		if (_tombstone != null)
			return;
		var tombstone_texture = AssetRegistry.get_texture(TOMBSTONE_TEXTURE);
		var mound_texture = AssetRegistry.get_texture(MOUND_TEXTURE);
		if (tombstone_texture == null || mound_texture == null)
		{
			Log.Error(string.Format("墓碑：取不到贴图（{0} / {1}）", TOMBSTONE_TEXTURE, MOUND_TEXTURE));
			return;
		}
		_tombstone = _make_layer(tombstone_texture, "Tombstone");
		_mound = _make_layer(mound_texture, "Mound");
		// 土包压在墓碑下面（原版先画 mound 再画 tombstone）
		MoveChild(_mound, 0);
	}

	public Sprite2D _make_layer(Texture2D texture, string node_name)
	{
		var sprite = new Sprite2D();
		sprite.Name = node_name;
		sprite.Texture = texture;
		sprite.Centered = false;
		sprite.RegionEnabled = true;
		AddChild(sprite);
		return sprite;
	}

	#endregion

	#region 每帧

	public override void _Process(double delta)
	{
		var step = (float)delta;
		if (_dying)
		{
			_fade_left -= step;
			var tint = Modulate;
			tint.A = Mathf.Clamp(_fade_left / FADE_SECONDS, 0.0f, 1.0f);
			Modulate = tint;
			if (_fade_left <= 0.0f)
				_finish_remove();
			return;
		}
		if (_risen || step <= 0.0f)
			return;
		if (_delay_left > 0.0f)
		{
			_delay_left -= step;
			return;
		}
		var previous = _rise;
		_rise = Mathf.Min(_rise + step / RISE_SECONDS, 1.0f);
		// 原版缓入缓出：两头慢、中间快（`TodCurves::CURVE_EASE_IN_OUT`）
		_apply_visible_height(_ease_in_out(_rise) * CEL_SIZE.Y);
		if (previous <= 0.0f && _rise > 0.0f)
			_play_rise_particle();
		if (_rise >= 1.0f && !_risen)
		{
			_risen = true;
			EmitSignal(SignalName.risen);
		}
	}

	/// <summary>
	/// 原版 `TodAnimateCurve` 的 EASE_IN_OUT（t 为 0~1 的进度）
	/// </summary>
	public static float _ease_in_out(float t)
	{
		var clamped = Mathf.Clamp(t, 0.0f, 1.0f);
		if (clamped < 0.5f)
			return 2.0f * clamped * clamped;
		return 1.0f - 2.0f * (1.0f - clamped) * (1.0f - clamped);
	}

	/// <summary>
	/// 按当前可见高度切两块贴图：上沿贴齐、下沿压在地面（原版 `DrawImageCelF` 的 height 参数）
	/// </summary>
	public void _apply_visible_height(float height)
	{
		var visible = Mathf.Clamp(height, 0.0f, CEL_SIZE.Y);
		var cel = new Vector2((float)(look % LOOK_COLUMNS) * CEL_SIZE.X,
			(float)((look / LOOK_COLUMNS) % 4) * CEL_SIZE.Y);
		foreach (var sprite in new[] { _mound, _tombstone })
		{
			if (sprite == null)
				continue;
			sprite.Visible = visible > 0.5f;
			sprite.RegionRect = new Rect2(cel, new Vector2(CEL_SIZE.X, visible));
			sprite.Position = new Vector2(0.0f, CEL_SIZE.Y - visible);
		}
	}

	public void _play_rise_particle()
	{
		var parent = GetParent();
		if (parent == null)
			return;
		// 落点 = 格子中心贴近地面（节点原点在格子左上 + DRAW_OFFSET，换回格子坐标）
		TodParticle.spawn(parent,
			Position + new Vector2(CEL_SIZE.X * 0.5f - DRAW_OFFSET.X, CEL_SIZE.Y - DRAW_OFFSET.Y),
			RISE_PARTICLE);
	}

	#endregion

	#region 查询 / 收场

	/// <summary>
	/// 已经完整立起来（原版 `mGridItemCounter &gt;= 100`：最后一波之后才从这里爬僵尸）
	/// </summary>
	public bool is_risen()
	{
		return _risen;
	}

	/// <summary>
	/// 正在消失 / 已经消失
	/// </summary>
	public bool is_dying()
	{
		return _dying;
	}

	/// <summary>
	/// 变成特殊墓碑（原版 `Board::PickSpecialGraveStone()` 写 `GRIDITEM_STATE_GRAVESTONE_SPECIAL`）：
	/// 贴图换第 0 行那批带字的墓碑，只影响外观；顶行墓碑原版仍画第 1 行（`DrawGraveStone()` 先判 `mGridY == 0`）。
	/// </summary>
	public void make_special()
	{
		if (lane == 0)
			return;
		look = look % LOOK_COLUMNS;
		if (_tombstone != null)
			_apply_visible_height(_ease_in_out(_rise) * CEL_SIZE.Y);
	}

	/// <summary>
	/// 被咬咬碑啃掉（原版 `GridItemDie()`）：淡出后移除
	/// </summary>
	public void die()
	{
		if (_dying)
			return;
		_dying = true;
		_fade_left = FADE_SECONDS;
	}

	/// <summary>
	/// 咬咬碑组件按组找到本格墓碑后调这个名字（`PlantGraveBusterComponent._eat_gravestone()`）
	/// </summary>
	public void remove_grave()
	{
		die();
	}

	/// <summary>
	/// 立刻移除（清场 / 换关时用）
	/// </summary>
	public void remove_now()
	{
		if (_dying)
			return;
		_finish_remove();
	}

	public void _finish_remove()
	{
		_dying = true;
		SetProcess(false);
		EmitSignal(SignalName.removed);
		QueueFree();
	}

	#endregion
}
