using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 路灯花：照原版 `Plant::UpdatePlantern()` —— 每 tick 调
/// `Board::ClearFogAroundPlant(this, 4)`，把自己周围一片雾团清成透明。
///
/// 原版 `ClearFogAroundPlant()` 的 size = 4 口径不是正方形：**列 ±3、行 ±1**
/// （`aDistX &gt; 3 || (aDistY &gt; 1 &amp;&amp; y &lt; MAX_GRID_SIZE_Y)` 才跳过），
/// 所以照数据表拆成 `fog_cols` / `fog_rows` 两个半宽，路灯花默认 (3, 1)。
///
/// 雾本身在 `BattleMap` 里按帧往回长（原版 `UpdateFog()`：清 6/tick、长 3/tick），
/// 只要路灯花还活着，这一片就一直是透的；铲掉后不到 1 秒雾就合上。
///
/// 移植自 `src/core/plant/components/plant_plantern_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantPlanternComponent : PlantBehaviorComponent
{
	public const int DEFAULT_FOG_COLS = 3;

	public const int DEFAULT_FOG_ROWS = 1;

	/// <summary>
	/// 原版 `PARTICLE_LANTERN_SHINE`（`LanternShine.xml`）：10 颗光点、0.6~1.2 秒、缓慢自转
	/// </summary>
	public static readonly GodotDictionary LANTERN_SHINE = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/LanternShine.png" },
		{ (Variant)"count_min", (Variant)10 },
		{ (Variant)"count_max", (Variant)10 },
		{ (Variant)"duration_min", (Variant)60.0f },
		{ (Variant)"duration_max", (Variant)120.0f },
		{ (Variant)"system_duration", (Variant)120 },
		{ (Variant)"radius_min", (Variant)0.0f },
		{ (Variant)"radius_max", (Variant)8.0f },
		{ (Variant)"speed_min", (Variant)0.0f },
		{ (Variant)"speed_max", (Variant)0.0f },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)1.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-40.0f) },
		{ (Variant)"spin_max", (Variant)20.0f },
		{ (Variant)"alpha_track", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)0.5f, (Variant)0.0f, (Variant)"linear" }, (Variant)new GodotArray { (Variant)0.3f, (Variant)0.5f }, (Variant)new GodotArray { (Variant)0.5f, (Variant)1.0f } } },
	};

	/// <summary>
	/// 原版灯具音效（种下那一下）；光晕是持续粒子，这里每 1.2 秒补一把
	/// </summary>
	public const string PLANTERN_SOUND = "res://pak/sounds/plantern.ogg";

	public const float SHINE_INTERVAL = 1.2f;

	private int _fog_cols = DEFAULT_FOG_COLS;

	private int _fog_rows = DEFAULT_FOG_ROWS;

	private float _shine_left = 0.0f;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_fog_cols = param("fog_cols", DEFAULT_FOG_COLS).AsInt32();
		_fog_rows = param("fog_rows", DEFAULT_FOG_ROWS).AsInt32();
	}

	public override void _Ready()
	{
		// 原版 `PlantInitialize()`：进场 `PlaySample(SOUND_PLANTERN)` + 挂 `PARTICLE_LANTERN_SHINE`
		if (plant != null && plant.find_battle_map().VariantType == Variant.Type.Object)
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(PLANTERN_SOUND));
		}
		_spawn_shine();
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		var map = plant.find_battle_map();
		if (map.VariantType == Variant.Type.Object && map.AsGodotObject().HasMethod("clear_fog_area"))
		{
			map.AsGodotObject().Call("clear_fog_area", plant.col, plant.lane, _fog_cols, _fog_rows);
		}
		_shine_left -= (float)delta;
		if (_shine_left <= 0.0f)
		{
			_spawn_shine();
		}
	}

	public void _spawn_shine()
	{
		_shine_left = SHINE_INTERVAL;
		var parent = plant != null ? plant.GetParent() : null;
		if (parent != null)
		{
			TodParticle.spawn(parent, plant.Position + new Vector2(40.0f, 40.0f), LANTERN_SHINE);
		}
	}
}
