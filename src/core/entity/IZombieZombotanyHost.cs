using Godot;

namespace Pvz;

/// <summary>
/// 「植物僵尸」能力：`ZombieZombotanyComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（活着 / 有头 / 啃食 / 策反 / 受伤 / 死亡）与 `IEntityAnim`（挂植物头要本体动画器）；
/// 只补植物头特有：本体血量闸门、头盔（坚果壳）血量、地图查询、窝瓜起跳时的定身。
///
/// 边界：豌豆 / 辣椒 / 窝瓜 / 坚果四种头的状态机与裂纹贴图全在组件；宿主不认识「植物头」。
/// </summary>
public interface IZombieZombotanyHost : IZombieBattle, IEntityAnim
{
	/// <summary>
	/// 特效 / 贴附件该挂的战场层（`Entity.get_effect_layer()`；已注入上下文时不反向摸父节点）
	/// </summary>
	Node get_effect_layer();

	/// <summary>本体血量是否已到一半及以下（对战窝瓜头起跳闸门；没有血量组件按「已到」算）</summary>
	bool is_body_half_dead();

	/// <summary>从父链上找战斗地图（不在战场里返回 null）</summary>
	BattleMap find_battle_map();

	/// <summary>头盔（坚果壳）当前血量</summary>
	int get_helmet_health();

	/// <summary>头盔（坚果壳）满血；0 = 没戴壳</summary>
	int get_helmet_max_health();

	/// <summary>窝瓜头起跳：本体定身（`State.STUN` + 被动走 + 不许啃）</summary>
	void enter_plant_head_stun();
}
