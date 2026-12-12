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
	/// 小推车 `mPosY` 相对格子顶的下沉量（原版 `LawnMowerInitialize()` 的 `+ 23.0f`）
	/// </summary>
	public const float MOWER_Y_OFFSET = 23.0f;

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
	///
	/// pak 里的 `fog.jpg` 是 **24 位无 alpha 的彩图**，透明度在配套的 `fog_.jpg` 灰度蒙版里
	/// （原版按「彩色图 + `_` 蒙版」成对加载）。直接铺 `fog.jpg` 会得到一整块不透明的亮方块，
	/// 所以这里用 `tools/bake_masked_image.py` 把蒙版烘进 alpha 存到 assets（同墓碑的烘法）。
	/// </summary>
	public const string FOG_TEXTURE = "res://assets/image/battle/fog.png";

	/// <summary>
	/// 单个雾 cel 的尺寸（原版 `DrawImageCelF(..., aCelCol)` 的框）
	/// </summary>
	public static readonly Vector2 FOG_CEL_SIZE = new Vector2(210.0f, 190.0f);

	/// <summary>
	/// 雾团横排 cel 数（`fog.jpg` = 8）
	/// </summary>
	public const int FOG_LOOK_COUNT = 8;

	/// <summary>
	/// 雾团 look 表的行数（原版 `mGridCelLook` 的第二维 `MAX_GRID_SIZE_Y` = 6；
	/// 第 7 行（`y = 6`）在 `DrawFog()` 里按 `y % 6` 复用第 0 行的 look）
	/// </summary>
	public const int FOG_LOOK_ROWS = 6;

	/// <summary>
	/// 雾团 look 的取值上限：原版 `mGridCelLook[i][k] = Rand(20)`，cel 取 `look % 8`，
	/// 同时拿 look 参与逐格明暗（`aColorVariant = 255 - look*1.5 - motion*1.5`）
	/// </summary>
	public const int FOG_LOOK_RANGE = 20;

	/// <summary>
	/// 最左一列的浓度上限（原版 `UpdateFog()` 的 `aFogMax = x == aLeft ? 200 : 255`）
	/// </summary>
	public const byte FOG_LEFT_MAX_ALPHA = 200;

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
	/// 雾第一行的上沿（原版 `DrawFog()` 的 `aPosY = y * 85 + 20`，`y = 0` 即 20）
	///
	/// 容器从这里往下裁：雾按原版 `RENDER_LAYER_FOG`(500000) 压在卡槽栏（`RENDER_LAYER_UI_BOTTOM`
	/// 100000）之上，所以顶部**不能**切在草坪上沿（80），否则会沿 y=80 拉出一条直边；
	/// 栅栏那一段交给 cel 自己的 alpha 羽化（贴图最上面 8 行全透明）。
	/// </summary>
	public const float FOG_TOP = 20.0f;

	/// <summary>
	/// 雾场的 `z_index`（原版 `RENDER_LAYER_FOG` 500000 在同屏最上层：粒子 307000 / TOP 400000 之上、
	/// 钱库 600000 之下）
	///
	/// 按 <see cref="RenderLayers"/> 的世界层表：行实体最高 296、种子包 500、花瓶锤 800、
	/// 顶层层 1000（粒子 / 种植 / 僵王）、僵王粒子 1010，所以雾取 <see cref="RenderLayers.WORLD_FOG"/> ——
	/// 盖住草坪 / 植物 / 僵尸 / 灌木 / 粒子，让给阳光（同一画布）与金币 / HUD（在 `UILayer`，跨层只看 `Layer`）。
	/// **不能留 0**：`CanvasItem` 的 `z_index` 是跨父节点的全局排序，雾只有 0 时
	/// 会被所有带 z 的实体反盖（灌木、植物、僵尸都能透出来，雾等于什么都没罩住）。
	/// </summary>
	public const int FOG_Z_INDEX = RenderLayers.WORLD_FOG;

	/// <summary>
	/// 雾浓度回长 / 清扫速度（原版 `UpdateFog()`：每 tick 长 3、清 6，100 tick/s）
	/// </summary>
	public const float FOG_REGROW_RATE = 300.0f;

	/// <summary>
	/// 三叶草把雾推走后，回程占多少秒（原版 `mFogBlownCountDown` 2000 tick）
	/// </summary>
	public const float FOG_RETURN_SECONDS = 20.0f;

	/// <summary>
	/// 雾漫进来的时长（秒）：原版 `CutScene` 在 `TimeFogRollIn` 那一拍把
	/// `mFogBlownCountDown` 置 200 tick，`Board::UpdateGame()` 按 200→0 走 EASE_OUT
	/// </summary>
	public const float FOG_ROLL_IN_SECONDS = 2.0f;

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
	/// 本关的战斗管理器（`BattleManager` 装配时塞进来）：地图是它的**兄弟**节点、不在它下面，
	/// 父链搜不到，所以走显式注入；只用来问「冰川菇冻住了没」
	/// </summary>
	public Node manager = null;

	/// <summary>
	/// 缓存的管理器（`manager` 没注入时的兜底：沿父链找有 `is_ice_frozen` 的节点）
	/// </summary>
	private Node _manager = null;

	/// <summary>
	/// 底图独立画布层（原版背景不是 render order 的一员，直接由 `Board::DrawBackdrop()` 先画；
	/// Dream 对应 `main_game_base.tscn` 的 `CanvasLayerBG`：`layer = -10`、`follow_viewport_enabled`）。
	/// 放在世界层（0）以下：底图永远最先画，植物 / 僵尸 / 阳光 / 卡槽栏（`HudLayer` 1）都盖它。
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

	// .tscn 的四层容器（源版是 `@onready var`；D0 生成器把 `@onready` 行整段漏了，这里补回同名字段）
	private TextureRect background = null;

	private Control terrain = null;

	private Control lawn = null;

	private Control effects = null;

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
	/// 每格用哪个 look（原版 `mGridCelLook[col][row]`，0~19）：cel 取 `look % 8`，
	/// look 同时参与逐格明暗；行数只有 6，第 7 行复用第 0 行
	/// </summary>
	private Godot.Collections.Array<int[]> _fog_looks = new Godot.Collections.Array<int[]> {  };

	/// <summary>
	/// 雾的动画时钟（秒）：原版 `mMainCounter`（100 tick/s）驱动 `DrawFog()` 里
	/// `aMotion = 13 + 4*sin(aTime/900 + phaseY) + 8*sin(aTime/500 + phaseX)` 的呼吸
	/// </summary>
	private float _fog_seconds = 0.0f;

	/// <summary>
	/// 整体浓度倍率 0~1（默认 1；原版没有这么一层，这里只给 `set_fog_alpha()` 留口子）
	/// </summary>
	private float _fog_fade = 1.0f;

	/// <summary>
	/// 雾漫进来还剩多少秒（0 = 已停到位；原版 `mFogBlownCountDown`）
	/// </summary>
	private float _fog_roll_in_left = 0.0f;

	/// <summary>
	/// 这一轮漫进来的总时长（秒），用来算 EASE_OUT 进度
	/// </summary>
	private float _fog_roll_in_total = 1.0f;

	/// <summary>
	/// 进关后雾还停在屏外等「漫进来」那一拍。
	///
	/// **必须单独记状态**：只看 `_fog_roll_in_left == 0` 会把「还没开滚」和「已经滚完」混为一谈，
	/// 偏移缓动就会在进关第一帧把雾从屏外一路拉到 0（错的那一次起雾），等到小推车那拍
	/// `roll_in_fog()` 再把它甩回屏外重滚一遍（雾消失 → 又起一次）。
	/// </summary>
	private bool _fog_parked = true;

	/// <summary>
	/// 当前雾偏移（原版 `mFogOffset`，px）：0 = 停在左侧，越大雾越往右被推走
	/// </summary>
	private float _fog_offset = 0.0f;

	/// <summary>
	/// 三叶草吹雾剩余秒数；&lt;= 0 = 正常
	/// </summary>
	private float _fog_blow_left = 0.0f;

	/// <summary>
	/// 本关雾从第几列开始（原版 `LeftFogColumn()`：非冒险 5、4-1 = 6、4-2~4-6 = 5、4-7 起 = 4）
	/// </summary>
	private int _fog_left_column = 5;

	/// <summary>
	/// 冰道（冰车铺出来的那条；只有冰车走过的行才有内容，节点本身常驻）
	/// </summary>
	private IceTrail _ice_trail = null;

	/// <summary>
	/// 每行右侧的灌木丛（原版 `Board::InitBushes()`；前院 / 泳池四张底图才有，屋顶没有）
	/// </summary>
	private LawnBushes _bushes = null;

	/// <summary>
	/// 屋顶右侧的树影 + 电线杆（Android TV 版 `Board::DrawCoverLayer()`；只有屋顶三张图有）
	/// </summary>
	private RoofCover _roof_cover = null;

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
		background = GetNodeOrNull<TextureRect>("Background");
		terrain = GetNodeOrNull<Control>("Terrain");
		lawn = GetNodeOrNull<Control>("Lawn");
		effects = GetNodeOrNull<Control>("Effects");
		_isolate_background_layer();
		relayout();
		GetViewport().SizeChanged += relayout;
		if (GameplaySettings.Instance != null)
		{
			GameplaySettings.Instance.Changed += _on_gameplay_setting_changed;
		}
		// 只有教程让草皮闪 / 有水面 / 有雾的那几段才需要每帧刷
		SetProcess(false);
	}

	public override void _ExitTree()
	{
		if (GameplaySettings.Instance != null)
		{
			GameplaySettings.Instance.Changed -= _on_gameplay_setting_changed;
		}
	}

	/// <summary>
	/// 设置页的开关改了立刻生效（不必退出战斗）：只切灌木丛 / 屋顶电线杆的可见性，出怪与判定都不受影响
	/// </summary>
	private void _on_gameplay_setting_changed(StringName key, bool value)
	{
		if (key != GameplaySettings.KEY_SHOW_LAWN_BUSHES)
		{
			return;
		}
		if (_bushes != null && GodotObject.IsInstanceValid(_bushes))
		{
			_bushes.set_enabled(value);
		}
		if (_roof_cover != null && GodotObject.IsInstanceValid(_roof_cover))
		{
			_roof_cover.set_enabled(value);
		}
	}

	/// <summary>
	/// 把 `Background` 挪进独立 `CanvasLayer(-10)`：底图仍然跟着相机（`follow_viewport_enabled`），
	/// 但绘制顺序掉到世界层以下：底图永远最先画，植物 / 僵尸 / 阳光 / 卡槽栏（`HudLayer` 1）都盖它。
	///
	/// 本节点（`BattleMap`）必须在视口原点：`relayout()` 写的 `background.position` 仍是 800x600 口径，
	/// 跨到 CanvasLayer 后按世界坐标解释（`follow_viewport_enabled` 的层变换恒等于相机变换）。
	/// </summary>
	public void _isolate_background_layer()
	{
		if (background != null && !(background.GetParent() is CanvasLayer))
		{
			var layer = new CanvasLayer();
			layer.Name = "BackgroundLayer";
			layer.Layer = BACKGROUND_LAYER;
			layer.FollowViewportEnabled = true;
			AddChild(layer);
			background.Reparent(layer);
		}
		_ensure_sod_root();
	}

	/// <summary>
	/// 草皮的父画布（`BackgroundLayer` 里、底图之后的一块 800x600 空画布）
	///
	/// 底图已经在 -10，草皮必须与它同层且排在它后面：否则 1-4 的整高揭示图会盖住卡槽栏。
	/// </summary>
	public Control _ensure_sod_root()
	{
		if (_sod_root != null && GodotObject.IsInstanceValid(_sod_root))
		{
			return _sod_root;
		}
		if (background == null)
		{
			return null;
		}
		var layer = background.GetParent() as CanvasLayer;
		if (layer == null)
		{
			return null;
		}
		_sod_root = new Control();
		_sod_root.Name = "SodLayer";
		_sod_root.MouseFilter = MouseFilterEnum.Ignore;
		_sod_root.Size = BOARD_SIZE;
		layer.AddChild(_sod_root);
		// 紧跟在底图后面（同一 CanvasLayer 内按树序画）
		layer.MoveChild(_sod_root, Math.Min(background.GetIndex() + 1, layer.GetChildCount() - 1));
		return _sod_root;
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
		if (scene_setting == null)
		{
			Log.Error("BattleMap：场景数据为空，地图没有装配");
			return false;
		}
		setting = scene_setting;
		rows = setting.get_rows();
		cell_height = setting.get_cell_height();
		roof_slope = setting.is_roof_stage();
		pool_rows = setting.get_pool_rows();
		_apply_background();
		_build_cells();
		_build_pool_water();
		_build_fog();
		_build_ice();
		_build_cover_layer();
		_teardown_storm();
		relayout();
		_play_intro();
		EmitSignal(SignalName.activated, setting);
		return true;
	}

	/// <summary>
	/// 本关只开放哪几行（空 = 全部行）；关卡流程开头 `set_playable_rows()` 写
	///
	/// 种植校验 / 出怪选行 / 小推车都只读这一份（`can_use_row()` / `get_playable_rows()`）。
	/// </summary>
	public void set_playable_rows(GodotArray rows)
	{
		playable_rows.Clear();
		foreach (Variant row in rows)
		{
			playable_rows.Add(row.AsInt32());
		}
	}

	/// <summary>
	/// 本关能种 / 能出怪的行（空 = 全部行）；小推车也按它建
	/// </summary>
	public Godot.Collections.Array<int> get_playable_rows()
	{
		return (Godot.Collections.Array<int>)playable_rows.Duplicate();
	}

	/// <summary>
	/// 这一行能不能种 / 能不能出怪（空表 = 全部行）
	/// </summary>
	public bool can_use_row(int row)
	{
		return playable_rows.Count == 0 || playable_rows.Contains(row);
	}

	/// <summary>
	/// 换成本关的底图（原版首周目前四关共用 `IMAGE_BACKGROUND1UNSODDED`）
	///
	/// 贴着 `Activate()` 之后调（关卡流程开头），底图尺寸变了要重算居中偏移。
	/// </summary>
	public void set_unsodded_background(string path)
	{
		if (background == null || string.IsNullOrEmpty(path))
		{
			return;
		}
		Texture2D texture = AssetRegistry.get_texture(path);
		if (texture == null)
		{
			Log.Warn($"BattleMap：未铺草皮底图取不到（{path}）");
			return;
		}
		background.Texture = texture;
		background.Size = texture.GetSize();
		relayout();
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
		_clear_sod_reveal();
		Control parent = _ensure_sod_root();
		if (parent == null)
		{
			// 没有独立背景层时退回地形层（生成 / 探针等异常路径，正常游戏不会走）
			parent = terrain;
			Log.Warn("BattleMap：草皮没有背景层可挂，退回 Terrain");
		}
		if (parent == null)
		{
			return;
		}
		_sod_roll_specs = _resolve_sod_rolls(rolls ?? new GodotArray());
		foreach (Variant layer_value in layers)
		{
			var layer = (GodotDictionary)layer_value;
			string path = layer.ContainsKey("texture") ? layer["texture"].AsString() : "";
			Texture2D texture = AssetRegistry.get_texture(path);
			if (texture == null)
			{
				Log.Warn($"BattleMap：草皮图取不到（{path}）");
				continue;
			}
			bool reveal = layer.ContainsKey("reveal") && layer["reveal"].AsBool();
			float full_width = layer.ContainsKey("width")
				? layer["width"].AsSingle()
				: (float)texture.GetWidth();
			Texture2D source = _make_sod_source(texture, layer, full_width);
			var clip = new Control();
			clip.Name = $"SodLayer{_sod_layer_nodes.Count}";
			clip.ClipContents = true;
			clip.MouseFilter = MouseFilterEnum.Ignore;
			clip.Position = layer.ContainsKey("position") ? layer["position"].AsVector2() : Vector2.Zero;
			clip.Size = new Vector2(reveal ? 0.0f : full_width, (float)texture.GetHeight());
			parent.AddChild(clip);
			var rect = new TextureRect();
			rect.Texture = source;
			rect.StretchMode = TextureRect.StretchModeEnum.Keep;
			rect.MouseFilter = MouseFilterEnum.Ignore;
			clip.AddChild(rect);
			_sod_layer_nodes.Add(clip);
			if (reveal)
			{
				_sod_reveal_clips.Add(clip);
				var widths = new float[_sod_reveal_widths.Length + 1];
				Array.Copy(_sod_reveal_widths, widths, _sod_reveal_widths.Length);
				widths[_sod_reveal_widths.Length] = full_width;
				_sod_reveal_widths = widths;
			}
		}
		_sod_played = false;
	}

	/// <summary>
	/// 揭示层的贴图源：`src_x &gt; 0` 时裁源图那一段（1-4 用正常底图揭开最后两行）
	/// </summary>
	public Texture2D _make_sod_source(Texture2D texture, GodotDictionary layer, float full_width)
	{
		float src_x = layer.ContainsKey("src_x") ? layer["src_x"].AsSingle() : 0.0f;
		if (src_x <= 0.0f)
		{
			return texture;
		}
		var atlas = new AtlasTexture();
		atlas.Atlas = texture;
		atlas.Region = new Rect2(src_x, 0.0f, full_width, (float)texture.GetHeight());
		return atlas;
	}

	/// <summary>
	/// 铺草卷布局：关卡给了就用它，空表退回 1-1 的单卷口径
	/// </summary>
	public Godot.Collections.Array<GodotDictionary> _resolve_sod_rolls(GodotArray specs)
	{
		var rolls = new Godot.Collections.Array<GodotDictionary> { };
		foreach (Variant spec in specs)
		{
			rolls.Add((GodotDictionary)spec);
		}
		if (rolls.Count == 0)
		{
			foreach (GodotDictionary spec in DEFAULT_SOD_ROLLS)
			{
				rolls.Add(spec);
			}
		}
		return rolls;
	}

	/// <summary>
	/// 草皮从左往右铺开（原版 `CutScene::Update()` 的 `TimeRollSodStart..End`，6000~8000ms）
	///
	/// 起卷的同一刻撒泥 + 响 digger（`SodRollEffect`），铺满即返回；没有揭示层的关直接返回。
	/// 铺满时长固定 [constant DEFAULT_SOD_SECONDS]（2 秒）。
	///
	/// 返回是否真的起卷：`false` = 本关没有揭示层 / 已经铺过，调用方不用白等 2 秒。
	/// </summary>
	public bool play_sod_reveal()
	{
		if (_sod_played || _sod_reveal_clips.Count == 0)
		{
			return false;
		}
		_sod_played = true;
		Tween tween = CreateTween();
		tween.SetParallel(true);
		for (int i = 0; i < _sod_reveal_clips.Count; i++)
		{
			tween.TweenProperty(_sod_reveal_clips[i], "size:x", _sod_reveal_widths[i],
				DEFAULT_SOD_SECONDS);
		}
		// 原版同一时刻起卷 / 撒泥 / 响 digger（CutScene.cpp 的 TimeRollSodStart）：
		// 1-1 单卷、1-2 / 1-4 各两卷，偏移与粒子落点由关卡参数给。
		// 草皮卷也放背景层：1-4 顶上一卷正好从卡槽下沿滚过，挂在世界层会盖住卡片。
		Node roll_parent = _sod_root != null && GodotObject.IsInstanceValid(_sod_root)
			? _sod_root
			: terrain;
		foreach (GodotDictionary spec in _sod_roll_specs)
		{
			Vector2 offset = spec.ContainsKey("offset") ? spec["offset"].AsVector2() : Vector2.Zero;
			Vector2 particle = spec.ContainsKey("particle") ? spec["particle"].AsVector2() : SodRollEffect.PARTICLE_ORIGIN;
			_sod_roll_effects.Add(
				SodRollEffect.spawn(roll_parent, DEFAULT_SOD_SECONDS, offset, particle));
		}
		// 源版是 `await _sod_tween.finished`：C# 版只报「起没起卷」，等铺满由调用方按
		// `DEFAULT_SOD_SECONDS` 计时（补间被掐不发 finished，await 会挂死协程）
		_sod_tween = tween;
		tween.Finished += () =>
		{
			if (_sod_tween == tween)
			{
				_sod_tween = null;
			}
		};
		return true;
	}

	/// <summary>
	/// 开 / 关草皮闪烁：打开后每帧把所有草皮层刷成 `GetFlashingColor(mMainCounter, 75)`
	///
	/// 原版做法是在草皮上再画一遍 `IMAGE_SOD1ROW`、颜色 = 那个灰度（`SetColorizeImages(true)`），
	/// 盖住底下一模一样的那张 → 视觉等价于把草皮本身按灰度染色，所以这里直接写 `modulate`。
	/// 原版只有 1-1 的「点草地种下种子」这一步会进这个状态（1-2 的教程是向日葵，不进）。
	/// </summary>
	public void set_sod_flash(bool active)
	{
		if (_sod_flash == active)
		{
			return;
		}
		_sod_flash = active;
		_sod_flash_seconds = 0.0f;
		SetProcess(active || _fog_field != null || _pool_material != null);
		_apply_sod_flash(active);
	}

	/// <summary>
	/// 每帧推进：草皮闪烁相位 + 水面时间轴 + 雾的淡入 / 吹散 / 回长
	/// </summary>
	public override void _Process(double delta)
	{
		float dt = (float)delta;
		if (_sod_flash)
		{
			_sod_flash_seconds += dt;
			_apply_sod_flash(true);
		}
		_advance_pool(dt);
		_advance_fog(dt);
	}

	/// <summary>
	/// 取管理中心：优先用注入的 `manager`（`BattleManager` 装配时塞进来），没有再沿父链找
	///
	/// 时间轴计时只在 `BattleManager` 存一份，地图 / 植物 / 僵尸都问同一处。
	/// </summary>
	public Node _resolve_manager()
	{
		if (manager != null && GodotObject.IsInstanceValid(manager))
		{
			return manager;
		}
		if (_manager == null || !GodotObject.IsInstanceValid(_manager))
		{
			_manager = _find_manager();
		}
		return _manager;
	}

	/// <summary>
	/// 往上找 `BattleManager`（认 `is_ice_frozen` 这个方法，不写死类型与层数；注入失效时的兜底）
	/// </summary>
	public Node _find_manager()
	{
		Node node = GetParent();
		while (node != null)
		{
			if (node.HasMethod("is_ice_frozen"))
			{
				return node;
			}
			node = node.GetParent();
		}
		return null;
	}

	/// <summary>
	/// 池面是不是被冰川菇冻着（原版 `Board::mIceTrapCounter &gt; 0`）：计时器归 `BattleManager` 一份，
	/// 这里只问一句，不另存一遍
	///
	/// `ZombiePoolComponent` 从僵尸父链往上找的就是这个方法（僵尸挂 `Lawn`，`Lawn` 的父就是本节点）。
	/// </summary>
	public bool is_pool_frozen()
	{
		Node controller = _resolve_manager();
		if (controller == null)
		{
			return false;
		}
		return controller.Call("is_ice_frozen").AsBool();
	}

	/// <summary>
	/// 池面还剩多少秒化开（原版把这剩余时间抄给踩上冰面的僵尸）
	/// </summary>
	public float get_pool_ice_left()
	{
		Node controller = _resolve_manager();
		if (controller == null)
		{
			return 0.0f;
		}
		return controller.Call("get_ice_left").AsSingle();
	}

	/// <summary>
	/// 冰川菇整屏冰冻开闸（原版 `Plant::IceZombies()` 的 `mIceTrapCounter = 300`）：
	/// 计时只有一份、在 `BattleManager`，地图只做转发，免得植物各自找管理器（管理器不是植物的祖先）
	/// </summary>
	public void note_ice_freeze(float seconds = BattleManager.ICE_TRAP_SECONDS)
	{
		Node controller = _resolve_manager();
		if (controller != null)
		{
			controller.Call("note_ice_freeze", seconds);
		}
	}

	/// <summary>
	/// 末日菇留弹坑（原版 `Board::AddACrater(mPlantCol, mRow)->mGridItemCounter = 18000`）：
	/// 弹坑节点与计时都在 `BattleManager`，地图只做转发 —— 管理器不是植物的祖先，
	/// 植物（挂在 `Lawn` 下）沿父链找过去只会找到本节点，由本节点递给它。
	/// </summary>
	public void note_crater(int lane, int col, float seconds)
	{
		Node controller = _resolve_manager();
		if (controller != null)
		{
			controller.Call("add_crater", lane, col, seconds);
		}
	}

	/// <summary>
	/// 水面时间轴：照原版 `mPoolCounter` 按 100 tick/秒累加，再写进 shader。
	///
	/// 不用 shader 的 `TIME`：原版这个计数器是**逻辑帧**，暂停 / 判负过场会停表；
	/// 这里本节点一进 `get_tree().paused` 就不 `_process`，同样停下来。
	/// 池面被冰川菇冻住时也停（原版 `Board::Update()` 的 `!mIceTrapCounter` 门）。
	/// </summary>
	public void _advance_pool(float delta)
	{
		if (_pool_material == null || delta <= 0.0f || is_pool_frozen())
		{
			return;
		}
		_pool_ticks += delta * POOL_TICKS_PER_SECOND;
		_pool_material.SetShaderParameter("pool_ticks", _pool_ticks);
	}

	/// <summary>
	/// 把灰度写到每一层草皮；关掉时恢复原色
	/// </summary>
	public void _apply_sod_flash(bool active)
	{
		Color tint = active
			? GlobalUtils.Instance.flashing_color_at(_sod_flash_seconds, SOD_FLASH_SECONDS)
			: Colors.White;
		foreach (Control node in _sod_layer_nodes)
		{
			if (GodotObject.IsInstanceValid(node))
			{
				node.Modulate = tint;
			}
		}
	}

	public void _clear_sod_reveal()
	{
		if (_sod_tween != null && _sod_tween.IsValid())
		{
			_sod_tween.Kill();
		}
		_sod_tween = null;
		set_sod_flash(false);
		_sod_played = false;
		_sod_reveal_clips.Clear();
		_sod_reveal_widths = new float[] { };
		_sod_roll_specs.Clear();
		foreach (Control node in _sod_layer_nodes)
		{
			if (GodotObject.IsInstanceValid(node))
			{
				node.QueueFree();
			}
		}
		_sod_layer_nodes.Clear();
		foreach (SodRollEffect effect in _sod_roll_effects)
		{
			if (GodotObject.IsInstanceValid(effect))
			{
				effect.QueueFree();
			}
		}
		_sod_roll_effects.Clear();
	}

	/// <summary>
	/// 是否已经套过场景数据
	/// </summary>
	public bool is_activated()
	{
		return setting != null;
	}

	/// <summary>
	/// 本次装配的场景数据（未激活时为 null）
	/// </summary>
	public BattleSceneSetting get_setting()
	{
		return setting;
	}

	/// <summary>
	/// 底图染色立即套上（入场淡入由 `_play_intro()` 做）
	/// </summary>
	public void _apply_background()
	{
		if (background == null)
		{
			return;
		}
		background.Modulate = Colors.White;
		Texture2D texture = background.Texture;
		if (texture != null)
		{
			background.Size = texture.GetSize();
		}
	}

	/// <summary>
	/// 入场：月夜屋顶从原色压到场景染色
	///
	/// 雾**不在这里**：原版进关时雾还在屏外（`InitLevel()` 把 `mFogOffset` 吹到
	/// `1065 - 左沿列 * 80`），过场末段才由 `roll_in_fog()` 漫进来（见 `模块/迷雾.md` §3）。
	/// </summary>
	public void _play_intro()
	{
		if (setting != null && setting.color_tint != Colors.White && background != null)
		{
			Tween tint_tween = CreateTween();
			tint_tween.TweenProperty(background, "modulate", setting.color_tint, TINT_INTRO_TIME);
		}
	}

	#endregion

	#region 每格信息

	/// <summary>
	/// 重建每格信息表（`Vector2i(col, row)` → 坐标 / 尺寸 / 地形 / 是否水道）
	/// </summary>
	public void _build_cells()
	{
		_cells.Clear();
		for (int row = 0; row < rows; row++)
		{
			for (int col = 0; col < COLUMNS; col++)
			{
				Rect2 rect = get_cell_rect(col, row);
				BattleSceneSetting.Terrain cell_terrain = get_cell_terrain(col, row);
				_cells[new Vector2I(col, row)] = new GodotDictionary
				{
					{ (Variant)"col", (Variant)col },
					{ (Variant)"row", (Variant)row },
					{ (Variant)"position", (Variant)rect.Position },
					{ (Variant)"center", (Variant)(rect.Position + rect.Size * 0.5f) },
					{ (Variant)"size", (Variant)rect.Size },
					{ (Variant)"terrain", (Variant)(int)cell_terrain },
					{ (Variant)"is_pool", (Variant)(cell_terrain == BattleSceneSetting.Terrain.POOL) },
				};
			}
		}
	}

	/// <summary>
	/// 一格的信息（`position` 左上 / `center` 中心 / `size` / `terrain` / `is_pool`）；
	/// 越界返回空字典
	/// </summary>
	public GodotDictionary get_cell_info(int col, int row)
	{
		Variant key = new Vector2I(col, row);
		return _cells.ContainsKey(key) ? (GodotDictionary)_cells[key] : new GodotDictionary { };
	}

	/// <summary>
	/// 这一格的地形（原版 `mGridSquareType[x][y]`）：水道行 → POOL，其余按行地形
	/// </summary>
	public BattleSceneSetting.Terrain get_cell_terrain(int col, int row)
	{
		if (col < 0 || col >= COLUMNS || row < 0 || row >= rows)
		{
			return BattleSceneSetting.Terrain.LAND;
		}
		if (is_pool_row(row))
		{
			return BattleSceneSetting.Terrain.POOL;
		}
		return setting != null ? setting.get_terrain(row) : BattleSceneSetting.Terrain.LAND;
	}

	/// <summary>
	/// 这一格是不是水面（原版 `Board::IsPoolSquare()`）
	/// </summary>
	public bool is_pool_cell(int col, int row)
	{
		return get_cell_terrain(col, row) == BattleSceneSetting.Terrain.POOL;
	}

	/// <summary>
	/// 这一行是不是水道（原版 `Plant::IsAquatic()` 的落位判据）
	/// </summary>
	public bool is_pool_row(int row)
	{
		return pool_rows.Contains(row);
	}

	/// <summary>
	/// 是否夜晚（原版 `Board::StageIsNight()`：夜晚前院、浓雾、月夜屋顶…）
	/// </summary>
	public bool is_night()
	{
		return setting != null && setting.is_night();
	}

	public bool is_fog()
	{
		return setting != null && setting.is_fog && !fog_suppressed;
	}

	/// <summary>
	/// 场景有雾但本关不铺雾（原版 `Board::StageHasFog()` 的隐形战争例外）：
	/// 由 `BattleManager._attach_map()` 在 `activate()` 之前写，雾层整段不建
	/// </summary>
	public bool fog_suppressed = false;

	public bool is_pool_stage()
	{
		return setting != null && setting.is_pool_stage();
	}

	public bool is_roof_stage()
	{
		return setting != null && setting.is_roof_stage();
	}

	/// <summary>
	/// 种植是否必须垫花盆（原版 `StageHasRoof()`）
	/// </summary>
	public bool needs_flower_pot()
	{
		return setting != null && setting.needs_flower_pot();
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
		if (terrain == null)
		{
			return;
		}
		// 顺带摘掉旧版的两层节点：老存档 / 探针重建时不会留下半套水面
		_remove_child_named(terrain, "PoolBase");
		_remove_child_named(terrain, "PoolShading");
		_remove_child_named(terrain, "PoolWater");
		_remove_child_named(terrain, "PoolSparkly");
		_pool_material = null;
		_pool_ticks = 0.0f;
		if (!is_pool_stage())
		{
			return;
		}
		TextureRect water = _add_terrain_texture("PoolWater",
			is_night() ? POOL_BASE_NIGHT : POOL_BASE_DAY, POOL_ORIGIN, POOL_SIZE);
		if (water == null)
		{
			return;
		}
		water.Material = _make_pool_material();
		_pool_material = water.Material as ShaderMaterial;
		if (_pool_material != null)
		{
			_pool_material.SetShaderParameter("pool_ticks", 0.0f);
			SetProcess(true);
		}
		// 波光只有白天泳池有（原版 `mBackground == BACKGROUND_3_POOL` 才加）
		if (!is_night())
		{
			_add_pool_sparkly();
		}
	}

	/// <summary>
	/// 白天泳池的常驻波光：压在植物下面（`Terrain` 层、水面之后）
	/// </summary>
	public void _add_pool_sparkly()
	{
		PoolSparkly sparkly = PoolSparkly.attach(terrain);
		if (sparkly == null)
		{
			Log.Warn("BattleMap：泳池波光没建起来（缺贴图）");
		}
	}

	/// <summary>
	/// 水面 shader 材质：底色走节点自己的贴图，明暗层 / 焦散 / 昼夜当 uniform 传
	/// </summary>
	public ShaderMaterial _make_pool_material()
	{
		var shader = AssetRegistry.get_resource(POOL_WATER_SHADER) as Shader;
		if (shader == null)
		{
			Log.Error($"BattleMap：取不到水面 shader {POOL_WATER_SHADER}");
			return null;
		}
		Texture2D shading = AssetRegistry.get_texture(
			is_night() ? POOL_SHADING_NIGHT : POOL_SHADING_DAY);
		Texture2D caustic = AssetRegistry.get_texture(POOL_CAUSTIC);
		if (shading == null || caustic == null)
		{
			return null;
		}
		var material = new ShaderMaterial();
		material.Shader = shader;
		material.SetShaderParameter("shading_tex", shading);
		material.SetShaderParameter("caustic_tex", caustic);
		material.SetShaderParameter("is_night", is_night() ? 1.0f : 0.0f);
		return material;
	}

	/// <summary>
	/// 往地形层放一张按原版尺寸画的贴图（`res://` 路径走 `AssetRegistry`）；取不到贴图返回 null
	/// </summary>
	public TextureRect _add_terrain_texture(string node_name, string texture_path,
			Vector2 at, Vector2 texture_size)
	{
		Texture2D texture = AssetRegistry.get_texture(texture_path);
		if (texture == null)
		{
			Log.Error($"BattleMap：取不到水面贴图 {texture_path}");
			return null;
		}
		var rect = new TextureRect();
		rect.Name = node_name;
		rect.Texture = texture;
		rect.MouseFilter = MouseFilterEnum.Ignore;
		// 先放开最小尺寸限制再设 size，否则会被贴图原始尺寸（721x162）夹回
		rect.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
		rect.StretchMode = TextureRect.StretchModeEnum.Scale;
		rect.Position = at;
		rect.Size = texture_size;
		terrain.AddChild(rect);
		return rect;
	}

	/// <summary>
	/// 先摘再排队释放：同名节点当帧重建时不会撞名
	/// </summary>
	public void _remove_child_named(Node parent, string child_name)
	{
		Node old = parent.GetNodeOrNull(new NodePath(child_name));
		if (old == null)
		{
			return;
		}
		parent.RemoveChild(old);
		old.QueueFree();
	}

	/// <summary>
	/// 建雾：照原版 `Board::DrawFog()` 逐格铺雾 cel（贴图 = `fog.jpg` + `fog_` 蒙版烘成的 RGBA 图）
	///
	/// 原版按 `mFogOffset` 把整片雾往右推、每格独立算浓度（路灯花清洞、三叶草吹走、按 tick 回长）。
	/// 这里同样是 13x7 个 `Sprite2D`，每帧只改 `position` / `modulate`（cels 的 cel 与明暗都来自 look 表）。
	/// 容器从雾第一行的上沿（`origin.y + FOG_TOP`）往下裁：雾在原版就在卡槽栏之上
	/// （`RENDER_LAYER_FOG` 500000 &gt; `RENDER_LAYER_UI_BOTTOM` 100000），顶部保留 cel 的羽化，不切直边。
	/// </summary>
	public void _build_fog()
	{
		_teardown_fog();
		if (effects == null || !is_fog())
		{
			return;
		}
		_remove_child_named(effects, "FogOverlay");
		var field = new Control();
		field.Name = "FogField";
		field.MouseFilter = MouseFilterEnum.Ignore;
		field.ClipContents = true;
		// 世界层最上层（原版 RENDER_LAYER_FOG）：不给 z 的话雾在 0，灌木 / 植物 / 僵尸全都比它高
		field.ZIndex = FOG_Z_INDEX;
		effects.AddChild(field);
		_fog_field = field;
		Texture2D texture = AssetRegistry.get_texture(FOG_TEXTURE);
		if (texture == null)
		{
			Log.Error($"BattleMap：取不到雾贴图 {FOG_TEXTURE}");
			return;
		}
		var rng = new RandomNumberGenerator();
		rng.Randomize();
		_fog_alpha.Clear();
		_fog_looks.Clear();
		_fog_sprites.Clear();
		// look 表按列生成、只有 6 行（原版 `Board::InitLevel` 的 `mGridCelLook[i][k] = Rand(20)`；
		// 那段循环 k 写到 `MAX_GRID_SIZE_Y` 是越界写，`DrawFog()` 只读 `y % MAX_GRID_SIZE_Y`，故 6 行够）
		for (int row = 0; row < FOG_LOOK_ROWS; row++)
		{
			var looks = new int[FOG_COLUMNS];
			for (int col = 0; col < FOG_COLUMNS; col++)
			{
				looks[col] = rng.RandiRange(0, FOG_LOOK_RANGE - 1);
			}
			_fog_looks.Add(looks);
		}
		for (int row = 0; row < FOG_ROWS; row++)
		{
			var alphas = new byte[FOG_COLUMNS];
			Array.Fill(alphas, (byte)255);
			for (int col = 0; col < FOG_COLUMNS; col++)
			{
				if (col == _fog_left_column)
				{
					alphas[col] = FOG_LEFT_MAX_ALPHA;
				}
			}
			_fog_alpha.Add(alphas);
		}
		for (int row = 0; row < FOG_ROWS; row++)
		{
			for (int col = 0; col < FOG_COLUMNS; col++)
			{
				var sprite = new Sprite2D();
				sprite.Name = $"Fog_{col}_{row}";
				sprite.Texture = texture;
				sprite.Centered = false;
				sprite.RegionEnabled = true;
				int cel = _fog_look_cel(col, row);
				sprite.RegionRect = new Rect2(cel * FOG_CEL_SIZE.X, 0.0f,
					FOG_CEL_SIZE.X, FOG_CEL_SIZE.Y);
				sprite.Visible = col >= _fog_left_column;
				_fog_field.AddChild(sprite);
				_fog_sprites.Add(sprite);
			}
		}
		_fog_offset = _fog_max_offset();
		_fog_blow_left = 0.0f;
		_fog_fade = 1.0f;
		_fog_seconds = 0.0f;
		_fog_roll_in_left = 0.0f;
		_fog_roll_in_total = FOG_ROLL_IN_SECONDS;
		_fog_parked = true;
		_place_fog_field();
		_apply_fog();
		SetProcess(true);
	}

	/// <summary>
	/// 拆掉整套雾节点（重开 / 换关时）
	/// </summary>
	public void _teardown_fog()
	{
		if (_fog_field != null && GodotObject.IsInstanceValid(_fog_field))
		{
			if (_fog_field.GetParent() != null)
			{
				_fog_field.GetParent().RemoveChild(_fog_field);
			}
			_fog_field.QueueFree();
		}
		_fog_field = null;
		_fog_sprites.Clear();
		_fog_alpha.Clear();
		_fog_looks.Clear();
		SetProcess(_sod_flash || _pool_material != null);
	}

	/// <summary>
	/// 由 `BattleManager` 在进关前写（左沿列由关卡数据 `BattleLevel.fog_left_column()` 给，地图不认关号）
	/// </summary>
	public void set_fog_left_column(int left_column)
	{
		if (left_column > 0)
		{
			_fog_left_column = left_column;
		}
	}

	/// <summary>
	/// 当前雾浓度（0~1）；没有雾返回 0
	/// </summary>
	public float get_fog_alpha()
	{
		return _fog_field != null ? _fog_fade : 0.0f;
	}

	/// <summary>
	/// 设置整体雾浓度（0 = 无雾，1 = 正常）；没有雾层时忽略
	/// </summary>
	public void set_fog_alpha(float alpha)
	{
		if (_fog_field != null)
		{
			_fog_fade = Mathf.Clamp(alpha, 0.0f, 1.0f);
		}
	}

	/// <summary>
	/// 路灯花 / 火炬树桩清雾（原版 `Board::ClearFogAroundPlant()`）
	///
	/// [param cols] / [param rows] 是半宽：路灯花 (3, 1)（列 ±3、行 ±1），火炬树桩 (0, 0)（只清自己）。
	/// 雾被三叶草推走时格子会横向错位，原版用 `(mFogOffset + 50) / 100` 折算，这里照抄。
	/// </summary>
	public void clear_fog_area(int col, int row, int cols, int rows)
	{
		if (_fog_field == null)
		{
			return;
		}
		int offset_x = (int)((_fog_offset + 50.0f) / 100.0f);
		for (int r = Math.Max(row - rows, 0); r < Math.Min(row + rows + 1, FOG_ROWS); r++)
		{
			byte[] alphas = _fog_alpha[r];
			for (int c = Math.Max(_fog_left_column, col - cols); c < Math.Min(col + cols + 1, FOG_COLUMNS); c++)
			{
				if (Math.Abs(c + offset_x - col) > cols)
				{
					continue;
				}
				alphas[c] = 0;
			}
			// `PackedByteArray` 是值类型：改完必须写回，否则动的是副本
			_fog_alpha[r] = alphas;
		}
	}

	/// <summary>
	/// 雾漫进来（原版 `CutScene` 的「浓雾的更新」那一拍，`TimeFogRollIn` = 5950ms + 铺草 / 墓碑 /
	/// 戴夫时长）：`mFogBlownCountDown` 压到 200，`Board::UpdateGame()` 用 EASE_OUT 把
	/// `mFogOffset` 从 `aMaxFogOffset` 推回 0 —— 雾从棋盘右沿滑进来，2 秒到位。
	///
	/// 进关时雾停在屏外，所以要等流程走到小推车那一拍才调这里；重复调用是幂等的
	/// （已经在漫 / 已经到位就什么都不做），`init_lawn_mover()` 与「准备安放植物」两处都可以调。
	/// </summary>
	public void roll_in_fog(float seconds = FOG_ROLL_IN_SECONDS)
	{
		// 只从「停在屏外」那一次起滚：已经在滚 / 已经到位（`_fog_parked == false`）都别再来一次，
		// 否则会把它从 0 甩回屏外重滚（小推车之后隔了几秒再调到本函数就会看见「雾消失又起一次」）
		if (_fog_field == null || !_fog_parked || _fog_roll_in_left > 0.0f)
		{
			return;
		}
		_fog_parked = false;
		_fog_roll_in_total = Mathf.Max(seconds, 0.01f);
		_fog_roll_in_left = _fog_roll_in_total;
	}

	/// <summary>
	/// 雾还在漫进来（过场演出要等它到位再开战 / 出字卡）
	/// </summary>
	public bool is_fog_rolling_in()
	{
		return _fog_field != null && _fog_roll_in_left > 0.0f;
	}

	/// <summary>
	/// 等雾漫到位；没有雾 / 已经到位时立即返回
	/// </summary>
	public async System.Threading.Tasks.Task wait_fog_roll_in()
	{
		while (is_fog_rolling_in() && IsInsideTree())
		{
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
	}

	/// <summary>
	/// 开战兜底：雾还停在屏外（这关流程没走小推车那一拍，比如没有小推车的自制雾关）
	/// 就直接放到位 —— 原版 `CutScene::CancelIntro()` 也是 `mFogBlownCountDown = 0; mFogOffset = 0`
	/// </summary>
	public void finish_fog_roll_in()
	{
		if (_fog_field == null || _fog_roll_in_left > 0.0f)
		{
			return;
		}
		_fog_parked = false;
		_fog_offset = 0.0f;
		_apply_fog();
	}

	/// <summary>
	/// 三叶草吹雾（原版 `mFogBlownCountDown = 4000`）：雾被推到棋盘右侧，前 20 秒全透、后 20 秒滑回来
	/// </summary>
	public void blow_fog(float seconds)
	{
		if (_fog_field == null)
		{
			return;
		}
		_fog_parked = false;
		_fog_blow_left = Mathf.Max(seconds, 0.0f);
	}

	/// <summary>
	/// 每帧推进雾：漫进来 → 偏移缓动 → 逐格回长 → 写回每个雾 cel
	/// </summary>
	public void _advance_fog(float delta)
	{
		if (_fog_field == null)
		{
			return;
		}
		_fog_seconds += delta;
		float target_offset = 0.0f;
		if (_fog_roll_in_left > 0.0f)
		{
			// 原版 `TodAnimateCurveFloat(200, 0, countdown, aMaxFogOffset, 0, CURVE_EASE_OUT)`：
			// `TodCurveInvQuad(t) = 2t - t²`，位置 = aMax·(1-t)²，t 从 0 走到 1
			_fog_roll_in_left = Mathf.Max(_fog_roll_in_left - delta, 0.0f);
			float progress = 1.0f - _fog_roll_in_left / _fog_roll_in_total;
			float remain = 1.0f - progress;
			_fog_offset = _fog_max_offset() * remain * remain;
		}
		else if (_fog_parked)
		{
			// 还没到「漫进来」那一拍：钉在屏外，别让下面的「目标偏移 0」把它拉进来
			_fog_offset = _fog_max_offset();
		}
		else
		{
			if (_fog_blow_left > 0.0f)
			{
				_fog_blow_left = Mathf.Max(_fog_blow_left - delta, 0.0f);
				if (_fog_blow_left > FOG_RETURN_SECONDS)
				{
					target_offset = _fog_max_offset();
				}
				else
				{
					target_offset = _fog_max_offset() * (_fog_blow_left / FOG_RETURN_SECONDS);
				}
			}
			_fog_offset = Mathf.MoveToward(_fog_offset, target_offset, delta * 1800.0f);
		}
		int regrow = (int)(FOG_REGROW_RATE * delta);
		if (regrow > 0)
		{
			for (int row = 0; row < FOG_ROWS; row++)
			{
				byte[] alphas = _fog_alpha[row];
				bool changed = false;
				for (int col = 0; col < FOG_COLUMNS; col++)
				{
					// 最左一列只长到 200（原版 `aFogMax = x == aLeft ? 200 : 255`）
					int limit = col == _fog_left_column ? FOG_LEFT_MAX_ALPHA : 255;
					if (alphas[col] < limit)
					{
						alphas[col] = (byte)Math.Min(limit, alphas[col] + regrow);
						changed = true;
					}
				}
				if (changed)
				{
					_fog_alpha[row] = alphas;
				}
			}
		}
		_apply_fog();
	}

	/// <summary>
	/// 雾被完全推走时的偏移：让最左一列雾团也滑出棋盘右沿
	/// （原版 `Board::UpdateGame()` 的 `aMaxFogOffset = 1065 + 170 - LeftFogColumn() * 80`）
	/// </summary>
	public float _fog_max_offset()
	{
		return 1065.0f + 170.0f - (float)_fog_left_column * FOG_CELL_SIZE.X;
	}

	/// <summary>
	/// 把每格浓度 / 偏移 / 明暗写到对应的雾 cel 上（原版 `DrawFog()` 的
	/// `SetColorizeImages(true)` + `SetColor(aColorVariant, aColorVariant, aLightnessVariant, aFadeAmount)`）
	///
	/// 原版是「乘色」：`aColorVariant = 255 - look*1.5 - motion*1.5`、
	/// `aLightnessVariant = 255 - look - motion`，`motion = 13 + 4*sin(aTime/900 + phaseY) + 8*sin(aTime/500 + phaseX)`。
	/// Godot 这边就是 `Modulate` 的 rgb 乘、a 取浓度，逐帧刷新——雾因此有缓慢明暗流动，不会是一块死板的灰。
	/// </summary>
	public void _apply_fog()
	{
		if (_fog_field == null || _fog_sprites.Count == 0)
		{
			return;
		}
		// 原版 aTime = mMainCounter * PI * 2，mMainCounter 是 100 tick/s 的帧计数
		float a_time = _fog_seconds * 100.0f * Mathf.Pi * 2.0f;
		int index = 0;
		for (int row = 0; row < FOG_ROWS; row++)
		{
			float phase_y = 6.0f * Mathf.Pi * row / 6.0f;
			for (int col = 0; col < FOG_COLUMNS; col++)
			{
				Sprite2D sprite = _fog_sprites[index];
				index += 1;
				float alpha = (float)_fog_alpha[row][col] * _fog_fade / 255.0f;
				bool visible = alpha > 0.004f && col >= _fog_left_column;
				sprite.Visible = visible;
				if (!visible)
				{
					continue;
				}
				int look = _fog_look_value(col, row);
				float phase_x = 6.0f * Mathf.Pi * col / 9.0f;
				float motion = 13.0f + 4.0f * Mathf.Sin(a_time / 900.0f + phase_y)
					+ 8.0f * Mathf.Sin(a_time / 500.0f + phase_x);
				int color_variant = (int)(255.0f - look * 1.5f - motion * 1.5f);
				int lightness_variant = (int)(255.0f - look - motion);
				sprite.Modulate = new Color(
					color_variant / 255.0f, color_variant / 255.0f, lightness_variant / 255.0f, alpha);
				sprite.Position = _fog_sprite_position(col, row);
			}
		}
	}

	/// <summary>
	/// 这一格用第几个雾 cel（原版 `mGridCelLook[x][y % MAX_GRID_SIZE_Y] % 8`）
	/// </summary>
	public int _fog_look_cel(int col, int row)
	{
		return _fog_look_value(col, row) % FOG_LOOK_COUNT;
	}

	/// <summary>
	/// 这一格的 look 原值 0~19（原版 `mGridCelLook[x][y % MAX_GRID_SIZE_Y]`；
	/// 第 7 行 `y = 6` 折回第 0 行）
	/// </summary>
	public int _fog_look_value(int col, int row)
	{
		if (_fog_looks.Count == 0)
		{
			return 0;
		}
		return _fog_looks[row % FOG_LOOK_ROWS][col];
	}

	/// <summary>
	/// 单个雾 cel 的位置（局部坐标；容器锚在 `origin.y + FOG_TOP`，所以 y 再减掉这段裁剪）
	/// </summary>
	public Vector2 _fog_sprite_position(int col, int row)
	{
		return new Vector2(
			_origin.X + col * FOG_CELL_SIZE.X + _fog_offset + FOG_DRAW_OFFSET.X,
			row * FOG_CELL_SIZE.Y + FOG_DRAW_OFFSET.Y - FOG_TOP);
	}

	/// <summary>
	/// 雾容器：从第一行雾的上沿往下、盖满视口（左右两侧的场景也罩住）
	/// </summary>
	public void _place_fog_field()
	{
		if (_fog_field == null)
		{
			return;
		}
		Vector2 view = Size;
		if (view.X <= 0.0f || view.Y <= 0.0f)
		{
			view = GetViewportRect().Size;
		}
		_fog_field.Position = new Vector2(0.0f, _origin.Y + FOG_TOP);
		_fog_field.Size = new Vector2(view.X, Mathf.Max(view.Y - _origin.Y - FOG_TOP, 0.0f));
	}

	#endregion

	#region 覆盖层（原版 `Board::InitBushes()` / Android TV 版 `Board::DrawCoverLayer()` 的灌木丛与屋顶电线杆）

	/// <summary>
	/// 建本关的右侧覆盖层：草坪四张图 = 6 丛灌木；屋顶三张图 = 树影 + 电线杆。
	/// 两者共用同一个开关（设置页「宽屏额外元素」），所以统一从这里装配。
	/// </summary>
	public void _build_cover_layer()
	{
		_build_bushes();
		_build_roof_cover();
	}

	/// <summary>
	/// 建 6 丛灌木：只有前院 / 泳池四张底图有（`setting.has_lawn_bushes`；屋顶、僵王、水族馆没有，
	/// 同原版 `Board::InitBushes()` 的 `switch (mBackground)`）
	///
	/// 挂在 `Lawn` 里（行实体层），原版是 `RENDER_LAYER_ZOMBIE` + 行序，本作按行的 `z_index` 对齐。
	/// 重开 / 换关时先 `clear()` 旧的一批（`build()` 自己会清）。
	/// </summary>
	public void _build_bushes()
	{
		if (lawn == null)
		{
			return;
		}
		if (setting == null || !setting.has_lawn_bushes)
		{
			// 这张图本来就不长灌木：连节点都不留，`rustle_bushes()` 自然空转
			if (_bushes != null && GodotObject.IsInstanceValid(_bushes))
			{
				_bushes.clear();
			}
			return;
		}
		if (_bushes == null || !GodotObject.IsInstanceValid(_bushes))
		{
			_bushes = new LawnBushes();
			_bushes.Name = "Bushes";
			lawn.AddChild(_bushes);
		}
		var built = _bushes.build(setting.get_rows(), setting.is_night());
		_bushes.set_enabled(GameplaySettings.Instance == null || GameplaySettings.Instance.is_show_lawn_bushes());
		Log.Info($"战场：灌木丛 {built} 丛（{(setting.is_night() ? "夜" : "昼")}）");
	}

	/// <summary>
	/// 建屋顶右侧的树影 + 电线杆（Android TV 版 `Board::DrawCoverLayer()` 的 row 6 分支）：
	/// 只有屋顶三类场景（白天 / 月夜 / 僵王，`setting.is_roof_stage()`）有，昼夜换素材。
	///
	/// 原版这两张图不算实体、不进 render order，只随 cover layer 画在最后一行之后；
	/// 这里挂 `Lawn` + `RenderLayers.WORLD_COVER`，重开 / 换关先 `clear()` 旧的一批。
	/// </summary>
	public void _build_roof_cover()
	{
		if (lawn == null)
		{
			return;
		}
		if (setting == null || !setting.is_roof_stage())
		{
			if (_roof_cover != null && GodotObject.IsInstanceValid(_roof_cover))
			{
				_roof_cover.clear();
			}
			return;
		}
		if (_roof_cover == null || !GodotObject.IsInstanceValid(_roof_cover))
		{
			_roof_cover = new RoofCover();
			_roof_cover.Name = "RoofCover";
			lawn.AddChild(_roof_cover);
		}
		var built = _roof_cover.build(setting.is_night());
		_roof_cover.set_enabled(GameplaySettings.Instance == null || GameplaySettings.Instance.is_show_lawn_bushes());
		Log.Info($"战场：屋顶树影 / 电线杆 {built} 件（{(setting.is_night() ? "夜" : "昼")}）");
	}

	/// <summary>
	/// 某行有僵尸从场外走进来时摇一下草丛（原版 `SpawnZombieWave()` 里的重播）
	///
	/// 两个不摇的条件照原版：该行最右列（x = 8）还被浓雾盖着（看不见草），
	/// 僵尸不摇 —— 那由调用方按僵尸类型挡掉，这里只管雾。
	/// </summary>
	public void rustle_bushes(int row)
	{
		if (_bushes == null || !GodotObject.IsInstanceValid(_bushes))
		{
			return;
		}
		if (get_cell_fog_alpha(8, row) > 0)
		{
			return;
		}
		_bushes.rustle(row);
	}

	#endregion

	/// <summary>
	/// 某一格的雾浓度（0~255）；没有雾层（或越界）返回 0
	/// </summary>
	public int get_cell_fog_alpha(int col, int row)
	{
		if (row < 0 || row >= _fog_alpha.Count)
		{
			return 0;
		}
		var alphas = _fog_alpha[row];
		if (col < 0 || col >= alphas.Length)
		{
			return 0;
		}
		return alphas[col];
	}

	#region 冰道（原版 `Board::mIceMinX` / `DrawIce()`）

	/// <summary>
	/// 建冰道层：挂在 `Terrain` 里、泳池水面之后（冰只落在陆地行，不会盖到水面上）
	///
	/// 冰车走过才往里写内容，空场时它只是一张透明画布；重开 / 换关时先拆旧的。
	/// </summary>
	public void _build_ice()
	{
		if (terrain == null)
		{
			return;
		}
		_remove_child_named(terrain, "IceTrail");
		_ice_trail = null;
		var trail = new IceTrail();
		trail.Name = "IceTrail";
		terrain.AddChild(trail);
		trail.setup(this);
		_ice_trail = trail;
	}

	/// <summary>
	/// 冰车在这一行铺冰：最左端推到 `min_x`，计时器顶回 30 秒（原版 `UpdateZamboni()`）
	/// </summary>
	public void lay_ice(int row, float min_x)
	{
		if (_ice_trail != null)
		{
			_ice_trail.lay(row, min_x);
		}
	}

	/// <summary>
	/// 开局预铺不会化的冰（原版全面冻结的 `mIceMinX = 400` + `mIceTimer = INT_MAX`）
	/// </summary>
	public void hold_ice(int row, float min_x)
	{
		if (_ice_trail != null)
		{
			_ice_trail.hold(row, min_x);
		}
	}

	/// <summary>
	/// 这一行最左端有冰的 x（800 = 没冰）；雪橇车用它判「还在不在冰道上」
	/// </summary>
	public float get_ice_min_x(int row)
	{
		return _ice_trail != null ? _ice_trail.get_min_x(row) : IceTrail.NO_ICE_X;
	}

	/// <summary>
	/// 某个 x 在不在冰上
	/// </summary>
	public bool has_ice_at(int row, float x)
	{
		return _ice_trail != null && _ice_trail.has_ice(row, x);
	}

	/// <summary>
	/// 火爆辣椒：把这一行的冰道压到 20 tick 化完（原版 `mIceTimer[row] = min(..., 20)`）
	/// </summary>
	public void melt_ice_row(int row)
	{
		if (_ice_trail != null)
		{
			_ice_trail.melt(row);
		}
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
	/// 黑幕在这些矩形上挖空（卡槽栏已在 `HudLayer` 1，黑幕本来盖不到它；留洞作为兜底）。
	/// </summary>
	public void start_storm_weather(Variant holes_provider = default)
	{
		_teardown_storm();
		if (effects == null)
		{
			Log.Warn("BattleMap：没有 Effects 层，暴雨夜起不来");
			return;
		}
		var storm = new StormWeather();
		storm.Name = "StormWeather";
		effects.AddChild(storm);
		_storm = storm;
		storm.setup(this, holes_provider);
		_place_storm();
	}

	/// <summary>
	/// 只下雨（种子雨：原版 `Challenge::Draw()` 对这一关只走 `DrawRain()`，不画黑幕）
	///
	/// 与 [method start_storm_weather] 共用 `StormWeather` 节点（`is_stormy()` 一样返回真），
	/// 区别只在 `setup_rain_only()`：不盖黑幕、不放雷声，额外放雨溅。
	/// </summary>
	public void start_rain_weather()
	{
		_teardown_storm();
		if (effects == null)
		{
			Log.Warn("BattleMap：没有 Effects 层，雨起不来");
			return;
		}
		var rain = new StormWeather();
		rain.Name = "RainWeather";
		effects.AddChild(rain);
		_storm = rain;
		rain.setup_rain_only(this);
		_place_storm();
	}

	/// <summary>
	/// 本关是不是暴雨夜（雨 / 黑幕正挂着）
	/// </summary>
	public bool is_stormy()
	{
		return _storm != null;
	}

	/// <summary>
	/// 拆掉暴雨夜（重开 / 换关时；雨声在节点 `_exit_tree()` 里停）
	/// </summary>
	public void _teardown_storm()
	{
		if (_storm != null && GodotObject.IsInstanceValid(_storm))
		{
			if (_storm.GetParent() != null)
			{
				_storm.GetParent().RemoveChild(_storm);
			}
			_storm.QueueFree();
		}
		_storm = null;
	}

	/// <summary>
	/// 暴雨夜容器：盖满整个视口（左右两侧的场景、屋顶都要一起压黑）
	/// </summary>
	public void _place_storm()
	{
		if (_storm == null)
		{
			return;
		}
		Vector2 view = Size;
		if (view.X <= 0.0f || view.Y <= 0.0f)
		{
			view = GetViewportRect().Size;
		}
		_storm.Position = Vector2.Zero;
		_storm.Size = view;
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
		if (!open)
		{
			foreach (Control layer in new Control[] { _door_bottom, _door_top })
			{
				if (layer != null && GodotObject.IsInstanceValid(layer))
				{
					layer.QueueFree();
				}
			}
			_door_bottom = null;
			_door_top = null;
			return;
		}
		if (_door_bottom != null || _door_top != null)
		{
			return;
		}
		Variant art_key = setting != null ? (Variant)setting.id : (Variant)new StringName("");
		GodotDictionary art = HOUSE_DOOR_ART.ContainsKey(art_key)
			? (GodotDictionary)HOUSE_DOOR_ART[art_key]
			: new GodotDictionary { };
		if (art.Count == 0)
		{
			// 模组自建场景没有这套老美术：静默跳过，过场其余部分照走
			Log.Info("BattleMap：该场景没有失败门内景，跳过");
			return;
		}
		_door_bottom = _make_door_layer("HouseDoorBottom",
			art.ContainsKey("bottom") ? (GodotDictionary)art["bottom"] : new GodotDictionary { });
		if (_door_bottom != null)
		{
			AddChild(_door_bottom);
			MoveChild(_door_bottom, lawn.GetIndex());
		}
		_door_top = _make_door_layer("HouseDoorTop",
			art.ContainsKey("top") ? (GodotDictionary)art["top"] : new GodotDictionary { });
		if (_door_top != null)
		{
			AddChild(_door_top);
			MoveChild(_door_top, effects.GetIndex());
		}
		relayout();
	}

	/// <summary>
	/// 一层门内景：一个 800x600 的画布 + 原版那张 1:1 贴图
	/// </summary>
	public Control _make_door_layer(string node_name, GodotDictionary spec)
	{
		if (spec.Count == 0)
		{
			return null;
		}
		string path = spec.ContainsKey("path") ? spec["path"].AsString() : "";
		Texture2D texture = AssetRegistry.get_texture(path);
		if (texture == null)
		{
			Log.Warn($"BattleMap：失败门内景贴图取不到（{path}）");
			return null;
		}
		var layer = new Control();
		layer.Name = node_name;
		layer.MouseFilter = MouseFilterEnum.Ignore;
		var art = new TextureRect();
		art.Name = "Art";
		art.MouseFilter = MouseFilterEnum.Ignore;
		art.Texture = texture;
		art.Position = spec.ContainsKey("position") ? spec["position"].AsVector2() : Vector2.Zero;
		art.Size = texture.GetSize();
		layer.AddChild(art);
		_place_layer(layer);
		return layer;
	}

	/// <summary>
	/// 底图节点的元数据键：置 true 时底图按**棋盘中心**对齐（见 [method relayout]）。
	/// 用于水族馆这种「16:9 整屏底图、原版 800x600 内容正好在中央」的非草坪场景。
	/// </summary>
	public const string META_BACKGROUND_CENTERED = "background_centered";

	/// <summary>
	/// 重算棋盘原点：800x600 在视口里居中（4:3 = (0,0)，16:9 的 1066x600 = (133,0)），
	/// 底图按 1:1 画在棋盘左沿再往左 [constant BACKGROUND_OFFSET_X]。
	///
	/// 底图带 [constant META_BACKGROUND_CENTERED] 时改成**按棋盘中心对齐**：
	/// 1066x600 的水族馆底图正好整屏铺满，其中央 800x600 原版画面压在棋盘上，
	/// 换 4:3 两边各裁 133px，棋盘坐标不必动（原版 `Board::Draw` 水族馆底图也是画在棋盘原点）。
	/// </summary>
	public void relayout()
	{
		Vector2 view = Size;
		if (view.X <= 0.0f || view.Y <= 0.0f)
		{
			view = GetViewportRect().Size;
		}
		_origin = new Vector2((view.X - BOARD_SIZE.X) * 0.5f, (view.Y - BOARD_SIZE.Y) * 0.5f);
		if (background != null)
		{
			Texture2D texture = background.Texture;
			Vector2 background_size = texture != null ? texture.GetSize() : BOARD_SIZE;
			bool centered = background.HasMeta(META_BACKGROUND_CENTERED)
				&& background.GetMeta(META_BACKGROUND_CENTERED).AsBool();
			background.Position = centered
				? _origin - (background_size - BOARD_SIZE) * 0.5f
				: _origin - new Vector2(BACKGROUND_OFFSET_X, 0.0f);
			background.Size = background_size;
		}
		_place_layer(terrain);
		_place_layer(lawn);
		// 门内景跟着棋盘走（下层在草坪下、上层在实体上）
		_place_layer(_door_bottom);
		_place_layer(_door_top);
		// 草皮画布跟着棋盘走（它在 BackgroundLayer 里，坐标仍是原版 800x600）
		_place_layer(_sod_root);
		// 天气层盖满整个视口（浓雾要罩住两侧的场景，不只棋盘）
		if (effects != null)
		{
			effects.Position = Vector2.Zero;
			effects.Size = view;
		}
		_place_fog_field();
		_apply_fog();
		_place_storm();
	}

	/// <summary>
	/// 把草坪层摆到原版棋盘的位置上（内部坐标 = 原版 800x600）
	/// </summary>
	public void _place_layer(Control layer)
	{
		if (layer == null)
		{
			return;
		}
		layer.Position = _origin;
		layer.Size = BOARD_SIZE;
	}

	/// <summary>
	/// 底图左上角在视口里的位置（HUD 与后续战场层按它对齐）
	/// </summary>
	public Vector2 get_battle_origin()
	{
		return _origin;
	}

	/// <summary>
	/// 原版棋盘矩形（视口坐标）
	/// </summary>
	public Rect2 get_board_rect()
	{
		return new Rect2(_origin, BOARD_SIZE);
	}

	/// <summary>
	/// 草坪层（植物 / 僵尸 / 机制节点都挂这里）
	/// </summary>
	public Control get_lawn()
	{
		return lawn;
	}

	/// <summary>
	/// 地形层（泳池水面这类画在实体下面的东西）
	/// </summary>
	public Control get_terrain()
	{
		return terrain;
	}

	/// <summary>
	/// 天气 / 演出层（浓雾、一次性特效），盖满视口
	/// </summary>
	public Control get_effects()
	{
		return effects;
	}

	#endregion

	#region 几何（原版 `GridToPixelX()` / `GridToPixelY()`）

	/// <summary>
	/// 格子左上角（`Lawn` 内坐标，与底图同一套 800x600 坐标）
	/// </summary>
	public Vector2 grid_to_pixel(int grid_col, int grid_row)
	{
		float x = (float)grid_col * cell_width + LAWN_XMIN;
		float y = (float)grid_row * cell_height + LAWN_YMIN;
		if (roof_slope)
		{
			y += ROOF_Y_OFFSET;
			if (grid_col < 5)
			{
				y += (float)(5 - grid_col) * ROOF_SLOPE_STEP;
			}
		}
		return new Vector2(x, y);
	}

	/// <summary>
	/// 某一 x 处的「地面线」（原版 `Board::GetPosYBasedOnRow()`）：行顶 y，屋顶再按斜坡补。
	///
	/// 非屋顶 = `GridToPixelY(0, row)` 的定值；屋顶 = `GridToPixelY(8, row)` + `x &lt; 440` 时的
	/// `(440 - x) * 0.25` —— 屋顶左边（第 0~4 列）比右边低，往右走地面一路抬高。
	///
	/// 这是**地平线**，不含僵尸 / 小推车的脚底偏移；要落位请用 `get_zombie_y()` / `get_mower_y()`。
	/// 子弹拿它当原版 `Projectile::mShadowY` 的地面基准（见 `模块/子弹.md` §2）。
	/// </summary>
	public float get_ground_y(float pos_x, int row)
	{
		float y = grid_to_pixel(COLUMNS - 1, row).Y;
		if (roof_slope && pos_x < ZOMBIE_SLOPE_X)
		{
			y += (ZOMBIE_SLOPE_X - pos_x) * ZOMBIE_SLOPE_FACTOR;
		}
		return y;
	}

	/// <summary>
	/// 僵尸脚底 y（原版 `Zombie::GetPosYBasedOnRow()` = `Board::GetPosYBasedOnRow(mPosX + 40, row) - 30`）
	///
	/// 非屋顶 = 行顶 - 30；屋顶用末列 y（已含 -10），并按 `mPosX + 40 &lt; 440` 补斜坡。
	/// 僵尸往左走时 y 要跟着变，出生点算一次后别写死。
	/// </summary>
	public float get_zombie_y(float pos_x, int row)
	{
		return get_ground_y(pos_x + ZOMBIE_SAMPLE_OFFSET_X, row) - ZOMBIE_Y_OFFSET;
	}

	/// <summary>
	/// 小推车的 `mPosY`（原版 `LawnMowerInitialize()`：
	/// `Board::GetPosYBasedOnRow(mPosX + 40.0f, row) + 23.0f`）
	///
	/// 基准是**格子**，不是僵尸的落点：僵尸那条（`Zombie::GetPosYBasedOnRow()`）在同一个
	/// `Board::GetPosYBasedOnRow()` 结果上又减了 30（`ZOMBIE_Y_OFFSET`，脚底对齐格子）。
	/// 拿 `get_zombie_y()` 再加 23 会把车整体抬高一整块 30 px —— 车悬在植物腰上、压到上一行的草皮。
	///
	/// [param pos_x] 与 `get_zombie_y()` 同口径，传实体自身的 x（内部同样按 `+40` 采样斜坡）。
	/// </summary>
	public float get_mower_y(float pos_x, int row)
	{
		return get_zombie_y(pos_x, row) + ZOMBIE_Y_OFFSET + MOWER_Y_OFFSET;
	}

	/// <summary>
	/// 整格矩形（种植 / 命中判定用）
	/// </summary>
	public Rect2 get_cell_rect(int grid_col, int grid_row)
	{
		return new Rect2(grid_to_pixel(grid_col, grid_row), new Vector2(cell_width, cell_height));
	}

	/// <summary>
	/// 这一格的「格子中心」（只需要几何中心的地方用；僵尸落行用 `get_zombie_y()`）
	/// </summary>
	public Vector2 get_cell_center(int grid_col, int grid_row)
	{
		Rect2 cell = get_cell_rect(grid_col, grid_row);
		return cell.Position + cell.Size * 0.5f;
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
		return grid_to_pixel(grid_col, grid_row);
	}

	/// <summary>
	/// 鼠标点落在哪一格：返回 (列, 行)，点不在草坪上返回 (-1, -1)
	///
	/// [param point] 是**画布**坐标（`get_global_mouse_position()` 的口径），不是鼠标事件的视口坐标：
	/// 相机不在归位点时两者差一个 `canvas_transform`，事件坐标要先 `GetCanvasTransform().AffineInverse()` 换过来
	/// （对战整局停在 `ENTRY`，漏换就是「点一格、种到右边那格」）。
	///
	/// 逐格判矩形而不是套公式反推：屋顶斜面每列的高度不同，反推要分情况；
	/// 9×6 格最多 54 次判矩形，点在草坪之外的点击本来就该走这条慢路径。
	/// </summary>
	public Vector2I get_cell_at(Vector2 point)
	{
		Vector2 local = point - get_battle_origin();
		for (int row = 0; row < rows; row++)
		{
			for (int col = 0; col < COLUMNS; col++)
			{
				if (get_cell_rect(col, row).HasPoint(local))
				{
					return new Vector2I(col, row);
				}
			}
		}
		return new Vector2I(-1, -1);
	}

	#endregion

	#region 鼠标坐标（视口 → 画布 → 棋盘，统一出口）

	// 三套坐标，别混：
	//   · **视口**：`InputEvent*.Position`、`GetViewport().GetMousePosition()` 给的那个，原点在窗口左上；
	//   · **画布**：被当前 `Camera2D` 平移过的世界坐标，`get_board_rect()` / `get_cell_at()` / `get_global_mouse_position()` 吃这个；
	//   · **棋盘局部**：再减 `get_battle_origin()`，`get_cell_rect()` / `get_plant_anchor()` / 各关 `*_at(board_point)` 吃这个。
	//
	// 相机停在归位点（`CAM_POS_ORI = 0`）时视口 == 画布，所以「直接拿事件坐标当画布点」在冒险关
	// 一直看不出问题；对战整局停在 `ENTRY`（x = `_origin.X - BACKGROUND_OFFSET_X`），差出 87~220 px，
	// 比一格还宽 —— 于是「点一格、种到右边那格」「悬停高亮偏右」「炮口瞄准偏移」全是这一族。
	// 凡是从鼠标拿点去比棋盘几何，一律走下面这几个出口，不要再手写 `- get_battle_origin()`。

	/// <summary>
	/// 视口点 → 画布点（`get_board_rect()` / `get_cell_at()` 的口径）
	/// </summary>
	public Vector2 viewport_to_canvas(Vector2 viewport_point)
	{
		return GetCanvasTransform().AffineInverse() * viewport_point;
	}

	/// <summary>
	/// 视口点 → 棋盘局部点（800x600 那套：`get_cell_rect()` / `get_plant_anchor()` 的口径）
	/// </summary>
	public Vector2 viewport_to_board(Vector2 viewport_point)
	{
		return viewport_to_canvas(viewport_point) - get_battle_origin();
	}

	/// <summary>
	/// 视口点 → 格子（鼠标点草坪统一走这个；点不在草坪上返回 (-1, -1)）
	/// </summary>
	public Vector2I cell_at_viewport(Vector2 viewport_point)
	{
		return get_cell_at(viewport_to_canvas(viewport_point));
	}

	/// <summary>
	/// **棋盘局部**点 → 格子（`get_cell_at()` 只吃画布点：它内部自己减 `_origin`，
	/// 直接把 `get_plant_anchor()` / 节点 `Position` 这种棋盘点喂进去会**再减一次原点、整体偏左**）
	///
	/// 僵尸 / 植物 / 罐子 / 盘面节点的 `Position`，以及各关 `*_at(board_point)` 收到的那套坐标，都走这个。
	/// </summary>
	public Vector2I cell_at_board(Vector2 board_point)
	{
		return get_cell_at(board_point + get_battle_origin());
	}

	/// <summary>
	/// 当前鼠标的画布点（`get_global_mouse_position()` 的等价物，但只用视口坐标算，不依赖节点画布）
	/// </summary>
	public Vector2 mouse_canvas_point()
	{
		return viewport_to_canvas(GetViewport().GetMousePosition());
	}

	/// <summary>
	/// 当前鼠标的棋盘局部点
	/// </summary>
	public Vector2 mouse_board_point()
	{
		return viewport_to_board(GetViewport().GetMousePosition());
	}

	/// <summary>
	/// 当前鼠标所在格（悬停高亮 / 拖动锚点一类每帧查询用）
	/// </summary>
	public Vector2I mouse_cell()
	{
		return cell_at_viewport(GetViewport().GetMousePosition());
	}

	#endregion
}
