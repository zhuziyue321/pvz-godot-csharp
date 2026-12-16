using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 坚果保龄球里滚出去的那颗坚果（原版 `Plant` 的 `WALLNUT_BOWLING` 分支）。
///
/// 行为照 `../stabledecompile-master/Lawn/Plant.cpp` 的 `Plant::UpdateBowling()`：
///   · 刚放出时是 `STATE_NOTREADY`：**只在点击的那一行里直线向右滚**（约 240 px/s），y 不动；
///   · 撞到僵尸之后才切成 `STATE_BOWLING_UP/DOWN`，一边向右一边以约 200 px/s 往相邻行走（斜前方）；
///   · 换行途中每到一个行的中心线做一次判定：命中该行僵尸 → 扣血 / 爆炸，然后**反向弹到相邻行**；
///   · 走到第 0 / 4 行边界会自己弹回来，不会跑出草坪；
///   · 飞出棋盘右沿就消失。
///
/// 伤害口径（原版 `FindTargetZombie()` 分支）：
///   · 有铁网门（且已经在换行）→ 直接 1800（穿过门打死本体）；
///   · 有头盔 → 只扣头盔 900（铁桶要撞两次掉桶、第三次才死）；
///   · 都没有 → 本体 1800。
/// 爆炸坚果（红坚果）第一次碰到僵尸就原地爆：±1 行 / 90 半径内的僵尸走 `ApplyBurn()`
/// （1800 烧穿，同樱桃），演出是 `PARTICLE_POWIE` 三个发射器 + `ShakeBoard(3, -4)`。
/// 本体染色 `Plant.EXPLODE_O_NUT_TINT`（`(255,64,64)` 乘算），和卡面 / 跟手 / 落格幽灵同一个值。
/// 巨型坚果（坚果保龄球2）2 倍体型 2 倍速、撞谁都是 1800 一次碾过去（`take_bowling_crush()`），
/// 而且**不换行**，一直沿本行滚到右沿。
///
/// 命中掉钱（原版 `mLaunchCounter`，只有普通坚果）：第 2 次 1 银、第 3 次 2 银、
/// 第 4 次 3 银、第 5 次起 1 金；第 5 次同时给「五颗星」成就。
///
/// 表现（照原版 `Plant::PlantInitialize()` 的保龄球分支 + `UpdateBowling()`）：
/// 身体层切成 `_ground`（`SetFramesForLayer("_ground")`），滚速就是
/// `GetTrackVelocity("_ground")` —— `_ground` 是条**没有贴图的空轨道**，它的逐帧横坐标差
/// 就是「地滚过去多少」，`mX -= aSpeed` 把坚果往前推。
/// **坚果确实在转**：切成 `_ground` 之后时间轴只剩那 13 帧，这 13 帧里 `anim_face` 的
/// `kx / ky` 从 0 扫到 360°（reanim 没有旋转通道，PopCap 用等值 skew 当旋转）、
/// 位置绕一圈，看着就是「圆滚滚地滚过去」。R2GA 把这一层拆成了 `Wallnut_face`，本作直接播它。
/// 每颗动画速率随机（普通 / 爆炸 `RandRangeFloat(12,18)`、巨型 `RandRangeFloat(6,10)`），
/// 它同时决定转多快和滚多远；巨型再 `aSpeed *= 2`。
///
/// 移植自 `src/core/plant/bowling_nut.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BowlingNut : Node2D
{
	/// <summary>
	/// 一颗坚果结束（飞出棋盘 / 爆炸）；管理器据此摘掉引用
	/// </summary>
	[Signal]
	public delegate void finishedEventHandler(BowlingNut nut);

	/// <summary>
	/// 兜底滚速（px/s）：场景里取不到 `_ground` 轨道时用（≈ 12 fps 下的整段位移）
	/// </summary>
	public const float ROLL_SPEED = 240.0f;

	/// <summary>
	/// 原版 `Plant::PlantInitialize()`：保龄球关 `aBodyReanim->mAnimRate =
	/// RandRangeFloat(12, 18)`（普通 / 爆炸坚果）
	/// </summary>
	public const float ROLL_RATE_MIN = 12.0f;

	public const float ROLL_RATE_MAX = 18.0f;

	/// <summary>
	/// 巨型坚果的动画速率：原版同一处 `RandRangeFloat(6, 10)`
	/// </summary>
	public const float GIANT_ROLL_RATE_MIN = 6.0f;

	public const float GIANT_ROLL_RATE_MAX = 10.0f;

	/// <summary>
	/// 转换出来的 reanim 是 12 fps（`Wallnut_idle.tres` 的 `step = 0.083333`），
	/// 一条 `_ground` 位移就是「一帧滚多少」
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 场景里 `_ground` 轨道的位置轨道（原版 `GetTrackVelocity("_ground")` 读的就是它）
	/// </summary>
	public static readonly NodePath GROUND_TRACK = new NodePath("_ground:position");

	/// <summary>
	/// `_ground` 这一层的可见轨道：原版 `SetFramesForLayer("_ground")` 就是照它切时间轴
	/// </summary>
	public static readonly NodePath GROUND_VISIBLE = new NodePath("_ground:visible");

	/// <summary>
	/// 上下换行速度（px/s；原版每 tick 2 px = 200 px/s）
	/// </summary>
	public const float LANE_SPEED = 200.0f;

	/// <summary>
	/// 单次物理子步的最大位移：防止低帧率直接跨过一行中心
	/// </summary>
	public const float MAX_STEP = 2.0f;

	/// <summary>
	/// 巨型坚果的影子：原版 `Plant::DrawShadow()` 的 `SEED_GIANT_WALLNUT` 分支
	/// （保龄球关 `-33 / 56`，缩放 1.7）
	/// </summary>
	public static readonly Vector2 GIANT_SHADOW_OFFSET = new Vector2(-33.0f, 56.0f);

	public const float GIANT_SHADOW_SCALE = 1.7f;

	/// <summary>
	/// 命中判定框（相对坚果原点 = 格子左上；覆盖格子中间那一块）
	/// </summary>
	public static readonly Rect2 ATTACK_RECT = new Rect2(5.0f, 20.0f, 70.0f, 80.0f);

	/// <summary>
	/// 爆炸半径 / 行范围 / 伤害（原版 `KillAllZombiesInRadius(..., 90, 1, true, ...)`）
	///
	/// 第三参数 `theBurn = true`：和樱桃一样走 `Zombie::ApplyBurn()`（总血 ≥1800 吃 1800，
	/// 否则连护盾一起烧成炭），不是普通平伤。
	/// </summary>
	public const float EXPLOSION_RADIUS = 90.0f;

	public const int EXPLOSION_ROW_RANGE = 1;

	/// <summary>
	/// 原版 `ApplyBurn()` 的 1800（真正由 `Zombie.apply_burn()` 自己带，这里只留作口径备注）
	/// </summary>
	public const int EXPLOSION_DAMAGE = 1800;

	/// <summary>
	/// 爆炸中心 = `(mX + mWidth / 2, mY + mHeight / 2)`；坚果 `mWidth = mHeight = 80`
	/// </summary>
	public static readonly Vector2 EXPLOSION_CENTER_OFFSET = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 原版 `Board::ShakeBoard(3, -4)`
	/// </summary>
	public static readonly Vector2 SHAKE_AMOUNT = new Vector2(3.0f, -4.0f);

	/// <summary>
	/// 爆炸音效：`UpdateBowling()` 的 `SOUND_BOWLINGIMPACT2` + `DoSpecial()` 的 `FOLEY_CHERRYBOMB`
	/// </summary>
	public const string IMPACT2_SOUND = "res://pak/sounds/bowlingimpact2.ogg";

	public const string EXPLOSION_SOUND = "res://pak/sounds/cherrybomb.ogg";

	public const string LAUNCH_SOUND = "res://pak/sounds/bowling.ogg";

	public const string IMPACT_SOUND = "res://pak/sounds/bowlingimpact.ogg";

	/// <summary>
	/// 巨型坚果（原版 `SEED_GIANT_WALLNUT`）：2 倍体型 + 2 倍速度，判定框跟着放大左移
	/// </summary>
	public static readonly StringName GIANT_PLANT = "pvz:giant_wall_nut";

	public const float GIANT_SCALE = 2.0f;

	/// <summary>
	/// 原版 `Plant::Draw()` 的巨型坚果偏移 `-(42.7 + 33.3), -64`
	/// </summary>
	public static readonly Vector2 GIANT_OFFSET = new Vector2(-76.0f, -64.0f);

	/// <summary>
	/// 判定框：普通坚果 (5,20,70,80) ×2 再套 -76/-64 的落点
	/// </summary>
	public static readonly Rect2 GIANT_ATTACK_RECT = new Rect2(-66.0f, -24.0f, 140.0f, 160.0f);

	public const float GIANT_SPEED_SCALE = 2.0f;

	/// <summary>
	/// 巨型坚果飞出棋盘时多给的余量（原版 `mWidth * (scale - 1)`）
	/// </summary>
	public const float GIANT_EDGE_EXTRA = 70.0f;

	/// <summary>
	/// 命中掉钱的金 / 银（原版 `COIN_SILVER` / `COIN_GOLD`）
	/// </summary>
	public static readonly StringName COIN_SILVER = "silver";

	public static readonly StringName COIN_GOLD = "gold";

	/// <summary>
	/// 「五颗星」成就（原版 `AchievementId::RollSomeHeads`，`AchievementsDefs.ENTRIES` 第 9 条）
	/// </summary>
	public const int ACHIEVEMENT_ROLL_SOME_HEADS = 8;

	/// <summary>
	/// 当前所在行（0 起）
	/// </summary>
	public int lane = 0;

	/// <summary>
	/// 是不是爆炸坚果
	/// </summary>
	public bool explosive = false;

	/// <summary>
	/// 是不是巨型坚果
	/// </summary>
	public bool giant = false;

	private Node _manager = null;

	private int _max_lane = 4;

	/// <summary>
	/// 1 = 正在向下换行，-1 = 向上，0 = 还没碰到僵尸（贴在本行直线滚）
	/// </summary>
	private int _dir = 0;

	private bool _running = false;

	private PlantAnimator _animator = null;

	/// <summary>
	/// 脚下影子（原版 `Plant::DrawShadow()`；见 `_setup_shadow()`）
	/// </summary>
	private ShadowSprite _shadow = null;

	/// <summary>
	/// 这一颗的动画速率（原版 `mAnimRate`：普通 / 爆炸 12~18、巨型 6~10，每颗随机）
	/// </summary>
	private float _anim_rate = REANIM_FPS;

	/// <summary>
	/// 这一颗要播的「滚动层」：带 `_ground` 位移的那条动画（R2GA 把它拆成了 `Wallnut_face`），
	/// 里面 `anim_face` 的 skew 从 0 扫到 360°、位置绕一圈 —— 坚果就是靠它转的
	/// </summary>
	private StringName _roll_anim = "";

	/// <summary>
	/// 这一颗的滚速（px/s）：由 `_ground` 轨道的逐帧位移 × `_anim_rate` 折算（原版
	/// `GetTrackVelocity("_ground")`），巨型再 ×2
	/// </summary>
	private float _speed = ROLL_SPEED;

	/// <summary>
	/// 命中掉钱的回调（`BowlingMode` 给，币挂在战斗场景的 UI 层）
	/// </summary>
	private Callable _drop_coin = default;

	/// <summary>
	/// 这一关掉不掉钱（原版 `!IsFirstTimeAdventureMode() || level &gt; 10`）
	/// </summary>
	private bool _coin_rewards = false;

	/// <summary>
	/// 这颗坚果撞到的僵尸数（原版 `mLaunchCounter`）
	/// </summary>
	private int _hit_count = 0;

	public override void _Ready()
	{
		SetProcess(false);
	}

	/// <summary>
	/// 装配：管理器 + 用的植物卡 + 起始行；调用前节点必须已经在树里
	///
	/// [param drop_coin] 命中掉钱时回调 `(kind: StringName, board_pos: Vector2)`，可不传；
	/// [param coin_rewards] 这一关掉不掉钱（1-5 首通不掉，重打 / 迷你游戏掉）。
	/// </summary>
	public bool setup(Node manager, StringName plant_id, int start_lane, Callable drop_coin = default, bool coin_rewards = false)
	{
		if (manager == null || !manager.HasMethod("get_map")
				|| manager.Call("get_map").VariantType != Variant.Type.Object)
		{
			Log.Error("BowlingNut：管理器或地图为空，坚果无法滚动");
			return false;
		}
		_manager = manager;
		_max_lane = Mathf.Max(manager.Call("get_row_count").AsInt32() - 1, 0);
		lane = Mathf.Clamp(start_lane, 0, _max_lane);
		explosive = plant_id == Plant.EXPLODE_O_NUT_ID;
		giant = plant_id == GIANT_PLANT;
		_drop_coin = drop_coin;
		_coin_rewards = coin_rewards;
		// 需直接读 Animation 关键帧算 `_ground` 滚动速度，固定走旧后端
		var animator = PlantRegistry.create_animator(ModLoader.Instance.registries, plant_id, true);
		if (animator == null)
		{
			Log.Error($"BowlingNut：取不到 {plant_id} 的动画");
			return false;
		}
		_animator = animator;
		AddChild(_animator);
		if (giant)
		{
			// 原版 `Plant::Draw()`：巨型坚果 2 倍体型，落点左移 / 上移让开格子的左上角
			_animator.Scale = new Vector2(GIANT_SCALE, GIANT_SCALE);
			_animator.Position = GIANT_OFFSET;
		}
		if (explosive)
		{
			// 原版 `Plant::UpdateReanimColor()`：爆炸坚果是 Wallnut 本体乘 `Color(255, 64, 64)`
			// （红不动、绿蓝压到 64/255）；卡面 / 跟手预览 / 落格幽灵同一个值
			_animator.Modulate = Plant.EXPLODE_O_NUT_TINT;
		}
		_setup_shadow();
		_resolve_roll();
		_play_sound(LAUNCH_SOUND);
		_running = true;
		SetProcess(true);
		return true;
	}

	/// <summary>
	/// 本体脚下那块影子（原版 `Plant::DrawShadow()`）：保龄坚果也是植物，`DrawShadow()` 里
	/// 没有把它排除，所以走默认分支 —— 普通 / 爆炸坚果 `(-3, 51)`、缩放 1；
	/// 巨型坚果（`SEED_GIANT_WALLNUT`）在保龄球关是 `(-33, 56)`、缩放 1.7
	/// （`mApp->IsWallnutBowlingLevel() ? -33 : 0`，本作这颗只在保龄球关出现，直接取 -33）。
	///
	/// 影子挂在坚果根节点下、排在动画前面：原版先画影子再画身体（同层兄弟按子节点顺序画），
	/// 坚果一路滚的时候影子跟着根节点走，原版也是画在 `mX + aShadowOffsetX` 上。
	/// </summary>
	public void _setup_shadow()
	{
		var profile = new ShadowProfile
		{
			visible = true,
			offset = giant ? GIANT_SHADOW_OFFSET : ShadowProfile.PLANT_DEFAULT_OFFSET,
			scale_factor = giant ? GIANT_SHADOW_SCALE : 1.0f,
		};
		_shadow = new ShadowSprite { Name = "Shadow" };
		AddChild(_shadow);
		MoveChild(_shadow, 0);
		_shadow.apply(profile);
		if (_manager != null && _manager.HasMethod("is_night_stage"))
		{
			_shadow.set_night(_manager.Call("is_night_stage").AsBool());
		}
	}

	/// <summary>
	/// 定这一颗的动画速率、滚速，并开播「滚动那一层」（原版
	/// `Plant::PlantInitialize()` 的 `SetFramesForLayer("_ground")` + `UpdateBowling()`）
	///
	/// 速率（`mAnimRate`，帧/秒）：普通 / 爆炸 `RandRangeFloat(12,18)`、巨型 `RandRangeFloat(6,10)`，
	/// 它同时驱动两件事：动画播多快（`speed = mAnimRate / 12`）和滚多远
	/// （`aSpeed = 帧差 × 0.01 × mAnimRate`，换成 px/s 就是 `帧差 × mAnimRate`），巨型再 `aSpeed *= 2`。
	///
	/// 「滚动那一层」= 带 `_ground` 位移动画的那条：原版把时间轴切成 `_ground` 可见的那 13 帧，
	/// 这 13 帧里 `anim_face` 的 `kx / ky` 从 0 扫到 360°、位置绕一圈 —— 坚果就是这么转起来的
	/// （reanim 没有旋转通道，PopCap 用等值的 skew 当旋转用）。
	/// </summary>
	public void _resolve_roll()
	{
		var rng = new RandomNumberGenerator();
		rng.Randomize();
		_anim_rate = giant
				? rng.RandfRange(GIANT_ROLL_RATE_MIN, GIANT_ROLL_RATE_MAX)
				: rng.RandfRange(ROLL_RATE_MIN, ROLL_RATE_MAX);
		float delta = _ground_step(out var roll_anim);
		_roll_anim = roll_anim;
		if (Mathf.Abs(delta) < 0.001f)
		{
			_speed = ROLL_SPEED * (giant ? GIANT_SPEED_SCALE : 1.0f);
		}
		else
		{
			_speed = Mathf.Abs(delta) * _anim_rate * (giant ? GIANT_SPEED_SCALE : 1.0f);
		}
		if (_roll_anim != "")
		{
			_animator.play(_roll_anim, true, _anim_rate / REANIM_FPS);
		}
		else
		{
			_animator.play_idle();
		}
	}

	/// <summary>
	/// `_ground` 轨道「每帧滚过去多少」（负值 = 往右滚），并通过 [param anim_name]
	/// 传出**原版 `SetFramesForLayer("_ground")` 会选中的那条动画**
	///
	/// 原版这一步是把时间轴切成「`_ground` 可见」的那 13 帧，所以优先挑 `_ground:visible`
	/// 从第一帧起就是 true 的那条（R2GA 按层拆出来的 `Wallnut_face`）；没有才退回
	/// 整段烤在一起的 `ALL_ANIMS`（它前面一大截 `_ground` 是不可见的，只用来算速度）。
	///
	/// 位移只取**同一方向连续在动**那一段的平均：`ALL_ANIMS` 里轮到这条层时先跳一次
	/// `0 → 44.8`（层入场，不是滚），再一帧帧往回走 —— 原版 `GetTrackVelocity()` 读的正是
	/// 后面这段相邻帧的差。
	/// </summary>
	public float _ground_step(out StringName anim_name)
	{
		anim_name = "";
		float best_delta = 0.0f;
		int best_steps = 0;
		bool best_rolls = false;
		foreach (StringName candidate in _animator.get_animation_names())
		{
			var animation = _animator.get_animation(candidate);
			if (animation == null)
			{
				continue;
			}
			int index = animation.FindTrack(GROUND_TRACK, Animation.TrackType.Value);
			if (index < 0)
			{
				continue;
			}
			int keys = animation.TrackGetKeyCount(index);
			if (keys < 2)
			{
				continue;
			}
			bool rolls = _layer_visible_first(animation);
			float run_total = 0.0f;
			int run_steps = 0;
			int run_sign = 0;
			float prev = animation.TrackGetKeyValue(index, 0).AsVector2().X;
			for (int key = 1; key < keys; key++)
			{
				float x = animation.TrackGetKeyValue(index, key).AsVector2().X;
				float diff = x - prev;
				prev = x;
				if (Mathf.Abs(diff) < 0.001f)
				{
					continue;
				}
				int sign = diff > 0.0f ? 1 : -1;
				if (sign != run_sign)
				{
					run_total = 0.0f;
					run_steps = 0;
					run_sign = sign;
				}
				run_total += diff;
				run_steps += 1;
				/* 「整层就是滚动」的动画优先，同档里再比连续帧数 */
				bool better = (rolls && !best_rolls)
						|| (rolls == best_rolls && run_steps > best_steps);
				if (better && Mathf.Abs(run_total / run_steps) > 0.001f)
				{
					best_rolls = rolls;
					best_steps = run_steps;
					best_delta = run_total / run_steps;
					anim_name = candidate;
				}
			}
		}
		return best_delta;
	}

	/// <summary>
	/// 这条动画是不是「一开头就轮到 `_ground` 这层」（原版 `SetFramesForLayer` 的判据）
	/// </summary>
	private bool _layer_visible_first(Animation animation)
	{
		int index = animation.FindTrack(GROUND_VISIBLE, Animation.TrackType.Value);
		if (index < 0 || animation.TrackGetKeyCount(index) == 0)
		{
			return false;
		}
		return animation.TrackGetKeyValue(index, 0).AsBool();
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		if (!_running || _manager == null || dt <= 0.0f)
		{
			return;
		}
		float remaining = dt;
		while (remaining > 0.0f && _running)
		{
			float step = Mathf.Min(remaining, MAX_STEP / Mathf.Max(_roll_speed(), 1.0f));
			remaining -= step;
			_step(step);
		}
	}

	public void _step(float dt)
	{
		Position = new Vector2(Position.X + _roll_speed() * dt, Position.Y);
		// 原版 `BattleMap.BOARD_SIZE.x` 口径，棋盘宽 800
		if (Position.X > 800.0f + 40.0f + (giant ? GIANT_EDGE_EXTRA : 0.0f))
		{
			_finish();
			return;
		}
		// 原版刚放出的坚果是 `STATE_NOTREADY`：`mY` 不动，只在本行直线滚，
		// 撞到僵尸才切到 `STATE_BOWLING_UP/DOWN` 开始往相邻行斜着走
		if (_dir == 0)
		{
			_check_straight_hit();
			return;
		}
		float old_y = Position.Y;
		int target_lane = Mathf.Clamp(lane + _dir, 0, _max_lane);
		float target_y = _lane_center_y(target_lane);
		Position = new Vector2(Position.X, Position.Y + _dir * LANE_SPEED * dt);
		// 跨过「下一行」的中心线才算到站：这一步同时把 lane 改到新行，
		// 再在新行做一次命中判定（原版先 `mRow--/++` 再 `FindTargetZombie(mRow)`）
		if ((old_y - target_y) * (Position.Y - target_y) <= 0.0f)
		{
			Position = new Vector2(Position.X, target_y);
			lane = target_lane;
			_on_lane_center();
		}
	}

	/// <summary>
	/// 直线滚阶段：每一步都看一眼本行。
	/// 原版 `UpdateBowling()` 每 tick 都在行中心做 `FindTargetZombie(mRow)`，
	/// 坚果还没换行时「行中心」就是它自己那一行，等价于逐步判定。
	/// </summary>
	public void _check_straight_hit()
	{
		var target = _find_target_zombie();
		if (target != null)
		{
			_hit(target);
		}
	}

	/// <summary>
	/// 到达一行中心线：判定命中 → 扣血 / 爆炸；再决定下一次往哪一行走。
	/// 原版 `Plant::UpdateBowling()` 末尾的 `aNewState`：
	///   · 0 / 4 行固定往场内弹；
	///   · 还在走的时候撞到僵尸 → **一律反向**（来回弹）；
	///   · 只有直线滚阶段的第一次命中才 `Rand(2)` 随机上/下；
	///   · 巨型坚果整条不换行（而是 `mSeedType != SEED_GIANT_WALLNUT` 才判）。
	/// </summary>
	public void _on_lane_center()
	{
		var target = _find_target_zombie();
		if (target != null)
		{
			_hit(target);
		}
		else if (lane <= 0)
		{
			_dir = 1;
		}
		else if (lane >= _max_lane)
		{
			_dir = -1;
		}
		ZIndex = RenderLayers.row(lane, RenderLayers.ROW_BOWLING_NUT);
	}

	/// <summary>
	/// 撞到一只僵尸：爆炸坚果原地炸，其余按普通 / 巨型两套伤害口径打
	/// </summary>
	public void _hit(Zombie target)
	{
		if (explosive)
		{
			_explode();
			return;
		}
		if (giant)
		{
			target.take_bowling_crush(this);
		}
		else
		{
			target.take_bowling_hit(this, _dir != 0);
		}
		_play_sound(IMPACT_SOUND);
		_reward_hit();
		_turn_after_hit();
	}

	/// <summary>
	/// 命中之后定方向（原版 `aNewState`）
	/// </summary>
	public void _turn_after_hit()
	{
		// 巨型坚果一路直线碾到底，不弹回也不换行
		if (giant)
		{
			return;
		}
		if (lane <= 0)
		{
			_dir = 1;
		}
		else if (lane >= _max_lane)
		{
			_dir = -1;
		}
		else if (_dir == 0)
		{
			_dir = GD.Randi() % 2u == 0u ? 1 : -1;
		}
		else
		{
			_dir = -_dir;
		}
		// 只有一行时换不了行，继续直线滚
		if (_max_lane <= 0)
		{
			_dir = 0;
		}
	}

	/// <summary>
	/// 命中掉钱（原版 `Plant::UpdateBowling()` 的 `mLaunchCounter` 分支）
	///
	/// 只有普通坚果计数；爆炸坚果 / 巨型坚果原版也不进这一段。
	/// </summary>
	public void _reward_hit()
	{
		if (!_coin_rewards || explosive || giant)
		{
			return;
		}
		_hit_count += 1;
		// 原版 `aPosX = mX + mWidth / 2, aPosY = mY + mHeight / 2`（坚果 80x80）
		var center = Position + EXPLOSION_CENTER_OFFSET;
		if (_hit_count == 2)
		{
			_drop_coin_at(COIN_SILVER, center);
		}
		else if (_hit_count == 3)
		{
			_drop_coin_at(COIN_SILVER, center + new Vector2(-5.0f, 0.0f));
			_drop_coin_at(COIN_SILVER, center + new Vector2(5.0f, 0.0f));
		}
		else if (_hit_count == 4)
		{
			_drop_coin_at(COIN_SILVER, center + new Vector2(-10.0f, 0.0f));
			_drop_coin_at(COIN_SILVER, center);
			_drop_coin_at(COIN_SILVER, center + new Vector2(10.0f, 0.0f));
		}
		else if (_hit_count >= 5)
		{
			_drop_coin_at(COIN_GOLD, center);
			_give_roll_some_heads();
		}
	}

	public void _drop_coin_at(StringName kind, Vector2 board_pos)
	{
		// 空 Callable 的 Method 为空：`BowlingMode` 没给回调时直接跳过
		if (_drop_coin.Method != "")
		{
			_drop_coin.Call(kind, board_pos);
		}
	}

	/// <summary>
	/// 「五颗星」成就（原版第 5 次命中时 `GiveAchievement(RollSomeHeads)`）
	/// </summary>
	public void _give_roll_some_heads()
	{
		var profile = UserManager.Instance != null
				? UserManager.Instance.get_current_profile() : null;
		if (profile == null || profile.has_achievement(ACHIEVEMENT_ROLL_SOME_HEADS))
		{
			return;
		}
		profile.give_achievement(ACHIEVEMENT_ROLL_SOME_HEADS);
		UserManager.Instance.save_users();
		Log.Info("成就：五颗星（一个坚果撞倒 5 个僵尸）");
	}

	/// <summary>
	/// 找当前行里最靠前（x 最小）的可命中僵尸
	/// </summary>
	public Zombie _find_target_zombie()
	{
		if (_manager == null)
		{
			return null;
		}
		var box = _attack_rect();
		var attack = new Rect2(Position + box.Position, box.Size);
		Zombie best = null;
		float best_x = 0.0f;
		foreach (Zombie zombie in _manager.Call("get_zombies").AsGodotArray<Zombie>())
		{
			if (!IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (zombie.lane != lane)
			{
				continue;
			}
			if (_rect_overlap(attack, zombie.get_zombie_rect()) <= 0.0f)
			{
				continue;
			}
			if (best == null || zombie.Position.X < best_x)
			{
				best = zombie;
				best_x = zombie.Position.X;
			}
		}
		return best;
	}

	/// <summary>
	/// 爆炸（原版 `UpdateBowling()` 命中 → `DoSpecial()` 的爆炸坚果分支）：
	/// `SOUND_BOWLINGIMPACT2` + `FOLEY_CHERRYBOMB` + `PARTICLE_POWIE` 三发射器 + `ShakeBoard(3, -4)`，
	/// 圆心 ±1 行 / 90 半径内的僵尸全部 `ApplyBurn()`（同樱桃，不是平伤），然后消失。
	/// </summary>
	public void _explode()
	{
		var center = Position + EXPLOSION_CENTER_OFFSET;
		if (_manager != null)
		{
			foreach (Zombie zombie in _manager.Call("get_zombies").AsGodotArray<Zombie>())
			{
				if (!IsInstanceValid(zombie) || !zombie.is_alive())
				{
					continue;
				}
				if (Mathf.Abs(zombie.lane - lane) > EXPLOSION_ROW_RANGE)
				{
					continue;
				}
				if (!_circle_rect_overlap(center, EXPLOSION_RADIUS, zombie.get_zombie_rect()))
				{
					continue;
				}
				// 原版 `KillAllZombiesInRadius(..., theBurn: true)` → `Zombie::ApplyBurn()`
				zombie.apply_burn(this);
			}
		}
		_play_sound(IMPACT2_SOUND);
		_spawn_explosion(center);
		_play_sound(EXPLOSION_SOUND);
		_finish();
	}

	/// <summary>
	/// `PARTICLE_POWIE`：`Powie.xml` 里三个发射器（大云 / 小云 / 「嘭!!」），
	/// 原版是 `AddTodParticle(aPosX, aPosY, RENDER_LAYER_TOP, PARTICLE_POWIE)` 一次起三条，
	/// 再 `ShakeBoard(3, -4)`。先前用一张 `ExplosionPowie.png` 缩放淡出，只有「嘭」字、没有云，
	/// 也没震屏 —— 那是错的。
	/// </summary>
	public void _spawn_explosion(Vector2 center)
	{
		if (_manager == null || !_manager.HasMethod("get_battlefield"))
		{
			return;
		}
		var battlefield = _manager.Call("get_battlefield").As<Node>();
		if (battlefield == null)
		{
			return;
		}
		TodParticle.spawn(battlefield, center, PlantBombComponent.POWIE_BIG_CLOUDS);
		TodParticle.spawn(battlefield, center, PlantBombComponent.POWIE_SMALL_CLOUDS);
		TodParticle.spawn(battlefield, center, PlantBombComponent.POWIE_WORD);
		_shake_board();
	}

	/// <summary>
	/// 原版 `Board::ShakeBoard(3, -4)`：整块棋盘抖 0.12 秒（HUD 在 CanvasLayer 上，不跟着抖）
	/// </summary>
	public void _shake_board()
	{
		if (!IsInsideTree())
		{
			return;
		}
		if (GetViewport().GetCamera2D() is BattleCamera camera)
		{
			camera.shake(SHAKE_AMOUNT);
		}
	}

	public void _finish()
	{
		if (!_running)
		{
			return;
		}
		_running = false;
		SetProcess(false);
		EmitSignal("finished", this);
		QueueFree();
	}

	public float _lane_center_y(int index)
	{
		if (_manager == null || !_manager.HasMethod("get_map"))
		{
			return Position.Y;
		}
		var map = _manager.Call("get_map").AsGodotObject();
		if (map == null)
		{
			return Position.Y;
		}
		return map.Call("get_plant_anchor", 0, index).AsVector2().Y;
	}

	/// <summary>
	/// 当前滚动速度（px/s）：`setup()` 里按 `_ground` 轨道 + 本颗动画速率折算好（巨型已 ×2）
	/// </summary>
	public float _roll_speed()
	{
		return _speed;
	}

	/// <summary>
	/// 当前命中判定框（相对坚果原点）
	/// </summary>
	public Rect2 _attack_rect()
	{
		return giant ? GIANT_ATTACK_RECT : ATTACK_RECT;
	}

	public void _play_sound(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 矩形重叠量（原版 `Board::GetRectOverlap()`：只算横轴，可为负，Y 不参与）
	/// </summary>
	public static float _rect_overlap(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
				- Mathf.Max(a.Position.X, b.Position.X);
	}

	/// <summary>
	/// 圆 × 矩形（原版 `GetCircleRectOverlap()`）
	/// </summary>
	public static bool _circle_rect_overlap(Vector2 center, float radius, Rect2 rect)
	{
		var nearest = new Vector2(
				Mathf.Clamp(center.X, rect.Position.X, rect.Position.X + rect.Size.X),
				Mathf.Clamp(center.Y, rect.Position.Y, rect.Position.Y + rect.Size.Y));
		return center.DistanceSquaredTo(nearest) <= radius * radius;
	}
}
