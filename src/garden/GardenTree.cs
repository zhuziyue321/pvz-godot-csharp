using Godot;
using System;

namespace Pvz;

/// <summary>
/// 智慧树：买下后占满第 4 页，喂树肥料长高，点树听它唠叨。
///
/// 外观档位 / 贴图摆放照 `../Dream` 的 `const_tree_of_wisdom.gd`（取自原版
/// `treeofWisdom.reanim` 各部件的首帧坐标）；这里没有 51 档生长动画，
/// 用 10 档静态贴图 + 长高时的一次缩放脉冲代替（差异写进 `docs/模块/禅境花园.md`）。
///
/// 节点只负责画：高度 / 是否已买在 `GardenSave`，喂食由界面扣库存后调 `grow()`。
/// **没有 .tscn**，树干 / 树根 / 草地 / 背景 / 高度牌 / 说话气泡全部代码建。
///
/// 移植自 `src/garden/garden_tree.gd`（`extends Node2D`）。源版用 `tween_property(self, "_pulse", ...)`
/// 补间私有字段；C# 的私有字段不是 Godot 属性，这里改成 `TweenMethod` 逐帧写 `_pulse`，
/// 缓动仍是 `TRANS_BACK / EASE_OUT`。
/// </summary>
public partial class GardenTree : Node2D
{
    /// <summary>树说了一句话（界面目前不接，留给以后做字幕 / 语音）</summary>
    [Signal]
    public delegate void spokeEventHandler(string text);

    public const string BG = "res://pak/reanim/tree_bg.jpg";
    public const string GRASS = "res://assets/reanim/tree/tree_grass.png";
    public const float GRASS_Y = 393.0f;

    /// <summary>
    /// 树顶云（`REANIM_TREEOFWISDOM_CLOUDS`，R2Ga 把 6 朵云烘成一条 52 秒的
    /// `ALL_ANIMS`；原版是 6 个独立 reanim 按 −60~20 秒的随机计数错开播）
    /// </summary>
    public const string CLOUDS_SCENE = "res://assets/reanim/garden/tree_of_wisdom/TreeOfWisdomClouds.tscn";
    public static readonly StringName CLOUD_ANIM = "ALL_ANIMS";
    public const string BUBBLE = "res://pak/images/Store_SpeechBubble2.png";
    /// <summary>`[TREE_OF_WISDOM_HIEGHT]` 取不到时的兜底（原版 key 拼错成 HIEGHT）</summary>
    public const string HEIGHT_TEXT = "{HEIGHT}英尺高";
    public const int MAX_HEIGHT = 1000;
    public const string UI_FONT = "res://assets/fonts/方正少儿_GBK.ttf";

    /// <summary>原版 `STATECHALLENGE_TREE_*` 三个状态（秒口径）</summary>
    private const int STATE_WAITING = 0;
    private const int STATE_TALKING = 1;
    private const int STATE_JUST_GREW = 2;

    /// <summary>档位起始高度（下标 = 档位；最高档跟 `MAX_HEIGHT` 对齐，否则永远画不到）</summary>
    public static readonly int[] STAGE_MIN_HEIGHT = { 0, 1, 3, 6, 11, 21, 41, 101, 501, 1000 };

    /// <summary>一档外观：树干 / 树根的贴图与摆放（`root` 为空 = 这一档还没有大树根）</summary>
    private sealed class StageInfo
    {
        public string trunk = "";
        public Vector2 trunk_pos = Vector2.Zero;
        public Vector2 trunk_scale = Vector2.One;
        public string root = "";
        public Vector2 root_pos = Vector2.Zero;
        public Vector2 root_scale = Vector2.One;
    }

