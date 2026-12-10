using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一张种子包卡片（`card` 注册表里的值）：卡槽栏显示什么、多少钱、冷却多久。
///
/// 本类只带**卡片自己的**数据，不是植物定义：卡面动画、阳光、冷却是从 `PlantDef`
/// 抄过来的快照，卡片 id 目前与植物 id 同源（`pvz:peashooter`），等有僵尸卡 / 特殊按钮卡
/// 再加 `kind` 与各自的来源字段。
///
/// 卡面：直接用植物动画场景 `source_scene`（R2GA 产物），播 `thumbnail_animation`
/// 那一帧的动画。走哪条动作由植物表的 `card_pose` 决定（默认待机），对应原版
/// `ReanimatorCache` 的逐植物特判；原版卡面是静态缓存图，这里会动，见 `docs/模块/卡槽.md` 的差异一节。
///
/// 初始冷却照原版 `SeedPacket::SetPacketType()`：
///   · 升级植物（机枪 / 双子 / 忧郁 / 香蒲 / 冰瓜 / 吸金磁 / 地刺王 / 玉米加农炮 / 模仿者）→ 35 秒；
///   · 冷却 30 秒的普通卡 → 20 秒；
///   · 其余开局就能点。
///
/// 移植自 `src/core/card/card_def.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class CardDef : RefCounted
{
	/// <summary>
	/// 原版 `Plant::IsUpgrade()` 的九张升级植物（`pvz:` 命名空间）
	/// </summary>
	public static readonly Godot.Collections.Array<StringName> UPGRADE_PLANTS = new Godot.Collections.Array<StringName>
	{
		"pvz:gatling_pea",
		"pvz:twin_sunflower",
		"pvz:gloom_shroom",
		"pvz:cattail",
		"pvz:winter_melon",
		"pvz:gold_magnet",
		"pvz:spike_rock",
		"pvz:cob_cannon",
		"pvz:imitater",
	};

	/// <summary>
	/// 原版 `SetPacketType()` 里「冷却 30 秒的卡开局变 20 秒」的判定
	/// </summary>
	public const int SHORT_REFRESH_TICKS = 3000;

	public const float SHORT_REFRESH_INITIAL = 20.0f;

	public const float UPGRADE_INITIAL = 35.0f;

	/// <summary>
	/// 卡片种类：植物卡（默认） / 僵尸卡（我是僵尸）
	/// </summary>
	public enum Kind
	{
		PLANT,
		ZOMBIE,
	}

	/// <summary>
	/// 带命名空间的卡片 id（植物卡与植物 id 同源；僵尸卡与僵尸 id 同源）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 卡片种类
	/// </summary>
	public Kind kind = Kind.PLANT;

	/// <summary>
	/// 卡面动画的来源植物 id（僵尸卡留空）
	/// </summary>
	public StringName plant_id = "";

	/// <summary>
	/// 卡面动画的来源僵尸 id（我是僵尸的僵尸卡）
	/// </summary>
	public StringName zombie_id = "";

	/// <summary>
	/// 卡面底板帧号覆盖（0 = 按 [method get_packet_style] 的默认规则）。
	/// 僵尸水族馆两张卡用 `seeds.png` 第 7/8 帧的蓝色底板（原版 `SEED_ZOMBIQUARIUM_SNORKLE/TROPHY`）。
	/// </summary>
	public int packet_style_override = 0;

	/// <summary>
	/// 不画卡面动画：底板自带图案（水族馆的蓝色卡：潜水僵尸脸 / 奖杯）
	/// </summary>
	public bool hide_thumbnail = false;

	/// <summary>
	/// 界面显示名
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 阳光消耗
	/// </summary>
	public int sun_cost = 0;

	/// <summary>
	/// 种下之后的冷却时间（秒）
	/// </summary>
	public float refresh_seconds = 0.0f;

	/// <summary>
	/// 卡面动画场景（R2GA 生成的 `PackedScene` 路径）
	/// </summary>
	public string source_scene = "";

	/// <summary>
	/// 卡面播放的完整动画名（`PeaShooterSingle_full_idle` 之类）
	/// </summary>
	public StringName thumbnail_animation = "";

	/// <summary>
	/// 来源植物定义（只读引用；模组卡可以没有）
	/// </summary>
	public PlantDef plant_def = null;

	/// <summary>
	/// 模仿者复制的那张卡：非空 = 这是「模仿者卡」，`plant_id` 已经是被模仿的植物
	/// </summary>
	public StringName imitater_target = "";

	/// <summary>
	/// 模仿者复制出来的卡（卡面要洗淡、底板仍按普通卡画）
	/// </summary>
	public bool is_imitater_copy = false;

	/// <summary>
	/// 僵尸卡的卡面缩放 / 落点（原版 `DrawSeedPacket()` 的僵尸分支；植物卡不用）
	///
	/// `zombie_thumbnail_offset` = 原版 switch 表里的 `offsetX / offsetY` 原值，单位是**卡面像素**
	/// （原版乘的是种子包缩放，不是模型缩放）；`zombie_thumbnail_scale` = 表里的 `theDrawScale`。
	/// </summary>
	public float zombie_thumbnail_scale = 0.35f;

	public Vector2 zombie_thumbnail_offset = new Vector2(-3.0f, -7.0f);

	/// <summary>
	/// 原版 `ReanimatorCache::MakeCachedZombieFrame()` 把这只僵尸的 reanim 画在缓存画布的哪个点：
	/// 默认 `(40,40)`（画布 200x210），巨人系 `aPosY = 60`，冰车 `aPosX = 140`。
	/// 卡面动画器的原点 = reanim 原点，所以这一层偏移要按**模型缩放**折算进落点。
	/// </summary>
	public Vector2 zombie_thumbnail_canvas = new Vector2(40.0f, 40.0f);

	/// <summary>
	/// 卡面是一张单图（而不是动画）：原版 `DrawSeedType()` 里 `SEED_ZOMBIE_GRAVESTONE` 走
	/// `TodDrawImageCelScaledF(IMAGE_MP_TOMBSTONE, ...)`，路径为空就照旧走动画
	/// </summary>
	public string seed_body_texture = "";

	/// <summary>单图卡面的缩放（原版 `theDrawScale`）</summary>
	public float seed_body_scale = 0.5f;

	/// <summary>单图卡面左上角在 50x70 卡面里的像素落点（原版 `offsetX*s` / `(offsetY+1)*s` 算好的结果）</summary>
	public Vector2 seed_body_offset = Vector2.Zero;

	/// <summary>
	/// 只在坚果保龄球的传送带上出现的卡（坚果 / 爆炸坚果 / 巨型坚果）：不进选卡池 / 卡槽
	/// </summary>
	public bool bowling_only = false;

	/// <summary>
	/// 只在禅境花园出现的植物（幼苗）：原版不在选卡列表里，也不进选卡池 / 卡槽
	/// </summary>
	public bool garden_only = false;

	/// <summary>
	/// 是不是僵尸卡（我是僵尸的卡槽：点草坪放僵尸，不种植物）
	/// </summary>
	public bool is_zombie()
	{
		return kind == Kind.ZOMBIE;
	}

	/// <summary>
	/// 从僵尸定义生成一张僵尸卡（我是僵尸专用）
	///
	/// [param sun_cost] 原版 `Plant::GetSeedCost()` 的僵尸分支；[param scale] / [param offset]
	/// 是卡面缓存图（`ReanimatorCache::MakeCachedZombieFrame()`）套进 50x70 后的缩放与落点。
	/// </summary>
	public static CardDef from_zombie_def(ZombieDef def, int sun_cost, float scale = 0.35f, Vector2 offset = default,
		Vector2 canvas = default, StringName pose = default)
	{
		var card = new CardDef();
		if (def == null)
		{
			return card;
		}
		card.kind = Kind.ZOMBIE;
		card.id = def.id;
		card.zombie_id = def.id;
		card.display_name = def.display_name;
		card.sun_cost = sun_cost;
		card.refresh_seconds = 0.0f;
		card.source_scene = def.scene_path;
		// 原版 `MakeCachedZombieFrame()` 的 `aTrackName`：默认 `anim_idle`，撑杆跳用 `anim_walk`
		//
		// 注意 `pose = default` 是**空壳 StringName**（句柄 0），和 `new StringName("")` 不是一个值：
		// 只写 `pose != ""` 会把它判成「指定了动作」，于是 `get_animation_name(空)` 返回 ""、
		// 再掉到下面 walk 的兜底 —— 结果整池僵尸卡面全变成走路首帧（气球卡看着像没打气）。
		var has_pose = pose != default && pose != new StringName("");
		card.thumbnail_animation = has_pose
			? def.get_animation_name(pose)
			: def.get_animation_name(ZombieDef.ROLE_IDLE);
		if (card.thumbnail_animation == "")
		{
			card.thumbnail_animation = def.get_animation_name(ZombieDef.ROLE_WALK);
		}
		/* 签名里的 `offset = default` 是 (0,0)，源版默认是 (-3,-7)：
		   调用方没给落点时按源版补齐，显式传值不受影响。 */
		card.zombie_thumbnail_scale = scale;
		card.zombie_thumbnail_offset = offset == Vector2.Zero ? new Vector2(-3.0f, -7.0f) : offset;
		card.zombie_thumbnail_canvas = canvas == Vector2.Zero ? new Vector2(40.0f, 40.0f) : canvas;
		return card;
	}

	/// <summary>
	/// 从植物定义生成卡片（卡 id 与植物 id 同源）
	/// </summary>
	public static CardDef from_plant_def(PlantDef def)
	{
		var card = new CardDef();
		if (def == null)
		{
			return card;
		}
		card.id = def.id;
		card.plant_id = def.id;
		card.display_name = def.display_name;
		card.sun_cost = def.sun_cost;
		card.refresh_seconds = def.refresh_seconds;
		card.source_scene = def.scene_path;
		card.thumbnail_animation = _resolve_thumbnail_animation(def);
		card.plant_def = def;
		card.bowling_only = def.is_bowling_only();
		card.garden_only = def.is_garden_only();
		return card;
	}

	/// <summary>
	/// 卡面定格在哪条动画：植物表 `card_pose` 点名的动作，没点名就是待机
	///
	/// 原版卡面不是「植物当前状态」，而是 `ReanimatorCache` 挑好的一条定格（土豆地雷用
	/// `anim_armed`，因为它的待机只有一撮土；阳光菇用大形态 `anim_bigidle`）。点名了但这条
	/// 动作在这株植物上不存在时退回待机，别让卡面空着。
	/// </summary>
	public static StringName _resolve_thumbnail_animation(PlantDef def)
	{
		StringName pose = def.card_pose;
		if (pose != "" && pose != PlantDef.ROLE_IDLE)
		{
			StringName pose_anim = def.get_animation_name(pose);
			if (pose_anim != "")
			{
				return pose_anim;
			}
			Log.Warn($"CardDef：{def.id} 没有卡面动作 {pose}，退回待机");
		}
		return def.get_animation_name(PlantDef.ROLE_IDLE);
	}

	/// <summary>
	/// 升级植物（紫卡）：原版卡面换紫色底板，开局带 35 秒冷却
	///
	/// 模仿者的复制卡不算紫卡：原版它的 `mPacketType` 仍是 `SEED_IMITATER`（普通底板），
	/// 只是卡面植物换成被模仿的那张、整张洗淡。
	/// </summary>
	public bool is_upgrade()
	{
		return !is_imitater_copy && UPGRADE_PLANTS.Contains(plant_id);
	}

	/// <summary>
	/// 开局自带的冷却（秒）；0 = 开局就能点
	///
	/// 模仿者复制卡按**被模仿的那张**的规则算（原版 `SeedPacket::SetPacketType()` 用
	/// `mImitaterType` 查 `Plant::GetRefreshTime()`）。
	/// </summary>
	public float get_initial_cooldown()
	{
		StringName source = is_imitater_copy ? imitater_target : plant_id;
		if (UPGRADE_PLANTS.Contains(source))
		{
			return UPGRADE_INITIAL;
		}
		if (Mathf.RoundToInt(refresh_seconds * 100.0f) == SHORT_REFRESH_TICKS)
		{
			return SHORT_REFRESH_INITIAL;
		}
		return 0.0f;
	}

	/// <summary>
	/// 造一张「模仿者复制卡」：卡面 / 价格 / 冷却全取被模仿的卡，只是 id 记成模仿者
	///
	/// 原版 `SeedPacket` 拿 `mPacketType = SEED_IMITATER` + `mImitaterType` 两个字段画卡：
	/// 底板仍按普通卡，卡面植物换成 `mImitaterType` 并洗淡，价格 / 冷却也取它。
	/// </summary>
	public static CardDef make_imitater_copy(CardDef target)
	{
		if (target == null || target.plant_id == "")
		{
			return null;
		}
		var card = new CardDef();
		card.id = "pvz:imitater";
		card.plant_id = target.plant_id;
		card.display_name = target.display_name;
		card.sun_cost = target.sun_cost;
		card.refresh_seconds = target.refresh_seconds;
		card.source_scene = target.source_scene;
		card.thumbnail_animation = target.thumbnail_animation;
		card.plant_def = target.plant_def;
		card.imitater_target = target.plant_id;
		card.is_imitater_copy = true;
		return card;
	}

	/// <summary>
	/// 卡面底板样式：升级卡 1、普通卡 2（= `pak/images/seeds.png` 的帧号）
	///
	/// 普通卡在 `SeedPacketWidget` 里会先试 2 倍图 `SeedPacket_Larger.png`（原版
	/// `IMAGE_SEEDPACKET_LARGER` 缩一半画），本 pak 没有升级卡的 2 倍图，仍用第 1 帧。
	/// </summary>
	public int get_packet_style()
	{
		if (packet_style_override > 0)
		{
			return packet_style_override;
		}
		return is_upgrade() ? 1 : 2;
	}

	public bool is_valid()
	{
		return id != "" && display_name.Length > 0;
	}
}
