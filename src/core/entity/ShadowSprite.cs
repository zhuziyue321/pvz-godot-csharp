using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;

namespace Pvz;

/// <summary>
/// 角色脚下的一块影子（原版 `Plant::DrawShadow()` / `Zombie::DrawShadow()` 画出来的那张图）。
///
/// 固定用原版两张图：白天 `plantshadow.png`、夜晚 `plantshadow2.png`，都是 86x36。
///
/// 锚点：原版 `TodDrawImageCelCenterScaledF()` 把 cel 的**中心**放在
/// `(theOffsetX + aShadowOffsetX + celW/2, theOffsetY + aShadowOffsetY + celH/2)`
/// （`scale == 1` 走 `DrawImageF()` 时左上角正好落在 offset 上，缩放时也绕中心走，
/// 两种分支的中心一致）。所以 `ShadowProfile.offset` 按原版当**左上角**给，
/// 绘制时把贴图中心摆到 `offset + (43, 18)`，不能直接把 offset 当中心 —— 会整体偏左 43、偏上 18。
///
/// 为什么挂在角色根节点下、排在动画播放器前面：原版是「先画影子再画身体」，
/// 同层同 z 的兄弟节点按子节点顺序绘制，先加的就是后面那层。
///
/// 朝向翻转：原版僵尸往回走时影子偏移另有手调值（`IsWalkingBackwards()` 分支），
/// 这里统一按「镜像」近似 —— 身体镜像时中心 x 取反 + 水平翻转，贴图本身左右对称。
///
/// 移植自 `src/core/entity/shadow_sprite.gd`（`extends Sprite2D`）；签名由 C0 契约波次冻结，实现层只改函数体。
/// </summary>
public partial class ShadowSprite : Sprite2D
{
	/// <summary>
	/// 影子贴图尺寸（`plantshadow.png` / `plantshadow2.png`）
	/// </summary>
	public static readonly Vector2 TEXTURE_SIZE = new Vector2(86.0f, 36.0f);

	/// <summary>
	/// 白天影子（原版 `IMAGE_PLANTSHADOW`）
	/// </summary>
	public const string DAY_TEXTURE = "res://pak/images/plantshadow.png";

	/// <summary>
	/// 夜晚影子（原版 `IMAGE_PLANTSHADOW2`）
	/// </summary>
	public const string NIGHT_TEXTURE = "res://pak/images/plantshadow2.png";

	/// <summary>
	/// 影子中心（已含贴图半尺寸；未镜像）
	/// </summary>
	private Vector2 _center = Vector2.Zero;

	/// <summary>
	/// 影子缩放（原版 `aScale`）
	/// </summary>
	private float _scale_factor = 1.0f;

	/// <summary>
	/// 竖向额外缩放（原版个别分支只改 `aScaleY`，如屋顶清洁车 1.2）
	/// </summary>
	private float _scale_y_factor = 1.0f;

	/// <summary>
	/// 身体是否镜像（`facing` 与原画朝向相反）
	/// </summary>
	private bool _mirrored = false;

	/// <summary>
	/// 是否夜晚场景
	/// </summary>
	private bool _night = false;

	/// <summary>
	/// 套上一份影子参数并换成当前日夜的贴图
	/// </summary>
	public void apply(ShadowProfile profile)
	{
		if (profile == null)
		{
			return;
		}
		Visible = profile.visible;
		// 原版按中心摆、按中心缩放
		Centered = true;
		_center = profile.offset + TEXTURE_SIZE * 0.5f;
		_scale_factor = profile.scale_factor;
		_scale_y_factor = profile.scale_y_factor;
		_apply_position();
		_apply_texture();
	}

	/// <summary>
	/// 身体镜像时把影子镜像到另一边（影子不跟着 Body 的 scale 翻）
	/// </summary>
	public void set_mirrored(bool mirrored)
	{
		_mirrored = mirrored;
		_apply_position();
	}

	/// <summary>
	/// 改影子缩放（原版 `aScale` 会随状态变：土豆雷埋着 0.65、起身从 0.65 长到 1）
	/// </summary>
	public void set_scale_factor(float value)
	{
		_scale_factor = value;
		_apply_position();
	}

	/// <summary>
	/// 改影子左上角偏移（原版 `DrawShadow()` 的 `aShadowOffsetX/Y`）：小小大僵尸要左让 `20 - 20s`
	/// 名字别叫 `set_offset`：`Sprite2D` 自带同名原生方法，重写会被判「不会被引擎调用」而按错误打包
	/// </summary>
	public void set_shadow_offset(Vector2 offset)
	{
		_center = offset + TEXTURE_SIZE * 0.5f;
		_apply_position();
	}

	/// <summary>
	/// 切换白天 / 夜晚贴图（原版 `StageIsNight()` 选 `IMAGE_PLANTSHADOW2`）
	/// </summary>
	public void set_night(bool night)
	{
		_night = night;
		_apply_texture();
	}

	public void _apply_position()
	{
		if (_mirrored)
		{
			Scale = new Vector2(-_scale_factor, _scale_factor * _scale_y_factor);
			Position = new Vector2(-_center.X, _center.Y);
			return;
		}
		Scale = new Vector2(_scale_factor, _scale_factor * _scale_y_factor);
		Position = _center;
	}

	public void _apply_texture()
	{
		Texture = AssetRegistry.get_texture(_night ? NIGHT_TEXTURE : DAY_TEXTURE);
	}
}
