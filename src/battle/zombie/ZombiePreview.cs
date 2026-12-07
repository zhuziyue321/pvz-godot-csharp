using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 开场「展示僵尸」：照 `../stabledecompile-master/Lawn/CutScene.cpp` 的
/// `PlaceStreetZombies()` / `FindAndPlaceZombie()` / `FindPlaceForStreetZombies()` /
/// `CanZombieGoInGridSpot()` / `PlaceAZombie()` 把本关出怪表摆到街道上。
///
/// 数据：`ZombieSpawner` 开场预生成的整关出怪表（= 原版 `mZombiesInWave`），
/// 不是「关卡允许表」也不是「只摆 3 只」：
///   · 统计每种僵尸的实际数量，按预览容量（10 / 小鬼关 15 / 浓雾·迷你 boss 18）折算预览只数；
///   · 旗帜 / 雪人 / 雪橇按原版规则跳过（雪橇只在雪橇小游戏里预览，本作还没接模式）；
///   · 泳池关只要出过普僵 / 铁桶，就补 1 只鸭子救生圈（原版 `ZOMBIE_DUCKY_TUBE`）。
///
/// 摆法：5x5 街道格子；2x2 巨人先占位、冰车只能落在最右列、蹦极固定 (0,0)；
/// 落点含原版随机抖动、屋顶 / 冰车 / 冰橇 / 蹦极 / 气球特例；渲染顺序照
/// `mRenderOrder = (gridX % 2) * 2 + gridY * 4`。
///
/// 比例适配（本作 1066x600 16:9 视口）：
/// 原版镜头右移后看到的棋盘范围是 380..1180（宽 800），本作同样的停靠点看到
/// 114..1180（宽 1066）。所以把**原版可见画面按宽度等比铺到本作可见画面**：
///   x' = 本作可见左沿 + (x - 380) * (视口宽 / 800)，y' = y * (视口高 / 600)
/// 街道 / 屋顶 / 蹦极 / 冰橇相对背景的位置都不变，只是把 4:3 的横向构图拉到 16:9
/// （街道格间距 30 也一起放大，和原版一样允许右侧僵尸被屏幕右沿裁掉一点）。
/// 僵尸本体尺寸不变 —— 必须和场上真僵尸一样大。
///
/// 与原版的差异：
///   · 冰橇预览的 3 名「同车僵尸」没建（本作连雪橇小游戏都没有，这条分支走不到）；
///   · 蹦极只播 `drop` 动画，原版的上下浮动高度（`PHASE_BUNGEE_CUTSCENE`）未移植；
///   · 僵尸不参与战斗：只建 `ZombieAnimator` + 影子；动作照原版 `Zombie::LoadReanim()`
///     的 `!IsOnBoard()` 分支播 `idle2` / `idle`（棋盘上的僵尸才播 walk，预览不是）。
///
/// 移植自 `src/battle/zombie/zombie_preview.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombiePreview : Node2D
{
	/// <summary>
	/// 街道格 5x5（原版 `bool aZombieGrid[5][5]`）
	/// </summary>
	public const int GRID_SIZE = 5;

	/// <summary>
	/// 原版 `STREET_ZOMBIE_START_X` / `STREET_ZOMBIE_GRID_SIZE_X`（控制台口径）
	/// </summary>
	public const float ORIGIN_X = 1030.0f;

	public const float STEP_X = 30.0f;

	/// <summary>
	/// 原版 `STREET_ZOMBIE_START_Y` / `STREET_ZOMBIE_GRID_SIZE_Y`
	/// </summary>
	public const float ORIGIN_Y = 70.0f;

	public const float STEP_Y = 90.0f;

	/// <summary>
	/// 奇数列下移 30（原版 `if (theGridX % 2 == 1) mPosY += 30`）
	/// </summary>
	public const float ODD_COLUMN_Y = 30.0f;

	/// <summary>
	/// 屋顶口径（`STREET_ZOMBIE_ROOF_START_X` / `STREET_ZOMBIE_ROOF_OFFSET`）
	/// </summary>
	public const float ROOF_START_X = 900.0f;

	public const float ROOF_OFFSET = 30.0f;

	/// <summary>
	/// 原版 `WIDESCREEN_OFFSETX = -240`：蹦极 x = gridX * 50 + 950 - (-240) / 2
	/// </summary>
	public const float WIDESCREEN_OFFSET_X = -240.0f;

	/// <summary>
	/// 冰橇落点（原版写死）
	/// </summary>
	public static readonly Vector2 BOBSLED_POS = new Vector2(1105.0f, 480.0f);

	/// <summary>
	/// 蹦极落 y（原版写死）
	/// </summary>
	public const float BUNGEE_Y = 50.0f;

	/// <summary>
	/// 比例适配：原版镜头右移后的可见棋盘范围（`BOARD_IMAGE_WIDTH_OFFSET - BOARD_WIDTH = 380` 起，
	/// 宽 800）；本作按宽度等比映射到实际视口
	/// </summary>
	public const float ORIGINAL_VIEW_LEFT = 380.0f;

	public const float ORIGINAL_VIEW_WIDTH = 800.0f;

	/// <summary>
	/// 预览容量（原版 `aPreviewCapacity`）
	/// </summary>
	public const int CAPACITY = 10;

	public const int CAPACITY_LITTLE_TROUBLE = 15;

	public const int CAPACITY_BIG = 18;

	/// <summary>
	/// 2x2 大僵尸（原版 `Is2x2Zombie`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> BIG_ZOMBIE_IDS = new Godot.Collections.Array<StringName> { "pvz:gargantuar", "pvz:redeye_gargantuar" };

	public static readonly StringName ZOMBIE_FLAG = "pvz:flag";

	public static readonly StringName ZOMBIE_YETI = "pvz:yeti";

	public static readonly StringName ZOMBIE_BOBSLED = "pvz:bobsled";

	public static readonly StringName ZOMBIE_ZAMBONI = "pvz:zamboni";

	public static readonly StringName ZOMBIE_BUNGEE = "pvz:bungee";

	public static readonly StringName ZOMBIE_BALLOON = "pvz:balloon";

	public static readonly StringName ZOMBIE_POLE_VAULTER = "pvz:pole_vaulter";

	public static readonly StringName ZOMBIE_DUCKY_TUBE = "pvz:ducky_tube";

	/// <summary>
	/// 泳池关「有普僵 / 铁桶就补鸭子圈」的判据（原版 NORMAL / PEA_HEAD / PAIL；本作没有豌豆头）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> DUCKY_TRIGGER_IDS = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:bucket" };

	/// <summary>
	/// 预览动作（原版 `Zombie::LoadReanim()` 的 `!IsOnBoard()` 分支）
	///
	/// 不在棋盘上的僵尸（预览 `fromWave = -2`）**不播走路**：75% 播 `idle2`（12~24 fps），
	/// 否则播 `idle`（12~18 fps），并且把 `mAnimTime` 随机丢到 0~0.99 秒（相位错开）。
	/// R2GA 动画按 reanim 12 fps 生成，播放倍率 = 帧率 / 12。
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	public static readonly Vector2 IDLE2_FPS = new Vector2(12.0f, 24.0f);

	public static readonly Vector2 IDLE_FPS = new Vector2(12.0f, 18.0f);

	public const float START_PHASE_MAX = 0.99f;

	/// <summary>
	/// `ZombieInitialize()` 在 `LoadReanim()` 之后覆盖动作 / 帧率的类型（预览会走到非棋盘分支）
	/// 形如 `id: [动作后缀, 帧率]`；冰车只有 `drive`，蹦极无条件 `drop` @24，投石车非棋盘 `idle` @8。
	/// </summary>
	public static readonly GodotDictionary PREVIEW_OVERRIDES = new GodotDictionary
	{
		{ (Variant)"pvz:zomboni", (Variant)new GodotArray { (Variant)"drive", (Variant)12.0f } },
		{ (Variant)"pvz:bungee", (Variant)new GodotArray { (Variant)"drop", (Variant)24.0f } },
		{ (Variant)"pvz:catapult", (Variant)new GodotArray { (Variant)"idle", (Variant)8.0f } },
	};

	/// <summary>
	/// 本场管理器（取注册表 / 地图 / 关卡参数）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 镜头停靠点（比例适配算可见街道带用）
	/// </summary>
	private BattleCamera _camera = null;

	/// <summary>
	/// 当前视口尺寸（画布坐标，1066x600）
	/// </summary>
	private Vector2 _view_size = new Vector2(1066.0f, 600.0f);

	/// <summary>
	/// 本作镜头右移后可见画面左沿（棋盘坐标），即原版 380 映射到的位置
	/// </summary>
	private float _view_left = 0.0f;

	/// <summary>
	/// 横向缩放：视口宽 / 原版 800
	/// </summary>
	private float _scale_x = 1.0f;

	/// <summary>
	/// 纵向缩放：视口高 / 原版 600（keep_height 下恒为 1）
	/// </summary>
	private float _scale_y = 1.0f;

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 每只预览僵尸的根节点（影子 + 动画），`clear()` 统一释放
	/// </summary>
	private Godot.Collections.Array<Node2D> _roots = new Godot.Collections.Array<Node2D> {  };

	/// <summary>
	/// 接管一场战斗；`view_size` 传画布尺寸（`BattleScreen.size`）
	/// </summary>
	public bool setup(BattleManager manager, BattleCamera camera, Vector2 view_size)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:110");
	}

	/// <summary>
	/// 按整关出怪表摆预览；返回实际摆出的只数（0 = 本关没有可预览的僵尸）
	/// </summary>
	public int build(Godot.Collections.Array<StringName> all_ids)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:122");
	}

	/// <summary>
	/// 收掉所有预览僵尸
	/// </summary>
	public void clear()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:152");
	}

	/// <summary>
	/// 当前摆出的预览只数
	/// </summary>
	public int get_count()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:160");
	}

	#region 统计 / 放置

	/// <summary>
	/// 统计出怪表里每种可预览僵尸的数量；返回 `{total, counts}`
	///
	/// 照原版：旗帜 / 雪人（非浓雾）/ 雪橇（非雪橇小游戏）跳过且不计入 total；
	/// 蹦极 / 雪橇的种类计数封顶 1，但 total 仍按实际只数累加。
	/// </summary>
	public GodotDictionary _count_types(Godot.Collections.Array<StringName> all_ids)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:169");
	}

	/// <summary>
	/// 已登记顺序（= `ZombieData.ZOMBIES` 顺序，原版按 enum 顺序遍历）
	/// </summary>
	public Godot.Collections.Array<StringName> _ordered_ids(GodotDictionary counts)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:190");
	}

	/// <summary>
	/// 预览容量（原版 `aPreviewCapacity`）
	/// </summary>
	public int _preview_capacity()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:204");
	}

	/// <summary>
	/// 找一个能站这只僵尸的街道格并落位（原版 `FindAndPlaceZombie()`）
	/// </summary>
	public void _find_and_place(StringName zombie_id, GodotArray grid)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:213");
	}

	/// <summary>
	/// 找空位（原版 `FindPlaceForStreetZombies()`）：蹦极固定 (0,0)，其余在合法格里等权抽
	/// </summary>
	public Vector2I _find_place(StringName zombie_id, GodotArray grid)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:229");
	}

	/// <summary>
	/// 这一格放不放得下（原版 `CanZombieGoInGridSpot()`，逐条照抄）
	/// </summary>
	public bool _can_go_in_grid_spot(StringName zombie_id, int grid_x, int grid_y, GodotArray grid)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:244");
	}

	/// <summary>
	/// 落一只（原版 `PlaceAZombie()`）：原版坐标先算完，再经 `_project()` 做比例适配
	/// </summary>
	public void _place(StringName zombie_id, int grid_x, int grid_y)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:276");
	}

	/// <summary>
	/// 比例适配：原版可见画面坐标 → 本作可见画面坐标
	///
	/// x 按「本作可见左沿 + (原版 x - 380) * 视口宽 / 800」铺开；y 按视口高 / 600 缩放。
	/// </summary>
	public Vector2 _project(Vector2 original)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:314");
	}

	/// <summary>
	/// 算映射：原版镜头停靠点看到的画面 → 本作镜头停靠点看到的画面
	/// </summary>
	public void _compute_layout()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:320");
	}

	/// <summary>
	/// 建空的 5x5 占用表（`grid[x][y]`）
	/// </summary>
	public GodotArray _make_grid()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:330");
	}

	#endregion

	#region 建节点

	/// <summary>
	/// 建一只预览僵尸：影子 + 动画，挂在本层（坐标为棋盘坐标）
	/// </summary>
	public void _spawn(StringName zombie_id, Vector2 at, int order)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:343");
	}

	/// <summary>
	/// 预览僵尸的动作由原版 `LoadReanim()` 的 `!IsOnBoard()` 分支决定：
	/// 待机（`idle2` / `idle`）+ 随机帧率 + 随机相位。**不要统一播 walk** ——
	/// walk 是棋盘上（`IsOnBoard()`）僵尸的动作，预览僵尸站着不动，播 walk 会原地迈步。
	/// </summary>
	public void _play_preview_anim(ZombieAnimator animator)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:381");
	}

	/// <summary>
	/// 取预览动作与帧率：`[完整动画名, 帧率]`；空名 = 原版两种待机都没有（什么都不播）
	/// </summary>
	public GodotArray _preview_anim(ZombieDef def)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:394");
	}

	#endregion

	#region 关卡 / 场景判据

	public int _adventure_level()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:410");
	}

	public bool _is_big(StringName zombie_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:414");
	}

	public bool _has_any(GodotDictionary counts, Godot.Collections.Array<StringName> ids)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:418");
	}

	public bool _is_night()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:425");
	}

	public bool _is_pool_stage()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:429");
	}

	public bool _is_roof_stage()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:433");
	}

	public bool _is_fog_stage()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:437");
	}

	/// <summary>
	/// 原版 `IsStormyNightLevel()`：关卡数据 `has_storm`（冒险 4-10）
	/// </summary>
	public bool _is_stormy_night()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:442");
	}

	/// <summary>
	/// 原版 `IsMiniBossLevel()`：关卡数据 `is_mini_boss`（1-10 / 2-10 / 3-10 / 4-10）
	/// </summary>
	public bool _is_mini_boss()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:447");
	}

	/// <summary>
	/// 原版 `IsLittleTroubleLevel()`：关卡数据 `is_little_trouble`（3-5 / 迷你游戏「小小大僵尸」）
	/// </summary>
	public bool _is_little_trouble()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:452");
	}

	/// <summary>
	/// 本关僵尸缩放（`BattleLevel.zombie_scale`）：预览与场上同一份口径
	/// </summary>
	public float _zombie_scale()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:457");
	}

	/// <summary>
	/// 原版 `GAMEMODE_CHALLENGE_BOBSLED_BONANZA`：本作还没接小游戏模式，冒险里一律 false
	/// </summary>
	public bool _is_bobsled_bonanza()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:464");
	}

	/// <summary>
	/// 原版 `CanShowAlmanac()`：通关一轮或当前关卡 &gt;= 15；本作图鉴常驻，按关卡进度判
	/// </summary>
	public bool _can_show_almanac()
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:469");
	}

	/// <summary>
	/// 原版 `Rand(n)`：0..n-1 的整数
	/// </summary>
	public int _rand(int count)
	{
		throw new NotImplementedException("TODO 移植 src/battle/zombie/zombie_preview.gd:474");
	}

	#endregion
}
