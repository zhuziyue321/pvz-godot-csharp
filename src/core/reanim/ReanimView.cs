using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 新版 reanim 渲染层：从离线烘焙的 `.rbanim` + 图集直接采样，把同一实体的所有轨道用
/// **段内 MultiMesh** 一次画完（取代每轨道一个 `Sprite2D` + `AnimationPlayer`）。
///
/// 分层口径：
///   · 节点自己可整体平移 / 镜像 / 缩放（对应旧 `Body` 根）；
///   · 子节点 `Seg{z}` 是 z 段（`ZIndex = delta`，相对本节点），默认只有主段 delta=0；
///     `set_sprite_z()` 把某条轨道挪到独立 z 段，delta=0 时并回主段；
///   · 每个（z 段, 图集页, 闪白分组）一个 `MultiMeshInstance2D`，**instance 下标 = 轨道下标**
///     （烘焙时的轨道顺序 = 场景 `Sprite2D` 树序），这样同一相位下的轨道前后关系与原版一致；
///   · 贴图区域 / 每实例 modulate 走 MultiMesh 的 custom data / instance color；
///     闪白与出土裁剪是材质 uniform（同一实体的同组轨道共用一份材质）。
/// </summary>
public partial class ReanimView : Node2D
{
	/// <summary>闪白强度 uniform（口径同 `ReanimAnimator.HIT_FLASH_SHADER`）</summary>
	public const string FLASH_PARAM = "hit_flash";
	/// <summary>探针 / 单测用：把逐实例数据顺手记进 CPU 镜像（正式渲染不需要，关掉省每帧写入）</summary>
	public bool debug_mirror = false;

	/// <summary>世界 y 裁剪线 uniform（出土僵尸用）</summary>
	public const string CLIP_PARAM = "clip_bottom";

	/// <summary>裁剪关闭值</summary>
	public const float CLIP_OFF = 1e9f;

	private const string SRC_PREFIX = "res://assets/reanim/";
	private const string BAKED_PREFIX = "res://assets/reanim_baked/";

	/// <summary>
	/// 图集 + MultiMesh 的 canvas_item shader：
	///   · `INSTANCE_CUSTOM = (u0, v0, du, dv)` 把 QuadMesh 的 0..1 UV 映射到图集内区；
	///   · `COLOR`（实例色 × 材质/节点 modulate）保持默认；闪白沿用原版 additive 口径：
	///     `rgb += tex.rgb * hit_flash * alpha`；
	///   · 世界 y 超过 `clip_bottom` 的像素 discard。
	/// </summary>
	public const string RBANIM_SHADER = @"
shader_type canvas_item;
uniform float hit_flash : hint_range(0.0, 1.0) = 0.0;
uniform float clip_bottom = 1e9;
varying vec2 world_pos;
void vertex() {
	vec4 rect = INSTANCE_CUSTOM;
	// QuadMesh 的 UV 是 3D 口径（v=0 在下方），2D 贴图要翻回 v=0 在上方
	UV = rect.xy + vec2(UV.x, 1.0 - UV.y) * rect.zw;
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

	/// <summary>纸板剪影 shader（我是僵尸植物盘；四遍纯色 over 合成，采样限制在图集内区里）</summary>
	public const string RBANIM_PAPER_SHADER = @"
shader_type canvas_item;
uniform vec4 shade_color : source_color = vec4(0.478431, 0.337255, 0.227451, 1.0);
uniform vec4 mid_color : source_color = vec4(0.670588, 0.529412, 0.419608, 1.0);
uniform vec4 fill_color : source_color = vec4(1.0, 0.788235, 0.627451, 1.0);
uniform vec2 shade_offset = vec2(4.0, 4.0);
uniform vec2 mid_offset = vec2(2.0, 2.0);
uniform float hit_flash : hint_range(0.0, 1.0) = 0.0;
uniform float clip_bottom = 1e9;
varying vec2 world_pos;
varying vec4 atlas_rect;
varying vec4 vertex_modulate;

vec4 over(vec4 dst, vec3 rgb, float src_a) {
	float a = src_a + dst.a * (1.0 - src_a);
	vec3 premul = rgb * src_a + dst.rgb * dst.a * (1.0 - src_a);
	return vec4(a > 0.0001 ? premul / a : vec3(0.0), a);
}

void vertex() {
	vertex_modulate = COLOR;
	atlas_rect = INSTANCE_CUSTOM;
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 0.0, 1.0)).xy;
}

