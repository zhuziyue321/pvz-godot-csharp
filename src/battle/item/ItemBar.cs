using Godot;

namespace Pvz;

/// <summary>
/// 道具栏：战斗 HUD 右上角（菜单木牌正下方）一排小格，每格一件道具（手套 / 锤子 / 手推车）。
///
/// 为什么另起一条而不是塞进卡槽：卡槽是「植物卡 + 阳光 + 选卡」的一整套状态（`SeedBank` /
/// `CardDef`），道具不花阳光、不进选卡、也不该占卡位；这里只借用**种子包的冷却视觉**
/// （整格压暗 + 顶部一条更深的遮罩，见 [method set_cooldown]），状态与点击各自独立。
///
/// 本类只管画与转发点击：
///   · 格子是否出现看 `GameplaySettings.is_item_enabled()`（设置页三个开关）；
///   · 冷却由 `BattleItems` 每帧推进，这里只按剩余比例画遮罩；
///   · 点一下发 `slot_pressed(item_id)`，拿去用 / 放下都由 `BattleItems` 决定。
///
/// 位置与尺寸：**与铲子同大**（70x72，`ShovelBank.png` 原尺寸），一格接一格排在铲子右边、
/// 与铲子同一条 y=0 线上（`BattleHud._layout_corners()` 按铲子按钮右沿给左锚点）。
/// </summary>
public partial class ItemBar : Control
{
	/// <summary>
	/// 点了某一格（id = `pvz:item` 注册表里的 key）
	/// </summary>
	[Signal]
	public delegate void slot_pressedEventHandler(StringName item_id);

	/// <summary>
	/// 单格宽（与铲子底板同宽：`ShovelBank.png` 70x72）
	/// </summary>
	public const int SLOT_WIDTH = 70;

	/// <summary>
	/// 单格高（与铲子底板同高）
	/// </summary>
	public const int SLOT_HEIGHT = 72;

	/// <summary>
	/// 格子间距
	/// </summary>
	public const int SLOT_GAP = 2;

	/// <summary>
	/// 图标相对格子的内缩（与铲子图上那个 (+5, +5) 落点同档）
	/// </summary>
	public const float ICON_INSET = 5.0f;

	/// <summary>
	/// 格子底板：与铲子同一个木框（`ShovelBank.png` 70x72 缩到 38x38）
	/// </summary>
	public const string SLOT_TEXTURE = "res://pak/images/ShovelBank.png";

	/// <summary>
	/// 冷却遮罩（与 `SeedPacketWidget.COOLDOWN_TINT` 同一档黑 75%）
	/// </summary>
	public static readonly Color COOLDOWN_TINT = new(0.0f, 0.0f, 0.0f, 0.75f);

	/// <summary>
	/// 冷却中整格压暗（原版 `DrawSeedPacket` 的 `thePercentDark &gt; 0` 一档 ×0.5）
	/// </summary>
	public static readonly Color DISABLED_TINT = new(0.5f, 0.5f, 0.5f, 1.0f);

	/// <summary>
	/// 手推车里装着植物：给一点绿色，提示「这一下点空地就是把它种下去」
	/// </summary>
	public static readonly Color LOADED_TINT = new(0.7f, 1.0f, 0.7f, 1.0f);

	/// <summary>
	/// 图标：静态贴图是 `TextureRect`，reanim 道具（锤子）是 `ItemIcon` 建的 `Node2D`
	/// </summary>
	private sealed class ItemSlot
	{
		public ItemDef def;
		public Control root;
		public CanvasItem icon;
		public ColorRect mask;
	}

	private readonly System.Collections.Generic.Dictionary<StringName, ItemSlot> _slots = new();

	/// <summary>建格子的顺序（关掉一件后按这个顺序重排，避免中间留空档）</summary>
	private readonly System.Collections.Generic.List<ItemSlot> _order = new();

	/// <summary>左沿（棋盘坐标，HUD 给铲子按钮右沿）：格子数变了整条按左沿重新排</summary>
	private float _left = 528.0f;

	/// <summary>上沿（棋盘坐标，与铲子同一条线 = 0）</summary>
	private float _top = 0.0f;

	/// <summary>至少有一件道具被设置页放行</summary>
	private bool _enabled_any = false;

	/// <summary>宿主（HUD）允许显示（选卡 / 失败过场里收起来）</summary>
	private bool _host_visible = true;

