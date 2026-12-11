using Godot;
using System.Threading.Tasks;

namespace Pvz.Mods.Pvp;

/// <summary>
/// 对战「选阵营」界面 —— 整屏照电视版 `VSSetupMenu` 的 `VS_SETUP_STATE_SIDES` 那一幕
/// （版面原坐标出自 `assets/files/menu/VSSetupSides.txt`，素材出自 `assets/files/images/`）。
///
/// 原版是 800x600 的整屏菜单，这里整块居中放进覆盖层（16:9 时左右各空 133 px）：
///   · `vs_setup_back`（776x466 @ 12,72）—— 牛皮纸底板，向日葵 / 僵尸头像已经烘在图里；
///   · 植物侧 `plant_side_selected`（向日葵捧着的手柄）+ `plant_side_plants`（「植物」大字），
///     两层都摆在 (30,164) 256x256；
///   · 僵尸侧 `zombie_side_selected`（僵尸手举的手柄）@ (483,170)、`zombie_side_zombies`（「僵尸」大字）
///     @ (472,156)，两层都是 256x256（原版这两层本来就错开 11/14 px）；
///   · 两只玩家光标 `gamepad0` / `gamepad1`（150x100）：1P 停 y=200、2P 停 y=350，
///     横向落点照 `GetControllerSideAnchorX()`：植物 240 / 未选 325 / 僵尸 410；
///   · 光标两侧那对 `zen_nextgarden` 金箭头（60x60，右箭头在 +160、左箭头镜像在 -50、下移 40），
///     原版在 `DrawOverlay()` 里给它做呼吸闪烁，这里同样只在「这家还没选」时画；
///   · 顶栏标题（原版 `[VS_PICK_SIDES]` 画在 350,110）：「选择阵营」。除此之外不加任何文字。
///
/// 输入（本作单屏双人，和原版「拖手柄 + A 确认」不同）：
///   · **1P：鼠标点哪块板就是哪边**，点下即锁定；
///   · **2P：键盘 ← 选植物、→ 选僵尸**，按下即锁定；
///   · 同一块板被对方先锁了、或自己已经锁过，按原版 `ResolveRequestedSide()` 的口径弹一声蜂鸣器；
///   · 两边都锁了停半秒进 BP；Esc 取消（返回 false，调用方退回固定卡组）。
///
/// 选出来的两边就是「谁用哪套设备」：**1P = 鼠标、2P = 键盘**，谁选到植物谁就种植物，
/// 1P 点僵尸 = 鼠标改去操作僵尸（路由在 `PvpDirector`，见那边 `_plant_mouse` / `_zombie_mouse`）。
///
/// 原版这一幕底下那三颗「快速 / 自定义 / 随机」按钮本作没有这一步（锁完直接进 BP），所以不画。
/// </summary>
public partial class PvpSideSelectScreen : Control
{
    // ── 版面（电视版原生 800x600） ──────────────────────────────────────────

    private const float NATIVE_W = 800.0f;

    private const float NATIVE_H = 600.0f;

    /// <summary>牛皮纸底板 `BACKGROUND_FRAME`：`Resize 12 72 776 466`</summary>
    private const float PANEL_X = 12.0f;

    private const float PANEL_Y = 72.0f;

    private const float PANEL_W = 776.0f;

    private const float PANEL_H = 466.0f;

    /// <summary>植物侧两层（`PLANT_SIDE_MID` / `PLANT_SIDE_FRONT`）同位置同尺寸</summary>
    private const float PLANT_X = 30.0f;

    private const float PLANT_Y = 164.0f;

    private const float PLANT_SIZE = 256.0f;

    /// <summary>僵尸侧手柄 `ZOMBIE_SIDE_MID` @ 483,170</summary>
    private const float ZOMBIE_PAD_X = 483.0f;

    private const float ZOMBIE_PAD_Y = 170.0f;

    /// <summary>僵尸侧大字 `ZOMBIE_SIDE_FRONT` @ 472,156</summary>
    private const float ZOMBIE_WORD_X = 472.0f;

    private const float ZOMBIE_WORD_Y = 156.0f;

    private const float ZOMBIE_SIZE = 256.0f;

    // ── 玩家光标 ────────────────────────────────────────────────────────────

    private const float CURSOR_W = 150.0f;

    private const float CURSOR_H = 100.0f;

