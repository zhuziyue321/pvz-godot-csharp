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
/// 爆炸坚果（红坚果）第一次碰到僵尸就原地爆，3 行内 90 半径的僵尸各吃 1800。
/// 巨型坚果（坚果保龄球2）2 倍体型 2 倍速、撞谁都是 1800 一次碾过去（`take_bowling_crush()`），
/// 而且**不换行**，一直沿本行滚到右沿。
///
/// 命中掉钱（原版 `mLaunchCounter`，只有普通坚果）：第 2 次 1 银、第 3 次 2 银、
/// 第 4 次 3 银、第 5 次起 1 金；第 5 次同时给「五颗星」成就。
///
/// 表现：本体用 `Wallnut` 的 idle 动画（原版滚动靠 `_ground` 影子轨道表现，本作没有
/// 单独的滚动动画，先让坚果保持 idle 平移，差异记在 `docs/模块/坚果保龄球.md`）。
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
	/// 水平滚动速度（px/s；原版由 `_ground` 轨道速度 × 动画速率折算，约 200~300）
	/// </summary>
	public const float ROLL_SPEED = 240.0f;

	/// <summary>
	/// 上下换行速度（px/s；原版每 tick 2 px = 200 px/s）
	/// </summary>
	public const float LANE_SPEED = 200.0f;

	/// <summary>
	/// 单次物理子步的最大位移：防止低帧率直接跨过一行中心
	/// </summary>
	public const float MAX_STEP = 2.0f;

	/// <summary>
	/// 命中判定框（相对坚果原点 = 格子左上；覆盖格子中间那一块）
	/// </summary>
	public static readonly Rect2 ATTACK_RECT = new Rect2(5.0f, 20.0f, 70.0f, 80.0f);

	/// <summary>
	/// 爆炸半径 / 行范围 / 伤害（原版 `KillAllZombiesInRadius(..., 90, 1, ...)`）
	/// </summary>
	public const float EXPLOSION_RADIUS = 90.0f;

	public const int EXPLOSION_ROW_RANGE = 1;

	public const int EXPLOSION_DAMAGE = 1800;

	/// <summary>
	/// 爆炸贴图与音效
	/// </summary>
	public const string EXPLOSION_TEXTURE = "res://pak/images/ExplosionPowie.png";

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
		explosive = plant_id == new StringName("pvz:explode_o_nut");
		giant = plant_id == GIANT_PLANT;
		_drop_coin = drop_coin;
		_coin_rewards = coin_rewards;
		var animator = PlantRegistry.create_animator(ModLoader.Instance.registries, plant_id);
		if (animator == null)
		{
			Log.Error($"BowlingNut：取不到 {plant_id} 的动画");
			return false;
		}
		_animator = animator;
		AddChild(_animator);
		_animator.play_idle();
		if (explosive)
		{
			// 原版爆炸坚果是 Wallnut 叠一层红色滤镜
			_animator.Modulate = new Color(1.0f, 0.42f, 0.42f);
		}
		else if (giant)
		{
			// 原版 `Plant::Draw()`：巨型坚果 2 倍体型，落点左移 / 上移让开格子的左上角
			_animator.Scale = new Vector2(GIANT_SCALE, GIANT_SCALE);
			_animator.Position = GIANT_OFFSET;
		}
		_play_sound(LAUNCH_SOUND);
		_running = true;
		SetProcess(true);
		return true;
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
			float step = Mathf.Min(remaining, MAX_STEP / ROLL_SPEED);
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
		ZIndex = lane * 50 + 35;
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
		var center = Position + new Vector2(40.0f, 50.0f);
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
	/// 爆炸：当前行 ±1 行、90 半径内所有僵尸吃 1800，播贴图 + 音效后消失
	/// </summary>
	public void _explode()
	{
		var center = Position + new Vector2(40.0f, 50.0f);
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
				zombie.take_damage(DamageKeys.create(EXPLOSION_DAMAGE, this, 0,
						DamageKeys.TYPE_EXPLOSION));
			}
		}
		_spawn_explosion_flash(center);
		_play_sound(EXPLOSION_SOUND);
		_finish();
	}

	public void _spawn_explosion_flash(Vector2 center)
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
		var texture = AssetRegistry.get_texture(EXPLOSION_TEXTURE);
		if (texture == null)
		{
			return;
		}
		var flash = new Sprite2D
		{
			Name = "BowlingExplosion",
			Texture = texture,
			Position = center,
			ZIndex = 1800,
			Scale = new Vector2(0.9f, 0.9f),
		};
		battlefield.AddChild(flash);
		var tween = flash.CreateTween();
		tween.SetParallel(true);
		tween.TweenProperty(flash, "scale", new Vector2(1.25f, 1.25f), 0.35);
		tween.TweenProperty(flash, "modulate:a", 0.0f, 0.35);
		tween.SetParallel(false);
		tween.TweenCallback(Callable.From(flash.QueueFree));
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
	/// 当前滚动速度（巨型坚果 ×2，原版 `aSpeed *= 2`）
	/// </summary>
	public float _roll_speed()
	{
		return ROLL_SPEED * (giant ? GIANT_SPEED_SCALE : 1.0f);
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
