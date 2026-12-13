using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 咬咬碑：照原版 `Plant::UpdateGraveBuster()`。
///
///   · `STATE_GRAVEBUSTER_LANDING`：播 `anim_land`（原版构造时 `mAnimRate = RandRangeFloat(10,15)`，
///     所以每次落地的快慢都不一样），播完（`mLoopCount &gt; 0`）→ 换 `anim_idle`（12 fps 循环）
///     + `PARTICLE_GRAVE_BUSTER`（每 tick 撒碎石、整团随本体一起下沉 30 px），`mStateCountdown = 400`；
///   · 400 tick（4 秒）后：咬掉本格墓碑（原版 `GetGraveStoneAt(mPlantCol, mRow)` 按格取；本作走
///     `pvz:gravestone` 组但按 `lane/col` 精确匹配，节点需暴露 `remove_grave()`），
///     撒 `PARTICLE_GRAVE_BUSTER_DIE`、按原版 `DropLootPiece(mX+40, mY, 12)` **掉一枚钱**（12 是
///     中奖率倍数，不是阳光数），`Die()`。
///
/// 墓碑的生成 / 占位 / 校验在 `grave_stone.gd` + `BattleManager`（见 `docs/模块/墓碑.md`）。
///
/// 移植自 `src/core/plant/components/plant_grave_buster_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantGraveBusterComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `mStateCountdown = 400`
	/// </summary>
	public const float EAT_SECONDS = 4.0f;

	/// <summary>
	/// 对战里咬咬碑收工那一下对墓碑的伤害（原作 `TakeDamage(420, 0)`，`Plant.cpp` 4617）——
	/// 墓碑 350 血，一下打塌
	/// </summary>
	public const float VS_GRAVE_BUSTER_DAMAGE = 420.0f;

	/// <summary>
	/// 原版 `PlayBodyReanim("anim_idle", LOOP, 10, 12.0f)`
	/// </summary>
	public const float IDLE_FPS = 12.0f;

	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// `GraveBuster.xml`：每 tick 20 颗、方块发射器（±25 / -10~-18）、向上 140°~220°，
	/// `SystemPosition Y 0 30` —— 整团碎石跟着本体一起往下沉 30 px
	/// </summary>
	public static readonly GodotDictionary GRAVE_BUSTER_PARTICLE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/RockSmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_rate", (Variant)20.0f },
		{ (Variant)"spawn_rate_end", (Variant)20.0f },
		{ (Variant)"duration_min", (Variant)40.0f },
		{ (Variant)"duration_max", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)400 },
		{ (Variant)"system_position_y", (Variant)new GodotArray { (Variant)0.0f, (Variant)30.0f } },
		{ (Variant)"scale_min", (Variant)0.3f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-25.0f), (Variant)25.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-18.0f), (Variant)(-10.0f) } },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"angle_min", (Variant)140.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"friction_x", (Variant)0.02f },
		{ (Variant)"friction_y", (Variant)0.02f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
	};

	/// <summary>
	/// `GraveBusterDie.xml`：原版是**一把土**（`IMAGE_DIRTSMALL` 第 1 行）——
	/// `SpawnMinActive 20,0 0,5` 就是开局瞬间 20 颗、之后不再补；
	/// 速度 50~400、时长 30~40、系统 500 tick、横向 ±35、摩擦 0.015
	/// </summary>
	public static readonly GodotDictionary GRAVE_BUSTER_DIE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)1 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"count", (Variant)20 },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)500 },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-35.0f), (Variant)35.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-14.0f), (Variant)(-14.0f) } },
		{ (Variant)"speed_min", (Variant)50.0f },
		{ (Variant)"speed_max", (Variant)400.0f },
		{ (Variant)"angle_min", (Variant)140.0f },
		{ (Variant)"angle_max", (Variant)220.0f },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"friction_x", (Variant)0.015f },
		{ (Variant)"friction_y", (Variant)0.015f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-720.0f) },
		{ (Variant)"spin_max", (Variant)720.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.92f },
	};

	/// <summary>
	/// 墓碑节点组（本作墓碑模块未接；将来按这个组登记就能被咬掉）
	/// </summary>
	public static readonly StringName GRAVESTONE_GROUP = "pvz:gravestone";

	/// <summary>
	/// 落地那一下的音效（原版 `Plant::Plant()` 的 `FOLEY_GRAVEBUSTERCHOMP`）
	/// </summary>
	public const string CHOMP_FOLEY = "res://pak/sounds/gravebusterchomp.ogg";

	/// <summary>
	/// 啃食期间本体最多往下沉多少（原版 `Plant::Draw()`：`aOffsetY += TodAnimateCurve(400, 0, countdown, 0, 30)`）
	/// </summary>
	public const float EAT_SINK = 30.0f;

	public enum GraveState
	{
		LANDING,
		EATING,
	}

	private GraveState _state = GraveState.LANDING;

	private float _countdown = EAT_SECONDS;

	private bool _chomping = false;

	/// <summary>
	/// 落地动作还剩多少秒（逻辑计时，不依赖动画信号）
	/// </summary>
	private float _land_left = 0.0f;

	/// <summary>
	/// 本格的墓碑（啃食时每帧把进度写回去，让碑顶越啃越矮）
	/// </summary>
	private GraveStone _grave = null;

	/// <summary>
	/// 啃食粒子（原版 `AddAttachedParticle`：挂在本体上，本体一没粒子跟着消失）
	/// </summary>
	private TodParticle _eat_particle = null;

	public override void _Ready()
	{
		// 原版碑顶裁切是「每帧查本格最上层植物是否还在吃」：
		// 本体中途被啃死 / 被清场时碑要立刻恢复满高，不能把缺角留在场上
		if (plant != null)
		{
			plant.died += _on_host_died;
		}
		Callable.From(_start_landing).CallDeferred();
	}

	/// <summary>
	/// 本体离开场景（主动消失 / 换关清场）时同样把碑恢复满高、摘掉啃食粒子
	/// </summary>
	public override void _ExitTree()
	{
		_release_grave();
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		if (_state == GraveState.LANDING)
		{
			_land_left -= (float)delta;
			if (_land_left <= 0.0f)
			{
				_start_eating();
			}
			return;
		}
		_countdown -= (float)delta;
		var progress = Mathf.Clamp(1.0f - _countdown / EAT_SECONDS, 0.0f, 1.0f);
		_update_eat_visual(progress);
		if (_countdown <= 0.0f)
		{
			_finish();
		}
	}

	#region 内部

	/// <summary>
	/// 落地：`anim_land` 播完再开始啃（缺动画就直接啃）；原版在种下这一拍就播咬的音效。
	/// 原版构造时 `mAnimRate = RandRangeFloat(10,15)`，所以落地快慢每次不同（0.4~0.6 秒）。
	/// </summary>
	public void _start_landing()
	{
		if (!is_active())
		{
			return;
		}
		_state = GraveState.LANDING;
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(CHOMP_FOLEY));
		var land_speed = (float)GD.RandRange(10.0, 15.0) / REANIM_FPS;
		_land_left = _role_seconds("land", land_speed, 0.45f);
		play_action("land", false, land_speed);
	}

	/// <summary>
	/// 某角色按给定倍速播完要几秒（按动画资源时长折算；读不到用 [param fallback]）
	/// </summary>
	public float _role_seconds(StringName role, float speed, float fallback)
	{
		if (definition == null || plant == null)
		{
			return fallback;
		}
		float clip = plant.clip_seconds(definition.get_animation_name(role));
		if (clip <= 0.0f)
		{
			return fallback;
		}
		return clip / Mathf.Max(speed, 0.01f);
	}

	/// <summary>
	/// 开始啃：`anim_idle` 循环 + 碎石粒子，4 秒后收工
	/// </summary>
	public void _start_eating()
	{
		if (_state == GraveState.EATING || !is_active())
		{
			return;
		}
		_state = GraveState.EATING;
		_countdown = EAT_SECONDS;
		_chomping = true;
		// 原版 `PlayBodyReanim("anim_idle", LOOP, 10, 12.0f)`：落地姿势 → 低头啃，混 10 tick
		play_action("idle", true, IDLE_FPS / REANIM_FPS, Plant.SHORT_BLEND_SECONDS);
		_grave = _find_gravestone();
		_update_eat_visual(0.0f);
		_spawn_particle(GRAVE_BUSTER_PARTICLE, true);
	}

	/// <summary>
	/// 4 秒到：咬掉本格墓碑（有的话），撒一把土，掉一枚钱，消失
	/// </summary>
	public void _finish()
	{
		if (!is_active() || !_chomping)
		{
			return;
		}
		_chomping = false;
		_eat_gravestone();
		_reset_eat_visual();
		_spawn_particle(GRAVE_BUSTER_DIE);
		_drop_loot();
		plant.die();
	}

	/// <summary>
	/// 原版 `mBoard-&gt;DropLootPiece(mX + 40, mY, 12)`：第三个参数是**中奖率倍数**，不是阳光数 ——
	/// 12 倍之后银币档已经吃掉整个 `Rand(30000)` 区间，所以实际是「几乎必掉一枚银币，
	/// 偶尔金币 / 钻石」；钱落点 = `AddCoin(thePosX - 40, thePosY)`，即本株原点（格子左上）。
	///
	/// 倍率下的三档阈值：钻石 26×12、金币 276×12、银币 2776×12（盆栽 / 巧克力那两档本作没有对应物）。
	/// 必须在 `plant.die()` **之前**发：收钱的口子会拿 `plant` 判存活。
	/// </summary>
	private void _drop_loot()
	{
		var roll = (int)(GD.Randi() % 30000u);
		var kind = roll < 312 ? new StringName("diamond")
			: roll < 3312 ? new StringName("gold")
			: new StringName("silver");
		CoreEvents.emit(CoreEvents.BATTLE_COIN_SPAWN_REQUESTED, new GodotDictionary
		{
			{ (Variant)"position", (Variant)plant.Position },
			{ (Variant)"kind", (Variant)kind },
			{ (Variant)"plant", (Variant)plant },
		});
	}

	/// <summary>
	/// 啃食进度写回：本体往下沉最多 30 px（原版 `Plant::Draw()` 的 `aOffsetY`），
	/// 同时把进度交给墓碑（碑顶 10→40 px 被啃掉）
	/// </summary>
	public void _update_eat_visual(float progress)
	{
		if (plant == null)
		{
			return;
		}
		var clamped = Mathf.Clamp(progress, 0.0f, 1.0f);
		// 原版 `Plant::UpdateReanim()`：`aOffsetY += TodAnimateCurveFloat(400, 0, countdown, 0, 30)`
		// —— 是在 `PlantDrawHeightOffset()`（咬咬碑 -40）**之上叠加**，不是覆盖整档绘制偏移
		plant.set_extra_draw_offset_y(EAT_SINK * clamped);
		if (_grave != null && IsInstanceValid(_grave) && !_grave.is_dying())
		{
			_grave.set_eat_progress(clamped);
		}
	}

	public void _reset_eat_visual()
	{
		if (plant != null)
		{
			plant.set_extra_draw_offset_y(0.0f);
		}
	}

	/// <summary>
	/// 找本格的墓碑（原版 `GetGraveStoneAt(mPlantCol, mRow)`：**按格精确**，不看像素）
	///
	/// 以前用「节点组 + 80x100 矩形（还放宽 20 px）」：墓碑落点是格子左上 `+(-4,-9)±5`，
	/// 自己那座根本不落在基础框里，只能靠放宽后的框命中 —— 而放宽后的框同时套得住
	/// 右邻列（x +71~80）和下一行（y +86~95）的墓碑，按建碑顺序取第一个就会咬错碑。
	/// </summary>
	public GraveStone _find_gravestone()
	{
		if (plant == null || !IsInstanceValid(plant))
		{
			return null;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return null;
		}
		foreach (Node node in GetTree().GetNodesInGroup(GRAVESTONE_GROUP))
		{
			var grave = node as GraveStone;
			if (grave == null || grave.GetParent() != parent || grave.is_dying())
			{
				continue;
			}
			if (grave.lane == plant.lane && grave.col == plant.col)
			{
				return grave;
			}
		}
		return null;
	}

	/// <summary>
	/// 咬掉本格墓碑（只有一座；没有就是咬空）
	///
	/// 对战口径不一样：TV 版 VS 里墓碑是「350 血的格子道具」，咬咬碑收工那一下不是 `GetGraveStoneAt()`
	/// 按格消失，而是 `mBoard->GetMoundAt(mPlantCol, mRow)->TakeDamage(420, 0)`（再 `mGravesCleared++`，
	/// `Plant.cpp` 4615-4621）。本作对战墓碑的受击代理挂在 [constant IBulletTarget.GROUP] 的同一格上，
	/// 420 > 350 一下打塌 —— 所以先试它，再退回单机那条「按格拆碑」。
	/// </summary>
	public void _eat_gravestone()
	{
		var grave = _grave != null && IsInstanceValid(_grave) && !_grave.is_dying()
			? _grave
			: _find_gravestone();
		if (grave != null && _damage_grave_ward_at(grave))
		{
			_grave = null;
			return;
		}
		if (grave != null)
		{
			grave.remove_grave();
		}
		_grave = null;
	}

	/// <summary>
	/// 咬掉 [param grave] 那一格的对战墓碑代理（[constant IBulletTarget.GROUP] 里跟这座碑重合的那个实体）。
	/// 按「同格 + 位置重合」认，不按类名 —— 同一格还可能站着靶子这类别的格子物件，不能咬错。
	/// 命中就吃 [constant VS_GRAVE_BUSTER_DAMAGE]，返回真。
	/// </summary>
	private bool _damage_grave_ward_at(GraveStone grave)
	{
		if (plant == null || !IsInstanceValid(plant) || grave == null || !IsInstanceValid(grave))
		{
			return false;
		}
		var tree = GetTree();
		if (tree == null || tree.GetNodeCountInGroup(IBulletTarget.GROUP) == 0)
		{
			return false;
		}
		foreach (Node node in tree.GetNodesInGroup(IBulletTarget.GROUP))
		{
			if (node is not Entity entity || !entity.is_alive())
			{
				continue;
			}
			if (entity.lane != grave.lane || entity.col != grave.col)
			{
				continue;
			}
			if (entity.Position.DistanceTo(grave.Position) > 8.0f)
			{
				continue;
			}
			entity.take_damage(DamageKeys.create((int)VS_GRAVE_BUSTER_DAMAGE, plant, 0, DamageKeys.TYPE_NORMAL));
			return true;
		}
		return false;
	}

	/// <summary>
	/// 本体死了 / 被清场：把碑顶裁切收回 0（原版 `DrawGraveStone()` 每帧现查植物状态，
	/// 植物一没就恢复满高），并把挂在身上的啃食粒子一起摘掉。
	/// </summary>
	public void _release_grave()
	{
		if (_grave != null && IsInstanceValid(_grave) && !_grave.is_dying())
		{
			_grave.clear_eat_progress();
		}
		_grave = null;
		if (_eat_particle != null && IsInstanceValid(_eat_particle))
		{
			_eat_particle.QueueFree();
		}
		_eat_particle = null;
	}

	private void _on_host_died()
	{
		_release_grave();
	}

	public void _spawn_particle(GodotDictionary definition, bool attach = false)
	{
		var particle = _spawn_particle_node(definition);
		if (attach)
		{
			_eat_particle = particle;
		}
	}

	/// <summary>
	/// 在原地播一次粒子，返回节点（啃食那团要跟着本体一起消失）
	/// </summary>
	public TodParticle _spawn_particle_node(GodotDictionary definition)
	{
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return null;
		}
		return TodParticle.spawn(parent, plant.Position + new Vector2(40.0f, 40.0f), definition);
	}

	/// <summary>
	/// [param blend_seconds] 换动作的姿势混合（原版 `PlayBodyReanim()` 的 `theBlendTime`）
	/// </summary>
	public bool play_action(StringName role, bool loop, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		if (definition == null || plant == null)
		{
			return false;
		}
		var anim_name = definition.get_animation_name(role);
		if (anim_name == new StringName(""))
		{
			return false;
		}
		return plant.play_animation(anim_name, loop, speed, blend_seconds);
	}

	#endregion
}
