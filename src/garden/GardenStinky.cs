using Godot;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 蜗牛「臭臭」：在阳光房里捡钱、被点醒、吃巧克力后加速。
///
/// 原版 `Stinky` 有完整 reanim（爬 / 停 / 转向 / 进出壳 / 睡），本作还没把
/// `Stinky.reanim` 转成 R2GA，所以这里用原版的四张部件贴图（身体 / 壳 / 触角 / 尾巴）
/// 按 `../Dream` 的 `stinky.tscn` 摆位，再用简单补间做「爬行上下起伏 / 睡觉」。
/// 行为收敛成三条：找最近的钱 → 爬过去捡；长时间没人点 → 睡；点它 / 巧克力 → 醒。
///
/// 计时一律按 `_process(delta)` 的**秒**口径（源版同）：`SLEEP_AFTER = 180` 秒、
/// 巧克力加速 1 小时、醒着时每被摸一下好感-2 秒（`_idle_time` 减 2）。
/// **没有 .tscn**，四张部件图 + "Zzz" 全部代码建。
///
/// 移植自 `src/garden/garden_stinky.gd`（`extends Node2D`）。源版的 `coins_provider: Callable`
/// 在 C# 里换成 `Func&lt;List&lt;GardenCoin&gt;&gt;`（界面传 `_get_coins`）。
/// </summary>
public partial class GardenStinky : Node2D
{
    /// <summary>被点醒（睡着 → 醒着那一刻发一次）</summary>
    [Signal]
    public delegate void wokeEventHandler();

    public const string BODY_TEXTURE = "res://pak/reanim/Stinky_body.png";
    public const string SHELL_TEXTURE = "res://pak/reanim/Stinky_shell.png";
    public const string ANTENNA_TEXTURE = "res://pak/reanim/Stinky_antenna.png";
    public const string TAIL_TEXTURE = "res://pak/reanim/Stinky_tail.png";
    public const float SLEEP_AFTER = 180.0f;
    public const float CRAWL_SPEED = 26.0f;
    public const float CHOCOLATE_SPEED = 52.0f;
    public const float PICK_RADIUS = 26.0f;
    public static readonly Rect2 BOUNDS = new(36.0f, 180.0f, 728.0f, 370.0f);

    public bool asleep = false;
    public bool high_on_chocolate = false;

    private Node2D _body = null;
    private Sprite2D _shell = null;
    private float _bob = 0.0f;
    private float _idle_time = 0.0f;
    private float _chocolate_left = 0.0f;
    private int _facing = 1;
    private Func<List<GardenCoin>> _coins_provider = null;
    private Vector2 _money_target = new(700.0f, 20.0f);
    private Label _zzz = null;

    //region 装配

    public void setup(Vector2 start_position, Func<List<GardenCoin>> coins_provider, Vector2 money_target)
    {
        Position = start_position;
        _coins_provider = coins_provider;
        _money_target = money_target;
        ZIndex = 50;
        _build();
        set_asleep(false);
    }

