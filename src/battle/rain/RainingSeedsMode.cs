using Godot;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 种子雨模式（原版 `Challenge::UpdateRainingSeeds()` / `Coin::COIN_MOTION_FROM_SKY_SLOW`）：
/// 每隔 5~10 秒从天上慢慢飘一张免费种子包下来，点一张就端着种一株，不扣阳光。
///
/// 逐条对照 `../stabledecompile-master`：
///   · 掉落节拍：进关第一张 1 秒后（`StartLevel()` 里 `mChallengeStateCounter = 100`），
///     之后每 500~999 tick（5~9.99 秒）掉一张；
///   · 落点：`x = RandRangeInt(100, 649)`、`y = 60`（棋盘坐标，卡片左上角），
///     `mGroundY = Rand(250) + 300`；下落速度 `0.33 px/tick`（`COIN_MOTION_FROM_SKY_SLOW`），
///     慢慢飘 7~15 秒才落地，落地后 **7.5 秒**（`Coin::GetDisappearTime()` 750 tick）
///     没人点就淡出 0.15 秒消失；
///   · 抽卡：从「本关已解锁的普通卡」里随机，排掉原版
///     `SeedNotRecommendedForLevel()` 与 `SEED_SUNFLOWER / TWINSUNFLOWER / INSTANT_COFFEE /
///     UMBRELLA / SUNSHROOM / IMITATER`；再按场上莲叶数插一条曲线
///     `TodAnimateCurve(0, 18, 莲叶数, 30, 1)` —— 莲叶越少越容易掉莲叶（30% → 1%）；
///   · 点卡：把植物端到手上（`FreePlantHand`），落地免费种；点起这一拍**不收卡**
///     （原版 `Coin::Collect()` 只切光标、硬币还在场上按 grayness 128 画），
///     种下成功才把种子包删掉（`aCoin->Die()`），放下（ESC）则退回原位（`DroppedUsableSeed()`）；
///   · 判胜：正常波次打完（40 波），没有独立胜利条件。
///
/// 本关没有卡槽 / 阳光（关卡 `has_seed_bank = false`），所以这里也不碰 `SeedBank`。
/// </summary>
public partial class RainingSeedsMode : BattleMode
{
	/// <summary>
	/// 原版逻辑帧率（100 tick / 秒）
	/// </summary>
	public const float TICKS_PER_SECOND = 100.0f;

	/// <summary>
	/// 种子包下落速度（`COIN_MOTION_FROM_SKY_SLOW`：0.33 px/tick）
	/// </summary>
	public const float FALL_PIXELS_PER_TICK = 0.33f;

	/// <summary>
	/// 掉落横坐标范围（`RandRangeInt(100, 649)`）
	/// </summary>
	public const int SPAWN_X_MIN = 100;
	public const int SPAWN_X_MAX = 649;

	/// <summary>
	/// 掉落起点（卡片左上角）
	/// </summary>
	public const float SPAWN_Y = 60.0f;

	/// <summary>
	/// 落地纵坐标范围（`Rand(250) + 300`）
	/// </summary>
	public const int GROUND_Y_MIN = 300;
	public const int GROUND_Y_MAX = 549;

	/// <summary>
	/// 第一张的延迟（`StartLevel()`：`mChallengeStateCounter = 100`）
	/// </summary>
	public const float FIRST_DELAY_TICKS = 100.0f;

	/// <summary>
	/// 之后每张的间隔（`RandRangeInt(500, 999)`）
	/// </summary>
	public const int SPAWN_DELAY_MIN = 500;
	public const int SPAWN_DELAY_MAX = 999;

	/// <summary>
	/// 落地后的存活时间（`Coin::GetDisappearTime()`：750 tick）
	/// </summary>
	public const float PACKET_LIFE_TICKS = 750.0f;

	/// <summary>
	/// 淡出时长（原版 `mFadeCount` 从 15 tick 走到 0）
	/// </summary>
	public const float PACKET_FADE_SECONDS = 0.15f;

	/// <summary>
	/// 种子包卡面（50x70）
	/// </summary>
	public static readonly Vector2 PACKET_SIZE = new Vector2(50.0f, 70.0f);

