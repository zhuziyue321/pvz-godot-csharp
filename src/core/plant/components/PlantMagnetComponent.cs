using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 磁力菇：照原版 `Plant::UpdateMagnetShroom()` + `MagnetShroomAttactItem()`。
///
/// 每 0.2 秒扫一次附近（本行 ±2）的金属：铁桶 / 橄榄球头盔 / 铁网门 / 跳跳杆 / 矿工镐，
/// 以及格子上架好的**梯子**（原版 `GRIDITEM_LADDER`，切比雪夫距离 ≤2 格；杰克盒子未移植）。
/// 僵尸优先于梯子：两只都在范围里时先吸僵尸（原版吸到僵尸就 `return`）。
/// 判定是植物中心 `(mX+40, mY+40)` 的椭圆（原版 230x270，僵尸正在吃时 280x320），
/// 取「距离 + |行差| * 80」最近的一只。
///
/// 吸到之后：
///   1. `anim_shooting` + `FOLEY_MAGNETSHROOM`，金属件从僵尸身上飞向磁力菇（0.5 秒补间）；
///   2. `mStateCountdown = 1500`（15 秒）内停在 `anim_nonactive_idle2`，金属件挂在头顶；
///   3. 到点回 `anim_idle`，金属件消失（原版 `GetFreeMagnetItem()` 的那个槽位清空）。
///
/// 僵尸侧的剥离走 `Zombie.strip_metal_item()`（不喷「掉地上」的粒子，只把部件藏掉）。
///
/// 移植自 `src/core/plant/components/plant_magnet_component.gd`（`extends PlantBehaviorComponent`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class PlantMagnetComponent : PlantBehaviorComponent
{
	/// <summary>
	/// 一轮扫描的间隔（原版逐 tick，这里降到 5 tick 一次）
	/// </summary>
	public const float SCAN_INTERVAL = 0.2f;

	/// <summary>
	/// 金属件飞向头顶的补间时长
	/// </summary>
	public const float PULL_SECONDS = 0.5f;

	/// <summary>
	/// R2GA 转出的 `.tres` 是 reanim 的 12 fps
	/// </summary>
	public const float REANIM_FPS = 12.0f;

	/// <summary>
	/// 原版 `FOLEY_MAGNETSHROOM`
	/// </summary>
	public const string MAGNET_SOUND = "res://pak/sounds/magnetshroom.ogg";

	/// <summary>
	/// 金属件挂在植物原点（格子左上）的偏移：原版 `mDestOffsetX/Y` 是 20~30
	/// </summary>
	public static readonly Vector2 HOLD_OFFSET = new Vector2(40.0f, 5.0f);

	/// <summary>
	/// 梯子最远吸几格（原版 `max(|dcol|, |drow|) <= 2`）
	/// </summary>
	public const int LADDER_RANGE = 2;

	/// <summary>
	/// 梯子道具的起点：原版 `GridToPixelX(...) + 40`、`GridToPixelY(...)`
	/// </summary>
	public static readonly Vector2 LADDER_ITEM_OFFSET = new Vector2(40.0f, 0.0f);

	/// <summary>
	/// 僵尸正在吃植物时的判定椭圆（原版 280x320）
	/// </summary>
	public const float EATING_RADIUS_X = 280.0f;

	public const float EATING_RADIUS_Y = 320.0f;

	public enum State
	{
		READY,
		SUCKING,
		CHARGING,
	}

	private State _state = State.READY;

	private float _scan = 0.0f;

	private float _left = 0.0f;

	private float _suck_seconds = 1.5f;

	private float _hold_seconds = 15.0f;

	private float _radius_x = 230.0f;

	private float _radius_y = 270.0f;

	private Sprite2D _item = null;

	public override void setup(Plant host, PlantDef def)
	{
		base.setup(host, def);
		_suck_seconds = param("suck_seconds", 1.5f).AsSingle();
		_hold_seconds = param("hold_seconds", 15.0f).AsSingle();
		_radius_x = param("radius_x", 230.0f).AsSingle();
		_radius_y = param("radius_y", 270.0f).AsSingle();
	}

	/// <summary>
	/// 阶间把吸铁 / 充能倒计时压到 [param seconds] 以内（原版 `Challenge::LastStandCompletedStage()`：
	/// `STATE_MAGNETSHROOM_SUCKING` / `STATE_MAGNETSHROOM_CHARGING` 的 `mStateCountdown` 压到 200 tick）
	/// </summary>
	public override void cap_state_countdown(float seconds)
	{
		if ((_state == State.SUCKING || _state == State.CHARGING) && _left > seconds)
		{
			_left = seconds;
		}
	}

	public override void _Process(double delta)
	{
		if (!is_active())
		{
			return;
		}
		float dt = (float)delta;
		if (_state == State.READY)
		{
			_scan -= dt;
			if (_scan <= 0.0f)
			{
				_scan = SCAN_INTERVAL;
				_try_suck();
			}
		}
		else if (_state == State.SUCKING)
		{
			_left -= dt;
			if (_left <= 0.0f)
			{
				_enter_charging();
			}
		}
		else if (_state == State.CHARGING)
		{
			_left -= dt;
			if (_left <= 0.0f)
			{
				_finish();
			}
		}
	}

	public override void _ExitTree()
	{
		_clear_item();
	}

	#region 内部

	/// <summary>
	/// 先找最近的带金属僵尸，没有就找 2 格内的梯子；吸到切 `anim_shooting`
	/// </summary>
	public void _try_suck()
	{
		var target = _find_metal_zombie();
		if (target != null)
		{
			var info = target.strip_metal_item();
			if (info.Count > 0)
			{
				_start_suck();
				_pull_item(info);
				return;
			}
		}
		var ladder = _find_ladder();
		if (ladder != null)
		{
			_start_suck();
			_suck_ladder(ladder);
		}
	}

	/// <summary>
	/// 吸住：播 `anim_shooting` + `FOLEY_MAGNETSHROOM`，进入 1500 tick 的吸铁态
	/// </summary>
	public void _start_suck()
	{
		_state = State.SUCKING;
		_left = _suck_seconds;
		plant.play_animation(_anim("shooting"), false, 12.0f / REANIM_FPS,
				Plant.TRANSITION_BLEND_SECONDS);
		SoundManager.Instance.play_foley(AssetRegistry.get_audio(MAGNET_SOUND));
	}

	/// <summary>
	/// 行 ±2、椭圆内的金属僵尸，按「距离 + |行差| * 80」取最近
	/// </summary>
	public Zombie _find_metal_zombie()
	{
		var center = plant.Position + new Vector2(40.0f, 40.0f);
		Zombie best = null;
		float best_distance = Mathf.Inf;
		foreach (Zombie zombie in get_zombies())
		{
			if (!zombie.has_head() || !zombie.has_metal_item())
			{
				continue;
			}
			int row_diff = Mathf.Abs(zombie.lane - plant.lane);
			if (row_diff > 2)
			{
				continue;
			}
			var rect = zombie.get_zombie_rect();
			// 原版判定椭圆 230x270；僵尸正在吃时放大到 280x320（`GetOvalRectOverlap(...）`）
			float rx = _radius_x;
			float ry = _radius_y;
			if (zombie.is_eating())
			{
				rx = EATING_RADIUS_X;
				ry = EATING_RADIUS_Y;
			}
			if (!_in_oval(center, rect.GetCenter(), rx, ry))
			{
				continue;
			}
			float distance = center.DistanceTo(rect.GetCenter()) + row_diff * 80.0f;
			if (distance < best_distance)
			{
				best_distance = distance;
				best = zombie;
			}
		}
		return best;
	}

	/// <summary>
	/// 战场上的梯子，切比雪夫距离 ≤2 格；按原版 `max(|dcol|, |drow|) + |drow| * 0.05` 取最近
	///
	/// 梯子挂在战场层（`BattleManager.add_ladder()`），所以从植物父节点扫。
	/// </summary>
	public Ladder _find_ladder()
	{
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return null;
		}
		Ladder best = null;
		float best_distance = 0.0f;
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Ladder ladder || !IsInstanceValid(ladder))
			{
				continue;
			}
			int diff_col = Mathf.Abs(ladder.col - plant.col);
			int diff_row = Mathf.Abs(ladder.lane - plant.lane);
			int square = Mathf.Max(diff_col, diff_row);
			if (square > LADDER_RANGE)
			{
				continue;
			}
			float distance = square + diff_row * 0.05f;
			if (best == null || distance < best_distance)
			{
				best = ladder;
				best_distance = distance;
			}
		}
		return best;
	}

	/// <summary>
	/// 吸走一把梯子（原版 `GridItemDie()` + `MAGNET_ITEM_LADDER_PLACED`）：
	/// 梯子当场从格子上消失，贴图从原格飞向头顶
	/// </summary>
	public void _suck_ladder(Ladder ladder)
	{
		var from = ladder.Position + LADDER_ITEM_OFFSET;
		int lane = ladder.lane;
		int col = ladder.col;
		_remove_ladder(ladder, lane, col);
		_pull_ladder(from);
	}

	/// <summary>
	/// 拆梯子：优先走 `BattleManager.remove_ladder()`（顺手清 `_ladders` 字典），
	/// 不在战场里时直接 `QueueFree()`
	/// </summary>
	public void _remove_ladder(Ladder ladder, int lane, int col)
	{
		Node node = plant.get_effect_layer();
		while (node != null)
		{
			if (node is BattleManager manager)
			{
				manager.remove_ladder(lane, col);
				return;
			}
			node = node.GetParent();
		}
		if (IsInstanceValid(ladder))
		{
			ladder.QueueFree();
		}
	}

	/// <summary>
	/// 梯子道具飞向头顶：贴图就是场上那把 `Zombie_ladder_5.png`
	/// </summary>
	public void _pull_ladder(Vector2 from)
	{
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var texture = AssetRegistry.get_texture(Ladder.TEXTURE_PATH);
		if (texture == null)
		{
			return;
		}
		_clear_item();
		var sprite = new Sprite2D
		{
			Name = "MagnetItem",
			Texture = texture,
			Centered = true,
			ZIndex = plant.ZIndex + 1,
		};
		sprite.Position = from;
		parent.AddChild(sprite);
		sprite.Position = from;
		_item = sprite;
		var target = plant.Position + HOLD_OFFSET;
		var tween = CreateTween();
		tween.TweenProperty(sprite, "position", target, PULL_SECONDS)
				.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
	}

	/// <summary>
	/// 椭圆命中（原版 `GetOvalRectOverlap()`：230x270 / 吃植物时 280x320）
	/// </summary>
	public bool _in_oval(Vector2 center, Vector2 point, float width, float height)
	{
		float rx = Mathf.Max(width * 0.5f, 1.0f);
		float ry = Mathf.Max(height * 0.5f, 1.0f);
		float dx = (point.X - center.X) / rx;
		float dy = (point.Y - center.Y) / ry;
		return dx * dx + dy * dy <= 1.0f;
	}

	/// <summary>
	/// 金属件从僵尸身上飞到头顶：一个 Sprite2D + 0.5 秒补间
	/// </summary>
	public void _pull_item(GodotDictionary info)
	{
		var parent = plant.get_effect_layer();
		if (parent == null)
		{
			return;
		}
		var kind = info["kind"].AsStringName();
		int index = info["damage_index"].AsInt32();
		string path = ZombieParticles.get_gear_texture(kind, index);
		var texture = path != "" ? AssetRegistry.get_texture(path) : null;
		if (texture == null)
		{
			return;
		}
		_clear_item();
		var sprite = new Sprite2D
		{
			Name = "MagnetItem",
			Texture = texture,
			Centered = true,
			ZIndex = plant.ZIndex + 1,
		};
		var from = info["position"].AsVector2();
		sprite.GlobalPosition = from;
		parent.AddChild(sprite);
		sprite.GlobalPosition = from;
		_item = sprite;
		var target = plant.Position + HOLD_OFFSET;
		var tween = CreateTween();
		tween.TweenProperty(sprite, "position", target, PULL_SECONDS)
				.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
	}

	/// <summary>
	/// 吸完换成「头顶挂着东西」的待机
	/// </summary>
	public void _enter_charging()
	{
		_state = State.CHARGING;
		_left = Mathf.Max(_hold_seconds - _suck_seconds, 0.1f);
		var anim_name = _anim("nonactive_idle2");
		if (anim_name != new StringName(""))
		{
			plant.play_animation(anim_name, true, 2.0f / REANIM_FPS);
		}
	}

	/// <summary>
	/// 15 秒到：回普通待机、金属件消失
	/// </summary>
	public void _finish()
	{
		_state = State.READY;
		_clear_item();
		plant.play_idle(Plant.TRANSITION_BLEND_SECONDS);
	}

	public void _clear_item()
	{
		if (_item != null && IsInstanceValid(_item))
		{
			_item.QueueFree();
		}
		_item = null;
	}

	public StringName _anim(StringName role)
	{
		return definition != null ? definition.get_animation_name(role) : new StringName("");
	}

	#endregion
}
