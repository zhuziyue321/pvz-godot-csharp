using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一张战斗地图：底图 + 每格信息（位置 / 地形 / 水道）+ 昼夜 + 泳池水面 + 雾。
///
/// **地图逻辑全在这一个脚本里**，不再有「一图一个管理器」的中间层：
///   · 几何：行数 / 格高 / 屋顶斜坡 / 水道行，参数取 `BattleSceneSetting`；
///   · 每格：`get_cell_info()` 给出左上坐标 / 中心 / 尺寸 / 地形 / 是否水道；
///   · 昼夜 / 雾 / 泳池 / 花盆需求：`is_night()` / `is_fog()` / `is_pool_stage()` …
///   · 场景表现：泳池水面、雾层由 `activate()` 按数据现建，不再写死在 `.tscn` 里。
///
/// 场景（`src/battle/maps/*.tscn`，一图一个）只放四层容器 + 底图纹理；
/// `BattleManager` 实例化后调 `activate(scene_setting)`，之后只通过本类取几何与地形。
///
/// 几何口径照原版 `GameConstants.h` + `Board::GridToPixelX()` / `GridToPixelY()`：
///   x = col * 80 + LAWN_XMIN(40)
///   前院：      y = row * 100 + LAWN_YMIN(80)
///   6 行 / 屋顶：y = row * 85  + LAWN_YMIN(80)（屋顶再 -10）
///   屋顶 col &lt; 5：y += (5 - col) * 20
///
/// 四层，从下往上：
///   `Background` 底图 + 首周目草皮（1:1 画在棋盘左沿再往左 [constant BACKGROUND_OFFSET_X]）；
///   `Terrain`    地形表现（泳池水面这类画在实体下面的东西），坐标 = 原版 800x600 棋盘；
///   `Lawn`       战场层（植物 / 僵尸 / 小推车 / 特殊机制），坐标同上；
///   `Effects`    天气 / 演出层（浓雾 / 雨雪 / 一次性特效），盖满整个视口。
/// 内部一律用原版 800x600 坐标，不要去量拉伸后的像素。
///
/// 视口尺寸变化（改屏幕比例 / 全屏）→ `relayout()` 重算底图居中偏移，
/// HUD 侧由宿主监听同一个信号再摆一次（见 `docs/模块/战斗.md`）。
///
/// 移植自 `src/battle/maps/battle_map.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleMap : Control
{
	/// <summary>
	/// 装配完成（关卡脚本 / 模组可在这时往 `get_lawn()` 挂自己的机制节点）
	/// </summary>
	[Signal]
	public delegate void activatedEventHandler(BattleSceneSetting setting);

	/// <summary>
	/// 原版棋盘尺寸（`GameConstants.h` 的 `BOARD_WIDTH` / `BOARD_HEIGHT`）
	/// </summary>
	public static readonly Vector2 BOARD_SIZE = new Vector2(800.0f, 600.0f);

	/// <summary>
	/// 草坪左上角起点（原版 `LAWN_XMIN` / `LAWN_YMIN`）
	/// </summary>
	public const float LAWN_XMIN = 40.0f;

	public const float LAWN_YMIN = 80.0f;

	/// <summary>
	/// 底图相对棋盘左沿的偏移（参数仓库里的底图是 1400x600 宽屏图 = 棋盘 800 + 左右各 300 场景）
	///
	/// 原版 `Board::Draw` 把底图 `DrawImageF(aBgImage, -BOARD_OFFSET + WIDESCREEN_OFFSETX, ...)` 画，
	/// `BOARD_OFFSET = 220`。实测底图 `background1.jpg` 草坪左沿在像素 253、棋盘 `LAWN_XMIN = 40`，
	/// 差 213 —— 与 220 相差 7px（草叶装饰的边缘），取原版 220。
	/// </summary>
	public const float BACKGROUND_OFFSET_X = 220.0f;

	/// <summary>
	/// 屋顶斜面：向左每列抬高 20（原版 `GridToPixelY()` 的 `aSlopeOffset`）
	/// </summary>
	public const float ROOF_SLOPE_STEP = 20.0f;

	/// <summary>
	/// 屋顶整行上移（原版 `theGridY * 85 + aSlopeOffset + LAWN_YMIN - 10`）
	/// </summary>
	public const float ROOF_Y_OFFSET = -10.0f;

	/// <summary>
	/// 原版 `HIGH_GROUND_HEIGHT`：坡道格（屋顶第 6~9 列）整格上移 30
	/// </summary>
	public const float HIGH_GROUND_HEIGHT = 30.0f;

	/// <summary>
	/// 原版 `Zombie::GetPosYBasedOnRow()` 在棋盘算出的 y 上再减 30（脚底对齐格子）
	/// </summary>
	public const float ZOMBIE_Y_OFFSET = 30.0f;

	/// <summary>
	/// 僵尸落 y 的屋顶斜坡口径：`Board::GetPosYBasedOnRow()` 用 mPosX + 40 采样，x &lt; 440 时补坡
	/// </summary>
	public const float ZOMBIE_SAMPLE_OFFSET_X = 40.0f;

	public const float ZOMBIE_SLOPE_X = 440.0f;

	public const float ZOMBIE_SLOPE_FACTOR = 0.25f;

	/// <summary>
	/// 草坪列数（原版 9 列：x = 40 + col * 80，第 9 列右沿 = 760）
	/// </summary>
	public const int COLUMNS = 9;

	#region 泳池（原版 `Lawn/System/PoolEffect.cpp` 的 `PoolEffectDraw()`）

	/// <summary>
	/// 水面左上 / 尺寸：原版把 `IMAGE_POOL`（720x159）分成 15x5 块铺满，
	/// 顶点起点 (35, 279)，即 35..755 x 279..438（比第 3、4 行的 250..420 多盖出一条水边）。
	/// </summary>
	public static readonly Vector2 POOL_ORIGIN = new Vector2(35.0f, 279.0f);

	public static readonly Vector2 POOL_SIZE = new Vector2(720.0f, 159.0f);

	/// <summary>
	/// 白天 / 夜晚两套水面底色（原版 `IMAGE_POOL_BASE` / `IMAGE_POOL_BASE_NIGHT`）。
	///
	/// pak 里是 jpg + 同名 `_` 灰度蒙版两张图（白 = 不透明，黑 = 全透明），运行时不拼；
	/// 用 `../Dream/tools/merge_alpha.ps1` 把蒙版烘进 alpha 后放 `assets/`，这里直接取 PNG。
	/// `pool_base_.png` 是底色蒙版（水边留白），`pool_shading_.jpg` 是明暗层蒙版（中央 ~40%）。
	/// </summary>
	public const string POOL_BASE_DAY = "res://assets/image/background/pool_base.png";

	public const string POOL_BASE_NIGHT = "res://assets/image/background/pool_base_night.png";

	/// <summary>
	/// 水面明暗层（原版 `IMAGE_POOL_SHADING` / `_NIGHT`，整张铺在水面上，alpha 已烘好）。
	/// </summary>
	public const string POOL_SHADING_DAY = "res://assets/image/background/pool_shading.png";

	public const string POOL_SHADING_NIGHT = "res://assets/image/background/pool_shading_night.png";

	/// <summary>
	/// 第三层焦散源图（原版 `IMAGE_POOL_CAUSTIC_EFFECT`，256x256 灰度）：shader 里按时滚动采样。
	/// </summary>
	public const string POOL_CAUSTIC = "res://pak/images/pool_caustic_effect.jpg";

	/// <summary>
	/// 三层合成 + 水波 UV 扰动的 shader（原版 `PoolEffectDraw()` / `UpdateWaterEffect()` 的逐像素版）
	/// </summary>
	public const string POOL_WATER_SHADER = "res://src/battle/maps/shaders/pool_water.gdshader";

	/// <summary>
	/// 水面时间轴的原版口径：逻辑帧 100 tick/秒（`SexyAppBase` 的 `mFrameTime = 10`）
	/// </summary>
	public const float POOL_TICKS_PER_SECOND = 100.0f;

	#endregion

	#region 雾（原版 `Board::StageHasFog()` + `mFogOffset` / `ClearFogAroundPlant()`）

	/// <summary>
	/// 雾团贴图：原版 `IMAGE_FOG` 一张横排 8 个 cel（每个 210x190），按格铺、格间大幅重叠
	/// </summary>
	public const string FOG_TEXTURE = "res://pak/images/fog.jpg";

	/// <summary>
	/// 单个雾 cel 的尺寸（原版 `DrawImageCelF(..., aCelCol)` 的框）
	/// </summary>
	public static readonly Vector2 FOG_CEL_SIZE = new Vector2(210.0f, 190.0f);

	/// <summary>
	/// 雾团横排 cel 数（`fog.jpg` = 8）
	/// </summary>
	public const int FOG_LOOK_COUNT = 8;

	/// <summary>
	/// 原版 `MAX_GRID_SIZE_X + 4` / `MAX_GRID_SIZE_Y + 1`：雾要盖到棋盘右侧 / 下侧的场景
	/// </summary>
	public const int FOG_COLUMNS = 13;

	public const int FOG_ROWS = 7;

	/// <summary>
	/// 雾格尺寸（原版 `DrawFog()` 写死 80x85，跟 6 行场景的格高一致）
	/// </summary>
	public static readonly Vector2 FOG_CELL_SIZE = new Vector2(80.0f, 85.0f);

	/// <summary>
	/// 雾 cel 的绘制偏移（原版 `x*80 + mFogOffset - 15, y*85 + 20`）
	/// </summary>
	public static readonly Vector2 FOG_DRAW_OFFSET = new Vector2(-15.0f, 20.0f);

	/// <summary>
	/// 雾不盖卡槽栏：从棋盘上沿（`LAWN_YMIN`）往下裁
	/// </summary>
	public const float FOG_TOP = 80.0f;

	/// <summary>
	/// 雾浓度回长 / 清扫速度（原版 `UpdateFog()`：每 tick 长 3、清 6，100 tick/s）
	/// </summary>
	public const float FOG_REGROW_RATE = 300.0f;

	/// <summary>
	/// 三叶草把雾推走后，回程占多少秒（原版 `mFogBlownCountDown` 2000 tick）
	/// </summary>
	public const float FOG_RETURN_SECONDS = 20.0f;

	/// <summary>
	/// 入场时雾的淡入时长（秒）
	/// </summary>
	public const float FOG_INTRO_TIME = 0.8f;

	/// <summary>
	/// 草皮闪烁：一轮闪烁的秒数（原版 `GetFlashingColor(.., 75)` = 75 tick）
	/// </summary>
	public const float SOD_FLASH_SECONDS = 0.75f;

	/// <summary>
	/// 草皮铺满的秒数（原版 `TimeRollSodStart=6000..End=8000`，2 秒）
	/// </summary>
	public const float DEFAULT_SOD_SECONDS = 2.0f;

	/// <summary>
	/// 铺草卷缺省布局：1-1 的单卷口径
	/// （原版 `CutScene` 对 1-1 只加一个 `REANIM_SODROLL` + 一份 `PARTICLE_SOD_ROLL` 于 35,348）
	/// </summary>
	public static readonly Godot.Collections.Array<GodotDictionary> DEFAULT_SOD_ROLLS = new Godot.Collections.Array<GodotDictionary>
	{
		new GodotDictionary
		{
			{ (Variant)"offset", (Variant)Vector2.Zero },
			{ (Variant)"particle", (Variant)new Vector2(35.0f, 348.0f) },
		},
	};

	/// <summary>
	/// 底图染色（月夜屋顶）淡入时长（秒）
	/// </summary>
	public const float TINT_INTRO_TIME = 0.8f;

	#endregion

	#region 失败门内景（原版 `Board::DrawHouseDoorBottom()` / `DrawHouseDoorTop()`）

	/// <summary>
	/// 判负过场里把「门里」露出来：先在地形之后画门内景，等实体画完再叠门框 ——
	/// 进门的僵尸于是被门框挡住，看起来就是走进屋里。原版只在 `SCENE_ZOMBIES_WON` 里画。
	/// 坐标逐张照 `Board.cpp` 的两处 `DrawImage()`，口径是原版 800x600 棋盘。
	/// 屋顶（5 / 6）只有门框没有门内景，月夜屋顶按原版取 `background6_` 那张。
	/// </summary>
	public static readonly GodotDictionary HOUSE_DOOR_ART = new GodotDictionary
	{
		{ (Variant)"pvz:front_day", (Variant)new GodotDictionary { { (Variant)"bottom", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background1_gameover_interior_overlay.png" }, { (Variant)"position", (Variant)new Vector2(-126.0f, 225.0f) } } }, { (Variant)"top", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background1_gameover_mask.png" }, { (Variant)"position", (Variant)new Vector2(-130.0f, 202.0f) } } } } },
		{ (Variant)"pvz:front_night", (Variant)new GodotDictionary { { (Variant)"bottom", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background2_gameover_interior_overlay.png" }, { (Variant)"position", (Variant)new Vector2(-125.0f, 196.0f) } } }, { (Variant)"top", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background2_gameover_mask.png" }, { (Variant)"position", (Variant)new Vector2(-128.0f, 207.0f) } } } } },
		{ (Variant)"pvz:backyard", (Variant)new GodotDictionary { { (Variant)"bottom", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background3_gameover_interior_overlay.png" }, { (Variant)"position", (Variant)new Vector2(-171.0f, 241.0f) } } }, { (Variant)"top", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background3_gameover_mask.png" }, { (Variant)"position", (Variant)new Vector2(-172.0f, 234.0f) } } } } },
		{ (Variant)"pvz:fog", (Variant)new GodotDictionary { { (Variant)"bottom", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background4_gameover_interior_overlay.png" }, { (Variant)"position", (Variant)new Vector2(-172.0f, 246.0f) } } }, { (Variant)"top", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background4_gameover_mask.png" }, { (Variant)"position", (Variant)new Vector2(-173.0f, 133.0f) } } } } },
		{ (Variant)"pvz:roof", (Variant)new GodotDictionary { { (Variant)"top", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background5_gameover_mask.png" }, { (Variant)"position", (Variant)new Vector2(-220.0f, 81.0f) } } } } },
		{ (Variant)"pvz:moon_roof", (Variant)new GodotDictionary { { (Variant)"top", (Variant)new GodotDictionary { { (Variant)"path", (Variant)"res://pak/images/background6_gameover_mask.png" }, { (Variant)"position", (Variant)new Vector2(-220.0f, 81.0f) } } } } },
	};

	#endregion

	/// <summary>
	/// 本次装配的场景数据（未激活时为 null）
	/// </summary>
	public BattleSceneSetting setting = null;

	/// <summary>
	/// 本关允许种 / 出怪的行；空 = 全部行（1-1 首周目只有中间一行铺草皮）
	/// 由关卡流程开头的 `set_playable_rows()` 写（见 `BattleLevel.set_playable_rows()`）
	/// </summary>
	public Godot.Collections.Array<int> playable_rows = new Godot.Collections.Array<int> {  };

	/// <summary>
	/// 行数（前院 / 屋顶 5，后院 / 浓雾 6）
	/// </summary>
	public int rows = 5;

	/// <summary>
	/// 格子宽（原版固定 80）
	/// </summary>
	public float cell_width = 80.0f;

	/// <summary>
	/// 格子高（前院 100；6 行场景与屋顶 85）
	/// </summary>
	public float cell_height = 100.0f;

	/// <summary>
	/// 屋顶是否走斜坡公式
	/// </summary>
	public bool roof_slope = false;

	/// <summary>
	/// 水道行号（泳池 / 浓雾是 [2, 3]；其余空）
	/// </summary>
	public Godot.Collections.Array<int> pool_rows = new Godot.Collections.Array<int> {  };

	/// <summary>
	/// 水面材质（没有水面时为 null）：每帧把 `pool_ticks` 写进去
	/// </summary>
	private ShaderMaterial _pool_material = null;

	/// <summary>
	/// 水面时间轴已经走到第几逻辑帧（原版 `mPoolCounter`；本节点不在树上时自然停表）
	/// </summary>
	private float _pool_ticks = 0.0f;

	/// <summary>
	/// 底图独立画布层（原版背景不是 render order 的一员，直接由 `Board::DrawBackdrop()` 先画；
	/// Dream 对应 `main_game_base.tscn` 的 `CanvasLayerBG`：`layer = -10`、`follow_viewport_enabled`）。
	/// 放在世界层（0）以下，卡槽栏 `HudLayer`(-1) / 植物 / 僵尸 / 阳光才能按原版顺序盖住它。
	/// </summary>
	public const int BACKGROUND_LAYER = -10;

	/// <summary>
	/// 底图左上角在视口里的位置（800x600 底图在 1066x600 视口里是 (133, 0)）
	/// </summary>
	private Vector2 _origin = Vector2.Zero;

	/// <summary>
	/// 每格的静态信息：`Vector2i(col, row)` → Dictionary（坐标 / 尺寸 / 地形 / 是否水道）
	/// </summary>
	private GodotDictionary _cells = new GodotDictionary {  };

	/// <summary>
	/// 雾：逐格雾团（只有 `setting.is_fog` 时存在）
	/// 裁剪容器：从棋盘上沿往下盖满视口（不遮卡槽栏）
	/// </summary>
	private Control _fog_field = null;

	/// <summary>
	/// 每格一个 `Sprite2D`（13x7，行优先；region 取 `fog.jpg` 的一个 cel）
	/// </summary>
	private Godot.Collections.Array<Sprite2D> _fog_sprites = new Godot.Collections.Array<Sprite2D> {  };

	/// <summary>
	/// 每格浓度 0~255（原版 `mFogGrid`，255 = 全浓）
	/// </summary>
	private Godot.Collections.Array<byte[]> _fog_alpha = new Godot.Collections.Array<byte[]> {  };

	/// <summary>
	/// 每格用哪个 cel（原版 `mGridCelLook`）
	/// </summary>
	private Godot.Collections.Array<int[]> _fog_looks = new Godot.Collections.Array<int[]> {  };

	/// <summary>
	/// 入场淡入倍率 0~1
	/// </summary>
	private float _fog_fade = 0.0f;

	/// <summary>
	/// 当前雾偏移（原版 `mFogOffset`，px）：0 = 停在左侧，越大雾越往右被推走
	/// </summary>
	private float _fog_offset = 0.0f;

	/// <summary>
	/// 三叶草吹雾剩余秒数；&lt;= 0 = 正常
	/// </summary>
	private float _fog_blow_left = 0.0f;

	/// <summary>
	/// 本关雾从第几列开始（原版 `LeftFogColumn()`：4-1 = 6、4-2~4-6 = 5、4-7 起 = 4）
	/// </summary>
	private int _fog_left_column = 5;

	/// <summary>
	/// 本关冒险关号（31 = 4-1 … 40 = 4-10；由 `BattleManager` 在 `activate()` 前写）
	/// </summary>
	private int _fog_stage_level = 0;

	/// <summary>
	/// 冰道（冰车铺出来的那条；只有冰车走过的行才有内容，节点本身常驻）
	/// </summary>
	private IceTrail _ice_trail = null;

	/// <summary>
	/// 暴雨夜（4-10 专用；平时为 null）
	/// </summary>
	private StormWeather _storm = null;

	/// <summary>
	/// 失败过场门内景两层（`Terrain` 之后 / `Lawn` 之后各一层；平时为 null）
	/// </summary>
	private Control _door_bottom = null;

	private Control _door_top = null;

	/// <summary>
	/// 草皮的父画布：和底图同在 `BackgroundLayer`(-10)，压在底图之上、卡槽栏(-1)之下。
	///
	/// 草皮是**底图的一部分**（原版 `Board::DrawBackdrop()` 里和背景一起画），不能挂在
	/// `Terrain`(0) 上：1-4 的揭示层是整张 `background1.jpg` 的 600 高竖切，挂在世界层会把
	/// 顶部 0~87 的卡槽整条盖掉（而且铺完后一直盖着）。放进背景层后与 HUD 的先后关系才对。
	/// </summary>
	private Control _sod_root = null;

	/// <summary>
	/// 首周目草皮的全部层节点（固定层 + 揭示层，重开 / 换关时一起清）
	/// </summary>
	private Godot.Collections.Array<Control> _sod_layer_nodes = new Godot.Collections.Array<Control> {  };

	/// <summary>
	/// 其中要「从左往右铺开」的层（`reveal = true`）与铺满后的宽度，一一对应
	/// </summary>
	private Godot.Collections.Array<Control> _sod_reveal_clips = new Godot.Collections.Array<Control> {  };

	private float[] _sod_reveal_widths = new float[] {  };

	/// <summary>
	/// 铺草过程中的草皮卷 + 泥土粒子 + digger 循环音（原版 REANIM_SODROLL 三件套）
	/// </summary>
	private Godot.Collections.Array<GodotDictionary> _sod_roll_specs = new Godot.Collections.Array<GodotDictionary> {  };

	private Godot.Collections.Array<SodRollEffect> _sod_roll_effects = new Godot.Collections.Array<SodRollEffect> {  };

	/// <summary>
	/// 草皮是否已经起播（流程只会起一次；重复调用直接返回）
	/// </summary>
	private bool _sod_played = false;

	/// <summary>
	/// 揭示补间（中途重开地图时掐掉）
	/// </summary>
	private Tween _sod_tween = null;

	/// <summary>
	/// 教程是否正让草皮闪（原版 `TUTORIAL_LEVEL_1_PLANT_PEASHOOTER` 状态下
	/// `Board::DrawBackdrop()` 会把 IMAGE_SOD1ROW 再画一遍、颜色 = `GetFlashingColor()`）
	/// </summary>
	private bool _sod_flash = false;

	/// <summary>
	/// 闪烁相位（秒，从打开闪烁那一刻起算）
	/// </summary>
	private float _sod_flash_seconds = 0.0f;

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:235");
	}

	/// <summary>
	/// 把 `Background` 挪进独立 `CanvasLayer(-10)`：底图仍然跟着相机（`follow_viewport_enabled`），
	/// 但绘制顺序掉到世界层以下，于是「卡槽栏(-1) &lt; 植物/僵尸(0) &lt; 阳光(4002)」这套原版顺序成立。
	///
	/// 本节点（`BattleMap`）必须在视口原点：`relayout()` 写的 `background.position` 仍是 800x600 口径，
	/// 跨到 CanvasLayer 后按世界坐标解释（`follow_viewport_enabled` 的层变换恒等于相机变换）。
	/// </summary>
	public void _isolate_background_layer()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:248");
	}

	/// <summary>
	/// 草皮的父画布（`BackgroundLayer` 里、底图之后的一块 800x600 空画布）
	///
	/// 底图已经在 -10，草皮必须与它同层且排在它后面：否则 1-4 的整高揭示图会盖住卡槽栏。
	/// </summary>
	public Control _ensure_sod_root()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:262");
	}

	#region 装配

	/// <summary>
	/// 套上本关场景数据：几何 + 每格信息 + 泳池水面 / 雾层 + 底图染色，再播入场
	///
	/// 由 `BattleManager` 在进关时调（此时本节点已在树里）。重复调用等于重开一张，
	/// 旧的泳池 / 雾节点会先被清掉。
	/// </summary>
	public bool activate(BattleSceneSetting scene_setting)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:285");
	}

	/// <summary>
	/// 本关只开放哪几行（空 = 全部行）；关卡流程开头 `set_playable_rows()` 写
	///
	/// 种植校验 / 出怪选行 / 小推车都只读这一份（`can_use_row()` / `get_playable_rows()`）。
	/// </summary>
	public void set_playable_rows(GodotArray rows)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:309");
	}

	/// <summary>
	/// 本关能种 / 能出怪的行（空 = 全部行）；小推车也按它建
	/// </summary>
	public Godot.Collections.Array<int> get_playable_rows()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:316");
	}

	/// <summary>
	/// 这一行能不能种 / 能不能出怪（空表 = 全部行）
	/// </summary>
	public bool can_use_row(int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:321");
	}

	/// <summary>
	/// 换成本关的底图（原版首周目前四关共用 `IMAGE_BACKGROUND1UNSODDED`）
	///
	/// 贴着 `Activate()` 之后调（关卡流程开头），底图尺寸变了要重算居中偏移。
	/// </summary>
	public void set_unsodded_background(string path)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:328");
	}

	/// <summary>
	/// 建草皮层（原版 `Board::Draw()` 逐关不同：1-1 铺一行、1-2 铺三行、1-3 三行已铺、1-4 铺满）
	///
	/// 固定层进关就是满宽；揭示层宽 0，只搭不起播，起播交给 `play_sod_reveal()`
	/// （原版 `TimeRollSodStart` 排在「预览 → 镜头归位」之后）。重复调用先清掉旧草皮层。
	///
	/// 铺满时长固定 [constant DEFAULT_SOD_SECONDS]，关卡不再各自配。
	/// </summary>
	public void set_sod_layers(GodotArray layers, GodotArray rolls = null)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:346");
	}

	/// <summary>
	/// 揭示层的贴图源：`src_x &gt; 0` 时裁源图那一段（1-4 用正常底图揭开最后两行）
	/// </summary>
	public Texture2D _make_sod_source(Texture2D texture, GodotDictionary layer, float full_width)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:385");
	}

	/// <summary>
	/// 铺草卷布局：关卡给了就用它，空表退回 1-1 的单卷口径
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> _resolve_sod_rolls(GodotArray specs)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:396");
	}

	/// <summary>
	/// 草皮从左往右铺开（原版 `CutScene::Update()` 的 `TimeRollSodStart..End`，6000~8000ms）
	///
	/// 起卷的同一刻撒泥 + 响 digger（`SodRollEffect`），铺满即返回；没有揭示层的关直接返回。
	/// 铺满时长固定 [constant DEFAULT_SOD_SECONDS]（2 秒）。
	/// </summary>
	public void play_sod_reveal()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:410");
	}

	#region 教程：草皮闪烁（原版 `Board::DrawBackdrop()` 的 TUTORIAL_LEVEL_1_PLANT_PEASHOOTER 分支）

	/// <summary>
	/// 开 / 关草皮闪烁：打开后每帧把所有草皮层刷成 `GetFlashingColor(mMainCounter, 75)`
	///
	/// 原版做法是在草皮上再画一遍 `IMAGE_SOD1ROW`、颜色 = 那个灰度（`SetColorizeImages(true)`），
	/// 盖住底下一模一样的那张 → 视觉等价于把草皮本身按灰度染色，所以这里直接写 `modulate`。
	/// 原版只有 1-1 的「点草地种下种子」这一步会进这个状态（1-2 的教程是向日葵，不进）。
	/// </summary>
	public void set_sod_flash(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:439");
	}

	/// <summary>
	/// 每帧推进：草皮闪烁相位 + 水面时间轴 + 雾的淡入 / 吹散 / 回长
	/// </summary>
	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:449");
	}

	/// <summary>
	/// 水面时间轴：照原版 `mPoolCounter` 按 100 tick/秒累加，再写进 shader。
	///
	/// 不用 shader 的 `TIME`：原版这个计数器是**逻辑帧**，暂停 / 判负过场（原版那几处条件）
	/// 会停表；这里本节点一进 `get_tree().paused` 就不 `_process`，同样停下来。
	/// </summary>
	public void _advance_pool(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:461");
	}

	/// <summary>
	/// 把灰度写到每一层草皮；关掉时恢复原色
	/// </summary>
	public void _apply_sod_flash(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:469");
	}

	#endregion

	public void _clear_sod_reveal()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:478");
	}

	/// <summary>
	/// 是否已经套过场景数据
	/// </summary>
	public bool is_activated()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:498");
	}

	/// <summary>
	/// 本次装配的场景数据（未激活时为 null）
	/// </summary>
	public BattleSceneSetting get_setting()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:503");
	}

	/// <summary>
	/// 底图染色立即套上（入场淡入由 `_play_intro()` 做）
	/// </summary>
	public void _apply_background()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:508");
	}

	/// <summary>
	/// 入场：雾从透明淡入、月夜屋顶从原色压到场景染色
	/// </summary>
	public void _play_intro()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:518");
	}

	#endregion

	#region 每格信息

	/// <summary>
	/// 重建每格信息表（`Vector2i(col, row)` → 坐标 / 尺寸 / 地形 / 是否水道）
	/// </summary>
	public void _build_cells()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:528");
	}

	/// <summary>
	/// 一格的信息（`position` 左上 / `center` 中心 / `size` / `terrain` / `is_pool`）；
	/// 越界返回空字典
	/// </summary>
	public GodotDictionary get_cell_info(int col, int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:547");
	}

	/// <summary>
	/// 这一格的地形（原版 `mGridSquareType[x][y]`）：水道行 → POOL，其余按行地形
	/// </summary>
	public BattleSceneSetting.Terrain get_cell_terrain(int col, int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:552");
	}

	/// <summary>
	/// 这一格是不是水面（原版 `Board::IsPoolSquare()`）
	/// </summary>
	public bool is_pool_cell(int col, int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:561");
	}

	/// <summary>
	/// 这一行是不是水道（原版 `Plant::IsAquatic()` 的落位判据）
	/// </summary>
	public bool is_pool_row(int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:566");
	}

	/// <summary>
	/// 是否夜晚（原版 `Board::StageIsNight()`：夜晚前院、浓雾、月夜屋顶…）
	/// </summary>
	public bool is_night()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:571");
	}

	public bool is_fog()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:575");
	}

	public bool is_pool_stage()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:579");
	}

	public bool is_roof_stage()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:583");
	}

	/// <summary>
	/// 种植是否必须垫花盆（原版 `StageHasRoof()`）
	/// </summary>
	public bool needs_flower_pot()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:588");
	}

	#endregion

	#region 泳池 / 雾

	/// <summary>
	/// 建泳池水面：原版水面矩形 = (35, 279) 起、720x159（`IMAGE_POOL` 的 15x5 网格铺满），
	/// 只在泳池场地（后院 / 浓雾）出现；夜晚（浓雾）换 night 版贴图。
	///
	/// 三层（底色 / 明暗 / 焦散）+ 水波 UV 扰动全在一张 shader 里合成，
	/// 节点就一个 `PoolWater`（原版也是一次 `PoolEffectDraw()` 画完三层）；
	/// 白天再补一层常驻波光 `PoolSparkly`（原版 `PARTICLE_POOL_SPARKLY`）。
	/// </summary>
	public void _build_pool_water()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:600");
	}

	/// <summary>
	/// 白天泳池的常驻波光：压在植物下面（`Terrain` 层、水面之后）
	/// </summary>
	public void _add_pool_sparkly()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:627");
	}

	/// <summary>
	/// 水面 shader 材质：底色走节点自己的贴图，明暗层 / 焦散 / 昼夜当 uniform 传
	/// </summary>
	public ShaderMaterial _make_pool_material()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:634");
	}

	/// <summary>
	/// 往地形层放一张按原版尺寸画的贴图（`res://` 路径走 `AssetRegistry`）；取不到贴图返回 null
	/// </summary>
	public TextureRect _add_terrain_texture(string node_name, string texture_path, Vector2 at, Vector2 texture_size)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:653");
	}

	/// <summary>
	/// 先摘再排队释放：同名节点当帧重建时不会撞名
	/// </summary>
	public void _remove_child_named(Node parent, string child_name)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:673");
	}

	/// <summary>
	/// 建雾：照原版 `Board::DrawFog()` 逐格铺 `fog.jpg` 的雾 cel
	///
	/// 原版按 `mFogOffset` 把整片雾往右推、每格独立算浓度（路灯花清洞、三叶草吹走、按 tick 回长）。
	/// 这里同样是 13x7 个 `Sprite2D`，每帧只改 `position` / `modulate.a`。
	/// 容器从棋盘上沿往下裁：雾在「世界层」里、比卡槽栏画得晚，不裁就会盖住种子卡。
	/// </summary>
	public void _build_fog()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:686");
	}

	/// <summary>
	/// 拆掉整套雾节点（重开 / 换关时）
	/// </summary>
	public void _teardown_fog()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:737");
	}

	/// <summary>
	/// 由 `BattleManager` 在进关前写（左沿列由关卡数据 `BattleLevel.fog_left_column()` 给，地图不再认关号）
	/// </summary>
	public void set_fog_stage_level(int level, int left_column = 0)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:750");
	}

	/// <summary>
	/// 当前雾浓度（0~1）；没有雾返回 0
	/// </summary>
	public float get_fog_alpha()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:757");
	}

	/// <summary>
	/// 设置整体雾浓度（0 = 无雾，1 = 全浓）；没有雾层时忽略
	/// </summary>
	public void set_fog_alpha(float alpha)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:762");
	}

	/// <summary>
	/// 路灯花 / 火炬树桩清雾（原版 `Board::ClearFogAroundPlant()`）
	///
	/// [param cols] / [param rows] 是半宽：路灯花 (3, 1)（列 ±3、行 ±1），火炬树桩 (0, 0)（只清自己）。
	/// 雾被三叶草推走时格子会横向错位，原版用 `(mFogOffset + 50) / 100` 折算，这里照抄。
	/// </summary>
	public void clear_fog_area(int col, int row, int cols, int rows)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:771");
	}

	/// <summary>
	/// 三叶草吹雾（原版 `mFogBlownCountDown = 4000`）：雾被推到棋盘右侧，前 20 秒全透、后 20 秒滑回来
	/// </summary>
	public void blow_fog(float seconds)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:786");
	}

	/// <summary>
	/// 每帧推进雾：入场淡入 → 偏移缓动 → 逐格回长 → 写回每个雾 cel
	/// </summary>
	public void _advance_fog(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:793");
	}

	/// <summary>
	/// 雾被完全推走时的偏移：让最左一列雾团也滑出棋盘右沿（原版 `1065 - LeftFogColumn()*80`）
	/// </summary>
	public float _fog_max_offset()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:821");
	}

	/// <summary>
	/// 把每格浓度 / 偏移写到对应的雾 cel 上
	/// </summary>
	public void _apply_fog()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:826");
	}

	/// <summary>
	/// 单个雾 cel 的位置（局部坐标；容器锚在 `origin.y + FOG_TOP`，所以 y 再减掉这段裁剪）
	/// </summary>
	public Vector2 _fog_sprite_position(int col, int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:844");
	}

	/// <summary>
	/// 雾容器：从棋盘上沿往下、盖满视口（左右两侧的场景也罩住）
	/// </summary>
	public void _place_fog_field()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:851");
	}

	#endregion

	#region 冰道（原版 `Board::mIceMinX` / `DrawIce()`）

	/// <summary>
	/// 建冰道层：挂在 `Terrain` 里、泳池水面之后（冰只落在陆地行，不会盖到水面上）
	///
	/// 冰车走过才往里写内容，空场时它只是一张透明画布；重开 / 换关时先拆旧的。
	/// </summary>
	public void _build_ice()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:866");
	}

	/// <summary>
	/// 冰车在这一行铺冰：最左端推到 `min_x`，计时器顶回 30 秒（原版 `UpdateZamboni()`）
	/// </summary>
	public void lay_ice(int row, float min_x)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:879");
	}

	/// <summary>
	/// 这一行最左端有冰的 x（800 = 没冰）；雪橇车用它判「还在不在冰道上」
	/// </summary>
	public float get_ice_min_x(int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:885");
	}

	/// <summary>
	/// 某个 x 在不在冰上
	/// </summary>
	public bool has_ice_at(int row, float x)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:890");
	}

	/// <summary>
	/// 火爆辣椒：把这一行的冰道压到 20 tick 化完（原版 `mIceTimer[row] = min(..., 20)`）
	/// </summary>
	public void melt_ice_row(int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:895");
	}

	#endregion

	#region 暴雨夜（原版 `Challenge::UpdateStormyNight()`；只有 4-10 起）

	/// <summary>
	/// 起暴雨夜：雨 + 黑幕/闪电（状态机与画法都在 `StormWeather`）
	///
	/// 由关卡流程 `start_storm_weather()` 在进关第一步调（原版 `Challenge::StartLevel()` 里
	/// `PlayFoley(FOLEY_RAIN)` + `mChallengeState = FLASH_1 / counter = 400`）。
	/// 挂在 `Effects` 上 = 压在雾与实体之上，盖满整个视口。
	///
	/// [param holes_provider] 可选：返回 `Array[Rect2]`（视口坐标）的 Callable，
	/// 黑幕在这些矩形上挖空，让 `HudLayer`(-1) 里的卡槽条 / 铲子 / 菜单露出来。
	/// </summary>
	public void start_storm_weather(Variant holes_provider = default)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:910");
	}

	/// <summary>
	/// 本关是不是暴雨夜（雨 / 黑幕正挂着）
	/// </summary>
	public bool is_stormy()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:924");
	}

	/// <summary>
	/// 拆掉暴雨夜（重开 / 换关时；雨声在节点 `_exit_tree()` 里停）
	/// </summary>
	public void _teardown_storm()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:929");
	}

	/// <summary>
	/// 暴雨夜容器：盖满整个视口（左右两侧的场景、屋顶都要一起压黑）
	/// </summary>
	public void _place_storm()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:938");
	}

	#endregion

	#region 布局

	/// <summary>
	/// 失败过场开关：`true` 叠「门内景 + 门框」，`false` 拆掉两层
	///
	/// 原版 `Board::DrawHouseDoorBottom()` 在地形之后画门内景、`DrawHouseDoorTop()` 在实体之后
	/// 画门框，都只在 `SCENE_ZOMBIES_WON` 里。这里照同一套层级插进本节点的孩子里：
	/// 下层插在 `Lawn` 之前，上层插在 `Effects` 之前。
	/// </summary>
	public void set_house_door_open(bool open)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:955");
	}

	/// <summary>
	/// 一层门内景：一个 800x600 的画布 + 原版那张 1:1 贴图
	/// </summary>
	public Control _make_door_layer(string node_name, GodotDictionary spec)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:982");
	}

	/// <summary>
	/// 重算棋盘原点：800x600 在视口里居中（4:3 = (0,0)，16:9 的 1066x600 = (133,0)），
	/// 底图按 1:1 画在棋盘左沿再往左 [constant BACKGROUND_OFFSET_X]
	/// </summary>
	public void relayout()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1006");
	}

	/// <summary>
	/// 把草坪层摆到原版棋盘的位置上（内部坐标 = 原版 800x600）
	/// </summary>
	public void _place_layer(Control layer)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1033");
	}

	/// <summary>
	/// 底图左上角在视口里的位置（HUD 与后续战场层按它对齐）
	/// </summary>
	public Vector2 get_battle_origin()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1041");
	}

	/// <summary>
	/// 原版棋盘矩形（视口坐标）
	/// </summary>
	public Rect2 get_board_rect()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1046");
	}

	/// <summary>
	/// 草坪层（植物 / 僵尸 / 机制节点都挂这里）
	/// </summary>
	public Control get_lawn()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1051");
	}

	/// <summary>
	/// 地形层（泳池水面这类画在实体下面的东西）
	/// </summary>
	public Control get_terrain()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1056");
	}

	/// <summary>
	/// 天气 / 演出层（浓雾、一次性特效），盖满视口
	/// </summary>
	public Control get_effects()
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1061");
	}

	#endregion

	#region 几何（原版 `GridToPixelX()` / `GridToPixelY()`）

	/// <summary>
	/// 格子左上角（`Lawn` 内坐标，与底图同一套 800x600 坐标）
	/// </summary>
	public Vector2 grid_to_pixel(int grid_col, int grid_row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1068");
	}

	/// <summary>
	/// 僵尸脚底 y（原版 `Zombie::GetPosYBasedOnRow()` = `Board::GetPosYBasedOnRow(mPosX + 40, row) - 30`）
	///
	/// 非屋顶 = 行顶 - 30；屋顶用末列 y（已含 -10），并按 `mPosX + 40 &lt; 440` 补斜坡。
	/// 僵尸往左走时 y 要跟着变，出生点算一次后别写死。
	/// </summary>
	public float get_zombie_y(float pos_x, int row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1082");
	}

	/// <summary>
	/// 整格矩形（种植 / 命中判定用）
	/// </summary>
	public Rect2 get_cell_rect(int grid_col, int grid_row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1092");
	}

	/// <summary>
	/// 这一格的「格子中心」（只需要几何中心的地方用；僵尸落行用 `get_zombie_y()`）
	/// </summary>
	public Vector2 get_cell_center(int grid_col, int grid_row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1097");
	}

	/// <summary>
	/// 植物的渲染锚点 = 格子左上（原版 `Plant::PlantInitialize()` 的 `mX/mY`
	/// 直接等于 `GridToPixelX/Y()`；R2GA 转出来的场景原点就是 reanim 原点，各部件自带偏移）。
	///
	/// 种下的植物与「目标格子幽灵」（`PlantPlacementPreview`）都用这个点，
	/// 别换成格子中心：那会把整株推到格子右下，跨到下一行去。
	/// 原版还有一档 `PlantDrawHeightOffset()`（花盆 / 睡莲 / 水面浮动 …）暂未移植，一律按 0。
	/// </summary>
	public Vector2 get_plant_anchor(int grid_col, int grid_row)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1108");
	}

	/// <summary>
	/// 鼠标点（视口 / 画布坐标）落在哪一格：返回 (列, 行)，点不在草坪上返回 (-1, -1)
	///
	/// 逐格判矩形而不是套公式反推：屋顶斜面每列的高度不同，反推要分情况；
	/// 9×6 格最多 54 次判矩形，点在草坪之外的点击本来就该走这条慢路径。
	/// </summary>
	public Vector2I get_cell_at(Vector2 point)
	{
		throw new NotImplementedException("TODO 移植 src/battle/maps/battle_map.gd:1116");
	}

	#endregion
}