	public const string PACKET_SCENE = "res://src/battle/card/seed_packet_ui.tscn";

	/// <summary>
	/// 压在植物 / 僵尸之上（与拉霸奖励卡同一层）
	/// </summary>
	public const int PACKET_Z_INDEX = RenderLayers.WORLD_PACKET;

	/// <summary>
	/// 场上最多同时几张（原版不设上限；这里兜底防极端卡帧，正常 3~4 张）
	/// </summary>
	public const int MAX_PACKETS = 8;

	/// <summary>
	/// 莲叶补偿曲线：`TodAnimateCurve(0, 18, count, 30, 1)`
	/// </summary>
	public const int LILYPAD_CURVE_MAX = 18;
	public const float LILYPAD_PERCENT_AT_ZERO = 30.0f;
	public const float LILYPAD_PERCENT_AT_MAX = 1.0f;

	/// <summary>
	/// 原版这一关不掉的卡（`UpdateRainingSeeds()` 的排除表）
	/// </summary>
	public static readonly StringName[] EXCLUDED_SEEDS =
	{
		"pvz:sunflower",
		"pvz:twin_sunflower",
		"pvz:coffee_bean",
		"pvz:umbrella_leaf",
		"pvz:sun_shroom",
		"pvz:imitater",
	};

	/// <summary>
	/// 本关场景下 `SeedNotRecommendedForLevel()` 会排掉的卡：
	/// 没有墓碑（排除墓碑吞噬者）、不是屋顶（排除花盆）、是夜晚（排除咖啡豆）
	/// </summary>
	public static readonly StringName[] NOT_RECOMMENDED_SEEDS =
	{
		"pvz:grave_buster",
		"pvz:flower_pot",
		"pvz:coffee_bean",
	};

	/// <summary>
	/// 场上一张正在飘 / 已落地的种子包
	/// </summary>
	private sealed class FallingPacket
	{
		public SeedPacketWidget packet = null;
		public float ground_y = 0.0f;
		public bool landed = false;
		public float rest_ticks = 0.0f;
		public bool fading = false;
		public float fade_elapsed = 0.0f;

		/// <summary>
		/// 已经被端在手里（原版 `Coin::mIsBeingCollected`）：停在原地、压暗、不再可点
		/// </summary>
		public bool held = false;

		/// <summary>
		/// 端着它的那件手持物（放下时要对上号才恢复）
		/// </summary>
		public HeldItem held_item = null;
	}

	private readonly List<FallingPacket> _packets = new List<FallingPacket>();

	/// <summary>
	/// 手持物系统（订阅「放下」：端着的那张要退回场上）
	/// </summary>
	private HandSystem _hand = null;

	/// <summary>
	/// 距下一张还差多少 tick
	/// </summary>
	private float _counter = FIRST_DELAY_TICKS;

	private RandomNumberGenerator _rng = null;

	/// <summary>
	/// 本关卡池缓存（进关算一次；`null` = 还没算）
	/// </summary>
	private Godot.Collections.Array<CardDef> _pool = null;

	private bool _stopped = false;

	/// <summary>
	/// 宿主装配：拿管理器 / 关卡，开帧循环
	/// </summary>
	public bool setup_rain_seeds(Node host_node)
	{
		var battle_manager = host_node != null && host_node.HasMethod("get_battle_manager")
			? host_node.Call("get_battle_manager").As<BattleManager>()
			: null;
		var level_def = host_node != null && host_node.HasMethod("get_battle_level")
			? host_node.Call("get_battle_level").As<BattleLevel>()
			: null;
		if (!setup_mode(battle_manager, level_def, host_node))
		{
			Log.Error("RainingSeedsMode：管理器或关卡为空，种子雨没有装上");
			return false;
		}
		if (level == null || !level.is_raining_seeds)
		{
			Log.Warn("RainingSeedsMode：本关不是种子雨");
			return false;
		}
		_rng = new RandomNumberGenerator();
		_rng.Randomize();
		_counter = FIRST_DELAY_TICKS;
		_hand = host != null && GodotObject.IsInstanceValid(host) && host.HasMethod("get_hand_system")
			? host.Call("get_hand_system").As<HandSystem>()
			: null;
		if (_hand != null)
		{
			_hand.item_cleared += _on_hand_item_cleared;
		}
		SetProcess(true);
		Log.Info("种子雨：模式就绪");
		return true;
	}