    /// <summary>1P（`CONTROLLER_0`，金边手柄）停在 y=200</summary>
    private const float CURSOR_P1_Y = 200.0f;

    /// <summary>2P（`CONTROLLER_1`，蓝边手柄）停在 y=350</summary>
    private const float CURSOR_P2_Y = 350.0f;

    /// <summary>横向落点：植物 240 / 未选 325 / 僵尸 410（`GetControllerSideAnchorX()`）</summary>
    private const float CURSOR_X_PLANT = 240.0f;

    private const float CURSOR_X_NONE = 325.0f;

    private const float CURSOR_X_ZOMBIE = 410.0f;

    /// <summary>金箭头：60x60，右箭头 +160、左箭头 -50、下移 40（`DrawOverlay()` 原偏移）</summary>
    private const float ARROW_SIZE = 60.0f;

    private const float ARROW_LEFT_DX = -50.0f;

    private const float ARROW_RIGHT_DX = 160.0f;

    private const float ARROW_DY = 40.0f;

    /// <summary>顶栏标题的左沿 / 上沿（原版 `TodDrawString(..., 350, 110, ...)`）</summary>
    private const float TITLE_X = 350.0f;

    private const float TITLE_Y = 86.0f;

    private const float TITLE_W = 220.0f;

    private const float TITLE_H = 30.0f;

    // ── 素材（全是电视版解包图） ────────────────────────────────────────────

    private const string PANEL_TEXTURE = "res://mods/pvp/assets/image/pvp/vs_setup_back.png";

    private const string PLANT_PAD_TEXTURE = "res://mods/pvp/assets/image/pvp/plant_side_selected.png";

    private const string PLANT_WORD_TEXTURE = "res://mods/pvp/assets/image/pvp/plant_side_plants.png";

    private const string ZOMBIE_PAD_TEXTURE = "res://mods/pvp/assets/image/pvp/zombie_side_selected.png";

    private const string ZOMBIE_WORD_TEXTURE = "res://mods/pvp/assets/image/pvp/zombie_side_zombies.png";

    private const string CURSOR_P1_TEXTURE = "res://mods/pvp/assets/image/pvp/gamepad0.png";

    private const string CURSOR_P2_TEXTURE = "res://mods/pvp/assets/image/pvp/gamepad1.png";

    private const string ARROW_TEXTURE = "res://mods/pvp/assets/image/pvp/zen_nextgarden.png";

    private const string SFX_FLOOP = "res://pak/sounds/floop.ogg";

    private const string SFX_BUZZER = "res://pak/sounds/buzzer.ogg";

    /// <summary>两边都锁上后停一下再进 BP（让玩家看清「谁在哪边」）</summary>
    private const float ENTER_DELAY = 0.55f;

    /// <summary>箭头呼吸的角速度（弧度 / 秒）</summary>
    private const float ARROW_PULSE = 1.7f;

    /// <summary>一只玩家光标：手柄图 + 左右两只金箭头</summary>
    private sealed class Cursor
    {
        public TextureRect icon = null;

        public TextureRect arrow_left = null;

        public TextureRect arrow_right = null;

        public float y = 0.0f;
    }

    /// <summary>选边结果：`ok` 为假 = 取消（调用方退回固定卡组）；两边都成功时 `p1` / `p2` 必有值</summary>
    public sealed class PvpSides
    {
        public bool ok = false;

        public DraftSide? p1 = null;

        public DraftSide? p2 = null;
    }

    private Control _board = null;

    private Cursor _p1 = null;

    private Cursor _p2 = null;

    /// <summary>1P 选到的一边；`null` = 还没选</summary>
    private DraftSide? _p1_side = null;

    /// <summary>2P 选到的一边；`null` = 还没选</summary>
    private DraftSide? _p2_side = null;

    private float _arrow_time = 0.0f;

    private float _enter_left = 0.0f;

    private bool _ready = false;

    private bool _closed = false;

    private TaskCompletionSource<bool> _tcs = null;

