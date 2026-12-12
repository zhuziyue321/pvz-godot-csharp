using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 冰车：照原版 `Zombie::UpdateZamboni()` + `CheckForZombieStep()` → `CheckSquish(ATTACKTYPE_DRIVE_OVER)`。
///
/// 四件事：
///   · **车速**：`mVelX = TodAnimateCurveFloat(700, 300, mPosX, 0.25, 0.05)`（只在 `mPosX &gt; 400` 生效），
///     越靠近屋子开得越慢。冰车 reanim 没有 `_ground` 轨道，行走组件正好退回「每 tick 走满
///     `mVelX`」那一支，改速度就是改世界速度；动画本身恒 12 fps（`Zombie._walk_anim_speed()`）
///     —— 注意这段资源是按 `<fps>30</fps>` 烘的，倍率要除 30，见 [field DRIVE_ANIM_FPS]；
///   · **碾压**：攻击框 `Rect(10, -13, 133, 140)` 与同行植物横向重叠 ≥ 20，且过
///     `CanTargetPlant(ATTACKTYPE_DRIVE_OVER)` 白名单，就当场碾死（原版 `SquishAllInSquare()`）
///     继续开，不减速、不停车。白名单排掉地刺 / 缠绕水草 / 樱桃 / 辣椒 / 三叶草 / 窝瓜，
///     以及**醒着**的末日菇 / 寒冰菇（睡着才碾，见 [method can_drive_over]）；
///   · **冰道**：车头 `x + 118`（下限 25，屋顶 500）写进本行的 `mIceMinX`，冰计时器顶回 3000 tick；
///   · **爆胎**：地刺一扎就 `ZamboniDeath()` 那套（车身换 `DAMAGE2`、`FOLEY_TIRE_POP` + 轮胎粒子、
///     `Rand(4) == 0 && x &lt; 600` 抽 `anim_wheelie2`、否则 `anim_wheelie1` + 车轨烟），
///     2.8 秒后爆车；**再挨一次就整套重播一遍**（原版 `TakeBodyDamage()` 的 spike 分支每次都走
///     `ZamboniDeath()`），倒计时也重置。
///
/// 本体两档破损图（`DAMAGE1` &lt; 2/3、`DAMAGE2` &lt; 1/3，二档再挂车体烟）与爆胎后的抖动
/// 都在 `_Process` 里补，见 `_advance_body_damage_tiers()` / `_apply_vehicle_shake()`。
///
/// 移植自 `src/core/zombie/components/zombie_zamboni_component.gd`（`extends Node`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieZamboniComponent : Node
{
	/// <summary>
	/// 原版 `SquishAllInSquare()` 是「直接杀死」，本作用一发超量碾压伤害走同一条伤害管线
	/// （地刺 / 南瓜这类护甲也一炮清掉，和原版「碾过去就是没了」等价）
	/// </summary>
	public const int SQUISH_DAMAGE = 99999;

	/// <summary>
	/// 原版 `CheckSquish()`：横向重叠 ≥ 20 才算压到
	/// </summary>
	public const float MIN_OVERLAP = 20.0f;

	/// <summary>
	/// 原版 `UpdateZamboni()` 的速度曲线端点与区间
	/// </summary>
	public const float SPEED_FAST_X = 700.0f;

	public const float SPEED_SLOW_X = 300.0f;

	public const float SPEED_FAST = 0.25f;

	public const float SPEED_SLOW = 0.05f;

	/// <summary>
	/// 曲线只在 `mPosX &gt; 400` 时重算：进 400 之内停在最后算出的 ≈0.10（0.05 要走到 x=300 才取得到，
	/// 实际进不去），所以真实速度是 25 px/s → 10 px/s 两档，不是 25 → 5
	/// </summary>
	public const float SPEED_CURVE_LIMIT_X = 400.0f;

	/// <summary>
	/// 冰道：车头前 118px 起铺，最左到 25（原版 `UpdateZamboni()`）
	/// </summary>
	public const float ICE_AHEAD_X = 118.0f;

	public const float ICE_MIN_X = 25.0f;

	/// <summary>
	/// 屋顶关冰道起点下限（原版 `anIceX = max(anIceX, 500)`）
	/// </summary>
	public const float ICE_MIN_X_ROOF = 500.0f;

	/// <summary>
	/// 原版 `ZamboniDeath()`：爆胎后 `mPhaseCounter = 280` tick（2.8 秒）再进 `ZOMBIE_DYING`，
	/// 到点由 `UpdateDeath()` 补 `PARTICLE_ZAMBONI_EXPLOSION` + `DieWithLoot()`
	/// </summary>
	public const float FLAT_DEATH_SECONDS = 2.8f;

	/// <summary>
	/// 原版 `Rand(4) == 0`：四分之一概率抽到 `anim_wheelie2`（车头翘翻那支）
	/// </summary>
	public const int WHEELIE2_ONE_IN = 4;

	/// <summary>
	/// 抽 `anim_wheelie2` 还要 `mPosX < 600`（离房子太近就不翘了）
	/// </summary>
	public const float WHEELIE2_MAX_X = 600.0f;

	/// <summary>
	/// 爆胎时原版 `SetImageOverride("Zombie_zamboni_1/2", …DAMAGE2)`：车身两截换成被打烂的那套图
	/// （`pak/reanim/Zombie_zamboni_1_damage2.png` / `Zombie_zamboni_2_damage2.png`）
	/// </summary>
	public const string BODY_TRACK_1 = "Zombie_zamboni_1";

	public const string BODY_TRACK_2 = "Zombie_zamboni_2";

	public const string BODY_DAMAGE2_TEXTURE_1 = "res://pak/reanim/Zombie_zamboni_1_damage2.png";

	public const string BODY_DAMAGE2_TEXTURE_2 = "res://pak/reanim/Zombie_zamboni_2_damage2.png";

	/// <summary>
	/// 本体 `< 2/3` 的第一档破损图（原版 `TakeBodyDamage()` 的 `GetBodyDamageIndex() == 1` 分支，
	/// `IMAGE_REANIM_ZOMBIE_ZAMBONI_1_DAMAGE1` / `_2`）
	/// </summary>
	public const string BODY_DAMAGE1_TEXTURE_1 = "res://pak/reanim/Zombie_zamboni_1_damage1.png";

	public const string BODY_DAMAGE1_TEXTURE_2 = "res://pak/reanim/Zombie_zamboni_2_damage1.png";

	/// <summary>
	/// 二档破损（`&lt; 1/3`）还会 `AddAttachedParticle(27, 72, PARTICLE_ZAMBONI_SMOKE)`：车体挂烟跟着车走
	/// （原版 `TakeBodyDamage()` 那一句）
	/// </summary>
	public static readonly Vector2 DAMAGE2_SMOKE_OFFSET = new Vector2(27.0f, 72.0f);

	/// <summary>
	/// 原版 `ZombieInitialize()` 给冰车的 `PlayZombieReanim("anim_drive", ..., 12.0f)`；
	/// `UpdateAnimSpeed()` 不改它，所以车速再慢、动画也恒 12 fps。
	///
	/// 这是**原版的帧率**，不是资源帧率：`Zombie_zamboni.reanim` 头里是 `<fps>30</fps>`，
	/// R2GA 就按 30 fps 烘的关键帧（`.res` 的 `drive` 13 帧 / 0.4 秒）。折倍率要走
	/// `Zombie._anim_rate_for()` 除资源自身帧率，否则整段会快 2.5 倍。
	/// </summary>
	public const float DRIVE_ANIM_FPS = 12.0f;

	/// <summary>
	/// 爆胎两支的**原版**帧率：`ZamboniDeath()` 给 `anim_wheelie1` 12.0f、`anim_wheelie2` 10.0f
	/// （同样是「帧/秒」，资源本身按 30 fps 烘）
	/// </summary>
	public const float WHEELIE1_ANIM_FPS = 12.0f;

	public const float WHEELIE2_ANIM_FPS = 10.0f;

	/// <summary>
	/// 爆胎两支的角色名（`ZombieDef.ANIM_ALIASES` 里没有，直接按同名后缀找）
	/// </summary>
	public static readonly StringName WHEELIE1_ROLE = "wheelie1";

	public static readonly StringName WHEELIE2_ROLE = "wheelie2";

	/// <summary>
	/// 爆胎抖动（原版 `Zombie::Draw()`）：`TodAnimateCurveFloatTime(0.7, 1.0, mAnimTime, 0, 1, EASE_OUT)`
	/// —— 注意两端是**秒**（动画播到 0.7 s 才开始抖，1.0 s 到满幅，再往后夹在满幅）
	/// </summary>
	public const float SHAKE_START_SECONDS = 0.7f;

	public const float SHAKE_FULL_SECONDS = 1.0f;

	/// <summary>
	/// 没爆胎但本体 `&lt; 200`，原地也抖 ±1px（原版 `mBodyHealth &lt; 200` 的载具那支）
	/// </summary>
	public const int SHAKE_LOW_HEALTH = 200;

	/// <summary>
	/// 原版 `CanTargetPlant(ATTACKTYPE_DRIVE_OVER)` 里「碾不碎」的植物
	/// </summary>
	public const string ID_CHERRY_BOMB = "pvz:cherry_bomb";

	public const string ID_JALAPENO = "pvz:jalapeno";

	public const string ID_BLOVER = "pvz:blover";

	public const string ID_SQUASH = "pvz:squash";

	public const string ID_DOOM_SHROOM = "pvz:doom_shroom";

	public const string ID_ICE_SHROOM = "pvz:ice_shroom";

	private Zombie _zombie = null;

	private BattleMap _map = null;

	/// <summary>
	/// 轮胎已被地刺扎破（原版 `mFlatTires`）：车停死、不再铺冰 / 碾压，2.8 秒后倒地
	/// </summary>
	private bool _flat = false;

	private float _flat_left = 0.0f;

	/// <summary>
	/// 爆胎时抽到了 `anim_wheelie2`（原版 `mZamboniFall`）：收场粒子换 `PARTICLE_ZAMBONI_EXPLOSION2`
	/// </summary>
	private bool _flipped = false;

	/// <summary>
	/// 已经换到第几档本体破损图（原版 `mBodyDamageIndex` 的效果；0 = 完好）
	/// </summary>
	private int _body_damage_tier = 0;

	/// <summary>
	/// 当前写进 animator 的抖动偏移（原版 `Draw()` 里的 `anOffsetX/anOffsetY`）
	/// </summary>
	private Vector2 _shake_offset = Vector2.Zero;

	public void setup(Zombie host)
	{
		_zombie = host;
		if (host.definition == null || !host.definition.is_zamboni())
		{
			SetProcess(false);
			return;
		}
		// 冰车不啃：没有 `eat` 动画，进 EAT 状态会把车停在植物前（原版也只碾不啃）
		host.set_eat_blocked(true);
	}

	public override void _Process(double delta)
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		if (_flat)
		{
			// 2.8 秒里车一直在抖（原版 `Draw()` 的 `anOffset`），抖完爆车
			_apply_vehicle_shake();
			_flat_left = Mathf.Max(_flat_left - (float)delta, 0.0f);
			if (_flat_left <= 0.0f)
			{
				_zombie.die(DeathMethods.BURST);
			}
			return;
		}
		// 翻车 / 被碾 / 倒地这几段位置不受控，别再写速度或铺冰
		if (_zombie.state == Zombie.State.DIE || _zombie.state == Zombie.State.MOWERED)
		{
			return;
		}
		_advance_body_damage_tiers();
		_apply_vehicle_shake();
		_apply_speed_curve();
		_lay_ice();
		_crush_plants();
	}

	/// <summary>
	/// 地刺扎破轮胎（原版 `ZamboniDeath()` 的 spike 分支，`Zombie.cpp` 7646~7678）：
	/// `mVelX = 0`、`mFlatTires = true`、`FOLEY_TIRE_POP`、`PARTICLE_ZAMBONI_TIRE` at
	/// `(mPosX+29, mPosY+114)`、`mPhaseCounter = 280` tick 后 `DieWithLoot()`。
	///
	/// 倒地动画**有**：`Zombie_zamboni` reanim 里 `anim_wheelie1`（12fps）/ `anim_wheelie2`（10fps）
	/// 都在，`Rand(4) == 0 && mPosX < 600` 抽 `wheelie2`（车头翘起、冒烟不挂车轨），
	/// 否则 `wheelie1`（车身挂 `zombie_zamboni_1` 轨 `(35,85)` 的烟）。2.8 秒后爆车
	/// （`wheelie2` 换 `PARTICLE_ZAMBONI_EXPLOSION2`，见 `Zombie._play_burst_death()`）。
	///
	/// 已经爆胎还在地刺上时，原版 `TakeBodyDamage()` 的 spike 分支**整段重来一遍**
	/// （`PHASE_ZAMBONI_FLAT` 那支只在 1/1000 的卡胎彩蛋里进）：这里同样重播爆胎声 + 轮胎粒子、
	/// 重抽 `wheelie1/2`，并把 280 tick 倒计时顶回满值。
	/// </summary>
	public void on_spike_hit()
	{
		if (_zombie == null || !GodotObject.IsInstanceValid(_zombie) || !_zombie.is_alive())
		{
			return;
		}
		if (!_flat)
		{
			_flat = true;
			_flat_left = FLAT_DEATH_SECONDS;
			// 原版 `mVelX = 0`（`set_speed(0)` 会被夹到 0.01 当「极慢」，爆胎要停死）
			_zombie.walk?.halt();
			_zombie.set_eat_blocked(true);
			_apply_body_damage_texture();
		}
		else
		{
			_flat_left = FLAT_DEATH_SECONDS;
		}
		_flipped = GD.Randi() % WHEELIE2_ONE_IN == 0 && _zombie.Position.X < WHEELIE2_MAX_X;
		_zombie.play_zamboni_wheelie(_flipped);
		ZombieParticles.vehicle_tire(_zombie);
		// 原版只有 `wheelie1` 那支把烟挂到 `zombie_zamboni_1` 轨 `(35,85)`；`wheelie2` 是车头翻起来，
		// 不挂车身烟（烟由轮胎粒子那一发自己带）
		if (!_flipped)
		{
			ZombieParticles.vehicle_smoke(_zombie, ZombieParticles.ZAMBONI_SMOKE_OFFSET);
		}
	}

	/// <summary>
	/// 爆胎时把车身两截换成 `DAMAGE2` 图（原版 `TakeBodyDamage()` 的 spike 分支里那两句
	/// `SetImageOverride`，在 `ZamboniDeath()` 之前）
	/// </summary>
	public void _apply_body_damage_texture()
	{
		_body_damage_tier = 2;
		_set_body_texture(BODY_DAMAGE2_TEXTURE_1, BODY_DAMAGE2_TEXTURE_2);
	}

	/// <summary>
	/// 本体按血量换破损图（原版 `TakeBodyDamage()` 的 damage index 分支）：
	///   · `&lt; 2/3` → `DAMAGE1`（`Zombie_zamboni_1/2_damage1`）；
	///   · `&lt; 1/3` → `DAMAGE2`，并 `AddAttachedParticle(27, 72, PARTICLE_ZAMBONI_SMOKE)` 挂一股车体烟。
	/// 只升不降；爆胎那支已经直接换 `DAMAGE2` 了，`_flat` 之后不再走这里（原版同一条 if/else 链）。
	/// </summary>
	public void _advance_body_damage_tiers()
	{
		if (_body_damage_tier >= 2 || _zombie.health == null)
		{
			return;
		}
		int index = _zombie._damage_index(_zombie.health.current, _zombie.health.maximum);
		if (index <= _body_damage_tier)
		{
			return;
		}
		_body_damage_tier = index;
		if (index >= 2)
		{
			_set_body_texture(BODY_DAMAGE2_TEXTURE_1, BODY_DAMAGE2_TEXTURE_2);
			ZombieParticles.vehicle_smoke(_zombie, DAMAGE2_SMOKE_OFFSET);
			return;
		}
		_set_body_texture(BODY_DAMAGE1_TEXTURE_1, BODY_DAMAGE1_TEXTURE_2);
	}

	/// <summary>
	/// 载具抖动（原版 `Zombie::Draw()` 的 `anOffsetX/anOffsetY`）：随机 ±1px
	///   · 爆胎那 2.8 秒：幅度从当前动画 70% 处开始 `CURVE_EASE_OUT` 淡入到 1（`wheelie` 播到后面越抖）；
	///   · 没爆胎但本体 `&lt; 200`：常驻 ±1，车在原地哆嗦。
	/// 抖的是车身，影子不跟着动 —— `set_image_draw_offset()` 只挪 animator。
	/// </summary>
	public void _apply_vehicle_shake()
	{
		float amplitude = _shake_amplitude();
		Vector2 jitter = Vector2.Zero;
		if (amplitude > 0.0f)
		{
			jitter = new Vector2(GD.Randf() * 2.0f - 1.0f, GD.Randf() * 2.0f - 1.0f) * amplitude;
		}
		if (jitter == _shake_offset)
		{
			return;
		}
		_shake_offset = jitter;
		_zombie.set_image_draw_offset(jitter);
	}

	/// <summary>
	/// 当前抖动幅度（0 = 不抖）
	/// </summary>
	public float _shake_amplitude()
	{
		if (_flat)
		{
			if (_zombie.animator is not ZombieAnimator animator)
			{
				return 0.0f;
			}
			// 原版 `aBodyReanim->mAnimTime` 是**原版秒数**（`wheelie1` 16 帧 / 12 fps ≈ 1.33 秒），
			// 而 `get_playback_position()` 给的是**资源自身**的秒数（`wheelie1` 只有 0.5 秒）。
			// 不折算回原版秒数的话 t 永远到不了 0.7，爆胎那 2.8 秒一次都不会抖。
			float pos = animator.get_playback_position(animator.get_current_animation());
			float speed = _zombie._zamboni_wheelie_anim_speed(_flipped);
			float t = speed > 0.0001f ? pos / speed : pos;
			float p = Mathf.Clamp((t - SHAKE_START_SECONDS) / (SHAKE_FULL_SECONDS - SHAKE_START_SECONDS),
				0.0f, 1.0f);
			// 原版 `CURVE_EASE_OUT` = `TodCurveInvQuad(t)` = `2t - t²`
			return 2.0f * p - p * p;
		}
		if (_zombie.health != null && _zombie.health.current < SHAKE_LOW_HEALTH)
		{
			return 1.0f;
		}
		return 0.0f;
	}

	/// <summary>
	/// 车身两截换贴图（`Zombie_zamboni_1/2` 轨）
	/// </summary>
	private void _set_body_texture(string texture_1, string texture_2)
	{
		if (_zombie.animator is not ZombieAnimator animator)
		{
			return;
		}
		animator.set_texture_override(BODY_TRACK_1, AssetRegistry.get_texture(texture_1));
		animator.set_texture_override(BODY_TRACK_2, AssetRegistry.get_texture(texture_2));
	}

	/// <summary>
	/// 轮胎是否已被扎破（原版 `mFlatTires`）
	/// </summary>
	public bool is_flat()
	{
		return _flat;
	}

	/// <summary>
	/// 爆胎时抽到的是 `anim_wheelie2`（车头翘翻）—— 收场粒子要换 `PARTICLE_ZAMBONI_EXPLOSION2`
	/// </summary>
	public bool is_flipped()
	{
		return _flipped;
	}

	/// <summary>
	/// 原版 `UpdateZamboni()` 的车速曲线：700 → 0.25、300 → 0.05，线性
	/// </summary>
	public void _apply_speed_curve()
	{
		float x = _zombie.Position.X;
		if (x > SPEED_CURVE_LIMIT_X && _zombie.walk != null)
		{
			float t = Mathf.Clamp((SPEED_FAST_X - x) / (SPEED_FAST_X - SPEED_SLOW_X), 0.0f, 1.0f);
			_zombie.walk.set_speed(Mathf.Lerp(SPEED_FAST, SPEED_SLOW, t));
		}
	}

	/// <summary>
	/// 车头铺冰：只在陆地行生效（水道行冰车进不去，`can_enter_pool` 已经排掉）
	/// </summary>
	public void _lay_ice()
	{
		BattleMap map = _resolve_map();
		if (map == null)
		{
			return;
		}
		map.lay_ice(_zombie.lane, Mathf.Max(_zombie.Position.X + ICE_AHEAD_X,
			_zombie.stage_has_roof ? ICE_MIN_X_ROOF : ICE_MIN_X));
	}

	/// <summary>
	/// 碾过同行植物：重叠 ≥ 20 就整格碾死（原版 `SquishAllInSquare()` 会连带压掉同格叠种）
	///
	/// 能碾谁由 [method can_drive_over] 判（原版 `CanTargetPlant(ATTACKTYPE_DRIVE_OVER)`）。
	/// </summary>
	public void _crush_plants()
	{
		Node parent = _zombie.GetParent();
		if (parent == null)
		{
			return;
		}
		Rect2 attack_rect = _zombie.get_attack_rect();
		var attack = new Rect2(_zombie.Position + attack_rect.Position, attack_rect.Size);
		foreach (Node child in parent.GetChildren())
		{
			if (child is not Plant plant || plant.lane != _zombie.lane)
			{
				continue;
			}
			if (!can_drive_over(plant))
			{
				continue;
			}
			if (_rect_overlap(attack, plant.get_collision_rect()) < MIN_OVERLAP)
			{
				continue;
			}
			plant.take_damage(DamageKeys.create(SQUISH_DAMAGE, _zombie, 0,
				DamageKeys.TYPE_SQUISH));
		}
	}

	/// <summary>
	/// 原版 `Zombie::CanTargetPlant(ATTACKTYPE_DRIVE_OVER)`：冰车碾不过谁
	///
	///   · 已经没了 / 被压扁的（原版 `NotOnGround()`）跳过；
	///   · 地刺、缠绕水草：地刺是「扎胎」那一套，缠绕水草原版对空车不认；
	///   · **樱桃炸弹 / 火爆辣椒 / 三叶草 / 窝瓜**：碾过去也没用（当场就炸 / 跳走），原版直接 false；
	///   · **末日菇 / 寒冰菇**：只碾**睡着**的（`return thePlant-&gt;mIsAsleep`）—— 醒着的车过去它就炸了。
	/// 只写机制不写数值：这些都是「不碾」的名单，碾到的照旧一发 `SQUISH_DAMAGE`。
	/// </summary>
	public static bool can_drive_over(Plant plant)
	{
		if (plant == null || !plant.is_alive())
		{
			return false;
		}
		if (plant.is_spiky())
		{
			return false;
		}
		if (plant.definition != null && plant.definition.behavior == PlantDef.BEHAVIOR_TANGLE_KELP)
		{
			return false;
		}
		string id = plant.id;
		if (id == ID_CHERRY_BOMB || id == ID_JALAPENO || id == ID_BLOVER || id == ID_SQUASH)
		{
			return false;
		}
		if (id == ID_DOOM_SHROOM || id == ID_ICE_SHROOM)
		{
			return plant.is_asleep();
		}
		return true;
	}

	/// <summary>
	/// 从僵尸的父层（`Lawn`）往上取地图；取不到就每帧重试
	/// </summary>
	/// <summary>
	/// 从僵尸的父层（`Lawn`）往上取地图；取不到就每帧重试（入树顺序不保证）
	/// </summary>
	public BattleMap _resolve_map()
	{
		if (_map != null && GodotObject.IsInstanceValid(_map))
		{
			return _map;
		}
		Node lawn = _zombie.GetParent();
		Node candidate = lawn?.GetParent();
		_map = candidate as BattleMap;
		return _map;
	}

	/// <summary>
	/// 原版 `Board::GetRectOverlap()`：只算横轴交集
	/// </summary>
	public float _rect_overlap(Rect2 a, Rect2 b)
	{
		return Mathf.Min(a.Position.X + a.Size.X, b.Position.X + b.Size.X)
			- Mathf.Max(a.Position.X, b.Position.X);
	}
}
