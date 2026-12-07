using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 一种战利品（`loot` 注册表里的值）：关卡结束时掉在草坪上的那个奖励物。
///
/// 数据形状逐项对齐原版 `CoinType` 里属于「关卡奖励」的那几支（`Coin::IsLevelAward()`）：
///   · [member award] 决定掉落物长什么样、点开后进哪一版颁奖屏（`AwardScreen::Draw()` 的分支）；
///   · [constant Kind.ITEM]：有现成贴图的奖励物（奖杯 / 铁铲 / 大图鉴 / 车钥匙 / 玉米卷 / 洒水壶 /
///     纸条 / 钱袋 / 银·金向日葵），落地后直接是这张贴图，不套礼盒；
///   · [constant Kind.SEED_PACKET]：种子包类（"拿到一株新植物"），落地后画卡面那张种子包，
///     点开后颁奖屏按 2 倍画整张卡（`AwardScreen::DrawAwardSeed()`）。
///
/// 注册表里登记的只有数据，掉落物的生产在 `battle_screen._spawn_loot_drop()`：
/// 本类不认识节点，也不认识 `BattleManager`。
///
/// 移植自 `src/core/battle/loot_def.gd`（`extends RefCounted`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class LootDef : RefCounted
{
	/// <summary>
	/// 战利品的形态
	/// </summary>
	public enum Kind
	{
		ITEM,
		SEED_PACKET,
	}

	/// <summary>
	/// 原版 `CoinType` 的关卡奖励分支（`Coin::IsLevelAward()` 那十一支的语义子集）
	/// </summary>
	public enum Award
	{
		SEED_PACKET,
		TROPHY,
		SHOVEL,
		ALMANAC,
		CAR_KEYS,
		TACO,
		WATERING_CAN,
		NOTE,
		MONEY_BAG,
		SILVER_SUNFLOWER,
		GOLD_SUNFLOWER,
		CREDITS_NOTE,
	}

	/// <summary>
	/// 带命名空间的 id（`pvz:trophy` / `pvz:sunflower_seed_packet`）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 界面显示名（颁奖屏与日志用）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 形态
	/// </summary>
	public Kind kind = Kind.ITEM;

	/// <summary>
	/// 原版 `CoinType` 分支（决定颁奖屏画哪一版）
	/// </summary>
	public Award award = Award.TROPHY;

	/// <summary>
	/// 贴图路径（`Kind.ITEM` 用；`res://` 绝对路径）
	/// </summary>
	public string texture_path = "";

	/// <summary>
	/// 贴图缩放（原版 `IMAGE_TROPHY_HI_RES` 这类 2 倍图按 0.5 画）
	/// </summary>
	public float texture_scale = 1.0f;

	/// <summary>
	/// 贴图取图区域（`Sunflower_trophy.png` 这种两帧横排图；空 = 整张）
	/// </summary>
	public Rect2 texture_region = new Rect2();

	/// <summary>
	/// 种子包对应的植物 id（`Kind.SEED_PACKET` 用）
	/// </summary>
	public StringName plant_id = "";

	/// <summary>
	/// 点开时的音效（空串 = 不播）
	/// </summary>
	public string sound_path = "";

	/// <summary>
	/// 纸条编号（`Award.NOTE` 用）：1..4 = `ZombieNote1..4`，5 = 最终纸条
	/// </summary>
	public int note_index = 0;

	/// <summary>
	/// 落地后头顶挂「拾取光效」（原版 `Coin::CoinGetsBouncyArrow()`）
	/// </summary>
	public bool glow = false;

	/// <summary>
	/// 点开入账的金币（原版靠散出的金银币 / 钻石折钱：钱袋 25 / 奖杯 100 / 银向日葵 300 / 金向日葵 500）
	/// </summary>
	public int coins = 0;

	/// <summary>
	/// 数据是否可用（登记前自检）
	/// </summary>
	public bool is_valid()
	{
		if (id == "" || string.IsNullOrEmpty(display_name))
			return false;
		if (kind == Kind.SEED_PACKET)
			return plant_id != "";
		return !string.IsNullOrEmpty(texture_path);
	}
}
