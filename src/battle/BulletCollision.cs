using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 子弹 × 僵尸的碰撞层：照原版 `Projectile::CheckForCollision()` / `FindCollisionTarget()`。
///
/// 为什么单独一层：子弹自己只管飞（`Bullet.advance()`），不该在子弹里扫全场景（红线 6 的
/// 「宿主只转发」口径）。本节点挂在战斗场景下，每帧做两件事：
///   1. **回收**：飞出棋盘的子弹 `die()`（原版 `mPosX &gt; WIDE_BOARD_WIDTH` 或右沿出屏）；
///   2. **命中**：取 `Bullet.get_collision_rect()` 与同行僵尸的 `Zombie.get_zombie_rect()`
///      做重叠判定（原版 `GetRectOverlap(...) &gt; 0`），命中就挑最靠前（x 最小）的那只调 `hit()`。
///
/// 只打同行：原版按 `mRow == theZombie-&gt;mRow` 过滤；这里用子弹出膛时写下的 `lane`
/// （`Bullet.set_cell()`），所以子弹必须带格子坐标 —— 植物组件开火时都会补上。
///
/// 僵尸侧的特殊弹道（投手 / 杨桃）也用同一套矩形：它们的碰撞框在 `BulletDef.motion`
/// 上分开算（见 `Bullet.get_collision_rect()`），不需要在关卡里另写一份。
///
/// 移植自 `src/battle/bullet_collision.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BulletCollision : Node
{
	/// <summary>
	/// 原版 `BOARD_WIDTH`（与 `BattleMap.BOARD_SIZE.x` 同值）
	/// </summary>
	public const float BOARD_WIDTH = 800.0f;

	/// <summary>
	/// 子弹默认框宽（原版 `mWidth` = 40）
	/// </summary>
	public const float BULLET_WIDTH = 40.0f;

	/// <summary>
	/// 打植物要求的最小横轴重叠量（原版 `FindCollisionTargetPlant()`：`GetRectOverlap(...) &gt; 8`）
	///
	/// 豌豆框 55 宽、植物框 60 宽，擦边 1~8 px 原版算「没打中」——别把阈值放宽成 0。
	/// </summary>
	public const float PLANT_OVERLAP_MIN = 8.0f;

	/// <summary>
	/// 僵尸豌豆（唯一「平飞 + 打植物」的弹种：`hits_plants` 且不是投手抛物线）
	/// </summary>
	public static readonly StringName ZOMBIE_PEA_ID = "pvz:zombie_pea";

	/// <summary>
	/// 这一场的管理器（取子弹 / 僵尸清单与战场层）
	/// </summary>
	private BattleManager _manager = null;

	/// <summary>
	/// 每帧复用的僵尸表：`get_zombies()` 每次都复制一份，挨帧调就是纯分配
	/// </summary>
	private readonly List<Zombie> _zombie_buffer = new();

	/// <summary>
	/// 每帧复用的植物表（只有打植物的子弹才填，见 `_resolve_plants()`）
	/// </summary>
	private readonly List<Plant> _plant_buffer = new();

	/// <summary>
	/// 由战斗场景在管理器就绪后调用
	/// </summary>
	public void setup(BattleManager manager)
	{
		_manager = manager;
		SetProcess(manager != null);
	}

	public override void _Process(double _delta)
	{
		if (_manager == null)
		{
			return;
		}
		var field = _manager.get_battlefield();
		if (field == null || !IsInstanceValid(field))
		{
			return;
		}
		var zombies = _zombie_buffer;
		_manager.collect_zombies(zombies);
		if (zombies.Count == 0)
		{
			// 场上没僵尸也要回收飞出棋盘的子弹（打植物的子弹仍要判植物）
			foreach (Node child in field.GetChildren())
			{
				if (!IsInstanceValid(child))
				{
					continue;
				}
				var bullet = child as Bullet;
				if (bullet == null || !bullet.is_alive() || bullet.puppet)
				{
					continue;
				}
				_cull(bullet);
				if (bullet.is_alive())
				{
					_resolve_any(bullet, zombies);
				}
			}
			return;
		}
		foreach (Node child in field.GetChildren())
		{
			if (!IsInstanceValid(child))
			{
				continue;
			}
			var bullet = child as Bullet;
			if (bullet == null || bullet.puppet)
			{
				continue;
			}
			if (!bullet.is_alive())
			{
				continue;
			}
			_cull(bullet);
			if (!bullet.is_alive())
			{
				continue;
			}
			_resolve_any(bullet, zombies);
		}
	}

	#region 内部

	/// <summary>
	/// 出屏回收
	/// </summary>
	public void _cull(Bullet bullet)
	{
		if (bullet.definition == null || !bullet.is_alive())
		{
			return;
		}
		// 原版 `CheckForCollision()` 的出屏回收带 `&& !aTargetZombie`：追踪弹目标还在就不收，
		// 免得猫尾草尖刺从右沿绕回时被提前判死
		if (bullet.get_motion() == BulletDef.MOTION_HOMING && bullet.has_homing_target())
		{
			return;
		}
		// 僵尸豌豆往左飞，右沿出屏不代表它没用了（原版把它排除在这条规则外）
		if (!bullet.definition.hits_plants() && bullet.Position.X > BOARD_WIDTH)
		{
			bullet.die();
			return;
		}
		if (bullet.Position.X + BULLET_WIDTH < 0.0f)
		{
			bullet.die();
		}
	}

	/// <summary>
	/// 命中判定：同行（僵王不限行）+ 敌对 + 矩形重叠 &gt; 0 → 打最靠前的那只
	///
	/// 公开重载只留给外部调用（签名按 C0 契约保留）；每帧热路径走 `_resolve_any()`，
	/// 传的是 `_zombie_buffer`（托管表，不复制、不分配）。
	/// </summary>
	public void _resolve(Bullet bullet, Godot.Collections.Array<Zombie> zombies)
	{
		_resolve_any(bullet, zombies);
	}

	private void _resolve_any(Bullet bullet, IList<Zombie> zombies)
	{
		if (bullet.definition == null)
		{
			return;
		}
		if (bullet.definition.hits_plants())
		{
			_resolve_plants_any(bullet);
			return;
		}
		if (bullet.get_motion() == BulletDef.MOTION_HOMING)
		{
			_resolve_homing(bullet);
			return;
		}
		var rect = bullet.get_collision_rect();
		Zombie best = null;
		var best_x = 0.0f;
		/* 下标循环：`IList<T>` 的 foreach 会装箱枚举器，这颗子弹每帧都跑，别在这里分配 */
		for (int index = 0; index < zombies.Count; index++)
		{
			var zombie = zombies[index];
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			// 原版 `aZombie->mZombieType == ZOMBIE_BOSS || aZombie->mRow == mRow`
			if (bullet.lane >= 0 && zombie.lane != bullet.lane && !zombie.is_boss())
			{
				continue;
			}
			if (!bullet.can_hit(zombie))
			{
				continue;
			}
			/* 同一只僵尸这一帧最多取一次矩形：原版一次判定只用一次，别为三种判重算三遍 */
			Rect2 zombie_rect = zombie.get_zombie_rect();
			if (_rect_overlap(rect, zombie_rect) <= 0.0f)
			{
				continue;
			}
			// 投手弹是「落在僵尸头上」：原版只卡 `mPosZ` 高度，本项目坐标里直接连 y 一起判，
			// 免得弧线在屋顶斜面上空按 X 擦到前面的僵尸
			if (bullet.is_lob_aimed() && !rect.Intersects(zombie_rect))
			{
				continue;
			}
			var zombie_x = zombie_rect.Position.X;
			if (best == null || zombie_x < best_x)
			{
				best = zombie;
				best_x = zombie_x;
			}
		}
		if (best != null)
		{
			bullet.hit(best);
			return;
		}
		/* 僵尸没挡住的子弹才轮到「格子里的靶子」这类额外目标（见 `IBulletTarget`） */
		_resolve_extra_targets(bullet, rect);
	}

	/// <summary>
	/// 追踪弹（猫尾草尖刺）：原版 `CheckForCollision()` 的 `MOTION_HOMING` 支**只结算锁定的那只**——
	/// 横轴重叠 ≥ 0，且弹体左上角 y 落在僵尸框内（`mPosY &gt; rect.mY &amp;&amp; mPosY &lt; rect.mY+height`）；
	/// 不扫同行其它僵尸，也不吃植物 / 额外目标。
	/// </summary>
	public void _resolve_homing(Bullet bullet)
	{
		Entity target = bullet.get_homing_target();
		if (target == null || !IsInstanceValid(target) || !target.is_alive())
		{
			return;
		}
		if (!bullet.can_hit(target) || target is not Zombie zombie)
		{
			return;
		}
		Rect2 zombie_rect = zombie.get_zombie_rect();
		if (_rect_overlap(bullet.get_collision_rect(), zombie_rect) < 0.0f)
		{
			return;
		}
		if (bullet.Position.Y <= zombie_rect.Position.Y
				|| bullet.Position.Y >= zombie_rect.Position.Y + zombie_rect.Size.Y)
		{
			return;
		}
		bullet.hit(target);
	}

	/// <summary>
	/// 额外目标（对战模式的靶子僵尸）：僵尸判定没命中后才扫 `IBulletTarget.GROUP`。
	///
	/// 组为空直接返回（普通关卡每帧几百发子弹也不碰这层）；同行 + 敌对 + 矩形重叠，
	/// 命中里最靠前（x 最小）的那个 —— 与原版 `FindCollisionGridItem()` 取最靠前的口径一致。
	/// </summary>
	public void _resolve_extra_targets(Bullet bullet, Rect2 rect)
	{
		var tree = GetTree();
		if (tree == null || tree.GetNodeCountInGroup(IBulletTarget.GROUP) == 0)
		{
			return;
		}
		Entity best = null;
		var best_x = 0.0f;
		foreach (Node node in tree.GetNodesInGroup(IBulletTarget.GROUP))
		{
			if (node is not Entity target || node is not IBulletTarget hittable)
			{
				continue;
			}
			if (!IsInstanceValid(target) || !target.is_alive())
			{
				continue;
			}
			if (bullet.lane >= 0 && target.lane != bullet.lane)
			{
				continue;
			}
			if (!bullet.can_hit(target))
			{
				continue;
			}
			var target_rect = hittable.get_bullet_rect();
			if (_rect_overlap(rect, target_rect) <= 0.0f)
			{
				continue;
			}
			if (best == null || target_rect.Position.X < best_x)
			{
				best = target;
				best_x = target_rect.Position.X;
			}
		}
		if (best != null)
		{
			bullet.hit(best);
		}
	}

	/// <summary>
	/// 打植物的子弹（僵尸豌豆 / 投石车篮球）：同行 + 敌对 + 矩形重叠 → 打最靠右（最靠前）的那一株
	///
	/// 抛物线按 2D 框判（`is_lob_aimed()` 的子弹只在下落段可打），所以从植物头顶掠过不会误伤。
	///
	/// 僵尸豌豆比篮球多三条原版规则（`FindCollisionTargetPlant()` 里 `PROJECTILE_ZOMBIE_PEA` 那几支）：
	///   · **矮植物整格跳过**（小喷菇 / 莲叶 / 花盆 / 地刺…见 `Plant.is_low_profile()`）：
	///     豌豆从僵尸头的离地高度平飞，够不到这一层；花盆 / 莲叶上压着植物时打上面那株；
	///   · 命中判定取「这一格最上层」`GetTopPlantAt(TOPPLANT_EATING_ORDER)`：
	///     本作一格一栈（`stack_level` 越大越靠上，南瓜头永远压在最上面），所以取同格 `stack_level` 最大的；
	///   · 最上层仍是矮植物 → 这一格整个没有靶子，继续往左找（原版 `continue`）。
	/// </summary>
	public void _resolve_plants(Bullet bullet)
	{
		_resolve_plants_any(bullet);
	}

	/// <summary>
	/// 打植物判定本体：用 `_plant_buffer`（每帧复用，只在真要判植物时填一次）
	/// </summary>
	private void _resolve_plants_any(Bullet bullet)
	{
		_manager.collect_plants(_plant_buffer);
		var plants = _plant_buffer;
		if (plants.Count == 0)
		{
			return;
		}
		var rect = bullet.get_collision_rect();
		bool zombie_pea = bullet.definition.id == ZOMBIE_PEA_ID;
		Plant best = null;
		for (int index = 0; index < plants.Count; index++)
		{
			var plant = plants[index];
			if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
			{
				continue;
			}
			if (bullet.lane >= 0 && plant.lane != bullet.lane)
			{
				continue;
			}
			if (!bullet.can_hit(plant))
			{
				continue;
			}
			if (zombie_pea && plant.is_low_profile())
			{
				continue;
			}
			var plant_rect = plant.get_collision_rect();
			if (bullet.is_lob_aimed())
			{
				if (!rect.Intersects(plant_rect))
				{
					continue;
				}
			}
			else if (_rect_overlap(rect, plant_rect) <= PLANT_OVERLAP_MIN)
			{
				continue;
			}
			// 同一格叠种（花盆 / 莲叶在下）只打最上面那株；不同格取最靠右（最靠前）的一列
			Plant target = zombie_pea ? _top_plant_at(plants, plant.lane, plant.col) : plant;
			if (target == null || !target.is_alive() || !bullet.can_hit(target))
			{
				continue;
			}
			if (zombie_pea && target.is_low_profile())
			{
				continue;
			}
			if (best == null || target.col > best.col
				|| (target.col == best.col && target.stack_level > best.stack_level))
			{
				best = target;
			}
		}
		if (best != null)
		{
			bullet.hit(best);
		}
	}

	/// <summary>
	/// 这一格最上层的植物（原版 `Board::GetTopPlantAt(col, row, TOPPLANT_EATING_ORDER)`：南瓜壳 → 上面的植物 → 底座）
	///
	/// 本作一格一栈、`stack_level` 按「种下的先后」递增，且南瓜头只能套在已有植物上 / 套不上第二层，
	/// 所以 `stack_level` 最大的那株就是原版「吃的那一株」。
	/// </summary>
	public static Plant _top_plant_at(IList<Plant> plants, int lane, int col)
	{
		Plant top = null;
		for (int index = 0; index < plants.Count; index++)
		{
			var plant = plants[index];
			if (plant == null || !IsInstanceValid(plant) || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane != lane || plant.col != col)
			{
				continue;
			}
			if (top == null || plant.stack_level > top.stack_level)
			{
				top = plant;
			}
		}
		return top;
	}

	/// <summary>
	/// 矩形重叠量（原版 `Board::GetRectOverlap()`：只算横轴，可为负，Y 不参与）
	/// </summary>
	public static float _rect_overlap(Rect2 a, Rect2 b)
	{
		// 与 Bullet.rect_overlap_x 同一公式，复用子弹侧那份
		return Bullet.rect_overlap_x(a, b);
	}

	#endregion
}