	public override void _ExitTree()
	{
		if (_hand != null && GodotObject.IsInstanceValid(_hand))
		{
			_hand.item_cleared -= _on_hand_item_cleared;
		}
		_hand = null;
		_clear_packets();
	}

	public override void _Process(double delta)
	{
		if (_stopped)
		{
			return;
		}
		float ticks = (float)delta * TICKS_PER_SECOND;
		_move_packets((float)delta, ticks);
		// 打完 / 判负：把场上剩下的种子包收掉，不再掉新的
		if (is_battle_over())
		{
			_stopped = true;
			_clear_packets();
			return;
		}
		// 过场里不掉（原版 `UpdateRainingSeeds()` 只在战斗中跑）
		if (!flow_is_running())
		{
			return;
		}
		_counter -= ticks;
		if (_counter > 0.0f)
		{
			return;
		}
		_counter = _rng.RandiRange(SPAWN_DELAY_MIN, SPAWN_DELAY_MAX);
		_spawn_packet();
	}

	#region 掉落

	/// <summary>
	/// 掉一张：选卡 → 建卡面 → 从 (x, 60) 往下慢慢飘
	/// </summary>
	public void _spawn_packet()
	{
		if (_packets.Count >= MAX_PACKETS)
		{
			return;
		}
		var battlefield = this.battlefield();
		if (battlefield == null || !GodotObject.IsInstanceValid(battlefield))
		{
			return;
		}
		var card = _pick_card();
		if (card == null)
		{
			return;
		}
		var packet = AssetRegistry.instantiate(PACKET_SCENE) as SeedPacketWidget;
		if (packet == null)
		{
			Log.Error($"种子雨：种子包场景实例化失败（{PACKET_SCENE}）");
			return;
		}
		packet.Name = $"RainPacket_{card.plant_id.ToString()}";
		packet.ZIndex = PACKET_Z_INDEX;
		packet.Size = PACKET_SIZE;
		battlefield.AddChild(packet);
		if (!packet.setup(0, card))
		{
			packet.QueueFree();
			return;
		}
		// 传送带口径：不画价格、不判阳光，点了就能拿
		packet.set_conveyor_mode();
		var falling = new FallingPacket
		{
			packet = packet,
			ground_y = _rng.RandiRange(GROUND_Y_MIN, GROUND_Y_MAX),
		};
		packet.Position = new Vector2(_rng.RandiRange(SPAWN_X_MIN, SPAWN_X_MAX), SPAWN_Y);
		packet.clicked += (int _index) => _on_packet_clicked(falling);
		_packets.Add(falling);
	}

	/// <summary>
	/// 每帧推进：下落 → 落地倒计时 → 淡出
	/// </summary>
	public void _move_packets(float delta, float ticks)
	{
		for (int index = _packets.Count - 1; index >= 0; index--)
		{
			FallingPacket falling = _packets[index];
			if (falling.packet == null || !GodotObject.IsInstanceValid(falling.packet))
			{
				_packets.RemoveAt(index);
				continue;
			}
			if (falling.held)
			{
				// 端着的时候原版还在数 `mDisappearCounter`（`Coin::UpdateCollected()`），
				// 只是不淡出、不移动；放下之后照这个计数接着走。
				falling.rest_ticks += ticks;
				continue;
			}
			if (falling.fading)
			{
				falling.fade_elapsed += delta;
				float alpha = 1.0f - falling.fade_elapsed / PACKET_FADE_SECONDS;
				if (alpha <= 0.0f)
				{
					falling.packet.QueueFree();
					_packets.RemoveAt(index);
					continue;
				}
				falling.packet.Modulate = new Color(1.0f, 1.0f, 1.0f, alpha);
				continue;
			}
			if (!falling.landed)
			{
				float y = falling.packet.Position.Y + FALL_PIXELS_PER_TICK * ticks;
				if (y >= falling.ground_y)
				{
					y = falling.ground_y;
					falling.landed = true;
				}
				falling.packet.Position = new Vector2(falling.packet.Position.X, y);
				continue;
			}
			falling.rest_ticks += ticks;
			if (falling.rest_ticks >= PACKET_LIFE_TICKS)
			{
				falling.fading = true;
				falling.fade_elapsed = 0.0f;
			}
		}
	}

