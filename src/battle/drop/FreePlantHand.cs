using Godot;
using GodotDictionary = Godot.Collections.Dictionary;

namespace Pvz;

/// <summary>
/// 「免费植物卡」的通用协议：捡起一张掉在草坪上的种子包 → 端在手上 → 落地免费种一株。
///
/// 谁在用：
///   · 拉霸（`SlotMachineMode`）三连植物奖励掉下来的那张；
///   · 种子雨（`RainingSeedsMode`）天上飘下来的每一张；
///   · 砸罐子（`ScaryPotDirector`）植物罐里崩出来的那张（多一个 `cell_filter`：罐子挡种植）。
///
/// 口径照原版 `COIN_USABLE_SEED_PACKET`：点一下把光标切成「端着这株植物」
/// （`CursorType::CURSOR_TYPE_PLANT_FROM_USABLE_COIN`），落地时 `place_free_plant()`
/// 不扣阳光、不进冷却；水面 / 屋顶 / 已有植物照样拦（判据与普通种植同一个
/// `BattleManager.get_plant_place_reject_reason()`）。
///
/// 手持物本身仍交给 `HandSystem`（同一时间只端一件：手里有东西时再点种子包不响应，
/// 与 `Coin::MouseHitTest()` 的 `mCursorType != CURSOR_TYPE_NORMAL` 同义）。
/// </summary>
public static class FreePlantHand
{
	/// <summary>
	/// 落地音（原版 `SOUND_PLANT`）
	/// </summary>
	public const string PLANT_SOUND = "res://pak/sounds/plant.ogg";

	/// <summary>
	/// 手持物显示名的后缀（提示 / 日志用，原版没有这层文案）
	/// </summary>
	public const string FREE_LABEL_SUFFIX = "（免费）";

	/// <summary>
	/// 跟手预览的默认偏移（植物动画的原点在脚下，往左上挪一点才压在光标上）
	/// </summary>
	public static readonly Vector2 DEFAULT_CURSOR_OFFSET = new Vector2(-35.0f, -60.0f);

	/// <summary>
	/// 把一张免费植物卡端到手上；成功返回 true。
	///
	/// 失败（宿主 / 卡片为空、手里已经端着东西、手持系统不可用）返回 false，
	/// 调用方据此决定要不要把场上的种子包收掉。
	///
	/// [param on_planted] 种植成功那一刻的回调（可选）：原版 `Board::MouseDown` 的
	/// `CURSOR_TYPE_PLANT_FROM_USABLE_COIN` 分支先 `AddPlant()`、再把硬币 `aCoin->Die()` ——
	/// 也就是说点起只是切光标（`Coin::Collect()` 不删硬币），**种子包本体是种下才收**。
	/// 传空 = 由调用方自己决定什么时候收。
	///
	/// [param extra_payload] 追加进手持物 payload 的字段（砸罐子用它打 `pot_packet` 标记）；
	/// [param cell_filter] `(Vector2I cell) -&gt; bool`，本关额外的落位门槛（砸罐子：那格有罐子就
	/// 不行）。不传 = 只用 [method can_place] 的通用判定。
	///
	/// 这两个钩子就是为了让「砸罐子」这类还带一点自家规则的玩法也走同一个入口，
	/// 而不是自己 `new HeldItem()` 再抄一遍 `place()`。
	/// </summary>
	public static bool take(Node host, BattleManager manager, CardDef card, Vector2 cursor_offset,
		Callable on_planted = default, GodotDictionary extra_payload = null, Callable cell_filter = default)
	{
		if (host == null || !GodotObject.IsInstanceValid(host) || manager == null || card == null)
		{
			return false;
		}
		var hand = host.HasMethod("get_hand_system")
			? host.Call("get_hand_system").As<HandSystem>()
			: null;
		if (hand == null || hand.has_item())
		{
			return false;
		}
		var item = new HeldItem();
		item.setup(card.id, card.display_name + FREE_LABEL_SUFFIX,
			Callable.From((HeldItem held, Vector2 at) => place(host, manager, held, at, cell_filter)));
		var payload = new GodotDictionary
		{
			{ "plant_id", card.plant_id },
			{ "free_seed_packet", true },
		};
		if (extra_payload != null)
		{
			foreach (Variant key in extra_payload.Keys)
			{
				payload[key] = extra_payload[key];
			}
		}
		if (_callable_valid(on_planted))
		{
			payload["on_planted"] = on_planted;
		}
		item.payload = payload;
		item.preview_node = host.HasMethod("make_plant_preview")
			? host.Call("make_plant_preview", card).As<Node2D>()
			: null;
		item.cursor_offset = cursor_offset;
		item.hint_filter = _callable_valid(cell_filter)
			? cell_filter
			: Callable.From((Vector2I cell) => can_place(host, manager, cell));
		if (!hand.take(item))
		{
			if (item.preview_node != null && GodotObject.IsInstanceValid(item.preview_node))
			{
				item.preview_node.Free();
			}
			return false;
		}
		// 跟手预览定格在卡面那一条姿势（原版 `CursorObject` 画的就是 `anim_idle` 首帧）
		if (item.preview_node is PlantAnimator animator)
		{
			animator.play_static(card.thumbnail_animation);
		}
		return true;
	}

