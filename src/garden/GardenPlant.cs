using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pvz;

/// <summary>
/// 花盆里的一株植物：外观（花盆 / 幼苗 / 成株）+ 成长 / 需求 / 产币。
///
/// 口径对齐原版 `ZenGarden.cpp` 的 `PottedPlantUpdate` / `GetPlantsNeed` /
/// `PlantWatered` / `PlantFertilized` / `PlantFulfillNeed` / `PlantUpdateProduction`，
/// 与 `../Dream` 的 `GardenComponent` 同一套数值。
///
/// 节点结构（**没有 .tscn，全靠代码建**）：
///   GardenPlant（落在格子左上角）
///     Shadow           花盆影子
///     Visual           底边中点 = 盆口土面，成长缩放绕这里
///       Pot            `Pot_zengarden` / `Pot_waterplants`
///       Sprout         `ZenGarden_sprout_idle`
///       Plant          成株 `PlantAnimator`
///     Bubble           50×50 气泡 + 需求图标
///
/// 时间戳全部是 unix 秒，落盘后关游戏也照常推进。
///
/// 移植自 `src/garden/garden_plant.gd`（`extends Node2D`）。源版的 `await get_tree().process_frame`
/// 在这里是 `await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame)`；每次 await 之后补
/// `IsInsideTree()` 判空，避免节点在等帧期间被 `queue_free()` 掉还继续摸它。
/// </summary>
public partial class GardenPlant : Node2D
{
    /// <summary>掉钱：`kind` 0 银 / 1 金 / 2 钻，`world_position` 是世界坐标（界面换算后交给 GardenCoin）</summary>
    [Signal]
    public delegate void coin_requestedEventHandler(int kind, Vector2 world_position);

    /// <summary>外观变了（成长换模型），界面据此立即落盘</summary>
    [Signal]
    public delegate void visual_changedEventHandler();

    public const string SHADOW_TEXTURE = "res://pak/images/plantshadow.png";
    public const string BUBBLE_TEXTURE = "res://pak/images/plantspeechbubble.png";
    public const string NEED_ICONS_TEXTURE = "res://pak/images/zen_need_icons.png";
    public const string WATER_DROP_TEXTURE = "res://pak/images/waterdrop.png";

    /// <summary>气泡图边长（`plantspeechbubble.png` 50×50）；Sprite2D 默认以中心为原点，换算偏移时要用</summary>
    private const float BUBBLE_SIZE = 50.0f;

    /// <summary>
    /// 需求图标在**气泡图内**的左上角偏移，数值直接取原版 `ZenGarden::DrawPlantOverlay`：
    /// 气泡 `DrawImage(IMAGE_PLANTSPEECHBUBBLE, 50, 0)`，肥料 / 杀虫
    /// `DrawImageCel(IMAGE_ZEN_NEED_ICONS, 61, 7, cel)`，音符 `(60, 7)`，水滴 `DrawImage(IMAGE_WATERDROP, 67, 9)`。
    /// 都在同一套坐标里，减气泡左上角 (50, 0) 就是 (11, 7) / (10, 7) / (17, 9)。
    /// </summary>
    private static readonly Vector2 NEED_ICON_TOP_LEFT = new(11.0f, 7.0f);
    private static readonly Vector2 PHONOGRAPH_ICON_TOP_LEFT = new(10.0f, 7.0f);
    private static readonly Vector2 WATER_DROP_TOP_LEFT = new(17.0f, 9.0f);

    /// <summary>
    /// 原版盆栽脚底在盆口土面中心**往下约 8px**：`DrawPottedPlant` 里植物锚点在 `mY + PlantDrawHeightOffset`
    /// （满级约 −5），盆的土面中心在 `mY + 26 + 38.9`，差值约 8。脚底正落在土面中心会显得整株「浮」在盆口。
    /// </summary>
    private const float PLANT_ROOT_SINK = 8.0f;

    /// <summary>幼苗（`ZenGarden_sprout`）脚底只比土面低约 2px（原版 `PlantFlowerPotHeightOffset(SPROUT)` 的差值）</summary>
    private const float PLANT_ROOT_SINK_SPROUT = 2.0f;

    /// <summary>
    /// 气泡相对「盆口土面中心」的偏移（原版 `DrawPlantOverlay` 是相对植物 `mX/mY` 的
    /// `(50, 0)`；而原版花盆画在 `mY+26`，盆口土面中心约在 `mY+64.9`，
    /// 于是气泡左边缘 = 土面中心 x + 9.6、上边缘 = 土面中心 y − 64.9）。
    /// 以前按「植物包围盒顶 − 20」算，整只气泡比原版左移约 45px、上移约 40px，
    /// 尾巴指不到植物头上。
    /// </summary>
    private const float BUBBLE_LEFT_FROM_SOIL_CENTER = 9.6f;
    private const float BUBBLE_TOP_ABOVE_SOIL_CENTER = 64.9f;

    /// <summary>无盆（蘑菇园 / 水族馆）时气泡相对「植物落脚点」的偏移（原版 `mY` 锚点的换算）</summary>
    private const float BUBBLE_LEFT_FROM_GROUND = 10.0f;
    private const float BUBBLE_TOP_ABOVE_GROUND = 58.0f;