	/// <summary>
	/// 点种子包：端到手上（手里已经有东西时不响应，与 `Coin::MouseHitTest()` 同义）
	///
	/// 原版 `Coin::Collect()` 对 `COIN_USABLE_SEED_PACKET` 只做两件事：把光标切成
	/// `CURSOR_TYPE_PLANT_FROM_USABLE_COIN`、把硬币的 `mGroundY` 钉在当前位置 —— **硬币不删**，
	/// 之后按 `Coin::Draw()` 的 `mIsBeingCollected` 压到 grayness 128、命中失败；
	/// 真正删它的是种下那一拍的 `aCoin->Die()`（走 `FreePlantHand` 的 `on_planted`），
	/// 放下（ESC）走 `DroppedUsableSeed()` 退回场上。
	/// </summary>
	private void _on_packet_clicked(FallingPacket falling)
	{
		if (is_battle_over() || falling == null || falling.held)
		{
			return;
		}
		var packet = falling.packet;
		if (packet == null || !GodotObject.IsInstanceValid(packet))
		{
			return;
		}
		var card = packet.card;
		if (card == null)
		{
			return;
		}
		if (!FreePlantHand.take(host, manager, card, FreePlantHand.DEFAULT_CURSOR_OFFSET,
				Callable.From(() => _consume_packet(falling))))
		{
			return;
		}
		falling.held = true;
		falling.held_item = _hand != null ? _hand.get_item() : null;
		// 原版 `Collect()` 的 `mGroundY = mPosY`：停在点它的位置（下落中点的也停住）
		falling.ground_y = packet.Position.Y;
		falling.landed = true;
		falling.fading = false;
		falling.fade_elapsed = 0.0f;
		packet.Modulate = SeedPacketWidget.DISABLED_TINT;
		packet.set_clickable(false);
		// 端着的时候同样要画「将要种在这一格」的虚影（原版 `CursorPreview`）
		_show_ghost(card);
	}

	/// <summary>
	/// 落格虚影：与卡槽卡同一份 `PlantPlacementPreview`，判定用 `FreePlantHand.can_place`
	/// （和绿色角框提示同一个口径）
	/// </summary>
	private void _show_ghost(CardDef card)
	{
		if (host == null || !GodotObject.IsInstanceValid(host) || !host.HasMethod("show_free_plant_preview"))
		{
			return;
		}
		host.Call("show_free_plant_preview", card,
			Callable.From((int lane, int col) =>
				FreePlantHand.can_place(host, manager, new Vector2I(col, lane)) ? "" : "blocked"));
	}

	/// <summary>
	/// 收掉落格虚影（种下 / 放下 / 清场）
	/// </summary>
	private void _clear_ghost()
	{
		if (host != null && GodotObject.IsInstanceValid(host) && host.HasMethod("clear_plant_preview"))
		{
			host.Call("clear_plant_preview");
		}
	}

	/// <summary>
	/// 种下成功：这张种子包用掉了（原版 `aCoin->Die()`）
	/// </summary>
	private void _consume_packet(FallingPacket falling)
	{
		if (falling == null)
		{
			return;
		}
		_packets.Remove(falling);
		falling.held = false;
		falling.held_item = null;
		_clear_ghost();
		if (falling.packet != null && GodotObject.IsInstanceValid(falling.packet))
		{
			falling.packet.QueueFree();
		}
	}

	/// <summary>
	/// 手持物被放下（ESC / 换手）：端着的那张退回场上（原版 `DroppedUsableSeed()`）
	///
	/// 已种下的那张在 `_consume_packet()` 里已经摘掉、节点也释放了，这里找不到它，自然什么也不做。
	/// </summary>
	private void _on_hand_item_cleared(HeldItem previous)
	{
		if (previous == null)
		{
			return;
		}
		foreach (FallingPacket falling in _packets)
		{
			if (!falling.held || falling.held_item != previous)
			{
				continue;
			}
			falling.held = false;
			falling.held_item = null;
			var packet = falling.packet;
			if (packet == null || !GodotObject.IsInstanceValid(packet))
			{
				continue;
			}
			packet.Modulate = Colors.White;
			packet.set_clickable(true);
		}
		_clear_ghost();
	}