    /// <summary>
    /// 开一步选阵营：挂到 [param overlay] 上，返回选边结果（`ok = false` = 取消，不走 BP）；
    /// 两边都锁上时 `p1` / `p2` 带各自选的那一边（调用方拿它决定谁用鼠标、谁用键盘）
    /// </summary>
    public static async Task<PvpSides> run(Node overlay)
    {
        if (overlay == null)
        {
            Log.Error("[pvp] 没有覆盖层，选阵营界面开不起来");
            return null;
        }
        var sides = new PvpSides();
        var screen = new PvpSideSelectScreen { Name = "PvpSideSelectScreen" };
        overlay.AddChild(screen);
        var ok = await screen.begin().ConfigureAwait(true);
        if (GodotObject.IsInstanceValid(screen))
        {
            sides.p1 = screen._p1_side;
            sides.p2 = screen._p2_side;
            screen.QueueFree();
        }
        sides.ok = ok;
        return sides;
    }

    public Task<bool> begin()
    {
        _tcs = new TaskCompletionSource<bool>();
        // 和 BP 一样延到 idle 再拼：`run_flow` 可能在 `_Ready` 链上
        CallDeferred(nameof(_build_ui));
        return _tcs.Task;
    }

    private void _build_ui()
    {
        if (_closed || !IsInsideTree())
        {
            // 被摘掉了就别拼了：等 `_ExitTree` 把等待方放行
            return;
        }
        _build();
        _refresh();
        _ready = true;
    }

    public override void _ExitTree()
    {
        // 被外部摘掉（切关 / 父节点释放）也要把等待方放行，别让 `run_flow` 卡死
        _close(false);
    }

    /// <summary>
    /// 放行等待方，**统一延到本帧 idle 再 `TrySetResult`**（`_Process` / `_ExitTree` 都不直接放行）：
    /// 直接放行的话，等待方的 `run_flow()` 会顺着同一个栈立刻续跑，
    /// 而 `_ExitTree` 那一刻场景树正在删 / 建节点（`data.blocked &gt; 0`），流程里的 `AddChild()` 会被拒。
    /// </summary>
    private void _close(bool ok)
    {
        if (_closed || _tcs == null)
        {
            return;
        }
        _closed = true;
        var tcs = _tcs;
        Callable.From(() => { tcs.TrySetResult(ok); }).CallDeferred();
    }

    #region 建界面

