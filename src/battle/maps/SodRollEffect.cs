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
/// 逐帧数据导出自 `pak/reanim/SodRoll.reanim`（24fps × 48 帧 = 2 秒，与草皮揭示同步）：
///   [x, y, sx, sy, kx]，x/y = 原版左上角（reanim 的 pivot 平移使旋转/缩放绕左上角，
///   与 `loadbar_reanim_data.gd` 同口径），kx = 角度（度），Godot 用 `deg_to_rad()`。
///   `.reanim` 运行时读不到（未进包），所以数据留在脚本常量里；本文件不手改，
///   改动画就重新导出这两个数组。
///
/// 层级：挂在 `BattleMap` 的 `Terrain`（草皮揭示层）上，画在揭示图之上；
/// 原版是 RENDER_LAYER_ZOMBIE 的前后两层，本关此刻场上还没有实体，视觉等价。
///
/// 移植自 `src/battle/maps/sod_roll_effect.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SodRollEffect : Node2D
{
	public const string BODY_TEXTURE = "res://pak/reanim/SodRoll.png";

	public const string CAP_TEXTURE = "res://pak/reanim/SodRollCap.png";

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

	public const int FRAME_COUNT = 48;

	/// <summary>
	/// SodRoll 轨道：sy 首帧给 0.8、后续缺省沿用（脚本里显式写全）
	/// </summary>
	public static readonly GodotArray BODY_FRAMES = new GodotArray
	{
		(Variant)new GodotArray { (Variant)10.3f, (Variant)244.0f, (Variant)0.8f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)26.5f, (Variant)244.4f, (Variant)0.788f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)42.6f, (Variant)244.9f, (Variant)0.775f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)58.8f, (Variant)245.3f, (Variant)0.763f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)75, (Variant)245.7f, (Variant)0.75f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)91.1f, (Variant)246.1f, (Variant)0.738f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)107.3f, (Variant)246.6f, (Variant)0.725f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)123.4f, (Variant)247, (Variant)0.713f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)139.6f, (Variant)247.4f, (Variant)0.7f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)155.7f, (Variant)247.8f, (Variant)0.688f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)171.9f, (Variant)248.3f, (Variant)0.675f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)188.1f, (Variant)248.7f, (Variant)0.663f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)204.2f, (Variant)249.1f, (Variant)0.65f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)220.4f, (Variant)249.5f, (Variant)0.638f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)236.5f, (Variant)250, (Variant)0.625f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)252.7f, (Variant)250.4f, (Variant)0.613f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)268.8f, (Variant)250.8f, (Variant)0.6f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)285, (Variant)251.2f, (Variant)0.588f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)301.2f, (Variant)251.6f, (Variant)0.575f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)317.3f, (Variant)252.1f, (Variant)0.563f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)333.5f, (Variant)252.5f, (Variant)0.55f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)349.6f, (Variant)252.9f, (Variant)0.538f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)365.8f, (Variant)253.3f, (Variant)0.525f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)382, (Variant)253.8f, (Variant)0.513f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)398.1f, (Variant)254.2f, (Variant)0.5f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)414.3f, (Variant)254.6f, (Variant)0.488f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)430.4f, (Variant)255, (Variant)0.475f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)446.6f, (Variant)255.5f, (Variant)0.463f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)462.7f, (Variant)255.9f, (Variant)0.45f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)478.9f, (Variant)256.3f, (Variant)0.438f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)495, (Variant)256.7f, (Variant)0.425f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)511.2f, (Variant)257.2f, (Variant)0.413f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)527.4f, (Variant)257.6f, (Variant)0.4f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)543.5f, (Variant)258, (Variant)0.388f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)559.6f, (Variant)258.4f, (Variant)0.375f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)575.8f, (Variant)258.8f, (Variant)0.363f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)592, (Variant)259.3f, (Variant)0.35f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)608.1f, (Variant)259.7f, (Variant)0.338f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)624.3f, (Variant)260.1f, (Variant)0.325f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)640.5f, (Variant)260.5f, (Variant)0.313f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)656.6f, (Variant)261, (Variant)0.3f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)672.8f, (Variant)261.4f, (Variant)0.288f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)688.9f, (Variant)261.8f, (Variant)0.275f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)705.1f, (Variant)262.2f, (Variant)0.263f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)721.3f, (Variant)262.7f, (Variant)0.25f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)737.4f, (Variant)263.1f, (Variant)0.238f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)753.6f, (Variant)263.5f, (Variant)0.225f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)769.7f, (Variant)263.9f, (Variant)0.213f, (Variant)0.8f, (Variant)0 },
	};

	/// <summary>
	/// SodRollCap 轨道：kx=ky、sx=sy，逐帧照抄
	/// </summary>
	public static readonly GodotArray CAP_FRAMES = new GodotArray
	{
		(Variant)new GodotArray { (Variant)7.3f, (Variant)326.7f, (Variant)0.8f, (Variant)0.8f, (Variant)0 },
		(Variant)new GodotArray { (Variant)30, (Variant)322.2f, (Variant)0.787f, (Variant)0.787f, (Variant)12.0f },
		(Variant)new GodotArray { (Variant)54.7f, (Variant)319, (Variant)0.774f, (Variant)0.774f, (Variant)26.1f },
		(Variant)new GodotArray { (Variant)81.5f, (Variant)317.8f, (Variant)0.761f, (Variant)0.761f, (Variant)42.3f },
		(Variant)new GodotArray { (Variant)109.2f, (Variant)320, (Variant)0.749f, (Variant)0.749f, (Variant)60.4f },
		(Variant)new GodotArray { (Variant)136.7f, (Variant)326.5f, (Variant)0.737f, (Variant)0.737f, (Variant)80.5f },
		(Variant)new GodotArray { (Variant)161.8f, (Variant)337.5f, (Variant)0.724f, (Variant)0.724f, (Variant)102.3f },
		(Variant)new GodotArray { (Variant)182.5f, (Variant)352.4f, (Variant)0.711f, (Variant)0.711f, (Variant)126.3f },
		(Variant)new GodotArray { (Variant)196.8f, (Variant)368.8f, (Variant)0.699f, (Variant)0.699f, (Variant)152.2f },
		(Variant)new GodotArray { (Variant)203.5f, (Variant)383.6f, (Variant)0.687f, (Variant)0.687f, (Variant)180.0f },
		(Variant)new GodotArray { (Variant)203.7f, (Variant)392.6f, (Variant)0.674f, (Variant)0.674f, (Variant)209.6f },
		(Variant)new GodotArray { (Variant)201, (Variant)392.7f, (Variant)0.662f, (Variant)0.662f, (Variant)241.2f },
		(Variant)new GodotArray { (Variant)200.9f, (Variant)382.6f, (Variant)0.65f, (Variant)0.65f, (Variant)274.3f },
		(Variant)new GodotArray { (Variant)209.2f, (Variant)364.7f, (Variant)0.636f, (Variant)0.636f, (Variant)309.4f },
		(Variant)new GodotArray { (Variant)229.8f, (Variant)345.4f, (Variant)0.624f, (Variant)0.624f, (Variant)346.4f },
		(Variant)new GodotArray { (Variant)261.7f, (Variant)333, (Variant)0.612f, (Variant)0.612f, (Variant)384.8f },
		(Variant)new GodotArray { (Variant)298.8f, (Variant)333.7f, (Variant)0.599f, (Variant)0.599f, (Variant)425.2f },
		(Variant)new GodotArray { (Variant)330.7f, (Variant)348.5f, (Variant)0.587f, (Variant)0.587f, (Variant)467.0f },
		(Variant)new GodotArray { (Variant)348.5f, (Variant)370.9f, (Variant)0.574f, (Variant)0.574f, (Variant)510.7f },
		(Variant)new GodotArray { (Variant)350.4f, (Variant)388.6f, (Variant)0.562f, (Variant)0.562f, (Variant)555.5f },
		(Variant)new GodotArray { (Variant)343.8f, (Variant)391.1f, (Variant)0.549f, (Variant)0.549f, (Variant)602.2f },
		(Variant)new GodotArray { (Variant)342.8f, (Variant)376.6f, (Variant)0.537f, (Variant)0.537f, (Variant)650.1f },
		(Variant)new GodotArray { (Variant)358.9f, (Variant)354.4f, (Variant)0.524f, (Variant)0.524f, (Variant)699.7f },
		(Variant)new GodotArray { (Variant)392.1f, (Variant)340.6f, (Variant)0.512f, (Variant)0.512f, (Variant)750.3f },
		(Variant)new GodotArray { (Variant)430, (Variant)345.7f, (Variant)0.5f, (Variant)0.5f, (Variant)802.5f },
		(Variant)new GodotArray { (Variant)455.3f, (Variant)366.5f, (Variant)0.487f, (Variant)0.487f, (Variant)855.6f },
		(Variant)new GodotArray { (Variant)460.5f, (Variant)386.7f, (Variant)0.475f, (Variant)0.475f, (Variant)909.8f },
		(Variant)new GodotArray { (Variant)454.3f, (Variant)389.8f, (Variant)0.462f, (Variant)0.462f, (Variant)965.2f },
		(Variant)new GodotArray { (Variant)455.6f, (Variant)373.7f, (Variant)0.449f, (Variant)0.449f, (Variant)1021.6f },
		(Variant)new GodotArray { (Variant)477.3f, (Variant)353.2f, (Variant)0.437f, (Variant)0.437f, (Variant)1078.9f },
		(Variant)new GodotArray { (Variant)513.5f, (Variant)347.8f, (Variant)0.424f, (Variant)0.424f, (Variant)1136.9f },
		(Variant)new GodotArray { (Variant)544.7f, (Variant)362.1f, (Variant)0.412f, (Variant)0.412f, (Variant)1195.3f },
		(Variant)new GodotArray { (Variant)556.6f, (Variant)382.7f, (Variant)0.4f, (Variant)0.4f, (Variant)1254.7f },
		(Variant)new GodotArray { (Variant)553.7f, (Variant)389.8f, (Variant)0.387f, (Variant)0.387f, (Variant)1314.4f },
		(Variant)new GodotArray { (Variant)554.6f, (Variant)377.8f, (Variant)0.374f, (Variant)0.374f, (Variant)1374.3f },
		(Variant)new GodotArray { (Variant)573.8f, (Variant)359.7f, (Variant)0.362f, (Variant)0.362f, (Variant)1434.7f },
		(Variant)new GodotArray { (Variant)606.8f, (Variant)354.2f, (Variant)0.349f, (Variant)0.349f, (Variant)1494.9f },
		(Variant)new GodotArray { (Variant)635.7f, (Variant)366.1f, (Variant)0.337f, (Variant)0.337f, (Variant)1555.1f },
		(Variant)new GodotArray { (Variant)648.2f, (Variant)383.1f, (Variant)0.325f, (Variant)0.325f, (Variant)1615.2f },
		(Variant)new GodotArray { (Variant)648.6f, (Variant)388.8f, (Variant)0.312f, (Variant)0.312f, (Variant)1674.9f },
		(Variant)new GodotArray { (Variant)652.8f, (Variant)379.3f, (Variant)0.3f, (Variant)0.3f, (Variant)1733.8f },
		(Variant)new GodotArray { (Variant)671, (Variant)365.3f, (Variant)0.287f, (Variant)0.287f, (Variant)1792.5f },
		(Variant)new GodotArray { (Variant)699.5f, (Variant)360.6f, (Variant)0.274f, (Variant)0.274f, (Variant)1849.9f },
		(Variant)new GodotArray { (Variant)725.8f, (Variant)368.4f, (Variant)0.262f, (Variant)0.262f, (Variant)1906.3f },
		(Variant)new GodotArray { (Variant)741.4f, (Variant)380.9f, (Variant)0.25f, (Variant)0.25f, (Variant)1961.7f },
		(Variant)new GodotArray { (Variant)748, (Variant)387.7f, (Variant)0.237f, (Variant)0.237f, (Variant)2015.3f },
		(Variant)new GodotArray { (Variant)753.9f, (Variant)384.9f, (Variant)0.225f, (Variant)0.225f, (Variant)2067.5f },
		(Variant)new GodotArray { (Variant)766.4f, (Variant)376.5f, (Variant)0.212f, (Variant)0.212f, (Variant)2117.4f },
	};

	private Sprite2D _body = null;

	private Sprite2D _cap = null;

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
		_body = _make_sprite("SodRoll", BODY_TEXTURE);
		_cap = _make_sprite("SodRollCap", CAP_TEXTURE);
	}

	public Sprite2D _make_sprite(string node_name, string texture_path)
	{
		var sprite = new Sprite2D();
		sprite.Name = node_name;
		sprite.Texture = AssetRegistry.get_texture(texture_path);
		// reanim 的 x/y 是左上角，旋转/缩放也绕左上角（见文件头）
		sprite.Centered = false;
		AddChild(sprite);
		return sprite;
	}

	/// <summary>
	/// 与草皮揭示同一条时间轴：秒数由关卡参数给，帧位置按比例取（24fps 的 48 帧）
	/// </summary>
	public void start(float seconds)
	{
		if (_finished)
		{
			return;
		}
		_seconds = Mathf.Max(seconds, 0.01f);
		_apply_frame(0.0f);
		_player = SoundManager.Instance.play_sfx_looped(AssetRegistry.get_audio(DIGGER_FOLEY));
		TodParticle.spawn(this, _particle_origin, SOD_ROLL_DIRT);
		SetProcess(true);
	}

	public override void _Process(double delta)
	{
		_elapsed += (float)delta;
		float t = Mathf.Clamp(_elapsed / _seconds, 0.0f, 1.0f);
		_apply_frame(t);
		if (t >= 1.0f)
		{
			_finish();
		}
	}

	public void _apply_frame(float t)
	{
		float cursor = t * (float)(FRAME_COUNT - 1);
		int index = Math.Min((int)cursor, FRAME_COUNT - 2);
		float weight = cursor - (float)index;
		_apply_track(_body, BODY_FRAMES, index, weight);
		_apply_track(_cap, CAP_FRAMES, index, weight);
	}

	public void _apply_track(Sprite2D sprite, GodotArray frames, int index, float weight)
	{
		if (sprite == null)
		{
			return;
		}
		GodotArray a = (GodotArray)frames[index];
		GodotArray b = (GodotArray)frames[index + 1];
		sprite.Position = new Vector2(
			Mathf.Lerp((float)a[0], (float)b[0], weight),
			Mathf.Lerp((float)a[1], (float)b[1], weight)) + _offset;
		sprite.Scale = new Vector2(
			Mathf.Lerp((float)a[2], (float)b[2], weight),
			Mathf.Lerp((float)a[3], (float)b[3], weight));
		sprite.Rotation = Mathf.DegToRad(Mathf.Lerp((float)a[4], (float)b[4], weight));
	}

	public void _finish()
	{
		if (_finished)
		{
			return;
		}
		_finished = true;
		SetProcess(false);
		if (_body != null)
		{
			_body.Visible = false;
		}
		if (_cap != null)
		{
			_cap.Visible = false;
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
