using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 撑杆跳僵尸的「跑 → 撑杆跳过一株植物 → 掉杆走路」：`Zombie::UpdateZombiePolevaulter()`。
///
/// 三段口径（状态只有 `Zombie.State` 一份，本组件不另开布尔状态机）：
///   · PRE_VAULT：播 `run`，速度 0.66~0.68（数据表），攻击框 `Rect(-29, 0, 70, 115)`；
///     每帧找同行植物，重叠 ≥ 20 就起跳（原版 `FindPlantTarget(ATTACKTYPE_VAULT)`）；
///     掉头之后不跳（原版 `!mHasHead` 直接跳过整支）；每圈 0.16 / 0.67 脚下扬尘。
///   · IN_VAULT：播一次 `jump`（24 fps，原版 `PlayZombieReanim(..., 24.0f)`）。
///     **腾空期间 x 几乎不动**：原版 `aJumpDistance = mX - plantX - 80` 通常只有几个像素，
///     往前那 ~150px 是**动画自己**把身体带过去的（`body1` 从 +42 走到 -109），
///     所以逻辑坐标要等动画放完才补 `mPosX -= 150`（`LANDING_SNAP`）——
///     补完落点恒为「植物 x - 70」，正好越过那株植物、站在它左边。
///     0.2 / 0.4 处播 `grassstep` / `polevault`。
///     0.6~0.7 之间再找一次植物：高坚果 / 巨型坚果 → `bonk` + 撞墙星星 + 落回植物处、
///     下沉 30px 再落回行高（原版 `mPosY -= 30` + `HEIGHT_FALLING`），不再越过去。
///   · POST_VAULT：杆不再显示（`DropZombiePole()` 的粒子），攻击框收回普通值，改播 `walk`，
///     并按原版 `StartWalkAnim()` → `PickRandomSpeed()` 的默认分支重抽走速（0.23~0.37）。
///
/// 不在这里做：啃食（落地后由 `ZombieEatComponent` 接）、朝向、动画倍率（`Zombie` 统一）。
/// 梯子已接：PRE_VAULT 目标格有梯子时改走 `ZombieClimbComponent`（原版 `GetLadderAt()` 分支）。
/// 未接：坚果保龄球关的超宽攻击框与「跳跃距离 0」
/// （该关场上没有植物，起跳判定永远不成立，差异记在 `docs/模块/僵尸.md`）。
///
/// 移植自 `src/core/zombie/components/zombie_vault_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieVaultComponent : Node
{
	/// <summary>
	/// 草坪格子宽（原版 `mX - plantX - 80` 里的 80）
	/// </summary>
	public const float CELL_WIDTH = 80.0f;

	/// <summary>
	/// 原版 `UpdateZombiePolevaulter()` 里跳跃动画放完时的 `mPosX -= 150`：
	/// 动画把身体往前送了 ~150px，逻辑坐标补同一量才不「跳完弹回去」。
	/// 起跳点在植物 x + 79 附近，所以落点 = 79 - 80 + 80 - 150 = 植物 x - 70。
	/// </summary>
	public const float LANDING_SNAP = 150.0f;

	/// <summary>
	/// 同行植物判定：与 `ZombieEatComponent` 同一个矩形重叠口径（植物占格问 `Plant.get_collision_rect()`）
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 音效（原版 `UpdateZombiePolevaulter()` 的定时事件）
	/// </summary>
	public const string GRASSSTEP_FOLEY = "res://pak/sounds/grassstep.ogg";

	public const string POLEVAULT_FOLEY = "res://pak/sounds/polevault.ogg";

	public const string BONK_FOLEY = "res://pak/sounds/bonk.ogg";

	/// <summary>
	/// 撑杆跳动画场景里拿不到时长时的兜底（秒）
	/// </summary>
	public const float JUMP_DURATION_FALLBACK = 1.0f;

	/// <summary>
	/// 原版高坚果 / 巨型坚果（阻挡撑杆跳：`aPlant-&gt;mSeedType == SEED_TALLNUT || SEED_GIANT_WALLNUT`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> BLOCKER_IDS = new Godot.Collections.Array<StringName> { "pvz:tall_nut", "pvz:giant_wall_nut" };

	/// <summary>
	/// 原版判阻挡的动画窗口 `mAnimTime &gt; 0.6 &amp;&amp; &lt; 0.7`（归一化进度）
	/// </summary>
	public const float BLOCK_WINDOW_MIN = 0.6f;

	/// <summary>
	/// 撞击后整只往下沉多少像素（原版 `mPosY -= 30`，之后 `HEIGHT_FALLING` 每 tick 落 1px）
	/// </summary>
	public const float BLOCK_DROP_Y = 30.0f;

	/// <summary>
	/// 撞墙星星的出生点（原版 `AddTodParticle(aPlant-&gt;mX + 60, aPlant-&gt;mY - 20, ...)`）
	/// </summary>
	public static readonly Vector2 BLOCK_PARTICLE_OFFSET = new Vector2(60.0f, -20.0f);

	/// <summary>
	/// 跑步扬尘的两个时间点（原版 `ShouldTriggerTimedEvent(0.16f / 0.67f)`）
	/// </summary>
	public static readonly Godot.Collections.Array<float> DUST_PHASES = new Godot.Collections.Array<float> { 0.16f, 0.67f };

	/// <summary>
	/// 相位一次跨过半圈 = 重播 / 卡顿，这一圈不补（免得一次撒两把）
	/// </summary>
	public const float PHASE_MAX_STEP = 0.5f;

	private IZombieVaultHost _zombie = null;

	/// <summary>
	/// 是否正在腾空（只记这一段插值，状态在 `Zombie.State.VAULT`）
	/// </summary>
	private bool _jumping = false;

	private float _start_x = 0.0f;

	/// <summary>
	/// 原版 `aJumpDistance`：腾空期间匀速走多少（通常只有几个像素，剩下的交给动画）
	/// </summary>
	private float _jump_distance = 0.0f;

	private float _duration = JUMP_DURATION_FALLBACK;

	private float _elapsed = 0.0f;

	private bool _played_grassstep = false;

	private bool _played_polevault = false;

	/// <summary>
	/// 0.6~0.7 的阻挡判定这一跳是否已经判过
	/// </summary>
	private bool _block_checked = false;

	/// <summary>
	/// 上一帧 `run` 动画的归一化进度（&lt; 0 = 还没接上这一圈）
	/// </summary>
	private float _last_run_phase = -1.0f;

	public void setup(IZombieVaultHost host)
	{
		_zombie = host;
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_zombie.is_alive() || _zombie.has_vaulted())
		{
			return;
		}
		if (_jumping)
		{
			_advance_jump((float)delta);
			return;
		}
		if (!_zombie.can_walk())
		{
			_last_run_phase = -1.0f;
			return;
		}
		// 我是僵尸：脑子就在正前方时把杆一扔（原版 `IZombieGetBrainTarget()` 命中就跳 POST_VAULT），
		// 不然撑杆会越过脑子直接走出场
		if (_zombie.is_izombie_mode && _zombie.is_brain_in_attack_range())
		{
			_zombie.finish_vault();
			return;
		}
		// 原版 `UpdateZombiePolevaulter()` 的 PRE_VAULT 要求 `mHasHead`：掉头的撑杆跳既不跳也不啃，
		// 只是一路以 0.66~0.68 走进屋
		if (!_zombie.has_head())
		{
			return;
		}
		_advance_run_dust();
		Plant plant = _find_target();
		if (plant != null)
		{
			// 原版 PRE_VAULT 第一支：目标格已经架了梯子 → 不走撑杆跳，改从梯子翻过去
			// （`GetLadderAt()` 命中就切 `HEIGHT_UP_LADDER`，同一格只翻一次，翻完再当普通僵尸走）
			if (_zombie.has_ladder_at(plant) && _zombie.try_climb_ladder(plant))
			{
				return;
			}
			_start_jump(plant);
		}
	}

	#region 起跳 / 落地

	public void _start_jump(Plant plant)
	{
		_start_x = _zombie.Position.X;
		_elapsed = 0.0f;
		_played_grassstep = false;
		_played_polevault = false;
		_block_checked = false;
		_last_run_phase = -1.0f;
		// 原版 `aJumpDistance = mX - aPlant->mX - 80`：腾空期间按这个量匀速挪（通常几像素）
		_jump_distance = _start_x - (plant.Position.X + CELL_WIDTH);
		_zombie.start_vault();
		_duration = _jump_duration();
		_jumping = true;
	}

	public void _advance_jump(float delta)
	{
		_elapsed += delta;
		float progress = Mathf.Clamp(_elapsed / _duration, 0.0f, 1.0f);
		_zombie.Position = new Vector2(_start_x - _jump_distance * progress, _zombie.Position.Y);
		if (!_played_grassstep && progress >= 0.2f)
		{
			_played_grassstep = true;
			_play_foley(GRASSSTEP_FOLEY);
		}
		if (!_played_polevault && progress >= 0.4f)
		{
			_played_polevault = true;
			_play_foley(POLEVAULT_FOLEY);
		}
		if (!_block_checked && progress >= BLOCK_WINDOW_MIN)
		{
			_block_checked = true;
			Plant blocker = _find_target();
			if (blocker != null && BLOCKER_IDS.Contains(blocker.id))
			{
				_land_on_blocker(blocker);
				return;
			}
		}
		if (progress >= 1.0f)
		{
			// 原版动画放完的那一记 `mPosX -= 150`：不补它，切回 walk 时整只会往后弹 150px，
			// 而且逻辑上还站在植物右边，落地就会把刚跳过去的那株啃掉
			_zombie.Position = new Vector2(
				_start_x - _jump_distance - LANDING_SNAP, _zombie.Position.Y);
			_jumping = false;
			_zombie.finish_vault();
		}
	}

	/// <summary>
	/// 撞上高坚果 / 巨型坚果：当场结束跳跃、落回植物位置（**不补 -150**）
	///
	/// 原版在 0.6~0.7 窗口里 `aJumpEnds = true` → `mPosX = aPlant-&gt;mX`、`mPosY -= 30`、
	/// `HEIGHT_FALLING`（每 tick 落 1px，落地动画由行走组件的 `_follow_row_y()` 接着做）。
	/// </summary>
	public void _land_on_blocker(Plant plant)
	{
		_zombie.Position = new Vector2(plant.Position.X, _zombie.Position.Y - BLOCK_DROP_Y);
		_play_foley(BONK_FOLEY);
		ZombieParticles.tall_nut_block(_zombie.get_host_node(), plant.Position + BLOCK_PARTICLE_OFFSET);
		_jumping = false;
		_zombie.finish_vault();
	}

	/// <summary>
	/// 动画时长 / 播放倍率 = 真实腾空秒数（原版 `mFrameCount / mAnimRate * 100` tick）
	/// </summary>
	public float _jump_duration()
	{
		var animator = _zombie.get_animator() as ZombieAnimator;
		float length = animator != null ? animator.get_current_animation_length() : 0.0f;
		if (length <= 0.0f)
		{
			return JUMP_DURATION_FALLBACK;
		}
		return Mathf.Max(length / Zombie.JUMP_ANIM_SPEED, 0.1f);
	}

	#endregion

	#region 内部

	/// <summary>
	/// 起跳前跑动扬尘：原版每圈 0.16 / 0.67 两个时间点各撒一把（`PARTICLE_DUST_FOOT`）
	///
	/// 相位取「当前动画的播放位置 / 动画长度」，与啃食的咬合音同一套算法。
	/// </summary>
	public void _advance_run_dust()
	{
		ReanimAnimator animator = _zombie.get_animator();
		if (animator == null)
		{
			return;
		}
		StringName anim_name = animator.get_current_animation();
		if (anim_name == "")
		{
			return;
		}
		float length = animator.get_animation_length(anim_name);
		float playback = animator.get_playback_position(anim_name);
		if (length <= 0.0f || playback < 0.0f)
		{
			return;
		}
		float phase = Mathf.PosMod(playback, length) / length;
		float previous = _last_run_phase;
		_last_run_phase = phase;
		if (previous < 0.0f)
		{
			return;
		}
		float advance = phase - previous;
		if (advance < 0.0f)
		{
			advance += 1.0f;
		}
		if (advance <= 0.0f || advance > PHASE_MAX_STEP)
		{
			return;
		}
		foreach (float threshold in DUST_PHASES)
		{
			float distance = threshold - previous;
			if (distance < 0.0f)
			{
				distance += 1.0f;
			}
			if (distance < advance)
			{
				_zombie.spawn_foot_dust();
			}
		}
	}

	/// <summary>
	/// 找同行、与起跳框重叠 ≥ 20 的植物（与 `ZombieEatComponent._find_prey()` 同一口径）
	///
	/// 原版走 `GetTopPlantAt(col, row, TOPPLANT_ONLY_NORMAL_POSITION)`：只认「正常位置」的最上层植物
	/// （花盆 / 睡莲 / 南瓜里的不算）。本作还没有植物叠放，等价于「第一个重叠的同行植物」。
	/// </summary>
	public Plant _find_target()
	{
		Node parent = _zombie.get_host_node().GetParent();
		if (parent == null)
		{
			return null;
		}
		Rect2 zombie_rect = _zombie.get_attack_rect();
		var rect = new Rect2(_zombie.Position + zombie_rect.Position, zombie_rect.Size);
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive() || plant.lane != _zombie.get_lane())
			{
				continue;
			}
			// 地刺 / 缠绕水草不挡路（原版 `Zombie::CanTargetPlant()` 直接排除，撑杆跳直接跑过去）
			if (!plant.can_be_eaten())
			{
				continue;
			}
			if (_rect_overlap(rect, plant.get_collision_rect()) >= MIN_OVERLAP)
			{
				return plant;
			}
		}
		return null;
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴的交集（可为负，Y 不参与）
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
			- Mathf.Max(a.Position.X, b.Position.X);
	}

	public void _play_foley(string path)
	{
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(path));
	}

	#endregion
}
