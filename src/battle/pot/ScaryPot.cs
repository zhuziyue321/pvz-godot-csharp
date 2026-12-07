using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 砸罐子关的罐子（原版 `GridItemType::GRIDITEM_SCARY_POT`，冒险 4-5 / 益智「花瓶终结者」）
///
/// 一个罐子占一格，**挡种植**、不能踩；玩家空手点它（或用铲子）就砸开：
///   · 里面是植物 → 崩出一张**可用种子包**（`COIN_USABLE_SEED_PACKET`，捡起来自己找地方种）；
///   · 里面是僵尸 → 原地放一只出来（`Challenge::ScaryPotterOpenZombiePot()`）；
///   · 里面是阳光 → 冒 1~3 颗阳光（原版 `SCARYPOT_SUN`，只有无尽关第 3 轮起有）。
///
/// 外观照原版 `REANIM_SCARY_POT` 的静态两半：`Scary_Pot.png` 是 3 列 × 2 行
/// （列 = 普通 / 绿叶（植物提示罐）/ 僵尸脸，行 = 罐子后半 / 前半），
/// 所以整只罐子 = 同一列的 back + front 两层叠起来。冒险 4-5 只用前两列：
/// 普通罐一律棕色问号，提示罐换成绿叶（原版 `ScaryPotterChangePotType(..., LEAF, n)`）。
///
/// 本作没有 `ScaryPot.reanim` 的逐帧开罐动画，用「锤子从上砸下 → 罐子消失 + 碎陶片」
/// 两段近似；碎陶片走 `TodParticle`（参数照 `pak/particles/VaseShatter.xml`，
/// 按罐子外观取对应行：普通 0 / 绿叶 1 / 僵尸脸 2）。
///
/// 移植自 `src/battle/pot/scary_pot.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ScaryPot : Node2D
{
	/// <summary>
	/// 罐子砸开时发一次（此时节点还没释放，调用方还能读 `lane` / `col` / `plant_id`）
	/// </summary>
	[Signal]
	public delegate void openedEventHandler(ScaryPot pot);

	public const string POT_TEXTURE = "res://pak/images/Scary_Pot.png";

	public const string SHADOW_TEXTURE = "res://pak/images/Pot_shadow.png";

	/// <summary>
	/// 碎陶片（`IMAGE_VASE_CHUNKS`：9 帧 × 3 行，32×32）
	/// </summary>
	public const string CHUNK_TEXTURE = "res://pak/particles/vase_chunks.png";

	public const string SWING_SFX = "res://pak/sounds/swing.ogg";

	public const string BONK_SFX = "res://pak/sounds/bonk.ogg";

	public const string BREAK_SFX = "res://pak/sounds/vase_breaking.ogg";

	/// <summary>
	/// 贴图是 240×202 的 3×2 图集（每帧 80×101）
	/// </summary>
	public const int ATLAS_COLUMNS = 3;

	public const int ATLAS_ROWS = 2;

	public static readonly Vector2 FRAME_SIZE = new Vector2(80.0f, 101.0f);

	/// <summary>
	/// 原版 reanim 的层偏移：罐子底沿落在格子底边
	/// </summary>
	public static readonly Vector2 BACK_OFFSET = new Vector2(0.0f, -50.5f);

	public static readonly Vector2 FRONT_OFFSET = new Vector2(0.0f, -52.0f);

	public static readonly Vector2 SHADOW_OFFSET = new Vector2(0.0f, -10.3f);

	public static readonly Vector2 SHADOW_SCALE = new Vector2(1.0f, 1.0f);

	/// <summary>
	/// 外观（= 图集列号）
	/// </summary>
	public const int LOOK_BROWN = 0;

	public const int LOOK_LEAF = 1;

	public const int LOOK_ZOMBIE = 2;

	/// <summary>
	/// 锤子：复用「打僵尸」光标那两张关键贴图（原版第 9 帧的轨道变换）
	/// </summary>
	public const string HAMMER_HEAD_TEXTURE = "res://pak/reanim/hammer_1.png";

	public const string HAMMER_HANDLE_TEXTURE = "res://pak/reanim/Hammer_2.png";

	public const float HAMMER_HEAD_ROTATION = 1.115f;

	public const float HAMMER_SCALE = 0.8f;

	public static readonly Vector2 HAMMER_HANDLE_OFFSET = new Vector2(-7.4f, 26.7f);

	/// <summary>
	/// 挥击：从罐口右上方压到罐口（本地坐标，罐子原点在格子底边中点）
	/// </summary>
	public static readonly Vector2 HAMMER_START = new Vector2(24.0f, -168.0f);

	public static readonly Vector2 HAMMER_END = new Vector2(4.0f, -86.0f);

	public const float HAMMER_WINDUP_SECONDS = 0.08f;

	public const float HAMMER_SMASH_SECONDS = 0.16f;

	/// <summary>
	/// 罐子砸开比锤子落点晚一点，等锤头真的压到罐口
	/// </summary>
	public const float SHATTER_SECONDS = 0.22f;

	public const float SWING_SECONDS = 0.14f;

	public const float HAMMER_REST_SECONDS = 0.18f;

	/// <summary>
	/// 罐子属于哪一格
	/// </summary>
	public int lane = -1;

	public int col = -1;

	/// <summary>
	/// 内容：`&amp;"plant"` / `&amp;"zombie"` / `&amp;"sun"`
	/// </summary>
	public StringName kind = "plant";

	/// <summary>
	/// 内容 id（`plant` / `zombie` 表）
	/// </summary>
	public StringName plant_id = "";

	public StringName zombie_id = "";

	/// <summary>
	/// 阳光罐里几颗阳光（原版 `ScaryPotterPlacePot()` 的 `mSunCount = Rand(3) + 1`）
	/// </summary>
	public int sun_count = 1;

	/// <summary>
	/// 外观列号
	/// </summary>
	public int look = LOOK_BROWN;

	/// <summary>
	/// 已经砸开（防连点）
	/// </summary>
	public bool is_open = false;

	private Sprite2D _shadow;

	private Sprite2D _back;

	private Sprite2D _front;

	private Node2D _hammer;

	private bool _shatter_done = false;

	/// <summary>
	/// 摆一只罐子：内容 + 外观 + 格子（位置由调用方按格子底边中点摆）
	/// </summary>
	public void setup(StringName pot_kind, StringName plant, StringName zombie, int pot_look, int pot_lane, int pot_col)
	{
		kind = pot_kind;
		plant_id = plant;
		zombie_id = zombie;
		look = Mathf.Clamp(pot_look, 0, ATLAS_COLUMNS - 1);
		lane = pot_lane;
		col = pot_col;
		Name = $"ScaryPot_{col}_{lane}";
		// 植物层之上、僵尸之下（原版罐子是植物层的格道具，僵尸从前面走过）
		ZIndex = lane * Entity.Z_INDEX_STEP + 20;
		_build_art();
	}

	public void _build_art()
	{
		_shadow = _make_sprite(SHADOW_TEXTURE, "Shadow", SHADOW_OFFSET);
		if (_shadow != null)
		{
			_shadow.Scale = SHADOW_SCALE;
		}
		_back = _make_sprite(POT_TEXTURE, "Back", BACK_OFFSET);
		_front = _make_sprite(POT_TEXTURE, "Front", FRONT_OFFSET);
		foreach (var sprite in new Sprite2D[] { _back, _front })
		{
			if (sprite == null)
			{
				continue;
			}
			sprite.Hframes = ATLAS_COLUMNS;
			sprite.Vframes = ATLAS_ROWS;
		}
		// 后层 = 第 0 行，前层 = 第 1 行；列号就是外观
		if (_back != null)
		{
			_back.Frame = look;
		}
		if (_front != null)
		{
			_front.Frame = ATLAS_COLUMNS + look;
		}
	}

	public Sprite2D _make_sprite(string path, string node_name, Vector2 at)
	{
		var texture = AssetRegistry.get_texture(path);
		if (texture == null)
		{
			Log.Error($"罐子：取不到贴图 {path}");
			return null;
		}
		var sprite = new Sprite2D
		{
			Name = node_name,
			Texture = texture,
			Position = at,
		};
		AddChild(sprite);
		return sprite;
	}

	/// <summary>
	/// 换外观（原版 `ScaryPotterChangePotType()`：把提示罐刷成绿叶）
	/// </summary>
	public void set_look(int pot_look)
	{
		look = Mathf.Clamp(pot_look, 0, ATLAS_COLUMNS - 1);
		if (_back != null)
		{
			_back.Frame = look;
		}
		if (_front != null)
		{
			_front.Frame = ATLAS_COLUMNS + look;
		}
	}

	/// <summary>
	/// 砸罐判定框（棋盘坐标，格子底边中点为原点）
	/// </summary>
	public Rect2 get_board_rect()
	{
		return new Rect2(Position + new Vector2(-FRAME_SIZE.X * 0.5f, -FRAME_SIZE.Y), FRAME_SIZE);
	}

	/// <summary>
	/// 罐子占的格子
	/// </summary>
	public Vector2I get_cell()
	{
		return new Vector2I(col, lane);
	}

	/// <summary>
	/// 砸开：锤子挥下 → 碎陶片 → 发 `opened` → 释放自己
	///
	/// 调用方（`ScaryPotDirector`）不要 await：这里用 Tween 排「锤子落下」那一拍，
	/// 到点回调 `_finish_open()`；`is_open` 在起手就置上，防连点。
	/// </summary>
	public void open()
	{
		if (is_open)
		{
			return;
		}
		is_open = true;
		_play_hammer();
		var tween = CreateTween();
		tween.TweenInterval(SHATTER_SECONDS);
		tween.TweenCallback(Callable.From(_finish_open));
	}

	public void _finish_open()
	{
		if (!IsInstanceValid(this) || !IsInsideTree())
		{
			return;
		}
		_shatter();
		EmitSignal(SignalName.opened, this);
		QueueFree();
	}

	public void _play_hammer()
	{
		// 罐子已经开了就别再摆锤子（防重复调用）
		if (_hammer != null)
		{
			return;
		}
		_hammer = new Node2D
		{
			Name = "Hammer",
			Position = HAMMER_START,
			Rotation = -0.5f,
		};
		AddChild(_hammer);
		var head = _make_hammer_sprite(HAMMER_HEAD_TEXTURE, "Head", Vector2.Zero);
		var handle = _make_hammer_sprite(HAMMER_HANDLE_TEXTURE, "Handle", HAMMER_HANDLE_OFFSET);
		if (head == null || handle == null)
		{
			return;
		}
		_safe_sfx(SWING_SFX);
		var tween = CreateTween();
		tween.TweenInterval(HAMMER_WINDUP_SECONDS);
		tween.TweenProperty(_hammer, "position", HAMMER_END, 0.06f)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
		tween.Parallel().TweenProperty(_hammer, "rotation", 0.25f, 0.06f)
			.SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
		tween.TweenInterval(HAMMER_REST_SECONDS);
		tween.TweenProperty(_hammer, "modulate:a", 0.0f, 0.1f);
	}

	public Sprite2D _make_hammer_sprite(string path, string node_name, Vector2 at)
	{
		var texture = AssetRegistry.get_texture(path);
		if (texture == null)
		{
			Log.Error($"罐子：取不到锤子贴图 {path}");
			return null;
		}
		var sprite = new Sprite2D
		{
			Name = node_name,
			Texture = texture,
			Position = at,
			Rotation = HAMMER_HEAD_ROTATION,
			Scale = new Vector2(HAMMER_SCALE, HAMMER_SCALE),
		};
		_hammer.AddChild(sprite);
		return sprite;
	}

	/// <summary>
	/// 罐子消失 + 碎陶片（原版 `PARTICLE_VASE_SHATTER` / `VaseShatterLeaf` / `VaseShatterZombie`）
	/// </summary>
	public void _shatter()
	{
		if (_shatter_done)
		{
			return;
		}
		_shatter_done = true;
		if (_shadow != null)
		{
			_shadow.Visible = false;
		}
		if (_back != null)
		{
			_back.Visible = false;
		}
		if (_front != null)
		{
			_front.Visible = false;
		}
		if (_hammer != null)
		{
			_hammer.Visible = false;
		}
		_safe_sfx(BONK_SFX);
		_safe_sfx(BREAK_SFX);
		var parent = GetParent();
		if (parent != null)
		{
			// 原版粒子系统落在格子左上 (20, 0)，碎陶片往罐子里侧飞；地面 = 格子底边
			TodParticle.spawn(parent, Position + new Vector2(20.0f, -FRAME_SIZE.Y), _shatter_definition());
		}
	}

	public GodotDictionary _shatter_definition()
	{
		return new GodotDictionary
		{
			{ "texture", CHUNK_TEXTURE },
			{ "cols", 9 },
			{ "rows", 3 },
			{ "frames", 9 },
			{ "row", look },
			{ "count", 16 },
			{ "duration", 100 },
			{ "system_duration", 100 },
			{ "box_x", new GodotArray { -10.0f, 40.0f } },
			{ "box_y", new GodotArray { 0.0f, 70.0f } },
			{ "ground_y", FRAME_SIZE.Y },
			{ "speed_min", 40.0f },
			{ "speed_max", 80.0f },
			{ "random_angle", true },
			{ "scale_min", 0.8f },
			{ "scale_max", 0.9f },
			{ "accel_y", 7.0f },
			{ "bounce", 0.4f },
			{ "collision_spin_min", 0.0f },
			{ "collision_spin_max", 0.0f },
			{ "random_launch_spin", true },
			{ "spin_min", -1120.0f },
			{ "spin_max", 1120.0f },
			{ "alpha_fade_from", 0.9f },
		};
	}

	public void _safe_sfx(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}
}
