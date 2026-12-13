using System;
using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 「僵尸战斗态」能力：走路 / 啃食 / 临界这些组件真正用到的宿主成员（`docs/架构/重构路线.md` P0-2）。
///
/// 这一层只装**僵尸特有**的东西：走没走、冻没冻、有没有头、啃不啃、进屋没有。
/// 位姿与通用战斗分别继承自 <see cref="IEntityPose"/> / <see cref="IEntityCombat"/>，
/// 不在这里重复；动画不在这一层（组件另持 <see cref="IEntityAnim"/>），
/// 免得又长成「第二个大接口」。
///
/// 纪律：接口按组件**实际调用面**长，不预先设计全集；组件迁完了再把宿主成员收成
/// `internal` / `private`（见路线 P0-2 验收）。
/// </summary>
public interface IZombieBattle : IEntityPose, IEntityCombat
{
	/// <summary>
	/// 啃食动画状态名（`Entity.anim_state` 的键）。与行为 `Zombie.State.EAT` 同名但不同维：
	/// 这里只回答「画面在播啃食那一段」
	/// </summary>
	public const string ANIM_EAT = "eat";

	/// <summary>
	/// 切动作时的默认混入时长（与 `Zombie.TRANSITION_BLEND_SECONDS` 一致，0.2s）
	/// </summary>
	public const float WALK_BLEND_SECONDS = 0.2f;

	/// <summary>
	/// 「刚挨过射击」的窗口（原版 `mJustGotShotCounter` 500 tick）：窗口内啃防守卡不翻倍
	/// </summary>
	public const float DEFENDER_BITE_BONUS_SHOT_SECONDS = 5.0f;

	/// <summary>
	/// 策反僵尸走出棋盘右沿（原版 `CheckForBoardEdge()`：`BOARD_WIDTH + 40`）
	/// </summary>
	public const float MIND_CONTROL_EXIT_X = 840.0f;

	#region 定义 / 落点

	/// <summary>本只的注册表定义（`setup()` 成功后才有）</summary>
	ZombieDef get_def();

	#endregion

	#region 行为状态

	/// <summary>还有头（掉头后不再找目标 / 不进屋判负，改为残血流失）</summary>
	bool has_head();

	/// <summary>现在能不能推进走路（吃 / 跳 / 被碾 / 眩晕 / 出土 / 定身都不行）</summary>
	bool can_walk();

	/// <summary>现在能不能开始啃（看傻 / 指天 / 出土 / 大蒜恶心期间不行）</summary>
	bool can_eat();

	/// <summary>是否冰封（完全不动）</summary>
	bool is_frozen();

	/// <summary>是否被寒冰减速（`mChilledCounter &gt; 0`；巨人的小鬼要继承这一档）</summary>
	bool is_chilled();

	/// <summary>是否被黄油糊住（整段不动，伴舞 / 舞王组判定用）</summary>
	bool is_buttered();

	/// <summary>当前是否定身 / 抬空段（`set_motion_hold` 期间不推进走位）</summary>
	void set_motion_hold(bool value);

	/// <summary>是否正从墓碑里往上爬（这一整段不找目标）</summary>
	bool is_rising();

	/// <summary>是否正在爬梯</summary>
	bool is_climbing();

	/// <summary>是否被迷糊菇策反（阵营改植物、朝右走、啃同类）</summary>
	bool is_mind_controlled();

	/// <summary>是否倒着走（矿工出土 / 雪人逃跑）</summary>
	bool is_walking_backwards();

	/// <summary>倒着走开关（矿工出土 / 雪人逃跑）</summary>
	void set_walking_backwards(bool value);

	/// <summary>影子显隐（腾空 / 钻地 / 下沉各段用）</summary>
	void set_shadow_visible(bool visible);

	/// <summary>是否正在啃（行为侧，不是动画侧）</summary>
	bool is_eating();

	/// <summary>是否处于空中形态（气球 / 自己抬空的鸽子）</summary>
	bool is_flying();

	/// <summary>是不是僵王（招式全在 `ZombieBossComponent`）</summary>
	bool is_boss();

	/// <summary>是不是「我是僵尸」解谜关的僵尸（只吃脑子、不判负）</summary>
	bool is_izombie_mode { get; }

	/// <summary>攻击框是否压到本行脑子（我是僵尸）</summary>
	bool is_brain_in_attack_range();

	/// <summary>矿工是否还在地下（地面僵尸不该咬他）</summary>
	bool is_underground();

	/// <summary>蹦极是否还在空中段（地面僵尸不该咬他）</summary>
	bool is_bungee_airborne();

	/// <summary>僵王当前是否可打（没低头的不可打）</summary>
	bool is_boss_vulnerable();

	/// <summary>撑杆跳是否已经落地（起跳前不啃植物）</summary>
	bool has_vaulted();

	/// <summary>是否对坚果过敏（咬坚果第一口当场倒地）</summary>
	bool allergic_to_nuts { get; }

	/// <summary>能否享受「啃防守卡一口顶两口」（对战平衡开关 + 类型白名单）</summary>
	bool gets_defender_bite_bonus();

	/// <summary>是否已被小推车碾过（这一状态不再掉血）</summary>
	bool is_mowered();

	/// <summary>行为状态是不是走路（原版 `PHASE_ZOMBIE_NORMAL`；动画 / 载具组件据此切动作）</summary>
	bool is_walking();

	/// <summary>是不是已进入倒地收场（位置不再受控）</summary>
	bool is_dying();

	/// <summary>本场是不是屋顶（冰车铺冰起点等按场景分档）</summary>
	bool stage_has_roof { get; }

	#endregion

	#region 数值

	/// <summary>啃食 / 提前量用的冰冻倍率（冰封 = 0，减速 = 0.5）</summary>
	float get_chill_speed_factor();

