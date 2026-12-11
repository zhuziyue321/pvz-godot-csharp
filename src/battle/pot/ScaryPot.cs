using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 砸罐子关的罐子（原版 `GridItemType::GRIDITEM_SCARY_POT`，冒险 4-5 / 益智「花瓶终结者」）
///
/// 一个罐子占一格，**挡种植**、不能踩；玩家空手点它就砸开：
///   · 里面是植物 → 崩出一张**可用种子包**（`COIN_USABLE_SEED_PACKET`，捡起来自己找地方种）；
///   · 里面是僵尸 → 原地放一只出来（`Challenge::ScaryPotterOpenZombiePot()`）；
///   · 里面是阳光 → 冒 1~3 颗阳光（原版 `SCARYPOT_SUN`，只有无尽关第 3 轮起有）。
///
/// 外观照原版 `REANIM_SCARY_POT` 的静态两半：`Scary_Pot.png` 是 3 列 × 2 行
/// （列 = 普通 / 绿叶（植物提示罐）/ 僵尸脸，行 = 罐子后半 / 前半），
/// 所以整只罐子 = 同一列的 back + front 两层叠起来。冒险 4-5 只用前两列：
/// 普通罐一律棕色问号，提示罐换成绿叶（原版 `ScaryPotterChangePotType(..., LEAF, n)`）。
///
/// **路灯花透视**（原版 `GridItem::UpdateScaryPot()` / `DrawScaryPot()`）：3×3 内有路灯花时
/// `mTransparentCounter` 涨到 50，前半罐 alpha 从 255 线性降到 58，并把罐内实物画在前后两半之间：
/// 种子包 0.7 倍、缓存僵尸 0.4 倍（橄榄球 1/16 偏移、巨人 0.3 倍再 +9/+7）、阳光 0.5 倍。
///
/// 砸开那一下是 `Hammer.reanim` 的 `anim_open_pot`（原版 `AddReanimation(GridToPixelX/Y)` +
/// `PlayReanim("anim_open_pot", ..., 40)`，挂在格子左上角），场景由 R2Ga 烘焙，见
/// `assets/reanim/battle/hammer/Hammer.scn`；锤子挥完才碎罐 + 出碎陶片，碎陶片走 `TodParticle`
/// （参数照 `pak/particles/VaseShatter.xml`，按罐子外观取对应行：普通 0 / 绿叶 1 / 僵尸脸 2）。
///
/// 小丑连锁 / 巨人砸罐走 [method open_instant]：不摆锤、当帧就开（原版 `ScaryPotterOpenPot()`
/// 直接由 `ScaryPotterJackExplode()` / `UpdateZombieGargantuar()` 调用，没有锤子那一段）。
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

	/// <summary>
	/// 罐子阴影：原版 `IMAGE_PLANTSHADOW2`（`pak/images/plantshadow2.png`），1.3 倍
	/// </summary>
	public const string SHADOW_TEXTURE = "res://pak/images/plantshadow2.png";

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
	/// 罐子贴图的左上角相对节点原点（节点 = 格子底边中点）
	/// 原版 `DrawScaryPot()` 的 `aXPos/aYPos` 是格左上再 (-5,-15)，本作静态图按 (0,-101) 摆
	/// </summary>
	public static readonly Vector2 ART_ORIGIN = new Vector2(-40.0f, -101.0f);

	/// <summary>
	/// 原版 reanim 的层偏移：罐子底沿落在格子底边
	/// </summary>
	public static readonly Vector2 BACK_OFFSET = new Vector2(0.0f, -50.5f);

	public static readonly Vector2 FRONT_OFFSET = new Vector2(0.0f, -52.0f);

	/// <summary>
	/// 罐子阴影的**贴图中心**（`Sprite2D` 默认居中，位置就是中心）
	///
	/// 原版 `TodDrawImageCelCenterScaledF(IMAGE_PLANTSHADOW2, aXPos - 5, aYPos + 72, 1.3)`
	/// 的名字有欺骗性：那两个坐标是**未缩放贴图的左上角**，缩放绕「左上角 + 贴图半尺寸」那一点走
	/// （见 [ShadowSprite]；`scale == 1` 的快路径也是左上角对齐，两支一致）。
	/// 所以阴影中心 = 该点 + (86/2, 36/2) = 该点 + (43, 18)；
	/// 相对罐图左上角就是 `(-5 + 43, 72 + 18)` = `(38, 90)` —— 本作罐图按 [constant ART_ORIGIN] 摆，
	/// 阴影跟着同一组 aXPos/aYPos 走。直接拿 (-5, 72) 当中心会整体偏左 43、偏上 18（甩到隔壁格子去）。
	/// </summary>
	public static readonly Vector2 SHADOW_OFFSET = ART_ORIGIN + new Vector2(38.0f, 90.0f);

	public static readonly Vector2 SHADOW_SCALE = new Vector2(1.3f, 1.3f);

	/// <summary>
	/// 外观（= 图集列号）
	/// </summary>
	public const int LOOK_BROWN = 0;

	public const int LOOK_LEAF = 1;

	public const int LOOK_ZOMBIE = 2;

	/// <summary>
	/// 开罐的锤子：整段 `Hammer.reanim`（R2Ga 烘焙，和「打僵尸」光标同一个场景）
	/// </summary>
	public const string MALLET_SCENE = "res://assets/reanim/battle/hammer/Hammer.scn";

	/// <summary>
	/// 原版 `PlayReanim("anim_open_pot", PLAY_ONCE_AND_HOLD, 0, 40)`，帧 9~16
	/// </summary>
	public static readonly StringName MALLET_ANIM = "Hammer_open_pot";

	/// <summary>
	/// 播放倍率：原版 `mAnimTime` 每 tick 加 `0.01 * 40 / 8`（8 = 该段帧数），帧跨 7 步
	/// → 35 帧 / 秒；reanim 原生 12 fps，所以是 2.917 倍
	/// </summary>
	public const float MALLET_SPEED = 2.917f;

	/// <summary>
	/// 锤子原点 = 格子左上角（原版 `AddReanimation(GridToPixelX, GridToPixelY)`；
	/// 罐子节点原点是格子底边中点，所以要退 `(-40, -101)`）
	/// </summary>
	public static readonly Vector2 MALLET_ANCHOR = new Vector2(-40.0f, -101.0f);

	/// <summary>
	/// 原版 `RENDER_LAYER_TOP`：压在罐子 / 僵尸之上；取 <see cref="RenderLayers.WORLD_MALLET"/>，让给顶层层
	/// </summary>
	public const int MALLET_Z_INDEX = RenderLayers.WORLD_MALLET;

	/// <summary>
	/// 罐子砸开要等锤子挥完（原版是 `mLoopCount > 0` 才开罐）：`anim_open_pot` 7 帧 @ 35 fps ≈ 0.2 秒
	/// </summary>
	public const float SHATTER_SECONDS = 0.22f;

	/// <summary>
	/// 路灯花透视：原版 `mTransparentCounter` 每 tick ±1，封顶 50（100 tick/秒）
	/// </summary>
	public const float REVEAL_PER_SECOND = 100.0f;

	public const float REVEAL_MAX = 50.0f;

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

	private Sprite2D _highlight;

	private Node2D _content;

	private Node2D _hammer;

	private bool _shatter_done = false;

	private float _reveal_counter = 0.0f;

	private bool _mouse_highlighted = false;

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
		ZIndex = RenderLayers.row(lane, RenderLayers.ROW_LADDER);
		_build_art();
	}

	/// <summary>
	/// 进树后再建罐内实物：种子包 / 僵尸动画都要 `_Ready`（`setup()` 时还没 AddChild）
	/// </summary>
	public override void _Ready()
	{
		_build_content();
	}

	public void _build_art()
	{
		_shadow = _make_sprite(SHADOW_TEXTURE, "Shadow", SHADOW_OFFSET);
		if (_shadow != null)
		{
			_shadow.Scale = SHADOW_SCALE;
		}
		_back = _make_sprite(POT_TEXTURE, "Back", BACK_OFFSET);
		// 罐内实物夹在后半罐与前半罐之间（原版 DrawScaryPot 的绘制次序）
		_content = new Node2D
		{
			Name = "Content",
			Position = ART_ORIGIN,
			Visible = false,
		};
		AddChild(_content);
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
		// 悬停高亮：原版对前半罐再用 additive 白色 alpha 196 画一遍（只在没透视时）
		_highlight = new Sprite2D
		{
			Name = "Highlight",
			Texture = _front?.Texture,
			Hframes = ATLAS_COLUMNS,
			Vframes = ATLAS_ROWS,
			Frame = ATLAS_COLUMNS + look,
			Position = FRONT_OFFSET,
			Visible = false,
			Modulate = new Color(1.0f, 1.0f, 1.0f, 196.0f / 255.0f),
			Material = new CanvasItemMaterial
			{
				BlendMode = CanvasItemMaterial.BlendModeEnum.Add,
			},
		};
		AddChild(_highlight);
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
	/// 罐内实物（原版 `DrawScaryPot()` 的 `mTransparentCounter &gt; 0` 分支）
	///
	/// 坐标以罐图左上角为原点：种子包 (23,33) ×0.7；僵尸按类型取缩放与偏移；阳光 (42,62) ×0.5。
	/// </summary>
	public void _build_content()
	{
		if (_content == null)
		{
			return;
		}
		if (kind == "plant")
		{
			_build_seed_content();
		}
		else if (kind == "zombie")
		{
			_build_zombie_content();
		}
		else if (kind == "sun")
		{
			_build_sun_content();
		}
	}

	public void _build_seed_content()
	{
		var card = CardRegistry.find(ModLoader.Instance.registries, plant_id);
		if (card == null)
		{
			Log.Warn($"罐子：植物 {plant_id.ToString()} 没有卡片，透视时画不出种子包");
			return;
		}
		var packet = AssetRegistry.instantiate(ScaryPotDirector.PACKET_SCENE) as SeedPacketWidget;
		if (packet == null)
		{
			Log.Warn("罐子：卡面场景取不到，透视时画不出种子包");
			return;
		}
		packet.Position = new Vector2(23.0f, 33.0f);
		packet.Scale = Vector2.One * 0.7f;
		packet.MouseFilter = Control.MouseFilterEnum.Ignore;
		_content.AddChild(packet);
		if (!packet.setup(0, card))
		{
			packet.QueueFree();
			return;
		}
		packet.set_conveyor_mode();
		_disable_mouse(packet);
	}

	public void _build_zombie_content()
	{
		var registries = ModLoader.Instance.registries;
		if (registries == null)
		{
			return;
		}
		var animator = ZombieRegistry.create_animator(registries, zombie_id);
		if (animator == null)
		{
			Log.Warn($"罐子：僵尸 {zombie_id.ToString()} 没有动画，透视时画不出");
			return;
		}
		var scale = 0.4f;
		var offset = new Vector2(6.0f, 19.0f);
		if (zombie_id == "pvz:football")
		{
			offset = new Vector2(1.0f, 16.0f);
		}
		else if (zombie_id == "pvz:gargantuar" || zombie_id == "pvz:redeye_gargantuar")
		{
			scale = 0.3f;
			offset = new Vector2(15.0f, 26.0f);
		}
		// 原版画的是缓存僵尸图（左上角对齐）；R2GA 的动画根在脚底，这里把脚摆进罐口
		animator.Position = new Vector2(offset.X + 24.0f * scale, 96.0f);
		animator.Scale = Vector2.One * scale;
		_content.AddChild(animator);
		animator.play_idle();
	}

	public void _build_sun_content()
	{
		var root = new Node2D
		{
			Name = "SunPreview",
			Position = new Vector2(42.0f, 62.0f),
			Scale = Vector2.One * 0.5f,
		};
		_content.AddChild(root);
		for (var i = 0; i < Mathf.Max(sun_count, 1); i++)
		{
			var offset = new Vector2(0.0f, 0.0f);
			switch (i)
			{
				case 1:
					offset = new Vector2(3.0f, -20.0f);
					break;
				case 2:
					offset = new Vector2(-6.0f, -10.0f);
					break;
				case 3:
					offset = new Vector2(6.0f, -5.0f);
					break;
				case 4:
					offset = new Vector2(5.0f, -15.0f);
					break;
			}
			var sun = _make_sun_sprites();
			sun.Position = offset;
			root.AddChild(sun);
		}
	}

	/// <summary>
	/// 静态阳光三件套（照 `sun.tscn` 的初始帧；不建真 `Sun`，避免被拾取/自动收集扫到）
	/// </summary>
	public Node2D _make_sun_sprites()
	{
		var root = new Node2D();
		var layers = new (string Path, Vector2 At, float Scale, Color Tint)[]
		{
			("res://pak/reanim/Sun3.png", new Vector2(16.0f, -70.6f), 0.88f, new Color(1, 1, 1, 0.75f)),
			("res://pak/reanim/Sun2.png", new Vector2(-30.6f, -31.4f), 0.8f, new Color(1, 1, 1, 1)),
			("res://pak/reanim/Sun1.png", new Vector2(-14.2f, -14.2f), 0.8f, new Color(1, 1, 1, 1)),
		};
		foreach (var layer in layers)
		{
			var texture = AssetRegistry.get_texture(layer.Path);
			if (texture == null)
			{
				continue;
			}
			root.AddChild(new Sprite2D
			{
				Texture = texture,
				Centered = false,
				Position = layer.At,
				Scale = Vector2.One * layer.Scale,
				Modulate = layer.Tint,
			});
		}
		return root;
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
		if (_highlight != null)
		{
			_highlight.Frame = ATLAS_COLUMNS + look;
		}
	}

	/// <summary>
	/// 路灯花透视：每帧由导演按 3×3 有没有路灯花调（原版 `GridItem::UpdateScaryPot()`）
	/// </summary>
	public void update_lantern(bool lit, float delta)
	{
		if (is_open)
		{
			return;
		}
		var step = REVEAL_PER_SECOND * delta;
		_reveal_counter = lit
			? Mathf.Min(REVEAL_MAX, _reveal_counter + step)
			: Mathf.Max(0.0f, _reveal_counter - step);
		_apply_reveal();
	}

	public void _apply_reveal()
	{
		if (_front != null)
		{
			// 原版 `TodAnimateCurve(0,50,counter,255,58,CURVE_LINEAR)`
			var alpha = Mathf.Lerp(255.0f, 58.0f, _reveal_counter / REVEAL_MAX) / 255.0f;
			_front.Modulate = new Color(1.0f, 1.0f, 1.0f, alpha);
		}
		if (_content != null)
		{
			_content.Visible = _reveal_counter > 0.01f;
		}
		_update_highlight_visibility();
	}

	public void set_mouse_highlight(bool highlighted)
	{
		_mouse_highlighted = highlighted;
		_update_highlight_visibility();
	}

	public void _update_highlight_visibility()
	{
		if (_highlight == null)
		{
			return;
		}
		_highlight.Visible = _mouse_highlighted && !is_open && _reveal_counter <= 0.01f;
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
	/// 砸开：锤子挥下 → 发 `opened`（出内容 / 判完成）→ 碎陶片 + 首效 → 释放自己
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

	/// <summary>
	/// 不摆锤、当帧开罐（小丑连锁 / 巨人砸罐；原版直接调 `ScaryPotterOpenPot()`）
	/// </summary>
	public void open_instant()
	{
		if (is_open)
		{
			return;
		}
		is_open = true;
		_finish_open();
	}

	public void _finish_open()
	{
		if (!IsInstanceValid(this) || !IsInsideTree())
		{
			return;
		}
		// 原版先出内容（AddCoin / AddZombieInRow / 阳光）→ GridItemDie → 判完成，最后才响音效、撒粒子
		EmitSignal(SignalName.opened, this);
		_shatter();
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
			Position = MALLET_ANCHOR,
			ZIndex = MALLET_Z_INDEX,
		};
		AddChild(_hammer);
		var animator = new ReanimAnimator { Name = "Animator" };
		if (!animator.setup_scene(MALLET_SCENE, "Hammer"))
		{
			animator.Free();
			Log.Error($"罐子：取不到锤子场景 {MALLET_SCENE}");
			return;
		}
		_hammer.AddChild(animator);
		animator.play(MALLET_ANIM, false, MALLET_SPEED);
		_safe_sfx(SWING_SFX);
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
		if (_highlight != null)
		{
			_highlight.Visible = false;
		}
		if (_content != null)
		{
			_content.Visible = false;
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
			// 原版 `AddTodParticle(aXPos + 20, aYPos, ...)`：aXPos 是格子左沿，aYPos 是格子上沿
			TodParticle.spawn(parent, Position + new Vector2(-20.0f, -FRAME_SIZE.Y), _shatter_definition());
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

	public void _disable_mouse(Node node)
	{
		if (node is Control control)
		{
			control.MouseFilter = Control.MouseFilterEnum.Ignore;
		}
		foreach (Node child in node.GetChildren())
		{
			_disable_mouse(child);
		}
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
