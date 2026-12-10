using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冰道：照原版 `Board::mIceMinX` / `Board::mIceTimer` + `Board::DrawIce()`。
///
/// 一行一条：`mIceMinX` 是最左端（车头铺到哪），`mIceTimer` 是剩余存活 tick（原版 3000 tick = 30 秒）。
/// 冰车每帧把 `min(旧值, x + 118)` 写进来，冰道只往左长、不会往右缩；计时器归零时整行冰
/// 直接消失并复位到 800（原版 `UpdateIce()` 同口径）。颜色 alpha 在最后 2.55 秒线性淡出
/// （`ClampInt(255 * mIceTimer / 10, 0, 255)`）。
///
/// 画法与 `DrawIce()` 一致：从 `min_x + 13` 开始铺 `ice.png`（150x72，右沿对齐），
/// 左端压一张 `ice_cap.png`（25x72），纵向贴在行底 `grid_to_pixel(8, row).y + 20`。
///
/// 未接：冰面闪光粒子（`PARTICLE_ICE_SPARKLE`）与雪橇车压出的细碎反光，差异见
/// `docs/模块/关卡3-6~3-9.md` §4。
///
/// 移植自 `src/battle/maps/ice_trail.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class IceTrail : Control
{
	/// <summary>
	/// 原版 `IMAGE_ICE` / `IMAGE_ICE_CAP`
	/// </summary>
	public const string ICE_TEXTURE = "res://pak/images/ice.png";

	public const string CAP_TEXTURE = "res://pak/images/ice_cap.png";

	/// <summary>
	/// 原版 `BOARD_ICE_START`：没有冰时 `mIceMinX` 的初值（= 棋盘右沿）
	/// </summary>
	public const float NO_ICE_X = 800.0f;

	/// <summary>
	/// 原版 `DrawIce()` 的 `aPosY = GridToPixelY(8, gridY) + 20`
	/// </summary>
	public const float ICE_TOP_OFFSET = 20.0f;

	/// <summary>
	/// 原版 `UpdateZamboni()` 把 `mIceTimer` 顶回 3000 tick（100 tick/s）
	/// </summary>
	public const float ICE_SECONDS = 30.0f;

	/// <summary>
	/// 最后这一段按 alpha 淡出（`mIceTimer / 10` 夹到 0..255 → 2550 tick）
	/// </summary>
	public const float FADE_SECONDS = 2.55f;

	/// <summary>
	/// 原版从 `mIceMinX + 13` 起画冰面（左边 13px 留给 `ice_cap`）
	/// </summary>
	public const float ICE_START_OFFSET = 13.0f;

	/// <summary>
	/// 火爆辣椒把这一行的 `mIceTimer` 压到 20 tick（0.2 秒）就化完
	/// </summary>
	public const float MELT_SECONDS = 0.2f;

	/// <summary>
	/// 每行最左端的冰（行数由地图给）
	/// </summary>
	private float[] _min_x = new float[] {  };

	/// <summary>
	/// 每行剩余秒数（&lt;= 0 = 这行没冰）
	/// </summary>
	private float[] _timer = new float[] {  };

	/// <summary>
	/// 这一行是「永久的冰」（原版 `mIceTimer = INT_MAX`）：全面冻结开局铺的那四行，
	/// 不随时间化、也不吃冰车重铺的 30 秒覆盖；只有火爆辣椒能把这一行化掉。
	/// </summary>
	private bool[] _forever = new bool[] {  };

	/// <summary>
	/// 地图（取行高 / 行底 y）
	/// </summary>
	private BattleMap _map = null;

	private Texture2D _ice_texture = null;

	private Texture2D _cap_texture = null;

	/// <summary>
	/// 绑定地图：按行数开表，全部复位成「没冰」
	/// </summary>
	public void setup(BattleMap map)
	{
		_map = map;
		MouseFilter = MouseFilterEnum.Ignore;
		Position = Vector2.Zero;
		Size = BattleMap.BOARD_SIZE;
		int rows = map != null ? map.rows : 0;
		Array.Resize(ref _min_x, rows);
		Array.Resize(ref _timer, rows);
		Array.Resize(ref _forever, rows);
		for (int row = 0; row < rows; row++)
		{
			_min_x[row] = NO_ICE_X;
			_timer[row] = 0.0f;
			_forever[row] = false;
		}
		_ice_texture = AssetRegistry.get_texture(ICE_TEXTURE);
		_cap_texture = AssetRegistry.get_texture(CAP_TEXTURE);
		SetProcess(false);
	}

	/// <summary>
	/// 冰车铺冰：把这一行最左端推到 `min_x`（只往左长），计时器顶回 30 秒
	///
	/// 永久冰的行不吃这次 30 秒覆盖：原版冰车开进全面冻结的预铺冰里，写的是
	/// `mIceTimer[row] = INT_MAX`（见 `Zombie::UpdateZamboni()`），冰照样不会化。
	/// </summary>
	public void lay(int row, float min_x)
	{
		if (row < 0 || row >= _timer.Length)
		{
			return;
		}
		_min_x[row] = Mathf.Min(_min_x[row], Mathf.Max(min_x, 0.0f));
		if (!_forever[row])
		{
			_timer[row] = ICE_SECONDS;
		}
		if (!IsProcessing())
		{
			SetProcess(true);
		}
		QueueRedraw();
	}

	/// <summary>
	/// 开局预铺不会化的冰（原版 `Challenge::StartLevel()` 的全面冻结分支：
	/// 非泳池行 `mIceMinX = 400`、`mIceTimer = INT_MAX`）。只往左长，之后永远不淡出。
	/// </summary>
	public void hold(int row, float min_x)
	{
		if (row < 0 || row >= _timer.Length)
		{
			return;
		}
		_forever[row] = true;
		_min_x[row] = Mathf.Min(_min_x[row], Mathf.Max(min_x, 0.0f));
		_timer[row] = ICE_SECONDS;
		QueueRedraw();
	}

	/// <summary>
	/// 这一行最左端有冰的 x（`NO_ICE_X` = 没冰）；雪橇车用 `x + 10 &lt; 它` 判离冰
	/// </summary>
	public float get_min_x(int row)
	{
		if (row < 0 || row >= _min_x.Length)
		{
			return NO_ICE_X;
		}
		if (_forever[row])
		{
			return _min_x[row];
		}
		if (_timer[row] <= 0.0f)
		{
			return NO_ICE_X;
		}
		return _min_x[row];
	}

	/// <summary>
	/// 某个 x 在不在冰上（原版 `mPosX + 10 &gt;= mIceMinX` 才算踩着冰）
	/// </summary>
	public bool has_ice(int row, float x)
	{
		return x + 10.0f >= get_min_x(row);
	}

	/// <summary>
	/// 原版火爆辣椒：`mIceTimer[row] = min(mIceTimer[row], 20)`（20 tick 后化完）
	/// </summary>
	public void melt(int row)
	{
		if (row < 0 || row >= _timer.Length || (_timer[row] <= 0.0f && !_forever[row]))
		{
			return;
		}
		// 原版是 `mIceTimer[row] = min(mIceTimer[row], 20)`：连 INT_MAX 的预铺冰也一起化掉
		_forever[row] = false;
		_timer[row] = Mathf.Min(_timer[row], MELT_SECONDS);
		if (!IsProcessing())
		{
			SetProcess(true);
		}
		QueueRedraw();
	}

	/// <summary>
	/// 清掉所有行的冰（重开 / 换关；地图重建时旧节点本来也会被丢，这里给模组留个口）
	/// </summary>
	public void clear_all()
	{
		for (int row = 0; row < _timer.Length; row++)
		{
			_timer[row] = 0.0f;
			_min_x[row] = NO_ICE_X;
			_forever[row] = false;
		}
		QueueRedraw();
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		bool active = false;
		for (int row = 0; row < _timer.Length; row++)
		{
			// 永久冰不倒数：画面上也一直是满 alpha，不需要每帧重画
			if (_forever[row] || _timer[row] <= 0.0f)
			{
				continue;
			}
			_timer[row] = Mathf.Max(_timer[row] - dt, 0.0f);
			if (_timer[row] <= 0.0f)
			{
				_min_x[row] = NO_ICE_X;
			}
			else
			{
				active = true;
			}
		}
		QueueRedraw();
		if (!active)
		{
			SetProcess(false);
		}
	}

	public override void _Draw()
	{
		if (_ice_texture == null || _cap_texture == null || _map == null)
		{
			return;
		}
		float ice_height = (float)_ice_texture.GetHeight();
		float tile_width = (float)_ice_texture.GetWidth();
		for (int row = 0; row < _timer.Length; row++)
		{
			if (!_forever[row] && _timer[row] <= 0.0f)
			{
				continue;
			}
			float top = _map.grid_to_pixel(BattleMap.COLUMNS - 1, row).Y + ICE_TOP_OFFSET;
			float alpha = _forever[row] ? 1.0f : Mathf.Clamp(_timer[row] / FADE_SECONDS, 0.0f, 1.0f);
			Color color = new Color(1.0f, 1.0f, 1.0f, alpha);
			float begin = _min_x[row] + ICE_START_OFFSET;
			// 右沿对齐：第一块只画尾巴，之后每块整张铺（原版 `aRepeatSrcRect`）
			// 用 C# 的 `%`（同 GDScript `fmod`：保留符号），负数那档由下面的兜底吃成整张
			float first = (BattleMap.BOARD_SIZE.X - begin) % tile_width;
			if (first <= 0.0f)
			{
				first = tile_width;
			}
			float x = begin;
			DrawTextureRectRegion(_ice_texture,
					new Rect2(x, top, first, ice_height),
					new Rect2(tile_width - first, 0.0f, first, ice_height), color);
			x += first;
			while (x < BattleMap.BOARD_SIZE.X)
			{
				float width = Mathf.Min(tile_width, BattleMap.BOARD_SIZE.X - x);
				DrawTextureRectRegion(_ice_texture,
						new Rect2(x, top, width, ice_height),
						new Rect2(0.0f, 0.0f, width, ice_height), color);
				x += width;
			}
			DrawTexture(_cap_texture, new Vector2(_min_x[row], top), color);
		}
	}
}
