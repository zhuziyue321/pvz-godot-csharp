using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵王吐出来的火球 / 冰球（原版 `BossHeadSpit()` → `Zombie` 类型的 `ZOMBIE_BOSS_FIREBALL` /
/// `ZOMBIE_BOSS_ICEBALL`）。
///
/// 只做三件事：往左滚、压死同一行上的植物、出左沿消失。
/// 课件里 `x &lt; -180` 才删（原版 `mPosX &lt; -180`），所以它会一路滚过小推车的位置。
///
/// 压植物的判定照原版 `CheckSquish(ATTACKTYPE_BALL)`：球心与本行植物的碰撞框
/// 横向距离 ≤ [constant SQUISH_HALF_WIDTH]。植物由 [member squish_service] 回调交给
/// `BattleManager` 处理（本类不反向引用战斗管理器）。
///
/// 动画分两段（原版 `BossHeadSpitContact()`）：`anim_form` 吐出来那一下播一遍（rate 16），
/// 之后换成 `anim_role` 循环滚动（rate 2）；y 每帧按当前 x 重取行高
/// （原版 `UpdateBossFireball()` 的 `aPosY = GetPosYBasedOnRow(aPosX + 75) - 90`），
/// 所以屋顶斜坡上球是顺着坡滚的。
///
/// 滚动时挂原版 `Fireball_Trail.xml` 的两个发射器（见 [BossParticles]）：球身甩火星，
/// 地面每滚一段留一块碎石。粒子挂在 [member Node.get_parent]（战场层）上而不是球身上，
/// 已吐出的粒子才不会被球一起拖走。
///
/// 移植自 `src/core/zombie/boss_ball.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BossBall : Node2D
{
	/// <summary>
	/// 原版球速取 `GetTrackVelocity("_ground")`，屋顶一行约 400 px/s
	/// </summary>
	public const float SPEED = 400.0f;

	/// <summary>
	/// 出屏判定（原版 `mPosX &lt; -180`）
	/// </summary>
	public const float EXIT_X = -180.0f;

	/// <summary>
	/// 球心到植物框中心的横向距离在此以内算压到
	/// </summary>
	public const float SQUISH_HALF_WIDTH = 60.0f;

	/// <summary>
	/// 压植物的采样间隔（每帧扫全场太费，10 次/秒够）
	/// </summary>
	public const float SQUISH_INTERVAL = 0.1f;

	/// <summary>
	/// 行高取样点相对球心的横向偏移（原版 `aPosX + 75`）
	/// </summary>
	public const float ROW_SAMPLE_OFFSET = 75.0f;

	/// <summary>
	/// 球心到行基准线的纵向偏移（原版 `-90`）
	/// </summary>
	public const float Y_OFFSET = -90.0f;

	/// <summary>
	/// 每滚这么多像素留一块地面碎石（原版地面碎石是每帧按概率补，这里折算成距离）
	/// </summary>
	public const float TRAIL_GROUND_STEP = 42.0f;

	/// <summary>
	/// 球身火星的吐出间隔（原版 `SpawnRate 15,80 0`：约 15~80 颗/秒）
	/// </summary>
	public const float TRAIL_EMBERS_INTERVAL = 0.04f;

	/// <summary>
	/// 两种球的动画场景
	/// </summary>
	public const string FIRE_SCENE = "res://assets/reanim/zombies/zombie_boss_fireball/Zombie_boss_fireball.tscn";

	public const string ICE_SCENE = "res://assets/reanim/zombies/zombie_boss_iceball/Zombie_boss_iceball.tscn";

	/// <summary>
	/// 吐出那一下（原版 `anim_form`，rate 16；火 / 冰各一套动画名）
	/// </summary>
	public static readonly StringName FIRE_FORM = "Zombie_boss_fireball_form";

	public static readonly StringName FIRE_ROLE = "Zombie_boss_fireball_role";

	public static readonly StringName ICE_FORM = "Zombie_boss_iceball_form";

	public static readonly StringName ICE_ROLE = "Zombie_boss_iceball_role";

	/// <summary>
	/// 是不是火球（false = 冰球）
	/// </summary>
	public bool is_fire = true;

	/// <summary>
	/// 走哪一行
	/// </summary>
	public int lane = 0;

	/// <summary>
	/// 压植物的服务：`Callable(lane: int, x: float) -&gt; void`
	/// </summary>
	public Callable squish_service = default;

	/// <summary>
	/// 取行高的地图（原版 `GetPosYBasedOnRow()`；没有就按 `lane * 100`）
	/// </summary>
	// 待核对：row_map 的类型拿不准，暂用 Variant
	public Variant row_map;

	private ReanimAnimator _animator = null;

	private float _squish_left = 0.0f;

	private StringName _form_anim = FIRE_FORM;

	private StringName _role_anim = FIRE_ROLE;

	/// <summary>
	/// 最后一颗地面碎石的 x（球往左滚，记绝对值方便比距离）
	/// </summary>
	private float _trail_mark_x = 0.0f;

	private float _trail_embers_left = 0.0f;

	public void setup(bool fire, int row)
	{
		is_fire = fire;
		lane = row;
	}

	public override void _Ready()
	{
		ZIndex = 250;
		if (!is_fire)
		{
			_form_anim = ICE_FORM;
			_role_anim = ICE_ROLE;
		}
		_animator = new ReanimAnimator();
		_animator.Name = "Animator";
		string path = is_fire ? FIRE_SCENE : ICE_SCENE;
		if (!_animator.setup_scene(path, "BossBall", true))
		{
			Log.Warn($"僵王球：{path} 载入失败");
			_animator.Free();
			_animator = null;
			return;
		}
		AddChild(_animator);
		_animator.animation_finished += _on_animation_finished;
		_trail_mark_x = Position.X;
		// 原版 `BossHeadSpitContact()`：`anim_form` rate 16（素材 12 fps → 1.33 倍）
		if (!_animator.play(_form_anim, false, 16.0f / 12.0f))
		{
			_on_animation_finished("");
		}
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		Position = new Vector2(Position.X - SPEED * dt, Position.Y);
		// `row_map` 是 `BattleMap`（D 波次落地前它是 Variant，这里按方法名动态取，语义与源版一致）
		GodotObject map = row_map.AsGodotObject();
		if (map != null)
		{
			float row_y = map.Call("get_zombie_y", Position.X + ROW_SAMPLE_OFFSET, lane).AsSingle();
			Position = new Vector2(Position.X, row_y + Y_OFFSET);
		}
		_tick_trail(dt);
		if (Position.X <= EXIT_X)
		{
			QueueFree();
			return;
		}
		_squish_left -= dt;
		if (_squish_left > 0.0f)
		{
			return;
		}
		_squish_left = SQUISH_INTERVAL;
		if (squish_service.Target != null || squish_service.Delegate != null)
		{
			squish_service.Call(lane, Position.X);
		}
	}

	/// <summary>
	/// 滚动拖尾：球身火星按时间吐，地面碎石按距离留（原版两个发射器都在球 reanim 的 track 上）
	/// </summary>
	public void _tick_trail(float delta)
	{
		Node parent = GetParent();
		if (parent == null)
		{
			return;
		}
		_trail_embers_left -= delta;
		if (_trail_embers_left <= 0.0f)
		{
			_trail_embers_left = TRAIL_EMBERS_INTERVAL;
			BossParticles.embers(parent, Position, is_fire);
		}
		if (Mathf.Abs(Position.X - _trail_mark_x) >= TRAIL_GROUND_STEP)
		{
			_trail_mark_x = Position.X;
			// `position.y` 是球心（地面线往上 90），碎石要落在行基准线上
			BossParticles.ground_mark(parent, new Vector2(Position.X, Position.Y - Y_OFFSET), is_fire);
		}
	}

	/// <summary>
	/// `anim_form` 播完就换滚动循环（原版 `anim_role` rate 2 → 素材 12 fps 下 0.1667 倍）
	/// </summary>
	public void _on_animation_finished(StringName anim_name)
	{
		if (_animator == null || anim_name == _role_anim)
		{
			return;
		}
		_animator.play(_role_anim, true, 2.0f / 12.0f);
	}
}
