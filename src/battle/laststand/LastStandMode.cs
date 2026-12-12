using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 坚不可摧（原版 `GAMEMODE_CHALLENGE_LAST_STAND`）的「开始进攻 / 继续进攻」按钮。
///
/// 原版 `Challenge::LastStandUpdate()`：
///   · 关卡在 `STATECHALLENGE_LAST_STAND_NORMAL`（摆阵）时，把僵尸商店按钮换成
///     `IMAGE_STORE_BUTTON` 的木牌，字是 `[START_ONSLAUGHT]`；
///   · 第 1 阶之后字换成 `[CONTINUE_ONSLAUGHT]`，牌面更宽（210 → 257）；
///   · 点下去：牌子收起、`mChallengeState = ONSLAUGHT`、`mZombieCountDown = 10`（0.1 秒后首波）。
///
/// 摆阵闸门本身在 `BattleFlowSurvival`（`is_waiting_onslaught()` / `begin_onslaught()`），
/// 本类只管按钮的显隐、位置与字。位置照原版 `Board` 坐标：开始 (300, 559)、继续 (270, 559)，
/// 高度 46；统一挂 `UILayer`，不跟镜头跑。
/// </summary>
public partial class LastStandMode : Node
{
	/// <summary>原版 `GameButton` 用的木牌（与菜单木牌同一套三段贴图）</summary>
	public const string BUTTON_SCENE = "res://src/ui/widgets/pvz_stone_button.tscn";

	/// <summary>按钮点击音（原版 `Board::MouseDown` 的木牌分支 `PlaySample(SOUND_GRAVEBUTTON)`，
	/// 不是普通的 `buttonclick`）</summary>
	public const string CLICK_SOUND = "res://pak/sounds/gravebutton.ogg";

	/// <summary>「开始进攻」牌的落点（原版 `(300, 559)`，宽 210）</summary>
	public static readonly Vector2 START_POSITION = new Vector2(300.0f, 559.0f);

	/// <summary>「继续进攻」牌的落点（原版 `(270, 559)`，宽 257）</summary>
	public static readonly Vector2 CONTINUE_POSITION = new Vector2(270.0f, 559.0f);

	public const float BUTTON_HEIGHT = 46.0f;

	public const float START_WIDTH = 210.0f;

	public const float CONTINUE_WIDTH = 257.0f;

	public const string START_TEXT = "开始进攻";

	public const string CONTINUE_TEXT = "继续进攻";

	/// <summary>按钮挂在哪块宿主上（`BattleScreen`，取光束 / 草坪原点用）</summary>
	private BattleScreen _screen;

	/// <summary>按钮节点（挂在宿主 `UILayer/Overlay` 上，屏幕坐标）</summary>
	private PvzStoneButton _button;

	/// <summary>摆阵态阳光不消失的静态闸门（离场要摘掉，别把下一关也罩住）</summary>
	private Func<bool> _sun_hold_gate;

	/// <summary>
	/// 装配：建按钮并藏起来（真正显隐每帧按流程状态算，见 [method _Process]）
	/// </summary>
	public void setup_mode(BattleScreen screen, BattleLevel level)
	{
		_screen = screen;
		if (screen == null || level == null)
		{
			Log.Error("坚不可摧：按钮装配缺宿主或关卡数据");
			return;
		}
		_install_sun_hold();
		var overlay = screen.get_ui_overlay();
		if (overlay == null)
		{
			Log.Error("坚不可摧：宿主没有 UILayer/Overlay，进攻按钮装不上");
			return;
		}
		var instance = AssetRegistry.instantiate(BUTTON_SCENE);
		_button = instance as PvzStoneButton;
		if (_button == null)
		{
			Log.Error($"坚不可摧：木牌场景实例化失败（{BUTTON_SCENE}）");
			instance?.Free();
			return;
		}
		_button.Name = "LastStandButton";
		_button.Visible = false;
		_button.label_text = START_TEXT;
		overlay.AddChild(_button);
		_button.Pressed += _on_pressed;
		SetProcess(true);
		Log.Info($"坚不可摧：进攻按钮就绪（初始阳光 {level.starting_sun}）");
	}

