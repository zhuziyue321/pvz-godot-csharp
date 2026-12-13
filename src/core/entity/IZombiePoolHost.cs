using Godot;

namespace Pvz;

/// <summary>
/// 「水线」能力：`ZombiePoolComponent` 用到的宿主面（`docs/架构/重构路线.md` P0-2 第三批）。
///
/// 继承 `IZombieBattle`（位姿 + 通用战斗 + 僵尸战斗态），只补泳池这一块：
/// 进出水表现、潜水相位要的走速 / 影子 / 动画口，以及地图（水格与池面冰封）。
///
/// 边界：高度 / 相位 / 潜水计时这些状态**只存组件**，宿主只被问、被指挥；
/// 本接口不暴露 `Zombie.State` 之类内部枚举，问语义（`is_walking` / `is_dying`）。
/// </summary>
public interface IZombiePoolHost : IZombieBattle
{
	#region 水线状态

	/// <summary>现在算不算「在水里」（原版 `mInPool`；沉浮段仍是 true）</summary>
	bool is_in_pool();

	/// <summary>行为状态是不是走路（原版 `PHASE_ZOMBIE_NORMAL`）</summary>
	bool is_walking();

	/// <summary>是不是已进入倒地收场（`State.DIE`，位置不再受控）</summary>
	bool is_dying();

	/// <summary>气球是不是还在空中段（爆气 / 下落不归池子管）</summary>
	bool is_balloon_airborne();

	#endregion

	#region 进出水 / 爬岸 / 冰面

	void enter_pool(bool with_sound = true);

	void exit_pool(bool with_sound = true);

	void show_pool_tube(bool force = false);

	void begin_pool_climb();

	void finish_pool_climb();

	void set_swimming(bool value);

	/// <summary>池面被冰川菇冻住：把板上剩余秒数抄给这只僵尸冻在冰面上</summary>
	void freeze_on_ice(float seconds);

	#endregion

	#region 沉浮 / 走速 / 影子

	/// <summary>写 `mBodyY` 偏移（组件算好的 `mAltitude` 取反传进来）</summary>
	void set_visual_offset(float offset);

	void set_motion_hold(bool value);

	void set_walk_speed(float value);

	void set_shadow_visible(bool visible);

	#endregion

	#region 动画与收场

	float play_pool_jump();

	bool play_sink();

	bool play_walk(float blend_seconds);

	void die_with_loot(StringName cause);

	/// <summary>入水声（原版 `SOUND_ZOMBIE_ENTERING_WATER`）</summary>
	void play_water_enter_sound();

	/// <summary>水花声（原版 `PoolSplash()` 的 `SOUND_ZOMBIE_POOL_SPLASH`）</summary>
	void play_pool_splash_sound();

	#endregion

	#region 场地

	/// <summary>所在战斗地图（水格判定 / 池面冰封）；没入树或还没挂好时为 null</summary>
	BattleMap get_battle_map();

	#endregion
}
