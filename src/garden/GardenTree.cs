using Godot;
using System;

namespace Pvz;

/// <summary>
/// 智慧树：买下后占满第 4 页，喂树肥料长高，点树听它唠叨。
///
/// 外观走原版 `treeofWisdom.reanim` 烘出来的 51 段生长动画（`anim_grow1..51`），
/// 不再手拼 10 档静态贴图 —— 原版 `Challenge::TreeOfWisdomInit()` 就是
/// `PlayReanim(StrFormat("anim_grow%d", ClampInt(size, 1, 51)), PLAY_ONCE_AND_HOLD, 0, 18.0f)`，
/// 施肥那一下 `TreeOfWisdomGrow()` 换 8 fps 从头播一遍。
///
/// 节点只负责画：高度 / 是否已买在 `GardenSave`，喂食由界面扣库存后调 `grow()`。
/// **没有 .tscn**，场景树全部代码建；树身来自 `TreeOfWisdom.tscn`（52 段动画烘成一个场景，
/// 见 `tools/split_reanim_segments.py` + `tools/merge_reanim_chunks.py`）。
///
/// 烘出来的场景里 `Bg` / `Grass` 两块由 reanim 自己画（原版按 render group 1/3 铺底），
/// 因为转成场景后没有 render group，这里把背景留在界面层（`Background`，z 在树后面），
/// 树顶云夹在背景和树身之间 —— 与原版「背景 → 云 → 树干 → 地面」同序。
/// </summary>
public partial class GardenTree : Node2D
{
    /// <summary>树说了一句话（界面目前不接，留给以后做字幕 / 语音）</summary>
    [Signal]
    public delegate void spokeEventHandler(string text);

    public const string BG = "res://pak/reanim/tree_bg.jpg";

    /// <summary>树身：`treeofWisdom.reanim` 全 52 段烘成一个场景（`anim_grow1..51` + `anim_start`）</summary>
    public const string TREE_SCENE = "res://assets/reanim/garden/tree_of_wisdom/TreeOfWisdom.tscn";

    /// <summary>
    /// 生长动画按段落在单独 `.tres` 里（`grow1.tres`…`grow51.tres`）：52 段全塞进场景一次要
    /// 加载 ~10 MB 文本、实测卡 6 秒，所以场景里只留一个空 `AnimationPlayer`，喂一次读一段。
    /// </summary>
    public const string TREE_ANIM_DIR = "res://assets/reanim/garden/tree_of_wisdom";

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

    /// <summary>可用的生长动画段数（`anim_grow1..51`）</summary>
    public const int MAX_STAGE = 51;

    /// <summary>
    /// 原版 `TreeOfWisdomGrow()` 的播放倍率：`PlayReanim(..., 8.0f)`，而 reanim 本身 12 fps，
    /// 所以本工 1.0 倍速 = 12 fps，生长那段要乘 8/12。
    /// </summary>
    public const float GROW_SPEED = 8.0f / 12.0f;

    /// <summary>原版 `STATECHALLENGE_TREE_JUST_GREW` 的 `mChallengeStateCounter = 120`（tick，30 fps）</summary>
    public const float JUST_GREW_TICKS = 120.0f;

    /// <summary>原版 `TodAnimateCurveFloat(55, 20, counter, 1.0, 1.2, CURVE_BOUNCE)` 的两端</summary>
    private const float BOUNCE_START_TICK = 55.0f;
    private const float BOUNCE_END_TICK = 20.0f;
    private const float BOUNCE_SCALE = 0.2f;

    /// <summary>原版 `counter > 30` 时牌子上先显示 `aCurSize--`（树还没长出来那 3 秒）</summary>
    private const float LABEL_LAG_TICK = 30.0f;

    /// <summary>原版 `STATECHALLENGE_TREE_*` 三个状态（秒口径）</summary>
    private const int STATE_WAITING = 0;
    private const int STATE_TALKING = 1;
    private const int STATE_JUST_GREW = 2;

    public int height = 0;

    /// <summary>当前画出来的是第几段（`anim_grow&lt;stage&gt;`）；0 = 还没画过</summary>
    private int _stage = 0;

    /// <summary>树身节点（烘出来的场景根）</summary>
    private Node2D _body = null;

    /// <summary>树身唯一的播放器（场景里的 `Anim`；52 段动画按需 `AddAnimation` 进来）</summary>
    private AnimationPlayer _player = null;

    /// <summary>已经加载过的生长动画（段号 → `Animation`），避免重复读盘</summary>
    private readonly Godot.Collections.Dictionary<int, Animation> _loaded = new();

    /// <summary>树身全部部件（`Sprite2D`）；鼠标指着树时整棵叠一层加色白</summary>
    private readonly Godot.Collections.Array<Sprite2D> _parts = new();

    /// <summary>加色白材质（第一次 `set_hover(true)` 才建，参考 `ReanimAnimator` 的闪白口径）</summary>
    private ShaderMaterial _hover_material = null;

    private Label _height_label = null;
    private Sprite2D _bubble = null;
    private Label _bubble_label = null;

