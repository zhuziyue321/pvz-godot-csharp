using Godot;
using System;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 战斗道具系统：一场战斗一个（`BattleScreen` 建在 `UIScreen` 树里，与 `HandSystem` 平级）。
///
/// 只做三件事：
///   1. 道具栏（`ItemBar`）点一下 → 按 `pvz:item` 的 id 造一件 `HeldItem` 拿到手上；
///   2. 三件本体道具的点击行为（数据在 `ItemRegistry` / `ItemDef`，这里只有「怎么用」）；
///   3. 自己的冷却计时（种子包口径：用一次从头走，时长取 `ItemDef.cooldown_seconds`）。
///
/// 三件道具的口径（2026-12-12 用户定）：
///   · 手套：第一次点植物 → 拿起；第二次点空地 → 把植物挪过去（走 `BattleManager.relocate_plant`，
///     血量 / 组件 / 动画都不重置），冷却 30 秒。ESC / 换手 = 取消，植物原地不动；
///   · 锤子：点一下，3x3 格（上下各扩一行）内所有僵尸各吃 1800 伤害
///     （`HITS_SHIELD_AND_BODY` + `TYPE_EXPLOSION`，与樱桃炸弹同一口径），冷却 60 秒；
///     空挥也算用掉（原版用工具点草坪一律收手）；
///   · 手推车：空车时只能点植物 —— 把植物从场上摘下来装进车（`pvz:vanishing`，不掉战利品）；
///     装车后点空地 = 该植物的种子包（`spawn_plant_at`，不扣阳光、不看卡槽冷却），冷却 60 秒；
///     ESC 放车 = 植物放回原格（放不回去就算了）。
///
/// 边界：不碰卡槽 / 阳光；`HeldItem` 的回调仍然是唯一入口（`HandSystem` 不认识道具）；
/// 模组加新道具要么在这里补一支，要么自己建 `HeldItem` 给回调。
/// </summary>
public partial class BattleItems : Node
{
	/// <summary>
	/// 跟手拿植物时的偏移（与植物卡同一份：原版 `CursorObject` 的 `(-35,-60)`）
	/// </summary>
	public static readonly Vector2 PLANT_PREVIEW_OFFSET = new(-35.0f, -60.0f);

	/// <summary>
	/// 锤子的伤害（与樱桃炸弹同口径；普通僵尸一击必杀，巨人 / 僵王按血量吃）
	/// </summary>
	public const int HAMMER_DAMAGE = 1800;

	/// <summary>
	/// 锤子的纵向范围：上下各扩一行（3x3 格）
	/// </summary>
	public const int HAMMER_ROW_RANGE = 1;

	/// <summary>
	/// 锤子的半径（格心到僵尸矩形的距离；一格宽 80，取 90 覆盖上下两行贴边的僵尸）
	/// </summary>
	public const float HAMMER_RADIUS = 90.0f;

	/// <summary>
	/// 手推车「摘下植物」的死亡原因（`battle.plant_removed` 的 `cause` 能区分铲子 / 手推车）
	/// </summary>
	public static readonly StringName BARROW_DEATH_CAUSE = "wheelbarrow";

	/// <summary>
	/// 音效（与原版工具 / 打僵尸同一批素材）
	/// </summary>
	public const string BUZZER_SOUND = SeedBankWidget.BUZZER_SOUND;

	public const string LIFT_SOUND = SeedBankWidget.SEEDLIFT_SOUND;

	public const string DROP_SOUND = SeedBankWidget.DROP_SOUND;

	public const string SWING_SOUND = "res://pak/sounds/swing.ogg";

	public const string BONK_SOUND = "res://pak/sounds/bonk.ogg";

	private BattleScreen _screen = null;
	private HandSystem _hand = null;
	private ItemBar _bar = null;

	/// <summary>
	/// 正在冷却的道具：id → 剩余秒（到 0 就删掉）
	/// </summary>
	private readonly GodotDictionary _cooldowns = new();

	/// <summary>
	/// 手推车里装着的植物 id（空 = 空车）
	/// </summary>
	private StringName _barrow_plant = "";

	/// <summary>
	/// 装车时那株植物原来在哪一格（ESC 放车时原样放回去）
	/// </summary>
	private Vector2I _barrow_origin = new(-1, -1);

