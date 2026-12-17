using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 通用 reanim 动画场景播放器：R2GA 把 `.reanim` 转成「场景 + 每个动作一份 `.tres`」后，
/// 这里负责实例化、按动画名播放、镜像、以及可选的部件可见性遮罩。
///
/// 生成物结构（R2GA `-om auto`）：根 `Node2D` 下每个 reanim track 一个 `Sprite2D`
/// （节点名 = track 名，如 `Zombie_body` / `Anim_cone`），每个动作一个 `AnimationPlayer`
/// （节点 `Anim_&lt;Reanim&gt;_&lt;动作&gt;`，默认库里一条同名动画），另有 `AnimLib` 装 `ALL_ANIMS`。
/// 所以播放**不关心是哪个播放器**：按动画名在所有 `AnimationPlayer` 里找，找到就播、其余停掉。
///
/// 两个子类：
///   · `PlantAnimator`：角色名走 `PlantDef` 的别名表；
///   · `ZombieAnimator`：角色名走 `ZombieDef` 的别名表，并开「手动推进 + 部件遮罩」——
///     僵尸 reanim 里路障 / 铁桶 / 铁网门 / 鸭圈等部件是**同一条时间轴上的不同 track**，
///     原版靠 `AssignRenderGroupToPrefix` 按僵尸类型显隐；转成场景后没有 render group，
///     只能每帧把不该显示的 `Sprite2D` 再按回 `visible = false`。为了压得住
///     `AnimationPlayer` 写的 `visible` 轨道，这类实例用**手动推进**（`advance()`）：
///     先让播放器写完，再覆盖遮罩。
///
/// 移植自 `src/core/reanim/reanim_animator.gd`（`extends Node2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ReanimAnimator : Node2D
{
	/// <summary>
	/// 一次性动画播完（`loop = false` 时才有）；参数是完整动画名
	/// </summary>
	[Signal]
	public delegate void animation_finishedEventHandler(StringName anim_name);

	/// <summary>
	/// 原版 reanim 的「地面轨迹」轨道：`GetTrackVelocity("_ground")` 读它，
	/// 场景里对应一个同名的空 `Sprite2D`（R2GA 按 track 名建节点）
	/// </summary>
	public static readonly NodePath GROUND_TRACK_PATH = new NodePath("_ground:position");

	/// <summary>
	/// 上面那条轨道在场景里的节点名
	/// </summary>
	public const string GROUND_NODE_NAME = "_ground";

	/// <summary>
	/// 闪白 shader：单遍里做原版「正常画一遍 + additive 再画一遍」的合成
	///
	/// 原版把 additive 那一遍的顶点色写成 `Color(grayness, grayness, grayness, 255)`，
	/// 混合口径 `SRCALPHA/ONE`（`D3DInterface::SetupDrawMode()`），最终像素是
	/// `c + tex.rgb * (grayness / 255) * alpha` —— 加的是**被原图调制的白**，暗部加得少，
	/// 于是整体提亮泛白但保留明暗层次。这里在单遍里直接做同样的加法，
	/// 不要退化成「加一个常数白」（那会把暗部也顶到纯白，变成白色剪影）。
	/// </summary>
	public const string HIT_FLASH_SHADER = @"
shader_type canvas_item;
uniform float hit_flash : hint_range(0.0, 1.0) = 0.0;
// 世界 y 裁剪线：像素世界 y 超过它就丢弃。默认 1e9 = 不裁。
// 原版僵尸出土时靠 `Zombie::DrawReanim()` 的 `g->SetClipRect()` 把地面以下那半截藏掉，
// canvas_item 没有节点级裁剪矩形，折成 vertex 里算一次世界坐标、fragment 里 discard。
// 只有出土的僵尸会把它压到脚底那条线（`ZombieAnimator.set_rise_clip()`），其余实例不碰。
uniform float clip_bottom = 1e9;
varying vec2 world_pos;
void vertex()
{
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 0.0, 1.0)).xy;
}
void fragment() {
	if (world_pos.y > clip_bottom) {
		discard;
	}
	vec4 tex = texture(TEXTURE, UV);
	COLOR.rgb = min(COLOR.rgb + tex.rgb * hit_flash * COLOR.a, vec3(1.0));
}
";

	/// <summary>
	/// 上面 shader 的 uniform 名
	/// </summary>
	public static readonly StringName FLASH_PARAM = "hit_flash";

	/// <summary>
	/// 纸板剪影 shader（我是僵尸的植物盘）：原版 `Challenge::IZombieDrawPlant()`
	/// （`Lawn/Challenge.cpp` 5307 起）把同一株按
	/// `(+4,+4)` 深棕 / `(+2,+2)` 中棕 / `(-2,-2)` 中棕 / 原位亮米 画四遍。
	///
	/// 原版是 `SetColorizeImages(true)` + `SetColor(...)`：**只保留 alpha**、整块换成固定色，
	/// 所以不能拿 `Modulate` 乘色代替（那只是把原图染暗，明暗和花纹还在）。这里在单遍里
	/// 按同样的先后做四次采样 + over 合成，得到硬纸板剪出来的效果。
	///
	/// `hit_flash` 与白闪共用：纸板植物被啃时只把底色往白推，不会把材质换回原图。
	/// </summary>
	public const string CARDBOARD_SHADER = @"
shader_type canvas_item;
// 原版 `SetColor(Color(122, 86, 58))` 等三档，色调写死（122/86/58 → 0.478/0.337/0.227）
uniform vec4 shade_color : source_color = vec4(0.478431, 0.337255, 0.227451, 1.0);
uniform vec4 mid_color : source_color = vec4(0.670588, 0.529412, 0.419608, 1.0);
uniform vec4 fill_color : source_color = vec4(1.0, 0.788235, 0.627451, 1.0);
uniform vec2 shade_offset = vec2(4.0, 4.0);
uniform vec2 mid_offset = vec2(2.0, 2.0);
uniform float hit_flash : hint_range(0.0, 1.0) = 0.0;

// 直线 alpha 的 src-over-dst
vec4 over(vec4 dst, vec3 rgb, float src_a)
{
	float a = src_a + dst.a * (1.0 - src_a);
	vec3 premul = rgb * src_a + dst.rgb * dst.a * (1.0 - src_a);
	return vec4(a > 0.0001 ? premul / a : vec3(0.0), a);
}

