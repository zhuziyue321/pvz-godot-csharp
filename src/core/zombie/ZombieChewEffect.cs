using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸啃植物的「咬合」演出：原版 `Zombie::AnimateChewSound()` / `AnimateChewEffect()`（`Lawn/Zombie.cpp`）。
///
/// 调用方是 `ZombieEatComponent`，但**不是每次掉血都调**：原版 `Zombie::Animate()` 用
/// 身体 reanim 的 `ShouldTriggerTimedEvent(0.14 / 0.68)` 判「这一帧手咬下去了」，
/// 音效 / 碎屑跟着**动画**走，伤害（每 4 tick 一口 4 点）是另一套时钟。挂错地方会让
/// 100 点/秒变成每秒 25 声。
///
/// | 啃什么 | 音效 | 变调（`mPitchRange`） | 粒子 |
/// | ------ | ---- | ---- | ---- |
/// | 普通植物 | `chomp.ogg` / `chomp2.ogg` 随机（原版 `FOLEY_CHOMP` 两个样本） | 0 | — |
/// | 坚果 / 高坚果 / 南瓜壳 / 爆炸坚果 / 巨型坚果 | `chompsoft.ogg`（`FOLEY_CHOMP_SOFT`） | 0~4 半音 | `WallnutEatSmall.xml` 坚果碎屑 |
/// | 咬死植物的最后一口（`Zombie::EatPlant()` 末尾） | `gulp.ogg`（`SOUND_GULP`） | 0 | — |
///
/// 原版 Foley 表第二列是 `mPitchRange`（随机变调半音），**不是音量**；`FOLEY_CHOMP_SOFT` 那个
/// 4 就是变调范围，音量取样本本身。
///
/// 被啃的植物每口都会 additive 闪一下白（原版 `AnimateChewEffect()` 的 `mEatenFlashCountdown`）；
/// 只有坚果一族会被 `EatPlant()` 的 `mRecentlyEatenCountdown` 顺带定住待机动画 0.5 秒
/// （原版 `Plant::AnimateNuts()`，其余植物照常晃），落到 `Plant.note_eaten()`
/// （白闪与产阳光的那份取大值，见 `模块/植物.md` §4）。
///
/// 碎屑落点照原版 `mPosX + 37` / `mPosY + 40`（`aDrawPos.mBodyY` 是绘制偏移，本项目没有，按 0），
/// 层级 = `MakeRenderOrder(RENDER_LAYER_PROJECTILE, mRow, 0)`，即同行僵尸（+30）之上 15；
/// **不挂**在僵尸身上：咬完就留在原地。
///
/// 移植自 `src/core/zombie/zombie_chew_effect.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieChewEffect : RefCounted
{
	/// <summary>
	/// 原版 `FOLEY_CHOMP`：同一 FoleyType 两个样本，随机取一个
	/// </summary>
	public static readonly Godot.Collections.Array<string> CHOMP_FOLEY = new Godot.Collections.Array<string> { "res://pak/sounds/chomp.ogg", "res://pak/sounds/chomp2.ogg" };

	/// <summary>
	/// 原版 `FOLEY_CHOMP_SOFT`（`TodFoley.cpp` 该行第二列 4 是 `mPitchRange`，变调范围 0~4 半音，
	/// 由 `SoundManager.FoleyPitchRanges` 按样本路径套用；不是 +4 dB 音量）
	/// </summary>
	public const string CHOMP_SOFT_FOLEY = "res://pak/sounds/chompsoft.ogg";

	/// <summary>
	/// 咬死植物那一口（原版 `Zombie::EatPlant()` 的 `PlaySample(SOUND_GULP)`）
	/// </summary>
	public const string GULP_FOLEY = "res://pak/sounds/gulp.ogg";

	/// <summary>
	/// 限流键：一个 FoleyType 的所有样本共用一条，几株坚果被围啃时不会糊成一片
	/// （口径见 `SoundManager.play_foley()`）
	/// </summary>
	public static readonly StringName CHOMP_GATE_KEY = "foley:chomp";

	public static readonly StringName CHOMP_SOFT_GATE_KEY = "foley:chomp_soft";

	/// <summary>
	/// 原版软啃分支的植物（`SEED_WALLNUT` / `TALLNUT` / `PUMPKINSHELL` / `EXPLODE_O_NUT` / `GIANT_WALLNUT`）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> SOFT_PLANTS = new Godot.Collections.Array<StringName>
	{
		"pvz:wall_nut",
		"pvz:tall_nut",
		"pvz:pumpkin",
		"pvz:explode_o_nut",
		"pvz:giant_wall_nut",
	};

	/// <summary>
	/// 会掉碎屑的坚果（原版 `PARTICLE_WALLNUT_EAT_SMALL` 那一支；爆炸坚果同支换红色）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> CRUMB_PLANTS = new Godot.Collections.Array<StringName>
	{
		"pvz:wall_nut",
		"pvz:tall_nut",
		"pvz:explode_o_nut",
		"pvz:giant_wall_nut",
	};

	/// <summary>
	/// 碎屑出生点（原版 `mPosX + 37, mPosY + 40`）
	/// </summary>
	public static readonly Vector2 CRUMB_OFFSET = new Vector2(37.0f, 40.0f);

	/// <summary>
	/// 碎屑层级相对僵尸的偏移（僵尸在本行 +30，投射物层 +45）
	/// </summary>
	public const int CRUMB_Z_OFFSET = 15;

	/// <summary>
	/// 爆炸坚果的碎屑染色（原版 `OverrideColor(nullptr, Color(255, 64, 64))`）
	/// </summary>
	public static readonly Color CRUMB_EXPLODE_TINT = Plant.EXPLODE_O_NUT_TINT;

	/// <summary>
	/// `particles/WallnutEatSmall.xml` 逐字段翻译；贴图 40x8 = 5 帧 × 8x8
	///
	/// `SpawnMaxLaunched 3` 是**整条系统总共只发射 3 颗**，`SpawnRate 40→0` 在前 0.1 秒就撒完，
	/// 所以按一次性 `count = 3` 落地（与 `PARTICLE_POWIE` 的处理同一口径）。
	/// 没接的只有 `Field Position X 0 [-40 10]`（发射器整体漂移，幅度几像素）。
	/// </summary>
	public static readonly GodotDictionary WALLNUT_CRUMBS = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/WallnutParticlesSmall.png" },
		{ (Variant)"cols", (Variant)5 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)5 },
		{ (Variant)"count", (Variant)3 },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"scale_min", (Variant)0.9f },
		{ (Variant)"scale_max", (Variant)1.1f },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)10.0f },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)120.0f },
		{ (Variant)"angle_min", (Variant)180.0f },
		{ (Variant)"angle_max", (Variant)210.0f },
		{ (Variant)"accel_y", (Variant)8.0f },
		{ (Variant)"spin_min", (Variant)(-1400.0f) },
		{ (Variant)"spin_max", (Variant)1400.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// 咬到一口：音效 + 碎屑 + 被啃植物闪白
	///
	/// [param plant] 这一口正对着的植物（`ZombieEatComponent._find_prey()`）；没有（咬空 /
	/// 目标刚被吃掉）也照原版播普通 chomp。
	/// </summary>
	public static void play(Zombie zombie, Plant plant)
	{
		if (zombie == null || !GodotObject.IsInstanceValid(zombie))
		{
			return;
		}
		bool chewable = plant != null && GodotObject.IsInstanceValid(plant);
		if (chewable && SOFT_PLANTS.Contains(plant.id))
		{
			// 原版 `FOLEY_CHOMP_SOFT` 表里那 4 是 `mPitchRange`（随机升 0~4 个半音），不是音量；
			// 走 `SoundManager.play_foley()` 的表查（`FoleyPitchRanges`）即可，别当 dB 传
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(CHOMP_SOFT_FOLEY),
				0.0f, CHOMP_SOFT_GATE_KEY);
		}
		else
		{
			string path = CHOMP_FOLEY[(int)(GD.Randi() % (uint)CHOMP_FOLEY.Count)];
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(path), 0.0f, CHOMP_GATE_KEY);
		}
		if (chewable)
		{
			_spawn_crumbs(zombie, plant);
			note_eaten(plant);
		}
	}

	/// <summary>
	/// 咬死植物的最后一口：原版在 `mPlantHealth &lt;= 0` 那一支 `PlaySample(SOUND_GULP)`
	/// </summary>
	public static void gulp()
	{
		SoundManager.Instance.play_sfx_with_pool(AssetRegistry.get_audio(GULP_FOLEY));
	}

	/// <summary>
	/// 被啃的植物闪白 + 停摆（原版 `mEatenFlashCountdown` / `mRecentlyEatenCountdown`）
	/// </summary>
	public static void note_eaten(Plant plant)
	{
		if (plant == null || !GodotObject.IsInstanceValid(plant) || !plant.is_alive())
		{
			return;
		}
		plant.note_eaten();
	}

	#region 内部

	/// <summary>
	/// 坚果碎屑：撒在僵尸身前、同行投射物层，不跟僵尸走
	/// </summary>
	public static void _spawn_crumbs(Zombie zombie, Plant plant)
	{
		if (!CRUMB_PLANTS.Contains(plant.id))
		{
			return;
		}
		if (!zombie.IsInsideTree())
		{
			return;
		}
		Node parent = zombie.GetParent();
		if (parent == null)
		{
			return;
		}
		GodotDictionary definition = (GodotDictionary)WALLNUT_CRUMBS.Duplicate();
		definition["z_index"] = zombie.ZIndex + CRUMB_Z_OFFSET;
		if (plant.id == Plant.EXPLODE_O_NUT_ID)
		{
			definition["tint"] = CRUMB_EXPLODE_TINT;
		}
		TodParticle.spawn(parent, zombie.Position + CRUMB_OFFSET, definition);
	}

	#endregion
}