    /// <summary>花盆土面（`IMAGE_REANIM_POT_TOP` / `IMAGE_REANIM_POT_TOP_DARK`）</summary>
    public const string POT_TOP_TEXTURE = "res://pak/reanim/Pot_top.png";
    public const string POT_TOP_DARK_TEXTURE = "res://pak/reanim/Pot_top_dark.png";

    public GodotDictionary data = new();
    public GardenDefs.Area area = GardenDefs.Area.GREENHOUSE;
    public int cell = 0;
    /// <summary>
    /// 不画需求气泡：手持预览（原版光头光标只画盆栽）和工具栏里的独轮车小图都用它。
    /// 得在 `setup()` 之前置位，否则首帧就会把气泡点亮。
    /// </summary>
    public bool suppress_bubble = false;
    /// <summary>
    /// 不画盆：只在「蘑菇园 / 水族馆里抱着盆」的光标预览上用（原版那两页
    /// `DrawPottedPlant(g, -10, -10, ..., false)` 的最后那个 `false`）。
    /// </summary>
    public bool suppress_pot = false;

    private Node2D _visual = null;
    /// <summary>
    /// 花盆 / 影子单独一层：原版 `DrawPottedPlant` 里花盆是按整株的 `theScale` 画的，
    /// 而植物自己的年龄缩放（0.5 / 0.75）只作用在植物上 —— 盆不跟着缩，也不跟着镜像。
    /// </summary>
    private Node2D _pot_layer = null;
    private Sprite2D _shadow = null;
    private Node2D _pot = null;
    private Node2D _sprout = null;
    private PlantAnimator _plant = null;
    private Node2D _bubble = null;
    private Sprite2D _bubble_sprite = null;
    private Sprite2D _need_icon = null;
    private Sprite2D _water_icon = null;
    private StringName _built_species = "";
    private int _built_stage = -1;
    /// <summary>这一株有没有花盆 / 盆口土面（水面）在格内的 y / 植物落脚点（无盆时的地面）</summary>
    private bool _has_pot = false;
    private float _soil_y = GardenDefs.PLANT_SOIL_Y;
    private float _ground_y = GardenDefs.POT_BOTTOM_Y - 10.0f;
    private GardenDefs.Need _need = GardenDefs.Need.NONE;
    private float _refresh_left = 0.0f;
    private float _bubble_hide_left = 0.0f;
    private bool _sleeping = false;
    private Node2D _happy_glow = null;
    /// <summary>
    /// 原版 `Plant::mHighlighted`：持金水壶时范围内的盆整株叠白
    /// （`Board::HighlightPlantsForMouse()` + `Plant::Draw()` 的 `Color(255, 255, 255, 196)`）。
    /// 走受击白闪那条 `set_flash()`：196/255 ≈ 0.77，颜色口径一致。
    /// </summary>
    private bool _highlighted = false;
    public const float HIGHLIGHT_FLASH = 196.0f / 255.0f;

    //region 装配

    public void setup(GardenDefs.Area p_area, int p_cell, GodotDictionary p_data)
    {
        area = p_area;
        cell = p_cell;
        data = p_data.Duplicate(true);
        _build();
        _refresh_need(true);
    }

