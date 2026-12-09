using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 迷你游戏「斗转星移」（原版 `GAMEMODE_CHALLENGE_PORTAL_COMBAT`，挑战表第 11 号）的传送门模式。
///
/// 规则全部照 `../stabledecompile-master/Lawn/Challenge.cpp` 的传送门分支：
///   · 开局四扇门：方门 `(2,0)↔(9,1)`、圆门 `(9,3)↔(2,4)`（`PortalStart()`）；
///   · 僵尸 / 直线子弹 / 已触发的小推车走过门就「瞬移」到配对门的另一侧（`UpdatePortal()`）；
///   · 每 90 秒第一次、之后每 60 秒随机挪一扇门，挪之前 5 秒提示「传送门重置中……」（`UpdatePortalCombat()`）；
///   · 出怪行权重：本行有门 1.0、没门 0.2；门离小推车不足 5 格 0.01（`PortalCombatRowSpawnWeight()`）；
///   · 豌豆射手 / 双发射手 / 仙人掌可以隔着门打别的行（`CanTargetZombieWithPortals()`）。
///
/// 坐标沿用原版：门判定中心 `col * 80 + 25`，不含 `LAWN_XMIN`（门压在格子左边界）。
/// 换行时纵向位移读地图实际行高（本关前院 5 行 = 100，与原版一致；将来给泳池借用时也不会偏 15 px）。
/// </summary>
public partial class PortalCombat : Node
{
	/// <summary>
	/// 场上唯一一份；植物组件 / 出怪器按组找它
	/// </summary>
	public const string GROUP = "pvz:portal_combat";

	public const float TICKS_PER_SECOND = 100.0f;

	public const float COL_WIDTH = 80.0f;

	public const float BOARD_WIDTH = 800.0f;

	/// <summary>
	/// 开局到第一次挪门的 tick（原版 `mChallengeStateCounter = 9000`）
	/// </summary>
	public const int FIRST_RELOCATE_TICKS = 9000;

	/// <summary>
	/// 之后每次挪门的间隔（原版 `mChallengeStateCounter = 6000`）
	/// </summary>
	public const int RELOCATE_INTERVAL_TICKS = 6000;

	/// <summary>
	/// 提前多少 tick 提示（原版 `mChallengeStateCounter == 500`）
	/// </summary>
	public const int ADVICE_LEAD_TICKS = 500;

	/// <summary>
	/// 原版 `[ADVICE_PORTAL_RELOCATING]`
	/// </summary>
	public const string RELOCATE_ADVICE = "传送门重置中……";

	/// <summary>
	/// 会「隔着门瞄准」的植物（原版 `FindTargetZombie()` 的 `needPortalCheck`）
	/// </summary>
	public static readonly StringName[] PORTAL_TARGET_PLANTS =
	{
		"pvz:peashooter",
		"pvz:repeater",
		"pvz:cactus",
	};

	private BattleManager _manager = null;

	private BattleScreen _screen = null;

	private Godot.Collections.Array<Portal> _portals = new Godot.Collections.Array<Portal>();

	private float _counter = FIRST_RELOCATE_TICKS;

	private bool _relocate_advice_shown = false;

	private readonly RandomNumberGenerator _rng = new RandomNumberGenerator();

	public BattleManager get_manager()
	{
		return _manager;
	}

	public Godot.Collections.Array<Portal> get_portals()
	{
		return _portals;
	}

	/// <summary>
	/// 建模式：四扇门立刻摆出来（原版 `PortalStart()` 在 `Challenge::InitLevel()` 里就跑）
	/// </summary>
	public bool setup(BattleManager manager, BattleScreen screen)
	{
		if (manager == null || manager.get_map() == null)
		{
			Log.Error("传送门：没有地图，模式不启动");
			return false;
		}
		if (manager.get_row_count() < 5)
		{
			Log.Error("传送门：本关不足 5 行，模式不启动");
			return false;
		}
		_manager = manager;
		_screen = screen;
		_rng.Randomize();
		AddToGroup(GROUP);
		_counter = FIRST_RELOCATE_TICKS;
		_spawn_portal(2, 0, true);
		_spawn_portal(9, 1, true);
		_spawn_portal(9, 3, false);
		_spawn_portal(2, 4, false);
		Log.Info($"传送门：就绪（{_portals.Count} 扇 / 首次挪门 {FIRST_RELOCATE_TICKS / 100} 秒后）");
		SetProcess(true);
		return true;
	}

