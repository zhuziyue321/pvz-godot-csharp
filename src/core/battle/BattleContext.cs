using Godot;

namespace Pvz;

/// <summary>
/// 一场战斗的共享上下文（`docs/架构/重构路线.md` P1-2）：地图 / 战场层 / 管理器 / 关卡。
///
/// 由 `BattleManager` 在 `setup()` 末尾构造，注入给每个入场实体（`Entity.context`），
/// 让粒子、组件这类「要往上摸一层找战场」的代码不必再 `GetParent()` 反向硬摸。
///
/// 边界：这里只放**不随实体变化**的四件东西；实体自己的行 / 列 / 血量别塞进来。
/// 节点被 `QueueFree()` 后引用会失效，使用前一律 `IsInstanceValid()`。
/// </summary>
public sealed class BattleContext
{
	public BattleMap map = null;

	public Node battlefield = null;

	public BattleManager manager = null;

	public BattleLevel level = null;
}
