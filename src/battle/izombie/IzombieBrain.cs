using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 我是僵尸的一颗脑子（原版 `GridItem` 的 `GRIDITEM_IZOMBIE_BRAIN`）。
///
/// 原版每个 `ParticleBrain` 血量记成 `mGridItemCounter = 70`，僵尸每 4 tick 咬一口、每口 -1
/// （= 2.8 秒吃完）；这里换算成 280 点血、每口 4 点，节拍与 `ZombieEatComponent` 一致。
///
/// 位置照原版 `Challenge::IZombieInitLevel()`：`GridToPixelX(0) - 40`、
/// `GridToPixelY(0, row) + 40`，即草坪左沿外、房子门口那一列。
/// 贴图 `pak/images/brain.png`（32x31），根节点就是原版 `mPosX/mPosY`。
///
/// 移植自 `src/battle/izombie/izombie_brain.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class IzombieBrain : Node2D
{
	/// <summary>
	/// 一颗脑子的血量（原版 70 口 × 每口 4 点）
	/// </summary>
	public const int MAX_HEALTH = 280;

	/// <summary>
	/// 被吃干净时发一次（参数 = 行号）
	/// </summary>
	[Signal]
	public delegate void eatenEventHandler(int lane);

	/// <summary>
	/// 所在行
	/// </summary>
	public int lane = -1;

	/// <summary>
	/// 当前血量
	/// </summary>
	public int health = MAX_HEALTH;

	/// <summary>
	/// 是否已经被吃 / 被砸掉
	/// </summary>
	private bool _gone = false;

	private Sprite2D _sprite = null;

	public void setup(int lane_, Vector2 at)
	{
		lane = lane_;
		Position = at;
		ZIndex = RenderLayers.row(lane_, RenderLayers.ROW_BRAIN);
		_sprite = new Sprite2D
		{
			Name = "Brain",
			Texture = AssetRegistry.get_texture("res://pak/images/brain.png"),
			// 原版 GridItem 的绘制原点在 `mPosX/mPosY`，贴图右下对齐；这里保持左上对齐
			Centered = false,
		};
		AddChild(_sprite);
	}

	public bool is_alive()
	{
		return !_gone && health > 0;
	}

	/// <summary>
	/// 被咬一口：返回 true = 这一口把脑子吃完了
	/// </summary>
	public bool take_bite(int amount)
	{
		if (!is_alive())
		{
			return false;
		}
		health = Mathf.Max(health - Mathf.Max(amount, 0), 0);
		if (health > 0)
		{
			return false;
		}
		_gone = true;
		Visible = false;
		EmitSignal(SignalName.eaten, lane);
		QueueFree();
		return true;
	}

	/// <summary>
	/// 被巨人一锤砸扁（原版 `GRIDITEM_STATE_BRAIN_SQUISHED`，直接算吃掉）
	/// </summary>
	public void squish()
	{
		if (!is_alive())
		{
			return;
		}
		health = 0;
		_gone = true;
		Visible = false;
		EmitSignal(SignalName.eaten, lane);
		QueueFree();
	}
}