	public override void _Process(double delta)
	{
		if (_manager == null || !IsInstanceValid(_manager))
		{
			return;
		}
		var bullets = _collect_bullets();
		var mowers = _collect_mowers();
		foreach (var portal in _portals)
		{
			if (portal != null && IsInstanceValid(portal) && portal.is_open())
			{
				_update_portal(portal, bullets, mowers);
			}
		}
		if (_screen != null && IsInstanceValid(_screen) && _screen.is_battle_over())
		{
			_clear_advice();
			return;
		}
		float ticks = (float)delta * TICKS_PER_SECOND;
		float before = _counter;
		_counter -= ticks;
		// 原版是「正好等于 500 那一拍」提示：这里按跨过 500 处理，掉帧也不会漏
		if (!_relocate_advice_shown && before > ADVICE_LEAD_TICKS && _counter <= ADVICE_LEAD_TICKS)
		{
			_relocate_advice_shown = true;
			if (_screen != null && IsInstanceValid(_screen))
			{
				_screen.show_tutorial_hint_fast(RELOCATE_ADVICE);
			}
		}
		if (_counter <= 0.0f)
		{
			_clear_advice();
			_counter = RELOCATE_INTERVAL_TICKS;
			_move_a_portal();
		}
	}

	private void _clear_advice()
	{
		if (!_relocate_advice_shown)
		{
			return;
		}
		_relocate_advice_shown = false;
		if (_screen != null && IsInstanceValid(_screen))
		{
			_screen.show_tutorial_hint_fast("");
		}
	}

	#region 传送判定

