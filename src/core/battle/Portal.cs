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

	public const string CIRCLE_SCENE = "res://assets/reanim/effects/portal_circle/Portal_Circle.tscn";

	public const string SQUARE_SCENE = "res://assets/reanim/effects/portal_square/Portal_Square.tscn";

	public const string CIRCLE_ANIM = "Portal_Circle";

	public const string SQUARE_ANIM = "Portal_Square";

	public const string PORTAL_FOLEY = "res://pak/sounds/portal.ogg";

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

	private bool _closing = false;

	/// <summary>
	/// 原版 `IsOpenPortal()`：还在、而且已经切到 pulse（出现动画播完）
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
		if (!_open && anim_name == _anim_name("appear"))
		{
			// 出现播完 → 常亮脉冲 + 粒子（原版 `UpdatePortal()` 的 `PLAY_ONCE_AND_HOLD && mLoopCount > 0`）
			_open = true;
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