void fragment()
{
	vec2 px = TEXTURE_PIXEL_SIZE;
	vec4 c = vec4(0.0);
	// 纹理外的采样按透明算，免得边缘被 clamp 拉出长条
	vec2 uv_s = UV + shade_offset * px;
	vec2 uv_p = UV + mid_offset * px;
	vec2 uv_n = UV - mid_offset * px;
	vec4 s = vec4(0.0);
	if (uv_s.x >= 0.0 && uv_s.x <= 1.0 && uv_s.y >= 0.0 && uv_s.y <= 1.0) {
		s = texture(TEXTURE, uv_s);
	}
	c = over(c, shade_color.rgb, s.a);
	if (uv_p.x >= 0.0 && uv_p.x <= 1.0 && uv_p.y >= 0.0 && uv_p.y <= 1.0) {
		s = texture(TEXTURE, uv_p);
	} else {
		s = vec4(0.0);
	}
	c = over(c, mid_color.rgb, s.a);
	if (uv_n.x >= 0.0 && uv_n.x <= 1.0 && uv_n.y >= 0.0 && uv_n.y <= 1.0) {
		s = texture(TEXTURE, uv_n);
	} else {
		s = vec4(0.0);
	}
	c = over(c, mid_color.rgb, s.a);
	c = over(c, fill_color.rgb, texture(TEXTURE, UV).a);
	COLOR.rgb = mix(c.rgb, vec3(1.0), hit_flash);
	COLOR.a = c.a * COLOR.a;
}
";

	/// <summary>
	/// 整株绘制倍率的缩放锚点（reanim 坐标 = 格子左上起算；取格子底边中点）
	///
	/// 原版没有绘制倍率这一档（`Plant::Draw()` 1:1 画 reanim），倍率只给「原版贴图搬过来
	/// 明显偏大」的个别植物用（`PlantDef.draw_scale`，参照 `../Dream` 的 `BodyCorrect` 手工缩放）。
	/// 锚点定在底边中点是为了**底边不动、只往里收**：缩放后落位 / 影子 / 碰撞框都不用重调。
	/// </summary>
	public static readonly Vector2 DRAW_SCALE_PIVOT = new Vector2(40.0f, 80.0f);

	/// <summary>
	/// 这份 reanim 的「基准帧率」：绝大多数资源 R2GA 是按 `.reanim` 的 `<fps>12</fps>` 烘的，
	/// 只作 [method get_native_frame_rate] 查不到时的兜底（冰车这类 30 fps 的资源必须读资源本身）
	/// </summary>
	public const float REANIM_NATIVE_FPS = 12.0f;

	/// <summary>
	/// 动画名 → [method get_native_frame_rate] 的结果（算一次就够，资源是共享的）
	/// </summary>
	private readonly System.Collections.Generic.Dictionary<StringName, float> _native_rate_cache = new System.Collections.Generic.Dictionary<StringName, float>();

	/// <summary>
	/// 生成场景的根（挂在本节点下，名字统一叫 `Body`）
	/// </summary>
	private Node2D _body = null;

	/// <summary>
	/// 新版 MultiMesh 视图后端（`null` = 旧 `Sprite2D` + `AnimationPlayer` 后端）
	/// </summary>
	private ReanimView _view = null;

	/// <summary>视图后端 `_ground` 轨道下标（-2 = 还没查；每帧走路都要读，不能反复按名查字典）</summary>
	private int _ground_track_index = -2;

	/// <summary>
	/// 强制本实例走旧后端（少数直接操作 `get_sprite()` 返回节点的老逻辑用）
	/// </summary>
	public bool force_legacy_backend = false;

	private static int _legacy_flag = -1;

	/// <summary>命令行 `--legacy-reanim`：整场退回旧的 Sprite2D + AnimationPlayer 后端</summary>
	public static bool legacy_reanim_enabled()
	{
		if (_legacy_flag < 0)
		{
			bool found = false;
			foreach (string arg in OS.GetCmdlineArgs())
			{
				if (arg == "--legacy-reanim")
				{
					found = true;
					break;
				}
			}
			if (!found)
			{
				foreach (string arg in OS.GetCmdlineUserArgs())
				{
					if (arg == "--legacy-reanim")
					{
						found = true;
						break;
					}
				}
			}
			_legacy_flag = found ? 1 : 0;
		}
		return _legacy_flag == 1;
	}

	public bool is_view_backend()
	{
		return _view != null;
	}

	/// <summary>新版视图后端（旧后端为 null；子类适配分组 / 裁剪等专用接口时用）</summary>
	public ReanimView get_reanim_view()
	{
		return _view;
	}

	/// <summary>
	/// 本实例的缩放锚点（默认格子底边中点；僵尸动画器改成 reanim 的 `(30,120)`，见 `set_draw_pivot()`）
	/// </summary>
	private Vector2 _draw_pivot = DRAW_SCALE_PIVOT;

	/// <summary>
	/// 场景里全部 `AnimationPlayer`（含 `AnimLib`）
	/// </summary>
	private Godot.Collections.Array<AnimationPlayer> _players = new Godot.Collections.Array<AnimationPlayer> {  };

	/// <summary>
	/// 场景里全部 `Sprite2D`（遮罩用；名字 = reanim track 名）
	/// </summary>
	private Godot.Collections.Array<Sprite2D> _sprites = new Godot.Collections.Array<Sprite2D> {  };

	/// <summary>
	/// `_players` / `_sprites` 的托管镜像：帧循环里按下标取用，避免每次过 interop 的 `Godot.Collections.Array`
	/// （顺序与两份 Godot 数组完全一致，`_mask_target` 的下标也按这个来）
	/// </summary>
	private AnimationPlayer[] _player_refs = System.Array.Empty<AnimationPlayer>();
	private Sprite2D[] _sprite_refs = System.Array.Empty<Sprite2D>();

	/// <summary>
	/// `_ground` 轨道那个节点（有就走路时读它，见 `get_ground_offset_x()`）
	/// </summary>
	private Sprite2D _ground_sprite = null;

	/// <summary>
	/// 当前正在播的完整动画名；没在播是空
	/// </summary>
	private StringName _current_name = "";

	/// <summary>
	/// 本实例有没有被动画写过姿势（混合起点要不要抓，看它而不是 `_current_name`）
	///
	/// 一次性动画播完时 `_on_player_animation_finished()` 会把 `_current_name` 清空，
	/// 但画面还停在末帧（原版 `PLAY_ONCE_AND_HOLD`）。「播完 → 切待机」这一拍原版照样混 20 tick，
	/// 用 `_current_name` 判会把这档混合吞掉（戴夫的锅落定那一下就会跳）。
	/// </summary>
	private bool _posed = false;

	/// <summary>
	/// 是否手动推进（遮罩用）
	/// </summary>
	private bool _manual_advance = false;

	/// <summary>
	/// 是否被定格（`set_frozen()`；被啃的植物停摆用）
	/// </summary>
	private bool _frozen = false;

	/// <summary>
	/// 最近一次设定的播放倍率：解冻时按它恢复（原版改的是 `mAnimRate`，不是「回到 1.0」）
	/// </summary>
	private float _speed = 1.0f;

	/// <summary>
	/// 换动作时的姿势混合：总时长 / 剩余（秒），对应原版 `Reanimator::PlayReanim` 的 `theBlendTime`
	/// </summary>
	private float _blend_total = 0.0f;

	private float _blend_left = 0.0f;

	/// <summary>
	/// 混合起点：`Sprite2D` → `{position, rotation, scale, skew, self_modulate}`
	/// </summary>
	private GodotDictionary _blend_pose = null;

	/// <summary>旧后端混合起点（延迟建：视图后端不用，别每只实体建一份 native 字典）</summary>
	private GodotDictionary BlendPose => _blend_pose ??= new GodotDictionary {  };

	/// <summary>
	/// 默认隐藏 / 强制显示的节点名前缀
	/// </summary>
	private string[] _hidden_prefixes = new string[] {  };

	private string[] _shown_prefixes = new string[] {  };

	/// <summary>
	/// 「这几段前缀的部件永远不画」：原版 `AssignRenderGroupToPrefix(..., RENDER_GROUP_HIDDEN)` 的等价物
	///
	/// R2GA 烘焙不带 render group，同一条动画里两条互斥的轨道（玉米投手的
	/// `Cornpult_kernal` / `Cornpult_butter`）会被一起画出来；原版靠 render group 二选一，
	/// 这里运行期把不要的那条按下去。与 `_hidden_prefixes` 的区别：那套是类型遮罩
	/// （只按点名的部件，没点名的交给动画的 `visible` 轨道，见 `_mask_target`），
	/// 这套可以在任意一段动画里临时把点名的部件按死，不管动画怎么说。
	/// </summary>
	private string[] _hidden_part_prefixes = System.Array.Empty<string>();

	/// <summary>
	/// `_hidden_part_prefixes` 命中的精灵下标（`set_hidden_part_prefixes()` / 精灵表变动时重算）
	/// </summary>
	private int[] _hidden_part_indices = System.Array.Empty<int>();

	private int _hidden_part_sprite_count = -1;

	/// <summary>
	/// 「这几条动画里亮过的部件都要亮」的并集（节点名 → true）
	///
	/// 用途：植物是身体 + 头两个 reanim 叠着播的，R2GA 把 `shooting` 单独导成了一条只亮头的动画，
	/// 只播它就会把身体藏掉。战斗动作（射击 / 咬 / 吞）用「动作 + 待机」的可见并集来兜住身体，
	/// 见 `Plant.play_shoot()`。
	/// </summary>
	private GodotDictionary _force_visible = null;

	/// <summary>可见并集（延迟建：每只实体都建一份 native 字典，绝大多数从没写过并集）</summary>
	private GodotDictionary ForceVisible => _force_visible ??= new GodotDictionary {  };

	/// <summary>
	/// 部件遮罩的缓存：`_sprites` 对应的节点名（`Name` 是 `StringName`，每帧 `ToString()` 会一直分配）
	/// 视图后端没有 Sprite2D，这列只在旧后端 `_collect_nodes()` 时才分配
	/// </summary>
	private System.Collections.Generic.List<string> _sprite_names = null;

	/// <summary>
	/// 遮罩算出来的目标可见性：`1` 强制显示、`-1` 强制隐藏、`0` 不碰（听动画的 `visible` 轨道）。
	///
	/// 三态是必须的：原版 render group 只负责**按类型**按下头盔 / 盾牌这类部件，
	/// 其余部件本来就该由 reanim 每帧的空白帧（`&lt;f&gt;-1&lt;/f&gt;` → R2GA 导成 `visible = false`）
	/// 决定。遮罩若把「没点名」的部件一并写成可见，就会盖掉动画自己的隐藏帧 ——
	/// 潜水僵尸水族馆里那张多出来的通气管 / 咬嘴贴图就是这么冒出来的
	/// （`aquarium_swim` 里这两条轨道是 `visible = false`，位置还留着别的片段的坐标）。
	/// </summary>
	private sbyte[] _mask_target = System.Array.Empty<sbyte>();

	private bool _mask_dirty = true;

	/// <summary>
	/// 当前这一段动画里有没有 `visible` 轨道：有才会被 `AnimationPlayer` 写回 `Visible`，
	/// 没有的话每帧压一遍遮罩纯属白写（见 `_apply_mask()` 的说明）
	/// </summary>
	private bool _anim_writes_visible = true;

	/// <summary>
	/// `Animation` → 有没有 `visible` 轨道（见 `_animation_writes_visible()`）
	/// </summary>
	private System.Collections.Generic.Dictionary<Animation, bool> _visible_track_cache = null;

	/// <summary>
	/// 日志前缀（"PlantAnimator" / "ZombieAnimator"）
	/// </summary>
	private string _log_name = "ReanimAnimator";

	/// <summary>
	/// 白闪强度（0~1，原版 additive 那一遍的亮度）；材质第一次要用时才建
	/// </summary>
	private float _flash = 0.0f;

	/// <summary>
	/// 整层共用的闪白材质（植物 / 子弹一路够用；僵尸按身体 / 头盔 / 盾分三路，见子类）
	/// </summary>
	private ShaderMaterial _flash_layer_material = null;

	/// <summary>
	/// 纸板剪影材质（我是僵尸）：第一次转成纸板时才建，整层共用一份
	/// </summary>
	private ShaderMaterial _paper_material = null;

	/// <summary>
	/// 当前是否处在纸板剪影状态（影响 `set_flash()` 往哪份材质写参数）
	/// </summary>
	private bool _paper_on = false;

	/// <summary>
	/// 纸板 shader 本体（全进程共用一份，别给每株植物各编一遍）
	/// </summary>
	private static Shader _paper_shader = null;

	/// <summary>
	/// 整株绘制倍率（1.0 = 按 reanim 原尺寸，见 `DRAW_SCALE_PIVOT`）
	/// </summary>
	private float _draw_scale = 1.0f;

	/// <summary>
	/// 场景根自己的位置（R2GA 场景一般是 0；缩放的位移补偿要叠在它上面，不能覆盖）
	/// </summary>
	private Vector2 _body_base_position = Vector2.Zero;

	/// <summary>
	/// 当前是否镜像（`set_facing_left()`；缩放与镜像都写在场景根 `scale.x` 上，必须一起算）
	/// </summary>
	private bool _face_left = false;

	/// <summary>
	/// 镜像时整体要不要额外平移（像素）：0 = 就地镜像
	///
	/// 原版僵尸镜像走 `Zombie::AnimateZombie()` 的 `anOffsetX += 90 * mScaleZombie`，因为
	/// `Zombie::GetZombieRect()` 的镜像公式 `mWidth - x - w`（`mWidth = 120`）把镜像轴当作
	/// 身体中点 x = 60，而 reanim 原点在身体左沿 —— 只就地翻 `scale.x` 会把画面挪到
	/// `[-120, 0]`，和碰撞框错开 90。僵尸动画器设成 90 复刻原版；植物没有这套口径，保持 0。
	/// </summary>
	public float mirror_shift_x = 0.0f;

	/// <summary>
	/// 循环口径的本地副本缓存：`{源 Animation: {LOOP_LINEAR / LOOP_NONE: Animation}}`
	///
	/// 为什么不能直接写 `Animation.loop_mode`：R2GA 生成的动画被**同一场景的所有实例共享**
	/// （`AssetRegistry` 缓存 `PackedScene`，`.tres` 也是缓存加载）。卡面 / 落点幽灵走
	/// `play_static()`（`loop = false`）时会把共享资源改成不循环 —— 场上正在循环的向日葵
	/// 转到末尾就停住（`AnimationPlayer` 到段尾才读这个值）。
	///
	/// 这里按「源资源 + 想要的口径」留一份副本：同一口径全场共用一份（每个动作最多两份），
	/// 播放前把它换进**本实例独占的库**，共享资源一个字节都不写。进程级缓存，不随场景切换清空。
	/// </summary>
	private static GodotDictionary _loop_variants = new GodotDictionary {  };

	/// <summary>
	/// 副本 → 原始资源：`_loop_variant()` 先把传进来的副本归一回源，避免来回切换时反复复制
	/// </summary>
	private static GodotDictionary _loop_origins = new GodotDictionary {  };

	/// <summary>
	/// 闪白用的 shader：全场编一份就够（同一份源码建多个 `Shader` 会各编一遍）
	/// </summary>
	private static Shader _flash_shader = null;

	/// <summary>
	/// 实例化并挂上动画场景；失败返回 false（已打日志，调用方不必判空后再打）
	/// </summary>
	public bool _setup_scene(string scene_path, string label, bool manual_advance = false)
	{
		_log_name = label;
		if (_body != null)
		{
			Log.Warn($"{_log_name}：已经绑定过场景（{scene_path}），本次 setup 被忽略");
			return true;
		}
		if (scene_path == "")
		{
			Log.Error($"{_log_name}：动画场景路径为空");
			return false;
		}
		if (!force_legacy_backend && !legacy_reanim_enabled())
		{
			string baked_path = ReanimView.find_baked_path(scene_path);
			if (baked_path != "")
			{
				var view = new ReanimView { Name = "Body" };
				AddChild(view);
				if (view.setup_baked(baked_path, label))
				{
					_view = view;
					_body = view;
					_body_base_position = _body.Position;
					_manual_advance = manual_advance;
					_apply_body_transform();
					view.set_frozen(_frozen);
					view.set_play_rate(_speed);
					view.set_flash(_flash);
					if (_paper_on)
					{
						view.set_paper_filter(true);
					}
					view.AnimationFinished += _on_view_animation_finished;
					return true;
				}
				view.QueueFree();
			}
		}
		Node instance = AssetRegistry.instantiate(scene_path);
		if (instance == null)
		{
			Log.Error($"{_log_name}：动画场景实例化失败（{scene_path}）");
			return false;
		}
		_body = instance as Node2D;
		if (_body == null)
		{
			Log.Error($"{_log_name}：动画场景根不是 Node2D（{scene_path}）");
			instance.Free();
			return false;
		}
		_body.Name = "Body";
		AddChild(_body);
		_body_base_position = _body.Position;
		_apply_body_transform();
		_manual_advance = manual_advance;
		_collect_nodes(_body);
		_rebuild_node_refs();
		if (_players.Count == 0)
		{
			Log.Error($"{_log_name}：动画场景里没有 AnimationPlayer（{scene_path}）");
			return false;
		}
		foreach (AnimationPlayer player in _players)
		{
			/* 库先共用场景里那份；真要改循环口径时才换成实例独占的（见 `_own_library()`） */
			player.AnimationFinished += _on_player_animation_finished;
			if (_manual_advance)
			{
				player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
			}
		}
		return true;
	}

	/// <summary>
	/// `_setup_scene()` 的公开入口：给不 subclass 本类的调用方（如 `Bullet`）用
	/// </summary>
	public bool setup_scene(string scene_path, string label, bool manual_advance = false)
	{
		return _setup_scene(scene_path, label, manual_advance);
	}

	/// <summary>
	/// 按前缀设置部件可见性：先看 `shown`（强制显示），再看 `hidden`（隐藏），都不命中则显示。
	///
	/// 对应原版 `Zombie::SetupReanimLayers()` 的 `AssignRenderGroupToPrefix`。
	///
	/// **必须 `duplicate()`**：`PackedStringArray` 是**按引用传递**的值类型容器，
	/// 传入的往往是注册表里 `ZombieDef.hidden_prefixes` 那一份（全类型共享）。
	/// 直接赋值会让 `add_hidden_prefixes()`（掉头 / 掉胳膊）的 `append` 写回
	/// 共享数组 —— 结果是「一只僵尸掉头，全场同类僵尸的头一起消失」，
	/// 而且污染会一直留在 `ZombieDef` 上，之后新出场的同类僵尸出生就没头。
	/// </summary>
	public void set_visibility_mask(string[] hidden, string[] shown)
	{
		/* **必须复制**：传入的往往是注册表里 `ZombieDef.hidden_prefixes` 那一份（全类型共享），
		   直接赋值会让 `add_hidden_prefixes()`（掉头 / 掉胳膊）写回共享数组 ——
		   结果是一只僵尸掉头、全场同类僵尸的头一起消失。 */
		_hidden_prefixes = (string[])hidden.Clone();
		_shown_prefixes = (string[])shown.Clone();
		_mask_dirty = true;
		if (_view != null)
		{
			_view_update_mask();
			return;
		}
		_apply_mask();
	}

	/// <summary>
	/// 设置「永远不画」的部件前缀（传空 = 取消），对应原版 `AssignRenderGroupToPrefix(..., RENDER_GROUP_HIDDEN)`
	///
	/// 只压点名的部件，别的部件仍由动画的 `visible` 轨道决定 —— 玉米投手的两条互斥轨道
	/// （`Cornpult_kernal` / `Cornpult_butter`）靠它二选一，见 `PlantShooterComponent`。
	/// 必须在手动推进模式（`_setup_scene(..., manual_advance = true)`）下用：每帧推进完要重新压一遍。
	/// </summary>
	public void set_hidden_part_prefixes(string[] prefixes)
	{
		_hidden_part_prefixes = prefixes == null || prefixes.Length == 0
				? System.Array.Empty<string>()
				: (string[])prefixes.Clone();
		_hidden_part_sprite_count = -1;
		if (_view != null)
		{
			_view_update_mask();
			return;
		}
		_apply_hidden_parts();
	}

	/// <summary>
	/// 隐藏前缀命中的部件（每帧在动画 / 遮罩之后压一遍；`AnimationPlayer` 会把 `visible` 写回来）
	/// </summary>
	public void _apply_hidden_parts()
	{
		if (_view != null)
		{
			return;
		}
		if (_hidden_part_prefixes.Length == 0)
		{
			return;
		}
		if (_hidden_part_sprite_count != _sprites.Count)
		{
			_rebuild_hidden_part_indices();
		}
		foreach (int index in _hidden_part_indices)
		{
			if (index < _sprites.Count && _sprites[index].Visible)
			{
				_sprites[index].Visible = false;
			}
		}
	}

	/// <summary>
	/// 按 `_hidden_part_prefixes` 重算精灵下标（只在前缀 / 精灵表变动时调，别放进帧循环）
	/// </summary>
	private void _rebuild_hidden_part_indices()
	{
		var found = new System.Collections.Generic.List<int>();
		for (int index = 0; index < _sprites.Count; index++)
		{
			string node_name = _sprite_names != null && index < _sprite_names.Count ? _sprite_names[index] : _sprites[index].Name.ToString();
			foreach (string prefix in _hidden_part_prefixes)
			{
				if (node_name.StartsWith(prefix))
				{
					found.Add(index);
					break;
				}
			}
		}
		_hidden_part_indices = found.ToArray();
		_hidden_part_sprite_count = _sprites.Count;
	}

	/// <summary>
	/// 设置「可见并集」：这些动画里任意一条亮过的部件都强制显示，其余一律隐藏（传空 = 取消）
	///
	/// 必须在手动推进模式（`_setup_scene(..., manual_advance = true)`）下用：`AnimationPlayer` 每帧
	/// 都会把 `visible` 轨道写回来，只有推进之后再覆盖才压得住（与僵尸部件遮罩同一套机制）。
	///
	/// [param all_keys] 见 `_collect_visible()`：默认只认第 0 帧（战斗动作），眨眼这类叠层要传 true。
	/// </summary>
	public void set_visible_union(Godot.Collections.Array<StringName> anim_names, bool all_keys = false)
	{
		_force_visible?.Clear();
		if (_view != null)
		{
			var names = new System.Collections.Generic.HashSet<string>();
			foreach (StringName anim_name in anim_names)
			{
				_view.collect_visible_tracks(anim_name.ToString(), all_keys, names);
			}
			foreach (string name in names)
			{
				ForceVisible[name] = true;
			}
			_view_update_mask();
			return;
		}
		foreach (StringName anim_name in anim_names)
		{
			_collect_visible(anim_name, all_keys);
		}
		_mask_dirty = true;
		_apply_mask();
	}

	/// <summary>
	/// 取消可见并集（回普通「谁在播谁说了算」）
	/// </summary>
	public void clear_visible_union()
	{
		if (_force_visible == null || _force_visible.Count == 0)
		{
			return;
		}
		_force_visible.Clear();
		if (_view != null)
		{
			_view_update_mask();
			return;
		}
		_mask_dirty = true;
		_apply_mask();
	}

	/// <summary>把当前前缀遮罩 / 可见并集折算成 ReanimView 的逐轨道可见性策略</summary>
	private void _view_update_mask()
	{
		if (_view == null)
		{
			return;
		}
		bool union_only = _force_visible != null && _force_visible.Count > 0;
		for (int track = 0; track < _view.track_count(); track++)
		{
			string name = _view.get_track_name(track);
			bool hidden_part = false;
			foreach (string prefix in _hidden_part_prefixes)
			{
				if (name.StartsWith(prefix))
				{
					hidden_part = true;
					break;
				}
			}
			int policy;
			if (hidden_part)
			{
				policy = 0;
			}
			else if (union_only)
			{
				policy = (_force_visible != null && _force_visible.ContainsKey(name)) || _is_forced_shown(name) ? 1 : 0;
			}
			else if (_is_forced_shown(name))
			{
				policy = 1;
			}
			else if (_is_hidden_by_mask(name))
			{
				policy = 0;
			}
			else
			{
				policy = -1;
			}
			_view.set_track_visibility_policy(track, policy);
		}
		_mask_dirty = false;
	}

	/// <summary>
	/// 按完整动画名播放（`loop = false` 时播完停在末帧）
	///
	/// `speed` 是原版 `mAnimRate / FPS` 的比例：1.0 = reanim 原始帧率。
	/// `start_time` 是起始相位（秒，超出长度时按循环取余）：原版预览僵尸
	/// 会把 `mAnimTime` 随机丢到 0~0.99 秒，见 `ZombiePreview`。
	/// `blend_seconds` &gt; 0 时把**切换前那一帧的姿势**混到新动画上（原版 `theBlendTime`）：
	/// 原版僵尸倒地要混 20 帧，硬切会让手 / 脚 / 头一帧内平移十几像素。
	/// </summary>
	public virtual bool play(StringName anim_name, bool loop = true, float speed = 1.0f, float start_time = 0.0f, float blend_seconds = 0.0f)
	{
		if (anim_name == "")
		{
			return false;
		}
		if (_view != null)
		{
			bool ok = _view.play(anim_name.ToString(), loop, speed, start_time, blend_seconds);
			if (ok)
			{
				_current_name = anim_name;
				_posed = true;
				_speed = speed;
			}
			return ok;
		}
		if (_players.Count == 0)
		{
			Log.Warn($"{_log_name}：还没 setup，播放 {anim_name} 被忽略");
			return false;
		}
		foreach (AnimationPlayer player in _players)
		{
			if (!player.HasAnimation(anim_name))
			{
				continue;
			}
			/* 混合起点只能取「切换前的画面」，必须在停掉旧动画之前抓 */
			_begin_blend(blend_seconds);
			_stop_all();
			Animation animation = player.GetAnimation(anim_name);
			bool writes_visible = _animation_writes_visible(animation);
			if (animation != null)
			{
				/* 循环口径按实例换副本，不写共享资源（否则卡面一播静态就把全场待机停住） */
				_apply_loop_variant(player, anim_name, animation, loop);
			}
			/* 定格期间换动作也保持静止（原版 `mAnimRate = 0` 是挂在 reanim 上的，换层也不解除）
			   负倍率 = 原版 `mAnimRate < 0`（潜水僵尸从啃食姿势沉回水里）：从末帧倒放 */
			player.Play(anim_name, -1.0f, _frozen ? 0.0f : speed, speed < 0.0f);
			_current_name = anim_name;
			_posed = true;
			_speed = speed;
			/* 记下这一段动画会不会写 `Visible`：没有 visible 轨道就不用每帧压遮罩 */
			_anim_writes_visible = writes_visible;
			if (start_time > 0.0f && animation != null && animation.Length > 0.0)
			{
				player.Seek(Mathf.PosMod(start_time, (float)animation.Length), true);
			}
			if (_manual_advance)
			{
				player.Advance(0.0f);
				_apply_mask();
				_apply_hidden_parts();
				/* 混合第一帧停在起点的姿势上，别让首帧先闪一下新动画的第 0 帧 */
				_apply_blend(0.0f);
			}
			return true;
		}
		Log.Warn($"{_log_name}：场景里没有动画 {anim_name}");
		return false;
	}

	/// <summary>
	/// 定格（原版被啃时 `mAnimRate = 0`）：只压播放器倍率，动画进度与数据都不动，
	/// 恢复后从原处接着播。分层实例的每个 `AnimationPlayer` 一起停。
	/// </summary>
	public virtual void set_frozen(bool frozen)
	{
		if (_frozen == frozen)
		{
			return;
		}
		_frozen = frozen;
		if (_view != null)
		{
			_view.set_frozen(frozen);
			return;
		}
		foreach (AnimationPlayer player in _players)
		{
			player.SpeedScale = frozen ? 0.0f : _speed;
		}
	}

	/// <summary>
	/// `set_frozen()` 的 PascalCase 别名：C2 波次的 `Zombie.cs` 按 C# 命名习惯调这个名字
	/// （冻结签名只冻结了本类的 snake_case 入口，这里加一层同义转发，不改任何既有签名）
	/// </summary>
	public void SetFrozen(bool frozen)
	{
		set_frozen(frozen);
	}

	/// <summary>
	/// 只改播放倍率、**不动播放进度**（原版 `Zombie::ApplyAnimRate()`）
	///
	/// 原版换的是 `mAnimRate`，`mAnimTime` 原地继续 —— 走路循环走到一半被冰冻，帧率当场砍半、
	/// 姿势不跳。所以「倍率变了」不许走 `play()`：`play()` 会把动画拉回第 0 帧，
	/// 表现就是「减速那一下动画重新起步」。
	/// </summary>
	public void set_play_rate(float rate)
	{
		/* 不夹掉负号：原版 `mAnimRate < 0` 是「倒放」（潜水僵尸 DOWN_FROM_EAT） */
		_speed = rate;
		if (_view != null)
		{
			_view.set_play_rate(rate);
			return;
		}
		/* 定格期间只记下新倍率，**不**把它写进播放器：原版 `mAnimRate` 与「冻住」是两件事，
		   冰封 / 被啃 / 黄油定身时算速度（`refresh_speed()` → 这里）不能顺手解冻，
		   否则地面轨道又走起来，僵尸会带着冰块往前飘。等 `set_frozen(false)` 时再用 `_speed` 恢复 */
		foreach (AnimationPlayer player in _players)
		{
			player.SpeedScale = _frozen ? 0.0f : _speed;
		}
	}

	/// <summary>
	/// 现在是不是被定格的（`Plant.keep_eaten_freeze()` 每口续期前判一次，避免重复写）
	/// </summary>
	public bool is_frozen()
	{
		return _frozen;
	}

	/// <summary>
	/// 播到第 0 帧后定格：卡面这类只要**静态姿势**的地方用
	///
	/// 原版种子包卡面不是「播动画」，而是 `ReanimatorCache` 预先离屏画好的静态缓存图
	/// （`anim_idle` 首帧，豌豆系再叠 `anim_head_idle`）。这里让播放器停在首帧，
	/// 效果与那张缓存图一致，同时保留 R2GA 场景的全部姿势数据（不用另存一套图）。
	/// </summary>
	public virtual bool play_static(StringName anim_name)
	{
		if (_view != null)
		{
			bool ok = _view.play_static(anim_name.ToString());
			if (ok)
			{
				_current_name = anim_name;
				_posed = true;
			}
			return ok;
		}
		if (!play(anim_name, false))
		{
			return false;
		}
		foreach (AnimationPlayer player in _players)
		{
			if (player.CurrentAnimation != anim_name)
			{
				continue;
			}
			player.Seek(0.0f, true);
			player.Pause();
		}
		return true;
	}

	/// <summary>
	/// 按角色播放；角色 → 动画名由子类的 `_resolve_role()` 决定
	/// </summary>
	public virtual bool play_role(StringName role, bool loop = true, float speed = 1.0f, float blend_seconds = 0.0f)
	{
		StringName anim_name = resolve_role_name(role);
		if (anim_name == "")
		{
			Log.Warn($"{_log_name}：没有角色 {role} 对应的动画");
			return false;
		}
		return play(anim_name, loop, speed, 0.0f, blend_seconds);
	}

	/// <summary>
	/// 角色 → 完整动画名（只查不播）：状态机要拿完整名凑可见并集 / 判「有没有这段」
	/// </summary>
	public StringName resolve_role_name(StringName role)
	{
		return _resolve_role(role);
	}

	public virtual void stop()
	{
		if (_view != null)
		{
			_view.stop();
			_current_name = "";
			return;
		}
		_stop_all();
		_current_name = "";
	}

	public virtual bool is_playing()
	{
		if (_view != null)
		{
			return _view.is_playing();
		}
		foreach (AnimationPlayer player in _players)
		{
			if (player.IsPlaying())
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 当前播放的完整动画名；没在播是空
	/// </summary>
	public virtual StringName get_current_animation()
	{
		return _current_name;
	}

	/// <summary>
	/// 全部可用动画（完整名，含 `ALL_ANIMS`）
	/// </summary>
	public virtual Godot.Collections.Array<StringName> get_animation_names()
	{
		Godot.Collections.Array<StringName> names = new();
		if (_view != null)
		{
			foreach (string anim_name in _view.get_animation_names())
			{
				names.Add(new StringName(anim_name));
			}
			return names;
		}
		foreach (AnimationPlayer player in _players)
		{
			/* C# 的 `GetAnimationList()` 返回 `string[]`（GDScript 是 `PackedStringArray`） */
			foreach (string anim_name in player.GetAnimationList())
			{
				names.Add(new StringName(anim_name));
			}
		}
		return names;
	}

	/// <summary>
	/// 场景里按节点名取部件（节点名 = reanim track 名，如 `Anim_stem` / `Anim_face`）；没有时 null
	///
	/// 分层播放要用身体层的 `anim_stem` / 头层的 `anim_face` 当挂点（原版
	/// `AttachToAnotherReanimation` 挂的就是这两条轨道）。
	/// </summary>
	public Sprite2D get_sprite(StringName node_name)
	{
		string wanted = node_name.ToString();
		foreach (Sprite2D sprite in _sprites)
		{
			if (sprite.Name.ToString() == wanted)
			{
				return sprite;
			}
		}
		return null;
	}

	/// <summary>
	/// 把场景里的部件全部藏掉
	///
	/// `AnimationPlayer.stop()` 只停推进、不回滚属性（Godot 4 没有自动 RESET），一次性叠层
	/// （眨眼）播完必须自己收，否则最后一帧的贴图会留在画面上。
	/// </summary>
	public void hide_sprites()
	{
		if (_view != null)
		{
			_view.hide_sprites();
			return;
		}
		foreach (Sprite2D sprite in _sprites)
		{
			sprite.Visible = false;
		}
	}

	/// <summary>
	/// 原版 `Reanimation::SetImageOverride(theTrackName, theImage)`：把某条轨道的贴图换成指定图
	///
	/// 只在**定格**的实例上站得住：动画没停的时候每帧都会把 `texture` 轨道写回来，覆盖会被冲掉。
	/// 用法见戴夫手里的钱袋 —— 肥料袋场景 `play_static()` 停在第 0 帧，再把 `Bag` 换成
	/// `IMAGE_MONEYBAG`（`BattleCrazyDave._show_prop()`）。
	/// </summary>
	public void set_sprite_texture(StringName node_name, Texture2D texture)
	{
		if (_view != null)
		{
			if (!_view.set_sprite_texture_override(node_name.ToString(), texture))
			{
				Log.Warn($"{_log_name}：场景里没有部件 {node_name}，贴图覆盖跳过");
			}
			return;
		}
		Sprite2D sprite = get_sprite(node_name);
		if (sprite == null)
		{
			Log.Warn($"{_log_name}：场景里没有部件 {node_name}，贴图覆盖跳过");
			return;
		}
		sprite.Texture = texture;
	}

	/// <summary>撤掉 `set_sprite_texture` 的覆盖（旧后端靠动画下一帧写回来，所以什么都不做）</summary>
	public void clear_sprite_texture(StringName node_name)
	{
		if (_view != null)
		{
			_view.clear_track_texture_override(_view.find_track(node_name.ToString()));
		}
	}

	// ── 轨道访问门面（新旧后端统一；迁移 Sprite2D 调用点后都用这一组）─────────

	/// <summary>有没有这条轨道（按名字精确找）</summary>
	public bool has_track(StringName node_name)
	{
		if (_view != null)
		{
			return _view.has_track(node_name.ToString());
		}
		return get_sprite(node_name) != null;
	}

	/// <summary>忽略大小写解析真实轨道名；没有返回空</summary>
	public StringName resolve_track_name(StringName node_name)
	{
		string wanted = node_name.ToString();
		if (_view != null)
		{
			int track = _view.find_track(wanted);
			if (track >= 0)
			{
				return new StringName(_view.get_track_name(track));
			}
			for (int index = 0; index < _view.track_count(); index++)
			{
				string name = _view.get_track_name(index);
				if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
				{
					return new StringName(name);
				}
			}
			return "";
		}
		Sprite2D exact = get_sprite(node_name);
		if (exact != null)
		{
			return exact.Name;
		}
		foreach (Sprite2D sprite in _sprites)
		{
			if (string.Equals(sprite.Name.ToString(), wanted, StringComparison.OrdinalIgnoreCase))
			{
				return sprite.Name;
			}
		}
		return "";
	}

	/// <summary>轨道当前本地节点变换（旧 `Sprite2D.Transform`）</summary>
	public Transform2D get_track_transform(StringName node_name)
	{
		if (_view != null)
		{
			int track = _view.find_track(node_name.ToString());
			return track >= 0 ? _view.sample_current_transform(track) : Transform2D.Identity;
		}
		Sprite2D sprite = get_sprite(node_name);
		return sprite != null ? sprite.Transform : Transform2D.Identity;
	}

	/// <summary>指定动画某时刻的轨道变换（不含轨道偏移；读基准姿势用）</summary>
	public Transform2D get_track_transform_at(StringName anim_name, StringName node_name, float time)
	{
		if (_view != null)
		{
			int track = _view.find_track(resolve_track_name(node_name).ToString());
			return track >= 0 ? _view.sample_anim_transform(anim_name.ToString(), track, time) : Transform2D.Identity;
		}
		return Transform2D.Identity;
	}

	/// <summary>轨道当前本地坐标位置（旧 `Sprite2D.Position`）</summary>
	public Vector2 get_track_position(StringName node_name)
	{
		if (_view != null)
		{
			int track = _view.find_track(node_name.ToString());
			return track >= 0 && _view.is_ready() ? _view.sample_position(track, _view.get_current_time()) : Vector2.Zero;
		}
		Sprite2D sprite = get_sprite(node_name);
		return sprite != null ? sprite.Position : Vector2.Zero;
	}

	/// <summary>轨道节点原点当前世界坐标（旧 `sprite.GlobalPosition`）</summary>
	public Vector2 get_track_global_position(StringName node_name)
	{
		if (_view != null)
		{
			int track = _view.find_track(node_name.ToString());
			return track >= 0 ? _view.sample_global_position(track) : GlobalPosition;
		}
		Sprite2D sprite = get_sprite(node_name);
		return sprite != null ? sprite.GlobalPosition : GlobalPosition;
	}

	/// <summary>轨道贴图中心当前本地坐标（旧 `Sprite2D.Transform * (texSize / 2)`）</summary>
	public Vector2 get_track_center(StringName node_name)
	{
		if (_view != null)
		{
			int track = _view.find_track(node_name.ToString());
			return track >= 0 ? _view.sample_current_center(track) : Vector2.Zero;
		}
		Sprite2D sprite = get_sprite(node_name);
		if (sprite == null || sprite.Texture == null)
		{
			return Vector2.Zero;
		}
		if (sprite.Centered)
		{
			return sprite.Transform.Origin;
		}
		return sprite.Transform * (sprite.Texture.GetSize() * 0.5f);
	}

	/// <summary>当前可见轨道的世界轴对齐包围盒（旧 `Sprite2D` 并集口径；无可见返回空 Rect2）</summary>
	public Rect2 get_visible_bounds_global()
	{
		var result = new Rect2();
		bool has_any = false;
		if (_view != null)
		{
			float time = _view.get_current_time();
			int count = _view.track_count();
			Vector2[] corners = new Vector2[4];
			for (int track = 0; track < count; track++)
			{
				if (!_view.resolve_track_visible(track, time))
				{
					continue;
				}
				Vector2 size = _view.get_current_track_size(track);
				if (size.X <= 0.0f || size.Y <= 0.0f)
				{
					continue;
				}
				Transform2D global = _view.GlobalTransform * _view.sample_current_transform(track);
				corners[0] = global * new Vector2(0.0f, 0.0f);
				corners[1] = global * new Vector2(size.X, 0.0f);
				corners[2] = global * new Vector2(0.0f, size.Y);
				corners[3] = global * new Vector2(size.X, size.Y);
				var track_rect = new Rect2(corners[0], Vector2.Zero);
				for (int index = 1; index < 4; index++)
				{
					track_rect = track_rect.Expand(corners[index]);
				}
				result = has_any ? result.Merge(track_rect) : track_rect;
				has_any = true;
			}
			return has_any ? result : new Rect2();
		}
		foreach (Node node in FindChildren("*", "Sprite2D", true, false))
		{
			if (node is not Sprite2D sprite || !sprite.Visible || sprite.Texture == null)
			{
				continue;
			}
			Rect2 rect = sprite.GetGlobalTransform() * sprite.GetRect();
			result = has_any ? result.Merge(rect) : rect;
			has_any = true;
		}
		return has_any ? result : new Rect2();
	}

	/// <summary>轨道贴图四角当前世界坐标（TL/TR/BL/BR；给范围体检 / 包围盒用）</summary>
	public bool get_track_global_corners(StringName node_name, Vector2[] corners)
	{
		if (corners == null || corners.Length < 4)
		{
			return false;
		}
		if (_view != null)
		{
			int track = _view.find_track(resolve_track_name(node_name).ToString());
			if (track < 0)
			{
				return false;
			}
			Vector2 size = _view.get_current_track_size(track);
			if (size.X <= 0.0f || size.Y <= 0.0f)
			{
				return false;
			}
			Transform2D local = _view.sample_current_transform(track);
			Transform2D global = _view.GlobalTransform * local;
			corners[0] = global * new Vector2(0.0f, 0.0f);
			corners[1] = global * new Vector2(size.X, 0.0f);
			corners[2] = global * new Vector2(0.0f, size.Y);
			corners[3] = global * new Vector2(size.X, size.Y);
			return true;
		}
		Sprite2D sprite = get_sprite(node_name);
		if (sprite == null || sprite.Texture == null)
		{
			return false;
		}
		Vector2 legacy_size = sprite.Texture.GetSize();
		Vector2 top_left = sprite.Offset + (sprite.Centered ? -legacy_size * 0.5f : Vector2.Zero);
		Transform2D transform = sprite.GetGlobalTransform();
		corners[0] = transform * top_left;
		corners[1] = transform * (top_left + new Vector2(legacy_size.X, 0.0f));
		corners[2] = transform * (top_left + new Vector2(0.0f, legacy_size.Y));
		corners[3] = transform * (top_left + legacy_size);
		return true;
	}

	/// <summary>轨道当前贴图（旧 `sprite.Texture`）</summary>
	public Texture2D get_track_current_texture(StringName node_name)
	{
		if (_view != null)
		{
			int track = _view.find_track(node_name.ToString());
			return track >= 0 ? _view.get_current_track_texture(track) : null;
		}
		Sprite2D sprite = get_sprite(node_name);
		return sprite != null ? sprite.Texture : null;
	}

	/// <summary>按轨道名设可见性（旧写 `sprite.Visible`）：true 强制显示、false 强制隐藏</summary>
	public void set_track_visible(StringName node_name, bool visible)
	{
		if (_view != null)
		{
			_view.set_track_visibility_policy(node_name.ToString(), visible ? 1 : 0);
			return;
		}
		Sprite2D sprite = get_sprite(node_name);
		if (sprite != null)
		{
			sprite.Visible = visible;
		}
	}

	/// <summary>取消按轨道名设的可见性策略（回到跟动画）</summary>
	public void clear_track_visible(StringName node_name)
	{
		if (_view != null)
		{
			int track = _view.find_track(node_name.ToString());
			if (track >= 0)
			{
				_view.clear_track_visibility_policy(track);
			}
		}
	}

	/// <summary>轨道额外染色（旧写 `Sprite2D.Modulate`；乘算）</summary>
	public void set_track_modulate(StringName node_name, Color color)
	{
		if (_view != null)
		{
			int track = _view.find_track(node_name.ToString());
			if (track >= 0)
			{
				_view.set_track_modulate(track, color);
			}
			return;
		}
		Sprite2D sprite = get_sprite(node_name);
		if (sprite != null)
		{
			sprite.Modulate = color;
		}
	}

	/// <summary>轨道相对本体的 z 偏移（南瓜背壳分 z 段）</summary>
	public void set_track_z_delta(StringName node_name, int delta)
	{
		if (_view != null)
		{
			_view.set_sprite_z(node_name.ToString(), delta);
			return;
		}
		Sprite2D sprite = get_sprite(node_name);
		if (sprite != null)
		{
			sprite.ZIndex = delta;
		}
	}

	/// <summary>轨道相对本体的当前 z 偏移</summary>
	public int get_track_z_delta(StringName node_name)
	{
		if (_view != null)
		{
			return _view.get_sprite_z(node_name.ToString());
		}
		Sprite2D sprite = get_sprite(node_name);
		return sprite != null ? sprite.ZIndex : 0;
	}

	/// <summary>
	/// 某段动画现在的播放位置（秒）；没在播返回 -1
	/// </summary>
	public float get_playback_position(StringName anim_name)
	{
		if (_view != null)
		{
			return _view.get_playback_position(anim_name.ToString());
		}
		foreach (AnimationPlayer player in _players)
		{
			if (player.CurrentAnimation == anim_name)
			{
				return (float)player.CurrentAnimationPosition;
			}
		}
		return -1.0f;
	}

	/// <summary>
	/// 取某段动画资源本身（读关键帧 / 轨道用，例如戴夫眨眼要取贴图帧）；没有时 null
	/// </summary>
	public Animation get_animation(StringName anim_name)
	{
		if (anim_name == "")
		{
			return null;
		}
		foreach (AnimationPlayer player in _players)
		{
			if (player.HasAnimation(anim_name))
			{
				return player.GetAnimation(anim_name);
			}
		}
		return null;
	}

	/// <summary>
	/// 某段动画按 1.0 倍速播完要多久（秒）；没这段动画返回 -1
	///
	/// 倍速是「原版 `mAnimRate / FPS`」的比例，所以反算倍率（`length / 目标时长`）时要用它。
	/// </summary>
	public float get_animation_length(StringName anim_name)
	{
		if (anim_name == "")
		{
			return -1.0f;
		}
		if (_view != null)
		{
			return _view.get_animation_length(anim_name.ToString());
		}
		foreach (AnimationPlayer player in _players)
		{
			if (!player.HasAnimation(anim_name))
			{
				continue;
			}
			Animation animation = player.GetAnimation(anim_name);
			if (animation != null)
			{
				return (float)animation.Length;
			}
		}
		return -1.0f;
	}

	/// <summary>
	/// 某段动画资源**自身**的帧率（= `(最多关键帧数 - 1) / 时长`）；查不到时按 12 fps 兜底
	///
	/// R2GA 是照 `.reanim` 头里的 `<fps>` 烘关键帧的，所以各资源并不一样：
	/// 普通僵尸 / 撑杆跳 / 投石车 / 雪橇是 12，矿工 16、雪人 20、舞王 24，**冰车 30**。
	/// `play(speed)` 的倍率口径是「相对这段资源自己的帧率」，原版 `mAnimRate`（帧/秒）
	/// 折成倍率必须除这个数，不能一律除 12 —— 冰车的 `drive` 若按 12 算会快 2.5 倍。
	/// </summary>
	public float get_native_frame_rate(StringName anim_name)
	{
		if (anim_name == "")
		{
			return REANIM_NATIVE_FPS;
		}
		if (_view != null)
		{
			return _view.get_native_frame_rate(anim_name.ToString());
		}
		if (_native_rate_cache.TryGetValue(anim_name, out float cached))
		{
			return cached;
		}
		Animation animation = get_animation(anim_name);
		float rate = REANIM_NATIVE_FPS;
		if (animation != null && animation.Length > 0.0)
		{
			int keys = 0;
			int track_count = animation.GetTrackCount();
			for (int index = 0; index < track_count; index++)
			{
				int count = animation.TrackGetKeyCount(index);
				if (count > keys)
				{
					keys = count;
				}
			}
			if (keys > 1)
			{
				rate = (keys - 1) / (float)animation.Length;
			}
		}
		_native_rate_cache[anim_name] = rate;
		return rate;
	}

	public bool has_animation(StringName anim_name)
	{
		if (_view != null)
		{
			return _view.has_animation(anim_name.ToString());
		}
		return get_animation(anim_name) != null;
	}

	/// <summary>某段动画的源帧长（秒）；取不到返回 0（旧实现读 `Animation.Step`）</summary>
	public float get_animation_step(StringName anim_name)
	{
		if (_view != null)
		{
			return _view.get_animation_step(anim_name.ToString());
		}
		Animation animation = get_animation(anim_name);
		return animation != null ? (float)animation.Step : 0.0f;
	}

	/// <summary>
	/// 把正在播的某段动画定位到指定秒（`update = true` 时立刻写属性）
	///
	/// 手动推进的实例在 `play()` 之后不会马上写第一帧，分层播放靠它采样起始姿势
	/// （原版 `mFrameBasePose = mFrameStart` 那条基准帧）。
	/// </summary>
	public void seek_animation(StringName anim_name, float seconds, bool update = true)
	{
		if (_view != null)
		{
			_view.seek_animation(anim_name.ToString(), seconds, update);
			return;
		}
		foreach (AnimationPlayer player in _players)
		{
			if (player.CurrentAnimation != anim_name)
			{
				continue;
			}
			player.Seek(seconds, update);
		}
	}

	/// <summary>
	/// 原版 `Reanimation::SetBasePoseFromAnim(theTrackName)`：把某段动画的**第 0 帧**写进所有轨道，
	/// 当作接下来那段动画的基准姿势（原版只有空帧 —— `&lt;t&gt;&lt;/t&gt;` —— 会继承它）。
	///
	/// 原版每次 `CrazyDaveEnter()` 都先铺 `anim_idle_handing`，再播 `anim_enter`；转成场景后
	/// R2GA 已经把空帧填成具体值，这一步在数据上多半是空操作，保留它是为了跟原版同口径
	/// （见 `BattleCrazyDave._begin()`）。
	///
	/// 播到 0 秒就 `Pause()` 而不是 `Stop()`：`Stop()` 会把属性退回挂场景时的初始值，
	/// `Pause()` 把这一帧留在场上。
	/// </summary>
	public bool set_base_pose(StringName anim_name)
	{
		if (anim_name == "")
		{
			return false;
		}
		if (_view != null)
		{
			bool ok = _view.set_base_pose(anim_name.ToString());
			if (ok)
			{
				_current_name = "";
				_posed = false;
			}
			return ok;
		}
		foreach (AnimationPlayer player in _players)
		{
			if (!player.HasAnimation(anim_name))
			{
				continue;
			}
			player.Play(anim_name, -1.0f, 0.0f);
			player.Seek(0.0f, true);
			player.Pause();
			/* 这一帧的 `Visible` 是刚被轨道写过的，立刻按遮罩压一遍；
			   之后停在原地不再推进，也就不会再写回来，帧循环可以跳过遮罩 */
			_apply_mask();
			_anim_writes_visible = false;
			/* 姿态是「铺底」不是「在播」：清掉当前名，后面 `play()` 的混合起点按没有上一条处理 */
			_current_name = "";
			return true;
		}
		Log.Warn($"{_log_name}：场景里没有动画 {anim_name}，基准姿势跳过");
		return false;
	}

	/// <summary>
	/// 某段动画里 `_ground` 轨道的「整段位移 / 关键帧数」：`{distance, frames}`；没有时返回 `{}`
	///
	/// 原版 `Reanimation::GetTrackVelocity("_ground")` 按相邻帧的横坐标差算瞬时速度，
	/// `Zombie::UpdateAnimSpeed()` 又用整段位移反推动画帧率 —— 走路速度与脚步节奏都要这两个数，
	/// 两处必须读同一份（见 `ZombieWalkComponent`）。没有这条轨道（冰车 `drive` 这类不是靠
	/// 地面轨迹推进的动作）就当「没有」，调用方退回各自的老口径。
	/// </summary>
	public GodotDictionary get_ground_metrics(StringName anim_name)
	{
		if (anim_name == "")
		{
			return new GodotDictionary();
		}
		if (_view != null)
		{
			return _view.get_ground_metrics(anim_name.ToString());
		}
		foreach (AnimationPlayer player in _players)
		{
			if (!player.HasAnimation(anim_name))
			{
				continue;
			}
			Animation animation = player.GetAnimation(anim_name);
			if (animation == null)
			{
				continue;
			}
			int index = animation.FindTrack(GROUND_TRACK_PATH, Animation.TrackType.Value);
			if (index < 0)
			{
				return new GodotDictionary();
			}
			int keys = animation.TrackGetKeyCount(index);
			if (keys < 2)
			{
				return new GodotDictionary();
			}
			Vector2 first = animation.TrackGetKeyValue(index, 0).AsVector2();
			Vector2 last = animation.TrackGetKeyValue(index, keys - 1).AsVector2();
			float distance = last.X - first.X;
			if (Mathf.Abs(distance) < 0.001f)
			{
				return new GodotDictionary();
			}
			return new GodotDictionary { { "distance", distance }, { "frames", keys } };
		}
		return new GodotDictionary();
	}

	/// <summary>
	/// `_ground` 节点现在的 x（原版 `GetTrackVelocity("_ground")` 读的就是它的逐帧位移）
	///
	/// 走路时前后两帧的差值 = 这一帧僵尸该在世界里走的距离，所以行走组件直接吃它
	/// （见 `ZombieWalkComponent._take_step()`）；场景里没有这个节点时返回 `NAN`，调用方自走兜底。
	/// </summary>
	public float get_ground_offset_x()
	{
		if (_view != null)
		{
			if (_ground_track_index == -2)
			{
				_ground_track_index = _view.find_track(GROUND_NODE_NAME);
			}
			if (_ground_track_index < 0)
			{
				return float.NaN;
			}
			return _view.sample_position(_ground_track_index, _view.get_current_time()).X;
		}
		if (_ground_sprite == null)
		{
			return float.NaN;
		}
		return _ground_sprite.Position.X;
	}

	/// <summary>
	/// 朝左/朝右：整株 / 整只镜像（reanim 只画朝右一套）
	/// </summary>
	public virtual void set_facing_left(bool face_left)
	{
		_face_left = face_left;
		_apply_body_transform();
	}

	/// <summary>
	/// 整株绘制倍率（`PlantDef.draw_scale`；1.0 = 原样）
	///
	/// 缩的是场景根 `Body`（＝整棵 reanim），不碰任何动画轨道 —— 动画每帧写的都是子节点。
	/// 位移补偿按 `_draw_pivot`（默认 `DRAW_SCALE_PIVOT`，僵尸另设 `(30,120)`）折算，
	/// 所以缩完**底边位置不变**，落位不用跟着改。
	/// </summary>
	public void set_draw_scale(float value)
	{
		_draw_scale = Mathf.Max(value, 0.01f);
		_apply_body_transform();
	}

	/// <summary>
	/// 当前整株绘制倍率
	/// </summary>
	public float get_draw_scale()
	{
		return _draw_scale;
	}

	/// <summary>
	/// 改缩放锚点（reanim 本地坐标）：在 `set_draw_scale()` 之前定一次就够
	///
	/// 僵尸要的是 reanim 的脚底 `(30,120)` —— 原版 `Zombie::GetDrawPos()` 把 reanim 放在
	/// `(anOffsetX + 30 - 30s, anOffsetY + 120 - 120s)`，等价于绕 `(30,120)` 缩放。
	/// </summary>
	public void set_draw_pivot(Vector2 value)
	{
		_draw_pivot = value;
		_apply_body_transform();
	}

	/// <summary>
	/// 场景根的镜像 + 整株倍率：两者共用 `scale.x`，必须一处写，否则互相覆盖
	/// </summary>
	public void _apply_body_transform()
	{
		if (_body == null)
		{
			return;
		}
		float direction = _face_left ? -1.0f : 1.0f;
		_body.Scale = new Vector2(_draw_scale * direction, _draw_scale);
		float shift = _face_left ? mirror_shift_x * _draw_scale : 0.0f;
		_body.Position = _body_base_position + new Vector2(
				(1.0f - _draw_scale) * _draw_pivot.X * direction + shift,
				(1.0f - _draw_scale) * _draw_pivot.Y);
	}

	/// <summary>
	/// 整只淡出（原版 `Zombie::DrawReanim()` 把 `mZombieFade` 折算成整层 alpha）：
	/// 乘在场景根上，压不到动画每帧写的 `self_modulate` 轨道，两者相乘正好
	/// </summary>
	public void set_body_alpha(float alpha)
	{
		if (_body != null)
		{
			Color color = _body.Modulate;
			color.A = Mathf.Clamp(alpha, 0.0f, 1.0f);
			_body.Modulate = color;
		}
	}

	/// <summary>
	/// 整只染色（原版 `mBodyReanim-&gt;mColorOverride`）：同样乘在场景根上，压不到动画每帧写的
	/// `self_modulate`。只改 RGB，alpha 仍归 `set_body_alpha()` 管 —— 倒地淡出时染色不能被重置
	/// </summary>
	public void set_body_tint(Color color)
	{
		if (_body != null)
		{
			_body.Modulate = new Color(color.R, color.G, color.B, _body.Modulate.A);
		}
	}

	/// <summary>
	/// `set_body_tint()` 的 PascalCase 别名（同上：`Zombie.cs` 侧调用口径）
	/// </summary>
	public void SetBodyTint(Color color)
	{
		set_body_tint(color);
	}

	/// <summary>
	/// 白闪强度（0 = 原样，1 = 最亮）：原版 `mExtraAdditiveColor` 的 additive 提亮
	///
	/// 材质第一次要闪的时候才建（不闪的实例一个 shader 都不占），建好后整层共用一份。
	/// 强度是乘在**原图颜色**上的加法，不是加常数白 —— 口径见 `HIT_FLASH_SHADER`。
	/// </summary>
	public virtual void set_flash(float amount)
	{
		_flash = Mathf.Clamp(amount, 0.0f, 1.0f);
		if (_view != null)
		{
			_view.set_flash(_flash);
			return;
		}
		// 纸板剪影自带 shader：白闪写进它自己的参数，别再把材质换回原图
		if (_paper_on && _paper_material != null)
		{
			_paper_material.SetShaderParameter(FLASH_PARAM, _flash);
			return;
		}
		if (_flash_layer_material == null)
		{
			if (_sprites.Count == 0)
			{
				return;
			}
			_flash_layer_material = new ShaderMaterial();
			_flash_layer_material.Shader = _make_flash_shader();
			foreach (Sprite2D sprite in _sprites)
			{
				sprite.Material = _flash_layer_material;
			}
		}
		_flash_layer_material.SetShaderParameter(FLASH_PARAM, _flash);
	}

	/// <summary>
	/// 纸板剪影开关（我是僵尸的植物盘）
	///
	/// 原版 `Challenge::IZombieDrawPlant()` 不换贴图，而是在同一株上连画四遍纯色剪影
	/// （+4 深棕 / +2 中棕 / -2 中棕 / 原位亮米）。这里给每个 sprite 换一份做四遍采样的
	/// `CARDBOARD_SHADER`，`Modulate` 不再参与——那只是把原图染暗，纸板要的是「只剩轮廓」。
	///
	/// 关闭时把材质还给闪白材质（没有就清空），不会留下一层纸板色。
	/// </summary>
	public virtual void set_paper_filter(bool on)
	{
		_paper_on = on;
		if (_view != null)
		{
			_view.set_flash(_flash);
			_view.set_paper_filter(on);
			return;
		}
		if (_sprites.Count == 0)
		{
			return;
		}
		if (!on)
		{
			foreach (Sprite2D sprite in _sprites)
			{
				sprite.Material = _flash_layer_material;
			}
			return;
		}
		if (_paper_material == null)
		{
			if (_paper_shader == null)
			{
				_paper_shader = new Shader();
				_paper_shader.Code = CARDBOARD_SHADER;
			}
			_paper_material = new ShaderMaterial();
			_paper_material.Shader = _paper_shader;
		}
		_paper_material.SetShaderParameter(FLASH_PARAM, _flash);
		foreach (Sprite2D sprite in _sprites)
		{
			sprite.Material = _paper_material;
		}
	}

	#region 子类扩展

	/// <summary>
	/// 角色 → 完整动画名；子类覆盖
	/// </summary>
	public virtual StringName _resolve_role(StringName _role)
	{
		return "";
	}

	/// <summary>
	/// 手动推进模式下每帧的后处理（默认什么都不做）
	/// </summary>
	public virtual void _after_advance()
	{
		// 默认什么都不做
	}

	#endregion

	#region 内部

	public override void _Process(double delta)
	{
		if (_view != null)
		{
			bool playing = _view.is_playing();
			if (playing)
			{
				_view.advance(delta);
			}
			if (_manual_advance || playing)
			{
				_after_advance();
			}
			return;
		}
		if (!_manual_advance)
		{
			return;
		}
		for (int index = 0; index < _player_refs.Length; index++)
		{
			AnimationPlayer player = _player_refs[index];
			if (player.IsPlaying())
			{
				player.Advance(delta);
			}
		}
		/* 只有当前动画真的带 visible 轨道时才会被写回，其余动画跳过（见 `_apply_mask()`） */
		if (_mask_dirty || _anim_writes_visible)
		{
			_apply_mask();
		}
		/* render group 的等价物压最后：动画 / 并集都写完再把「永远不画」的部件按下去 */
		_apply_hidden_parts();
		_after_advance();
		/* 混合放在最后：先让动画 / 遮罩 / 覆盖都写完，再把姿势往起点拉回去 */
		_apply_blend((float)delta);
	}

	/// <summary>
	/// 把某条动画换成「想要循环口径」的那一份（只动本实例的库）
	///
	/// 源本来就是这口径（且全场没人写过它）时直接共用源，不再复制：
	/// 常见情形是「战斗里循环 + 卡面定格」两派，每个动作最多留两份。
	/// </summary>
	public void _apply_loop_variant(AnimationPlayer player, StringName anim_name, Animation source, bool loop)
	{
		AnimationLibrary library = player.GetAnimationLibrary(new StringName(""));
		if (library == null)
		{
			return;
		}
		Animation wanted = _loop_variant(source, loop);
		Animation current = library.HasAnimation(anim_name) ? library.GetAnimation(anim_name) : null;
		if (current == wanted)
		{
			return;
		}
		if (!_owns_libraries.Contains(player))
		{
			_own_library(player);
			library = player.GetAnimationLibrary(new StringName(""));
			if (library == null)
			{
				return;
			}
		}
		library.AddAnimation(anim_name, wanted);
	}

	/// <summary>
	/// 已经换成实例独占库的播放器（只在真要改循环口径时才建，见 `_own_library()`）
	/// </summary>
	private readonly HashSet<AnimationPlayer> _owns_libraries = new();

	/// <summary>
	/// 把该播放器的库换成实例独占的一份：条目仍指向共享的 `Animation`（不复制数据），
	/// 只为「改某一条的循环口径」时能只动自己这一份（否则会把全场同类动画一起改掉）。
	///
	/// 大多数动作的源口径就是要播的口径，`_apply_loop_variant()` 直接共用源、根本不进来；
	/// 所以别在 setup 时给 22 个播放器各建一份 —— 那是纯白干，还给出怪 / 进关加一堆分配。
	/// </summary>
	public void _own_library(AnimationPlayer player)
	{
		GodotDictionary instance_libraries = new GodotDictionary();
		instance_libraries[new StringName("")] = _make_instance_library(player);
		/* C# 绑定没暴露 `Libraries` 属性，走通用属性写入（等价 GDScript 的 `libraries = {...}`） */
		player.Set("libraries", instance_libraries);
		_owns_libraries.Add(player);
	}

	/// <summary>
	/// 取某个循环口径的动画（见 `_loop_variants` 的说明）
	///
	/// 传进来的可能是上一次换进去的副本，先归一回**场景里那份原始资源**再查缓存 ——
	/// 否则「循环 → 不循环 → 循环」来回切会一次复制一份，越攒越多。
	/// </summary>
	public Animation _loop_variant(Animation source, bool loop)
	{
		/* 传进来的可能是上一次换进去的副本，先归一回**场景里那份原始资源**再查缓存 */
		if (_loop_origins.TryGetValue(source, out Variant origin))
		{
			source = origin.AsGodotObject() as Animation;
		}
		Animation.LoopModeEnum loop_mode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
		int mode = (int)loop_mode;
		GodotDictionary by_mode = _loop_variants.TryGetValue(source, out Variant stored)
				? (GodotDictionary)stored
				: new GodotDictionary();
		if (by_mode.TryGetValue(mode, out Variant cached))
		{
			return cached.AsGodotObject() as Animation;
		}
		/* 源本来就是这口径（且全场没人写过它）时直接共用源，不再复制 */
		if (source.LoopMode == loop_mode)
		{
			by_mode[mode] = source;
			_loop_variants[source] = by_mode;
			return source;
		}
		Animation variant = _copy_animation(source);
		if (variant == null)
		{
			Log.Warn($"{_log_name}：动画 {source.ResourceName} 复制不出副本，循环口径按原始资源走");
			return source;
		}
		variant.LoopMode = loop_mode;
		_loop_origins[variant] = source;
		by_mode[mode] = variant;
		_loop_variants[source] = by_mode;
		return variant;
	}

	/// <summary>
	/// 复制一份「只用来改循环口径」的动画
	///
	/// 优先按 `.tres` 路径重新加载一份不进缓存的实例：R2GA 把每个动作都导成了单独的
	/// `.tres`，轨道数据由加载器原样读回，不复制轨道本身（内存成本只是一份壳）。
	/// 没有路径的动画（R2GA 的 `ALL_ANIMS` 这类内嵌子资源）才退回 `duplicate()`，
	/// 拿回来的轨道数对不上就放弃 —— 宁可维持原口径，也不要拿一条空动画把画面播没。
	/// </summary>
	public Animation _copy_animation(Animation source)
	{
		/* 内嵌子资源的 `resource_path` 是 `<场景路径>::<子资源 id>` 这种伪路径，
		   `ResourceLoader.load()` 取不回来（报 Resource file not found），只能走 `duplicate()`。 */
		string path = source.ResourcePath;
		if (path != "" && !path.Contains("::"))
		{
			Resource loaded = ResourceLoader.Load(path, "Animation", ResourceLoader.CacheMode.Ignore);
			if (loaded is Animation loaded_animation)
			{
				return loaded_animation;
			}
		}
		Animation copy = source.Duplicate() as Animation;
		if (copy == null || copy.GetTrackCount() != source.GetTrackCount())
		{
			return null;
		}
		return copy;
	}

	/// <summary>
	/// 本实例独占的动画库：条目仍指向场景里那份共享 `Animation`，只是库本身归自己
	/// </summary>
	public AnimationLibrary _make_instance_library(AnimationPlayer player)
	{
		AnimationLibrary library = new AnimationLibrary();
		foreach (string anim_name in player.GetAnimationList())
		{
			Animation animation = player.GetAnimation(anim_name);
			if (animation != null)
			{
				library.AddAnimation(new StringName(anim_name), animation);
			}
		}
		return library;
	}

	/// <summary>
	/// 闪白用的 shader：整层共用一份
	/// </summary>
	public Shader _make_flash_shader()
	{
		if (_flash_shader == null)
		{
			_flash_shader = new Shader();
			_flash_shader.Code = HIT_FLASH_SHADER;
		}
		return _flash_shader;
	}

	/// <summary>
	/// 记下混合起点（切动作前调）；`seconds &lt;= 0` / 没有上一段画面时清空
	/// </summary>
	public void _begin_blend(float seconds)
	{
		_blend_pose?.Clear();
		_blend_total = 0.0f;
		_blend_left = 0.0f;
		if (seconds <= 0.0f || !_manual_advance || !_posed)
		{
			return;
		}
		foreach (Sprite2D sprite in _sprites)
		{
			/* `_ground` 不参与混合：它是行走用的空轨道，位移由行走组件读它的逐帧位置算出来。
			   原版 `GetTrackVelocity("_ground")` 读的是**原始轨道**（不经 `BlendTransform`），
			   混进来会让起步 / 换动作的那几帧多滑一段（吃 → 走的第一帧尤其明显）。 */
			if (sprite == _ground_sprite)
			{
				continue;
			}
			/* 原版 `Reanimation::StartBlend()` 只给「当前不是空白帧」的轨道记混合起点：
			   这一帧不显示的部件坐标是没有意义的（例如戴夫 `talk_handing` 里藏起来的外手
			   烘在屏幕外 -575），拿它去插值会让手从屏幕外滑进来。只在两边都亮着时混合。 */
			if (!sprite.Visible)
			{
				continue;
			}
			BlendPose[sprite] = new GodotDictionary
			{
				{ "position", sprite.Position },
				{ "rotation", sprite.Rotation },
				{ "scale", sprite.Scale },
				{ "skew", sprite.Skew },
				{ "self_modulate", sprite.SelfModulate },
			};
		}
		_blend_total = seconds;
		_blend_left = seconds;
	}

	/// <summary>
	/// 把当前（新动画写完的）姿势往混合起点插值：权重 0 = 完全是起点，1 = 完全是新动画
	/// </summary>
	public void _apply_blend(float delta)
	{
		if (_blend_pose == null || _blend_pose.Count == 0 || _blend_total <= 0.0f)
		{
			return;
		}
		if (delta > 0.0f)
		{
			_blend_left = Mathf.Max(_blend_left - delta, 0.0f);
		}
		float weight = 1.0f - _blend_left / _blend_total;
		foreach (Variant key in _blend_pose.Keys)
		{
			Sprite2D sprite = key.AsGodotObject() as Sprite2D;
			if (sprite == null || !IsInstanceValid(sprite))
			{
				continue;
			}
			GodotDictionary from = (GodotDictionary)_blend_pose[key];
			sprite.Position = from["position"].AsVector2().Lerp(sprite.Position, weight);
			sprite.Rotation = _blend_angle(from["rotation"].AsSingle(), sprite.Rotation, weight);
			sprite.Scale = from["scale"].AsVector2().Lerp(sprite.Scale, weight);
			sprite.Skew = _blend_angle(from["skew"].AsSingle(), sprite.Skew, weight);
			sprite.SelfModulate = from["self_modulate"].AsColor().Lerp(sprite.SelfModulate, weight);
		}
		if (_blend_left <= 0.0f)
		{
			_blend_pose?.Clear();
			_blend_total = 0.0f;
		}
	}

	/// <summary>
	/// 角度插值走**最短弧**：原版 `Reanimation::BlendTransform()` 先把两帧的
	/// `mSkewX/mSkewY` 折进对方的 ±180° 区间再 `FloatLerp`（`Reanimator.cpp:542`）。
	/// 不折的话，戴夫 `anim_crazy` 的锅转过一整圈（烘出来结尾停在 -362°），
	/// 播完转待机时会被直接 Lerp 回 -2.5°，帽子落地后再倒转一整圈。
	/// </summary>
	private static float _blend_angle(float from, float to, float weight)
	{
		float delta = Mathf.Wrap(from - to, -Mathf.Pi, Mathf.Pi);
		return to + delta * (1.0f - weight);
	}

	public void _collect_nodes(Node root)
	{
		foreach (Node child in root.GetChildren())
		{
			if (child is AnimationPlayer player)
			{
				_players.Add(player);
			}
			else if (child is Sprite2D sprite)
			{
				_sprites.Add(sprite);
				/* 节点名缓存下来：遮罩每帧都要用，`Name.ToString()` 会一直分配新的 string */
				string sprite_name = sprite.Name.ToString();
				_sprite_names ??= new System.Collections.Generic.List<string>();
				_sprite_names.Add(sprite_name);
				if (sprite_name == GROUND_NODE_NAME)
				{
					_ground_sprite = sprite;
				}
			}
			_collect_nodes(child);
		}
	}

	/// <summary>
	/// 把两份 Godot 数组摊成托管数组（只在 `_collect_nodes()` 之后调一次）
	/// </summary>
	private void _rebuild_node_refs()
	{
		var players = new AnimationPlayer[_players.Count];
		for (int index = 0; index < _players.Count; index++)
		{
			players[index] = _players[index];
		}
		_player_refs = players;
		var sprites = new Sprite2D[_sprites.Count];
		for (int index = 0; index < _sprites.Count; index++)
		{
			sprites[index] = _sprites[index];
		}
		_sprite_refs = sprites;
	}

	public void _stop_all()
	{
		foreach (AnimationPlayer player in _players)
		{
			player.Stop();
		}
	}

	/// <summary>
	/// 把部件遮罩 / 可见并集写到 `Visible` 上
	///
	/// 推进之后要压一遍：`AnimationPlayer` 的 `visible` 轨道每帧会把 `Visible` 写回来。
	/// 但只有**当前这段动画真的带 `visible` 轨道**时才会被写回（`_anim_writes_visible`）——
	/// 绝大多数动画没有这条轨道，此时每帧压一遍纯属白干，`_Process` 会直接跳过。
	/// 目标值本身只在遮罩 / 并集变动时重算（`_mask_dirty`），避免每帧做前缀比较。
	///
	/// 没被遮网点名的部件**不碰**（目标 `0`）：它们的可见性由动画的 `visible` 轨道说了算，
	/// 见 `_mask_target` 的说明。
	/// </summary>
	public void _apply_mask()
	{
		if (_view != null)
		{
			if (_mask_dirty)
			{
				_view_update_mask();
			}
			return;
		}
		if (_hidden_prefixes.Length == 0 && _shown_prefixes.Length == 0 && (_force_visible == null || _force_visible.Count == 0))
		{
			return;
		}
		if (_mask_dirty || _mask_target.Length != _sprites.Count)
		{
			_rebuild_mask_target();
		}
		if (_sprite_refs.Length != _sprites.Count)
		{
			_rebuild_node_refs();
		}
		for (int index = 0; index < _sprite_refs.Length; index++)
		{
			sbyte target = _mask_target[index];
			if (target == 0)
			{
				continue;
			}
			bool wanted = target > 0;
			Sprite2D sprite = _sprite_refs[index];
			/* 已经是目标值就别赋值：跨 interop 的 setter 比读一次贵得多 */
			if (sprite.Visible != wanted)
			{
				sprite.Visible = wanted;
			}
		}
	}

	/// <summary>
	/// 这条动画里有没有 `visible` 轨道（决定每帧要不要压遮罩）；按资源引用缓存，
	/// 只在换动作时查，别放进帧循环
	/// </summary>
	private bool _animation_writes_visible(Animation animation)
	{
		if (animation == null)
		{
			return false;
		}
		if (_visible_track_cache == null)
		{
			_visible_track_cache = new System.Collections.Generic.Dictionary<Animation, bool>();
		}
		if (_visible_track_cache.TryGetValue(animation, out bool cached))
		{
			return cached;
		}
		bool found = false;
		int track_count = animation.GetTrackCount();
		for (int index = 0; index < track_count; index++)
		{
			if (animation.TrackGetType(index) != Animation.TrackType.Value)
			{
				continue;
			}
			if (animation.TrackGetPath(index).ToString().EndsWith(":visible"))
			{
				found = true;
				break;
			}
		}
		_visible_track_cache[animation] = found;
		return found;
	}

	/// <summary>
	/// 重算遮罩目标（只在遮罩 / 并集 / 精灵表变动时调）
	/// </summary>
	private void _rebuild_mask_target()
	{
		bool union_only = _force_visible != null && _force_visible.Count > 0;
		sbyte[] target = new sbyte[_sprites.Count];
		for (int index = 0; index < _sprites.Count; index++)
		{
			string node_name = _sprite_names != null && index < _sprite_names.Count ? _sprite_names[index] : _sprites[index].Name.ToString();
			if (union_only)
			{
				/* 并集：点过亮的显示，其余一律按下去（叠层动画是「只画这几条」的语义） */
				target[index] = (_force_visible != null && _force_visible.ContainsKey(node_name)) || _is_forced_shown(node_name) ? (sbyte)1 : (sbyte)-1;
			}
			else if (_is_forced_shown(node_name))
			{
				target[index] = 1;
			}
			else if (_is_hidden_by_mask(node_name))
			{
				target[index] = -1;
			}
			else
			{
				/* 没点名：听动画的 `visible` 轨道（空白帧 / 眨眼这类显隐全靠它） */
				target[index] = 0;
			}
		}
		_mask_target = target;
		_mask_dirty = false;
	}

	/// <summary>
	/// 把某条动画里「亮着」的部件收进并集（读 `visible` 轨道的关键帧值）
	///
	/// 默认只看**第 0 帧**：动作中途才亮的多半是「闪一下」的部件 —— 各射手的 `shooting` 都在中段
	/// 亮一帧 `*_blink`（枪口 / 眼神），整段按住就变成常驻。
	/// [param all_keys] 为 true 时扫全部关键帧：眨眼这种「本体不动、闭眼帧在中段」的叠层必须用它，
	/// 否则闭眼那一帧本身会被并集压掉（看着就是「不眨眼」）。
	/// </summary>
	public void _collect_visible(StringName anim_name, bool all_keys = false)
	{
		if (anim_name == "")
		{
			return;
		}
		foreach (AnimationPlayer player in _players)
		{
			if (!player.HasAnimation(anim_name))
			{
				continue;
			}
			Animation animation = player.GetAnimation(anim_name);
			if (animation == null)
			{
				continue;
			}
			int track_count = animation.GetTrackCount();
			for (int index = 0; index < track_count; index++)
			{
				if (animation.TrackGetType(index) != Animation.TrackType.Value)
				{
					continue;
				}
				string path_text = animation.TrackGetPath(index).ToString();
				if (!path_text.EndsWith(":visible") || animation.TrackGetKeyCount(index) <= 0)
				{
					continue;
				}
				if (_track_lights_up(animation, index, all_keys))
				{
					/* GDScript 的 `trim_suffix(":visible")`：去掉末尾属性名，只剩节点路径 */
					ForceVisible[path_text.Substring(0, path_text.Length - ":visible".Length)] = true;
				}
			}
		}
	}

	/// <summary>
	/// 一条 `visible` 轨道会不会把部件点亮：默认看第 0 帧，[param all_keys] 时看任意一帧
	/// </summary>
	public bool _track_lights_up(Animation animation, int index, bool all_keys)
	{
		if (!all_keys)
		{
			return animation.TrackGetKeyValue(index, 0).AsBool();
		}
		int keys = animation.TrackGetKeyCount(index);
		for (int key = 0; key < keys; key++)
		{
			if (animation.TrackGetKeyValue(index, key).AsBool())
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 并集模式下仍然要显示的部件（`shown` 前缀压过一切）
	/// </summary>
	public bool _is_forced_shown(string node_name)
	{
		foreach (string prefix in _shown_prefixes)
		{
			if (node_name.StartsWith(prefix))
			{
				return true;
			}
		}
		return false;
	}

	public bool _is_hidden_by_mask(string node_name)
	{
		foreach (string prefix in _hidden_prefixes)
		{
			if (node_name.StartsWith(prefix))
			{
				return true;
			}
		}
		return false;
	}

	private void _on_view_animation_finished(string anim_name)
	{
		_on_player_animation_finished(new StringName(anim_name));
	}

	public void _on_player_animation_finished(StringName anim_name)
	{
		if (anim_name == _current_name)
		{
			_current_name = "";
		}
		EmitSignal(SignalName.animation_finished, anim_name);
	}

	#endregion
}