    private async void _build()
    {
        _visual = new Node2D { Name = "Visual" };
        var aquatic = gd_int(data.GetValueOrDefault("condition", 2)) == 0;
        var soil_y = aquatic ? GardenDefs.PLANT_SOIL_Y_WATER : GardenDefs.PLANT_SOIL_Y;
        // 原版 `PlacePottedPlant` 的 needPot：阳光房恒有盆，蘑菇园只给水生配水盆，水族馆不摆盆。
        // 手持预览（area == -1）按阳光房算，原版光标也是连盆一起画。
        var pot_area = area == (GardenDefs.Area)(-1) ? GardenDefs.Area.GREENHOUSE : area;
        var with_pot = !suppress_pot && GardenDefs.uses_pot(pot_area, aquatic);
        _has_pot = with_pot;
        _soil_y = soil_y;
        _ground_y = GardenDefs.POT_BOTTOM_Y - 10.0f;
        var sink = (GardenDefs.Stage)gd_int(data.GetValueOrDefault("stage", 0)) == GardenDefs.Stage.SPROUT
            ? PLANT_ROOT_SINK_SPROUT
            : PLANT_ROOT_SINK;
        var root_y = with_pot ? soil_y + sink : _ground_y;
        // 盆先入树（在植物下面），植物的年龄缩放 / 朝向镜像都不带上它
        _pot_layer = new Node2D { Name = "PotLayer", Position = new Vector2(GardenDefs.CELL_SIZE.X * 0.5f, 0.0f) };
        AddChild(_pot_layer);
        _visual.Position = new Vector2(GardenDefs.CELL_SIZE.X * 0.5f, root_y);
        AddChild(_visual);

        if (with_pot)
        {
            _shadow = new Sprite2D
            {
                Texture = AssetRegistry.get_texture(SHADOW_TEXTURE),
                Position = new Vector2(0, GardenDefs.POT_BOTTOM_Y - 4.0f),
                Scale = new Vector2(0.78f, 0.55f),
                Modulate = new Color(1, 1, 1, 0.42f),
            };
            _pot_layer.AddChild(_shadow);

            _pot = _make_pot();
            _pot_layer.AddChild(_pot);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!IsInsideTree())
            {
                return;
            }
            _play_scene_anim(_pot, aquatic ? "Pot_waterplants" : "Pot_zengarden", true);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!IsInsideTree())
            {
                return;
            }
            // 原版 `DrawPottedPlant` 里花盆的 `PlantDrawHeightOffset(SEED_FLOWERPOT)` 是 +26，
            // 盆口土面（`Pot_top` 那张椭圆的中心）落在植物锚点下方约 64.9px。
            // 本作格位表用的是背景木箱的左上角（比原版 `mX/mY` 低 42px），所以不再按
            // 「盆底贴格底」摆 —— 那会把整只盆压进木箱下半截、盆底漏到白架子上。
            // 这里直接把盆口土面对到植物落脚点，植物就正好种在土里。
            _place_pot(soil_y);
            _paint_pot();
        }

        _bubble = new Node2D { Name = "Bubble", ZIndex = 20 };
        AddChild(_bubble);
        _bubble_sprite = new Sprite2D { Texture = AssetRegistry.get_texture(BUBBLE_TEXTURE) };
        _bubble.AddChild(_bubble_sprite);
        _need_icon = new Sprite2D
        {
            Texture = AssetRegistry.get_texture(NEED_ICONS_TEXTURE),
            RegionEnabled = true,
            RegionRect = new Rect2(0, 0, 30, 30),
            Centered = false,
            Position = _bubble_local(NEED_ICON_TOP_LEFT),
        };
        _bubble.AddChild(_need_icon);
        _water_icon = new Sprite2D
        {
            Texture = AssetRegistry.get_texture(WATER_DROP_TEXTURE),
            Centered = false,
            Position = _bubble_local(WATER_DROP_TOP_LEFT),
        };
        _bubble.AddChild(_water_icon);
        _bubble.Visible = false;

        await _build_body();
    }

    /// <summary>原版的图标偏移以气泡图左上角为基准；气泡节点原点在气泡中心，这里先减掉半个边长</summary>
    private static Vector2 _bubble_local(Vector2 top_left)
    {
        return top_left - new Vector2(BUBBLE_SIZE, BUBBLE_SIZE) * 0.5f;
    }

    /// <summary>
    /// 把盆口土面（`Pot_top` 椭圆中心）对到格内的 `soil_y`，水平居中。
    ///
    /// 原版盆栽的盆和植物共用 `mX/mY` 锚点，盆的绘制偏移是 `PlantDrawHeightOffset(SEED_FLOWERPOT) = +26`，
    /// 所以「盆口土面」固定落在植物锚点下方约 64.9px；本作的格位表用的是背景木箱左上角
    /// （比原版锚点低 42px），只要把土面对到「植物落脚点 − 8px」，盆和植物的相对关系就和原版一致。
    /// </summary>
    private void _place_pot(float soil_y)
    {
        var top = _pot.GetNodeOrNull<Sprite2D>("Pot_top");
        if (top == null || top.Texture == null)
        {
            _fit_node(_pot, GardenDefs.POT_BOTTOM_Y);
            return;
        }
        var inv = _pot.GetGlobalTransform().AffineInverse();
        var xf = inv * top.GetGlobalTransform();
        var rect = _sprite_content_rect(top);
        var center = (xf * rect.Position + xf * rect.End) * 0.5f;
        _pot.Position += new Vector2(-center.X, soil_y - center.Y);
        if (_shadow != null)
        {
            // 影子落木箱底：跟着盆底走，盆抬高后不再与盆脱节
            _shadow.Position = new Vector2(0.0f, _content_rect(_pot).End.Y + 4.0f);
        }
    }

    /// <summary>
    /// 气泡锚点照原版 `DrawPlantOverlay(50, 0)`：气泡在盆口土面右上方，尾巴朝左下压在植物头顶。
    /// 以前用「植物包围盒顶 − 20」且 x 写死 28，整只气泡偏左偏上，尾巴指到空处。
    /// </summary>
    private void _place_bubble()
    {
        var left = GardenDefs.CELL_SIZE.X * 0.5f
            + (_has_pot ? BUBBLE_LEFT_FROM_SOIL_CENTER : BUBBLE_LEFT_FROM_GROUND);
        var top = _has_pot
            ? _soil_y - BUBBLE_TOP_ABOVE_SOIL_CENTER
            : _ground_y - BUBBLE_TOP_ABOVE_GROUND;
        _bubble.Position = new Vector2(left + BUBBLE_SIZE * 0.5f, top + BUBBLE_SIZE * 0.5f);
    }

    private Node2D _make_pot()
    {
        var pot = AssetRegistry.instantiate(GardenDefs.POT_SCENE) as Node2D;
        if (pot == null)
        {
            Log.Error("花园：花盆场景实例化失败");
            return new Node2D();
        }
        return pot;
    }

    private async Task _build_body()
    {
        _visual.Scale = Vector2.One;
        if (_sprout != null)
        {
            _sprout.QueueFree();
            _sprout = null;
        }
        if (_plant != null)
        {
            _plant.QueueFree();
            _plant = null;
        }
        var stage = gd_int(data.GetValueOrDefault("stage", (int)GardenDefs.Stage.SPROUT));
        var species = new StringName(gd_str(data.GetValueOrDefault("species", "")));
        _built_stage = stage;
        _built_species = species;
        if (stage == (int)GardenDefs.Stage.SPROUT)
        {
            _sprout = AssetRegistry.instantiate(GardenDefs.SPROUT_SCENE) as Node2D;
            if (_sprout == null)
            {
                Log.Error("花园：幼苗场景实例化失败");
                return;
            }
            _visual.AddChild(_sprout);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!IsInsideTree())
            {
                return;
            }
            _play_scene_anim(_sprout, "ZenGarden_sprout_idle", false, true);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!IsInsideTree())
            {
                return;
            }
            _fit_node(_sprout, 0.0f);
            if (gd_int(data.GetValueOrDefault("direction", 1)) < 0)
            {
                _visual.Scale = new Vector2(-1.0f, _visual.Scale.Y);
            }
            EmitSignal(SignalName.visual_changed);
            return;
        }
        _plant = PlantRegistry.create_animator(ModLoader.Instance.registries, species);
        if (_plant == null)
        {
            Log.Error($"花园：植物 {species} 动画建不起来，退回幼苗");
            _sprout = AssetRegistry.instantiate(GardenDefs.SPROUT_SCENE) as Node2D;
            if (_sprout != null)
            {
                _visual.AddChild(_sprout);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsInsideTree())
                {
                    return;
                }
                _play_scene_anim(_sprout, "ZenGarden_sprout_idle", false, true);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsInsideTree())
                {
                    return;
                }
                _fit_node(_sprout, 0.0f);
            }
            return;
        }
        _visual.AddChild(_plant);
        _plant.play_role(PlantDef.ROLE_IDLE, true);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!IsInsideTree())
        {
            return;
        }
        _fit_node(_plant, 0.0f);
        var scale_factor = 1.0f;
        switch ((GardenDefs.Stage)stage)
        {
            case GardenDefs.Stage.SMALL:
                scale_factor = 0.5f;
                break;
            case GardenDefs.Stage.MEDIUM:
                scale_factor = 0.75f;
                break;
        }
        _visual.Scale = new Vector2(scale_factor, scale_factor);
        if (gd_int(data.GetValueOrDefault("direction", 1)) < 0)
        {
            _visual.Scale = new Vector2(_visual.Scale.X * -1.0f, _visual.Scale.Y);
        }
        _apply_sleep_state();
        _sync_happy_glow();
        EmitSignal(SignalName.visual_changed);
    }

    //endregion

    //region 包围盒

    /// <summary>场景里所有可见 Sprite 拼出来的包围盒（以 root 的父节点坐标为原点）</summary>
    private Rect2 _content_rect(Node root)
    {
        var rect = new Rect2();
        var has = false;
        var parent = root.GetParent();
        var basis = parent is Node2D parent_node
            ? parent_node.GetGlobalTransform().AffineInverse()
            : Transform2D.Identity;
        foreach (var sprite in _all_sprites(root))
        {
            if (sprite.Texture == null || !sprite.Visible || sprite.Modulate.A <= 0.01f)
            {
                continue;
            }
            var xform = basis * sprite.GetGlobalTransform();
            var r_local = _sprite_content_rect(sprite);
            if (r_local.Size.X <= 0.0f || r_local.Size.Y <= 0.0f)
            {
                continue;
            }
            var p0 = xform * r_local.Position;
            var p1 = xform * r_local.End;
            var r = new Rect2(p0, Vector2.Zero).Expand(p1);
            rect = has ? rect.Merge(r) : r;
            has = true;
        }
        return rect;
    }

    /// <summary>贴图实际不透明内容的局部矩形（去掉透明留白，避免盆栽悬空）</summary>
    private Rect2 _sprite_content_rect(Sprite2D sprite)
    {
        var tex = sprite.Texture;
        var size = tex.GetSize();
        var rect = sprite.Centered ? new Rect2(-size * 0.5f, size) : new Rect2(Vector2.Zero, size);
        if (sprite.RegionEnabled)
        {
            var region = sprite.RegionRect.Size;
            return sprite.Centered ? new Rect2(-region * 0.5f, region) : new Rect2(Vector2.Zero, region);
        }
        var img = tex.GetImage();
        if (img == null || img.IsEmpty())
        {
            return rect;
        }
        var used = img.GetUsedRect();
        if (used.Size.X <= 0 || used.Size.Y <= 0)
        {
            return new Rect2();
        }
        var origin = new Vector2(used.Position.X, used.Position.Y);
        if (sprite.Centered)
        {
            origin -= size * 0.5f;
        }
        return new Rect2(origin, new Vector2(used.Size.X, used.Size.Y));
    }

    private List<Sprite2D> _all_sprites(Node node)
    {
        var result = new List<Sprite2D>();
        foreach (var child in node.GetChildren())
        {
            if (child is Sprite2D sprite)
            {
                result.Add(sprite);
            }
            result.AddRange(_all_sprites(child));
        }
        return result;
    }

    /// <summary>把 root 摆到「底边中点 = 父节点原点」</summary>
    private void _fit_node(Node2D root, float bottom, bool center_x = true)
    {
        var rect = _content_rect(root);
        var x = center_x ? -rect.GetCenter().X : 0.0f;
        root.Position = new Vector2(x, -(rect.End.Y - bottom));
    }

    private void _play_scene_anim(Node root, StringName anim_name, bool settle = false, bool loop = false)
    {
        foreach (var child in root.GetChildren())
        {
            if (child is not AnimationPlayer player || !player.HasAnimation(anim_name))
            {
                continue;
            }
            if (loop)
            {
                _make_looping(player, anim_name);
            }
            player.Play(anim_name);
            if (settle)
            {
                // 花盆有“冒出”动画；先落到末帧再量包围盒，否则会按动画起始帧错位
                player.Seek(Math.Max(player.CurrentAnimationLength - 0.001, 0.0), true);
                player.Pause();
            }
            return;
        }
    }

    /// <summary>
    /// 把场景里的一段动画改成循环口径。R2GA 烘出来的 `.res` 全是 `loop = None`、`autoplay` 空，
    /// 播一遍就停在末帧 —— 幼苗的 `ZenGarden_sprout_idle` 只有 1.67 秒，播完就站着不动，
    /// 看着就是「幼苗不会摆」。原版 reanim 的 `anim_idle` 是按 `mAnimRate` 一直循环的
    /// （`Reanimation::Update()` 到末帧回卷），这里照 `ReanimAnimator._loop_variant()` 的口径
    /// 把这支动画的 `LoopMode` 换成 `Linear`（同一份场景资源共用，改一次即可，重复调用无副作用）。
    /// </summary>
    private static void _make_looping(AnimationPlayer player, StringName anim_name)
    {
        var anim = player.GetAnimation(anim_name);
        if (anim == null || anim.LoopMode == Animation.LoopModeEnum.Linear)
        {
            return;
        }
        anim.LoopMode = Animation.LoopModeEnum.Linear;
    }

    //endregion

    //region 推进

    public override void _Process(double delta)
    {
        if (data.Count == 0)
        {
            return;
        }
        var d = (float)delta;
        _reset_future_timers();
        _refresh_left -= d;
        if (_refresh_left <= 0.0f)
        {
            _refresh_left = 0.25f;
            _refresh_need(false);
        }
        if (_bubble_hide_left > 0.0f)
        {
            _bubble_hide_left -= d;
            if (_bubble_hide_left <= 0.0f && _bubble != null)
            {
                _bubble.Visible = false;
            }
        }
        _tick_production(d);
        _tick_flash(d);
        _sync_happy_glow();
    }

    /// <summary>
    /// 快产出时整株闪白：原版 `PlantUpdateProduction()` 在 `mLaunchCounter <= 100`（剩不到 1 秒）时
    /// 把 `mEatenFlashCountdown` 按 `TodAnimateCurve(100,0,counter,0,100)` 顶上去，走的是受击白闪那一套。
    /// 这里直接换算成 `set_flash(1 - 剩余秒)`（0 → 1 线性变白）。
    /// </summary>
    private void _tick_flash(float delta)
    {
        if (_plant == null || !IsInstanceValid(_plant))
        {
            return;
        }
        var stage = gd_int(data.GetValueOrDefault("stage", 0));
        var left = (float)gd_float(data.GetValueOrDefault("launch_counter", 0.0));
        var blinking = stage == (int)GardenDefs.Stage.FULL && is_need_fulfilled_today()
            && left > 0.0f && left <= 1.0f;
        var flash = blinking ? Mathf.Clamp(1.0f - left, 0.0f, 1.0f) : 0.0f;
        // 金水壶的范围高亮压在白闪之上取大的那一个（原版两者都写 `mEatenFlashCountdown`）
        _plant.set_flash(_highlighted ? Mathf.Max(flash, HIGHLIGHT_FLASH) : flash);
    }

    /// <summary>
    /// 范围高亮（原版 `Plant::mHighlighted`）：持金水壶时每帧由
    /// `ZenGardenScreen::_update_gold_water_highlight()` 按指针位置刷新。
    /// </summary>
    public void set_highlight(bool on)
    {
        _highlighted = on;
    }

    /// <summary>
    /// 开心光效（原版 `ZenGarden::AddHappyEffect` / `RemoveHappyEffect`）：
    /// 需求满足且已长成时挂一组 `PottedZenGlow`（有花盆时先叠 `Pot_glow` / 水盆 `Pot_water_top_glow`
    /// 那圈常驻光圈），需求过期就整组收掉。
    /// </summary>
    private void _sync_happy_glow()
    {
        var happy = gd_int(data.GetValueOrDefault("stage", 0)) == (int)GardenDefs.Stage.FULL
            && is_need_fulfilled_today();
        if (happy)
        {
            if (_happy_glow != null && IsInstanceValid(_happy_glow))
            {
                return;
            }
            var aquatic = gd_int(data.GetValueOrDefault("condition", 2)) == 0;
            var pot_area = area == (GardenDefs.Area)(-1) ? GardenDefs.Area.GREENHOUSE : area;
            var with_pot = GardenDefs.uses_pot(pot_area, aquatic);
            // 原版挂点：无盆 `+40,+60`；有盆挂在花盆 `+40,+63`（水生 `+61`）
            var anchor = with_pot
                ? new Vector2(40.0f, aquatic ? 61.0f : 63.0f)
                : new Vector2(40.0f, 60.0f);
            _happy_glow = GardenEffects.happy_glow(this, anchor, with_pot, aquatic);
            return;
        }
        if (_happy_glow != null)
        {
            if (IsInstanceValid(_happy_glow))
            {
                _happy_glow.QueueFree();
            }
            _happy_glow = null;
        }
    }

    /// <summary>
    /// 原版 `ZenGarden::SetPlantState` 的花盆土面：幼苗是普通土，长大后换成
    /// `IMAGE_REANIM_POT_TOP_DARK`（`pak/reanim/Pot_top_dark.png`）；水生的水盆没有土面，不动。
    /// </summary>
    private void _paint_pot()
    {
        if (_pot == null || !IsInstanceValid(_pot))
        {
            return;
        }
        if (gd_int(data.GetValueOrDefault("condition", 2)) == 0)
        {
            return;
        }
        var top = _pot.GetNodeOrNull<Sprite2D>("Pot_top");
        if (top == null)
        {
            return;
        }
        var stage = gd_int(data.GetValueOrDefault("stage", 0));
        var dark = AssetRegistry.get_texture(POT_TOP_DARK_TEXTURE);
        var normal = AssetRegistry.get_texture(POT_TOP_TEXTURE);
        if (stage == (int)GardenDefs.Stage.SPROUT)
        {
            if (normal != null)
            {
                top.Texture = normal;
            }
            top.Modulate = Colors.White;
            return;
        }
        if (dark != null)
        {
            top.Texture = dark;
        }
        top.Modulate = Colors.White;
    }

    /// <summary>
    /// 夜行植物白天在阳光房里是睡着的（原版 `SetSleeping(true)`，开心时不睡）
    /// </summary>
    private void _apply_sleep_state()
    {
        if (_plant == null || !IsInstanceValid(_plant))
        {
            return;
        }
        var stage = gd_int(data.GetValueOrDefault("stage", 0));
        var species = new StringName(gd_str(data.GetValueOrDefault("species", "")));
        var should_sleep = stage != (int)GardenDefs.Stage.SPROUT
            && GardenDefs.is_nocturnal(species)
            && !is_need_fulfilled_today();
        if (should_sleep == _sleeping)
        {
            return;
        }
        if (should_sleep)
        {
            _sleeping = _plant.play_role(PlantDef.ROLE_SLEEP, true);
            return;
        }
        _sleeping = false;
        _plant.play_role(PlantDef.ROLE_IDLE, true);
    }

    private void _tick_production(float delta)
    {
        if (gd_int(data.GetValueOrDefault("stage", 0)) != (int)GardenDefs.Stage.FULL)
        {
            return;
        }
        if (!is_need_fulfilled_today())
        {
            return;
        }
        var speed = is_high_on_chocolate() ? 2.0f : 1.0f;
        var counter = gd_float(data.GetValueOrDefault("launch_counter", 0.0)) - delta * speed;
        if (counter > 0.0)
        {
            data["launch_counter"] = counter;
            return;
        }
        _reset_launch_counter();
        var minutes = get_minutes_since_happy();
        var ratio = Mathf.Clamp((minutes - GardenDefs.PRODUCTION_SLOW_START_MINUTES)
            / (GardenDefs.PRODUCTION_SLOW_FULL_MINUTES - GardenDefs.PRODUCTION_SLOW_START_MINUTES), 0.0f, 1.0f);
        var hit = (int)GD.RandRange(0, 999) + (int)Mathf.Lerp(0.0f, 80.0f, ratio);
        _drop_coin(hit < 100 ? 1 : 0);
    }

    private void _reset_launch_counter()
    {
        var minutes = get_minutes_since_happy();
        var ratio = Mathf.Clamp((minutes - GardenDefs.PRODUCTION_SLOW_START_MINUTES)
            / (GardenDefs.PRODUCTION_SLOW_FULL_MINUTES - GardenDefs.PRODUCTION_SLOW_START_MINUTES), 0.0f, 1.0f);
        var max_seconds = Mathf.Lerp(GardenDefs.PRODUCTION_MIN_SECONDS, GardenDefs.PRODUCTION_MAX_SECONDS, ratio);
        data["launch_counter"] = GD.RandRange((double)GardenDefs.PRODUCTION_MIN_SECONDS, (double)max_seconds);
    }

    //endregion

    //region 需求

    public int get_now()
    {
        return GardenSave.now();
    }

    /// <summary>这株植物现在想被怎么照顾（原版 `GetPlantsNeed` 的移植）</summary>
    public GardenDefs.Need get_need()
    {
        if (data.Count == 0)
        {
            return GardenDefs.Need.NONE;
        }
        var stage = gd_int(data.GetValueOrDefault("stage", 0));
        var species = new StringName(gd_str(data.GetValueOrDefault("species", "")));
        if (stage != (int)GardenDefs.Stage.SPROUT && GardenDefs.is_nocturnal(species)
            && area == GardenDefs.Area.GREENHOUSE)
        {
            return GardenDefs.Need.NONE;
        }
        if (was_fertilized_in_last_hour() || is_need_fulfilled_today())
        {
            return GardenDefs.Need.NONE;
        }
        var now = get_now();
        var last_watered = gd_int(data.GetValueOrDefault("last_watered", 0));
        var too_long = now - last_watered > GardenDefs.WATER_NEED_INTERVAL;
        var too_short = now - last_watered < GardenDefs.WATER_MIN_INTERVAL;
        var aquatic = gd_int(data.GetValueOrDefault("condition", 2)) == 0;
        if (aquatic && stage != (int)GardenDefs.Stage.SPROUT)
        {
            if (stage == (int)GardenDefs.Stage.FULL)
            {
                if (should_refresh_need())
                {
                    return GardenDefs.Need.NONE;
                }
                return (GardenDefs.Need)gd_int(data.GetValueOrDefault("daily_need", 0));
            }
            if (area != GardenDefs.Area.AQUARIUM)
            {
                return GardenDefs.Need.NONE;
            }
            return GardenDefs.Need.FERTILIZER;
        }
        if (!too_long)
        {
            return GardenDefs.Need.NONE;
        }
        if (gd_int(data.GetValueOrDefault("times_fed", 0))
            < gd_int(data.GetValueOrDefault("feedings_per_grow", 5)))
        {
            return GardenDefs.Need.WATER;
        }
        if (too_short)
        {
            return GardenDefs.Need.NONE;
        }
        if (stage != (int)GardenDefs.Stage.FULL)
        {
            return GardenDefs.Need.FERTILIZER;
        }
        if (should_refresh_need())
        {
            return GardenDefs.Need.NONE;
        }
        var daily = gd_int(data.GetValueOrDefault("daily_need", 0));
        if (daily != (int)GardenDefs.Need.NONE)
        {
            return (GardenDefs.Need)daily;
        }
        return GardenDefs.Need.WATER;
    }

    public bool is_need_fulfilled_today()
    {
        var now = get_now();
        var last = gd_int(data.GetValueOrDefault("last_fulfilled", 0));
        if (last > 0 && now - last < GardenDefs.HAPPY_LASTS)
        {
            return true;
        }
        if (last <= 0)
        {
            return false;
        }
        return _day_key(now) <= _day_key(last);
    }

    public bool should_refresh_need()
    {
        var now = get_now();
        var last_watered = gd_int(data.GetValueOrDefault("last_watered", 0));
        if (now - last_watered < GardenDefs.HAPPY_LASTS)
        {
            return false;
        }
        return _day_key(now) > _day_key(last_watered);
    }

    public bool was_fertilized_in_last_hour()
    {
        return get_now() - gd_int(data.GetValueOrDefault("last_fertilized", 0)) < GardenDefs.FERTILIZED_LASTS;
    }

    public bool is_high_on_chocolate()
    {
        return get_now() - gd_int(data.GetValueOrDefault("last_chocolate", 0)) < GardenDefs.CHOCOLATE_LASTS;
    }

    public bool can_have_chocolate()
    {
        return gd_int(data.GetValueOrDefault("stage", 0)) == (int)GardenDefs.Stage.FULL
            && is_need_fulfilled_today() && !is_high_on_chocolate();
    }

    public int get_minutes_since_happy()
    {
        if (is_high_on_chocolate())
        {
            return 0;
        }
        var minutes = (get_now() - gd_int(data.GetValueOrDefault("last_fulfilled", 0))) / 60;
        return Math.Max(minutes, 0);
    }

    /// <summary>`YYYYMMDD` 的整数形式（跨自然日判定）</summary>
    private static int _day_key(int unix_time)
    {
        var text = Time.GetDatetimeStringFromUnixTime(unix_time, true);
        var head = text.Length >= 10 ? text.Substring(0, 10) : text;
        return head.Replace("-", "").ToInt();
    }

    private void _reset_future_timers()
    {
        var now = get_now();
        foreach (var key in new[] { "last_watered", "last_fulfilled", "last_fertilized", "last_chocolate" })
        {
            if (gd_int(data.GetValueOrDefault(key, 0)) > now)
            {
                data[key] = 0;
            }
        }
    }

    private void _refresh_need(bool force)
    {
        if (_bubble == null)
        {
            return;
        }
        var need = get_need();
        if (!force && need == _need)
        {
            return;
        }
        _need = need;
        _bubble.Visible = !suppress_bubble && need != GardenDefs.Need.NONE;
        _apply_sleep_state();
        _paint_pot();
        if (!_bubble.Visible)
        {
            return;
        }
        // 原版四类需求里除水以外都走 `zen_need_icons`：肥料袋 cel 0、杀虫 cel 1、音符 cel 2
        _need_icon.Visible = need == GardenDefs.Need.FERTILIZER || need == GardenDefs.Need.BUG_SPRAY
            || need == GardenDefs.Need.PHONOGRAPH;
        _water_icon.Visible = need == GardenDefs.Need.WATER;
        if (_need_icon.Visible)
        {
            var index = GardenDefs.NEED_ICONS.GetValueOrDefault((int)need, 0);
            _need_icon.RegionRect = new Rect2(index * 30, 0, 30, 30);
            // 音符的 cel 在原版里比其他两格再左 1px（`DrawImageCel(..., 60, 7, 2)`）
            _need_icon.Position = _bubble_local(need == GardenDefs.Need.PHONOGRAPH
                ? PHONOGRAPH_ICON_TOP_LEFT
                : NEED_ICON_TOP_LEFT);
        }
        // 气泡按原版 `DrawPlantOverlay` 的锚点挂在盆口右上方（无盆时挂在地面右上方），
        // 不再随植物包围盒高度浮动：原版气泡相对格子是固定的，幼苗长成后位置不动。
        _place_bubble();
        _bubble_hide_left = 0.0f;
    }

    /// <summary>点中时把需求气泡再亮一下（原版气泡常驻；这里给一个 2 秒的提示）</summary>
    public void flash_bubble()
    {
        if (_need == GardenDefs.Need.NONE || _bubble == null)
        {
            return;
        }
        _bubble.Visible = true;
        _bubble_hide_left = 2.0f;
    }

    //endregion

    //region 照顾

    /// <summary>用工具满足需求；工具不匹配返回 false（不扣库存由调用方判断）</summary>
    public bool satisfy(GardenDefs.Tool need_tool)
    {
        var need = get_need();
        if (need == GardenDefs.Need.NONE)
        {
            return false;
        }
        switch (need_tool)
        {
            case GardenDefs.Tool.WATERING_CAN:
            case GardenDefs.Tool.GOLD_WATERING_CAN:
                if (need != GardenDefs.Need.WATER)
                {
                    return false;
                }
                _water();
                break;
            case GardenDefs.Tool.FERTILIZER:
                if (need != GardenDefs.Need.FERTILIZER)
                {
                    return false;
                }
                _fertilize();
                break;
            case GardenDefs.Tool.BUG_SPRAY:
                if (need != GardenDefs.Need.BUG_SPRAY)
                {
                    return false;
                }
                _fulfill();
                break;
            case GardenDefs.Tool.PHONOGRAPH:
                if (need != GardenDefs.Need.PHONOGRAPH)
                {
                    return false;
                }
                _fulfill();
                break;
            default:
                return false;
        }
        _refresh_need(true);
        return true;
    }

    private void _water()
    {
        data["times_fed"] = gd_int(data.GetValueOrDefault("times_fed", 0)) + 1;
        data["last_watered"] = get_now() - (int)GD.RandRange(0, 8);
        _drop_coin(0);
        if (gd_int(data.GetValueOrDefault("stage", 0)) == (int)GardenDefs.Stage.FULL
            && gd_int(data.GetValueOrDefault("daily_need", 0)) == (int)GardenDefs.Need.NONE)
        {
            var pool = new[] { (int)GardenDefs.Need.BUG_SPRAY, (int)GardenDefs.Need.PHONOGRAPH };
            data["daily_need"] = pool[(int)GD.RandRange(0, pool.Length - 1)];
        }
    }

    private void _fertilize()
    {
        data["last_fertilized"] = get_now();
        data["daily_need"] = (int)GardenDefs.Need.NONE;
        data["times_fed"] = 0;
        var stage = gd_int(data.GetValueOrDefault("stage", 0));
        if (stage < (int)GardenDefs.Stage.FULL)
        {
            stage += 1;
            data["stage"] = stage;
        }
        switch ((GardenDefs.Stage)stage)
        {
            case GardenDefs.Stage.SMALL:
                _drop_coin(1);
                break;
            case GardenDefs.Stage.MEDIUM:
                _drop_coin(1);
                _drop_coin(1);
                break;
            case GardenDefs.Stage.FULL:
                _drop_coin(2);
                if (new StringName(gd_str(data.GetValueOrDefault("species", ""))) != "pvz:marigold")
                {
                    _drop_coin(2);
                }
                break;
        }
        if (stage != _built_stage || (stage == (int)GardenDefs.Stage.SMALL && _plant == null))
        {
            _ = _build_body();
        }
        EmitSignal(SignalName.visual_changed);
    }

    /// <summary>
    /// 满足一次日常需求（杀虫 / 留声机）：原版 `PlantFulfillNeed` 掉 1 枚**金币**，
    /// 夜行或水生再多 2 枚
    /// </summary>
    private void _fulfill()
    {
        data["last_fulfilled"] = get_now();
        data["daily_need"] = (int)GardenDefs.Need.NONE;
        data["times_fed"] = 0;
        _drop_coin(1);
        if (gd_int(data.GetValueOrDefault("condition", 2)) == 0
            || GardenDefs.is_nocturnal(new StringName(gd_str(data.GetValueOrDefault("species", "")))))
        {
            _drop_coin(1);
            _drop_coin(1);
        }
    }

    public bool feed_chocolate()
    {
        if (!can_have_chocolate())
        {
            return false;
        }
        data["last_chocolate"] = get_now();
        // 原版 `mLaunchCounter = 60` tick = 0.6 秒（100 tick/s），几乎立刻就掉下一枚
        data["launch_counter"] = 0.6;
        return true;
    }

    private void _drop_coin(int kind)
    {
        var world = GlobalPosition + new Vector2(GardenDefs.CELL_SIZE.X * 0.5f, 26.0f);
        EmitSignal(SignalName.coin_requested, kind, world);
    }

    //endregion

    /// <summary>植物数据副本（落盘 / 搬盆时用，绝不把内部字典交出去）</summary>
    public GodotDictionary get_data()
    {
        return data.Duplicate(true);
    }

    //region 宽松取值（GDScript `int() / float() / str()` 的等价物）

    private static int gd_int(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Bool:
                return value.AsBool() ? 1 : 0;
            case Variant.Type.Int:
                return (int)value.AsInt64();
            case Variant.Type.Float:
                return (int)value.AsDouble();
            case Variant.Type.String:
            case Variant.Type.StringName:
                return value.AsString().ToInt();
            default:
                return 0;
        }
    }

    private static double gd_float(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Bool:
                return value.AsBool() ? 1.0 : 0.0;
            case Variant.Type.Int:
                return value.AsInt64();
            case Variant.Type.Float:
                return value.AsDouble();
            case Variant.Type.String:
            case Variant.Type.StringName:
                return value.AsString().ToFloat();
            default:
                return 0.0;
        }
    }

    private static string gd_str(Variant value)
    {
        if (value.VariantType == Variant.Type.Nil)
        {
            return "";
        }
        if (value.VariantType == Variant.Type.String || value.VariantType == Variant.Type.StringName)
        {
            return value.AsString();
        }
        return value.ToString();
    }

    //endregion
}