	/// <summary>
	/// 端着免费植物点草坪：走系统摆位（不扣阳光），成功返回 true（手持系统据此自动放下）
	///
	/// [param cell_filter] `(Vector2I cell) -&gt; bool`，本关额外的落位门槛（砸罐子：那格有罐子就不行）；
	/// 由 [method take] 装进手持物，这里只负责在这一拍再问一次。
	/// </summary>
	public static bool place(Node host, BattleManager manager, HeldItem item, Vector2 at, Callable cell_filter = default)
	{
		if (manager == null || item == null || item.payload.VariantType != Variant.Type.Dictionary)
		{
			return false;
		}
		if (!is_operation_allowed(host))
		{
			return false;
		}
		var payload = item.payload.AsGodotDictionary();
		var plant_id = payload.ContainsKey("plant_id")
			? new StringName(payload["plant_id"].AsString())
			: new StringName("");
		var map = manager.get_map();
		if (map == null)
		{
			return false;
		}
		// 手持回调的 `at` 是鼠标事件坐标（视口），换格子走视口出口
		var cell = map.cell_at_viewport(at);
		if (cell.X < 0)
		{
			return false;
		}
		// 本关自己的那条门槛（砸罐子的罐子挡种植）：和 `hint_filter` 是同一份判据
		if (_callable_valid(cell_filter) && !cell_filter.Call(cell).AsBool())
		{
			return false;
		}
		var plant = manager.place_free_plant(plant_id, cell.Y, cell.X);
		if (plant == null)
		{
			return false;
		}
		// 原版 `Board::MouseDown`：`AddPlant()` 成功之后才 `aCoin->Die()` —— 种子包在种下这一拍才收
		if (payload.TryGetValue("on_planted", out Variant planted) && planted.VariantType == Variant.Type.Callable)
		{
			Callable on_planted = planted.AsCallable();
			if (_callable_valid(on_planted))
			{
				on_planted.Call();
			}
		}
		play_plant_sound();
		return true;
	}

	/// <summary>
	/// 操作提示：手里这张免费卡能种在哪一格（`OperationHintOverlay` 每帧问）
	/// </summary>
	public static bool can_place(Node host, BattleManager manager, Vector2I cell)
	{
		if (manager == null || cell.X < 0 || !is_operation_allowed(host))
		{
			return false;
		}
		var hand = host != null && GodotObject.IsInstanceValid(host) && host.HasMethod("get_hand_system")
			? host.Call("get_hand_system").As<HandSystem>()
			: null;
		if (hand == null || !hand.has_item())
		{
			return false;
		}
		var item = hand.get_item();
		if (item == null || item.payload.VariantType != Variant.Type.Dictionary)
		{
			return false;
		}
		var payload = item.payload.AsGodotDictionary();
		if (!payload.ContainsKey("plant_id"))
		{
			return false;
		}
		var plant_id = new StringName(payload["plant_id"].AsString());
		return manager.get_plant_place_reject_reason(plant_id, cell.Y, cell.X) == "";
	}

	/// <summary>
	/// 玩家操作是否已放开（过场 / 结算 / 暂停面板期间不响应）
	/// </summary>
	public static bool is_operation_allowed(Node host)
	{
		if (host != null && GodotObject.IsInstanceValid(host) && host.HasMethod("is_operation_allowed"))
		{
			return host.Call("is_operation_allowed").AsBool();
		}
		return true;
	}

	public static void play_plant_sound()
	{
		var stream = AssetRegistry.get_audio(PLANT_SOUND);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 对应 GDScript 的 `callable.is_valid()`：4.7 的 C# `Callable` 没有 `IsValid()`，
	/// 绑对象方法的有 `Target`、`Callable.From(...)` 的有 `Delegate`（与 `SeedBank` 同写法）
	/// </summary>
	private static bool _callable_valid(Callable callable)
	{
		return callable.Delegate != null || callable.Target != null;
	}
}
