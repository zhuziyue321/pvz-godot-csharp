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
/// 朝向翻转：原版僵尸往回走时 `DrawShadow()` 走 `IsWalkingBackwards()` 那一支，**另有一套手调偏移**
/// （普通 +11、读报 +5、橄榄球 −11s、撑杆 −5……），不是把正面偏移镜像过来。本类照抄：
/// `set_backwards(true)` 时改用 `ShadowProfile.backwards_offset`；原版没有单独这一支的（植物全部，
/// 巨人 / 气球 / 蹦极的正反两面本来同值）就沿用正面偏移，贴图也不翻。
/// 翻转只由 `facing` / `Zombie.set_walking_backwards()` 驱动；舞王太空步那种「只翻画面」不许带着影子走。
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
	/// 泳池水面影子（原版 `IMAGE_WHITEWATER_SHADOW`，140x62；`mInPool` 时替掉昼夜影子）
	/// </summary>
	public const string WATER_TEXTURE = "res://pak/images/whitewater_shadow.png";

	/// <summary>
	/// 原版 `DrawShadow()` 两种影子的中心差：普通影子画在 `offsetY + 92`、水面影子画在 `offsetY + 67`，
	/// 都按**中心**锚（`TodDrawImageCenterScaledF`）。本类的 `_center` 是「普通影子左上角 + 半尺寸」口径，
	/// 水面模式下中心改为 `offset + (43, -7)`（92 - 67 = 25，18 - 25 = -7）。
	/// </summary>
	public static readonly Vector2 WATER_CENTER_DELTA = new Vector2(43.0f, -7.0f);

	/// <summary>
	/// 离地高度（正数 = 影子跟着往上抬；原版 `aShadowOffsetY += mAltitude`）：
	/// 跳跳弹跳 / 气球飞行 / 蹦极下落 / 撑杆 / 被抛的小鬼
	/// </summary>
	private float _altitude = 0.0f;

	/// <summary>
	/// 泳池水面影子（原版 `mInPool` 分支）
	/// </summary>
	private bool _water = false;

	/// <summary>
	/// 影子中心（已含贴图半尺寸；未镜像）
	/// </summary>
	private Vector2 _center = Vector2.Zero;

	/// <summary>
	/// 原版 `aShadowOffsetX/Y`（左上角口径，水面模式要用它重算中心）
	/// </summary>
	private Vector2 _offset = Vector2.Zero;

	/// <summary>
	/// 原版 `IsWalkingBackwards()` 那一支的左上角偏移（只有僵尸有）
	/// </summary>
	private Vector2 _backwards_offset = Vector2.Zero;

	/// <summary>
	/// 这张表给没给反向那一支；没给（植物、巨人 / 气球 / 蹦极这类正反同值）就沿用正面
	/// </summary>
	private bool _has_backwards_offset = false;

	/// <summary>
	/// 影子缩放（原版 `aScale`）
	/// </summary>
	private float _scale_factor = 1.0f;

	/// <summary>
	/// 竖向额外缩放（原版个别分支只改 `aScaleY`，如屋顶清洁车 1.2）
	/// </summary>
	private float _scale_y_factor = 1.0f;

	/// <summary>
	/// 角色是否在「倒着走」（原版 `IsWalkingBackwards()`）：改用反向那一支偏移，贴图不翻
	/// </summary>
	private bool _backwards = false;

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
		_offset = profile.offset;
		_backwards_offset = profile.backwards_offset;
		_has_backwards_offset = profile.has_backwards_offset;
		_center = _center_for(_active_offset());
		_scale_factor = profile.scale_factor;
		_scale_y_factor = profile.scale_y_factor;
		_apply_position();
		_apply_texture();
	}

	/// <summary>
	/// 倒着走时换 `IsWalkingBackwards()` 那一支的偏移（影子不跟着 Body 的 scale 翻）
	/// </summary>
	public void set_backwards(bool backwards)
	{
		_backwards = backwards;
		_center = _center_for(_active_offset());
		_apply_position();
	}

	/// <summary>
	/// 当前该用的左上角偏移：反向有单独一支就用它，否则一直用正面
	/// </summary>
	private Vector2 _active_offset()
	{
		return _backwards && _has_backwards_offset ? _backwards_offset : _offset;
	}

	/// <summary>
	/// 改影子缩放（原版 `aScale` 会随状态变：土豆雷埋着 0.65、起身从 0.65 长到 1）
	/// </summary>
	public void set_scale_factor(float value)
	{
		if (Mathf.IsEqualApprox(_scale_factor, value))
		{
			return;
		}
		_scale_factor = value;
		_apply_position();
	}

	/// <summary>
	/// 改影子左上角偏移（原版 `DrawShadow()` 的 `aShadowOffsetX/Y`）：小小大僵尸要左让 `20 - 20s`
	/// 名字别叫 `set_offset`：`Sprite2D` 自带同名原生方法，重写会被判「不会被引擎调用」而按错误打包
	/// </summary>
	public void set_shadow_offset(Vector2 offset)
	{
		_offset = offset;
		_center = _center_for(_active_offset());
		_apply_position();
	}

	/// <summary>
	/// 改反向（`IsWalkingBackwards()`）那一支的偏移；`available=false` = 原版没这一支、照用正面
	/// </summary>
	public void set_shadow_backwards_offset(Vector2 offset, bool available)
	{
		_backwards_offset = offset;
		_has_backwards_offset = available;
		_center = _center_for(_active_offset());
		_apply_position();
	}

	/// <summary>
	/// 离地高度：正数把影子一起往上抬（原版 `aShadowOffsetY += mAltitude`，跳跳 / 气球 / 蹦极 / 撑杆 / 抛小鬼）
	/// </summary>
	public void set_altitude(float altitude)
	{
		if (Mathf.IsEqualApprox(_altitude, altitude))
		{
			return;
		}
		_altitude = altitude;
		_apply_position();
	}

	/// <summary>
	/// 泳池水面影子（原版 `mInPool` → `IMAGE_WHITEWATER_SHADOW`，中心比普通影子低 25 px）
	/// </summary>
	public void set_water(bool water)
	{
		if (_water == water)
		{
			return;
		}
		_water = water;
		_center = _center_for(_active_offset());
		_apply_texture();
		_apply_position();
	}

	/// <summary>
	/// 中心口径：普通影子 = 左上角 + 半尺寸；水面影子按原版中心 `(offsetX, offsetY + 67)`
	/// </summary>
	public Vector2 _center_for(Vector2 offset)
	{
		return _water ? offset + WATER_CENTER_DELTA : offset + TEXTURE_SIZE * 0.5f;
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
		// 原版从不水平翻影子贴图（左右对称），反向只换偏移 —— 别再用 `-center.X` 猜
		Scale = new Vector2(_scale_factor, _scale_factor * _scale_y_factor);
		Position = new Vector2(_center.X, _center.Y - _altitude);
	}

	public void _apply_texture()
	{
		Texture = AssetRegistry.get_texture(_water
			? WATER_TEXTURE
			: (_night ? NIGHT_TEXTURE : DAY_TEXTURE));
	}
}