	/// <summary>
	/// 每帧对一次状态：摆阵（`is_waiting_onslaught()`）且操作没被锁时才亮牌
	///
	/// 牌面按「第几阶」换字：第 1 阶「开始进攻」，之后「继续进攻」。
	/// 位置每帧对一次草坪原点 —— 窗口改尺寸 / 切 4:3 时原点会变，牌不能跟着跑偏。
	/// </summary>
	public override void _Process(double _delta)
	{
		if (_button == null || _screen == null || !GodotObject.IsInstanceValid(_screen))
		{
			return;
		}
		if (_screen.get_battle_flow() is not BattleFlowSurvival flow)
		{
			return;
		}
		var show = _screen.is_operation_allowed() && flow.is_waiting_onslaught();
		if (show != _button.Visible)
		{
			_button.Visible = show;
		}
		if (show)
		{
			_place_button(flow);
		}
	}

	/// <summary>
	/// 按阶数摆牌：位置 / 宽度 / 字都照原版两张牌
	/// </summary>
	private void _place_button(BattleFlowSurvival flow)
	{
		var is_continue = flow.survival_stage > 0;
		var map = _screen.get_battle_map();
		var origin = map != null ? map.get_battle_origin() : Vector2.Zero;
		_button.Position = origin + (is_continue ? CONTINUE_POSITION : START_POSITION);
		_button.Size = new Vector2(is_continue ? CONTINUE_WIDTH : START_WIDTH, BUTTON_HEIGHT);
		var text = is_continue ? CONTINUE_TEXT : START_TEXT;
		if (_button.label_text != text)
		{
			_button.label_text = text;
		}
	}

	/// <summary>
	/// 按下「开始进攻」：解除摆阵闸门（0.1 秒后首波进场），牌子收起并播点击音
	/// </summary>
	private void _on_pressed()
	{
		if (_screen == null || !GodotObject.IsInstanceValid(_screen) || !_screen.is_operation_allowed())
		{
			return;
		}
		if (_screen.get_battle_flow() is not BattleFlowSurvival flow || !flow.begin_onslaught())
		{
			return;
		}
		_button.Visible = false;
		var stream = AssetRegistry.get_audio(CLICK_SOUND);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
	}

	/// <summary>
	/// 摆阵态（没按「开始进攻」）落地的阳光不计消失时间
	/// （原版 `Coin.cpp:618`：`mChallengeState != ONSLAUGHT` 时不涨 `mDisappearCounter`）
	/// </summary>
	private void _install_sun_hold()
	{
		_sun_hold_gate = () => IsInstanceValid(this) && IsInstanceValid(_screen)
			&& _screen.get_battle_flow() is BattleFlowSurvival survival && survival.is_prep_phase();
		Sun.linger_hold_gate = _sun_hold_gate;
	}

	public override void _ExitTree()
	{
		if (_sun_hold_gate != null && Sun.linger_hold_gate == _sun_hold_gate)
		{
			Sun.linger_hold_gate = null;
		}
		_sun_hold_gate = null;
	}

	/// <summary>
	/// 摆阵：给刚种下的植物盖「本阶」戳（铲回时按这个判是不是本阶种的）
	/// </summary>
	public void stamp_placement(int lane, int col)
	{
		if (!IsInstanceValid(this) || !IsInstanceValid(_screen))
		{
			return;
		}
		var manager = _screen.get_battle_manager();
		var plant = manager != null ? manager.get_plant_at(lane, col) : null;
		if (plant != null && _screen.get_battle_flow() is BattleFlowSurvival survival)
		{
			plant.last_stand_stage_placed = survival.survival_stage;
		}
	}

