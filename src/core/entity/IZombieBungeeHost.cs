using System;
using Godot;

namespace Pvz;

/// <summary>
/// 「蹦极僵尸」能力：`ZombieBungeeComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（活着 / 消失 / 视觉偏移 / 走动 / 啃食口）与 `IEntityAnim`（身体轨道找精灵）；
/// 只补蹦极特有：腾空动作四个、三个注入服务（选目标 / 偷植物 / 放回）、死亡通知、落点行。
///
/// 边界：下降 / 抓取 / 升空的状态机、绳索与靶心贴图全在组件；宿主不认识「蹦极」。
/// 被吊的那只（`drop_carry`）也按本接口走——它只需要本接口里的通用子集。
/// </summary>
public interface IZombieBungeeHost : IZombieBattle, IEntityAnim
{
	/// <summary>死亡一次性通知（信号只能挂具体宿主，故用回调转一道）</summary>
	void connect_died(Action callback);

	/// <summary>落点行（`Entity.set_cell`）</summary>
	void set_cell(int lane, int col = -1);

	/// <summary>标记死因（`die()` 之前调，事件区分用）</summary>
	void set_death_cause(StringName cause);

	bool play_bungee_drop();

	bool play_bungee_idle();

	bool play_bungee_raise();

	/// <summary>抓取动画时长（秒）</summary>
	float play_bungee_grab();

	/// <summary>`pick_bungee_target(excluded, column)` 注入</summary>
	Callable get_bungee_target_service();

	/// <summary>`(lane, col) → Plant` 偷植物注入</summary>
	Callable get_bungee_steal_service();

	/// <summary>`(Plant) → void` 放回注入</summary>
	Callable get_bungee_return_service();
}
