using Godot;

namespace Pvz;

/// <summary>
/// `item` 注册表：道具 id → `ItemDef`（图标 / 冷却 / 跟手预览）。
///
/// 登记时机与植物 / 僵尸 / 子弹一致：`CoreBattleContent.register_all()`，早于任何模组
/// `on_load()`。本类不引用 `ModLoader`（避免脚本环），取用方自己传 `ModLoader.registries` 进来。
///
/// 本体三件道具（设置页三个开关分别放行，见 `GameplaySettings`）：
///   · `pvz:glove` 手套：点植物 → 点空地，把植物挪过去，冷却 30 秒；
///   · `pvz:hammer` 锤子：点一下，小范围（3x3 格）僵尸各吃 1800 伤害，冷却 60 秒；
///   · `pvz:wheelbarrow` 手推车：空车只能点植物（把它装进车），装车前点空地 = 该植物的种子包，
///     冷却 60 秒（装上 / 放下的行为在 `BattleItems`，本表只管数据）。
///
/// 行为不登记在表里（`ItemDef` 只有数据）：道具怎么用由战斗侧 `BattleItems` 按 id 分派，
/// 模组加新道具时要么在 `BattleItems` 里接一支，要么自己建 `HeldItem` 给回调（见 `HeldItem` 注释）。
/// </summary>
public partial class ItemRegistry : RefCounted
{
	/// <summary>
	/// 注册表名
	/// </summary>
	public static readonly StringName TABLE = "item";

	#region 本体道具 id

	public static readonly StringName GLOVE = "pvz:glove";
	public static readonly StringName HAMMER = "pvz:hammer";
	public static readonly StringName WHEELBARROW = "pvz:wheelbarrow";

	/// <summary>
	/// 图标：禅境花园的园艺手套（`IMAGE_ZEN_GARDENGLOVE`，80x80）
	/// </summary>
	public const string GLOVE_TEXTURE = "res://pak/images/Zen_GardenGlove.png";

	/// <summary>
	/// 图标：禅境花园的独轮车（`IMAGE_ZEN_WHEELBARROW`，83x83）
	/// </summary>
	public const string WHEELBARROW_TEXTURE = "res://pak/images/Zen_WheelBarrow.png";

	public const float GLOVE_COOLDOWN = 30.0f;
	public const float HAMMER_COOLDOWN = 60.0f;
	public const float WHEELBARROW_COOLDOWN = 60.0f;

	#endregion

	#region 登记

	/// <summary>
	/// 本体三件道具的定义（顺序 = 道具栏顺序）
	/// </summary>
	public static Godot.Collections.Array<ItemDef> build_all()
	{
		// 锤子走 reanim 路基（与打僵尸的锤子光标同一份场景 / 动作 / 倍率），不贴单张图
		var hammer = _make(HAMMER, "锤子", "", HAMMER_COOLDOWN, 1);
		hammer.icon_scene_path = HammerCursor.ANIM_SCENE;
		hammer.icon_scene_name = "Hammer";
		hammer.icon_anim = HammerCursor.ANIM;
		hammer.icon_anim_speed = HammerCursor.ANIM_SPEED;
		hammer.preview_scale = 1.0f;
		hammer.cursor_offset = HammerCursor.DRAW_OFFSET;
		return new Godot.Collections.Array<ItemDef>
		{
			_make(GLOVE, "手套", GLOVE_TEXTURE, GLOVE_COOLDOWN, 0),
			hammer,
			_make(WHEELBARROW, "手推车", WHEELBARROW_TEXTURE, WHEELBARROW_COOLDOWN, 2),
		};
	}

	/// <summary>
	/// 把本体道具全部登记进 `item` 表；返回成功条数
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("ItemRegistry：注册表集合不可用，道具登记被跳过");
			return 0;
		}
		registries.define_schema(TABLE, EntrySchema.ForObject<ItemDef>("item"));
		int registered = 0;
		foreach (ItemDef def in build_all())
		{
			if (!def.is_valid())
			{
				Log.Error($"ItemRegistry：道具数据不完整，登记被跳过（{def.id}）");
				continue;
			}
			if (registries.register(TABLE, def.id, def))
			{
				registered += 1;
			}
		}
		return registered;
	}

	private static ItemDef _make(StringName id, string display_name, string texture_path, float cooldown_seconds, int sort_order)
	{
		return new ItemDef
		{
			id = id,
			display_name = display_name,
			texture_path = texture_path,
			cooldown_seconds = cooldown_seconds,
			sort_order = sort_order,
			preview_scale = 0.55f,
			cursor_offset = new Vector2(-18.0f, -22.0f),
		};
	}

	#endregion

	#region 取用

	/// <summary>
	/// 按 id 取道具定义；表没建 / 没这条 / id 非法都返回 null（不记 error，查询是正常路径）
	/// </summary>
	public static ItemDef find(ModRegistries registries, Variant item_id)
	{
		return RegistryAccess.find<ItemDef>(registries, TABLE, item_id);
	}

	/// <summary>
	/// 已登记的道具 id（登记顺序 = `build_all()`）
	/// </summary>
	public static Godot.Collections.Array<StringName> get_registered_ids(ModRegistries registries)
	{
		return RegistryAccess.ids(registries, TABLE);
	}

	#endregion
}