	/// <summary>
	/// 按 `pvz:item` 注册表现状建格子；注册表还没建时退回 `ItemRegistry.build_all()`
	/// </summary>
	public bool setup()
	{
		foreach (Node child in GetChildren())
		{
			child.QueueFree();
		}
		_slots.Clear();
		_order.Clear();

		var definitions = _collect_definitions();
		var count = definitions.Count;
		MouseFilter = MouseFilterEnum.Ignore;
		for (var index = 0; index < count; index++)
		{
			_build_slot(definitions[index]);
		}
		refresh_enabled();
		return count > 0;
	}

	/// <summary>
	/// 摆位：左沿贴铲子按钮右沿、上沿与铲子同一条线（HUD 的 `_layout_corners()` 调）
	///
	/// 只记锚点，真正的 `Position` 由 [method _apply_position] 按当前 `Size` 推，
	/// 这样关掉一件道具后整条自己往左缩，不会留半截空位。
	/// </summary>
	public void place(float left, float top)
	{
		_left = left;
		_top = top;
		_apply_position();
	}

	/// <summary>已建的格子数（调试 / 探针用）</summary>
	public int get_slot_count()
	{
		return _slots.Count;
	}

	/// <summary>这一件在道具栏里现在有没有格子</summary>
	public bool has_slot(StringName item_id)
	{
		return _slots.ContainsKey(item_id);
	}

	/// <summary>某一格的矩形（屏幕坐标；教程 / 探针摆位用）</summary>
	public Rect2 get_slot_rect(StringName item_id)
	{
		if (!_slots.TryGetValue(item_id, out var slot) || slot.root == null || !IsInstanceValid(slot.root))
		{
			return new Rect2();
		}
		return slot.root.GetGlobalRect();
	}

	/// <summary>
	/// 按设置页三个开关重刷可见性（关掉的那件整格收起，其余照常）
	/// </summary>
	public void refresh_enabled()
	{
		_enabled_any = false;
		var x = 0.0f;
		foreach (var slot in _order)
		{
			var enabled = GameplaySettings.Instance == null || GameplaySettings.Instance.is_item_enabled(slot.def.id);
			if (slot.root != null && IsInstanceValid(slot.root))
			{
				slot.root.Visible = enabled;
				if (enabled)
				{
					// 关掉的那件不留空档：可见的格子从左边重新贴一遍
					slot.root.Position = new Vector2(x, 0.0f);
					x += SLOT_WIDTH + SLOT_GAP;
				}
			}
			_enabled_any = _enabled_any || enabled;
		}
		Size = new Vector2(Mathf.Max(x - SLOT_GAP, 0.0f), SLOT_HEIGHT);
		_apply_position();
		_apply_visible();
	}

	/// <summary>
	/// 宿主允许 / 不允许显示（选卡界面、失败过场里整条收起）
	/// </summary>
	public void set_bar_visible(bool value)
	{
		_host_visible = value;
		_apply_visible();
	}

	/// <summary>
	/// 冷却：整格压暗 + 顶部一条按剩余比例盖下来（与种子包同一个观感）
	///
	/// [param remaining] 剩余秒 / [param total] 总冷却；`remaining &lt;= 0` = 冷却完毕
	/// </summary>
	public void set_cooldown(StringName item_id, float remaining, float total)
	{
		if (!_slots.TryGetValue(item_id, out var slot) || slot.icon == null || !IsInstanceValid(slot.icon))
		{
			return;
		}
		var ratio = total > 0.0f ? Mathf.Clamp(remaining / total, 0.0f, 1.0f) : 0.0f;
		if (slot.mask != null && IsInstanceValid(slot.mask))
		{
			if (ratio > 0.0f)
			{
				slot.mask.Visible = true;
				slot.mask.Size = new Vector2(SLOT_WIDTH, Mathf.RoundToInt(SLOT_HEIGHT * ratio) + 2.0f);
			}
			else
			{
				slot.mask.Visible = false;
			}
		}
		slot.icon.Modulate = ratio > 0.0f ? DISABLED_TINT : Colors.White;
	}

	/// <summary>
	/// 手推车装 / 放植物：装着的格子上加一点绿（其余道具不会用到）
	/// </summary>
	public void set_loaded(StringName item_id, bool loaded)
	{
		if (!_slots.TryGetValue(item_id, out var slot) || slot.icon == null || !IsInstanceValid(slot.icon))
		{
			return;
		}
		slot.icon.Modulate = loaded ? LOADED_TINT : Colors.White;
	}

