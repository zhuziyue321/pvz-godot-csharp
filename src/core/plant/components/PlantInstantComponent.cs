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
		{ (Variant)"scale_min", (Variant)1.15f },
		{ (Variant)"scale_max", (Variant)0.9f },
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
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:131");
	}

	public override void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:139");
	}

	/// <summary>
	/// 外部强制引爆（原版 `Squish()` 里灰烬植物被压先 `DoSpecial()`）
	/// </summary>
	public void detonate()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:146");
	}

	public override void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:156");
	}

	#region 内部

	public void _play_action()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:169");
	}

	/// <summary>
	/// 冰川菇：全屏冰冻（原版 `IceZombies()`）
	/// </summary>
	public void _do_freeze()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:183");
	}

	/// <summary>
	/// 末日菇：大范围烧死 + 清格 + 弹坑（原版 `DoSpecial()` 的 `SEED_DOOMSHROOM`）
	/// </summary>
	public void _do_doom()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:196");
	}

	/// <summary>
	/// 同一格（含叠种）里除自己以外的植物全灭
	/// </summary>
	public void _kill_stacked_plants()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:217");
	}

	/// <summary>
	/// 让管理器记一个 180 秒弹坑（管理器不在时静默跳过）
	/// </summary>
	public void _request_crater()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:229");
	}

	// 待核对：返回类型拿不准，暂用 Variant
	public Variant _find_manager()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:235");
	}

	/// <summary>
	/// 全场僵尸（不分行；冰川菇打全屏）
	/// </summary>
	public Godot.Collections.Array<Zombie> _all_zombies()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:245");
	}

	/// <summary>
	/// 原版 `mBoard-&gt;ShakeBoard(3, -4)`
	/// </summary>
	public void _shake_board()
	{
		throw new NotImplementedException("TODO 移植 src/core/plant/components/plant_instant_component.gd:258");
	}

	#endregion
}
