using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 蹦极僵尸（屋顶）：从 3000 px 高空落到一格、停 3 秒、抓走一格最上面的植物，再升空消失。
///
/// 照原版 `Zombie::UpdateZombieBungee()` 的相位与数值：
///   · 出生 `mAltitude = 3000 + Rand(0,150)`，每 tick 减 8（= 800 px/s，3.75~3.94 秒）；
///     前 3 秒整只都在画面外，最后 600 px（0.75 秒）才掉进屏幕 —— 不要按「600 px 画面上限」
///     把高度压扁，那样会变成慢慢飘 4 秒；
///   · `mAltitude < 1500` 尖叫一次（僵王关不叫）；跨过 2596（靶心扎地）播 grassstep；
///   · `mAltitude <= 40` 查萝卜伞，`<= 0` 真正落地：`idle` 循环 @24（`mPhaseCounter = 300`）；
///   · `GRABBING`：`grab` 播一次停住 @24，播完抬植物；`RAISING`：`mAltitude += 8` 到 600 就
///     `DieNoLoot()`（0.75 秒）；
///   · 绳索 / 靶心 / 影子都按原版绘制口径接上：绳子从身体上方一直铺到屏幕外，靶心在下降
///     最初 400 px 内从 -600 / +30 落到目标格，影子留在地面按高度缩放。
///
/// 目标格由 `BattleManager.pick_bungee_target()` 选（有植物权重 10000 / 空格 1，
/// 跳过墓碑、咬咬碑、玉米加农炮和别的蹦极已盯上的格）；抓取时按原版
/// `TOPPLANT_BUNGEE_ORDER`（咖啡豆 → 普通植物 → 南瓜 → 花盆 / 莲叶）。
///
/// 差异 / 裁剪：
///   · 原版被抓住的植物会跟着蹦极一起升空；本作仍然抓走即移除，不画「拎着植物上升」；
///   · 原版在抓取过程中被打死会把植物放回，本作植物已经移除（只影响这一种极端时序）。
///
/// 移植自 `src/core/zombie/components/zombie_bungee_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieBungeeComponent : Node, IZombieChillGate
{
	/// <summary>
	/// 原版 `BUNGEE_ZOMBIE_HEIGHT`：波次蹦极的出生高度（逻辑像素，和场景 1:1）
	/// </summary>
	public const float ENTRY_ALTITUDE = 3000.0f;

	/// <summary>
	/// 原版 `BUNGEE_ZOMBIE_HEIGHT + RandRangeInt(0, 150)`
	/// </summary>
	public const float ENTRY_ALTITUDE_RANDOM = 150.0f;

	/// <summary>
	/// 原版每 tick 减 8（逻辑 100 tick/s）→ 800 px/s
	/// </summary>
	public const float FALL_SPEED = 800.0f;

	/// <summary>
	/// 原版 `mAltitude += 8` 到 600 就退场 → 0.75 秒
	/// </summary>
	public const float RISE_SPEED = 800.0f;

	/// <summary>
	/// 原版 `if (mAltitude >= 600.0f) DieNoLoot()`
	/// </summary>
	public const float RISE_EXIT_ALTITUDE = 600.0f;

	/// <summary>
	/// 原版 `BungeeLanding()`：`mAltitude < 1500` 才尖叫（僵王关不叫）
	/// </summary>
	public const float SCREAM_ALTITUDE = 1500.0f;

	/// <summary>
	/// 原版 `BUNGEE_ZOMBIE_HEIGHT - 404`：靶心扎地，播 grassstep
	/// </summary>
	public const float TARGET_TOUCH_ALTITUDE = ENTRY_ALTITUDE - 404.0f;

	/// <summary>
	/// 原版 `mAltitude > 40` 之前不查萝卜伞
	/// </summary>
	public const float UMBRELLA_ALTITUDE = 40.0f;

	/// <summary>
	/// 这一只的出生高度与降落时长（由投放方改；默认 3000 px / 3.75 秒）。
	///
	/// 僵王 `BossBungeeSpawn()` 写 `mAltitude = mPosY - 30`：只有 30 px 高、8 px/tick 落，
	/// 约 4 tick（0.04 秒）就落地，和波次蹦极从 3000 px 高空吊下来完全不是一回事。
	/// </summary>
	public float start_height = ENTRY_ALTITUDE;

	/// <summary>
	/// 从 `start_height` 落到地面的时长（投放方按 30 px / 800 px/s 折算，约 0.0375 秒）
	/// </summary>
	public float dive_seconds = ENTRY_ALTITUDE / FALL_SPEED;

	/// <summary>
	/// 落地停留（原版 `mPhaseCounter = 300`）
	/// </summary>
	public const float IDLE_SECONDS = 3.0f;

	/// <summary>
	/// 抓取动作长度取不到时的兜底
	/// </summary>
	public const float GRAB_FALLBACK_SECONDS = 0.8f;

	/// <summary>
	/// 空投落点相对蹦极的横向偏移（原版 `theDroppedZombie-&gt;mPosX = mPosX - 15.0f`）
	/// </summary>
	public const float DROP_X_OFFSET = 15.0f;

	/// <summary>
	/// 绳索画在 `mX + 35`（原版 `theOffsetX(-22) + 61 - 4`）
	/// </summary>
	public const float CORD_X = 35.0f;

	/// <summary>
	/// 绳索贴图本身只有 64 px 高，按原版逐格往上铺：这里一次铺够盖住整屏（600）+ 身体高度
	/// </summary>
	public const float CORD_REGION_HEIGHT = 1024.0f;

	/// <summary>
	/// 身体轨道节点名（`GetTrackPosition("Zombie_bungi_body")` 的同一根）
	/// </summary>
	public const string BODY_TRACK = "Zombie_bungi_body";

	public static readonly Godot.Collections.Array<string> SOUND_SCREAMS = new Godot.Collections.Array<string>
	{
		"res://pak/sounds/bungee_scream.ogg",
		"res://pak/sounds/bungee_scream2.ogg",
		"res://pak/sounds/bungee_scream3.ogg",
	};

	public const string SOUND_GRASSSTEP = "res://pak/sounds/grassstep.ogg";

	public const string SOUND_FLOOP = "res://pak/sounds/floop.ogg";

	public const string CORD_TEXTURE = "res://pak/images/BungeeCord.png";

	public const string TARGET_TEXTURE = "res://pak/images/BungeeTarget.png";

	public enum Phase
	{
		WAIT,
		DIVING,
		AT_BOTTOM,
		GRABBING,
		RAISING,
		DONE,
	}

	/// <summary>
	/// 本只盯着的格（`x = 列, y = 行`；`x &lt; 0` = 没目标）。
	/// `BattleManager.pick_bungee_target()` 靠它避开「两只蹦极抢同一格」。
	/// </summary>
	public Vector2I target_cell = new Vector2I(-1, -1);

	/// <summary>
	/// 空投模式（5-5 蹦极闪电战）：落地不抓植物，改为把这只僵尸放到目标格
	/// </summary>
	public IZombieBungeeHost drop_carry = null;

	/// <summary>
	/// 整段不画靶心（原版 `DrawBungeeTarget()` 开头 `IsFinalBossLevel()` 直接 return；
	/// 僵王投放的那三只走这里）
	/// </summary>
	public bool hide_target = false;

	private IZombieBungeeHost _zombie = null;

	private bool _drop_mode = false;

	private Phase _phase = Phase.WAIT;

	private float _timer = 0.0f;

	/// <summary>当前离地高度（逻辑像素，和原版 `mAltitude` 同口径）</summary>
	private float _altitude = 0.0f;

	/// <summary>本次出生高度（含随机那 0~150）</summary>
	private float _entry_altitude = ENTRY_ALTITUDE;

	/// <summary>下落速度（由 `start_height / dive_seconds` 反算，波次蹦极 = 800）</summary>
	private float _fall_speed = FALL_SPEED;

	private bool _started = false;

	private bool _screamed = false;

	private bool _stepped = false;

	private bool _umbrella_checked = false;

	/// <summary>被萝卜伞弹过（原版 `mHitUmbrella`：整段不再画影子 / 靶心）</summary>
	private bool _hit_umbrella = false;

	/// <summary>正抱在身上的植物（原版 `mTargetPlantID`；从 grab 那一刻起归蹦极画）</summary>
	private Plant _grabbed_plant = null;

	/// <summary>被抱植物的原格位置（放回 / 计算跟随偏移的基准）</summary>
	private Vector2 _grabbed_origin = Vector2.Zero;

	/// <summary>被抱植物相对蹦极原点的偏移（原版用植物自己的 `mX/mY` 画）</summary>
	private Vector2 _grabbed_local = Vector2.Zero;

	/// <summary>已经抬起来了（原版 `RISING_WITH_BUNGEE`：这时被打死植物跟着没）</summary>
	private bool _grabbed_lifted = false;

	private Sprite2D _cord = null;

	private Sprite2D _target_icon = null;

	private bool _has_body_track = false;

	public void setup(IZombieBungeeHost host)
	{
		_zombie = host;
		if (_zombie != null)
		{
			// 死亡要在节点被收走之前处理手里的东西（放回植物 / 植物跟着没 / 被吊僵尸一起消失）
			_zombie.connect_died(_on_host_died);
		}
	}

	/// <summary>
	/// 蹦极死了（原版 `DieNoLoot()` → `BungeeDie()`）：先收手里的植物与被吊的僵尸，
	/// 再藏绳索 / 靶心 —— 不能等 `_ExitTree()`，那时候植物已经没法放回格子了
	/// </summary>
	public void _on_host_died()
	{
		_hide_visuals();
		_drop_grabbed_plant();
		if (_drop_mode)
		{
			_kill_carry();
			_phase = Phase.DONE;
		}
	}

	/// <summary>
	/// 配成空投：把 [param carry] 吊到 [param cell]，落地即放下（原版 `Zombie::BungeeDropZombie()`）
	///
	/// 目标格是预设的，不走 `pick_bungee_target()`；被吊的僵尸跟着蹦极一起下降（原版
	/// `DrawBungeeReanim()` 里 `mTransY -= mAltitude` 画它），落地才松开。
	/// </summary>
	public void setup_drop(IZombieBungeeHost carry, Vector2I cell)
	{
		drop_carry = carry;
		target_cell = cell;
		_drop_mode = true;
	}

	/// <summary>
	/// 进树后由 `Zombie._start_special_components()` 调：先藏起来，等出生点写完再定位
	/// </summary>
	public void start()
	{
		if (_started)
		{
			return;
		}
		_started = true;
		if (_zombie != null)
		{
			_zombie.get_host_node().Visible = false;
		}
		Callable.From(_begin).CallDeferred();
	}

	/// <summary>
	/// 已经选中一格、还没抓完（`BattleManager` 选目标时用来排重）
	/// </summary>
	public bool has_target()
	{
		return target_cell.X >= 0 && _phase != Phase.DONE;
	}

	public int get_phase()
	{
		return (int)_phase;
	}

	/// <summary>
	/// 当前离地高度（原版 `mAltitude`；影子缩放要用）
	/// </summary>
	public float get_altitude()
	{
		return _altitude;
	}

	/// <summary>
	/// 原版 `Zombie::EffectedByDamage()`：只有落到目标格（`BUNGEE_AT_BOTTOM`）与抓取段吃伤害，
	/// 其余相位（等待 / 空降 / 升空 / 已退场）整段免疫
	/// </summary>
	public bool is_hittable()
	{
		return _phase == Phase.AT_BOTTOM || _phase == Phase.GRABBING;
	}

	/// <summary>
	/// 冻 / 减速门槛（`IZombieChillGate`）：只有落到目标格 / 抓取段可吃，其余相位整段免疫
	/// （原版 `CanBeChilled()` 的 BUNGEE 分支，与受击判定同一口径）
	/// </summary>
	public bool can_be_chilled()
	{
		return is_hittable();
	}

	public bool can_be_frozen()
	{
		return is_hittable();
	}

	/// <summary>
	/// 还在空中（等待 / 下降 / 升空）：影子要按高度缩放（原版 `mAltitude` 一直是正数）
	/// </summary>
	public bool is_airborne_phase()
	{
		return _altitude > 0.5f;
	}

	public void _begin()
	{
		if (_zombie == null || !_is_valid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		Vector2I cell = target_cell;
		if (cell.X < 0)
		{
			Callable service = _zombie.get_bungee_target_service();
			if (service.Target == null && service.Delegate == null)
			{
				Log.Warn("蹦极僵尸：没有注入选目标服务，直接退场");
				_zombie.disappear("bungee_no_service");
				return;
			}
			// `pick_bungee_target(excluded, column)`：不额外排除、全盘挑
			cell = service.Call(new GodotArray(), -1).AsVector2I();
			target_cell = cell;
		}
		if (cell.X < 0)
		{
			Log.Info("蹦极僵尸：找不到可落的目标格，直接退场");
			_zombie.disappear("bungee_no_target");
			return;
		}
		BattleMap map = _find_map();
		int lane = cell.Y;
		_zombie.set_cell(lane);
		float x = 0.0f;
		float y = _zombie.get_host_node().Position.Y;
		if (map != null)
		{
			x = map.grid_to_pixel(cell.X, lane).X;
			y = map.get_zombie_y(x, lane);
		}
		_zombie.get_host_node().Position = new Vector2(x, y);
		_zombie.set_motion_hold(true);
		_zombie.set_eat_blocked(true);
		// 波次蹦极从 3000 + Rand(0,150) 掉下来；僵王投的那只只有 30 px，不加随机
		_entry_altitude = start_height >= SCREAM_ALTITUDE
			? start_height + (float)GD.RandRange(0.0, ENTRY_ALTITUDE_RANDOM)
			: start_height;
		_fall_speed = start_height / Mathf.Max(dive_seconds, 0.0001f);
		_altitude = _entry_altitude;
		_screamed = false;
		_stepped = false;
		_umbrella_checked = false;
		_hit_umbrella = false;
		_zombie.set_visual_offset(-_altitude);
		_zombie.play_bungee_drop();
		_ensure_visuals();
		if (_drop_mode)
		{
			_stage_carry(x, lane);
		}
		_zombie.get_host_node().Visible = true;
		_phase = Phase.DIVING;
		_timer = dive_seconds;
		_sync_visuals();
	}

	/// <summary>
	/// 空投：把被吊的僵尸摆到落点、按住不动，跟着蹦极的高度一起下降
	/// （原版 `HEIGHT_GETTING_BUNGEE_DROPPED` 由蹦极的绘制分支带上 `-mAltitude`）
	/// </summary>
	public void _stage_carry(float x, int lane)
	{
		IZombieBungeeHost carry = drop_carry;
		if (carry == null || !_is_valid(carry))
		{
			return;
		}
		carry.set_cell(lane);
		BattleMap map = _find_map();
		float y = carry.get_host_node().Position.Y;
		if (map != null)
		{
			y = map.get_zombie_y(x - DROP_X_OFFSET, lane);
		}
		carry.get_host_node().Position = new Vector2(x - DROP_X_OFFSET, y);
		carry.set_motion_hold(true);
		carry.set_eat_blocked(true);
		carry.set_visual_offset(-_altitude);
		carry.get_host_node().Visible = true;
		// 影子和本体分开算：`set_visual_offset()` 只挪动画轨道，影子留在落点那一格上
		// （原版被吊僵尸的 `aShadowOffsetY += mAltitude` 同样把它按在地面上）
		carry.set_shadow_visible(true);
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !_is_valid(_zombie))
		{
			return;
		}
		if (!_zombie.is_alive())
		{
			// 正常走 `_on_host_died()`；这里只兜底「血量归零但事件没接上」的情况
			_on_host_died();
			return;
		}
		float dt = (float)delta;
		switch (_phase)
		{
			case Phase.DIVING:
			{
				float old_altitude = _altitude;
				_altitude = Mathf.Max(_altitude - _fall_speed * dt, 0.0f);
				// 原版 `BungeeLanding()`：掉到 1500 以下叫一声（僵王关不叫，那只起跳只有 30 px）
				if (!_screamed && _entry_altitude >= SCREAM_ALTITUDE && _altitude < SCREAM_ALTITUDE)
				{
					_screamed = true;
					_play(SOUND_SCREAMS[(int)(GD.Randi() % (uint)SOUND_SCREAMS.Count)]);
				}
				// 原版 `PHASE_BUNGEE_DIVING` 跨过 2596：靶心扎地
				if (!_drop_mode && !_stepped
					&& old_altitude > TARGET_TOUCH_ALTITUDE && _altitude <= TARGET_TOUCH_ALTITUDE)
				{
					_stepped = true;
					_play(SOUND_GRASSSTEP);
				}
				if (!_drop_mode && !_umbrella_checked && _altitude <= UMBRELLA_ALTITUDE)
				{
					_umbrella_checked = true;
					Plant umbrella = _find_umbrella();
					if (umbrella != null)
					{
						_bounce_off_umbrella(umbrella);
						break;
					}
				}
				_zombie.set_visual_offset(-_altitude);
				if (_altitude <= 0.0f)
				{
					_land();
					break;
				}
				if (_drop_mode)
				{
					_sync_carry();
				}
				_sync_visuals();
				break;
			}
			case Phase.AT_BOTTOM:
				_timer -= dt;
				if (_timer <= 0.0f)
				{
					_grab();
				}
				break;
			case Phase.GRABBING:
				_timer -= dt;
				if (_timer <= 0.0f)
				{
					_lift();
				}
				break;
			case Phase.RAISING:
				_altitude = Mathf.Min(_altitude + RISE_SPEED * dt, RISE_EXIT_ALTITUDE);
				_zombie.set_visual_offset(-_altitude);
				_sync_grabbed();
				_sync_visuals();
				if (_altitude >= RISE_EXIT_ALTITUDE)
				{
					_phase = Phase.DONE;
					_hide_visuals();
					// 原版 `DieNoLoot()` → `BungeeDie()`：抓到的植物这时才真正 `Die()`
					_destroy_grabbed_plant();
					_zombie.disappear("bungee_leave");
				}
				break;
		}
	}

	/// <summary>
	/// 落地：空投模式先放下被吊的僵尸再升空；偷植物模式先看目标格在不在萝卜伞的保护圈里
	/// —— 在就弹回去（原版 `BungeeLanding()` 的 `FindUmbrellaPlant()` 分支：播 boing、
	/// 伞播 `anim_block`、改 `PHASE_BUNGEE_RISING`，不抓植物）；否则回地面高度、播 idle、
	/// 开始 3 秒停留。
	/// </summary>
	public void _land()
	{
		_altitude = 0.0f;
		_zombie.set_visual_offset(0.0f);
		if (_drop_mode)
		{
			_release_carry();
			_zombie.play_bungee_raise();
			_phase = Phase.RAISING;
			_sync_visuals();
			return;
		}
		_zombie.play_bungee_idle();
		_phase = Phase.AT_BOTTOM;
		_timer = IDLE_SECONDS;
		_sync_visuals();
	}

	/// <summary>
	/// 空投落地：被吊的僵尸显形、松手、开走（原版 `mZombieHeight = HEIGHT_ZOMBIE_NORMAL` + `StartWalkAnim(0)`）
	/// </summary>
	public void _release_carry()
	{
		IZombieBungeeHost carry = drop_carry;
		drop_carry = null;
		if (carry == null || !_is_valid(carry))
		{
			return;
		}
		if (!carry.is_alive() || !carry.get_host_node().IsInsideTree())
		{
			return;
		}
		carry.set_visual_offset(0.0f);
		carry.get_host_node().Visible = true;
		carry.set_motion_hold(false);
		carry.set_eat_blocked(false);
		carry.set_shadow_visible(true);
		carry.play_walk(0.0f);
	}

	/// <summary>
	/// 被吊的僵尸跟着蹦极下降（每帧把它的绘制高度改成 `-mAltitude`）
	/// </summary>
	private void _sync_carry()
	{
		IZombieBungeeHost carry = drop_carry;
		if (carry == null || !_is_valid(carry) || !carry.is_alive())
		{
			return;
		}
		carry.set_visual_offset(-_altitude);
	}

	/// <summary>
	/// 被萝卜伞弹开：伞播 block，蹦极原地改回升空，直接退场
	/// </summary>
	public void _bounce_off_umbrella(Plant umbrella)
	{
		if (umbrella.behavior is PlantUmbrellaComponent component)
		{
			component.block();
		}
		_play(PlantUmbrellaComponent.BOUNCE_SOUND);
		_hit_umbrella = true;
		_zombie.set_shadow_visible(false);
		_zombie.play_bungee_raise();
		_phase = Phase.RAISING;
		_sync_visuals();
		Log.Info("蹦极僵尸：目标格被萝卜伞挡住，弹回升空");
	}

	/// <summary>
	/// 蹦极先离场（被打死 / 场景收尾）也不能把被吊的僵尸 / 抱着的植物留在场上：
	/// 被吊的按 `DieNoLoot()` 一起消失，抱着的植物按原版 `BungeeDie()` 移除
	/// </summary>
	public override void _ExitTree()
	{
		if (_drop_mode)
		{
			_kill_carry();
		}
		_destroy_grabbed_plant();
	}

	/// <summary>
	/// 目标格里（含 3×3 斜对角）有没有萝卜伞
	/// </summary>
	public Plant _find_umbrella()
	{
		Node parent = _zombie.get_effect_layer();
		if (parent == null)
		{
			return null;
		}
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || !plant.is_alive())
			{
				continue;
			}
			if (plant.behavior is PlantUmbrellaComponent component
				&& component.protects_cell(target_cell.Y, target_cell.X))
			{
				return plant;
			}
		}
		return null;
	}

	/// <summary>
	/// 抓取（原版 `BungeeStealTarget()`）：播 grab（`anim_grab` PLAY_ONCE_AND_HOLD, 20, 24fps），
	/// 同一拍就把目标格的植物拎起来抱在身上 —— 植物从棋盘除名、冻在抓住那一拍，
	/// 由这里每帧摆到「原格 + 30 - mAltitude」（原版 `DrawBungeeReanim()` 的 `g->mTransY`）。
	/// </summary>
	public void _grab()
	{
		float seconds = _zombie.play_bungee_grab();
		_phase = Phase.GRABBING;
		_timer = Mathf.Max(seconds, GRAB_FALLBACK_SECONDS);
		_attach_grabbed_plant();
	}

	/// <summary>架上被抱的植物：记住原格位置、抬高层级（原版 `RENDER_LAYER_PROJECTILE`）并摆到位</summary>
	private void _attach_grabbed_plant()
	{
		Callable take = _zombie.get_bungee_steal_service();
		if (take.Target == null && take.Delegate == null)
		{
			return;
		}
		var node = take.Call(target_cell.Y, target_cell.X).AsGodotObject();
		if (node is not Plant plant || !GodotObject.IsInstanceValid(plant))
		{
			return;
		}
		_grabbed_plant = plant;
		_grabbed_lifted = false;
		_grabbed_origin = plant.Position;
		_grabbed_local = _grabbed_origin - _zombie.get_host_node().Position;
		// 原版把它画在身体之上、手臂之下：这里抬到蹦极之上（同一行内只差 1 层）
		plant.ZIndex = _zombie.get_host_node().ZIndex + 1;
		_sync_grabbed();
	}

	/// <summary>
	/// 被抱的植物跟着走：原版 `g->mTransY += 30 - mAltitude`（地刺 / 地刺王升空时再压 34）
	/// </summary>
	private void _sync_grabbed()
	{
		if (_grabbed_plant == null || !GodotObject.IsInstanceValid(_grabbed_plant))
		{
			return;
		}
		float lift = 30.0f - _altitude;
		if (_grabbed_lifted && _grabbed_plant.definition != null
			&& (_grabbed_plant.definition.id == "pvz:spikeweed"
				|| _grabbed_plant.definition.id == "pvz:spike_rock"))
		{
			lift -= 34.0f;
		}
		_grabbed_plant.Position = _zombie.get_host_node().Position + _grabbed_local + new Vector2(0.0f, lift);
	}

	/// <summary>
	/// 升空：播 raise，抓到的植物继续跟着往上（`_sync_grabbed()`），到 600 才真正销毁
	/// </summary>
	public void _lift()
	{
		_grabbed_lifted = true;
		_zombie.play_bungee_raise();
		_phase = Phase.RAISING;
		_play(SOUND_FLOOP);
		_sync_grabbed();
		_sync_visuals();
	}

	/// <summary>把抱着的植物真正移除（原版 `BungeeDie()` → `aPlant->Die()`）</summary>
	private void _destroy_grabbed_plant()
	{
		Plant plant = _grabbed_plant;
		_grabbed_plant = null;
		if (plant == null || !GodotObject.IsInstanceValid(plant))
		{
			return;
		}
		plant.die();
	}

	/// <summary>
	/// 蹦极被打死时处理手里的植物（原版 `BungeeDropPlant()`）：
	/// 还没抬起来（`GETTING_GRABBED_BY_BUNGEE`）→ 放回原位继续正常；
	/// 已经抬起来（`RISING_WITH_BUNGEE`）→ 植物跟着没（`Die()`）。
	/// </summary>
	private void _drop_grabbed_plant()
	{
		Plant plant = _grabbed_plant;
		_grabbed_plant = null;
		if (plant == null || !GodotObject.IsInstanceValid(plant))
		{
			return;
		}
		if (_grabbed_lifted)
		{
			plant.die();
			return;
		}
		plant.Position = _grabbed_origin;
		Callable give_back = _zombie.get_bungee_return_service();
		if (give_back.Target != null || give_back.Delegate != null)
		{
			give_back.Call(plant);
			return;
		}
		plant.die();
	}

	/// <summary>空投途中蹦极被打死：被吊的那只按原版 `DieNoLoot()` 一起消失</summary>
	private void _kill_carry()
	{
		IZombieBungeeHost carry = drop_carry;
		drop_carry = null;
		if (carry == null || !_is_valid(carry) || !carry.is_alive() || !carry.get_host_node().IsInsideTree())
		{
			return;
		}
		carry.set_visual_offset(0.0f);
		carry.set_death_cause("bungee_drop");
		carry.die(DeathMethods.VANISH);
	}

	/// <summary>
	/// 建绳索 / 靶心两张贴图（原版 `DrawBungeeCord()` / `DrawBungeeTarget()` 的替身）
	///
	/// 都挂在僵尸节点下、画在身体后面：绳索从身体上方一直往屏幕外铺，靶心落在目标格上。
	/// </summary>
	private void _ensure_visuals()
	{
		if (_cord == null && _is_valid(_zombie))
		{
			Texture2D texture = AssetRegistry.get_texture(CORD_TEXTURE);
			if (texture != null)
			{
				_cord = new Sprite2D
				{
					Name = "BungeeCord",
					Texture = texture,
					Centered = false,
					ZIndex = 0,
					ShowBehindParent = true,
					RegionEnabled = true,
					RegionRect = new Rect2(0.0f, 0.0f, texture.GetWidth(), CORD_REGION_HEIGHT),
					TextureRepeat = CanvasItem.TextureRepeatEnum.Enabled,
				};
				_zombie.get_host_node().AddChild(_cord);
			}
			else
			{
				Log.Warn($"蹦极僵尸：取不到绳索贴图 {CORD_TEXTURE}");
			}
		}
		if (_target_icon == null && _is_valid(_zombie) && !_drop_mode)
		{
			Texture2D texture = AssetRegistry.get_texture(TARGET_TEXTURE);
			if (texture != null)
			{
				_target_icon = new Sprite2D
				{
					Name = "BungeeTarget",
					Texture = texture,
					Centered = false,
					ZIndex = 0,
					ShowBehindParent = true,
				};
				_zombie.get_host_node().AddChild(_target_icon);
			}
			else
			{
				Log.Warn($"蹦极僵尸：取不到靶心贴图 {TARGET_TEXTURE}");
			}
		}
		_has_body_track = _zombie.get_animator()?.resolve_track_name(BODY_TRACK) != "";
		_hide_visuals();
	}

	/// <summary>
	/// 每帧把绳索 / 靶心摆到原版坐标：
	///   · 绳：x = mX+35，从身体轨道 `Zombie_bungi_body` 往上铺 1024 px 直到屏幕外；
	///   · 靶心：x = mX+10 + 曲线(30→0)，y = 僵尸原点 + 60 + 曲线(-600→0)，
	///     曲线只在下降最初的 400 px 里走完（原版 `TodAnimateCurveFloat(3000, 2600, ...)`，
	///     `mAltitude` 那一项和 `mBodyY` 互相抵消，落定后就贴在格子上不动）。
	/// </summary>
	private void _sync_visuals()
	{
		if (_phase == Phase.DONE || _phase == Phase.WAIT)
		{
			return;
		}

		if (!_has_body_track)
		{
			_has_body_track = _zombie.get_animator()?.resolve_track_name(BODY_TRACK) != "";
		}
		StringName body_track = _zombie.get_animator()?.resolve_track_name(BODY_TRACK) ?? "";
		if (_cord != null && _has_body_track && body_track != "")
		{
			Vector2 body_local = _zombie.get_host_node().ToLocal(_zombie.get_animator().get_track_global_position(body_track));
			_cord.Visible = true;
			// 原版第一格画在 `aPosY - celHeight`（占 [aPosY-64, aPosY]），整根绳的下沿就是身体轨道
			_cord.Position = new Vector2(CORD_X, body_local.Y - CORD_REGION_HEIGHT);
		}
		if (_target_icon == null || _drop_mode || _hit_umbrella || hide_target)
		{
			if (_target_icon != null)
			{
				_target_icon.Visible = false;
			}
			return;
		}
		bool show_target = _phase == Phase.DIVING || _phase == Phase.AT_BOTTOM || _phase == Phase.GRABBING;
		_target_icon.Visible = show_target;
		if (!show_target)
		{
			return;
		}
		// 下降最初 400 px：靶心从「目标格上方 600 px、右 30 px」落到格子上。
		// 原版落地后的锚点是 `mY + 60`（mY 就是僵尸节点自身，不是身体轨道）
		float e = Mathf.Clamp((ENTRY_ALTITUDE - _altitude) / 400.0f, 0.0f, 1.0f);
		float curve_x = 30.0f * (1.0f - e);
		float curve_y = -600.0f * (1.0f - e);
		_target_icon.Position = new Vector2(10.0f + curve_x, 60.0f + curve_y);
	}

	/// <summary>
	/// 藏起绳索 / 靶心（死亡、退场、等待期）
	/// </summary>
	private void _hide_visuals()
	{
		if (_cord != null && GodotObject.IsInstanceValid(_cord))
		{
			_cord.Visible = false;
		}
		if (_target_icon != null && GodotObject.IsInstanceValid(_target_icon))
		{
			_target_icon.Visible = false;
		}
	}

	/// <summary>从父链上找战斗地图（蹦极落地 / 空投放怪要按格换算）；不在战场里返回 null</summary>
	public BattleMap _find_map()
	{
		Node node = _zombie.get_effect_layer();
		while (node != null)
		{
			if (node is BattleMap map)
			{
				return map;
			}
			node = node.GetParent();
		}
		return null;
	}

	/// <summary>宿主节点还在树上且没被释放（接口拿不到 `GodotObject.IsInstanceValid`，走节点判）</summary>
	private static bool _is_valid(IZombieBungeeHost host)
	{
		return host != null && GodotObject.IsInstanceValid(host.get_host_node());
	}

	public void _play(string path)
	{
		if (_zombie == null || !_zombie.get_host_node().IsInsideTree())
		{
			return;
		}
		var stream = AssetRegistry.get_audio(path);
		if (stream == null)
		{
			Log.Warn($"蹦极僵尸：缺少音效 {path}");
			return;
		}
		SoundManager.Instance.play_foley(stream);
	}
}
