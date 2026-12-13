using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 「战斗」能力：活着没有、多少血、怎么挨打、怎么死（`docs/架构/重构路线.md` P0-2）。
///
/// 只放**实体通用**的那几件事；僵尸特有的「能不能走 / 冻没冻 / 有没有头」在
/// <see cref="IZombieBattle"/>，植物特有的在以后的 `IPlant*`。血量状态本身仍只存
/// `HealthComponent`（红线 6），实现方只转发。
/// </summary>
public interface IEntityCombat
{
	/// <summary>是否还活着（血量 &gt; 0 且死亡流程没开始）</summary>
	bool is_alive();

	/// <summary>当前血量</summary>
	int get_health();

	/// <summary>血量上限</summary>
	int get_max_health();

	/// <summary>
	/// 扣血唯一入口：伤害字典进管线（模组事件 → 宿主 `_modify_damage()` → 扣血 →
	/// `entity.damaged` → `_on_damaged()`），返回剩余血量
	/// </summary>
	int take_damage(GodotDictionary damage);

	/// <summary>回血（已死不复活）</summary>
	int heal(int amount);

	/// <summary>处决 / 主动死亡（按当前 `death_method` 收场）</summary>
	void die();

	/// <summary>
	/// 血量组件本体（状态唯一真相源）：要听 `health_changed` / 读 `maximum` 的地方用它，
	/// 不要在外面另抄一份数字
	/// </summary>
	HealthComponent get_health_component();
}