	/// <summary>
	/// 装配：宿主 + 手持系统 + 道具栏（道具栏可以没有，只影响点击入口）
	/// </summary>
	public bool setup(BattleScreen screen, HandSystem hand, ItemBar bar)
	{
		_screen = screen;
		_hand = hand;
		_bar = bar;
		if (_screen == null || _hand == null)
		{
			Log.Error("道具：宿主或手持系统缺失，道具系统没有装配");
			return false;
		}
		if (_bar != null)
		{
			_bar.slot_pressed += press;
			_bar.refresh_enabled();
		}
		_hand.item_cleared += _on_hand_item_cleared;
		SetProcess(true);
		return true;
	}

	public override void _Process(double delta)
	{
		if (_cooldowns.Count == 0)
		{
			return;
		}
		var finished = new Godot.Collections.Array<StringName>();
		foreach (var key in _cooldowns.Keys)
		{
			var item_id = new StringName(key.AsString());
			var left = Mathf.Max(_cooldowns[key].AsSingle() - (float)delta, 0.0f);
			_cooldowns[key] = left;
			var def = _find(item_id);
			_bar?.set_cooldown(item_id, left, def != null ? def.cooldown_seconds : 0.0f);
			if (left <= 0.0f)
			{
				finished.Add(item_id);
			}
		}
		foreach (var item_id in finished)
		{
			_cooldowns.Remove(item_id);
		}
	}

	#region 点击入口

	/// <summary>
	/// 道具栏点了某一格：冷却中蜂鸣；手上是同一件就放下；否则拿起来
	/// </summary>
	public void press(StringName item_id)
	{
		if (_screen == null || _hand == null || !_screen.can_use_items())
		{
			return;
		}
		var def = _find(item_id);
		if (def == null)
		{
			return;
		}
		if (GameplaySettings.Instance != null && !GameplaySettings.Instance.is_item_enabled(item_id))
		{
			return;
		}
		if (is_cooling(item_id))
		{
			_play(BUZZER_SOUND);
			return;
		}
		var held = _hand.get_item();
		if (held != null && held.id == item_id)
		{
			_hand.clear();
			return;
		}
		_hand.take(_build_item(def));
	}

	/// <summary>
	/// 某件道具是否还在冷却
	/// </summary>
	public bool is_cooling(StringName item_id)
	{
		return _cooldowns.ContainsKey(item_id) && _cooldowns[item_id].AsSingle() > 0.0f;
	}

	/// <summary>
	/// 手推车现在装着哪株植物（空 = 空车；调试 / 探针用）
	/// </summary>
	public StringName get_barrow_plant()
	{
		return _barrow_plant;
	}

	/// <summary>
	/// 设置页开关改了：重刷道具栏；正拿着被关掉的那件就放下（手推车里的植物会放回原格）
	/// </summary>
	public void refresh_enabled()
	{
		_bar?.refresh_enabled();
		var held = _hand != null ? _hand.get_item() : null;
		if (held != null && GameplaySettings.Instance != null && !GameplaySettings.Instance.is_item_enabled(held.id))
		{
			_hand.clear();
		}
	}

	#endregion

	#region 手持物

	private HeldItem _build_item(ItemDef def)
	{
		var item = new HeldItem();
		item.setup(def.id, def.display_name,
			Callable.From((HeldItem held_item, Vector2 at) => _on_item_used(def, held_item, at)));
		item.preview_scale = def.preview_scale;
		item.cursor_offset = def.cursor_offset;
		item.preview_texture_path = def.texture_path;
		// 有 reanim 场景的道具（锤子）跟手预览也走动画器：与打僵尸的锤子光标同一份场景、同一偏移
		if (!string.IsNullOrEmpty(def.icon_scene_path))
		{
			var art = ItemIcon.create(def);
			if (art != null)
			{
				item.preview_node = art;
				item.preview_texture_path = "";
				item.preview_scale = 1.0f;
				item.cursor_offset = HammerCursor.DRAW_OFFSET;
			}
		}
		item.hint_filter = Callable.From((Vector2I cell) => _can_use_hint(def, item, cell));
		// 手推车已经装着植物：一拿起来就是「放」的状态，跟手预览换成那株植物
		if (def.id == ItemRegistry.WHEELBARROW && _barrow_plant != "")
		{
			_attach_plant_preview(item, _barrow_plant);
		}
		return item;
	}

