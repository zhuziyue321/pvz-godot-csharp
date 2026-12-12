using Godot;

namespace Pvz;

/// <summary>
/// 屋顶右侧的树影 + 电线杆（Android TV 版 `Board::DrawCoverLayer()` 的 `BACKGROUND_5_ROOF` 分支）
///
/// 原版在第 6 行（所有草坪行之后）画两张大图：先树、后电线杆，左上角都钉在棋盘坐标 `(628, -60)`，
/// 于是只有上大半截露在屋顶右沿外面、下半截被砖面盖住。月夜屋顶 / 僵王换 addon 的夜景版。
///
/// 素材：`PvZ-TV-v3227` 的 `images/trees.png` / `images/pole.png`，
/// `addonFiles/images/trees_night.png` / `pole_night.png`（pak 只读，换放 `assets/image/battle/`）。
///
/// 开关同草坪灌木丛：设置页「宽屏额外元素」（`GameplaySettings.is_show_lawn_bushes()`），
/// 关掉只是不画，出怪 / 判定都不读它。只有屋顶三类场景（`is_roof_stage()`）会建。
/// </summary>
public partial class RoofCover : Node2D
{
	/// <summary>白天树影 / 电线杆</summary>
	public const string TREE_DAY = "res://assets/image/battle/roof_tree.png";

	public const string POLE_DAY = "res://assets/image/battle/roof_pole.png";

	/// <summary>月夜屋顶 / 僵王用的夜景版</summary>
	public const string TREE_NIGHT = "res://assets/image/battle/roof_tree_night.png";

	public const string POLE_NIGHT = "res://assets/image/battle/roof_pole_night.png";

	/// <summary>
	/// 原版 `DrawImage(..., 628, -60)`：左沿落在棋盘 x = 628、上沿在屏外 60 px。
	/// 树 700x720、杆 480x720，都按左上角定位（不是居中）。
	/// </summary>
	public static readonly Vector2 POSITION = new(628.0f, -60.0f);

	private Sprite2D _tree = null;

	private Sprite2D _pole = null;

	private bool _enabled = true;

	/// <summary>
	/// 建树 + 杆（先树后杆 = 原版绘制顺序，杆压树）；返回建成件数。
	/// 层级用 <see cref="RenderLayers.WORLD_COVER"/>：压过全部行实体，让给雾 / 阳光。
	/// </summary>
	public int build(bool night)
	{
		clear();
		ZIndex = RenderLayers.WORLD_COVER;
		_tree = _add_sprite("Tree", night ? TREE_NIGHT : TREE_DAY);
		_pole = _add_sprite("Pole", night ? POLE_NIGHT : POLE_DAY);
		var built = (_tree != null ? 1 : 0) + (_pole != null ? 1 : 0);
		if (built < 2)
		{
			Log.Warn("屋顶电线杆：贴图没取全（树 / 杆至少缺一张）");
		}
		apply_enabled();
		return built;
	}

	/// <summary>清掉树 / 杆（重开 / 换关时由 `BattleMap` 先调）</summary>
	public void clear()
	{
		foreach (var sprite in new[] { _tree, _pole })
		{
			if (sprite != null && GodotObject.IsInstanceValid(sprite))
			{
				sprite.QueueFree();
			}
		}
		_tree = null;
		_pole = null;
	}

	/// <summary>开关：只切可见性，位置都不动（设置面板改了立刻生效）</summary>
	public void set_enabled(bool enabled)
	{
		_enabled = enabled;
		apply_enabled();
	}

	private void apply_enabled()
	{
		foreach (var sprite in new[] { _tree, _pole })
		{
			if (sprite != null && GodotObject.IsInstanceValid(sprite))
			{
				sprite.Visible = _enabled;
			}
		}
	}

	/// <summary>按左上角摆一张图；取不到贴图返回 null（由调用方统一告警）</summary>
	private Sprite2D _add_sprite(string node_name, string texture_path)
	{
		Texture2D texture = AssetRegistry.get_texture(texture_path);
		if (texture == null)
		{
			Log.Error($"屋顶电线杆：取不到贴图 {texture_path}");
			return null;
		}
		var sprite = new Sprite2D
		{
			Name = node_name,
			Texture = texture,
			Centered = false,
			Position = POSITION,
		};
		AddChild(sprite);
		return sprite;
	}
}
