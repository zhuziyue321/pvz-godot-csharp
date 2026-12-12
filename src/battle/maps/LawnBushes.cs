using Godot;

namespace Pvz;

/// <summary>
/// 每行右侧的灌木丛（原版 `Board::InitBushes()` + `Board::DrawBushes()` / `Reanimation::PlayReanim("anim_rustle")`）
///
/// 6 丛沿草坪右沿竖着摆（x 710~740），一丛对一行，压在僵尸身上（原版 `RENDER_LAYER_ZOMBIE`、order 9），
/// 平时定在最末帧不动；有僵尸从右边走进该行时整丛摇一下（原版 `SpawnZombieWave()` 里那句
/// `aBushReanim->StartBlend(20)` + `mAnimTime = 0`），所以它是「僵尸入场的草丛反馈」而不是纯装饰。
///
/// 素材：`bushes3/4/5` + `Night_bushes3/4/5`（R2GA 从 `PvZ-TV-v3227` 的 `compiled/reanim` 转出，
/// 原版 `gReanimBushesType` 的取法就是白天 / 夜晚各三份按行轮换）。整条 reanim 只有一条动作
/// （`anim_rustle` 是 layer 标记，R2GA 烘成了零长动画），所以这里一律播 `ALL_ANIMS`。
///
/// 开关：`GameplaySettings.is_show_lawn_bushes()`，关掉只是不画，出怪 / 判定都不读它。
/// 只在 `BattleSceneSetting.has_lawn_bushes` 的四张草坪图（前院昼 / 夜、后院泳池 / 浓雾）上建，
/// 屋顶 / 僵王 / 水族馆等图 `BattleMap._build_bushes()` 直接跳过。
/// </summary>
public partial class LawnBushes : Node2D
{
	/// <summary>灌木丛场景目录（R2GA 产物）</summary>
	public const string SCENE_DIR = "res://assets/reanim/battle/bushes/";

	/// <summary>整条 reanim 就是一条动画，R2GA 挂在 `AnimLib` 播放器上的名字</summary>
	public static readonly StringName ANIM_ALL = "ALL_ANIMS";

	/// <summary>6 丛的落点（原版 `InitBushes()` 的 `posX` / `posY`，棋盘坐标 = 丛林顶部）</summary>
	public static readonly Vector2[] POSITIONS =
	{
		new(710.0f, -20.0f),
		new(720.0f, 110.0f),
		new(730.0f, 200.0f),
		new(735.0f, 320.0f),
		new(730.0f, 400.0f),
		new(740.0f, 450.0f),
	};

	/// <summary>原版 `gReanimBushesType[(i + 3) % 3]`：白天三份按行轮换</summary>
	private static readonly string[] DAY_SCENES = { "bushes3", "bushes5", "bushes4" };

	/// <summary>夜晚同理（`(i + 3) % 3 + 3` 那三份）</summary>
	private static readonly string[] NIGHT_SCENES = { "Night_bushes3", "Night_bushes5", "Night_bushes4" };

	/// <summary>
	/// 同层偏移：原版 `MakeRenderOrder(RENDER_LAYER_ZOMBIE, i, 9)`。
	/// 本作行实体是 `行 * ROW_STEP + 类型偏移`（僵尸 30 / 小推车 46），草丛取 39 —— 压在僵尸之上、让给小推车。
	/// </summary>
	public const int Z_OFFSET = RenderLayers.ROW_BUSH;

	/// <summary>定格的相位（秒）：原版初始化 `mAnimTime = 1.0`，跳过开场那一下，落在静止姿势</summary>
	public const float IDLE_SECONDS = 1.0f;

	/// <summary>摇一下的混合时长（秒）：原版 `StartBlend(20)` = 20 tick</summary>
	public const float RUSTLE_BLEND_SECONDS = 0.2f;

	private readonly ReanimAnimator[] _bushes = new ReanimAnimator[6];

	/// <summary>这一丛上一遍摇完没有（原版 `mLoopCount > 0` 才允许重播，避免连出怪时一直卡在第 0 帧）</summary>
	private readonly bool[] _rustling = new bool[6];

	private int _built = 0;

	private bool _enabled = true;

	/// <summary>
	/// 建 6 丛：原版 `InitBushes()` 恒定 6 丛（4 行关也只少一个行位、不少一丛），[param rows] 只用来配行序
	/// </summary>
	public int build(int rows, bool night)
	{
		clear();
		var scenes = night ? NIGHT_SCENES : DAY_SCENES;
		var count = POSITIONS.Length;
		for (var row = 0; row < count; row++)
		{
			var scene_name = scenes[(row + 3) % 3];
			var animator = new ReanimAnimator();
			animator.Name = $"Bush{row}";
			animator.Position = POSITIONS[row];
			animator.ZIndex = RenderLayers.row(row, Z_OFFSET);
			if (!animator.setup_scene($"{SCENE_DIR}{scene_name}.scn", scene_name))
			{
				animator.Free();
				continue;
			}
			AddChild(animator);
			_place_idle(animator);
			var captured = row;
			animator.animation_finished += _ => _rustling[captured] = false;
			_bushes[row] = animator;
			_rustling[row] = false;
			_built += 1;
		}
		if (_built == 0)
		{
			Log.Warn("灌木丛：一丛都没建起来（场景缺失？）");
		}
		apply_enabled();
		return _built;
	}

	/// <summary>清掉全部（重开 / 换关时由 `BattleMap.activate()` 先调）</summary>
	public void clear()
	{
		foreach (var animator in _bushes)
		{
			if (animator != null && GodotObject.IsInstanceValid(animator))
			{
				animator.QueueFree();
			}
		}
		for (var row = 0; row < _bushes.Length; row++)
		{
			_bushes[row] = null;
			_rustling[row] = false;
		}
		_built = 0;
	}

	/// <summary>开关：只切可见性，动画 / 位置都不动（设置面板改了立刻生效）</summary>
	public void set_enabled(bool enabled)
	{
		_enabled = enabled;
		apply_enabled();
	}

	private void apply_enabled()
	{
		foreach (var animator in _bushes)
		{
			if (animator != null && GodotObject.IsInstanceValid(animator))
			{
				animator.Visible = _enabled;
			}
		}
	}

	/// <summary>
	/// 某行有僵尸走进来：整丛摇一次（原版 `SpawnZombieWave()` 的重播口径）
	///
	/// 上一遍没摇完就不重播 —— 一次刷一排时草丛只摇一下，不会因为每只都重置而永远停在第 0 帧。
	/// </summary>
	public void rustle(int row)
	{
		if (!_enabled || row < 0 || row >= _bushes.Length || _bushes[row] == null)
		{
			return;
		}
		if (_rustling[row])
		{
			return;
		}
		var animator = _bushes[row];
		if (!GodotObject.IsInstanceValid(animator))
		{
			return;
		}
		_rustling[row] = true;
		if (!animator.play(ANIM_ALL, false, 1.0f, 0.0f, RUSTLE_BLEND_SECONDS))
		{
			_rustling[row] = false;
		}
	}

	/// <summary>
	/// 开场姿势：原版 `InitBushes()` 的 `mAnimTime = 1.0` + `mLastFrameTime = 1.0`
	/// + `REANIM_PLAY_ONCE_AND_HOLD` —— 从第 1 秒往后播完 41 帧，停在末帧（自然的静止姿势），不循环
	/// </summary>
	private static void _place_idle(ReanimAnimator animator)
	{
		animator.play(ANIM_ALL, false, 1.0f, IDLE_SECONDS);
	}
}
