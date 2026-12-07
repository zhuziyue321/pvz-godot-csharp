using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 每场一个的**出怪执行器**：把 `ZombieWaves` 算出来的一波清单放进场。
///
/// 分工：
///   · 「这一波出哪些僵尸」= `ZombieWaves.build_wave()`（纯数据，允许种类取关卡脚本的
///     `allowed_zombies`）；
///   · 「放在哪一行」= 本类（水面 / 屋顶 / 舞王的行限制，原版
///     `Board::RowCanHaveZombieType()`）；
///   · 「建实体 / 入树 / 登记」= `BattleManager.spawn_zombie()`。
///
/// 进场口径（原版 `Zombie::ZombieInitialize()` + `Board::SpawnZombieWave()`）：
/// 一波同帧全部生成，位置只在 0~40 像素里随机错开；旗帜波再整体往场外挪 40 像素。
///
/// 与原版的差异：
///   · 割草机行保护已接（原版 `mWaveRowGotLawnMowered` 的 0.01 / 0.5 权重）；
///   · 钉耙吸引已接（原版 `RAKE_ATTRACTING → RAKE_WAITING`），其余可用行仍按权重随机。
///
/// 泳池行的僵尸不再换类型：类型照旧（路障 / 铁桶 / 旗帜都保留），走进水道由
/// `ZombiePoolComponent` 按原版 `CheckForPool()` 挂上 `Zombie_duckytube` 部件
/// （`pvz:ducky_tube` 只留给展示僵尸的「鸭子救生圈」那一只）。
///
/// 移植自 `src/core/battle/zombie_spawner.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieSpawner : Node
{
	/// <summary>
	/// 原版 `ZOMBIE_START_RANDOM_OFFSET`：一波内每只的入场错开（像素）
	/// </summary>
	public const float SPAWN_RANDOM_OFFSET = 40.0f;

	/// <summary>
	/// 原版旗帜波额外往场外挪的像素（`if (IsFlagWave) mPosX += 40.0f`）
	/// </summary>
	public const float FLAG_WAVE_EXTRA_OFFSET = 40.0f;

	/// <summary>
	/// 前几波水面只出纯水生僵尸（原版 `RowCanHaveZombieType()` 的 `aCurrentWave &lt; 5`）
	/// </summary>
	public const int FIRST_POOL_SAFE_WAVES = 5;

	/// <summary>
	/// 本场管理器（进程内唯一入口；随战斗场景销毁）
	/// </summary>
	public BattleManager manager = null;

	/// <summary>
	/// 注册表集合（`ZombieWaves` / 类型替换用）
	/// </summary>
	private ModRegistries _registries = null;

	/// <summary>
	/// 本关允许出现的僵尸（`BattleLevel.allowed_zombies` 解析结果）
	/// </summary>
	private Godot.Collections.Array<StringName> _allowed = new Godot.Collections.Array<StringName> {  };

	/// <summary>
	/// 开战覆盖的首周目波数（-1 = 用关卡字段；`set_battle_overrides()` 写）
	/// </summary>
	private int _wave_count_override = -1;

	/// <summary>
	/// 本波放出的僵尸（调试 / 关卡脚本读）
	/// </summary>
	private Godot.Collections.Array<Zombie> _wave_zombies = new Godot.Collections.Array<Zombie> {  };

	/// <summary>
	/// 整关出怪表（setup 时一次性预生成；每项一波）
	///
	/// 原版 `Board::PickZombieWaves()` 在开场就把 `mZombiesInWave` 填满，
	/// 展示僵尸按这份表统计；本作同样在开战前预生成，波次开始时直接取用。
	/// </summary>
	private Godot.Collections.Array<GodotArray> _wave_plan = new Godot.Collections.Array<GodotArray> {  };

	private RandomNumberGenerator _rng;

	/// <summary>
	/// 接管一场战斗：取本关允许列表并订阅 `wave_started`
	///
	/// 反过来的装配顺序不行：`BattleManager` 必须在 `setup()` 之后、开打之前就绪，
	/// 否则第一波的 `wave_started` 会漏掉（宿主的 `_ready()` 里先建管理器再建本类）。
	/// </summary>
	public bool setup(BattleManager battle_manager, ModRegistries registries)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:53");
	}

	/// <summary>
	/// 整关出怪表（按波次；展示僵尸 / 调试探针读）
	/// </summary>
	public Godot.Collections.Array<GodotArray> get_wave_plan()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:76");
	}

	/// <summary>
	/// 展示僵尸用的整关清单（摊平所有波次；预览自己按原版规则过滤旗帜 / 雪人等）
	/// </summary>
	public Godot.Collections.Array<StringName> get_preview_zombie_ids()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:81");
	}

	/// <summary>
	/// 本波已经放出的僵尸（宿主 / 调试探针用；波与波之间会被下一波覆盖）
	/// </summary>
	public Godot.Collections.Array<Zombie> get_wave_zombies()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:91");
	}

	/// <summary>
	/// 手工放一波（关卡脚本做「固定登场」时可以直接调；`is_flag` 只影响入场偏移）
	///
	/// [param wave_number] 同时写进 `Zombie.from_wave`：波次提前发波按它统计「本波还剩多少血」，
	/// 关卡脚本补放的僵尸也该记在当波，否则会拖住下一波的提前触发。
	/// </summary>
	public Godot.Collections.Array<Zombie> spawn_wave(Godot.Collections.Array<StringName> zombie_ids, int wave_number, bool is_flag = false)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:103");
	}

	/// <summary>
	/// 开战覆盖（`BattleEventStartBattle` → `battle_screen.apply_battle_overrides()` 调）
	///
	/// 关卡脚本在流程里 `start_battle(wave_count, allowed_zombies)` 显式传数时，波数 / 允许表
	/// 到开打前一刻才定；这里按覆盖值把整关计划重生成一遍，展示僵尸仍用进关时那份。
	/// [param wave_count] 首周目波数（-1 = 用关卡字段），换算仍走 `BattleLevel.convert_wave_count()`。
	/// </summary>
	public void set_battle_overrides(int wave_count, Godot.Collections.Array<StringName> allowed)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:125");
	}

	/// <summary>
	/// 本局实际波数（覆盖优先，其次关卡字段的二周目换算）
	/// </summary>
	public int _resolve_wave_count()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:133");
	}

	#region 内部：订流程

	/// <summary>
	/// 开场预生成整关出怪表（原版 `PickZombieWaves()` 在进关时就填好 `mZombiesInWave`）
	///
	/// 提前算好有两个好处：展示僵尸统计的就是真正会出的僵尸；波次开始时不再掷骰，
	/// 重开同一局也走同一份表。
	/// </summary>
	public void _build_wave_plan()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:146");
	}

	/// <summary>
	/// 生存换阶：按新一阶的允许表重生成整阶计划（原版 `InitSurvivalStage() → InitZombieWaves()`）
	///
	/// 计划只覆盖「这一阶的 10 / 20 波」，波号 1 起；跨阶的波号只喂给点数公式，
	/// 所以第 2 阶第 1 波的点数 = `(10) * 2 / 5 + 1`（普通），与原版一致。
	/// </summary>
	public void rebuild_survival_stage(int stage)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:178");
	}

	/// <summary>
	/// 建某一阶的整阶计划
	/// </summary>
	public void _build_survival_plan(int stage)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:187");
	}

	public void _on_wave_started(int wave, int total, bool is_flag)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:215");
	}

	#endregion

	#region 内部：选行

	/// <summary>
	/// 挑一条这一只僵尸能走的行（原版 `Board::PickRowForNewZombie()`）
	///
	/// 可用行按「丢车保护」加权随机：刚丢车的行权重降到 0.01，下一波 0.5，
	/// 再往后恢复 1.0（原版 `mWaveRowGotLawnMowered` 的口径）。
	/// 一行都挑不出来时退回全部行 —— 宁可放在不合地形的行，
	/// 也不要「本波少了一只」把清场判定拖住。
	/// </summary>
	public int _pick_lane(StringName zombie_id, int wave_number)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:242");
	}

	/// <summary>
	/// 原版 `PickRowForNewZombie()` 的丢车保护：
	/// `waves_mowered = theWave - mWaveRowGotLawnMowered[row]`，≤1 → 0.01、==2 → 0.5、其余 1.0
	/// </summary>
	public float _mower_row_weight(int row, int wave_number)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:272");
	}

	public int _weighted_pick(Godot.Collections.Array<int> candidates, int wave_number)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:284");
	}

	/// <summary>
	/// 这一行放不放得下这种僵尸（原版 `Board::RowCanHaveZombieType()`）
	/// </summary>
	public bool _row_allows(StringName zombie_id, int row, int wave_index, BattleMap map, int rows)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/zombie_spawner.gd:303");
	}

	#endregion
}