    private void _build()
    {
        _body = new Node2D { Name = "Body", Position = new Vector2(-50, -34) };
        AddChild(_body);

        _body.AddChild(new Sprite2D
        {
            Texture = AssetRegistry.get_texture(TAIL_TEXTURE),
            Position = new Vector2(57.9f, 40.9f),
            Centered = false,
            Name = "Tail",
        });

        _body.AddChild(new Sprite2D
        {
            Texture = AssetRegistry.get_texture(BODY_TEXTURE),
            Position = new Vector2(-2.7f, 12.9f),
            Centered = false,
            Skew = -0.095f,
            Name = "BodySprite",
        });

        _body.AddChild(new Sprite2D
        {
            Texture = AssetRegistry.get_texture(ANTENNA_TEXTURE),
            Position = new Vector2(3.6f, 2.3f),
            Centered = false,
            Skew = 0.215f,
            Name = "Antenna",
        });

        _shell = new Sprite2D
        {
            Texture = AssetRegistry.get_texture(SHELL_TEXTURE),
            Position = new Vector2(22.7f, 7.8f),
            Centered = false,
            Name = "Shell",
        };
        _body.AddChild(_shell);

        _zzz = new Label
        {
            Text = "Zzz",
            Position = new Vector2(18, -60),
            Visible = false,
            Name = "Zzz",
        };
        _zzz.AddThemeFontSizeOverride("font_size", 16);
        _zzz.AddThemeColorOverride("font_color", new Color(1, 1, 1, 0.85f));
        _zzz.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.8f));
        _zzz.AddThemeConstantOverride("outline_size", 3);
        AddChild(_zzz);
    }

    //endregion

    //region 推进

    public override void _Process(double delta)
    {
        var d = (float)delta;
        _bob += d * (high_on_chocolate ? 2.0f : 1.2f);
        _body.Position = new Vector2(_body.Position.X, -34.0f + Mathf.Sin(_bob * 3.0f) * (asleep ? 0.6f : 1.8f));
        if (high_on_chocolate)
        {
            _chocolate_left -= d;
            if (_chocolate_left <= 0.0f)
            {
                high_on_chocolate = false;
            }
        }
        if (asleep)
        {
            _idle_time += d;
            return;
        }
        _idle_time += d;
        if (_idle_time >= (high_on_chocolate ? GardenDefs.STINKY_CHOCOLATE_LASTS : SLEEP_AFTER))
        {
            set_asleep(true);
            return;
        }
        var coin = _nearest_coin();
        if (coin == null)
        {
            return;
        }
        var target = coin.Position;
        if (GlobalPosition.DistanceTo(target) <= PICK_RADIUS)
        {
            coin.collect_to(_money_target);
            _idle_time = Math.Max(_idle_time - 2.0f, 0.0f);
            return;
        }
        var dir = (target - GlobalPosition).Normalized();
        _facing = dir.X < 0.0f ? -1 : 1;
        Scale = new Vector2(_facing, Scale.Y);
        GlobalPosition += dir * (high_on_chocolate ? CHOCOLATE_SPEED : CRAWL_SPEED) * d;
        GlobalPosition = new Vector2(
            Mathf.Clamp(GlobalPosition.X, BOUNDS.Position.X, BOUNDS.End.X),
            Mathf.Clamp(GlobalPosition.Y, BOUNDS.Position.Y, BOUNDS.End.Y));
    }

    private GardenCoin _nearest_coin()
    {
        if (_coins_provider == null)
        {
            return null;
        }
        var coins = _coins_provider();
        GardenCoin best = null;
        var best_dist = float.PositiveInfinity;
        if (coins == null)
        {
            return null;
        }
        foreach (var coin in coins)
        {
            if (coin == null || !IsInstanceValid(coin) || coin.is_picked)
            {
                continue;
            }
            var dist = GlobalPosition.DistanceSquaredTo(coin.Position);
            if (dist < best_dist)
            {
                best_dist = dist;
                best = coin;
            }
        }
        return best;
    }

    //endregion

    //region 状态

    public void set_asleep(bool value)
    {
        asleep = value;
        _zzz.Visible = value;
        _shell.Rotation = value ? 0.12f : 0.0f;
        if (!value)
        {
            _idle_time = 0.0f;
        }
    }

    public void wake_up()
    {
        var was = asleep;
        set_asleep(false);
        if (was)
        {
            EmitSignal(SignalName.woke);
        }
    }

    public void feed_chocolate()
    {
        high_on_chocolate = true;
        _chocolate_left = GardenDefs.STINKY_CHOCOLATE_LASTS;
        set_asleep(false);
    }

    /// <summary>蜗牛当前的世界坐标（界面落盘 `stinky_pos` 用）</summary>
    public Vector2 save_position()
    {
        return GlobalPosition;
    }

    //endregion
}
