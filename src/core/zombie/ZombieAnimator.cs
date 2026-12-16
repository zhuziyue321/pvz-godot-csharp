using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;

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
	public const string FLAG_POLE_SCENE = "res://assets/reanim/zombies/zombie_flagpole/Zombie_flagpole.scn";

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
	public Godot.Collections.Array<GodotDictionary> _attachments = new Godot.Collections.Array<GodotDictionary> {  };

	/// <summary>
	/// 本实例的旗杆节点（`install_flag_pole()` 之后才有，重复调用直接忽略）
	/// </summary>
	private Node2D _flag_pole = null;

	/// <summary>
	/// 节点名 → `Sprite2D`（遮罩 / 覆盖 / 附件都按 track 名找）
	/// </summary>
	private HashSet<string> _sprite_cache = new HashSet<string>();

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
	/// 回弹是否非零：全 0 时 `_apply_hit_recoil()` 直接返回，不再每帧走一遍精灵树
	/// </summary>
	private bool _recoil_nonzero = false;

	/// <summary>
	/// 回弹用的精灵表与各自的 render group（`_setup_hit_flash()` 建一次，帧循环不再遍历节点树 / 拼名字）
	/// </summary>
	private List<string> _recoil_sprites = new List<string>();

	/// <summary>视图后端：`_recoil_sprites` 对应的轨道下标 / 分组号，避免每帧查字典</summary>
	private int[] _recoil_track_indices = System.Array.Empty<int>();
	private byte[] _recoil_group_ids = System.Array.Empty<byte>();
	private bool _recoil_applied = false;

	private StringName[] _recoil_groups = System.Array.Empty<StringName>();
	private List<StringName> _recoil_groups_build = new List<StringName>();

	/// <summary>
	/// 出土裁剪线（世界 y）：像素画到这条线以下就 discard（原版 `DrawReanim()` 的 `g-&gt;SetClipRect`）
	/// </summary>
	private float _clip_bottom = CLIP_OFF;

	/// <summary>
	/// 本实例的隐藏 / 强制显示前缀（与基类里 `set_visibility_mask()` 存的那份同步）
	///
	/// 基类的那两个数组是私有成员，运行时追加（掉头 / 掉胳膊 / 进泳池挂鸭子圈）要在这里维护一份，
	/// 每次变更整表回灌给 `set_visibility_mask()`，语义与源版「直接 append 基类数组」一致。
	/// </summary>
	private List<string> _mask_hidden = new List<string>();

	private List<string> _mask_shown = new List<string>();

	/// <summary>
	/// [method add_temp_hidden_prefixes] 加进去的那几条（收场时只撤自己加的）
	/// </summary>
	private List<string> _temp_hidden = new List<string>();

	/// <summary>
	/// 实例化并挂上动画场景（含部件遮罩）；失败返回 false
	/// </summary>
	public bool setup(ZombieDef def)
	{
		if (def == null)
		{
			Log.Error("ZombieAnimator：僵尸定义为空，无法建立动画");
			return false;
		}
		if (def.scene_path == "")
		{
			Log.Error($"ZombieAnimator：僵尸 {def.id} 没有动画场景路径");
			return false;
		}
		if (!_setup_scene(def.scene_path, "ZombieAnimator", true))
		{
			return false;
		}
		// 原版 `Zombie::GetDrawPos()` 绕 reanim 的脚底 `(30,120)` 缩放（`30 - 30s` / `120 - 120s` 的补偿），
		// 不是植物的格子底边中点。小小大僵尸的 0.5 倍靠这一条脚底不动。
		set_draw_pivot(new Vector2(30.0f, 120.0f));
		// 原版 `Zombie::AnimateZombie()`：镜像时 `anOffsetX += 90 * mScaleZombie`。
		// 受击框 / 啃食框按 `mWidth(120) - x - w` 镜像（轴在 x=60），画面必须同步右移 90 才不脱框
		mirror_shift_x = 90.0f;
		_apply_body_transform();
		definition = def;
		_sprite_cache.Clear();
		foreach (string track_name in _all_track_names())
		{
			_sprite_cache.Add(track_name);
		}
		_mask_hidden = new List<string>(_to_text_list(def.hidden_prefixes));
		_mask_shown = new List<string>(_to_text_list(def.shown_prefixes));
		_temp_hidden.Clear();
		set_visibility_mask(_mask_hidden.ToArray(), _mask_shown.ToArray());
		_setup_hit_flash();
		// 护盾出生贴图：模组可以给自己的盾种登记「装配时就套第 1 档」（如电视版垃圾桶）。
		// 放在动画器装配里而不是 `Zombie.setup()`：预览 / 图鉴 / 卡面只建 animator，不建真 `Zombie`。
		ZombieParticles.apply_spawn_gear(this, def.shield_kind);
		return true;
	}

	/// <summary>
	/// 追加默认隐藏的部件前缀并立即生效：掉头 / 掉胳膊这类运行时变化用
	///
	/// 与 `ZombieDef.hidden_prefixes` 的静态遮罩并存；`shown` 仍然优先
	/// （原版 `ReanimShowPrefix(..., RENDER_GROUP_HIDDEN)` 与 `SetupReanimLayers()` 也是两层）。
	/// </summary>
	public void add_hidden_prefixes(Godot.Collections.Array<StringName> prefixes)
	{
		foreach (StringName prefix in prefixes)
		{
			string text = prefix.ToString();
			if (_mask_hidden.Contains(text))
			{
				continue;
			}
			_mask_hidden.Add(text);
		}
		_apply_mask_arrays();
	}

	/// <summary>
	/// 去掉一条隐藏前缀（头盔掉了要把 `Anim_hair` 放出来）
	/// </summary>
	public void remove_hidden_prefix(StringName prefix)
	{
		string text = prefix.ToString();
		if (!_mask_hidden.Contains(text))
		{
			return;
		}
		_mask_hidden.Remove(text);
		_apply_mask_arrays();
	}

	/// <summary>
	/// 追加强制显示前缀并立即生效：进泳池挂鸭子救生圈 / 水面波纹
	/// （原版 `ReanimShowPrefix("zombie_duckytube")` 与 `SetupWaterTrack()` 的同一套遮罩）
	/// </summary>
	public void add_shown_prefix(StringName prefix)
	{
		string text = prefix.ToString();
		if (_mask_shown.Contains(text))
		{
			return;
		}
		_mask_shown.Add(text);
		_apply_mask_arrays();
	}

	/// <summary>
	/// 去掉一条强制显示前缀（头盔掉了不能再让 `Anim_cone` 强制显示）
	/// </summary>
	public void remove_shown_prefix(StringName prefix)
	{
		string text = prefix.ToString();
		if (!_mask_shown.Contains(text))
		{
			return;
		}
		_mask_shown.Remove(text);
		_apply_mask_arrays();
	}

	/// <summary>
	/// 某个 track 现在挂的贴图（原版没有对应接口；覆盖前先存一份，之后好还原）
	/// </summary>
	public Texture2D get_track_texture(StringName node_name)
	{
		return base.get_track_current_texture(node_name);
	}

	/// <summary>
	/// 临时藏一批 track 前缀（原版 `AssignRenderGroupToTrack(RENDER_GROUP_HIDDEN)` 的运行时版本，
	/// 大蒜恶心的「换鬼脸头、藏后脑 / 下颚 / 舌头」用）
	///
	/// 只记**这次真正加进去**的那几条：本来就因为 `ZombieDef.hidden_prefixes` 藏着的（例如
	/// 所有品种都默认藏的 `Anim_tongue`）不会进临时表，[method remove_temp_hidden_prefixes]
	/// 也就不会把它们放出来。
	/// </summary>
	public void add_temp_hidden_prefixes(Godot.Collections.Array<StringName> prefixes)
	{
		foreach (StringName prefix in prefixes)
		{
			string text = prefix.ToString();
			if (_mask_hidden.Contains(text))
			{
				continue;
			}
			_mask_hidden.Add(text);
			_temp_hidden.Add(text);
		}
		_apply_mask_arrays();
	}

	/// <summary>
	/// 撤掉 [method add_temp_hidden_prefixes] 加的那几条，其余静态遮罩原样保留
	/// </summary>
	public void remove_temp_hidden_prefixes()
	{
		if (_temp_hidden.Count == 0)
		{
			return;
		}
		foreach (string text in _temp_hidden)
		{
			_mask_hidden.Remove(text);
		}
		_temp_hidden.Clear();
		_apply_mask_arrays();
	}

	/// <summary>
	/// 运行时替换某个 track 的贴图（原版 `SetImageOverride()`；传 null 清掉覆盖回到动画原图）
	/// </summary>
	public void set_texture_override(StringName node_name, Texture2D texture)
	{
		string text = node_name.ToString();
		if (texture == null)
		{
			if (_texture_overrides.ContainsKey(text))
			{
				_texture_overrides.Remove(text);
				clear_sprite_texture(text);
			}
			return;
		}
		_texture_overrides[text] = texture;
		_apply_texture_overrides();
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
		Node2D body = _body_node();
		if (node == null || body == null)
		{
			return;
		}
		if (node.GetParent() != body)
		{
			body.AddChild(node);
		}
		StringName resolved = resolve_track_name(track);
		string track_text = resolved != "" ? resolved.ToString() : track.ToString();
		bool exists = resolved != "";
		if (exists)
		{
			if (is_view_backend())
			{
				// MultiMesh 段节点按 z 排在前面，挂件用子节点顺序近似「最前 / 最后」
				body.MoveChild(node, behind ? 0 : body.GetChildCount() - 1);
			}
			else
			{
				var track_sprite = _cached_sprite(track_text);
				if (track_sprite != null)
				{
					int index = track_sprite.GetIndex();
					body.MoveChild(node, behind ? index : index + 1);
				}
			}
		}
		_attachments.Add(new GodotDictionary
		{
			{ "node", (Variant)node },
			{ "track", (Variant)track_text },
			{ "offset", (Variant)offset },
			{ "scale", (Variant)scale },
			{ "base", (Variant)(exists ? get_track_transform(track_text) : Transform2D.Identity) },
		});
		_sync_attachments();
	}

	/// <summary>
	/// 挂到 track 上，基准姿势取「当前动画的第 0 帧」（原版 `mFrameBasePose = 0`）
	///
	/// 原版 `Reanimation::GetAttachmentOverlayMatrix()`（`Reanimator.cpp:1038`）算的是
	/// `当前轨道矩阵 · 基准姿势的逆`，而 `GetTrackBasePoseMatrix()` 在 `mFrameBasePose == 0` 时
	/// 取的是**当前这条动画第 0 帧**的轨道姿势（切换动画就跟着换基准）。
	/// 植物僵尸用的就是这一条（`Zombie.cpp:783/882/908`），所以头既不跟骨的旋转一起甩、
	/// 也不会被骨的静止缩放缩一圈——它按「相对第 0 帧的变化量」走。基准帧掉到下一帧才生效：
	/// 视频帧里贴图还没写进来的那种半初始化姿势不会被当成基准（见 [method _sample_pose_at_frame0]）。
	/// </summary>
	public void attach_to_track_frame0(Node2D node, StringName track, bool behind = false)
	{
		Node2D body = _body_node();
		if (node == null || body == null)
		{
			return;
		}
		if (node.GetParent() != body)
		{
			body.AddChild(node);
		}
		StringName resolved = resolve_track_name(track);
		string track_text = resolved != "" ? resolved.ToString() : track.ToString();
		bool exists = resolved != "";
		if (exists)
		{
			if (is_view_backend())
			{
				body.MoveChild(node, behind ? 0 : body.GetChildCount() - 1);
			}
			else
			{
				var track_sprite = _cached_sprite(track_text);
				if (track_sprite != null)
				{
					// 原版 `AttachReanim` 把附件的 track 追加到 body 的 track 数组**末尾**（后画 = 盖在最上层），
					// 不是紧跟挂点骨之后 —— `Anim_head1` 在节点列表中间，后面还有脖子 / 手臂，跟着它插会被盖住
					int index = behind ? track_sprite.GetIndex() : body.GetChildCount() - 1;
					body.MoveChild(node, index);
				}
			}
		}
		_attachments.Add(new GodotDictionary
		{
			{ "node", (Variant)node },
			{ "track", (Variant)track_text },
			{ "offset", (Variant)Vector2.Zero },
			{ "scale", (Variant)1.0f },
			{ "base", (Variant)Transform2D.Identity },
			{ "base_anim", (Variant)new StringName("") },
			{ "frame0", (Variant)true },
		});
		_sync_attachments();
	}

	/// <summary>
	/// 把节点钉在某个 track 的**贴图中心**上（原版 `Zombie::DrawButter()` 用的 `GetTrackPosition()` 口径）
	///
	/// 原版 `GetTrackPosition()` 取的是 `轨道矩阵 * (cel 宽高 / 2)`，也就是这一帧这张 cel 的中心；
	/// 黄油、冰封这类「整块盖上去」的附件都是横着画（`TodDrawImageScaledF`，不跟轨道旋转），
	/// 所以这里只取中心点 + 固定偏移 / 固定缩放，每帧在 `_sync_attachments()` 里重算。
	/// 绘制顺序排在 `Body` 最后一个子节点，等价原版 `DrawReanim()` 之后才画 `DrawButter()`。
	/// </summary>
	public void attach_to_track_center(Node2D node, StringName track, Vector2 offset, float scale = 1.0f)
	{
		Node2D body = _body_node();
		if (node == null || body == null)
		{
			return;
		}
		// 不同僵尸的 reanim 大小写不统一（普通僵尸 `Anim_head1`、巨人 `anim_head1`），
		// 挂之前先把真实节点名解析出来，`_sync_attachments()` 才找得到
		StringName resolved = resolve_track_name(track);
		string track_name = resolved != "" ? resolved.ToString() : track.ToString();
		if (node.GetParent() != body)
		{
			body.AddChild(node);
		}
		// 原版 `Zombie::Draw()` 先 `DrawReanim()` 再 `DrawButter()`：黄油压在所有身体轨道之上，
		// 不是塞在头轨后面（塞后面会被脑袋盖掉大半）
		body.MoveChild(node, body.GetChildCount() - 1);
		_attachments.Add(new GodotDictionary
		{
			{ "node", (Variant)node },
			{ "track", (Variant)track_name },
			{ "offset", (Variant)offset },
			{ "scale", (Variant)scale },
			{ "center", (Variant)true },
		});
		_sync_attachments();
	}

	/// <summary>
	/// 某根 track 当前这一帧的贴图中心（`Body` 本地坐标 = reanim 坐标）
	///
	/// R2GA 烘出来的 `Sprite2D` 是 `centered = false`：`Position` 是 cel 左上角，
	/// 中心要自己按 `Transform * (贴图尺寸 / 2)` 折算（原版 `GetTrackMatrix()` 里那句
	/// `SexyMatrix3Translation(celW/2, celH/2)`）。缩放 / 旋转都跟着这一帧的轨道走。
	/// </summary>
	public Vector2 get_track_center(StringName track)
	{
		StringName resolved = resolve_track_name(track);
		if (resolved == "")
		{
			return Vector2.Zero;
		}
		return base.get_track_center(resolved);
	}

	/// <summary>
	/// 取某段动画**第 0 帧**里某根 track 的姿势（`position` / `rotation` / `scale` 三条轨道合起来）
	///
	/// 直接读 `Animation` 资源的关键帧，不去 `seek` 播放头——手动推进的实例在贴图写进来之前
	/// `Transform` 还是场景初值（曾经读到过 scale≈52 的脏值），读资源是确定性的。
	/// 取不到（动画 / 轨道不全）返回 false，调用方保持原基准。
	/// </summary>
	public bool _sample_pose_at_frame0(StringName anim_name, string track_name, out Transform2D pose)
	{
		pose = Transform2D.Identity;
		if (is_view_backend())
		{
			StringName resolved = resolve_track_name(track_name);
			if (resolved == "" || !has_animation(anim_name))
			{
				return false;
			}
			pose = get_track_transform_at(anim_name, resolved, 0.0f);
			return true;
		}
		Animation animation = get_animation(anim_name);
		if (animation == null)
		{
			return false;
		}
		Vector2 position = Vector2.Zero;
		Vector2 scale = Vector2.One;
		float rotation = 0.0f;
		bool found = false;
		for (int index = 0; index < animation.GetTrackCount(); index += 1)
		{
			if (animation.TrackGetType(index) != Animation.TrackType.Value)
			{
				continue;
			}
			string path_text = animation.TrackGetPath(index).ToString();
			int colon = path_text.LastIndexOf(':');
			if (colon <= 0)
			{
				continue;
			}
			string node_text = path_text.Substring(0, colon);
			int slash = node_text.LastIndexOf('/');
			string leaf = slash >= 0 ? node_text.Substring(slash + 1) : node_text;
			if (leaf != track_name)
			{
				continue;
			}
			string property = path_text.Substring(colon + 1);
			Variant value = animation.ValueTrackInterpolate(index, 0.0);
			if (property == "position")
			{
				position = value.AsVector2();
				found = true;
			}
			else if (property == "scale")
			{
				scale = value.AsVector2();
				found = true;
			}
			else if (property == "rotation")
			{
				rotation = value.AsSingle();
				found = true;
			}
		}
		if (!found || Mathf.IsZeroApprox(scale.X) || Mathf.IsZeroApprox(scale.Y))
		{
			return false;
		}
		pose = new Transform2D(rotation, scale, 0.0f, position);
		return true;
	}

	/// <summary>
	/// 只显隐**本体**（`Body` 那棵 reanim），动画器根节点与挂在根上的附件（冰封的两层冰块）不动。
	///
	/// 隐形战争走这条：原版 `Zombie::Draw()` 跳过的是 `DrawReanim()`，而 `DrawIceTrap()`
	/// 在模式判断**之前 / 之后**各画一遍（`Zombie.cpp:7300 / 7315`），所以冰块照样看得见。
	/// 整只连附件一起藏（矿工入地）仍走 `Node2D.Visible`（`Zombie.set_animator_hidden()`）。
	///
	/// 返回 false = 场景里没解析出 `Body`（动画没搭起来），调用方要退回整只藏，别让本体露出来。
	/// </summary>
	public bool set_body_visible(bool visible)
	{
		Node2D body = _body_node();
		if (body == null)
		{
			return false;
		}
		body.Visible = visible;
		return true;
	}

	/// <summary>
	/// 整只倒地后旗杆不再画（原版 `mHasObject` 清掉、旗杆随尸体不再显示）
	/// </summary>
	public void set_attachments_visible(bool visible)
	{
		foreach (GodotDictionary entry in _attachments)
		{
			var node = entry["node"].AsGodotObject() as Node2D;
			if (node != null && GodotObject.IsInstanceValid(node))
			{
				node.Visible = visible;
			}
		}
	}

	/// <summary>
	/// 旗帜僵尸：把旗杆场景挂到 `Zombie_flaghand` 上（原版 `AttachReanim`，偏移 0,0）
	///
	/// 旗杆 / 旗子两张 `Sprite2D` 在场景里是**空图、坐标 0**，全靠 `AnimLib` 的 `ALL_ANIMS`
	/// 上贴图 + 摆位置：不播这条动画，整根旗杆是透明的，画面上只剩旗手一只「空握」的悬空手。
	/// 基准姿势取**挂上去这一刻**的手部姿势（原版 `mFrameStart`），所以调用方要先播好动作再挂。
	///
	/// [param animate] 场上僵尸传 true（旗子按 15fps 挥，原版 `PlayReanim("Zombie_flag", LOOP, 0, 15)`）；
	/// 卡面 / 图鉴缩略图这类定格的地方传 false —— 原版那两处用的是
	/// `MakeCachedZombieFrame()` 画的静态缓存图，旗子只有 `Zombie_flag` 的第 0 帧。
	/// </summary>
	public void install_flag_pole(bool animate = true)
	{
		if (_body_node() == null)
		{
			return;
		}
		if (_flag_pole != null && GodotObject.IsInstanceValid(_flag_pole))
		{
			return;
		}
		var pole = AssetRegistry.instantiate(FLAG_POLE_SCENE) as Node2D;
		if (pole == null)
		{
			Log.Warn($"ZombieAnimator：取不到旗杆场景（{FLAG_POLE_SCENE}）");
			return;
		}
		attach_to_track(pole, FLAG_HAND_TRACK);
		var player = pole.GetNodeOrNull<AnimationPlayer>("AnimLib");
		if (player == null)
		{
			Log.Warn($"ZombieAnimator：旗杆场景里没有 AnimLib（{FLAG_POLE_SCENE}）");
			return;
		}
		_install_flag_pole_loop(player);
		player.Play(FLAG_POLE_ANIMATION, -1.0, FLAG_POLE_SPEED);
		if (!animate)
		{
			// 定格：和卡面 / 缩略图那条 `play_static()` 同口径，旗子停在 `Zombie_flag` 第 0 帧
			player.Seek(0.0, true);
			player.Pause();
		}
		_flag_pole = pole;
	}

	/// <summary>
	/// 旗杆是不是还挂在手上（被碾 / 掉头前要先看一眼）
	/// </summary>
	public bool has_flag_pole()
	{
		return _flag_pole != null && GodotObject.IsInstanceValid(_flag_pole);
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
		Node2D pole = _flag_pole;
		_flag_pole = null;
		if (pole == null || !GodotObject.IsInstanceValid(pole))
		{
			return;
		}
		detach_from_track(pole);
		pole.QueueFree();
	}

	/// <summary>
	/// 把 `ALL_ANIMS` 换成本实例的循环副本（场景里那份 `Animation` 是共享子资源，不能手改）
	/// </summary>
	public void _install_flag_pole_loop(AnimationPlayer player)
	{
		Animation source = player.GetAnimation(FLAG_POLE_ANIMATION);
		if (source == null || source.LoopMode == Animation.LoopModeEnum.Linear)
		{
			return;
		}
		var looping = source.Duplicate() as Animation;
		if (looping == null)
		{
			Log.Warn("ZombieAnimator：旗杆动画复制不出副本，按原始资源播");
			return;
		}
		looping.LoopMode = Animation.LoopModeEnum.Linear;
		var library = new AnimationLibrary();
		foreach (StringName key in player.GetAnimationList())
		{
			Animation animation = key == FLAG_POLE_ANIMATION ? looping : player.GetAnimation(key);
			if (animation != null)
			{
				library.AddAnimation(key, animation);
			}
		}
		player.RemoveAnimationLibrary("");
		player.AddAnimationLibrary("", library);
	}

	/// <summary>
	/// 受击闪白强度（0~1）：身体 / 头盔 / 盾牌各自一路，对应原版三层 additive 绘制
	/// </summary>
	public void set_hit_flash(float body, float helmet, float shield)
	{
		_set_group_flash("body", body);
		_set_group_flash("helmet", helmet);
		_set_group_flash("shield", shield);
	}

	/// <summary>
	/// 僵尸不走基类那一路「整层一份材质」：那会把三层分组材质盖成一份，掉头盔 / 掉盾就分不出来了。
	/// 要闪就 `set_hit_flash()`。
	/// </summary>
	public override void set_flash(float _amount)
	{
	}

	/// <summary>
	/// 护甲回弹像素（0~3）：原版把渲染原点右移，这里直接加到 track 的局部 x 上
	/// </summary>
	public void set_hit_recoil(float helmet, float shield)
	{
		_hit_recoil["helmet"] = Mathf.Max(helmet, 0.0f);
		_hit_recoil["shield"] = Mathf.Max(shield, 0.0f);
		/* 绝大多数时候两个偏移都是 0：记一份状态，帧循环直接跳过整趟精灵遍历 */
		_recoil_nonzero = helmet > 0.0f || shield > 0.0f;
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
		if (Mathf.IsEqualApprox(world_bottom, _clip_bottom))
		{
			return;
		}
		_clip_bottom = world_bottom;
		_write_rise_clip();
	}

	public void clear_rise_clip()
	{
		set_rise_clip(CLIP_OFF);
	}

	/// <summary>
	/// 现在是不是在裁（调试 / 回归看这个）
	/// </summary>
	public bool has_rise_clip()
	{
		return _clip_bottom < CLIP_OFF;
	}

	/// <summary>
	/// 当前裁剪线（世界 y；`CLIP_OFF` = 不裁）
	/// </summary>
	public float get_rise_clip()
	{
		return _clip_bottom;
	}

	/// <summary>
	/// 裁剪线写进每一份分组材质（每只僵尸自己一份，不会串到别人身上）
	/// </summary>
	public void _write_rise_clip()
	{
		if (is_view_backend())
		{
			get_reanim_view().set_clip_bottom(_clip_bottom);
			return;
		}
		foreach (Variant value in _flash_materials.Values)
		{
			var material = value.AsGodotObject() as ShaderMaterial;
			if (material != null)
			{
				material.SetShaderParameter(CLIP_BOTTOM_PARAM, _clip_bottom);
			}
		}
	}

	/// <summary>
	/// 当前动画还剩多少秒（撑杆跳按动画时长算跳跃时间）
	/// </summary>
	public float get_current_animation_length()
	{
		StringName current = get_current_animation();
		if (current == "")
		{
			return 0.0f;
		}
		float length = get_animation_length(current);
		return length > 0.0f ? length : 0.0f;
	}

	/// <summary>
	/// 播动画后立刻做一次后处理：换动作的第一帧就要有破损贴图 / 挂件位置
	/// </summary>
	public override bool play(StringName anim_name, bool loop = true, float speed = 1.0f, float start_time = 0.0f, float blend_seconds = 0.0f)
	{
		bool ok = base.play(anim_name, loop, speed, start_time, blend_seconds);
		if (ok)
		{
			_after_advance();
		}
		return ok;
	}

	public bool play_idle()
	{
		return play_role(ZombieDef.ROLE_IDLE, true);
	}

	public bool play_walk()
	{
		return play_role(ZombieDef.ROLE_WALK, true);
	}

	public bool play_eat()
	{
		return play_role(ZombieDef.ROLE_EAT, true);
	}

	/// <summary>
	/// 倒地：播完停在末帧（`animation_finished` 会带完整动画名）
	/// </summary>
	public bool play_die()
	{
		return play_role(ZombieDef.ROLE_DIE, false);
	}

	public override StringName _resolve_role(StringName role)
	{
		if (definition == null)
		{
			return "";
		}
		// 植物僵尸（豌豆 / 机枪 / 窝瓜）固定 `anim_walk2`：`Zombie.get_walk_role()` 已经在
		// 意义上钉过，这里再兜一次——预览 / 图鉴只建 animator、不走 `Zombie`，否则会掉回 `walk`
		if (role == ZombieDef.ROLE_WALK && definition.walk_role != "")
		{
			StringName fixed_walk = definition.get_animation_name(definition.walk_role);
			if (fixed_walk != "")
			{
				return fixed_walk;
			}
		}
		return definition.get_animation_name(role);
	}

	#region 内部：每帧后处理

	/// <summary>
	/// 手动推进后的收尾：`AnimationPlayer` 每帧会写回 `texture` / `position` 轨道，
	/// 覆盖贴图与附件位置都得在它之后重写一遍（与部件遮罩同一套口径）
	/// </summary>
	public override void _after_advance()
	{
		if (_texture_overrides.Count > 0 && !is_view_backend())
		{
			_apply_texture_overrides();
		}
		if (_attachments.Count > 0)
		{
			_sync_attachments();
		}
		_apply_hit_recoil();
	}

	/// <summary>
	/// 摘掉一个挂件（黄油到期 / 旗手收场时用；节点留给调用方销毁）
	/// </summary>
	public void detach_from_track(Node2D node)
	{
		if (node == null)
		{
			return;
		}
		for (int index = _attachments.Count - 1; index >= 0; index -= 1)
		{
			var entry_node = _attachments[index]["node"].AsGodotObject() as Node2D;
			if (entry_node == node)
			{
				_attachments.RemoveAt(index);
			}
		}
	}

	/// <summary>
	/// 把覆盖贴图按回对应 track 的 `Sprite2D`
	/// </summary>
	public void _apply_texture_overrides()
	{
		foreach (Variant key in _texture_overrides.Keys)
		{
			set_sprite_texture(key.AsString(), _texture_overrides[key].AsGodotObject() as Texture2D);
		}
	}

	/// <summary>
	/// 让挂件跟着 track 走：`当前姿势 × 基准姿势的逆`（原版 `GetAttachmentOverlayMatrix()`）
	/// </summary>
	public void _sync_attachments()
	{
		foreach (GodotDictionary entry in _attachments)
		{
			Variant raw_node = entry["node"];
			// 挂件可能已经被 queue_free（黄油到期 / 僵尸收场）：先判有效性再 cast，
			// 否则 `as Node2D` 会对已释放对象报 “Trying to cast a freed object”
			if (!GodotObject.IsInstanceValid(raw_node.AsGodotObject()))
			{
				continue;
			}
			var node = raw_node.AsGodotObject() as Node2D;
			StringName resolved = resolve_track_name(entry["track"].AsString());
			if (node == null || resolved == "")
			{
				continue;
			}
			// 钉在贴图中心的那一类（黄油）：中心 + 固定偏移，固定缩放，不跟旋转
			if (entry.ContainsKey("center") && entry["center"].AsBool())
			{
				float center_scale = entry.ContainsKey("scale") ? entry["scale"].AsSingle() : 1.0f;
				// 整只镜像时（`Body.scale.x < 0`）落点跟着镜像，但贴图本身不翻 ——
				// 原版 `DrawButter()` 就是把图直接贴在镜像后的轨道位置上
				Node2D center_body = _body_node();
				float mirror = center_body != null && center_body.Scale.X < 0.0f ? -1.0f : 1.0f;
				node.Position = get_track_center(entry["track"].AsStringName())
					+ (entry.ContainsKey("offset") ? entry["offset"].AsVector2() : Vector2.Zero);
				node.Rotation = 0.0f;
				node.Scale = new Vector2(center_scale * mirror, center_scale);
				continue;
			}
			Transform2D base_pose = entry.ContainsKey("base") ? entry["base"].AsTransform2D() : Transform2D.Identity;
			// `mFrameBasePose = 0` 的挂件：基准姿势 = **当前这条动画**的第 0 帧轨道姿势，
			// 换动作（walk2 → eat …）就跟着换，与原版 `GetTrackBasePoseMatrix()` 同口径
			if (entry.ContainsKey("frame0") && entry["frame0"].AsBool())
			{
				StringName current_anim = get_current_animation();
				if (entry["base_anim"].AsStringName() != current_anim
					&& _sample_pose_at_frame0(current_anim, entry["track"].AsString(), out Transform2D frame0_pose))
				{
					base_pose = frame0_pose;
					entry["base"] = frame0_pose;
					entry["base_anim"] = current_anim;
				}
			}
			Transform2D overlay = get_track_transform(resolved) * base_pose.AffineInverse();
			// 原版 `AttachEffect::mOffset.m00/m11`：缩放作用在挂件自身坐标系上，再加偏移
			float attach_scale = entry.ContainsKey("scale") ? entry["scale"].AsSingle() : 1.0f;
			if (!Mathf.IsEqualApprox(attach_scale, 1.0f))
			{
				overlay = new Transform2D(overlay.X * attach_scale, overlay.Y * attach_scale, overlay.Origin);
			}
			overlay.Origin += entry.ContainsKey("offset") ? entry["offset"].AsVector2() : Vector2.Zero;
			node.Transform = overlay;
		}
	}

	/// <summary>
	/// 给三层各建一份 ShaderMaterial：头盔 / 盾牌按 `ZombieParticles.TRACKS` 取 track，
	/// 其余 track 都算身体（原版 render group 的三层 additive 在这里合成一次绘制）
	/// </summary>
	public void _setup_hit_flash()
	{
		if (definition == null)
		{
			return;
		}
		string helmet_track = Zombie.get_gear_track(definition.helmet_kind).ToString();
		string shield_track = Zombie.get_gear_track(definition.shield_kind).ToString();
		if (is_view_backend())
		{
			ReanimView view = get_reanim_view();
			var recoil_indices = new List<int>(view.track_count());
			var recoil_group_ids = new List<byte>(view.track_count());
			for (int track = 0; track < view.track_count(); track++)
			{
				string name_text = view.get_track_name(track);
				int group_id = 0;
				if (helmet_track != "" && name_text == helmet_track)
				{
					group_id = 1;
				}
				else if (shield_track != "" && name_text == shield_track)
				{
					group_id = 2;
				}
				view.set_track_group(track, group_id, 3);
				StringName group = group_id == 1 ? "helmet" : group_id == 2 ? "shield" : "body";
				_sprite_groups[name_text] = group;
				_recoil_sprites.Add(name_text);
				_recoil_groups_build.Add(group);
				recoil_indices.Add(track);
				recoil_group_ids.Add((byte)group_id);
				if (!_hit_flash.ContainsKey(group))
				{
					_hit_flash[group] = 0.0f;
					_hit_recoil[group] = 0.0f;
				}
			}
			_recoil_track_indices = recoil_indices.ToArray();
			_recoil_group_ids = recoil_group_ids.ToArray();
			_recoil_applied = false;
			_recoil_groups = _recoil_groups_build.ToArray();
			view.set_clip_bottom(_clip_bottom);
			return;
		}
		List<Sprite2D> sprites = _all_sprites();
		if (sprites.Count == 0)
		{
			return;
		}
		_hit_flash_shader = _make_flash_shader();
		foreach (Sprite2D sprite in sprites)
		{
			string name_text = sprite.Name.ToString();
			StringName group = "body";
			if (helmet_track != "" && name_text == helmet_track)
			{
				group = "helmet";
			}
			else if (shield_track != "" && name_text == shield_track)
			{
				group = "shield";
			}
			_sprite_groups[name_text] = group;
			_recoil_sprites.Add(name_text);
			_recoil_groups_build.Add(group);
			if (!_hit_flash.ContainsKey(group))
			{
				_hit_flash[group] = 0.0f;
				_hit_recoil[group] = 0.0f;
			}
			sprite.Material = _flash_material(group);
		}
		_recoil_groups = _recoil_groups_build.ToArray();
	}

	public ShaderMaterial _flash_material(StringName group)
	{
		if (_flash_materials.ContainsKey(group))
		{
			return _flash_materials[group].AsGodotObject() as ShaderMaterial;
		}
		var material = new ShaderMaterial();
		material.Shader = _hit_flash_shader;
		material.SetShaderParameter("hit_flash", 0.0f);
		// 材质可能是出土中途才建的（部件遮罩变化不走这里，但保底写一次当前裁剪线）
		material.SetShaderParameter(CLIP_BOTTOM_PARAM, _clip_bottom);
		_flash_materials[group] = material;
		return material;
	}

	public void _set_group_flash(StringName group, float amount)
	{
		float value = Mathf.Clamp(amount, 0.0f, 1.0f);
		_hit_flash[group] = value;
		if (is_view_backend())
		{
			int group_id = group == "helmet" ? 1 : group == "shield" ? 2 : 0;
			get_reanim_view().set_group_flash(group_id, value);
			return;
		}
		// 这层没精灵就没材质（没头盔 / 没盾牌 / 场景还没搭出精灵）：只记强度，不查空表
		if (!_flash_materials.ContainsKey(group))
		{
			return;
		}
		var material = _flash_materials[group].AsGodotObject() as ShaderMaterial;
		if (material != null)
		{
			material.SetShaderParameter("hit_flash", value);
		}
	}

	/// <summary>
	/// 每次 advance 之后把回弹量加到 track 局部 x 上（原版是加在渲染原点上）
	///
	/// 只在动画还在推进时加：轨道停住（倒地末帧、尸体停留）后位置不再被每帧重写，
	/// 再往上加就会一路漂出去。
	/// </summary>
	public void _apply_hit_recoil()
	{
		if (is_view_backend())
		{
			ReanimView view = get_reanim_view();
			if (view == null)
			{
				return;
			}
			if (_recoil_track_indices.Length != _recoil_sprites.Count)
			{
				int[] indices = new int[_recoil_sprites.Count];
				byte[] group_ids = new byte[_recoil_sprites.Count];
				for (int index = 0; index < _recoil_sprites.Count; index++)
				{
					indices[index] = view.find_track(_recoil_sprites[index]);
					StringName group = index < _recoil_groups.Length ? _recoil_groups[index] : "body";
					group_ids[index] = (byte)(group == "helmet" ? 1 : group == "shield" ? 2 : 0);
				}
				_recoil_track_indices = indices;
				_recoil_group_ids = group_ids;
			}
			bool active = _recoil_nonzero && is_playing();
			float helmet_offset = active && _hit_recoil.ContainsKey("helmet") ? _hit_recoil["helmet"].AsSingle() : 0.0f;
			float shield_offset = active && _hit_recoil.ContainsKey("shield") ? _hit_recoil["shield"].AsSingle() : 0.0f;
			bool any = !Mathf.IsZeroApprox(helmet_offset) || !Mathf.IsZeroApprox(shield_offset);
			if (!any)
			{
				if (!_recoil_applied)
				{
					return;
				}
				for (int index = 0; index < _recoil_track_indices.Length; index++)
				{
					int track = _recoil_track_indices[index];
					if (track >= 0)
					{
						view.set_track_offset(track, Vector2.Zero);
					}
				}
				_recoil_applied = false;
				return;
			}
			for (int index = 0; index < _recoil_track_indices.Length; index++)
			{
				int track = _recoil_track_indices[index];
				if (track < 0)
				{
					continue;
				}
				byte group_id = index < _recoil_group_ids.Length ? _recoil_group_ids[index] : (byte)0;
				float offset = group_id == 1 ? helmet_offset : group_id == 2 ? shield_offset : 0.0f;
				view.set_track_offset(track, new Vector2(offset, 0.0f));
			}
			_recoil_applied = true;
			return;
		}
		if (!_recoil_nonzero || !is_playing())
		{
			return;
		}
		if (_recoil_sprites.Count != _recoil_groups.Length)
		{
			/* 保险：`_setup_hit_flash()` 没跑过 / 精灵表变了就按老路走一遍 */
			_sync_recoil_cache();
		}
		for (int index = 0; index < _recoil_sprites.Count; index++)
		{
			StringName group = _recoil_groups[index];
			float offset = _hit_recoil.ContainsKey(group) ? _hit_recoil[group].AsSingle() : 0.0f;
			if (!Mathf.IsZeroApprox(offset))
			{
				Sprite2D sprite = _cached_sprite(_recoil_sprites[index]);
				if (sprite != null)
				{
					sprite.Position += new Vector2(offset, 0.0f);
				}
			}
		}
	}

	/// <summary>
	/// 兜底重建回弹精灵表（正常路径由 `_setup_hit_flash()` 建好）
	/// </summary>
	private void _sync_recoil_cache()
	{
		_recoil_sprites.Clear();
		_recoil_groups_build.Clear();
		foreach (string name_text in _all_track_names())
		{
			_recoil_sprites.Add(name_text);
			_recoil_groups_build.Add(_sprite_groups.ContainsKey(name_text)
				? _sprite_groups[name_text].AsStringName()
				: new StringName("body"));
		}
		_recoil_groups = _recoil_groups_build.ToArray();
	}

	#endregion

	#region 结构辅助

	/// <summary>
	/// 节点名 → `Sprite2D`（缓存里没有就返回 null，等价 GDScript 的 `_sprite_cache.get(name)`）
	/// </summary>
	private Sprite2D _cached_sprite(string node_name)
	{
		return _sprite_cache.Contains(node_name) ? get_sprite(node_name) : null;
	}

	/// <summary>
	/// 先按名字精确取，取不到再做一次忽略大小写的匹配
	///
	/// 原版轨道名全是小写（`anim_head1`），R2GA 烘出来的节点名是首字母大写（`Anim_head1`），
	/// 但巨人 / 蹦极这类不同 reanim 里有的是小写；黄油要挂头轨，不能因为大小写漏挂。
	/// </summary>
	private Sprite2D _find_sprite_any_case(string node_name)
	{
		Sprite2D exact = _cached_sprite(node_name);
		if (exact != null)
		{
			return exact;
		}
		Node2D body = _body_node();
		if (body == null)
		{
			return null;
		}
		foreach (Node child in body.GetChildren())
		{
			if (child is Sprite2D sprite && string.Equals(sprite.Name.ToString(), node_name, StringComparison.OrdinalIgnoreCase))
			{
				return sprite;
			}
		}
		return null;
	}

	/// <summary>
	/// R2GA 场景根（基类的 `_body` 是私有成员，这里按节点名取一次；`_setup_scene` 统一命名 `Body`）
	/// </summary>
	private Node2D _body_node()
	{
		if (_cached_body != null && GodotObject.IsInstanceValid(_cached_body))
		{
			return _cached_body;
		}
		_cached_body = GetNodeOrNull<Node2D>("Body");
		if (_cached_body == null)
		{
			foreach (Node child in GetChildren())
			{
				if (child is Node2D node2d)
				{
					_cached_body = node2d;
					break;
				}
			}
		}
		return _cached_body;
	}

	/// <summary>当前后端全部 track 名（顺序与场景树 / `.rbanim` 轨道序一致）</summary>
	private List<string> _all_track_names()
	{
		var names = new List<string>();
		if (is_view_backend())
		{
			ReanimView view = get_reanim_view();
			for (int track = 0; track < view.track_count(); track++)
			{
				names.Add(view.get_track_name(track));
			}
			return names;
		}
		foreach (Sprite2D sprite in _all_sprites())
		{
			names.Add(sprite.Name.ToString());
		}
		return names;
	}

	/// <summary>
	/// 场景里全部 `Sprite2D`（节点名 = reanim track 名），按场景树顺序
	/// </summary>
	private List<Sprite2D> _all_sprites()
	{
		var sprites = new List<Sprite2D>();
		Node2D body = _body_node();
		if (body != null)
		{
			_collect_sprites(body, sprites);
		}
		return sprites;
	}

	private static void _collect_sprites(Node node, List<Sprite2D> out_sprites)
	{
		if (node is Sprite2D sprite)
		{
			out_sprites.Add(sprite);
		}
		foreach (Node child in node.GetChildren())
		{
			_collect_sprites(child, out_sprites);
		}
	}

	/// <summary>
	/// 把本地维护的前缀表整表回灌给基类（基类会自己复制一份，语义与源版共用一份数组一致）
	/// </summary>
	private void _apply_mask_arrays()
	{
		set_visibility_mask(_mask_hidden.ToArray(), _mask_shown.ToArray());
	}

	private static string[] _to_text_list(string[] prefixes)
	{
		var out_list = new List<string>();
		if (prefixes != null)
		{
			foreach (string prefix in prefixes)
			{
				if (!string.IsNullOrEmpty(prefix))
				{
					out_list.Add(prefix);
				}
			}
		}
		return out_list.ToArray();
	}

	private Node2D _cached_body = null;

	#endregion
}
