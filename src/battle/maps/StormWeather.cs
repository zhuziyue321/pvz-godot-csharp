using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 4-10 暴雨夜：原版 `Challenge::UpdateStormyNight()` + `DrawWeather()` /
/// `DrawRain()` / `DrawStormNight()` / `DrawStormFlash()`。
///
/// 画面 = 雨 + 黑幕/闪电两层，顺序照 `DrawWeather()`：**先雨、再黑幕**，
/// 所以雨只在闪电亮起来的那一瞬看得见；平时整块草坪 alpha 255 纯黑
/// （原版就是这个表现：`DrawStormNight()` 的 else 分支直接铺 `Color::Black`）。
///
/// 状态机按原版 100 tick/s（`STORM_FLASH_TIME = 150` tick = 1.5 秒）：
///   · `FLASH_1`：counter 300→150 一段全亮闪（白光 255）、150→0 一段半亮闪（92）；
///   · `FLASH_2`：counter 300→0 一段 3 秒的全亮闪；
///   · `FLASH_3`：counter 150→0 一段 1.5 秒的全亮闪；
///   · 其余（counter 还在阈值以上）= 整屏纯黑。
/// counter 归零后随机挑下一段：`STORM_FLASH_TIME + RandRangeInt(300, 400 或 750)`
/// （两个上限各 50%），状态 `RandRangeInt(FLASH_1, FLASH_3)`。
/// 雷声照原版在 counter == 300（FLASH_1/2）与 == 150（FLASH_1/3）各响一次。
///
/// 层级：由 `BattleMap.start_storm_weather()` 挂在 `Effects` 上、压在雾之上，盖满整个视口。
/// 卡槽条 / 铲子 / 菜单木牌现在在 `HudLayer`(1)，本来就画在黑幕（世界层）之上，不会被盖；
/// 仍保留挖洞接口作兜底（若以后把 `HudLayer` 调回世界层以下，黑幕会在这些矩形上**留洞**，
/// 原版是黑幕铺满后由 `DrawUIBottom()` / `DrawTopRightUI()` 把 UI 补画一遍）；
/// 洞由 HUD 给（`BattleHud.get_storm_blackout_rects()`），每帧现取，窗口缩放跟着走。
/// 进度条 / 钱库 / 波次横幅在 `TopHudLayer`(9) 上，本来就画在雷雨之上，不用留洞。
///
/// 未照抄的地方（差异见 `docs/模块/关卡4-10.md` §5）：
///   · 暂停时把 `counter` 掐到 1 的怪招不做 —— Godot 暂停直接不跑 `_process`；
///   · 场上有没有雪人的间隔缩短（`CountZombieByType(ZOMBIE_YETI)`）不做；
///   · 结算后停进 `NORMAL` 黑屏的分支不做（结算面板本来就盖在上面）。
///
/// 移植自 `src/battle/maps/storm_weather.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class StormWeather : Control
{
	/// <summary>
	/// 原版 `IMAGE_RAIN`（100x100 一格的雨丝贴图，平铺）
	/// </summary>
	public const string RAIN_TEXTURE = "res://pak/particles/Rain.png";

	/// <summary>
	/// 原版 `FOLEY_RAIN`（循环、暂停静音）/ `FOLEY_THUNDER`（一次一条）
	/// </summary>
	public const string RAIN_FOLEY = "res://pak/sounds/rain.ogg";

	public const string THUNDER_FOLEY = "res://pak/sounds/thunder.ogg";

	/// <summary>
	/// 原版雨溅（`Rain_splash.reanim` 4 帧贴图 + `Rain_circle.reanim` 水圈）
	///
	/// `pak/reanim/` 里只有 PNG + `.reanim`，没有 R2GA 转出来的场景；这里直接按 12fps
	/// 逐帧手画（帧表照 `Rain_splash.reanim` / `Rain_circle.reanim` 的 transform，
	/// 位置偏移量级不到 1px，省略；圆圈原版 5 层同图，这里画 1 层近似）。
	/// </summary>
	public static readonly string[] RAIN_SPLASH_TEXTURES =
	{
		"res://pak/reanim/Rain_splash1.png",
		"res://pak/reanim/Rain_splash2.png",
		"res://pak/reanim/Rain_splash3.png",
		"res://pak/reanim/Rain_splash4.png",
	};

	public const string RAIN_CIRCLE_TEXTURE = "res://pak/reanim/Rain_circle.png";

	/// <summary>
	/// 雨溅帧率（原版 reanim 的 `fps = 12`）
	/// </summary>
	public const float RAIN_EFFECT_FPS = 12.0f;

	/// <summary>
	/// 原版 tick 率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 原版 `Challenge.h`：`STORM_FLASH_TIME = 150`
	/// </summary>
	public const float STORM_FLASH_TIME = 150.0f;

	/// <summary>
	/// 开战那一段：`StartLevel()` 最后把状态写成 `FLASH_1 / counter = 400`（先黑 4 秒）
	/// </summary>
	public const float START_COUNTER = 400.0f;

	/// <summary>
	/// `FLASH_1` 后半段的白光上限（原版 `DrawStormFlash(counter, 92)`）
	/// </summary>
	public const float FLASH_DIM_AMOUNT = 92.0f;

	/// <summary>
	/// 近景雨的放大倍数（原版 `aRainScaleCls = 1.5f`）
	/// </summary>
	public const float NEAR_RAIN_SCALE = 1.5f;

	/// <summary>
	/// 暗度抖动重新取值的间隔（原版按 `mMainCounter / 6` 播种 → 每 6 tick 换一次）
	/// </summary>
	public const float FLICKER_TICKS = 6.0f;

	/// <summary>
	/// 原版 `mChallengeState` 的雷雨三态（`NORMAL` 就是纯黑，不用存）
	/// </summary>
	public enum StormState
	{
		FLASH_1 = 1,
		FLASH_2 = 2,
		FLASH_3 = 3,
	}

	private Texture2D _rain_texture = null;

	private AudioStreamPlayer _rain_player = null;

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 原版 `aBoardOffsetX`：棋盘 x 取整到 100 的负偏移，让雨的格子跟棋盘对齐
	/// </summary>
	private float _board_offset_x = 0.0f;

	private int _state = (int)(((int)StormState.FLASH_1));

	private float _counter = START_COUNTER;

	/// <summary>
	/// 原版 `mEffectCounter`：雨的下落相位（tick 累加）
	/// </summary>
	private float _tick_clock = 0.0f;

	/// <summary>
	/// 当前暗度抖动量（原版 `aDrawRand.NextNoAssert(64) - 32`）
	/// </summary>
	private float _flicker = 0.0f;

	private int _flicker_bucket = -1;

	/// <summary>
	/// 黑幕要留洞的 UI 矩形（**视口坐标**，每帧现取；空 = 整屏都盖）
	/// </summary>
	private Callable _holes_provider = default;

	/// <summary>
	/// 只下雨、不黑屏（种子雨）：跳过雷电 / 暗度状态机，只画雨与雨溅
	/// </summary>
	private bool _rain_only = false;

	/// <summary>
	/// 棋盘原点（视口坐标）：雨溅按棋盘坐标落点，画到本层要加这个偏移
	/// </summary>
	private Vector2 _board_origin = Vector2.Zero;

	/// <summary>
	/// 雨溅贴图（`null` = 没读到，不画）
	/// </summary>
	private Texture2D[] _splash_textures = new Texture2D[0];

	private Texture2D _circle_texture = null;

	/// <summary>
	/// 距下一次放雨溅还差多少 tick（原版 `mEffectCounter`）
	/// </summary>
	private float _splash_counter = 0.0f;

	/// <summary>
	/// 场上的雨溅 / 水圈（原版是 reanim 节点，这里用轻量数据逐帧手画）
	/// </summary>
	private sealed class RainSplash
	{
		public bool circle = false;
		public Vector2 position = Vector2.Zero;
		public float scale = 1.0f;
		public float alpha = 1.0f;
		public float age = 0.0f;
		public float life = 0.0f;
	}

	private readonly System.Collections.Generic.List<RainSplash> _splashes = new System.Collections.Generic.List<RainSplash>();

	/// <summary>
	/// 绑定地图：取棋盘原点算雨的横偏移，起雨声，状态复位成开战那一段
	///
	/// [param holes_provider] 返回 `Array[Rect2]`（视口坐标）：黑幕在这些矩形上不画。
	/// 卡槽已在 `HudLayer`(1)、黑幕盖不到它，接口保留作兜底。
	/// </summary>
	public void setup(BattleMap map, Variant holes_provider = default)
	{
		MouseFilter = MouseFilterEnum.Ignore;
		ClipContents = true;
		_holes_provider = holes_provider.VariantType == Variant.Type.Nil ? default : holes_provider.AsCallable();
		_board_offset_x = _resolve_board_offset(map != null ? map.get_battle_origin().X : 0.0f);
		_state = (int)StormState.FLASH_1;
		_counter = START_COUNTER;
		_tick_clock = 0.0f;
		_flicker_bucket = -1;
		// 源版在字段声明处 `RandomNumberGenerator.new()`，骨架丢了初始化，按本仓惯例在这里补
		_rng ??= new RandomNumberGenerator();
		_rng.Randomize();
		_rain_texture = AssetRegistry.get_texture(RAIN_TEXTURE);
		if (_rain_texture != null)
		{
			// 平铺要打开重复采样（`draw_texture_rect(..., tile = true)`）
			TextureRepeat = TextureRepeatEnum.Enabled;
		}
		else
		{
			Log.Error($"StormWeather：取不到雨贴图 {RAIN_TEXTURE}");
		}
		_start_rain_audio();
		QueueRedraw();
	}

	/// <summary>
	/// 只挂雨、不黑屏（种子雨：`Challenge::Draw()` 里这一关只走 `DrawRain()`，不画 `DrawStormNight()`）
	///
	/// 与 [method setup] 的区别：不进入雷雨三态、不放雷声、不盖黑幕；
	/// 额外把 `Rain_splash*` / `Rain_circle` 贴图读进来，按原版 `UpdateRain()` 的节拍放水花。
	/// </summary>
	public void setup_rain_only(BattleMap map)
	{
		MouseFilter = MouseFilterEnum.Ignore;
		ClipContents = true;
		_rain_only = true;
		_holes_provider = default;
		_board_origin = map != null ? map.get_battle_origin() : Vector2.Zero;
		_board_offset_x = _resolve_board_offset(_board_origin.X);
		_state = (int)StormState.FLASH_1;
		_counter = 0.0f;
		_tick_clock = 0.0f;
		_flicker_bucket = -1;
		_splash_counter = 0.0f;
		_splashes.Clear();
		_rng ??= new RandomNumberGenerator();
		_rng.Randomize();
		_rain_texture = AssetRegistry.get_texture(RAIN_TEXTURE);
		if (_rain_texture != null)
		{
			TextureRepeat = TextureRepeatEnum.Enabled;
		}
		else
		{
			Log.Error($"StormWeather：取不到雨贴图 {RAIN_TEXTURE}");
		}
		_splash_textures = new Texture2D[RAIN_SPLASH_TEXTURES.Length];
		for (int index = 0; index < RAIN_SPLASH_TEXTURES.Length; index++)
		{
			_splash_textures[index] = AssetRegistry.get_texture(RAIN_SPLASH_TEXTURES[index]);
		}
		_circle_texture = AssetRegistry.get_texture(RAIN_CIRCLE_TEXTURE);
		_start_rain_audio();
		QueueRedraw();
	}

	/// <summary>
	/// 离开场景树：雨声是循环播放的，得自己停
	/// </summary>
	/// <summary>
	/// 原版 `RENDER_ITEM_STORM` = `FOG, 0, 3`：在雾之上、阳光之下。
	/// 不设会留在 `Effects` 的 z=0，被所有行实体（10~296）和雾（1100）盖住，黑幕等于没盖。
	/// </summary>
	public override void _EnterTree()
	{
		ZIndex = RenderLayers.WORLD_STORM;
	}

	public override void _ExitTree()
	{
		SoundManager.Instance.stop_sfx_looped(_rain_player);
		_rain_player = null;
	}

	/// <summary>
	/// 每帧推进状态机：雨相位 / 暗度抖动 / counter / 雷声
	/// </summary>
	public override void _Process(double delta)
	{
		float ticks = (float)delta * TICKS_PER_SECOND;
		_tick_clock += ticks;
		if (_rain_only)
		{
			_update_splash(ticks);
			QueueRedraw();
			return;
		}
		int bucket = (int)(_tick_clock / FLICKER_TICKS);
		if (bucket != _flicker_bucket)
		{
			_flicker_bucket = bucket;
			_flicker = (float)_rng.RandiRange(-32, 31);
		}
		float prev = _counter;
		_counter = Mathf.Max(_counter - ticks, 0.0f);
		// 原版：FLASH_1/2 在 counter == 300 响一次，FLASH_1/3 在 == 150 再响一次
		bool thunder = false;
		if (_state == (int)StormState.FLASH_1 || _state == (int)StormState.FLASH_2)
		{
			thunder = _crossed(prev, 300.0f);
		}
		if (_state == (int)StormState.FLASH_1 || _state == (int)StormState.FLASH_3)
		{
			thunder = thunder || _crossed(prev, STORM_FLASH_TIME);
		}
		if (thunder)
		{
			_play_thunder();
		}
		if (_counter <= 0.0f)
		{
			_next_cycle();
		}
		QueueRedraw();
	}

	#region 绘制（原版 `DrawWeather()` / `DrawRain()` / `DrawStormNight()` / `DrawStormFlash()`）

	public override void _Draw()
	{
		_draw_rain();
		if (_rain_only)
		{
			_draw_splash();
			return;
		}
		_draw_storm_night();
	}

	/// <summary>
	/// 雨溅：原版 `Challenge::UpdateRain()` —— 每 10~20 tick 放三朵：
	/// 上一朵水花（y 90~240）、中间一圈水纹（y 290~410）、下一朵水花（y 450~580）；
	/// 水花 scale 0.7~1.2 / alpha 100~200，水纹 alpha 50~150
	/// </summary>
	public void _update_splash(float ticks)
	{
		_splash_counter -= ticks;
		if (_splash_counter <= 0.0f)
		{
			_splash_counter = _rng.RandiRange(10, 20);
			_spawn_rain_effects();
		}
		for (int index = _splashes.Count - 1; index >= 0; index--)
		{
			RainSplash splash = _splashes[index];
			splash.age += ticks / TICKS_PER_SECOND;
			if (splash.age >= splash.life)
			{
				_splashes.RemoveAt(index);
			}
		}
	}

	/// <summary>
	/// 放一轮三朵（位置是棋盘坐标 → 加棋盘原点换到本层）
	/// </summary>
	public void _spawn_rain_effects()
	{
		_spawn_splash_at(_rng.RandfRange(40.0f, 760.0f), _rng.RandfRange(90.0f, 240.0f));
		_spawn_circle_at(_rng.RandfRange(40.0f, 760.0f), _rng.RandfRange(290.0f, 410.0f));
		_spawn_splash_at(_rng.RandfRange(40.0f, 760.0f), _rng.RandfRange(450.0f, 580.0f));
	}

	public void _spawn_splash_at(float board_x, float board_y)
	{
		_splashes.Add(new RainSplash
		{
			circle = false,
			position = _board_origin + new Vector2(board_x, board_y),
			scale = _rng.RandfRange(0.7f, 1.2f),
			alpha = _rng.RandfRange(100.0f, 200.0f) / 255.0f,
			// `Rain_splash.reanim` 7 帧 / 12fps
			life = 7.0f / RAIN_EFFECT_FPS,
		});
	}

	public void _spawn_circle_at(float board_x, float board_y)
	{
		_splashes.Add(new RainSplash
		{
			circle = true,
			position = _board_origin + new Vector2(board_x, board_y),
			scale = _rng.RandfRange(0.7f, 1.1f),
			alpha = _rng.RandfRange(50.0f, 150.0f) / 255.0f,
			// `Rain_circle.reanim` 16 帧 / 12fps
			life = 16.0f / RAIN_EFFECT_FPS,
		});
	}

	/// <summary>
	/// 画雨溅：帧号 = age * 12，水花 4 张图 + 后 3 帧放大淡出，水纹 0.163→1.039 渐大淡出
	/// </summary>
	public void _draw_splash()
	{
		foreach (RainSplash splash in _splashes)
		{
			int frame = (int)(splash.age * RAIN_EFFECT_FPS);
			Texture2D texture;
			float scale;
			float alpha;
			if (splash.circle)
			{
				texture = _circle_texture;
				float t = Mathf.Clamp(frame / 15.0f, 0.0f, 1.0f);
				scale = Mathf.Lerp(0.163f, 1.039f, t);
				alpha = 1.0f - t;
			}
			else
			{
				int image = Mathf.Min(frame, 3);
				texture = image < _splash_textures.Length ? _splash_textures[image] : null;
				if (frame < 4)
				{
					scale = 0.8f;
					alpha = 1.0f;
				}
				else
				{
					int fade = Mathf.Min(frame - 4, 2);
					scale = fade == 0 ? 0.936f : (fade == 1 ? 1.072f : 1.208f);
					alpha = fade == 0 ? 0.67f : (fade == 1 ? 0.33f : 0.0f);
				}
			}
			alpha *= splash.alpha;
			if (texture == null || alpha <= 0.003f)
			{
				continue;
			}
			DrawSetTransform(splash.position, 0.0f, Vector2.One * (scale * splash.scale));
			DrawTexture(texture, -texture.GetSize() * 0.5f, new Color(1.0f, 1.0f, 1.0f, Mathf.Clamp(alpha, 0.0f, 1.0f)));
			DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
		}
	}

	/// <summary>
	/// 雨：远景 100px 一格（1.0 倍）、近景 150px 一格（1.5 倍），各按自己的周期滚动
	/// </summary>
	public void _draw_rain()
	{
		if (_rain_texture == null)
		{
			return;
		}
		float far_x = _curve(0.0f, 100.0f, _tick_clock % 100.0f, 0.0f, -100.0f);
		float far_y = _curve(0.0f, 20.0f, _tick_clock % 20.0f, -100.0f, 0.0f);
		DrawTextureRect(_rain_texture,
			new Rect2(new Vector2(far_x + _board_offset_x, far_y), Size + new Vector2(200.0f, 200.0f)), true);
		float near_x = _curve(0.0f, 161.0f, _tick_clock % 161.0f, 0.0f, -100.0f);
		float near_y = _curve(0.0f, 33.0f, _tick_clock % 33.0f, -100.0f, 0.0f);
		DrawSetTransform(Vector2.Zero, 0.0f, new Vector2(NEAR_RAIN_SCALE, NEAR_RAIN_SCALE));
		DrawTextureRect(_rain_texture,
			new Rect2(new Vector2((near_x + _board_offset_x) / NEAR_RAIN_SCALE, near_y / NEAR_RAIN_SCALE),
				Size / NEAR_RAIN_SCALE + new Vector2(200.0f, 200.0f)), true);
		DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
	}

	/// <summary>
	/// 黑幕 / 闪电：按当前状态与 counter 选一段曲线，其余情况一律纯黑
	/// </summary>
	public void _draw_storm_night()
	{
		if (_state == (int)StormState.FLASH_1 && _counter < 300.0f)
		{
			if (_counter > STORM_FLASH_TIME)
			{
				_draw_storm_flash(_counter - STORM_FLASH_TIME, 255.0f);
			}
			else
			{
				_draw_storm_flash(_counter, FLASH_DIM_AMOUNT);
			}
		}
		else if (_state == (int)StormState.FLASH_2 && _counter < 300.0f)
		{
			_draw_storm_flash(_counter * 0.5f, 255.0f);
		}
		else if (_state == (int)StormState.FLASH_3 && _counter < STORM_FLASH_TIME)
		{
			_draw_storm_flash(_counter, 255.0f);
		}
		else
		{
			_fill_except_holes(Colors.Black);
		}
	}

	/// <summary>
	/// 一段闪：先按暗度铺黑，再叠一层从白到透明的亮光
	///
	/// 暗度 = `TodAnimateCurve(150, 0, t, 255 - 亮光上限, 255)` + 抖动：t = 150 时最亮、t = 0 时纯黑；
	/// 白光 = `TodAnimateCurve(150, 75, t, 亮光上限, 0)`：只有前 0.75 秒有不透明白光。
	/// </summary>
	public void _draw_storm_flash(float the_time, float the_max_amount)
	{
		float darkness = _curve(STORM_FLASH_TIME, 0.0f, the_time,
			255.0f - the_max_amount, 255.0f) + _flicker;
		_fill_except_holes(new Color(0.0f, 0.0f, 0.0f, Mathf.Clamp(darkness, 0.0f, 255.0f) / 255.0f));
		float light = _curve(STORM_FLASH_TIME, 75.0f, the_time, the_max_amount, 0.0f);
		_fill_except_holes(new Color(1.0f, 1.0f, 1.0f, Mathf.Clamp(light, 0.0f, 255.0f) / 255.0f));
	}

	/// <summary>
	/// 铺满整屏，但把 `_holes_provider` 给的矩形挖空（卡槽条 / 铲子 / 菜单要露出来）
	///
	/// 做法：孔的上下沿把画面切成横带，每条横带里再按孔的左右沿切竖块，
	/// 只画剩下的部分。孔按视口坐标给，这里减掉本节点位置换成本地坐标。
	/// </summary>
	public void _fill_except_holes(Color color)
	{
		Rect2 rect = _full_rect();
		Godot.Collections.Array<Rect2> holes = _local_holes(rect);
		if (holes.Count == 0)
		{
			DrawRect(rect, color);
			return;
		}
		var cuts = new System.Collections.Generic.List<float> { rect.Position.Y, rect.End.Y };
		foreach (Rect2 hole in holes)
		{
			cuts.Add(hole.Position.Y);
			cuts.Add(hole.End.Y);
		}
		var sorted = new System.Collections.Generic.List<float>(cuts);
		sorted.Sort();
		for (int index = 0; index < sorted.Count - 1; index++)
		{
			float top = sorted[index];
			float bottom = sorted[index + 1];
			if (bottom - top <= 0.01f)
			{
				continue;
			}
			float middle = (top + bottom) * 0.5f;
			var spans = new System.Collections.Generic.List<Vector2> { };
			foreach (Rect2 hole in holes)
			{
				if (middle < hole.Position.Y || middle > hole.End.Y)
				{
					continue;
				}
				spans.Add(new Vector2(hole.Position.X, hole.End.X));
			}
			spans.Sort((a, b) => a.X.CompareTo(b.X));
			float cursor = rect.Position.X;
			foreach (Vector2 span in spans)
			{
				if (span.X > cursor)
				{
					DrawRect(new Rect2(cursor, top, span.X - cursor, bottom - top), color);
				}
				cursor = Mathf.Max(cursor, span.Y);
			}
			if (cursor < rect.End.X)
			{
				DrawRect(new Rect2(cursor, top, rect.End.X - cursor, bottom - top), color);
			}
		}
	}

	/// <summary>
	/// 把 HUD 给的视口矩形换成本地坐标并裁到画面内（按上沿排序，方便切带）
	/// </summary>
	public Godot.Collections.Array<Rect2> _local_holes(Rect2 rect)
	{
		var holes = new Godot.Collections.Array<Rect2> { };
		if (!_callable_valid(_holes_provider))
		{
			return holes;
		}
		Variant raw = _holes_provider.Call();
		if (raw.VariantType != Variant.Type.Array)
		{
			return holes;
		}
		foreach (Variant item in raw.AsGodotArray())
		{
			if (item.VariantType != Variant.Type.Rect2)
			{
				continue;
			}
			Rect2 hole = item.AsRect2();
			hole.Position -= Position;
			hole = hole.Intersection(rect);
			if (hole.Size.X <= 0.0f || hole.Size.Y <= 0.0f)
			{
				continue;
			}
			holes.Add(hole);
		}
		return holes;
	}

	/// <summary>
	/// 原版 `FillRect(-1000, -1000, 2800, 2600)`：铺得比视口大一圈（本节点已 `clip_contents`）
	/// </summary>
	public Rect2 _full_rect()
	{
		return new Rect2(new Vector2(-1000.0f, -1000.0f), Size + new Vector2(2000.0f, 2000.0f));
	}

	#endregion

	#region 状态机 / 音效

	/// <summary>
	/// counter 归零：挑下一段的长度与状态（原版 `Rand(2) ? 400 : 750` 作随机上限）
	/// </summary>
	public void _next_cycle()
	{
		int upper = _rng.RandiRange(0, 1) == 1 ? 400 : 750;
		_counter = STORM_FLASH_TIME + (float)_rng.RandiRange(300, upper);
		_state = _rng.RandiRange((int)StormState.FLASH_1, (int)StormState.FLASH_3);
	}

	/// <summary>
	/// 这一帧是否跨过某个 tick 阈值（按帧递减会一次跳 1~2 tick，不能用 ==）
	/// </summary>
	public bool _crossed(float prev, float value)
	{
		return prev > value && _counter <= value;
	}

	/// <summary>
	/// 起雨声：原版 `FOLEY_RAIN` 是循环音效，且带 `MUTE_ON_PAUSE`（暂停时静音）
	/// </summary>
	public void _start_rain_audio()
	{
		AudioStream stream = AssetRegistry.get_audio(RAIN_FOLEY);
		if (stream == null)
		{
			Log.Error($"StormWeather：取不到雨声 {RAIN_FOLEY}");
			return;
		}
		var looped = (AudioStream)stream.Duplicate();
		if (looped is AudioStreamOggVorbis ogg)
		{
			ogg.Loop = true;
		}
		_rain_player = SoundManager.Instance.play_sfx_looped(looped);
		if (_rain_player != null)
		{
			_rain_player.ProcessMode = ProcessModeEnum.Pausable;
		}
	}

	/// <summary>
	/// 雷声：原版 `FOLEY_THUNDER`（同时至多一条 / 走音乐音量）。
	///
	/// 原版表里那一列 10 是 `mPitchRange`（每次随机升 0~10 个半音），不是音量；
	/// 变调由 `SoundManager.FoleyPitchRanges` 按样本自动套用，这里只管播。
	/// </summary>
	public void _play_thunder()
	{
		AudioStream stream = AssetRegistry.get_audio(THUNDER_FOLEY);
		if (stream == null)
		{
			Log.Error($"StormWeather：取不到雷声 {THUNDER_FOLEY}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}

	#endregion

	#region 工具

	/// <summary>
	/// 原版 `aBoardOffsetX`：棋盘 x &gt; 0 时先 +100 再取整（`(mX + 100) / 100 * -100`）
	/// </summary>
	public float _resolve_board_offset(float board_x)
	{
		if (board_x > 0.0f)
		{
			return (float)((int)((board_x + 100.0f) / 100.0f) * -100);
		}
		return (float)((int)(board_x / 100.0f) * -100);
	}

	/// <summary>
	/// 原版 `TodAnimateCurve(start, end, age, posStart, posEnd, CURVE_LINEAR)`
	/// </summary>
	public float _curve(float a_start, float a_end, float a_age, float a_pos_start, float a_pos_end)
	{
		float span = a_end - a_start;
		if (Mathf.IsZeroApprox(span))
		{
			return a_pos_start;
		}
		return Mathf.Lerp(a_pos_start, a_pos_end, Mathf.Clamp((a_age - a_start) / span, 0.0f, 1.0f));
	}

	#endregion

	/// <summary>
	/// 对应 GDScript 的 `callable.is_valid()`：4.7 的 C# `Callable` 没有 `IsValid()`，
	/// 只有 `Target` / `Method` / `Delegate`，绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`
	/// （与 `Bullet` / `SeedBank` / `Zombie` / `TodParticle` 里同名私有方法同一写法）
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Delegate != null || callable.Target != null;
	}
}
