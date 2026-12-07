using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冒险 1-1：前院·白天，4 波，全程只出普通僵尸。
///
/// 原版这一关是教程关，整条流程都写在本文件里（一关专属机制留在关卡脚本，红线 7）：
/// 展示僵尸 → 设置卡槽（首周目 1-1 不弹选卡，卡槽由关卡直接给）→ 相机归位 → 铺草皮
/// → 小推车入场 → 放开操作 → 新手教程（首次通关）→ 开战 → 结算。
/// 已通关过则跳过教程，改播「准备…安放…植物」红字（Dream 同口径）。
///
/// 首周目地图只有中间一行铺草皮（`background1unsodded.jpg` + `sod1row.jpg` 从左往右铺开，
/// 原版 `Board::Draw()` 的 `mLevel == 1 &amp;&amp; IsFirstTimeAdventureMode()` 分支），二周目给满 5 行。
///
/// 移植自 `src/core/battle/levels/adventure_01_01.gd`（`extends BattleLevel`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class Adventure0101 : BattleLevel
{
	public static readonly StringName PEASHOOTER = "pvz:peashooter";

	public Adventure0101()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_01.gd:15");
	}

	public override void run_flow(Node host)
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_01.gd:28");
	}

	/// <summary>
	/// 新手教程：一句话一个 await，顺序照搬原版 1-1 的教学节奏
	/// （台词取自原版 `ADVICE_*` 条目，Dream `adventure_01_01.gd` 同款）
	///
	/// 两处「闪烁」照 `Board::DrawBackdrop()` / `SeedPacket::Draw()`：
	///   · 箭头指着种子包时那张卡按 `GetFlashingColor(mMainCounter, 75)` 刷灰度（箭头事件带起 / 带停）；
	///   · 草皮闪 = 原版 `TUTORIAL_LEVEL_1_PLANT_PEASHOOTER` 状态：**拿起卡那一刻进、种下 / 放回出**。
	///     所以这里只把这段状态「开 / 关」一次（`sod_flash(true/false)`），
	///     真正判「手里是不是拿着教程这张卡」由宿主每帧判 —— 第一株、第二株、4 秒窗口里提前拿卡
	///     都是同一个判据，不用在流程里一处一处补。
	/// </summary>
	public void _tutorial_flow()
	{
		throw new NotImplementedException("TODO 移植 src/core/battle/levels/adventure_01_01.gd:80");
	}
}
