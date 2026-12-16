using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 坚果墙 / 高坚果 / 南瓜头：照原版 `Plant::AnimateNuts()`（南瓜头是 `AnimatePumpkin()`）的
/// 「三段裂纹脸」+ 裂纹出现那一下的大碎屑。
///
/// 原版不是换整张图，而是把 `anim_face` 轨的贴图**覆盖**掉（`SetImageOverride("anim_face", ...)`）：
///   · 血量 &lt; 2/3 → `Wallnut_cracked1`（100x100，整颗带裂纹 + 裂开的表情）；
///   · 血量 &lt; 1/3 → `Wallnut_cracked2`；
///   · 回满血（只有修改器能回）→ 撤掉覆盖，回 `Wallnut_body`。
/// 换的那一档还会在 `(mX + 40, mY + 10)` 撒一把 `PARTICLE_WALLNUT_EAT_LARGE`。
///
/// 移植口径：`Wallnut.reanim` 里整颗坚果就是 `anim_face` 这一轨（`IMAGE_REANIM_WALLNUT_BODY`、
/// 0.7 缩放 + 摇晃），`anim_idle` 是空轨（原版给高坚果留的覆盖口）。所以这里直接每帧把
/// `Anim_face` 的 `texture` 顶掉 —— 姿势 / 摇晃 / 眨眼仍由动画轨道给，位置天然对齐；
/// 动画播放器每帧都会重新写贴图，所以必须每帧重顶，和原版「override 一直挂着」等价。
///
/// 南瓜头复用同一套口径（数据表给 `crack_track = "Pumpkin_front"`、
/// 贴图 `[Pumpkin_front, Pumpkin_damage1, Pumpkin_damage3]`、`crack_particles = false`）：
/// 原版 `AnimatePumpkin()` 只有两档（`< 2/3` → damage1、`< 1/3` → damage3），且不撒碎屑。
///
/// 移植自 `src/core/plant/components/plant_nut_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantNutComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 原版 `IMAGE_REANIM_WALLNUT_BODY / CRACKED1 / CRACKED2`
	/// </summary>
	public static readonly GodotArray NUT_TEXTURES = new GodotArray
	{
		(Variant)"res://pak/reanim/Wallnut_body.png",
		(Variant)"res://pak/reanim/Wallnut_cracked1.png",
		(Variant)"res://pak/reanim/Wallnut_cracked2.png",
	};

	/// <summary>
	/// 原版覆盖的是「脸」那条轨道
	/// </summary>
	public static readonly StringName FACE_TRACK = "Anim_face";

	/// <summary>
	/// 原版 `PARTICLE_WALLNUT_EAT_LARGE`（`WallnutEatLarge.xml`）：整条系统总共 6 颗
	/// </summary>
	public static readonly GodotDictionary CRACK_PARTICLES = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/particles/WallnutParticlesLarge.png" },
		{ (Variant)"cols", (Variant)5 },
		{ (Variant)"rows", (Variant)1 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)5 },
		{ (Variant)"count", (Variant)6 },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"duration_min", (Variant)30.0f },
		{ (Variant)"duration_max", (Variant)60.0f },
		{ (Variant)"scale_min", (Variant)0.9f },
		{ (Variant)"scale_max", (Variant)1.1f },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)120.0f },
		{ (Variant)"angle_min", (Variant)180.0f },
		{ (Variant)"angle_max", (Variant)210.0f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)(-30.0f), (Variant)10.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-10.0f), (Variant)30.0f } },
		{ (Variant)"accel_y", (Variant)8.0f },
		{ (Variant)"spin_min", (Variant)(-600.0f) },
		{ (Variant)"spin_max", (Variant)600.0f },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.8f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	/// <summary>
	/// 粒子落点 `(mX + 40, mY + 10)`、层级 `mRenderOrder + 4`
	/// </summary>
	public static readonly Vector2 CRACK_PARTICLE_OFFSET = new Vector2(40.0f, 10.0f);

	public const int CRACK_PARTICLE_Z_OFFSET = 4;

	/// <summary>
	/// 当前的裂纹档（0 = 完好 / 1 = 一档 / 2 = 二档）
	/// </summary>
	private int _stage = 0;

	private bool _has_face = false;

	private Godot.Collections.Array<Texture2D> _textures = new Godot.Collections.Array<Texture2D> {  };

	/// <summary>
	/// 覆盖哪条轨道 / 碎屑落点：坚果墙是 `Anim_face` + (40, 10)，高坚果是 `Anim_idle` + 同一点
	/// </summary>
	private StringName _crack_track = FACE_TRACK;

	private Vector2 _particle_offset = CRACK_PARTICLE_OFFSET;

	private GodotDictionary _particle_definition = CRACK_PARTICLES;

	/// <summary>
	/// 换档时撒不撒碎屑：坚果撒（原版 `AnimateNuts()`），南瓜头不撒（原版 `AnimatePumpkin()` 只换图）
	/// </summary>
	private bool _spawn_particles = true;

	/// <summary>
	/// 碎屑的染色；`null` = 原色（原版 `AnimateNuts()` 只给爆炸坚果挂 `Color(255, 64, 64)`）
	/// </summary>
	private Color? _particle_tint = null;

	public override void _Ready()
	{
		// 排在 `PlantAnimator` 之后：每帧先让动画写自己的贴图，再顶掉这一帧的
		ProcessPriority = 20;
		if (plant == null || plant.animator == null)
		{
			return;
		}
		_crack_track = new StringName(param("crack_track", FACE_TRACK).AsString());
		var paths = param("crack_textures", NUT_TEXTURES);
		foreach (Variant path in paths.AsGodotArray())
		{
			_textures.Add(AssetRegistry.get_texture(path.AsString()));
		}
		var offset = param("particle_offset", CRACK_PARTICLE_OFFSET);
		if (offset.VariantType == Variant.Type.Vector2)
		{
			_particle_offset = offset.AsVector2();
		}
		var particle = param("particles", default);
		if (particle.VariantType == Variant.Type.Dictionary)
		{
			_particle_definition = particle.AsGodotDictionary();
		}
		_spawn_particles = param("crack_particles", true).AsBool();
		if (plant.id == Plant.EXPLODE_O_NUT_ID)
		{
			// 原版：爆炸坚果换档撒的那把碎屑也要乘红色
			_particle_tint = Plant.EXPLODE_O_NUT_TINT;
		}
		_has_face = plant.animator.has_track(_crack_track);
		if (!_has_face)
		{
			Log.Warn($"坚果：场景里没有 {_crack_track} 轨道，裂纹不生效");
			return;
		}
		_stage = _crack_stage();
		_apply_texture(_stage);
	}

	public override void _Process(double _delta)
	{
		if (!is_active() || !_has_face)
		{
			return;
		}
		int stage = _crack_stage();
		// 旧后端每帧都会被动画冲掉，必须每帧重顶；新版是持久覆盖，同图调用内部会直接返回
		_apply_texture(stage);
		if (stage == _stage)
		{
			return;
		}
		_stage = stage;
		if (stage > 0 && _spawn_particles)
		{
			_spawn_crack_particles();
		}
	}

	/// <summary>
	/// 原版 `AnimateNuts()` 的整数除法口径：`&lt; max / 3` → 二档，`&lt; max * 2 / 3` → 一档
	/// </summary>
	public int _crack_stage()
	{
		if (plant == null || plant.health == null)
		{
			return 0;
		}
		int maximum = plant.health.maximum;
		int current = plant.health.current;
		if (maximum <= 0)
		{
			return 0;
		}
		int second = maximum / 3;
		int first = maximum * 2 / 3;
		if (current < second)
		{
			return 2;
		}
		if (current < first)
		{
			return 1;
		}
		return 0;
	}

	/// <summary>
	/// 换档：顶贴图（0 档回原图，等于撤掉原版的 override）
	/// </summary>
	public void _apply_texture(int stage)
	{
		if (_has_face && stage >= 0 && stage < _textures.Count)
		{
			if (stage == 0)
			{
				plant.animator.clear_sprite_texture(_crack_track);
			}
			else
			{
				plant.animator.set_sprite_texture(_crack_track, _textures[stage]);
			}
		}
	}

	public void _spawn_crack_particles()
	{
		if (plant == null || !plant.IsInsideTree())
		{
			return;
		}
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var definition = (GodotDictionary)_particle_definition.Duplicate();
		definition["z_index"] = plant.ZIndex + CRACK_PARTICLE_Z_OFFSET;
		if (_particle_tint.HasValue)
		{
			definition["tint"] = _particle_tint.Value;
		}
		TodParticle.spawn(parent, plant.Position + _particle_offset, definition);
	}
}
