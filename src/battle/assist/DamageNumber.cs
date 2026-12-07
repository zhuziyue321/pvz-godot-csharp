using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 僵尸受伤时弹出的红色伤害数字（设置「显示僵尸受伤」开启后才生成）。
///
/// 行为向阳光的「植物产阳光」看齐（`Sun.begin_pop()`）：在僵尸判定框中心随机向上 / 向两侧弹散，
/// 受重力落回，约 0.9 秒后淡出并自毁。数字只是表现，**不参与血量结算**，也不改任何玩法数据。
///
/// 挂在与僵尸同一个父节点（草坪层），坐标 = 原版 800x600 口径；`z_index` 由调用方给
/// （`DamageNumberLayer` 传「本行僵尸 + 2」，压在僵尸之上、下一行之下）。
///
/// 生成入口：`DamageNumber.spawn(parent, at, z, amount)` —— 只负责一次弹出，不做节流；
/// 是否显示、哪些伤害不显示（残血流失）由 `DamageNumberLayer` 在 `entity.damaged` 之后判断，
/// 僵尸本体不参与（本文件是战斗侧的表现件，不属于 `core/`）。
///
/// 移植自 `src/battle/assist/damage_number.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DamageNumber : Node2D
{
	/// <summary>
	/// 文字颜色：红色（用户要求的「红色伤害文本」）；描边保证在草坪 / 僵尸身上都看得清
	/// </summary>
	public static readonly Color TEXT_COLOR = new Color(0.95f, 0.12f, 0.12f, 1.0f);

	public static readonly Color OUTLINE_COLOR = new Color(0.0f, 0.0f, 0.0f, 0.9f);

	public const int FONT_SIZE = 22;

	public const int OUTLINE_SIZE = 5;

	/// <summary>
	/// 数字框固定大小 + 居中对齐：文字位数不同也以弹出生点为中心
	/// </summary>
	public static readonly Vector2 LABEL_SIZE = new Vector2(200.0f, 40.0f);

	/// <summary>
	/// 一生时长 / 后段淡出 / 开头放大
	/// </summary>
	public const float LIFETIME = 0.9f;

	public const float FADE_SECONDS = 0.45f;

	public const float POP_SECONDS = 0.12f;

	public const float START_SCALE = 0.55f;

	/// <summary>
	/// 初速：向上 70~130 px/s、左右各 95 px/s（像阳光一样向四周弹散）
	/// </summary>
	public const float SPEED_UP_MIN = 70.0f;

	public const float SPEED_UP_MAX = 130.0f;

	public const float SPEED_SIDE = 95.0f;

	/// <summary>
	/// 下落加速度（比阳光快一点，数字不会飘太久）
	/// </summary>
	public const float GRAVITY = 260.0f;

	/// <summary>
	/// 同一位置连续命中时的随机散开范围（像素）
	/// </summary>
	public const float SPREAD_X = 16.0f;

	public const float SPREAD_Y = 12.0f;

	/// <summary>
	/// 相对调用方给的中心点再往上一点，别糊在僵尸脸上
	/// </summary>
	public static readonly Vector2 CENTER_OFFSET = new Vector2(0.0f, -18.0f);

	private Vector2 _velocity = Vector2.Zero;

	private float _age = 0.0f;

	/// <summary>
	/// 生成一个伤害数字并自毁；[param parent] 一般传僵尸的父节点（草坪层）
	///
	/// [param at] 是弹出中心（僵尸判定框中心）；[param z] 是相对同一父节点的层级。
	/// `amount &lt;= 0` 或没有父节点时静默跳过。
	/// </summary>
	public static void spawn(Node parent, Vector2 at, int z, int amount)
	{
		if (parent == null || amount <= 0)
		{
			return;
		}
		var number = new DamageNumber();
		number.Name = "DamageNumber";
		number._build(amount);
		number.Position = at + CENTER_OFFSET + new Vector2(
			(float)GD.RandRange(-SPREAD_X, SPREAD_X),
			(float)GD.RandRange(-SPREAD_Y, 0.0));
		number.ZIndex = z;
		parent.AddChild(number);
	}

	public void _build(int amount)
	{
		Label label = UiStyle.label(amount.ToString(), FONT_SIZE, TEXT_COLOR);
		label.Size = LABEL_SIZE;
		label.Position = -LABEL_SIZE * 0.5f;
		label.HorizontalAlignment = HorizontalAlignment.Center;
		label.VerticalAlignment = VerticalAlignment.Center;
		label.MouseFilter = Control.MouseFilterEnum.Ignore;
		label.AddThemeColorOverride("font_outline_color", OUTLINE_COLOR);
		label.AddThemeConstantOverride("outline_size", OUTLINE_SIZE);
		AddChild(label);
		_velocity = new Vector2(
			(float)GD.RandRange(-SPEED_SIDE, SPEED_SIDE),
			-(float)GD.RandRange(SPEED_UP_MIN, SPEED_UP_MAX));
		Scale = Vector2.One * START_SCALE;
	}

	public override void _Process(double delta)
	{
		float dt = (float)delta;
		_age += dt;
		_velocity.Y += GRAVITY * dt;
		Position += _velocity * dt;
		if (_age < POP_SECONDS)
		{
			Scale = Vector2.One * Mathf.Lerp(START_SCALE, 1.0f, _age / POP_SECONDS);
		}
		float fade_start = LIFETIME - FADE_SECONDS;
		if (_age >= fade_start)
		{
			Color modulate = Modulate;
			modulate.A = Mathf.Clamp((LIFETIME - _age) / FADE_SECONDS, 0.0f, 1.0f);
			Modulate = modulate;
		}
		if (_age >= LIFETIME)
		{
			QueueFree();
		}
	}
}