	public void _clear_packets()
	{
		foreach (FallingPacket falling in _packets)
		{
			if (falling.packet != null && GodotObject.IsInstanceValid(falling.packet))
			{
				falling.packet.QueueFree();
			}
		}
		_packets.Clear();
		_clear_ghost();
	}

	/// <summary>
	/// 场上的种子包（探针 / 调试用；已释放的跳过）
	/// </summary>
	public Godot.Collections.Array<SeedPacketWidget> get_packets()
	{
		var packets = new Godot.Collections.Array<SeedPacketWidget>();
		foreach (FallingPacket falling in _packets)
		{
			if (falling.packet != null && GodotObject.IsInstanceValid(falling.packet))
			{
				packets.Add(falling.packet);
			}
		}
		return packets;
	}

	/// <summary>
	/// 下一张还差多少 tick（探针 / 调试用）
	/// </summary>
	public float get_next_spawn_ticks()
	{
		return _counter;
	}

	#endregion

	#region 选卡

	/// <summary>
	/// 随机一张：先掷莲叶补偿，再在卡池里等概率取
	///
	/// 原版是 `do { aSeedType = Rand(GetSeedsAvailable()); } while (不合格)`，
	/// 这里提前把不合格的排掉再取，等价且不会死循环。
	/// </summary>
	public CardDef _pick_card()
	{
		var pool = _candidate_cards();
		if (pool.Count == 0)
		{
			return null;
		}
		float lilypad_percent = _curve(0.0f, LILYPAD_CURVE_MAX, _count_plants("pvz:lily_pad"),
			LILYPAD_PERCENT_AT_ZERO, LILYPAD_PERCENT_AT_MAX);
		if (_rng.RandfRange(0.0f, 100.0f) < lilypad_percent)
		{
			foreach (CardDef card in pool)
			{
				if (card.plant_id == "pvz:lily_pad")
				{
					return card;
				}
			}
		}
		return pool[_rng.RandiRange(0, pool.Count - 1)];
	}

	/// <summary>
	/// 本关能掉的卡：已解锁普通卡 − 原版排除表 − 本关不推荐表
	/// </summary>
	public Godot.Collections.Array<CardDef> _candidate_cards()
	{
		if (_pool != null)
		{
			return _pool;
		}
		_pool = new Godot.Collections.Array<CardDef>();
		var registries = ModLoader.Instance.registries;
		int unlocked = level != null ? level.get_unlocked_plant_count() : 49;
		var cards = CardRegistry.get_available(registries, unlocked, CardRegistry.get_data_count());
		foreach (CardDef card in cards)
		{
			if (card == null || card.plant_id == "" || card.is_upgrade() || card.is_zombie())
			{
				continue;
			}
			if (_contains(EXCLUDED_SEEDS, card.plant_id) || _contains(NOT_RECOMMENDED_SEEDS, card.plant_id))
			{
				continue;
			}
			_pool.Add(card);
		}
		Log.Info($"种子雨：本关卡池 {_pool.Count} 张");
		return _pool;
	}

	public int _count_plants(StringName plant_id)
	{
		int count = 0;
		if (manager == null)
		{
			return count;
		}
		foreach (Plant plant in manager.get_plants())
		{
			if (plant != null && plant.id == plant_id)
			{
				count += 1;
			}
		}
		return count;
	}

	public static bool _contains(StringName[] ids, StringName value)
	{
		foreach (StringName id in ids)
		{
			if (id == value)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 线性曲线（`TodAnimateCurve(..., CURVE_LINEAR)`），区间外取端点
	/// </summary>
	public static float _curve(float start, float end, float value, float from, float to)
	{
		if (end <= start)
		{
			return to;
		}
		float t = Mathf.Clamp((value - start) / (end - start), 0.0f, 1.0f);
		return Mathf.Lerp(from, to, t);
	}

	#endregion
}