	/// <summary>
	/// 把跟手预览换成某株植物的静态待机帧（与植物卡同一套：原版 `CursorObject` 画整株）
	/// </summary>
	private void _attach_plant_preview(HeldItem item, StringName plant_id)
	{
		var animator = _make_plant_preview(plant_id);
		if (animator == null)
		{
			return;
		}
		item.preview_node = animator;
		item.preview_texture_path = "";
		item.preview_scale = 1.0f;
		item.cursor_offset = PLANT_PREVIEW_OFFSET;
	}

	private CanvasItem _make_plant_preview(StringName plant_id)
	{
		var registries = ModLoader.Instance != null ? ModLoader.Instance.registries : null;
		var animator = PlantRegistry.create_animator(registries, plant_id);
		if (animator == null)
		{
			return null;
		}
		var definition = PlantRegistry.find(registries, plant_id);
		var anim_name = definition != null ? definition.get_animation_name("idle") : new StringName("anim_idle");
		if (!animator.play_static(anim_name))
		{
			animator.Free();
			return null;
		}
		return animator;
	}

	/// <summary>
	/// 手持回调：点草坪 → 按道具分派；点在草坪外不消耗（返回 false 继续拿着）
	/// </summary>
	private bool _on_item_used(ItemDef def, HeldItem item, Vector2 at)
	{
		if (_screen == null || !_screen.can_use_items() || def == null || item == null)
		{
			return false;
		}
		var cell = _cell_at(at);
		if (cell.X < 0)
		{
			return false;
		}
		if (def.id == ItemRegistry.GLOVE)
		{
			return _use_glove(item, cell);
		}
		if (def.id == ItemRegistry.HAMMER)
		{
			return _use_hammer(cell);
		}
		if (def.id == ItemRegistry.WHEELBARROW)
		{
			return _use_wheelbarrow(item, cell);
		}
		return false;
	}

	/// <summary>
	/// 手持物放下：手推车还装着植物就放回原格（ESC 取消 / 换手都走这里）
	/// </summary>
	private void _on_hand_item_cleared(HeldItem previous)
	{
		if (previous == null || previous.id != ItemRegistry.WHEELBARROW || _barrow_plant == "")
		{
			return;
		}
		var plant_id = _barrow_plant;
		var origin = _barrow_origin;
		_barrow_plant = "";
		_barrow_origin = new Vector2I(-1, -1);
		_bar?.set_loaded(ItemRegistry.WHEELBARROW, false);
		var manager = _manager();
		if (manager == null || _screen == null || !_screen.can_use_items() || origin.X < 0)
		{
			return;
		}
		if (string.IsNullOrEmpty(manager.get_plant_place_reject_reason(plant_id, origin.Y, origin.X)))
		{
			manager.spawn_plant_at(plant_id, origin.Y, origin.X);
		}
		else
		{
			Log.Warn($"道具：手推车取消，{plant_id} 的原格 ({origin.Y}, {origin.X}) 已经放不回去，植物作废");
		}
	}

	#endregion

	#region 三件道具

	/// <summary>
	/// 手套：第一下拿植物、第二下落格；落格走 `relocate_plant`（不重置血量 / 组件）
	/// </summary>
	private bool _use_glove(HeldItem item, Vector2I cell)
	{
		var manager = _manager();
		if (manager == null)
		{
			return false;
		}
		var carried = item.payload.As<Plant>();
		if (carried == null || !IsInstanceValid(carried) || !carried.is_alive())
		{
			var target = manager.get_plant_at(cell.Y, cell.X);
			if (target == null || target.id == BattleManager.GRAVE_BUSTER_ID)
			{
				_play(BUZZER_SOUND);
				return false;
			}
			item.payload = target;
			item.display_name = "手套（" + (target.definition != null ? target.definition.display_name : target.id.ToString()) + "）";
			_attach_plant_preview(item, target.id);
			// 换了跟手预览：重新交一次（旧预览由手持系统释放）
			_hand.take(item);
			_play(LIFT_SOUND);
			return false;
		}
		if (cell == new Vector2I(carried.col, carried.lane))
		{
			return false;
		}
		var reject = manager.get_plant_place_reject_reason(carried.id, cell.Y, cell.X);
		if (!string.IsNullOrEmpty(reject))
		{
			_play(BUZZER_SOUND);
			return false;
		}
		if (!manager.relocate_plant(carried, cell.Y, cell.X))
		{
			_play(BUZZER_SOUND);
			return false;
		}
		_start_cooldown(ItemRegistry.GLOVE);
		_play(DROP_SOUND);
		return true;
	}

