using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 教程（1-1 / 1-2 / 1-5）的提示条、箭头、草皮闪烁与「走到了第几步」计数。
///
/// 这些只有首周目那几关会用到：原版把它们塞在 `Board` 里（`TutorialArrowShow` /
/// `mTutorialState` / `DrawBackdrop` 的草皮闪烁），本地按项目规范搬出本体 ——
/// 通用战斗界面只留一行 `_tutorial.xxx()` 的转发，关卡脚本照旧调宿主同名方法。
///
/// 计数口径（`get_progress()` 的 kind 与 `BattleEventWaitAction.Kind` 同序）：
///   0 = 捡卡，1 = 种植物，2 = 收阳光，3 = 阳光余额，4 = 拿铲子，5 = 铲植物，6 = 铲光草坪，
///   7 = 场上有没有僵尸。
///
/// 移植自 `src/battle/tutorial/tutorial_director.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class TutorialDirector : BattleMode
{
	public const string ADVICE_SCENE = "res://src/battle/tutorial/tutorial_advice.tscn";

	/// <summary>
	/// 「指植物」的箭头落点（原版 `TutorialArrowShow(plantX, plantY - 46)`）
	/// </summary>
	public static readonly Vector2 PLANT_ARROW_HEAD_OFFSET = new Vector2(0.0f, -46.0f);

	public TutorialAdvice advice = null;

	private int _target = 0;

	private StringName _plant_id = "";

	private Sun _sun = null;

	/// <summary>
	/// 教程「种草」闪烁期是否开着（开着 + 手里拿着教程那张卡 → 草皮一明一暗）
	/// </summary>
	private bool _sod_phase = false;

	private StringName _packet_plant_id = "";

	private GodotDictionary _taken_cards = new GodotDictionary {  };

	private int _sun_collects = 0;

	private int _shovel_takes = 0;

	private int _dug_plants = 0;

	private int _last_sun = -1;

	/// <summary>
	/// 装配 + 挂到 Overlay 上（HUD 之上，控件自己吃 IGNORE，不挡草坪点击）
	/// </summary>
	/// <summary>
	/// 装配 + 挂到 Overlay 上（HUD 之上，控件自己吃 IGNORE，不挡草坪点击）
	/// </summary>
	public bool mount(Control overlay)
	{
		if (overlay == null)
		{
			Log.Error("教程导演：Overlay 为空，提示条没有装上");
			return false;
		}
		var instance = AssetRegistry.instantiate(ADVICE_SCENE);
		advice = instance as TutorialAdvice;
		if (advice == null)
		{
			Log.Error($"教程导演：提示条场景实例化失败（{ADVICE_SCENE}）");
			if (instance != null)
			{
				instance.Free();
			}
			return false;
		}
		overlay.AddChild(advice);
		// 计数全靠这几条事件：拿卡 / 用卡 / 阳光余额 / 植物离场（只认铲子那一路）
		if (ModLoader.Instance.events != null)
		{
			ModLoader.Instance.events.subscribe(CoreEvents.CARD_SELECTED, new ModListener(_on_card_taken), 0, this);
			ModLoader.Instance.events.subscribe(CoreEvents.CARD_USED, new ModListener(_on_card_used), 0, this);
			ModLoader.Instance.events.subscribe(CoreEvents.BATTLE_SUN_CHANGED, new ModListener(_on_sun_changed), 0, this);
		}
		if (manager != null)
		{
			manager.plant_removed += _on_plant_removed;
		}
		SetProcess(true);
		return true;
	}

	public override void _ExitTree()
	{
		if (ModLoader.Instance.events != null)
		{
			ModLoader.Instance.events.unsubscribe_owner(this);
		}
		if (manager != null && IsInstanceValid(manager))
		{
			manager.plant_removed -= _on_plant_removed;
		}
	}

	public override void _Process(double _delta)
	{
		update_arrow();
		update_sod_flash();
	}

	#region 台词 / 提示

	/// <summary>
	/// 提示条显示一句台词（空串 = 收起）
	/// </summary>
	public void show_advice(string text)
	{
		if (advice != null && IsInstanceValid(advice))
		{
			advice.show_advice(text);
		}
	}

	/// <summary>
	/// 底部小提示条（原版 `MESSAGE_STYLE_HINT_FAST`）：5 秒后自己收起，不占流程
	/// </summary>
	public void show_fast_hint(string text)
	{
		if (advice != null && IsInstanceValid(advice))
		{
			advice.show_fast_hint(text);
		}
	}

	#endregion

	#region 箭头

	/// <summary>
	/// 箭头指向：0 = 收起，1 = 卡槽里的植物卡，2 = 场上的阳光，3 = 卡槽右边的铲子，
	/// 4 = 一块能种 `plant_id` 的草地（格心），5 = 草坪上第一株活着的植物
	///
	/// 指向某张卡时同时让那张卡按原版 `SeedPacket::Draw()` 的 PICK_UP 状态闪
	/// （`GetFlashingColor(mMainCounter, 75)`）；箭头移开 / 收起即停。
	/// </summary>
	public void point_at(int target, StringName plant_id)
	{
		_target = target;
		_plant_id = plant_id;
		if (target == 0)
		{
			_sun = null;
			if (advice != null && IsInstanceValid(advice))
			{
				advice.hide_pointer();
			}
		}
		if (target == 1)
		{
			_packet_plant_id = plant_id;
		}
		var hud = _hud();
		if (hud != null)
		{
			hud.set_tutorial_flash(target == 1 ? plant_id : new StringName(""));
			// 指到铲子时同时让铲子图标按原版 `GetFlashingColor()` 闪
			// （`mChallengeState == 15` 那一段，见 `Board::DrawShovel()`）
			hud.set_shovel_flashing(target == 3);
		}
		if (target != 0)
		{
			update_arrow();
		}
	}

	/// <summary>
	/// 教程专属：按关卡给的落点掉一颗阳光，顺便记下箭头要跟的那颗
	/// </summary>
	public void spawn_sun(Vector2 position, int value)
	{
		var spawner = _sun_spawner();
		if (spawner == null)
		{
			return;
		}
		_sun = spawner.spawn_tutorial(position, value);
	}

	/// <summary>
	/// 每帧重算箭头落点：卡槽栏会滑入 / 窗口会改尺寸、阳光会掉下来，所以要跟着走
	/// </summary>
	public void update_arrow()
	{
		if (advice == null || !IsInstanceValid(advice))
		{
			return;
		}
		switch (_target)
		{
			case 1:
			{
				var rect = _card_rect(_plant_id);
				if (rect.Size.X <= 0.0f)
				{
					return;
				}
				// 原版箭头系统原点 = 种子包左上角（`TutorialArrowShow(mSeedBank->mX + packet.mX, ...)`）
				advice.point_at_seed_packet(_to_advice(rect.Position));
				break;
			}
			case 2:
			{
				if (_sun == null || !IsInstanceValid(_sun))
				{
					return;
				}
				// 阳光在世界画布上（受相机平移），先换成屏幕位置再进提示条
				advice.point_at_sun(_to_advice(_sun.GetGlobalTransformWithCanvas().Origin));
				break;
			}
			case 3:
			{
				var hud = _hud();
				if (hud == null)
				{
					return;
				}
				// 铲子：原版 `TutorialArrowShow(shovelRect.x + w/2 - 25, shovelRect.y + h - 65)`
				var shovel = hud.get_shovel_rect();
				if (shovel.Size.X <= 0.0f)
				{
					return;
				}
				var origin = new Vector2(shovel.Position.X + shovel.Size.X * 0.5f - 25.0f,
					shovel.Position.Y + shovel.Size.Y - 65.0f);
				advice.point_at_shovel(_to_advice(origin));
				break;
			}
			case 4:
			{
				// 草地上能种这一格：每帧重找（玩家把格子占了就自动换一块）
				var point = _lawn_screen_point(_plant_id);
				if (point.X < 0.0f)
				{
					return;
				}
				advice.point_at_point(_to_advice(point));
				break;
			}
			case 5:
			{
				var plant = _first_plant();
				if (plant == null || !IsInstanceValid(plant))
				{
					return;
				}
				advice.point_at_point(_to_advice(
					plant.GetGlobalTransformWithCanvas().Origin + PLANT_ARROW_HEAD_OFFSET));
				break;
			}
		}
	}

	/// <summary>
	/// 屏幕坐标 → 提示条控件的局部坐标
	///
	/// `Control` 没有 `Node2D` 的 `to_local()`；卡槽在 `HudLayer`、提示条在 `UILayer`、阳光在
	/// 默认画布（带相机变换），三者坐标系互不相干。调用方各自先换成屏幕坐标（卡槽层没有变换，
	/// `get_global_rect()` 就是屏幕坐标），这里再用「含画布变换的全局变换」求逆落进提示条自己那儿。
	/// </summary>
	public Vector2 _to_advice(Vector2 screen_point)
	{
		if (advice == null || !IsInstanceValid(advice))
		{
			return screen_point;
		}
		return advice.GetGlobalTransformWithCanvas().AffineInverse() * screen_point;
	}

	/// <summary>
	/// 某张植物卡在屏幕上的矩形；卡槽栏还没建 / 没有这张卡返回空矩形
	/// </summary>
	public Rect2 _card_rect(StringName plant_id)
	{
		var hud = _hud();
		return hud != null ? hud.get_card_rect(plant_id) : new Rect2();
	}

	/// <summary>
	/// 「指草地」这一支：找一块能种下 [param plant_id] 的格子，返回格心的屏幕坐标；
	/// 找不到返回 (-1, -1)。挑格顺序照原版教程的观感：先中间几行、再从第 3 列往两边铺。
	/// </summary>
	public Vector2 _lawn_screen_point(StringName plant_id)
	{
		if (manager == null)
		{
			return new Vector2(-1.0f, -1.0f);
		}
		var map = manager.get_map();
		if (map == null)
		{
			return new Vector2(-1.0f, -1.0f);
		}
		var rows = manager.get_row_count();
		foreach (var lane in new[] { 2, 1, 3, 0, 4 })
		{
			if (lane < 0 || lane >= rows || !map.can_use_row(lane))
			{
				continue;
			}
			foreach (var col in new[] { 2, 1, 3, 0, 4, 5, 6, 7, 8 })
			{
				if (col < 0 || col >= BattleManager.PLANT_COLUMNS)
				{
					continue;
				}
				if (manager.get_plant_at(lane, col) != null)
				{
					continue;
				}
				if (!_is_cell_plantable(lane, plant_id))
				{
					continue;
				}
				return map.GetGlobalTransformWithCanvas() * map.get_cell_center(col, lane);
			}
		}
		return new Vector2(-1.0f, -1.0f);
	}

	/// <summary>
	/// 这一格能不能种下这种植物（只判地形能不能容它，不判阳光 / 冷却）
	/// </summary>
	public bool _is_cell_plantable(int lane, StringName plant_id)
	{
		if (plant_id == "" || manager == null)
		{
			return true;
		}
		var def = PlantRegistry.find(ModLoader.Instance.registries, plant_id);
		if (def == null)
		{
			return true;
		}
		var map = manager.get_map();
		if (map == null)
		{
			return true;
		}
		// 水生植物只有泳池行放得下
		return !def.is_aquatic() || map.is_pool_row(lane);
	}

	/// <summary>
	/// 草坪上第一株还活着的植物（「指植物」用；没有返回 null）
	/// </summary>
	public Plant _first_plant()
	{
		if (manager == null)
		{
			return null;
		}
		foreach (var plant in manager.get_plants())
		{
			if (plant != null && IsInstanceValid(plant))
			{
				return plant;
			}
		}
		return null;
	}

	#endregion

	#region 草皮闪烁

	/// <summary>
	/// 教程「种草」闪烁期开 / 关：这一段里**只要手里拿着教程那张卡**，草皮就一明一暗
	///
	/// 对应原版 `SeedPacket::MouseDown` → `SetTutorialState(TUTORIAL_LEVEL_1_PLANT_PEASHOOTER)`
	/// 进这个状态（`Board::DrawBackdrop()` 开始把草皮按 `GetFlashingColor()` 再画一遍），
	/// 种下 / 把卡放回 / 教程结束离开这个状态就停。
	/// </summary>
	public void set_sod_flash(bool active)
	{
		_sod_phase = active;
		update_sod_flash();
	}

	/// <summary>
	/// 每帧与开关时都调一次：手里拿着教程那张卡 → 草皮闪
	/// </summary>
	public void update_sod_flash()
	{
		var map = manager != null ? manager.get_map() : null;
		if (map == null || !IsInstanceValid(map))
		{
			return;
		}
		map.set_sod_flash(_sod_phase && _is_holding_card());
	}

	public bool _is_holding_card()
	{
		var seed_bank = _seed_bank();
		if (_packet_plant_id == "" || seed_bank == null)
		{
			return false;
		}
		var card = seed_bank.get_card(seed_bank.selected_index);
		return card != null && card.plant_id == _packet_plant_id;
	}

	#endregion

	#region 进度计数

	/// <summary>
	/// 教程等待条件的唯一数据源；返回 `{"count": n}` 或 `{"value": n}`
	/// </summary>
	public GodotDictionary get_progress(int kind, StringName plant_id)
	{
		switch (kind)
		{
			case 0:
			{
				var taken = 0;
				if (plant_id == "")
				{
					foreach (var value in _taken_cards.Values)
					{
						taken += value.AsInt32();
					}
				}
				else
				{
					taken = _taken_cards.ContainsKey(plant_id) ? _taken_cards[plant_id].AsInt32() : 0;
				}
				// 玩家手快「拿卡 → 种下」连着点完时，种下也算捡过卡
				return new GodotDictionary { { "count", Mathf.Max(taken, _count_plants(plant_id)) } };
			}
			case 1:
				return new GodotDictionary { { "count", _count_plants(plant_id) } };
			case 2:
				return new GodotDictionary { { "count", _sun_collects } };
			case 3:
			{
				var seed_bank = _seed_bank();
				return new GodotDictionary { { "value", seed_bank != null ? seed_bank.sun : 0 } };
			}
			case 4:
				return new GodotDictionary { { "count", _shovel_takes } };
			case 5:
				return new GodotDictionary { { "count", _dug_plants } };
			case 6:
				return new GodotDictionary { { "count", _count_plants(new StringName("")) == 0 ? 1 : 0 } };
			case 7:
				// 场上还站着几只僵尸（`wait_zombie_appear()` 只看「有没有」）
				return new GodotDictionary { { "count", _count_zombies() } };
		}
		return new GodotDictionary();
	}

	/// <summary>
	/// 拿铲子计数（1-5 铲子教学）；由宿主在 `take_shovel()` 那一拍调
	/// </summary>
	public void note_shovel_taken()
	{
		_shovel_takes += 1;
	}

	public int _count_plants(StringName plant_id)
	{
		if (manager == null)
		{
			return 0;
		}
		var count = 0;
		foreach (var plant in manager.get_plants())
		{
			if (plant == null || !IsInstanceValid(plant))
			{
				continue;
			}
			if (plant_id == "" || plant.id == plant_id)
			{
				count += 1;
			}
		}
		return count;
	}

	public int _count_zombies()
	{
		if (manager == null)
		{
			return 0;
		}
		var count = 0;
		foreach (var zombie in manager.get_zombies())
		{
			if (zombie != null && IsInstanceValid(zombie))
			{
				count += 1;
			}
		}
		return count;
	}

	/// <summary>
	/// 只有「被铲掉」的植物才算（被吃 / 被炸不算，原版也只看铲子那一路）
	/// </summary>
	public void _on_plant_removed(Plant plant)
	{
		if (plant != null && plant.death_cause == "shovel")
		{
			_dug_plants += 1;
		}
	}

	public void _on_card_taken(GodotDictionary payload)
	{
		var id = payload.ContainsKey("card_id") ? payload["card_id"].AsStringName() : new StringName("");
		_taken_cards[id] = (_taken_cards.ContainsKey(id) ? _taken_cards[id].AsInt32() : 0) + 1;
		// 原版拿起种子包就离开 PICK_UP 状态（`SeedPacket::MouseDown` →
		// `SetTutorialState(TUTORIAL_LEVEL_1_PLANT_PEASHOOTER)` → `TutorialArrowRemove()`）
		if (_target == 1 && id == _plant_id)
		{
			point_at(0, new StringName(""));
		}
	}

	public void _on_card_used(GodotDictionary payload)
	{
		var id = payload.ContainsKey("card_id") ? payload["card_id"].AsStringName() : new StringName("");
		_taken_cards[id] = Mathf.Max(_taken_cards.ContainsKey(id) ? _taken_cards[id].AsInt32() : 0, 1);
	}

	public void _on_sun_changed(GodotDictionary payload)
	{
		var value = payload.ContainsKey("value") ? payload["value"].AsInt32() : 0;
		if (_last_sun >= 0 && value > _last_sun)
		{
			_sun_collects += 1;
		}
		_last_sun = value;
	}

	#endregion

	#region 宿主引用

	public BattleHud _hud()
	{
		return host is BattleScreen screen ? screen.get_battle_hud() : null;
	}

	public SeedBank _seed_bank()
	{
		return host is BattleScreen screen ? screen.get_seed_bank() : null;
	}

	public SkySunSpawner _sun_spawner()
	{
		return host is BattleScreen screen ? screen.get_sun_spawner() : null;
	}

	#endregion
}
