using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 植物僵尸的「植物头」：迷你游戏 植物僵尸 / 植物僵尸 2（挑战 15 / 31）的六种头。
///
/// 照原版 `Zombie::ZombieInitialize()` 的 `ZOMBIE_*_HEAD` 分支：本体仍是普通僵尸的 reanim，
/// 把 `anim_head1` / `anim_head2` / `anim_hair`（坚果类再加 `Zombie_tie`）藏掉，
/// 再在 `anim_head1`（豌豆 / 机枪 / 窝瓜）或 `Zombie_body`（坚果 / 高坚果 / 辣椒）上
/// 挂一份植物 reanim。原版用 `mOffsetX` / `mOverlayMatrix` 摆的头，这里用一个
/// 「挂件外层（跟 track 走）+ 姿势内层（旋转 / 镜像 / 缩放）」两层节点还原。
///
/// 行为（`Zombie::UpdateZombiePeaHead()` 等，tick 按 100/s 折成时间）：
///   · 豌豆：150 tick 一轮，剩 35 播 `shooting`，到 0 回 `head_idle` 并朝左发一颗僵尸豌豆；
///   · 机枪：150 tick 一轮，剩 100 播 `shooting`，100/68/51/35/18 各发一颗（一轮 4 发）；
///   · 辣椒：走 `275 + Rand(175)` 像素的路（×2 慢速系数）后原地爆炸，烧掉本行所有植物、
///     铺 12 团火、震屏，自己当场死；
///   · 窝瓜：啃到植物就起跳，砸下去把那一格植物砸扁，再把自己砸死；
///   · 坚果 / 高坚果：头盔就是植物头，血量跌破 2/3、1/3 换裂纹贴图，头盔打空时整颗头消失。
///
/// 差异（本仓库没有原版 `Zombie_zombotany` reanim / `Zombie_zombotany_body` 轨道）：
/// 六种头统一挂到普通僵尸的 `Anim_head1`（它的基准位就在头顶，与原版那根专用轨道的落点最接近），
/// 头的偏移仍用原版 `TodScaleRotateTransformMatrix` 的数字。
///
/// 移植自 `src/core/zombie/components/zombie_zombotany_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieZombotanyComponent : Node
{
	/// <summary>
	/// 原版逻辑帧率
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// R2GA 导出的动画按 reanim 的 12 fps 打帧
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `ZOMBIE_LIMP_SPEED_FACTOR`：辣椒倒计时按走速再乘 2
	/// </summary>
	public const int LIMP_SPEED_FACTOR = 2;

	/// <summary>
	/// 原版 `aDistance = 275 + Rand(175)`（辣椒僵尸要走多远才炸）
	/// </summary>
	public const float JALAPENO_DISTANCE_MIN = 275.0f;

	public const float JALAPENO_DISTANCE_RANGE = 175.0f;

	/// <summary>
	/// 原版 `UpdateZombiePeaHead()`：150 tick 一轮、剩 35 播射击
	/// </summary>
	public const int PEA_CYCLE_TICKS = 150;

	public const int PEA_SHOOT_TICK = 35;

	/// <summary>
	/// 原版 `UpdateZombieGatlingHead()`：150 tick 一轮、剩 100 播射击、四个出膛点
	/// </summary>
	public const int GATLING_CYCLE_TICKS = 150;

	public const int GATLING_SHOOT_TICK = 100;

	public static readonly Godot.Collections.Array<int> GATLING_FIRE_TICKS = new Godot.Collections.Array<int> { 68, 51, 35, 18 };

	/// <summary>
	/// 原版窝瓜：起跳 95 tick、下落 10 tick、落地后停 100 tick 再自毁
	/// </summary>
	public const int SQUASH_RISE_TICKS = 95;

	public const int SQUASH_FALL_TICKS = 10;

	public const int SQUASH_DONE_TICKS = 100;

	/// <summary>
	/// 窝瓜起跳高度 / 砸下多深（原版 `aPosY` 0 → -20，再 -20 → +74）
	/// </summary>
	public const float SQUASH_LIFT = 20.0f;

	public const float SQUASH_DROP = 74.0f;

	/// <summary>
	/// 砸击伤害（原版 `DoSquashDamage()` 的 1800，见 `Plant::SquashZombies`）
	/// </summary>
	public const int SQUASH_DAMAGE = 1800;

	/// <summary>
	/// 窝瓜砸下去走 `TYPE_SQUISH`（原版 `SquishAllInSquare(...)` → `Plant::Squish()`，不看血量）
	/// 辣椒烧植物按「打掉剩余血量」结算（原版 `Plant::ApplyBurn()` 也是直接烧死）
	/// 原版 `DoFwoosh()`：12 团火、`x = 750 * i / 11 + 10`、`y = 行 y - 10`
	/// </summary>
	public const int FWOOSH_COUNT = 12;

	public const float FWOOSH_SPAN = 750.0f;

	public const float FWOOSH_X_OFFSET = 10.0f;

	public const float FWOOSH_Y_OFFSET = -10.0f;

	public const float FWOOSH_SWITCH_SECONDS = 0.5f;

	public const float FWOOSH_TOTAL_SECONDS = 1.0f;

	/// <summary>
	/// 辣椒爆炸震屏（原版 `ShakeBoard(3, -4)`）
	/// </summary>
	public static readonly Vector2 JALAPENO_SHAKE = new Vector2(3.0f, -4.0f);

	/// <summary>
	/// 窝瓜落地震屏（原版 `ShakeBoard(1, 4)`）
	/// </summary>
	public static readonly Vector2 SQUASH_SHAKE = new Vector2(1.0f, 4.0f);

	public const string THROW_SOUND = "res://pak/sounds/throw.ogg";

	public const string REVERSE_EXPLOSION_SOUND = "res://pak/sounds/reverse_explosion.ogg";

	public const string JALAPENO_IGNITE_SOUND = "res://pak/sounds/jalapeno.ogg";

	public const string JUICY_SOUND = "res://pak/sounds/juicy.ogg";

	public const string THUMP_SOUND = "res://pak/sounds/thump.ogg";

	public static readonly StringName ZOMBIE_PEA_BULLET = "pvz:zombie_pea";

	/// <summary>
	/// 六种头的挂载参数：scene/anim/label + 挂点 track + 原版 `TodScaleRotateTransformMatrix` 的
	/// 平移 / 镜像缩放。`offset` 是 track 基准姿势下的平移，`scale.x` 负值 = 头朝左（原版镜像）。
	/// </summary>
	public static readonly GodotDictionary HEADS = new GodotDictionary
	{
		{ (Variant)"pea", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/peashooter/PeaShooterSingle.tscn" }, { (Variant)"label", (Variant)"PeaShooterSingle" }, { (Variant)"anim", (Variant)"PeaShooterSingle_head_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(65.0f, -5.0f) }, { (Variant)"scale", (Variant)new Vector2(-1.0f, 1.0f) } } },
		{ (Variant)"gatling", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/gatling_pea/GatlingPea.tscn" }, { (Variant)"label", (Variant)"GatlingPea" }, { (Variant)"anim", (Variant)"GatlingPea_head_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(65.0f, -5.0f) }, { (Variant)"scale", (Variant)new Vector2(-1.0f, 1.0f) } } },
		{ (Variant)"wallnut", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/wall_nut/Wallnut.tscn" }, { (Variant)"label", (Variant)"Wallnut" }, { (Variant)"anim", (Variant)"Wallnut_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(50.0f, 0.0f) }, { (Variant)"scale", (Variant)new Vector2(-0.8f, 0.8f) } } },
		{ (Variant)"tallnut", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/tall_nut/Tallnut.tscn" }, { (Variant)"label", (Variant)"Tallnut" }, { (Variant)"anim", (Variant)"Tallnut_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(37.0f, 0.0f) }, { (Variant)"scale", (Variant)new Vector2(-0.8f, 0.8f) } } },
		{ (Variant)"jalapeno", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/jalapeno/Jalapeno.tscn" }, { (Variant)"label", (Variant)"Jalapeno" }, { (Variant)"anim", (Variant)"Jalapeno_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(55.0f, -5.0f) }, { (Variant)"scale", (Variant)new Vector2(-1.0f, 1.0f) } } },
		{ (Variant)"squash", (Variant)new GodotDictionary { { (Variant)"scene", (Variant)"res://assets/reanim/plants/squash/Squash.tscn" }, { (Variant)"label", (Variant)"Squash" }, { (Variant)"anim", (Variant)"Squash_idle" }, { (Variant)"track", (Variant)"Anim_head1" }, { (Variant)"offset", (Variant)new Vector2(55.0f, -15.0f) }, { (Variant)"scale", (Variant)new Vector2(-0.75f, 0.75f) } } },
	};

	/// <summary>
	/// 头的三种状态（窝瓜会用后三种，其余两种只用 PRE_LAUNCH 与 DONE）
	/// </summary>
	public enum Phase
	{
		PRE_LAUNCH,
		SQUASH_RISING,
		SQUASH_FALLING,
		SQUASH_DONE,
		DONE,
	}

	private Zombie _zombie = null;

	private StringName _kind = "";

	private GodotDictionary _config = new GodotDictionary {  };

	/// <summary>
	/// 跟 track 走的外层节点（`ZombieAnimator.attach_to_track` 管它的 transform）
	/// </summary>
	private Node2D _attach = null;

	/// <summary>
	/// 姿势内层：原版的旋转 + 镜像 + 缩放，挂件的层级不受 animator 每帧覆盖
	/// </summary>
	private Node2D _pose = null;

	/// <summary>
	/// 植物头的动画器
	/// </summary>
	private ReanimAnimator _head = null;

	/// <summary>
	/// 坚果裂纹贴图用的 sprite（`Anim_idle`）
	/// </summary>
	private Sprite2D _nut_sprite = null;

	private int _cracked_index = 0;

	private Phase _phase = Phase.PRE_LAUNCH;

	/// <summary>
	/// 当前阶段的剩余 tick（原版 `mPhaseCounter`）
	/// </summary>
	private int _phase_ticks = 0;

	private float _tick_accum = 0.0f;

	private bool _started = false;

	private bool _finished = false;

	/// <summary>
	/// 窝瓜起跳前的头位置（lawn 坐标）与落点
	/// </summary>
	private Vector2 _squash_from = Vector2.Zero;

	private Vector2 _squash_to = Vector2.Zero;

	private int _squash_col = -1;

	public void setup(Zombie host, StringName kind)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:156");
	}

	/// <summary>
	/// 入树后挂头：必须在 `Zombie._ready()` 的 `play_walk()` 之后调，基准姿势才取对
	/// </summary>
	public void start()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:173");
	}

	/// <summary>
	/// 坚果 / 高坚果：缓存 `Anim_idle`，按头盔血量换裂纹贴图
	/// </summary>
	public void _cache_nut_sprite()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:205");
	}

	public void _hide_ground()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:213");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:219");
	}

	/// <summary>
	/// 一 tick 的行为推进（原版 `Zombie::Update()` 先 mPhaseCounter-- 再调各 UpdateZombie*）
	/// </summary>
	public void _step()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:244");
	}

	#region 豌豆 / 机枪

	public void _advance_pea()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:257");
	}

	public void _advance_gatling()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:268");
	}

	/// <summary>
	/// 原版出膛点：`mPos + headTrack 当前平移 + (-9, +6)`，往左飞（`MOTION_BACKWARDS`）
	/// </summary>
	public void _fire_pea()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:281");
	}

	#endregion

	#region 辣椒

	public void _advance_jalapeno()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:307");
	}

	public void _explode_jalapeno()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:320");
	}

	/// <summary>
	/// 原版 `UpdateZombieJalapenoHead()`：把本行所有「站在地上」的植物烧死
	/// </summary>
	public void _burn_row_plants()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:332");
	}

	/// <summary>
	/// 整行 12 团火（与火爆辣椒同一套 `DoFwoosh` 表现）
	/// </summary>
	public void _spawn_fwoosh()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:349");
	}

	#endregion

	#region 窝瓜

	/// <summary>
	/// 只在「正在啃植物」时起跳（原版 `mHasHead &amp;&amp; mIsEating &amp;&amp; PHASE_SQUASH_PRE_LAUNCH`）
	/// </summary>
	public void _try_launch_squash()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:374");
	}

	/// <summary>
	/// 把挂件从僵尸 reanim 上摘下来，改挂到战场层（原版头变成独立 reanim）
	/// </summary>
	public void _detach_head()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:402");
	}

	public void _advance_squash()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:417");
	}

	/// <summary>
	/// 原版 `SquishAllInSquare()`：砸那一格上的植物（含叠在花盆 / 莲叶上的）
	/// </summary>
	public void _squish_cell()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:450");
	}

	#endregion

	#region 坚果裂纹

	/// <summary>
	/// 原版 `GetHelmDamageIndex()`：&lt; 1/3 → 2、&lt; 2/3 → 1；只有坚果 / 高坚果有
	/// </summary>
	public void _update_nut_cracks()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:467");
	}

	public string _crack_path(int index)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:481");
	}

	#endregion

	#region 收场

	/// <summary>
	/// 头被打掉（僵尸本体掉头）：原版只把 `mHasHead` 置 false，植物头还留着——什么都不做
	/// </summary>
	public void on_head_lost()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:489");
	}

	/// <summary>
	/// 头盔（坚果壳）被打碎：摘掉植物头，连裂纹贴图一起消失
	/// </summary>
	public void break_head()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:494");
	}

	/// <summary>
	/// 掉落清理（僵尸死亡 / 收场时由宿主调）
	/// </summary>
	public void release()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:500");
	}

	public void _free_head()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:505");
	}

	#endregion

	public void _play(string path)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:517");
	}

	public void _shake_camera(Vector2 amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/components/zombie_zombotany_component.gd:526");
	}
}
