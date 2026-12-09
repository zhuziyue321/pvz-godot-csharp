using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一次性范围植物：冰川菇（`BEHAVIOR_FREEZE_BOMB`）与末日菇（`BEHAVIOR_DOOM`）。
///
/// 共同点：种下就进入 `STATE_DOINGSPECIAL`，`mDoSpecialCountdown = 100`（1 秒）后结算，然后自己消失。
///   · 冰川菇（原版 `DoSpecial()` 的 `SEED_ICESHROOM`）：`FOLEY_FROZEN` + `IceZombies()` +
///     `PARTICLE_ICE_TRAP`（全屏白闪 + 40 颗雪花），每个僵尸 `HitIceTrap()`（冰冻 4~6 秒 + 20 伤害）。
///   · 末日菇（原版 `UpdateDoomShroom()` + `DoSpecial()`）：播 `anim_explode`（23 fps）+ 倒吸气音，
///     到点 `SOUND_DOOMSHROOM`、半径 250 / 上下各 3 行烧死、清掉本格其它植物、留 180 秒弹坑、
///     `PARTICLE_DOOM`、`ShakeBoard(3, -4)`。
///
/// 弹坑记在 `BattleManager`（`add_crater()`）；本组件只负责发请求。
///
/// 移植自 `src/core/plant/components/plant_instant_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantInstantComponent : PlantBehaviorComponent
{
	public const float FUSE_SECONDS = 1.0f;

	/// <summary>
	/// 原版 `UpdateDoomShroom()`：`anim_explode` 的 `mAnimRate = 23.0f`
	/// </summary>
	public const float DOOM_ANIM_FPS = 23.0f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `SOUND_DOOMSHROOM` / `FOLEY_FROZEN` / 倒吸气
	/// </summary>
	public const string DOOM_SOUND = "res://pak/sounds/doomshroom.ogg";

	public const string REVERSE_EXPLOSION_SOUND = "res://pak/sounds/reverse_explosion.ogg";

	public const string FROZEN_SOUND = "res://pak/sounds/frozen.ogg";

	/// <summary>
	/// 末日菇半径 / 跨行（原版 `KillAllZombiesInRadius(mRow, x, y, 250, 3, true, ...)`）
	/// </summary>
	public const float DOOM_RADIUS = 250.0f;

	public const int DOOM_ROW_RANGE = 3;

	/// <summary>
	/// 弹坑存在时长（原版 `mGridItemCounter = 18000` tick）
	/// </summary>
	public const float CRATER_SECONDS = 180.0f;

	/// <summary>
	/// 冰冻结界：冰封 4~6 秒（原版 `HitIceTrap()`：没被减速 400~600 tick，已被减速 300~400）
	/// </summary>
	public const float FREEZE_SECONDS_MIN = 4.0f;

	public const float FREEZE_SECONDS_MAX = 6.0f;

	public const float FREEZE_SECONDS_CHILLED_MIN = 3.0f;

	public const float FREEZE_SECONDS_CHILLED_MAX = 4.0f;

	/// <summary>
	/// 原版 `HitIceTrap()` 每次 20 伤害（`TakeDamage(20, 1U)`）
	/// </summary>
	public const int ICE_DAMAGE = 20;

	/// <summary>
	/// `IceTrap.xml`：全屏白闪（原版 `FullScreen 1`，这里用 1600 倍白像素等效铺满）
	/// </summary>
	public static readonly GodotDictionary ICE_FLASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/WhitePixel.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)30.0f },
		{ (Variant)"system_duration", (Variant)30 },
		{ (Variant)"scale_min", (Variant)1600.0f },
		{ (Variant)"scale_max", (Variant)1600.0f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"tint", (Variant)new Color(0.5f, 1.0f, 1.0f) },
	};

	/// <summary>
	/// `IceTrap.xml` 的雪花：40 颗、半径 200 内向外飞、0.4 秒
	/// </summary>
	public static readonly GodotDictionary ICE_SNOWFLAKES = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/SnowFlakes.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count_min", (Variant)40 },
		{ (Variant)"count_max", (Variant)40 },
		{ (Variant)"duration", (Variant)40.0f },
		{ (Variant)"system_duration", (Variant)40 },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)200.0f },
		{ (Variant)"speed_min", (Variant)200.0f },
		{ (Variant)"speed_max", (Variant)200.0f },
		{ (Variant)"random_angle", (Variant)true },
		{ (Variant)"accel_y", (Variant)5.0f },
		{ (Variant)"scale_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.3f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.5f, (Variant)0.1f }, (Variant)new GodotArray { (Variant)1.5f, (Variant)0.7f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.8f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-600.0f) },
		{ (Variant)"spin_max", (Variant)600.0f },
	};

	/// <summary>
	/// `Doom.xml` 的主体（简化成 3 个发射器：茎 / 底座 / 蘑菇云，加「轰」字与全屏橙闪）
	/// </summary>
	public static readonly GodotDictionary DOOM_STEM = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/DoomShroom_Explosion_Stem.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)150.0f },
		{ (Variant)"system_duration", (Variant)400 },
		/* `ParticleScale 1.15 .9`：整段寿命从 1.15 缩到 .9；`ParticleStretch .6 1` 压 Y 轴 */
		{ (Variant)"scale_start_min", (Variant)1.15f },
		{ (Variant)"scale_start_max", (Variant)1.15f },
		{ (Variant)"scale_min", (Variant)0.9f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"stretch_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.6f, (Variant)0.0f }, (Variant)new GodotArray { (Variant)1.0f, (Variant)1.0f } } },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.9f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
	};

	public static readonly GodotDictionary DOOM_BASE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/DoomShroom_Explosion_Base.png" },
		{ (Variant)"cols", (Variant)3 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)3 },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)150.0f },
		{ (Variant)"system_duration", (Variant)400 },
	};

	public static readonly GodotDictionary DOOM_CAP = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/DoomShroom_Explosion_Top.png" },
		{ (Variant)"count_min", (Variant)12 },
		{ (Variant)"count_max", (Variant)16 },
		{ (Variant)"duration", (Variant)150.0f },
		{ (Variant)"system_duration", (Variant)400 },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-90.0f), (Variant)90.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-160.0f), (Variant)(-60.0f) } },
		{ (Variant)"scale_min", (Variant)0.5f },
		{ (Variant)"scale_max", (Variant)0.8f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.9f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-300.0f) },
		{ (Variant)"spin_max", (Variant)300.0f },
	};

	public static readonly GodotDictionary DOOM_WORD = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/Doom.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)150.0f },
		{ (Variant)"system_duration", (Variant)400 },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)1.0f, (Variant)0.9f }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
	};

	public static readonly GodotDictionary DOOM_FLASH = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/WhitePixel.png" },
		{ (Variant)"count", (Variant)1 },
		{ (Variant)"duration", (Variant)50.0f },
		{ (Variant)"system_duration", (Variant)50 },
		{ (Variant)"scale_min", (Variant)1600.0f },
		{ (Variant)"scale_max", (Variant)1600.0f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)1.0f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.0f, (Variant)1.0f } } },
		{ (Variant)"tint", (Variant)new Color(1.0f, 0.45f, 0.2f) },
	};

	public enum Kind
	{
		FREEZE,
		DOOM,
	}

	private Kind _kind = Kind.FREEZE;

	private float _countdown = FUSE_SECONDS;

	private bool _triggered = false;

	private RandomNumberGenerator _rng;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_kind = definition != null && definition.behavior == PlantDef.BEHAVIOR_DOOM
				? Kind.DOOM : Kind.FREEZE;
		_countdown = param("fuse", FUSE_SECONDS).AsSingle();
		if (_rng == null)
		{
			_rng = new RandomNumberGenerator();
		}
		_rng.Randomize();
	}

	public override void _Ready()
	{
		if (_kind == Kind.DOOM)
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(REVERSE_EXPLOSION_SOUND));
			Callable.From(_play_action).CallDeferred();
		}
	}

	/// <summary>
	/// 外部强制引爆（原版 `Squish()` 里灰烬植物被压先 `DoSpecial()`）
	/// </summary>
	public void detonate()
	{
		if (_triggered)
		{
			return;
		}
		_triggered = true;
		if (_kind == Kind.DOOM)
		{
			_do_doom();
		}
		else
		{
			_do_freeze();
		}
	}

	public override void _Process(double delta)
	{
		if (!is_active() || _triggered)
		{
			return;
		}
		_countdown -= (float)delta;
		if (_countdown <= 0.0f)
		{
			_triggered = true;
			if (_kind == Kind.DOOM)
			{
				_do_doom();
			}
			else
			{
				_do_freeze();
			}
		}
	}

	#region 内部

	public void _play_action()
	{
		if (!is_active() || plant.animator == null || definition == null)
		{
			return;
		}
		var anim_name = definition.get_animation_name("explode");
		if (anim_name == new StringName(""))
		{
			return;
		}
		float length = plant.animator.get_animation_length(anim_name);
		float speed = DOOM_ANIM_FPS / REANIM_FPS;
		if (length > 0.0f && _countdown > 0.0f)
		{
			speed = length / _countdown;
		}
		plant.play_animation(anim_name, false, speed);
	}

	/// <summary>
	/// 冰川菇：全屏冰冻（原版 `IceZombies()`）
	/// </summary>
	public void _do_freeze()
	{
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(FROZEN_SOUND));
		var parent = plant.GetParent();
		var center = plant.Position + new Vector2(40.0f, 40.0f);
		if (parent != null)
		{
			TodParticle.spawn(parent, center, ICE_FLASH);
			TodParticle.spawn(parent, center, ICE_SNOWFLAKES);
		}
		foreach (Zombie zombie in _all_zombies())
		{
			zombie.hit_ice_trap();
		}
		// 原版 `IceZombies()` 还写 `mBoard->mIceTrapCounter = 300`：冰冻这 3 秒里
		//   ① 最后一波的池子 / 空投补怪整支跳过（`SpawnZombiesFromPool/Sky` 开头就 return）；
		//   ② 水面时间轴停帧（`Board::Update()` 的 `!mIceTrapCounter` 门）；
		//   ③ 走进水格的僵尸不进水，改在冰面上冻住（`Zombie::CheckForPool()` 的冰封分支）。
		// 计时只有一份、在 `BattleManager`；管理器不是植物的祖先（地图是它的兄弟节点），
		// 所以走地图转一手（`BattleMap.note_ice_freeze()`），别在这里另记一份。
		BattleMap map = plant != null ? plant.find_battle_map() : null;
		if (map != null)
		{
			map.note_ice_freeze(3.0f);
		}
		plant.die();
	}

	/// <summary>
	/// 末日菇：大范围烧死 + 清格 + 弹坑（原版 `DoSpecial()` 的 `SEED_DOOMSHROOM`）
	/// </summary>
	public void _do_doom()
	{
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(DOOM_SOUND));
		var center = plant.Position + new Vector2(40.0f, 40.0f);
		foreach (Zombie zombie in get_zombies_in_radius(center, DOOM_RADIUS, DOOM_ROW_RANGE,
				DamageRangeFlags.ALL))
		{
			zombie.apply_burn(plant);
		}
		// 原版 `KillAllZombiesInRadius()` 末尾：圆心格 ±3 格内的梯子一起拆
		Ladder.die_in_area(plant, plant.lane, plant.col, DOOM_ROW_RANGE);
		// 原版 `KillAllPlantsNearDoom()`：同一格里的其它植物一起没
		_kill_stacked_plants();
		var parent = plant.GetParent();
		if (parent != null)
		{
			TodParticle.spawn(parent, center, DOOM_FLASH);
			TodParticle.spawn(parent, center + new Vector2(0.0f, -75.0f), DOOM_STEM);
			TodParticle.spawn(parent, center + new Vector2(-4.0f, 10.0f), DOOM_BASE);
			TodParticle.spawn(parent, center + new Vector2(0.0f, -60.0f), DOOM_CAP);
			TodParticle.spawn(parent, center + new Vector2(0.0f, -20.0f), DOOM_WORD);
		}
		_shake_board();
		_request_crater();
		plant.die();
	}

	/// <summary>
	/// 同一格（含叠种）里除自己以外的植物全灭
	/// </summary>
	public void _kill_stacked_plants()
	{
		var parent = plant.GetParent();
		if (parent == null)
		{
			return;
		}
		foreach (Node child in parent.GetChildren())
		{
			var other = child as Plant;
			if (other != null && other != plant && other.is_alive()
					&& other.lane == plant.lane && other.col == plant.col)
			{
				other.die();
			}
		}
	}

	/// <summary>
	/// 让管理器记一个 180 秒弹坑（管理器不在时静默跳过）
	/// </summary>
	public void _request_crater()
	{
		var manager = _find_manager();
		if (manager != null)
		{
			manager.add_crater(plant.lane, plant.col, CRATER_SECONDS);
		}
	}

	/// <summary>往上找战斗管理器（植物挂在 `BattleMap.get_lawn()` 下）；不在战场里返回 null</summary>
	public BattleManager _find_manager()
	{
		Node node = plant;
		while (node != null)
		{
			if (node is BattleManager manager)
			{
				return manager;
			}
			node = node.GetParent();
		}
		return null;
	}

	/// <summary>
	/// 全场僵尸（不分行；冰川菇打全屏）
	/// </summary>
	public Godot.Collections.Array<Zombie> _all_zombies()
	{
		var out_zombies = new Godot.Collections.Array<Zombie> {  };
		var parent = plant != null ? plant.GetParent() : null;
		if (parent == null)
		{
			return out_zombies;
		}
		foreach (Node child in parent.GetChildren())
		{
			var zombie = child as Zombie;
			if (zombie != null && zombie.is_alive() && zombie.is_zombie_side())
			{
				out_zombies.Add(zombie);
			}
		}
		return out_zombies;
	}

	/// <summary>
	/// 原版 `mBoard-&gt;ShakeBoard(3, -4)`
	/// </summary>
	public void _shake_board()
	{
		if (plant != null && plant.GetViewport()?.GetCamera2D() is BattleCamera camera)
		{
			camera.shake(new Vector2(3.0f, -4.0f));
		}
	}

	#endregion
}
