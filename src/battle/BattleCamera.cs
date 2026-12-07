using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 战斗镜头：进关先拍底图最左侧的房子，开场看僵尸时右移到右侧马路，选卡结束 / `camera_back()` 再移回。
///
/// **任意宽高比规则（4:3 ~ 16:9）**：视口是按高度拉伸的（`keep_height`，4:3 = 800x600、
/// 16:9 = 1066x600，中间任意比例都成立），三个停靠点一律按「底图 1400x600 与可见区」的**边对齐**
/// 现算，多出来的宽度**均分到棋盘两侧** —— 换比例只换算式的输入，不换语义（视口一变
/// `_on_viewport_resized()` 就把镜头吸附到当前停靠点）：
///   · 进关：可见区左沿 == 底图左沿 → 拍到房子（Dream `CAM_POS_INIT`）；
///   · 看僵尸：可见区右沿 == 底图右沿 → 拍到右侧僵尸入场的马路（Dream `CAM_POS_LOOK_ZOMBIE`）；
///   · 归位：棋盘在可见区里居中（画布 = 视口，所以相机 x = 0 就是「不偏移」，Dream `CAM_POS_ORI`
///     = 底图左沿 + 220）。
///
/// 4:3（800x600）下这套算式逐像素退回原版 `../stabledecompile-master/Lawn/CutScene.cpp`：
/// 棋盘居中 ⇔ 棋盘左沿贴屏幕左沿（`origin.x = 0`），进关 -220、看僵尸 380、归位 0，
/// 与 `AnimateBoard()` 的 `mBoard-&gt;Move(BOARD_OFFSET, 0)` / `BOARD_IMAGE_WIDTH_OFFSET - 800` /
/// `mBoard-&gt;Move(0, 0)` 完全一致；16:9 下是 -87 / 247 / 0（多出的宽度两侧均分）。
///
/// 归位为什么选「居中」而不是「棋盘贴屏幕左沿」：HUD（卡槽栏 / 选卡面板 / 教程箭头 / 手持物）
/// 全是屏幕坐标（CanvasLayer，不跟着相机），只有棋盘居中时「屏幕中心 == 棋盘中心」才能让一次
/// `place_at(origin)` 在任意比例下都对得上；贴左会在宽屏下把卡槽栏甩到草坪中央，还得让 HUD 跟着相机。
///
/// Tween 走 `global_position`，SINE + EASE_IN_OUT，互斥 kill 上一个 Tween（与 Dream
/// `src/world/camera/main_game_camera.gd` 同口径）；底图 1400x600 画在棋盘左沿再往左
/// `BattleMap.BACKGROUND_OFFSET_X`，所以停靠点按「底图左沿 + 视口宽」实时算，不写死 800x600 的魔数。
///
/// HUD / Overlay / 手持物在独立 CanvasLayer（不跟随相机；跟手预览本来就是屏幕坐标的
/// `CursorObject`，见 `HandSystem`），地图 / 阳光留在默认画布跟着走。
///
/// 移植自 `src/battle/battle_camera.gd`（`extends Camera2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class BattleCamera : Camera2D
{
	/// <summary>
	/// 右移看僵尸的时长（原版 `TimePanRightStart` 1500 → `TimePanRightEnd` 3500 = 2000 tick）
	/// </summary>
	public const float MOVE_SECONDS = 2.0f;

	/// <summary>
	/// 归位左移的时长（原版 `TimePanLeftStart` 4500 → `TimePanLeftEnd` 6000 = 1500 tick）：
	/// 原版回程比去程快，别把两段并成一个时长
	/// </summary>
	public const float BACK_SECONDS = 1.5f;

	/// <summary>
	/// 底图宽（原版 1400x600 宽屏图，与 `BattleMap.BACKGROUND_OFFSET_X` 配套）
	/// </summary>
	public const float BACKGROUND_WIDTH = 1400.0f;

	/// <summary>
	/// 归位停靠点在画布坐标里的 x（原版 `CAM_POS_ORI` = 底图左沿 + 220，换成「棋盘居中」就是 0）；
	/// 关卡 `_init()` 写 `camera_init_x = BattleCamera.CAM_POS_ORI` 就是一进关停在草坪
	/// </summary>
	public const float CAM_POS_ORI = 0.0f;

	/// <summary>
	/// 原版 `Board::ShakeBoard()`：`mShakeCounter = 12` tick（0.12 秒），`CURVE_BOUNCE` 三角波
	/// </summary>
	public const float SHAKE_SECONDS = 0.12f;

	/// <summary>
	/// X 方向每 tick 有 1/3 概率翻向（原版 `if (!Rand(3)) mShakeAmountX = -mShakeAmountX`）
	/// </summary>
	public const float SHAKE_FLIP_CHANCE = (1.0f / 3.0f);

	/// <summary>
	/// 当前停靠点：视口比例变了要按它重算（`move_*` 起手就改，不等补间跑完）
	/// </summary>
	public enum Dock
	{
		ENTRY,
		LOOK_ZOMBIE,
		HOME,
		CUSTOM,
	}

	private BattleMap _map = null;

	private Tween _move_tween = null;

	/// <summary>
	/// 横移途中改过视口比例：落地后按新视口补一次吸附
	/// </summary>
	private bool _resize_pending = false;

	/// <summary>
	/// 现在停在哪个停靠点 / 关卡指定的进关 x（`Dock.CUSTOM` 时用）
	/// </summary>
	private Dock _dock = Dock.ENTRY;

	private float _custom_x = 0.0f;

	/// <summary>
	/// 震屏：剩余秒数 / 总秒数 / 幅度 / X 当前朝向
	/// </summary>
	private float _shake_left = 0.0f;

	private float _shake_total = 0.0f;

	private Vector2 _shake_amount = Vector2.Zero;

	private float _shake_x_sign = 1.0f;

	public void _Ready()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:68");
	}

	public void _Process(double delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:73");
	}

	/// <summary>
	/// 原版 `Board::ShakeBoard(theShakeAmountX, theShakeAmountY)`：只晃棋盘（HUD 在 CanvasLayer 不跟着动）
	/// </summary>
	public void shake(Vector2 amount, float seconds = SHAKE_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:90");
	}

	/// <summary>
	/// 绑定本场地图；[param start_x] 是关卡 `_init()` 里的 `camera_init_x`：
	/// 留 NAN = 进关落到「拍房子」的停靠点（默认，完整播过场）；
	/// 数字 = 一进关就停在这个 x（`CAM_POS_ORI` = 草坪归位点，保龄球这类非滚动过场用）。
	/// </summary>
	public void bind(BattleMap map, float start_x = float.NaN)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:102");
	}

	/// <summary>
	/// 进关停靠点：可见区左沿 == 底图左沿（原版过场起点拍到房子，Dream `CAM_POS_INIT`）
	/// </summary>
	public Vector2 get_entry_position()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:114");
	}

	/// <summary>
	/// 归位停靠点：棋盘在可见区里居中 —— 画布就是视口，相机 x = 0 即「不偏移」；
	/// 4:3 下 `origin.x = 0`，等价原版 `mBoard-&gt;Move(0, 0)`（Dream `CAM_POS_ORI`）
	/// </summary>
	public Vector2 get_home_position()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:120");
	}

	/// <summary>
	/// 看僵尸停靠点：可见区右沿贴住底图右沿（Dream `CAM_POS_LOOK_ZOMBIE`）
	/// </summary>
	public Vector2 get_look_zombie_position()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:125");
	}

	/// <summary>
	/// 看僵尸：事件里摆好预览僵尸、停一会儿再 await 本方法
	/// </summary>
	public void move_look_zombie()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:133");
	}

	/// <summary>
	/// 归位：已在原点就直接返回，1-1 的 CameraBack 事件不会白等一轮；不在就 1.5 秒滑回去
	/// </summary>
	public void move_back_ori()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:139");
	}

	/// <summary>
	/// 失败过场：镜头右移回「拍房子」停靠点（原版 `AnimateBoard()` 1500→3500 把棋盘推到
	/// `BOARD_OFFSET`，`CutScene::UpdateZombiesWon()` 那一段）。与 `move_back_ori()` 对称：
	/// 先把停靠点改掉，补间跑完（或中途被掐）都停在 ENTRY。
	/// </summary>
	public void move_entry()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:147");
	}

	public void move_to(Vector2 target, float duration = MOVE_SECONDS)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:152");
	}

	/// <summary>
	/// 视口比例变了（拖窗口 / 切全屏，4:3 ~ 16:9 任意）：停靠点是现算的，重算后吸附过去
	///
	/// 横移途中只记一笔，等补间落地再补吸附 —— `Tween.kill()` 不发 `finished`，
	/// 中途掐掉会把 `await move_to()` 的流程协程永久挂住。
	/// </summary>
	public void _on_viewport_resized()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:174");
	}

	public Vector2 _dock_position(int dock)
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:183");
	}

	/// <summary>
	/// 底图左沿（画布坐标）：棋盘左沿再往左 `BACKGROUND_OFFSET_X`（原版 `BOARD_OFFSET`，底图 1:1）
	/// </summary>
	public float _background_left()
	{
		throw new NotImplementedException("TODO 移植 src/battle/battle_camera.gd:196");
	}
}