    private void _build()
    {
        // 覆盖层里这块面板按整屏绝对坐标摆（父节点是 `UILayer/Overlay`，尺寸不保证已展开，
        // 所以自己量一次视口，别指望 `FullRect` 锚点）
        var screen = GetViewportRect().Size;
        Position = Vector2.Zero;
        Size = screen;
        MouseFilter = MouseFilterEnum.Stop;

        var dim = new ColorRect
        {
            Name = "Dim",
            Color = new Color(0.0f, 0.0f, 0.0f, 0.55f),
            Size = screen,
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(dim);

        // 一整块 800x600 的原生版面居中：多出来的左右各 133 px 留给草坪
        _board = new Control
        {
            Name = "Board",
            Position = new Vector2((screen.X - NATIVE_W) * 0.5f, (screen.Y - NATIVE_H) * 0.5f),
            Size = new Vector2(NATIVE_W, NATIVE_H),
            MouseFilter = MouseFilterEnum.Pass,
        };
        AddChild(_board);

        // 底板（头像已烘在图里），再叠两边的「手柄 + 大字」
        _texture("Panel", PANEL_TEXTURE, PANEL_X, PANEL_Y, PANEL_W, PANEL_H);
        _texture("PlantPad", PLANT_PAD_TEXTURE, PLANT_X, PLANT_Y, PLANT_SIZE, PLANT_SIZE);
        _texture("PlantWord", PLANT_WORD_TEXTURE, PLANT_X, PLANT_Y, PLANT_SIZE, PLANT_SIZE);
        _texture("ZombiePad", ZOMBIE_PAD_TEXTURE, ZOMBIE_PAD_X, ZOMBIE_PAD_Y, ZOMBIE_SIZE, ZOMBIE_SIZE);
        _texture("ZombieWord", ZOMBIE_WORD_TEXTURE, ZOMBIE_WORD_X, ZOMBIE_WORD_Y, ZOMBIE_SIZE, ZOMBIE_SIZE);

        // 顶栏标题：原版这一幕唯一的一段文字
        var title = UiStyle.label("选择阵营", 20, Colors.White);
        title.Name = "Title";
        title.Position = new Vector2(TITLE_X, TITLE_Y);
        title.Size = new Vector2(TITLE_W, TITLE_H);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.AddThemeColorOverride("font_outline_color", new Color(0.0f, 0.0f, 0.0f, 0.9f));
        title.AddThemeConstantOverride("outline_size", 4);
        _board.AddChild(title);

        // 1P 的点击热区：两块板本身（盖在大字上，手柄光标画在它后面一层）
        _hotspot("PlantClick", PLANT_X, PLANT_Y, PLANT_SIZE, PLANT_SIZE, DraftSide.Plant);
        _hotspot("ZombieClick", ZOMBIE_WORD_X, ZOMBIE_WORD_Y, ZOMBIE_SIZE, ZOMBIE_SIZE, DraftSide.Zombie);

        // 两只玩家光标 + 各自的左右金箭头
        _p1 = _cursor("CursorP1", CURSOR_P1_TEXTURE, CURSOR_P1_Y);
        _p2 = _cursor("CursorP2", CURSOR_P2_TEXTURE, CURSOR_P2_Y);
    }

    /// <summary>放一张按目标矩形拉伸的贴图（取不到只报错，不中断界面）</summary>
    private TextureRect _texture(string name, string path, float x, float y, float w, float h)
    {
        var texture = AssetRegistry.get_texture(path);
        if (texture == null)
        {
            Log.Error($"[pvp] 选阵营素材取不到：{path}");
        }
        var rect = new TextureRect
        {
            Name = name,
            Texture = texture,
            Position = new Vector2(x, y),
            Size = new Vector2(w, h),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _board.AddChild(rect);
        return rect;
    }

    /// <summary>一块板的点击热区（1P 点它选边）</summary>
    private void _hotspot(string name, float x, float y, float w, float h, DraftSide side)
    {
        var zone = new Control
        {
            Name = name,
            Position = new Vector2(x, y),
            Size = new Vector2(w, h),
            MouseFilter = MouseFilterEnum.Stop,
        };
        zone.GuiInput += @event =>
        {
            if (@event is InputEventMouseButton button && button.Pressed && button.ButtonIndex == MouseButton.Left)
            {
                zone.AcceptEvent();
                _pick(0, side);
            }
        };
        _board.AddChild(zone);
    }

    /// <summary>一只玩家光标：手柄图 + 两侧镜像的金箭头</summary>
    private Cursor _cursor(string name, string path, float y)
    {
        var cursor = new Cursor
        {
            y = y,
            icon = _texture(name, path, CURSOR_X_NONE, y, CURSOR_W, CURSOR_H),
        };
        var arrow = AssetRegistry.get_texture(ARROW_TEXTURE);
        if (arrow == null)
        {
            Log.Error($"[pvp] 选阵营箭头取不到：{ARROW_TEXTURE}");
            return cursor;
        }
        cursor.arrow_left = _arrow($"{name}ArrowLeft", arrow, true);
        cursor.arrow_right = _arrow($"{name}ArrowRight", arrow, false);
        return cursor;
    }

    private TextureRect _arrow(string name, Texture2D arrow, bool mirrored)
    {
        var rect = new TextureRect
        {
            Name = name,
            Texture = arrow,
            Size = new Vector2(ARROW_SIZE, ARROW_SIZE),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            FlipH = mirrored,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _board.AddChild(rect);
        return rect;
    }

    #endregion

    #region 交互

    /// <summary>某个玩家选边：点板（1P）/ 方向键（2P）都走这里，选完立刻锁定</summary>
    private void _pick(int slot, DraftSide side)
    {
        if (!_ready || _closed || _enter_left > 0.0f)
        {
            return;
        }
        var mine = slot == 0 ? _p1_side : _p2_side;
        if (mine != null)
        {
            // 已经锁过：原版 `mSideLocked` 之后左右键不再有反应，这里给一声蜂鸣器说明「按下去了但没用」
            _play(SFX_BUZZER);
            return;
        }
        var other = slot == 0 ? _p2_side : _p1_side;
        if (other == side)
        {
            // 对方先锁了这一边（原版 `ResolveRequestedSide()` 直接判 NONE）
            _play(SFX_BUZZER);
            return;
        }
        if (slot == 0)
        {
            _p1_side = side;
        }
        else
        {
            _p2_side = side;
        }
        _play(SFX_FLOOP);
        _refresh();
        _try_enter();
    }

    public override void _Input(InputEvent @event)
    {
        if (!_ready || _closed || @event is not InputEventKey key || !key.Pressed || key.Echo)
        {
            return;
        }
        var handled = true;
        switch (key.Keycode)
        {
            case Key.Escape:
                _finish(false);
                break;
            case Key.Left:
                _pick(1, DraftSide.Plant);
                break;
            case Key.Right:
                _pick(1, DraftSide.Zombie);
                break;
            default:
                handled = false;
                break;
        }
        if (handled)
        {
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>两边都锁上：停半秒再交给 BP</summary>
    private void _try_enter()
    {
        if (_p1_side == null || _p2_side == null)
        {
            return;
        }
        _enter_left = ENTER_DELAY;
    }

    public override void _Process(double delta)
    {
        var step = (float)delta;
        _arrow_time += step;
        _pulse(_p1);
        _pulse(_p2);
        if (_enter_left > 0.0f)
        {
            _enter_left -= step;
            if (_enter_left <= 0.0f)
            {
                _finish(true);
            }
        }
    }

    /// <summary>探针用：两边直接锁定，下一帧就走完</summary>
    public void auto_play()
    {
        _p1_side = DraftSide.Plant;
        _p2_side = DraftSide.Zombie;
        _enter_left = 0.01f;
        _arrow_time = 0.0f;
        _refresh();
    }

    #endregion

    #region 刷新

    private static float _cursor_x(DraftSide? side)
    {
        return side switch
        {
            DraftSide.Plant => CURSOR_X_PLANT,
            DraftSide.Zombie => CURSOR_X_ZOMBIE,
            _ => CURSOR_X_NONE,
        };
    }

    private void _refresh()
    {
        _place(_p1, _p1_side);
        _place(_p2, _p2_side);
        _pulse(_p1);
        _pulse(_p2);
    }

    /// <summary>把一只光标（连带两只箭头）挪到它当前选的那一边</summary>
    private void _place(Cursor cursor, DraftSide? side)
    {
        if (cursor?.icon == null || !IsInstanceValid(cursor.icon))
        {
            return;
        }
        var x = _cursor_x(side);
        cursor.icon.Position = new Vector2(x, cursor.y);
        if (cursor.arrow_left != null && IsInstanceValid(cursor.arrow_left))
        {
            cursor.arrow_left.Position = new Vector2(x + ARROW_LEFT_DX, cursor.y + ARROW_DY);
        }
        if (cursor.arrow_right != null && IsInstanceValid(cursor.arrow_right))
        {
            cursor.arrow_right.Position = new Vector2(x + ARROW_RIGHT_DX, cursor.y + ARROW_DY);
        }
    }

    /// <summary>还没选的那家：两侧金箭头呼吸闪（原版 `DrawOverlay()` 那对 `IMAGE_ZEN_NEXTGARDEN`）</summary>
    private void _pulse(Cursor cursor)
    {
        if (cursor?.icon == null || !IsInstanceValid(cursor.icon))
        {
            return;
        }
        var side = cursor == _p1 ? _p1_side : _p2_side;
        var visible = side == null;
        var alpha = 0.2f + 0.8f * Mathf.Abs(Mathf.Sin(_arrow_time * ARROW_PULSE));
        var tint = new Color(1.0f, 1.0f, 1.0f, alpha);
        foreach (var arrow in new[] { cursor.arrow_left, cursor.arrow_right })
        {
            if (arrow == null || !IsInstanceValid(arrow))
            {
                continue;
            }
            arrow.Visible = visible;
            arrow.Modulate = tint;
        }
    }

    #endregion

    private static void _play(string path)
    {
        var stream = AssetRegistry.get_audio(path);
        if (stream == null || SoundManager.Instance == null)
        {
            return;
        }
        SoundManager.Instance.play_sfx_with_pool(stream);
    }

    private void _finish(bool ok)
    {
        if (_closed)
        {
            return;
        }
        if (ok)
        {
            Log.Info($"[pvp] 选阵营完成：1P {_side_label(_p1_side)} / 2P {_side_label(_p2_side)}");
        }
        else
        {
            Log.Info("[pvp] 选阵营取消，本局退回固定卡组");
        }
        _close(ok);
    }

    private static string _side_label(DraftSide? side)
    {
        return side switch
        {
            DraftSide.Plant => "植物方",
            DraftSide.Zombie => "僵尸方",
            _ => "未选",
        };
    }
}
