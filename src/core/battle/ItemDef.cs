using Godot;

namespace Pvz;

/// <summary>
/// `item` 注册表条目：一件「拿在鼠标上用的道具」的静态数据（图标 / 冷却 / 跟手预览）。
///
/// 和 `HeldItem` 的分工：`ItemDef` 是**登记在注册表里的定义**（谁都能查、模组可加），
/// `HeldItem` 是**这一场战斗里临时造出来的那一件**（带回调、带 payload）。行为（手套怎么搬、
/// 锤子打多少）不在本类里，在战斗侧的 `BattleItems`；本类只描述「长什么样、冷却多久」。
///
/// 三件本体道具由 `ItemRegistry` 登记，图标取原版素材的两条路：
///   · 手套 `pak/images/Zen_GardenGlove.png`（禅境花园的园艺手套）、手推车
///     `pak/images/Zen_WheelBarrow.png`（禅境花园的独轮车）—— 原版有单张图，用静态贴图；
///   · 锤子 —— 原版没有单张图，走 reanim 路基（`icon_scene_path`）：与打僵尸的锤子光标
///     同一个 `Hammer.scn`、同一段动作、同一倍率，定格在举锤帧（见 `ItemIcon`）。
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
	/// 道具栏图标 / 跟手预览的静态贴图（`res://`）；给了 `icon_scene_path` 时不用它
	/// </summary>
	public string texture_path = "";

	/// <summary>
	/// reanim 路基（与打僵尸锤子光标同一条路）：R2Ga 烘出来的 `.scn`，有它就画动画器、不贴图
	/// </summary>
	public string icon_scene_path = "";

	/// <summary>
	/// `icon_scene_path` 里 `.scn` 的 reanim 名（`ReanimAnimator.setup_scene()` 第二个参数）
	/// </summary>
	public string icon_scene_name = "Hammer";

	/// <summary>
	/// 定格用的动作名（播到末帧即停）
	/// </summary>
	public StringName icon_anim = "";

	/// <summary>
	/// 动作播放倍率（原版 `mAnimRate` 换算，见 `HammerCursor.ANIM_SPEED`）
	/// </summary>
	public float icon_anim_speed = 1.0f;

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
	/// 数据是否可用（缺 id / 名字，或既没贴图也没 reanim 场景的条目登记时会被拒）
	/// </summary>
	public bool is_valid()
	{
		return id != "" && !string.IsNullOrEmpty(display_name)
			&& (!string.IsNullOrEmpty(texture_path) || !string.IsNullOrEmpty(icon_scene_path));
	}
}
