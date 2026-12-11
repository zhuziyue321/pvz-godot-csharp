using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵王（冒险 5-10 的最终 boss，另加四场迷你 boss 复用同一套）：召唤 / 踩踏 / 蹦极 / 砸车 / 吐球。
///
/// 原版这些都写在 `Board` 上（`BossSpawnZombie` / `BossCanStompRow` / `KillAllPlantsNearMissile`…）；
/// 本地搬成一个服务节点，挂在 `BattleManager` 上（它是「谁在场上」的宿主），
/// 管理器只留 `spawn_final_boss() / get_boss()` 两行转发，文件里不再出现 boss 逻辑。
///
/// 组件侧只认 [method services] 给的 Callable 字典（`ZombieBossComponent.configure()`），
/// 不反向 import 本类。
///
/// 移植自 `src/battle/boss/boss_services.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BossServices : BattleMode
{
	/// <summary>
	/// 僵王出生点：原版 `mPosX = mPosY = 0`，活动框在 `Rect(700, 80, 90, 430)`
	/// </summary>
	public static readonly Vector2 POSITION = Vector2.Zero;

	/// <summary>
	/// 吐球起点（原版 `x = 455`，y 再往上抬 90 px）
	/// </summary>
	public const float BALL_X = 455.0f;

	public const float BALL_Y_OFFSET = -90.0f;

	/// <summary>
	/// 僵王本体血量：冒险 5-10 是 40000，挑战 / 迷你游戏（「僵尸博士的复仇」）是 60000
	/// （原版 `Zombie::ZombieInitialize()`：`mBodyHealth = mApp-&gt;IsAdventureMode() ? 40000 : 60000`）
	/// </summary>
	public const int ADVENTURE_BOSS_HEALTH = 40000;

	public const int CHALLENGE_BOSS_HEALTH = 60000;

	/// <summary>
	/// 开死亡演出那发爆炸（原版 `BossStartDeath()`：`AddTodParticle(700, 150, 400000, ...)`）
	/// </summary>
	public const string EXPLOSION_SOUND = "res://pak/sounds/bossexplosion.ogg";

	/// <summary>
	/// 同事还播僵尸喊叫（原版 `FOLEY_GARGANTUDEATH`）
	/// </summary>
	public const string DEATH_FOLEY = "res://pak/sounds/gargantudeath.ogg";

	/// <summary>
	/// 死亡动画里那 8 发小爆炸（原版 `PlayDeathAnim()` 的 `PARTICLE_BOSS_EXPLOSION`）
	/// </summary>
	public const string SMALL_EXPLOSION_SOUND = "res://pak/sounds/bossexplosion.ogg";

	/// <summary>
	/// 僵王投放的蹦极：起始高度 / 下落速度（原版 `mAltitude = mPosY - 30`、8 px/tick）
	/// </summary>
	public const float BUNGEE_START_HEIGHT = 30.0f;

	public const float BUNGEE_DROP_SPEED = 800.0f;

	private Zombie _boss = null;

	/// <summary>
	/// 场上那一颗火 / 冰球（原版只留一个 `mBossFireBallReanimID`，吐新球时先把旧的销毁）
	/// </summary>
	private BossBall _ball = null;

	/// <summary>
	/// 本关僵王的本体血量上限（原版 `IsAdventureMode() ? 40000 : 60000`）
	///
	/// 冒险 5-10 是 40000；迷你游戏「僵尸博士的复仇」这种非冒险的僵王关是 60000
	/// （`adventure_level` = 0 即非冒险，见 `BattleLevel.adventure_level`）。
	/// </summary>
	public static int boss_health_for(BattleLevel level)
	{
		return level != null && level.adventure_level > 0 ? ADVENTURE_BOSS_HEALTH : CHALLENGE_BOSS_HEALTH;
	}

	/// <summary>
	/// 登场：位置 / 层级 / 服务注入都在这里定
	/// </summary>
	public Zombie spawn()
	{
		if (level == null || !level.is_final_boss)
		{
			return null;
		}
		if (_boss != null && IsInstanceValid(_boss) && _boss.is_alive())
		{
			return _boss;
		}
		var zombie = ZombieRegistry.create_zombie(manager.registries, "pvz:boss");
		if (zombie == null)
		{
			Log.Error("僵王：建不出来（`pvz:boss` 缺失）");
			return null;
		}
		// 原版按游戏模式给血：冒险 40000、挑战 60000（`pvz:boss` 的数据表按冒险记 40000）
		zombie.override_body_health(boss_health_for(level));
		zombie.set_shadow_night(manager.is_night_stage());
		zombie.set_cell(0);
		zombie.Position = POSITION;
		zombie.ZIndex = ZombieBossComponent.TOP_Z_INDEX;
		if (zombie.boss == null)
		{
			Log.Error("僵王：没挂上行为组件");
			zombie.Free();
			return null;
		}
		zombie.boss.configure(services(), level.boss_zombie_pool);
		manager.attach_zombie(zombie);
		_boss = zombie;
		Log.Info($"僵王登场（血量 {zombie.get_health()}）");
		return zombie;
	}

	/// <summary>
	/// 场上的僵王（死掉 / 没出生为 null）
	/// </summary>
	public Zombie get_boss()
	{
		if (_boss != null && IsInstanceValid(_boss) && _boss.is_alive())
		{
			return _boss;
		}
		return null;
	}

	public int health()
	{
		var zombie = get_boss();
		return zombie != null ? zombie.get_health() : 0;
	}

	/// <summary>
	/// 血量上限（HUD 画比例用）
	/// </summary>
	public int max_health()
	{
		var zombie = get_boss();
		return zombie != null ? zombie.get_max_health() : 0;
	}

	/// <summary>
	/// 组件用的服务表（只给 Callable，组件不认识本类）
	/// </summary>
	public GodotDictionary services()
	{
		return new GodotDictionary
		{
			{ "is_adventure_mode", Callable.From(() => level != null && level.adventure_level > 0) },
			{ "has_plants", Callable.From((int a, int b, int c, int d) => has_plants(a, b, c, d)) },
			{ "squish_plants", Callable.From((int a, int b, int c, int d) => squish_plants(a, b, c, d)) },
			{ "spawn_zombie", Callable.From((StringName id, int lane, float x) => spawn_zombie(id, lane, x)) },
			{ "spawn_bungee", Callable.From((int col) => spawn_bungee(col)) },
			{ "spawn_ball", Callable.From((bool fire, int lane) => spawn_ball(fire, lane)) },
			{ "kill_all", Callable.From(burn_all_except_boss) },
			{ "kill_balls", Callable.From(destroy_balls) },
			{ "kill_fire_ball", Callable.From(destroy_fire_ball) },
			{ "boss_explosion", Callable.From(boss_explosion) },
			{ "boss_small_explosion", Callable.From(boss_small_explosion) },
			{ "boss_shake", Callable.From(boss_shake) },
			{ "boss_defeated", Callable.From(notify_defeated) },
		};
	}

	/// <summary>
	/// 僵王是不是正在砸车（原版 `ZombiePhase::PHASE_BOSS_DROP_RV`）
	///
	/// 5-10 的传送带在砸车那一拍把花盆权重顶到 500（原版 `Challenge::UpdateConveyorBelt()`），
	/// 让玩家先补一波盆再挨砸。
	/// </summary>
	public bool is_dropping_rv()
	{
		var zombie = get_boss();
		if (zombie == null || zombie.boss == null)
		{
			return false;
		}
		return zombie.boss.get_phase() == (int)ZombieBossComponent.Phase.RV;
	}

	/// <summary>
	/// 场上空花盆数（格子里只有花盆一株；5-10 传送带调权重用）
	/// </summary>
	public int count_empty_flower_pots()
	{
		var count = 0;
		foreach (var plant in manager.get_plants())
		{
			if (plant != null && IsInstanceValid(plant) && plant.is_alive()
				&& plant.id == "pvz:flower_pot"
				&& manager.get_plants_at(plant.lane, plant.col).Count == 1)
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 一段矩形范围内还有没有活植物（原版 `BossCanStompRow()` 的 `HasPlant`）
	/// </summary>
	public bool has_plants(int lane_from, int lane_to, int col_from, int col_to)
	{
		for (var lane = lane_from; lane <= lane_to; lane++)
		{
			for (var col = col_from; col <= col_to; col++)
			{
				foreach (var plant in manager.get_plants_at(lane, col))
				{
					if (IsInstanceValid(plant) && plant.is_alive())
					{
						return true;
					}
				}
			}
		}
		return false;
	}

	/// <summary>
	/// 踩踏 / 砸车：把矩形范围内的植物连带花盆一起压死
	/// </summary>
	public void squish_plants(int lane_from, int lane_to, int col_from, int col_to)
	{
		for (var lane = lane_from; lane <= lane_to; lane++)
		{
			for (var col = col_from; col <= col_to; col++)
			{
				foreach (var plant in manager.get_plants_at(lane, col))
				{
					if (IsInstanceValid(plant) && plant.is_alive())
					{
						plant.die();
					}
				}
			}
		}
	}

	/// <summary>
	/// 召唤：落点固定 `x`（原版 `mPosX = 600`），走召唤通道（不随机错开、计入存活表）
	/// </summary>
	public Zombie spawn_zombie(StringName zombie_id, int lane, float x)
	{
		return manager.spawn_summoned_zombie(zombie_id, lane, new Vector2(x, 0.0f));
	}

	/// <summary>
	/// 蹦极：三只分别吊到 `col` / `col+1` / `col+2`，每只在这一列里按原版权重挑格
	/// （原版 `BossBungeeSpawn()` → `PickBungeeZombieTarget(mTargetCol + i)`，行不固定）
	///
	/// 僵王投放的蹦极起始高度只有 30 px（原版 `mAltitude = mPosY - 30`，8 px/tick 落，约 4 tick），
	/// 不是波次蹦极从 600 px 吊下来的那套。
	/// </summary>
	public Zombie spawn_bungee(int col)
	{
		var cell = manager.pick_bungee_target(new GodotArray(), col);
		if (cell.X < 0)
		{
			cell = new Vector2I(col, manager.get_spawn_rng().RandiRange(0, Mathf.Max(manager.get_row_count() - 1, 0)));
		}
		var row = cell.Y;
		var zombie = ZombieRegistry.create_zombie(manager.registries, "pvz:bungee");
		if (zombie == null || zombie.bungee == null)
		{
			return null;
		}
		zombie.set_shadow_night(manager.is_night_stage());
		zombie.from_wave = 0;
		zombie.set_cell(row);
		zombie.bungee.target_cell = cell;
		zombie.bungee.start_height = BUNGEE_START_HEIGHT;
		zombie.bungee.dive_seconds = BUNGEE_START_HEIGHT / BUNGEE_DROP_SPEED;
		// 原版 `DrawBungeeTarget()` 在 `IsFinalBossLevel()` 时整段不画靶心
		zombie.bungee.hide_target = true;
		var x = 700.0f;
		var map = manager.get_map();
		var y = (float)row * 100.0f;
		if (map != null)
		{
			y = map.get_zombie_y(x, row);
		}
		zombie.Position = new Vector2(x, y);
		manager.attach_zombie(zombie);
		return zombie;
	}

	/// <summary>
	/// 吐球：火 / 冰各半由组件决定，这里只管建球、摆起点。
	/// 原版 `BossHeadSpit()` 先 `ReanimationDie()` 旧球，所以这里也先收掉上一颗
	/// </summary>
	public BossBall spawn_ball(bool fire, int lane)
	{
		if (lane < 0 || lane >= manager.get_row_count())
		{
			return null;
		}
		destroy_balls();
		var ball = new BossBall();
		ball.setup(fire, lane);
		ball.squish_service = Callable.From((int row, float x) => squish_plants_at_ball(row, x));
		var map = manager.get_map();
		ball.row_map = map;
		var y = (float)lane * 100.0f;
		if (map != null)
		{
			y = map.get_zombie_y(BALL_X, lane);
		}
		ball.Position = new Vector2(BALL_X, y + BALL_Y_OFFSET);
		manager.get_battlefield().AddChild(ball);
		_ball = ball;
		return ball;
	}

	/// <summary>
	/// 销毁场上那颗球（原版 `BossHeadSpit()` / `BossStartDeath()` / `BossDie()` 都做这一步）
	/// </summary>
	public void destroy_balls()
	{
		if (_ball != null && IsInstanceValid(_ball))
		{
			_ball.QueueFree();
		}
		_ball = null;
	}

	/// <summary>
	/// 销毁场上那颗火球（原版 `Zombie::BossDestroyFireball()`，只在受击 / 冰封 / 死亡时对**火球**做）
	///
	/// 冰球不在此列：原版 `BossDestroyFireball()` 先判 `mIsFireBall`，冰球会照常飞。
	/// 收场时球心周围炸 6 团火（`REANIM_JALAPENO_FIRE`，角度 `2πi/6 + π/2`、半径 60）。
	/// </summary>
	public void destroy_fire_ball()
	{
		if (_ball == null || !IsInstanceValid(_ball) || !_ball.is_fire)
		{
			return;
		}
		var parent = manager.get_battlefield();
		if (parent != null)
		{
			int z = _ball.ZIndex + 1;
			for (int i = 0; i < 6; i++)
			{
				float angle = Mathf.Tau * i / 6.0f + Mathf.Pi / 2.0f;
				var at = _ball.Position + new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * 60.0f;
				OneShotEffect.spawn_fire(parent, at, z, 0.5f, 1.0f);
			}
		}
		_ball.QueueFree();
		_ball = null;
	}

	/// <summary>
	/// 火 / 冰球压植物：球心与本行植物框中心横向差 ≤ `BossBall.SQUISH_HALF_WIDTH`
	///
	/// 顺带照原版 `UpdateBossFireball()` 压推车：同一行、`mPosX &gt; aPosX &amp;&amp; mPosX &lt; aPosX + 50`
	/// 的车直接 `SquishMower()`（屋顶买了清洁车才会有车，没车时这段是空转）。
	/// </summary>
	public void squish_plants_at_ball(int lane, float x)
	{
		foreach (var plant in manager.get_plants())
		{
			if (!IsInstanceValid(plant) || !plant.is_alive() || plant.lane != lane)
			{
				continue;
			}
			var rect = plant.get_collision_rect();
			if (Mathf.Abs(rect.GetCenter().X - x) <= BossBall.SQUISH_HALF_WIDTH
				&& x >= rect.Position.X - 20.0f && x <= rect.Position.X + rect.Size.X + 20.0f)
			{
				plant.die();
			}
		}
		var mower = manager.get_mower_for_lane(lane);
		if (mower != null && IsInstanceValid(mower)
			&& mower.Position.X > x && mower.Position.X < x + 50.0f)
		{
			mower.squish_by_ball();
		}
	}

	/// <summary>
	/// 开死亡演出时清场（原版 `BossStartDeath()` 烧掉除自己以外的所有僵尸）
	/// </summary>
	public void burn_all_except_boss()
	{
		// 复制一份再遍历：`die()` 会走 `_zombies` 的摘除回调，直接遍历会漏掉后面的
		foreach (var zombie in manager.get_zombies().Duplicate())
		{
			if (zombie == _boss || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			zombie.die(DeathMethods.ASH);
		}
	}

	/// <summary>
	/// 开死亡演出那一发（原版 `BossStartDeath()`）：爆炸粒子压在最上层，同时爆炸声 + 僵尸喊叫
	/// </summary>
	public void boss_explosion()
	{
		BossParticles.explode(manager.get_battlefield(), BossParticles.EXPLOSION_AT);
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(EXPLOSION_SOUND));
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(DEATH_FOLEY));
	}

	/// <summary>
	/// 死亡动画里的小爆炸（原版 `PlayDeathAnim()` 的僵王分支：8 个定时点各放一发，
	/// 位置随机撒在 `(600~750, 50~300)`，渲染层同样压顶）
	/// </summary>
	public void boss_small_explosion()
	{
		var battlefield = manager.get_battlefield();
		if (battlefield == null)
		{
			return;
		}
		var rng = manager.get_spawn_rng();
		var at = new Vector2(rng.RandfRange(600.0f, 750.0f), rng.RandfRange(50.0f, 300.0f));
		BossParticles.explode(battlefield, at);
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(SMALL_EXPLOSION_SOUND));
	}

	/// <summary>
	/// 原版 `Board::ShakeBoard(1, n)`：落地 / 砸车 / 死亡收尾的抖屏
	/// </summary>
	public void boss_shake()
	{
		Node source = _boss != null && IsInstanceValid(_boss) ? _boss : null;
		if (source == null)
		{
			source = manager.get_battlefield();
		}
		if (source == null || !source.IsInsideTree())
		{
			return;
		}
		var camera = source.GetViewport().GetCamera2D() as BattleCamera;
		if (camera != null)
		{
			camera.shake(new Vector2(2.0f, -3.0f), 0.2f);
		}
	}

	/// <summary>
	/// 头收回完毕：本关判胜（胜负不再看波次）
	/// </summary>
	public void notify_defeated()
	{
		finish_flow();
	}
}
