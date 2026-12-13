using Godot;

namespace Pvz;

/// <summary>
/// 「巨人僵尸」能力：`ZombieGargantuarComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2）。
///
/// 继承 `IZombieBattle`（位姿 / 行为状态 / 攻击框 / 血量 / 冻减速都在那两层），
/// 只补巨人特有的四口：两支大招动画、小鬼召唤（服务 + 波次）、砸罐判定。
///
/// 边界：砸 / 投的相位、计时、还抱不抱小鬼只存组件。
/// </summary>
public interface IZombieGargantuarHost : IZombieBattle, IEntityAnim
{
	/// <summary>播砸击（`anim_smash` 16fps 播一次停住），返回秒数</summary>
	float play_gargantuar_smash();

	/// <summary>播投掷（`anim_throw` 24fps 播一次停住），返回秒数</summary>
	float play_gargantuar_throw();

	/// <summary>召唤服务（`BattleManager` 注入；小鬼从这里建，才进存活表）</summary>
	Callable get_summon_service();

	/// <summary>本只所属波次（召唤小鬼时沿用，算进同一波）</summary>
	int get_wave_number();

	/// <summary>这一格有没有没开的罐子（砸罐子关停步砸）</summary>
	bool has_scary_pot_at(int pot_lane, int pot_col);

	/// <summary>开这一格的罐子（砸击 0.64 相位）</summary>
	void open_scary_pot_at(int pot_lane, int pot_col);
}
