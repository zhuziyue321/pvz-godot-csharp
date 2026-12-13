using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 投石车僵尸（原版 `Zombie::FindCatapultTarget()` / `ZombieCatapultFire()`）：选目标 + 打一发篮球。
///
/// 从 `BattleManager` 的「投石车僵尸」区整段外移（`docs/架构/重构路线.md` P1-1）：管理器只留
/// `find_catapult_target()` / `catapult_fire()` 两行转发。组件侧仍按 `IZombieCatapultHost`
/// 的 `find_catapult_target()` / `fire_catapult()` 走宿主，不认识本服务。
/// </summary>
public partial class CatapultService : BattleMode
{
	/// <summary>
	/// 投石车选目标：同行、目标植物整株在车头左侧至少 100 px、能吃、不是地刺 / 缠绕水草 /
	/// 载体（莲叶 / 花盆），取**最靠左**那一列最上面的植物。没有返回 null。
	/// </summary>
	public Plant find_catapult_target(int lane, float zombie_x)
	{
		if (manager == null)
		{
			return null;
		}
		Plant best = null;
		foreach (var plant in manager.get_plants())
		{
			if (plant == null || !plant.is_alive())
			{
				continue;
			}
			if (plant.lane != lane || !plant.can_be_eaten() || plant.is_carrier())
			{
				continue;
			}
			if (zombie_x < plant.Position.X + 100.0f)
			{
				continue;
			}
			if (best == null || plant.col < best.col)
			{
				best = plant;
			}
		}
		if (best == null)
		{
			return null;
		}
		return manager.get_plant_at(lane, best.col);
	}

	/// <summary>
	/// 打一发篮球：出膛点 = 僵尸 + `(113, -44)`；按目标植物中心反解抛物线（屋顶要带坡度补偿）；
	/// 篮球归子弹层（`pvz:basketball`，75 伤害、`hits_plants`），撞到植物就收场。
	/// </summary>
	public Bullet catapult_fire(Zombie zombie, Plant target)
	{
		if (manager == null || zombie == null || target == null || !zombie.is_alive() || !target.is_alive())
		{
			return null;
		}
		var bullet = BulletRegistry.create(manager.registries, "pvz:basketball", Entity.Faction.ZOMBIE, zombie);
		if (bullet == null)
		{
			Log.Warn("投石车：篮球建不出来");
			return null;
		}
		bullet.set_cell(zombie.lane);
		Node lawn = battlefield();
		if (lawn == null)
		{
			Log.Warn("投石车：战场节点没建好，篮球打不出去");
			bullet.QueueFree();
			return null;
		}
		lawn.AddChild(bullet);
		var muzzle = zombie.Position + new Vector2(113.0f, -44.0f);
		var ground_delta = default(Callable);
		BattleMap map = manager.map;
		if (map != null)
		{
			var lane = zombie.lane;
			var origin_ground = map.get_zombie_y(muzzle.X, lane);
			ground_delta = Callable.From((float x) => map.get_zombie_y(x, lane) - origin_ground);
		}
		var shadow = float.NaN;
		if (map != null && zombie.lane >= 0)
		{
			shadow = map.grid_to_pixel(0, zombie.lane).Y + Bullet.SHADOW_GROUND_OFFSET;
		}
		bullet.launch_lobbed(muzzle, target.get_collision_rect(), ground_delta, shadow);
		return bullet;
	}
}
