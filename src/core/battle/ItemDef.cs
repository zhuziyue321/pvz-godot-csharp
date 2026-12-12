using Godot;

namespace Pvz;

/// <summary>
/// `item` 注册表条目：一件「拿在鼠标上用的道具」的静态数据（图标 / 冷却 / 跟手预览）。
///
/// 和 `HeldItem` 的分工：`ItemDef` 是**登记在注册表里的定义**（谁都能查、模组可加），
/// `HeldItem` 是**这一场战斗里临时造出来的那一件**（带回调、带 payload）。行为（手套怎么搬、
/// 锤子打多少）不在本类里，在战斗侧的 `BattleItems`；本类只描述「长什么样、冷却多久」。
///
/// 三件本体道具由 `ItemRegistry` 登记，图标全部取原版素材：
///   · 手套 `pak/images/Zen_GardenGlove.png`（禅境花园的园艺手套）；
///   · 手推车 `pak/images/Zen_WheelBarrow.png`（禅境花园的独轮车）；
///   · 锤子 `assets/image/item/Hammer_icon.png`（`pak/reanim/hammer_1.png` 锤头 +
///     `Hammer_2.png` 手柄按 `Hammer.reanim` 的静止姿势拼成的图标；原版没有单张锤子图）。
/// </summary>
public partial class ItemDef : RefCounted
{
	/// <summary>
	/// 带命名空间的标识（`pvz:glove` / 模组自己的道具 id）
	/// </summary>
	public StringName id = "";

	/// <summary>
	/// 界面显示名（手持物提示 / 日志用）
	/// </summary>
	public string display_name = "";

	/// <summary>
	/// 道具栏图标 / 跟手预览的静态贴图（`res://`）
	/// </summary>
	public string texture_path = "";

	/// <summary>
	/// 冷却秒数（用一次之后从头开始走，视觉与种子包同一条遮罩）
	/// </summary>
	public float cooldown_seconds = 0.0f;

	/// <summary>
	/// 道具栏里的排序（小的在左）
	/// </summary>
	public int sort_order = 0;

	/// <summary>
	/// 跟手预览的缩放（原版工具图 80x80 上下，缩一半左右才跟手）
	/// </summary>
	public float preview_scale = 0.55f;

	/// <summary>
	/// 跟手预览相对鼠标的偏移（预览以图标中心对准这个偏移点）
	/// </summary>
	public Vector2 cursor_offset = new(-18.0f, -22.0f);

	/// <summary>
	/// 数据是否可用（缺 id / 名字 / 贴图的条目登记时会被拒）
	/// </summary>
	public bool is_valid()
	{
		return id != "" && !string.IsNullOrEmpty(display_name) && !string.IsNullOrEmpty(texture_path);
	}
}
