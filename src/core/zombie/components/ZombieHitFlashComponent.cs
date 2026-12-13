using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸受击闪白 / 护甲回弹：原版 `mJustGotShotCounter` / `mHelmetJustGotShotCounter` /
/// `mShieldJustGotShotCounter` 与两个 recoil counter 的计时宿主。
///
/// 状态只存这里（红线 6）：`Zombie._on_damaged()` 只告诉本组件「哪一层挨打」，
/// 本组件按秒递减，再把闪白强度（0~1）与回弹像素（0~3）推给
/// `ZombieAnimator`。闪白用 shader 做单遍 additive 近似，避免复制一份 Sprite 叠加。
///
/// 与原版口径：
///   · 计数器 25 tick = 0.25 秒，亮度 `counter * 10 / 255`（满值 250/255）；
///   · 回弹 12 tick = 0.12 秒，从 3 px 线性回 0；
///   · 本体挨打只亮本体；头盔挨打同时亮头盔和本体（原版非抛射分支）；
///   · 盾牌挨打只亮盾牌并回弹，不亮本体；冰冻首次命中三层一起亮。
/// 差异：原版计数器允许走到负数用于分支判断，这里夹在 0，不影响表现。
///
/// 移植自 `src/core/zombie/components/zombie_hit_flash_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieHitFlashComponent : Node
{
	/// <summary>
	/// 闪白持续秒数（原版 `TakeBodyDamage()` 等统一写 25 tick）
	/// </summary>
	public const float FLASH_SECONDS = 0.25f;

	/// <summary>
	/// 回弹持续秒数（`mHelmetRecoilCounter` / `mShieldRecoilCounter` 统一写 12 tick）
	/// </summary>
	public const float RECOIL_SECONDS = 0.12f;

	/// <summary>
	/// `Zombie::DrawReanim()` 里 `aGrayness = counter * 10`（每 tick），折成每秒
	/// </summary>
	public const float FLASH_GRAYNESS_PER_SECOND = (10.0f * 100.0f);

	/// <summary>
	/// `TodAnimateCurveFloat(12, 0, counter, 3.0, 0.0)` 的起点
	/// </summary>
	public const float RECOIL_PIXELS = 3.0f;

	private IEntityAnim _anim = null;

	private float _body_flash = 0.0f;

	private float _helmet_flash = 0.0f;

	private float _shield_flash = 0.0f;

	private float _helmet_recoil = 0.0f;

	private float _shield_recoil = 0.0f;

	public void setup(Zombie zombie)
	{
		_anim = zombie;
	}

	/// <summary>
	/// 本体挨打：只亮身体（原版 `TakeBodyDamage()`）
	/// </summary>
	public void flash_body()
	{
		_body_flash = FLASH_SECONDS;
		_apply();
	}

	/// <summary>
	/// 头盔挨打：头盔 + 本体都亮（原版 `TakeHelmDamage()` 的非抛射分支）
	/// </summary>
	public void flash_helmet(bool recoil = false)
	{
		_helmet_flash = FLASH_SECONDS;
		_body_flash = FLASH_SECONDS;
		if (recoil)
		{
			_helmet_recoil = RECOIL_SECONDS;
		}
		_apply();
	}

	/// <summary>
	/// 盾牌挨打：只亮盾牌并回弹（原版 `TakeShieldDamage()`）
	/// </summary>
	public void flash_shield(bool recoil = true)
	{
		_shield_flash = FLASH_SECONDS;
		if (recoil)
		{
			_shield_recoil = RECOIL_SECONDS;
		}
		_apply();
	}

	/// <summary>
	/// 首次冰冻：三层一起亮（原版 `ApplyChill(true)`）
	/// </summary>
	public void flash_all()
	{
		_body_flash = FLASH_SECONDS;
		_helmet_flash = FLASH_SECONDS;
		_shield_flash = FLASH_SECONDS;
		_apply();
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		if (dt <= 0.0f)
		{
			return;
		}
		if (_body_flash <= 0.0f && _helmet_flash <= 0.0f && _shield_flash <= 0.0f
			&& _helmet_recoil <= 0.0f && _shield_recoil <= 0.0f)
		{
			return;
		}
		_body_flash = Mathf.Max(_body_flash - dt, 0.0f);
		_helmet_flash = Mathf.Max(_helmet_flash - dt, 0.0f);
		_shield_flash = Mathf.Max(_shield_flash - dt, 0.0f);
		_helmet_recoil = Mathf.Max(_helmet_recoil - dt, 0.0f);
		_shield_recoil = Mathf.Max(_shield_recoil - dt, 0.0f);
		_apply();
	}

	public void _apply()
	{
		if (_anim == null || _anim.get_animator() == null)
		{
			return;
		}
		var animator = _anim.get_animator() as ZombieAnimator;
		if (animator == null)
		{
			return;
		}
		animator.set_hit_flash(_flash_amount(_body_flash), _flash_amount(_helmet_flash),
			_flash_amount(_shield_flash));
		animator.set_hit_recoil(_recoil_amount(_helmet_recoil), _recoil_amount(_shield_recoil));
	}

	public float _flash_amount(float seconds_left)
	{
		return Mathf.Clamp(seconds_left * FLASH_GRAYNESS_PER_SECOND / 255.0f, 0.0f, 1.0f);
	}

	public float _recoil_amount(float seconds_left)
	{
		return RECOIL_PIXELS * seconds_left / RECOIL_SECONDS;
	}
}
