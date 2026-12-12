using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一个角色的影子参数（原版 `Plant::DrawShadow()` / `Zombie::DrawShadow()` 的产物）。
///
/// 三条口径都照原版：
///   · 贴图固定 `pak/images/plantshadow.png`（白天）/ `plantshadow2.png`（夜晚），86x36，
///     **左上角锚点**（原版 `TodDrawImageCelCenterScaledF` 名不副实，见 `ShadowSprite`）；
///   · `offset` 就是原版 DrawShadow 里的 `aShadowOffsetX / aShadowOffsetY`（贴图左上角，
///     相对角色场景原点 / reanim 原点的 800x600 坐标）；
///   · `scale_factor` = 原版 `aScale`（植物 0.5 / 1.3 / 1.4、僵尸 0.6 / 1.5 这些例外）。
///
/// 资料出处：`../stabledecompile-master/Lawn/Plant.cpp` 的 `Plant::DrawShadow`（约 4645 行）、
/// `Lawn/Zombie.cpp` 的 `Zombie::DrawShadow`（约 11294 行）与 `Zombie::HasShadow`。
///
/// 只列**例外**：没列出的植物 / 僵尸走默认偏移与 1.0 缩放。id 与
/// `PlantData.PLANTS` / `ZombieData.ZOMBIES` 对齐。
///
/// 僵尸的默认偏移为什么是 (8, 100)：原版先画影子再画身体，影子画在
/// `mPos + (20s - 20, 92)`，而 reanim 原点画在 `mPos + (15, -8)`（s = 1，正常走路），
/// 两者相减即 `(8, 100)`。植物原点是 `mX/mY`（= 格子左上），影子直接是 `(-3, 51)`。
///
/// 僵尸表里写的只是 `DrawShadow()` **类型分支**那一段；`GetDrawPos()` 的 `mImageOffsetX/Y`
/// （撑杆跳 `-6/-11`、橄榄球 `-16`、气球 `17`、跳跳 `16`、雪人 `-20`、巨人 `-8`……）不在这里，
/// 由 `Zombie._shadow_profile()` 用 `ZombieDef.get_draw_offset()` + 运行时 `_image_draw_offset`
/// 叠上去 —— 分开写是因为同一份偏移还要喂动画器，合成一张表会悄悄重复算一遍。
///
/// 移植自 `src/core/entity/shadow_profile.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ShadowProfile : RefCounted
{
	/// <summary>
	/// 植物默认影子偏移（原版 `Plant::DrawShadow` 的 `aShadowOffsetX/-Y = -3/51`）
	/// </summary>
	public static readonly Vector2 PLANT_DEFAULT_OFFSET = new Vector2(-3.0f, 51.0f);

	/// <summary>
	/// 僵尸默认影子偏移（见文件头推导）
	/// </summary>
	public static readonly Vector2 ZOMBIE_DEFAULT_OFFSET = new Vector2(8.0f, 100.0f);

	/// <summary>
	/// 僵尸倒着走（`IsWalkingBackwards()`）的默认偏移：原版通用 reanim 那一支 `aShadowOffsetX += 11`
	/// → 11 − 15 = −4，Y 不变
	/// </summary>
	public static readonly Vector2 ZOMBIE_DEFAULT_BACKWARDS_OFFSET = new Vector2(-4.0f, 100.0f);

	/// <summary>
	/// 植物例外表：id → `{offset, scale, visible}`
	/// </summary>
	public static readonly GodotDictionary PLANT_OVERRIDES = new GodotDictionary
	{
		{ (Variant)"pvz:puff_shroom", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 42.0f) }, { (Variant)"scale", (Variant)0.5f } } },
		{ (Variant)"pvz:sun_shroom", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 42.0f) } } },
		{ (Variant)"pvz:umbrella_leaf", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-5.0f, 50.0f) }, { (Variant)"scale", (Variant)0.5f } } },
		{ (Variant)"pvz:fume_shroom", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 47.0f) }, { (Variant)"scale", (Variant)1.3f } } },
		{ (Variant)"pvz:gloom_shroom", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 47.0f) }, { (Variant)"scale", (Variant)1.3f } } },
		{ (Variant)"pvz:cabbage_pult", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 47.0f) } } },
		{ (Variant)"pvz:melon_pult", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 47.0f) } } },
		{ (Variant)"pvz:winter_melon", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 47.0f) } } },
		{ (Variant)"pvz:kernel_pult", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(0.0f, 47.0f) } } },
		{ (Variant)"pvz:scaredy_shroom", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-9.0f, 55.0f) } } },
		{ (Variant)"pvz:chomper", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-15.0f, 57.0f) } } },
		{ (Variant)"pvz:flower_pot", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-4.0f, 46.0f) } } },
		{ (Variant)"pvz:tall_nut", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 54.0f) }, { (Variant)"scale", (Variant)1.3f } } },
		{ (Variant)"pvz:pumpkin", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 46.0f) }, { (Variant)"scale", (Variant)1.4f } } },
		{ (Variant)"pvz:cactus", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-8.0f, 50.0f) } } },
		{ (Variant)"pvz:plantern", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 57.0f) } } },
		{ (Variant)"pvz:squash", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-3.0f, 56.0f) } } },
		{ (Variant)"pvz:lily_pad", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:starfruit", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:tangle_kelp", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:sea_shroom", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:cob_cannon", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:spikeweed", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:spike_rock", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		// 原版 `Plant::DrawShadow()` 对咬咬碑的条件是 `SEED_GRAVEBUSTER && IsOnBoard()` ——
		// 只有已经在场上的才不画影子；本作图鉴 / 预览走烘好的 R2GA 场景，不建 `Plant` 也不建影子，
		// 场上那株又一定 `IsOnBoard()`，所以这里恒 false 与原版一致
		{ (Variant)"pvz:grave_buster", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:cattail", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:coffee_bean", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
	};

	/// <summary>
	/// 僵尸例外表：id → `{offset, back, scale, visible}`；`offset` 只含原版类型分支那一段
	/// （`DrawShadow()` 里的 ±11 / 20+21s / 36 / 29……），`mImageOffset` 归 `Zombie._shadow_profile()`
	///
	/// `back` = 原版 `IsWalkingBackwards()` 那一支（魅惑 / 矿工出土 / 雪人逃跑 / 掉头走）的偏移，
	/// 没写就走 `ZOMBIE_DEFAULT_BACKWARDS_OFFSET`（通用 reanim 的 +11）；原版正反两面同值的
	/// （巨人 / 气球 / 蹦极）必须显式写成和 `offset` 一样，否则会掉到默认那一支。
	///
	/// 已知近似：橄榄球正面的 `20 + 21 * mScaleZombie` 里那一项随缩放走，这里按 s = 1 写死 41，
	/// 所以「小小大僵尸」（s = 0.5）时影子比原版偏右约 10 px。
	/// </summary>
	public static readonly GodotDictionary ZOMBIE_OVERRIDES = new GodotDictionary
	{
		{ (Variant)"pvz:zomboni", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:catapult", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:boss", (Variant)new GodotDictionary { { (Variant)"visible", (Variant)false } } },
		{ (Variant)"pvz:football", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(26.0f, 116.0f) }, { (Variant)"back", (Variant)new Vector2(-26.0f, 116.0f) } } },
		{ (Variant)"pvz:newspaper", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(14.0f, 104.0f) }, { (Variant)"back", (Variant)new Vector2(-10.0f, 104.0f) } } },
		{ (Variant)"pvz:pole_vaulter", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(21.0f, 111.0f) }, { (Variant)"back", (Variant)new Vector2(-20.0f, 111.0f) } } },
		{ (Variant)"pvz:bobsled", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(5.0f, 113.0f) }, { (Variant)"back", (Variant)new Vector2(-2.0f, 113.0f) } } },
		{ (Variant)"pvz:imp", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(10.0f, 107.0f) }, { (Variant)"back", (Variant)new Vector2(-2.0f, 107.0f) }, { (Variant)"scale", (Variant)0.6f } } },
		{ (Variant)"pvz:digger", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(2.0f, 105.0f) }, { (Variant)"back", (Variant)new Vector2(-1.0f, 105.0f) } } },
		{ (Variant)"pvz:snorkel", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(20.0f, 105.0f) }, { (Variant)"back", (Variant)new Vector2(-17.0f, 105.0f) } } },
		{ (Variant)"pvz:dolphin_rider", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(4.0f, 111.0f) }, { (Variant)"back", (Variant)new Vector2(0.0f, 111.0f) } } },
		{ (Variant)"pvz:yeti", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-12.0f, 120.0f) }, { (Variant)"back", (Variant)new Vector2(5.0f, 120.0f) } } },
		{ (Variant)"pvz:gargantuar", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(12.0f, 107.0f) }, { (Variant)"back", (Variant)new Vector2(12.0f, 107.0f) }, { (Variant)"scale", (Variant)1.5f } } },
		{ (Variant)"pvz:redeye_gargantuar", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(12.0f, 107.0f) }, { (Variant)"back", (Variant)new Vector2(12.0f, 107.0f) }, { (Variant)"scale", (Variant)1.5f } } },
		{ (Variant)"pvz:balloon", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(8.0f, 113.0f) }, { (Variant)"back", (Variant)new Vector2(8.0f, 113.0f) } } },
		{ (Variant)"pvz:bungee", (Variant)new GodotDictionary { { (Variant)"offset", (Variant)new Vector2(-4.0f, 100.0f) }, { (Variant)"back", (Variant)new Vector2(-4.0f, 100.0f) } } },
	};

	/// <summary>
	/// 是否画影子
	/// </summary>
	public bool visible = true;

	/// <summary>
	/// 影子贴图左上角相对角色原点的偏移（800x600 像素；绘制时中心再 + 贴图半尺寸）
	/// </summary>
	public Vector2 offset = Vector2.Zero;

	/// <summary>
	/// 影子缩放（原版 `aScale`）
	/// </summary>
	public float scale_factor = 1.0f;

	/// <summary>
	/// 竖向额外缩放（原版个别分支只改 `aScaleY`：屋顶清洁车 1.2，其余一律 1.0）
	/// </summary>
	public float scale_y_factor = 1.0f;

	/// <summary>
	/// 倒着走（`IsWalkingBackwards()`）时用的左上角偏移；`has_backwards_offset` 为 false 时无效
	/// </summary>
	public Vector2 backwards_offset = Vector2.Zero;

	/// <summary>
	/// 原版有没有 `IsWalkingBackwards()` 那一支（植物全部没有，位置不随朝向变）
	/// </summary>
	public bool has_backwards_offset = false;

	/// <summary>
	/// 植物影子参数（按 `plant` 表 id）：原版 `Plant::DrawShadow()` 与朝向无关，没有反向那一支
	/// </summary>
	public static ShadowProfile for_plant(StringName plant_id)
	{
		return _build(PLANT_DEFAULT_OFFSET, PLANT_OVERRIDES.ContainsKey(plant_id) ? PLANT_OVERRIDES[plant_id] : default);
	}

	/// <summary>
	/// 僵尸影子参数（按 `zombie` 表 id）：默认带通用 reanim 的反向偏移，表里可覆盖
	/// </summary>
	public static ShadowProfile for_zombie(StringName zombie_id)
	{
		return _build(ZOMBIE_DEFAULT_OFFSET, ZOMBIE_OVERRIDES.ContainsKey(zombie_id) ? ZOMBIE_OVERRIDES[zombie_id] : default,
			true, ZOMBIE_DEFAULT_BACKWARDS_OFFSET);
	}

	public static ShadowProfile _build(Vector2 default_offset, Variant @override,
		bool has_backwards = false, Vector2 backwards_default = default)
	{
		var profile = new ShadowProfile();
		profile.offset = default_offset;
		profile.has_backwards_offset = has_backwards;
		profile.backwards_offset = backwards_default;
		if (@override.VariantType == Variant.Type.Dictionary)
		{
			var data = @override.AsGodotDictionary();
			profile.visible = data.ContainsKey("visible") ? data["visible"].AsBool() : true;
			if (data.ContainsKey("offset") && data["offset"].VariantType == Variant.Type.Vector2)
			{
				profile.offset = data["offset"].AsVector2();
			}
			if (data.ContainsKey("back") && data["back"].VariantType == Variant.Type.Vector2)
			{
				profile.backwards_offset = data["back"].AsVector2();
			}
			profile.scale_factor = data.ContainsKey("scale") ? data["scale"].AsSingle() : 1.0f;
		}
		return profile;
	}
}