	/// <summary>
	/// 锤子：3x3 格内 1800 伤害；空挥也收手（原版拿工具点草坪一律用掉）
	/// </summary>
	private bool _use_hammer(Vector2I cell)
	{
		var manager = _manager();
		var map = manager != null ? manager.get_map() : null;
		if (manager == null || map == null)
		{
			return false;
		}
		var center = map.grid_to_pixel(cell.X, cell.Y)
			+ new Vector2(map.cell_width * 0.5f, map.cell_height * 0.5f);
		var hits = 0;
		foreach (Zombie zombie in manager.get_zombies())
		{
			if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
			{
				continue;
			}
			// 行过滤照樱桃炸弹：僵王的行距恒按 0 算
			var row_distance = zombie.is_boss() ? 0 : Mathf.Abs(zombie.lane - cell.Y);
			if (row_distance > HAMMER_ROW_RANGE)
			{
				continue;
			}
			if (!zombie.effected_by_damage(DamageRangeFlags.ALL))
			{
				continue;
			}
			if (_distance_to_rect(center, zombie.get_zombie_rect()) > HAMMER_RADIUS)
			{
				continue;
			}
			hits += 1;
			// 与樱桃炸弹同口径：本体血 ≤ 1800 先打飞头 / 手臂，再满额扣护盾 + 本体
			if (zombie.get_health() - HAMMER_DAMAGE <= 0)
			{
				zombie.drop_all_particles(true);
			}
			zombie.take_damage(DamageKeys.create(HAMMER_DAMAGE, null,
				(int)Entity.DamageFlag.HITS_SHIELD_AND_BODY, DamageKeys.TYPE_EXPLOSION));
		}
		_play(SWING_SOUND);
		if (hits > 0)
		{
			_play(BONK_SOUND);
			var parent = manager.get_battlefield();
			if (parent != null)
			{
				TodParticle.spawn(parent, center, WhackAZombieDirector.POW_PARTICLE);
			}
		}
		_start_cooldown(ItemRegistry.HAMMER);
		return true;
	}

	/// <summary>
	/// 手推车：空车点植物 = 装车（植物当场摘走，不掉战利品）；装车后点空地 = 该植物的种子包
	/// </summary>
	private bool _use_wheelbarrow(HeldItem item, Vector2I cell)
	{
		var manager = _manager();
		if (manager == null)
		{
			return false;
		}
		if (_barrow_plant == "")
		{
			var target = manager.get_plant_at(cell.Y, cell.X);
			if (target == null || target.id == BattleManager.GRAVE_BUSTER_ID)
			{
				_play(BUZZER_SOUND);
				return false;
			}
			_barrow_plant = target.id;
			_barrow_origin = new Vector2I(target.col, target.lane);
			// 从场上摘下来：不出尸体、不掉战利品（原版摘植物是 DieNoLoot 口径）
			target.set_death_cause(BARROW_DEATH_CAUSE);
			target.die(DeathMethods.VANISH);
			_bar?.set_loaded(ItemRegistry.WHEELBARROW, true);
			_attach_plant_preview(item, _barrow_plant);
			_hand.take(item);
			_play(LIFT_SOUND);
			return false;
		}
		var reject = manager.get_plant_place_reject_reason(_barrow_plant, cell.Y, cell.X);
		if (!string.IsNullOrEmpty(reject))
		{
			_play(BUZZER_SOUND);
			return false;
		}
		var plant_id = _barrow_plant;
		if (manager.spawn_plant_at(plant_id, cell.Y, cell.X) == null)
		{
			_play(BUZZER_SOUND);
			return false;
		}
		_barrow_plant = "";
		_barrow_origin = new Vector2I(-1, -1);
		_bar?.set_loaded(ItemRegistry.WHEELBARROW, false);
		_start_cooldown(ItemRegistry.WHEELBARROW);
		_play(DROP_SOUND);
		return true;
	}

