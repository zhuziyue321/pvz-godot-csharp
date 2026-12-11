using Godot;

namespace Pvz;

/// <summary>
/// 「子弹能打的额外目标」：不在僵尸 / 植物清单里、但会被飞行中的子弹命中的东西。
///
/// 出处：对战模式的**靶子僵尸**（TV 版反编译 `GridItemType::GRIDITEM_MP_TARGET_ZOMBIE`）。
/// 原版它是棋盘格物件（`GridItem`），豌豆打上去走 `Projectile::DoImpactGridItem()`；
/// 本作没有 VS 物件层，所以退化成「注册到 [constant GROUP] 组、自己给碰撞框」的实体。
///
/// 约定：
///   1. 节点实现本接口 + 挂进 [constant GROUP]（`AddToGroup()`）；
///   2. `BulletCollision` 只在**没打到僵尸**之后才扫这个组，所以僵尸永远先吃子弹
///      （原作 `FindCollisionTarget()` 的僵尸优先口径）；
///   3. 组为空时零开销（先问 `GetNodeCountInGroup()`），普通关卡感知不到这层。
/// </summary>
public interface IBulletTarget
{
	/// <summary>登记这个组的节点会被子弹当作可命中目标</summary>
	public const string GROUP = "pvz:bullet_target";

	/// <summary>子弹命中框（棋盘坐标）</summary>
	Rect2 get_bullet_rect();
}
