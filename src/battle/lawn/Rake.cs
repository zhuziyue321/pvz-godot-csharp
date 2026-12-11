using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 钉耙（原版 `GridItemType::GRIDITEM_RAKE`，`Lawn/GridItem.cpp::UpdateRake()`）。
///
/// 商店买一次给 3 把；每关开始按原版 `Board::PlaceRake()` 在**随机一条普通行**的第 7 列
/// 摆一把，同时扣 1 把库存。僵尸走到耙子上 → 播一次挥耙（`swing.ogg`），动画到 80% 时
/// 对框内第一只僵尸造成 1800 伤害（`bonk.ogg`），2 秒后耙子消失。
///
/// 原版是 GridItem，本作没有 GridItem 基类，这里用独立节点；占格 / 挡种植不在本类
/// （原版耙子也不挡种植，只在 `mGridItems` 里画自己）。
///
/// 与原版的差异：
///   · 原版 `mGridItemCounter` 从 200 tick 倒数，这里折成 2.0 秒；
///   · 原版 `RakeFindZombie()` 跳 `IsBobsledTeamWithSled()`，本作没有拆队系统，
///     整只雪橇僵尸都不吃耙子伤害（见 `docs/模块/关卡3-6~3-9.md`）。
///
/// 移植自 `src/battle/lawn/rake.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Rake : Node2D
{
	/// <summary>
	/// 挥耙完（或到寿命）消失时发一次
	/// </summary>
	[Signal]
	public delegate void removedEventHandler();

	/// <summary>
	/// 原版 `Board::PlaceRake()` 写死的列
	/// </summary>
	public const int COL = 7;

	/// <summary>
	/// 耙子攻击框：原版 `Rect(mPosX, mPosY, 63, 80)`（相对格子左上）
	/// </summary>
	public static readonly Vector2 ATTACK_SIZE = new Vector2(63.0f, 80.0f);

	/// <summary>
	/// 一次耙击的伤害（原版 `TakeDamage(1800, 0U)`）
	/// </summary>
	public const int DAMAGE = 1800;

	/// <summary>
	/// 挥耙动画在 80% 时打伤害（原版 `ShouldTriggerTimedEvent(0.8f)`）
	/// </summary>
	public const float DAMAGE_FRACTION = 0.8f;

	/// <summary>
	/// 耙子触发后存在 2 秒（原版 `mGridItemCounter = 200`，100 tick/s）
	/// </summary>
	public const float LIFE_SECONDS = 2.0f;

	/// <summary>
	/// R2GA 烘焙场景（`pak/reanim/Rake.reanim`）
	/// </summary>
	public const string ANIM_SCENE = "res://assets/reanim/battle/rake/Rake.scn";

	/// <summary>
	/// 单条动画名（Rake.reanim 没有命名动作，R2GA 统一叫 `ALL_ANIMS`）
	/// </summary>
	public static readonly StringName ANIM = "ALL_ANIMS";

	/// <summary>
	/// 挥耙时的播放倍率：原版 `mAnimRate = 20`，reanim 20 fps → 1.0
	/// </summary>
	public const float ANIM_SPEED = 1.0f;

	/// <summary>
	/// 音效（原版 `FOLEY_SWING` / `FOLEY_BONK`）
	/// </summary>
	public const string SFX_SWING = "res://pak/sounds/swing.ogg";

	public const string SFX_BONK = "res://pak/sounds/bonk.ogg";

	/// <summary>
	/// reanim 相对格子左上的落点（原版 `GridToPixelX(...) + 20`）
	/// </summary>
	public static readonly Vector2 DRAW_OFFSET = new Vector2(20.0f, 0.0f);

	public enum State
	{
		ATTRACTING,
		WAITING,
		TRIGGERED,
		DONE,
	}

	/// <summary>
	/// 所在行 / 列
	/// </summary>
	public int lane = -1;

	public int col = COL;

	public State state = State.ATTRACTING;

	private BattleManager _manager = null;

	private ReanimAnimator _animator = null;

	/// <summary>
	/// 攻击框（格子左上起算，世界坐标）
	/// </summary>
	private Rect2 _attack_rect = new Rect2();

	/// <summary>
	/// 触发后经过的秒数 / 剩余寿命
	/// </summary>
	private float _elapsed = 0.0f;

	private float _life_left = 0.0f;

	/// <summary>
	/// 这一耙是否已经结算过伤害
	/// </summary>
	private bool _damaged = false;

	/// <summary>
	/// 交给本场管理器摆到某一行；[param col] 默认第 7 列
	/// </summary>
	public void setup(BattleManager battle_manager, int row, int column = COL)
	{
		_manager = battle_manager;
		lane = row;
		col = column;
		BattleMap map = _manager != null ? _manager.get_map() : null;
		if (map != null)
		{
			Position = map.grid_to_pixel(col, lane) + DRAW_OFFSET;
			_attack_rect = new Rect2(map.grid_to_pixel(col, lane), ATTACK_SIZE);
		}
		else
		{
			_attack_rect = new Rect2(Position - DRAW_OFFSET, ATTACK_SIZE);
		}
		ZIndex = RenderLayers.row(lane, RenderLayers.ROW_GROUND);
		_build_animator();
		SetProcess(true);
	}

	public override void _Ready()
	{
		if (_animator == null)
		{
			_build_animator();
		}
	}

	/// <summary>
	/// 装 R2GA 场景并定格在首帧（原版 `mAnimRate = 0` + `PLAY_ONCE_AND_HOLD`）
	/// </summary>
	public void _build_animator()
	{
		if (_animator != null)
		{
			return;
		}
		_animator = new ReanimAnimator();
		_animator.Name = "Animator";
		if (!_animator.setup_scene(ANIM_SCENE, "Rake"))
		{
			_animator.Free();
			_animator = null;
			return;
		}
		AddChild(_animator);
		// 原版 `mAnimRate = 0`：先摆出首帧再定格，触发时只把倍率放开、不重新起播
		_animator.play(ANIM, false, ANIM_SPEED);
		_animator.set_frozen(true);
	}

	/// <summary>
	/// 出怪选行「拉客」：把本波第一只能进这一行的僵尸固定放到耙子行
	/// （原版 `PickRowForNewZombie()` 的 `RAKE_ATTRACTING → RAKE_WAITING`）
	/// </summary>
	public bool attract()
	{
		if (state != State.ATTRACTING)
		{
			return false;
		}
		state = State.WAITING;
		return true;
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		if (state == State.DONE)
		{
			return;
		}
		if (state == State.ATTRACTING || state == State.WAITING)
		{
			if (_find_zombie() != null)
			{
				_begin_swing();
			}
			return;
		}
		_elapsed += dt;
		_life_left = Mathf.Max(_life_left - dt, 0.0f);
		if (!_damaged && _reached_damage_frame())
		{
			_hit();
		}
		if (_life_left <= 0.0f)
		{
			_finish();
		}
	}

	/// <summary>
	/// 触发：起挥耙动画 + 挥耙音（原版 `mAnimRate = 20` / `FOLEY_SWING`）
	/// </summary>
	public void _begin_swing()
	{
		state = State.TRIGGERED;
		_life_left = LIFE_SECONDS;
		_elapsed = 0.0f;
		_damaged = false;
		if (_animator != null)
		{
			_animator.set_frozen(false);
		}
		_play_sfx(SFX_SWING);
	}

	/// <summary>
	/// 动画走到 80%（拿不到时长时按首帧后立刻结算）
	/// </summary>
	public bool _reached_damage_frame()
	{
		if (_animator == null)
		{
			return true;
		}
		float length = _animator.get_animation_length(ANIM);
		return length <= 0.0f || _elapsed >= length * DAMAGE_FRACTION;
	}

	/// <summary>
	/// 对框内第一只僵尸结算伤害（原版 `RakeFindZombie()` + `TakeDamage(1800, 0U)`）
	/// </summary>
	public void _hit()
	{
		_damaged = true;
		Zombie zombie = _find_zombie();
		if (zombie == null)
		{
			return;
		}
		zombie.take_damage(DamageKeys.create(DAMAGE, null, 0, DamageKeys.TYPE_NORMAL));
		_play_sfx(SFX_BONK);
	}

	/// <summary>
	/// 框内第一只可被伤害的僵尸（原版 `RakeFindZombie()`）
	/// </summary>
	public Zombie _find_zombie()
	{
		if (_manager == null)
		{
			return null;
		}
		foreach (Zombie zombie in _manager.get_zombies())
		{
			if (!GodotObject.IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			if (zombie.lane != lane || zombie.is_mowed())
			{
				continue;
			}
			if (zombie.definition != null && zombie.definition.is_bobsled())
			{
				continue;
			}
			if (_overlaps(zombie.get_zombie_rect()))
			{
				return zombie;
			}
		}
		return null;
	}

	/// <summary>
	/// 矩形相交（原版 `GetRectOverlap(...) &gt;= 0`，边贴边也算）
	/// </summary>
	public bool _overlaps(Rect2 rect)
	{
		float overlap_x = Mathf.Min(_attack_rect.End.X, rect.End.X) - Mathf.Max(_attack_rect.Position.X, rect.Position.X);
		float overlap_y = Mathf.Min(_attack_rect.End.Y, rect.End.Y) - Mathf.Max(_attack_rect.Position.Y, rect.Position.Y);
		return overlap_x >= 0.0f && overlap_y >= 0.0f;
	}

	public void _finish()
	{
		if (state == State.DONE)
		{
			return;
		}
		state = State.DONE;
		Visible = false;
		EmitSignal(SignalName.removed);
		QueueFree();
	}

	public void _play_sfx(string path)
	{
		AudioStream stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}
}
