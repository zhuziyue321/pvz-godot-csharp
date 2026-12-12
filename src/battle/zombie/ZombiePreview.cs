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
///   · 旗帜 / 雪人 / 雪橇按原版规则跳过（雪橇只在迷你游戏「全面冻结」里预览，见 `_is_bobsled_bonanza()`）；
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
///   · 冰橇预览的同车 3 名队员没建（预览只画 1 辆，见 `模块/迷你游戏-全面冻结.md` §4）；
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

	public static readonly StringName ZOMBIE_ZAMBONI = "pvz:zomboni";

	public static readonly StringName ZOMBIE_BUNGEE = "pvz:bungee";

	public static readonly StringName ZOMBIE_BALLOON = "pvz:balloon";

	public static readonly StringName ZOMBIE_POLE_VAULTER = "pvz:pole_vaulter";

	public static readonly StringName ZOMBIE_DUCKY_TUBE = "pvz:ducky_tube";

	/// <summary>
	/// 泳池关「有普僵 / 豌豆头 / 铁桶就补鸭子圈」的判据（原版 `CutScene.cpp` 的
	/// `aZombieTypeCount[ZOMBIE_NORMAL] || [ZOMBIE_PEA_HEAD] || [ZOMBIE_PAIL]`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> DUCKY_TRIGGER_IDS = new Godot.Collections.Array<StringName> { "pvz:normal", "pvz:pea_head", "pvz:bucket" };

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
	/// 渐进摆放的待建清单（格位已在 [method build_progressive] 里定好，只剩建节点）
	/// </summary>
	private readonly System.Collections.Generic.List<(Vector2I cell, StringName id)> _pending_spawns = new();

	/// <summary>
	/// 接管一场战斗；`view_size` 传画布尺寸（`BattleScreen.size`）
	/// </summary>
	/// <summary>
	/// 接管一场战斗；`view_size` 传画布尺寸（`BattleScreen.size`）
	/// </summary>
	public bool setup(BattleManager manager, BattleCamera camera, Vector2 view_size)
	{
		if (manager == null || manager.get_map() == null)
		{
			Log.Error("僵尸预览：战斗管理器或地图为空，无法建立");
			return false;
		}
		_manager = manager;
		_camera = camera;
		_view_size = view_size;
		_rng ??= new RandomNumberGenerator();
		_rng.Randomize();
		SetProcess(false);
		return true;
	}

	/// <summary>
	/// 按整关出怪表摆预览（**一次摆完**）；返回实际摆出的只数（0 = 本关没有可预览的僵尸）
	///
	/// 规划走 [method build_progressive]（同一份逻辑，别复制两遍），只是当场把待建清单清空。
	/// 战斗里用渐进版（见 `BattleScreen.show_zombie_preview()`），这个同步版留给模组 / 探针。
	/// </summary>
	public int build(Godot.Collections.Array<StringName> all_ids)
	{
		if (build_progressive(all_ids) <= 0)
		{
			return 0;
		}
		while (_pending_spawns.Count > 0)
		{
			var next = _pending_spawns[0];
			_pending_spawns.RemoveAt(0);
			_place(next.id, next.cell.X, next.cell.Y);
		}
		SetProcess(false);
		return _roots.Count;
	}

	/// <summary>
	/// 渐进摆放：规划与 [method build] 完全一致（顺序、格位都不变），只是**建节点拆成每帧一只**
	///
	/// 建一只预览僵尸约 40 ms（动画场景已在缓存里也这样），九只一起建就是一帧 350 ms 的硬卡。
	/// 开场镜头要 1.5 秒后才右移，那之前僵尸都在画面外，边出帧边建看不出来。
	/// 返回**计划**只数（不是已建只数）；建完自己 `SetProcess(false)`。
	/// </summary>
	public int build_progressive(Godot.Collections.Array<StringName> all_ids)
	{
		clear();
		if (_manager == null)
		{
			return 0;
		}
		if (_manager.level != null && _manager.level.is_final_boss)
		{
			return 0;
		}
		// 隐形战争：原版预览 `PlaceAZombie()` 建的是真 `Zombie`，`Zombie::Draw()` 整只 return，
		// 镜头照样右移但街上一只都看不见。本作预览只建动画节点、走不到 `Zombie.body_hidden`
		// （见 `模块/迷你游戏-隐形战争.md` §2），所以干脆一只都不建：右移 / 停留仍由
		// `BattleEventShowZombie` 自己走时长，与「看不见」的表现一致。
		if (_manager.level != null && _manager.level.zombies_invisible)
		{
			return 0;
		}
		var summary = _count_types(all_ids);
		var total = summary["total"].AsInt32();
		var counts = summary["counts"].AsGodotDictionary();
		if (total <= 0 || counts.Count == 0)
		{
			return 0;
		}
		_compute_layout();
		var capacity = _preview_capacity();
		var grid = _make_grid();
		var ordered = _ordered_ids(counts);
		// 原版先摆大体型（2x2 巨人 / 冰车），再摆其余
		foreach (var zombie_id in ordered)
		{
			if (_is_big(zombie_id) || zombie_id == ZOMBIE_ZAMBONI)
			{
				_reserve(zombie_id, grid);
			}
		}
		foreach (var zombie_id in ordered)
		{
			if (_is_big(zombie_id) || zombie_id == ZOMBIE_ZAMBONI)
			{
				continue;
			}
			var count = counts[zombie_id].AsInt32();
			var preview_count = Mathf.Clamp((int)((float)count * capacity / total), 1, count);
			for (var i = 0; i < preview_count; i++)
			{
				_reserve(zombie_id, grid);
			}
		}
		SetProcess(_pending_spawns.Count > 0);
		return _pending_spawns.Count;
	}

	/// <summary>
	/// 定格位、把「建这只」排进待建清单（格位搜索与 [method _find_and_place] 同序，所以布局不变）
	/// </summary>
	private void _reserve(StringName zombie_id, GodotArray grid)
	{
		var cell = _find_place(zombie_id, grid);
		if (zombie_id != ZOMBIE_BUNGEE)
		{
			SetCell(grid, cell.X, cell.Y, true);
		}
		if (_is_big(zombie_id))
		{
			SetCell(grid, cell.X - 1, cell.Y, true);
			SetCell(grid, cell.X, cell.Y - 1, true);
			SetCell(grid, cell.X - 1, cell.Y - 1, true);
		}
		_pending_spawns.Add((cell, zombie_id));
		// 蹦极狂欢：同一行再补两只（原版 `IsBungeeBlitzLevel()`）
		if (zombie_id == ZOMBIE_BUNGEE && _manager.level != null && _manager.level.is_bungee_blitz)
		{
			_pending_spawns.Add((new Vector2I(1, cell.Y), ZOMBIE_BUNGEE));
			_pending_spawns.Add((new Vector2I(2, cell.Y), ZOMBIE_BUNGEE));
		}
	}

	public override void _Process(double delta)
	{
		if (_pending_spawns.Count == 0)
		{
			SetProcess(false);
			return;
		}
		var next = _pending_spawns[0];
		_pending_spawns.RemoveAt(0);
		if (_manager != null && _manager.registries != null)
		{
			_place(next.id, next.cell.X, next.cell.Y);
		}
		if (_pending_spawns.Count == 0)
		{
			SetProcess(false);
		}
	}

	/// <summary>
	/// 收掉所有预览僵尸
	/// </summary>
	public void clear()
	{
		_pending_spawns.Clear();
		SetProcess(false);
		foreach (var root in _roots)
		{
			if (IsInstanceValid(root))
			{
				root.QueueFree();
			}
		}
		_roots.Clear();
	}

	/// <summary>
	/// 当前摆出的预览只数
	/// </summary>
	public int get_count()
	{
		return _roots.Count;
	}

	#region 统计 / 放置

	/// <summary>
	/// 统计出怪表里每种可预览僵尸的数量；返回 `{total, counts}`
	///
	/// 照原版：旗帜 / 雪人（非浓雾）/ 雪橇（非雪橇小游戏）跳过且不计入 total；
	/// 蹦极 / 雪橇的种类计数封顶 1，但 total 仍按实际只数累加。
	/// 坚不可摧在统计之后把所有允许出怪的类型补到至少 1 只（原版 `IsLastStand()` 分支）。
	/// </summary>
	public GodotDictionary _count_types(Godot.Collections.Array<StringName> all_ids)
	{
		var counts = new GodotDictionary();
		var total = 0;
		foreach (var zombie_id in all_ids)
		{
			if (zombie_id == ZOMBIE_FLAG)
			{
				continue;
			}
			if (zombie_id == ZOMBIE_YETI && !_is_stormy_night())
			{
				continue;
			}
			if (zombie_id == ZOMBIE_BOBSLED && !_is_bobsled_bonanza())
			{
				continue;
			}
			counts[zombie_id] = (counts.ContainsKey(zombie_id) ? counts[zombie_id].AsInt32() : 0) + 1;
			if (zombie_id == ZOMBIE_BUNGEE || zombie_id == ZOMBIE_BOBSLED)
			{
				counts[zombie_id] = 1;
			}
			total += 1;
		}
		// 坚不可摧：除雪人外，所有允许出怪的类型至少计 1 只（原版 `CutScene.cpp:584` 的
		// `IsLastStand()` 分支；这一步不补 total，所以各型比例照原版口径略偏）
		if (_is_last_stand())
		{
			foreach (var zombie_id in _allowed_zombie_ids())
			{
				if (zombie_id == ZOMBIE_YETI)
				{
					continue;
				}
				var current = counts.ContainsKey(zombie_id) ? counts[zombie_id].AsInt32() : 0;
				counts[zombie_id] = Math.Max(current, 1);
			}
		}
		// 泳池关：出过普僵 / 铁桶就补一只鸭子圈（原版同序，且不计入 total）
		if (_is_pool_stage() && _has_any(counts, DUCKY_TRIGGER_IDS))
		{
			counts[ZOMBIE_DUCKY_TUBE] = 1;
		}
		return new GodotDictionary { { "total", total }, { "counts", counts } };
	}

	/// <summary>
	/// 已登记顺序（= `ZombieData.ZOMBIES` 顺序，原版按 enum 顺序遍历）
	/// </summary>
	public Godot.Collections.Array<StringName> _ordered_ids(GodotDictionary counts)
	{
		var ordered = new Godot.Collections.Array<StringName>();
		if (_manager.registries != null)
		{
			foreach (var zombie_id in ZombieRegistry.get_registered_ids(_manager.registries))
			{
				if (counts.ContainsKey(zombie_id))
				{
					ordered.Add(zombie_id);
				}
			}
		}
		// 注册表里没有的（模组数据缺登记）退到最后，别让它们悄悄消失
		foreach (var key in counts.Keys)
		{
			var zombie_id = key.AsStringName();
			if (!ordered.Contains(zombie_id))
			{
				ordered.Add(zombie_id);
			}
		}
		return ordered;
	}

	/// <summary>
	/// 预览容量（原版 `aPreviewCapacity`）
	/// </summary>
	public int _preview_capacity()
	{
		if (_is_little_trouble())
		{
			return CAPACITY_LITTLE_TROUBLE;
		}
		// 原版写的是 `(IsStormyNightLevel() && IsAdventureMode()) || IsMiniBossLevel()`：
		// 迷你游戏「暴雨之夜」不算冒险模式，容量仍是 10
		if ((_is_stormy_night() && _adventure_level() > 0) || _is_mini_boss())
		{
			return CAPACITY_BIG;
		}
		return CAPACITY;
	}

	/// <summary>
	/// 找一个能站这只僵尸的街道格并落位（原版 `FindAndPlaceZombie()`）
	/// </summary>
	public void _find_and_place(StringName zombie_id, GodotArray grid)
	{
		var cell = _find_place(zombie_id, grid);
		if (zombie_id != ZOMBIE_BUNGEE)
		{
			SetCell(grid, cell.X, cell.Y, true);
		}
		if (_is_big(zombie_id))
		{
			SetCell(grid, cell.X - 1, cell.Y, true);
			SetCell(grid, cell.X, cell.Y - 1, true);
			SetCell(grid, cell.X - 1, cell.Y - 1, true);
		}
		_place(zombie_id, cell.X, cell.Y);
		// 蹦极狂欢：同一行再补两只（原版 `IsBungeeBlitzLevel()`）
		if (zombie_id == ZOMBIE_BUNGEE && _manager.level != null && _manager.level.is_bungee_blitz)
		{
			_place(ZOMBIE_BUNGEE, 1, cell.Y);
			_place(ZOMBIE_BUNGEE, 2, cell.Y);
		}
	}

	/// <summary>
	/// 找空位（原版 `FindPlaceForStreetZombies()`）：蹦极固定 (0,0)，其余在合法格里等权抽
	/// </summary>
	public Vector2I _find_place(StringName zombie_id, GodotArray grid)
	{
		if (zombie_id == ZOMBIE_BUNGEE)
		{
			return Vector2I.Zero;
		}
		var picks = new System.Collections.Generic.List<Vector2I>();
		for (var grid_x = 0; grid_x < GRID_SIZE; grid_x++)
		{
			for (var grid_y = 0; grid_y < GRID_SIZE; grid_y++)
			{
				if (_can_go_in_grid_spot(zombie_id, grid_x, grid_y, grid))
				{
					picks.Add(new Vector2I(grid_x, grid_y));
				}
			}
		}
		if (picks.Count == 0)
		{
			// 原版 `TodTrace("No place for street zombie!!")` + 回落到 (2,2)
			return new Vector2I(2, 2);
		}
		return picks[_rng.RandiRange(0, picks.Count - 1)];
	}

	/// <summary>
	/// 这一格放不放得下（原版 `CanZombieGoInGridSpot()`，逐条照抄）
	/// </summary>
	public bool _can_go_in_grid_spot(StringName zombie_id, int grid_x, int grid_y, GodotArray grid)
	{
		if (GetCell(grid, grid_x, grid_y))
		{
			return false;
		}
		if (_is_big(zombie_id))
		{
			if (grid_x == 0 || grid_y == 0)
			{
				return false;
			}
			if (GetCell(grid, grid_x - 1, grid_y) || GetCell(grid, grid_x, grid_y - 1)
				|| GetCell(grid, grid_x - 1, grid_y - 1))
			{
				return false;
			}
		}
		if (grid_x == GRID_SIZE - 1)
		{
			if (grid_y == 0)
			{
				return false;
			}
		}
		else
		{
			if (zombie_id == ZOMBIE_ZAMBONI)
			{
				return false;
			}
			if (grid_x == 0 && _is_pool_stage())
			{
				return false;
			}
		}
		if (_is_roof_stage() && grid_x == 0 && grid_y == 0)
		{
			return false;
		}
		if (grid_x == GRID_SIZE - 1 && _is_fog_stage() && zombie_id == ZOMBIE_BALLOON)
		{
			return false;
		}
		if (_is_big(zombie_id) || zombie_id == ZOMBIE_ZAMBONI
			|| zombie_id == ZOMBIE_BOBSLED || zombie_id == ZOMBIE_POLE_VAULTER)
		{
			if (grid_x == 0)
			{
				return false;
			}
			if (grid_x == 1 && (_is_pool_stage() || grid_y == 0))
			{
				return false;
			}
		}
		return true;
	}

	private static bool GetCell(GodotArray grid, int x, int y)
	{
		return grid[x].AsGodotArray()[y].AsBool();
	}

	private static void SetCell(GodotArray grid, int x, int y, bool value)
	{
		var column = grid[x].AsGodotArray();
		column[y] = value;
	}

	/// <summary>
	/// 落一只（原版 `PlaceAZombie()`）：原版坐标先算完，再经 `_project()` 做比例适配
	/// </summary>
	public void _place(StringName zombie_id, int grid_x, int grid_y)
	{
		var x = grid_x * STEP_X + (_is_roof_stage() ? ROOF_START_X : ORIGIN_X);
		var y = grid_y * STEP_Y + ORIGIN_Y;
		if (grid_x % 2 == 1)
		{
			y += ODD_COLUMN_Y;
		}
		if (_is_roof_stage())
		{
			y -= (grid_y * 2 - grid_x * 7) + ROOF_OFFSET;
			x -= 5.0f;
		}
		var order = (grid_x % 2) * 2 + grid_y * 4;
		if (zombie_id == ZOMBIE_ZAMBONI)
		{
			y -= 10.0f;
			x -= 30.0f;
		}
		else if (_is_little_trouble())
		{
			y += _rand(50) - 25;
			x += _rand(50) - 25;
		}
		else if (_is_big(zombie_id))
		{
			x += _rand(15) - 20;
		}
		else if (grid_y == GRID_SIZE - 1 && _can_show_almanac())
		{
			x += _rand(15);
		}
		else
		{
			y += _rand(15);
			x += _rand(15);
		}
		if (zombie_id == ZOMBIE_BUNGEE)
		{
			order = -1;
			x = grid_x * 50.0f + 950.0f - WIDESCREEN_OFFSET_X / 2.0f;
			y = BUNGEE_Y;
		}
		else if (zombie_id == ZOMBIE_BOBSLED)
		{
			order = 1000;
			x = BOBSLED_POS.X;
			y = BOBSLED_POS.Y;
		}
		else if (zombie_id == ZOMBIE_BALLOON)
		{
			y -= 30.0f;
		}
		_spawn(zombie_id, _project(new Vector2(x, y)), order);
	}

	/// <summary>
	/// 比例适配：原版可见画面坐标 → 本作可见画面坐标
	///
	/// x 按「本作可见左沿 + (原版 x - 380) * 视口宽 / 800」铺开；y 按视口高 / 600 缩放。
	/// </summary>
	public Vector2 _project(Vector2 original)
	{
		return new Vector2(_view_left + (original.X - ORIGINAL_VIEW_LEFT) * _scale_x,
			original.Y * _scale_y);
	}

	/// <summary>
	/// 算映射：原版镜头停靠点看到的画面 → 本作镜头停靠点看到的画面
	/// </summary>
	public void _compute_layout()
	{
		_view_left = 0.0f;
		if (_camera != null)
		{
			_view_left = _camera.get_look_zombie_position().X - _manager.get_map().get_battle_origin().X;
		}
		_scale_x = _view_size.X / ORIGINAL_VIEW_WIDTH;
		_scale_y = BattleMap.BOARD_SIZE.Y > 0.0f ? _view_size.Y / BattleMap.BOARD_SIZE.Y : 1.0f;
	}

	/// <summary>
	/// 建空的 5x5 占用表（`grid[x][y]`）
	/// </summary>
	public GodotArray _make_grid()
	{
		var grid = new GodotArray();
		for (var x = 0; x < GRID_SIZE; x++)
		{
			var column = new GodotArray();
			for (var y = 0; y < GRID_SIZE; y++)
			{
				column.Add(false);
			}
			grid.Add(column);
		}
		return grid;
	}

	#endregion

	#region 建节点

	/// <summary>
	/// 建一只预览僵尸：影子 + 动画，挂在本层（坐标为棋盘坐标）
	/// </summary>
	public void _spawn(StringName zombie_id, Vector2 at, int order)
	{
		if (_manager.registries == null)
		{
			Log.Error($"僵尸预览：注册表为空，{zombie_id} 无法建立");
			return;
		}
		var animator = ZombieRegistry.create_animator(_manager.registries, zombie_id);
		if (animator == null)
		{
			return;
		}
		var root = new Node2D
		{
			Name = $"Preview_{zombie_id.ToString().Replace("pvz:", "")}_{_roots.Count}",
			Position = at,
			ZIndex = order,
		};
		// 小小大僵尸：预览里的僵尸也照场上缩到 0.5（原版预览建的是真 `Zombie`，同一个 `mScaleZombie`）
		var body_scale = _zombie_scale();
		// 原版预览 `PlaceAZombie()` 建的是真 `Zombie`，`GetDrawPos()` 的按类型贴图偏移也跟着生效
		// （冰车 `(68,-23)`、投石车 `(-25,-18)`、撑杆跳 `(-6,-11)`……）。预览是裸 `ZombieAnimator`，
		// 这里自己叠上；影子那边 `ShadowProfile` 只写类型分支那一段，也要一起补，否则身 / 影分家。
		var draw_offset = ZombieDef.get_draw_offset(zombie_id);
		// 影子先加：同层兄弟按子节点顺序绘制，影子要压在身体下面
		var profile = ShadowProfile.for_zombie(zombie_id);
		if (profile != null && profile.visible)
		{
			var shadow = new ShadowSprite { Name = "Shadow" };
			root.AddChild(shadow);
			profile.offset += draw_offset;
			profile.backwards_offset += draw_offset;
			shadow.apply(profile);
			shadow.set_night(_is_night());
			if (!Mathf.IsEqualApprox(body_scale, 1.0f))
			{
				shadow.set_scale_factor(profile.scale_factor * body_scale);
				shadow.set_shadow_offset(profile.offset + new Vector2(20.0f * body_scale - 20.0f, 0.0f));
			}
		}
		root.AddChild(animator);
		animator.Position += draw_offset;
		AddChild(root);
		if (!Mathf.IsEqualApprox(body_scale, 1.0f))
		{
			animator.set_draw_scale(body_scale);
		}
		_play_preview_anim(animator);
		// 鸭子圈类型自己：原版 `LoadPlainZombieReanim()` 对 `ZOMBIE_DUCKY_TUBE` 无条件
		// `ReanimShowPrefix("zombie_duckytube")`，预览里也套着圈。
		// 预览不建真 `Zombie`（只有 animator），走不到 `ZombiePoolComponent`，所以在这里补。
		if (zombie_id == ZOMBIE_DUCKY_TUBE)
		{
			animator.add_shown_prefix("Zombie_duckytube");
		}
		// 旗帜僵尸：预览里也得有旗杆（原版预览建的是真 `Zombie`，一样 `AttachReanim`）
		if (animator.definition != null && animator.definition.has_flag_pole())
		{
			animator.install_flag_pole();
		}
		attach_zombotany_head(root, animator, animator.definition);
		_roots.Add(root);
	}

	/// <summary>
	/// 预览僵尸挂植物头（开场展示 / 图鉴）
	///
	/// 预览只建 `ZombieAnimator`，不走 `Zombie._setup_behavior()`，`ZombieZombotanyComponent`
	/// 就不会被装配——头也就没了。原版预览 `PlaceAZombie()` 建的是真 `Zombie`，
	/// `ZombieInitialize()` 一样走 `ZOMBIE_*_HEAD` 分支把头挂上去。
	/// 这里用组件的预览模式补一颗：只借动画器挂头 + 对位，不推进豌豆 / 窝瓜 / 辣椒的行为。
	/// </summary>
	public static void attach_zombotany_head(Node root, ZombieAnimator animator, ZombieDef def)
	{
		if (root == null || animator == null || def == null || !def.is_zombotany())
		{
			return;
		}
		var head = new ZombieZombotanyComponent { Name = "ZombotanyComponent" };
		root.AddChild(head);
		head.setup_preview(animator, def.zombotany_head);
		head.start();
	}

	/// <summary>
	/// 预览僵尸的动作由原版 `LoadReanim()` 的 `!IsOnBoard()` 分支决定：
	/// 待机（`idle2` / `idle`）+ 随机帧率 + 随机相位。**不要统一播 walk** ——
	/// walk 是棋盘上（`IsOnBoard()`）僵尸的动作，预览僵尸站着不动，播 walk 会原地迈步。
	/// </summary>
	public void _play_preview_anim(ZombieAnimator animator)
	{
		var def = animator.definition;
		if (def == null)
		{
			return;
		}
		var entry = _preview_anim(def);
		var anim_name = entry[0].AsStringName();
		if (anim_name == "")
		{
			return;
		}
		// 帧率抹成倍率时除的是**这段资源自己**的帧率：图鉴里的动作来自各种 reanim，头部 `<fps>`
		// 各不相同（冰车 30、舞王 24、雪人 20…），一律除 `REANIM_FPS` 会让它们快好几倍
		float native = animator.get_native_frame_rate(anim_name);
		animator.play(anim_name, true, entry[1].AsSingle() / Mathf.Max(native, 1.0f),
			_rng.RandfRange(0.0f, START_PHASE_MAX));
	}

	/// <summary>
	/// 取预览动作与帧率：`[完整动画名, 帧率]`；空名 = 原版两种待机都没有（什么都不播）
	/// </summary>
	public GodotArray _preview_anim(ZombieDef def)
	{
		var override_entry = PREVIEW_OVERRIDES.ContainsKey(def.id)
			? PREVIEW_OVERRIDES[def.id].AsGodotArray()
			: new GodotArray();
		if (override_entry.Count > 0)
		{
			return new GodotArray
			{
				new StringName(def.reanim_name + "_" + override_entry[0].AsString()),
				override_entry[1].AsSingle(),
			};
		}
		if (def.animations.Contains("idle2") && _rand(4) > 0)
		{
			return new GodotArray
			{
				new StringName(def.reanim_name + "_idle2"),
				_rng.RandfRange(IDLE2_FPS.X, IDLE2_FPS.Y),
			};
		}
		if (def.animations.Contains("idle"))
		{
			return new GodotArray
			{
				new StringName(def.reanim_name + "_idle"),
				_rng.RandfRange(IDLE_FPS.X, IDLE_FPS.Y),
			};
		}
		// 舞王 / 小鬼这类没有 idle 的：按角色别名退到 moonwalk / land …
		return new GodotArray { def.get_animation_name(ZombieDef.ROLE_IDLE), REANIM_FPS };
	}

	#endregion

	#region 关卡 / 场景判据

	public int _adventure_level()
	{
		return _manager != null && _manager.level != null ? _manager.level.adventure_level : 0;
	}

	public bool _is_big(StringName zombie_id)
	{
		return BIG_ZOMBIE_IDS.Contains(zombie_id);
	}

	public bool _has_any(GodotDictionary counts, Godot.Collections.Array<StringName> ids)
	{
		foreach (var zombie_id in ids)
		{
			if (counts.ContainsKey(zombie_id) && counts[zombie_id].AsInt32() > 0)
			{
				return true;
			}
		}
		return false;
	}

	public bool _is_night()
	{
		return _manager.get_map() != null && _manager.get_map().is_night();
	}

	public bool _is_pool_stage()
	{
		return _manager.get_map() != null && _manager.get_map().is_pool_stage();
	}

	public bool _is_roof_stage()
	{
		return _manager.get_map() != null && _manager.get_map().is_roof_stage();
	}

	public bool _is_fog_stage()
	{
		return _manager.get_map() != null && _manager.get_map().is_fog();
	}

	/// <summary>
	/// 原版 `IsStormyNightLevel()`：关卡数据 `has_storm`（冒险 4-10）
	/// </summary>
	public bool _is_stormy_night()
	{
		return _manager != null && _manager.level != null && _manager.level.has_storm;
	}

	/// <summary>
	/// 原版 `IsMiniBossLevel()`：关卡数据 `is_mini_boss`（1-10 / 2-10 / 3-10 / 4-10）
	/// </summary>
	public bool _is_mini_boss()
	{
		return _manager != null && _manager.level != null && _manager.level.is_mini_boss;
	}

	/// <summary>
	/// 原版 `IsLittleTroubleLevel()`：关卡数据 `is_little_trouble`（3-5 / 迷你游戏「小小大僵尸」）
	/// </summary>
	public bool _is_little_trouble()
	{
		return _manager != null && _manager.level != null && _manager.level.is_little_trouble;
	}

	/// <summary>
	/// 原版 `IsLastStand()`：关卡数据 `is_last_stand`（迷你游戏「坚不可摧」）
	/// </summary>
	public bool _is_last_stand()
	{
		return _manager != null && _manager.level != null && _manager.level.is_last_stand;
	}

	/// <summary>
	/// 本关允许出怪的类型（原版 `mZombieAllowed`）：优先关卡写死的 `allowed_zombies`，
	/// 留空时按登记表兜底（`BattleLevel.get_allowed_zombies()`）
	/// </summary>
	public Godot.Collections.Array<StringName> _allowed_zombie_ids()
	{
		if (_manager == null || _manager.level == null)
		{
			return new Godot.Collections.Array<StringName>();
		}
		var list = _manager.level.allowed_zombies;
		if (list.Count == 0 && _manager.registries != null)
		{
			list = _manager.level.get_allowed_zombies(_manager.registries);
		}
		return list;
	}

	/// <summary>
	/// 本关僵尸缩放（`BattleLevel.zombie_scale`）：预览与场上同一份口径
	/// </summary>
	public float _zombie_scale()
	{
		if (_manager != null && _manager.level != null)
		{
			return Mathf.Max(_manager.level.zombie_scale, 0.01f);
		}
		return 1.0f;
	}

	/// <summary>
	/// 原版 `GAMEMODE_CHALLENGE_BOBSLED_BONANZA`：关卡数据 `is_bobsled_bonanza`（迷你游戏「全面冻结」）
	/// </summary>
	public bool _is_bobsled_bonanza()
	{
		return _manager != null && _manager.level != null && _manager.level.is_bobsled_bonanza;
	}

	/// <summary>
	/// 原版 `CanShowAlmanac()`：通关一轮或当前关卡 >= 15；本作图鉴常驻，按关卡进度判
	/// </summary>
	public bool _can_show_almanac()
	{
		return _adventure_level() >= 15;
	}

	/// <summary>
	/// 原版 `Rand(n)`：0..n-1 的整数
	/// </summary>
	public int _rand(int count)
	{
		return _rng.RandiRange(0, Mathf.Max(count - 1, 0));
	}

	#endregion
}
