using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 掉落物基类：阳光 / 钱币 / 战利品共同的「一格东西躺在场上等玩家处理」。
///
/// 只收公共部分，具体运动与状态机留给子类：
///   · **点击框**：各场景一个透明 `Button`，尺寸按「图标边长 + 留白」算，最小边长兜底；
///   · **命中判定**：不用控件矩形，按画布像素框算（原版 `Coin::MouseHitTest()`），
///     所以阳光 0.4 倍 / 2 倍缩放时判定框都不变；
///   · **拾取门禁**：宿主注入 `Callable`，拿卡 / 铲子 / 点卡槽条 / 结算期时这一下不归掉落物；
///   · **淡出**：tween 淡到 0 再释放，中途被点走可以掐掉恢复不透明；
///   · **收集飞行**：指数逼近目标点（原版 `UpdateCollected()` 每 tick 走掉剩余距离的 1/21），
///     边飞边按距离缩到 0.5、淡到 0.35；
///   · **小工具**：贴图图标（含图集裁切）、音效。
///
/// 子类清单与各自的状态机：
///   · `Sun`      阳光：匀速落 / 植物抛物线 / 飞卡槽；
///   · `CoinBase` 钱币：扇开 / 抛落 / 停在草坪 / 飞钱袋（金币 / 银币 / 钻石各一个子类）；
///   · `LootDrop` 战利品：向上弹 / 周期闪光 / 飞棋盘中心并放大。
///
/// 坐标：节点挂 `UILayer`（屏幕坐标）或 `SunLayer`（棋盘坐标）。
/// [method hit_test] / [method accepts_click] 的参数是**本节点所在画布**的坐标；
/// 从鼠标视口坐标进来的一方按 `get_canvas_transform()` 自己反算。
///
/// 移植自 `src/battle/drop/drop_item.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class DropItem : Node2D
{
	/// <summary>
	/// 所有掉落物的分组：宿主做「滑动收集」时按组遍历
	/// </summary>
	public static readonly StringName GROUP = "drop_items";

	/// <summary>
	/// 原版逻辑帧率（100 tick/秒；只用来把数据表的 px/tick 换成 px/秒）
	/// </summary>
	public const float TICK_RATE = 100.0f;

	/// <summary>
	/// 收集时每 tick 走掉剩余距离的比例（原版 `UpdateCollected()` 的 1/21）
	/// </summary>
	public const float FLY_STEP_PER_TICK = (1.0f / 21.0f);

	/// <summary>
	/// 飞行中的缩放：`Clamp(距离 * 0.05, 0.5, 1.0)`
	/// </summary>
	public const float FLY_SCALE_PER_PX = 0.05f;

	public const float FLY_SCALE_MIN = 0.5f;

	/// <summary>
	/// 飞行中的透明度：`Clamp(距离 * 0.035, 0.35, 1.0)`
	/// </summary>
	public const float FLY_ALPHA_PER_PX = 0.035f;

	public const float FLY_ALPHA_MIN = 0.35f;

	/// <summary>
	/// 默认淡出时长（原版 `StartFade()` 15 tick = 0.15 秒）
	/// </summary>
	public const float FADE_SECONDS = 0.15f;

	/// <summary>
	/// 已经被点 / 被滑过（防连点、防重复入账）
	/// </summary>
	private bool _picked = false;

	/// <summary>
	/// 命中框的半宽高（画布像素；不随节点缩放变）
	/// </summary>
	private Vector2 _hit_half = new Vector2(45.0f, 45.0f);

	/// <summary>
	/// 宿主注入的拾取门禁：返回 false = 这一下不归掉落物
	/// </summary>
	private Callable _pick_gate = default;

	/// <summary>
	/// 透明点击框（各场景的 `Button`）
	/// </summary>
	private Button _button = null;

	/// <summary>
	/// 淡出 tween（淡出期间仍可能被捡，捡到时掐掉）
	/// </summary>
	private Tween _fade_tween = null;

	public override void _Ready()
	{
		if (drop_id == 0)
		{
			drop_id = take_next_drop_id();
		}
		_register_live();
		ZIndex = z_layer();
		AddToGroup(GROUP);
		_button = GetNodeOrNull<Button>("Button");
		if (_button != null)
		{
			_button.Pressed += _on_button_pressed;
		}
	}

	public override void _ExitTree()
	{
		_unregister_live();
	}

	#region 子类接口

	/// <summary>
	/// 这一类的层号（子类覆盖；原版 Coin 的几支分别占 4002 / 4093 / 4094，
	/// 本作按 <see cref="RenderLayers"/> 的 UILayer 表：阳光在世界层，战利品 / 金币在 UI 层）
	/// </summary>
	public virtual int z_layer()
	{
		return RenderLayers.UI_LOOT;
	}

	/// <summary>
	/// 现在能不能被点 / 被滑到（子类按自己的状态覆盖）
	/// </summary>
	public virtual bool can_be_picked()
	{
		return !_picked;
	}

	/// <summary>
	/// 被点 / 被滑到的那一拍：子类在这里做真正的收集动作
	/// </summary>
	public virtual void request_collect()
	{
	}

	/// <summary>
	/// 收集请求的外部闸门（联机模组在客户端挂）：返回 true = 这次收集已上交房主，本地别再收
	///
	/// 单机 / 房主不挂（null = 本地直接收）。
	/// </summary>
	public static System.Func<DropItem, bool> collect_gate = null;

	/// <summary>
	/// 联机身份：掉落的阳光 / 钱各有编号（房主分配），快照按它对同一颗
	///
	/// 0 = 还没分配（`_Ready()` 自动领一个本端编号）；客户端镜像时由房主编号覆盖
	/// （`adopt_drop_id()`），两端才能说「是同一颗」。
	/// </summary>
	public int drop_id = 0;

	/// <summary>下一个掉落物编号（房主分配；客户端进关时抬到高位，避免与镜像编号撞）</summary>
	private static int _next_drop_id = 1;

	/// <summary>在场掉落物：编号 → 节点</summary>
	private static readonly System.Collections.Generic.Dictionary<int, DropItem> _live_drops = new();

	/// <summary>领下一个掉落物编号</summary>
	public static int take_next_drop_id()
	{
		int value = _next_drop_id;
		_next_drop_id += 1;
		return value;
	}

	/// <summary>重置掉落物编号器（联机客户端进关时抬高，避开房主的小号）</summary>
	public static void reset_drop_id_allocator(int start_id = 1)
	{
		_next_drop_id = Mathf.Max(start_id, 1);
	}

	/// <summary>按编号找在场掉落物（找不到 / 已释放返回 null）</summary>
	public static DropItem find_by_drop_id(int id)
	{
		if (!_live_drops.TryGetValue(id, out DropItem item))
		{
			return null;
		}
		if (item == null || !GodotObject.IsInstanceValid(item))
		{
			_live_drops.Remove(id);
			return null;
		}
		return item;
	}

	/// <summary>套用房主给的编号（入树前后都能调；旧号会从表里摘掉）</summary>
	public void adopt_drop_id(int id)
	{
		if (id <= 0 || id == drop_id)
		{
			return;
		}
		_unregister_live();
		drop_id = id;
		if (IsInsideTree())
		{
			_register_live();
		}
	}

	private void _register_live()
	{
		if (drop_id > 0)
		{
			_live_drops[drop_id] = this;
		}
	}

	private void _unregister_live()
	{
		if (drop_id > 0 && _live_drops.TryGetValue(drop_id, out DropItem current) && current == this)
		{
			_live_drops.Remove(drop_id);
		}
	}


	/// <summary>
	/// 玩家点击 / 滑过 / 一键收集的统一入口：先问外部闸门，没人接手才本地收
	///
	/// 返回 true = 这次请求算处理过了（被上交或已本地收走），调用方不用再管。
	/// </summary>
	public bool try_request_collect()
	{
		if (collect_gate != null && collect_gate(this))
		{
			return true;
		}
		request_collect();
		return true;
	}

	#endregion

	#region 点击框与命中

	/// <summary>
	/// 直接指定命中半宽高（画布像素）
	/// </summary>
	public void set_hit_half(Vector2 half)
	{
		_hit_half = half;
	}

	/// <summary>
	/// 让透明点击框套住图标：边长 = max(图标宽, 高) + 两边留白，且不小于 [param min_side]
	///
	/// `setup()` 可能在入树之前调，那时 `_button` 还没在 `_ready()` 里拿到，所以这里自己查一次。
	/// </summary>
	public void fit_hit_box(Vector2 icon_size, float padding = 0.0f, float min_side = 0.0f)
	{
		var side = Mathf.Max(Mathf.Max(icon_size.X, icon_size.Y) + padding * 2.0f, min_side);
		_hit_half = Vector2.One * side * 0.5f;
		if (_button == null)
		{
			_button = GetNodeOrNull<Button>("Button");
		}
		if (_button == null)
		{
			return;
		}
		_button.OffsetLeft = -side * 0.5f;
		_button.OffsetTop = -side * 0.5f;
		_button.OffsetRight = side * 0.5f;
		_button.OffsetBottom = side * 0.5f;
	}

	/// <summary>
	/// 命中框内？（[param at_canvas] 是本节点所在画布的坐标）
	/// </summary>
	public bool hit_test(Vector2 at_canvas)
	{
		if (!can_be_picked())
		{
			return false;
		}
		var offset = at_canvas - GlobalPosition;
		return Mathf.Abs(offset.X) <= _hit_half.X && Mathf.Abs(offset.Y) <= _hit_half.Y;
	}

	/// <summary>
	/// 旁边点进来的完整判定：框内 + 宿主门禁
	/// </summary>
	public bool accepts_click(Vector2 at_canvas)
	{
		if (!hit_test(at_canvas))
		{
			return false;
		}
		var gate_valid = _pick_gate.Delegate != null || _pick_gate.Target != null;
		if (gate_valid && !(bool)_pick_gate.Call(at_canvas))
		{
			return false;
		}
		return true;
	}

	/// <summary>
	/// 宿主给的拾取优先级策略（空 Callable = 不设限）
	/// </summary>
	public void set_pick_gate(Callable gate)
	{
		_pick_gate = gate;
	}

	#endregion

	#region 状态

	/// <summary>
	/// 已经被点走 / 滑走
	/// </summary>
	public bool is_picked()
	{
		return _picked;
	}

	/// <summary>
	/// 记成「已拾取」并关掉点击框（子类在开始收集那一拍调）
	/// </summary>
	public void mark_picked()
	{
		_picked = true;
		if (_button != null && IsInstanceValid(_button))
		{
			_button.Disabled = true;
		}
	}

	/// <summary>
	/// 点击框现在能不能点（子类按状态调）
	/// </summary>
	public void set_button_enabled(bool enabled)
	{
		if (_button == null)
		{
			_button = GetNodeOrNull<Button>("Button");
		}
		if (_button != null)
		{
			_button.Disabled = !enabled;
		}
	}

	public bool is_fading()
	{
		return _fade_tween != null && _fade_tween.IsValid();
	}

	#endregion

	#region 淡出

	/// <summary>
	/// 淡到透明再释放；[param on_done] 在释放前调一次（钱币用它发 `expired`）
	/// </summary>
	public void start_fade(float seconds = FADE_SECONDS, Callable on_done = default)
	{
		if (is_fading())
		{
			return;
		}
		_fade_tween = CreateTween();
		_fade_tween.TweenProperty(this, "modulate:a", 0.0f, seconds);
		_fade_tween.Finished += () =>
		{
			if (on_done.Delegate != null || on_done.Target != null)
			{
				on_done.Call();
			}
			if (IsInstanceValid(this))
			{
				QueueFree();
			}
		};
	}

	/// <summary>
	/// 掐掉淡出、恢复不透明（淡出中又被点走 / 过关自动收走时用）
	/// </summary>
	public void cancel_fade()
	{
		if (_fade_tween == null)
		{
			return;
		}
		if (_fade_tween.IsValid())
		{
			_fade_tween.Kill();
		}
		_fade_tween = null;
		var color = Modulate;
		color.A = 1.0f;
		Modulate = color;
	}

	#endregion

	#region 收集飞行

	/// <summary>
	/// 指数逼近目标点并更新缩放 / 透明度；返回剩余距离（px）
	///
	/// [param scale_multiplier] 给本身带倍率的东西（阳光的小 / 大阳光），乘在飞行缩放上。
	/// </summary>
	public float fly_step(Vector2 target, float delta, float scale_multiplier = 1.0f)
	{
		var remaining = Mathf.Pow(1.0f - FLY_STEP_PER_TICK, delta * TICK_RATE);
		Position = target + (Position - target) * remaining;
		var distance = Position.DistanceTo(target);
		Scale = Vector2.One * (Mathf.Clamp(distance * FLY_SCALE_PER_PX, FLY_SCALE_MIN, 1.0f) * scale_multiplier);
		var color = Modulate;
		color.A = Mathf.Clamp(distance * FLY_ALPHA_PER_PX, FLY_ALPHA_MIN, 1.0f);
		Modulate = color;
		return distance;
	}

	#endregion

	#region 小工具

	/// <summary>
	/// 播一点音效（走 `SoundManager`；路径空 = 不播）
	/// </summary>
	public void play_sfx(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return;
		}
		var stream = AssetRegistry.get_audio(path);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 按定义建一个居中 `Sprite2D`（走 `AssetRegistry`，不裸 load）；取不到返回 null
	///
	/// [param region] 用于两帧横排图（向日葵奖杯），空 Rect2 = 整张。
	/// </summary>
	public Sprite2D add_sprite(string texture_path, float sprite_scale = 1.0f, Rect2 region = default)
	{
		if (string.IsNullOrEmpty(texture_path))
		{
			return null;
		}
		var texture = AssetRegistry.get_texture(texture_path);
		if (texture == null)
		{
			Log.Error($"掉落物：贴图取不到（{texture_path}）");
			return null;
		}
		var sprite = new Sprite2D
		{
			Texture = region_texture(texture, region),
			Scale = Vector2.One * sprite_scale,
		};
		AddChild(sprite);
		return sprite;
	}

	/// <summary>
	/// 图集裁切：`Sunflower_trophy.png` 这种两帧横排图，空区域 = 原图
	/// </summary>
	public Texture2D region_texture(Texture2D texture, Rect2 region)
	{
		if (region.Size.X <= 0.0f || region.Size.Y <= 0.0f)
		{
			return texture;
		}
		var atlas = new AtlasTexture
		{
			Atlas = texture,
			Region = region,
		};
		return atlas;
	}

	#endregion

	/// <summary>
	/// 点击框按下：子类只实现 [method can_be_picked] / [method request_collect]，不再各连一次信号
	/// </summary>
	public void _on_button_pressed()
	{
		if (!can_be_picked())
		{
			return;
		}
		try_request_collect();
	}
}