    private static readonly StageInfo[] STAGES =
    {
        new()
        {
            trunk = "res://pak/reanim/tree01.png", trunk_pos = new Vector2(385.6f, 405.1f),
            trunk_scale = new Vector2(1.0f, 0.324f), root = "", root_pos = Vector2.Zero,
            root_scale = Vector2.One,
        },
        new()
        {
            trunk = "res://pak/reanim/tree1.png", trunk_pos = new Vector2(381.0f, 308.2f),
            trunk_scale = new Vector2(1.0f, 1.196f), root = "", root_pos = Vector2.Zero,
            root_scale = Vector2.One,
        },
        new()
        {
            trunk = "res://pak/reanim/tree2.png", trunk_pos = new Vector2(372.7f, 249.0f),
            trunk_scale = Vector2.One, root = "", root_pos = Vector2.Zero,
            root_scale = Vector2.One,
        },
        new()
        {
            trunk = "res://pak/reanim/tree3.png", trunk_pos = new Vector2(326.7f, 160.0f),
            trunk_scale = new Vector2(1.032f, 1.032f), root = "", root_pos = Vector2.Zero,
            root_scale = Vector2.One,
        },
        new()
        {
            trunk = "res://pak/reanim/tree4.png", trunk_pos = new Vector2(305.0f, 74.2f),
            trunk_scale = Vector2.One, root = "res://pak/reanim/tree_overlay4.png",
            root_pos = new Vector2(347.4f, 392.2f), root_scale = Vector2.One,
        },
        new()
        {
            trunk = "res://pak/reanim/tree5.png", trunk_pos = new Vector2(261.5f, 10.5f),
            trunk_scale = Vector2.One, root = "res://pak/reanim/tree_overlay5.png",
            root_pos = new Vector2(337.6f, 385.5f), root_scale = Vector2.One,
        },
        new()
        {
            trunk = "res://assets/reanim/tree/tree6.png", trunk_pos = new Vector2(160.7f, -51.4f),
            trunk_scale = new Vector2(0.959f, 1.0f), root = "res://pak/reanim/tree_overlay6.png",
            root_pos = new Vector2(294.7f, 373.6f), root_scale = new Vector2(0.959f, 1.0f),
        },
        new()
        {
            trunk = "res://assets/reanim/tree/tree7.png", trunk_pos = new Vector2(45.6f, -86.4f),
            trunk_scale = new Vector2(0.903f, 1.051f), root = "res://pak/reanim/tree_overlay7.png",
            root_pos = new Vector2(242.4f, 347.5f), root_scale = new Vector2(0.903f, 1.051f),
        },
        new()
        {
            trunk = "res://assets/reanim/tree/tree8.png", trunk_pos = new Vector2(34.0f, -100.3f),
            trunk_scale = new Vector2(0.906f, 1.086f), root = "res://assets/reanim/tree/tree_overlay8.png",
            root_pos = new Vector2(197.3f, 335.9f), root_scale = new Vector2(0.906f, 1.086f),
        },
        new()
        {
            trunk = "res://assets/reanim/tree/tree9.png", trunk_pos = new Vector2(158.7f, -89.9f),
            trunk_scale = new Vector2(1.0f, 1.063f), root = "res://assets/reanim/tree/tree_overlay9.png",
            root_pos = new Vector2(158.1f, 314.8f), root_scale = new Vector2(1.0f, 1.063f),
        },
    };

    public int height = 0;

    private Sprite2D _trunk = null;
    private Sprite2D _hover = null;
    private Sprite2D _root = null;
    private Label _height_label = null;
    private Sprite2D _bubble = null;
    private Label _bubble_label = null;
    private float _pulse = 0.0f;

    /// <summary>原版 `mChallengeState` / `mChallengeStateCounter`（秒）</summary>
    private int _state = STATE_WAITING;
    private float _state_left = 0.0f;

    /// <summary>当前说的是 `[TREE_OF_WISDOM_&lt;index&gt;]` 哪一条（原版 `mTreeOfWisdomTalkIndex`）</summary>
    private int _talk_index = 0;

    //region 装配