	/// <summary>
	/// 铲掉**本阶**刚种的植物，把买价折成阳光撒回去
	/// （原版 `Board::MouseDown` 铲子分支：`fullCoins = sunreback / 25` 枚 `COIN_SUN`）
	///
	/// 只在这一阶还没按「开始进攻 / 继续进攻」（摆阵态）时退；上一阶留下来的植物不退。
	/// 退款额 = 卡面价 + 原版那截补贴（补贴表在 `Minigame30LastStand.shovel_refund_bonus()`），
	/// 再按 25 一颗化整。
	/// </summary>
	public void refund_shovel(Plant plant)
	{
		if (!IsInstanceValid(this) || !IsInstanceValid(_screen) || plant == null || !IsInstanceValid(plant))
		{
			return;
		}
		if (_screen.get_battle_flow() is not BattleFlowSurvival survival || !survival.is_prep_phase())
		{
			return;
		}
		if (plant.last_stand_stage_placed != survival.survival_stage)
		{
			return;
		}
		var level = _screen.get_battle_level();
		int refund = plant.get_sun_cost() + (level != null ? level.shovel_refund_bonus(plant.id) : 0);
		int coins = refund / 25;
		if (coins <= 0)
		{
			return;
		}
		Log.Info($"坚不可摧：摆阵铲回 {plant.id}，退 {coins * 25} 阳光");
		for (int i = 0; i < coins; i++)
		{
			CoreEvents.emit(CoreEvents.BATTLE_SUN_SPAWN_REQUESTED, new GodotDictionary
			{
				{ (Variant)"position", (Variant)plant.Position },
				{ (Variant)"value", (Variant)25 },
				{ (Variant)"scale", (Variant)1.0f },
			});
		}
	}

	/// <summary>
	/// 守完一阶到下一阶的过场（原版 `Challenge::LastStandCompletedStage()` +
	/// `Board::UpdateLevelEndSequence()`）：不重选卡、不锁操作、不停音乐 ——
	/// 只播「成功防守 N 面旗帜」+ 大波音，5 秒后「继续进攻」牌才亮出来。
	/// </summary>
	public async Task run_stage_interlude()
	{
		if (!IsInstanceValid(this) || !IsInstanceValid(_screen))
		{
			return;
		}
		var flags_completed = (_screen.get_battle_flow() as BattleFlowSurvival)?.get_flags_completed() ?? 0;
		_screen.show_tutorial_hint($"成功防守 {flags_completed} 面旗帜！");
		var stream = AssetRegistry.get_audio(BattleScreen.SFX_HUGE_WAVE);
		if (stream != null)
		{
			SoundManager.Instance.play_sfx_with_pool(stream);
		}
		// `mSeedBank->RefreshAllPackets()`：卡面全部回可用（本关本来就不进冷却，这里只是照原版刷一遍）
		_screen.get_seed_bank()?.refresh_all_packets();
		// 大嘴花消化 / 玉米炮装填 / 磁力菇吸铁与充能：倒计时压到 200 tick（2 秒），赶在下一阶前就绪
		var manager = _screen.get_battle_manager();
		if (manager != null)
		{
			foreach (var plant in manager.get_plants())
			{
				plant.behavior?.cap_state_countdown(BattleScreen.LAST_STAND_STAGE_CLEAR_CAP_SECONDS);
			}
		}
		Log.Info($"坚不可摧：守住第 {flags_completed} 面旗，{BattleScreen.SURVIVAL_INTERLUDE_SECONDS} 秒后亮「继续进攻」");
		await ToSignal(GetTree().CreateTimer(BattleScreen.SURVIVAL_INTERLUDE_SECONDS), SceneTreeTimer.SignalName.Timeout);
		if (!IsInstanceValid(this) || !IsInstanceValid(_screen))
		{
			return;
		}
		_screen.show_tutorial_hint("");
	}
}
