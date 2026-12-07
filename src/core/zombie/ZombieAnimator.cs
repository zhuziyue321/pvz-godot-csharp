using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 播放一种僵尸由 R2GA 转换出来的动画场景（`ZombieDef.scene_path`）。
///
/// 比植物多一层：僵尸 reanim 把路障 / 铁桶 / 铁网门 / 假发 / 旗手手 / 鸭圈都塞在**同一条
/// 时间轴**上，原版靠 `AssignRenderGroupToPrefix` 按类型显隐；场景里没有 render group，
/// 只能按节点名前缀把不该显示的 `Sprite2D` 每帧按回 `visible = false`
/// （`ZombieDef.hidden_prefixes` / `shown_prefixes`，数据照 `Zombie::SetupReanimLayers()`）。
/// 为了压住 `AnimationPlayer` 写的 `visible` 轨道，实例用**手动推进**
/// （`ReanimAnimator` 内部 `advance()`），因此这里不要在外面再调 `advance()`。
///
/// 用法：
///   var animator := ZombieRegistry.create_animator(ModLoader.registries, &amp;"pvz:cone")
///   add_child(animator)
///   animator.play_walk()
///
/// 移植自 `src/core/zombie/zombie_animator.gd`（`extends ReanimAnimator`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ZombieAnimator : ReanimAnimator
{
	/// <summary>
	/// 不裁的口径（世界 y 到不了这里）
	/// </summary>
	public const float CLIP_OFF = 1.0e9f;

	/// <summary>
	/// 闪白 shader 里那条裁剪线的 uniform 名（见 `ReanimAnimator.HIT_FLASH_SHADER`）
	/// </summary>
	public static readonly StringName CLIP_BOTTOM_PARAM = "clip_bottom";

	/// <summary>
	/// 旗帜僵尸的旗杆（原版 `AttachReanim(&amp;Zombie_flaghand, ...)`，偏移 0,0）
	/// </summary>
	public const string FLAG_POLE_SCENE = "res://assets/reanim/zombies/zombie_flagpole/Zombie_flagpole.tscn";

	public static readonly StringName FLAG_HAND_TRACK = "Zombie_flaghand";

	/// <summary>
	/// 旗杆场景里那条 12 帧的挥舞动画（R2GA 把整条时间轴装进 `AnimLib` 的 `ALL_ANIMS`）
	/// </summary>
	public static readonly StringName FLAG_POLE_ANIMATION = "ALL_ANIMS";

	/// <summary>
	/// 原版 `PlayReanim("Zombie_flag", LOOP, 0, 15.0f)`：旗子按 15fps 挥，数据是 12fps
	/// </summary>
	public const float FLAG_POLE_SPEED = (15.0f / 12.0f);

	/// <summary>
	/// 本实例对应的僵尸定义（`setup()` 成功后才有）
	/// </summary>
	public ZombieDef definition = null;

	/// <summary>
	/// 运行时贴图覆盖（节点名 → 贴图）：头盔 / 护盾破损分档用
	///
	/// 原版 `TakeHelmDamage()` 的 `SetImageOverride()`：动画的 `texture` 轨道每帧都会把
	/// 贴图写回去，所以覆盖必须在 `advance()` 之后、每帧重写一次（`_after_advance()`）。
	/// </summary>
	private GodotDictionary _texture_overrides = new GodotDictionary {  };

	/// <summary>
	/// 挂在 track 上的附件：`{node, track, offset, base}`（旗帜僵尸的旗杆）
	/// </summary>
	private Godot.Collections.Array<GodotDictionary> _attachments = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 本实例的旗杆节点（`install_flag_pole()` 之后才有，重复调用直接忽略）
	/// </summary>
	private Node2D _flag_pole = null;

	/// <summary>
	/// 节点名 → `Sprite2D`（遮罩 / 覆盖 / 附件都按 track 名找）
	/// </summary>
	private GodotDictionary _sprite_cache = new GodotDictionary {  };

	/// <summary>
	/// 受击闪白：一层一个 shader uniform（原版三层各自的 `m*JustGotShotCounter`）
	///
	/// shader 本身与植物共用（`ReanimAnimator.HIT_FLASH_SHADER`，口径见那边的注释）；
	/// 差别只在分组数量：僵尸按身体 / 头盔 / 盾牌各给一份材质，植物整层一份够用。
	/// </summary>
	private Shader _hit_flash_shader = null;

	/// <summary>
	/// 分组（`body` / `helmet` / `shield`）→ 独立 ShaderMaterial，互不串光
	/// </summary>
	private GodotDictionary _flash_materials = new GodotDictionary {  };

	/// <summary>
	/// 节点名 → 分组；默认身体，头盔 / 盾牌 track 单独分出来
	/// </summary>
	private GodotDictionary _sprite_groups = new GodotDictionary {  };

	/// <summary>
	/// 分组 → 当前闪白强度（0~1）/ 回弹像素（0~3）
	/// </summary>
	private GodotDictionary _hit_flash = new GodotDictionary {  };

	private GodotDictionary _hit_recoil = new GodotDictionary {  };

	/// <summary>
	/// 出土裁剪线（世界 y）：像素画到这条线以下就 discard（原版 `DrawReanim()` 的 `g-&gt;SetClipRect`）
	/// </summary>
	private float _clip_bottom = CLIP_OFF;

	/// <summary>
	/// 实例化并挂上动画场景（含部件遮罩）；失败返回 false
	/// </summary>
	public bool setup(ZombieDef def)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:62");
	}

	/// <summary>
	/// 追加默认隐藏的部件前缀并立即生效：掉头 / 掉胳膊这类运行时变化用
	///
	/// 与 `ZombieDef.hidden_prefixes` 的静态遮罩并存；`shown` 仍然优先
	/// （原版 `ReanimShowPrefix(..., RENDER_GROUP_HIDDEN)` 与 `SetupReanimLayers()` 也是两层）。
	/// </summary>
	public void add_hidden_prefixes(Godot.Collections.Array<StringName> prefixes)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:90");
	}

	/// <summary>
	/// 去掉一条隐藏前缀（头盔掉了要把 `Anim_hair` 放出来）
	/// </summary>
	public void remove_hidden_prefix(StringName prefix)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:100");
	}

	/// <summary>
	/// 追加强制显示前缀并立即生效：进泳池挂鸭子救生圈 / 水面波纹
	/// （原版 `ReanimShowPrefix("zombie_duckytube")` 与 `SetupWaterTrack()` 的同一套遮罩）
	/// </summary>
	public void add_shown_prefix(StringName prefix)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:110");
	}

	/// <summary>
	/// 去掉一条强制显示前缀（头盔掉了不能再让 `Anim_cone` 强制显示）
	/// </summary>
	public void remove_shown_prefix(StringName prefix)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:119");
	}

	/// <summary>
	/// 某个 track 现在挂的贴图（原版没有对应接口；覆盖前先存一份，之后好还原）
	/// </summary>
	public Texture2D get_track_texture(StringName node_name)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:128");
	}

	/// <summary>
	/// 运行时替换某个 track 的贴图（原版 `SetImageOverride()`；传 null 清掉覆盖回到动画原图）
	/// </summary>
	public void set_texture_override(StringName node_name, Texture2D texture)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:134");
	}

	/// <summary>
	/// 把节点挂到某个 track 上（旗帜僵尸的旗杆走这条：原版 `AttachReanim`）
	///
	/// 原版 `GetAttachmentOverlayMatrix()` 给的是**相对基准姿势**的矩阵：
	/// `当前姿势 × 基准帧姿势的逆`（基准帧 = 挂上去那一刻的 track 姿势，`mFrameBasePose`/`mFrameStart`）。
	/// 所以挂件自己的贴图坐标是按僵尸原点写死的；这里跟着 track 的「位移 / 旋转变化量」走，
	/// 不是把挂件原点直接放到 track 上 —— 否则旗杆会整体往右下挪一大截、歪得离谱。
	/// 绘制层级跟着 track 走（原版 `mRenderInBack`：旗手和旗一起画在身体后面）。
	/// </summary>
	public void attach_to_track(Node2D node, StringName track, Vector2 offset = default, float scale = 1.0f, bool behind = true)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:151");
	}

	/// <summary>
	/// 整只倒地后旗杆不再画（原版 `mHasObject` 清掉、旗杆随尸体不再显示）
	/// </summary>
	public void set_attachments_visible(bool visible)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:174");
	}

	/// <summary>
	/// 旗帜僵尸：把旗杆场景挂到 `Zombie_flaghand` 上（原版 `AttachReanim`，偏移 0,0）
	///
	/// 旗杆 / 旗子两张 `Sprite2D` 在场景里是**空图、坐标 0**，全靠 `AnimLib` 的 `ALL_ANIMS`
	/// 上贴图 + 摆位置：不播这条动画，整根旗杆是透明的，画面上只剩旗手一只「空握」的悬空手。
	/// 基准姿势取**挂上去这一刻**的手部姿势（原版 `mFrameStart`），所以调用方要先播好动作再挂。
	/// </summary>
	public void install_flag_pole()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:186");
	}

	/// <summary>
	/// 旗杆是不是还挂在手上（被碾 / 掉头前要先看一眼）
	/// </summary>
	public bool has_flag_pole()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:206");
	}

	/// <summary>
	/// 旗杆脱手（原版 `DropFlag()` 的收尾）：把杆从手上摘掉，交给粒子去飞
	///
	/// 原版还会 `ReanimShowPrefix("anim_innerarm", NORMAL)`、藏 `Zombie_flaghand` /
	/// `Zombie_innerarm_screendoor`；本作的遮罩是纯前缀表，这里只摘杆，手臂那层留给
	/// `ZombieDef` 的静态遮罩（反正旗手这时候已经被碾死了）。
	/// </summary>
	public void release_flag_pole()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:215");
	}

	/// <summary>
	/// 把 `ALL_ANIMS` 换成本实例的循环副本（场景里那份 `Animation` 是共享子资源，不能手改）
	/// </summary>
	public void _install_flag_pole_loop(AnimationPlayer player)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:225");
	}

	/// <summary>
	/// 受击闪白强度（0~1）：身体 / 头盔 / 盾牌各自一路，对应原版三层 additive 绘制
	/// </summary>
	public void set_hit_flash(float body, float helmet, float shield)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:244");
	}

	/// <summary>
	/// 僵尸不走基类那一路「整层一份材质」：那会把三层分组材质盖成一份，掉头盔 / 掉盾就分不出来了。
	/// 要闪就 `set_hit_flash()`。
	/// </summary>
	public override void set_flash(float _amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:252");
	}

	/// <summary>
	/// 护甲回弹像素（0~3）：原版把渲染原点右移，这里直接加到 track 的局部 x 上
	/// </summary>
	public void set_hit_recoil(float helmet, float shield)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:257");
	}

	/// <summary>
	/// 出土裁剪（原版 `Zombie::DrawReanim()` 的 `g-&gt;SetClipRect()`）：世界 y 超过这条线的像素不画。
	///
	/// 原版把裁剪矩形折成 `clipHeight = mBodyY + min(mPhaseCounter, 40)`、画高 `191 - clipHeight`，
	/// 换算到节点本地就是「脚底那条线（reanim 113）再上移 0~40 px」；调用方给的是**世界 y**，
	/// 因为屏幕上这条线要落在墓碑格子踩实的位置，不随 `mAltitude` 漂。
	/// 传 `CLIP_OFF` 恢复不裁（爬完 / 中途退出都要调）。
	/// </summary>
	public void set_rise_clip(float world_bottom)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:268");
	}

	public void clear_rise_clip()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:275");
	}

	/// <summary>
	/// 现在是不是在裁（调试 / 回归看这个）
	/// </summary>
	public bool has_rise_clip()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:280");
	}

	/// <summary>
	/// 当前裁剪线（世界 y；`CLIP_OFF` = 不裁）
	/// </summary>
	public float get_rise_clip()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:285");
	}

	/// <summary>
	/// 裁剪线写进每一份分组材质（每只僵尸自己一份，不会串到别人身上）
	/// </summary>
	public void _write_rise_clip()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:290");
	}

	/// <summary>
	/// 当前动画还剩多少秒（撑杆跳按动画时长算跳跃时间）
	/// </summary>
	public float get_current_animation_length()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:296");
	}

	/// <summary>
	/// 播动画后立刻做一次后处理：换动作的第一帧就要有破损贴图 / 挂件位置
	/// </summary>
	public override bool play(StringName anim_name, bool loop = true, float speed = 1.0f, float start_time = 0.0f, float blend_seconds = 0.0f)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:307");
	}

	public bool play_idle()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:315");
	}

	public bool play_walk()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:319");
	}

	public bool play_eat()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:323");
	}

	/// <summary>
	/// 倒地：播完停在末帧（`animation_finished` 会带完整动画名）
	/// </summary>
	public bool play_die()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:328");
	}

	public override StringName _resolve_role(StringName role)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:332");
	}

	#region 内部：每帧后处理

	/// <summary>
	/// 手动推进后的收尾：`AnimationPlayer` 每帧会写回 `texture` / `position` 轨道，
	/// 覆盖贴图与附件位置都得在它之后重写一遍（与部件遮罩同一套口径）
	/// </summary>
	public override void _after_advance()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:341");
	}

	/// <summary>
	/// 摘掉一个挂件（黄油到期 / 旗手收场时用；节点留给调用方销毁）
	/// </summary>
	public void detach_from_track(Node2D node)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:350");
	}

	/// <summary>
	/// 把覆盖贴图按回对应 track 的 `Sprite2D`
	/// </summary>
	public void _apply_texture_overrides()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:359");
	}

	/// <summary>
	/// 让挂件跟着 track 走：`当前姿势 × 基准姿势的逆`（原版 `GetAttachmentOverlayMatrix()`）
	/// </summary>
	public void _sync_attachments()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:367");
	}

	/// <summary>
	/// 给三层各建一份 ShaderMaterial：头盔 / 盾牌按 `ZombieParticles.TRACKS` 取 track，
	/// 其余 track 都算身体（原版 render group 的三层 additive 在这里合成一次绘制）
	/// </summary>
	public void _setup_hit_flash()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:391");
	}

	public ShaderMaterial _flash_material(StringName group)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:412");
	}

	public void _set_group_flash(StringName group, float amount)
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:424");
	}

	/// <summary>
	/// 每次 advance 之后把回弹量加到 track 局部 x 上（原版是加在渲染原点上）
	///
	/// 只在动画还在推进时加：轨道停住（倒地末帧、尸体停留）后位置不再被每帧重写，
	/// 再往上加就会一路漂出去。
	/// </summary>
	public void _apply_hit_recoil()
	{
		throw new NotImplementedException("TODO 移植 src/core/zombie/zombie_animator.gd:436");
	}

	#endregion
}
