using Godot;

namespace Pvz;

/// <summary>
/// 屋顶右侧的树影 + 电线杆（Android TV 版 `Board::DrawCoverLayer()` 的 `BACKGROUND_5_ROOF` 分支）
///
/// 原版在第 6 行（所有草坪行之后）画两张大图：先树、后电线杆，左上角都钉在棋盘坐标 `(628, -60)`，
/// 于是只有上大半截露在屋顶右沿外面、下半截被砖面盖住。月夜屋顶 / 僵王换 addon 的夜景版。
///
/// **视差**：这两张图不是钉死在砖上的死贴图 —— 原版 `CutScene::AnimateBoard()` 在镜头横移时
/// 把 `mTreeX` 从 `WIDE_BOARD_WIDTH + WIDESCREEN_OFFSETX + 70` 一路推到 `-664`、`mPoleX` 推到
/// `-WIDE_BOARD_WIDTH + WIDESCREEN_OFFSETX`，让它们以远快于棋盘的速度从屏幕上掠过（近景前景 >
/// 中景草坪）。Android TV 版把它简化成 `mOffsetMoved * 1.5` / `mOffsetMoved * 2`
/// （`mOffsetMoved` = 棋盘被镜头推走的量）：本作 `Lawn` 本身随相机 1:1 走，树 / 杆再按 1.5 / 2 倍
/// 往反方向补，屏幕上就是棋盘的 2.5 / 3 倍速。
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
	/// 树 700x720、杆 480x720，都按左上角定位（不是居中）。这是镜头归位（`CAM_POS_ORI`）时的落点。
	/// </summary>
	public static readonly Vector2 POSITION = new(628.0f, -60.0f);

	/// <summary>
	/// 树影的视差倍数（Android TV `mOffsetMoved + mOffsetMoved / 2`）：
	/// 镜头每往右走 1 px，树在棋盘坐标里往左补 1.5 px，屏幕上是 2.5 倍速
	/// </summary>
	public const float TREE_PARALLAX = 1.5f;

	/// <summary>
	/// 电线杆的视差倍数（Android TV `mOffsetMoved * 2`）：比树更靠前，屏幕上 3 倍速
	/// </summary>
	public const float POLE_PARALLAX = 2.0f;

	private Sprite2D _tree = null;

	private Sprite2D _pole = null;

	private bool _enabled = true;

	/// <summary>上一帧的相机 x（没动就不重算；`NaN` = 下一帧必算）</summary>
	private float _last_camera_x = float.NaN;

	public override void _Ready()
	{
		SetProcess(false);
	}

	public override void _Process(double delta)
	{
		update_parallax();
	}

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
		_last_camera_x = float.NaN;
		update_parallax();
		SetProcess(built > 0);
		return built;
	}

	/// <summary>清掉树 / 杆（重开 / 换关时由 `BattleMap` 先调）</summary>
	public void clear()
	{
		SetProcess(false);
		_last_camera_x = float.NaN;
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
		if (_enabled)
		{
			// 关着的时候镜头动过：重新打开先补一次位置
			_last_camera_x = float.NaN;
			update_parallax();
		}
	}

	/// <summary>
	/// 按当前相机 x 摆树 / 杆：`Lawn` 已经随相机 1:1 平移，这里再按视差倍数往反方向补，
	/// 于是屏幕上的位移是棋盘的 `1 + 倍数`。相机不存在（预览 / 单测）时按归位点算。
	/// </summary>
	public void update_parallax()
	{
		if (_tree == null && _pole == null)
		{
			return;
		}
		if (!IsInsideTree())
		{
			return;
		}
		BattleCamera camera = GetViewport()?.GetCamera2D() as BattleCamera;
		float camera_x = camera != null ? camera.GlobalPosition.X : BattleCamera.CAM_POS_ORI;
		if (!float.IsNaN(_last_camera_x) && Mathf.IsEqualApprox(camera_x, _last_camera_x))
		{
			return;
		}
		_last_camera_x = camera_x;
		// 原版 mOffsetMoved = 棋盘被推走的量 = -(相机 x - 归位 x)
		float board_offset = -(camera_x - BattleCamera.CAM_POS_ORI);
		_place(_tree, board_offset * TREE_PARALLAX);
		_place(_pole, board_offset * POLE_PARALLAX);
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

	/// <summary>把一张图摆到 `POSITION` 再横移 [param offset_x]（棋盘坐标）</summary>
	private static void _place(Sprite2D sprite, float offset_x)
	{
		if (sprite != null && GodotObject.IsInstanceValid(sprite))
		{
			sprite.Position = POSITION + new Vector2(offset_x, 0.0f);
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
