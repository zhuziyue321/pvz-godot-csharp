using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 我是僵尸（I, Zombie）的僵尸卡静态表：僵尸 id → 阳光价 / 卡面缩放落点。
///
/// 数据来源：
///   · 阳光价 —— 原版 `Plant::GetSeedCost()` 的 `SEED_ZOMBIE_*` 分支；
///   · 卡面缩放 / 落点 —— 原版 `DrawSeedPacket()` 的 `switch (aSeedType)`（僵尸卡用
///     `MakeCachedZombieFrame()` 的 idle 首帧，再按这张表缩放进 50x70 的卡面）。
///
/// 只有我是僵尸里真正会进卡槽的僵尸才登记；伴舞（舞王召唤）/ 跳跳 / 冰车这些没有卡。
/// 卡 id 与僵尸 id 同源（`pvz:normal`），与植物卡在同一张 `card` 注册表里但 id 不冲突。
///
/// 移植自 `src/core/card/zombie_card_data.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieCardData : RefCounted
{
	/// <summary>
	/// 僵尸卡：`id: [阳光价, 卡面缩放, 卡面落点]`
	/// </summary>
	public static readonly GodotDictionary CARDS = new GodotDictionary
	{
		{ (Variant)"pvz:normal", (Variant)new GodotArray { (Variant)50, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:cone", (Variant)new GodotArray { (Variant)75, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:bucket", (Variant)new GodotArray { (Variant)125, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:screen_door", (Variant)new GodotArray { (Variant)100, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		{ (Variant)"pvz:pole_vaulter", (Variant)new GodotArray { (Variant)75, (Variant)0.35f, (Variant)new Vector2(-24.25f, -12.0f) } },
		{ (Variant)"pvz:football", (Variant)new GodotArray { (Variant)175, (Variant)0.33f, (Variant)new Vector2(-7.0f, -9.0f) } },
		{ (Variant)"pvz:dancer", (Variant)new GodotArray { (Variant)350, (Variant)0.35f, (Variant)new Vector2(-3.0f, -7.0f) } },
		{ (Variant)"pvz:imp", (Variant)new GodotArray { (Variant)50, (Variant)0.40f, (Variant)new Vector2(-12.0f, -17.0f) } },
		{ (Variant)"pvz:balloon", (Variant)new GodotArray { (Variant)150, (Variant)0.35f, (Variant)new Vector2(-3.0f, -5.0f) } },
		{ (Variant)"pvz:digger", (Variant)new GodotArray { (Variant)125, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		{ (Variant)"pvz:ladder", (Variant)new GodotArray { (Variant)150, (Variant)0.35f, (Variant)new Vector2(-3.0f, -10.0f) } },
		{ (Variant)"pvz:bungee", (Variant)new GodotArray { (Variant)125, (Variant)0.30f, (Variant)new Vector2(1.0f, -1.0f) } },
		{ (Variant)"pvz:gargantuar", (Variant)new GodotArray { (Variant)300, (Variant)0.23f, (Variant)new Vector2(4.0f, 3.0f) } },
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
			CardDef card = CardDef.from_zombie_def(def, row[0].AsInt32(), row[1].AsSingle(), row[2].AsVector2());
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
