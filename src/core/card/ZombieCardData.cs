using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 我是僵尸（I, Zombie）的僵尸卡静态表：僵尸 id → 阳光价 / 卡面缩放落点。
///
/// 数据来源：
///   · 阳光价 —— 原版 `Plant::GetSeedCost()` 的 `SEED_ZOMBIE_*` 分支；PC 版没有对战卡的扩展僵尸
///     （读报 / 跳跳 / 冰车 / 投石车 / 小丑 / 雪人 / 雪橇 / 海豚 / 垃圾桶）取电视版
///     `GetVSCostLegacy` 的档，`GetVSCost` 有专门数的按新表；
///   · 卡面缩放 / 落点 —— 原版 `DrawSeedPacket()` 的 `switch (aSeedType)`（僵尸卡用
///     `MakeCachedZombieFrame()` 的 idle 首帧，再按这张表缩放进 50x70 的卡面）。
///
/// 两只僵尸共用一份 `Zombie.reanim` 的（普通 / 旗帜 / 路障 / 铁桶 / 铁门 / 垃圾桶）靠 `ZombieData`
/// 的 hidden / shown 分层；只有伴舞（舞王召唤）没有卡 —— 它在原版里不是 MP 种子（`SEED_BACKUP_DANCER`
/// 不在选卡池里），进不了对战池。
/// 卡 id 与僵尸 id 同源（`pvz:normal`），与植物卡在同一张 `card` 注册表里但 id 不冲突。
///
/// 移植自 `src/core/card/zombie_card_data.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieCardData : RefCounted
{
	/// <summary>
	/// 僵尸卡：`id: [阳光价, 卡面缩放, 卡面落点]`，可选第 4 / 5 项是
	/// 「缓存画布锚点」与「卡面定格的动作」（只有原版特例的那几只才写）。
	///
	/// 落点是原版 `SeedPacket.cpp` switch 表里的 `offsetX / offsetY` 原值（不是最终像素），
	/// 缩放是表里的 `theDrawScale`。三者再加上 `CardDef.zombie_thumbnail_canvas`
	/// （`MakeCachedZombieFrame()` 把 reanim 画在 256 画布的哪一点）一起落到卡面。
	/// </summary>
	public static readonly GodotDictionary CARDS = new GodotDictionary
	{
		{ (Variant)"pvz:normal", (Variant)new GodotArray { (Variant)50, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		// 旗帜僵尸：原版 `SEED_ZOMBIE_FLAG` 卡面是「举旗的普通僵尸」（`MakeCachedZombieFrame(ZOMBIE_FLAG)`），
		// 卡面价 300（电视版旧表价），新平衡表里再压到 175；
		// 缩放 / 落点照 `SeedPacket.cpp` 494-506：和普通僵尸同一档 0.35 / (-3,-7)
		{ (Variant)"pvz:flag", (Variant)new GodotArray { (Variant)300, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:cone", (Variant)new GodotArray { (Variant)75, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:bucket", (Variant)new GodotArray { (Variant)125, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:screen_door", (Variant)new GodotArray { (Variant)100, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		// 撑杆跳：原版表是 -8/-12，且缓存图取的是 `anim_walk`（`MakeCachedZombieFrame()` 的
		// `else if (ZOMBIE_POLEVAULTER) aTrackName = "anim_walk"`），不是待机
		{ (Variant)"pvz:pole_vaulter", (Variant)new GodotArray { (Variant)75, (Variant)0.35f, (Variant)new Vector2(-8.0f, -12.0f), (Variant)new Vector2(40.0f, 40.0f), (Variant)ZombieDef.ROLE_WALK } },
		{ (Variant)"pvz:football", (Variant)new GodotArray { (Variant)175, (Variant)0.33f, (Variant)new Vector2(-7.0f, -9.0f) } },
		{ (Variant)"pvz:dancer", (Variant)new GodotArray { (Variant)350, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:imp", (Variant)new GodotArray { (Variant)50, (Variant)0.40f, (Variant)new Vector2(-12.0f, -17.0f) } },
		// 电视版 VS 池里的扩展僵尸（PC 版没有对应对战卡）：卡面缩放 / 落点照电视版
		// `SeedPacket.cpp` 的分组，画布锚点照电视版 `ReanimatorCache::MakeCachedZombieFrame()`
		{ (Variant)"pvz:super_fan_imp", (Variant)new GodotArray { (Variant)50, (Variant)0.40f, (Variant)new Vector2(-12.0f, -17.0f) } },
		{ (Variant)"pvz:trash_can", (Variant)new GodotArray { (Variant)50, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		// 读报：和普通僵尸同档（`SEED_ZOMBIE_NEWSPAPER` 落在 494-506 那一组）
		{ (Variant)"pvz:newspaper", (Variant)new GodotArray { (Variant)50, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		// 跳跳：卡面定格取 `anim_pogo`（`MakeCachedZombieFrame()` 的 `aTrackName` 特例），不是待机首帧；
		// 卡面价照电视版旧表 225（新平衡表再压到 125）
		{ (Variant)"pvz:pogo", (Variant)new GodotArray { (Variant)225, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f), (Variant)new Vector2(40.0f, 40.0f), (Variant)new StringName("pogo") } },
		// 冰车：电视版把画布锚点挪到 `aPosX = 140`（车头在画布右侧），缩放 0.23 / (-5,3)。
		// 定格帧取 `drive`：这份 reanim 没有 `anim_idle`（只有 drive / wheelie1 / wheelie2），
		// 原版 `SetFramesForLayer("anim_idle")` 失败后停的就是 drive 的第 0 帧
		{ (Variant)"pvz:zomboni", (Variant)new GodotArray { (Variant)175, (Variant)0.23f, (Variant)new Vector2(-5.0f, 3.0f), (Variant)new Vector2(140.0f, 40.0f), (Variant)new StringName("drive") } },
		// 投石车：0.23 / (1,3)
		{ (Variant)"pvz:catapult", (Variant)new GodotArray { (Variant)200, (Variant)0.23f, (Variant)new Vector2(1.0f, 3.0f) } },
		// 小丑（玩偶匣）：0.35 / (-3,-10)
		{ (Variant)"pvz:jack_in_the_box", (Variant)new GodotArray { (Variant)100, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		// 下面三只是在电视版二进制里只走 `mSeedCost` 的扩展僵尸（`GetVSCostLegacy` 没列具体档），
		// 卡面价按电视版新表的数填（`GetVSCost` 的 BOBSLED / YETI 50、DOLPHIN_RIDER 75）
		{ (Variant)"pvz:yeti", (Variant)new GodotArray { (Variant)50, (Variant)0.32f, (Variant)new Vector2(1.0f, -7.0f) } },
		{ (Variant)"pvz:bobsled", (Variant)new GodotArray { (Variant)50, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		{ (Variant)"pvz:dolphin_rider", (Variant)new GodotArray { (Variant)75, (Variant)0.35f, (Variant)new Vector2(-3.0f, -12.0f) } },
		{ (Variant)"pvz:balloon", (Variant)new GodotArray { (Variant)150, (Variant)0.35f, (Variant)new Vector2(-3.0f, -5.0f) } },
		{ (Variant)"pvz:digger", (Variant)new GodotArray { (Variant)125, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		{ (Variant)"pvz:ladder", (Variant)new GodotArray { (Variant)150, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		{ (Variant)"pvz:bungee", (Variant)new GodotArray { (Variant)125, (Variant)0.30f, (Variant)new Vector2(1.0f, -1.0f) } },
		// 巨人：原版 `MakeCachedZombieFrame()` 对巨人系把画布锚点下移到 `aPosY = 60`
		{ (Variant)"pvz:gargantuar", (Variant)new GodotArray { (Variant)300, (Variant)0.23f, (Variant)new Vector2(4.0f, 3.0f), (Variant)new Vector2(40.0f, 60.0f) } },
		// 僵尸水族馆的「购买潜水僵尸」卡（原版 `SEED_ZOMBIQUARIUM_SNORKLE`，100 阳光）
		{ (Variant)"pvz:snorkel", (Variant)new GodotArray { (Variant)100, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
	};

	/// <summary>
	/// 从 `zombie` 表派生僵尸卡；返回成功条数
	///
	/// 必须在 `ZombieRegistry.register_into()` 之后调用（依赖僵尸已登记）。
	/// </summary>
	public static int register_into(ModRegistries registries)
	{
		if (registries == null)
		{
			Log.Error("ZombieCardData：注册表集合不可用，僵尸卡登记被跳过");
			return 0;
		}
		int registered = 0;
		foreach (Variant key in CARDS.Keys)
		{
			StringName zombie_id = key.AsStringName();
			ZombieDef def = ZombieRegistry.find(registries, zombie_id);
			if (def == null)
			{
				Log.Error($"ZombieCardData：僵尸 {zombie_id} 没登记，对应僵尸卡被跳过");
				continue;
			}
			GodotArray row = ((Variant)CARDS[key]).AsGodotArray();
			var canvas = row.Count > 3 ? row[3].AsVector2() : Vector2.Zero;
			var pose = row.Count > 4 ? row[4].AsStringName() : new StringName("");
			CardDef card = CardDef.from_zombie_def(def, row[0].AsInt32(), row[1].AsSingle(), row[2].AsVector2(), canvas, pose);
			if (zombie_id == "pvz:snorkel")
			{
				// 原版 `SEED_ZOMBIQUARIUM_SNORKLE`：`seeds.png` 第 7 帧蓝色底板，自带潜水僵尸脸
				card.packet_style_override = 7;
				card.hide_thumbnail = true;
			}
			if (!card.is_valid())
			{
				Log.Error($"ZombieCardData：僵尸卡数据不完整（{zombie_id}），登记被跳过");
				continue;
			}
			if (registries.register(CardRegistry.TABLE, card.id, card))
			{
				registered += 1;
			}
		}
		return registered;
	}
}