    /// <summary>原版 `mChallengeState` / `mChallengeStateCounter`（秒）</summary>
    private int _state = STATE_WAITING;
    private float _state_left = 0.0f;

    /// <summary>原版 `mChallengeStateCounter`（tick，30 fps）：`JUST_GREW` 的弹跳与牌子用</summary>
    private float _counter = 0.0f;

    /// <summary>当前说的是 `[TREE_OF_WISDOM_&lt;index&gt;]` 哪一条（原版 `mTreeOfWisdomTalkIndex`）</summary>
    private int _talk_index = 0;

    //region 装配

    public void setup(int p_height)
    {
        Position = Vector2.Zero;
        ZIndex = 5;
        _add_background();
        _add_clouds();
        _add_body();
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

    /// <summary>
    /// 树身：`treeofWisdom.reanim` 烘出来的场景（`tree01` / `tree1..9` / `overlay4..9` /
    /// `leaf*` / `bunch*` 一堆部件 + 一个空的 `Anim` 播放器）
    /// </summary>
    private void _add_body()
    {
        _body = AssetRegistry.instantiate(TREE_SCENE) as Node2D;
        if (_body == null)
        {
            Log.Error($"智慧树：树身场景实例化失败（{TREE_SCENE}）");
            return;
        }
        _body.Name = "Body";
        AddChild(_body);
        _player = _body.GetNodeOrNull<AnimationPlayer>("Anim");
        if (_player == null)
        {
            Log.Error("智慧树：树身场景里没有 Anim 播放器，生长动画不会播");
            return;
        }
        /* 烘出来的播放器一个库都没有；空库上问 `HasAnimation` 会刷引擎 ERROR，先建根库 */
        _get_root_library();
        foreach (Node child in _body.GetChildren())
        {
            if (child is Sprite2D sprite)
            {
                _parts.Add(sprite);
            }
        }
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
        /* 原版 `aScale` 是绕文字中心缩的（`TodScaleTransformMatrix` 用一个 400 - 宽度/2 的锚点） */
        _height_label.PivotOffset = _height_label.Size * 0.5f;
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
    /// 鼠标拿树肥料指着树时的加色白（原版 `mExtraOverlayColor = Color(255,255,255,aHeight &lt; 18 ? 128 : 48)`，
    /// 只画在 `aMouseOn` 的那几帧）—— 就是整棵 reanim 再加法叠一遍，走 `ReanimAnimator.HIT_FLASH_SHADER`
    /// </summary>
    public void set_hover(bool on)
    {
        if (_parts.Count == 0)
        {
            return;
        }
        if (_hover_material == null)
        {
            var shader = new Shader { Code = ReanimAnimator.HIT_FLASH_SHADER };
            _hover_material = new ShaderMaterial { Shader = shader };
            foreach (Sprite2D sprite in _parts)
            {
                sprite.Material = _hover_material;
            }
        }
        _hover_material.SetShaderParameter(ReanimAnimator.FLASH_PARAM, on ? (height < 18 ? 128.0f : 48.0f) / 255.0f : 0.0f);
    }

    public void set_height(int value, bool animate = true)
    {
        height = Math.Clamp(value, 0, MAX_HEIGHT);
        int stage = Mathf.Clamp(height, 1, MAX_STAGE);
        if (animate && stage > _stage)
        {
            /* 施肥：原版 `TreeOfWisdomGrow()` 从头播到末帧定格（`REANIM_PLAY_ONCE_AND_HOLD` + 8 fps） */
            _play_grow(stage);
        }
        else if (stage != _stage || !animate)
        {
            /* 进场 / 换页：直接定格末帧（原版 `TreeOfWisdomInit()` 的 `mAnimTime = 0.99f`） */
            _hold_stage(stage);
        }
        _stage = stage;
        _refresh_label(height);
    }

    /// <summary>从头播一段生长动画，播完停在末帧（`AnimationPlayer` 非循环口径）</summary>
    private void _play_grow(int stage)
    {
        if (_ensure_animation(stage) == null)
        {
            return;
        }
        _player.Play(AnimName(stage), -1.0f, GROW_SPEED);
    }

    /// <summary>
    /// 定格在第 `stage` 段的末帧；第 1 段停首帧 ——
    /// 原版 `aTreeSize == 1` 且没买过树肥料时是 `mFrameCount += mFrameStart; mFrameStart = 0`（首帧的小苗）
    /// </summary>
    private void _hold_stage(int stage)
    {
        Animation animation = _ensure_animation(stage);
        if (animation == null)
        {
            return;
        }
        StringName anim = AnimName(stage);
        /* 倍率给 0 = 播完就停在原地（原版 `PlayReanim(..., REANIM_PLAY_ONCE_AND_HOLD)` 之后
           `mAnimTime = 0.99f` 定格末帧）；不用 `Pause()`，下次 `Play()` 直接接着用 */
        _player.Play(anim, -1.0f, 0.0f);
        _player.Seek(stage <= 1 ? 0.0 : animation.Length * 0.999, true);
    }

    /// <summary>按需把第 `stage` 段的 `.tres` 读进来并挂到播放器上；失败返回 null（已打日志）</summary>
    private Animation _ensure_animation(int stage)
    {
        if (_player == null)
        {
            return null;
        }
        StringName anim = AnimName(stage);
        /* 全走 `AnimationLibrary`：`AnimationMixer.HasAnimation/GetAnimation` 在空库上会报错 */
        AnimationLibrary library = _get_root_library();
        if (library.HasAnimation(anim))
        {
            return library.GetAnimation(anim);
        }
        Animation loaded;
        if (_loaded.TryGetValue(stage, out Animation cached) && cached != null)
        {
            loaded = cached;
        }
        else
        {
            loaded = AssetRegistry.get_resource($"{TREE_ANIM_DIR}/{anim}.tres") as Animation;
            if (loaded == null)
            {
                Log.Error($"智慧树：生长动画加载失败（{TREE_ANIM_DIR}/{anim}.tres）");
                return null;
            }
            _loaded[stage] = loaded;
        }
        library.AddAnimation(anim, loaded);
        return loaded;
    }

    /// <summary>
    /// 播放器的根动画库（`""`）：场景里那个空 `Anim` 没有库，第一次挂动画时现建一个
    /// （C# 绑定没暴露 `AnimationPlayer.AddAnimation`，只能走 `AnimationLibrary`）
    /// </summary>
    private AnimationLibrary _get_root_library()
    {
        var root = new StringName("");
        /* 先问 `HasAnimationLibrary`：没有库时直接 `GetAnimationLibrary` 会刷一条引擎 ERROR */
        if (_player.HasAnimationLibrary(root))
        {
            return _player.GetAnimationLibrary(root);
        }
        var library = new AnimationLibrary();
        _player.AddAnimationLibrary(root, library);
        return library;
    }

    /// <summary>第 `stage` 段生长动画名</summary>
    public static StringName AnimName(int stage)
    {
        return new StringName($"grow{Math.Clamp(stage, 1, MAX_STAGE)}");
    }

    /// <summary>牌子文案：原版 `[TREE_OF_WISDOM_HIEGHT]`，只在 ≥50 英尺时画</summary>
    private void _refresh_label(int shown_height)
    {
        if (_height_label == null)
        {
            return;
        }
        _height_label.Text = LawnStrings.has("TREE_OF_WISDOM_HIEGHT")
            ? LawnStrings.format("TREE_OF_WISDOM_HIEGHT", ("{HEIGHT}", shown_height.ToString()))
            : HEIGHT_TEXT.Replace("{HEIGHT}", shown_height.ToString());
        _height_label.Visible = height >= 50;
    }

    /// <summary>
    /// 原版 `Challenge::TreeOfWisdomUpdate()` 的状态机（tick→秒）：
    /// `WAITING` 700~1500 tick → `BABBLING` 400 tick → 说完回到 `WAITING`（700~1000 tick）；
    /// 刚施肥 `JUST_GREW` 120 tick → `GIVE_WISDOM` 1000 tick；
    /// 只有"重复那句 500"（`TreeOfWisdomSayRepeat`）说完再抽一次、停 600 tick。
    /// </summary>
    public override void _Process(double delta)
    {
        if (_state == STATE_JUST_GREW)
        {
            /* 原版 `mChallengeStateCounter` 每 tick 减 1（30 fps），弹跳与牌子都读它 */
            _counter = Mathf.Max(_counter - (float)delta * 30.0f, 0.0f);
            float scale = _grow_bounce(_counter);
            if (_height_label != null)
            {
                _height_label.Scale = new Vector2(scale, scale);
                _refresh_label(_counter > LABEL_LAG_TICK ? height - 1 : height);
            }
        }
        _state_left -= (float)delta;
        if (_state_left > 0.0f)
        {
            return;
        }
        switch (_state)
        {
            case STATE_JUST_GREW:
                _reset_grow_label();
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

    /// <summary>
    /// 原版 `TodAnimateCurveFloat(55, 20, counter, 1.0, 1.2, CURVE_BOUNCE)`：
    /// `TodCurveBounce(t) = 1 - |2t - 1|`（半个三角波），在 counter 37.5 那一拍顶到 1.2
    /// </summary>
    private static float _grow_bounce(float counter)
    {
        float t = Mathf.Clamp((BOUNCE_START_TICK - counter) / (BOUNCE_START_TICK - BOUNCE_END_TICK), 0.0f, 1.0f);
        float warped = 1.0f - Mathf.Abs(2.0f * t - 1.0f);
        return 1.0f + BOUNCE_SCALE * warped;
    }

    /// <summary>弹跳收尾：牌子落回 1.0 并显示真正的高度</summary>
    private void _reset_grow_label()
    {
        if (_height_label == null)
        {
            return;
        }
        _height_label.Scale = Vector2.One;
        _refresh_label(height);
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
            /* 原版：`aTreeSize > 1` 才进 `STATECHALLENGE_TREE_JUST_GREW`，counter 120 tick（4 秒） */
            _state = STATE_JUST_GREW;
            _state_left = JUST_GREW_TICKS / 30.0f;
            _counter = JUST_GREW_TICKS;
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

    //endregion
}
