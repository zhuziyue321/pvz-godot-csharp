using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 拉霸的一个卷轴窗：50x70 的窗口里竖着摞两张卡面，靠 `position` 上下滚。
///
/// 完全照 `../stabledecompile-master/Lawn/SeedPacket.cpp` 的 `SeedPacket::Draw()` 拉霸分支：
///   · 窗口就是卡面大小（50x70），`clip_contents` 裁掉半张；
///   · 当前面画在 `y = -70 * mSlotMachiningPosition`，下一面画在 `y = 70 - 70 * position`；
///   · 旋转中两面都按 `theGrayness = 128` 压暗（×0.5），停稳后恢复原色。
///
/// 卡面本身复用卡槽的 `SeedPacketWidget`（底板 / 卡面植物 / 阳光 / 钻石奖面都在那边画）。
///
/// 移植自 `src/battle/slot/slot_reel.gd`（`extends Control`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class SlotReel : Control
{
	/// <summary>
	/// 拉霸卡面尺寸（原版 `SeedPacket::mWidth / mHeight`）
	/// </summary>
	public static readonly Vector2 CARD_SIZE = new Vector2(50.0f, 70.0f);

	/// <summary>
	/// 卡面控件场景（卡槽同款）
	/// </summary>
	public const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	/// <summary>
	/// 旋转中的压暗色（原版 `DrawSeedPacket(..., 128, ...)` → 128/255）
	/// </summary>
	public static readonly Color SPIN_TINT = new Color(0.502f, 0.502f, 0.502f, 1.0f);

	/// <summary>
	/// 窗口里的两张卡面：`_face_a` 是当前面，`_face_b` 是下面接着滚进来的下一面
	/// </summary>
	private SeedPacketWidget _face_a = null;

	private SeedPacketWidget _face_b = null;

	/// <summary>
	/// 两张面现在装的是谁（卡 id / `prize:5`），换面时才重建，避免每帧都建植物动画
	/// </summary>
	private string _key_a = "";

	private string _key_b = "";

	/// <summary>
	/// 当前滚动位置（原版 `mSlotMachiningPosition`，0 = 上面那张正好占满窗口，1 = 已滚过一整张）
	/// </summary>
	private float _position = 0.0f;

	/// <summary>
	/// 这一卷轴还在转（压暗）
	/// </summary>
	private bool _spinning = false;

	/// <summary>
	/// 装配窗口与两张空卡面（调用前先 `add_child`，卡面要进树才能拿 `@onready` 子节点）
	/// </summary>
	public bool setup()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:32");
	}

	/// <summary>
	/// 换上下两面（[param current] / [param next] 见 `SlotMachineMode` 的卡面字典）
	/// </summary>
	public void set_faces(GodotDictionary current, GodotDictionary next)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:47");
	}

	/// <summary>
	/// 滚动位置（0..1）；顺带按位置摆两张面
	/// </summary>
	public void set_scroll(float value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:53");
	}

	public float get_scroll()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:59");
	}

	/// <summary>
	/// 旋转中 / 停稳：两面一起压暗 / 恢复
	/// </summary>
	public void set_spinning(bool spinning)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:64");
	}

	/// <summary>
	/// 这一卷轴现在停在哪张面上（调试 / 判定用）
	/// </summary>
	public GodotDictionary get_face_spec()
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:74");
	}

	#region 内部

	public SeedPacketWidget _make_face(string node_name)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:81");
	}

	public void _apply_face(SeedPacketWidget face, GodotDictionary spec, bool is_current)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:95");
	}

	/// <summary>
	/// 卡面字典 → 卡片定义：`{plant_id}` 查登记表，`{card}` 直接用，`{prize}` 不是植物
	/// </summary>
	public static CardDef _resolve_card(GodotDictionary spec)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:118");
	}

	public static string _spec_key(GodotDictionary spec)
	{
		throw new NotImplementedException("TODO 移植 src/battle/slot/slot_reel.gd:128");
	}

	#endregion
}