	/// <summary>
	/// 注册表里的道具定义（按 `sort_order` 排，稳定：同值保持登记顺序）
	/// </summary>
	private static Godot.Collections.Array<ItemDef> _collect_definitions()
	{
		var registries = ModLoader.Instance != null ? ModLoader.Instance.registries : null;
		var defs = new Godot.Collections.Array<ItemDef>();
		if (registries == null)
		{
			Log.Warn("道具栏：注册表集合不可用，按内置三件道具画");
			foreach (ItemDef def in ItemRegistry.build_all())
			{
				defs.Add(def);
			}
			return defs;
		}
		foreach (var id in ItemRegistry.get_registered_ids(registries))
		{
			var def = ItemRegistry.find(registries, id);
			if (def != null)
			{
				defs.Add(def);
			}
		}
		// 插入排序：按 sort_order 升序，同值保持登记顺序（道具栏位置要稳定）
		for (var i = 1; i < defs.Count; i++)
		{
			var current = defs[i];
			var j = i - 1;
			while (j >= 0 && defs[j].sort_order > current.sort_order)
			{
				defs[j + 1] = defs[j];
				j -= 1;
			}
			defs[j + 1] = current;
		}
		return defs;
	}

	private void _build_slot(ItemDef def)
	{
		var root = new Control
		{
			Name = "Item_" + def.id.ToString().Replace(":", "_"),
			Size = new Vector2(SLOT_WIDTH, SLOT_HEIGHT),
			MouseFilter = MouseFilterEnum.Ignore,
		};
		AddChild(root);

		var background = new TextureRect
		{
			Name = "Bg",
			Texture = AssetRegistry.get_texture(SLOT_TEXTURE),
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
			Position = Vector2.Zero,
			Size = new Vector2(SLOT_WIDTH, SLOT_HEIGHT),
			MouseFilter = MouseFilterEnum.Ignore,
		};
		root.AddChild(background);

		var icon_box = new Vector2(SLOT_WIDTH - ICON_INSET * 2.0f, SLOT_HEIGHT - ICON_INSET * 2.0f);
		CanvasItem icon = null;
		// 有 reanim 场景的道具（锤子）走动画器：与打僵尸的锤子光标同一个 `Hammer.scn`，定格在举锤帧
		if (!string.IsNullOrEmpty(def.icon_scene_path))
		{
			var art = ItemIcon.create(def);
			if (art != null)
			{
				art.Name = "Icon";
				root.AddChild(art);
				var center = new Vector2(SLOT_WIDTH * 0.5f, SLOT_HEIGHT * 0.5f);
				ItemIcon.fit_into(art, center, Mathf.Min(icon_box.X, icon_box.Y), 0.92f);
				icon = art;
			}
		}
		if (icon == null)
		{
			var texture_icon = new TextureRect
			{
				Name = "Icon",
				Texture = AssetRegistry.get_texture(def.texture_path),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				Position = new Vector2(ICON_INSET, ICON_INSET),
				Size = icon_box,
				MouseFilter = MouseFilterEnum.Ignore,
			};
			root.AddChild(texture_icon);
			icon = texture_icon;
		}

		var mask = new ColorRect
		{
			Name = "CooldownMask",
			Color = COOLDOWN_TINT,
			Position = Vector2.Zero,
			Size = new Vector2(SLOT_WIDTH, 0.0f),
			MouseFilter = MouseFilterEnum.Ignore,
			Visible = false,
		};
		root.AddChild(mask);

		var click = new Button
		{
			Name = "Click",
			Flat = true,
			FocusMode = FocusModeEnum.None,
			Position = Vector2.Zero,
			Size = new Vector2(SLOT_WIDTH, SLOT_HEIGHT),
		};
		root.AddChild(click);
		var item_id = def.id;
		click.Pressed += () => EmitSignal(SignalName.slot_pressed, item_id);

		var slot = new ItemSlot
		{
			def = def,
			root = root,
			icon = icon,
			mask = mask,
		};
		_slots[def.id] = slot;
		_order.Add(slot);
	}

	/// <summary>按当前 `Size` 把整条贴到左沿锚点上（`place()` 与重排后都走这里）</summary>
	private void _apply_position()
	{
		Position = new Vector2(_left, _top);
	}

	private void _apply_visible()
	{
		Visible = _enabled_any && _host_visible;
	}
}