	#endregion

	#region 提示框（可操作格子）

	/// <summary>
	/// 操作提示（设置项「操作提示」）：返回 true 的格子画绿色四角框
	/// </summary>
	private bool _can_use_hint(ItemDef def, HeldItem item, Vector2I cell)
	{
		if (_screen == null || !_screen.can_use_items() || def == null || item == null || cell.X < 0)
		{
			return false;
		}
		var manager = _manager();
		if (manager == null)
		{
			return false;
		}
		if (def.id == ItemRegistry.GLOVE)
		{
			var carried = item.payload.As<Plant>();
			if (carried != null && IsInstanceValid(carried) && carried.is_alive())
			{
				if (cell == new Vector2I(carried.col, carried.lane))
				{
					return false;
				}
				return string.IsNullOrEmpty(manager.get_plant_place_reject_reason(carried.id, cell.Y, cell.X));
			}
			var target = manager.get_plant_at(cell.Y, cell.X);
			return target != null && target.id != BattleManager.GRAVE_BUSTER_ID;
		}
		if (def.id == ItemRegistry.WHEELBARROW)
		{
			if (_barrow_plant == "")
			{
				var target = manager.get_plant_at(cell.Y, cell.X);
				return target != null && target.id != BattleManager.GRAVE_BUSTER_ID;
			}
			return string.IsNullOrEmpty(manager.get_plant_place_reject_reason(_barrow_plant, cell.Y, cell.X));
		}
		if (def.id == ItemRegistry.HAMMER)
		{
			var map = manager.get_map();
			if (map == null)
			{
				return false;
			}
			var center = map.grid_to_pixel(cell.X, cell.Y)
				+ new Vector2(map.cell_width * 0.5f, map.cell_height * 0.5f);
			foreach (Zombie zombie in manager.get_zombies())
			{
				if (zombie == null || !IsInstanceValid(zombie) || !zombie.is_alive())
				{
					continue;
				}
				var row_distance = zombie.is_boss() ? 0 : Mathf.Abs(zombie.lane - cell.Y);
				if (row_distance > HAMMER_ROW_RANGE)
				{
					continue;
				}
				if (_distance_to_rect(center, zombie.get_zombie_rect()) <= HAMMER_RADIUS)
				{
					return true;
				}
			}
			return false;
		}
		return false;
	}

	#endregion

	#region 内部

	private BattleManager _manager()
	{
		return _screen != null ? _screen.get_battle_manager() : null;
	}

	private Vector2I _cell_at(Vector2 viewport_point)
	{
		var manager = _manager();
		var map = manager != null ? manager.get_map() : null;
		if (map == null)
		{
			return new Vector2I(-1, -1);
		}
		// 与铲子 / 植物卡同一条换算：`at` 是视口坐标，格子吃画布坐标
		return map.cell_at_viewport(viewport_point);
	}

	/// <summary>点到矩形的最短距离（原版 `GetRectOverlap` 那套判定的圆形版）</summary>
	private static float _distance_to_rect(Vector2 point, Rect2 rect)
	{
		var closest = new Vector2(
			Mathf.Clamp(point.X, rect.Position.X, rect.End.X),
			Mathf.Clamp(point.Y, rect.Position.Y, rect.End.Y));
		return point.DistanceTo(closest);
	}

	private void _start_cooldown(StringName item_id)
	{
		var def = _find(item_id);
		var seconds = def != null ? def.cooldown_seconds : 0.0f;
		if (seconds <= 0.0f)
		{
			return;
		}
		_cooldowns[item_id] = seconds;
		_bar?.set_cooldown(item_id, seconds, seconds);
	}

	private static ItemDef _find(StringName item_id)
	{
		var registries = ModLoader.Instance != null ? ModLoader.Instance.registries : null;
		return registries != null ? ItemRegistry.find(registries, item_id) : null;
	}

	private static void _play(string path)
	{
		var stream = AssetRegistry.get_audio(path);
		if (stream != null && SoundManager.Instance != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	#endregion
}