	/// <summary>
	/// 原版 `UpdatePortal()`：僵尸 → 直线子弹 → 已触发小推车
	/// </summary>
	private void _update_portal(Portal portal, List<Bullet> bullets, List<LawnMower> mowers)
	{
		var other = _other_portal(portal);
		if (other == null)
		{
			return;
		}
		foreach (var zombie in _manager.get_zombies())
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive() || zombie.lane != portal.lane)
			{
				continue;
			}
			if (zombie.last_portal_col == portal.col)
			{
				continue;
			}
			Rect2 rect = zombie.get_zombie_rect();
			float center = rect.Position.X + rect.Size.X * 0.5f;
			if (Mathf.Abs(center - (portal.col * COL_WIDTH + 25.0f)) > 45.0f)
			{
				continue;
			}
			float diff = center - zombie.Position.X;
			// 原版 `if (aZombie->IsWalkingBackwards()) aDiffX -= 60;`：掉头走的僵尸受击框是镜像的
			if (zombie.is_walking_backwards())
			{
				diff -= 60.0f;
			}
			float new_x = other.col * COL_WIDTH - diff;
			zombie.set_cell(other.lane);
			var map = _manager.get_map();
			zombie.Position = new Vector2(new_x, map != null ? map.get_zombie_y(new_x, other.lane) : zombie.Position.Y);
			zombie.last_portal_col = other.col;
		}
		foreach (var bullet in bullets)
		{
			if (bullet.lane != portal.lane || bullet.last_portal_col == portal.col)
			{
				continue;
			}
			Rect2 rect = bullet.get_collision_rect();
			float center = rect.Position.X + rect.Size.X * 0.5f;
			if (Mathf.Abs(center - (portal.col * COL_WIDTH + 55.0f)) > 40.0f)
			{
				continue;
			}
			float new_x = other.col * COL_WIDTH + 60.0f - (center - bullet.Position.X);
			float dy = _row_height_delta(other.lane, bullet.lane);
			bullet.set_cell(other.lane);
			bullet.Position = new Vector2(new_x, bullet.Position.Y + dy);
			if (!float.IsNaN(bullet.shadow_y))
			{
				bullet.shadow_y += dy;
			}
			bullet.last_portal_col = other.col;
		}
		foreach (var mower in mowers)
		{
			if (mower.state != LawnMower.State.TRIGGERED || mower.lane != portal.lane || mower.last_portal_col == portal.col)
			{
				continue;
			}
			// 原版用 `mPosX + 45` 当车心，门槛比僵尸窄（20 px）
			if (Mathf.Abs(mower.Position.X + 45.0f - (portal.col * COL_WIDTH + 25.0f)) > 20.0f)
			{
				continue;
			}
			mower.Position = new Vector2(other.col * COL_WIDTH + 25.0f, mower.Position.Y);
			mower.lane = other.lane;
			mower.last_portal_col = other.col;
			mower._align_to_row();
		}
	}

	private float _row_height_delta(int lane, int from_lane)
	{
		var map = _manager.get_map();
		if (map == null)
		{
			return (lane - from_lane) * 100.0f;
		}
		return map.grid_to_pixel(0, lane).Y - map.grid_to_pixel(0, from_lane).Y;
	}

	private List<Bullet> _collect_bullets()
	{
		var bullets = new List<Bullet>();
		var field = _manager.get_battlefield();
		if (field == null)
		{
			return bullets;
		}
		foreach (Node child in field.GetChildren())
		{
			if (child is Bullet bullet && IsInstanceValid(bullet) && bullet.is_alive()
					&& bullet.definition != null && bullet.definition.motion == BulletDef.MOTION_STRAIGHT)
			{
				bullets.Add(bullet);
			}
		}
		return bullets;
	}

	private List<LawnMower> _collect_mowers()
	{
		var mowers = new List<LawnMower>();
		var field = _manager.get_battlefield();
		if (field == null)
		{
			return mowers;
		}
		foreach (Node child in field.GetChildren())
		{
			if (child is LawnMower mower && IsInstanceValid(mower))
			{
				mowers.Add(mower);
			}
		}
		return mowers;
	}

	#endregion

	#region 门的查询 / 摆放

	/// <summary>
	/// 配对门：同一种门（圆 / 方）。优先取还开着的，避免挪门瞬间把实体送进正在消散的门
	/// </summary>
	public Portal _other_portal(Portal portal)
	{
		Portal fallback = null;
		foreach (var candidate in _portals)
		{
			if (candidate == null || !IsInstanceValid(candidate) || candidate == portal || candidate.square != portal.square)
			{
				continue;
			}
			if (candidate.is_open())
			{
				return candidate;
			}
			fallback ??= candidate;
		}
		return fallback;
	}

	/// <summary>
	/// 原版 `GetPortalAt()`：这一格有没有还开着的门
	/// </summary>
	public Portal get_portal_at(int col, int lane)
	{
		foreach (var portal in _portals)
		{
			if (portal != null && IsInstanceValid(portal) && portal.is_open()
					&& portal.col == col && portal.lane == lane)
			{
				return portal;
			}
		}
		return null;
	}

	/// <summary>
	/// 原版 `GetPortalToLeft()`：同一行、列号更小里最靠右的一扇
	/// </summary>
	public Portal get_portal_to_left(int col, int lane)
	{
		Portal best = null;
		foreach (var portal in _portals)
		{
			if (portal == null || !IsInstanceValid(portal) || !portal.is_open()
					|| portal.lane != lane || portal.col >= col)
			{
				continue;
			}
			if (best == null || portal.col > best.col)
			{
				best = portal;
			}
		}
		return best;
	}

	/// <summary>
	/// 原版 `GetPortalToRight()`：同一行、列号更大里最靠左的一扇
	/// </summary>
	public Portal get_portal_to_right(int col, int lane)
	{
		Portal best = null;
		foreach (var portal in _portals)
		{
			if (portal == null || !IsInstanceValid(portal) || !portal.is_open()
					|| portal.lane != lane || portal.col <= col)
			{
				continue;
			}
			if (best == null || portal.col < best.col)
			{
				best = portal;
			}
		}
		return best;
	}

	private Portal _spawn_portal(int col, int lane, bool square)
	{
		var map = _manager.get_map();
		var portal = new Portal
		{
			Name = string.Format("Portal_{0}_{1}", lane, col),
		};
		_manager.get_battlefield().AddChild(portal);
		if (!portal.setup(lane, col, square, map.grid_to_pixel(0, lane).Y))
		{
			portal.QueueFree();
			return null;
		}
		_portals.Add(portal);
		return portal;
	}

	/// <summary>
	/// 原版 `MoveAPortal()`：随机挑一扇还开着的门，拆掉它，在符合条件的空格重新开一扇同款
	/// </summary>
	private void _move_a_portal()
	{
		_portals = _prune_portals(_portals);
		var open = new List<Portal>();
		foreach (var portal in _portals)
		{
			if (portal.is_open())
			{
				open.Add(portal);
			}
		}
		if (open.Count == 0)
		{
			Log.Warn("传送门：挪门时场上一扇开着的门都没有");
			return;
		}
		var picked = open[_rng.RandiRange(0, open.Count - 1)];
		var other = _other_portal(picked);
		if (other == null)
		{
			Log.Warn("传送门：挪门时找不到配对门");
			return;
		}
		var cells = new List<Vector2I>();
		for (int col = 2; col < 10; col++)
		{
			for (int lane = 0; lane < 5; lane++)
			{
				// 原版同时排除配对门的列与行（两轴都不许重合）
				if (get_portal_at(col, lane) == null && other.col != col && other.lane != lane)
				{
					cells.Add(new Vector2I(col, lane));
				}
			}
		}
		if (cells.Count == 0)
		{
			Log.Warn("传送门：挪门时没有可用的空格");
			return;
		}
		var cell = cells[_rng.RandiRange(0, cells.Count - 1)];
		var fresh = _spawn_portal(cell.X, cell.Y, picked.square);
		if (fresh == null)
		{
			return;
		}
		picked.close();
		Log.Info($"传送门：({picked.lane},{picked.col}) 挪到 ({cell.Y},{cell.X})");
	}

	private static Godot.Collections.Array<Portal> _prune_portals(Godot.Collections.Array<Portal> source)
	{
		var kept = new Godot.Collections.Array<Portal>();
		foreach (var portal in source)
		{
			if (portal != null && IsInstanceValid(portal))
			{
				kept.Add(portal);
			}
		}
		return kept;
	}

	#endregion

	#region 出怪行权重 / 隔门瞄准

	/// <summary>
	/// 原版 `PortalCombatRowSpawnWeight()`
	/// </summary>
	public float row_spawn_weight(int lane)
	{
		if (get_portal_distance_to_mower(lane) < 5)
		{
			return 0.01f;
		}
		foreach (var portal in _portals)
		{
			if (portal != null && IsInstanceValid(portal) && portal.is_open() && portal.lane == lane)
			{
				return 1.0f;
			}
		}
		return 0.2f;
	}

	/// <summary>
	/// 原版 `GetPortalDistanceToMower()`：从棋盘右沿往里走，穿门，数到小推车还有几格
	/// </summary>
	public int get_portal_distance_to_mower(int lane)
	{
		int col = 10;
		int row = lane;
		int distance = 0;
		while (distance < 40)
		{
			var portal = get_portal_to_left(col, row);
			if (portal == null)
			{
				distance += col;
				break;
			}
			var other = _other_portal(portal);
			if (other == null)
			{
				distance += col;
				break;
			}
			distance += col - portal.col;
			col = other.col;
			row = other.lane;
		}
		return distance;
	}

	/// <summary>
	/// 这一株要不要走「隔门瞄准」（原版只在传送门关里给豌豆 / 双发 / 仙人掌开）
	/// </summary>
	public static bool needs_portal_check(Plant plant)
	{
		if (plant == null || plant.definition == null)
		{
			return false;
		}
		foreach (var id in PORTAL_TARGET_PLANTS)
		{
			if (plant.definition.id == id)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 原版 `CanTargetZombieWithPortals()`：从植物所在行一路穿门，最多三跳
	/// </summary>
	public bool can_target_zombie_with_portals(Plant plant, Zombie zombie)
	{
		if (plant == null || zombie == null || !IsInstanceValid(plant) || !IsInstanceValid(zombie))
		{
			return false;
		}
		int col = plant.col;
		int lane = plant.lane;
		for (int i = 0; i < 3; i++)
		{
			var portal = get_portal_to_right(col, lane);
			if (lane == zombie.lane)
			{
				float range_left = col * COL_WIDTH;
				float range_right = portal != null ? portal.col * COL_WIDTH : BOARD_WIDTH;
				// 原版用僵尸 mX（= 本作 `Position.X`）
				if (zombie.Position.X > range_left && zombie.Position.X < range_right)
				{
					return true;
				}
			}
			if (portal == null)
			{
				break;
			}
			var other = _other_portal(portal);
			if (other == null)
			{
				break;
			}
			col = other.col;
			lane = other.lane;
		}
		return false;
	}

	/// <summary>
	/// 隔门找目标：只过「能看到」这一关，不再查攻击框（原版 `needPortalCheck` 时跳过重叠判定），
	/// 取最靠前（x 最小）的一只
	/// </summary>
	public Zombie find_target_across_portals(Plant plant, int damage_flags)
	{
		Zombie best = null;
		float best_x = float.MaxValue;
		foreach (var zombie in _manager.get_zombies())
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive() || !zombie.is_zombie_side())
			{
				continue;
			}
			if (!zombie.effected_by_damage(damage_flags))
			{
				continue;
			}
			if (!can_target_zombie_with_portals(plant, zombie))
			{
				continue;
			}
			float x = zombie.get_zombie_rect().Position.X;
			if (best == null || x < best_x)
			{
				best = zombie;
				best_x = x;
			}
		}
		return best;
	}

	#endregion
}