	/// <summary>走位位移用的冰冻倍率（潜水跳段不吃寒冷，见 `Zombie.get_walk_chill_factor()`）</summary>
	float get_walk_chill_factor();

	/// <summary>
	/// 走位是否按寒冷减速（舞王 / 伴舞看**全组**：任一成员挨冻都算）
	/// </summary>
	bool is_moving_at_chilled_speed();

	/// <summary>距离上一次挨伤害过了多少秒（0 = 刚挨打）</summary>
	float get_seconds_since_damage();

	/// <summary>当前走路角色（`walk` / `run` / `moonwalk` …），`_ground` 轨道按它缓存</summary>
	StringName get_walk_role();

	/// <summary>某个走路角色的 `_ground` 轨道数据（宿主按角色缓存，角色切换自动换一份）</summary>
	GodotDictionary get_ground_metrics(StringName role);

	/// <summary>这一型僵尸啃食动画的两个咬合相位（普通 0.14 / 0.68，撑杆 0.38 / 0.80…）</summary>
	Godot.Collections.Array<float> get_chew_phases();

	/// <summary>啃食攻击框（相对僵尸原点；普通 / 撑杆 / 保龄球各不同）</summary>
	Rect2 get_attack_rect();

	/// <summary>受击框（原版 `GetZombieRect()`；倒着走时水平镜像）</summary>
	Rect2 get_zombie_rect();

	/// <summary>本行的战斗地图（水格 / 冰道 / 池面冰封都问它；没入树时为 null）</summary>
	BattleMap get_battle_map();

	#endregion

	#region 动作

	/// <summary>切到走路动作（行为 + 动画一起；`blend_seconds` &gt; 0 时从当前姿势混过去）</summary>
	bool play_walk(float blend_seconds);

	/// <summary>改走路速度（同步重算动画帧率；`walk` 未建时忽略）</summary>
	void set_walk_speed(float value);

	/// <summary>当前走速（`walk` 未建时返回 -1，调用方兜底）</summary>
	float get_walk_speed();

	/// <summary>按本品种的默认档重抽走速（原版 `PickRandomSpeed()`；雪橇下车用）</summary>
	void roll_default_walk_speed();

	/// <summary>把走路停死（原版 `mVelX = 0`；冰车爆胎用，区别于 `set_walk_speed(0.01)` 的极慢档）</summary>
	void halt_walk();

	/// <summary>禁 / 恢复啃食（载具类没有 `eat` 动画，整段不许进 EAT）</summary>
	void set_eat_blocked(bool value);

	/// <summary>按死亡方法收场（`DeathMethods.BURST` 等；血量一并归零）</summary>
	void die(StringName method);

	/// <summary>
	/// 直接打本体（不经护盾 / 头盔）：残血流失、无头僵尸到边都走这一口
	/// </summary>
	int take_body_damage(int amount, StringName damage_type = default);

	/// <summary>切到啃食（行为 + 动画一起）</summary>
	void start_eating();

	/// <summary>停止啃食、回走路</summary>
	void stop_eating();

	/// <summary>大蒜恶心三拍开始（0.7 停 / 1.7 换行 / 2.7 摘脸）</summary>
	void start_garlic_yuck();

	/// <summary>咬坚果第一口过敏倒地（坚果这一口照常结算）</summary>
	void die_of_nut_allergy();

	/// <summary>这一格架了梯子就改爬梯，返回 true = 本口不啃</summary>
	bool try_climb_ladder(Plant plant);

	/// <summary>
	/// 原版 `EatPlant()` 的白名单：这一口能不能咬（醒着的樱桃 / 辣椒、已起身土豆雷、
	/// 起跳中的窝瓜、醒着的迷糊菇都咬不动）
	/// </summary>
	bool accepts_plant_bite(Plant plant);

	/// <summary>迷糊菇策反：成功返回 true（植物当场 `Die()`，僵尸改啃同类）</summary>
	bool try_hypnotize_plant(Plant plant);

	/// <summary>静默消失（倒着走出场 / 被吹走），不留尸体、不掉战利品</summary>
	void disappear(StringName cause);

	/// <summary>策反僵尸走出右沿：直接离场</summary>
	void leave_field();

	/// <summary>走到棋盘边缘（发一次 `reached_house`，由战斗层判负）</summary>
	void on_reached_house();

	/// <summary>我是僵尸：本行脑子（没有 / 已被吃返回 null）</summary>
	IzombieBrain get_brain_target();

	/// <summary>脑子吃完后断开目标</summary>
	void clear_brain_target();

	#endregion

	#region 表现口（组件不直接认识 Zombie 静态表演类）

	/// <summary>视觉竖直偏移（负值 = 抬高；飞行 / 爬梯 / 弹跳各段都用它）</summary>
	void set_visual_offset(float offset);

	/// <summary>行走组件被动模式（被动时组件不自己推 `Position`，由外部一段动作驱动）</summary>
	void set_walk_passive(bool passive);

	/// <summary>当前啃食目标（没在啃返回 null）</summary>
	Plant get_eat_target();

	/// <summary>断掉啃食目标（爆盒 / 起飞 / 钻地瞬间松口）</summary>
	void clear_eat_target();

	/// <summary>咬合演出：音效 + 坚果碎屑 + 被啃植物闪白（`ZombieChewEffect.play()`）</summary>
	void play_chew_effect(Plant prey);

	/// <summary>橄榄球脚下扬尘（`ZombieParticles.dust_foot()`）</summary>
	void spawn_foot_dust();

	#endregion

	#region 生命周期

	/// <summary>死亡一次性通知（Godot 信号只能在具体宿主上声明，组件侧用回调接）</summary>
	void connect_died(Action callback);

	#endregion
}
