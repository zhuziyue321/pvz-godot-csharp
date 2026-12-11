using Godot;
using System.Collections.Generic;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 植物方的**靶子进度板**：电视版 `IMAGE_MP_TARGETS_UI`（`vs_targets.png`，200x64，
/// 三张白纸靶立在一条深色杠上）。
///
/// 打掉一个靶子就在对应那张纸上盖一枚 `IMAGE_MP_TARGETS_X`（`vs_targets_x.png`，
/// 和禁卡 / 进度条上打叉同一张 40x59），三张全叉满 = 植物方胜（`PvpRules.targets_to_win()`）。
///
/// 摆位：原图 200x64 两头是空的（内容只占 x 16~173），裁掉空白后缩到 122 px 宽，
/// 挂在僵尸卡槽条右下角 —— 见 `PvpDirector._build_targets_board()`。
/// </summary>
public partial class PvpTargetsBoard : Control
{
    /// <summary>原版 `IMAGE_MP_TARGETS_UI`</summary>
    public const string PLATE_TEXTURE = "res://mods/pvp/assets/image/pvp/vs_targets.png";

    /// <summary>原版 `IMAGE_MP_TARGETS_X`（40x59）</summary>
    public const string CROSS_TEXTURE = "res://mods/pvp/assets/image/pvp/vs_targets_x.png";

    /// <summary>裁切窗口：原图内容 x 16~173、y 2~61，取整成 (14, 0, 160, 64)</summary>
    private static readonly Rect2 CROP = new Rect2(14.0f, 0.0f, 160.0f, 64.0f);

    /// <summary>成品宽度（挂在僵尸卡槽条右下角，见 `PvpDirector._build_targets_board()`）</summary>
    public const float WIDTH = 122.0f;

    public const float SCALE = WIDTH / 160.0f;

    public const float HEIGHT = 64.0f * SCALE;

    /// <summary>三张靶纸中心（原图 x 52 / 95 / 138、y 32，换成裁切后 × 缩放）</summary>
    private static readonly float[] SLOT_X = { (52.0f - 14.0f) * SCALE, (95.0f - 14.0f) * SCALE, (138.0f - 14.0f) * SCALE };

    private const float SLOT_Y = 32.0f * SCALE;

    /// <summary>叉子尺寸：原作进度条 `drawMarker(IMAGE_MP_TARGETS_X, …, 18, 24, …)` 就是 18x24</summary>
    private const float CROSS_W = 18.0f;

    private const float CROSS_H = 24.0f;

    private readonly List<Sprite2D> _crosses = new List<Sprite2D>();

    private int _need = 3;

    private int _killed = 0;

    /// <summary>装配：[param need] = 本局要打掉几个（5 / 6 行都是 3）</summary>
    public bool setup(int need)
    {
        _need = Mathf.Clamp(need, 1, SLOT_X.Length);
        Size = new Vector2(WIDTH, HEIGHT);
        MouseFilter = MouseFilterEnum.Ignore;

        var plate = AssetRegistry.get_texture(PLATE_TEXTURE);
        if (plate == null)
        {
            Log.Error($"[pvp] 靶子进度板贴图取不到：{PLATE_TEXTURE}");
            return false;
        }
        var atlas = new AtlasTexture { Atlas = plate, Region = CROP };
        AddChild(new Sprite2D
        {
            Name = "Plate",
            Texture = atlas,
            Centered = false,
            Scale = new Vector2(SCALE, SCALE),
            ZIndex = -1,
        });

        var cross = AssetRegistry.get_texture(CROSS_TEXTURE);
        if (cross == null)
        {
            // 叉图丢了也不挡开打：板子留着，进度只靠文字行（导演那边照常写「靶 n/3」）
            Log.Warn($"[pvp] 打叉贴图取不到，靶子进度板只画底板：{CROSS_TEXTURE}");
            return true;
        }
        var cross_scale = new Vector2(CROSS_W / cross.GetWidth(), CROSS_H / cross.GetHeight());
        for (var index = 0; index < SLOT_X.Length; index++)
        {
            var mark = new Sprite2D
            {
                Name = $"Cross{index}",
                Texture = cross,
                Centered = true,
                Position = new Vector2(SLOT_X[index], SLOT_Y),
                Scale = cross_scale,
                Visible = false,
                // 底板是同一个 Control 里的同级 Sprite2D，叉必须显式抬层才盖得住
                ZIndex = 5,
            };
            AddChild(mark);
            _crosses.Add(mark);
        }
        return true;
    }

    /// <summary>刷新进度：[param killed] = 已经打掉的靶子数（叉满 `need` 张就是植物方胜）</summary>
    public void set_progress(int killed)
    {
        if (killed == _killed)
        {
            return;
        }
        _killed = killed;
        for (var index = 0; index < _crosses.Count; index++)
        {
            if (_crosses[index] != null && IsInstanceValid(_crosses[index]))
            {
                _crosses[index].Visible = index < killed;
            }
        }
    }
}
