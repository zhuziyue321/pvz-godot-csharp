using Godot;

namespace Pvz;

/// <summary>
/// 传送门（原版 `GridItem` 的 `GRIDITEM_PORTAL_CIRCLE` / `GRIDITEM_PORTAL_SQUARE`）。
///
/// 一个传送门只干三件事：播开启动画、开循环脉冲 + 粒子、关闭时播消散然后自毁。
/// 传送判定（僵尸 / 子弹 / 小推车怎么穿）全在 `PortalCombat` 里，这里只暴露 `is_open()`。
///
/// 位置 / 贴图偏移逐项照 `../stabledecompile-master/Lawn/GridItem.cpp`：
///   · 静图落点 `(col * 80 - 6, GridToPixelY(0, row) - 65)`，方门再 `(-4, +25)`；
///   · 出现播完才补粒子：圆门 `(col * 80 + 13, y - 39)`，方门 `(-8, +15)`；
///   · 开 / 关都用 `PLAY_ONCE_AND_HOLD`，12 fps（本作 reanim 动画 1.0 倍速即 12 fps）。
///
/// 坐标是原版棋盘坐标：`col * 80` 不叠 `LAWN_XMIN`，所以门压在格子的左边界上（原版如此）。
/// </summary>
public partial class Portal : Node2D
{
	/// <summary>
	/// 消散播完、节点可以收掉
	/// </summary>
	[Signal]
	public delegate void closedEventHandler();

	/// <summary>
	/// 原版格子宽（`BOARD_WIDTH / 9`）
	/// </summary>
	public const float COL_WIDTH = 80.0f;

	public const string CIRCLE_SCENE = "res://assets/reanim/effects/portal_circle/Portal_Circle.scn";

	public const string SQUARE_SCENE = "res://assets/reanim/effects/portal_square/Portal_Square.scn";

	public const string CIRCLE_ANIM = "Portal_Circle";

	public const string SQUARE_ANIM = "Portal_Square";

	public const string PORTAL_FOLEY = "res://pak/sounds/portal.ogg";

	/// <summary>
	/// 门的绘制层偏移：原版门挂在 `RENDER_LAYER_PARTICLE`（307000），比植物 302000 / 僵尸 303000 /
	/// 子弹 305000 / 小推车 306000 都高 —— 光晕是盖在走进来的僵尸身上的。
	/// 本作行实体是 `行 * Entity.Z_INDEX_STEP + 类型偏移`（僵尸 30、小推车 40），门取 45。
	/// </summary>
	public const int Z_OFFSET = RenderLayers.ROW_BULLET;

	/// <summary>
	/// 门所在行 / 列（原版 `mGridX` / `mGridY`，列 2~9、行 0~4）
	/// </summary>
	public int lane = 0;

	public int col = 0;

	/// <summary>
	/// 方门（`GRIDITEM_PORTAL_SQUARE`）；false = 圆门
	/// </summary>
	public bool square = false;

	/// <summary>
	/// 这一行的格子顶 y（原版 `GridToPixelY(0, mGridY)`），粒子与位置都按它算
	/// </summary>
	public float row_pixel_y = 0.0f;

	private ReanimAnimator _animator = null;

	private TodParticle _particles = null;

	private bool _open = false;

	/// <summary>
	/// appear 播完、已经切到 pulse 并补上粒子（原版 `PLAY_ONCE_AND_HOLD && mLoopCount > 0`）
	/// </summary>
	private bool _pulsed = false;

	private bool _closing = false;

	/// <summary>
	/// 原版 `IsOpenPortal()`：`mGridItemState != PORTAL_CLOSED` —— 门**一创建就算开着**，
	/// 出现动画那一秒多里照样能穿门、能被 `GetPortalAt()` 数到、计入行权重。
	/// 本作同样在 `setup()` 里就置开，脉冲与粒子另等 appear 播完（`_pulsed`）——
	/// 那是原版 `UpdatePortal()` 补粒子 / 切 pulse 的时机，不影响传送判定。
	/// </summary>
	public bool is_open()
	{
		return _open && !_closing;
	}

	/// <summary>
	/// 摆一个门；[param row_y] 传 `map.grid_to_pixel(0, lane).Y`
	/// </summary>
	public bool setup(int portal_lane, int portal_col, bool is_square, float row_y)
	{
		lane = portal_lane;
		col = portal_col;
		square = is_square;
		row_pixel_y = row_y;
		// 原版 `IsOpenPortal()` 只判 state != CLOSED，`OpenPortal()` 不改 state ⇒ 创建即可穿门
		_open = true;
		ZIndex = RenderLayers.row(lane, Z_OFFSET);
		float x = (float)col * COL_WIDTH - 6.0f;
		float y = row_y - 65.0f;
		if (square)
		{
			x -= 4.0f;
			y += 25.0f;
		}
		Position = new Vector2(x, y);
		_animator = new ReanimAnimator
		{
			Name = "Animator",
		};
		AddChild(_animator);
		string scene = square ? SQUARE_SCENE : CIRCLE_SCENE;
		if (!_animator.setup_scene(scene, string.Format("传送门({0},{1})", lane, col)))
		{
			return false;
		}
		_animator.animation_finished += _on_animation_finished;
		_animator.play(_anim_name("appear"), false);
		var stream = AssetRegistry.get_audio(PORTAL_FOLEY);
		if (stream != null)
		{
			SoundManager.Instance.play_foley(stream);
		}
		return true;
	}

	/// <summary>
	/// 原版 `ClosePortal()`：换成消散（播完自毁），顺手收掉粒子
	/// </summary>
	public void close()
	{
		if (_closing)
		{
			return;
		}
		_closing = true;
		_open = false;
		_kill_particles();
		if (_animator != null)
		{
			_animator.play(_anim_name("dissapear"), false);
		}
	}

	private StringName _anim_name(string suffix)
	{
		return new StringName((square ? SQUARE_ANIM : CIRCLE_ANIM) + "_" + suffix);
	}

	private void _on_animation_finished(StringName anim_name)
	{
		if (_closing)
		{
			// 原版 `UpdatePortal()`：CLOSED 且消散 `mLoopCount > 0` → `GridItemDie()`
			EmitSignal(SignalName.closed);
			QueueFree();
			return;
		}
		if (!_pulsed && anim_name == _anim_name("appear"))
		{
			// 出现播完 → 常亮脉冲 + 粒子（原版 `UpdatePortal()` 的 `PLAY_ONCE_AND_HOLD && mLoopCount > 0`）
			_pulsed = true;
			_animator.play(_anim_name("pulse"), true);
			float px = (float)col * COL_WIDTH + 13.0f;
			float py = row_pixel_y - 39.0f;
			if (square)
			{
				px -= 8.0f;
				py += 15.0f;
			}
			_particles = PortalParticles.open(GetParent(), new Vector2(px, py), square);
		}
	}

	private void _kill_particles()
	{
		if (_particles != null && IsInstanceValid(_particles))
		{
			_particles.QueueFree();
		}
		_particles = null;
	}
}