void fragment() {
	if (world_pos.y > clip_bottom) {
		discard;
	}
	vec2 px = TEXTURE_PIXEL_SIZE;
	// QuadMesh 的 UV 是 3D 口径（v=0 在下方），图集采样同样翻回 2D 的 v=0 在上方
	vec2 base = atlas_rect.xy + vec2(UV.x, 1.0 - UV.y) * atlas_rect.zw;
	vec2 lo = atlas_rect.xy;
	vec2 hi = atlas_rect.xy + atlas_rect.zw;
	vec4 c = vec4(0.0);
	vec2 uvs[4];
	uvs[0] = base + shade_offset * px;
	uvs[1] = base + mid_offset * px;
	uvs[2] = base - mid_offset * px;
	uvs[3] = base;
	vec3 cols[4];
	cols[0] = shade_color.rgb;
	cols[1] = mid_color.rgb;
	cols[2] = mid_color.rgb;
	cols[3] = fill_color.rgb;
	for (int i = 0; i < 4; i++) {
		vec2 uv = uvs[i];
		float a = 0.0;
		if (uv.x >= lo.x && uv.y >= lo.y && uv.x <= hi.x && uv.y <= hi.y) {
			a = texture(TEXTURE, uv).a;
		}
		c = over(c, cols[i], a);
	}
	// 自定义 fragment 里 COLOR 初值是「顶点/实例色 × 纹理采样」，纹理采样用的是未翻转的原始 UV；
	// 纸板剪影要完全重写颜色 + alpha，必须用 vertex 传下来的纯顶点色，不能再乘纹理 alpha
	COLOR = vec4(mix(c.rgb, vec3(1.0), hit_flash), c.a) * vertex_modulate;
}
";

	/// <summary>进程级 shader 缓存（全场一份）</summary>
	private static Shader _flash_shader;
	private static Shader _paper_shader;

	/// <summary>进程级 `.rbanim` 解析缓存（路径 → 文件；只读）</summary>
	private static readonly Dictionary<string, RbanimFile> _file_cache = new Dictionary<string, RbanimFile>(StringComparer.Ordinal);

	/// <summary>进程级 QuadMesh（单位正方形，中心在原点）</summary>
	private static readonly QuadMesh _quad_mesh = new QuadMesh { Size = new Vector2(1.0f, 1.0f) };

	private RbanimFile _file;
	private string _label = "ReanimView";
	private bool _ready;
	private int _track_count;

	private Dictionary<string, int> _track_by_name = null;
	private Dictionary<string, RbanimFile.Animation> _anim_by_name = null;

	/// <summary>同一份 .rbanim 的轨道名表 / 动画名表 / 图集页贴图：同场景多实例（植物三层）共享只读一份</summary>
	private sealed class SharedBakedMeta
	{
		public Dictionary<string, int> TrackByName;
		public Dictionary<string, RbanimFile.Animation> AnimByName;
		public Texture2D[] Pages;
	}

	private static readonly Dictionary<string, SharedBakedMeta> _shared_meta_cache = new Dictionary<string, SharedBakedMeta>(StringComparer.Ordinal);

	/// <summary>图集页贴图（下标 = page；没有图集/加载失败时为空）</summary>
	private Texture2D[] _page_textures = System.Array.Empty<Texture2D>();

	/// <summary>轨道 → 当前活跃 slot（没有画时 null）</summary>
	private Slot[] _track_live_slot = System.Array.Empty<Slot>();

	/// <summary>轨道当前是否在画（上次 render 的结果）</summary>
	private bool[] _track_shown = System.Array.Empty<bool>();

	/// <summary>CPU 侧镜像：轨道最近一次写入 MultiMesh 的实例变换 / 色 / UV / 实例色
	/// （无头模式下 MultiMesh 缓冲不可读；也供迁移期查询与探针核对）</summary>
	private Transform2D[] _mirror_xform = System.Array.Empty<Transform2D>();
	private Color[] _mirror_color = System.Array.Empty<Color>();
	private Color[] _mirror_uv = System.Array.Empty<Color>();

	/// <summary>轨道上次写的实例色（避免每帧重复 SetInstanceColor）</summary>
	private Color[] _track_color = System.Array.Empty<Color>();

	/// <summary>轨道上次写的 UV 矩形（page/tex 变化时更新 custom data）</summary>
	private Color[] _track_uv = System.Array.Empty<Color>();

	/// <summary>轨道上次写的页面键（>=0 图集页，<0 外部覆盖贴图）</summary>
	private int[] _track_page = System.Array.Empty<int>();

	/// <summary>轨道可见性策略：-1 跟动画，0 强制隐藏，1 强制显示</summary>
	private int[] _visibility_policy = System.Array.Empty<int>();

	/// <summary>是否整层强制隐藏（`hide_sprites()`）</summary>
	private bool _hide_all;

	/// <summary>轨道位置附加偏移（僵尸护甲回弹等；不改烘焙数据）</summary>
	private Vector2[] _track_offset = System.Array.Empty<Vector2>();
	private Color[] _track_modulate = System.Array.Empty<Color>();

	/// <summary>轨道贴图覆盖（非空时用外部贴图，UV 取整图）</summary>
	private Texture2D[] _override_textures = System.Array.Empty<Texture2D>();

	/// <summary>轨道所属闪白分组（植物 = 0；僵尸 body/helmet/shield = 0/1/2）</summary>
	private int[] _track_group = System.Array.Empty<int>();
	private int _group_count = 1;

	/// <summary>每组材质（命中闪白 / 裁剪 / 纸板剪影都写在这里）</summary>
	private readonly Dictionary<int, ShaderMaterial> _materials = new Dictionary<int, ShaderMaterial>();

	/// <summary>每组件当前 flash（0~1）</summary>
	private readonly Dictionary<int, float> _group_flash = new Dictionary<int, float>();

	/// <summary>z 段：delta → 段节点 + 该段内 (pageKey, group) → MultiMeshInstance2D</summary>
	private readonly Dictionary<int, Segment> _segments = new Dictionary<int, Segment>();

	/// <summary>轨道 → z delta（缺省 0 = 主段）</summary>
	private int[] _track_z = System.Array.Empty<int>();

	private float _clip_bottom = CLIP_OFF;
	private bool _paper_on;

	// ── 播放状态 ──────────────────────────────────────────────
	private RbanimFile.Animation _current;
	private string _current_name = "";
	private bool _playing;
	private bool _paused;
	private bool _loop;
	private float _rate = 1.0f;
	private bool _frozen;
	private double _time_pos;

	// ── 姿势混合 ──────────────────────────────────────────────
	private bool _posed;
	private float _blend_total;
	private float _blend_left;
	private Vector2[] _blend_pos = System.Array.Empty<Vector2>();
	private float[] _blend_rot = System.Array.Empty<float>();
	private Vector2[] _blend_scale = System.Array.Empty<Vector2>();
	private float[] _blend_skew = System.Array.Empty<float>();
	private Color[] _blend_mod = System.Array.Empty<Color>();
	private bool[] _blend_active = System.Array.Empty<bool>();

	/// <summary>一次非循环动画播完时触发（参数 = 动画名）</summary>
	public event Action<string> AnimationFinished;

	private sealed class Slot
	{
		public int SegmentZ;
		public int PageKey;
		public int Group;
		public MultiMeshInstance2D Node;
		public MultiMesh Mesh;
		public Texture2D Texture;
	}

	private sealed class Segment
	{
		public Node2D Root;
		public readonly Dictionary<long, Slot> Slots = new Dictionary<long, Slot>();
	}

	/// <summary>
	/// 把 R2GA 源场景路径映射到烘焙产物路径（`assets/reanim/.../X.scn` → `assets/reanim_baked/.../X.rbanim`）。
	/// 没有对应烘焙文件返回空串。
	/// </summary>
	public static string find_baked_path(string scene_path)
	{
		if (string.IsNullOrEmpty(scene_path) || !scene_path.StartsWith(SRC_PREFIX, StringComparison.Ordinal))
		{
			return "";
		}
		string rel = scene_path.Substring(SRC_PREFIX.Length);
		int dot = rel.LastIndexOf('.');
		if (dot >= 0)
		{
			rel = rel.Substring(0, dot);
		}
		string baked = BAKED_PREFIX + rel + ".rbanim";
		return Godot.FileAccess.FileExists(baked) ? baked : "";
	}

	/// <summary>按烘焙文件直接初始化</summary>
	public bool setup_baked(string baked_path, string label = "")
	{
		if (_ready)
		{
			return true;
		}
		if (!string.IsNullOrEmpty(label))
		{
			_label = label;
		}
		RbanimFile file = load_baked_file(baked_path);
		if (file == null)
		{
			Log.Error($"{_label}：读不到 rbanim（{baked_path}）");
			return false;
		}
		_file = file;
		_track_count = file.TrackNames.Count;
		if (!_shared_meta_cache.TryGetValue(baked_path, out SharedBakedMeta meta))
		{
			meta = new SharedBakedMeta
			{
				TrackByName = new Dictionary<string, int>(StringComparer.Ordinal),
				AnimByName = new Dictionary<string, RbanimFile.Animation>(StringComparer.Ordinal),
			};
			for (int i = 0; i < _track_count; i++)
			{
				string name = file.TrackNames[i];
				if (!meta.TrackByName.ContainsKey(name))
				{
					meta.TrackByName[name] = i;
				}
			}
			foreach (RbanimFile.Animation anim in file.Animations)
			{
				meta.AnimByName[anim.Name] = anim;
			}
			// 图集页贴图
			string base_path = baked_path.Substring(0, baked_path.Length - ".rbanim".Length);
			meta.Pages = new Texture2D[file.Pages.Count];
			for (int p = 0; p < file.Pages.Count; p++)
			{
				string page_path = $"{base_path}.atlas{p}.png";
				Texture2D tex = AssetRegistry.get_texture(page_path);
				if (tex == null)
				{
					Log.Error($"{_label}：读不到图集页 {page_path}");
					return false;
				}
				meta.Pages[p] = tex;
			}
			_shared_meta_cache[baked_path] = meta;
		}
		_track_by_name = meta.TrackByName;
		_anim_by_name = meta.AnimByName;
		_page_textures = meta.Pages;
		_track_live_slot = new Slot[_track_count];
		_track_shown = new bool[_track_count];
		_track_color = new Color[_track_count];
		_track_uv = new Color[_track_count];
		_track_page = new int[_track_count];
		_visibility_policy = new int[_track_count];
		_track_offset = new Vector2[_track_count];
		_track_modulate = new Color[_track_count];
		_override_textures = new Texture2D[_track_count];
		_track_group = new int[_track_count];
		_track_z = new int[_track_count];
		_mirror_xform = new Transform2D[_track_count];
		_mirror_color = new Color[_track_count];
		_mirror_uv = new Color[_track_count];
		_blend_pos = new Vector2[_track_count];
		_blend_rot = new float[_track_count];
		_blend_scale = new Vector2[_track_count];
		_blend_skew = new float[_track_count];
		_blend_mod = new Color[_track_count];
		_blend_active = new bool[_track_count];
		for (int i = 0; i < _track_count; i++)
		{
			_track_color[i] = new Color(1.0f, 1.0f, 1.0f, 1.0f);
			_track_uv[i] = new Color(0.0f, 0.0f, 1.0f, 1.0f);
			_track_page[i] = -999999;
			_visibility_policy[i] = -1;
			_track_group[i] = 0;
			_track_modulate[i] = Colors.White;
			_mirror_xform[i] = zero_transform();
			_mirror_color[i] = new Color(1.0f, 1.0f, 1.0f, 0.0f);
			_mirror_uv[i] = new Color(0.0f, 0.0f, 1.0f, 1.0f);
		}

		_ensure_segment(0);
		_ready = true;
		return true;
	}

	/// <summary>按 R2GA 源场景路径初始化（内部换算到烘焙文件）</summary>
	public bool setup_scene(string scene_path, string label = "")
	{
		string baked = find_baked_path(scene_path);
		if (baked == "")
		{
			Log.Error($"{_label}：没有对应的 rbanim 烘焙产物（{scene_path}）");
			return false;
		}
		return setup_baked(baked, label);
	}

	private static RbanimFile load_baked_file(string baked_path)
	{
		if (_file_cache.TryGetValue(baked_path, out RbanimFile cached))
		{
			return cached;
		}
		if (!Godot.FileAccess.FileExists(baked_path))
		{
			return null;
		}
		try
		{
			RbanimFile file = RbanimFile.Load(baked_path);
			_file_cache[baked_path] = file;
			return file;
		}
		catch (Exception ex)
		{
			Log.Error($"[ReanimView] 解析失败 {baked_path}：{ex.Message}");
			return null;
		}
	}

	public bool is_ready()
	{
		return _ready;
	}

	public int track_count()
	{
		return _track_count;
	}

	public int find_track(string track_name)
	{
		if (string.IsNullOrEmpty(track_name))
		{
			return -1;
		}
		return _track_by_name.TryGetValue(track_name, out int index) ? index : -1;
	}

	public bool has_track(string track_name)
	{
		return find_track(track_name) >= 0;
	}

	public string get_track_name(int track)
	{
		if (_file == null || track < 0 || track >= _track_count)
		{
			return "";
		}
		return _file.TrackNames[track];
	}

	public bool has_animation(string anim_name)
	{
		return !string.IsNullOrEmpty(anim_name) && _anim_by_name.ContainsKey(anim_name);
	}

	public string[] get_animation_names()
	{
		if (_file == null)
		{
			return System.Array.Empty<string>();
		}
		var names = new string[_file.Animations.Count];
		for (int i = 0; i < names.Length; i++)
		{
			names[i] = _file.Animations[i].Name;
		}
		return names;
	}

	public float get_animation_length(string anim_name)
	{
		if (string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			return -1.0f;
		}
		return anim.Length;
	}

	public float get_native_frame_rate(string anim_name)
	{
		if (string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			return ReanimAnimator.REANIM_NATIVE_FPS;
		}
		return anim.Fps > 0.0f ? anim.Fps : ReanimAnimator.REANIM_NATIVE_FPS;
	}

	public int get_frame_count(string anim_name)
	{
		if (string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			return 0;
		}
		return anim.FrameCount;
	}

	public float get_animation_step(string anim_name)
	{
		if (string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			return 0.0f;
		}
		return anim.Step;
	}

	/// <summary>把某段动画里亮的轨道名收进集合（旧 `_collect_visible` 口径：默认只认第 0 帧）</summary>
	public void collect_visible_tracks(string anim_name, bool all_keys, HashSet<string> into)
	{
		if (string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			return;
		}
		for (int track = 0; track < _track_count; track++)
		{
			string name = _file.TrackNames[track];
			if (all_keys)
			{
				for (int frame = 0; frame < anim.FrameCount; frame++)
				{
					if (anim.IsVisible(track, frame))
					{
						into.Add(name);
						break;
					}
				}
			}
			else if (anim.FrameCount > 0 && anim.IsVisible(track, 0))
			{
				into.Add(name);
			}
		}
	}

	/// <summary>某动画某时刻的源采样值（`_ground` 行走 / 挂点对齐用）</summary>
	public Vector2 sample_track_position(string anim_name, int track, float time)
	{
		if (_anim_by_name.TryGetValue(anim_name ?? "", out RbanimFile.Animation anim) && track >= 0 && track < _track_count)
		{
			return anim.SamplePosition(track, time);
		}
		return Vector2.Zero;
	}

	/// <summary>
	/// 某段动画的 `_ground` 轨道指标：`{distance, frames}`；没有时返回空字典（口径同旧
	/// `ReanimAnimator.get_ground_metrics`：首末关键帧 X 差 + 帧数）。
	/// </summary>
	public Godot.Collections.Dictionary get_ground_metrics(string anim_name)
	{
		if (string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			return new Godot.Collections.Dictionary();
		}
		int track = find_track(ReanimAnimator.GROUND_NODE_NAME);
		if (track < 0 || anim.FrameCount < 2)
		{
			return new Godot.Collections.Dictionary();
		}
		int last = anim.FrameCount - 1;
		float first_x = anim.PosX[track * anim.FrameCount];
		float last_x = anim.PosX[track * anim.FrameCount + last];
		float distance = last_x - first_x;
		if (Mathf.Abs(distance) < 0.001f)
		{
			return new Godot.Collections.Dictionary();
		}
		return new Godot.Collections.Dictionary { { "distance", distance }, { "frames", anim.FrameCount } };
	}

	// ── 播放控制 ──────────────────────────────────────────────

	/// <summary>
	/// 播放动画；语义对齐旧 `ReanimAnimator.play()`：
	///   · `speed &lt; 0` 从末帧倒放；`start_time &gt; 0` 按长度取模定位；
	///   · `blend_seconds &gt; 0` 时把切换前可见轨道的姿势混到新动画上；
	///   · 冻结期间换动作也保持不动（仍记下新 `speed`）。
	/// </summary>
	public bool play(string anim_name, bool loop = true, float speed = 1.0f, float start_time = 0.0f, float blend_seconds = 0.0f)
	{
		if (!_ready || string.IsNullOrEmpty(anim_name))
		{
			return false;
		}
		if (!_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			Log.Warn($"{_label}：没有动画 {anim_name}");
			return false;
		}
		_begin_blend(blend_seconds);
		_current = anim;
		_current_name = anim_name;
		_loop = loop;
		_rate = speed;
		_playing = true;
		_paused = false;
		_hide_all = false;
		_posed = true;
		double length = anim.Length;
		if (speed < 0.0f)
		{
			_time_pos = length;
		}
		else
		{
			_time_pos = 0.0;
		}
		if (start_time > 0.0f && length > 0.0)
		{
			_time_pos = Mathf.PosMod(start_time, (float)length);
		}
		render(true);
		return true;
	}

	/// <summary>播到第 0 帧后定格（卡面静态姿势）</summary>
	public bool play_static(string anim_name)
	{
		if (!play(anim_name, false, 1.0f, 0.0f, 0.0f))
		{
			return false;
		}
		_time_pos = 0.0;
		_playing = false;
		_paused = true;
		render(true);
		return true;
	}

	public void stop()
	{
		_playing = false;
		_paused = false;
		_current_name = "";
		_current = null;
		_hide_all = false;
		hide_all_instances();
	}

	public bool is_playing()
	{
		return _playing && !_paused;
	}

	public string get_current_animation()
	{
		return _current_name;
	}

	public float get_playback_position(string anim_name)
	{
		if (_current != null && _current_name == anim_name)
		{
			return (float)_time_pos;
		}
		return -1.0f;
	}

	/// <summary>把正在播的动画定位到指定秒（立刻重画）</summary>
	public void seek_animation(string anim_name, float seconds, bool update = true)
	{
		if (_current == null || _current_name != anim_name)
		{
			return;
		}
		double length = _current.Length;
		_time_pos = length > 0.0 ? Math.Clamp((double)seconds, 0.0, length) : 0.0;
		if (update)
		{
			render(true);
		}
	}

	/// <summary>把某段动画第 0 帧铺成底姿（不进入播放；之后 `play()` 也不混这一帧）</summary>
	public bool set_base_pose(string anim_name)
	{
		if (!_ready || string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim))
		{
			return false;
		}
		_current = anim;
		_current_name = "";
		_playing = false;
		_paused = false;
		_time_pos = 0.0;
		_hide_all = false;
		_posed = false;
		render(true);
		return true;
	}

	/// <summary>定格（被啃 / 冰封等）：只停推进，姿势与时间不动</summary>
	public void set_frozen(bool frozen)
	{
		_frozen = frozen;
	}

	public bool is_frozen()
	{
		return _frozen;
	}

	/// <summary>只改播放倍率、不动进度（负值 = 倒放）</summary>
	public void set_play_rate(float rate)
	{
		_rate = rate;
	}

	public float get_play_rate()
	{
		return _rate;
	}

	/// <summary>推进播放并刷新渲染；返回 true 表示这一帧刚播完（非循环）</summary>
	public bool advance(double delta)
	{
		if (!_ready || _current == null)
		{
			return false;
		}
		// 冻结 / 暂停且没有未完成的混合：时间与姿势都不会变，别每帧重写整棵 MultiMesh
		if ((!_playing || _paused || _frozen) && !(_blend_total > 0.0f && delta > 0.0))
		{
			return false;
		}
		bool finished = false;
		if (_playing && !_paused && !_frozen)
		{
			double length = _current.Length;
			double next = _time_pos + delta * _rate;
			if (length <= 0.0)
			{
				next = 0.0;
			}
			else if (_loop)
			{
				next %= length;
				if (next < 0.0)
				{
					next += length;
				}
			}
			else if (_rate >= 0.0f)
			{
				if (next >= length)
				{
					next = length;
					_playing = false;
					finished = true;
				}
			}
			else if (next <= 0.0)
			{
				next = 0.0;
				_playing = false;
				finished = true;
			}
			_time_pos = next;
		}
		if (_blend_total > 0.0f && delta > 0.0)
		{
			_blend_left = Mathf.Max(_blend_left - (float)delta, 0.0f);
		}
		render(false);
		_clear_finished_blend();
		if (finished)
		{
			_playing = false;
			AnimationFinished?.Invoke(_current_name);
		}
		return finished;
	}

	// ── 渲染扩展 ──────────────────────────────────────────────

	/// <summary>整层强制隐藏（眨眼叠层收尾用）；下一次 `play()` 自动恢复</summary>
	public void hide_sprites()
	{
		_hide_all = true;
		hide_all_instances();
	}

	public void hide_all_instances()
	{
		for (int track = 0; track < _track_count; track++)
		{
			Slot slot = _track_live_slot[track];
			if (slot != null && _track_shown[track])
			{
				write_instance(slot, track, zero_transform(), new Color(1.0f, 1.0f, 1.0f, 0.0f));
				_track_shown[track] = false;
			}
			_track_live_slot[track] = null;
		}
	}

	/// <summary>轨道可见性策略：-1 跟动画，0 强制隐藏，1 强制显示（强制显示也不画无贴图轨道）</summary>
	public void set_track_visibility_policy(int track, int policy)
	{
		if (track < 0 || track >= _track_count)
		{
			return;
		}
		_visibility_policy[track] = policy;
	}

	/// <summary>按轨道名设置可见性策略；轨道不存在返回 false</summary>
	public bool set_track_visibility_policy(string track_name, int policy)
	{
		int track = find_track(track_name);
		if (track < 0)
		{
			return false;
		}
		_visibility_policy[track] = policy;
		return true;
	}

	public int get_track_visibility_policy(int track)
	{
		return track >= 0 && track < _track_count ? _visibility_policy[track] : -1;
	}

	/// <summary>
	/// 轨道 z 分段：`delta != 0` 的轨道挪到独立 z 段（段节点 `ZIndex = delta`），
	/// `delta == 0` 并回主段。实例下标始终 = 轨道下标，所以并回主段不用重排。
	/// </summary>
	public bool set_sprite_z(string track_name, int delta)
	{
		int track = find_track(track_name);
		if (track < 0)
		{
			return false;
		}
		if (_track_z[track] == delta && _segments.ContainsKey(delta))
		{
			return true;
		}
		_track_z[track] = delta;
		_ensure_segment(delta);
		// 下一帧重画时按新 z 段重新落 slot；立刻画一次保证状态同步
		if (_ready && _current != null)
		{
			render_track_force(track);
		}
		return true;
	}

	public int get_sprite_z(string track_name)
	{
		int track = find_track(track_name);
		return track >= 0 ? _track_z[track] : 0;
	}

	/// <summary>轨道所属闪白分组（0 = 主体；僵尸可设 1 头盔 / 2 盾牌）；只影响材质分组</summary>
	public void set_track_group(int track, int group, int group_count = 0)
	{
		if (track < 0 || track >= _track_count)
		{
			return;
		}
		_track_group[track] = Math.Max(group, 0);
		if (group_count > _group_count)
		{
			_group_count = group_count;
		}
		if (_ready && _current != null)
		{
			render_track_force(track);
		}
	}

	public void set_group_flash(int group, float amount)
	{
		_group_flash[group] = Mathf.Clamp(amount, 0.0f, 1.0f);
		if (_materials.TryGetValue(group, out ShaderMaterial material))
		{
			material.SetShaderParameter(FLASH_PARAM, _group_flash[group]);
		}
	}

	/// <summary>整层闪白（所有分组一起）</summary>
	public void set_flash(float amount)
	{
		float clamped = Mathf.Clamp(amount, 0.0f, 1.0f);
		for (int group = 0; group < _group_count; group++)
		{
			_group_flash[group] = clamped;
			if (_materials.TryGetValue(group, out ShaderMaterial material))
			{
				material.SetShaderParameter(FLASH_PARAM, clamped);
			}
		}
	}

	public float get_group_flash(int group)
	{
		return _group_flash.TryGetValue(group, out float value) ? value : 0.0f;
	}

	/// <summary>某轨道当前生效的白闪强度（按其所属闪白分组）</summary>
	public float get_track_flash(int track)
	{
		if (track < 0 || track >= _track_count)
		{
			return 0.0f;
		}
		return get_group_flash(_track_group[track]);
	}

	/// <summary>出土裁剪世界 y（`CLIP_OFF` = 不裁）</summary>
	public void set_clip_bottom(float world_bottom)
	{
		_clip_bottom = world_bottom;
		foreach (ShaderMaterial material in _materials.Values)
		{
			material.SetShaderParameter(CLIP_PARAM, _clip_bottom);
		}
	}

	public float get_clip_bottom()
	{
		return _clip_bottom;
	}

	/// <summary>纸板剪影开关（我是僵尸植物盘）</summary>
	public void set_paper_filter(bool on)
	{
		if (_paper_on == on)
		{
			return;
		}
		_paper_on = on;
		foreach (var pair in _materials)
		{
			ShaderMaterial material = pair.Value;
			material.Shader = on ? get_paper_shader() : get_flash_shader();
			float flash = _group_flash.TryGetValue(pair.Key, out float value) ? value : 0.0f;
			material.SetShaderParameter(FLASH_PARAM, flash);
			material.SetShaderParameter(CLIP_PARAM, _clip_bottom);
		}
	}

	public bool is_paper_filter()
	{
		return _paper_on;
	}

	/// <summary>轨道贴图覆盖（传 null = 恢复烘焙贴图）；外部贴图整图绘制、不进图集</summary>
	public bool set_track_texture_override(int track, Texture2D texture)
	{
		if (track < 0 || track >= _track_count)
		{
			return false;
		}
		if (_override_textures[track] == texture)
		{
			return true;
		}
		_override_textures[track] = texture;
		_track_page[track] = -999999;
		if (_ready && _current != null)
		{
			render_track_force(track);
		}
		return true;
	}

	/// <summary>撤掉贴图覆盖，回烘焙图集里的原图</summary>
	public bool clear_track_texture_override(int track)
	{
		if (track < 0 || track >= _track_count)
		{
			return false;
		}
		if (_override_textures[track] == null)
		{
			return true;
		}
		_override_textures[track] = null;
		_track_page[track] = -999999;
		if (_ready && _current != null)
		{
			render_track_force(track);
		}
		return true;
	}

	/// <summary>轨道额外染色（乘在采样 self_modulate 上；玉米加农炮闪光等用）</summary>
	public void set_track_modulate(int track, Color color)
	{
		if (track < 0 || track >= _track_count)
		{
			return;
		}
		_track_modulate[track] = color;
	}

	/// <summary>清掉可见性策略（回到跟动画）</summary>
	public void clear_track_visibility_policy(int track)
	{
		if (track >= 0 && track < _track_count)
		{
			_visibility_policy[track] = -1;
		}
	}

	public bool set_sprite_texture_override(string track_name, Texture2D texture)
	{
		int track = find_track(track_name);
		if (track < 0)
		{
			return false;
		}
		return set_track_texture_override(track, texture);
	}

	/// <summary>轨道位置附加偏移（不写回烘焙数据；`set_hit_recoil` 等用）</summary>
	public void set_track_offset(int track, Vector2 offset)
	{
		if (track < 0 || track >= _track_count)
		{
			return;
		}
		_track_offset[track] = offset;
	}

	public void set_sprite_offset(string track_name, Vector2 offset)
	{
		int track = find_track(track_name);
		if (track >= 0)
		{
			_track_offset[track] = offset;
		}
	}

	// ── 查询（给旧 Sprite2D 接口迁移 / 探针用）─────────────────

	/// <summary>某轨道在某时刻按当前策略是否应可见（不看有没有贴图；旧 `Sprite2D.Visible` 口径）</summary>
	public bool resolve_track_visible_raw(int track, float time)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count || _hide_all)
		{
			return false;
		}
		if (_visibility_policy[track] == 0)
		{
			return false;
		}
		return _visibility_policy[track] == 1 || _current.IsVisible(track, _current.DiscreteFrame(time));
	}

	/// <summary>某轨道某时刻实际画的源贴图路径（烘焙图集里记录的源图；无贴图返回空串）</summary>
	public string get_track_source_path(int track, float time)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count)
		{
			return "";
		}
		if (_override_textures[track] != null)
		{
			return _override_textures[track].ResourcePath;
		}
		ushort index = _current.SampleTextureIndex(track, time);
		if (index == RbanimFile.NoTexture || index >= _file.Textures.Count)
		{
			return "";
		}
		return _file.Textures[index].SourcePath;
	}

	/// <summary>轨道额外染色（未设置时为白色）</summary>
	public Color get_track_modulate(int track)
	{
		return track >= 0 && track < _track_count ? _track_modulate[track] : Colors.White;
	}

	/// <summary>某轨道在某时刻按当前策略是否应当画</summary>
	public bool resolve_track_visible(int track, float time)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count || _hide_all)
		{
			return false;
		}
		if (_visibility_policy[track] == 0)
		{
			return false;
		}
		bool visible = _visibility_policy[track] == 1 || _current.IsVisible(track, _current.DiscreteFrame(time));
		if (!visible)
		{
			return false;
		}
		if (_override_textures[track] != null)
		{
			return true;
		}
		return _current.GetTextureIndex(track, _current.DiscreteFrame(time)) != RbanimFile.NoTexture;
	}

	/// <summary>轨道当前采样位置（未加 offset）</summary>
	public Vector2 sample_position(int track, float time)
	{
		return _current != null && track >= 0 && track < _track_count ? _current.SamplePosition(track, time) : Vector2.Zero;
	}

	public float sample_rotation(int track, float time)
	{
		return _current != null && track >= 0 && track < _track_count ? _current.SampleRotation(track, time) : 0.0f;
	}

	public Vector2 sample_scale(int track, float time)
	{
		return _current != null && track >= 0 && track < _track_count ? _current.SampleScale(track, time) : Vector2.One;
	}

	public float sample_skew(int track, float time)
	{
		return _current != null && track >= 0 && track < _track_count ? _current.SampleSkew(track, time) : 0.0f;
	}

	public Color sample_modulate(int track, float time)
	{
		return _current != null && track >= 0 && track < _track_count ? _current.SampleModulate(track, time) : Colors.White;
	}

	public Texture2D get_track_texture(int track, float time)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count)
		{
			return null;
		}
		if (_override_textures[track] != null)
		{
			return _override_textures[track];
		}
		ushort index = _current.SampleTextureIndex(track, time);
		if (index == RbanimFile.NoTexture || index >= _file.Textures.Count)
		{
			return null;
		}
		int page = _file.Textures[index].Page;
		return page >= 0 && page < _page_textures.Length ? _page_textures[page] : null;
	}

	/// <summary>某轨道在某时刻的节点局部变换（= 旧 Sprite2D 的 Position/Rotation/Scale/Skew 合成）</summary>
	public Transform2D sample_node_transform(int track, float time)
	{
		if (_current == null || track < 0 || track >= _track_count)
		{
			return Transform2D.Identity;
		}
		Vector2 pos = _current.SamplePosition(track, time) + _track_offset[track];
		float rot = _current.SampleRotation(track, time);
		Vector2 scale = _current.SampleScale(track, time);
		float skew = _current.SampleSkew(track, time);
		return new Transform2D(rot, scale, skew, pos);
	}

	/// <summary>某轨道当前时刻的本地节点变换（含 offset）</summary>
	public Transform2D sample_current_transform(int track)
	{
		return sample_node_transform(track, _current != null ? (float)_time_pos : 0.0f);
	}

	/// <summary>指定动画某时刻的节点变换（不含 offset；`frame0` 基准姿势读取用）</summary>
	public Transform2D sample_anim_transform(string anim_name, int track, float time)
	{
		if (string.IsNullOrEmpty(anim_name) || !_anim_by_name.TryGetValue(anim_name, out RbanimFile.Animation anim)
				|| track < 0 || track >= _track_count)
		{
			return Transform2D.Identity;
		}
		return new Transform2D(
				anim.SampleRotation(track, time),
				anim.SampleScale(track, time),
				anim.SampleSkew(track, time),
				anim.SamplePosition(track, time));
	}

	/// <summary>某轨道当前时刻的贴图中心（本节点本地坐标 = 旧 `Sprite2D.Transform * (texSize * 0.5)`）</summary>
	public Vector2 sample_current_center(int track)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count)
		{
			return Vector2.Zero;
		}
		Vector2 tex_size;
		if (_override_textures[track] != null)
		{
			tex_size = _override_textures[track].GetSize();
		}
		else
		{
			ushort index = _current.SampleTextureIndex(track, (float)_time_pos);
			if (index == RbanimFile.NoTexture || index >= _file.Textures.Count)
			{
				return Vector2.Zero;
			}
			RbanimFile.TextureEntry entry = _file.Textures[index];
			tex_size = new Vector2(entry.Width, entry.Height);
		}
		return sample_current_transform(track) * (tex_size * 0.5f);
	}

	/// <summary>某轨道节点原点当前的世界坐标（旧 `sprite.GlobalPosition` 口径）</summary>
	public Vector2 sample_global_position(int track)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count)
		{
			return GlobalPosition;
		}
		return GlobalTransform * sample_current_transform(track).Origin;
	}

	/// <summary>某轨道当前贴图尺寸（含覆盖；无贴图返回 0）</summary>
	public Vector2 get_current_track_size(int track)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count)
		{
			return Vector2.Zero;
		}
		if (_override_textures[track] != null)
		{
			return _override_textures[track].GetSize();
		}
		ushort index = _current.SampleTextureIndex(track, (float)_time_pos);
		if (index == RbanimFile.NoTexture || index >= _file.Textures.Count)
		{
			return Vector2.Zero;
		}
		RbanimFile.TextureEntry entry = _file.Textures[index];
		return new Vector2(entry.Width, entry.Height);
	}

	/// <summary>某轨道当前实际用的贴图（含覆盖；无贴图 / 无动画返回 null）</summary>
	public Texture2D get_current_track_texture(int track)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count)
		{
			return null;
		}
		return get_track_texture(track, (float)_time_pos);
	}

	public float get_current_time()
	{
		return _current != null ? (float)_time_pos : 0.0f;
	}

	/// <summary>探针用：某轨道的 MultiMeshInstance2D 及其实例变换（未画时返回 null）</summary>
	public MultiMeshInstance2D debug_get_instance_node(int track, out int instance_index, out Transform2D instance_transform)
	{
		instance_index = track;
		instance_transform = Transform2D.Identity;
		if (track < 0 || track >= _track_count)
		{
			return null;
		}
		Slot slot = _track_live_slot[track];
		if (slot == null || !_track_shown[track])
		{
			return null;
		}
		instance_transform = _mirror_xform[track];
		return slot.Node;
	}

	public Color debug_get_instance_custom(int track)
	{
		return track >= 0 && track < _track_count && _track_shown[track] ? _mirror_uv[track] : new Color(0.0f, 0.0f, 1.0f, 1.0f);
	}

	public Color debug_get_instance_color(int track)
	{
		return track >= 0 && track < _track_count && _track_shown[track] ? _mirror_color[track] : new Color(1.0f, 1.0f, 1.0f, 0.0f);
	}

	/// <summary>探针用：轨道当前落在哪个 z 段</summary>
	public int debug_get_segment_z(int track)
	{
		Slot slot = _track_live_slot[track];
		return slot != null ? slot.SegmentZ : _track_z[track];
	}

	public int debug_segment_count()
	{
		return _segments.Count;
	}

	public int debug_instance_count_for_segment(int delta)
	{
		if (!_segments.TryGetValue(delta, out Segment segment) || segment.Slots.Count == 0)
		{
			return 0;
		}
		int count = 0;
		foreach (Slot slot in segment.Slots.Values)
		{
			count += slot.Mesh.InstanceCount;
		}
		return count;
	}

	// ── 内部：渲染 ──────────────────────────────────────────────

	private static Shader get_flash_shader()
	{
		if (_flash_shader == null)
		{
			_flash_shader = new Shader();
			_flash_shader.Code = RBANIM_SHADER;
		}
		return _flash_shader;
	}

	private static Shader get_paper_shader()
	{
		if (_paper_shader == null)
		{
			_paper_shader = new Shader();
			_paper_shader.Code = RBANIM_PAPER_SHADER;
		}
		return _paper_shader;
	}

	private ShaderMaterial get_group_material(int group)
	{
		if (_materials.TryGetValue(group, out ShaderMaterial existing))
		{
			return existing;
		}
		var material = new ShaderMaterial();
		material.Shader = _paper_on ? get_paper_shader() : get_flash_shader();
		float flash = _group_flash.TryGetValue(group, out float value) ? value : 0.0f;
		material.SetShaderParameter(FLASH_PARAM, flash);
		material.SetShaderParameter(CLIP_PARAM, _clip_bottom);
		_materials[group] = material;
		return material;
	}

	private Segment _ensure_segment(int delta)
	{
		if (_segments.TryGetValue(delta, out Segment existing))
		{
			return existing;
		}
		var root = new Node2D { Name = $"Seg{delta}", ZIndex = delta };
		AddChild(root);
		var segment = new Segment { Root = root };
		_segments[delta] = segment;
		return segment;
	}

	private static long slot_key(int page_key, int group)
	{
		return ((long)page_key << 32) ^ (uint)group;
	}

	private Slot _ensure_slot(int segment_delta, int page_key, int group, out bool created)
	{
		Segment segment = _ensure_segment(segment_delta);
		long key = slot_key(page_key, group);
		Texture2D texture;
		if (page_key >= 0)
		{
			texture = page_key < _page_textures.Length ? _page_textures[page_key] : null;
		}
		else
		{
			int override_track = -2 - page_key;
			texture = override_track >= 0 && override_track < _override_textures.Length ? _override_textures[override_track] : null;
		}
		if (segment.Slots.TryGetValue(key, out Slot existing))
		{
			// 覆盖贴图可能被换成另一张：同一个 slot 不换节点，只换 Texture
			if (texture != null && existing.Texture != texture)
			{
				existing.Texture = texture;
				existing.Node.Texture = texture;
			}
			created = false;
			return existing;
		}
		if (texture == null)
		{
			created = false;
			return null;
		}
		var multimesh = new MultiMesh
		{
			TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
			UseColors = true,
			UseCustomData = true,
			Mesh = _quad_mesh,
			InstanceCount = _track_count,
		};
		var node = new MultiMeshInstance2D
		{
			Name = $"MM{page_key}_{group}",
			Multimesh = multimesh,
			Texture = texture,
			Material = get_group_material(group),
		};
		segment.Root.AddChild(node);
		// 全部实例先缩成 0 尺寸，画到谁再写谁
		Transform2D zero = zero_transform();
		Color clear = new Color(1.0f, 1.0f, 1.0f, 0.0f);
		for (int i = 0; i < _track_count; i++)
		{
			multimesh.SetInstanceTransform2D(i, zero);
			multimesh.SetInstanceColor(i, clear);
			multimesh.SetInstanceCustomData(i, new Color(0.0f, 0.0f, 1.0f, 1.0f));
		}
		var slot = new Slot
		{
			SegmentZ = segment_delta,
			PageKey = page_key,
			Group = group,
			Node = node,
			Mesh = multimesh,
			Texture = texture,
		};
		segment.Slots[key] = slot;
		created = true;
		return slot;
	}

	private static Transform2D zero_transform()
	{
		return new Transform2D(0.0f, Vector2.Zero, 0.0f, Vector2.Zero);
	}

	private void write_instance(Slot slot, int track, Transform2D xform, Color color)
	{
		slot.Mesh.SetInstanceTransform2D(track, xform);
		slot.Mesh.SetInstanceColor(track, color);
		if (debug_mirror)
		{
			_mirror_xform[track] = xform;
			_mirror_color[track] = color;
		}
	}

	private void render(bool force)
	{
		if (!_ready || _current == null)
		{
			return;
		}
		RbanimFile.Animation anim = _current;
		float time = (float)_time_pos;
		float u = anim.FrameCoord(time);
		int f0 = (int)MathF.Floor(u);
		int f1 = Math.Min(f0 + 1, anim.FrameCount - 1);
		float w = u - f0;
		int disc = anim.DiscreteFrame(time);
		int bytes_per_track = (anim.FrameCount + 7) >> 3;
		int frame_count = anim.FrameCount;
		bool has_mod = anim.HasModulate;

		for (int track = 0; track < _track_count; track++)
		{
			bool hidden = _hide_all || _visibility_policy[track] == 0;
			Texture2D override_tex = _override_textures[track];
			ushort tex_index = RbanimFile.NoTexture;
			bool visible;
			if (hidden)
			{
				visible = false;
			}
			else
			{
				if (override_tex == null)
				{
					tex_index = anim.TexIndex[track * frame_count + disc];
					if (tex_index == RbanimFile.NoTexture)
					{
						visible = false;
					}
					else
					{
						visible = _visibility_policy[track] == 1
								|| (anim.VisibleBits[track * bytes_per_track + (disc >> 3)] & (1 << (disc & 7))) != 0;
					}
				}
				else
				{
					visible = true;
				}
			}

			if (!visible)
			{
				if (_track_shown[track])
				{
					Slot old_slot = _track_live_slot[track];
					if (old_slot != null)
					{
						write_instance(old_slot, track, zero_transform(), new Color(1.0f, 1.0f, 1.0f, 0.0f));
					}
					_track_shown[track] = false;
				}
				continue;
			}

			int page_key;
			Color uv_rect;
			Vector2 tex_size;
			if (override_tex != null)
			{
				page_key = -2 - track;
				uv_rect = new Color(0.0f, 0.0f, 1.0f, 1.0f);
				tex_size = override_tex.GetSize();
			}
			else
			{
				RbanimFile.TextureEntry entry = _file.Textures[tex_index];
				page_key = entry.Page;
				uv_rect = texture_uv_rect(entry, page_key);
				tex_size = new Vector2(entry.Width, entry.Height);
			}

			int group = Math.Clamp(_track_group[track], 0, Math.Max(_group_count - 1, 0));
			int delta = _track_z[track];
			Slot slot = null;
			bool moved_slot = false;
			if (_track_page[track] == page_key && _track_live_slot[track] != null
					&& _track_live_slot[track].SegmentZ == delta && _track_live_slot[track].Group == group)
			{
				slot = _track_live_slot[track];
			}
			else
			{
				// 换页面 / 换组 / 换 z 段：先把旧 slot 的实例清掉
				Slot old_slot = _track_live_slot[track];
				if (old_slot != null && _track_shown[track])
				{
					write_instance(old_slot, track, zero_transform(), new Color(1.0f, 1.0f, 1.0f, 0.0f));
					_track_shown[track] = false;
				}
				slot = _ensure_slot(delta, page_key, group, out bool created);
				if (slot == null)
				{
					continue;
				}
				_track_live_slot[track] = slot;
				_track_page[track] = page_key;
				moved_slot = true;
			}
			if (moved_slot || _track_uv[track] != uv_rect)
			{
				slot.Mesh.SetInstanceCustomData(track, uv_rect);
				_track_uv[track] = uv_rect;
				if (debug_mirror)
				{
					_mirror_uv[track] = uv_rect;
				}
			}

			// 采样（SoA 直接取帧；旋转 / 倾斜按原版 FloatLerp 线性插值）
			int i0 = track * frame_count + f0;
			int i1 = track * frame_count + f1;
			float px = anim.PosX[i0] + (anim.PosX[i1] - anim.PosX[i0]) * w;
			float py = anim.PosY[i0] + (anim.PosY[i1] - anim.PosY[i0]) * w;
			float rot = anim.Rot[i0] + (anim.Rot[i1] - anim.Rot[i0]) * w;
			float sx = anim.ScaleX[i0] + (anim.ScaleX[i1] - anim.ScaleX[i0]) * w;
			float sy = anim.ScaleY[i0] + (anim.ScaleY[i1] - anim.ScaleY[i0]) * w;
			float skew = anim.Skew[i0] + (anim.Skew[i1] - anim.Skew[i0]) * w;
			Color mod;
			if (has_mod)
			{
				mod = new Color(
						anim.ModR[i0] + (anim.ModR[i1] - anim.ModR[i0]) * w,
						anim.ModG[i0] + (anim.ModG[i1] - anim.ModG[i0]) * w,
						anim.ModB[i0] + (anim.ModB[i1] - anim.ModB[i0]) * w,
						anim.ModA[i0] + (anim.ModA[i1] - anim.ModA[i0]) * w);
			}
			else
			{
				mod = Colors.White;
			}

			// 混合：把新动画姿势往起点拉（与旧 `_apply_blend` 同口径，混合结束点乘完为 1）
			if (_blend_total > 0.0f && _blend_active[track])
			{
				float weight = 1.0f - _blend_left / _blend_total;
				px = _blend_pos[track].X + (px - _blend_pos[track].X) * weight;
				py = _blend_pos[track].Y + (py - _blend_pos[track].Y) * weight;
				rot = blend_angle(_blend_rot[track], rot, weight);
				sx = _blend_scale[track].X + (sx - _blend_scale[track].X) * weight;
				sy = _blend_scale[track].Y + (sy - _blend_scale[track].Y) * weight;
				skew = blend_angle(_blend_skew[track], skew, weight);
				mod = _blend_mod[track].Lerp(mod, weight);
			}

			mod *= _track_modulate[track];
			Vector2 pos = new Vector2(px, py) + _track_offset[track];
			Transform2D node_xform = new Transform2D(rot, new Vector2(sx, sy), skew, pos);
			// QuadMesh 中心在原点：把单位方块 [−0.5, 0.5]² 铺成 [0, w]×[0, h]（旧 Sprite2D centered=false）
			var quad_local = new Transform2D(0.0f, tex_size, 0.0f, tex_size * 0.5f);
			Transform2D instance_xform = node_xform * quad_local;
			slot.Mesh.SetInstanceTransform2D(track, instance_xform);
			if (debug_mirror)
			{
				_mirror_xform[track] = instance_xform;
				_mirror_color[track] = mod;
			}
			if (force || _track_color[track] != mod)
			{
				slot.Mesh.SetInstanceColor(track, mod);
				_track_color[track] = mod;
			}
			_track_shown[track] = true;
		}
	}

	/// <summary>只刷新一条轨道（改 z / 改贴图 / 改组等低频操作后立即同步）</summary>
	private void render_track_force(int track)
	{
		if (!_ready || _current == null || track < 0 || track >= _track_count)
		{
			return;
		}
		// 停掉该轨道的旧 slot，然后走整帧渲染（成本只在低频变更路径上）
		Slot old_slot = _track_live_slot[track];
		if (old_slot != null && _track_shown[track])
		{
			write_instance(old_slot, track, zero_transform(), new Color(1.0f, 1.0f, 1.0f, 0.0f));
			_track_shown[track] = false;
		}
		_track_page[track] = -999999;
		render(true);
	}

	private Color texture_uv_rect(RbanimFile.TextureEntry entry, int page)
	{
		if (page < 0 || page >= _file.Pages.Count)
		{
			return new Color(0.0f, 0.0f, 1.0f, 1.0f);
		}
		RbanimFile.Page p = _file.Pages[page];
		float pw = Math.Max(p.Width, 1);
		float ph = Math.Max(p.Height, 1);
		return new Color(entry.X / pw, entry.Y / ph, entry.Width / pw, entry.Height / ph);
	}

	
	// ── 内部：混合 ──────────────────────────────────────────────

	private void _begin_blend(float seconds)
	{
		for (int track = 0; track < _track_count; track++)
		{
			_blend_active[track] = false;
		}
		_blend_total = 0.0f;
		_blend_left = 0.0f;
		if (seconds <= 0.0f || !_posed || _current == null)
		{
			return;
		}
		float time = (float)_time_pos;
		int ground_track = find_track(ReanimAnimator.GROUND_NODE_NAME);
		for (int track = 0; track < _track_count; track++)
		{
			if (track == ground_track || !_track_shown[track])
			{
				continue;
			}
			_blend_active[track] = true;
			// 从当前画面抓起点：直接采样当前动画的当前时刻（偏移量不进混合，render 里最后再加）
			_blend_pos[track] = _current.SamplePosition(track, time);
			_blend_rot[track] = _current.SampleRotation(track, time);
			_blend_scale[track] = _current.SampleScale(track, time);
			_blend_skew[track] = _current.SampleSkew(track, time);
			_blend_mod[track] = _current.SampleModulate(track, time);
		}
		_blend_total = seconds;
		_blend_left = seconds;
	}

	private void _clear_finished_blend()
	{
		if (_blend_total <= 0.0f || _blend_left > 0.0f)
		{
			return;
		}
		for (int track = 0; track < _track_count; track++)
		{
			_blend_active[track] = false;
		}
		_blend_total = 0.0f;
	}

	/// <summary>角度混最短弧（旧 `_blend_angle` 同口径）</summary>
	private static float blend_angle(float from, float to, float weight)
	{
		float delta = Mathf.Wrap(from - to, -Mathf.Pi, Mathf.Pi);
		return to + delta * (1.0f - weight);
	}
}