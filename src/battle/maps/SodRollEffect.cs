using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 首周目铺草皮时从左往右滚的草皮卷：原版 `CutScene::Update()` 在
/// `TimeRollSodStart..End`（6000~8000ms）同时干三件事 ——
/// `AddReanimation(REANIM_SODROLL)` + `AddTodParticle(PARTICLE_SOD_ROLL, ...)`
/// + `PlayFoley(FOLEY_DIGGER)`（结束再 `StopFoley`）。这里把三件套收在一个临时节点里。
///
/// 1-1 只加一卷（偏移 0 / 泥点 35,348）；1-2 加两卷（0,-102 / 0,111）配泥点 (35,246)/(35,459)，
/// 1-4 也是两卷（-3,-198 / -3,203）配 (32,150)/(32,511)。偏移与泥点由关卡参数给。
///
/// 形体动画走 `assets/reanim/effects/sod_roll/SodRoll.tscn`（R2Ga 烘好的整段 `ALL_ANIMS`，
/// 1.958s = 原版 24fps × 47 帧），不再在脚本里存逐帧数组；草的揭示时长由关卡给，
/// 所以用 `speed = 动画长度 / seconds` 把整段压 / 拉到同一条时间轴上。
///
/// 层级：挂在 `BattleMap` 的 `Terrain`（草皮揭示层）上，画在揭示图之上；
/// 原版是 RENDER_LAYER_ZOMBIE 的前后两层，本关此刻场上还没有实体，视觉等价。
///
/// 移植自 `src/battle/maps/sod_roll_effect.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SodRollEffect : Node2D
{
	/// <summary>烘好的整段动画（原版 `SodRoll.reanim`）</summary>
	public const string SCENE = "res://assets/reanim/effects/sod_roll/SodRoll.tscn";

	/// <summary>场景里唯一那条动画的名字（R2Ga 的约定）</summary>
	public const string ANIMATION = "ALL_ANIMS";

	/// <summary>场景里那条动画的长度（秒）；`seconds` 不同就按比例改播放速率</summary>
	public const float ANIMATION_LENGTH = 1.958333f;

	/// <summary>
	/// 原版 `FOLEY_DIGGER` = `SOUND_DIGGER_ZOMBIE`（TodFoley.cpp）
	/// </summary>
	public const string DIGGER_FOLEY = "res://pak/sounds/digger_zombie.ogg";

	/// <summary>
	/// 原版 `AddTodParticle(35, 348, ..., PARTICLE_SOD_ROLL)`
	/// </summary>
	public static readonly Vector2 PARTICLE_ORIGIN = new Vector2(35.0f, 348.0f);

	/// <summary>
	/// `pak/particles/SodRoll.xml` 逐字段翻译（SpawnRate 200→100/s、SystemPosition 0→740/30→0）
	/// </summary>
	public static readonly GodotDictionary SOD_ROLL_DIRT = new GodotDictionary
	{
		{ (Variant)"texture", (Variant)"res://pak/images/dirtsmall.png" },
		{ (Variant)"cols", (Variant)8 },
		{ (Variant)"rows", (Variant)2 },
		{ (Variant)"row", (Variant)0 },
		{ (Variant)"frames", (Variant)8 },
		{ (Variant)"spawn_rate", (Variant)200.0f },
		{ (Variant)"spawn_rate_end", (Variant)100.0f },
		{ (Variant)"system_duration", (Variant)200 },
		{ (Variant)"duration_min", (Variant)10 },
		{ (Variant)"duration_max", (Variant)25 },
		{ (Variant)"scale_min", (Variant)0.7f },
		{ (Variant)"scale_max", (Variant)0.9f },
		{ (Variant)"speed_min", (Variant)100.0f },
		{ (Variant)"speed_max", (Variant)100.0f },
		{ (Variant)"angle_min", (Variant)90.0f },
		{ (Variant)"angle_max", (Variant)180.0f },
		{ (Variant)"box_x", (Variant)new GodotArray { (Variant)0.0f, (Variant)25.0f, (Variant)0.0f, (Variant)1.0f } },
		{ (Variant)"box_y", (Variant)new GodotArray { (Variant)(-130.0f), (Variant)0.0f, (Variant)(-100.0f), (Variant)0.0f } },
		{ (Variant)"friction_x", (Variant)0.05f },
		{ (Variant)"friction_y", (Variant)0.05f },
		{ (Variant)"accel_x", (Variant)0.0f },
		{ (Variant)"accel_y", (Variant)10.0f },
		{ (Variant)"system_position_x", (Variant)new GodotArray { (Variant)0.0f, (Variant)740.0f } },
		{ (Variant)"system_position_y", (Variant)new GodotArray { (Variant)30.0f, (Variant)0.0f } },
		{ (Variant)"random_launch_spin", (Variant)true },
		{ (Variant)"spin_min", (Variant)(-1720.0f) },
		{ (Variant)"spin_max", (Variant)1720.0f },
		{ (Variant)"particle_alpha_fade_from", (Variant)0.7f },
		{ (Variant)"alpha_fade_from", (Variant)0.8f },
	};

	private ReanimAnimator _animator = null;

	private float _elapsed = 0.0f;

	private float _seconds = 2.0f;

	private Vector2 _offset = Vector2.Zero;

	private Vector2 _particle_origin = PARTICLE_ORIGIN;

	private AudioStreamPlayer _player = null;

	private bool _finished = false;

	/// <summary>
	/// 建节点并立刻开播；调用方不用管回收（结束 / 离树都自清）
	///
	/// [param offset] 原版 `AddReanimation` 的落点（1-2 / 1-4 各卷的上下偏移）
	/// [param particle_origin] 原版 `AddTodParticle` 的落点（每卷一份泥点）
	/// </summary>
	public static SodRollEffect spawn(Node parent, float seconds, Variant offset = default, Variant particle_origin = default)
	{
		if (parent == null)
		{
			return null;
		}
		var effect = new SodRollEffect();
		effect.Name = "SodRoll";
		effect._offset = offset.VariantType == Variant.Type.Nil ? Vector2.Zero : offset.AsVector2();
		effect._particle_origin = particle_origin.VariantType == Variant.Type.Nil ? PARTICLE_ORIGIN : particle_origin.AsVector2();
		parent.AddChild(effect);
		effect.start(seconds);
		return effect;
	}

	public override void _Ready()
	{
		_animator = new ReanimAnimator();
		_animator.Name = "Anim";
		// 烘好的轨道是原版左上角坐标，整段动画落在本节点原点；每卷的偏移加在根上
		_animator.Position = _offset;
		AddChild(_animator);
		_animator.setup_scene(SCENE, "草皮卷");
	}

	/// <summary>
	/// 与草皮揭示同一条时间轴：整段动画按 `秒数` 压 / 拉
	/// </summary>
	public void start(float seconds)
	{
		if (_finished)
		{
			return;
		}
		_seconds = Mathf.Max(seconds, 0.01f);
		if (_animator != null)
		{
			_animator.play(ANIMATION, false, ANIMATION_LENGTH / _seconds);
		}
		_player = SoundManager.Instance.play_sfx_looped(AssetRegistry.get_audio(DIGGER_FOLEY));
		TodParticle.spawn(this, _particle_origin, SOD_ROLL_DIRT);
		SetProcess(true);
	}

	public override void _Process(double delta)
	{
		_elapsed += (float)delta;
		if (_elapsed >= _seconds)
		{
			_finish();
		}
	}

	public void _finish()
	{
		if (_finished)
		{
			return;
		}
		_finished = true;
		SetProcess(false);
		if (_animator != null && IsInstanceValid(_animator))
		{
			_animator.stop();
			_animator.Visible = false;
		}
		SoundManager.Instance.stop_sfx_looped(_player);
		_player = null;
		QueueFree();
	}

	public override void _ExitTree()
	{
		// 中途退关 / 重开地图时也别把 digger 循环音留在 SoundManager 上
		SoundManager.Instance.stop_sfx_looped(_player);
		_player = null;
	}
}
