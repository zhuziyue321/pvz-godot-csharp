using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 教程（1-1 / 1-2 / 1-5）的提示条、箭头、草皮闪烁与「走到了第几步」计数。
///
/// 这些只有首周目那几关会用到：原版把它们塞在 `Board` 里（`TutorialArrowShow` /
/// `mTutorialState` / `DrawBackdrop` 的草皮闪烁），本地按项目规范搬出本体 ——
/// 通用战斗界面只留一行 `_tutorial.xxx()` 的转发，关卡脚本照旧调宿主同名方法。
///
/// 计数口径（`get_progress()` 的 kind 与 `BattleEventWaitAction.Kind` 同序）：
///   0 = 捡卡，1 = 种植物，2 = 收阳光，3 = 阳光余额，4 = 拿铲子，5 = 铲植物，6 = 铲光草坪，
///   7 = 场上有没有僵尸。
///
/// 移植自 `src/battle/tutorial/tutorial_director.gd`（`extends BattleMode`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class TutorialDirector : BattleMode
{
	public const string ADVICE_SCENE = "res://src/battle/tutorial/tutorial_advice.tscn";

	/// <summary>
	/// 「指植物」的箭头落点（原版 `TutorialArrowShow(plantX, plantY - 46)`）
	/// </summary>
	public static readonly Vector2 PLANT_ARROW_HEAD_OFFSET = new Vector2(0.0f, -46.0f);

	public TutorialAdvice advice = null;

	private int _target = 0;

	private StringName _plant_id = "";

	private Sun _sun = null;

	/// <summary>
	/// 教程「种草」闪烁期是否开着（开着 + 手里拿着教程那张卡 → 草皮一明一暗）
	/// </summary>
	private bool _sod_phase = false;

	private StringName _packet_plant_id = "";

	private GodotDictionary _taken_cards = new GodotDictionary {  };

	private int _sun_collects = 0;

	private int _shovel_takes = 0;

	private int _dug_plants = 0;

	private int _last_sun = -1;

	/// <summary>
	/// 装配 + 挂到 Overlay 上（HUD 之上，控件自己吃 IGNORE，不挡草坪点击）
	/// </summary>
	public bool mount(Control overlay)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:33");
	}

	public override void _ExitTree()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:56");
	}

	public override void _Process(double _delta)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:64");
	}

	#region 台词 / 提示

	/// <summary>
	/// 提示条显示一句台词（空串 = 收起）
	/// </summary>
	public void show_advice(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:71");
	}

	/// <summary>
	/// 底部小提示条（原版 `MESSAGE_STYLE_HINT_FAST`）：5 秒后自己收起，不占流程
	/// </summary>
	public void show_fast_hint(string text)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:77");
	}

	#endregion

	#region 箭头

	/// <summary>
	/// 箭头指向：0 = 收起，1 = 卡槽里的植物卡，2 = 场上的阳光，3 = 卡槽右边的铲子，
	/// 4 = 一块能种 `plant_id` 的草地（格心），5 = 草坪上第一株活着的植物
	///
	/// 指向某张卡时同时让那张卡按原版 `SeedPacket::Draw()` 的 PICK_UP 状态闪
	/// （`GetFlashingColor(mMainCounter, 75)`）；箭头移开 / 收起即停。
	/// </summary>
	public void point_at(int target, StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:89");
	}

	/// <summary>
	/// 教程专属：按关卡给的落点掉一颗阳光，顺便记下箭头要跟的那颗
	/// </summary>
	public void spawn_sun(Vector2 position, int value)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:109");
	}

	/// <summary>
	/// 每帧重算箭头落点：卡槽栏会滑入 / 窗口会改尺寸、阳光会掉下来，所以要跟着走
	/// </summary>
	public void update_arrow()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:117");
	}

	/// <summary>
	/// 屏幕坐标 → 提示条控件的局部坐标
	///
	/// `Control` 没有 `Node2D` 的 `to_local()`；卡槽在 `HudLayer`、提示条在 `UILayer`、阳光在
	/// 默认画布（带相机变换），三者坐标系互不相干。调用方各自先换成屏幕坐标（卡槽层没有变换，
	/// `get_global_rect()` 就是屏幕坐标），这里再用「含画布变换的全局变换」求逆落进提示条自己那儿。
	/// </summary>
	public Vector2 _to_advice(Vector2 screen_point)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:162");
	}

	/// <summary>
	/// 某张植物卡在屏幕上的矩形；卡槽栏还没建 / 没有这张卡返回空矩形
	/// </summary>
	public Rect2 _card_rect(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:169");
	}

	/// <summary>
	/// 「指草地」这一支：找一块能种下 [param plant_id] 的格子，返回格心的屏幕坐标；
	/// 找不到返回 (-1, -1)。挑格顺序照原版教程的观感：先中间几行、再从第 3 列往两边铺。
	/// </summary>
	public Vector2 _lawn_screen_point(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:176");
	}

	/// <summary>
	/// 这一格能不能种下这种植物（只判地形能不能容它，不判阳光 / 冷却）
	/// </summary>
	public bool _is_cell_plantable(int lane, StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:198");
	}

	/// <summary>
	/// 草坪上第一株还活着的植物（「指植物」用；没有返回 null）
	/// </summary>
	public Plant _first_plant()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:212");
	}

	#endregion

	#region 草皮闪烁

	/// <summary>
	/// 教程「种草」闪烁期开 / 关：这一段里**只要手里拿着教程那张卡**，草皮就一明一暗
	///
	/// 对应原版 `SeedPacket::MouseDown` → `SetTutorialState(TUTORIAL_LEVEL_1_PLANT_PEASHOOTER)`
	/// 进这个状态（`Board::DrawBackdrop()` 开始把草皮按 `GetFlashingColor()` 再画一遍），
	/// 种下 / 把卡放回 / 教程结束离开这个状态就停。
	/// </summary>
	public void set_sod_flash(bool active)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:228");
	}

	/// <summary>
	/// 每帧与开关时都调一次：手里拿着教程那张卡 → 草皮闪
	/// </summary>
	public void update_sod_flash()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:234");
	}

	public bool _is_holding_card()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:241");
	}

	#endregion

	#region 进度计数

	/// <summary>
	/// 教程等待条件的唯一数据源；返回 `{"count": n}` 或 `{"value": n}`
	/// </summary>
	public GodotDictionary get_progress(int kind, StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:252");
	}

	/// <summary>
	/// 拿铲子计数（1-5 铲子教学）；由宿主在 `take_shovel()` 那一拍调
	/// </summary>
	public void note_shovel_taken()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:283");
	}

	public int _count_plants(StringName plant_id)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:287");
	}

	public int _count_zombies()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:299");
	}

	/// <summary>
	/// 只有「被铲掉」的植物才算（被吃 / 被炸不算，原版也只看铲子那一路）
	/// </summary>
	public void _on_plant_removed(Plant plant)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:310");
	}

	public void _on_card_taken(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:315");
	}

	public void _on_card_used(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:324");
	}

	public void _on_sun_changed(GodotDictionary payload)
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:329");
	}

	#endregion

	#region 宿主引用

	public BattleHud _hud()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:338");
	}

	public SeedBank _seed_bank()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:342");
	}

	public SkySunSpawner _sun_spawner()
	{
		throw new NotImplementedException("TODO 移植 src/battle/tutorial/tutorial_director.gd:346");
	}

	#endregion
}
