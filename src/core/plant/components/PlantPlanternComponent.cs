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
/// 光晕照原版 `PlantInitialize()` 的 `AddAttachedParticle(mX + 40, mY + 40,
/// RENDER_LAYER_FOG + 1, PARTICLE_LANTERN_SHINE)`：
///   · `LanternShine.xml` 是**两段常驻发射器**，各 `SpawnMinActive 10` + `SystemLoops 1`，
///     即一直维持 10 颗光点（死一颗补一颗），两段只差 `ParticleSpinSpeed` 的正负；
///   · `RandomStartTime` 让每颗粒子出生时随机年龄，开场就错相；
///   · `ParticleScale 1 Bounce [.7 1]` / `ParticleAlpha .5 Bounce [.3 .5]` 是单节点区间，
///     每颗抽一个固定大小 / 亮度（不是随寿命脉动），`RandomLaunchSpin` 随机初始朝向；
///   · 层级 `FOG + 1`：在雾之上，否则夜间关卡的光晕会被 `WORLD_FOG` 盖掉。
///
/// 粒子挂在植物父节点的常驻系统上（`follow` 跟随植物位置），植物退场时 `release()`；
/// 种下播 `plantern.ogg`。
///
/// 移植自 `src/core/plant/components/plant_plantern_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantPlanternComponent : PlantBehaviorComponent
{
	public const int DEFAULT_FOG_COLS = 3;

	public const int DEFAULT_FOG_ROWS = 1;

	/// <summary>原版 `AddAttachedParticle(mX + 40, mY + 40)`：格子左上 + (40,40) = 格中心</summary>
	public static readonly Vector2 SHINE_OFFSET = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 原版 `PARTICLE_LANTERN_SHINE` 第一段（`LanternShine.xml`）：10 颗、0.6~1.2 秒、
	/// `ParticleSpinSpeed [-20 -40]`（逆时针慢转）
	/// </summary>
	public static readonly GodotDictionary LANTERN_SHINE = _make_lantern_shine(-40.0f, -20.0f);

	/// <summary>
	/// 原版 `PARTICLE_LANTERN_SHINE` 第二段：参数同上，只有 `ParticleSpinSpeed [20 40]`
	/// （顺时针），两段叠成一片双向缓转的光点
	/// </summary>
	public static readonly GodotDictionary LANTERN_SHINE_REVERSE = _make_lantern_shine(20.0f, 40.0f);

	/// <summary>
	/// 原版灯具音效（种下那一下）；光晕是常驻粒子，不再按间隔重发
	/// </summary>
	public const string PLANTERN_SOUND = "res://pak/sounds/plantern.ogg";

	private int _fog_cols = DEFAULT_FOG_COLS;

	private int _fog_rows = DEFAULT_FOG_ROWS;

	private TodParticle _shine_a = null;

	private TodParticle _shine_b = null;

	private Callable _shine_follow = default;

	private Vector2 _shine_point_last = Vector2.Zero;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_fog_cols = param("fog_cols", DEFAULT_FOG_COLS).AsInt32();
		_fog_rows = param("fog_rows", DEFAULT_FOG_ROWS).AsInt32();
	}

	public override void _Ready()
	{
		// 原版 `PlantInitialize()`：进场 `PlaySample(SOUND_PLANTERN)` + 挂 `PARTICLE_LANTERN_SHINE`
		if (plant != null && plant.find_battle_map() != null)
		{
			SoundManager.Instance.play_foley(AssetRegistry.get_audio(PLANTERN_SOUND));
		}
		_spawn_shine();
	}

	public override void _ExitTree()
	{
		_release_shine();
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		BattleMap map = plant.find_battle_map();
		if (map != null)
		{
			map.clear_fog_area(plant.col, plant.lane, _fog_cols, _fog_rows);
		}
	}

	/// <summary>
	/// 原版 `LanternShine.xml` 两段发射器共用的那一套：`SpawnMinActive 10` +
	/// `SystemLoops 1`（常驻补员）、`RandomStartTime`、区间大小 / 亮度、随机初始朝向、
	/// `RENDER_LAYER_FOG + 1`
	/// </summary>
	private static GodotDictionary _make_lantern_shine(float spin_min, float spin_max)
	{
		return new GodotDictionary
		{
			{ (Variant)"texture", (Variant)"res://pak/particles/LanternShine.png" },
			{ (Variant)"spawn_min_active", (Variant)new GodotArray { (Variant)new GodotArray { (Variant)10, (Variant)0 } } },
			{ (Variant)"loop", (Variant)true },
			{ (Variant)"system_duration", (Variant)120 },
			{ (Variant)"duration_min", (Variant)60.0f },
			{ (Variant)"duration_max", (Variant)120.0f },
			{ (Variant)"random_start_time", (Variant)true },
			{ (Variant)"random_launch_spin", (Variant)true },
			{ (Variant)"spin_min", (Variant)spin_min },
			{ (Variant)"spin_max", (Variant)spin_max },
			/* `ParticleScale 1 Bounce [.7 1]`：每颗 1 → rand[.7 1] → 1 的三角波脉动 */
			{ (Variant)"scale_range_track", (Variant)new GodotArray
				{
					(Variant)new GodotArray { (Variant)1.0f, (Variant)1.0f, (Variant)0.0f, (Variant)"bounce" },
					(Variant)new GodotArray { (Variant)0.7f, (Variant)1.0f, (Variant)1.0f },
				} },
			/* `ParticleAlpha .5 Bounce [.3 .5]`：每颗的谷值在 0.3~0.5 之间随机 */
			{ (Variant)"alpha_range_track", (Variant)new GodotArray
				{
					(Variant)new GodotArray { (Variant)0.5f, (Variant)0.5f, (Variant)0.0f, (Variant)"bounce" },
					(Variant)new GodotArray { (Variant)0.3f, (Variant)0.5f, (Variant)1.0f },
				} },
			{ (Variant)"z_index", (Variant)(RenderLayers.WORLD_FOG + 1) },
		};
	}

	/// <summary>
	/// 挂两段常驻光点（正 / 反自转）；系统随植物位置走，植物被蹦极拉起也会跟着
	/// </summary>
	public void _spawn_shine()
	{
		var parent = plant != null ? plant.get_effect_layer() : null;
		if (parent == null)
		{
			return;
		}
		_shine_point_last = _shine_point();
		_shine_follow = Callable.From(() => _shine_point());
		_shine_a = _spawn_one(parent, LANTERN_SHINE);
		_shine_b = _spawn_one(parent, LANTERN_SHINE_REVERSE);
	}

	private TodParticle _spawn_one(Node parent, GodotDictionary definition)
	{
		var copy = (GodotDictionary)definition.Duplicate();
		copy["follow"] = (Variant)_shine_follow;
		return TodParticle.spawn(parent, _shine_point_last, copy);
	}

	/// <summary>光晕中心：原版 `mX + 40, mY + 40`（植物被搬走后也跟得上）</summary>
	public Vector2 _shine_point()
	{
		if (plant != null && IsInstanceValid(plant))
		{
			_shine_point_last = plant.Position + SHINE_OFFSET;
		}
		return _shine_point_last;
	}

	private void _release_shine()
	{
		if (_shine_a != null && IsInstanceValid(_shine_a))
		{
			_shine_a.release();
		}
		_shine_a = null;
		if (_shine_b != null && IsInstanceValid(_shine_b))
		{
			_shine_b.release();
		}
		_shine_b = null;
	}
}