    public void setup(int p_height)
    {
        Position = Vector2.Zero;
        ZIndex = 5;
        _add_background();
        _add_grass();
        _add_clouds();
        _trunk = new Sprite2D { Centered = false };
        AddChild(_trunk);
        // 原版 `mEnableExtraOverlayDraw`：鼠标拿树肥料指着树时给树身叠一层加色白
        _hover = new Sprite2D
        {
            Centered = false,
            Visible = false,
            Name = "HoverOverlay",
            Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add },
        };
        AddChild(_hover);
        _root = new Sprite2D { Centered = false, ZIndex = 1 };
        AddChild(_root);
        _build_label();
        _build_bubble();
        build_hit();
        set_height(p_height, false);
        _state = STATE_WAITING;
        _state_left = (float)GD.RandRange(7.0, 15.0);
    }

    private void _add_background()
    {
        AddChild(new Sprite2D
        {
            Texture = AssetRegistry.get_texture(BG),
            Centered = false,
            ZIndex = -10,
            Name = "Background",
        });
    }

    private void _add_grass()
    {
        AddChild(new Sprite2D
        {
            Texture = AssetRegistry.get_texture(GRASS),
            Centered = false,
            Position = new Vector2(0, GRASS_Y),
            ZIndex = 2,
            Name = "Grass",
        });
    }

    /// <summary>
    /// 树顶云：原版 `TreeOfWisdomInit()` 建 6 个 `REANIM_TREEOFWISDOM_CLOUDS`，各自
    /// `PlayReanim("Cloud1..6")` 并把 `mAnimTime` 随机错开到 −60~20 秒。这里实例化烘好的
    /// 一条合动画循环播（`TreeOfWisdomClouds.tscn` 里 6 朵云的贴图轨道都在这条 52 秒动画里）。
    /// </summary>
    private void _add_clouds()
    {
        var clouds = AssetRegistry.instantiate(CLOUDS_SCENE) as Node2D;
        if (clouds == null)
        {
            Log.Warn("智慧树：云场景实例化失败，跳过树顶云");
            return;
        }
        clouds.Name = "Clouds";
        clouds.ZIndex = -1;
        AddChild(clouds);
        var player = clouds.GetNodeOrNull<AnimationPlayer>("AnimLib");
        if (player == null)
        {
            Log.Warn("智慧树：云场景里没有 AnimLib，跳过云动画");
            return;
        }
        player.Play(CLOUD_ANIM);
    }

    private void _build_label()
    {
        _height_label = new Label
        {
            Position = new Vector2(300, 82),
            Size = new Vector2(200, 30),
            HorizontalAlignment = HorizontalAlignment.Center,
            ZIndex = 30,
            Name = "HeightLabel",
        };
        _height_label.AddThemeFontOverride("font", AssetRegistry.get_font(UI_FONT));
        _height_label.AddThemeFontSizeOverride("font_size", 24);
        _height_label.AddThemeColorOverride("font_outline_color", Colors.Black);
        _height_label.AddThemeConstantOverride("outline_size", 4);
        AddChild(_height_label);
    }

    private void _build_bubble()
    {
        _bubble = new Sprite2D
        {
            Texture = AssetRegistry.get_texture(BUBBLE),
            Centered = false,
            Position = new Vector2(252, 118),
            ZIndex = 40,
            Visible = false,
            Name = "Bubble",
        };
        AddChild(_bubble);
        _bubble_label = new Label
        {
            Position = new Vector2(25, 6),
            Size = new Vector2(233, 144),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _bubble_label.AddThemeFontOverride("font", AssetRegistry.get_font(UI_FONT));
        _bubble_label.AddThemeFontSizeOverride("font_size", 16);
        _bubble_label.AddThemeColorOverride("font_color", Colors.Black);
        _bubble.AddChild(_bubble_label);
    }

    /// <summary>点树的判定（树干大致区域；树越高，点得越高）</summary>
    public void build_hit()
    {
    }

    public bool can_hit(Vector2 point)
    {
        return new Rect2(40.0f, 0.0f, 720.0f, 580.0f).HasPoint(point);
    }

    //endregion

    //region 高度 / 台词

    /// <summary>
    /// 鼠标拿树肥料指着树时的加色白（原版 `mExtraOverlayColor = Color(255,255,255,32)`，
    /// 只画在 `aMouseOn` 的那几帧）
    /// </summary>
    public void set_hover(bool on)
    {
        if (_hover == null)
        {
            return;
        }
        _hover.Visible = on && _trunk.Visible;
        if (_hover.Visible)
        {
            _hover.Modulate = new Color(1, 1, 1, 32.0f / 255.0f);
        }
    }

    public void set_height(int value, bool animate = true)
    {
        height = Math.Clamp(value, 0, MAX_HEIGHT);
        var info = STAGES[stage_index(height)];
        _trunk.Texture = AssetRegistry.get_texture(info.trunk);
        _trunk.Position = info.trunk_pos;
        _trunk.Scale = info.trunk_scale;
        _hover.Texture = _trunk.Texture;
        _hover.Position = info.trunk_pos;
        _hover.Scale = info.trunk_scale;
        _root.Visible = !string.IsNullOrEmpty(info.root);
        if (_root.Visible)
        {
            _root.Texture = AssetRegistry.get_texture(info.root);
            _root.Position = info.root_pos;
            _root.Scale = info.root_scale;
        }
        _height_label.Text = LawnStrings.has("TREE_OF_WISDOM_HIEGHT")
            ? LawnStrings.format("TREE_OF_WISDOM_HIEGHT", ("{HEIGHT}", height.ToString()))
            : HEIGHT_TEXT.Replace("{HEIGHT}", height.ToString());
        // 原版只在树高 ≥50 英尺后才在树顶挂「N英尺高」牌子（`aCurSize >= 50`）
        _height_label.Visible = height >= 50;
        if (animate)
        {
            _pulse = 1.0f;
            var tween = CreateTween();
            tween.TweenMethod(Callable.From<float>(value_now => _pulse = value_now), 1.0f, 0.0f, 0.45)
                .SetTrans(Tween.TransitionType.Back)
                .SetEase(Tween.EaseType.Out);
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>
    /// 原版 `Challenge::TreeOfWisdomUpdate()` 的状态机（tick→秒）：
    /// `WAITING` 700~1500 tick → `BABBLING` 400 tick → 说完回到 `WAITING`（700~1000 tick）；
    /// 刚施肥 `JUST_GREW` 120 tick → `GIVE_WISDOM` 1000 tick；
    /// 只有"重复那句 500"（`TreeOfWisdomSayRepeat`）说完再抽一次、停 600 tick。
    /// </summary>
    public override void _Process(double delta)
    {
        if (_pulse > 0.0f)
        {
            var s = 1.0f + _pulse * 0.03f;
            _trunk.Scale = STAGES[stage_index(height)].trunk_scale * s;
        }
        _state_left -= (float)delta;
        if (_state_left > 0.0f)
        {
            return;
        }
        switch (_state)
        {
            case STATE_JUST_GREW:
                give_wisdom();
                break;
            case STATE_WAITING:
                babble();
                break;
            default:
                if (_talk_index == 500)
                {
                    say_repeat();
                }
                else
                {
                    _state = STATE_WAITING;
                    _state_left = (float)GD.RandRange(7.0, 10.0);
                    _bubble.Visible = false;
                }
                break;
        }
    }

    /// <summary>原版 `TreeOfWisdomBabble()`：小苗求肥料 / 三成概率"再说一遍"提示 / 按体量挑台词</summary>
    private void babble()
    {
        var size = height;
        var hit = (int)GD.RandRange(0, 2);
        int index;
        if (size <= 1)
        {
            index = 600;
        }
        else if (hit == 0 && size >= 5)
        {
            index = 500;
        }
        else if (hit == 1)
        {
            index = (int)GD.RandRange(101, 110);
        }
        else
        {
            index = (int)GD.RandRange(0, 3) + (size < 12 ? 201 : size < 50 ? 301 : 401);
        }
        talk_index(index, 4.0f);
    }

    /// <summary>原版 `TreeOfWisdomSayRepeat()`：1/47 概率蹦出 800/900/1000，否则 2~体量随机</summary>
    private void say_repeat()
    {
        var size = height;
        int index;
        if (size >= 100 && GD.RandRange(0, 46) == 0)
        {
            index = 800;
        }
        else if (size >= 500 && GD.RandRange(0, 46) == 0)
        {
            index = 900;
        }
        else if (size >= 1000 && GD.RandRange(0, 46) == 0)
        {
            index = 1000;
        }
        else
        {
            index = (int)GD.RandRange(2, Math.Clamp(size, 3, 49));
        }
        talk_index(index, 6.0f);
    }

    /// <summary>原版 `TreeOfWisdomGiveWisdom()`：按体量挑 1~49，100/500/1000 英尺各有一句专属</summary>
    private void give_wisdom()
    {
        var size = height;
        int index;
        if (size == 100)
        {
            index = 800;
        }
        else if (size == 500)
        {
            index = 900;
        }
        else if (size == 1000)
        {
            index = 1000;
        }
        else if (size > 1000)
        {
            index = 1100;
        }
        else
        {
            index = Math.Clamp(size - 1, 1, 49);
        }
        talk_index(index, 10.0f);
    }

    private void talk_index(int index, float seconds)
    {
        _talk_index = index;
        _state = STATE_TALKING;
        _state_left = seconds;
        say(LawnStrings.get($"TREE_OF_WISDOM_{index}"), seconds);
    }

    public void grow()
    {
        if (height >= MAX_HEIGHT)
        {
            give_wisdom();
            return;
        }
        set_height(height + 1);
        if (height > 1)
        {
            _state = STATE_JUST_GREW;
            _state_left = 1.2f;
        }
        else
        {
            _state = STATE_WAITING;
            _state_left = (float)GD.RandRange(7.0, 15.0);
        }
    }

    public void say(string text, float seconds = 6.0f)
    {
        _bubble_label.Text = text;
        _bubble.Visible = true;
        EmitSignal(SignalName.spoke, text);
    }

    /// <summary>点树赐智慧：原版 `TreeOfWisdomGiveWisdom()` 说完停 10 秒（1000 tick）</summary>
    public void talk()
    {
        give_wisdom();
    }

    /// <summary>该高度显示第几档外观</summary>
    public static int stage_index(int value)
    {
        var stage = 0;
        for (var i = 0; i < STAGES.Length; i++)
        {
            if (value >= STAGE_MIN_HEIGHT[i])
            {
                stage = i;
            }
        }
        return stage;
    }

    //endregion
}
