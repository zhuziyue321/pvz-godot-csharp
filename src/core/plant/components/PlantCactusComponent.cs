using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 仙人掌：照原版 `Plant::UpdateCactus()` + `Fire()` 的 `SEED_CACTUS` 分支。
///
/// 两个姿态、两套索敌：
///   · `CACTUS_LOW`（`anim_idle`）：只打**地面**僵尸（`GetDamageRangeFlags(WEAPON_SECONDARY)` = GROUND），
///     出膛点 `(mX + 70, mY + 23)`；
///   · 同行出现**飞行**僵尸（气球）→ 播 `anim_rise` 升到 `CACTUS_HIGH`（`anim_idlehigh`），
///     只打飞行僵尸（`WEAPON_PRIMARY` = FLYING），出膛点 `(mX + 93, mY - 50)`；
///   · 高姿态下同行没有飞行僵尸 → 播 `anim_lower` 落回 `CACTUS_LOW`。
///
/// 升 / 落后 `mLaunchCounter = 1`：站起来的下一拍就开火。低姿态的节拍与豌豆系一致
/// （`mLaunchRate = 150`，每次重置再 ±15）。
///
/// 气球僵尸的「飞行」见 `Zombie.is_flying()`：飞行段抬 25 px、只吃 `FLYING` 位伤害，
/// 20 点飞行血打空后落地变普通僵尸（`docs/模块/迷雾僵尸.md`）。
///
/// 移植自 `src/core/plant/components/plant_cactus_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantCactusComponent : PlantBehaviorComponent
{
	public enum State
	{
		LOW,
		RISING,
		HIGH,
		LOWERING,
	}

	/// <summary>
	/// 原版 `UpdateCactus()` 只在 `mShootingCounter == 0` 时判姿态
	/// </summary>
	public const float STATE_CHECK_INTERVAL = 0.2f;

	/// <summary>
	/// 原版 `mShootingCounter = 35` 的仙人掌：起手后约 32 tick 出膛
	/// </summary>
	public const float SHOT_DELAY = 0.32f;

	/// <summary>
	/// 高姿态 `mShootingCounter` 初值 23 → 22 tick 出膛
	/// </summary>
	public const float SHOT_DELAY_HIGH = 0.22f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FOLEY_PLANTGROW` / `FOLEY_THROW`
	/// </summary>
	public const string PLANT_GROW_SOUND = "res://pak/sounds/plantgrow.ogg";

	public const string THROW_SOUND = "res://pak/sounds/throw.ogg";

	private State _state = State.LOW;

	private float _reload = 0.0f;

	private float _state_check = 0.0f;

	private float _shoot_fps = 35.0f;

	private StringName _bullet_id = "pvz:spike";

	private Vector2 _muzzle_low = new Vector2(70.0f, 23.0f);

	private Vector2 _muzzle_high = new Vector2(93.0f, -50.0f);

	/// <summary>
	/// 待出膛的尖刺（到点后按当时的姿态选出膛点）
	/// </summary>
	private Godot.Collections.Array<float> _pending = new Godot.Collections.Array<float> {  };

	private Godot.Collections.Array<bool> _pending_high = new Godot.Collections.Array<bool> {  };

	private RandomNumberGenerator _rng;

	public override void setup(Plant host, PlantDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:45");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:58");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:66");
	}

	#region 姿态

	/// <summary>
	/// 低姿态看到飞行目标就起立；高姿态看不到就趴下（原版每 tick 判，这里 0.2 秒一次）
	/// </summary>
	public void _advance_pose(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:78");
	}

	public void _on_animation_finished(StringName anim_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:95");
	}

	#endregion

	#region 开火

	public void _fire_beat()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:111");
	}

	public void _play_shoot(bool high)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:124");
	}

	public void _advance_pending(float delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:131");
	}

	public void _spawn_spike(bool high)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:142");
	}

	#endregion

	#region 内部

	/// <summary>
	/// 攻击框：原版默认分支 `Rect(mX + 60, mY, 棋盘余下宽度, 格高)`
	/// </summary>
	public Rect2 get_attack_rect()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:165");
	}

	public StringName _anim(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:169");
	}

	public float _anim_speed()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_cactus_component.gd:173");
	}

	#endregion
}
