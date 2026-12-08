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
    public const string BUBBLE = "res://pak/images/Store_SpeechBubble2.png";
    public const string HEIGHT_TEXT = "{0}英尺高";
    public const int MAX_HEIGHT = 1000;
    public const string UI_FONT = "res://assets/fonts/方正少儿_GBK.ttf";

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

    private static readonly string[] WISDOM =
    {
        "智慧就像阳光，越多越好。",
        "别只盯着草坪，偶尔也抬头看看天空。",
        "慢一点，植物长得比你想的要快。",
        "每一枚金币，都是一次浇水换来的。",
        "我见过最高的树，也见过最笨的僵尸。",
        "想让我长高？给我带点树肥料来。",
        "花园里的每一株植物，都记得你的手。",
        "僵尸不会敲门，但小推车会。",
        "别把水浇在蜗牛身上，它已经够慢了。",
        "一株植物长成什么样，全看照顾它的人。",
    };

    public int height = 0;

    private Sprite2D _trunk = null;
    private Sprite2D _root = null;
    private Label _height_label = null;
    private Sprite2D _bubble = null;
    private Label _bubble_label = null;
    private float _bubble_left = 0.0f;
    private float _pulse = 0.0f;

    //region 装配

    public void setup(int p_height)
    {
        Position = Vector2.Zero;
        ZIndex = 5;
        _add_background();
        _add_grass();
        _trunk = new Sprite2D { Centered = false };
        AddChild(_trunk);
        _root = new Sprite2D { Centered = false, ZIndex = 1 };
        AddChild(_root);
        _build_label();
        _build_bubble();
        build_hit();
        set_height(p_height, false);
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

    public void set_height(int value, bool animate = true)
    {
        height = Math.Clamp(value, 0, MAX_HEIGHT);
        var info = STAGES[stage_index(height)];
        _trunk.Texture = AssetRegistry.get_texture(info.trunk);
        _trunk.Position = info.trunk_pos;
        _trunk.Scale = info.trunk_scale;
        _root.Visible = !string.IsNullOrEmpty(info.root);
        if (_root.Visible)
        {
            _root.Texture = AssetRegistry.get_texture(info.root);
            _root.Position = info.root_pos;
            _root.Scale = info.root_scale;
        }
        _height_label.Text = string.Format(HEIGHT_TEXT, height);
        // 原版只在树高过 50 英尺后才在树顶挂「N feet」牌子
        _height_label.Visible = height > 50;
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

    public override void _Process(double delta)
    {
        if (_pulse > 0.0f)
        {
            var s = 1.0f + _pulse * 0.03f;
            _trunk.Scale = STAGES[stage_index(height)].trunk_scale * s;
        }
        if (_bubble_left > 0.0f)
        {
            _bubble_left -= (float)delta;
            if (_bubble_left <= 0.0f && _bubble != null)
            {
                _bubble.Visible = false;
            }
        }
    }

    public void grow()
    {
        if (height >= MAX_HEIGHT)
        {
            say("我已经够高了，再高就要碰到月亮了。");
            return;
        }
        var stage_before = stage_index(height);
        set_height(height + 1);
        if (stage_index(height) > stage_before)
        {
            say(GD.Randf() < 0.5f
                ? WISDOM[stage_index(height) % WISDOM.Length]
                : "我又长高了一英尺。");
        }
    }

    public void say(string text)
    {
        _bubble_label.Text = text;
        _bubble.Visible = true;
        _bubble_left = 6.0f;
        EmitSignal(SignalName.spoke, text);
    }

    public void talk()
    {
        say(height <= 0 ? "我还只是一棵小苗……给我点树肥料吧。" : WISDOM[(int)GD.RandRange(0, WISDOM.Length - 1)]);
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
