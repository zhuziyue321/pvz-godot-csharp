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
	/// 登场：位置 / 层级 / 服务注入都在这里定
	/// </summary>
	public Zombie spawn()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:33");
	}

	/// <summary>
	/// 场上的僵王（死掉 / 没出生为 null）
	/// </summary>
	public Zombie get_boss()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:58");
	}

	public int health()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:64");
	}

	/// <summary>
	/// 血量上限（HUD 画比例用）
	/// </summary>
	public int max_health()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:70");
	}

	/// <summary>
	/// 组件用的服务表（只给 Callable，组件不认识本类）
	/// </summary>
	public GodotDictionary services()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:76");
	}

	/// <summary>
	/// 僵王是不是正在砸车（原版 `ZombiePhase::PHASE_BOSS_DROP_RV`）
	///
	/// 5-10 的传送带在砸车那一拍把花盆权重顶到 500（原版 `Challenge::UpdateConveyorBelt()`），
	/// 让玩家先补一波盆再挨砸。
	/// </summary>
	public bool is_dropping_rv()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:96");
	}

	/// <summary>
	/// 场上空花盆数（格子里只有花盆一株；5-10 传送带调权重用）
	/// </summary>
	public int count_empty_flower_pots()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:104");
	}

	/// <summary>
	/// 一段矩形范围内还有没有活植物（原版 `BossCanStompRow()` 的 `HasPlant`）
	/// </summary>
	public bool has_plants(int lane_from, int lane_to, int col_from, int col_to)
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:115");
	}

	/// <summary>
	/// 踩踏 / 砸车：把矩形范围内的植物连带花盆一起压死
	/// </summary>
	public void squish_plants(int lane_from, int lane_to, int col_from, int col_to)
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:125");
	}

	/// <summary>
	/// 召唤：落点固定 `x`（原版 `mPosX = 600`），走召唤通道（不随机错开、计入存活表）
	/// </summary>
	public Zombie spawn_zombie(StringName zombie_id, int lane, float x)
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:134");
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
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:143");
	}

	/// <summary>
	/// 吐球：火 / 冰各半由组件决定，这里只管建球、摆起点。
	/// 原版 `BossHeadSpit()` 先 `ReanimationDie()` 旧球，所以这里也先收掉上一颗
	/// </summary>
	public BossBall spawn_ball(bool fire, int lane)
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:169");
	}

	/// <summary>
	/// 销毁场上那颗球（原版 `BossHeadSpit()` / `BossStartDeath()` / `BossDie()` 都做这一步）
	/// </summary>
	public void destroy_balls()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:188");
	}

	/// <summary>
	/// 火 / 冰球压植物：球心与本行植物框中心横向差 ≤ `BossBall.SQUISH_HALF_WIDTH`
	///
	/// 顺带照原版 `UpdateBossFireball()` 压推车：同一行、`mPosX &gt; aPosX &amp;&amp; mPosX &lt; aPosX + 50`
	/// 的车直接 `SquishMower()`（屋顶买了清洁车才会有车，没车时这段是空转）。
	/// </summary>
	public void squish_plants_at_ball(int lane, float x)
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:198");
	}

	/// <summary>
	/// 开死亡演出时清场（原版 `BossStartDeath()` 烧掉除自己以外的所有僵尸）
	/// </summary>
	public void burn_all_except_boss()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:213");
	}

	/// <summary>
	/// 开死亡演出那一发（原版 `BossStartDeath()`）：爆炸粒子压在最上层，同时爆炸声 + 僵尸喊叫
	/// </summary>
	public void boss_explosion()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:222");
	}

	/// <summary>
	/// 死亡动画里的小爆炸（原版 `PlayDeathAnim()` 的僵王分支：8 个定时点各放一发，
	/// 位置随机撒在 `(600~750, 50~300)`，渲染层同样压顶）
	/// </summary>
	public void boss_small_explosion()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:230");
	}

	/// <summary>
	/// 原版 `Board::ShakeBoard(1, n)`：落地 / 砸车 / 死亡收尾的抖屏
	/// </summary>
	public void boss_shake()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:241");
	}

	/// <summary>
	/// 头收回完毕：本关判胜（胜负不再看波次）
	/// </summary>
	public void notify_defeated()
	{
		throw new NotImplementedException("TODO 移植 src/battle/boss/boss_services.gd:253");
	}
}
