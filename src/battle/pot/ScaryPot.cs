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
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:84");
	}

	public void _build_art()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:98");
	}

	public Sprite2D _make_sprite(string path, string node_name, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:116");
	}

	/// <summary>
	/// 换外观（原版 `ScaryPotterChangePotType()`：把提示罐刷成绿叶）
	/// </summary>
	public void set_look(int pot_look)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:130");
	}

	/// <summary>
	/// 砸罐判定框（棋盘坐标，格子底边中点为原点）
	/// </summary>
	public Rect2 get_board_rect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:139");
	}

	/// <summary>
	/// 罐子占的格子
	/// </summary>
	public Vector2I get_cell()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:144");
	}

	/// <summary>
	/// 砸开：锤子挥下 → 碎陶片 → 发 `opened` → 释放自己
	///
	/// 调用方（`ScaryPotDirector`）不要 await：这里用 Tween 排「锤子落下」那一拍，
	/// 到点回调 `_finish_open()`；`is_open` 在起手就置上，防连点。
	/// </summary>
	public void open()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:152");
	}

	public void _finish_open()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:162");
	}

	public void _play_hammer()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:170");
	}

	public Sprite2D _make_hammer_sprite(string path, string node_name, Vector2 at)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:194");
	}

	/// <summary>
	/// 罐子消失 + 碎陶片（原版 `PARTICLE_VASE_SHATTER` / `VaseShatterLeaf` / `VaseShatterZombie`）
	/// </summary>
	public void _shatter()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:210");
	}

	public GodotDictionary _shatter_definition()
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:230");
	}

	public void _safe_sfx(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/pot/scary_pot.gd:260");
	}
}
