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
///
/// 逐帧照 `Board::DrawGraveStone()`：
///   · 落点 = 格子左上 + `(-4, -9)` + 本格随机偏移 `mGridCelOffset`（±5 px，碑 / 土包 / 土粒共用）；
///   · `mGridItemCounter` 从 `-Rand(50)` 每 tick +1 涨到 100（1 tick = 0.01 秒），
///     先折成 `aHeightPosition = TodAnimateCurve(0, 100, counter, 1000, 0, EASE_IN_OUT)`，
///     再折成可见高度 `TodAnimateCurve(0, 1000, heightPos, 91, 0, EASE_IN_OUT)`
///     —— 原版 `CURVE_EASE_IN_OUT` 是 `S(S(t))`（`S = 3t²-2t³`），**两次缓动**；
///   · 下沿另扣 `aExtraBottomClip = TodAnimateCurve(0, 50, heightPos, 0, 14)`：
///     升起大部分时间碑底比地面高 14 px，最后约 0.1 秒才落到地面；
///   · 土包高度单独走 `TodAnimateCurve(500, 1000, heightPos, 91, 0)`：前一半从 0 长满、之后保持，
///     并且**画在墓碑之后**（压在碑脚上，盖住那 14 px 接缝）；
///   · 被咬咬碑啃食时碑顶再扣 `aExtraTopClip = TodAnimateCurve(400, 0, countdown, 10, 40)`
///     （越啃越矮），由 `PlantGraveBusterComponent` 每帧写 `set_eat_progress()`；
///   · 这几档在原版都是 int（`TodAnimateCurve` 的返回值），本作同样按整数截断后再切 `RegionRect`。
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
	/// 从场上消失（咬掉 / 清场）时发一次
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
	/// 行数（第 0 行带字、第 1 行顶行专用、第 2~3 行普通）
	/// </summary>
	public const int LOOK_ROWS = 4;

	/// <summary>
	/// 相对格子左上的绘制偏移（原版 `DrawGraveStone()` 的 (-4, -9)）
	/// </summary>
	public static readonly Vector2 DRAW_OFFSET = new Vector2(-4.0f, -9.0f);

	/// <summary>
	/// 升起前的随机延迟上限（原版 `mGridItemCounter = -Rand(50)`，0~0.49 秒）
	/// </summary>
	public const float RISE_DELAY_MAX = 0.5f;

	/// <summary>
	/// 升起时长（原版 counter 从 0 长到 100 tick）
	/// </summary>
	public const float RISE_SECONDS = 1.0f;

	/// <summary>
	/// 原版 tick 口径（`mGridItemCounter` 每 tick +1）
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 碑底在升起过程中的最大收边（原版 `aExtraBottomClip` 上限）
	/// </summary>
	public const float BOTTOM_CLIP_MAX = 14.0f;

	/// <summary>
	/// 被啃食时碑顶的裁切范围（原版 `aExtraTopClip` 10 → 40）
	/// </summary>
	public const float EAT_TOP_CLIP_MIN = 10.0f;

	public const float EAT_TOP_CLIP_MAX = 40.0f;

	/// <summary>
	/// 原版本格随机偏移上限（`mGridCelOffset = Rand(10) - 5`，-5 ~ +4）
	/// </summary>
	public const int CEL_OFFSET_RANGE = 5;

	/// <summary>
	/// 升起时扬起的土（`pak/particles/GraveStoneRise.xml`：50→70 个/秒、撒到第 90 tick）
	/// </summary>
	public static readonly GodotDictionary RISE_PARTICLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_rate", (Variant)50.0f },
		{ (Variant)"spawn_rate_end", (Variant)70.0f },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)120 },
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
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
		{ (Variant)"random_angle", (Variant)false },
	};

	/// <summary>
	/// 升起时的音效（原版 `GridItem::AddGraveStoneParticles()` 里的 `FOLEY_DIRT_RISE`；
	/// 和打僵尸关僵尸出土同一个 foley，0.1 秒内整族只响一次 —— 原版 9 座碑同拍升起也只响一声）
	/// </summary>
	public const string DIRT_RISE_FOLEY = "res://pak/sounds/dirt_rise.ogg";

	/// <summary>
	/// 原版 `FOLEY_DIRT_RISE` 的 `mPitchRange`：每次随机升 0~5 个半音
	/// </summary>
	public const float DIRT_RISE_PITCH = 5.0f;

	/// <summary>
	/// 墓碑节点组（原版 `GetGraveStoneAt()` 的替代：咬咬碑按组找本格墓碑）
	/// </summary>
	public static readonly StringName GRAVESTONE_GROUP = "pvz:gravestone";

	/// <summary>
	/// 动画墓碑的待机动作（电视版 `REANIM_VS_GRAVESTONE` 的 `anim_idle`；R2Ga 的库键带前缀）
	/// </summary>
	public static readonly StringName ANIM_BODY_IDLE = new StringName("VS_Gravestone_idle");

	/// <summary>
	/// 动画墓碑第 [param stage] 档破碑（原版 `anim_break1..5`：血量每掉 1/6 换一档，`PLAY_ONCE_AND_HOLD`）
	/// </summary>
	public static StringName anim_body_break(int stage)
	{
		return new StringName($"VS_Gravestone_break{Mathf.Clamp(stage, 1, 5)}");
	}

	/// <summary>
	/// 原版 `IMAGE_VS_STONE_DIRT` 的尺寸（85×92；比墓碑格 86×91 高 1 px）
	/// </summary>
	public static readonly Vector2 VS_DIRT_SIZE = new Vector2(85.0f, 92.0f);

	/// <summary>
	/// 产脑那一下的余亮衰减时长：原版 `mGraveJustGotShotCounter` 顶到 255 后每 tick −3，
	/// 255/3 = 85 tick ≈ 0.85 秒（100 tick/秒）
	/// </summary>
	public const float FLASH_LINGER_SECONDS = 0.85f;

	/// <summary>
	/// 所在行 / 列（-1 = 还没摆）
	/// </summary>
	public int lane = -1;

	public int col = -1;

	/// <summary>
	/// 墓碑 / 土包的切格（列 0..4，行 0..3）
	/// </summary>
	public int look = 0;

	/// <summary>
	/// 本格随机偏移（原版 `mGridCelOffset[col][lane]`，-5 ~ +4，已加进 `Position`）
	/// </summary>
	public Vector2 cel_offset = Vector2.Zero;

	private Sprite2D _tombstone = null;

	private Sprite2D _mound = null;

	/// <summary>
	/// 可选的身体动画（电视版对战的 `REANIM_VS_GRAVESTONE`）：装上之后静态两层贴图退场，
	/// 改成「reanim 本体 + 一根随升起高度变短的裁剪框 + 一块独立泥土底座」。
	/// </summary>
	private ReanimAnimator _anim_body = null;

	/// <summary>
	/// 承载 [member _anim_body] 的裁剪框：原版 `DrawGraveStone()` 的 VS 分支
	/// `SetClipRect(x, y - visibleHeight + topClip, 86, visibleHeight - bottomClip)` 等价物
	/// </summary>
	private Control _anim_clip = null;

	/// <summary>
	/// 动画墓碑的泥土底座（原版 `IMAGE_VS_STONE_DIRT`，画在碑之后、压住碑脚）
	/// </summary>
	private Sprite2D _anim_dirt = null;

	/// <summary>当前破碑档（0 = 完好；1~5 = 已播到 `anim_break1..5`）</summary>
	private int _break_stage = 0;

	/// <summary>
	/// 破碑之后不再裁框：原版 `chunk` / `Layer` / `bit` 是 render group 1，`ClearClipRect()` 之后才画；
	/// 碑身本体仍在 86×91 格子里，所以只在第一次 `play_break()` 时把裁剪关掉
	/// </summary>
	private bool _anim_unclipped = false;

	/// <summary>动画体装配失败过一次就别再试（缺素材时退回静态贴图）</summary>
	private bool _anim_body_failed = false;

	/// <summary>外界每帧写进来的闪白量（导演取「挨打」和「产脑前脉冲」的较大值）</summary>
	private float _flash_hold = 0.0f;

	/// <summary>一次性余亮（产脑那一下），自己随时间衰减</summary>
	private float _flash_pulse = 0.0f;

	/// <summary>
	/// 原版 `mGridItemCounter`（tick，负段 = 还没开始升）
	/// </summary>
	private float _counter = 0.0f;

	/// <summary>
	/// 原版 `aHeightPosition`（1000 → 0，越大越没升起来）；原版是 `TodAnimateCurve` 的 int 返回值
	/// </summary>
	private int _height_pos = 1000;

	/// <summary>
	/// 当前可见高度（0~91，调试 / 外界直设用）
	/// </summary>
	private float _visible = 0.0f;

	/// <summary>
	/// 原版 `aExtraTopClip`（被啃食时才有值；`TodAnimateCurveFloat` 赋给 int，按整数截断）
	/// </summary>
	private int _eat_top_clip = 0;

	private bool _risen = false;

	private bool _dying = false;

	private bool _eaten = false;

	private bool _rise_particle_played = false;

	/// <summary>
	/// 升起那一拍自己撒不撒土（原版夜晚关 / 墓危险是这样）；
	/// 打僵尸关由宿主在「过场统一升碑」那一拍对全场碑调一次 [method play_rise_dust]，
	/// 每波补碑（原版 `WhackAZombiePlaceGraves()`）则**不撒也不响**，所以这里置 false
	/// </summary>
	private bool _auto_rise_particle = true;

	/// <summary>
	/// 摆到一格：`look` 决定切格，[param delay] 是升起前的随机等待（原版 `Rand(50)` 那一段）；
	/// [param auto_rise_particle] false = 不自己撒土（由调用方统一触发）
	/// </summary>
	public void setup(int lane_, int col_, int look_, float delay = -1.0f, bool auto_rise_particle = true)
	{
		lane = lane_;
		col = col_;
		look = Mathf.Max(look_, 0);
		_auto_rise_particle = auto_rise_particle;
		// 原版 `mGridItemCounter = -Rand(50)`：负段 0~49 tick；显式给秒的按秒折 tick
		_counter = delay < 0.0f
			? -(float)GD.RandRange(0, Mathf.RoundToInt(RISE_DELAY_MAX * TICKS_PER_SECOND) - 1)
			: -Mathf.Max(delay, 0.0f) * TICKS_PER_SECOND;
		AddToGroup(GRAVESTONE_GROUP);
		_build_sprites();
		_refresh();
		SetProcess(true);
	}

	public override void _Ready()
	{
		if (_tombstone == null)
		{
			_build_sprites();
			_refresh();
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
		// 先加墓碑、后加土包：原版 `DrawGraveStone()` 先画碑再画土包，土包压住碑脚
		_tombstone = _make_layer(tombstone_texture, "Tombstone");
		_mound = _make_layer(mound_texture, "Mound");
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

	/// <summary>
	/// 换上「身体动画」：电视版对战墓碑是一只 reanim（`REANIM_VS_GRAVESTONE`），
	/// 不是 4 行静态贴图。装上之后：
	///   · 静态碑 / 土包隐藏，改由 [param scene_path] 的 reanim 播 `anim_idle`；
	///   · 升起时用 [member _anim_clip] 做原版那条 `SetClipRect`——框底贴着地面、框高 = 当前可见高度，
	///     碑从土里往上「长」；第一次破碑时关掉裁剪，碎块才能飞出格子（原版 group 1 在 `ClearClipRect()` 之后画）；
	///   · 底部另画 [param dirt_texture_path]（原版 `IMAGE_VS_STONE_DIRT`），高度同样随升起步进。
	///
	/// 核心不认识「对战」：这里只提供「要不要用一只 reanim 当碑身」的开关，由模式侧调用。
	/// 装配失败返回 false（静态贴图照旧，不会变成空气）。
	/// </summary>
	public bool attach_anim_body(string scene_path, string dirt_texture_path)
	{
		if (_anim_body != null)
		{
			return true;
		}
		if (_anim_body_failed || string.IsNullOrEmpty(scene_path))
		{
			return false;
		}
		var clip = new Control
		{
			Name = "AnimClip",
			MouseFilter = Control.MouseFilterEnum.Ignore,
			ClipContents = true,
			Position = Vector2.Zero,
			Size = new Vector2(CEL_SIZE.X, 0.0f),
		};
		AddChild(clip);
		var body = new ReanimAnimator { Name = "AnimBody" };
		if (!body.setup_scene(scene_path, "VsGraveStone"))
		{
			body.Free();
			clip.QueueFree();
			_anim_body_failed = true;
			Log.Error($"墓碑：动画体装配失败（{scene_path}），退回静态贴图");
			return false;
		}
		clip.AddChild(body);
		// 原版 `AssignRenderGroupToTrack("Stone dirt", RENDER_GROUP_HIDDEN)`：reanim 自带的那块土
		// 永远不画，碑脚由下面的 `IMAGE_VS_STONE_DIRT` 单独盖。动画会每帧写 `visible` / `self_modulate`，
		// 只有 `modulate` 不归它管 —— 把 alpha 压成 0，才能真的一直藏着。
		if (body.FindChild("Stone dirt", true, false) is Sprite2D stone_dirt)
		{
			stone_dirt.Modulate = new Color(1.0f, 1.0f, 1.0f, 0.0f);
		}
		// 原版 `PlayReanim("anim_idle", REANIM_PLAY_ONCE_AND_HOLD, 0, 12.0)`
		body.play(ANIM_BODY_IDLE, false, 1.0f);
		_anim_clip = clip;
		_anim_body = body;
		// 静态两层退场（`_layout` 之后不会再把它们放出来）
		if (_tombstone != null)
		{
			_tombstone.Visible = false;
		}
		if (_mound != null)
		{
			_mound.Visible = false;
		}
		var dirt_texture = AssetRegistry.get_texture(dirt_texture_path);
		if (dirt_texture != null)
		{
			_anim_dirt = new Sprite2D
			{
				Name = "AnimMound",
				Texture = dirt_texture,
				Centered = false,
				RegionEnabled = true,
				Visible = false,
			};
			AddChild(_anim_dirt);
		}
		_refresh();
		return true;
	}

	/// <summary>是不是已经换成了 reanim 碑身（静态贴图那一套此时不再画）</summary>
	public bool has_anim_body()
	{
		return _anim_body != null;
	}

	/// <summary>
	/// 播第 [param stage] 档破碑（原版 `GridItem::TakeDamage()` 的
	/// `PlayReanim("anim_breakN", PLAY_ONCE_AND_HOLD, 4, 10.0)`）：
	/// 同一档不重播；播完停在末帧（石碑裂得更碎，不会自己回待机）。
	/// </summary>
	public void play_break(int stage)
	{
		if (_anim_body == null)
		{
			return;
		}
		var clamped = Mathf.Clamp(stage, 1, 5);
		if (clamped == _break_stage)
		{
			return;
		}
		_break_stage = clamped;
		if (!_anim_unclipped)
		{
			_anim_unclipped = true;
			if (_anim_clip != null)
			{
				_anim_clip.ClipContents = false;
			}
		}
		// 原版 rate 10（12fps 素材 ≈ 0.83×）、blend 4 tick = 0.04 秒
		_anim_body.play(anim_body_break(clamped), false, 10.0f / 12.0f, 0.0f, 0.04f);
	}

	/// <summary>白闪强度（0~1；原版 `mExtraAdditiveColor` 那一遍 additive 提亮），每帧由外界写</summary>
	public void set_body_flash(float amount)
	{
		_flash_hold = Mathf.Clamp(amount, 0.0f, 1.0f);
		_apply_flash();
	}

	/// <summary>
	/// 一次性闪一下再自己衰减（原版产脑后 `mGraveJustGotShotCounter` 到 255、每 tick −3）：
	/// 和 [method set_body_flash] 的常驻值取较大值，衰减到 0 自动清掉。
	/// </summary>
	public void pulse_body_flash(float amount)
	{
		_flash_pulse = Mathf.Clamp(Mathf.Max(_flash_pulse, amount), 0.0f, 1.0f);
		_apply_flash();
	}

	/// <summary>把「常驻 + 余亮」里大的那个写给动画体</summary>
	private void _apply_flash()
	{
		if (_anim_body != null)
		{
			_anim_body.set_flash(Mathf.Max(_flash_hold, _flash_pulse));
		}
	}

	#endregion

	#region 每帧

	public override void _Process(double delta)
	{
		var step = (float)delta;
		if (step <= 0.0f)
			return;
		// 产脑那一下的余亮（原版 `mGraveJustGotShotCounter` 到 255 后每 tick −3 ≈ 0.85 秒衰减完）；
		// 立起来 / 正在拆都会走到这里，闪白不随升起逻辑停
		if (_flash_pulse > 0.0f)
		{
			_flash_pulse = Mathf.Max(_flash_pulse - step / FLASH_LINGER_SECONDS, 0.0f);
			_apply_flash();
		}
		if (_dying || _risen)
			return;
		_counter = Mathf.Min(_counter + step * TICKS_PER_SECOND, 100.0f);
		if (_counter <= 0.0f)
		{
			_visible = 0.0f;
			_hide();
			return;
		}
		// 原版：counter → aHeightPosition → 可见高度，两次 `CURVE_EASE_IN_OUT`（S(S(t))）
		// 	`TodAnimateCurve()` 返回 `FloatRoundToInt()`（四舍五入），这里同样取整
		_height_pos = Mathf.RoundToInt(1000.0f * (1.0f - _ease_in_out(Mathf.Clamp(_counter / 100.0f, 0.0f, 1.0f))));
		_refresh();
		if (_auto_rise_particle && !_rise_particle_played)
		{
			play_rise_dust();
		}
		if (_counter >= 100.0f)
		{
			_risen = true;
			EmitSignal(SignalName.risen);
		}
	}

	/// <summary>
	/// 原版 `TodCurves::CURVE_EASE_IN_OUT`：`TodCurveS(TodCurveS(t))`，`S = 3t²-2t³`
	/// </summary>
	public static float _ease_in_out(float t)
	{
		var clamped = Mathf.Clamp(t, 0.0f, 1.0f);
		return _smoothstep(_smoothstep(clamped));
	}

	public static float _smoothstep(float t)
	{
		var clamped = Mathf.Clamp(t, 0.0f, 1.0f);
		return clamped * clamped * (3.0f - 2.0f * clamped);
	}

	/// <summary>
	/// 按 `_height_pos` 重算可见高度 / 碑底收边 / 土包高度，再切两层贴图
	///
	/// 原版这四档都是 int：前三档走 `TodAnimateCurve()`（内部 `FloatRoundToInt`，四舍五入），
	/// `aExtraTopClip` 是 `TodAnimateCurveFloat` 赋给 int（直接截断）—— 这里按同样口径取整。
	/// </summary>
	public void _refresh()
	{
		var visible = Mathf.RoundToInt(CEL_SIZE.Y * (1.0f - _smoothstep(Mathf.Clamp(_height_pos / 1000.0f, 0.0f, 1.0f))));
		var bottom_clip = Mathf.RoundToInt(BOTTOM_CLIP_MAX * _smoothstep(Mathf.Clamp(_height_pos / 50.0f, 0.0f, 1.0f)));
		// 动画碑的泥土底座是 85×92（原版 `IMAGE_VS_STONE_DIRT`），比静态土包（91 高）高 1 px
		var dirt_reference = _anim_body != null ? VS_DIRT_SIZE.Y : CEL_SIZE.Y;
		var dirt = Mathf.RoundToInt(dirt_reference * (1.0f - _smoothstep(Mathf.Clamp((_height_pos - 500.0f) / 500.0f, 0.0f, 1.0f))));
		_visible = visible;
		_layout(visible, bottom_clip, dirt, _eat_top_clip);
	}

	/// <summary>
	/// 直接按可见高度重切（只给调试 / 探针用；[param height] 0~91）
	/// </summary>
	public void _apply_visible_height(float height)
	{
		_visible = Mathf.Clamp(height, 0.0f, CEL_SIZE.Y);
		_layout(Mathf.FloorToInt(_visible), 0, 0, _eat_top_clip);
	}

	private void _layout(int visible, int bottom_clip, int dirt, int top_clip)
	{
		if (_anim_body != null)
		{
			_layout_anim(visible, bottom_clip, dirt);
			return;
		}
		var cel = _cel_origin();
		if (_tombstone != null)
		{
			// 原版 srcRect = 行顶 + topClip，高 = visible - bottomClip - topClip；
			// 绘制 y = y - visible + topClip（底边不动，只把上面啃掉 / 只露上面那截）
			var height = visible - bottom_clip - top_clip;
			_tombstone.Visible = height > 0;
			if (_tombstone.Visible)
			{
				_tombstone.RegionRect = new Rect2(cel + new Vector2(0.0f, top_clip),
					new Vector2(CEL_SIZE.X, height));
				_tombstone.Position = new Vector2(0.0f, CEL_SIZE.Y - visible + top_clip);
			}
		}
		if (_mound != null)
		{
			_mound.Visible = dirt > 0;
			if (_mound.Visible)
			{
				_mound.RegionRect = new Rect2(cel, new Vector2(CEL_SIZE.X, dirt));
				_mound.Position = new Vector2(0.0f, CEL_SIZE.Y - dirt);
			}
		}
	}

	/// <summary>
	/// 动画碑的升起裁切（原版 VS 分支）：
	///   · reanim 原点画在 `CEL_SIZE.Y - visible`，裁剪框顶边同一点、高 `visible - bottomClip`；
	///   · 泥土底座同样底边贴地、高度 0→92。
	/// 立起来（`visible == 91 && bottomClip == 0`）就关掉 `ClipContents`，
	/// 让破碑时飞出去的碎块不被 86×91 的框切掉（原版 render group 1 是 `ClearClipRect()` 之后画的）。
	/// </summary>
	private void _layout_anim(int visible, int bottom_clip, int dirt)
	{
		if (_anim_clip != null)
		{
			var height = Mathf.Max(visible - bottom_clip, 0);
			_anim_clip.Visible = height > 0;
			if (height > 0)
			{
				_anim_clip.Position = new Vector2(0.0f, CEL_SIZE.Y - visible);
				_anim_clip.Size = new Vector2(CEL_SIZE.X, height);
				_anim_clip.ClipContents = !_anim_unclipped;
			}
		}
		if (_anim_dirt != null)
		{
			_anim_dirt.Visible = dirt > 0;
			if (_anim_dirt.Visible)
			{
				_anim_dirt.RegionRect = new Rect2(Vector2.Zero, new Vector2(VS_DIRT_SIZE.X, dirt));
				_anim_dirt.Position = new Vector2(0.0f, CEL_SIZE.Y - dirt);
			}
		}
	}

	private void _hide()
	{
		if (_tombstone != null)
			_tombstone.Visible = false;
		if (_mound != null)
			_mound.Visible = false;
		if (_anim_clip != null)
			_anim_clip.Visible = false;
		if (_anim_dirt != null)
			_anim_dirt.Visible = false;
	}

	/// <summary>
	/// 切格原点：列 = `look % 5`；行 = 顶行 1 / 特殊 0 / 其余 `look / 5 % 4`
	/// （原版 `DrawGraveStone()` 先判 `mGridY == 0`，所以顶行永远第 1 行）
	/// </summary>
	private Vector2 _cel_origin()
	{
		var cel_col = look % LOOK_COLUMNS;
		var cel_row = lane == 0 ? 1 : (look / LOOK_COLUMNS) % LOOK_ROWS;
		return new Vector2((float)cel_col * CEL_SIZE.X, (float)cel_row * CEL_SIZE.Y);
	}

	/// <summary>
	/// 原版 `GridItem::AddGraveStoneParticles()`：格子左上 + (14, 78) + 本格偏移撒一把土，
	/// 同时播 `FOLEY_DIRT_RISE`（同帧多座碑共用 0.1 秒限流，只响一声）。
	///
	/// 每座碑只撒一次（自动 / 统一触发共用这个闸）。
	/// </summary>
	public void play_rise_dust()
	{
		if (_rise_particle_played)
		{
			return;
		}
		_rise_particle_played = true;
		var parent = GetParent();
		if (parent == null)
		{
			return;
		}
		TodParticle.spawn(parent,
			Position + new Vector2(14.0f - DRAW_OFFSET.X, 78.0f - DRAW_OFFSET.Y),
			RISE_PARTICLE);
		var stream = AssetRegistry.get_audio(DIRT_RISE_FOLEY);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream, 0.0f, default, DIRT_RISE_PITCH);
		}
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
	/// 是不是被咬咬碑啃掉的（原版 `mGravesCleared++` 只记这一条）
	/// </summary>
	public bool was_eaten()
	{
		return _eaten;
	}

	/// <summary>
	/// 变成特殊墓碑（原版 `Board::PickSpecialGraveStone()` 写 `GRIDITEM_STATE_GRAVESTONE_SPECIAL`）：
	/// 贴图换第 0 行那批带字的墓碑，只影响外观；顶行墓碑原版仍画第 1 行（`DrawGraveStone()` 先判 `mGridY == 0`）。
	/// </summary>
	public void make_special()
	{
		if (_anim_body != null)
		{
			// 电视版对战只有一种石碑 reanim，没有「特殊墓碑」那一行贴图
			return;
		}
		look = look % LOOK_COLUMNS;
		_refresh();
	}

	/// <summary>
	/// 咬咬碑啃食进度（0~1）：原版 `aExtraTopClip = TodAnimateCurve(400, 0, countdown, 10, 40, LINEAR)`，
	/// 碑顶从 10 px 一路裁到 40 px，看着就是被啃矮。
	/// 动画碑不走这条（对战里受击是 `anim_break1..5`，见 [method play_break]）。
	/// </summary>
	public void set_eat_progress(float progress)
	{
		if (_anim_body != null)
		{
			return;
		}
		_eat_top_clip = Mathf.FloorToInt(Mathf.Lerp(EAT_TOP_CLIP_MIN, EAT_TOP_CLIP_MAX, Mathf.Clamp(progress, 0.0f, 1.0f)));
		_refresh();
	}

	/// <summary>
	/// 撤销啃食（原版 `DrawGraveStone()` 里 `aExtraTopClip = 0` 的那一支）：
	/// 咬咬碑中途被啃死 / 被清场时调，碑顶恢复满高，不把缺角留在场上
	/// </summary>
	public void clear_eat_progress()
	{
		if (_anim_body != null)
		{
			return;
		}
		_eat_top_clip = 0;
		_refresh();
	}

	/// <summary>
	/// 被咬咬碑啃掉（原版 `GridItemDie()`：`mDead = true`，下一帧就不再画，**没有淡出**）
	/// </summary>
	public void die()
	{
		if (_dying)
			return;
		_eaten = true;
		_finish_remove();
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
